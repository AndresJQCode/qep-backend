using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>Aplanado (S25): la clave del mapa <c>errors</c> es <c>Name</c> y no <c>Request.Name</c>.</summary>
public sealed record CreateEquipmentTypeCommand(Guid TenantId, string Name) : ICommand<EquipmentTypeDto>
{
    public static CreateEquipmentTypeCommand From(Guid tenantId, CreateEquipmentTypeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Un nombre ausente llega null aunque el record lo declare no nulo: se vuelve vacío para que lo atrape el validador.
        return new(tenantId, request.Name ?? string.Empty);
    }
}

/// <summary>El dominio lanza <see cref="ArgumentException"/> con un nombre vacío o largo, y eso sería un 500: el validador lo vuelve
/// 422 <c>validation.failed</c> con el campo.</summary>
public sealed class CreateEquipmentTypeValidator : AbstractValidator<CreateEquipmentTypeCommand>
{
    public CreateEquipmentTypeValidator() => RuleFor(command => command.Name).MustBeAnEquipmentName();
}

/// <summary>No hay comprobación previa del nombre: el índice único por <c>lower(name)</c> es la única autoridad (dos peticiones a la
/// vez la pasarían) y <c>WmsUnitOfWork</c> lo traduce a 409 <c>wms.equipment_type.name_taken</c>.</summary>
public sealed class CreateEquipmentTypeHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IEquipmentTypeSeeds seeds,
    IEquipmentTypeRepository types,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IValidator<CreateEquipmentTypeCommand> validator)
    : ICommandHandler<CreateEquipmentTypeCommand, EquipmentTypeDto>
{
    public async Task<EquipmentTypeDto> HandleAsync(CreateEquipmentTypeCommand command, CancellationToken cancellationToken)
    {
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.WarehouseManage, ct: cancellationToken);
        await seeds.EnsureAsync(command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        var now = clock.UtcNow;
        var type = EquipmentType.Create(Guid.CreateVersion7(), command.TenantId, command.Name, now);
        types.Add(type);

        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            EquipmentTypeCreated,
            Resources.EquipmentType,
            type.Id.ToString(),
            new Dictionary<string, string?> { ["equipmentTypeId"] = type.Id.ToString(), ["name"] = type.Name },
            now);

        await unitOfWork.SaveChangesAsync(cancellationToken);

        // Recién creado: ningún equipo lo usa todavía.
        return EquipmentRules.ToDto(type, inUse: false);
    }
}
