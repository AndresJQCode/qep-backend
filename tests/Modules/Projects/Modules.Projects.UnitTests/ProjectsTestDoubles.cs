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

/// <summary>Sin fila de tenant (<c>null</c>): el guardia de módulos no bloquea, como con el stub de desarrollo.</summary>
internal sealed class FakeTenantModules : ITenantModules
{
    public Task<TenantModuleSet?> FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<TenantModuleSet?>(null);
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

internal sealed class FakeProjectsUnitOfWork : IProjectsUnitOfWork
{
    public int Saves { get; private set; }

    public Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        Saves++;
        return Task.CompletedTask;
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
