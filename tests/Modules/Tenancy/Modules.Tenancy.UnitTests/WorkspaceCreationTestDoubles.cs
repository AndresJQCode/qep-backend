using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

// Dobles de la creación de workspaces (spec 2026-12-02). Las pruebas de las otras altas los pasan vacíos: no los usan.

internal sealed class FakeWorkspaceCreation(List<string> steps) : ITenantWorkspaceCreation
{
    public Dictionary<TenantId, WorkspaceCreationState> States { get; } = [];

    /// <summary>Cuándo nacieron los tenants del usuario, en cualquier orden.</summary>
    public List<DateTimeOffset> Creations { get; } = [];

    public Task<WorkspaceCreationState?> FindAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        steps.Add("read-switch");
        return Task.FromResult(States.GetValueOrDefault(tenantId));
    }

    public Task<IReadOnlyList<DateTimeOffset>> ListOwnedCreationsSinceAsync(
        Guid userId, DateTimeOffset since, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DateTimeOffset>>(
            Creations.Where(createdAt => createdAt > since).OrderDescending().ToList());

    /// <summary>Los tenants activos del usuario, como los ve la repetición de un alta sin slug.</summary>
    public List<(TenantId TenantId, string DisplayName, DateTimeOffset CreatedAt)> Recent { get; } = [];

    public Task<TenantId?> FindRecentOwnedByNameAsync(
        Guid userId, string displayName, DateTimeOffset since, CancellationToken cancellationToken) =>
        Task.FromResult(Recent
            .Where(tenant => tenant.DisplayName == displayName && tenant.CreatedAt >= since)
            .OrderByDescending(tenant => tenant.CreatedAt)
            .Select(tenant => (TenantId?)tenant.TenantId)
            .FirstOrDefault());

    public List<(TenantId TenantId, bool Allowed)> Written { get; } = [];

    public Task SetAllowedAsync(TenantId tenantId, bool allowed, CancellationToken cancellationToken)
    {
        steps.Add("write-switch");
        Written.Add((tenantId, allowed));
        return Task.CompletedTask;
    }
}

internal sealed class RecordingProvisioningLog : INewTenantProvisioningLog
{
    public List<(TenantId TenantId, string Step, Exception Exception)> Failures { get; } = [];

    public void Failed(TenantId tenantId, string stepName, Exception exception) => Failures.Add((tenantId, stepName, exception));
}

/// <summary>Los tenants en memoria hacen también de directorio de slugs: lo agregado se ve en la siguiente búsqueda.</summary>
internal sealed class InMemoryTenants(List<string> steps, params Tenant[] tenants) : ITenantRepository, ITenantSlugDirectory
{
    public List<Tenant> All { get; } = [.. tenants];

    public Task<Tenant?> GetAsync(TenantId id, CancellationToken cancellationToken) =>
        Task.FromResult(All.SingleOrDefault(tenant => tenant.Id == id));

    public void Add(Tenant tenant)
    {
        steps.Add("tenant");
        All.Add(tenant);
    }

    public void Remove(Tenant tenant) => throw new NotSupportedException();

    public Task<TenantId?> FindIdBySlugAsync(string normalizedSlug, CancellationToken cancellationToken) =>
        Task.FromResult(All.SingleOrDefault(tenant => tenant.Slug == normalizedSlug)?.Id);
}

/// <summary>Sugiere el slug del nombre y, si está tomado, el siguiente con sufijo. Lo que ya sugirió cuenta como tomado, como
/// cuando otro alta se quedó con él.</summary>
internal sealed class FakeSlugSuggestions(params string[] taken) : ITenantSlugSuggestions
{
    private readonly HashSet<string> _taken = [.. taken];

    public List<string> Asked { get; } = [];

    public Task<string> SuggestAsync(string displayName, CancellationToken cancellationToken)
    {
        Asked.Add(displayName);
        var slug = TenantSlugs.Normalize(displayName);
        var candidate = slug;
        for (var number = 2; !_taken.Add(candidate); number++)
        {
            candidate = TenantSlugs.WithSuffix(slug, number);
        }

        return Task.FromResult(candidate);
    }
}

/// <summary>Los primeros <paramref name="collisions"/> guardados pierden el slug, como cuando salta el índice único. Lo pendiente
/// sólo se va si alguien lo descarta (<paramref name="dropPending"/>): sin eso, un reintento lo dejaría repetido.</summary>
internal sealed class SlugCollidingUnitOfWork(List<string> steps, int collisions, Action dropPending) : ITenancyUnitOfWork
{
    private int _remaining = collisions;
    private bool _pendingFromAFailedSave;

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
    {
        steps.Add("save");
        if (_remaining > 0)
        {
            _remaining--;
            _pendingFromAFailedSave = true;
            throw new TenantDomainException("tenancy.slug.taken", "Tenant slug is already in use.");
        }

        return Task.FromResult(1);
    }

    public void DiscardPendingChanges()
    {
        steps.Add("discard");
        // Lo sembrado ya está en la base: sólo se descarta lo que dejó pendiente un guardado fallido.
        if (_pendingFromAFailedSave)
        {
            _pendingFromAFailedSave = false;
            dropPending();
        }
    }

    public Task<IUserLifecycleScope> BeginUserLifecycleScopeAsync(string email, CancellationToken cancellationToken) =>
        new LifecycleUnitOfWork(steps).BeginUserLifecycleScopeAsync(email, cancellationToken);

    public Task<ITenantChangeScope> BeginTenantChangeScopeAsync(TenantId tenantId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}

/// <summary>Anota el candado de la persona, el descarte, el guardado y el commit en el orden en que pasan.</summary>
internal sealed class LifecycleUnitOfWork(List<string> steps) : ITenancyUnitOfWork
{
    public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
    {
        steps.Add("save");
        return Task.FromResult(1);
    }

    public void DiscardPendingChanges() => steps.Add("discard");

    public Task<IUserLifecycleScope> BeginUserLifecycleScopeAsync(string email, CancellationToken cancellationToken)
    {
        steps.Add($"lock:{email}");
        return Task.FromResult<IUserLifecycleScope>(new Scope(steps));
    }

    public Task<ITenantChangeScope> BeginTenantChangeScopeAsync(TenantId tenantId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    private sealed class Scope(List<string> steps) : IUserLifecycleScope
    {
        public Task CommitAsync(CancellationToken cancellationToken)
        {
            steps.Add("commit");
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
