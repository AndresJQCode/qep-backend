using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

public sealed record ListProjectMembersQuery(Guid TenantId) : IQuery<IReadOnlyList<ProjectMemberDto>>;

/// <summary>El selector de responsable (spec 2026-12-19): los miembros activos con <c>projects.work</c> o <c>projects.manage</c>.</summary>
public sealed class ListProjectMembersHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectsMemberDirectory members)
    : IQueryHandler<ListProjectMembersQuery, IReadOnlyList<ProjectMemberDto>>
{
    public async Task<IReadOnlyList<ProjectMemberDto>> HandleAsync(ListProjectMembersQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.Read, cancellationToken);

        return (await members.ListEligibleAsync(query.TenantId, cancellationToken))
            .Select(member => new ProjectMemberDto(member.MemberId, member.Name, member.Email))
            .ToList();
    }
}
