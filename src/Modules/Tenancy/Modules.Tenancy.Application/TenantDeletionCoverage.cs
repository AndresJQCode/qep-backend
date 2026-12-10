using BuildingBlocks.Application;

namespace Modules.Tenancy.Application;

/// <summary>
/// Spec 2026-12-08 §2.6: las columnas que apuntan a una empresa y que la eliminación conserva a propósito. Las demás las borra un
/// <see cref="ITenantDataPurger"/> o el cierre (<see cref="TenancyTenantData"/>), o están pendientes
/// (<see cref="ITenantPendingData"/>).
/// </summary>
public static class TenantDeletionCoverage
{
    public static IReadOnlyCollection<TenantDataTable> Kept { get; } =
    [
        // La auditoría sobrevive a la empresa (decisión del owner).
        new("audit", "entries"),
        // El registro de la propia eliminación.
        new("tenancy", "tenant_deletions"),
    ];
}
