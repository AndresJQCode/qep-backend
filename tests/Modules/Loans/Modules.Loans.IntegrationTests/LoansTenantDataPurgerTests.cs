using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Loans.Application;
using Modules.Tenancy.Application;
using Npgsql;
using Qep.Testing;
using static Modules.Loans.IntegrationTests.LoansApiHarness;

namespace Modules.Loans.IntegrationTests;

/// <summary>
/// Spec 2026-12-10 §2.3 (rebanada 4, tarea 3): el purgador de préstamos deja sin filas lo de la empresa que se elimina y no toca nada
/// de la otra. Cada empresa tiene, por la API y la generación diaria: un préstamo desembolsado el 1 de octubre con un abono a capital
/// el 15, y la cuota de octubre partida en dos tramos por ese abono, con la corrida del día que la generó.
/// </summary>
public sealed class LoansTenantDataPurgerTests
{
    private static readonly DateTimeOffset October20 = Local(2026, 10, 20);
    private static readonly DateTimeOffset November1 = Local(2026, 11, 1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // En UTC: Npgsql sólo escribe instantes con offset 0, y el reloj del tenant los convierte a Bogotá.
    private static DateTimeOffset Local(int year, int month, int day) =>
        new DateTimeOffset(year, month, day, 9, 0, 0, TimeSpan.FromHours(-5)).ToUniversalTime();

    [Fact]
    public async Task ThePurgeLeavesNoLoansRowOfTheTenantAndKeepsTheOtherOne()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var clock = new MutableTenantClock(October20);
        using var factory = new QepApiFactory(connectionString, services =>
        {
            services.RemoveAll<ITenantClock>();
            services.AddSingleton<ITenantClock>(clock);
        });
        var tenant = Guid.Parse(TenantId);
        var witness = Guid.Parse(OtherTenantId);
        await SeedTenantAsync(factory);
        await SeedTenantAsync(factory, OtherTenantId);
        await SeedLoanWithCapitalPaymentAsync(factory, TenantId);
        await SeedLoanWithCapitalPaymentAsync(factory, OtherTenantId);
        clock.UtcNow = November1;
        await GenerateAsync(factory, tenant);
        await GenerateAsync(factory, witness);
        using var scope = factory.Services.CreateScope();
        var purger = scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "loans");
        var witnessBefore = await TenantDataPurgerRows.OfAsync(connectionString, purger, witness);
        var before = await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant);
        // Sin esto la prueba afirmaría ceros sobre tablas que nunca tuvieron filas.
        Assert.All(before, row => Assert.True(row.Value > 0, $"{row.Key} was not seeded"));
        // Los tramos no tienen tenant_id: se van en cascada con su cuota.
        Assert.Equal(2L, await SegmentsOfAsync(connectionString, tenant));

        var purged = await purger.PurgeAsync(tenant, Ct);

        Assert.True(purged > 0);
        Assert.All(await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant), row => Assert.Equal(0, row.Value));
        Assert.Equal(0L, await SegmentsOfAsync(connectionString, tenant));
        Assert.Equal(witnessBefore, await TenantDataPurgerRows.OfAsync(connectionString, purger, witness));
        Assert.Equal(2L, await SegmentsOfAsync(connectionString, witness));
        Assert.Equal(0, await purger.PurgeAsync(tenant, Ct));
    }

    private static async Task SeedLoanWithCapitalPaymentAsync(QepApiFactory factory, string tenantId)
    {
        using var manager = CreateClient(factory, SubjectId, tenantId, LoansPermissions.Read, LoansPermissions.Manage);
        var customerId = await SeedCustomerAsync(factory, Guid.Parse(tenantId), "Novasteel SAS");
        var created = await manager.PostAsJsonAsync(
            LoansUrl(tenantId),
            new Dictionary<string, object?>
            {
                ["customerId"] = customerId,
                ["name"] = "Novasteel",
                ["principalAmount"] = 100_000_000m,
                ["currency"] = null,
                ["monthlyRatePercent"] = 1.5m,
                ["disbursedOn"] = "2026-10-01",
                ["cutoffRule"] = "EndOfMonth",
                ["assigneeMemberId"] = null,
                ["note"] = null,
            },
            Ct);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await BodyAsync(created));
        using var detail = JsonDocument.Parse(await BodyAsync(created));
        var loanId = detail.RootElement.GetProperty("loan").GetProperty("id").GetGuid();

        var paid = await manager.PostAsJsonAsync(
            $"{LoansUrl(tenantId)}/{loanId}/capital-payments", new { amount = 40_000_000m, paidOn = "2026-10-15", note = (string?)null }, Ct);
        Assert.True(paid.IsSuccessStatusCode, await BodyAsync(paid));
    }

    private static async Task GenerateAsync(QepApiFactory factory, Guid tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ILoansGenerationProcessor>().ProcessTenantAsync(tenantId, Ct);
    }

    private static async Task<long> SegmentsOfAsync(string connectionString, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM loans.installment_segments s
            JOIN loans.installments i ON i.id = s.installment_id
            WHERE i.tenant_id = @tenant
            """,
            connection);
        command.Parameters.AddWithValue("tenant", tenantId);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }
}
