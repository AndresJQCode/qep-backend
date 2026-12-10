using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

public sealed record DeleteEquipmentCommand(Guid TenantId, Guid WarehouseId, Guid EquipmentId) : ICommand<bool>;

/// <summary>Un equipo se borra físicamente (§4.2): nada lo referencia todavía y su posición base vive en la misma fila, así que
/// desaparece del plano con él.</summary>
public sealed class DeleteEquipmentHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IEquipmentRepository equipment,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock)
    : ICommandHandler<DeleteEquipmentCommand, bool>
{
    public async Task<bool> HandleAsync(DeleteEquipmentCommand command, CancellationToken cancellationToken)
    {
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.WarehouseManage, warehouseId: command.WarehouseId, ct: cancellationToken);
        await EquipmentRules.EnsureWarehouseAsync(warehouses, command.TenantId, command.WarehouseId, cancellationToken);

        var item = await equipment.FindAsync(command.TenantId, command.WarehouseId, command.EquipmentId, cancellationToken)
            ?? throw WmsNotFound.Equipment(command.EquipmentId);
        equipment.Remove(item);

        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            EquipmentDeleted,
            Resources.Equipment,
            item.Id.ToString(),
            new Dictionary<string, string?>
            {
                ["equipmentId"] = item.Id.ToString(),
                ["warehouseId"] = item.WarehouseId.ToString(),
                ["code"] = item.Code,
                ["name"] = item.Name,
            },
            clock.UtcNow);

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return true;
    }
}
