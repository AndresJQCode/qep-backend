using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Las ubicaciones de una bodega que podrían recibir lo recibido (spec T4 §5.3). Sólo tablas del módulo: lee
/// <c>wms.locations</c> unida con un agregado de <c>wms.stock_balances</c>. <paramref name="excludedLocationIds"/> son las que no se
/// piden (el origen y los bins que el operario reportó llenos); <paramref name="onlyLocationIds"/> acota a esas ubicaciones (para
/// explicar por qué se sugirieron las que ya están guardadas). Devuelve sólo las físicas, activas y que admiten almacenamiento; el
/// <see cref="PutawayRanker"/> repite el filtro y es quien decide.</summary>
public interface IPutawayCandidateReader
{
    Task<IReadOnlyList<PutawayCandidate>> FindAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid ownerId,
        Guid variantId,
        Guid? lotId,
        IReadOnlyCollection<Guid> excludedLocationIds,
        IReadOnlyCollection<Guid>? onlyLocationIds,
        CancellationToken cancellationToken);

    /// <summary>Lo mismo que <see cref="FindAsync"/> para varias claves (variante, lote) en una sola consulta, acotado a
    /// <paramref name="onlyLocationIds"/>: lo usa el compositor para explicar las sugerencias de todas las líneas de una tarea sin una
    /// consulta por línea. Cada clave pedida aparece en el resultado, con su lista (vacía si ninguna ubicación aplica).</summary>
    Task<IReadOnlyDictionary<PutawayLineKey, IReadOnlyList<PutawayCandidate>>> FindForLinesAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid ownerId,
        IReadOnlyCollection<PutawayLineKey> keys,
        IReadOnlyCollection<Guid> onlyLocationIds,
        CancellationToken cancellationToken);
}

/// <summary>La clave de una línea para las candidatas: lo que cambia «la misma variante y el mismo lote» entre líneas.</summary>
public sealed record PutawayLineKey(Guid VariantId, Guid? LotId);

/// <summary>Calcula y guarda en cada línea abierta de una tarea <c>Putaway</c> las (hasta tres) ubicaciones que el servidor sugiere
/// (spec T4 §5.3). La sugerencia se calcula al reclamar y tras una confirmación parcial, no al crear: la ocupación cambia. Sólo
/// lee; no bloquea nada.</summary>
public sealed class PutawaySuggester(
    IPutawayCandidateReader candidates, IVariantProfileRepository profiles, IIncidentRepository incidents)
{
    /// <summary>Todas las líneas abiertas de la tarea.</summary>
    public async Task SuggestAsync(WarehouseTask task, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        foreach (var line in task.Lines.Where(line => line.Status == TaskLineStatus.Open))
        {
            await SuggestLineAsync(task, line, new HashSet<LocationId>(), cancellationToken);
        }
    }

    /// <param name="requestedExclusions">Ubicaciones que no se sugieren además de las que ya hay guardadas como llenas para la línea
    /// (la novedad que se está reportando en esta misma transacción todavía no está guardada, por eso el llamador la pasa).</param>
    public async Task SuggestLineAsync(
        WarehouseTask task, WarehouseTaskLine line, IReadOnlySet<LocationId> requestedExclusions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(requestedExclusions);

        // Todo camino que recalcula (reclamar de nuevo, confirmación parcial, ubicación llena) descarta los bins ya reportados llenos
        // para la línea: sin esto, volver a reclamar o confirmar una parte volvía a sugerir un bin que el operario ya dijo que no cabe.
        var excluded = (await incidents.ListFullLocationsOfLineAsync(task.TenantId, line.Id, cancellationToken))
            .Select(id => new LocationId(id))
            .Concat(requestedExclusions)
            .ToHashSet();

        var profile = await profiles.FindAsync(task.TenantId, line.RequireVariant(), cancellationToken);
        var skipped = excluded.Append(line.FromLocationId).Select(location => location.Value).Distinct().ToList();
        var found = await candidates.FindAsync(
            task.TenantId,
            task.WarehouseId.Value,
            task.OwnerId.Value,
            line.RequireVariant(),
            line.LotId?.Value,
            skipped,
            null,
            cancellationToken);

        // Lo que falta, no lo planeado: tras una confirmación parcial el resto cabe o no cabe según lo que queda por llevar.
        var ranked = PutawayRanker.Rank(found, profile?.StorageClass, line.Remaining, line.FromLocationId, excluded);
        task.SuggestDestinations(line.Id, [.. ranked.Select(value => value.Candidate.Id)]);
    }
}
