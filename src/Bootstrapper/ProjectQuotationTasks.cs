using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Authorization.Application;
using Modules.Projects.Application;
using Modules.Quotations.Application;
using Modules.Support.Application;
using Modules.Support.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Spec 2026-12-15 §2: las tareas de una cotización de proyecto sobre el motor de tareas internas de Soporte (D-1). Quotations no
/// referencia a Support: este adaptador del composition root crea, lista y busca por <see cref="ISupportOriginTasks"/> (nunca por SQL
/// sobre <c>support.tickets</c>) y traduce el estado de Soporte a los tres que la pantalla dibuja. Mismo criterio que
/// <see cref="ProjectRoleDirectory"/>.
///
/// Un responsable se ofrece y se acepta sólo si puede recibir tareas (<see cref="ISupportMemberDirectory.ListTaskMembersAsync"/>: membresía
/// activa con <c>support.task.use</c> o <c>support.ticket.manage</c>) **y** tiene <c>projects.read</c>, revisado sobre los roles de su
/// membresía en la base, sin caché y sin mirar los claims de quien llama (un rol custom de la empresa también cuenta).
/// </summary>
internal sealed class ProjectQuotationTasks(
    ISupportOriginTasks tasks,
    ISupportMemberDirectory members,
    TenancyDbContext tenancy,
    IRolePermissionChecker permissions,
    IExecutionContext executionContext) : IProjectQuotationTasks
{
    public async Task<IReadOnlyList<ProjectTaskAssignee>> ListAssigneesAsync(
        Guid tenantId, CancellationToken cancellationToken)
    {
        var candidates = (await members.ListTaskMembersAsync(tenantId, cancellationToken))
            .Where(member => member.IsActive)
            .ToList();
        if (candidates.Count == 0)
        {
            return [];
        }

        var tenant = new TenantId(tenantId);
        var ids = candidates.Select(member => new MembershipId(member.MemberId)).ToArray();
        var rolesByMember = (await tenancy.Memberships.AsNoTracking()
                .Where(membership => membership.TenantId == tenant && ids.Contains(membership.Id))
                .ToListAsync(cancellationToken))
            .ToDictionary(membership => membership.Id.Value, membership => membership.Roles);

        var assignees = new List<ProjectTaskAssignee>(candidates.Count);
        foreach (var candidate in candidates)
        {
            if (rolesByMember.TryGetValue(candidate.MemberId, out var roles)
                && await permissions.AnyGrantsAsync(tenant, roles, ProjectsPermissions.Read, cancellationToken))
            {
                assignees.Add(new ProjectTaskAssignee(candidate.MemberId, candidate.DisplayName));
            }
        }

        return assignees;
    }

    public async Task<ProjectTaskCreation> CreateAsync(ProjectTaskDraft draft, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var result = await tasks.CreateAsync(
            new SupportOriginTaskDraft(
                draft.TenantId,
                draft.ClientRequestId,
                SupportTaskOriginKind.ProjectQuotation,
                draft.QuotationId,
                draft.Label,
                draft.Title,
                draft.Description,
                draft.AssigneeMemberId,
                draft.DueOn,
                draft.ActorMemberId,
                executionContext.SubjectId,
                draft.IsEstimation),
            cancellationToken);
        return new ProjectTaskCreation(
            result.Outcome switch
            {
                SupportOriginTaskOutcome.Created => ProjectTaskCreationOutcome.Created,
                SupportOriginTaskOutcome.Repeated => ProjectTaskCreationOutcome.Repeated,
                SupportOriginTaskOutcome.KeyTaken => ProjectTaskCreationOutcome.KeyTaken,
                _ => throw new InvalidOperationException($"Unknown outcome '{result.Outcome}'."),
            },
            result.Task is null ? null : ToView(result.Task));
    }

    public async Task<IReadOnlyList<ProjectTaskView>> ListAsync(
        Guid tenantId, Guid quotationId, CancellationToken cancellationToken) =>
        [.. (await tasks.ListAsync(tenantId, SupportTaskOriginKind.ProjectQuotation, quotationId, cancellationToken)).Select(ToView)];

    public async Task<ProjectTaskView?> FindByClientRequestAsync(
        Guid tenantId, Guid quotationId, Guid clientRequestId, CancellationToken cancellationToken) =>
        await tasks.FindByClientRequestAsync(
            tenantId, SupportTaskOriginKind.ProjectQuotation, quotationId, clientRequestId, cancellationToken) is { } found
            ? ToView(found)
            : null;

    public async Task<Guid?> FindAssigneeAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken) =>
        (await tasks.FindAsync(tenantId, taskId, cancellationToken))?.AssigneeMemberId;

    public async Task<bool> CanReadProjectsAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var id = new MembershipId(memberId);
        var membership = await tenancy.Memberships.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.TenantId == tenant && candidate.Id == id, cancellationToken);
        return membership is not null
            && await permissions.AnyGrantsAsync(tenant, membership.Roles, ProjectsPermissions.Read, cancellationToken);
    }

    /// <summary>La traducción de estado (D-8): <c>New</c> es pendiente; <c>Open</c>, <c>WaitingInternal</c> y <c>WaitingOnCustomer</c> (que
    /// una tarea no alcanza) están en curso; <c>Resolved</c> y <c>Closed</c> están hechas, con <c>DoneAt</c> el cierre o, sin él, la
    /// resolución.</summary>
    internal static ProjectTaskView ToView(SupportOriginTaskView task)
    {
        var state = task.Status switch
        {
            SupportTicketStatus.New => ProjectTaskState.Pending,
            SupportTicketStatus.Open or SupportTicketStatus.WaitingInternal or SupportTicketStatus.WaitingOnCustomer =>
                ProjectTaskState.InProgress,
            SupportTicketStatus.Resolved or SupportTicketStatus.Closed => ProjectTaskState.Done,
            _ => throw new InvalidOperationException($"Unknown ticket status '{task.Status}'."),
        };
        return new ProjectTaskView(
            task.Id,
            task.Number,
            task.Subject,
            task.AssigneeMemberId,
            task.AssigneeName,
            task.DueOn,
            state,
            state == ProjectTaskState.Done ? task.ClosedAt ?? task.ResolvedAt : null,
            task.FollowsOriginEvents);
    }
}
