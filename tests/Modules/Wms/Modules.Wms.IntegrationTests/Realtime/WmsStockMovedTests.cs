using System.Collections.Concurrent;
using System.Text.Json;
using BuildingBlocks.Application;
using BuildingBlocks.Application.Realtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Wms.Application;
using Microsoft.AspNetCore.SignalR.Client;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Infrastructure.Persistence;
using static Modules.Wms.IntegrationTests.Realtime.WmsRealtimeHarness;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Realtime;

// Host propio en todas: usa el hub o la presencia.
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

    private static readonly Guid TenantGuid = Guid.Parse(TenantId);

    /// <summary>Como <see cref="RecordingTopicPublisher"/>, pero el aviso de movimientos falla: lo demás se graba y pasa.</summary>
    internal sealed class StockMovedFailingPublisher : IRealtimePublisher
    {
        public Task PublishAsync(Guid tenantId, string topic, string kind, object payload, CancellationToken cancellationToken) =>
            kind == WmsRealtimeEvents.StockMoved ? throw new InvalidOperationException("pg_notify failed") : Task.CompletedTask;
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

    [Fact]
    public async Task PickAndInternalMoveEachPublishOneEventWithTheirRoute()
    {
        var (database, factory) = await OpenAsync(configureServices: RecordTopics);
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        var spy = factory.Services.GetRequiredService<RecordingTopicPublisher>();
        await StockAsync(factory, s, s.BinA, 10);
        await Task.Delay(300, Ct);
        var before = spy.StockMoved.Count;

        var move = await PostAsync(
            factory, Batch(s, Entry(s, s.BinA, StockStatus.Available, destination, StockStatus.Available, 4, MovementReason.InternalMove)));
        var pick = await PostAsync(
            factory, Batch(s, Entry(s, destination, StockStatus.Available, s.BinA, StockStatus.Available, 2, MovementReason.Pick)));

        await Task.Delay(300, Ct);
        var notices = spy.StockMoved.Skip(before).ToList();
        Assert.Equal(2, notices.Count);
        Assert.All(notices, notice =>
        {
            Assert.Equal(WmsRealtimeTopics.WarehouseOf(s.WarehouseId), notice.Topic);
            Assert.Equal(JsonValueKind.Null, notice.Payload.GetProperty("handlingUnitCode").ValueKind);
        });
        var byMovement = notices.ToDictionary(notice => notice.Payload.GetProperty("movementId").GetGuid());
        var moved = byMovement[move.MovementIds[0]].Payload;
        Assert.Equal(("InternalMove", s.BinA, destination), (
            moved.GetProperty("reason").GetString(), moved.GetProperty("fromLocationId").GetGuid(), moved.GetProperty("toLocationId").GetGuid()));
        var picked = byMovement[pick.MovementIds[0]].Payload;
        Assert.Equal(("Pick", destination, s.BinA), (
            picked.GetProperty("reason").GetString(), picked.GetProperty("fromLocationId").GetGuid(), picked.GetProperty("toLocationId").GetGuid()));
    }

    [Fact]
    public async Task PostingWithoutSavingPublishesNothing()
    {
        var (database, factory) = await OpenAsync(configureServices: RecordTopics);
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        var spy = factory.Services.GetRequiredService<RecordingTopicPublisher>();
        await SeedBalanceAsync(database, s, Loose(s, s.BinA), 5);
        await using var scope = factory.Services.CreateAsyncScope();
        var unitOfWork = (WmsUnitOfWork)scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        var ledger = scope.ServiceProvider.GetRequiredService<IInventoryLedger>();

        await using (await unitOfWork.BeginTransactionAsync(Ct))
        {
            await ledger.PostAsync(
                Batch(s, Entry(s, s.BinA, StockStatus.Available, destination, StockStatus.Available, 2, MovementReason.InternalMove)), Ct);
            Assert.True(unitOfWork.HasPendingStockMoved);
            // Se dispone sin guardar: la transacción se deshace.
        }

        Assert.False(unitOfWork.HasPendingStockMoved);
        await unitOfWork.SaveChangesAsync(Ct);
        await Task.Delay(300, Ct);
        Assert.Empty(spy.StockMoved);
    }

    [Fact]
    public async Task AFailedSaveAfterPostingPublishesNothingAndEmptiesTheBuffer()
    {
        var (database, factory) = await OpenAsync(configureServices: RecordTopics);
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        var (worker, workerClient) = await SeedOperatorAsync(factory);
        using var _w = workerClient;
        var spy = factory.Services.GetRequiredService<RecordingTopicPublisher>();
        await SeedBalanceAsync(database, s, Loose(s, s.BinA), 5);
        var task = await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination, 1)]));
        await using var scope = factory.Services.CreateAsyncScope();
        var unitOfWork = (WmsUnitOfWork)scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        var ledger = scope.ServiceProvider.GetRequiredService<IInventoryLedger>();

        await using (await unitOfWork.BeginTransactionAsync(Ct))
        {
            await ledger.PostAsync(
                Batch(s, Entry(s, s.BinA, StockStatus.Available, destination, StockStatus.Available, 2, MovementReason.InternalMove)), Ct);
            var loaded = await scope.ServiceProvider.GetRequiredService<IWarehouseTaskRepository>().GetAsync(s.TenantId, task.Id, Ct);
            Assert.NotNull(loaded);
            loaded.Assign(worker, Guid.CreateVersion7(), null, DateTimeOffset.UtcNow);
            await ExecuteAsync(database, "UPDATE wms.tasks SET version = version + 1 WHERE id = @id", ("id", task.Id));
            Assert.True(unitOfWork.HasPendingStockMoved);

            await Assert.ThrowsAsync<RequestConcurrencyException>(() => unitOfWork.SaveChangesAsync(Ct));

            Assert.False(unitOfWork.HasPendingStockMoved);
        }

        await Task.Delay(300, Ct);
        Assert.Empty(spy.StockMoved);
    }

    [Fact]
    public async Task InitialLoadPublishesNoStockMoved()
    {
        var (database, factory) = await OpenAsync(configureServices: RecordTopics);
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var spy = factory.Services.GetRequiredService<RecordingTopicPublisher>();
        var bins = new[] { s.BinA, await CreateDestinationAsync(s), await CreateDestinationAsync(s, "C-01-01") };

        await PostAsync(
            factory,
            Batch(s, [.. bins.Select(bin => Entry(s, s.Adjustment, StockStatus.Available, bin, StockStatus.Available, 3, MovementReason.InitialLoad))]));

        await Task.Delay(300, Ct);
        Assert.Empty(spy.StockMoved);
        Assert.Equal(
            3L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements WHERE reason = 'InitialLoad'"));
    }

    [Fact]
    public async Task ConfirmingAMoveTaskReachesOnlyItsWarehouseTopic()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        var other = await CreateWarehouseAsync(s.Manager, "MED");
        await StockAsync(factory, s, s.BinA, 10);
        var (_, workerClient) = await SeedOperatorAsync(factory);
        using var _w = workerClient;
        await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination, 4)]));
        var claimed = await ReadAsync<TaskDto>(await NextRawAsync(workerClient, s.WarehouseId));

        var (own, ownReceived) = await StartAsync(factory, TenantId, SubjectId);
        await using var _o = own;
        await own.InvokeAsync("Subscribe", WmsRealtimeTopics.WarehouseOf(s.WarehouseId), Ct);
        await WaitUntilDeliveredToTopicAsync(factory, TenantGuid, s.WarehouseId, ownReceived);
        var (foreign, foreignReceived) = await StartAsync(factory, TenantId, SubjectId);
        await using var _f = foreign;
        await foreign.InvokeAsync("Subscribe", WmsRealtimeTopics.WarehouseOf(other.Id), Ct);
        await WaitUntilDeliveredToTopicAsync(factory, TenantGuid, other.Id, foreignReceived);

        await ConfirmAsync(workerClient, claimed, 4);

        var movementId = await ScalarAsync<Guid>(database, "SELECT id FROM wms.stock_movements WHERE reason = 'InternalMove'");
        await ownReceived.WaitForStockMovedAsync(movementId);
        var notice = Assert.Single(ownReceived.StockMoved(), entry => entry.MovementId == movementId);
        Assert.Equal(("InternalMove", s.BinA, destination), (notice.Reason, notice.FromLocationId, notice.ToLocationId));
        await Task.Delay(1000, Ct);
        Assert.Empty(foreignReceived.StockMoved());
    }

    [Fact]
    public async Task AFailingPublisherNeverFailsTheMove()
    {
        var (database, factory) = await OpenAsync(configureServices: services =>
        {
            services.RemoveAll<IRealtimePublisher>();
            services.AddSingleton<IRealtimePublisher, StockMovedFailingPublisher>();
        });
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        await SeedBalanceAsync(database, s, Loose(s, s.BinA), 5);

        var posting = await PostAsync(
            factory, Batch(s, Entry(s, s.BinA, StockStatus.Available, destination, StockStatus.Available, 2, MovementReason.InternalMove)));

        Assert.Equal(
            1L,
            await ScalarAsync<long>(
                database, "SELECT count(*) FROM wms.stock_movements WHERE id = @id", ("id", posting.MovementIds[0])));
    }
}
