namespace Modules.Projects.Domain;

/// <summary>Las dependencias de las historias cargadas de un proyecto, leídas en los dos sentidos. La usan el ciclo del agregado,
/// <see cref="ProjectScheduleShift"/> y <see cref="ProjectScheduleSuggestion"/>.</summary>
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

    /// <summary>Las de <paramref name="stories"/>, cada una después de sus anteriores que estén en la lista; entre las que ya pueden ir, la que
    /// venga antes. Con cola y sin recursión.</summary>
    public List<ProjectStory> InDependencyOrder(IReadOnlyList<ProjectStory> stories)
    {
        var positions = stories.Select((story, index) => (story.Id, index)).ToDictionary(pair => pair.Id, pair => pair.index);
        var waiting = stories.ToDictionary(
            story => story.Id, story => PreviousOf(story).Count(previous => positions.ContainsKey(previous.Id)));
        var ready = new PriorityQueue<ProjectStory, int>(
            stories.Where(story => waiting[story.Id] == 0).Select(story => (story, positions[story.Id])));
        var ordered = new List<ProjectStory>(stories.Count);
        while (ready.TryDequeue(out var current, out _))
        {
            ordered.Add(current);
            foreach (var dependent in _dependents[current.Id].Where(positions.ContainsKey))
            {
                if (--waiting[dependent] == 0)
                {
                    ready.Enqueue(_stories[dependent], positions[dependent]);
                }
            }
        }

        // La aplicación no deja guardar un ciclo: si hay uno, ni se cuelga ni se responde algo inventado.
        return ordered.Count == stories.Count
            ? ordered
            : throw new InvalidOperationException($"Project {stories[0].ProjectId} has a cycle of story dependencies.");
    }
}
