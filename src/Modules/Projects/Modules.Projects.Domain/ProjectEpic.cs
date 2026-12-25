using BuildingBlocks.Domain;

namespace Modules.Projects.Domain;

/// <summary>Épica (<c>ProjectEpic</c>): grupo de historias del tablero; nace de una fase de la cotización o se crea en el proyecto.
/// Sólo el agregado <see cref="Project"/> la crea.</summary>
public sealed class ProjectEpic
{
    /// <summary>El tope de <c>ProjectPlanLimits.PhaseNameMaxLength</c> de Quotations (la épica nace del nombre de una fase): Projects no lo ve.</summary>
    public const int NameMaxLength = 200;

    private ProjectEpic()
    {
        Name = string.Empty;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ProjectId { get; private set; }

    public string Name { get; private set; }

    /// <summary>Desde 1, en el orden en que se dibuja.</summary>
    public int Position { get; private set; }

    /// <summary>La fase de la cotización de la que nació; <c>null</c> en una épica creada en el proyecto.</summary>
    public Guid? SourcePhaseId { get; private set; }

    // Las cinco columnas de la entrega: todas nulas mientras la fase no esté entregada. Se leen juntas por Delivery.
    public DateOnly? DeliveryAcceptedOn { get; private set; }

    public string? DeliveryAcceptedByName { get; private set; }

    public string? DeliveryNote { get; private set; }

    /// <summary>La membresía que registró la entrega; <c>null</c> si no hay entrega o quien registró no tiene una activa.</summary>
    public Guid? DeliveryRecordedByMemberId { get; private set; }

    public DateTimeOffset? DeliveryRecordedAt { get; private set; }

    /// <summary>La entrega vigente, o <c>null</c>.</summary>
    public PhaseDelivery? Delivery =>
        DeliveryAcceptedOn is { } acceptedOn && DeliveryAcceptedByName is { } acceptedByName && DeliveryRecordedAt is { } recordedAt
            ? new PhaseDelivery(acceptedOn, acceptedByName, DeliveryNote, DeliveryRecordedByMemberId, recordedAt)
            : null;

    public bool IsDelivered => Delivery is not null;

    /// <summary>Una épica creada en el proyecto: sin fase de origen. El 422 con campo lo da antes el validador de Application.</summary>
    internal static ProjectEpic Create(Guid tenantId, Guid projectId, int position, string name) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ProjectId = projectId,
            Name = NormalizeName(name),
            Position = position,
            SourcePhaseId = null,
        };

    /// <summary>Devuelve si cambió: el mismo nombre (recortado) no cambia nada.</summary>
    internal bool Rename(string name)
    {
        var normalized = NormalizeName(name);
        if (Name == normalized)
        {
            return false;
        }

        Name = normalized;
        return true;
    }

    internal void Deliver(PhaseDelivery delivery)
    {
        DeliveryAcceptedOn = delivery.AcceptedOn;
        DeliveryAcceptedByName = delivery.AcceptedByName;
        DeliveryNote = delivery.Note;
        DeliveryRecordedByMemberId = delivery.RecordedByMemberId;
        DeliveryRecordedAt = delivery.RecordedAt;
    }

    internal void RevertDelivery()
    {
        DeliveryAcceptedOn = null;
        DeliveryAcceptedByName = null;
        DeliveryNote = null;
        DeliveryRecordedByMemberId = null;
        DeliveryRecordedAt = null;
    }

    /// <summary>La red del dominio: el 422 con campo lo da antes el validador de Application.</summary>
    private static string NormalizeName(string name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length is 0 or > NameMaxLength)
        {
            throw new ArgumentException($"An epic name has 1 to {NameMaxLength} characters.", nameof(name));
        }

        return trimmed;
    }

    internal static ProjectEpic FromPhase(Guid tenantId, Guid projectId, int position, QuotedPhase phase) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ProjectId = projectId,
            Name = SnapshotText.Fit(phase.Name, NameMaxLength),
            Position = position,
            SourcePhaseId = phase.Id,
        };
}
