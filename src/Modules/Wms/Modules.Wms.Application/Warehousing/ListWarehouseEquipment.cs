using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Wms.Application;

public sealed record ListWarehouseEquipmentQuery(Guid TenantId, Guid WarehouseId) : IQuery<WarehouseEquipmentDto>;

/// <summary>Los equipos de una bodega, por código, con el nombre de su tipo para que la lista no cruce con el catálogo.</summary>
public sealed class ListWarehouseEquipmentHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IEquipmentRepository equipment,
    IEquipmentTypeRepository types)
    : IQueryHandler<ListWarehouseEquipmentQuery, WarehouseEquipmentDto>
{
    public async Task<WarehouseEquipmentDto> HandleAsync(ListWarehouseEquipmentQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.DocumentRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        await EquipmentRules.EnsureWarehouseAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);

        var items = await equipment.ListAsync(query.TenantId, query.WarehouseId, cancellationToken);
        var typeNames = (await types.ListAsync(query.TenantId, cancellationToken)).ToDictionary(usage => usage.Type.Id, usage => usage.Type.Name);

        // La FK garantiza que el tipo existe y el handler que es del tenant; el texto vacío sólo cubre una carrera con un borrado.
        return new WarehouseEquipmentDto(
            [.. items.Select(item => EquipmentRules.ToDto(item, typeNames.GetValueOrDefault(item.TypeId, string.Empty)))]);
    }
}
