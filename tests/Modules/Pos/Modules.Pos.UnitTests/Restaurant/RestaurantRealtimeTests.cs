using System.Text.Json;
using BuildingBlocks.Application.Realtime;
using BuildingBlocks.Domain.Pricing;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using Modules.Pos.Infrastructure.Realtime;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Pos.UnitTests.Restaurant;

/// <summary>Spec 909, «Tiempo real»: qué avisa cada acción, qué viaja en el aviso y quién puede escuchar.</summary>
public sealed class RestaurantRealtimeTests
{
    private const string Floor = "floor";
    private const string Kitchen = "kitchen";

    private readonly RestaurantWorld _world = new();
    private readonly PosProductRef _burger;
    private readonly PosProductRef _lemonade;

    public RestaurantRealtimeTests()
    {
        _burger = _world.Products.Add("HAM-1", "Hamburguesa", 18_500m, 8, tenantId: _world.TenantId);
        _lemonade = _world.Products.Add("LIM-1", "Limonada", 6_000m, 8, tenantId: _world.TenantId);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CheckItemInput Input(bool skipsKitchen) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), "PLT-1", "Plato", 1m, 6_000m, 8, null, skipsKitchen);

    /// <summary>Una cuenta abierta en la Mesa 1 con un plato de cocina y otro que no pasa por ella.</summary>
    private (TableCheck Check, CheckItem Cooked, CheckItem Skipping) Sent()
    {
        var floor = _world.Floors.Stored.SingleOrDefault() ?? _world.SeedFloor();
        var check = _world.NewCheck(floor.Tables[0]);
        _world.Checks.Stored.Add(check);
        var round = check.SendRound(
            new KitchenRoundId(Guid.CreateVersion7()), [Input(false), Input(true)], "COP", PriceRounding.LegacyFor("COP"),
            new MemberId(_world.WaiterId), "Laura Gómez", RestaurantWorld.Now);
        return (check, round.Items[0], round.Items[1]);
    }

    private TableCheck Empty(int table)
    {
        var floor = _world.Floors.Stored.SingleOrDefault() ?? _world.SeedFloor();
        var check = _world.NewCheck(floor.Tables[table]);
        _world.Checks.Stored.Add(check);
        return check;
    }

    private Task<KitchenRoundSending> SendAsync(Guid checkId, Guid roundId, Guid variantId) =>
        new SendKitchenRoundHandler(
                _world.Checks, _world.UnitOfWork, _world.Audit, _world.Realtime, _world.Waiters, _world.Members,
                _world.Products, _world.Settings, _world.Categories, _world.DefaultCurrency, _world.PriceRounding,
                _world.Context(RestaurantPermissions.TableServe), _world.Clock,
                _world.Details(RestaurantPermissions.TableServe), new SendKitchenRoundValidator())
            .HandleAsync(new SendKitchenRoundCommand(
                _world.TenantId, checkId, roundId, [new KitchenRoundItemRequest(variantId, 1m, null)]), Ct);

    private Task<TableCheckDetailDto> CancelAsync(Guid itemId) =>
        new CancelCheckItemHandler(
                _world.Checks, _world.UnitOfWork, _world.Audit, _world.Realtime, _world.Members,
                _world.Context(RestaurantPermissions.ItemCancel), _world.Clock,
                _world.Details(RestaurantPermissions.ItemCancel), new CancelCheckItemValidator())
            .HandleAsync(new CancelCheckItemCommand(_world.TenantId, itemId, "cambió"), Ct);

    private Task<KitchenTicketDto> ReadyAsync(Guid itemId) =>
        new MarkCheckItemReadyHandler(
                _world.Checks, _world.Floors, _world.UnitOfWork, _world.Audit, _world.CheckItemEvents, _world.Realtime, _world.Members,
                _world.Context(RestaurantPermissions.KitchenOperate), _world.Clock, _world.TenantClock)
            .HandleAsync(new MarkCheckItemReadyCommand(_world.TenantId, itemId), Ct);

    private Task<TableCheckDetailDto> ServedAsync(Guid itemId) =>
        new MarkCheckItemServedHandler(
                _world.Checks, _world.UnitOfWork, _world.Audit, _world.Realtime, _world.Members,
                _world.Context(RestaurantPermissions.TableServe), _world.Clock,
                _world.Details(RestaurantPermissions.TableServe))
            .HandleAsync(new MarkCheckItemServedCommand(_world.TenantId, itemId), Ct);

    private Task<TableCheckOpening> OpenAsync(Guid checkId, Guid tableId) =>
        new OpenTableCheckHandler(
                _world.Floors, _world.Checks, _world.UnitOfWork, _world.Audit, _world.Realtime, _world.Waiters, _world.Members,
                _world.Context(RestaurantPermissions.TableServe), _world.Clock, _world.TenantClock,
                new OpenTableCheckValidator())
            .HandleAsync(new OpenTableCheckCommand(_world.TenantId, checkId, tableId, 2), Ct);

    private Task<TableCheckDto> MoveAsync(Guid checkId, Guid tableId) =>
        new MoveTableCheckHandler(
                _world.Floors, _world.Checks, _world.UnitOfWork, _world.Audit, _world.Realtime, _world.Members,
                _world.Context(RestaurantPermissions.TableServe), _world.Clock, _world.TenantClock,
                new MoveTableCheckValidator())
            .HandleAsync(new MoveTableCheckCommand(_world.TenantId, checkId, tableId), Ct);

    private Task<TableCheckDto> ReleaseAsync(Guid checkId) =>
        new ReleaseTableCheckHandler(
                _world.Checks, _world.UnitOfWork, _world.Audit, _world.Realtime, _world.Members,
                _world.Context(RestaurantPermissions.TableServe), _world.Clock, _world.TenantClock)
            .HandleAsync(new ReleaseTableCheckCommand(_world.TenantId, checkId), Ct);

    private Task<TableCheckDto> RequestBillAsync(Guid checkId) =>
        new RequestTableCheckBillHandler(
                _world.Checks, _world.UnitOfWork, _world.Audit, _world.Realtime, _world.Members,
                _world.Context(RestaurantPermissions.TableServe), _world.Clock, _world.TenantClock)
            .HandleAsync(new RequestTableCheckBillCommand(_world.TenantId, checkId), Ct);

    /// <summary>Una cuenta con su plato entregado y la caja abierta: el cobro, ya listo para repetirse.</summary>
    private (TableCheck Check, ChargeTableCheckCommand Command) Chargeable()
    {
        var session = _world.OpenRegister();
        var check = Empty(0);
        var item = check.SendRound(
            new KitchenRoundId(Guid.CreateVersion7()), [Input(false)], "COP", PriceRounding.LegacyFor("COP"),
            new MemberId(_world.WaiterId), "Laura Gómez", RestaurantWorld.Now).Items[0];
        check.MarkItemServed(item.Id, new MemberId(_world.WaiterId), RestaurantWorld.Now);
        return (check, new ChargeTableCheckCommand(
            _world.TenantId, check.Id.Value, Guid.CreateVersion7(), session.Id.Value, 6_000m, 0m,
            [new("Card", 6_000m, null, null)]));
    }

    private Task<PosSaleCreation> ChargeAsync(ChargeTableCheckCommand command) =>
        new ChargeTableCheckHandler(
                _world.Checkout(PosPermissions.SaleCreate), _world.Checks, _world.Costs, _world.Audit, _world.Realtime,
                _world.Members, _world.Modules, _world.Context(PosPermissions.SaleCreate), new ChargeTableCheckValidator())
            .HandleAsync(command, Ct);

    private Task<FloorDto> SaveLayoutAsync(string firstTableName)
    {
        var floor = _world.Floors.Stored.Single();
        var tables = floor.Tables
            .Select((table, index) => new DiningTableRequest(
                table.Id, index == 0 ? firstTableName : table.Name, table.Seats, table.Shape.ToString(), table.X, table.Z,
                table.WidthM, table.DepthM, table.RotationDeg))
            .ToList();
        return new ReplaceFloorLayoutHandler(
                _world.Floors, _world.Checks, _world.UnitOfWork, _world.Audit, _world.Realtime,
                _world.Context(RestaurantPermissions.LayoutManage), _world.Clock, _world.TenantClock,
                new ReplaceFloorLayoutValidator())
            .HandleAsync(new ReplaceFloorLayoutCommand(
                _world.TenantId, floor.Version, new FloorLayoutRequest(floor.WidthM, floor.LengthM, [], tables, [])), Ct);
    }

    private Task<RestaurantSettingsDto> SaveSettingsAsync()
    {
        var category = Guid.CreateVersion7();
        _world.Categories.Categories.Add((_world.TenantId, new PosCategoryRef(category, "Bebidas", null, 0, null)));
        return new UpdateRestaurantSettingsHandler(
                _world.Settings, _world.Categories, _world.UnitOfWork, _world.Audit,
                _world.Context(RestaurantPermissions.LayoutManage), _world.Clock, new UpdateRestaurantSettingsValidator())
            .HandleAsync(new UpdateRestaurantSettingsCommand(_world.TenantId, [category]), Ct);
    }

    /// <summary>Prepara la acción y devuelve cómo correrla y el <c>checkId</c> que debe viajar.</summary>
    private (Func<Task> Act, Guid? CheckId) Arrange(string action)
    {
        switch (action)
        {
            case "send":
                var sending = Empty(0);
                return (() => SendAsync(sending.Id.Value, Guid.CreateVersion7(), _burger.VariantId), sending.Id.Value);
            case "cancel":
                var cancelled = Sent();
                return (() => CancelAsync(cancelled.Cooked.Id.Value), cancelled.Check.Id.Value);
            case "ready":
                var ready = Sent();
                return (() => ReadyAsync(ready.Cooked.Id.Value), ready.Check.Id.Value);
            case "served":
                var served = Sent();
                return (() => ServedAsync(served.Cooked.Id.Value), served.Check.Id.Value);
            case "open":
                var floor = _world.SeedFloor();
                var checkId = Guid.CreateVersion7();
                return (() => OpenAsync(checkId, floor.Tables[0].Id), checkId);
            case "release":
                var released = Empty(0);
                return (() => ReleaseAsync(released.Id.Value), released.Id.Value);
            case "charge":
                var charged = Chargeable();
                return (() => ChargeAsync(charged.Command), charged.Check.Id.Value);
            case "chargePart":
                var session = _world.OpenRegister();
                var partly = Empty(0);
                var halved = partly.SendRound(
                    new KitchenRoundId(Guid.CreateVersion7()), [Input(false) with { Quantity = 2m }], "COP",
                    PriceRounding.LegacyFor("COP"), new MemberId(_world.WaiterId), "Laura Gómez", RestaurantWorld.Now).Items[0];
                partly.MarkItemServed(halved.Id, new MemberId(_world.WaiterId), RestaurantWorld.Now);
                return (
                    () => ChargeAsync(new ChargeTableCheckCommand(
                        _world.TenantId, partly.Id.Value, Guid.CreateVersion7(), session.Id.Value, 6_000m, 0m,
                        [new("Card", 6_000m, null, null)], Items: [new ChargeItemRequest(halved.Id.Value, 1m)])),
                    partly.Id.Value);
            case "requestBill":
                var requested = Empty(0);
                return (() => RequestBillAsync(requested.Id.Value), requested.Id.Value);
            case "move":
                var moved = Sent().Check;
                return (() => MoveAsync(moved.Id.Value, _world.Floors.Stored[0].Tables[1].Id), moved.Id.Value);
            case "moveEmpty":
                var empty = Empty(0);
                return (() => MoveAsync(empty.Id.Value, _world.Floors.Stored[0].Tables[1].Id), empty.Id.Value);
            case "moveCancelled":
                // Sin platos que sumar, pero la cocina sigue mostrando el cancelado.
                var emptied = Sent();
                foreach (var item in new[] { emptied.Cooked, emptied.Skipping })
                {
                    emptied.Check.CancelItem(item.Id, "cambió", new MemberId(_world.WaiterId), RestaurantWorld.Now);
                }

                return (() => MoveAsync(emptied.Check.Id.Value, _world.Floors.Stored[0].Tables[1].Id), emptied.Check.Id.Value);
            case "moveSkipping":
                var drink = Empty(0);
                drink.SendRound(
                    new KitchenRoundId(Guid.CreateVersion7()), [Input(true)], "COP", PriceRounding.LegacyFor("COP"),
                    new MemberId(_world.WaiterId), "Laura Gómez", RestaurantWorld.Now);
                return (() => MoveAsync(drink.Id.Value, _world.Floors.Stored[0].Tables[1].Id), drink.Id.Value);
            case "layout":
                _world.SeedFloor();
                return (() => SaveLayoutAsync("Ventana"), null);
            default:
                _world.SeedFloor();
                return (SaveSettingsAsync, null);
        }
    }

    private IEnumerable<(string Topic, Guid? CheckId)> Notices() =>
        _world.Realtime.Notices.Select(notice => (notice.Topic, notice.CheckId));

    [Theory]
    [InlineData("send", new[] { Floor, Kitchen })]
    [InlineData("cancel", new[] { Floor, Kitchen })]
    [InlineData("served", new[] { Floor, Kitchen })]
    [InlineData("ready", new[] { Floor, Kitchen })]
    [InlineData("open", new[] { Floor })]
    [InlineData("release", new[] { Floor })]
    [InlineData("move", new[] { Floor, Kitchen })]
    [InlineData("moveEmpty", new[] { Floor })]
    [InlineData("moveCancelled", new[] { Floor, Kitchen })]
    [InlineData("moveSkipping", new[] { Floor })]
    [InlineData("layout", new[] { Floor, Kitchen })]
    [InlineData("charge", new[] { Floor })]
    [InlineData("chargePart", new[] { Floor })]
    [InlineData("requestBill", new[] { Floor })]
    [InlineData("settings", new string[0])]
    public async Task EachActionTellsItsTopics(string action, string[] topics)
    {
        var (act, checkId) = Arrange(action);
        var commits = _world.UnitOfWork.Commits;

        await act();

        Assert.Equal(topics.Select(topic => (topic, checkId)), Notices());
        Assert.All(
            _world.Realtime.Notices,
            notice => Assert.Equal((commits + 1, false), (notice.Commits, notice.InTransaction)));
    }

    // Spec 913: anular una venta de una cuenta abierta cambia lo que el salón muestra por pagar.
    [Fact]
    public async Task VoidingASaleOfAnOpenCheckTellsTheFloor()
    {
        var (check, command) = Chargeable();
        var item = check.SendRound(
            new KitchenRoundId(Guid.CreateVersion7()), [Input(false)], "COP", PriceRounding.LegacyFor("COP"),
            new MemberId(_world.WaiterId), "Laura Gómez", RestaurantWorld.Now).Items[0];
        check.MarkItemServed(item.Id, new MemberId(_world.WaiterId), RestaurantWorld.Now);
        var sale = await ChargeAsync(command with { Items = [new(check.ActiveItems()[0].Id.Value, 1m)] });
        _world.Realtime.Notices.Clear();

        await new VoidPosSaleHandler(
                _world.Sales, _world.Sessions, _world.Checks, _world.UnitOfWork, _world.Audit, _world.SaleEvents,
                _world.Realtime, _world.Waiters, _world.Members, _world.Context(PosPermissions.SaleVoid), _world.Clock,
                _world.TenantClock, new VoidPosSaleValidator())
            .HandleAsync(new VoidPosSaleCommand(_world.TenantId, sale.Sale.Id, "Se cobró mal"), Ct);

        Assert.Equal([(Floor, check.Id.Value)], Notices().Select(notice => (notice.Topic, notice.CheckId!.Value)));
    }

    [Fact]
    public async Task ItemsThatSkipTheKitchenOnlyTellTheFloor()
    {
        var drinks = Guid.CreateVersion7();
        _world.Categories.Categories.Add((_world.TenantId, new PosCategoryRef(drinks, "Bebidas", null, 0, null)));
        _world.Products.Replace(_lemonade with { CategoryId = drinks });
        var settings = RestaurantSettings.CreateDefault(_world.TenantId);
        settings.Replace([drinks], RestaurantWorld.Now);
        _world.Settings.Stored.Add(settings);
        var (check, _, skipping) = Sent();

        await SendAsync(check.Id.Value, Guid.CreateVersion7(), _lemonade.VariantId);
        await ServedAsync(skipping.Id.Value);
        await CancelAsync(skipping.Id.Value);

        Assert.Equal(Enumerable.Repeat((Floor, (Guid?)check.Id.Value), 3), Notices());
    }

    [Fact]
    public async Task WhatChangesNothingTellsNobody()
    {
        var (check, cooked, skipping) = Sent();
        var stillReady = check.SendRound(
            new KitchenRoundId(Guid.CreateVersion7()), [Input(false)], "COP", PriceRounding.LegacyFor("COP"),
            new MemberId(_world.WaiterId), "Laura Gómez", RestaurantWorld.Now).Items[0];
        var roundId = Guid.CreateVersion7();
        var openedId = Guid.CreateVersion7();
        var secondTable = _world.Floors.Stored[0].Tables[1].Id;
        var released = Empty(1);
        var (charged, chargeCommand) = Chargeable();
        await ChargeAsync(chargeCommand);
        await SendAsync(check.Id.Value, roundId, _burger.VariantId);
        // Después de enviar: otra comanda quita la marca.
        await RequestBillAsync(check.Id.Value);
        await ReadyAsync(cooked.Id.Value);
        await ServedAsync(cooked.Id.Value);
        await ReadyAsync(stillReady.Id.Value);
        await ReleaseAsync(released.Id.Value);
        await OpenAsync(openedId, secondTable);
        // La repetición de la apertura la reconoce el repositorio: lo abierto ya está guardado.
        _world.Checks.Stored.Add(_world.Checks.Added.Single());
        _world.Realtime.Notices.Clear();

        await SendAsync(check.Id.Value, roundId, _burger.VariantId);
        await OpenAsync(openedId, secondTable);
        await MoveAsync(check.Id.Value, check.TableId);
        await ReleaseAsync(released.Id.Value);
        await ServedAsync(cooked.Id.Value);
        await ReadyAsync(stillReady.Id.Value);
        // Reintento de «listo» sobre lo ya entregado que sí pasó por listo.
        await ReadyAsync(cooked.Id.Value);
        await RequestBillAsync(check.Id.Value);
        await ChargeAsync(chargeCommand);
        await SaveLayoutAsync("Mesa 1");
        await Assert.ThrowsAsync<PosDomainException>(() => ReleaseAsync(check.Id.Value));
        await Assert.ThrowsAsync<PosDomainException>(() => ReadyAsync(skipping.Id.Value));

        Assert.Empty(_world.Realtime.Notices);
    }

    private sealed class RecordingPublisher : IRealtimePublisher
    {
        public List<(Guid TenantId, string Topic, string Kind, string Payload)> Published { get; } = [];

        public Task PublishAsync(Guid tenantId, string topic, string kind, object payload, CancellationToken cancellationToken)
        {
            Published.Add((tenantId, topic, kind, JsonSerializer.Serialize(payload)));
            return Task.CompletedTask;
        }
    }

    private sealed class BrokenPublisher : IRealtimePublisher
    {
        public Task PublishAsync(Guid tenantId, string topic, string kind, object payload, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("pg_notify failed");
    }

    private static RestaurantRealtimeNotifier Notifier(IRealtimePublisher publisher) =>
        new(publisher, NullLogger<RestaurantRealtimeNotifier>.Instance);

    [Fact]
    public async Task TheNoticeCarriesOnlyTheCheckId()
    {
        var publisher = new RecordingPublisher();
        var tenantId = Guid.CreateVersion7();
        var checkId = Guid.CreateVersion7();

        await Notifier(publisher).FloorChangedAsync(tenantId, checkId);
        await Notifier(publisher).KitchenChangedAsync(tenantId, null);

        Assert.Equal(
            [
                (tenantId, "restaurant:floor", "restaurantFloorChanged", $$"""{"checkId":"{{checkId}}"}"""),
                (tenantId, "restaurant:kitchen", "restaurantKitchenChanged", """{"checkId":null}"""),
            ],
            publisher.Published);
    }

    [Fact]
    public async Task ABrokenPublisherDoesNotThrow()
    {
        var notifier = Notifier(new BrokenPublisher());

        await notifier.FloorChangedAsync(Guid.CreateVersion7(), null);
        await notifier.KitchenChangedAsync(Guid.CreateVersion7(), null);
    }

    private sealed class FakeModules(IReadOnlyCollection<TenantModuleKey>? stored) : ITenantModules
    {
        public Task<TenantModuleSet?> FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(stored is null ? null : TenantModuleSet.FromStored(stored));
    }

    private sealed class FakeMemberPermissions(Guid tenantId, Guid memberId, string permission) : IPosMemberPermissions
    {
        public Task<bool> HasAsync(Guid tenant, Guid member, string wanted, CancellationToken cancellationToken) =>
            Task.FromResult(tenant == tenantId && member == memberId && wanted == permission);
    }

    private Task<bool> CanSubscribeAsync(string topic, string permission, IReadOnlyCollection<TenantModuleKey>? modules) =>
        new RestaurantRealtimeAccess(
                new FakeModules(modules), new FakeMemberPermissions(_world.TenantId, _world.WaiterId, permission))
            .CanSubscribeAsync(_world.TenantId, _world.WaiterId, topic, Ct);

    private static IReadOnlyCollection<TenantModuleKey> AllModules => TenantModuleKeys.All;

    [Theory]
    [InlineData("restaurant:floor", RestaurantPermissions.TableRead, true)]
    [InlineData("restaurant:floor", RestaurantPermissions.KitchenOperate, false)]
    [InlineData("restaurant:kitchen", RestaurantPermissions.KitchenOperate, true)]
    [InlineData("restaurant:kitchen", RestaurantPermissions.TableRead, false)]
    public async Task EachTopicNeedsItsPermission(string topic, string permission, bool allowed) =>
        Assert.Equal(allowed, await CanSubscribeAsync(topic, permission, AllModules));

    [Fact]
    public async Task WithTheCapabilityOffItIsForbidden()
    {
        var withoutRestaurant = AllModules.Where(key => key != TenantModuleKeys.Restaurant).ToArray();
        var withoutPos = AllModules.Where(key => key != TenantModuleKeys.Pos).ToArray();

        Assert.False(await CanSubscribeAsync("restaurant:floor", RestaurantPermissions.TableRead, withoutRestaurant));
        Assert.False(await CanSubscribeAsync("restaurant:floor", RestaurantPermissions.TableRead, withoutPos));
    }

    [Fact]
    public async Task ATenantWithoutARowIsNotDeniedByModule() =>
        Assert.True(await CanSubscribeAsync("restaurant:floor", RestaurantPermissions.TableRead, modules: null));

    [Theory]
    [InlineData("restaurant")]
    [InlineData("restaurant:")]
    [InlineData("restaurant:Floor")]
    [InlineData("restaurant:floor:x")]
    [InlineData("wms:floor")]
    public async Task AnotherTopicIsForbidden(string topic) =>
        Assert.False(await CanSubscribeAsync(topic, RestaurantPermissions.TableRead, AllModules));
}
