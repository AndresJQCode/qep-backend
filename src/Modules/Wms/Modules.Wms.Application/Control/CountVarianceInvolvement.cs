using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

/// <summary>
/// Quién no aprueba el ajuste de un conteo, además de quien lo reportó como <c>CountVariance</c> (DA-17, DA-47): quienes reportaron lo
/// que el <c>Count</c> de origen verificaba, quienes contaron en los conteos que rehace (<c>recount_task_id</c>) y quienes contaron por
/// RFID cualquiera de ellos. Cuentan también los rehechos por un <c>Count</c> de la misma clave que se canceló. Si hubo un conteo por
/// RFID, también quienes reportaron cualquier novedad de la misma clave: ahí no hay un <c>Count</c> que la haya enlazado.
/// </summary>
public sealed class CountVarianceInvolvement(
    IIncidentRepository incidents,
    IRfidCountRepository rfidCounts,
    IWarehouseRepository warehouses)
{
    /// <summary>Las membresías que no aprueban, sin repetir. <see cref="Guid.Empty"/>, el sistema, no viene.</summary>
    public async Task<IReadOnlyList<Guid>> ListAsync(Adjustment adjustment, Incident variance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(adjustment);
        ArgumentNullException.ThrowIfNull(variance);
        var tenantId = adjustment.TenantId;
        var involved = new HashSet<Guid>();
        IReadOnlyList<CountTrace> sameKey = [];
        if (variance.LocationId is { } location && variance.VariantId is { } variant)
        {
            var key = new StockKey(
                variance.OwnerId.Value,
                location.Value,
                variant,
                variance.LotId?.Value,
                variance.StockStatus ?? StockStatus.Available);
            var atDock = await BlindCountOnHand.AtReceivingDockAsync(
                warehouses, tenantId, adjustment.WarehouseId.Value, key.LocationId, cancellationToken);
            sameKey = await incidents.ListTracesOfKeyAsync(
                tenantId, key, BlindCount.StatusesCountedWith(key.Status, atDock), cancellationToken);
        }

        // Si el recuento se canceló, el conteo que sigue no trae enlazadas las diferencias que aquél rehacía: se toman por la clave.
        List<CountTrace> recounted = [.. sameKey.Where(trace => trace.RecountWasCancelled)];
        if (variance.SourceTaskId is { } countTaskId)
        {
            involved.UnionWith(await incidents.ListReportersVerifiedByAsync(tenantId, countTaskId, cancellationToken));
            recounted.AddRange(await incidents.ListTracesOfRecountAsync(tenantId, countTaskId, cancellationToken));
        }

        involved.UnionWith(recounted.Select(trace => trace.ReportedBy));
        var counters = await rfidCounts.ListCountersAsync(
            tenantId,
            [adjustment.Id, .. recounted.Select(trace => trace.AdjustmentId).OfType<Guid>()],
            [.. recounted.Select(trace => trace.SourceTaskId).Append(variance.SourceTaskId).OfType<Guid>()],
            cancellationToken);
        involved.UnionWith(counters);

        if (variance.SourceTaskId is null || counters.Count > 0)
        {
            involved.UnionWith(sameKey.Select(trace => trace.ReportedBy));

            // Los que quedaron viejos sobre esta clave: también quien los contó por RFID, o mandó a contar su Count, aunque no los haya
            // reportado.
            CountTrace[] stale = [.. sameKey.Where(trace => trace.WasRecounted)];
            if (stale.Length > 0)
            {
                involved.UnionWith(await rfidCounts.ListCountersAsync(
                    tenantId,
                    [.. stale.Select(trace => trace.AdjustmentId).OfType<Guid>()],
                    [.. stale.Select(trace => trace.SourceTaskId).OfType<Guid>()],
                    cancellationToken));
            }
        }

        involved.Remove(Guid.Empty);
        return [.. involved];
    }
}
