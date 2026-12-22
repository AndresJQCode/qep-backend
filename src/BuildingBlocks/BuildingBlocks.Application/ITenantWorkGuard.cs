namespace BuildingBlocks.Application;

/// <summary>
/// Las dos preguntas que un worker periódico hace antes de trabajar con la empresa de un tenant (tarjeta 594): si tiene la eliminación
/// pedida y si el módulo del worker está prendido. Es un puerto de BuildingBlocks para que <c>TenantSweep</c> las aplique sin referenciar
/// a Tenancy; lo implementa <c>Modules.Tenancy.Infrastructure</c> sobre <c>ITenantDeletionState</c> e <c>ITenantModules</c>. Sin caché
/// entre scopes: cada scope nuevo vuelve a preguntar a la base.
/// </summary>
public interface ITenantWorkGuard
{
    /// <summary><c>true</c> si la empresa tiene una eliminación solicitada (<c>ITenantDeletionState</c>): con <c>true</c> no se escribe nada
    /// de la empresa.</summary>
    Task<bool> IsDeletionRequestedAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary><c>true</c> si el módulo está efectivo para el tenant. Un tenant sin fila (el del stub de desarrollo) no bloquea, igual que
    /// <c>TenantModuleGuard</c>.</summary>
    Task<bool> IsModuleEnabledAsync(Guid tenantId, string moduleKey, CancellationToken cancellationToken);
}
