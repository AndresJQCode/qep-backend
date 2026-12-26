using BuildingBlocks.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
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

internal sealed partial class ProjectRepository(ProjectsDbContext dbContext, ILogger<ProjectRepository> logger) : IProjectRepository
{
    private const string LikeEscapeCharacter = "\\";

    // La barra va primero: escaparla después convertiría en literal la barra que acaban de agregar los otros dos reemplazos.
    private static string LikePattern(string term) => "%" + term
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal) + "%";

    // Los conteos se calculan en la base con subconsultas: la lista no carga las historias ni las épicas.
    public async Task<IReadOnlyList<ProjectListRow>> ListAsync(
        Guid tenantId, IReadOnlyCollection<ProjectStatus> statuses, string? search, CancellationToken cancellationToken)
    {
        var projects = dbContext.Projects.AsNoTracking()
            .Where(project => project.TenantId == tenantId && statuses.Contains(project.Status));

        var term = search?.Trim();
        if (!string.IsNullOrEmpty(term))
        {
            var pattern = LikePattern(term);
            projects = projects.Where(project =>
                EF.Functions.ILike(project.Name, pattern, LikeEscapeCharacter)
                || EF.Functions.ILike(project.CustomerName, pattern, LikeEscapeCharacter));
        }

        var rows = await projects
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
                dbContext.ProjectEpics.Count(epic => epic.ProjectId == project.Id),
                null,
                project.ClosedOn,
                project.ClosingNote,
                project.CancelledAt,
                project.CancelReason))
            .ToListAsync(cancellationToken);

        // El alcance va aparte (tarjeta 812): un jsonb ilegible en la misma consulta tumbaría la lista de toda la empresa. Sólo lo tienen los
        // proyectos con cotización.
        var scopes = await ScopesOfAsync(
            tenantId, rows.Where(row => row.QuotationId is not null).Select(row => row.Id).ToArray(), cancellationToken);
        return rows.Select(row => row with { QuotedScope = scopes.GetValueOrDefault(row.Id) }).ToList();
    }

    // Un jsonb que no se puede leer deja sin alcance sólo a su proyecto: ver ReadableRows.
    private async Task<IReadOnlyDictionary<Guid, QuotedScope?>> ScopesOfAsync(
        Guid tenantId, Guid[] ids, CancellationToken cancellationToken)
    {
        var rows = await ReadableRows.ReadAsync(
            ids,
            (batch, token) => dbContext.Projects
                .AsNoTracking()
                .Where(project => project.TenantId == tenantId && batch.Contains(project.Id))
                .Select(project => new { project.Id, project.QuotedScope })
                .ToListAsync(token),
            (id, exceptionType) => LogUnreadableScope(logger, id, exceptionType),
            cancellationToken);
        return rows.ToDictionary(row => row.Id, row => row.QuotedScope);
    }

    // Sin el nombre del proyecto, el contenido ni el mensaje de la excepción, que puede traer el dato.
    [LoggerMessage(Level = LogLevel.Error, Message = "The quoted scope of project {ProjectId} cannot be read ({ExceptionType}); the list leaves it out.")]
    private static partial void LogUnreadableScope(ILogger logger, Guid projectId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Error, Message = "The quoted scope of project {ProjectId} cannot be read ({ExceptionType}); its hours notice is skipped.")]
    private static partial void LogUnreadableHoursScope(ILogger logger, Guid projectId, string exceptionType);

    public Task<Project?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        dbContext.Projects
            .Include(project => project.Epics)
            .Include(project => project.Stories)
            .ThenInclude(story => story.Criteria)
            // Siempre: sobre un agregado sin dependencias cargadas, un ciclo se aceptaría sin fallar.
            .Include(project => project.Stories)
            .ThenInclude(story => story.Dependencies)
            .AsSplitQuery()
            .FirstOrDefaultAsync(project => project.TenantId == tenantId && project.Id == id, cancellationToken);

    // Una sola consulta con tres columnas (tarjeta 648): quien valora las horas de todos los proyectos no carga épicas ni historias.
    public async Task<IReadOnlyList<ProjectBillingRef>> ListBillingRefsAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.Projects
            .AsNoTracking()
            .Where(project => project.TenantId == tenantId)
            .Select(project => new ProjectBillingRef(project.Id, project.Name, project.QuotationId))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ProjectStoryActivity>> ListActivityAsync(
        Guid tenantId, Guid storyId, CancellationToken cancellationToken) =>
        await dbContext.StoryActivities
            .AsNoTracking()
            .Where(row => row.TenantId == tenantId && row.StoryId == storyId)
            .OrderByDescending(row => row.Ordinal)
            .ToListAsync(cancellationToken);

    // Un jsonb ilegible no puede impedir guardar las horas (tarjeta 812): sale null, registrado, y quien guarda no avisa.
    public async Task<ProjectHoursFacts?> FindHoursFactsAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        var facts = await ReadableRows.ReadAsync(
            [projectId],
            (batch, token) => dbContext.Projects
                .AsNoTracking()
                .Where(project => project.TenantId == tenantId && batch.Contains(project.Id))
                .Select(project => new ProjectHoursFacts(project.Name, project.ResponsibleMemberId, project.QuotedScope))
                .ToListAsync(token),
            (id, exceptionType) => LogUnreadableHoursScope(logger, id, exceptionType),
            cancellationToken);
        return facts.SingleOrDefault();
    }

    public Task<Guid?> FindResponsibleAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        dbContext.Projects
            .AsNoTracking()
            .Where(project => project.TenantId == tenantId && project.Id == projectId)
            .Select(project => (Guid?)project.ResponsibleMemberId)
            .SingleOrDefaultAsync(cancellationToken);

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

    // Una sola consulta para toda la lista (tarjeta 790): los registros unidos a su historia, sin lo fuera del alcance, agrupados por proyecto.
    public async Task<IReadOnlyDictionary<Guid, int>> SumInScopeMinutesByProjectAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken)
    {
        if (projectIds.Count == 0)
        {
            return new Dictionary<Guid, int>();
        }

        var rows = await dbContext.TimeEntries
            .AsNoTracking()
            .Where(entry => entry.TenantId == tenantId && projectIds.Contains(entry.ProjectId))
            .Join(
                dbContext.ProjectStories.Where(story => !story.OutOfScope),
                entry => entry.StoryId,
                story => story.Id,
                (entry, story) => entry)
            .GroupBy(entry => entry.ProjectId)
            .Select(group => new { ProjectId = group.Key, Minutes = group.Sum(entry => entry.Minutes) })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.ProjectId, row => row.Minutes);
    }

    // Una sola consulta con DISTINCT por tenant y proyecto (tarjeta 645); sin orden: quien la usa ordena por nombre.
    public async Task<IReadOnlyList<Guid>> ListMemberIdsByProjectAsync(
        Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        await dbContext.TimeEntries
            .AsNoTracking()
            .Where(entry => entry.TenantId == tenantId && entry.ProjectId == projectId)
            .Select(entry => entry.MemberId)
            .Distinct()
            .ToListAsync(cancellationToken);

    // Una sola consulta con la historia y el cobro (LEFT JOIN) y la página en SQL (tarjeta 647). El filtro `state` repite en SQL lo que
    // TimeEntryBilling.StateOf decide en memoria: lo que no es Billed ni InDraft cuenta como Unbilled, como el `_ =>` de StateOf, para que un estado
    // nuevo de cobro no deje registros fuera de todos los filtros. Una prueba recorre los cinco estados por los dos caminos.
    public async Task<ProjectTimeEntryPage> ListByProjectAsync(
        Guid tenantId, Guid projectId, ProjectTimeEntryFilter filter, int page, int pageSize, CancellationToken cancellationToken)
    {
        var billed = TimeEntryBilling.BilledStatuses;
        var query =
            from entry in dbContext.TimeEntries.AsNoTracking()
            join story in dbContext.ProjectStories.AsNoTracking() on entry.StoryId equals story.Id
            join charge in dbContext.Charges.AsNoTracking() on entry.ChargeId equals charge.Id into claims
            from claim in claims.DefaultIfEmpty()
            where entry.TenantId == tenantId && entry.ProjectId == projectId
            select new { entry, story, claim };

        if (filter.From is { } from)
        {
            query = query.Where(row => row.entry.Date >= from);
        }

        if (filter.To is { } to)
        {
            query = query.Where(row => row.entry.Date <= to);
        }

        if (filter.MemberId is { } memberId)
        {
            query = query.Where(row => row.entry.MemberId == memberId);
        }

        if (filter.State is { } state)
        {
            query = state switch
            {
                TimeEntryState.NonBillable => query.Where(row => !row.entry.Billable),
                TimeEntryState.Billed => query.Where(row => row.entry.Billable && row.claim != null && billed.Contains(row.claim.Status)),
                TimeEntryState.InDraft => query.Where(row => row.entry.Billable && row.claim != null && row.claim.Status == ProjectChargeStatus.Draft),
                _ => query.Where(row => row.entry.Billable
                    && (row.claim == null || (row.claim.Status != ProjectChargeStatus.Draft && !billed.Contains(row.claim.Status)))),
            };
        }

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(row => row.entry.Date)
            .ThenByDescending(row => row.entry.CreatedAt)
            .ThenBy(row => row.entry.Id)
            // El salto va en long: con page = int.MaxValue, (page - 1) * pageSize desbordaba el entero (como ApiKeyRequestRepository).
            .Skip((int)Math.Min((long)(page - 1) * pageSize, int.MaxValue))
            .Take(pageSize)
            .Select(row => new ProjectTimeEntryRow(
                row.entry.Id,
                row.entry.StoryId,
                row.story.Number,
                row.story.Title,
                row.story.OutOfScope,
                row.entry.MemberId,
                row.entry.Date,
                row.entry.Minutes,
                row.entry.Note,
                row.entry.Billable,
                row.entry.ChargeId,
                row.claim == null ? null : (ProjectChargeStatus?)row.claim.Status))
            .ToListAsync(cancellationToken);
        return new ProjectTimeEntryPage(rows, total);
    }

    // Tarjeta 648: sin cobrar es lo no facturable (se cuenta aparte) y lo facturable cuyo cobro no está Confirmed, Invoiced ni Paid (sin cobro, en
    // Draft o Voided): el complemento de `Billed` de TimeEntryBilling.StateOf. Es el tercer sitio de la regla (memoria, filtro `state` y ésta; no comparten predicado porque proyectan filas distintas): una
    // prueba recorre los cinco estados del cobro por la vista de horas sin cobrar.
    private IQueryable<UnbilledRow> UnbilledRows(Guid tenantId, IReadOnlyCollection<Guid> projectIds, UnbilledTimeFilter filter)
    {
        var billed = TimeEntryBilling.BilledStatuses;
        var query =
            from entry in dbContext.TimeEntries.AsNoTracking()
            join charge in dbContext.Charges.AsNoTracking() on entry.ChargeId equals charge.Id into claims
            from claim in claims.DefaultIfEmpty()
            where entry.TenantId == tenantId
                && projectIds.Contains(entry.ProjectId)
                && (!entry.Billable || claim == null || !billed.Contains(claim.Status))
            select new UnbilledRow
            {
                Id = entry.Id,
                ProjectId = entry.ProjectId,
                MemberId = entry.MemberId,
                StoryId = entry.StoryId,
                Billable = entry.Billable,
                Minutes = entry.Minutes,
                Date = entry.Date,
                CreatedAt = entry.CreatedAt,
            };
        if (filter.ProjectId is { } projectId)
        {
            query = query.Where(row => row.ProjectId == projectId);
        }

        if (filter.MemberId is { } memberId)
        {
            query = query.Where(row => row.MemberId == memberId);
        }

        if (filter.Through is { } through)
        {
            query = query.Where(row => row.Date <= through);
        }

        return query;
    }

    // Con inicializador de miembros y no posicional: EF no traduce un constructor con parámetros dentro de un Join o un GroupBy posterior.
    private sealed class UnbilledRow
    {
        public Guid Id { get; init; }

        public Guid ProjectId { get; init; }

        public Guid MemberId { get; init; }

        public Guid StoryId { get; init; }

        public bool Billable { get; init; }

        public int Minutes { get; init; }

        public DateOnly Date { get; init; }

        public DateTimeOffset CreatedAt { get; init; }
    }

    // Una sola consulta agrupada por proyecto, persona, billable y minutos, con el conteo y la fecha más vieja (tarjeta 648).
    public async Task<IReadOnlyList<UnbilledTimeGroup>> ListUnbilledGroupsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, UnbilledTimeFilter filter, CancellationToken cancellationToken) =>
        await UnbilledRows(tenantId, projectIds, filter)
            .GroupBy(row => new { row.ProjectId, row.MemberId, row.Billable, row.Minutes })
            .Select(group => new UnbilledTimeGroup(
                group.Key.ProjectId, group.Key.MemberId, group.Key.Billable, group.Key.Minutes, group.Count(), group.Min(row => row.Date)))
            .ToListAsync(cancellationToken);

    // Una sola consulta con la historia (tarjeta 648): sólo lo facturable, porque «la más vieja» es de lo que se puede cobrar.
    public async Task<OldestUnbilledEntry?> FindOldestUnbilledAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, UnbilledTimeFilter filter, CancellationToken cancellationToken) =>
        await (from row in UnbilledRows(tenantId, projectIds, filter)
               join story in dbContext.ProjectStories.AsNoTracking() on row.StoryId equals story.Id
               where row.Billable
               orderby row.Date, row.CreatedAt, row.Id
               select new OldestUnbilledEntry(row.Date, row.MemberId, row.ProjectId, row.StoryId, story.Number))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<Guid>> ListMemberIdsWithUnbilledAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken) =>
        await UnbilledRows(tenantId, projectIds, new UnbilledTimeFilter(null, null, null))
            .Select(row => row.MemberId)
            .Distinct()
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<TimeEntry>> ListByIdsAsync(
        Guid tenantId, Guid projectId, IReadOnlyCollection<Guid> entryIds, CancellationToken cancellationToken) =>
        await dbContext.TimeEntries
            .Where(entry => entry.TenantId == tenantId && entry.ProjectId == projectId && entryIds.Contains(entry.Id))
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

    // Tarjeta 650: facturable, hasta la fecha y sin cobro vivo (sin cobro o anulado): el complemento de InDraft y Billed de
    // TimeEntryBilling.StateOf. Cuarto sitio de la regla. Con seguimiento: el borrador sube la Version de cada uno.
    public async Task<IReadOnlyList<TimeEntry>> ListClaimableAsync(
        Guid tenantId, Guid projectId, DateOnly through, bool outOfScopeOnly, CancellationToken cancellationToken)
    {
        var billed = TimeEntryBilling.BilledStatuses;
        return await dbContext.TimeEntries
            .Where(entry => entry.TenantId == tenantId
                && entry.ProjectId == projectId
                && entry.Billable
                && entry.Date <= through
                && !dbContext.Charges.Any(charge => charge.Id == entry.ChargeId
                    && (charge.Status == ProjectChargeStatus.Draft || billed.Contains(charge.Status)))
                // Tarjeta 668: el filtro va en la misma consulta, para no leer las historias antes del candado.
                && (!outOfScopeOnly || dbContext.ProjectStories.Any(story => story.Id == entry.StoryId && story.OutOfScope)))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TimeEntry>> ListByChargeAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken) =>
        await dbContext.TimeEntries
            .AsNoTracking()
            .Where(entry => entry.TenantId == tenantId && entry.ChargeId == chargeId)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<TimeEntry>> ListByChargeForUpdateAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken) =>
        await dbContext.TimeEntries
            .Where(entry => entry.TenantId == tenantId && entry.ChargeId == chargeId)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<CostedHour>> ListCostedAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        await dbContext.TimeEntries
            .AsNoTracking()
            .Where(entry => entry.TenantId == tenantId && entry.ProjectId == projectId)
            .Select(entry => new CostedHour(entry.StoryId, entry.MemberId, entry.Date, entry.Minutes, entry.Billable))
            .ToListAsync(cancellationToken);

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

    // Con seguimiento: cancelar el proyecto los detiene y los quita.
    public async Task<IReadOnlyList<StoryTimer>> ListByProjectAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        await dbContext.StoryTimers
            .Where(timer => timer.TenantId == tenantId && timer.ProjectId == projectId)
            .OrderBy(timer => timer.StartedAt)
            .ThenBy(timer => timer.Id)
            .ToListAsync(cancellationToken);

    public void Add(StoryTimer timer) => dbContext.StoryTimers.Add(timer);

    public void Remove(StoryTimer timer) => dbContext.StoryTimers.Remove(timer);
}
