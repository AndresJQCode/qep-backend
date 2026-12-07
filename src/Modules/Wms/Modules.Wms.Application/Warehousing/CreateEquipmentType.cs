using BuildingBlocks.Application;
using FluentValidation;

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
