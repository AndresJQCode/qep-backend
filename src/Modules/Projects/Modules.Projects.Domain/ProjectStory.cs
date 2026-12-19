namespace Modules.Projects.Domain;

/// <summary>Las columnas del tablero: Por hacer, En progreso, En revisión, Hecho. Viajan por nombre.</summary>
public enum StoryColumn
{
    ToDo,
    InProgress,
    InReview,
    Done,
}

/// <summary>Historia (<c>ProjectStory</c>): trabajo concreto del tablero, con clave <c>HU-n</c> por proyecto. Nace de un ítem de la
/// cotización o se agrega después. Sólo el agregado <see cref="Project"/> la crea.</summary>
public sealed class ProjectStory
{
    /// <summary>El tope de <c>ProjectPlanLimits.ItemTextMaxLength</c> de Quotations (la historia nace del texto del ítem): Projects no lo ve.</summary>
    public const int TitleMaxLength = 2000;

    private ProjectStory()
    {
        Title = string.Empty;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ProjectId { get; private set; }

    public Guid? EpicId { get; private set; }

    /// <summary>Desde 1, por proyecto.</summary>
    public int Number { get; private set; }

    public string Key => $"HU-{Number}";

    public string Title { get; private set; }

    public StoryColumn Column { get; private set; }

    public Guid? AssigneeMemberId { get; private set; }

    /// <summary>El ítem de la cotización del que nació; <c>null</c> en una historia agregada en el proyecto.</summary>
    public Guid? SourceItemId { get; private set; }

    public Guid? ServiceTypeId { get; private set; }

    public bool OutOfScope { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    internal static ProjectStory FromItem(
        Guid tenantId, Guid projectId, Guid? epicId, int number, QuotedItem item, DateTimeOffset now) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ProjectId = projectId,
            EpicId = epicId,
            Number = number,
            Title = item.Text.Length > TitleMaxLength ? item.Text[..TitleMaxLength] : item.Text,
            Column = StoryColumn.ToDo,
            SourceItemId = item.Id,
            ServiceTypeId = item.ServiceTypeId,
            OutOfScope = false,
            CreatedAt = now,
            UpdatedAt = now,
        };
}
