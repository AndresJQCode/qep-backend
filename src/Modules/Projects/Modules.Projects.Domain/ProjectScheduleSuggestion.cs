namespace Modules.Projects.Domain;

/// <summary>Las fechas propuestas, en el orden en que se armaron (una anterior sale antes que la que depende de ella), las historias que se
/// propusieron con un día por no tener estimado y los choques que quedarían con historias que ya tenían fechas.</summary>
public sealed record ProjectScheduleProposal(
    IReadOnlyList<StoryScheduleChange> Changes, IReadOnlyList<Guid> WithoutEstimate, IReadOnlyList<StoryDependencyConflict> Conflicts);

/// <summary>
/// Propuesta de fechas del cronograma (spec 2026-12-25, tarjeta 784) para las historias sin fechas. Cada responsable es una fila, sea cual sea la
/// épica; las historias sin responsable hacen una fila por épica, y las que no tienen ninguno de los dos, otra. Dentro de una fila van una tras otra
/// en días hábiles, desde el día que se pide; las que ya tienen fechas no la corren. Una historia empieza además después del fin de las que
/// ella depende (tarjeta 872). No lee relojes ni calendarios: quien llama le entrega los días no laborables de <see cref="CalendarWindow"/>.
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
    /// estimado (nada o cero minutos), un día. Se recorren en orden de dependencias y, dentro de él, en el de <see cref="CandidatesOf"/>. Cada una
    /// empieza en el mayor entre el siguiente día libre de su fila y el primer día hábil después del fin más tardío de sus anteriores (una hecha no
    /// cuenta); el hueco que deja la espera no se rellena. Las que ya tienen fechas no se mueven: si la propuesta las deja en choque, viajan en
    /// <c>Conflicts</c>. Lo que no cabe en la ventana es <c>validation.failed</c> en <c>HoursPerDay</c>.</summary>
    public static ProjectScheduleProposal Propose(
        Project project, DateOnly startsOn, int hoursPerDay, IReadOnlyCollection<DateOnly> nonWorkingDays)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(nonWorkingDays);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(hoursPerDay);

        var workingDays = ProjectSchedule.WorkingDaysOf(CalendarWindow(startsOn), nonWorkingDays.ToHashSet()).ToArray();
        var graph = new StoryDependencyGraph(project.Stories);
        var dates = project.Stories.ToDictionary(story => story.Id, ProjectScheduleShift.DatesOf);
        var minutesPerDay = hoursPerDay * 60L;
        var lines = new Dictionary<(Guid? Assignee, Guid? Epic), Cursor>();
        var proposed = new Dictionary<Guid, Cursor>();
        var changes = new List<StoryScheduleChange>();
        var withoutEstimate = new List<Guid>();
        foreach (var story in graph.InDependencyOrder(CandidatesOf(project)))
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

            var cursor = lines.GetValueOrDefault(line);
            var previous = graph.PreviousOf(story).ToList();
            var (first, heldBy) = (cursor.Next, cursor.HeldBy);
            var latest = ProjectScheduleShift.LatestPreviousOf(previous, dates);
            if (latest is not null)
            {
                long after = ProjectSchedule.CountWorkingDaysThrough(workingDays, ProjectScheduleShift.EndOf(dates[latest.Id])!.Value);
                if (after > first)
                {
                    first = after;
                    // Si la anterior es otra propuesta, el origen es el suyo; si no, es ella, que ya tenía fecha.
                    heldBy = proposed.TryGetValue(latest.Id, out var held) ? held.HeldBy : latest;
                }
            }

            // Las anteriores con fecha guardada no están en `proposed` y no cuentan; las propuestas cuentan todas, no sólo la que termina más tarde.
            var firstUnheld = previous
                .Select(other => proposed.GetValueOrDefault(other.Id).NextUnheld)
                .Append(cursor.NextUnheld)
                .Max();

            var last = first + days - 1;
            if (last >= workingDays.Length)
            {
                // Si sin las fechas guardadas cabía, casi siempre esa fecha es el error: se nombra en vez de mandar a cambiar la de inicio.
                throw heldBy is not null && firstUnheld + days <= workingDays.Length
                    ? DoesNotFitAfter(story, heldBy)
                    : DoesNotFit();
            }

            var change = new StoryScheduleChange(story.Id, workingDays[(int)first], workingDays[(int)last]);
            changes.Add(change);
            dates[story.Id] = change;
            lines[line] = proposed[story.Id] = new Cursor(last + 1, firstUnheld + days, heldBy);
        }

        var conflicts = ProjectScheduleShift.ConflictsTouching(
            project, dates, changes.Select(change => change.StoryId).ToHashSet());
        return new ProjectScheduleProposal(changes, withoutEstimate, conflicts);
    }

    /// <summary>Dónde queda libre una fila, o termina una historia propuesta, como posición en los días hábiles: <paramref name="Next"/> es el
    /// siguiente día; <paramref name="NextUnheld"/>, el que sería si las fechas guardadas no contaran; <paramref name="HeldBy"/>, la historia
    /// con fecha de la que viene la espera, o <c>null</c>.</summary>
    private readonly record struct Cursor(long Next, long NextUnheld, ProjectStory? HeldBy);

    private static ProjectsDomainException DoesNotFit() =>
        DoesNotFit(
            "El trabajo no cabe en los cinco años siguientes a esa fecha. Sube las horas por día, revisa los estimados o elige una fecha de inicio anterior.");

    private static ProjectsDomainException DoesNotFitAfter(ProjectStory story, ProjectStory previous) =>
        DoesNotFit(
            $"{story.Key} no se puede proponer después de {previous.Key}: no cabe en los cinco años siguientes a la fecha de inicio. "
            + $"Revisa las fechas de {previous.Key}.");

    private static ProjectsDomainException DoesNotFit(string message) =>
        new(
            ProjectsErrorCodes.ValidationFailed,
            "The proposed work does not fit in the calendar window.",
            new Dictionary<string, string[]>(StringComparer.Ordinal) { ["HoursPerDay"] = [message] });
}
