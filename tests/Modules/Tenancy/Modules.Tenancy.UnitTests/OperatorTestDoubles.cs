using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

// Dobles de la consola de operador (spec 2026-10-08). A mano, como el resto del repo: lo que la
// prueba no usa lanza, para que no pase por un camino que no creía estar ejerciendo.

internal sealed class FixedTenantDirectory(TenantStatus? status) : ITenantDirectory
{
    public List<TenantId> Asked { get; } = [];

    public Task<TenantStatus?> GetStatusAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        Asked.Add(tenantId);
        return Task.FromResult(status);
    }

    public Task<string?> GetSlugAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<string?> GetDisplayNameAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<string?> GetTimeZoneAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<string?> GetDefaultCurrencyAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<Guid?> GetLogoFileIdAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<TenantRegionalSettings?> GetRegionalSettingsAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();
}

internal sealed class FixedOperatorTenant(Guid? operatorTenantId) : IOperatorTenant
{
    public bool IsOperator(Guid tenantId) => operatorTenantId == tenantId;
}

internal sealed class OperatorContext(TenantId tenantId, params string[] permissions) : IExecutionContext
{
    public Guid SubjectId { get; } = Guid.CreateVersion7();
    public TenantId TenantId => tenantId;
    public bool HasPermission(string permission) => permissions.Contains(permission, StringComparer.Ordinal);
}

/// <summary>El lector con respuestas fijas. Anota cada pregunta: las pruebas de doble capa exigen que un
/// no operador nunca llegue a buscar el destino.</summary>
internal sealed class FixedOperatorTenantReader : IOperatorTenantReader
{
    public OperatorTenantListing Listing { get; set; } = new([], 0, 0, 0, 0);
    public Dictionary<TenantId, OperatorTenantSnapshot> Snapshots { get; } = [];
    public List<string> Asked { get; } = [];

    public Task<OperatorTenantListing> ListAsync(string? search, int page, int pageSize, CancellationToken cancellationToken)
    {
        Asked.Add($"list:{search}:{page}:{pageSize}");
        return Task.FromResult(Listing);
    }

    /// <summary>Con él, el snapshot trae la eliminación abierta que el repositorio tenga en ese momento, como el lector real.</summary>
    public InMemoryTenantDeletions? Deletions { get; init; }

    public TenantAccountImpact Accounts { get; set; } = new(0, 0);

    public Task<OperatorTenantSnapshot?> FindAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        Asked.Add($"find:{tenantId}");
        var snapshot = Snapshots.GetValueOrDefault(tenantId);
        if (snapshot is not null && Deletions?.Open(tenantId) is { } open)
        {
            snapshot = snapshot with { Deletion = new TenantDeletionState(open.Status, open.RequestedAt) };
        }

        return Task.FromResult(snapshot);
    }

    public Task<TenantAccountImpact> CountAccountsAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        Asked.Add($"accounts:{tenantId}");
        return Task.FromResult(Accounts);
    }

    public TenantChangeBatchPage History { get; set; } = new([], 0);

    public Task<TenantChangeBatchPage> ListHistoryAsync(
        TenantId tenantId, TenantModuleKey? moduleKey, int page, int pageSize, CancellationToken cancellationToken)
    {
        Asked.Add($"history:{moduleKey?.Value}:{page}:{pageSize}");
        return Task.FromResult(History);
    }
}

internal static class OperatorSnapshots
{
    public static OperatorTenantSnapshot Of(
        TenantId tenantId, IEnumerable<TenantModuleState> modules, TenantStatus status = TenantStatus.Active,
        IReadOnlyDictionary<TenantModuleKey, ChangeReason>? lastReasons = null, TenantStatusChange? lastStatus = null,
        IReadOnlyList<TenantProviderState>? providers = null,
        IReadOnlyDictionary<string, ChangeReason>? lastProviderReasons = null) =>
        new(tenantId.Value, "origen-botanico", "Origen Botánico", DateTimeOffset.UnixEpoch, status, 1,
            modules.ToArray(), lastReasons ?? new Dictionary<TenantModuleKey, ChangeReason>(), lastStatus,
            providers ?? [], lastProviderReasons ?? new Dictionary<string, ChangeReason>(), false, null);

    public static IEnumerable<TenantModuleState> Signup() =>
        TenantModuleKeys.DefaultForNewTenants.Select(key =>
            new TenantModuleState(key, TenantModuleStatus.Active, DateTimeOffset.UnixEpoch, TenantModuleSources.Signup));
}

// Los Steps* anotan en una lista compartida el orden de candado, lecturas, save y commit: la consola
// tiene que tomar el candado antes de leer (spec 2026-10-08 §3).

internal sealed class StepsTenantRepository(List<string> steps, params Tenant[] tenants) : ITenantRepository
{
    public List<Tenant> Removed { get; } = [];

    public Task<Tenant?> GetAsync(TenantId id, CancellationToken cancellationToken)
    {
        steps.Add("read-tenant");
        return Task.FromResult(tenants.SingleOrDefault(tenant => tenant.Id == id));
    }

    public void Add(Tenant tenant) => throw new NotSupportedException();

    public void Remove(Tenant tenant) => Removed.Add(tenant);
}

internal sealed class StepsTenantProviderRepository(List<string> steps, params TenantProvider[] rows) : ITenantProviderRepository
{
    public List<TenantProvider> Rows { get; } = [.. rows];
    public List<TenantProvider> Added { get; } = [];

    public void Add(TenantProvider provider) => Added.Add(provider);

    public Task<IReadOnlyList<TenantProvider>> ListByTenantAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        steps.Add("read-providers");
        return Task.FromResult<IReadOnlyList<TenantProvider>>(Rows.Where(row => row.TenantId == tenantId).ToList());
    }
}

internal sealed class StepsTenantModuleRepository(List<string> steps, params TenantModule[] rows) : ITenantModuleRepository
{
    public List<TenantModule> Rows { get; } = [.. rows];
    public List<TenantModule> Added { get; } = [];

    public void Add(TenantModule tenantModule) => Added.Add(tenantModule);

    public Task<IReadOnlyList<TenantModule>> ListByTenantAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        steps.Add("read-modules");
        return Task.FromResult<IReadOnlyList<TenantModule>>(Rows.Where(row => row.TenantId == tenantId).ToList());
    }
}

internal sealed class RecordingTenantChangeRepository : ITenantChangeRepository
{
    public List<TenantChange> Added { get; } = [];
    public void Add(TenantChange change) => Added.Add(change);
}

/// <summary>Anota el candado, el SaveChanges y el commit en el orden en que pasan.</summary>
internal sealed class StepsUnitOfWork(List<string> steps) : ITenancyUnitOfWork
{
    public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
    {
        steps.Add("save");
        return Task.FromResult(1);
    }

    public Task<IUserLifecycleScope> BeginUserLifecycleScopeAsync(string email, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<ITenantChangeScope> BeginTenantChangeScopeAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        steps.Add($"lock:{tenantId}");
        return Task.FromResult<ITenantChangeScope>(new Scope(steps));
    }

    private sealed class Scope(List<string> steps) : ITenantChangeScope
    {
        public Task CommitAsync(CancellationToken cancellationToken)
        {
            steps.Add("commit");
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

/// <summary>Anota en <c>Steps</c> cada llamada del gancho de módulos prendidos, para comprobar que corre después del commit.</summary>
internal sealed class RecordingModulesActivated(List<string> steps) : ITenantModulesActivated
{
    public List<(TenantId TenantId, IReadOnlyList<TenantModuleKey> Keys)> Calls { get; } = [];

    public Task OnActivatedAsync(TenantId tenantId, IReadOnlyList<TenantModuleKey> keys, CancellationToken cancellationToken)
    {
        steps.Add("activated");
        Calls.Add((tenantId, keys));
        return Task.CompletedTask;
    }
}

/// <summary>El lector fijo que además anota cada <c>FindAsync</c> en la lista compartida: la copia lee el origen después
/// de tomar el candado del destino (spec 2026-12-07).</summary>
internal sealed class StepsOperatorTenantReader(List<string> steps, IOperatorTenantReader inner) : IOperatorTenantReader
{
    public Task<OperatorTenantListing> ListAsync(string? search, int page, int pageSize, CancellationToken cancellationToken) =>
        inner.ListAsync(search, page, pageSize, cancellationToken);

    public Task<OperatorTenantSnapshot?> FindAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        steps.Add($"read-snapshot:{tenantId}");
        return inner.FindAsync(tenantId, cancellationToken);
    }

    public Task<TenantChangeBatchPage> ListHistoryAsync(
        TenantId tenantId, TenantModuleKey? moduleKey, int page, int pageSize, CancellationToken cancellationToken) =>
        inner.ListHistoryAsync(tenantId, moduleKey, page, pageSize, cancellationToken);

    public Task<TenantAccountImpact> CountAccountsAsync(TenantId tenantId, CancellationToken cancellationToken) =>
        inner.CountAccountsAsync(tenantId, cancellationToken);
}

/// <summary>Las eliminaciones en memoria: <see cref="Added"/> son sólo las que el caso de uso agregó. Con <c>steps</c> anota, en
/// <see cref="StepsAtLookup"/>, cuántos pasos llevaba el handler en cada consulta de la eliminación abierta: permite comprobar si el
/// guard corrió antes o después de tomar el candado, sin tocar el orden que otras pruebas afirman.</summary>
internal sealed class InMemoryTenantDeletions(List<string>? steps = null) : ITenantDeletionRepository
{
    private readonly List<TenantDeletion> _seeded = [];

    public List<TenantDeletion> Added { get; } = [];

    public int Lookups { get; private set; }

    public List<int> StepsAtLookup { get; } = [];

    public TenantDeletion Seed(TenantId tenantId, bool failed = false)
    {
        var deletion = TenantDeletion.Request(
            tenantId, "mi-empresa", "Mi Empresa", null, Guid.CreateVersion7(), new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero));
        if (failed)
        {
            deletion.Fail("boom");
        }

        _seeded.Add(deletion);
        return deletion;
    }

    public TenantDeletion? Open(TenantId tenantId) =>
        _seeded.Concat(Added).SingleOrDefault(value => value.TenantId == tenantId && value.Status != TenantDeletionStatus.Completed);

    public void Add(TenantDeletion deletion) => Added.Add(deletion);

    public Task<TenantDeletion?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(_seeded.Concat(Added).SingleOrDefault(value => value.Id == id));

    public List<TenantId> ChangeLogsRemoved { get; } = [];

    public Task RemoveSettingsChangeLogAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        ChangeLogsRemoved.Add(tenantId);
        return Task.CompletedTask;
    }

    public Task<TenantDeletion?> FindOpenAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        Lookups++;
        StepsAtLookup.Add(steps?.Count ?? 0);
        return Task.FromResult(Open(tenantId));
    }
}

/// <summary>El borde hacia las tablas de los módulos sin purgador: SQL crudo en Bootstrapper.</summary>
internal sealed class FixedTenantPendingData : ITenantPendingData
{
    public IReadOnlyCollection<TenantDataTable> Tables => [];

    public List<string> TablesWithData { get; } = [];

    public TenantDataCounts Counts { get; set; } = TenantDataCounts.Zero;

    public Task<IReadOnlyList<string>> FindTablesWithDataAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>(TablesWithData);

    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(Counts);
}

/// <summary>El purgador de otro módulo, visto por el puerto: sólo cuenta.</summary>
internal sealed class CountingPurger(TenantDataCounts counts) : ITenantDataPurger
{
    public string Source => "doble";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables => [];

    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(counts);

    public Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();
}
