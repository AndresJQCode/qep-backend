using System.Data.Common;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modules.Messaging.Infrastructure.Persistence;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;
using static Modules.Messaging.IntegrationTests.MessagingReportApiTests;

namespace Modules.Messaging.IntegrationTests;

/// <summary>
/// Spec 2026-12-03 E-3 y F-2, por HTTP: un reporte que vence en el servidor responde 422 <c>validation.failed</c> con <c>errors.from</c>.
/// La consulta lenta la pone un interceptor sólo de la prueba: no hay forma de volverla lenta desde la petición.
/// </summary>
public sealed class MessagingReportTimeoutApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("summary")]
    [InlineData("waits/summary")]
    public async Task AReportThatTimesOutAnswers422OnFrom(string report)
    {
        // Host propio, fuera del pool: la prueba deriva el host.
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        using var slow = f.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<MessagingDbContext>(options => options.AddInterceptors(new SlowReportInterceptor()))));
        using var client = CreateClient(slow, f.Tenant.OwnerUserId, f.Tenant.TenantId, ReadPermissions);

        var response = await client.GetAsync(
            $"/api/v1/tenants/{f.Tenant.TenantId}/messaging/reports/{report}?from=2026-10-05&to=2026-10-11&groupBy=day", Ct);

        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, body);
        using var document = JsonDocument.Parse(body);
        Assert.Equal("validation.failed", document.RootElement.GetProperty("code").GetString());
        var errors = document.RootElement.GetProperty("errors");
        Assert.Equal("from", Assert.Single(errors.EnumerateObject()).Name);
        Assert.Equal(
            "El reporte tardó demasiado. Elige un rango de fechas más corto e intenta de nuevo.", errors.GetProperty("from")[0].GetString());
    }

    /// <summary>
    /// Baja el tope que pone la transacción del reporte y antepone un <c>pg_sleep</c> a las consultas que corren dentro de ella. Las demás
    /// consultas de la petición quedan como están.
    /// </summary>
    private sealed class SlowReportInterceptor : DbCommandInterceptor
    {
        private const string Cap = "SET LOCAL statement_timeout = '45s'";

        private DbTransaction? report;

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(Cap, StringComparison.Ordinal))
            {
                command.CommandText = command.CommandText.Replace(Cap, "SET LOCAL statement_timeout = '50ms'", StringComparison.Ordinal);
                report = command.Transaction;
            }

            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (report is not null && ReferenceEquals(command.Transaction, report))
            {
                command.CommandText = "SELECT pg_sleep(10); " + command.CommandText;
            }

            return ValueTask.FromResult(result);
        }
    }
}
