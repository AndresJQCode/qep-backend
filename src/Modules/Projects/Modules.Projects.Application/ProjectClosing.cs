using FluentValidation;
using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>El cuerpo de <c>POST …/close</c>: el día en que se cerró y una nota opcional.</summary>
public sealed record CloseProjectRequest(DateOnly? ClosedOn, string? Note);

/// <summary>El cuerpo de <c>POST …/cancel</c>.</summary>
public sealed record CancelProjectRequest(string? Reason);

/// <summary>Texto libre ⇒ validador, aunque el dominio valide: el tope se mide recortado. Que la fecha no sea posterior a hoy no va acá: «hoy»
/// depende de la zona de la empresa y lo da el dominio (<c>Project.Close</c>) con <c>validation.failed</c> en <c>ClosedOn</c>. Las claves del 422
/// quedan <c>closedOn</c> y <c>note</c>.</summary>
public sealed class CloseProjectValidator : AbstractValidator<CloseProjectRequest>
{
    public CloseProjectValidator()
    {
        RuleFor(request => request.ClosedOn)
            .NotNull().WithMessage("Elige la fecha de cierre.");
        RuleFor(request => request.Note).OptionalNote(Project.ClosingNoteMaxLength);
    }
}

/// <summary>El motivo es obligatorio. La clave del 422 queda <c>reason</c>.</summary>
public sealed class CancelProjectValidator : AbstractValidator<CancelProjectRequest>
{
    public CancelProjectValidator() => RuleFor(request => request.Reason).Reason(Project.CancelReasonMaxLength);
}
