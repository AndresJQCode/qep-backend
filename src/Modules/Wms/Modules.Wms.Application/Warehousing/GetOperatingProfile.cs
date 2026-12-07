using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Wms.Application;

public sealed record GetOperatingProfileQuery(Guid TenantId, Guid WarehouseId) : IQuery<OperatingProfileDto>;

/// <summary>
/// <c>GET /warehouses/{warehouseId}/operating-profile</c> (spec 2026-12-07 §3.4). Orden: permiso → bodega del tenant (403, nunca 404:
/// el 404 confirmaría que el id existe en otro tenant) → lectura entera. No escribe.
/// </summary>
public sealed class GetOperatingProfileHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    OperatingProfileComposer composer)
    : IQueryHandler<GetOperatingProfileQuery, OperatingProfileDto>
{
    public async Task<OperatingProfileDto> HandleAsync(GetOperatingProfileQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.IntelligenceRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        await EquipmentRules.EnsureWarehouseAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);

        return await composer.ComposeAsync(query.TenantId, query.WarehouseId, cancellationToken);
    }
}
