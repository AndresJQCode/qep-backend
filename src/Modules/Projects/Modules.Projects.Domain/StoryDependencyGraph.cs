namespace Modules.Projects.Domain;

/// <summary>Las dependencias de las historias cargadas de un proyecto, leídas en los dos sentidos. La usan el ciclo del agregado y
/// <see cref="ProjectScheduleShift"/>.</summary>
internal sealed class StoryDependencyGraph
{
    private readonly Dictionary<Guid, ProjectStory> _stories;
    private readonly ILookup<Guid, Guid> _dependents;

    public StoryDependencyGraph(IReadOnlyList<ProjectStory> stories)
    {
        _stories = stories.ToDictionary(story => story.Id);
        _dependents = stories
            .SelectMany(story => story.Dependencies)
            .ToLookup(dependency => dependency.DependsOnStoryId, dependency => dependency.StoryId);
    }

    public ProjectStory this[Guid storyId] => _stories[storyId];

    /// <summary>Las historias de las que depende <paramref name="story"/>. Una dependencia cuya historia no vino cargada se ignora: la carga
    /// va partida en consultas, y si entre dos de ellas otra petición crea una historia y depende de ella, llega la dependencia sin la
    /// historia. Sólo afecta a la lectura: la fila sigue en <see cref="ProjectStory.Dependencies"/>.</summary>
    public IEnumerable<ProjectStory> PreviousOf(ProjectStory story)
    {
        foreach (var dependency in story.Dependencies)
        {
            if (_stories.TryGetValue(dependency.DependsOnStoryId, out var previous))
            {
                yield return previous;
            }
        }
    }

    /// <summary>Las que dependen directamente de <paramref name="storyId"/>.</summary>
    public IEnumerable<Guid> DependentsOf(Guid storyId) => _dependents[storyId];

    /// <summary>Las historias de <paramref name="roots"/> y todas las que dependen de ellas, directa o indirectamente. Con cola y sin
    /// recursión.</summary>
    public HashSet<Guid> WithDependents(IEnumerable<Guid> roots)
    {
        var visited = roots.ToHashSet();
        var pending = new Queue<Guid>(visited);
        while (pending.TryDequeue(out var current))
        {
            foreach (var dependent in _dependents[current].Where(visited.Add))
            {
                pending.Enqueue(dependent);
            }
        }

        return visited;
    }
}
