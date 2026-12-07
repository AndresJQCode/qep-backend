using BuildingBlocks.Application;
using FluentValidation;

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
