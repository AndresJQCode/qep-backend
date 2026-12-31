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

    private Task<KitchenTicketDto> ReadyAsync(Guid itemId, params string[] permissions) =>
        new MarkCheckItemReadyHandler(
                _world.Checks, _world.Floors, _world.UnitOfWork, _world.Audit, _world.CheckItemEvents, _world.Realtime, _world.Members,
                _world.Context(permissions), _world.Clock, _world.TenantClock)
            .HandleAsync(new MarkCheckItemReadyCommand(_world.TenantId, itemId), Ct);

    private Task<KitchenTicketDto> ReadyAsync(Guid itemId) => ReadyAsync(itemId, RestaurantPermissions.KitchenOperate);

    private Task<TableCheckDetailDto> ServedAsync(Guid itemId, params string[] permissions) =>
        new MarkCheckItemServedHandler(
                _world.Checks, _world.UnitOfWork, _world.Audit, _world.Realtime, _world.Members,
                _world.Context(permissions), _world.Clock, _world.Details(permissions))
            .HandleAsync(new MarkCheckItemServedCommand(_world.TenantId, itemId), Ct);

    private Task<TableCheckDetailDto> ServedAsync(Guid itemId) => ServedAsync(itemId, RestaurantPermissions.TableServe);

    [Fact]
    public async Task MarkingReadyAnswersTheRound()
    {
        var (check, round) = Sent();

        var ticket = await ReadyAsync(round.Items[0].Id.Value);

        Assert.Equal((round.Id.Value, check.Id.Value, "Mesa 1"), (ticket.Id, ticket.CheckId, ticket.TableName));
        var item = Assert.Single(ticket.Items);
        Assert.Equal((round.Items[0].Id.Value, "Ready"), (item.Id, item.Status));
        Assert.Equal((1, 1), (_world.UnitOfWork.SaveCalls, _world.UnitOfWork.Commits));
    }

    [Fact]
    public async Task MarkingServedAnswersTheWholeCheck()
    {
        var (check, round) = Sent();

        var detail = await ServedAsync(round.Items[0].Id.Value);

        Assert.Equal((check.Id.Value, 74_000m), (detail.Id, detail.Total));
        Assert.Equal(["Served", "Sent"], Assert.Single(detail.Rounds).Items.Select(item => item.Status));
        Assert.Equal((1, 1), (_world.UnitOfWork.SaveCalls, _world.UnitOfWork.Commits));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACancelledItemAnswersInvalidStatus(bool served)
    {
        var (check, round) = Sent();
        check.CancelItem(round.Items[0].Id, "cambió", new MemberId(_world.WaiterId), RestaurantWorld.Now);
        var id = round.Items[0].Id.Value;

        var error = await Assert.ThrowsAsync<PosDomainException>(
            () => served ? (Task)ServedAsync(id) : ReadyAsync(id));

        Assert.Equal("restaurant.item.invalid_status", error.Code);
        Assert.Equal(0, _world.UnitOfWork.SaveCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RepeatingNeitherSavesNorAudits(bool served)
    {
        var (_, round) = Sent();
        var id = round.Items[0].Id.Value;
        Task Mark() => served ? ServedAsync(id) : ReadyAsync(id);

        await Mark();
        await Mark();

        Assert.Equal(1, _world.UnitOfWork.SaveCalls);
        Assert.Single(_world.Audit.Entries);
    }

    [Fact]
    public async Task EachMarkIsAuditedWithItsItem()
    {
        var (check, round) = Sent();
        var id = round.Items[0].Id.Value;

        await ReadyAsync(id);
        await ServedAsync(id);

        Assert.Equal(
            ["restaurant.item.ready", "restaurant.item.served"], _world.Audit.Entries.Select(entry => entry.Action));
        Assert.All(
            _world.Audit.Entries,
            entry =>
            {
                Assert.Equal(("check_item", id.ToString()), (entry.ResourceType, entry.ResourceId));
                Assert.Equal([$"check:{check.Id.Value}", "item:PLT-1:2"], entry.ChangedFields);
            });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnknownItemIsNotFound(bool served)
    {
        Sent();
        var id = Guid.CreateVersion7();

        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => served ? (Task)ServedAsync(id) : ReadyAsync(id));

        Assert.Equal("restaurant.check.not_found", error.Code);
    }

    [Fact]
    public async Task TheKitchenCannotServeAndTheWaiterCannotMarkReady()
    {
        var (_, round) = Sent();
        var id = round.Items[0].Id.Value;
        var reads = _world.Checks.Reads;

        await Assert.ThrowsAsync<RequestForbiddenException>(
            () => ServedAsync(id, RestaurantPermissions.KitchenOperate));
        await Assert.ThrowsAsync<RequestForbiddenException>(() => ReadyAsync(id, RestaurantPermissions.TableServe));

        Assert.Equal(reads, _world.Checks.Reads);
    }

    [Fact]
    public async Task TheFloorShowsWhichCheckHasReadyItems()
    {
        var (_, round) = Sent();
        _world.Checks.Stored.Add(_world.NewCheck(_world.Floors.Stored[0].Tables[1]));

        async Task<IEnumerable<bool>> ReadyByTableAsync() =>
            (await new GetFloorHandler(
                    _world.Floors, _world.Checks, _world.Context(RestaurantPermissions.TableRead), _world.TenantClock)
                .HandleAsync(new GetFloorQuery(_world.TenantId), Ct)).Tables.Select(table => table.Check!.HasReadyItems);

        Assert.Equal([false, false], await ReadyByTableAsync());
        await ReadyAsync(round.Items[0].Id.Value);
        Assert.Equal([true, false], await ReadyByTableAsync());
        await ServedAsync(round.Items[0].Id.Value);
        Assert.Equal([false, false], await ReadyByTableAsync());
    }

    [Fact]
    public async Task TheCheckSaysWhichItemsSkipTheKitchen()
    {
        var (_, round) = Sent();

        var detail = await ServedAsync(round.Items[1].Id.Value);

        Assert.Equal([false, true], Assert.Single(detail.Rounds).Items.Select(item => item.SkipsKitchen));
    }

    [Fact]
    public async Task AWaiterCannotSeeTheKitchen()
    {
        await Assert.ThrowsAsync<RequestForbiddenException>(
            () => BoardAsync(RestaurantPermissions.TableRead, RestaurantPermissions.TableServe));

        Assert.Empty(_world.Kitchen.Calls);
    }
}
