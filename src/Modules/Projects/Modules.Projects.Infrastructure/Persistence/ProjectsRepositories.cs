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

internal sealed class TimeEntryRepository(ProjectsDbContext dbContext) : ITimeEntryRepository
{
    // Con seguimiento: editar y borrar un registro trabajan sobre lo que leen. La búsqueda va por tenant, historia e id: un registro de otra
    // historia es «no encontrado» y no se confunde con uno ajeno.
    public Task<TimeEntry?> FindAsync(Guid tenantId, Guid storyId, Guid entryId, CancellationToken cancellationToken) =>
        dbContext.TimeEntries.FirstOrDefaultAsync(
            entry => entry.TenantId == tenantId && entry.StoryId == storyId && entry.Id == entryId, cancellationToken);

    public async Task<IReadOnlyList<TimeEntry>> ListByStoryAsync(Guid tenantId, Guid storyId, CancellationToken cancellationToken) =>
        await dbContext.TimeEntries
            .AsNoTracking()
            .Where(entry => entry.TenantId == tenantId && entry.StoryId == storyId)
            .OrderByDescending(entry => entry.Date)
            .ThenByDescending(entry => entry.CreatedAt)
            .ThenBy(entry => entry.Id)
            .ToListAsync(cancellationToken);

    // Una sola consulta agrupada: el tablero pinta las horas de todas sus historias sin una consulta por historia.
    public async Task<IReadOnlyDictionary<Guid, int>> SumMinutesByStoryAsync(
        Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        (await dbContext.TimeEntries
            .AsNoTracking()
            .Where(entry => entry.TenantId == tenantId && entry.ProjectId == projectId)
            .GroupBy(entry => entry.StoryId)
            .Select(group => new { StoryId = group.Key, Minutes = group.Sum(entry => entry.Minutes) })
            .ToListAsync(cancellationToken))
        .ToDictionary(row => row.StoryId, row => row.Minutes);

    // Una sola consulta con DISTINCT por tenant y proyecto (tarjeta 645); sin orden: quien la usa ordena por nombre.
    public async Task<IReadOnlyList<Guid>> ListMemberIdsByProjectAsync(
        Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        await dbContext.TimeEntries
            .AsNoTracking()
            .Where(entry => entry.TenantId == tenantId && entry.ProjectId == projectId)
            .Select(entry => entry.MemberId)
            .Distinct()
            .ToListAsync(cancellationToken);

    // Una sola consulta por los cobros que reclaman los registros pedidos (tarjeta 647); el estado del registro se deriva con TimeEntryBilling.
    public async Task<IReadOnlyDictionary<Guid, ProjectChargeStatus>> FindChargeStatusesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> chargeIds, CancellationToken cancellationToken) =>
        chargeIds.Count == 0
            ? new Dictionary<Guid, ProjectChargeStatus>()
            : (await dbContext.Charges
                .AsNoTracking()
                .Where(charge => charge.TenantId == tenantId && chargeIds.Contains(charge.Id))
                .Select(charge => new { charge.Id, charge.Status })
                .ToListAsync(cancellationToken))
            .ToDictionary(row => row.Id, row => row.Status);

    public void Add(TimeEntry entry) => dbContext.TimeEntries.Add(entry);

    public void Remove(TimeEntry entry) => dbContext.TimeEntries.Remove(entry);
}

internal sealed class StoryTimerRepository(ProjectsDbContext dbContext) : IStoryTimerRepository
{
    // Con seguimiento: detener lo quita y arrancar en otra historia lo cambia por uno nuevo.
    public Task<StoryTimer?> FindRunningAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
        dbContext.StoryTimers.FirstOrDefaultAsync(
            timer => timer.TenantId == tenantId && timer.MemberId == memberId, cancellationToken);

    // Una sola consulta que cruza el cronómetro con su proyecto y su historia, todo dentro de este módulo.
    public Task<RunningTimerRow?> FindRunningRowAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
        (from timer in dbContext.StoryTimers.AsNoTracking()
         join project in dbContext.Projects on timer.ProjectId equals project.Id
         join story in dbContext.ProjectStories on timer.StoryId equals story.Id
         where timer.TenantId == tenantId && timer.MemberId == memberId
         select new RunningTimerRow(project.Id, project.Name, story.Id, story.Number, story.Title, timer.StartedAt))
        .FirstOrDefaultAsync(cancellationToken);

    public void Add(StoryTimer timer) => dbContext.StoryTimers.Add(timer);

    public void Remove(StoryTimer timer) => dbContext.StoryTimers.Remove(timer);
}
