using BuildingBlocks.Application;
using FluentValidation;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Aplanado: la clave del mapa <c>errors</c> es <c>Objective</c> y no <c>Request.Objective</c>.</summary>
public sealed record CreateRelocationProposalCommand(
    Guid TenantId,
    Guid WarehouseId,
    string? Objective,
    string? Scope,
    int? MaxMoves,
    bool ComfortLevelsOnly,
    bool SameAisleOnly) : ICommand<RelocationProposalDto>
{
    public static CreateRelocationProposalCommand From(Guid tenantId, Guid warehouseId, CreateRelocationProposalRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new(
            tenantId,
            warehouseId,
            request.Objective,
            request.Scope,
            request.MaxMoves,
            request.Rules?.ComfortLevelsOnly ?? false,
            request.Rules?.SameAisleOnly ?? false);
    }
}

/// <summary>Los enums se aceptan sólo por su nombre exacto (<see cref="LocationRules.TryParse{TEnum}"/>).</summary>
public sealed class CreateRelocationProposalValidator : AbstractValidator<CreateRelocationProposalCommand>
{
    public CreateRelocationProposalValidator()
    {
        RuleFor(command => command.Objective)
            .Must(value => LocationRules.TryParse<RelocationObjective>(value, out _))
            .WithMessage("Elige un objetivo: LessTravel, Ergonomics o Balance.");
        RuleFor(command => command.Scope)
            .Must(value => LocationRules.TryParse<RelocationScope>(value, out _))
            .WithMessage("Elige un alcance: ClassA, ClassAB o All.");
        RuleFor(command => command.MaxMoves)
            .Must(value => value is >= 1 and <= RelocationProposal.MaxMovesLimit)
            .WithMessage($"El máximo de movimientos va de 1 a {RelocationProposal.MaxMovesLimit}.");
    }
}
