using BuildingBlocks.Application;

namespace Modules.Tenancy.Application;

/// <summary>
/// Spec 2026-12-08 §2.6: las columnas de Tenancy que apuntan a la empresa y que deja sin filas el cierre
/// (<see cref="TenantDeletionCompletion"/>), no un purgador. La fila de <c>tenancy.tenants</c> la borra el mismo cierre.
/// </summary>
public static class TenancyTenantData
{
    public static IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("tenancy", "memberships"),
        new("tenancy", "tenant_changes"),
        new("tenancy", "tenant_modules"),
        new("tenancy", "tenant_price_roundings"),
        new("tenancy", "tenant_providers"),
        new("tenancy", "tenant_settings_change_log"),
    ];
}
