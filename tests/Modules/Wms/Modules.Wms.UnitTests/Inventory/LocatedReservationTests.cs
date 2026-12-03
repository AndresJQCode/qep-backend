using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.UnitTests.Inventory;

/// <summary>T5 D-11: la asignación (reserva con ubicación) y lo que el ledger necesita de ella.</summary>
public sealed class LocatedReservationTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid Owner = Guid.CreateVersion7();
    private static readonly Guid Warehouse = Guid.CreateVersion7();
    private static readonly Guid Variant = Guid.CreateVersion7();
    private static readonly Guid Reserve = Guid.CreateVersion7();
    private static readonly Guid Picking = Guid.CreateVersion7();

    private static Reservation Open(decimal quantity = 4m, LotId? lot = null) =>
        Reservation.OpenLocated(
            Tenant, Owner, Warehouse, Variant, Reserve, lot, quantity, InventoryDocumentTypes.Order,
            Guid.CreateVersion7(), Guid.CreateVersion7(), Now);

    private static LedgerEntry Carry(Reservation reservation, decimal quantity, Guid? from = null, Guid? lot = null) =>
        new(
            new StockKey(Owner, from ?? Reserve, Variant, lot, StockStatus.Available),
            new StockKey(Owner, (from ?? Reserve) == Picking ? Reserve : Picking, Variant, lot, StockStatus.Available),
            quantity,
            null,
            MovementReason.InternalMove,
            null,
            Now,
            carriesReservation: reservation.Id);

    [Fact]
    public void ReservationOpenLocatedKeepsLocationAndLot()
    {
        var lot = LotId.New();

        var reservation = Open(lot: lot);

        Assert.Equal(Reserve, reservation.LocationId);
        Assert.Equal(lot, reservation.LotId);
        Assert.Equal(ReservationStatus.Open, reservation.Status);
        Assert.Equal(4m, reservation.Quantity);
        Assert.Equal(Warehouse, reservation.WarehouseId);
    }

    [Fact]
    public void ReservationTravelKeepsItsId()
    {
        var reservation = Open();
        var id = reservation.Id;

        reservation.TravelTo(Picking);

        Assert.Equal(id, reservation.Id);
        Assert.Equal(Picking, reservation.LocationId);
        Assert.Equal(4m, reservation.Quantity);
    }

    [Fact]
    public void ADemandReservationOrAClosedOneCannotTravel()
    {
        var demand = Reservation.OpenDemand(
            Tenant, Owner, Warehouse, Variant, 1m, InventoryDocumentTypes.Order, Guid.CreateVersion7(), Guid.CreateVersion7(), Now);
        Assert.Throws<InvalidOperationException>(() => demand.TravelTo(Picking));

        var closed = Open();
        closed.Close();
        Assert.Throws<InvalidOperationException>(() => closed.TravelTo(Picking));
    }

    [Fact]
    public void ReservationSplitLeavesTheRestAtOrigin()
    {
        var lot = LotId.New();
        var reservation = Open(5m, lot);

        var rest = reservation.Split(3m);

        Assert.Equal(3m, reservation.Quantity);
        Assert.Equal(2m, rest.Quantity);
        Assert.NotEqual(reservation.Id, rest.Id);
        Assert.Equal(Reserve, rest.LocationId);
        Assert.Equal(lot, rest.LotId);
        Assert.Equal(reservation.DemandId, rest.DemandId);
        Assert.Equal(reservation.DemandLineId, rest.DemandLineId);
        Assert.Equal(ReservationStatus.Open, rest.Status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(4)]
    [InlineData(5)]
    public void ASplitKeepsAPositivePartAndLeavesAPositiveRest(int keep) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Open(4m).Split(keep));

    [Fact]
    public void LedgerEntryCarryingAReservationNeedsAnOpenOne()
    {
        var reservation = Open();
        LedgerReservationRules.EnsureCanCarry(Carry(reservation, 4m), reservation);

        var closed = Open();
        closed.Close();
        Assert.Throws<InvalidOperationException>(() => LedgerReservationRules.EnsureCanCarry(Carry(closed, 1m), closed));

        var consumed = Open();
        consumed.Consume();
        Assert.Throws<InvalidOperationException>(() => LedgerReservationRules.EnsureCanCarry(Carry(consumed, 1m), consumed));
    }

    [Fact]
    public void ACarriedReservationMustBeAllocatedOnTheOriginBalanceAndCoverTheQuantity()
    {
        var reservation = Open();

        Assert.Throws<InvalidOperationException>(() =>
            LedgerReservationRules.EnsureCanCarry(Carry(reservation, 1m, from: Picking), reservation));
        Assert.Throws<InvalidOperationException>(() =>
            LedgerReservationRules.EnsureCanCarry(Carry(reservation, 1m, lot: Guid.CreateVersion7()), reservation));
        Assert.Throws<InvalidOperationException>(() =>
            LedgerReservationRules.EnsureCanCarry(Carry(reservation, 5m), reservation));
    }

    [Fact]
    public void ACarryingEntryNetsReservedFromOriginToDestination()
    {
        var reservation = Open();
        var entry = Carry(reservation, 3m);

        var net = LedgerDeltas.NetWithReservations([entry], []);

        Assert.Equal(2, net.Count);
        Assert.Equal((-3m, -3m), (net.Single(delta => delta.Key == entry.From).OnHand, net.Single(delta => delta.Key == entry.From).Reserved));
        Assert.Equal((3m, 3m), (net.Single(delta => delta.Key == entry.To).OnHand, net.Single(delta => delta.Key == entry.To).Reserved));
    }

    [Fact]
    public void AShiftChangesOnlyReservedAndAZeroNetKeyIsOmitted()
    {
        var key = new StockKey(Owner, Reserve, Variant, null, StockStatus.Available);

        var single = LedgerDeltas.NetWithReservations([], [new ReservationShift(key, 2m)]);
        Assert.Equal(new LedgerKeyDelta(key, 0m, 2m), Assert.Single(single));

        var cancelled = LedgerDeltas.NetWithReservations([], [new ReservationShift(key, 2m), new ReservationShift(key, -2m)]);
        Assert.Empty(cancelled);
    }

    [Fact]
    public void TheNetComesOutInTheLockOrder()
    {
        var keys = Enumerable.Range(0, 6)
            .Select(_ => new StockKey(Owner, Guid.CreateVersion7(), Variant, null, StockStatus.Available))
            .ToArray();

        var net = LedgerDeltas.NetWithReservations([], keys.Reverse().Select(key => new ReservationShift(key, 1m)).ToArray());

        Assert.Equal(keys.OrderBy(key => key, StockKeyComparer.Instance), net.Select(delta => delta.Key));
    }

    [Fact]
    public void AShiftOfZeroIsRejectedAndABatchMayBeOnlyShifts()
    {
        var key = new StockKey(Owner, Reserve, Variant, null, StockStatus.Available);
        Assert.Equal("wms.movement.quantity_invalid", Assert.Throws<WmsDomainException>(() => new ReservationShift(key, 0m)).Code);

        var batch = new LedgerBatch(
            Tenant, Guid.CreateVersion7(), "k", new LedgerActor(Guid.CreateVersion7(), LedgerActorType.System, null), [],
            [new ReservationShift(key, 1m)]);
        Assert.Empty(batch.Entries);
        Assert.Single(batch.ReservationShifts);
        Assert.Throws<ArgumentException>(() =>
            new LedgerBatch(Tenant, Guid.CreateVersion7(), "k", new LedgerActor(Guid.CreateVersion7(), LedgerActorType.System, null), []));
    }

    [Fact]
    public void AReservationCanTravelOnlyOncePerBatch()
    {
        var reservation = Open();

        Assert.Throws<ArgumentException>(() => new LedgerBatch(
            Tenant, Guid.CreateVersion7(), "k", new LedgerActor(Guid.CreateVersion7(), LedgerActorType.System, null),
            [Carry(reservation, 1m), Carry(reservation, 2m)]));
    }

    // --- Spec T7 §5.3.5 (D-8): la asignación entra a la placa dentro de la misma ubicación ---

    [Fact]
    public void AReservationTravelsIntoAUnitInTheSameLocation()
    {
        var reservation = Open();
        var box = Guid.CreateVersion7();

        reservation.TravelTo(Reserve, box);

        Assert.Equal((Reserve, box), (reservation.LocationId, reservation.HandlingUnitId));

        // Y sale de ella: suelta en otra ubicación (el despacho o una devolución).
        reservation.TravelTo(Picking);
        Assert.Equal((Picking, (Guid?)null), (reservation.LocationId, reservation.HandlingUnitId));
    }

    [Fact]
    public void TravellingToTheSameKeyIsRejected()
    {
        var reservation = Open();
        var box = Guid.CreateVersion7();

        Assert.Throws<ArgumentException>(() => reservation.TravelTo(Reserve));
        reservation.TravelTo(Reserve, box);
        Assert.Throws<ArgumentException>(() => reservation.TravelTo(Reserve, box));
    }

    [Fact]
    public void ASplitKeepsTheUnit()
    {
        var reservation = Open(4m);
        var box = Guid.CreateVersion7();
        reservation.TravelTo(Reserve, box);

        var rest = reservation.Split(1m);

        Assert.Equal(box, rest.HandlingUnitId);
        Assert.Equal((1m, 3m), (reservation.Quantity, rest.Quantity));
    }

    [Fact]
    public void CarryingChecksTheUnitOfTheOrigin()
    {
        var reservation = Open();
        var box = Guid.CreateVersion7();
        var loose = new StockKey(Owner, Reserve, Variant, null, StockStatus.Available);
        var boxed = loose with { HandlingUnitId = box };
        var intoBox = new LedgerEntry(loose, boxed, 2m, null, MovementReason.Pack, null, Now, carriesReservation: reservation.Id);

        LedgerReservationRules.EnsureCanCarry(intoBox, reservation);
        reservation.TravelTo(Reserve, box);

        // Ya está en la placa: una entrada desde lo suelto no la puede llevar.
        Assert.Throws<InvalidOperationException>(() => LedgerReservationRules.EnsureCanCarry(intoBox, reservation));
        var outOfBox = new LedgerEntry(boxed, loose, 2m, null, MovementReason.Pack, null, Now, carriesReservation: reservation.Id);
        LedgerReservationRules.EnsureCanCarry(outOfBox, reservation);
    }
}
