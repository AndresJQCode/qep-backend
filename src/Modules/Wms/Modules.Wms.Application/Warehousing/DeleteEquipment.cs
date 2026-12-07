using BuildingBlocks.Application;

namespace Modules.Wms.Application;

public sealed record DeleteEquipmentCommand(Guid TenantId, Guid WarehouseId, Guid EquipmentId) : ICommand<bool>;
