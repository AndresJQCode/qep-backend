using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

/// <param name="Status">El estado del tenant: sólo desde uno <see cref="TenantStatus.Active"/> se crea un workspace.</param>
/// <param name="Allowed">El interruptor, <see cref="Tenant.AllowMemberWorkspaceCreation"/>.</param>
public sealed record WorkspaceCreationState(TenantStatus Status, bool Allowed);

/// <summary>
/// Lo que la creación de workspaces lee y escribe de la tabla de tenants (spec 2026-12-02). Siempre de la base y sin caché: apagar
/// el interruptor corta en el siguiente request, en todas las réplicas.
/// </summary>
public interface ITenantWorkspaceCreation
{
    /// <returns>El estado y el interruptor, o <c>null</c> si el tenant no existe.</returns>
    Task<WorkspaceCreationState?> FindAsync(TenantId tenantId, CancellationToken cancellationToken);

    /// <summary>
    /// D-6: cuándo nacieron los tenants cuyo owner es una membresía de <paramref name="userId"/>, creados después de
    /// <paramref name="since"/>, del más reciente al más antiguo. Cuenta también los de <c>/register</c>. Se llama bajo el candado
    /// de la persona (<see cref="ITenancyUnitOfWork.BeginUserLifecycleScopeAsync"/>): sin él, dos pedidos a la vez pasan el tope.
    /// </summary>
    Task<IReadOnlyList<DateTimeOffset>> ListOwnedCreationsSinceAsync(
        Guid userId, DateTimeOffset since, CancellationToken cancellationToken);

    /// <summary>
    /// Spec 2026-12-08: el tenant <see cref="TenantStatus.Active"/> más reciente cuyo owner es una membresía de
    /// <paramref name="userId"/>, con ese <paramref name="displayName"/> exacto y creado desde <paramref name="since"/>. Es cómo
    /// se reconoce la repetición de un alta sin slug. Se llama bajo el candado de la persona.
    /// </summary>
    Task<TenantId?> FindRecentOwnedByNameAsync(
        Guid userId, string displayName, DateTimeOffset since, CancellationToken cancellationToken);

    /// <summary>
    /// Mueve el interruptor con un <c>UPDATE</c> de esa sola columna, dentro de la transacción abierta y sin esperar a
    /// <c>SaveChanges</c>. No pasa por el agregado a propósito: no sube <see cref="Tenant.Version"/> ni la compara, así que un
    /// guardado simultáneo de <c>/settings</c> no lo pisa y ninguno de los dos recibe un 412 por el otro.
    /// </summary>
    Task SetAllowedAsync(TenantId tenantId, bool allowed, CancellationToken cancellationToken);
}
