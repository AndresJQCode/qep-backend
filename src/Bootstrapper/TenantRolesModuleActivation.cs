using Microsoft.Extensions.Logging;
using Modules.Authorization.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper;

/// <summary>
/// Tenancy → Authorization (spec 2026-11-28, plantillas de rol de bodega): cuando se prende un módulo en un tenant ya creado,
/// el tenant recibe los roles de las plantillas de ese módulo.
/// </summary>
/// <remarks>
/// Un fallo se registra como <c>Error</c> y no sube: el módulo ya quedó prendido y el rol es una comodidad; el siguiente
/// arranque repara a todo tenant con el módulo activo y sin la marca de la plantilla (<c>SeedMissingAsync</c>). La única
/// excepción que sube es la cancelación que pidió quien llama.
/// </remarks>
internal sealed partial class TenantRolesModuleActivation(
    ITenantRoleSeeder seeder,
    ILogger<TenantRolesModuleActivation> logger)
    : ITenantModulesActivated
{
    public async Task OnActivatedAsync(
        TenantId tenantId,
        IReadOnlyList<TenantModuleKey> keys,
        CancellationToken cancellationToken)
    {
        try
        {
            await seeder.SeedModuleTemplatesAsync(tenantId.Value, keys, cancellationToken);
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogSeedFailed(logger, tenantId.Value, exception);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "The module role templates of tenant {TenantId} were not seeded. The tenant keeps its roles until the next "
            + "startup repairs it.")]
    private static partial void LogSeedFailed(ILogger logger, Guid tenantId, Exception exception);
}
