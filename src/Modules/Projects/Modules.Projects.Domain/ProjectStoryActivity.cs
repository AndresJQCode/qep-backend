namespace Modules.Projects.Domain;

/// <summary>Qué dejó una fila de actividad. Viaja por nombre.</summary>
public enum StoryActivityKind
{
    Created,
    Moved,
    Assigned,
    Edited,
}

/// <summary>
/// Una fila de la actividad de una historia, append-only (calco de <c>DealStageHistoryEntry</c> de Pipeline). <see cref="Ordinal"/> es el
/// orden de escritura dentro de la historia: lo asigna el agregado, no la base, porque dos filas del mismo guardado comparten la hora y
/// sólo el ordinal dice cuál fue primero.
/// </summary>
public sealed class ProjectStoryActivity
{
    private ProjectStoryActivity()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ProjectId { get; private set; }

    public Guid StoryId { get; private set; }

    /// <summary>1, 2, 3… por historia.</summary>
    public int Ordinal { get; private set; }

    public StoryActivityKind Kind { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary><c>null</c> si quien creó el proyecto no tenía membresía activa.</summary>
    public Guid? ActorMemberId { get; private set; }

    public StoryColumn? FromColumn { get; private set; }

    public StoryColumn? ToColumn { get; private set; }

    public Guid? FromMemberId { get; private set; }

    public Guid? ToMemberId { get; private set; }

    internal static ProjectStoryActivity Created(ProjectStory story, Guid? actorMemberId, DateTimeOffset now) =>
        Build(story, StoryActivityKind.Created, actorMemberId, now, null, StoryColumn.ToDo, null, null);

    internal static ProjectStoryActivity Moved(
        ProjectStory story, StoryColumn from, StoryColumn to, Guid actorMemberId, DateTimeOffset now) =>
        Build(story, StoryActivityKind.Moved, actorMemberId, now, from, to, null, null);

    internal static ProjectStoryActivity Assigned(
        ProjectStory story, Guid? from, Guid? to, Guid actorMemberId, DateTimeOffset now) =>
        Build(story, StoryActivityKind.Assigned, actorMemberId, now, null, null, from, to);

    internal static ProjectStoryActivity Edited(ProjectStory story, Guid actorMemberId, DateTimeOffset now) =>
        Build(story, StoryActivityKind.Edited, actorMemberId, now, null, null, null, null);

    // El ordinal sale de la historia: cada fila nueva lo consume. FromItem ya dejó ActivityCount = 1 para la fila Created.
    private static ProjectStoryActivity Build(
        ProjectStory story,
        StoryActivityKind kind,
        Guid? actorMemberId,
        DateTimeOffset now,
        StoryColumn? fromColumn,
        StoryColumn? toColumn,
        Guid? fromMemberId,
        Guid? toMemberId) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = story.TenantId,
            ProjectId = story.ProjectId,
            StoryId = story.Id,
            Ordinal = kind == StoryActivityKind.Created ? story.ActivityCount : story.NextActivityOrdinal(),
            Kind = kind,
            OccurredAt = now,
            ActorMemberId = actorMemberId,
            FromColumn = fromColumn,
            ToColumn = toColumn,
            FromMemberId = fromMemberId,
            ToMemberId = toMemberId,
        };
}
