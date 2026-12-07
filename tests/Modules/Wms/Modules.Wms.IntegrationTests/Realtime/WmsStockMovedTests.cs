using System.Collections.Concurrent;
using System.Text.Json;
using BuildingBlocks.Application.Realtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;

namespace Modules.Wms.IntegrationTests.Realtime;

/// <summary>Spec 2026-12-07: <c>wmsStockMoved</c> sale del ledger real y de la unidad de trabajo real, después del commit y sólo al tópico
/// de la bodega del movimiento.</summary>
public sealed class WmsStockMovedTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Graba lo publicado a un tópico (sin hub), filtrando por evento: <c>wmsWarehouseTasksChanged</c> no cuenta.</summary>
    internal sealed class RecordingTopicPublisher : IRealtimePublisher
    {
        private readonly ConcurrentQueue<(string Topic, string Kind, JsonElement Payload)> _published = new();

        public IReadOnlyList<(string Topic, string Kind, JsonElement Payload)> StockMoved =>
            [.. _published.Where(value => value.Kind == WmsRealtimeEvents.StockMoved)];

        public Task PublishAsync(Guid tenantId, string topic, string kind, object payload, CancellationToken cancellationToken)
        {
            _published.Enqueue((topic, kind, JsonSerializer.SerializeToElement(payload, JsonSerializerOptions.Web)));
            return Task.CompletedTask;
        }
    }

    private static void RecordTopics(IServiceCollection services)
    {
        services.RemoveAll<IRealtimePublisher>();
        services.AddSingleton<RecordingTopicPublisher>();
        services.AddSingleton<IRealtimePublisher>(provider => provider.GetRequiredService<RecordingTopicPublisher>());
    }

    private static StockKey Received(LedgerSetup s, Guid location, Guid unit) =>
        new(s.OwnerId, location, s.VariantId, null, StockStatus.Received, unit);

    private static StockKey Loose(LedgerSetup s, Guid location) =>
        new(s.OwnerId, location, s.VariantId, null, StockStatus.Available);

    [Fact]
    public async Task PostingAPutawayStagesItsRouteAndThePlacaCode()
    {
        var (database, factory) = await OpenAsync(configureServices: RecordTopics);
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var spy = factory.Services.GetRequiredService<RecordingTopicPublisher>();
        var placa = await SeedHandlingUnitAsync(database, s, s.Receiving);
        await SeedBalanceAsync(database, s, Received(s, s.Receiving, placa), 5);
        var occurredAt = DateTimeOffset.UtcNow.AddMinutes(-1);

        var posting = await PostAsync(
            factory,
            Batch(s, new LedgerEntry(
                Received(s, s.Receiving, placa), Loose(s, s.BinA), 5, null, MovementReason.Putaway, null, occurredAt)));

        await Task.Delay(300, Ct);
        var notice = Assert.Single(spy.StockMoved);
        Assert.Equal(WmsRealtimeTopics.WarehouseOf(s.WarehouseId), notice.Topic);
        Assert.Equal(posting.MovementIds[0], notice.Payload.GetProperty("movementId").GetGuid());
        Assert.Equal("Putaway", notice.Payload.GetProperty("reason").GetString());
        Assert.Equal(s.Receiving, notice.Payload.GetProperty("fromLocationId").GetGuid());
        Assert.Equal(s.BinA, notice.Payload.GetProperty("toLocationId").GetGuid());
        Assert.Equal(HandlingUnit.CodeOf(placa), notice.Payload.GetProperty("handlingUnitCode").GetString());
        Assert.Equal(occurredAt, notice.Payload.GetProperty("occurredAt").GetDateTimeOffset());
    }
}
