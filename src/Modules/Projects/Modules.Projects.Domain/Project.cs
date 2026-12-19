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

    /// <summary>Las historias en la columna Hecha. Es la misma regla que cuenta la lista de proyectos.</summary>
    public int StoriesDone => Stories.Count(story => story.Column == StoryColumn.Done);

    /// <summary>Una épica por fase de <see cref="QuotedScope.IncludedPhases"/> y una historia por ítem: primero los de cada fase incluida
    /// (en su orden), después los sueltos, sin épica. Los ítems de una fase opcional no aceptada no crean historia.</summary>
    public static Project CreateFromQuotation(
        Guid tenantId,
        string name,
        Guid responsibleMemberId,
        ProjectQuotationOrigin origin,
        QuotedScope scope,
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
                project._stories.Add(ProjectStory.FromItem(tenantId, project.Id, epic.Id, ++number, item, now));
            }
        }

        foreach (var item in scope.Items)
        {
            project._stories.Add(ProjectStory.FromItem(tenantId, project.Id, null, ++number, item, now));
        }

        return project;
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
