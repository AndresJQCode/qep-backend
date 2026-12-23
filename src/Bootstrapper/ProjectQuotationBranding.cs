using Modules.Quotations.Application;
using Modules.Storage.Application;
using Modules.Tenancy.Application;

namespace Bootstrapper;

/// <summary>
/// Tenancy + Storage → Quotations: el logo público de la empresa para la página del cliente de una cotización de proyecto (spec
/// 2026-12-15 de envío, D-7). Misma lectura que el formulario público de Soporte: <see cref="TenantPublicLogo"/>.
/// </summary>
internal sealed class ProjectQuotationBranding(
    ITenantDirectory directory,
    IFileResourceRepository files,
    ITenantLogoStorage logoStorage) : IProjectQuotationBranding
{
    public Task<string?> LogoUrlAsync(Guid tenantId, CancellationToken cancellationToken) =>
        TenantPublicLogo.UrlAsync(directory, files, logoStorage, tenantId, cancellationToken);
}
