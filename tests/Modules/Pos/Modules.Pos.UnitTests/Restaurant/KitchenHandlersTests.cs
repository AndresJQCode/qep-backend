using BuildingBlocks.Application;
using BuildingBlocks.Domain.Pricing;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.UnitTests.Restaurant;

/// <summary>Spec 909: la cocina, marcar listo y entregado y el salón.</summary>
public sealed class KitchenHandlersTests
{
    private readonly RestaurantWorld _world = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CheckItemInput Item(string name, bool skipsKitchen) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), "PLT-1", name, 2m, 18_500m, 8, "sin cebolla", skipsKitchen);

    /// <summary>Una cuenta abierta en la Mesa 1 con una comanda de una Hamburguesa y una Limonada que no pasa por cocina.</summary>
    private (TableCheck Check, KitchenRound Round) Sent(DateTimeOffset? sentAt = null)
    {
        var floor = _world.Floors.Stored.SingleOrDefault() ?? _world.SeedFloor();
        var check = _world.NewCheck(floor.Tables[0]);
        _world.Checks.Stored.Add(check);
        var round = check.SendRound(
            new KitchenRoundId(Guid.CreateVersion7()), [Item("Hamburguesa", false), Item("Limonada", true)], "COP",
            PriceRounding.LegacyFor("COP"), new MemberId(_world.WaiterId), "Laura Gómez", sentAt ?? RestaurantWorld.Now);
        return (check, round);
    }

    private Task<KitchenBoardDto> BoardAsync(params string[] permissions) =>
        new GetKitchenHandler(_world.Kitchen, _world.Context(permissions), _world.Clock, _world.TenantClock)
            .HandleAsync(new GetKitchenQuery(_world.TenantId), Ct);

    private Task<KitchenBoardDto> BoardAsync() => BoardAsync(RestaurantPermissions.KitchenOperate);

    [Fact]
    public async Task TheBoardAsksForTheRoundsOnce()
    {
        foreach (var minutes in new[] { -3, -2, -1 })
        {
            _world.Kitchen.Rounds.Add(new KitchenBoardRound(Sent(RestaurantWorld.Now.AddMinutes(minutes)).Round, "Mesa 1"));
        }

        var board = await BoardAsync();

        Assert.Equal(3, board.Rounds.Count);
        var (tenantId, since) = Assert.Single(_world.Kitchen.Calls);
        Assert.Equal((_world.TenantId, RestaurantWorld.Now.AddMinutes(-10)), (tenantId, since));
    }

    [Fact]
    public async Task ItemsThatSkipTheKitchenAreNotShown()
    {
        var (check, round) = Sent();
        _world.Kitchen.Rounds.Add(new KitchenBoardRound(round, "Mesa 1"));

        var ticket = Assert.Single((await BoardAsync()).Rounds);

        Assert.Equal(
            (round.Id.Value, check.Id.Value, "Mesa 1", "Laura Gómez", RestaurantWorld.Now),
            (ticket.Id, ticket.CheckId, ticket.TableName, ticket.WaiterName, ticket.SentAt));
        Assert.Equal(TimeSpan.FromHours(-5), ticket.SentAtLocal.Offset);
        var item = Assert.Single(ticket.Items);
        Assert.Equal(
            (round.Items[0].Id.Value, "Hamburguesa", 2m, "sin cebolla", "Sent"),
            (item.Id, item.ProductName, item.Quantity, item.Note, item.Status));
    }

    [Fact]
    public async Task AWaiterCannotSeeTheKitchen()
    {
        await Assert.ThrowsAsync<RequestForbiddenException>(
            () => BoardAsync(RestaurantPermissions.TableRead, RestaurantPermissions.TableServe));

        Assert.Empty(_world.Kitchen.Calls);
    }
}
