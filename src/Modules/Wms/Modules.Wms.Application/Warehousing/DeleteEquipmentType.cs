using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

public sealed record DeleteEquipmentTypeCommand(Guid TenantId, Guid Id) : ICommand<bool>;

/// <summary>
/// Un tipo con equipos no se borra: 422 <c>wms.equipment_type.in_use</c> por la consulta previa y, si dos peticiones se cruzan, por la
/// FK <c>FK_equipment_type</c> (<c>WmsUnitOfWork</c>). Una semilla se borra igual si no está en uso, y no vuelve (S-7).
/// </summary>
public sealed class DeleteEquipmentTypeHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IEquipmentTypeSeeds seeds,
    IEquipmentTypeRepository types,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock)
    : ICommandHandler<DeleteEquipmentTypeCommand, bool>
{
    public async Task<bool> HandleAsync(DeleteEquipmentTypeCommand command, CancellationToken cancellationToken)
    {
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.WarehouseManage, ct: cancellationToken);
        // Sin esto, un tenant que nunca sembró borraría un tipo que luego la siembra perezosa volvería a crear.
        await seeds.EnsureAsync(command.TenantId, cancellationToken);

        var type = await types.FindAsync(command.TenantId, command.Id, cancellationToken)
            ?? throw WmsNotFound.EquipmentType(command.Id);

        if (await types.IsInUseAsync(command.TenantId, command.Id, cancellationToken))
        {
            throw new WmsDomainException(WmsErrorCodes.EquipmentTypeInUse, "The equipment type has equipment and cannot be removed.");
        }

        types.Remove(type);

        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            EquipmentTypeDeleted,
            Resources.EquipmentType,
            type.Id.ToString(),
            new Dictionary<string, string?> { ["equipmentTypeId"] = type.Id.ToString(), ["name"] = type.Name },
            clock.UtcNow);

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return true;
    }
}
