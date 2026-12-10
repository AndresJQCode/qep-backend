using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

// Spec 2026-12-07 (reubicación de placas) §6.1: la foto de la bodega en memoria que leen el resumen, el cálculo y la revalidación al
// aprobar. La arma RelocationSnapshotLoader; aquí no hay base.

/// <summary>
/// Una ubicación candidata a origen o destino: hoja dibujable de tipo <c>Bin</c>, no virtual, de rol <c>Storage</c> o <c>Picking</c>
/// y que admite almacenamiento. <c>HasStock</c> mira saldo en cualquier estado y <c>HasHandlingUnit</c> una placa no cerrada.
/// </summary>
internal sealed record RelocationBin(
    Guid Id,
    string Code,
    string Path,
    LocationStatus Status,
    bool AllowsPicking,
    Guid? AisleId,
    string? AisleCode,
    decimal DistanceM,
    bool Comfortable,
    int? MaxUnits,
    decimal? MaxWeightKg,
    decimal? MaxVolumeM3,
    IReadOnlyList<string> StorageClasses,
    bool HasStock,
    bool HasHandlingUnit);

/// <summary>La unidad que se reubica (DV-1): el saldo <c>Available</c> y suelto de un dueño y una variante en una candidata, con
/// todos sus lotes.</summary>
internal sealed record RelocationContent(
    Guid LocationId, Guid OwnerId, Guid VariantId, IReadOnlyList<RelocationMoveLine> Lines, decimal Reserved)
{
    public decimal Units => Lines.Sum(line => line.Quantity);
}

/// <summary>Cualquier ubicación física de la bodega, para las anomalías del resumen. <c>Units</c> suma todos los estados;
/// <c>Drawable</c> dice si es una hoja del plano.</summary>
internal sealed record RelocationSite(
    Guid Id, string Path, LocationRole Role, LocationStatus Status, int? MaxUnits, decimal Units, bool Drawable);

/// <summary>Las líneas abiertas de tareas abiertas, indexadas por ubicación para no recorrerlas por cada destino.</summary>
internal sealed class RelocationOpenLines(IReadOnlyList<RelocationOpenTaskLineFact> lines)
{
    private readonly ILookup<Guid, RelocationOpenTaskLineFact> _from = lines.ToLookup(line => line.FromLocationId);

    private readonly ILookup<Guid, RelocationOpenTaskLineFact> _to = lines
        .Where(line => line.ToLocationId is not null)
        .ToLookup(line => line.ToLocationId!.Value);

    public IEnumerable<RelocationOpenTaskLineFact> From(Guid locationId) => _from[locationId];

    public IEnumerable<RelocationOpenTaskLineFact> To(Guid locationId) => _to[locationId];
}

internal sealed record RelocationSnapshot(
    long LayoutVersion,
    int? ProfileVersion,
    string TravelOrigin,
    DateTimeOffset WindowFrom,
    DateTimeOffset WindowTo,
    int WindowDays,
    IReadOnlyList<RelocationBin> Bins,
    IReadOnlyList<RelocationContent> Contents,
    IReadOnlyList<RelocationSite> Sites,
    IReadOnlyList<RelocationPickFact> Picks,
    IReadOnlyDictionary<Guid, string> ClassByVariant,
    IReadOnlyDictionary<Guid, RelocationVariantFact> VariantTraits,
    RelocationOpenLines OpenLines);

/// <summary>
/// La rotación de cada contenido. <see cref="LinesOf"/> es <c>L(v, b)</c> del spec §6.4. El historial no guarda el dueño, así que si
/// dos dueños tienen la misma variante en la misma ubicación, <see cref="ShareOf"/> reparte esas líneas entre sus contenidos: es lo
/// que se suma, para no contar el mismo picking dos veces. Con un solo dueño las dos cifras son la misma.
/// </summary>
internal sealed class RelocationRotation
{
    private readonly Dictionary<(Guid VariantId, Guid LocationId), int> _lines;
    private readonly Dictionary<(Guid VariantId, Guid LocationId), int> _contents;

    public RelocationRotation(RelocationSnapshot snapshot)
    {
        _lines = snapshot.Picks
            .GroupBy(pick => (pick.VariantId, pick.LocationId))
            .ToDictionary(group => group.Key, group => group.Sum(pick => pick.Lines));
        _contents = snapshot.Contents
            .GroupBy(content => (content.VariantId, content.LocationId))
            .ToDictionary(group => group.Key, group => group.Count());
        Contents = [.. snapshot.Contents
            .OrderBy(content => content.LocationId)
            .ThenBy(content => content.VariantId)
            .ThenBy(content => content.OwnerId)];
    }

    /// <summary>Los contenidos en un orden fijo: toda suma y todo recorrido salen igual sin importar cómo llegó la lectura.</summary>
    public IReadOnlyList<RelocationContent> Contents { get; }

    public int LinesOf(RelocationContent content) => _lines.GetValueOrDefault((content.VariantId, content.LocationId));

    public decimal ShareOf(RelocationContent content) =>
        (decimal)LinesOf(content) / _contents.GetValueOrDefault((content.VariantId, content.LocationId), 1);
}
