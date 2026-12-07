using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Messaging.Application;

public sealed record ListAssigneesQuery(Guid TenantId) : IQuery<AssigneesDto>;

/// <summary>Spec 2026-10-10 §5.1 (D-A1): el selector de transferir. Permiso <c>manage</c>: sólo quien puede
/// transferir necesita la lista.</summary>
public sealed class ListAssigneesHandler(
    IMessagingAssignees assignees,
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
        // Una consulta agrupada por dato, sin importar cuántas personas haya (sin N+1).
        var open = await conversations.CountOpenByAssigneeAsync(query.TenantId, cancellationToken);
        var me = await caller.FindAsync(query.TenantId, cancellationToken);
        return new AssigneesDto(items
            .Select(item => new AssigneeItemDto(item.MemberId, item.DisplayName, item.MemberId == me, open.GetValueOrDefault(item.MemberId)))
            .ToArray());
    }
}
