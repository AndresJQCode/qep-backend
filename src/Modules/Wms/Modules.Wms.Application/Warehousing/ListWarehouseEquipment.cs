using BuildingBlocks.Application;

namespace Modules.Wms.Application;

public sealed record ListWarehouseEquipmentQuery(Guid TenantId, Guid WarehouseId) : IQuery<WarehouseEquipmentDto>;
