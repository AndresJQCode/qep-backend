using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>Todo método recibe <c>tenantId</c>: un rol de otro tenant no se alcanza ni por error.</summary>
public interface IProjectRoleRepository
{
    /// <summary>Todos los roles del tenant, archivados incluidos, en el orden guardado (<see cref="ProjectRole.Position"/>).</summary>
    Task<IReadOnlyList<ProjectRole>> ListAsync(Guid tenantId, CancellationToken cancellationToken);

    void Add(ProjectRole role);
}

public interface IProjectsUnitOfWork
{
    Task SaveChangesAsync(CancellationToken cancellationToken);
}

// Auditoría operativa como puerto propio del módulo (mismo contrato que ILoansAuditPublisher): el adaptador acumula la entrada en el
// contexto del módulo para que commitee o revierta con el cambio de negocio.
public interface IProjectsAuditPublisher
{
    void Publish(
        Guid tenantId,
        Guid actorId,
        string action,
        string resourceType,
        string resourceId,
        string outcome,
        IReadOnlyCollection<string> changedFields,
        DateTimeOffset occurredAt);
}
