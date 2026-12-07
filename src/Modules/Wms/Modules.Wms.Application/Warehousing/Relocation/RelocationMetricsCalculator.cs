using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// El antes y después de una propuesta, lo que ahorra cada movimiento y el resumen del modo Inteligencia (spec 2026-12-07 §6.8 y
/// §6.9), sin base. Sólo miden los contenidos en ubicaciones candidatas del plano; un viaje es ida y vuelta por línea.
/// </summary>
internal static class RelocationMetricsCalculator
{
    public const decimal WalkingSpeedMps = 1.0m;

    private const int AnomalySampleSize = 20;

    /// <summary>Un contenido, dónde está (o quedaría) y las líneas que carga.</summary>
    private sealed record Item(RelocationContent Content, RelocationBin Bin, decimal Lines, string AbcClass);

    public static RelocationMetrics Before(RelocationSnapshot snapshot) => Measure(ItemsOf(snapshot), snapshot.WindowDays);

    /// <summary>Lo mismo con cada movimiento <b>válido</b> aplicado.</summary>
    public static RelocationMetrics After(RelocationSnapshot snapshot, IReadOnlyList<RelocationMove> moves)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(moves);

        var bins = snapshot.Bins.ToDictionary(bin => bin.Id);
        var destinations = moves
            .Where(move => move.Valid)
            .ToDictionary(move => (move.FromLocationId, move.OwnerId, move.VariantId), move => move.ToLocationId);
        var items = ItemsOf(snapshot)
            .Select(item => destinations.TryGetValue(
                (item.Content.LocationId, item.Content.OwnerId, item.Content.VariantId), out var to)
                ? item with { Bin = bins[to] }
                : item)
            .ToList();

        return Measure(items, snapshot.WindowDays);
    }

    /// <summary>Metros por día que ahorra mover esas líneas; negativo si el destino queda más lejos.</summary>
    public static decimal SavedMetersPerDay(decimal lines, RelocationBin from, RelocationBin to, int windowDays)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);

        return windowDays == 0 ? 0m : Round(lines * (Trip(from) - Trip(to)) / windowDays, 2);
    }

    public static IntelligenceSummaryDto Summarize(RelocationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var items = ItemsOf(snapshot);
        var metrics = Measure(items, snapshot.WindowDays);

        return new IntelligenceSummaryDto(
            snapshot.WindowFrom,
            snapshot.WindowTo,
            snapshot.WindowDays,
            snapshot.ProfileVersion,
            snapshot.LayoutVersion,
            snapshot.TravelOrigin,
            metrics.MetersPerLine,
            metrics.HoursPerDay,
            ClassA(snapshot, items, metrics.ClassAInGoldenZonePct),
            Comfort(snapshot),
            Aisles(snapshot, items),
            Anomalies(snapshot, items));
    }

    /// <summary>Lo de cada ubicación candidata para colorear el plano (spec 2026-12-07, inteligencia por ubicación §3).</summary>
    public static IntelligenceBinsDto Bins(RelocationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var byBin = ItemsOf(snapshot).ToLookup(item => item.Bin.Id);
        var days = snapshot.WindowDays;

        return new IntelligenceBinsDto(
            days,
            [
                .. snapshot.Bins
                    .OrderBy(bin => bin.Path, StringComparer.Ordinal)
                    .ThenBy(bin => bin.Id)
                    .Select(bin =>
                    {
                        var lines = byBin[bin.Id].Sum(item => item.Lines);
                        return new IntelligenceBinDto(
                            bin.Id,
                            byBin[bin.Id].Select(item => item.AbcClass).MinBy(ClassRank),
                            days > 0 ? Round(lines / days, 2) : 0m,
                            days > 0 ? Round(lines * Trip(bin) / days, 2) : 0m);
                    }),
            ]);
    }

    private static List<Item> ItemsOf(RelocationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var rotation = new RelocationRotation(snapshot);
        var bins = snapshot.Bins.ToDictionary(bin => bin.Id);

        return
        [
            .. rotation.Contents
                .Where(content => bins.ContainsKey(content.LocationId))
                .Select(content => new Item(
                    content,
                    bins[content.LocationId],
                    rotation.ShareOf(content),
                    snapshot.ClassByVariant.GetValueOrDefault(content.VariantId, RelocationAbc.C))),
        ];
    }

    private static RelocationMetrics Measure(List<Item> items, int windowDays)
    {
        var lines = items.Sum(item => item.Lines);
        var metres = items.Sum(item => item.Lines * Trip(item.Bin));
        var classA = items.Where(item => item.AbcClass == RelocationAbc.A).ToList();
        var measurable = lines > 0 && windowDays > 0;

        return new RelocationMetrics(
            measurable ? Round(metres / lines, 2) : null,
            measurable ? Round(metres / windowDays / WalkingSpeedMps / 3600m, 2) : null,
            classA.Count == 0 ? null : Percentage(classA.Count(item => item.Bin.Comfortable), classA.Count));
    }

    // Mal ubicada: algún contenido en alto o más lejos que la mitad de las ubicaciones de picking.
    private static IntelligenceClassADto ClassA(RelocationSnapshot snapshot, List<Item> items, decimal? inGoldenZonePct)
    {
        var distances = snapshot.Bins.Where(bin => bin.AllowsPicking).Select(bin => bin.DistanceM).Order().ToList();
        var median = distances.Count == 0 ? (decimal?)null : distances[(distances.Count - 1) / 2];
        var misplaced = items
            .Where(item => item.AbcClass == RelocationAbc.A && (!item.Bin.Comfortable || item.Bin.DistanceM > median))
            .Select(item => item.Content.VariantId)
            .Distinct()
            .Count();

        return new IntelligenceClassADto(
            snapshot.ClassByVariant.Values.Count(value => value == RelocationAbc.A), misplaced, inGoldenZonePct);
    }

    private static IntelligenceComfortDto Comfort(RelocationSnapshot snapshot)
    {
        var comfortable = snapshot.Bins.Where(bin => bin.Comfortable).ToList();
        var ids = comfortable.Select(bin => bin.Id).ToHashSet();
        var occupied = comfortable.Count(bin => bin.HasStock);
        var total = snapshot.Picks.Sum(pick => pick.Lines);
        var fromComfort = snapshot.Picks.Where(pick => ids.Contains(pick.LocationId)).Sum(pick => pick.Lines);

        return new IntelligenceComfortDto(
            comfortable.Count,
            occupied,
            comfortable.Count == 0 ? 0m : Percentage(occupied, comfortable.Count),
            total == 0 ? null : Percentage(fromComfort, total));
    }

    // Por código; el grupo sin pasillo, si lo hay, al final.
    private static List<IntelligenceAisleDto> Aisles(RelocationSnapshot snapshot, List<Item> items)
    {
        var total = items.Sum(item => item.Lines);
        var byAisle = items.ToLookup(item => item.Bin.AisleId);

        return
        [
            .. snapshot.Bins
                .Select(bin => (bin.AisleId, bin.AisleCode))
                .Distinct()
                .OrderBy(aisle => aisle.AisleId is null)
                .ThenBy(aisle => aisle.AisleCode, StringComparer.Ordinal)
                .ThenBy(aisle => aisle.AisleId)
                .Select(aisle =>
                {
                    var lines = byAisle[aisle.AisleId].Sum(item => item.Lines);
                    var metres = byAisle[aisle.AisleId].Sum(item => item.Lines * Trip(item.Bin));
                    return new IntelligenceAisleDto(
                        aisle.AisleId,
                        aisle.AisleCode,
                        (int)Round(lines, 0),
                        lines > 0 ? Round(metres / lines, 2) : null,
                        snapshot.WindowDays > 0 ? Round(metres / snapshot.WindowDays, 2) : 0m,
                        total > 0 ? Round(lines * 100m / total, 1) : 0m);
                }),
        ];
    }

    // Los cinco, siempre y en este orden, también en cero: la pantalla no conoce el catálogo.
    private static List<IntelligenceAnomalyDto> Anomalies(RelocationSnapshot snapshot, List<Item> items)
    {
        var sites = snapshot.Sites.OrderBy(site => site.Path, StringComparer.Ordinal).ThenBy(site => site.Id).ToList();
        var byPath = items.OrderBy(item => item.Bin.Path, StringComparer.Ordinal).ThenBy(item => item.Bin.Id).ToList();

        static IntelligenceAnomalyDto Anomaly(string code, IReadOnlyCollection<Guid> found) =>
            new(code, found.Count, [.. found.Distinct().Take(AnomalySampleSize)]);

        return
        [
            Anomaly(
                IntelligenceAnomalyCodes.OverCapacity,
                [.. sites.Where(site => site.Units > site.MaxUnits).Select(site => site.Id)]),
            Anomaly(
                IntelligenceAnomalyCodes.StorageClassMismatch,
                [.. byPath
                    .Where(item => !RelocationChecks.AdmitsClass(
                        item.Bin.StorageClasses, snapshot.VariantTraits.GetValueOrDefault(item.Content.VariantId)?.StorageClass))
                    .Select(item => item.Bin.Id)]),
            Anomaly(
                IntelligenceAnomalyCodes.StockInBlockedLocation,
                [.. sites.Where(site => site.Status == LocationStatus.Blocked && site.Units != 0).Select(site => site.Id)]),
            Anomaly(
                IntelligenceAnomalyCodes.IdleInComfortLevels,
                [.. byPath.Where(item => item.Bin.Comfortable && item.Lines == 0).Select(item => item.Bin.Id)]),
            Anomaly(
                IntelligenceAnomalyCodes.BinsOffLayout,
                [.. sites
                    .Where(site => !site.Drawable
                        && site.Units != 0
                        && site.Role is LocationRole.Storage or LocationRole.Picking)
                    .Select(site => site.Id)]),
        ];
    }

    // La mejor clase primero.
    private static int ClassRank(string abcClass) => abcClass switch
    {
        RelocationAbc.A => 0,
        RelocationAbc.B => 1,
        _ => 2,
    };

    private static decimal Trip(RelocationBin bin) => 2 * bin.DistanceM;

    private static decimal Percentage(int part, int whole) => Round(part * 100m / whole, 1);

    private static decimal Round(decimal value, int decimals) => Math.Round(value, decimals, MidpointRounding.AwayFromZero);
}
