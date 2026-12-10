using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Messaging.Application;

public sealed record ListAssigneesQuery(Guid TenantId) : IQuery<AssigneesDto>;

/// <summary>Spec 2026-10-10 §5.1 (D-A1): el selector de transferir. Permiso <c>manage</c>: sólo quien puede
/// transferir necesita la lista.</summary>
public sealed class ListAssigneesHandler(
    IMessagingAssignees assignees,
    ITeamRepository teams,
    IConversationQueries conversations,
    ITenantModules tenantModules,
    IExecutionContext executionContext,
    CallerMembership caller)
    : IQueryHandler<ListAssigneesQuery, AssigneesDto>
{
    public async Task<AssigneesDto> HandleAsync(ListAssigneesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await MessagingAuthorization.EnsureAsync(executionContext, tenantModules, query.TenantId, MessagingPermissions.ConversationManage, cancellationToken);
        var items = await assignees.ListAsync(query.TenantId, cancellationToken);
        // Una consulta agrupada por dato, sin importar cuántas personas haya (sin N+1): los equipos y las abiertas se piden una vez y se
        // reparten en memoria. Spec 2026-12-06: los dos viajan siempre (lista vacía y 0 si la persona no tiene ninguno).
        var memberships = await teams.ListMembershipsAsync(query.TenantId, cancellationToken);
        var open = await conversations.CountOpenByAssigneeAsync(query.TenantId, cancellationToken);
        var me = await caller.FindAsync(query.TenantId, cancellationToken);
        var teamsByMember = memberships.ToLookup(row => row.MemberId);
        return new AssigneesDto(items
            .Select(item => new AssigneeItemDto(
                item.MemberId,
                item.DisplayName,
                item.MemberId == me,
                teamsByMember[item.MemberId]
                    .OrderBy(row => row.TeamName, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(row => row.TeamId)
                    .Select(row => new AssigneeTeamDto(row.TeamId, row.TeamName))
                    .ToArray(),
                open.GetValueOrDefault(item.MemberId)))
            .ToArray());
    }
}
