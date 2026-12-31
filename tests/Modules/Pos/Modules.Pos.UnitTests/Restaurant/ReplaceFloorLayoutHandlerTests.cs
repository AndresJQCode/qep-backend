using BuildingBlocks.Application;
using Modules.Pos.Application.Restaurant;

namespace Modules.Pos.UnitTests.Restaurant;

public sealed class ReplaceFloorLayoutHandlerTests
{
    private readonly RestaurantWorld _world = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ReplaceFloorLayoutHandler Handler(params string[] permissions) =>
        new(_world.Floors, _world.Checks, _world.UnitOfWork, _world.Audit, _world.Realtime, _world.Context(permissions),
            _world.Clock, _world.TenantClock, new ReplaceFloorLayoutValidator());

    private static FloorLayoutRequest Layout(params (Guid Id, string Name, decimal X)[] tables) =>
        new(
            18m,
            12m,
            [],
            [.. tables.Select(table => new DiningTableRequest(
                table.Id, table.Name, 4, "Square", table.X, 3m, 0.95m, 0.95m, 0m))],
            []);

    private Task<FloorDto> SaveAsync(long expectedVersion, FloorLayoutRequest layout) =>
        Handler(RestaurantPermissions.LayoutManage)
            .HandleAsync(new ReplaceFloorLayoutCommand(_world.TenantId, expectedVersion, layout), Ct);

    [Fact]
    public async Task AStaleVersionIsRejectedBeforeAnyOtherRule()
    {
        _world.SeedFloor();
        var layout = Layout((Guid.CreateVersion7(), "Mesa 1", 3m), (Guid.CreateVersion7(), "Mesa 1", 6m));

        await Assert.ThrowsAsync<RequestConcurrencyException>(() => SaveAsync(0, layout));

        Assert.Equal(0, _world.UnitOfWork.SaveCalls);
    }

    [Fact]
    public async Task VersionZeroCreatesTheFloor()
    {
        var saved = await SaveAsync(0, Layout((Guid.CreateVersion7(), "Mesa 1", 3m)));

        Assert.Equal(1, saved.Version);
        Assert.Equal("Mesa 1", Assert.Single(saved.Tables).Name);
        Assert.Equal(_world.TenantId, Assert.Single(_world.Floors.Added).TenantId);
        Assert.Equal(1, _world.UnitOfWork.Commits);
    }

    [Fact]
    public async Task VersionOneWithoutAFloorIsAConflict() =>
        await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => SaveAsync(1, Layout((Guid.CreateVersion7(), "Mesa 1", 3m))));

    [Fact]
    public async Task AnIdenticalLayoutNeitherSavesNorAudits()
    {
        var floor = _world.SeedFloor();
        var layout = Layout([.. floor.Tables.Select(table => (table.Id, table.Name, table.X))]);

        var saved = await SaveAsync(1, layout);

        Assert.Equal(1, saved.Version);
        Assert.Equal(0, _world.UnitOfWork.SaveCalls);
        Assert.Empty(_world.Audit.Entries);
    }

    [Fact]
    public async Task ASavedLayoutAuditsOnceInTheSameSave()
    {
        _world.SeedFloor();

        await SaveAsync(1, Layout((Guid.CreateVersion7(), "Mesa 9", 9m)));

        var entry = Assert.Single(_world.Audit.Entries);
        Assert.Equal("restaurant.layout.updated", entry.Action);
        Assert.Equal("restaurant_floor", entry.ResourceType);
        Assert.Equal(1, _world.UnitOfWork.SaveCalls);
        Assert.Equal(1, _world.UnitOfWork.Commits);
    }

    [Fact]
    public async Task AnotherTenantIsForbiddenBeforeReading()
    {
        var command = new ReplaceFloorLayoutCommand(Guid.CreateVersion7(), 0, Layout());

        var exception = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => Handler(RestaurantPermissions.LayoutManage).HandleAsync(command, Ct));

        Assert.Equal("authorization.denied", exception.Code);
        Assert.Equal(0, _world.Floors.Reads + _world.Checks.Reads);
    }

    [Fact]
    public async Task WithoutThePermissionItIsForbidden()
    {
        var command = new ReplaceFloorLayoutCommand(_world.TenantId, 0, Layout());

        await Assert.ThrowsAsync<RequestForbiddenException>(() => Handler(
            RestaurantPermissions.TableRead, RestaurantPermissions.TableServe).HandleAsync(command, Ct));

        Assert.Equal(0, _world.Floors.Reads + _world.Checks.Reads);
    }
}
