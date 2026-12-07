using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>Aplanado como <see cref="CreateEquipmentTypeCommand"/> (S25).</summary>
public sealed record UpdateEquipmentTypeCommand(Guid TenantId, Guid Id, string Name, long Version) : ICommand<EquipmentTypeDto>
{
    public static UpdateEquipmentTypeCommand From(Guid tenantId, Guid id, UpdateEquipmentTypeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new(tenantId, id, request.Name ?? string.Empty, request.Version);
    }
}

public sealed class UpdateEquipmentTypeValidator : AbstractValidator<UpdateEquipmentTypeCommand>
{
    public UpdateEquipmentTypeValidator() => RuleFor(command => command.Name).MustBeAnEquipmentName();
}

/// <summary>Renombrar una semilla la deja como semilla (S-5). Renombrar a la misma palabra con otra capitalización es válido (S-4).</summary>
public sealed class UpdateEquipmentTypeHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IEquipmentTypeSeeds seeds,
    IEquipmentTypeRepository types,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IValidator<UpdateEquipmentTypeCommand> validator)
    : ICommandHandler<UpdateEquipmentTypeCommand, EquipmentTypeDto>
{
    public async Task<EquipmentTypeDto> HandleAsync(UpdateEquipmentTypeCommand command, CancellationToken cancellationToken)
    {
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.WarehouseManage, ct: cancellationToken);
        await seeds.EnsureAsync(command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        var type = await types.FindAsync(command.TenantId, command.Id, cancellationToken)
            ?? throw WmsNotFound.EquipmentType(command.Id);
        WmsVersions.Ensure(type.Version, command.Version);

        var before = type.Name;
        var now = clock.UtcNow;
        type.Rename(command.Name, now);

        // Sólo lo que cambió, y el id aparte (§10.3 de WMS): un PUT sin cambios sube la versión y audita sólo el id (S-20).
        var changed = new Dictionary<string, string?> { ["equipmentTypeId"] = type.Id.ToString() };
        if (before != type.Name)
        {
            changed["name"] = type.Name;
        }

        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            EquipmentTypeUpdated,
            Resources.EquipmentType,
            type.Id.ToString(),
            changed,
            now);

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return EquipmentRules.ToDto(type, await types.IsInUseAsync(command.TenantId, type.Id, cancellationToken));
    }
}
