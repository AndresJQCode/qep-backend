using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>Una fila del lector: <c>wms.locations</c> con dos agregados de <c>wms.stock_balances</c>. Los enums llegan como texto.</summary>
internal class PutawayCandidateRow
{
    public Guid Id { get; set; }

    public string Code { get; set; } = string.Empty;

    public string Path { get; set; } = string.Empty;

    public string Role { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public bool IsVirtual { get; set; }

    public bool AllowsStorage { get; set; }

    public string[] StorageClasses { get; set; } = [];

    public int? MaxUnits { get; set; }

    public int PutawayPriority { get; set; }

    public bool HoldsSameProduct { get; set; }

    public decimal UnitsInLocation { get; set; }
}

/// <summary>La fila de la consulta en lote: además de la candidata, a qué clave (posición, desde 1) de la lista pertenece.</summary>
internal sealed class PutawayBatchRow : PutawayCandidateRow
{
    public int Ordinal { get; set; }
}

/// <summary>
/// Las candidatas del almacenamiento dirigido (spec T4 §5.3): una consulta sobre <c>wms.locations</c> unida con un agregado de
/// <c>wms.stock_balances</c>, sólo tablas del módulo. «Misma variante y mismo lote» compara el lote con <c>IS NOT DISTINCT FROM</c>
/// (nulo contra nulo), del mismo dueño y sólo stock <c>Available</c> (consolidar hacia un bin con lo mismo en cuarentena, dañado o
/// bloqueado no sirve: de ahí no se vende); <c>units_in_location</c> suma todo lo que hay en la ubicación y sólo se calcula si la
/// ubicación declara <c>max_units</c>. Filtra lo evidente (física, activa, que admite almacenamiento, de almacenamiento o de picking);
/// el ranker de dominio repite el filtro y decide.
/// </summary>
internal sealed class PutawayCandidateReader(WmsDbContext dbContext) : IPutawayCandidateReader
{
    public async Task<IReadOnlyList<PutawayCandidate>> FindAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid ownerId,
        Guid variantId,
        Guid? lotId,
        IReadOnlyCollection<Guid> excludedLocationIds,
        IReadOnlyCollection<Guid>? onlyLocationIds,
        CancellationToken cancellationToken)
    {
        var excluded = excludedLocationIds.ToArray();
        var only = (onlyLocationIds ?? []).ToArray();
        var filterIds = onlyLocationIds is not null;
        var lot = lotId;

        var rows = await dbContext.Database.SqlQuery<PutawayCandidateRow>($"""
            SELECT l.id AS "Id", l.code AS "Code", l.path AS "Path", l.role AS "Role", l.status AS "Status",
                   l.is_virtual AS "IsVirtual", l.allows_storage AS "AllowsStorage", l.storage_classes AS "StorageClasses",
                   l.max_units AS "MaxUnits", l.putaway_priority AS "PutawayPriority",
                   (h.location_id IS NOT NULL) AS "HoldsSameProduct",
                   COALESCE(u.units, 0)::numeric AS "UnitsInLocation"
            FROM wms.locations l
            LEFT JOIN LATERAL (
                SELECT b.location_id
                FROM wms.stock_balances b
                WHERE b.tenant_id = l.tenant_id AND b.location_id = l.id AND b.owner_id = {ownerId}
                  AND b.variant_id = {variantId} AND b.lot_id IS NOT DISTINCT FROM CAST({lot} AS uuid) AND b.on_hand > 0
                  AND b.status = 'Available'
                LIMIT 1) h ON true
            LEFT JOIN LATERAL (
                SELECT sum(b.on_hand) AS units
                FROM wms.stock_balances b
                WHERE l.max_units IS NOT NULL AND b.tenant_id = l.tenant_id AND b.location_id = l.id) u ON true
            WHERE l.tenant_id = {tenantId} AND l.warehouse_id = {warehouseId}
              AND NOT l.is_virtual AND l.status = 'Active' AND l.allows_storage AND l.role IN ('Storage', 'Picking')
              AND NOT (l.id = ANY({excluded}))
              AND (NOT {filterIds} OR l.id = ANY({only}))
            """).ToListAsync(cancellationToken);

        return [.. rows.Select(ToCandidate)];
    }

    // Misma consulta que FindAsync, pero para varias claves (variante, lote) a la vez: unnest de los dos arreglos en paralelo y el
    // mismo LATERAL por cada clave. Sólo sirve para explicar sugerencias ya guardadas, así que siempre acota a las ubicaciones dadas.
    public async Task<IReadOnlyDictionary<PutawayLineKey, IReadOnlyList<PutawayCandidate>>> FindForLinesAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid ownerId,
        IReadOnlyCollection<PutawayLineKey> keys,
        IReadOnlyCollection<Guid> onlyLocationIds,
        CancellationToken cancellationToken)
    {
        var ordered = keys.Distinct().ToArray();
        if (ordered.Length == 0 || onlyLocationIds.Count == 0)
        {
            return ordered.ToDictionary(key => key, _ => (IReadOnlyList<PutawayCandidate>)[]);
        }

        var variants = ordered.Select(key => key.VariantId).ToArray();
        var lots = ordered.Select(key => key.LotId).ToArray();
        var only = onlyLocationIds.ToArray();

        var rows = await dbContext.Database.SqlQuery<PutawayBatchRow>($"""
            SELECT k.ord::int AS "Ordinal",
                   l.id AS "Id", l.code AS "Code", l.path AS "Path", l.role AS "Role", l.status AS "Status",
                   l.is_virtual AS "IsVirtual", l.allows_storage AS "AllowsStorage", l.storage_classes AS "StorageClasses",
                   l.max_units AS "MaxUnits", l.putaway_priority AS "PutawayPriority",
                   (h.location_id IS NOT NULL) AS "HoldsSameProduct",
                   COALESCE(u.units, 0)::numeric AS "UnitsInLocation"
            FROM unnest(CAST({variants} AS uuid[]), CAST({lots} AS uuid[])) WITH ORDINALITY AS k(variant_id, lot_id, ord)
            CROSS JOIN wms.locations l
            LEFT JOIN LATERAL (
                SELECT b.location_id
                FROM wms.stock_balances b
                WHERE b.tenant_id = l.tenant_id AND b.location_id = l.id AND b.owner_id = {ownerId}
                  AND b.variant_id = k.variant_id AND b.lot_id IS NOT DISTINCT FROM k.lot_id AND b.on_hand > 0
                  AND b.status = 'Available'
                LIMIT 1) h ON true
            LEFT JOIN LATERAL (
                SELECT sum(b.on_hand) AS units
                FROM wms.stock_balances b
                WHERE l.max_units IS NOT NULL AND b.tenant_id = l.tenant_id AND b.location_id = l.id) u ON true
            WHERE l.tenant_id = {tenantId} AND l.warehouse_id = {warehouseId}
              AND NOT l.is_virtual AND l.status = 'Active' AND l.allows_storage AND l.role IN ('Storage', 'Picking')
              AND l.id = ANY({only})
            """).ToListAsync(cancellationToken);

        var byOrdinal = rows.ToLookup(row => row.Ordinal);
        return ordered
            .Select((key, index) => (key, candidates: (IReadOnlyList<PutawayCandidate>)[.. byOrdinal[index + 1].Select(ToCandidate)]))
            .ToDictionary(pair => pair.key, pair => pair.candidates);
    }

    private static PutawayCandidate ToCandidate(PutawayCandidateRow row) =>
        new(
            new LocationId(row.Id),
            row.Code,
            row.Path,
            Enum.Parse<LocationRole>(row.Role),
            Enum.Parse<LocationStatus>(row.Status),
            row.IsVirtual,
            row.AllowsStorage,
            row.StorageClasses,
            row.MaxUnits,
            row.PutawayPriority,
            row.HoldsSameProduct,
            row.UnitsInLocation);
}
