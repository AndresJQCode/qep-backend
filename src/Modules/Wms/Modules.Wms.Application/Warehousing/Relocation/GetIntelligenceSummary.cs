using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Wms.Application;

public sealed record GetIntelligenceSummaryQuery(Guid TenantId, Guid WarehouseId) : IQuery<IntelligenceSummaryDto>;

/// <summary>
/// <c>GET /warehouses/{warehouseId}/intelligence/summary</c> (spec 2026-12-07 §6.9). Orden: permiso → bodega del tenant (403, nunca
/// 404) → la foto de la bodega (422 <c>wms.relocation.no_layout</c> sin plano; el perfil es opcional) → indicadores. No escribe.
/// </summary>
public sealed class GetIntelligenceSummaryHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    RelocationSnapshotLoader loader,
    IClock clock)
    : IQueryHandler<GetIntelligenceSummaryQuery, IntelligenceSummaryDto>
{
    public async Task<IntelligenceSummaryDto> HandleAsync(GetIntelligenceSummaryQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.IntelligenceRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        await EquipmentRules.EnsureWarehouseAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);

        var snapshot = await loader.LoadAsync(query.TenantId, query.WarehouseId, clock.UtcNow, cancellationToken);

        return RelocationMetricsCalculator.Summarize(snapshot);
    }
}
