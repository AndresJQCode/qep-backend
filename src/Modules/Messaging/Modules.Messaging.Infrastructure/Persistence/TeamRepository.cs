using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Modules.Messaging.Application;
using Modules.Messaging.Domain;

namespace Modules.Messaging.Infrastructure.Persistence;

/// <summary>Spec 2026-12-06 §2: los equipos con tracking (la versión es el token de concurrencia) y la lectura agrupada de pertenencias.</summary>
internal sealed class TeamRepository(MessagingDbContext dbContext) : ITeamRepository
{
    // El orden lo da .NET y no la collation de la base, que depende de cómo se creó el clúster (mismo criterio que los horarios).
    private static readonly StringComparer NameOrder = StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.IgnoreCase);

    public Task<Team?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        dbContext.Teams.SingleOrDefaultAsync(team => team.TenantId == tenantId && team.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Team>> ListAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = await dbContext.Teams.Where(team => team.TenantId == tenantId).ToListAsync(cancellationToken);
        return rows.OrderBy(team => team.Name, NameOrder).ThenBy(team => team.Id).ToArray();
    }

    public async Task<IReadOnlyList<TeamMember>> ListMembersAsync(Guid tenantId, Guid teamId, CancellationToken cancellationToken) =>
        await dbContext.TeamMembers.Where(row => row.TenantId == tenantId && row.TeamId == teamId).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<TeamMembershipRow>> ListMembershipsAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = await dbContext.TeamMembers.AsNoTracking()
            .Where(row => row.TenantId == tenantId)
            .Join(
                dbContext.Teams.AsNoTracking().Where(team => team.TenantId == tenantId),
                row => row.TeamId,
                team => team.Id,
                (row, team) => new TeamMembershipRow(row.MemberId, team.Id, team.Name))
            .ToListAsync(cancellationToken);
        return rows.OrderBy(row => row.TeamName, NameOrder).ThenBy(row => row.TeamId).ToArray();
    }

    public void Add(Team team) => dbContext.Teams.Add(team);

    public void Remove(Team team) => dbContext.Teams.Remove(team);

    public void AddMember(TeamMember row) => dbContext.TeamMembers.Add(row);

    public void RemoveMember(TeamMember row) => dbContext.TeamMembers.Remove(row);
}
