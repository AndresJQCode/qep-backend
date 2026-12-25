namespace Modules.Projects.Domain;

/// <summary>Una historia que empieza antes de que termine alguna de la que depende.</summary>
public sealed record StoryDependencyConflict(Guid StoryId, Guid DependsOnStoryId);

/// <summary>Las fechas que la vista previa muestra para una historia; <see cref="Moved"/> es <c>true</c> si la corrió la cadena.</summary>
public sealed record ShiftedStory(Guid StoryId, DateOnly? StartDate, DateOnly? DueDate, bool Moved);

/// <summary>El resultado de un corrimiento: las filas que cambian, los choques que quedan y el último día de las historias.</summary>
public sealed record ProjectScheduleShiftResult(
    IReadOnlyList<ShiftedStory> Changes, IReadOnlyList<StoryDependencyConflict> Conflicts, DateOnly? StoriesEndOn);

/// <summary>Las fechas de las historias frente a sus dependencias (tarjeta 786). Puro: sin reloj ni puertos.</summary>
public static class ProjectScheduleShift
{
    /// <summary>La única regla de choque. «Termina el día X» incluye todo el día X, así que la dependiente puede empezar desde el siguiente. El
    /// fin de la anterior es su fecha objetivo y, sin ella, su inicio; el inicio de la dependiente es su fecha de inicio y, sin ella, su fecha
    /// objetivo. Una anterior hecha ya terminó, y sin fechas de un lado no se sabe: ninguna de las dos choca. No necesita calendario.</summary>
    public static bool Clash(StoryScheduleChange dependent, StoryScheduleChange previous, bool previousDone)
    {
        ArgumentNullException.ThrowIfNull(dependent);
        ArgumentNullException.ThrowIfNull(previous);
        var start = dependent.StartDate ?? dependent.DueDate;
        var end = EndOf(previous);
        return !previousDone && start <= end;
    }

    /// <summary>Los choques con las fechas guardadas, por número de la dependiente y luego de la anterior.</summary>
    public static IReadOnlyList<StoryDependencyConflict> ConflictsOf(Project project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return ConflictsOf(project, project.Stories.ToDictionary(story => story.Id, DatesOf));
    }

    /// <summary>Los días de calendario que hacen falta para correr las historias; <c>null</c> si ninguna fila choca con una dependiente que se pueda
    /// mover, porque entonces no se corre nada. Van del fin más tardío de esas filas, <see cref="ProjectSchedule.HorizonYears"/> años hacia cada
    /// lado, topados en los extremos de <see cref="DateOnly"/>.</summary>
    public static ProjectScheduleRange? CalendarWindow(Project project, IReadOnlyList<StoryScheduleChange> changes)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(changes);
        var rows = changes.ToDictionary(change => change.StoryId);
        var stories = project.Stories.ToDictionary(story => story.Id);
        DateOnly? latest = null;
        foreach (var dependent in project.Stories.Where(story => !rows.ContainsKey(story.Id) && story.Column != StoryColumn.Done))
        {
            foreach (var dependency in dependent.Dependencies)
            {
                if (rows.TryGetValue(dependency.DependsOnStoryId, out var row)
                    && Clash(DatesOf(dependent), row, stories[row.StoryId].Column == StoryColumn.Done)
                    && (latest is null || EndOf(row) > latest))
                {
                    latest = EndOf(row);
                }
            }
        }

        if (latest is not { } end)
        {
            return null;
        }

        return new ProjectScheduleRange(
            end.Year - ProjectSchedule.HorizonYears < DateOnly.MinValue.Year
                ? DateOnly.MinValue
                : end.AddYears(-ProjectSchedule.HorizonYears),
            end.Year + ProjectSchedule.HorizonYears > DateOnly.MaxValue.Year
                ? DateOnly.MaxValue
                : end.AddYears(ProjectSchedule.HorizonYears));
    }

    /// <summary>Corre hacia adelante las historias que dependen de las filas del cuerpo, sin guardar nada. Las filas del cuerpo son fijas: lo que
    /// la persona escribió no se corrige. Una historia se corre si no es fija, no está hecha, tiene alguna fecha y choca con una anterior tocada
    /// (del cuerpo o ya corrida); empieza el primer día hábil después del fin más tardío entre todas sus anteriores y conserva sus días hábiles,
    /// mínimo uno, sin que el fin retroceda. Cada una se decide una sola vez, en orden topológico. Lo que no cabe en
    /// <see cref="CalendarWindow"/> es <c>validation.failed</c> en <c>Changes</c>.</summary>
    public static ProjectScheduleShiftResult Shift(
        Project project, IReadOnlyList<StoryScheduleChange> changes, IReadOnlyCollection<DateOnly> nonWorkingDays)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(nonWorkingDays);
        var stories = project.Stories.ToDictionary(story => story.Id);
        var dates = project.Stories.ToDictionary(story => story.Id, DatesOf);
        foreach (var change in changes)
        {
            dates[change.StoryId] = change;
        }

        var fixedRows = changes.Select(change => change.StoryId).ToHashSet();
        var touched = fixedRows.ToHashSet();
        var window = CalendarWindow(project, changes);
        var workingDays = window is null
            ? []
            : ProjectSchedule.WorkingDaysOf(window, nonWorkingDays.ToHashSet()).ToArray();
        var moved = new List<Guid>();
        foreach (var story in InDependencyOrder(project, fixedRows))
        {
            var current = dates[story.Id];
            if (fixedRows.Contains(story.Id)
                || story.Column == StoryColumn.Done
                || (current.StartDate ?? current.DueDate) is null)
            {
                continue;
            }

            var previous = story.Dependencies.Select(dependency => stories[dependency.DependsOnStoryId]).ToList();
            if (!previous.Any(other => touched.Contains(other.Id)
                    && Clash(current, dates[other.Id], other.Column == StoryColumn.Done)))
            {
                continue;
            }

            // Las hechas ya terminaron y las sin fechas no tienen fin: ninguna de las dos cuenta.
            var latestEnd = previous
                .Where(other => other.Column != StoryColumn.Done)
                .Max(other => EndOf(dates[other.Id]));
            // Un choque implica una fila del cuerpo que chocó primero, así que la ventana existe.
            dates[story.Id] = MovedAfter(current, latestEnd!.Value, window!, workingDays);
            touched.Add(story.Id);
            moved.Add(story.Id);
        }

        var rows = changes
            .Select(change => new ShiftedStory(change.StoryId, change.StartDate, change.DueDate, false))
            .Concat(moved
                .OrderBy(id => stories[id].Number)
                .Select(id => new ShiftedStory(id, dates[id].StartDate, dates[id].DueDate, true)))
            .ToList();
        var conflicts = ConflictsOf(project, dates)
            .Where(conflict => touched.Contains(conflict.StoryId) || touched.Contains(conflict.DependsOnStoryId))
            .ToList();
        var range = ProjectSchedule.RangeOf(dates.Values.SelectMany(row => new[] { row.StartDate, row.DueDate }));
        return new ProjectScheduleShiftResult(rows, conflicts, range?.EndsOn);
    }

    private static List<StoryDependencyConflict> ConflictsOf(
        Project project, Dictionary<Guid, StoryScheduleChange> dates)
    {
        var stories = project.Stories.ToDictionary(story => story.Id);
        return project.Stories
            .OrderBy(story => story.Number)
            .SelectMany(story => story.Dependencies
                .Select(dependency => stories[dependency.DependsOnStoryId])
                .OrderBy(previous => previous.Number)
                .Where(previous => Clash(dates[story.Id], dates[previous.Id], previous.Column == StoryColumn.Done))
                .Select(previous => new StoryDependencyConflict(story.Id, previous.Id)))
            .ToList();
    }

    /// <summary>Las historias de <paramref name="roots"/> y las que dependen de ellas, cada una después de todas sus anteriores alcanzables. Con
    /// cola y sin recursión.</summary>
    private static List<ProjectStory> InDependencyOrder(Project project, HashSet<Guid> roots)
    {
        var stories = project.Stories.ToDictionary(story => story.Id);
        var dependentsByStory = project.Stories
            .SelectMany(story => story.Dependencies)
            .ToLookup(dependency => dependency.DependsOnStoryId, dependency => dependency.StoryId);
        var reachable = roots.ToHashSet();
        var pending = new Queue<Guid>(roots);
        while (pending.TryDequeue(out var current))
        {
            foreach (var dependent in dependentsByStory[current].Where(reachable.Add))
            {
                pending.Enqueue(dependent);
            }
        }

        var waiting = reachable.ToDictionary(
            id => id, id => stories[id].Dependencies.Count(dependency => reachable.Contains(dependency.DependsOnStoryId)));
        var ready = new Queue<Guid>(reachable.Where(id => waiting[id] == 0));
        var ordered = new List<ProjectStory>(reachable.Count);
        while (ready.TryDequeue(out var current))
        {
            ordered.Add(stories[current]);
            foreach (var dependent in dependentsByStory[current])
            {
                if (--waiting[dependent] == 0)
                {
                    ready.Enqueue(dependent);
                }
            }
        }

        // La aplicación no deja guardar un ciclo: si hay uno, ni se cuelga ni se responde algo inventado.
        return ordered.Count == reachable.Count
            ? ordered
            : throw new InvalidOperationException($"Project {project.Id} has a cycle of story dependencies.");
    }

    /// <summary>La historia corrida: empieza el primer día hábil después de <paramref name="latestEnd"/>. Con una sola fecha mueve ésa; la otra
    /// sigue sin fecha.</summary>
    private static StoryScheduleChange MovedAfter(
        StoryScheduleChange current, DateOnly latestEnd, ProjectScheduleRange window, DateOnly[] workingDays)
    {
        if (current.StartDate < window.StartsOn || current.DueDate < window.StartsOn
            || current.StartDate > window.EndsOn || current.DueDate > window.EndsOn)
        {
            throw DoesNotFit();
        }

        var first = FirstAfter(workingDays, latestEnd);
        if (first >= workingDays.Length)
        {
            throw DoesNotFit();
        }

        if (current is not { StartDate: { } start, DueDate: { } due })
        {
            return current.StartDate is null
                ? current with { DueDate = workingDays[first] }
                : current with { StartDate = workingDays[first] };
        }

        var from = Array.BinarySearch(workingDays, start);
        var count = FirstAfter(workingDays, due) - (from < 0 ? ~from : from);
        var last = first + Math.Max(count, 1) - 1;
        if (last >= workingDays.Length)
        {
            throw DoesNotFit();
        }

        var newDue = workingDays[last] > due ? workingDays[last] : due;
        return current with { StartDate = workingDays[first], DueDate = newDue };
    }

    /// <summary>La posición del primer día hábil posterior a <paramref name="day"/>.</summary>
    private static int FirstAfter(DateOnly[] workingDays, DateOnly day)
    {
        var index = Array.BinarySearch(workingDays, day);
        return index < 0 ? ~index : index + 1;
    }

    /// <summary>Una historia no puede terminar antes de empezar: sin fecha objetivo, su fin es el inicio.</summary>
    private static DateOnly? EndOf(StoryScheduleChange dates) => dates.DueDate ?? dates.StartDate;

    private static StoryScheduleChange DatesOf(ProjectStory story) => new(story.Id, story.StartDate, story.DueDate);

    private static ProjectsDomainException DoesNotFit() =>
        new(
            ProjectsErrorCodes.ValidationFailed,
            "The shifted stories do not fit in the calendar window.",
            new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["Changes"] =
                [
                    "El corrimiento no cabe en los cinco años anteriores y siguientes a esas fechas. Revisa las fechas que cambiaste.",
                ],
            });
}
