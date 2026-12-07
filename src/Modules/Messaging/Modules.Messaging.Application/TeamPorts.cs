using Modules.Messaging.Domain;

namespace Modules.Messaging.Application;

/// <summary>Una pertenencia ya resuelta: de quién, a qué equipo y con qué nombre. Es lo que <c>GET /messaging/assignees</c> necesita para
/// poner los equipos de cada persona sin una consulta por persona.</summary>
public sealed record TeamMembershipRow(Guid MemberId, Guid TeamId, string TeamName);

/// <summary>Spec 2026-12-06 §2: los equipos de la bandeja y sus personas, con tracking (la versión es el token de concurrencia). Todo método
/// recibe <c>tenantId</c> y filtra por él.</summary>
public interface ITeamRepository
{
    /// <summary>Con tracking.</summary>
    Task<Team?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    /// <summary>Por nombre, con tracking.</summary>
    Task<IReadOnlyList<Team>> ListAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Las filas de pertenencia de un equipo, con tracking: el handler agrega y quita sobre ellas.</summary>
    Task<IReadOnlyList<TeamMember>> ListMembersAsync(Guid tenantId, Guid teamId, CancellationToken cancellationToken);

    /// <summary>Todas las pertenencias del tenant en una sola consulta (<c>team_members</c> con <c>teams</c>), sin tracking.</summary>
    Task<IReadOnlyList<TeamMembershipRow>> ListMembershipsAsync(Guid tenantId, CancellationToken cancellationToken);

    void Add(Team team);

    void Remove(Team team);

    void AddMember(TeamMember row);

    void RemoveMember(TeamMember row);
}
