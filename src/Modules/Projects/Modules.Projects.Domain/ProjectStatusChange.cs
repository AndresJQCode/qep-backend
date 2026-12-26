namespace Modules.Projects.Domain;

/// <summary>
/// Un paso de estado de un proyecto (cerrar, cancelar o reabrir), append-only como <see cref="ProjectStoryActivity"/>. Guarda el motivo,
/// que no viaja a la auditoría y que la fila del proyecto pierde al reabrir.
/// </summary>
public sealed class ProjectStatusChange
{
    private ProjectStatusChange()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ProjectId { get; private set; }

    /// <summary>El estado al que se llegó.</summary>
    public ProjectStatus Status { get; private set; }

    public DateOnly? ClosedOn { get; private set; }

    /// <summary>La nota del cierre, el motivo de la cancelación o <c>null</c> al reabrir.</summary>
    public string? Reason { get; private set; }

    /// <summary><c>null</c> si quien dio el paso no tiene membresía activa.</summary>
    public Guid? ActorMemberId { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    internal static ProjectStatusChange Of(Project project, string? reason, Guid? actorMemberId, DateTimeOffset now) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = project.TenantId,
            ProjectId = project.Id,
            Status = project.Status,
            ClosedOn = project.ClosedOn,
            Reason = reason,
            ActorMemberId = actorMemberId,
            OccurredAt = now,
        };
}
