using Modules.Storage.Application;
using Modules.Storage.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper;

/// <summary>
/// El logo público de una empresa: la URL pública de <see cref="ITenantLogoStorage"/> sobre la llave que Storage publicó. Un logo sin
/// publicar o de otra empresa sale sin URL. Lo comparten los adaptadores de las páginas públicas (Soporte y cotización de proyecto).
/// </summary>
internal static class TenantPublicLogo
{
    public static async Task<string?> UrlAsync(
        ITenantDirectory directory,
        IFileResourceRepository files,
        ITenantLogoStorage logoStorage,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        var fileId = await directory.GetLogoFileIdAsync(new TenantId(tenantId), cancellationToken);
        if (fileId is null)
        {
            return null;
        }

        var resource = await files.GetAsync(new FileResourceId(fileId.Value), cancellationToken);
        return resource is { PublicStorageKey: { } key } && resource.TenantId == tenantId
            ? logoStorage.GetUrl(key)
            : null;
    }
}
