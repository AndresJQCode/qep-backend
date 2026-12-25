namespace Modules.Projects.Domain;

/// <summary>Una historia que empieza antes de que termine alguna de la que depende.</summary>
public sealed record StoryDependencyConflict(Guid StoryId, Guid DependsOnStoryId);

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
        var end = previous.DueDate ?? previous.StartDate;
        return !previousDone && start <= end;
    }

    /// <summary>Los choques con las fechas guardadas, por número de la dependiente y luego de la anterior.</summary>
    public static IReadOnlyList<StoryDependencyConflict> ConflictsOf(Project project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var stories = project.Stories.ToDictionary(story => story.Id);
        return project.Stories
            .OrderBy(story => story.Number)
            .SelectMany(story => story.Dependencies
                .Select(dependency => stories[dependency.DependsOnStoryId])
                .OrderBy(previous => previous.Number)
                .Where(previous => Clash(DatesOf(story), DatesOf(previous), previous.Column == StoryColumn.Done))
                .Select(previous => new StoryDependencyConflict(story.Id, previous.Id)))
            .ToList();
    }

    private static StoryScheduleChange DatesOf(ProjectStory story) => new(story.Id, story.StartDate, story.DueDate);
}
