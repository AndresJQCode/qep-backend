using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Lo que comparten las pruebas de los procesos programados que crean cobros (hitos por fecha y corte mensual).</summary>
internal static class ProjectsWorkerTestSupport
{
    /// <summary>Lo que el worker registra, para afirmar qué falló y que ninguna réplica perdió contra un índice único: el candado del
    /// consecutivo ordena la carrera, y quien llega segundo sale sin error. Sin ese orden el índice también deja un solo cobro, pero a costa
    /// de un fallo registrado.</summary>
    public sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Errors { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
            {
                Errors.Add(formatter(state, exception));
            }
        }
    }

    /// <summary>Los cuerpos de los eventos de ese nombre en el outbox, en el orden en que ocurrieron.</summary>
    public static async Task<IReadOnlyList<JsonElement>> OutboxPayloadsAsync(QepApiFactory factory, string eventName)
    {
        var connectionString = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT payload::text FROM platform.outbox_messages WHERE event_name = @name ORDER BY occurred_at, id", connection);
        command.Parameters.AddWithValue("name", eventName);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var events = new List<JsonElement>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            events.Add(JsonDocument.Parse(reader.GetString(0)).RootElement.Clone());
        }

        return events;
    }

    public static async Task<int> CountBlockedOnTheCounterAsync(QepApiFactory factory)
    {
        var connectionString = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM pg_stat_activity
            WHERE wait_event_type = 'Lock' AND query ILIKE '%UPDATE projects.project_charge_number_counters%'
            """,
            connection);
        return (int)(long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    /// <summary>Suspende o reactiva la empresa sembrada, con <paramref name="at"/> como instante del cambio.</summary>
    public static async Task ChangeTenantStatusAsync(QepApiFactory factory, bool suspend, DateTimeOffset at)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<Modules.Tenancy.Infrastructure.Persistence.TenancyDbContext>();
        var tenant = await tenancy.Tenants.FindAsync(
            [new Modules.Tenancy.Domain.TenantId(Guid.Parse(TenantId))], TestContext.Current.CancellationToken);
        Assert.NotNull(tenant);
        if (suspend)
        {
            tenant.Suspend(Modules.Tenancy.Domain.ChangeReason.Nonpayment, at);
        }
        else
        {
            tenant.Reactivate(Modules.Tenancy.Domain.ChangeReason.Correction, at);
        }

        await tenancy.SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}
