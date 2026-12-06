using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>Spec T4b §5.3 (D-3): la sugerencia para la placa entera. Las candidatas llegan por clave del contenido; consolida la que tiene más
/// claves de la placa, una ubicación con clases tiene que listarlas todas y la capacidad se mide con la suma del contenido.</summary>
public sealed class PutawayRankerHandlingUnitTests
{
    private static readonly LocationId Dock = LocationId.New();

    private static PutawayCandidate Candidate(
        LocationId id,
        string path,
        bool holdsSameProduct = false,
        string[]? classes = null,
        int? maxUnits = null,
        decimal unitsInLocation = 0,
        int priority = 0) =>
        new(
            id,
            path[(path.LastIndexOf('/') + 1)..],
            path,
            LocationRole.Storage,
            LocationStatus.Active,
            false,
            true,
            classes ?? [],
            maxUnits,
            priority,
            holdsSameProduct,
            unitsInLocation);

    private static string[] Paths(IEnumerable<PutawaySuggestion> ranked) => [.. ranked.Select(value => value.Candidate.Path)];

    [Fact]
    public void ConsolidatesByMostSharedKeys()
    {
        var (one, two, none) = (LocationId.New(), LocationId.New(), LocationId.New());
        // Tres claves en la placa: A/02 tiene dos de ellas, A/01 una y A/03 ninguna (aunque tiene más prioridad).
        IReadOnlyList<IReadOnlyList<PutawayCandidate>> byKey =
        [
            [Candidate(one, "A/01", holdsSameProduct: true), Candidate(two, "A/02", holdsSameProduct: true), Candidate(none, "A/03", priority: 9)],
            [Candidate(one, "A/01"), Candidate(two, "A/02", holdsSameProduct: true), Candidate(none, "A/03", priority: 9)],
            [Candidate(one, "A/01"), Candidate(two, "A/02"), Candidate(none, "A/03", priority: 9)],
        ];

        var ranked = PutawayRanker.RankForHandlingUnit(byKey, [], 10, Dock);

        Assert.Equal(["A/02", "A/01", "A/03"], Paths(ranked));
        Assert.Equal(PutawayReason.HoldsSameProduct, ranked[0].Reason);
        Assert.Equal(PutawayReason.HoldsSameProduct, ranked[1].Reason);
        Assert.Equal(PutawayReason.Default, ranked[2].Reason);
    }

    [Fact]
    public void ExcludesLocationsThatDoNotListEveryClass()
    {
        var (both, onlyCold, open) = (LocationId.New(), LocationId.New(), LocationId.New());
        IReadOnlyList<IReadOnlyList<PutawayCandidate>> byKey =
        [
            [Candidate(both, "A/01", classes: ["frio", "seco"]), Candidate(onlyCold, "A/02", classes: ["frio"]), Candidate(open, "A/03")],
            [Candidate(both, "A/01", classes: ["frio", "seco"]), Candidate(onlyCold, "A/02", classes: ["frio"]), Candidate(open, "A/03")],
        ];

        var ranked = PutawayRanker.RankForHandlingUnit(byKey, ["frio", "SECO"], 10, Dock);

        Assert.Equal(["A/01", "A/03"], Paths(ranked));
        Assert.Equal(PutawayReason.MatchesStorageClass, ranked[0].Reason);
        Assert.Equal(PutawayReason.Default, ranked[1].Reason);
    }

    [Fact]
    public void FitsBySumOfContents()
    {
        var (small, big) = (LocationId.New(), LocationId.New());
        // La placa lleva 12 (dos claves de 6): A/01 tiene más prioridad pero no le caben 12; va al final, no se excluye.
        IReadOnlyList<IReadOnlyList<PutawayCandidate>> byKey =
        [
            [Candidate(small, "A/01", maxUnits: 15, unitsInLocation: 5, priority: 9), Candidate(big, "A/02", maxUnits: 20, unitsInLocation: 5)],
            [Candidate(small, "A/01", maxUnits: 15, unitsInLocation: 5, priority: 9), Candidate(big, "A/02", maxUnits: 20, unitsInLocation: 5)],
        ];

        var ranked = PutawayRanker.RankForHandlingUnit(byKey, [], 12, Dock);

        Assert.Equal(["A/02", "A/01"], Paths(ranked));
    }

    [Fact]
    public void SingleKeyPlacaRanksLikeT4()
    {
        var candidates = new[]
        {
            Candidate(LocationId.New(), "A/01", priority: 9),
            Candidate(LocationId.New(), "A/02", holdsSameProduct: true),
            Candidate(LocationId.New(), "A/03", classes: ["frio"]),
            Candidate(LocationId.New(), "A/04", maxUnits: 3),
        };

        var single = PutawayRanker.RankForHandlingUnit([candidates], ["frio"], 5, Dock);
        var t4 = PutawayRanker.Rank(candidates, "frio", 5, Dock);

        Assert.Equal(Paths(t4), Paths(single));
        Assert.Equal(t4.Select(value => value.Reason), single.Select(value => value.Reason));
    }

    [Fact]
    public void NoCandidatesIsEmpty()
    {
        Assert.Empty(PutawayRanker.RankForHandlingUnit([], [], 5, Dock));
        Assert.Empty(PutawayRanker.RankForHandlingUnit([[], []], ["frio"], 5, Dock));
    }

    [Fact]
    public void SkipsTheOriginAndTheExcluded()
    {
        var full = LocationId.New();
        IReadOnlyList<IReadOnlyList<PutawayCandidate>> byKey =
            [[Candidate(Dock, "REC"), Candidate(full, "A/01", priority: 9), Candidate(LocationId.New(), "A/02")]];

        var ranked = PutawayRanker.RankForHandlingUnit(byKey, [], 5, Dock, new HashSet<LocationId> { full });

        Assert.Equal(["A/02"], Paths(ranked));
    }
}
