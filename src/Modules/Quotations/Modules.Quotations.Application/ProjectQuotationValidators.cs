using FluentValidation;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

// Spec 2026-12-15 §2. Texto libre ⇒ validador, aunque el dominio valide (CLAUDE.md): el dominio da el código, el validador da el
// campo. Públicos a propósito: AddValidatorsFromAssemblyContaining sólo registra los tipos públicos, y un validador que no se
// registra deja el endpoint sin validar. Las claves son la ruta CLR del cuerpo; ApiExceptionHandler las baja a camelCase.

/// <summary>La cabecera de una cotización de proyecto, la misma al crear y al editar: nombre y pedido del cliente con texto, y el
/// líder y el estimador elegidos. Que sean membresías activas lo comprueba <see cref="ProjectPlanMembers"/>.</summary>
public abstract class ProjectQuotationHeaderValidator<TRequest> : AbstractValidator<TRequest>
    where TRequest : IProjectQuotationHeaderRequest
{
    protected ProjectQuotationHeaderValidator()
    {
        RuleFor(request => request.Name)
            .Cascade(CascadeMode.Stop)
            .Must(name => !string.IsNullOrWhiteSpace(name)).WithMessage("Escribe el nombre del proyecto.")
            .Must(name => name!.Trim().Length <= ProjectPlanLimits.NameMaxLength)
            .WithMessage($"El nombre del proyecto admite hasta {ProjectPlanLimits.NameMaxLength} caracteres.");
        RuleFor(request => request.ClientRequest)
            .Cascade(CascadeMode.Stop)
            .Must(text => !string.IsNullOrWhiteSpace(text)).WithMessage("Escribe lo que pidió el cliente.")
            .Must(text => text!.Trim().Length <= ProjectPlanLimits.ClientRequestMaxLength)
            .WithMessage($"Lo que pidió el cliente admite hasta {ProjectPlanLimits.ClientRequestMaxLength} caracteres.");
        RuleFor(request => request.LeadMemberId)
            .Must(id => id is { } value && value != Guid.Empty).WithMessage("Elige quién lidera la cotización.");
        RuleFor(request => request.EstimatorMemberId)
            .Must(id => id is { } value && value != Guid.Empty).WithMessage("Elige quién estima el alcance.");
    }
}

public sealed class CreateProjectQuotationValidator : ProjectQuotationHeaderValidator<CreateProjectQuotationRequest>
{
    public CreateProjectQuotationValidator() =>
        RuleFor(request => request.ClientId)
            .Must(id => id is { } value && value != Guid.Empty).WithMessage("Elige el cliente de la cotización.");
}

public sealed class UpdateProjectQuotationValidator : ProjectQuotationHeaderValidator<UpdateProjectQuotationRequest>;
