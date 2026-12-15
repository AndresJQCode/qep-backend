using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Projects.UnitTests;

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

    public Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        Saves++;
        return Task.CompletedTask;
    }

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

    public void Publish(
        Guid tenantId,
        Guid actorId,
        string action,
        string resourceType,
        string resourceId,
        string outcome,
        IReadOnlyCollection<string> changedFields,
        DateTimeOffset occurredAt) =>
        Entries.Add((tenantId, action, resourceType, resourceId, outcome));
}
