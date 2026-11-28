using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

/// <summary>
/// Lo que otros módulos hacen cuando a un tenant ya creado se le prende un módulo (spec 2026-11-28, plantillas de rol de
/// bodega, §4). Puede haber varias implementaciones, que corren en el orden en que se registran.
/// </summary>
/// <remarks>
/// Los dos caminos que prenden módulos (<see cref="ChangeTenantModulesHandler"/> y <see cref="TenantModuleGrantService"/>) lo
/// llaman <b>después del commit</b> y de la segunda subida de versión de acceso, sólo con las claves que pasaron a activas, y
/// nunca con una lista vacía. No es atómico con el cambio: el módulo ya quedó prendido. Quien lo implementa registra su fallo
/// y no lo deja subir, o el operador vería un error de un cambio que sí se guardó.
/// </remarks>
public interface ITenantModulesActivated
{
    Task OnActivatedAsync(TenantId tenantId, IReadOnlyList<TenantModuleKey> keys, CancellationToken cancellationToken);
}
