using Modules.Storage.Application;
using Modules.Support.Application;
using Modules.Tenancy.Application;

namespace Bootstrapper;

/// <summary>
/// Tenancy + Storage → Support: el logo público del tenant para el formulario, calco del logo de <see cref="StoreTenantLookup"/>. Es la
/// URL pública de <see cref="ITenantLogoStorage"/> sobre la llave que Storage publicó; un logo sin publicar o de otro tenant sale sin URL
/// (la lógica vive en <see cref="TenantPublicLogo"/>, compartida con la página pública de proyectos).
/// </summary>
internal sealed class SupportTenantBranding(
    ITenantDirectory directory,
    IFileResourceRepository files,
    ITenantLogoStorage logoStorage) : ISupportTenantBranding
{
    public Task<string?> LogoUrlAsync(Guid tenantId, CancellationToken cancellationToken) =>
        TenantPublicLogo.UrlAsync(directory, files, logoStorage, tenantId, cancellationToken);
}
