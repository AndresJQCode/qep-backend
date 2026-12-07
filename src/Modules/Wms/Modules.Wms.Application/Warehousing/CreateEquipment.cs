using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>Aplanado (S25): la clave del mapa <c>errors</c> es <c>Code</c> y no <c>Request.Code</c>.</summary>
public sealed record CreateEquipmentCommand(
    Guid TenantId,
    Guid WarehouseId,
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
    EquipmentBasePositionDto? BasePosition) : ICommand<EquipmentDto>, IEquipmentFields
{
    public static CreateEquipmentCommand From(Guid tenantId, Guid warehouseId, CreateEquipmentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Un texto ausente llega null aunque el record lo declare no nulo: se vuelve vacío para que lo atrape el validador.
        return new(
            tenantId, warehouseId, request.Code ?? string.Empty, request.Name ?? string.Empty, request.TypeId, request.Quantity,
            request.MaxWeightKg, request.MaxVolumeL, request.LengthCm, request.WidthCm, request.HeightCm, request.Compartments,
            request.Restrictions, request.PickingModes, request.Status ?? string.Empty, request.BasePosition);
    }
}

public sealed class CreateEquipmentValidator : EquipmentFieldsValidator<CreateEquipmentCommand>;

/// <summary>No hay comprobación previa del código: el índice único <c>(warehouse_id, code)</c> es la única autoridad y
/// <c>WmsUnitOfWork</c> lo traduce a 409 <c>wms.equipment.code_taken</c>. El tipo sí se busca, porque la FK no mira el tenant (S-18).</summary>
public sealed class CreateEquipmentHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IEquipmentTypeRepository types,
    IEquipmentRepository equipment,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IValidator<CreateEquipmentCommand> validator)
    : ICommandHandler<CreateEquipmentCommand, EquipmentDto>
{
    public async Task<EquipmentDto> HandleAsync(CreateEquipmentCommand command, CancellationToken cancellationToken)
    {
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.WarehouseManage, warehouseId: command.WarehouseId, ct: cancellationToken);
        await EquipmentRules.EnsureWarehouseAsync(warehouses, command.TenantId, command.WarehouseId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var type = await EquipmentRules.RequireTypeAsync(types, command.TenantId, command.TypeId, cancellationToken);

        var now = clock.UtcNow;
        var item = Equipment.Create(
            Guid.CreateVersion7(),
            command.TenantId,
            command.WarehouseId,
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
        equipment.Add(item);

        var fields = EquipmentRules.Snapshot(item);
        fields["equipmentId"] = item.Id.ToString();
        fields["warehouseId"] = item.WarehouseId.ToString();
        auditRecorder.Record(
            command.TenantId, executionContext.SubjectId, WmsActorType.Human, EquipmentCreated, Resources.Equipment, item.Id.ToString(), fields, now);

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return EquipmentRules.ToDto(item, type.Name);
    }
}
