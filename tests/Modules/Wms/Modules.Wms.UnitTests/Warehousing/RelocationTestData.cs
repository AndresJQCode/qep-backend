using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests;

/// <summary>Fotos de bodega en memoria para las pruebas de la reubicación: ids legibles y valores por defecto que no estorban.</summary>
internal static class RelocationTestData
{
    public static readonly DateTimeOffset Now = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    public static Guid BinId(int n) => new($"10000000-0000-0000-0000-{n:D12}");

    public static Guid VariantId(int n) => new($"20000000-0000-0000-0000-{n:D12}");

    public static Guid OwnerId(int n) => new($"30000000-0000-0000-0000-{n:D12}");

    public static Guid AisleId(string code) => new($"40000000-0000-0000-0000-{(int)code[^1]:D12}");

    public static RelocationBin Bin(
        int n,
        decimal distance,
        bool comfortable = true,
        string? aisle = "A1",
        bool picking = true,
        LocationStatus status = LocationStatus.Active,
        int? maxUnits = null,
        decimal? maxWeight = null,
        decimal? maxVolume = null,
        string[]? classes = null,
        bool hasStock = false,
        bool hasHandlingUnit = false) =>
        new(
            BinId(n),
            $"B{n:D3}",
            $"BOG/B{n:D3}",
            status,
            picking,
            aisle is null ? null : AisleId(aisle),
            aisle,
            distance,
            comfortable,
            maxUnits,
            maxWeight,
            maxVolume,
            classes ?? [],
            hasStock,
            hasHandlingUnit);

    public static RelocationContent Content(int bin, int variant, decimal units = 5m, decimal reserved = 0m, int owner = 1) =>
        new(BinId(bin), OwnerId(owner), VariantId(variant), [new RelocationMoveLine(null, units)], reserved);

    public static RelocationPickFact Pick(int variant, int bin, int lines) =>
        new(VariantId(variant), BinId(bin), lines, Now.AddDays(-10));

    /// <summary>Marca con saldo los bins que tienen contenido y clasifica con la regla 80/95 salvo que se pase otra cosa.</summary>
    public static RelocationSnapshot Snapshot(
        IReadOnlyList<RelocationBin> bins,
        IReadOnlyList<RelocationContent>? contents = null,
        IReadOnlyList<RelocationPickFact>? picks = null,
        IReadOnlyList<RelocationOpenTaskLineFact>? openLines = null,
        IReadOnlyDictionary<Guid, string>? classes = null,
        IReadOnlyList<RelocationVariantFact>? traits = null,
        IReadOnlyList<RelocationSite>? sites = null,
        int windowDays = 10)
    {
        contents ??= [];
        picks ??= [];
        var occupied = contents.Select(content => content.LocationId).ToHashSet();
        return new RelocationSnapshot(
            LayoutVersion: 4,
            ProfileVersion: 2,
            TravelOrigin: "Packing",
            WindowFrom: Now.AddDays(-90),
            WindowTo: Now,
            WindowDays: windowDays,
            Bins: [.. bins.Select(bin => occupied.Contains(bin.Id) ? bin with { HasStock = true } : bin)],
            Contents: contents,
            Sites: sites ?? [],
            Picks: picks,
            ClassByVariant: classes ?? RelocationAbc.Classify(contents.Select(content => content.VariantId), picks, null),
            VariantTraits: (traits ?? []).ToDictionary(trait => trait.VariantId),
            OpenLines: new RelocationOpenLines(openLines ?? []));
    }
}
