using FluentValidation;
using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>El cuerpo de <c>PUT …/schedule</c>. Todo es anulable para que lo ausente responda 422 con su campo y no 400.</summary>
public sealed record SaveProjectScheduleRequest(IReadOnlyList<ProjectScheduleChangeRequest?>? Changes);

/// <summary>Las fechas que una historia debe quedar teniendo: el par completo, así que una fecha ausente es <c>null</c> y la borra. La pantalla
/// manda la fila entera, a diferencia del <c>PUT</c> de una historia, que conserva <c>startDate</c> cuando no viene.</summary>
public sealed record ProjectScheduleChangeRequest(Guid? StoryId, DateOnly? StartDate, DateOnly? DueDate);

/// <summary>La forma del cuerpo: el 422 con campo. Que cada historia sea del proyecto lo decide el agregado, que es quien las conoce.</summary>
public sealed class SaveProjectScheduleValidator : AbstractValidator<SaveProjectScheduleRequest>
{
    public SaveProjectScheduleValidator()
    {
        RuleFor(request => request.Changes)
            .Cascade(CascadeMode.Stop)
            .NotEmpty()
            .WithMessage("Envía al menos un cambio.")
            .Must(changes => changes!.Count <= ProjectSchedule.MaxChanges)
            .WithMessage($"Puedes guardar hasta {ProjectSchedule.MaxChanges} cambios a la vez.")
            .Must(HaveNoRepeatedStory)
            .WithMessage("Hay historias repetidas en la lista.");

        // Con más de MaxChanges sale un solo error y ninguna regla por fila corre.
        RuleForEach(request => request.Changes)
            .NotNull()
            .ChildRules(row =>
            {
                row.RuleFor(item => item!.StoryId)
                    .NotNull()
                    .WithMessage("Indica la historia.")
                    .NotEqual(Guid.Empty)
                    .WithMessage("Indica la historia.");
                row.RuleFor(item => item!.StartDate)
                    .Must((item, startDate) => !ProjectStory.StartsAfterDue(startDate, item!.DueDate))
                    .WithMessage(ProjectStory.StartAfterDueMessage);
            })
            .When(request => request.Changes is null || request.Changes.Count <= ProjectSchedule.MaxChanges);
    }

    /// <summary>Las filas nulas y sin historia no cuentan: ya salen marcadas en su campo.</summary>
    private static bool HaveNoRepeatedStory(IReadOnlyList<ProjectScheduleChangeRequest?>? changes)
    {
        var ids = changes!.Select(change => change?.StoryId).OfType<Guid>().Where(id => id != Guid.Empty).ToList();
        return ids.Distinct().Count() == ids.Count;
    }
}
