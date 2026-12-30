using BuildingBlocks.Application;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.UnitTests.Restaurant;

/// <summary>Spec 911, «Pedir la cuenta»: una marca, no un estado.</summary>
public sealed class RequestTableCheckBillHandlerTests
{
    private readonly RestaurantWorld _world = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private TableCheck Seed()
    {
        var floor = _world.SeedFloor();
        var check = _world.NewCheck(floor.Tables[0]);
        _world.Checks.Stored.Add(check);
        return check;
    }

    private Task<TableCheckDto> RequestAsync(Guid checkId, params string[] permissions) =>
        new RequestTableCheckBillHandler(
                _world.Checks, _world.UnitOfWork, _world.Audit, _world.Realtime, _world.Members,
                _world.Context(permissions.Length == 0 ? [RestaurantPermissions.TableServe] : permissions), _world.Clock,
                _world.TenantClock)
            .HandleAsync(new RequestTableCheckBillCommand(_world.TenantId, checkId), Ct);

    [Fact]
    public async Task RequestingIsAuditedOnce()
    {
        var check = Seed();

        var result = await RequestAsync(check.Id.Value);

        Assert.True(result.BillRequested);
        Assert.Equal("Open", result.Status);
        Assert.Equal(RestaurantWorld.Now, check.BillRequestedAt);
        var audit = Assert.Single(_world.Audit.Entries);
        Assert.Equal(
            ("restaurant.check.bill_requested", "table_check", check.Id.Value.ToString()),
            (audit.Action, audit.ResourceType, audit.ResourceId));
        Assert.Equal((1, 1), (_world.UnitOfWork.SaveCalls, _world.UnitOfWork.Commits));
    }

    [Fact]
    public async Task RepeatingChangesNothing()
    {
        var check = Seed();
        await RequestAsync(check.Id.Value);

        var again = await RequestAsync(check.Id.Value);

        Assert.True(again.BillRequested);
        Assert.Equal(1, _world.UnitOfWork.SaveCalls);
        Assert.Single(_world.Audit.Entries);
        Assert.Single(_world.Realtime.Notices);
    }

    [Fact]
    public async Task AClosedCheckIsRejected()
    {
        var check = Seed();
        check.Release(new MemberId(_world.WaiterId), RestaurantWorld.Now);

        var error = await Assert.ThrowsAsync<PosDomainException>(() => RequestAsync(check.Id.Value));

        Assert.Equal("restaurant.check.closed", error.Code);
        Assert.Empty(_world.Audit.Entries);
    }

    [Fact]
    public async Task AnUnknownCheckIsNotFound()
    {
        Seed();

        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() => RequestAsync(Guid.CreateVersion7()));

        Assert.Equal("restaurant.check.not_found", error.Code);
    }

    [Fact]
    public async Task ACashierWithoutServeIsForbidden()
    {
        var check = Seed();

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => RequestAsync(check.Id.Value, PosPermissions.SaleCreate));

        Assert.Equal("authorization.denied", error.Code);
        Assert.Equal(0, _world.Checks.Reads);
    }
}
