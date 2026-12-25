using FluentValidation;
using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>El cuerpo de <c>POST …/epics/{epicId}/delivery</c>: el día en que el cliente aceptó, quién y una nota opcional.</summary>
public sealed record RecordEpicDeliveryRequest(DateOnly? AcceptedOn, string? AcceptedByName, string? Note);

/// <summary>Texto libre ⇒ validador, aunque el dominio valide: los topes se miden recortados. Que la fecha no sea posterior a hoy no va acá:
/// «hoy» depende de la zona de la empresa y lo da el dominio (<c>Project.DeliverEpic</c>) con <c>validation.failed</c> en <c>AcceptedOn</c>.
/// Las claves del 422 quedan <c>acceptedOn</c>, <c>acceptedByName</c> y <c>note</c>.</summary>
public sealed class RecordEpicDeliveryValidator : AbstractValidator<RecordEpicDeliveryRequest>
{
    public RecordEpicDeliveryValidator()
    {
        RuleFor(request => request.AcceptedOn)
            .NotNull().WithMessage("Elige la fecha de la entrega.");
        RuleFor(request => request.AcceptedByName)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Escribe quién aceptó la entrega.")
            .Must(name => name!.Trim().Length <= PhaseDelivery.AcceptedByNameMaxLength)
            .WithMessage($"El nombre admite hasta {PhaseDelivery.AcceptedByNameMaxLength} caracteres.")
            .WithoutNullCharacter("El nombre tiene un carácter no permitido.");
        RuleFor(request => request.Note)
            .Must(note => note!.Trim().Length <= PhaseDelivery.NoteMaxLength)
            .When(request => request.Note is not null)
            .WithMessage($"La nota admite hasta {PhaseDelivery.NoteMaxLength} caracteres.")
            .WithoutNullCharacter("La nota tiene un carácter no permitido.");
    }
}

/// <summary>Los hitos que la entrega de una fase deja cobrables (tarjeta 802). El único sitio que lo decide.</summary>
internal static class ProjectPhaseMilestones
{
    /// <summary>Primero se quitan los ids repetidos dejando el primero <b>del plan entero</b>, como al marcar a mano (un hito del líder puede
    /// traer el id de una fase opcional aceptada), y sólo después se filtra por disparador y fase. En el orden del plan.</summary>
    public static IReadOnlyList<ProjectsBillingMilestone> Of(ProjectsBillingPlan plan, Guid phaseId) =>
        plan.Milestones
            .DistinctBy(milestone => milestone.Id)
            .Where(milestone => milestone.Trigger == ProjectMilestoneTrigger.PhaseDelivery && milestone.PhaseId == phaseId)
            .ToList();
}
