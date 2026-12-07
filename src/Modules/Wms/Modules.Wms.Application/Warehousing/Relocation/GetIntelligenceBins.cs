using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Wms.Application;

public sealed record GetIntelligenceBinsQuery(Guid TenantId, Guid WarehouseId) : IQuery<IntelligenceBinsDto>;

/// <summary>
/// <c>GET /warehouses/{warehouseId}/intelligence/bins</c> (spec 2026-12-07, inteligencia por ubicación). Mismo orden que el resumen:
/// permiso → bodega del tenant (403, nunca 404) → la foto de la bodega (422 <c>wms.relocation.no_layout</c> sin plano; el perfil es
/// opcional) → cifras por ubicación. No escribe.
/// </summary>
public sealed class GetIntelligenceBinsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    RelocationSnapshotLoader loader,
    IClock clock)
    : IQueryHandler<GetIntelligenceBinsQuery, IntelligenceBinsDto>
{
    public async Task<IntelligenceBinsDto> HandleAsync(GetIntelligenceBinsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.IntelligenceRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        await EquipmentRules.EnsureWarehouseAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);

        var snapshot = await loader.LoadAsync(query.TenantId, query.WarehouseId, clock.UtcNow, cancellationToken);

        return RelocationMetricsCalculator.Bins(snapshot);
    }
}
