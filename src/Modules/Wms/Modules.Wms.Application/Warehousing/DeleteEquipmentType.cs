using BuildingBlocks.Application;

namespace Modules.Wms.Application;

public sealed record DeleteEquipmentTypeCommand(Guid TenantId, Guid Id) : ICommand<bool>;
