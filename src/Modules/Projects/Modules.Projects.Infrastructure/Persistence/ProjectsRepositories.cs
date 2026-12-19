using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.Infrastructure.Persistence;

internal sealed class ProjectRoleRepository(ProjectsDbContext dbContext) : IProjectRoleRepository
{
    // Con seguimiento: ProjectRoleCatalog.Replace edita los roles guardados y el guardado los escribe.
    public async Task<IReadOnlyList<ProjectRole>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.Roles
            .Where(role => role.TenantId == tenantId)
            .OrderBy(role => role.Position)
            .ToListAsync(cancellationToken);

    public void Add(ProjectRole role) => dbContext.Roles.Add(role);
}

internal sealed class ProjectRepository(ProjectsDbContext dbContext) : IProjectRepository
{
    private const string LikeEscapeCharacter = "\\";

    // La barra va primero: escaparla después convertiría en literal la barra que acaban de agregar los otros dos reemplazos.
    private static string LikePattern(string term) => "%" + term
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal) + "%";

    // Los conteos se calculan en la base con subconsultas: la lista no carga las historias ni las épicas.
    public async Task<IReadOnlyList<ProjectListRow>> ListAsync(
        Guid tenantId, ProjectStatus? status, string? search, CancellationToken cancellationToken)
    {
        var projects = dbContext.Projects.AsNoTracking().Where(project => project.TenantId == tenantId);
        if (status is not null)
        {
            projects = projects.Where(project => project.Status == status);
        }

        var term = search?.Trim();
        if (!string.IsNullOrEmpty(term))
        {
            var pattern = LikePattern(term);
            projects = projects.Where(project =>
                EF.Functions.ILike(project.Name, pattern, LikeEscapeCharacter)
                || EF.Functions.ILike(project.CustomerName, pattern, LikeEscapeCharacter));
        }

        return await projects
            .OrderByDescending(project => project.CreatedAt)
            .ThenByDescending(project => project.Id)
            .Select(project => new ProjectListRow(
                project.Id,
                project.Name,
                project.CustomerName,
                project.QuotationId,
                project.QuotationNumber,
                project.ResponsibleMemberId,
                project.Status,
                dbContext.ProjectStories.Count(story => story.ProjectId == project.Id && story.Column == StoryColumn.Done),
                dbContext.ProjectStories.Count(story => story.ProjectId == project.Id),
                dbContext.ProjectEpics.Count(epic => epic.ProjectId == project.Id)))
            .ToListAsync(cancellationToken);
    }

    public Task<Project?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        dbContext.Projects
            .Include(project => project.Epics)
            .Include(project => project.Stories)
            .ThenInclude(story => story.Criteria)
            .AsSplitQuery()
            .FirstOrDefaultAsync(project => project.TenantId == tenantId && project.Id == id, cancellationToken);

    public async Task<IReadOnlyList<ProjectStoryActivity>> ListActivityAsync(
        Guid tenantId, Guid storyId, CancellationToken cancellationToken) =>
        await dbContext.StoryActivities
            .AsNoTracking()
            .Where(row => row.TenantId == tenantId && row.StoryId == storyId)
            .OrderByDescending(row => row.Ordinal)
            .ToListAsync(cancellationToken);

    public Task<Guid?> FindIdForQuotationAsync(Guid tenantId, Guid quotationId, CancellationToken cancellationToken) =>
        dbContext.Projects
            .AsNoTracking()
            .Where(project => project.TenantId == tenantId && project.QuotationId == quotationId)
            .Select(project => (Guid?)project.Id)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlySet<Guid>> ListQuotationIdsWithProjectAsync(Guid tenantId, CancellationToken cancellationToken) =>
        (await dbContext.Projects
            .Where(project => project.TenantId == tenantId && project.QuotationId != null)
            .Select(project => project.QuotationId!.Value)
            .ToListAsync(cancellationToken))
        .ToHashSet();

    public void Add(Project project) => dbContext.Projects.Add(project);
}

internal sealed class ServiceTypeRepository(ProjectsDbContext dbContext) : IServiceTypeRepository
{
    // Con seguimiento: los handlers editan lo que leen.
    public async Task<IReadOnlyList<ServiceType>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.ServiceTypes.Where(type => type.TenantId == tenantId).ToListAsync(cancellationToken);

    public Task<ServiceType?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        dbContext.ServiceTypes.FirstOrDefaultAsync(type => type.TenantId == tenantId && type.Id == id, cancellationToken);

    public Task<ServiceType?> FindDefaultAsync(Guid tenantId, CancellationToken cancellationToken) =>
        dbContext.ServiceTypes.FirstOrDefaultAsync(type => type.TenantId == tenantId && type.IsDefault, cancellationToken);

    public void Add(ServiceType type) => dbContext.ServiceTypes.Add(type);
}

internal sealed class ScopeTemplateRepository(ProjectsDbContext dbContext) : IScopeTemplateRepository
{
    public async Task<IReadOnlyList<ScopeTemplate>> ListSummariesAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.ScopeTemplates.AsNoTracking().Where(template => template.TenantId == tenantId).ToListAsync(cancellationToken);

    public Task<ScopeTemplate?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        dbContext.ScopeTemplates.FirstOrDefaultAsync(template => template.TenantId == tenantId && template.Id == id, cancellationToken);

    public void Add(ScopeTemplate scopeTemplate) => dbContext.ScopeTemplates.Add(scopeTemplate);

    public void Remove(ScopeTemplate scopeTemplate) => dbContext.ScopeTemplates.Remove(scopeTemplate);
}
