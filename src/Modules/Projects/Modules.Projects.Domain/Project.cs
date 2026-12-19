using BuildingBlocks.Domain;

namespace Modules.Projects.Domain;

/// <summary><c>Paused</c> existe ya para leer y filtrar (lector antes que escritor); nadie lo escribe hasta la rebanada de pausar.</summary>
public enum ProjectStatus
{
    Active,
    Paused,
}

/// <summary>La cotización de la que nace un proyecto, con la foto del cliente al momento de crearlo.</summary>
public sealed record ProjectQuotationOrigin(Guid QuotationId, string QuotationNumber, Guid CustomerId, string CustomerName);

/// <summary>
/// Proyecto (<c>Project</c>): trabajo que ejecuta el alcance cotizado de una cotización de proyecto aprobada. Guarda una foto
/// inmutable del alcance (<see cref="QuotedScope"/>), una épica por fase incluida y una historia por ítem. El nombre del cliente es una
/// foto (<see cref="SnapshotText.Fit"/>, como <c>ServiceVariantSnapshot</c>): la lista lo muestra y lo busca sin cruzar a Customers.
/// </summary>
public sealed class Project
{
    public const int NameMaxLength = 200;

    public const int CustomerNameMaxLength = 200;

    private readonly List<ProjectEpic> _epics = [];

    private readonly List<ProjectStory> _stories = [];

    private readonly List<ProjectStoryActivity> _pendingActivity = [];

    private Project()
    {
        Name = string.Empty;
        CustomerName = string.Empty;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public string Name { get; private set; }

    public ProjectStatus Status { get; private set; }

    public Guid CustomerId { get; private set; }

    public string CustomerName { get; private set; }

    public Guid? QuotationId { get; private set; }

    public string? QuotationNumber { get; private set; }

    public Guid ResponsibleMemberId { get; private set; }

    /// <summary>La foto del alcance aprobado; <c>null</c> en un proyecto sin cotización.</summary>
    public QuotedScope? QuotedScope { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public IReadOnlyList<ProjectEpic> Epics => _epics;

    public IReadOnlyList<ProjectStory> Stories => _stories;

    public int OutOfScopeCount => Stories.Count(story => story.OutOfScope);

    /// <summary>Una épica por fase de <see cref="QuotedScope.IncludedPhases"/> y una historia por ítem: primero los de cada fase incluida
    /// (en su orden), después los sueltos, sin épica. Los ítems de una fase opcional no aceptada no crean historia.</summary>
    public static Project CreateFromQuotation(
        Guid tenantId,
        string name,
        Guid responsibleMemberId,
        ProjectQuotationOrigin origin,
        QuotedScope scope,
        Guid? actorMemberId,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(scope);
        var project = new Project
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            Name = NormalizeName(name),
            Status = ProjectStatus.Active,
            CustomerId = origin.CustomerId,
            CustomerName = SnapshotText.Fit(origin.CustomerName, CustomerNameMaxLength),
            QuotationId = origin.QuotationId,
            QuotationNumber = origin.QuotationNumber,
            ResponsibleMemberId = responsibleMemberId,
            QuotedScope = scope,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };

        var number = 0;
        var position = 0;
        foreach (var phase in scope.IncludedPhases)
        {
            var epic = ProjectEpic.FromPhase(tenantId, project.Id, ++position, phase);
            project._epics.Add(epic);
            foreach (var item in phase.Items)
            {
                project.AddStory(ProjectStory.FromItem(tenantId, project.Id, epic.Id, ++number, item, now), actorMemberId, now);
            }
        }

        foreach (var item in scope.Items)
        {
            project.AddStory(ProjectStory.FromItem(tenantId, project.Id, null, ++number, item, now), actorMemberId, now);
        }

        return project;
    }

    /// <summary>La actividad que el agregado dejó pendiente, una sola vez: la unidad de trabajo la guarda en el mismo <c>SaveChanges</c> que
    /// el cambio (calco de <c>Deal.PullHistory</c>).</summary>
    public IReadOnlyList<ProjectStoryActivity> PullActivity()
    {
        var pending = _pendingActivity.ToArray();
        _pendingActivity.Clear();
        return pending;
    }

    /// <summary>Mueve la historia a cualquier columna, también hacia atrás. Devuelve si cambió: mover a la misma columna no sube la versión
    /// ni deja fila. La historia tiene que ser del agregado (el handler ya respondió 404).</summary>
    public bool MoveStory(Guid storyId, StoryColumn column, Guid actorMemberId, DateTimeOffset now)
    {
        var story = RequireStory(storyId);
        var from = story.Column;
        if (!story.Move(column, now))
        {
            return false;
        }

        _pendingActivity.Add(ProjectStoryActivity.Moved(story, from, column, actorMemberId, now));
        Touch(now);
        return true;
    }

    /// <summary>Edita la historia y devuelve los campos que cambiaron (vacía si no cambió nada: no sube la versión ni deja fila). Un
    /// <c>EpicId</c> que no es de este proyecto falla antes de tocar nada. Si cambia el responsable deja <c>Assigned</c>; si cambia algo
    /// más, <c>Edited</c>, en ese orden.</summary>
    public IReadOnlyList<string> EditStory(
        Guid storyId, Guid? assigneeMemberId, StoryEdit edit, Guid actorMemberId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(edit);
        var story = RequireStory(storyId);
        if (edit.EpicId is { } epicId && _epics.All(epic => epic.Id != epicId))
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.StoryEpicNotFound,
                "The epic does not belong to this project.",
                new Dictionary<string, string[]>(StringComparer.Ordinal) { ["EpicId"] = ["Esa épica ya no está en el proyecto."] });
        }

        var previousAssignee = story.AssigneeMemberId;
        var changed = story.Edit(edit, now);
        var assigneeChanged = story.Assign(assigneeMemberId, now);
        if (assigneeChanged)
        {
            // El orden del contrato: título y descripción, después el responsable, después épica, fecha y criterios.
            changed.Insert(changed.Count(field => field is "title" or "description"), "assigneeMemberId");
            _pendingActivity.Add(ProjectStoryActivity.Assigned(story, previousAssignee, assigneeMemberId, actorMemberId, now));
        }

        if (changed.Any(field => field != "assigneeMemberId"))
        {
            _pendingActivity.Add(ProjectStoryActivity.Edited(story, actorMemberId, now));
        }

        if (changed.Count > 0)
        {
            Touch(now);
        }

        return changed;
    }

    private void AddStory(ProjectStory story, Guid? actorMemberId, DateTimeOffset now)
    {
        _stories.Add(story);
        _pendingActivity.Add(ProjectStoryActivity.Created(story, actorMemberId, now));
    }

    private ProjectStory RequireStory(Guid storyId) =>
        _stories.FirstOrDefault(story => story.Id == storyId)
        ?? throw new InvalidOperationException($"Story {storyId} does not belong to project {Id}.");

    private void Touch(DateTimeOffset now)
    {
        Version++;
        UpdatedAt = now;
    }

    /// <summary>La red del dominio: el 422 con campo lo da antes el validador de Application.</summary>
    private static string NormalizeName(string name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length is 0 or > NameMaxLength)
        {
            throw new ArgumentException($"A project name has 1 to {NameMaxLength} characters.", nameof(name));
        }

        return trimmed;
    }
}
