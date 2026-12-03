using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

/// <summary>
/// Deja constancia de un <see cref="INewTenantProvisioning"/> que falló sin que el alta lo deje subir (spec 2026-12-02 § 6.4). Es un
/// puerto porque esta capa no referencia el logging: el adaptador, en Infrastructure, sí tiene un <c>ILogger</c>.
/// </summary>
public interface INewTenantProvisioningLog
{
    /// <param name="stepName">El nombre del tipo que falló.</param>
    void Failed(TenantId tenantId, string stepName, Exception exception);
}
