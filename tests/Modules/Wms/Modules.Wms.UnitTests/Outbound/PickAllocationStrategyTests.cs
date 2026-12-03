using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Outbound;

/// <summary>T5 §5.4: la estrategia de asignación es pura. Recibe candidatos ya leídos y arma un plan por línea: FEFO si la variante vence,
/// FIFO por fabricación si no, y por ruta de ubicación cuando no hay lote; picking antes que reserva.</summary>
public sealed class PickAllocationStrategyTests
{
    private static readonly Guid Owner = Guid.CreateVersion7();
    private static readonly PickAllocationStrategy Strategy = new();

    // El "hoy" de la empresa: la estrategia lo recibe, no lo calcula.
    private static readonly DateOnly Today = new(2026, 12, 1);

    private static AllocationCandidate Candidate(
        string path,
        decimal available,
        Guid? lot = null,
        DateOnly? expires = null,
        DateOnly? manufactured = null,
        DateTimeOffset? lotCreated = null,
        AllocationLocationKind kind = AllocationLocationKind.Pickable,
        LocationStatus status = LocationStatus.Active,
        Guid? owner = null,
        Guid? location = null) =>
        new(
            location ?? Guid.CreateVersion7(),
            path,
            kind,
            status,
            lot,
            expires,
            manufactured,
            lotCreated,
            owner ?? Owner,
            StockStatus.Available,
            available);

    [Fact]
    public void FefoPicksTheEarliestExpiryFirst()
    {
        var late = Guid.CreateVersion7();
        var early = Guid.CreateVersion7();
        var none = Guid.CreateVersion7();
        var candidates = new[]
        {
            Candidate("A-01", 10, late, expires: new DateOnly(2027, 6, 1)),
            Candidate("A-02", 10, early, expires: new DateOnly(2027, 1, 1)),
            Candidate("A-03", 10, none),
        };

        var plan = Strategy.Plan(15m, tracksExpiry: true, Owner, candidates, Today);

        Assert.Equal([early, late], plan.Slices.Select(slice => slice.LotId));
        Assert.Equal([10m, 5m], plan.Slices.Select(slice => slice.Quantity));
    }

    [Fact]
    public void FifoPicksTheOldestManufacturedFirst()
    {
        var recent = Guid.CreateVersion7();
        var old = Guid.CreateVersion7();
        var candidates = new[]
        {
            Candidate("A-01", 10, recent, expires: new DateOnly(2027, 1, 1), manufactured: new DateOnly(2026, 10, 1)),
            Candidate("A-02", 10, old, expires: new DateOnly(2028, 1, 1), manufactured: new DateOnly(2026, 1, 1)),
        };

        var plan = Strategy.Plan(4m, tracksExpiry: false, Owner, candidates, Today);

        Assert.Equal(old, Assert.Single(plan.Slices).LotId);
    }

    [Fact]
    public void NoLotFallsBackToLocationPath()
    {
        var candidates = new[] { Candidate("B-02", 5), Candidate("A-09", 5), Candidate("A-10", 5) };

        var plan = Strategy.Plan(7m, tracksExpiry: false, Owner, candidates, Today);

        Assert.Equal([candidates[1].LocationId, candidates[2].LocationId], plan.Slices.Select(slice => slice.LocationId));
        Assert.Equal([5m, 2m], plan.Slices.Select(slice => slice.Quantity));
    }

    [Fact]
    public void SkipsBlockedAndCountingLocations()
    {
        var active = Candidate("C-01", 3);
        var candidates = new[]
        {
            Candidate("A-01", 9, status: LocationStatus.Blocked),
            Candidate("A-02", 9, status: LocationStatus.Counting),
            active,
        };

        var plan = Strategy.Plan(5m, tracksExpiry: false, Owner, candidates, Today);

        Assert.Equal(active.LocationId, Assert.Single(plan.Slices).LocationId);
        Assert.Equal(3m, plan.TotalQuantity);
        Assert.Equal(2m, plan.MissingFor(5m));
    }

    [Fact]
    public void NeverMixesOwners()
    {
        var other = Guid.CreateVersion7();
        var candidates = new[] { Candidate("A-01", 50, owner: other), Candidate("A-02", 2) };

        var plan = Strategy.Plan(10m, tracksExpiry: false, Owner, candidates, Today);

        Assert.Equal(2m, plan.TotalQuantity);
        Assert.All(plan.Slices, slice => Assert.NotEqual(candidates[0].LocationId, slice.LocationId));
    }

    [Fact]
    public void SplitsALineAcrossLotsAndLocations()
    {
        var lotA = Guid.CreateVersion7();
        var lotB = Guid.CreateVersion7();
        var candidates = new[]
        {
            Candidate("A-01", 4, lotA, expires: new DateOnly(2027, 1, 1)),
            Candidate("A-02", 4, lotA, expires: new DateOnly(2027, 1, 1)),
            Candidate("A-03", 4, lotB, expires: new DateOnly(2027, 2, 1)),
        };

        var plan = Strategy.Plan(10m, tracksExpiry: true, Owner, candidates, Today);

        Assert.Equal(3, plan.Slices.Count);
        Assert.Equal([4m, 4m, 2m], plan.Slices.Select(slice => slice.Quantity));
        Assert.Equal(10m, plan.TotalQuantity);
        Assert.Equal(0m, plan.MissingFor(10m));
    }

    [Fact]
    public void ExpiredLotsAreNeverAllocated()
    {
        var expired = Guid.CreateVersion7();
        var valid = Guid.CreateVersion7();
        var candidates = new[]
        {
            Candidate("A-01", 10, expired, expires: Today.AddDays(-1)),
            Candidate("A-02", 10, valid, expires: Today.AddDays(30)),
        };

        foreach (var tracksExpiry in new[] { true, false })
        {
            var plan = Strategy.Plan(15m, tracksExpiry, Owner, candidates, Today);

            Assert.Equal(valid, Assert.Single(plan.Slices).LotId);
            Assert.Equal(10m, plan.TotalQuantity);
        }
    }

    [Fact]
    public void ALotExpiringTodayIsStillAllocated()
    {
        var lot = Guid.CreateVersion7();

        var plan = Strategy.Plan(4m, tracksExpiry: true, Owner, [Candidate("A-01", 10, lot, expires: Today)], Today);

        Assert.Equal(lot, Assert.Single(plan.Slices).LotId);
    }

    [Fact]
    public void OnlyExpiredStockLeavesTheLineShort()
    {
        var candidates = new[] { Candidate("A-01", 10, Guid.CreateVersion7(), expires: Today.AddDays(-5)) };

        var plan = Strategy.Plan(4m, tracksExpiry: true, Owner, candidates, Today);

        Assert.Empty(plan.Slices);
        Assert.Equal(4m, plan.MissingFor(4m));
    }

    [Fact]
    public void ALotWithoutExpirationIsAllocated()
    {
        var lot = Guid.CreateVersion7();

        var plan = Strategy.Plan(4m, tracksExpiry: true, Owner, [Candidate("A-01", 10, lot)], Today);

        Assert.Equal(lot, Assert.Single(plan.Slices).LotId);
    }

    [Fact]
    public void ReserveStockComesAfterPickingStock()
    {
        var picking = Candidate("Z-99", 3);
        var reserve = Candidate("A-01", 10, kind: AllocationLocationKind.Reserve);

        var plan = Strategy.Plan(8m, tracksExpiry: false, Owner, [reserve, picking], Today);

        Assert.Equal([AllocationLocationKind.Pickable, AllocationLocationKind.Reserve], plan.Slices.Select(slice => slice.Kind));
        Assert.Equal(3m, plan.PickableQuantity);
        Assert.Equal(5m, plan.ReserveQuantity);
    }
}
