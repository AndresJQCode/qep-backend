using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>Aplanado como <see cref="CreateEquipmentCommand"/> (S25). La bodega viene de la ruta y no se puede cambiar (S-17).</summary>
public sealed record UpdateEquipmentCommand(
    Guid TenantId,
    Guid WarehouseId,
    Guid EquipmentId,
    string Code,
    string Name,
    Guid TypeId,
    int Quantity,
    decimal? MaxWeightKg,
    decimal? MaxVolumeL,
    decimal? LengthCm,
    decimal? WidthCm,
    decimal? HeightCm,
    int? Compartments,
    IReadOnlyList<string>? Restrictions,
    IReadOnlyList<string>? PickingModes,
    string Status,
    EquipmentBasePositionDto? BasePosition,
    long Version) : ICommand<EquipmentDto>, IEquipmentFields
{
    public static UpdateEquipmentCommand From(Guid tenantId, Guid warehouseId, Guid equipmentId, UpdateEquipmentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new(
            tenantId, warehouseId, equipmentId, request.Code ?? string.Empty, request.Name ?? string.Empty, request.TypeId, request.Quantity,
            request.MaxWeightKg, request.MaxVolumeL, request.LengthCm, request.WidthCm, request.HeightCm, request.Compartments,
            request.Restrictions, request.PickingModes, request.Status ?? string.Empty, request.BasePosition, request.Version);
    }
}

public sealed class UpdateEquipmentValidator : EquipmentFieldsValidator<UpdateEquipmentCommand>;

/// <summary>El <c>PUT</c> reemplaza la ficha entera y no cambia la bodega (S-17). Un equipo de otra bodega del mismo tenant es 404
/// (DP-1), no 403: la bodega de la ruta ya se comprobó.</summary>
public sealed class UpdateEquipmentHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IEquipmentTypeRepository types,
    IEquipmentRepository equipment,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IValidator<UpdateEquipmentCommand> validator)
    : ICommandHandler<UpdateEquipmentCommand, EquipmentDto>
{
    public async Task<EquipmentDto> HandleAsync(UpdateEquipmentCommand command, CancellationToken cancellationToken)
    {
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.WarehouseManage, warehouseId: command.WarehouseId, ct: cancellationToken);
        await EquipmentRules.EnsureWarehouseAsync(warehouses, command.TenantId, command.WarehouseId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        var item = await equipment.FindAsync(command.TenantId, command.WarehouseId, command.EquipmentId, cancellationToken)
            ?? throw WmsNotFound.Equipment(command.EquipmentId);
        WmsVersions.Ensure(item.Version, command.Version);
        var type = await EquipmentRules.RequireTypeAsync(types, command.TenantId, command.TypeId, cancellationToken);

        var before = EquipmentRules.Snapshot(item);
        var now = clock.UtcNow;
        item.Update(
            command.TypeId,
            command.Code,
            command.Name,
            command.Quantity,
            command.MaxWeightKg,
            command.MaxVolumeL,
            command.LengthCm,
            command.WidthCm,
            command.HeightCm,
            command.Compartments,
            EquipmentRules.ParseAll<EquipmentRestriction>(command.Restrictions),
            EquipmentRules.ParseAll<PickingMode>(command.PickingModes),
            LocationRules.Parse<EquipmentStatus>(command.Status),
            EquipmentRules.ToDomain(command.BasePosition),
            now);

        // El id y la bodega van siempre, y además sólo lo que cambió. Un PUT sin cambios audita sólo el id (S-20).
        var changed = new Dictionary<string, string?>
        {
            ["equipmentId"] = item.Id.ToString(),
            ["warehouseId"] = item.WarehouseId.ToString(),
        };
        foreach (var field in EquipmentRules.Diff(before, EquipmentRules.Snapshot(item)))
        {
            changed[field.Key] = field.Value;
        }

        auditRecorder.Record(
            command.TenantId, executionContext.SubjectId, WmsActorType.Human, EquipmentUpdated, Resources.Equipment, item.Id.ToString(), changed, now);

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return EquipmentRules.ToDto(item, type.Name);
    }
}
