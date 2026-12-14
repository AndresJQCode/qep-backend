using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Modules.Platform.Infrastructure.Retention;
using static Modules.Platform.IntegrationTests.PlatformApiHarness;

namespace Modules.Platform.IntegrationTests;

/// <summary>
/// Tarjeta fuV7Sk3V (2026-12-11): los fallos de petición con más de 15 días se borran en lotes, de todos los tenants (también los
/// que no tienen tenant), con el reloj inyectable. Cada prueba tiene su host: fija el reloj y arranca el host para que migre.
/// </summary>
public sealed class RequestFailurePurgeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThePurgeDeletesFailuresOlderThanFifteenDaysOfEveryTenant()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = FactoryAt(connectionString, Now);
        _ = factory.Services;
        var tenantA = Guid.CreateVersion7();
        var tenantB = Guid.CreateVersion7();
        await SeedAsync(connectionString, Id(1), tenantA, Now.AddDays(-16));
        await SeedAsync(connectionString, Id(2), tenantB, Now.AddDays(-16));
        await SeedAsync(connectionString, Id(3), null, Now.AddDays(-16));
        await SeedAsync(connectionString, Id(4), tenantA, Now.AddDays(-14));

        await WorkerOf(factory).DrainAsync(Ct);

        Assert.Equal(Id(4).ToString(), await RemainingAsync(connectionString));
    }

    // El borde: «más de 15 días» es occurred_at < cutoff; la que cae justo en el cutoff se queda.
    [Fact]
    public async Task AFailureExactlyAtTheCutoffStays()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = FactoryAt(connectionString, Now);
        _ = factory.Services;
        var cutoff = Now.AddDays(-15);
        await SeedAsync(connectionString, Id(1), null, cutoff.AddTicks(-10));
        await SeedAsync(connectionString, Id(2), null, cutoff);

        await WorkerOf(factory).DrainAsync(Ct);

        Assert.Equal(Id(2).ToString(), await RemainingAsync(connectionString));
    }

    // Con DateTimeOffset.UtcNow (2026) se borrarían las dos: sólo la de 2019 es más vieja que 15 días a la fecha del reloj inyectado.
    [Fact]
    public async Task ThePurgeUsesTheInjectedClock()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var clockNow = new DateTimeOffset(2020, 1, 15, 0, 0, 0, TimeSpan.Zero);
        using var factory = FactoryAt(connectionString, clockNow);
        _ = factory.Services;
        await SeedAsync(connectionString, Id(1), null, new DateTimeOffset(2020, 1, 10, 0, 0, 0, TimeSpan.Zero));
        await SeedAsync(connectionString, Id(2), null, new DateTimeOffset(2019, 12, 20, 0, 0, 0, TimeSpan.Zero));

        await WorkerOf(factory).DrainAsync(Ct);

        Assert.Equal(Id(1).ToString(), await RemainingAsync(connectionString));
    }

    [Fact]
    public async Task MoreThanOneBatchIsDeletedInOnePass()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = FactoryAt(connectionString, Now);
        _ = factory.Services;
        // Más que un lote (1000), para que la pasada tenga que repetir.
        await ExecuteAsync(connectionString, """
            INSERT INTO platform.request_failures (id, tenant_id, method, path, module, status_code, message, detail, occurred_at)
            SELECT gen_random_uuid(), NULL, 'GET', '/x', 'test', 500, 'm', 'd', @old
            FROM generate_series(1, 1050)
            """, ("old", Now.AddDays(-20)));
        await SeedAsync(connectionString, Id(1), null, Now.AddDays(-1));

        await WorkerOf(factory).DrainAsync(Ct);

        Assert.Equal(Id(1).ToString(), await RemainingAsync(connectionString));
    }

    private static Guid Id(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    // Host propio con el reloj fijo: la prueba sustituye IClock, y un host compartido guardaría ese reloj.
    private static QepApiFactory FactoryAt(string connectionString, DateTimeOffset now) =>
        new(connectionString, services =>
        {
            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(new FixedClock(now));
        });

    private static RequestFailurePurgeWorker WorkerOf(QepApiFactory factory) =>
        factory.Services.GetServices<IHostedService>().OfType<RequestFailurePurgeWorker>().Single();

    private static Task<int> SeedAsync(string connectionString, Guid id, Guid? tenantId, DateTimeOffset occurredAt) =>
        ExecuteAsync(connectionString, """
            INSERT INTO platform.request_failures (id, tenant_id, method, path, module, status_code, message, detail, occurred_at)
            VALUES (@id, @tenant, 'GET', '/x', 'test', 500, 'm', 'd', @at)
            """,
            ("id", id), ("tenant", (object?)tenantId ?? DBNull.Value), ("at", occurredAt));

    private static Task<string> RemainingAsync(string connectionString) =>
        ScalarAsync<string>(
            connectionString,
            "SELECT coalesce(string_agg(id::text, ',' ORDER BY id), '') FROM platform.request_failures");

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }
}
