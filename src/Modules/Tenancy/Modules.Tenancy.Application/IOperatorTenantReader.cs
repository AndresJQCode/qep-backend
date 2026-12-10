using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

/// <summary>
/// Spec 2026-10-08 §5: la lectura de la consola de operador, a través de todos los tenants. Los registros
/// son del lado de lectura y llevan tipos de dominio, sin texto: el texto del contrato lo pone
/// <see cref="OperatorTenantDetails"/> y cada handler.
/// </summary>
public interface IOperatorTenantReader
{
    /// <summary>Una página ordenada por nombre y luego id; <paramref name="search"/> en nombre o slug, con
    /// los comodines tratados como literales. El resumen cuenta todos los tenants, sin la búsqueda.</summary>
    Task<OperatorTenantListing> ListAsync(string? search, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>null si el tenant no existe.</summary>
    Task<OperatorTenantSnapshot?> FindAsync(TenantId tenantId, CancellationToken cancellationToken);

    /// <summary>Qué les pasa a las cuentas de la empresa si se elimina (spec 2026-12-08 §2.5).</summary>
    Task<TenantAccountImpact> CountAccountsAsync(TenantId tenantId, CancellationToken cancellationToken);

    /// <summary>Una página de lotes del historial, del más reciente al más antiguo. Con
    /// <paramref name="moduleKey"/>, los lotes que tocan ese módulo (con todos sus cambios) y ninguno de estado
    /// del tenant ni de proveedor.</summary>
    Task<TenantChangeBatchPage> ListHistoryAsync(
        TenantId tenantId, TenantModuleKey? moduleKey, int page, int pageSize, CancellationToken cancellationToken);
}

/// <param name="Batches">Lotes en el orden de la página; dentro de un lote, en el orden de
/// <c>TenantModuleKeys.All</c>. Nunca vacíos.</param>
/// <param name="Total">Lotes que cumplen el filtro, no filas.</param>
public sealed record TenantChangeBatchPage(IReadOnlyList<IReadOnlyList<TenantChange>> Batches, int Total);

/// <param name="Total">Los que cumplen la búsqueda, no sólo los de la página.</param>
/// <param name="AllTenants">Todos, sin la búsqueda.</param>
/// <param name="WithoutModules">Tenants sin ninguna fila activa (decisión P7 del plan).</param>
/// <param name="Inactive">Tenants cuyo estado no es <see cref="TenantStatus.Active"/>.</param>
public sealed record OperatorTenantListing(
    IReadOnlyList<OperatorTenantRow> Rows, int Total, int AllTenants, int WithoutModules, int Inactive);

/// <param name="ActiveModules">Filas con estado activo (contratados), no efectivos.</param>
/// <param name="Deletion">La eliminación abierta, o null.</param>
public sealed record OperatorTenantRow(
    Guid TenantId, string Slug, string DisplayName, TenantStatus Status, DateTimeOffset CreatedAt, int ActiveModules,
    TenantDeletionState? Deletion = null);

/// <param name="Modules">Sólo los que tienen fila.</param>
/// <param name="LastModuleReasons">El motivo del último cambio de cada módulo en el historial.</param>
/// <param name="LastStatusChange">El último cambio de estado del tenant en el historial, o null.</param>
/// <param name="Providers">Sólo los que tienen fila (plan 2026-10-21).</param>
/// <param name="LastProviderReasons">El motivo del último cambio de cada proveedor en el historial.</param>
/// <param name="AllowMemberWorkspaceCreation">El interruptor de creación de workspaces (spec 2026-12-02).</param>
/// <param name="LastWorkspaceCreationChange">Su último cambio en el historial, o null si la consola nunca lo tocó.</param>
/// <param name="Deletion">La eliminación abierta, o null. Con default, como <see cref="TenantModuleState"/>.</param>
public sealed record OperatorTenantSnapshot(
    Guid TenantId,
    string Slug,
    string DisplayName,
    DateTimeOffset CreatedAt,
    TenantStatus Status,
    long Version,
    IReadOnlyList<TenantModuleState> Modules,
    IReadOnlyDictionary<TenantModuleKey, ChangeReason> LastModuleReasons,
    TenantStatusChange? LastStatusChange,
    IReadOnlyList<TenantProviderState> Providers,
    IReadOnlyDictionary<string, ChangeReason> LastProviderReasons,
    bool AllowMemberWorkspaceCreation,
    TenantStatusChange? LastWorkspaceCreationChange,
    TenantDeletionState? Deletion = null);

public sealed record TenantDeletionState(TenantDeletionStatus Status, DateTimeOffset RequestedAt);

/// <param name="Deleted">Usuarios de la empresa sin ninguna membresía viva en otra.</param>
/// <param name="LosingAccess">Usuarios con membresía viva aquí y en otra.</param>
public sealed record TenantAccountImpact(int Deleted, int LosingAccess);

/// <param name="HiddenInMenu">Spec 2026-12-05. Con default para no romper a quien lo construye por posición.</param>
public sealed record TenantModuleState(
    TenantModuleKey Key, TenantModuleStatus Status, DateTimeOffset StatusChangedAt, string Source, bool HiddenInMenu = false);

public sealed record TenantProviderState(string Key, TenantModuleStatus Status, DateTimeOffset StatusChangedAt);

public sealed record TenantStatusChange(DateTimeOffset OccurredAt, ChangeReason Reason);
