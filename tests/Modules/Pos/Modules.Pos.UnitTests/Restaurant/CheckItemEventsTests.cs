using System.Text.Json;
using BuildingBlocks.Domain.Pricing;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using Modules.Pos.Infrastructure.Persistence;
using Modules.Pos.Infrastructure.Persistence.Restaurant;

namespace Modules.Pos.UnitTests.Restaurant;

/// <summary>Spec 982: <c>pos.check-item.ready.v1</c> sale al marcar listo, con el mesero que envió la comanda de ese plato.</summary>
public sealed class CheckItemEventsTests
{
    private readonly RestaurantWorld _world = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CheckItemInput Item(string name, bool skipsKitchen = false) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), "PLT-1", name, 1m, 18_500m, 8, null, skipsKitchen);

    private TableCheck OpenCheck()
    {
        var floor = _world.SeedFloor();
        var check = _world.NewCheck(floor.Tables[0]);
        _world.Checks.Stored.Add(check);
        return check;
    }

    private static KitchenRound Send(TableCheck check, Guid waiter, params CheckItemInput[] items) =>
        check.SendRound(
            new KitchenRoundId(Guid.CreateVersion7()), items, "COP", PriceRounding.LegacyFor("COP"), new MemberId(waiter),
            "Mesero", RestaurantWorld.Now);

    private Task<KitchenTicketDto> ReadyAsync(CheckItem item) =>
        new MarkCheckItemReadyHandler(
                _world.Checks, _world.Floors, _world.UnitOfWork, _world.Audit, _world.CheckItemEvents, _world.Realtime,
                _world.Members, _world.Context(RestaurantPermissions.KitchenOperate), _world.Clock, _world.TenantClock)
            .HandleAsync(new MarkCheckItemReadyCommand(_world.TenantId, item.Id.Value), Ct);

    [Fact]
    public async Task MarkingReadyTellsWhoSentTheRound()
    {
        var check = OpenCheck();
        var andres = Guid.CreateVersion7();
        var first = Send(check, _world.WaiterId, Item("Hamburguesa"));
        var second = Send(check, andres, Item("Sopa"));

        await ReadyAsync(first.Items[0]);
        await ReadyAsync(second.Items[0]);

        Assert.Equal(
            [
                new CheckItemReadyEvent(
                    _world.TenantId, check.Id.Value, first.Items[0].Id.Value, _world.WaiterId, RestaurantWorld.Now),
                new CheckItemReadyEvent(
                    _world.TenantId, check.Id.Value, second.Items[0].Id.Value, andres, RestaurantWorld.Now),
            ],
            _world.CheckItemEvents.Ready);
    }

    [Fact]
    public async Task MarkingReadyTwicePublishesOnce()
    {
        var check = OpenCheck();
        var item = Send(check, _world.WaiterId, Item("Hamburguesa")).Items[0];

        await ReadyAsync(item);
        await ReadyAsync(item);
        check.MarkItemServed(item.Id, new MemberId(_world.WaiterId), RestaurantWorld.Now);
        await ReadyAsync(item);

        Assert.Single(_world.CheckItemEvents.Ready);
    }

    [Fact]
    public async Task ARejectedMarkPublishesNothing()
    {
        var check = OpenCheck();
        var round = Send(check, _world.WaiterId, Item("Hamburguesa"), Item("Limonada", skipsKitchen: true));
        check.CancelItem(round.Items[0].Id, "cambió", new MemberId(_world.WaiterId), RestaurantWorld.Now);

        foreach (var item in round.Items)
        {
            var error = await Assert.ThrowsAsync<PosDomainException>(() => ReadyAsync(item));
            Assert.Equal("restaurant.item.invalid_status", error.Code);
        }

        Assert.Empty(_world.CheckItemEvents.Ready);
    }

    [Fact]
    public void ThePayloadCarriesOnlyIds()
    {
        var check = OpenCheck();
        var round = Send(check, _world.WaiterId, Item("Hamburguesa"));
        using var context = new PosDbContextFactory().CreateDbContext([]);

        new CheckItemEventPublisher(context).PublishReady(round, round.Items[0], RestaurantWorld.Now);

        var message = Assert.Single(context.Outbox.Local);
        Assert.Equal(
            ("pos.check-item.ready.v1", check.Id.Value.ToString("D"), RestaurantWorld.Now),
            (message.EventName, message.CorrelationId, message.OccurredAt));
        using var payload = JsonDocument.Parse(message.PayloadJson);
        Assert.Equal(
            ["checkId", "itemId", "occurredAt", "tenantId", "waiterId"],
            payload.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(_world.WaiterId, payload.RootElement.GetProperty("waiterId").GetGuid());
    }
}
