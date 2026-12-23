using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Infrastructure.Workers;
using Qep.Testing;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

public sealed class BalanceChangePublisherTests
{
    private const string EventCount = "SELECT count(*) FROM platform.outbox_messages WHERE event_name = 'wms.balance.changed.v1'";

    [Fact]
    public async Task ThreeMovementsOfTheSameVariantProduceOneEvent()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await StockAsync(factory, s, s.BinA, 4);
        await StockAsync(factory, s, s.BinA, 3);
        await StockAsync(factory, s, s.BinA, 2);
        var publisher = factory.Services.GetRequiredService<BalanceChangePublisher>();

        var published = await publisher.PublishOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, published);
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.balance_change_queue"));
        Assert.Equal(1L, await ScalarAsync<long>(database, EventCount));
        using var payload = JsonDocument.Parse(
            await ScalarAsync<string>(database, "SELECT payload::text FROM platform.outbox_messages WHERE event_name = 'wms.balance.changed.v1'"));
        var body = payload.RootElement;
        Assert.Equal(9m, body.GetProperty("available").GetDecimal());
        Assert.Equal(9m, body.GetProperty("onHand").GetDecimal());
        Assert.Equal(0m, body.GetProperty("reserved").GetDecimal());
        Assert.Equal(s.TenantId, body.GetProperty("tenantId").GetGuid());
        Assert.Equal(s.OwnerId, body.GetProperty("ownerId").GetGuid());
        Assert.Equal(s.WarehouseId, body.GetProperty("warehouseId").GetGuid());
        Assert.Equal(s.VariantId, body.GetProperty("variantId").GetGuid());
        Assert.True(body.TryGetProperty("changedAt", out var changedAt) && changedAt.ValueKind == JsonValueKind.String);

        Assert.Equal(0, await publisher.PublishOnceAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1L, await ScalarAsync<long>(database, EventCount));
    }

    // Tarjeta 623: la clave de una empresa en eliminación sale de la cola sin publicarse; la de las demás se publica igual.
    [Fact]
    public async Task ATenantBeingDeletedPublishesNoBalanceAndTheOthersDo()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await StockAsync(factory, s, s.BinA, 4);
        var other = Guid.Parse(OtherTenantId);
        await SeedTenantAsync(factory, OtherTenantId);
        await ExecuteAsync(
            database,
            "INSERT INTO wms.balance_change_queue (tenant_id, owner_id, warehouse_id, variant_id) VALUES (@t, @o, @w, @v)",
            ("t", other),
            ("o", Guid.CreateVersion7()),
            ("w", Guid.CreateVersion7()),
            ("v", Guid.CreateVersion7()));
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, s.TenantId, completed: true);
        var publisher = factory.Services.GetRequiredService<BalanceChangePublisher>();

        // Cuenta claves sacadas, no eventos: el ciclo lo compara con el tamaño del lote para saber si queda más.
        Assert.Equal(2, await publisher.PublishOnceAsync(TestContext.Current.CancellationToken));

        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.balance_change_queue"));
        Assert.Equal(1L, await ScalarAsync<long>(database, EventCount));
        Assert.Equal(1L, await ScalarAsync<long>(database, EventCount + " AND payload->>'tenantId' = @t", ("t", OtherTenantId)));
    }

    [Fact]
    public async Task AKeyChangedAgainAfterPublishingIsPublishedAgainWithTheNewBalance()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await StockAsync(factory, s, s.BinA, 5);
        var publisher = factory.Services.GetRequiredService<BalanceChangePublisher>();
        await publisher.PublishOnceAsync(TestContext.Current.CancellationToken);
        await PostAsync(factory, Batch(s, Entry(s, s.BinA, StockStatus.Available, s.Supplier, StockStatus.Available, 2)));

        Assert.Equal(1, await publisher.PublishOnceAsync(TestContext.Current.CancellationToken));

        var available = await ScalarAsync<decimal>(
            database,
            "SELECT (payload->>'available')::numeric FROM platform.outbox_messages WHERE event_name = 'wms.balance.changed.v1' ORDER BY occurred_at DESC, id DESC LIMIT 1");
        Assert.Equal(3m, available);
    }
}
