using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Catalog.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper;

/// <summary>
/// Tenancy → Catalog, disparado por Mayorista (spec 2026-12-18, maestros por defecto): cuando se prende <c>wholesale</c> en un
/// tenant ya creado que no tiene ninguna lista de precios, recibe «Lista base». Sin ella, el alta de un distribuidor no tiene
/// lista que elegir. Vive en el composition root porque es una regla que cruza tres módulos.
/// </summary>
/// <remarks>
/// Un fallo se registra como <c>Error</c> y no sube: el módulo ya quedó prendido, y el siguiente arranque repara al tenant sin
/// marca (<c>WholesaleBasePriceListStartupSeeding</c>); un tenant con marca que borró su lista y volvió a prender el módulo no
/// se repara solo: su lista se crea a mano. La única excepción que sube es la cancelación que pidió quien llama.
/// <para/>
/// La provisión corre en un scope propio: si falla, lo que quedó rastreado en el <c>CatalogDbContext</c> no se queda en el scope
/// de la petición que prendió el módulo.
/// </remarks>
internal sealed partial class WholesaleBasePriceListActivation(
    IServiceScopeFactory scopeFactory,
    ILogger<WholesaleBasePriceListActivation> logger)
    : ITenantModulesActivated
{
    public async Task OnActivatedAsync(
        TenantId tenantId,
        IReadOnlyList<TenantModuleKey> keys,
        CancellationToken cancellationToken)
    {
        if (!keys.Contains(TenantModuleKeys.Wholesale))
        {
            return;
        }

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IBasePriceListProvisioning>()
                .EnsureBaseListAsync(tenantId.Value, cancellationToken);
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogProvisioningFailed(logger, tenantId.Value, exception);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "The base price list of tenant {TenantId} was not created. Wholesale stays on; the next startup retries it only if the tenant has no seed mark, otherwise create a price list by hand.")]
    private static partial void LogProvisioningFailed(ILogger logger, Guid tenantId, Exception exception);
}
