using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Tasks;

public sealed class PutawayRankerTests
{
    private static readonly LocationId Dock = LocationId.New();

    private static PutawayCandidate Candidate(
        string path,
        bool holdsSameProduct = false,
        string[]? classes = null,
        int? maxUnits = null,
        decimal unitsInLocation = 0,
        int priority = 0,
        LocationRole role = LocationRole.Storage,
        LocationStatus status = LocationStatus.Active,
        bool isVirtual = false,
        bool allowsStorage = true,
        LocationId? id = null) =>
        new(
            id ?? LocationId.New(),
            path[(path.LastIndexOf('/') + 1)..],
            path,
            role,
            status,
            isVirtual,
            allowsStorage,
            classes ?? [],
            maxUnits,
            priority,
            holdsSameProduct,
            unitsInLocation);

    private static string[] Paths(IEnumerable<PutawaySuggestion> ranked) => [.. ranked.Select(value => value.Candidate.Path)];

    private static IReadOnlyList<PutawaySuggestion> Rank(
        IEnumerable<PutawayCandidate> candidates, string? storageClass = null, decimal quantity = 5, IReadOnlySet<LocationId>? excluded = null) =>
        PutawayRanker.Rank(candidates, storageClass, quantity, Dock, excluded);

    [Fact]
    public void ConsolidatesSameProductAndLotFirst()
    {
        var ranked = Rank([Candidate("A/01", priority: 9), Candidate("A/02", holdsSameProduct: true)]);

        Assert.Equal(["A/02", "A/01"], Paths(ranked));
        Assert.Equal(PutawayReason.HoldsSameProduct, ranked[0].Reason);
    }

    [Fact]
    public void ExcludesLocationsThatListOtherStorageClasses()
    {
        var ranked = Rank(
            [Candidate("A/01", classes: ["frio"]), Candidate("A/02", classes: ["seco"]), Candidate("A/03")], storageClass: "frio");

        Assert.Equal(["A/01", "A/03"], Paths(ranked));
        Assert.Equal(PutawayReason.MatchesStorageClass, ranked[0].Reason);
        Assert.Equal(PutawayReason.Default, ranked[1].Reason);
    }

    [Fact]
    public void TheClassComparisonIgnoresCase()
    {
        var ranked = Rank([Candidate("A/01", classes: ["FRIO"])], storageClass: "frio");

        Assert.Equal(["A/01"], Paths(ranked));
    }

    [Fact]
    public void PrefersEmptyClassListWhenTheProfileHasNoClass()
    {
        var ranked = Rank([Candidate("A/01", classes: ["frio"]), Candidate("A/02")]);

        Assert.Equal(["A/02", "A/01"], Paths(ranked));
    }

    [Fact]
    public void LocationsThatDoNotFitGoLastButAreNotExcluded()
    {
        var ranked = Rank(
            [Candidate("A/01", maxUnits: 10, unitsInLocation: 8, priority: 9), Candidate("A/02", maxUnits: 10, unitsInLocation: 5), Candidate("A/03")],
            quantity: 5);

        // A/02 cabe justo (5 + 5 = 10), A/03 no tiene tope y A/01 no cabe (8 + 5 > 10).
        Assert.Equal(["A/02", "A/03", "A/01"], Paths(ranked));
    }

    [Fact]
    public void HigherPriorityFirstThenPath()
    {
        var ranked = Rank(
            [Candidate("A/03", priority: 1), Candidate("A/02", priority: 5), Candidate("A/01", priority: 5), Candidate("A/04", priority: 0)]);

        // Por prioridad descendente (D-4), luego por ruta; el tope de tres deja afuera a la de prioridad 0.
        Assert.Equal(["A/01", "A/02", "A/03"], Paths(ranked));
    }

    [Fact]
    public void TakesAtMostThree()
    {
        var ranked = Rank([Candidate("A/01"), Candidate("A/02"), Candidate("A/03"), Candidate("A/04"), Candidate("A/05")]);

        Assert.Equal(["A/01", "A/02", "A/03"], Paths(ranked));
    }

    [Fact]
    public void NoCandidatesIsEmptyNotAnError()
    {
        Assert.Empty(Rank([]));
        Assert.Empty(Rank([Candidate("A/01", classes: ["seco"])], storageClass: "frio"));
    }

    [Fact]
    public void BlockedOrCountingLocationsAreNeverSuggested()
    {
        var ranked = Rank(
            [Candidate("A/01", status: LocationStatus.Blocked), Candidate("A/02", status: LocationStatus.Counting), Candidate("A/03")]);

        Assert.Equal(["A/03"], Paths(ranked));
    }

    [Fact]
    public void TheDockAndVirtualLocationsAreNeverSuggested()
    {
        var ranked = Rank(
            [
                Candidate("DOCK", id: Dock, role: LocationRole.Receiving, allowsStorage: false),
                Candidate("SUPPLIER", isVirtual: true, role: LocationRole.Supplier, allowsStorage: false),
                Candidate("A/00", role: LocationRole.Shipping),
                Candidate("A/01", allowsStorage: false),
                Candidate("A/02", role: LocationRole.Picking),
                Candidate("A/03"),
            ]);

        Assert.Equal(["A/02", "A/03"], Paths(ranked));
    }

    [Fact]
    public void TheOriginAndTheExcludedLocationsAreNeverSuggestedEvenWhenTheyLookLikeStorage()
    {
        var full = LocationId.New();

        var ranked = Rank(
            [Candidate("A/00", id: Dock), Candidate("A/01", id: full), Candidate("A/02")], excluded: new HashSet<LocationId> { full });

        Assert.Equal(["A/02"], Paths(ranked));
    }

    [Fact]
    public void TheOrderIsTotalWhenEverythingTies()
    {
        var low = new LocationId(Guid.Parse("00000000-0000-0000-0000-000000000001"));
        var high = new LocationId(Guid.Parse("00000000-0000-0000-0000-000000000002"));

        var ranked = Rank([Candidate("A/01", id: high), Candidate("A/01", id: low)]);

        Assert.Equal([low, high], ranked.Select(value => value.Candidate.Id));
    }
}
