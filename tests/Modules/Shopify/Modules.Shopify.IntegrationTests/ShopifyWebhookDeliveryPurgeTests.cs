using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Shopify.Infrastructure.Workers;
using static Modules.Shopify.IntegrationTests.ShopifyApiHarness;

namespace Modules.Shopify.IntegrationTests;

/// <summary>
/// Tarjeta fuV7Sk3V (2026-12-11): las entregas de webhook ya procesadas hace más de 15 días se borran enteras, en lotes y con el
/// reloj inyectable; una pendiente (<c>processed_at</c> nulo) nunca se borra, por vieja que sea. El worker se crea a mano
/// (<c>ActivatorUtilities</c>) y se corre con <c>DrainAsync</c>: los hosts de estas pruebas no corren <c>IHostedService</c>.
/// </summary>
public sealed class ShopifyWebhookDeliveryPurgeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OnlyDeliveriesProcessedMoreThanFifteenDaysAgoAreDeleted()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        var factory = lease.Factory;
        var now = NowOf(factory);
        await SeedAsync(connectionString, "wh-processed-16", now.AddDays(-17), processedAt: now.AddDays(-16));
        await SeedAsync(connectionString, "wh-processed-14", now.AddDays(-17), processedAt: now.AddDays(-14));
        await SeedAsync(connectionString, "wh-pending-40", now.AddDays(-40), processedAt: null);
        // Una que agotó su reclamo y quedó con el lease vencido, pero nunca se procesó: sigue pendiente y se queda.
        await SeedAsync(connectionString, "wh-leased-40", now.AddDays(-40), processedAt: null, attempts: 3, leaseUntil: now.AddDays(-40));

        await WorkerOf(factory).DrainAsync(Ct);

        Assert.Equal("wh-leased-40,wh-pending-40,wh-processed-14", await RemainingAsync(connectionString));
    }

    // El borde: «más de 15 días» es processed_at < cutoff; la que cae justo en el cutoff se queda.
    [Fact]
    public async Task ADeliveryProcessedExactlyAtTheCutoffStays()
    {
        // Host propio, fuera del pool: la prueba sustituye IClock, y la fábrica del pool guardaría ese reloj todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var now = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
        using var factory = FactoryAt(connectionString, now);
        _ = factory.Services;
        var cutoff = now.AddDays(-15);
        await SeedAsync(connectionString, "wh-before", cutoff.AddDays(-1), processedAt: cutoff.AddTicks(-10));
        await SeedAsync(connectionString, "wh-at-cutoff", cutoff.AddDays(-1), processedAt: cutoff);

        await WorkerOf(factory).DrainAsync(Ct);

        Assert.Equal("wh-at-cutoff", await RemainingAsync(connectionString));
    }

    // Con DateTimeOffset.UtcNow (2026) se borrarían las dos: sólo la de 2019 es más vieja que 15 días a la fecha del reloj inyectado.
    [Fact]
    public async Task ThePurgeUsesTheInjectedClock()
    {
        // Host propio, fuera del pool: la prueba sustituye IClock.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = FactoryAt(connectionString, new DateTimeOffset(2020, 1, 15, 0, 0, 0, TimeSpan.Zero));
        _ = factory.Services;
        await SeedAsync(connectionString, "wh-2020", new DateTimeOffset(2020, 1, 9, 0, 0, 0, TimeSpan.Zero),
            processedAt: new DateTimeOffset(2020, 1, 10, 0, 0, 0, TimeSpan.Zero));
        await SeedAsync(connectionString, "wh-2019", new DateTimeOffset(2019, 12, 19, 0, 0, 0, TimeSpan.Zero),
            processedAt: new DateTimeOffset(2019, 12, 20, 0, 0, 0, TimeSpan.Zero));

        await WorkerOf(factory).DrainAsync(Ct);

        Assert.Equal("wh-2020", await RemainingAsync(connectionString));
    }

    [Fact]
    public async Task MoreThanOneBatchIsDeletedInOnePass()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        var factory = lease.Factory;
        var now = NowOf(factory);
        // Más que un lote (1000), para que la pasada tenga que repetir.
        await ExecuteAsync(connectionString, """
            INSERT INTO shopify.webhook_deliveries (webhook_id, topic, shop_domain, api_version, payload, received_at, attempts, processed_at)
            SELECT 'bulk-' || g, 'orders/create', 'tienda.myshopify.com', '2025-01', '{}'::jsonb, @received, 1, @processed
            FROM generate_series(1, 1050) AS g
            """, ("received", now.AddDays(-21)), ("processed", now.AddDays(-20)));
        await SeedAsync(connectionString, "wh-pending", now.AddDays(-21), processedAt: null);

        await WorkerOf(factory).DrainAsync(Ct);

        Assert.Equal("wh-pending", await RemainingAsync(connectionString));
    }

    // Host propio con el reloj fijo y sin workers de fondo (los hosts del pool arrancan igual).
    private static QepApiFactory FactoryAt(string connectionString, DateTimeOffset now) =>
        new(connectionString, hostedServices: false)
        {
            ConfigureTestServices = services =>
            {
                services.RemoveAll<IClock>();
                services.AddSingleton<IClock>(new FixedClock(now));
            },
        };

    // IClock es scoped: se lee de un scope, como lo hace el worker.
    private static DateTimeOffset NowOf(QepApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;
    }

    private static ShopifyWebhookDeliveryPurgeWorker WorkerOf(QepApiFactory factory) =>
        ActivatorUtilities.CreateInstance<ShopifyWebhookDeliveryPurgeWorker>(factory.Services);

    private static Task SeedAsync(
        string connectionString, string webhookId, DateTimeOffset receivedAt, DateTimeOffset? processedAt, int attempts = 0, DateTimeOffset? leaseUntil = null) =>
        ExecuteAsync(connectionString, """
            INSERT INTO shopify.webhook_deliveries (webhook_id, topic, shop_domain, api_version, payload, received_at, attempts, lease_until, processed_at)
            VALUES (@id, 'orders/create', 'tienda.myshopify.com', '2025-01', '{}'::jsonb, @received, @attempts, @lease::timestamptz, @processed::timestamptz)
            """,
            ("id", webhookId), ("received", receivedAt), ("attempts", attempts),
            ("lease", (object?)leaseUntil ?? DBNull.Value), ("processed", (object?)processedAt ?? DBNull.Value));

    private static Task<string> RemainingAsync(string connectionString) =>
        ScalarAsync<string>(
            connectionString,
            "SELECT coalesce(string_agg(webhook_id, ',' ORDER BY webhook_id), '') FROM shopify.webhook_deliveries");

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }
}
