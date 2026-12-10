using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Wms.Application;

public sealed record GetIntelligenceAiStatusQuery(Guid TenantId, Guid WarehouseId) : IQuery<IntelligenceAiStatusDto>;

/// <summary><c>GET /warehouses/{warehouseId}/intelligence/ai-status</c>. Orden: permiso → bodega del tenant (403) → el puerto. No
/// escribe nada.</summary>
public sealed class GetIntelligenceAiStatusHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IWarehouseAiAnalyst analyst)
    : IQueryHandler<GetIntelligenceAiStatusQuery, IntelligenceAiStatusDto>
{
    public async Task<IntelligenceAiStatusDto> HandleAsync(GetIntelligenceAiStatusQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.IntelligenceRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        await EquipmentRules.EnsureWarehouseAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);

        var availability = await analyst.DescribeAsync(query.TenantId, cancellationToken);
        return new IntelligenceAiStatusDto(availability.Available, availability.Reason);
    }
}
