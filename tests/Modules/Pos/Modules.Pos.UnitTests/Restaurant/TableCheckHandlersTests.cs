using BuildingBlocks.Application;
using FluentValidation;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.UnitTests.Restaurant;

public sealed class TableCheckHandlersTests
{
    private readonly RestaurantWorld _world = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private OpenTableCheckHandler Opening(params string[] permissions) =>
        new(_world.Floors, _world.Checks, _world.UnitOfWork, _world.Audit, _world.Realtime, _world.Waiters, _world.Members,
            _world.Context(permissions), _world.Clock, _world.TenantClock, new OpenTableCheckValidator());

    private MoveTableCheckHandler Moving(params string[] permissions) =>
        new(_world.Floors, _world.Checks, _world.UnitOfWork, _world.Audit, _world.Realtime, _world.Members,
            _world.Context(permissions), _world.Clock, _world.TenantClock, new MoveTableCheckValidator());

    private ReleaseTableCheckHandler Releasing(params string[] permissions) =>
        new(_world.Checks, _world.UnitOfWork, _world.Audit, _world.Realtime, _world.Members, _world.Context(permissions),
            _world.Clock, _world.TenantClock);

    private Task<TableCheckOpening> OpenAsync(Guid id, Guid tableId, int guests = 3) =>
        Opening(RestaurantPermissions.TableServe)
            .HandleAsync(new OpenTableCheckCommand(_world.TenantId, id, tableId, guests), Ct);

    private Task<TableCheckDto> MoveAsync(Guid checkId, Guid tableId) =>
        Moving(RestaurantPermissions.TableServe)
            .HandleAsync(new MoveTableCheckCommand(_world.TenantId, checkId, tableId), Ct);

    private Task<TableCheckDto> ReleaseAsync(Guid checkId) =>
        Releasing(RestaurantPermissions.TableServe)
            .HandleAsync(new ReleaseTableCheckCommand(_world.TenantId, checkId), Ct);

    private TableCheck Seed(int table = 0)
    {
        var floor = _world.Floors.Stored.SingleOrDefault() ?? _world.SeedFloor();
        var check = _world.NewCheck(floor.Tables[table]);
        _world.Checks.Stored.Add(check);
        return check;
    }

    [Fact]
    public async Task AReplayWinsOverAnOccupiedTable()
    {
        var check = Seed();

        var opening = await OpenAsync(check.Id.Value, check.TableId);

        Assert.False(opening.Created);
        Assert.Equal(check.Id.Value, opening.Check.Id);
        Assert.Equal(0, _world.UnitOfWork.SaveCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheSameIdForAnotherTableOrWaiterIsAConflict(bool anotherTable)
    {
        var floor = _world.SeedFloor();
        var check = _world.NewCheck(floor.Tables[0], waiter: anotherTable ? null : Guid.CreateVersion7());
        _world.Checks.Stored.Add(check);

        var exception = await Assert.ThrowsAsync<PosDomainException>(
            () => OpenAsync(check.Id.Value, floor.Tables[anotherTable ? 1 : 0].Id));

        Assert.Equal("restaurant.check.id_conflict", exception.Code);
    }

    [Theory]
    [InlineData("restaurant.table.occupied", "restaurant.table.occupied")]
    [InlineData("restaurant.check.id_taken", "restaurant.check.id_conflict")]
    public async Task ACollisionOnSaveIsReadAgainOnce(string collision, string answer)
    {
        var floor = _world.SeedFloor();
        var tableId = floor.Tables[0].Id;
        var id = Guid.CreateVersion7();
        _world.UnitOfWork.OnSave.Enqueue(() =>
        {
            // El otro envío de la misma apertura ganó la carrera.
            _world.Checks.Stored.Add(_world.NewCheck(floor.Tables[0], id));
            return new PosDomainException(collision, "collision");
        });

        var replay = await OpenAsync(id, tableId);

        Assert.False(replay.Created);
        Assert.Equal(id, replay.Check.Id);
        Assert.Equal(1, _world.UnitOfWork.ResetCalls);

        _world.Checks.Stored.Clear();
        _world.UnitOfWork.OnSave.Enqueue(() => new PosDomainException(collision, "collision"));

        var exception = await Assert.ThrowsAsync<PosDomainException>(() => OpenAsync(id, tableId));

        Assert.Equal(answer, exception.Code);
    }

    [Fact]
    public async Task AnUnknownTableIsRejected()
    {
        _world.SeedFloor();

        var exception = await Assert.ThrowsAsync<PosDomainException>(
            () => OpenAsync(Guid.CreateVersion7(), Guid.CreateVersion7()));

        Assert.Equal("restaurant.table.not_found", exception.Code);
    }

    [Fact]
    public async Task AnUnknownCheckIsNotFound()
    {
        var floor = _world.SeedFloor();

        var moved = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => MoveAsync(Guid.CreateVersion7(), floor.Tables[0].Id));
        var released = await Assert.ThrowsAsync<ResourceNotFoundException>(() => ReleaseAsync(Guid.CreateVersion7()));

        Assert.Equal("restaurant.check.not_found", moved.Code);
        Assert.Equal("restaurant.check.not_found", released.Code);
    }

    [Fact]
    public async Task MovingToTheSameTableNeitherSavesNorAudits()
    {
        var check = Seed();

        var moved = await MoveAsync(check.Id.Value, check.TableId);

        Assert.Equal(check.TableId, moved.TableId);
        Assert.Equal(0, _world.UnitOfWork.SaveCalls);
        Assert.Empty(_world.Audit.Entries);
    }

    [Fact]
    public async Task ReleasingTwiceNeitherSavesNorAudits()
    {
        var check = Seed();
        check.Release(new MemberId(_world.WaiterId), RestaurantWorld.Now);

        var released = await ReleaseAsync(check.Id.Value);

        Assert.Equal("Released", released.Status);
        Assert.Equal(0, _world.UnitOfWork.SaveCalls);
        Assert.Empty(_world.Audit.Entries);
    }

    [Fact]
    public async Task EachActionAuditsOnce()
    {
        var floor = _world.SeedFloor();
        var id = Guid.CreateVersion7();

        await OpenAsync(id, floor.Tables[0].Id);
        _world.Checks.Stored.Add(Assert.Single(_world.Checks.Added));
        await MoveAsync(id, floor.Tables[1].Id);
        await ReleaseAsync(id);

        Assert.Equal(
            ["restaurant.check.opened", "restaurant.check.moved", "restaurant.check.released"],
            _world.Audit.Entries.Select(entry => entry.Action));
        Assert.All(_world.Audit.Entries, entry => Assert.Equal("table_check", entry.ResourceType));
        Assert.Equal(3, _world.UnitOfWork.Commits);
    }

    [Fact]
    public async Task EachAuditEntryNamesTheTable()
    {
        var floor = _world.SeedFloor();
        var id = Guid.CreateVersion7();
        var (first, second) = (floor.Tables[0].Id, floor.Tables[1].Id);

        await OpenAsync(id, first);
        _world.Checks.Stored.Add(Assert.Single(_world.Checks.Added));
        await MoveAsync(id, second);
        await ReleaseAsync(id);

        // Liberar nombra la mesa donde está hoy, no la de apertura.
        Assert.Equal(
            [[$"tableId:{first}"], [$"tableId:{first}->{second}"], [$"tableId:{second}"]],
            _world.Audit.Entries.Select(entry => entry.ChangedFields.ToArray()));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public async Task GuestCountOutsideOneToNinetyNineIsInvalid(int guests) =>
        await Assert.ThrowsAsync<ValidationException>(
            () => OpenAsync(Guid.CreateVersion7(), Guid.CreateVersion7(), guests));

    [Fact]
    public async Task WithoutThePermissionItIsForbidden()
    {
        var id = Guid.CreateVersion7();

        await Assert.ThrowsAsync<RequestForbiddenException>(() => Opening(RestaurantPermissions.TableRead)
            .HandleAsync(new OpenTableCheckCommand(_world.TenantId, id, id, 1), Ct));
        await Assert.ThrowsAsync<RequestForbiddenException>(() => Moving(RestaurantPermissions.TableRead)
            .HandleAsync(new MoveTableCheckCommand(_world.TenantId, id, id), Ct));
        await Assert.ThrowsAsync<RequestForbiddenException>(() => Releasing(RestaurantPermissions.TableRead)
            .HandleAsync(new ReleaseTableCheckCommand(_world.TenantId, id), Ct));

        Assert.Equal(0, _world.Floors.Reads + _world.Checks.Reads);
    }
}
