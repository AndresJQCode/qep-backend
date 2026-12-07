using Modules.Wms.Domain.Inventory;
using Modules.Wms.Infrastructure.Realtime;

namespace Modules.Wms.UnitTests.Realtime;

/// <summary>Qué avisos de <c>wmsStockMoved</c> salen de lo que el ledger anotó en un commit: reglas 1 a 6 de §2.1 del spec 2026-12-07.</summary>
public sealed class WmsStockMovedPlannerTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid WarehouseA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid WarehouseB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private const int Cap = 100;

    private static StagedStockMovement Staged(
        MovementReason reason = MovementReason.InternalMove,
        Guid? from = null,
        Guid? to = null,
        bool fromVirtual = false,
        bool toVirtual = false,
        string? fromCode = null,
        string? toCode = null,
        Guid? fromWarehouse = null,
        Guid? toWarehouse = null,
        Guid? id = null,
        DateTimeOffset? at = null) =>
        new(
            Tenant, id ?? Guid.CreateVersion7(), reason,
            fromWarehouse ?? WarehouseA, from ?? Guid.NewGuid(), fromVirtual, fromCode,
            toWarehouse ?? WarehouseA, to ?? Guid.NewGuid(), toVirtual, toCode,
            at ?? Now);

    [Fact]
    public void InitialLoadIsOmitted()
    {
        var plan = WmsStockMovedPlanner.Plan([Staged(MovementReason.InitialLoad)], Cap);

        Assert.Empty(plan.Notices);
        Assert.Empty(plan.Capped);
    }

    [Fact]
    public void VirtualSidesTravelAsNull()
    {
        var bin = Guid.NewGuid();
        var supplier = Guid.NewGuid();

        var plan = WmsStockMovedPlanner.Plan([Staged(MovementReason.Putaway, from: supplier, fromVirtual: true, to: bin)], Cap);

        var notice = Assert.Single(plan.Notices);
        Assert.Null(notice.FromLocationId);
        Assert.Equal(bin, notice.ToLocationId);
        Assert.Equal(WarehouseA, notice.WarehouseId);
    }

    [Fact]
    public void BothSidesVirtualProducesNothing()
    {
        var plan = WmsStockMovedPlanner.Plan([Staged(MovementReason.Adjustment, fromVirtual: true, toVirtual: true)], Cap);

        Assert.Empty(plan.Notices);
    }

    [Fact]
    public void HandlingUnitCodeIsTheDestinationOneOrElseTheOrigin()
    {
        var plan = WmsStockMovedPlanner.Plan(
            [
                Staged(fromCode: "HU-FROM", toCode: "HU-TO"),
                Staged(fromCode: "HU-ONLY-FROM"),
                Staged(),
            ],
            Cap);

        Assert.Equal(["HU-TO", "HU-ONLY-FROM", null], plan.Notices.Select(notice => notice.HandlingUnitCode));
    }

    [Fact]
    public void MovementsOfTheSameRouteFuseIntoOneWithTheFirstId()
    {
        var from = Guid.NewGuid();
        var to = Guid.NewGuid();
        var first = Guid.CreateVersion7();
        var firstAt = Now;

        var plan = WmsStockMovedPlanner.Plan(
            [
                Staged(from: from, to: to, toCode: "HU-1", id: first, at: firstAt),
                Staged(from: from, to: to, toCode: "HU-1", at: firstAt.AddSeconds(1)),
                Staged(from: from, to: to, toCode: "HU-1", at: firstAt.AddSeconds(2)),
                Staged(from: from, to: Guid.NewGuid(), toCode: "HU-1"),
            ],
            Cap);

        Assert.Equal(2, plan.Notices.Count);
        Assert.Equal(first, plan.Notices[0].MovementId);
        Assert.Equal(firstAt, plan.Notices[0].OccurredAt);
        Assert.NotEqual(first, plan.Notices[1].MovementId);
    }

    [Fact]
    public void AMovementBetweenTwoWarehousesNoticesBoth()
    {
        var from = Guid.NewGuid();
        var to = Guid.NewGuid();
        var id = Guid.CreateVersion7();

        var plan = WmsStockMovedPlanner.Plan(
            [Staged(MovementReason.TransferDispatch, from: from, to: to, fromWarehouse: WarehouseA, toWarehouse: WarehouseB, id: id)], Cap);

        Assert.Equal([WarehouseA, WarehouseB], plan.Notices.Select(notice => notice.WarehouseId).Order());
        Assert.All(plan.Notices, notice =>
        {
            Assert.Equal((id, from, to), (notice.MovementId, notice.FromLocationId, notice.ToLocationId));
        });
    }

    [Fact]
    public void PutawayPickAndInternalMoveKeepTheirReasonAndRoute()
    {
        var (receiving, bin, shelf) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var plan = WmsStockMovedPlanner.Plan(
            [
                Staged(MovementReason.Putaway, from: receiving, to: bin),
                Staged(MovementReason.Pick, from: bin, to: shelf),
                Staged(MovementReason.InternalMove, from: shelf, to: bin),
            ],
            Cap);

        Assert.Equal(
            [
                (MovementReason.Putaway, (Guid?)receiving, (Guid?)bin),
                (MovementReason.Pick, bin, shelf),
                (MovementReason.InternalMove, shelf, bin),
            ],
            plan.Notices.Select(notice => (notice.Reason, notice.FromLocationId, notice.ToLocationId)));
    }

    [Fact]
    public void NoticesPastTheCapAreDroppedPerWarehouse()
    {
        var crowded = Enumerable.Range(0, Cap + 1).Select(_ => Staged()).ToList();
        var other = Staged(fromWarehouse: WarehouseB, toWarehouse: WarehouseB);

        var plan = WmsStockMovedPlanner.Plan([.. crowded, other], Cap);

        Assert.Equal(Cap, plan.Notices.Count(notice => notice.WarehouseId == WarehouseA));
        Assert.Equal(1, plan.Notices.Count(notice => notice.WarehouseId == WarehouseB));
        var capped = Assert.Single(plan.Capped);
        Assert.Equal((Tenant, WarehouseA, Cap + 1), (capped.TenantId, capped.WarehouseId, capped.Total));
        Assert.DoesNotContain(plan.Notices, notice => notice.MovementId == crowded[Cap].MovementId);
    }
}
