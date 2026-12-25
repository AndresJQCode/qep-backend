namespace Modules.Projects.Domain;

/// <summary>Las fechas propuestas, en el orden en que se armaron, y las historias que se propusieron con un día por no tener estimado.</summary>
public sealed record ProjectScheduleProposal(IReadOnlyList<StoryScheduleChange> Changes, IReadOnlyList<Guid> WithoutEstimate);

/// <summary>
/// Propuesta de fechas del cronograma (spec 2026-12-25, tarjeta 784) para las historias sin fechas. Cada responsable es una fila, sea cual sea la
/// épica; las historias sin responsable hacen una fila por épica, y las que no tienen ninguno de los dos, otra. Dentro de una fila van una tras otra
/// en días hábiles, desde el día que se pide; las que ya tienen fechas no la corren. No lee relojes ni calendarios: quien llama le entrega los días
/// no laborables de <see cref="CalendarWindow"/>.
/// </summary>
public static class ProjectScheduleSuggestion
{
    /// <summary>Las historias sin ninguna de las dos fechas y fuera de <c>Done</c>, por posición de la épica (sin épica, al final) y por número. Es un
    /// orden total: no depende de cómo lleguen las colecciones.</summary>
    public static IReadOnlyList<ProjectStory> CandidatesOf(Project project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var positions = project.Epics.ToDictionary(epic => epic.Id, epic => epic.Position);
        return project.Stories
            .Where(story => story.StartDate is null && story.DueDate is null && story.Column != StoryColumn.Done)
            .OrderBy(story => story.EpicId is { } epicId ? positions[epicId] : int.MaxValue)
            .ThenBy(story => story.Number)
            .ToList();
    }

    /// <summary>De <paramref name="startsOn"/> a <see cref="ProjectSchedule.HorizonYears"/> años después, topada en el último día de
    /// <see cref="DateOnly"/>.</summary>
    public static ProjectScheduleRange CalendarWindow(DateOnly startsOn) =>
        new(
            startsOn,
            startsOn.Year > DateOnly.MaxValue.Year - ProjectSchedule.HorizonYears
                ? DateOnly.MaxValue
                : startsOn.AddYears(ProjectSchedule.HorizonYears));

    /// <summary>Propone las fechas de <see cref="CandidatesOf"/>. Cada historia dura sus minutos estimados entre las horas por día, hacia arriba; sin
    /// estimado (nada o cero minutos), un día. Lo que no cabe en la ventana es <c>validation.failed</c> en <c>HoursPerDay</c>.</summary>
    public static ProjectScheduleProposal Propose(
        Project project, DateOnly startsOn, int hoursPerDay, IReadOnlyCollection<DateOnly> nonWorkingDays)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(nonWorkingDays);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(hoursPerDay);

        var workingDays = WorkingDaysOf(CalendarWindow(startsOn), nonWorkingDays.ToHashSet());
        var minutesPerDay = hoursPerDay * 60L;
        // La posición, en workingDays, del siguiente día libre de cada fila.
        var lines = new Dictionary<(Guid? Assignee, Guid? Epic), long>();
        var changes = new List<StoryScheduleChange>();
        var withoutEstimate = new List<Guid>();
        foreach (var story in CandidatesOf(project))
        {
            var line = story.AssigneeMemberId is { } assignee ? (assignee, (Guid?)null) : ((Guid?)null, story.EpicId);
            var minutes = project.EstimatedMinutesOf(story) ?? 0;
            var days = 1L;
            if (minutes > 0)
            {
                days = (minutes + minutesPerDay - 1) / minutesPerDay;
            }
            else
            {
                withoutEstimate.Add(story.Id);
            }

            var first = lines.GetValueOrDefault(line);
            var last = first + days - 1;
            if (last >= workingDays.Count)
            {
                throw DoesNotFit();
            }

            changes.Add(new StoryScheduleChange(story.Id, workingDays[(int)first], workingDays[(int)last]));
            lines[line] = last + 1;
        }

        return new ProjectScheduleProposal(changes, withoutEstimate);
    }

    // Por número de día: no desborda aunque la ventana termine en el último día de DateOnly.
    private static List<DateOnly> WorkingDaysOf(ProjectScheduleRange window, HashSet<DateOnly> nonWorkingDays)
    {
        var days = new List<DateOnly>();
        for (var number = window.StartsOn.DayNumber; number <= window.EndsOn.DayNumber; number++)
        {
            var day = DateOnly.FromDayNumber(number);
            if (!nonWorkingDays.Contains(day))
            {
                days.Add(day);
            }
        }

        return days;
    }

    private static ProjectsDomainException DoesNotFit() =>
        new(
            ProjectsErrorCodes.ValidationFailed,
            "The proposed work does not fit in the calendar window.",
            new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["HoursPerDay"] =
                [
                    "El trabajo no cabe en los cinco años siguientes a esa fecha. Sube las horas por día, revisa los estimados o elige una fecha de inicio anterior.",
                ],
            });
}
