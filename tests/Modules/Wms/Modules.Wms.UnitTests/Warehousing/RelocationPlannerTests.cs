using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.UnitTests.RelocationTestData;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (reubicación de placas) §6.7: el motor de reglas.</summary>
public sealed class RelocationPlannerTests
{
    private static IReadOnlyList<RelocationMove> Plan(
        RelocationSnapshot snapshot,
        RelocationObjective objective = RelocationObjective.LessTravel,
        RelocationScope scope = RelocationScope.All,
        int maxMoves = 200,
        bool comfortLevelsOnly = false,
        bool sameAisleOnly = false) =>
        RelocationPlanner.Plan(
            snapshot,
            new RelocationPlanParameters(objective, scope, maxMoves, new RelocationRules(comfortLevelsOnly, sameAisleOnly)));

    /// <summary>De dónde a dónde, con los números cortos de la prueba, y el rechazo.</summary>
    private static (int From, int To, string? Rejection)[] Routes(IReadOnlyList<RelocationMove> moves) =>
        [.. moves.Select(move => (Number(move.FromLocationId), Number(move.ToLocationId), move.Rejection))];

    private static int Number(Guid id) => int.Parse(id.ToString()[^12..], System.Globalization.CultureInfo.InvariantCulture);

    // Dos pasillos con niveles cómodos y altos, más un bin suelto sin pasillo (el 8). Los orígenes son 11 a 14; las variantes 1 a 3
    // son clase A y la 4 es B.
    private static RelocationSnapshot Warehouse(bool withLooseBin = true)
    {
        List<RelocationBin> bins =
        [
            Bin(11, 30, comfortable: false), Bin(12, 28), Bin(13, 40, comfortable: false, aisle: "A2"), Bin(14, 35, aisle: "A2"),
            Bin(1, 2), Bin(2, 3, comfortable: false), Bin(3, 4, aisle: "A2"), Bin(4, 5, comfortable: false, aisle: "A2"),
            Bin(5, 6), Bin(6, 7, aisle: "A2"), Bin(7, 45),
        ];
        if (withLooseBin)
        {
            bins.Add(Bin(8, 1, aisle: null));
        }

        return Snapshot(
            bins,
            [Content(11, 1), Content(12, 2), Content(13, 3), Content(14, 4)],
            [Pick(1, 11, 40), Pick(2, 12, 30), Pick(3, 13, 20), Pick(4, 14, 10)]);
    }

    [Fact]
    public void ShuffledInputGivesTheSameMoves()
    {
        var bins = Enumerable.Range(1, 40)
            .Select(n => Bin(n, n % 7, comfortable: n % 3 != 0, aisle: n % 4 == 0 ? null : $"A{n % 3}"))
            .ToList();
        // Empates a propósito: misma rotación y misma distancia en varios orígenes, y dos dueños en el mismo bin.
        var contents = Enumerable.Range(41, 12)
            .Select(n => Content(n, n % 5))
            .Append(Content(41, 41 % 5, owner: 2))
            .Append(Content(41, 41 % 5, owner: 3))
            .ToList();
        bins.AddRange(Enumerable.Range(41, 12).Select(n => Bin(n, 20 + (n % 2), comfortable: false, aisle: $"A{n % 3}")));
        var picks = Enumerable.Range(41, 12).Select(n => Pick(n % 5, n, 4)).ToList();
        var openLines = new List<RelocationOpenTaskLineFact>
        {
            new(BinId(1), BinId(99), VariantId(9), null),
            new(BinId(42), BinId(98), VariantId(2), null),
        };

        // Semilla fija: el azar sólo desordena la entrada de la prueba.
        var random = new Random(7);
        List<T> Shuffle<T>(IEnumerable<T> source) => [.. source.OrderBy(_ => random.Next())];

        foreach (var objective in Enum.GetValues<RelocationObjective>())
        {
            var original = Snapshot(bins, contents, picks, openLines);
            var shuffled = Snapshot(Shuffle(bins), Shuffle(contents), Shuffle(picks), Shuffle(openLines));

            var first = Plan(original, objective);
            var second = Plan(shuffled, objective);

            Assert.NotEmpty(first);
            Assert.Equal(Fingerprint(first), Fingerprint(second));
            Assert.Equal(
                RelocationMetricsCalculator.After(original, first), RelocationMetricsCalculator.After(shuffled, second));
        }

        static string[] Fingerprint(IReadOnlyList<RelocationMove> moves) =>
            [.. moves.Select(move => string.Join(
                '|', move.Ordinal, move.OwnerId, move.VariantId, move.FromLocationId, move.ToLocationId, move.AbcClass,
                move.PickLines, move.Units, move.Rejection, move.SavedMetersPerDay))];
    }

    [Fact]
    public void LessTravelOnlyMovesCloser()
    {
        var snapshot = Warehouse();

        var moves = Plan(snapshot);

        Assert.Equal([(11, 8, null), (12, 1, null), (13, 2, null), (14, 3, null)], Routes(moves));
        Assert.Equal([1, 2, 3, 4], moves.Select(move => move.Ordinal));
        Assert.Equal(["A", "A", "A", "B"], moves.Select(move => move.AbcClass));
        Assert.Equal([40, 30, 20, 10], moves.Select(move => move.PickLines));
        Assert.All(moves, move => Assert.True(move.SavedMetersPerDay > 0));
        Assert.Empty(Plan(Snapshot([Bin(1, 10), Bin(11, 10)], [Content(11, 1)], [Pick(1, 11, 5)])));
    }

    [Fact]
    public void ContentsWithoutPickLinesDoNotMove() =>
        Assert.Empty(Plan(Snapshot([Bin(1, 1), Bin(11, 10)], [Content(11, 1)])));

    [Fact]
    public void SourcesGoByClassThenRotationThenTheFarthestFirst()
    {
        var snapshot = Snapshot(
            [Bin(1, 1), Bin(2, 2), Bin(3, 3), Bin(11, 20), Bin(12, 30), Bin(13, 25)],
            [Content(11, 1), Content(12, 2), Content(13, 3)],
            [Pick(1, 11, 10), Pick(2, 12, 10), Pick(3, 13, 50)],
            classes: new Dictionary<Guid, string> { [VariantId(1)] = "A", [VariantId(2)] = "A", [VariantId(3)] = "B" });

        Assert.Equal([(12, 1, null), (11, 2, null), (13, 3, null)], Routes(Plan(snapshot)));
    }

    [Fact]
    public void NoDestinationOutsideComfortLevelsWithComfortLevelsOnly()
    {
        var snapshot = Warehouse();
        var comfortable = snapshot.Bins.Where(bin => bin.Comfortable).Select(bin => bin.Id).ToHashSet();

        var moves = Plan(snapshot, comfortLevelsOnly: true);

        Assert.Equal([(11, 8, null), (12, 1, null), (13, 3, null), (14, 5, null)], Routes(moves));
        Assert.All(moves, move => Assert.Contains(move.ToLocationId, comfortable));
    }

    [Fact]
    public void NoDestinationChangesAisleWithSameAisleOnly()
    {
        var snapshot = Warehouse();
        var aisles = snapshot.Bins.ToDictionary(bin => bin.Id, bin => bin.AisleId);

        var moves = Plan(snapshot, sameAisleOnly: true);

        Assert.Equal([(11, 1, null), (12, 2, null), (13, 3, null), (14, 4, null)], Routes(moves));
        Assert.All(moves, move => Assert.Equal(aisles[move.FromLocationId], aisles[move.ToLocationId]));

        var withoutAisle = Snapshot([Bin(1, 1, aisle: null), Bin(11, 10, aisle: null)], [Content(11, 1)], [Pick(1, 11, 5)]);
        Assert.Empty(Plan(withoutAisle, sameAisleOnly: true));
    }

    [Fact]
    public void ScopeClassAMovesOnlyClassA()
    {
        var moves = Plan(Warehouse(), scope: RelocationScope.ClassA);

        Assert.Equal([11, 12, 13], moves.Select(move => Number(move.FromLocationId)));
        Assert.All(moves, move => Assert.Equal("A", move.AbcClass));
    }

    [Fact]
    public void ErgonomicsOnlyMovesIntoComfortLevels()
    {
        var snapshot = Warehouse();

        var moves = Plan(snapshot, RelocationObjective.Ergonomics);

        // Sólo salen los que están en alto (11 y 13), hacia el cómodo más cercano.
        Assert.Equal([(11, 8, null), (13, 1, null)], Routes(moves));

        // Se acepta alejarse con tal de bajar a un nivel cómodo.
        var farther = Snapshot([Bin(1, 50), Bin(11, 10, comfortable: false)], [Content(11, 1)], [Pick(1, 11, 5)]);
        Assert.Equal([(11, 1, null)], Routes(Plan(farther, RelocationObjective.Ergonomics)));
    }

    [Fact]
    public void BalanceMovesFromTheBusiestAisle()
    {
        // Cargas al empezar: A1 = 70, A2 = 30. La variante 1 (40) dejaría A2 en 70, que no es menos; la 2 (30) sí cabe.
        var moves = Plan(Warehouse(withLooseBin: false), RelocationObjective.Balance);

        Assert.Equal([(12, 3, null), (14, 1, null)], Routes(moves));
        Assert.Empty(Plan(Warehouse(), RelocationObjective.Balance, sameAisleOnly: true));
    }

    [Fact]
    public void StopsAtMaxMovesValidAndListsAtMostMaxMovesInvalid()
    {
        var snapshot = Snapshot(
            [.. Enumerable.Range(1, 6).Select(n => Bin(n, n)), .. Enumerable.Range(11, 6).Select(n => Bin(n, 50))],
            [.. Enumerable.Range(11, 6).Select(n => Content(n, n, reserved: n <= 13 ? 1m : 0m))],
            [.. Enumerable.Range(11, 6).Select(n => Pick(n, n, 100 - n))]);

        var moves = Plan(snapshot, maxMoves: 2);

        const string Busy = "handling_unit_has_open_task";
        Assert.Equal([(11, 1, Busy), (12, 1, Busy), (14, 1, null), (15, 2, null)], Routes(moves));
        Assert.Equal([1, 2, 3, 4], moves.Select(move => move.Ordinal));
    }

    [Fact]
    public void ADestinationIsUsedOnceAndASourceIsNeverADestination()
    {
        // El 12 querría el hueco que deja el 11, pero no hay cadenas: sin otro destino no genera nada.
        var snapshot = Snapshot(
            [Bin(1, 1), Bin(11, 10), Bin(12, 30)],
            [Content(11, 1), Content(12, 2)],
            [Pick(1, 11, 20), Pick(2, 12, 10)]);

        Assert.Equal([(11, 1, null)], Routes(Plan(snapshot)));
    }

    [Fact]
    public void ASourceWithAnOpenTaskIsInvalidWithItsCode()
    {
        var snapshot = Snapshot(
            [Bin(1, 1, hasStock: true), Bin(2, 2), Bin(11, 10)],
            [Content(11, 1)],
            [Pick(1, 11, 5)],
            [new RelocationOpenTaskLineFact(BinId(11), BinId(99), VariantId(1), null)]);

        var move = Assert.Single(Plan(snapshot));

        Assert.False(move.Valid);
        Assert.Equal("handling_unit_has_open_task", move.Rejection);
        Assert.Equal(BinId(1), move.ToLocationId);
    }

    [Fact]
    public void WhenEveryBetterDestinationFailsTheBestOnesRejectionIsShown()
    {
        var snapshot = Snapshot(
            [Bin(1, 1, hasStock: true), Bin(2, 2, status: LocationStatus.Blocked), Bin(11, 10)],
            [Content(11, 1)],
            [Pick(1, 11, 5)]);

        Assert.Equal([(11, 1, "destination_full")], Routes(Plan(snapshot)));
    }

    [Fact]
    public void PickingBinsStayPickingAndReserveStaysReserve()
    {
        var snapshot = Snapshot(
            [Bin(1, 1, picking: false), Bin(2, 5), Bin(11, 20), Bin(12, 30, picking: false)],
            [Content(11, 1), Content(12, 2)],
            [Pick(1, 11, 20), Pick(2, 12, 10)]);

        Assert.Equal([(11, 2, null), (12, 1, null)], Routes(Plan(snapshot)));
    }

    [Fact]
    public void ContentsWithMoreThanAHundredLotsAreSkipped()
    {
        static RelocationContent WithLots(int bin, int variant, int lots) => new(
            BinId(bin),
            OwnerId(1),
            VariantId(variant),
            [.. Enumerable.Range(1, lots).Select(n => new RelocationMoveLine(BinId(n), 1m))],
            0m);

        var snapshot = Snapshot(
            [Bin(1, 1), Bin(2, 2), Bin(11, 10), Bin(12, 20)],
            [WithLots(11, 1, 101), WithLots(12, 2, 100)],
            [Pick(1, 11, 20), Pick(2, 12, 10)]);

        var move = Assert.Single(Plan(snapshot));

        Assert.Equal(BinId(12), move.FromLocationId);
        Assert.Equal(100, move.Lines.Count);
        Assert.Equal(100m, move.Units);
    }
}
