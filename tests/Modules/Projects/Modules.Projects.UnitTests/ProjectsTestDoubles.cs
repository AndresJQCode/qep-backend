using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>La membresía activa del sujeto: siempre la misma, para el actor que <see cref="ProjectsCaller"/> atribuye a la actividad.</summary>
internal sealed class FakeMembershipDirectory(Guid? memberId = null) : IMembershipDirectory
{
    public Task<IReadOnlyCollection<string>?> FindActiveRolesAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyCollection<string>?>([]);

    public Task<Guid?> FindActiveMembershipIdAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(memberId);

    public Task<IReadOnlyList<Guid>> ListMembershipIdsByUserAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Guid>>(memberId is { } id ? [id] : []);
}

internal sealed class FakeExecutionContext(Guid tenantId, params string[] permissions) : IExecutionContext
{
    public Guid SubjectId { get; } = Guid.CreateVersion7();

    public TenantId TenantId { get; } = new(tenantId);

    public bool HasPermission(string permission) => permissions.Contains(permission, StringComparer.Ordinal);
}

/// <summary>Sin módulos dados (<c>null</c>): el guardia de módulos no bloquea, como con el stub de desarrollo. Con una lista, el tenant
/// tiene exactamente esos módulos contratados.</summary>
internal sealed class FakeTenantModules(IEnumerable<TenantModuleKey>? modules = null) : ITenantModules
{
    public Task<TenantModuleSet?> FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(modules is null ? null : TenantModuleSet.FromStored(modules));
}

internal sealed class FakeClock(DateTimeOffset utcNow) : IClock
{
    public DateTimeOffset UtcNow { get; } = utcNow;
}

/// <summary>Los costos guardados en memoria (tarjeta 672).</summary>
internal sealed class FakeProjectRoleCostRepository : IProjectRoleCostRepository
{
    public List<ProjectRoleCost> Stored { get; } = [];

    public int ListCalls { get; private set; }

    public Task<IReadOnlyList<ProjectRoleCost>> ListAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        ListCalls++;
        return Task.FromResult<IReadOnlyList<ProjectRoleCost>>(Stored.Where(cost => cost.TenantId == tenantId).ToList());
    }

    public Task<ProjectRoleCost?> FindAsync(
        Guid tenantId, Guid roleId, string currency, DateOnly effectiveFrom, CancellationToken cancellationToken) =>
        Task.FromResult(Stored.SingleOrDefault(cost => cost.TenantId == tenantId && cost.RoleId == roleId
            && cost.Currency == currency && cost.EffectiveFrom == effectiveFrom));

    public void Add(ProjectRoleCost cost) => Stored.Add(cost);
}

internal sealed class FakeProjectRoleRepository : IProjectRoleRepository
{
    public List<ProjectRole> Stored { get; } = [];

    public List<ProjectRole> Added { get; } = [];

    public int ListCalls { get; private set; }

    public Task<IReadOnlyList<ProjectRole>> ListAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        ListCalls++;
        IReadOnlyList<ProjectRole> roles = Stored
            .Where(role => role.TenantId == tenantId)
            .OrderBy(role => role.Position)
            .ToList();
        return Task.FromResult(roles);
    }

    public void Add(ProjectRole role)
    {
        Added.Add(role);
        Stored.Add(role);
    }
}

/// <summary>Las cotizaciones con plan que usan cada rol (spec 2026-12-15 §2, D-17), fijas por prueba: el conteo real es SQL de Quotations
/// detrás de un puerto, que se prueba contra Postgres.</summary>
internal sealed class FakeProjectRoleQuotationCounts(IReadOnlyDictionary<Guid, int>? counts = null) : IProjectRoleQuotationCounts
{
    public List<Guid> AskedFor { get; } = [];

    public Task<IReadOnlyDictionary<Guid, int>> CountAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        AskedFor.Add(tenantId);
        return Task.FromResult(counts ?? new Dictionary<Guid, int>());
    }
}

internal sealed class FakeProjectsUnitOfWork : IProjectsUnitOfWork
{
    public int Saves { get; private set; }

    public int TransactionsBegun { get; private set; }

    public int Commits { get; private set; }

    /// <summary>Lo que pasa en la base al guardar, si la prueba lo pide: simula el borde (por ejemplo, el índice único que responde con
    /// un 409), nunca el handler.</summary>
    public Action? OnSave { get; set; }

    /// <summary>Los cobros cuyo candado de facturación se tomó, y lo que pasa en la base justo después de tomarlo (tarjeta 677): la emisión que
    /// esperaba confirma ahí su fila.</summary>
    public List<Guid> LockedCharges { get; } = [];

    public Action<Guid>? OnChargeLock { get; set; }

    public Task LockChargeInvoicingAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken)
    {
        LockedCharges.Add(chargeId);
        OnChargeLock?.Invoke(chargeId);
        return Task.CompletedTask;
    }

    /// <summary>Los proyectos cuyo candado de horas se tomó, y lo que pasa en la base justo después de tomarlo (tarjeta 790): quien escribía en
    /// paralelo confirma ahí.</summary>
    public List<Guid> LockedHours { get; } = [];

    public Action<Guid>? OnHoursLock { get; set; }

    public Task LockHoursAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        LockedHours.Add(projectId);
        OnHoursLock?.Invoke(projectId);
        return Task.CompletedTask;
    }

    /// <summary>El estado que la base tiene al releerlo con la fila retenida (tarjeta 804), y los proyectos cuya fila se retuvo o se
    /// bloqueó.</summary>
    public ProjectStatus? StatusUnderLock { get; set; } = ProjectStatus.Active;

    public List<Guid> LockedStatuses { get; } = [];

    /// <summary>Lo que pasa en la base justo después de bloquear la fila del proyecto: quien arrancaba un cronómetro confirma ahí.</summary>
    public Action<Guid>? OnStatusLock { get; set; }

    public Task<ProjectStatus?> HoldStatusAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        LockedStatuses.Add(projectId);
        return Task.FromResult(StatusUnderLock);
    }

    public Task LockStatusAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        LockedStatuses.Add(projectId);
        OnStatusLock?.Invoke(projectId);
        return Task.CompletedTask;
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        Saves++;
        OnSave?.Invoke();
        return Task.CompletedTask;
    }

    /// <summary>Los dobles no rastrean nada: la prueba que simula una versión que choca dice aquí qué se pierde al soltar.</summary>
    public Action? OnDiscard { get; set; }

    public void DiscardPendingChanges() => OnDiscard?.Invoke();

    public Task<IProjectsTransaction> BeginTransactionAsync(CancellationToken cancellationToken)
    {
        TransactionsBegun++;
        return Task.FromResult<IProjectsTransaction>(new FakeTransaction(this));
    }

    private sealed class FakeTransaction(FakeProjectsUnitOfWork owner) : IProjectsTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken)
        {
            owner.Commits++;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

internal sealed class FakeServiceTypeRepository : IServiceTypeRepository
{
    public List<ServiceType> Stored { get; } = [];

    public Task<IReadOnlyList<ServiceType>> ListAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        IReadOnlyList<ServiceType> types = Stored.Where(type => type.TenantId == tenantId).ToList();
        return Task.FromResult(types);
    }

    public Task<ServiceType?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Stored.FirstOrDefault(type => type.TenantId == tenantId && type.Id == id));

    public Task<ServiceType?> FindDefaultAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(Stored.FirstOrDefault(type => type.TenantId == tenantId && type.IsDefault));

    public void Add(ServiceType type) => Stored.Add(type);

    /// <summary>Guarda un tipo de servicio real del dominio (para las pruebas de historias, tarjeta 643): del tenant dado, con el nombre dado, y por
    /// defecto o archivado si se pide. El único armador de tipos de esas pruebas.</summary>
    public ServiceType Seed(Guid tenantId, string name = "Desarrollo móvil", bool isDefault = false, bool archived = false)
    {
        var at = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
        var type = ServiceType.Create(
            tenantId, name, new ServiceVariantSnapshot(Guid.CreateVersion7(), Guid.CreateVersion7(), name, "SRV-001"), at);
        if (isDefault)
        {
            type.MarkDefault(at);
        }

        if (archived)
        {
            type.Archive(at);
        }

        Stored.Add(type);
        return type;
    }
}

internal sealed class FakeCatalogLookup : IProjectsCatalogLookup
{
    public Dictionary<Guid, ProjectsVariantFacts> Variants { get; } = [];

    public int Calls { get; private set; }

    public ProjectsVariantFacts Add(
        string name = "Desarrollo a la medida",
        string code = "SRV-001",
        bool isActive = true,
        bool isService = true,
        int? tax = 19,
        string? taxKind = "IVA")
    {
        var facts = new ProjectsVariantFacts(Guid.CreateVersion7(), Guid.CreateVersion7(), name, code, isActive, isService, tax, taxKind);
        Variants[facts.VariantId] = facts;
        return facts;
    }

    public Task<IReadOnlyDictionary<Guid, ProjectsVariantFacts>> FindVariantsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        Calls++;
        IReadOnlyDictionary<Guid, ProjectsVariantFacts> found = variantIds
            .Where(Variants.ContainsKey)
            .Distinct()
            .ToDictionary(id => id, id => Variants[id]);
        return Task.FromResult(found);
    }
}

internal sealed class FakeSiigoCodes : IProjectsSiigoCodes
{
    public Dictionary<Guid, string> Codes { get; } = [];

    public int Calls { get; private set; }

    public Task<IReadOnlyDictionary<Guid, string>> FindAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        Calls++;
        IReadOnlyDictionary<Guid, string> found = variantIds.Where(Codes.ContainsKey).ToDictionary(id => id, id => Codes[id]);
        return Task.FromResult(found);
    }
}

/// <summary>La auditoría es un borde: lo que el handler publica se afirma acá, en su doble.</summary>
internal sealed class FakeProjectsAuditPublisher : IProjectsAuditPublisher
{
    public List<(Guid TenantId, string Action, string ResourceType, string ResourceId, string Outcome)> Entries { get; } = [];

    /// <summary>Los campos que cada entrada declaró, en el mismo orden que <see cref="Entries"/>.</summary>
    public List<string[]> ChangedFields { get; } = [];

    /// <summary>Quién hizo cada entrada, en el mismo orden que <see cref="Entries"/>.</summary>
    public List<Guid> Actors { get; } = [];

    /// <summary>Cuándo pasó cada entrada, en el mismo orden que <see cref="Entries"/>.</summary>
    public List<DateTimeOffset> OccurredAt { get; } = [];

    public void Publish(
        Guid tenantId,
        Guid actorId,
        string action,
        string resourceType,
        string resourceId,
        string outcome,
        IReadOnlyCollection<string> changedFields,
        DateTimeOffset occurredAt)
    {
        Entries.Add((tenantId, action, resourceType, resourceId, outcome));
        ChangedFields.Add(changedFields.ToArray());
        Actors.Add(actorId);
        OccurredAt.Add(occurredAt);
    }

    /// <summary>Las entradas sin una persona detrás (tarjeta 640): ninguna prueba unitaria las lee; la auditoría del proceso se afirma contra
    /// Postgres en <c>ProjectsMilestoneDueWorkerTests</c>.</summary>
    public void PublishSystem(
        Guid tenantId,
        string action,
        string resourceType,
        string resourceId,
        IReadOnlyCollection<string> changedFields,
        DateTimeOffset occurredAt)
    {
    }
}

/// <summary>El evento de un cobro es un borde: aquí no se guarda nada; lo que el escritor publica se afirma contra el outbox, en la integración
/// (<c>ProjectsMilestoneDueWorkerTests</c>, tarjeta 640).</summary>
internal sealed class FakeProjectChargeEventPublisher : IProjectChargeEventPublisher
{
    /// <summary>Los hitos avisados: el aviso sale por un borde y es comportamiento (tarjeta 802).</summary>
    public List<(Guid MilestoneId, Guid ChargeId, string MilestoneName, DateOnly DueOn)> MilestonesDue { get; } = [];

    public void PublishMilestoneDue(
        Guid tenantId,
        Guid projectId,
        string projectName,
        Guid milestoneId,
        string milestoneName,
        Guid chargeId,
        DateOnly dueOn,
        DateTimeOffset occurredAt) => MilestonesDue.Add((milestoneId, chargeId, milestoneName, dueOn));

    public void PublishCutReady(
        Guid tenantId, Guid projectId, string projectName, Guid chargeId, DateOnly cutOn, DateTimeOffset occurredAt)
    {
    }
}

/// <summary>Las marcas del corte mensual (tarjeta 653): el orden y la concurrencia se prueban contra Postgres.</summary>
internal sealed class FakeProjectBillingCutMarks : IProjectBillingCutMarks
{
    private readonly Dictionary<Guid, DateOnly> _handled = [];

    public Task<bool> TryHandleAsync(Guid tenantId, Guid projectId, DateOnly cutOn, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (_handled.TryGetValue(projectId, out var through) && through >= cutOn)
        {
            return Task.FromResult(false);
        }

        _handled[projectId] = cutOn;
        return Task.FromResult(true);
    }
}

/// <summary>Los proyectos guardados en memoria. La lista y las búsquedas de verdad son SQL y se prueban contra Postgres.</summary>
internal sealed class FakeProjectRepository : IProjectRepository
{
    public List<Project> Stored { get; } = [];

    public Task<IReadOnlyList<ProjectListRow>> ListAsync(
        Guid tenantId, IReadOnlyCollection<ProjectStatus> statuses, string? search, CancellationToken cancellationToken)
    {
        IReadOnlyList<ProjectListRow> rows = Stored
            .Where(project => project.TenantId == tenantId && statuses.Contains(project.Status))
            .Select(project => new ProjectListRow(
                project.Id,
                project.Name,
                project.CustomerName,
                project.QuotationId,
                project.QuotationNumber,
                project.ResponsibleMemberId,
                project.Status,
                project.Stories.Count(story => story.Column == StoryColumn.Done),
                project.Stories.Count,
                project.Epics.Count,
                project.QuotedScope,
                project.ClosedOn,
                project.ClosingNote,
                project.CancelledAt,
                project.CancelReason))
            .ToList();
        return Task.FromResult(rows);
    }

    public Task<ProjectHoursFacts?> FindHoursFactsAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        Task.FromResult(Stored
            .Where(project => project.TenantId == tenantId && project.Id == projectId)
            .Select(project => new ProjectHoursFacts(project.Name, project.ResponsibleMemberId, project.QuotedScope))
            .FirstOrDefault());

    public Task<Guid?> FindResponsibleAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        Task.FromResult(Stored
            .Where(project => project.TenantId == tenantId && project.Id == projectId)
            .Select(project => (Guid?)project.ResponsibleMemberId)
            .FirstOrDefault());

    /// <summary>Una copia del proyecto, para simular lo que otra petición guardó sin tocar la instancia que ya se cargó.</summary>
    internal static Project Snapshot(Project project) => ShallowCopy.Of(project);

    public int FindCalls { get; private set; }

    public Task<Project?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken)
    {
        FindCalls++;
        return Task.FromResult(Stored.FirstOrDefault(project => project.TenantId == tenantId && project.Id == id));
    }

    public Task<IReadOnlyList<ProjectBillingRef>> ListBillingRefsAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        IReadOnlyList<ProjectBillingRef> refs = Stored
            .Where(project => project.TenantId == tenantId)
            .Select(project => new ProjectBillingRef(project.Id, project.Name, project.QuotationId))
            .ToList();
        return Task.FromResult(refs);
    }

    public List<ProjectStoryActivity> Activity { get; } = [];

    public Task<IReadOnlyList<ProjectStoryActivity>> ListActivityAsync(
        Guid tenantId, Guid storyId, CancellationToken cancellationToken)
    {
        IReadOnlyList<ProjectStoryActivity> rows = Activity
            .Where(row => row.TenantId == tenantId && row.StoryId == storyId)
            .OrderByDescending(row => row.Ordinal)
            .ToList();
        return Task.FromResult(rows);
    }

    public Task<Guid?> FindIdForQuotationAsync(Guid tenantId, Guid quotationId, CancellationToken cancellationToken) =>
        Task.FromResult(Stored
            .Where(project => project.TenantId == tenantId && project.QuotationId == quotationId)
            .Select(project => (Guid?)project.Id)
            .FirstOrDefault());

    public Task<IReadOnlySet<Guid>> ListQuotationIdsWithProjectAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        IReadOnlySet<Guid> ids = Stored
            .Where(project => project.TenantId == tenantId && project.QuotationId is not null)
            .Select(project => project.QuotationId!.Value)
            .ToHashSet();
        return Task.FromResult(ids);
    }

    public void Add(Project project) => Stored.Add(project);
}

/// <summary>La cotización que Projects lee por su puerto: es el borde hacia Quotations (el adaptador real pasa por el repositorio de
/// cotizaciones y se prueba contra Postgres).</summary>
internal sealed class FakeProjectsQuotationSource : IProjectsQuotationSource
{
    public Dictionary<Guid, ProjectsQuotationFacts> Facts { get; } = [];

    public List<ProjectsApprovedQuotation> Approved { get; } = [];

    public Task<ProjectsQuotationFacts?> FindAsync(Guid tenantId, Guid quotationId, CancellationToken cancellationToken) =>
        Task.FromResult(Facts.GetValueOrDefault(quotationId));

    public Task<IReadOnlyList<ProjectsApprovedQuotation>> ListApprovedAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProjectsApprovedQuotation>>(Approved);
}

/// <summary>Los miembros de la empresa vistos desde Projects: borde hacia Tenancy y Authorization.</summary>
internal sealed class FakeProjectsMemberDirectory : IProjectsMemberDirectory
{
    public List<ProjectsMember> Eligible { get; } = [];

    public Dictionary<Guid, string> Names { get; } = [];

    public int NameCalls { get; private set; }

    public Task<IReadOnlyList<ProjectsMember>> ListEligibleAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProjectsMember>>(Eligible);

    public Task<bool> IsEligibleAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
        Task.FromResult(Eligible.Any(member => member.MemberId == memberId));

    public Task<IReadOnlyDictionary<Guid, string>> FindNamesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken)
    {
        NameCalls++;
        IReadOnlyDictionary<Guid, string> found = memberIds.Where(Names.ContainsKey).Distinct().ToDictionary(id => id, id => Names[id]);
        return Task.FromResult(found);
    }
}

/// <summary>El puerto de tiempo de las historias: las que están en <see cref="WithTime"/> tienen registros. La consulta real llega con la
/// rebanada del registro de tiempo; mientras, el handler sólo tiene que preguntarle al puerto.</summary>
internal sealed class FakeProjectStoryTimeProbe : IProjectStoryTimeProbe
{
    public HashSet<Guid> WithTime { get; } = [];

    public int Calls { get; private set; }

    public Task<bool> HasTimeAsync(Guid tenantId, Guid storyId, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult(WithTime.Contains(storyId));
    }
}

/// <summary>Los registros de tiempo guardados en memoria. La suma agrupada y el orden de la lista de verdad son SQL y se prueban contra Postgres
/// (<c>ProjectTimePersistenceTests</c>); acá se reproducen con la misma regla para que los handlers vean lo que verían.</summary>
internal sealed class FakeTimeEntryRepository : ITimeEntryRepository
{
    public List<TimeEntry> Stored { get; } = [];

    public List<TimeEntry> Added { get; } = [];

    public List<TimeEntry> Removed { get; } = [];

    /// <summary>Las historias fuera del alcance: con «sólo fuera del alcance» salen sólo sus horas (tarjeta 668).</summary>
    public HashSet<Guid> OutOfScopeStories { get; } = [];

    public int CostedCalls { get; private set; }

    public Task<IReadOnlyList<CostedHour>> ListCostedAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        CostedCalls++;
        return Task.FromResult<IReadOnlyList<CostedHour>>(Stored
            .Where(entry => entry.TenantId == tenantId && entry.ProjectId == projectId)
            .Select(entry => new CostedHour(entry.StoryId, entry.MemberId, entry.Date, entry.Minutes, entry.Billable))
            .ToList());
    }

    public Task<TimeEntry?> FindAsync(Guid tenantId, Guid storyId, Guid entryId, CancellationToken cancellationToken) =>
        Task.FromResult(Stored.FirstOrDefault(entry => entry.TenantId == tenantId && entry.StoryId == storyId && entry.Id == entryId));

    public Task<IReadOnlyList<TimeEntry>> ListByStoryAsync(Guid tenantId, Guid storyId, CancellationToken cancellationToken)
    {
        IReadOnlyList<TimeEntry> rows = Stored
            .Where(entry => entry.TenantId == tenantId && entry.StoryId == storyId)
            .OrderByDescending(entry => entry.Date)
            .ThenByDescending(entry => entry.CreatedAt)
            .ThenBy(entry => entry.Id)
            .ToList();
        return Task.FromResult(rows);
    }

    /// <summary>Cuántas veces se pidió la suma por proyecto de la lista (tarjeta 790): una sola para cualquier tamaño.</summary>
    public int InScopeSumCalls { get; private set; }

    public Task<IReadOnlyDictionary<Guid, int>> SumInScopeMinutesByProjectAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken)
    {
        InScopeSumCalls++;
        IReadOnlyDictionary<Guid, int> sums = Stored
            .Where(entry => entry.TenantId == tenantId && projectIds.Contains(entry.ProjectId) && !OutOfScopeStories.Contains(entry.StoryId))
            .GroupBy(entry => entry.ProjectId)
            .ToDictionary(group => group.Key, group => group.Sum(entry => entry.Minutes));
        return Task.FromResult(sums);
    }

    /// <summary>Cuántas veces se pidió la suma por historia: el tablero la pide una sola vez.</summary>
    public int SumCalls { get; private set; }

    public Task<IReadOnlyDictionary<Guid, int>> SumMinutesByStoryAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        SumCalls++;
        IReadOnlyDictionary<Guid, int> sums = Stored
            .Where(entry => entry.TenantId == tenantId && entry.ProjectId == projectId)
            .GroupBy(entry => entry.StoryId)
            .ToDictionary(group => group.Key, group => group.Sum(entry => entry.Minutes));
        return Task.FromResult(sums);
    }

    public Task<IReadOnlyList<Guid>> ListMemberIdsByProjectAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        IReadOnlyList<Guid> members = Stored
            .Where(entry => entry.TenantId == tenantId && entry.ProjectId == projectId)
            .Select(entry => entry.MemberId)
            .Distinct()
            .ToList();
        return Task.FromResult(members);
    }

    /// <summary>Las filas que daría la consulta con la historia y el cobro; el filtro y la página se aplican acá con la misma regla en memoria
    /// (<see cref="TimeEntryBilling.StateOf"/>). La consulta de verdad es SQL y se prueba contra Postgres.</summary>
    public List<ProjectTimeEntryRow> ProjectRows { get; } = [];

    /// <summary>Cuántas veces se pidió la lista del proyecto.</summary>
    public int ProjectListCalls { get; private set; }

    public Task<ProjectTimeEntryPage> ListByProjectAsync(
        Guid tenantId, Guid projectId, ProjectTimeEntryFilter filter, int page, int pageSize, CancellationToken cancellationToken)
    {
        ProjectListCalls++;
        var filtered = ProjectRows
            .Where(row => (filter.From is null || row.Date >= filter.From)
                && (filter.To is null || row.Date <= filter.To)
                && (filter.MemberId is null || row.MemberId == filter.MemberId)
                && (filter.State is null || TimeEntryBilling.StateOf(row.Billable, row.ChargeStatus) == filter.State))
            .OrderByDescending(row => row.Date)
            .ThenBy(row => row.Id)
            .ToList();
        return Task.FromResult(new ProjectTimeEntryPage(filtered.Skip((page - 1) * pageSize).Take(pageSize).ToList(), filtered.Count));
    }

    public Task<IReadOnlyList<TimeEntry>> ListByIdsAsync(
        Guid tenantId, Guid projectId, IReadOnlyCollection<Guid> entryIds, CancellationToken cancellationToken)
    {
        IReadOnlyList<TimeEntry> found = Stored
            .Where(entry => entry.TenantId == tenantId && entry.ProjectId == projectId && entryIds.Contains(entry.Id))
            .ToList();
        return Task.FromResult(found);
    }

    /// <summary>El estado de cada cobro que reclama un registro, como lo daría la consulta a <c>project_charges</c>.</summary>
    public Dictionary<Guid, ProjectChargeStatus> ChargeStatuses { get; } = [];

    public Task<IReadOnlyDictionary<Guid, ProjectChargeStatus>> FindChargeStatusesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> chargeIds, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<Guid, ProjectChargeStatus> found = ChargeStatuses
            .Where(pair => chargeIds.Contains(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        return Task.FromResult(found);
    }

    /// <summary>El número de historia de cada historia (<c>HU-n</c>) para la hora más vieja; la consulta de verdad lo une con la historia. Sin dato, 1.</summary>
    public Dictionary<Guid, int> StoryNumbers { get; } = [];

    public int UnbilledGroupCalls { get; private set; }

    public int UnbilledOldestCalls { get; private set; }

    public int UnbilledMemberCalls { get; private set; }

    // Lo que decide la consulta de verdad: sin cobrar es lo no facturable (se cuenta aparte) y lo facturable cuyo cobro no está confirmado,
    // facturado ni pagado (nada lo reclama, está en un borrador o el cobro se anuló).
    private IEnumerable<TimeEntry> Unbilled(Guid tenantId, IReadOnlyCollection<Guid> projectIds, UnbilledTimeFilter filter) =>
        Stored.Where(entry => entry.TenantId == tenantId
            && projectIds.Contains(entry.ProjectId)
            && (filter.ProjectId is null || entry.ProjectId == filter.ProjectId)
            && (filter.MemberId is null || entry.MemberId == filter.MemberId)
            && (filter.Through is null || entry.Date <= filter.Through)
            && (!entry.Billable
                || entry.ChargeId is not { } chargeId
                || !ChargeStatuses.TryGetValue(chargeId, out var status)
                || !TimeEntryBilling.BilledStatuses.Contains(status)));

    public Task<IReadOnlyList<UnbilledTimeGroup>> ListUnbilledGroupsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, UnbilledTimeFilter filter, CancellationToken cancellationToken)
    {
        UnbilledGroupCalls++;
        IReadOnlyList<UnbilledTimeGroup> groups = Unbilled(tenantId, projectIds, filter)
            .GroupBy(entry => (entry.ProjectId, entry.MemberId, entry.Billable, entry.Minutes))
            .Select(group => new UnbilledTimeGroup(
                group.Key.ProjectId, group.Key.MemberId, group.Key.Billable, group.Key.Minutes, group.Count(), group.Min(entry => entry.Date)))
            .ToList();
        return Task.FromResult(groups);
    }

    public Task<OldestUnbilledEntry?> FindOldestUnbilledAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, UnbilledTimeFilter filter, CancellationToken cancellationToken)
    {
        UnbilledOldestCalls++;
        var oldest = Unbilled(tenantId, projectIds, filter)
            .Where(entry => entry.Billable)
            .OrderBy(entry => entry.Date)
            .ThenBy(entry => entry.CreatedAt)
            .ThenBy(entry => entry.Id)
            .FirstOrDefault();
        return Task.FromResult(oldest is null
            ? null
            : new OldestUnbilledEntry(oldest.Date, oldest.MemberId, oldest.ProjectId, oldest.StoryId, StoryNumbers.GetValueOrDefault(oldest.StoryId, 1)));
    }

    public Task<IReadOnlyList<Guid>> ListMemberIdsWithUnbilledAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken)
    {
        UnbilledMemberCalls++;
        IReadOnlyList<Guid> members = Unbilled(tenantId, projectIds, new UnbilledTimeFilter(null, null, null))
            .Select(entry => entry.MemberId)
            .Distinct()
            .ToList();
        return Task.FromResult(members);
    }

    public Task<IReadOnlyList<TimeEntry>> ListClaimableAsync(
        Guid tenantId, Guid projectId, DateOnly through, bool outOfScopeOnly, CancellationToken cancellationToken)
    {
        IReadOnlyList<TimeEntry> found = Stored
            .Where(entry => entry.TenantId == tenantId && entry.ProjectId == projectId && entry.Date <= through
                && (!outOfScopeOnly || OutOfScopeStories.Contains(entry.StoryId))
                && TimeEntryBilling.StateOf(entry.Billable, StatusOf(entry)) == TimeEntryState.Unbilled)
            .ToList();
        return Task.FromResult(found);
    }

    public Task<IReadOnlyList<TimeEntry>> ListByChargeAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken)
    {
        IReadOnlyList<TimeEntry> found = Stored.Where(entry => entry.TenantId == tenantId && entry.ChargeId == chargeId).ToList();
        return Task.FromResult(found);
    }

    public Task<IReadOnlyList<TimeEntry>> ListByChargeForUpdateAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken) =>
        ListByChargeAsync(tenantId, chargeId, cancellationToken);

    private ProjectChargeStatus? StatusOf(TimeEntry entry) =>
        entry.ChargeId is { } chargeId && ChargeStatuses.TryGetValue(chargeId, out var status) ? status : null;

    public void Add(TimeEntry entry)
    {
        Added.Add(entry);
        Stored.Add(entry);
    }

    public void Remove(TimeEntry entry)
    {
        Removed.Add(entry);
        Stored.Remove(entry);
    }
}

/// <summary>Los cronómetros corriendo en memoria. La fila de <c>GET /projects/timer</c> se arma con los proyectos del doble; la proyección de
/// verdad es una consulta y se prueba contra Postgres.</summary>
internal sealed class FakeStoryTimerRepository(FakeProjectRepository? projects = null) : IStoryTimerRepository
{
    public List<StoryTimer> Stored { get; } = [];

    public List<StoryTimer> Added { get; } = [];

    public List<StoryTimer> Removed { get; } = [];

    /// <summary>Cuántas veces se preguntó por el cronómetro corriendo.</summary>
    public int FindCalls { get; private set; }

    public Task<StoryTimer?> FindRunningAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)
    {
        FindCalls++;
        return Task.FromResult(Stored.FirstOrDefault(timer => timer.TenantId == tenantId && timer.MemberId == memberId));
    }

    public Task<RunningTimerRow?> FindRunningRowAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)
    {
        var timer = Stored.FirstOrDefault(candidate => candidate.TenantId == tenantId && candidate.MemberId == memberId);
        var project = timer is null ? null : projects?.Stored.FirstOrDefault(candidate => candidate.Id == timer.ProjectId);
        var story = project?.Stories.FirstOrDefault(candidate => candidate.Id == timer!.StoryId);
        RunningTimerRow? row = timer is null || project is null || story is null
            ? null
            : new RunningTimerRow(project.Id, project.Name, story.Id, story.Number, story.Title, timer.StartedAt);
        return Task.FromResult(row);
    }

    public Task<IReadOnlyList<StoryTimer>> ListByProjectAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        IReadOnlyList<StoryTimer> rows = Stored
            .Where(timer => timer.TenantId == tenantId && timer.ProjectId == projectId)
            .OrderBy(timer => timer.StartedAt)
            .ThenBy(timer => timer.Id)
            .ToList();
        return Task.FromResult(rows);
    }

    public void Add(StoryTimer timer)
    {
        Added.Add(timer);
        Stored.Add(timer);
    }

    public void Remove(StoryTimer timer)
    {
        Removed.Add(timer);
        Stored.Remove(timer);
    }
}

/// <summary>El reloj del tenant fijo: el instante de «ahora» y su zona (Bogotá por defecto, UTC−5 sin horario de verano).</summary>
internal sealed class FakeTenantClock(DateTimeOffset utcNow, string timeZone = "America/Bogota") : ITenantClock
{
    public int Calls { get; private set; }

    public Task<TenantCalendar> GetAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult(new TenantCalendar(utcNow, TimeZoneInfo.FindSystemTimeZoneById(timeZone)));
    }
}

/// <summary>Los clientes que Projects lee por su puerto: es el borde hacia Customers (el adaptador real se prueba contra Postgres). No
/// decide nada: que un inactivo cuente como no encontrado lo decide el caso de uso.</summary>
internal sealed class FakeProjectsCustomerLookup : IProjectsCustomerLookup
{
    public Dictionary<Guid, ProjectsCustomerFacts> Customers { get; } = [];

    public Task<ProjectsCustomerFacts?> FindAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken) =>
        Task.FromResult(Customers.GetValueOrDefault(customerId));
}

/// <summary>El correo de la prefactura es un borde: anota lo que se le pidió mandar.</summary>
internal sealed class FakeProjectPreInvoiceEmail : IProjectPreInvoiceEmail
{
    public List<ProjectPreInvoiceEmail> Sent { get; } = [];

    public Task<ProjectPreInvoiceEmailResult> SendAsync(ProjectPreInvoiceEmail email, CancellationToken cancellationToken)
    {
        Sent.Add(email);
        return Task.FromResult(ProjectPreInvoiceEmailResult.Sent);
    }
}

internal sealed class FakeProjectPreInvoiceUrls : IProjectPreInvoiceUrls
{
    public Uri? Compose(string tenantSlug, Func<string> newToken) => new($"https://app.example.com/prefactura/{tenantSlug}#token={newToken()}");
}

internal sealed class FakeProjectPreInvoiceLinkRepository : IProjectPreInvoiceLinkRepository
{
    public List<ProjectPreInvoiceLink> Added { get; } = [];

    public void Add(ProjectPreInvoiceLink link) => Added.Add(link);

    public Task<ProjectPreInvoiceLink?> FindByTokenHashAsync(Guid tenantId, byte[] tokenHash, CancellationToken cancellationToken) =>
        Task.FromResult(Added.FirstOrDefault(link => link.TenantId == tenantId && link.TokenHash.SequenceEqual(tokenHash)));
}

internal sealed class FakeTenantSlugDirectory(Guid tenantId) : ITenantSlugDirectory
{
    public Task<TenantId?> FindIdBySlugAsync(string normalizedSlug, CancellationToken cancellationToken) =>
        Task.FromResult(normalizedSlug == "acme" ? new TenantId(tenantId) : (TenantId?)null);
}

internal sealed class FakeProjectsPublicLogo : IProjectsPublicLogo
{
    public Task<string?> UrlAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
}

/// <summary>Lo que Tenancy dice de la empresa, fijo: es el borde hacia otro módulo.</summary>
internal sealed class FakeProjectsTenantDirectory(TenantStatus? status = null) : ITenantDirectory
{
    public Task<string?> GetSlugAsync(TenantId tenantId, CancellationToken cancellationToken) => Task.FromResult<string?>("acme");

    public Task<string?> GetDisplayNameAsync(TenantId tenantId, CancellationToken cancellationToken) => Task.FromResult<string?>("Acme");

    public Task<string?> GetTimeZoneAsync(TenantId tenantId, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    public Task<string?> GetDefaultCurrencyAsync(TenantId tenantId, CancellationToken cancellationToken) => Task.FromResult<string?>("COP");

    public Task<Guid?> GetLogoFileIdAsync(TenantId tenantId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

    public Task<TenantStatus?> GetStatusAsync(TenantId tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(status);

    // Una empresa que se atiende tiene fila, y con ella su formato regional.
    public Task<TenantRegionalSettings?> GetRegionalSettingsAsync(TenantId tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(status is null
            ? null
            : new TenantRegionalSettings("America/Bogota", TenantDateFormats.DayMonthYear, "COP", TenantNumberFormats.CommaDecimal));
}

/// <summary>El compositor del tablero con dobles vacíos de tiempo (sin registros ni cronómetro) y sin membresía: lo que las pruebas que sólo
/// miran otra cosa del tablero necesitan sin repetir el constructor. Las que miran las horas o el cronómetro pasan sus dobles.</summary>
internal static class TestBoardComposer
{
    public static ProjectBoardComposer Create(
        IExecutionContext context,
        IProjectsMemberDirectory members,
        ITimeEntryRepository? entries = null,
        IStoryTimerRepository? timers = null,
        Guid? memberId = null,
        ITenantClock? clock = null,
        IProjectChargeRepository? charges = null,
        IProjectsBillingPlanSource? plans = null) =>
        new(
            context,
            members,
            entries ?? new FakeTimeEntryRepository(),
            timers ?? new FakeStoryTimerRepository(),
            new ProjectsCaller(new FakeMembershipDirectory(memberId), context),
            new ProjectBillingPlanReader(plans ?? NoAdvancePlans, new FakeTenantDefaultCurrency(), new FakeProjectAddedMilestoneRepository()),
            TestAdvanceReader.Create(plans ?? NoAdvancePlans),
            charges ?? new FakeProjectChargeRepository(),
            clock ?? new FakeTenantClock(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero)));

    // Una cotización aprobada siempre tiene su plan: el tablero lo lee. Por defecto, uno Fixed sin hitos ni exigencia, que no bloquea nada.
    private static readonly FakeProjectsBillingPlanSource NoAdvancePlans = new()
    {
        DefaultPlan = new ProjectsBillingPlan(ProjectBillingMode.Fixed, "USD", false, [], null, [], null, null, 0),
    };
}

/// <summary>El plan de cobro congelado que Projects lee por su puerto: es el borde hacia Quotations (el adaptador real se prueba contra
/// Postgres). No calcula nada: devuelve lo que la prueba le puso.</summary>
internal sealed class FakeProjectsBillingPlanSource : IProjectsBillingPlanSource
{
    public Dictionary<Guid, ProjectsBillingPlan> Plans { get; } = [];

    /// <summary>El plan de cualquier cotización que la prueba no puso en <see cref="Plans"/>; <c>null</c> (lo normal) la deja sin plan.</summary>
    public ProjectsBillingPlan? DefaultPlan { get; init; }

    /// <summary>Cuántas veces se pidió el plan de una cotización.</summary>
    public int FindCalls { get; private set; }

    /// <summary>Cotizaciones que la prueba deja sin plan congelado aunque haya <see cref="DefaultPlan"/>: el dato roto.</summary>
    public HashSet<Guid> Missing { get; } = [];

    public Task<ProjectsBillingPlan?> FindAsync(Guid tenantId, Guid quotationId, CancellationToken cancellationToken)
    {
        FindCalls++;
        return Task.FromResult(Missing.Contains(quotationId) ? null : Plans.GetValueOrDefault(quotationId) ?? DefaultPlan);
    }

    /// <summary>Las consultas que hizo el caso de uso: «sin consultas de más» se afirma con esto.</summary>
    public List<IReadOnlyCollection<Guid>> ManyCalls { get; } = [];

    /// <summary>Los valores de los ítems que la prueba deja (tarjeta 673) y cuántas veces se pidieron.</summary>
    public IReadOnlyList<ProjectsQuotedItemValue>? ItemValues { get; set; } = [];

    public int ItemValueCalls { get; private set; }

    public Task<IReadOnlyList<ProjectsQuotedItemValue>?> ListItemValuesAsync(
        Guid tenantId, Guid quotationId, CancellationToken cancellationToken)
    {
        ItemValueCalls++;
        return Task.FromResult(ItemValues);
    }

    /// <summary>Lo cotizado por tipo que la prueba deja (tarjeta 676).</summary>
    public IReadOnlyList<ProjectsQuotedServiceValue>? ServiceValues { get; set; } = [];

    public Task<IReadOnlyList<ProjectsQuotedServiceValue>?> ListServiceValuesAsync(
        Guid tenantId, Guid quotationId, CancellationToken cancellationToken) => Task.FromResult(ServiceValues);

    /// <summary>Lo que valdría el hito de cada fase opcional, por id de fase (tarjeta 670); sin la fase, <c>null</c>.</summary>
    public Dictionary<Guid, ProjectsBillingAmounts> OptionalPhases { get; } = [];

    public Task<ProjectsBillingAmounts?> FindOptionalPhaseAsync(
        Guid tenantId, Guid quotationId, Guid phaseId, CancellationToken cancellationToken) =>
        Task.FromResult(OptionalPhases.GetValueOrDefault(phaseId));

    public Task<IReadOnlyDictionary<Guid, ProjectsBillingPlan>> FindManyAsync(
        Guid tenantId, IReadOnlyCollection<Guid> quotationIds, CancellationToken cancellationToken)
    {
        ManyCalls.Add(quotationIds);
        IReadOnlyDictionary<Guid, ProjectsBillingPlan> found = quotationIds
            .Distinct()
            .Where(id => !Missing.Contains(id) && (Plans.ContainsKey(id) || DefaultPlan is not null))
            .ToDictionary(id => id, id => Plans.GetValueOrDefault(id) ?? DefaultPlan!);
        return Task.FromResult(found);
    }
}

/// <summary>Los hitos agregados guardados en memoria (tarjeta 670), en el orden de la consulta de verdad (<c>CreatedAt</c>, <c>Id</c>).</summary>
internal sealed class FakeProjectAddedMilestoneRepository : IProjectAddedMilestoneRepository
{
    public List<ProjectAddedMilestone> Stored { get; } = [];

    public List<IReadOnlyCollection<Guid>> Calls { get; } = [];

    public void Add(ProjectAddedMilestone milestone) => Stored.Add(milestone);

    public Task<IReadOnlyList<ProjectAddedMilestone>> ListByProjectsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken)
    {
        Calls.Add(projectIds);
        IReadOnlyList<ProjectAddedMilestone> found = Stored
            .Where(milestone => milestone.TenantId == tenantId && projectIds.Contains(milestone.ProjectId))
            .OrderBy(milestone => milestone.CreatedAt).ThenBy(milestone => milestone.Id)
            .ToList();
        return Task.FromResult(found);
    }
}

internal static class TestCharges
{
    /// <summary>Un cobro por horas confirmado que descontó <paramref name="applied"/> del anticipo <paramref name="advanceChargeId"/>.</summary>
    public static ProjectCharge Discounting(
        Guid tenantId, Guid projectId, int number, string currency, Guid advanceChargeId, decimal applied)
    {
        var at = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        var charge = ProjectCharge.StartDraft(
            tenantId, projectId, number, "Horas trabajadas", currency, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 15), null, at);
        var line = new ChargeDraftLine(
            new ClaimedHour(
                Guid.CreateVersion7(), Guid.CreateVersion7(), 1, "Talleres", null, Guid.CreateVersion7(), new DateOnly(2026, 12, 10), 60,
                Guid.CreateVersion7()),
            Guid.CreateVersion7(), "Desarrollo", applied, ProjectRateSource.Quoted,
            new ChargeServiceType(Guid.CreateVersion7(), "Consultoría", 19), 19, applied, Late: false, Included: true);
        charge.Confirm(
            new ProjectChargeDraft([line], [], [], [], new ProjectChargeAmounts(0m, 0m, 0m, 0m), applied),
            new ProjectChargeIssuer(Guid.CreateVersion7(), "QCode S.A.S.", true),
            advanceChargeId,
            at);
        return charge;
    }
}

/// <summary>Los cobros guardados en memoria (spec 2026-12-22, tarjeta 633). «El más reciente» es el de número mayor, como en la consulta de
/// verdad (<c>ProjectChargeRepository</c>, que se prueba contra Postgres).</summary>
internal sealed class FakeProjectChargeRepository : IProjectChargeRepository
{
    public List<ProjectCharge> Stored { get; } = [];

    public Task<ProjectCharge?> FindAsync(Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken) =>
        Task.FromResult(Stored.FirstOrDefault(
            charge => charge.TenantId == tenantId && charge.ProjectId == projectId && charge.Id == chargeId));

    // Como la consulta de verdad (AsNoTracking): lo que se escriba después no cambia lo ya leído.
    public async Task<ProjectCharge?> FindUntrackedAsync(
        Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken) =>
        await FindAsync(tenantId, projectId, chargeId, cancellationToken) is { } found ? Snapshot(found) : null;

    public Task<ProjectCharge?> FindByPreInvoiceAsync(Guid tenantId, Guid preInvoiceId, CancellationToken cancellationToken) =>
        Task.FromResult(Stored.FirstOrDefault(
            charge => charge.TenantId == tenantId && charge.PreInvoices.Any(preInvoice => preInvoice.Id == preInvoiceId)));

    public Task<IReadOnlyList<ProjectCharge>> ListMissingPreInvoiceAccountAsync(
        Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        IReadOnlyList<ProjectCharge> rows = Stored
            .Where(charge => charge.TenantId == tenantId && charge.ProjectId == projectId
                && charge.Status == ProjectChargeStatus.Confirmed
                && charge.PreInvoices.Any(preInvoice =>
                    preInvoice.Status == ProjectPreInvoiceStatus.Generated && preInvoice.BillingAccount is null))
            .ToList();
        return Task.FromResult(rows);
    }

    public int ListByProjectCalls { get; private set; }

    public Task<IReadOnlyList<ProjectCharge>> ListByProjectAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        ListByProjectCalls++;
        IReadOnlyList<ProjectCharge> rows = Stored
            .Where(charge => charge.TenantId == tenantId && charge.ProjectId == projectId)
            .OrderByDescending(charge => charge.Number)
            .ToList();
        if (AfterList is { } after)
        {
            // Como la consulta de verdad (AsNoTracking): lo que se escriba después no cambia lo ya leído.
            rows = [.. rows.Select(Snapshot)];
            AfterList = null;
            after();
        }

        return Task.FromResult(rows);
    }

    public Task<IReadOnlyList<ProjectCharge>> ListByProjectForUpdateAsync(
        Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        IReadOnlyList<ProjectCharge> rows = Stored
            .Where(charge => charge.TenantId == tenantId && charge.ProjectId == projectId)
            .OrderByDescending(charge => charge.Number)
            .ToList();
        return Task.FromResult(rows);
    }

    /// <summary>Lo que otra petición alcanza a escribir justo después de la siguiente lectura de la lista.</summary>
    public Action? AfterList { get; set; }

    internal static ProjectCharge Snapshot(ProjectCharge charge) => ShallowCopy.Of(charge);

    public Task<ProjectCharge?> FindLatestOfMilestoneAsync(
        Guid tenantId, Guid projectId, Guid milestoneId, CancellationToken cancellationToken) =>
        Task.FromResult(Stored
            .Where(charge => charge.TenantId == tenantId && charge.ProjectId == projectId && charge.MilestoneId == milestoneId)
            .MaxBy(charge => charge.Number));

    public Task<ProjectCharge?> FindLatestOfSupportAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        Task.FromResult(Stored
            .Where(charge => charge.TenantId == tenantId && charge.ProjectId == projectId && charge.Kind == ProjectChargeKind.Support)
            .MaxBy(charge => charge.Number));

    public Task<ProjectCharge?> FindOpenDraftAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        Task.FromResult(Stored.FirstOrDefault(
            charge => charge.TenantId == tenantId && charge.ProjectId == projectId && charge.IsOpenDraft));

    /// <summary>Cuántas veces se preguntó por los pagos: sin la exigencia no se pregunta.</summary>
    public int PaidMilestoneCalls { get; private set; }

    public Task<IReadOnlyList<ProjectPaidMilestone>> ListPaidMilestonesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken)
    {
        PaidMilestoneCalls++;
        IReadOnlyList<ProjectPaidMilestone> rows = Stored
            .Where(charge => charge.TenantId == tenantId
                && projectIds.Contains(charge.ProjectId)
                && charge.Status == ProjectChargeStatus.Paid
                && charge.MilestoneId is not null)
            .Select(charge => new ProjectPaidMilestone(charge.ProjectId, charge.MilestoneId!.Value))
            .Distinct()
            .ToList();
        return Task.FromResult(rows);
    }

    public Task<IReadOnlyList<ProjectTouchedMilestone>> ListTouchedMilestonesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken)
    {
        IReadOnlyList<ProjectTouchedMilestone> rows = Stored
            .Where(charge => charge.TenantId == tenantId && projectIds.Contains(charge.ProjectId) && charge.MilestoneId is not null)
            .Select(charge => new ProjectTouchedMilestone(charge.ProjectId, charge.MilestoneId!.Value))
            .Distinct()
            .ToList();
        return Task.FromResult(rows);
    }

    /// <summary>Cuántas veces se preguntó por los hitos con un cobro vivo (tarjeta 802).</summary>
    public int LiveMilestoneCalls { get; private set; }

    /// <summary>Cuántas veces se pidió el último cobro de varios hitos: el tablero lo pide una vez y sólo si hay hito que mirar.</summary>
    public int LatestOfMilestonesCalls { get; private set; }

    public Task<IReadOnlyDictionary<Guid, ProjectCharge>> ListLatestOfMilestonesAsync(
        Guid tenantId, Guid projectId, IReadOnlyCollection<Guid> milestoneIds, CancellationToken cancellationToken)
    {
        LatestOfMilestonesCalls++;
        IReadOnlyDictionary<Guid, ProjectCharge> latest = Stored
            .Where(charge => charge.TenantId == tenantId && charge.ProjectId == projectId
                && charge.MilestoneId is { } milestone && milestoneIds.Contains(milestone))
            .GroupBy(charge => charge.MilestoneId!.Value)
            .ToDictionary(group => group.Key, group => group.MaxBy(charge => charge.Number)!);
        return Task.FromResult(latest);
    }

    public Task<IReadOnlySet<Guid>> ListLiveMilestonesAsync(
        Guid tenantId, Guid projectId, IReadOnlyCollection<Guid> milestoneIds, CancellationToken cancellationToken)
    {
        LiveMilestoneCalls++;
        IReadOnlySet<Guid> found = Stored
            .Where(charge => charge.TenantId == tenantId && charge.ProjectId == projectId
                && charge.Status != ProjectChargeStatus.Voided
                && charge.MilestoneId is { } milestone && milestoneIds.Contains(milestone))
            .Select(charge => charge.MilestoneId!.Value)
            .ToHashSet();
        return Task.FromResult(found);
    }

    public List<ProjectChargeLine> Lines { get; } = [];

    public Task<IReadOnlyList<ProjectChargeLine>> ListLinesAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken)
    {
        IReadOnlyList<ProjectChargeLine> rows = Lines.Where(line => line.TenantId == tenantId && line.ChargeId == chargeId).ToList();
        return Task.FromResult(rows);
    }

    public Task<IReadOnlyList<BilledStory>> ListBilledByStoryAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        var billed = Stored
            .Where(charge => charge.TenantId == tenantId && charge.ProjectId == projectId
                && TimeEntryBilling.BilledStatuses.Contains(charge.Status))
            .Select(charge => charge.Id)
            .ToHashSet();
        IReadOnlyList<BilledStory> rows = Lines
            .Where(line => billed.Contains(line.ChargeId))
            .GroupBy(line => line.StoryId)
            .Select(group => new BilledStory(group.Key, group.Sum(line => line.Value)))
            .ToList();
        return Task.FromResult(rows);
    }

    public void Add(ProjectCharge charge) => Stored.Add(charge);

    public void AddLines(IReadOnlyList<ProjectChargeLine> lines) => Lines.AddRange(lines);

    public void Remove(ProjectCharge charge) => Stored.Remove(charge);
}

/// <summary>El consecutivo por empresa, en memoria. El candado de fila y el «el número vuelve si no se confirma» son SQL y se prueban contra
/// Postgres (<c>ProjectChargePersistenceTests</c>).</summary>
internal sealed class FakeProjectChargeNumberGenerator : IProjectChargeNumberGenerator
{
    private readonly Dictionary<Guid, long> _last = [];

    public Task<long> NextAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        _last[tenantId] = _last.GetValueOrDefault(tenantId) + 1;
        return Task.FromResult(_last[tenantId]);
    }

    /// <summary>Cuántas veces se tomó el candado del consecutivo sin gastar número.</summary>
    public int Locks { get; private set; }

    // El candado sin gastar número es SQL (ClientPurchaseOrderPersistenceTests).
    public Task LockAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        Locks++;
        return Task.CompletedTask;
    }
}

/// <summary>Las órdenes de compra del cliente, en memoria (tarjeta 664).</summary>
internal sealed class FakeClientPurchaseOrderRepository : IClientPurchaseOrderRepository
{
    public List<ClientPurchaseOrder> Stored { get; } = [];

    public Task<IReadOnlyList<ClientPurchaseOrder>> ListByProjectAsync(
        Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        IReadOnlyList<ClientPurchaseOrder> rows = Of(tenantId, projectId);
        return Task.FromResult(rows);
    }

    public Task<IReadOnlyList<ClientPurchaseOrder>> ListByProjectForUpdateAsync(
        Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        ListByProjectAsync(tenantId, projectId, cancellationToken);

    public Task<ClientPurchaseOrder?> FindAsync(Guid tenantId, Guid projectId, Guid orderId, CancellationToken cancellationToken) =>
        Task.FromResult(Of(tenantId, projectId).FirstOrDefault(order => order.Id == orderId));

    public Task<IReadOnlySet<Guid>> FindNamedFilesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken)
    {
        IReadOnlySet<Guid> named = Stored
            .Where(order => order.TenantId == tenantId && fileIds.Contains(order.FileId))
            .Select(order => order.FileId)
            .ToHashSet();
        return Task.FromResult(named);
    }

    public void Add(ClientPurchaseOrder order) => Stored.Add(order);

    private List<ClientPurchaseOrder> Of(Guid tenantId, Guid projectId) =>
        [.. Stored.Where(order => order.TenantId == tenantId && order.ProjectId == projectId).OrderByDescending(order => order.CreatedAt)];
}

/// <summary>El consecutivo de las prefacturas, en memoria, con la misma regla que <see cref="FakeProjectChargeNumberGenerator"/>.</summary>
internal sealed class FakeProjectPreInvoiceNumberGenerator : IProjectPreInvoiceNumberGenerator
{
    private readonly Dictionary<Guid, long> _last = [];

    public Task<long> NextAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        _last[tenantId] = _last.GetValueOrDefault(tenantId) + 1;
        return Task.FromResult(_last[tenantId]);
    }
}

/// <summary>Las exigencias del anticipo quitadas, en memoria (tarjeta 638). La consulta de verdad es SQL y se prueba contra Postgres
/// (<c>ProjectAdvancePersistenceTests</c>).</summary>
internal sealed class FakeProjectAdvanceWaiverRepository : IProjectAdvanceWaiverRepository
{
    public List<ProjectAdvanceWaiver> Stored { get; } = [];

    /// <summary>Cuántas veces se preguntó: sin la exigencia no se pregunta.</summary>
    public int Calls { get; private set; }

    public Task<IReadOnlySet<Guid>> ListProjectIdsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken)
    {
        Calls++;
        IReadOnlySet<Guid> ids = Stored
            .Where(waiver => waiver.TenantId == tenantId && projectIds.Contains(waiver.ProjectId))
            .Select(waiver => waiver.ProjectId)
            .ToHashSet();
        return Task.FromResult(ids);
    }

    public void Add(ProjectAdvanceWaiver waiver) => Stored.Add(waiver);
}

/// <summary>Los ajustes de cobro en memoria (spec 2026-12-22, tarjeta 645). Con <c>Stored</c> el handler los encuentra y los cambia como la
/// base seguiría el agregado con seguimiento; <c>Added</c> son los que un caso de uso crea. La carrera y el token de versión son de la base y
/// se prueban contra Postgres (<c>ProjectTeamPersistenceTests</c>).</summary>
internal sealed class FakeProjectBillingSettingsRepository : IProjectBillingSettingsRepository
{
    public List<ProjectBillingSettings> Stored { get; } = [];

    public List<ProjectBillingSettings> Added { get; } = [];

    public int FindCalls { get; private set; }

    public Task<ProjectBillingSettings?> FindAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        FindCalls++;
        return Task.FromResult(Stored.FirstOrDefault(settings => settings.TenantId == tenantId && settings.ProjectId == projectId));
    }

    public int ListCalls { get; private set; }

    public Task<IReadOnlyDictionary<Guid, ProjectBillingSettings>> ListAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken)
    {
        ListCalls++;
        IReadOnlyDictionary<Guid, ProjectBillingSettings> found = Stored
            .Where(settings => settings.TenantId == tenantId && projectIds.Contains(settings.ProjectId))
            .ToDictionary(settings => settings.ProjectId);
        return Task.FromResult(found);
    }

    public void Add(ProjectBillingSettings settings)
    {
        Added.Add(settings);
        Stored.Add(settings);
    }
}

/// <summary>La lectura del anticipo armada con los dobles de borde (el plan, los cobros y las exigencias quitadas): lo que las pruebas
/// que no miran el anticipo necesitan sin repetir el constructor.</summary>
internal static class TestAdvanceReader
{
    public static ProjectAdvanceReader Create(
        IProjectsBillingPlanSource? plans = null,
        IProjectChargeRepository? charges = null,
        IProjectAdvanceWaiverRepository? waivers = null,
        IProjectAddedMilestoneRepository? added = null)
    {
        plans ??= new FakeProjectsBillingPlanSource();
        return new(
            new ProjectBillingPlanReader(plans, new FakeTenantDefaultCurrency(), added ?? new FakeProjectAddedMilestoneRepository()),
            charges ?? new FakeProjectChargeRepository(),
            waivers ?? new FakeProjectAdvanceWaiverRepository());
    }
}

/// <summary>Las empresas vistas desde Proyectos: es el borde hacia Companies (el adaptador real se prueba contra Postgres).</summary>
internal sealed class FakeProjectsCompanyLookup : IProjectsCompanyLookup
{
    public Dictionary<Guid, ProjectsCompanyFacts> Stored { get; } = [];

    public Task<ProjectsCompanyFacts?> FindAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken) =>
        Task.FromResult(Stored.GetValueOrDefault(companyId));
}

/// <summary>El compositor de cobros armado con los dobles de borde: el borrador lee las horas del repositorio en memoria y lo demás de dobles
/// vacíos.</summary>
internal static class TestChargeComposer
{
    public static ProjectChargeComposer Create(
        IProjectChargeRepository charges,
        IProjectsMemberDirectory members,
        ITimeEntryRepository? entries = null,
        IProjectsBillingPlanSource? plans = null,
        IProjectsCompanyLookup? companies = null,
        IProjectBillingSettingsRepository? settings = null,
        IClientPurchaseOrderRepository? orders = null,
        IProjectChargeElectronicInvoices? electronic = null) =>
        new(charges, members, DraftReader(entries, plans, companies, settings, charges), Gates(settings, orders, electronic));

    public static ProjectInvoiceGateReader Gates(
        IProjectBillingSettingsRepository? settings = null,
        IClientPurchaseOrderRepository? orders = null,
        IProjectChargeElectronicInvoices? electronic = null) =>
        new(
            settings ?? new FakeProjectBillingSettingsRepository(),
            orders ?? new FakeClientPurchaseOrderRepository(),
            electronic ?? new FakeProjectChargeElectronicInvoices());

    public static ClientPurchaseOrderWriter PurchaseOrders(
        IProjectChargeRepository charges, IExecutionContext context, IProjectsAuditPublisher? audit = null) =>
        new(
            new FakeClock(DateTimeOffset.UtcNow), context, new FakeProjectsUnitOfWork(), new FakeClientPurchaseOrderRepository(), charges,
            new FakeProjectChargeNumberGenerator(), audit ?? new FakeProjectsAuditPublisher());

    public static ProjectPreInvoiceGenerator PreInvoices(
        IProjectBillingSettingsRepository? settings = null,
        IProjectPreInvoiceNumberGenerator? numbers = null,
        IProjectsAuditPublisher? audit = null,
        IExecutionContext? context = null) =>
        new(
            settings ?? new FakeProjectBillingSettingsRepository(),
            numbers ?? new FakeProjectPreInvoiceNumberGenerator(),
            audit ?? new FakeProjectsAuditPublisher(),
            context ?? new FakeExecutionContext(Guid.Empty, []));

    public static ProjectChargeDraftReader DraftReader(
        ITimeEntryRepository? entries = null,
        IProjectsBillingPlanSource? plans = null,
        IProjectsCompanyLookup? companies = null,
        IProjectBillingSettingsRepository? settings = null,
        IProjectChargeRepository? charges = null) =>
        new(
            entries ?? new FakeTimeEntryRepository(),
            new ProjectMemberRatesLoader(
                new ProjectBillingPlanReader(plans ?? new FakeProjectsBillingPlanSource(), new FakeTenantDefaultCurrency(), new FakeProjectAddedMilestoneRepository()),
                new FakeProjectRoleRepository(),
                settings ?? new FakeProjectBillingSettingsRepository(),
                new FakeTenantDefaultCurrency()),
            companies ?? new FakeProjectsCompanyLookup(),
            new FakeServiceTypeRepository(),
            new FakeCatalogLookup(),
            new FakeProjectRepository(),
            charges ?? new FakeProjectChargeRepository());
}

/// <summary>El calendario laboral que Projects lee por su puerto (el adaptador real se prueba en Bootstrapper): anota lo que se le pidió y
/// devuelve lo que la prueba le puso.</summary>
internal sealed class FakeProjectsWorkCalendar : IProjectsWorkCalendar
{
    public List<(Guid TenantId, DateOnly From, DateOnly Through)> Calls { get; } = [];

    public IReadOnlyList<DateOnly> Days { get; init; } = [];

    public Task<IReadOnlyList<DateOnly>> ListNonWorkingDaysAsync(
        Guid tenantId, DateOnly from, DateOnly through, CancellationToken cancellationToken)
    {
        Calls.Add((tenantId, from, through));
        return Task.FromResult(Days);
    }
}

/// <summary>La moneda por defecto de la empresa, fija por prueba.</summary>
internal sealed class FakeTenantDefaultCurrency(string currency = "COP") : ITenantDefaultCurrency
{
    public Task<string> GetAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(currency);
}

/// <summary>Ayudas de las pruebas sobre registros de tiempo.</summary>
internal static class TestEntries
{
    /// <summary>Marca el registro como reclamado por ese cobro: <c>ChargeId</c> no tiene setter público, sólo lo escribe el cobro que se confirma.</summary>
    public static void ClaimedBy(TimeEntry entry, Guid chargeId) =>
        typeof(TimeEntry).GetProperty(nameof(TimeEntry.ChargeId))!.SetValue(entry, chargeId);
}

/// <summary>Un logger que guarda lo que se registró: nivel y mensaje ya formateado.</summary>
internal sealed class CapturingLogger<T> : Microsoft.Extensions.Logging.ILogger<T>
{
    public List<(Microsoft.Extensions.Logging.LogLevel Level, string Message)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

    public void Log<TState>(
        Microsoft.Extensions.Logging.LogLevel logLevel,
        Microsoft.Extensions.Logging.EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter) =>
        Entries.Add((logLevel, formatter(state, exception)));
}

/// <summary>La salida a `qcode-pdf`, el borde del PDF de la prefactura: guarda lo que se mandó a imprimir.</summary>
internal sealed class FakeProjectsPdfGateway : IProjectsPdfGateway
{
    public List<ProjectPreInvoicePdfDocument> Documents { get; } = [];

    public Task<byte[]> RenderAsync(
        string source, object data, string fileName, ProjectsPdfLogo? logo, CancellationToken cancellationToken)
    {
        Documents.Add((ProjectPreInvoicePdfDocument)data);
        return Task.FromResult<byte[]>([0x25, 0x50, 0x44, 0x46]);
    }
}

/// <summary>El logo de la empresa visto desde Proyectos: es el borde hacia Tenancy y Storage.</summary>
internal sealed class FakeProjectsTenantLogo : IProjectsTenantLogo
{
    public Task<ProjectsPdfLogo?> FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<ProjectsPdfLogo?>(null);
}

/// <summary>Las facturas electrónicas vigentes vistas desde Proyectos: es el borde hacia Facturación electrónica.</summary>
internal sealed class FakeProjectChargeElectronicInvoices : IProjectChargeElectronicInvoices
{
    public HashSet<Guid> Live { get; } = [];

    /// <summary>Los números de las facturas anuladas de cada cobro.</summary>
    public Dictionary<Guid, HashSet<string>> Annulled { get; } = [];

    public Task<IReadOnlySet<string>> ListAnnulledNumbersAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<string>>(Annulled.GetValueOrDefault(chargeId) ?? []);

    public Task<IReadOnlySet<Guid>> ListLiveAsync(
        Guid tenantId, IReadOnlyCollection<Guid> chargeIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<Guid>>(Live.Intersect(chargeIds).ToHashSet());
}

/// <summary>Lo que un proyecto exige para facturar, armado para las pruebas del dominio (tarjeta 664).</summary>
internal static class InvoiceGates
{
    public static ProjectInvoiceGate Of(bool preInvoice = false, bool purchaseOrder = false, params Guid[] inForce) =>
        new(preInvoice, purchaseOrder, inForce.ToHashSet(), new HashSet<Guid>());
}

internal sealed class FakeProjectHoursNoticeRepository : IProjectHoursNoticeRepository
{
    public List<ProjectHoursNotice> Stored { get; } = [];

    public Task<ProjectHoursNotice?> FindAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        Task.FromResult(Stored.FirstOrDefault(notice => notice.TenantId == tenantId && notice.ProjectId == projectId));

    public void Add(ProjectHoursNotice notice) => Stored.Add(notice);
}

/// <summary>El outbox es el borde: la prueba mira lo que se publicó.</summary>
internal sealed class FakeProjectHoursEventPublisher : IProjectHoursEventPublisher
{
    public sealed record Published(
        Guid TenantId, Guid ProjectId, string ProjectName, Guid ResponsibleMemberId, HoursStatus Status, int LoggedMinutes,
        int EstimatedMinutes, int Notice);

    public List<Published> Events { get; } = [];

    public void PublishThresholdReached(
        Guid tenantId,
        Guid projectId,
        string projectName,
        Guid responsibleMemberId,
        HoursConsumption consumption,
        int notice,
        DateTimeOffset occurredAt) =>
        Events.Add(new Published(
            tenantId, projectId, projectName, responsibleMemberId, consumption.Status!.Value, consumption.LoggedMinutes,
            consumption.EstimatedMinutes!.Value, notice));
}

/// <summary>El <see cref="ProjectHoursWriter"/> de verdad sobre los dobles de sus puertos.</summary>
internal static class TestHoursWriter
{
    public static ProjectHoursWriter Create(
        FakeProjectsUnitOfWork unitOfWork,
        FakeProjectRepository projects,
        FakeTimeEntryRepository entries,
        FakeProjectHoursNoticeRepository? notices = null,
        FakeProjectHoursEventPublisher? events = null,
        CapturingLogger<ProjectHoursWriter>? logger = null) =>
        new(unitOfWork, projects, entries, notices ?? new(), events ?? new(), logger ?? new());
}

/// <summary>Una copia superficial de un agregado, que no expone constructor ni copia propia.</summary>
internal static class ShallowCopy
{
    public static T Of<T>(T value)
        where T : class =>
        (T)typeof(object)
            .GetMethod("MemberwiseClone", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(value, null)!;
}

/// <summary>El feed del plazo de soporte en memoria (tarjeta 806): los proyectos que se le den y el cierre vigente de cada uno.</summary>
internal sealed class FakeProjectSupportFeed : IProjectSupportFeed
{
    public List<ProjectSupportProject> Projects { get; } = [];

    /// <summary>El cierre vigente por proyecto; sin entrada, el proyecto no está cerrado.</summary>
    public Dictionary<Guid, Guid> ClosingIds { get; } = [];

    public Task<IReadOnlyList<Guid>> ListTenantIdsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Guid>>([]);

    public Task<IReadOnlyList<ProjectSupportProject>> ListProjectsAsync(
        Guid tenantId, Guid? afterProjectId, int take, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProjectSupportProject>>(Projects.Take(take).ToList());

    public Task<Guid?> FindClosingIdAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        Task.FromResult(ClosingIds.TryGetValue(projectId, out var closingId) ? closingId : (Guid?)null);
}

/// <summary>La marca de los cierres avisados: como la llave primaria de la tabla, sólo la primera de cada cierre gana. Que dos réplicas a la vez
/// dejen una sola marca lo prueba la integración con Postgres.</summary>
internal sealed class FakeProjectSupportNoticeMarks : IProjectSupportNoticeMarks
{
    public HashSet<Guid> Marked { get; } = [];

    public Task<bool> TryMarkAsync(
        Guid tenantId, Guid projectId, Guid closingId, DateTimeOffset now, CancellationToken cancellationToken) =>
        Task.FromResult(Marked.Add(closingId));
}

internal sealed class FakeProjectSupportEventPublisher : IProjectSupportEventPublisher
{
    public sealed record Ending(
        Guid TenantId, Guid ProjectId, string ProjectName, Guid ResponsibleMemberId, Guid ClosingId, DateOnly EndsOn);

    public List<Ending> Events { get; } = [];

    public void PublishEnding(
        Guid tenantId, Guid projectId, string projectName, Guid responsibleMemberId, Guid closingId, DateOnly endsOn,
        DateTimeOffset occurredAt) =>
        Events.Add(new Ending(tenantId, projectId, projectName, responsibleMemberId, closingId, endsOn));
}
