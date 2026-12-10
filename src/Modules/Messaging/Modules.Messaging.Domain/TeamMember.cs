namespace Modules.Messaging.Domain;

/// <summary>Spec 2026-12-06 §2: una persona en un equipo: una fila sin comportamiento, escrita por el handler que guarda el equipo.
/// <c>MemberId</c> es referencia blanda a la membresía de Tenancy (otro schema), como <c>Conversation.AssignedMemberId</c>.</summary>
public sealed class TeamMember
{
    // EF Core materializa por acá; Create es el único punto de entrada.
    private TeamMember()
    {
    }

    public Guid TeamId { get; private set; }

    public Guid MemberId { get; private set; }

    public Guid TenantId { get; private set; }

    public DateTimeOffset AddedAt { get; private set; }

    public static TeamMember Create(Guid teamId, Guid memberId, Guid tenantId, DateTimeOffset now) => new()
    {
        TeamId = teamId,
        MemberId = memberId,
        TenantId = tenantId,
        AddedAt = now,
    };
}
