using BuildingBlocks.Application;
using Modules.Projects.Domain;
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

/// <summary>
/// El tablero tal como la pantalla lo dibuja, compartido por crear y leer: una sola llamada a <c>FindNamesAsync</c> con el responsable y los
/// asignados; las épicas por <c>Position</c> y las historias por <c>Number</c>. <c>LoggedMinutes</c> vale 0 y <c>AllowedActions</c> va vacía
/// hasta que existan el registro de tiempo y las acciones del tablero: cada rebanada agrega la suya.
/// </summary>
public sealed class ProjectBoardComposer(IProjectsMemberDirectory members)
{
    private const string NoName = "Sin nombre";

    public async Task<ProjectBoardDto> ComposeAsync(Guid tenantId, Project project, CancellationToken cancellationToken)
    {
        var memberIds = project.Stories
            .Where(story => story.AssigneeMemberId is not null)
            .Select(story => story.AssigneeMemberId!.Value)
            .Append(project.ResponsibleMemberId)
            .Distinct()
            .ToList();
        var names = await members.FindNamesAsync(tenantId, memberIds, cancellationToken);

        return new ProjectBoardDto(
            project.Id,
            project.Name,
            project.Status.ToString(),
            project.Version,
            project.CustomerId,
            project.CustomerName,
            project.QuotationId,
            project.QuotationNumber,
            project.ResponsibleMemberId,
            names.GetValueOrDefault(project.ResponsibleMemberId) ?? NoName,
            project.Epics
                .OrderBy(epic => epic.Position)
                .Select(epic => new ProjectEpicDto(epic.Id, epic.Name, epic.Position, epic.SourcePhaseId))
                .ToList(),
            project.Stories
                .OrderBy(story => story.Number)
                .Select(story => new ProjectStoryDto(
                    story.Id,
                    story.Key,
                    story.EpicId,
                    story.Title,
                    story.Column.ToString(),
                    story.AssigneeMemberId,
                    story.AssigneeMemberId is { } assignee ? names.GetValueOrDefault(assignee) : null,
                    0,
                    story.OutOfScope))
                .ToList(),
            project.OutOfScopeCount,
            []);
    }
}
