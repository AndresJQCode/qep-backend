using BuildingBlocks.Application;

namespace Modules.Wms.Application;

public sealed record ListEquipmentTypesQuery(Guid TenantId) : IQuery<EquipmentTypesDto>;
