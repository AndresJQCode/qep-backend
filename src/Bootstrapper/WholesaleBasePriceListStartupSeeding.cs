using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Authorization.Application;
using Modules.Catalog.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper;

/// <summary>
/// «Lista base» del arranque (spec 2026-12-22, tarjeta 596): repara a todo tenant con <c>wholesale</c> activo y sin marca, sea uno
/// de la semilla (<c>TenancySeeder</c> no dispara el gancho de activación), uno que prendió un pod viejo en pleno despliegue o uno
/// cuyo gancho falló. La marca por tenant (<c>catalog.base_price_list_seeds</c>) impide revivir una lista que el tenant borró a
/// propósito. Vive en el composition root porque la regla «Mayorista necesita una lista» cruza módulos.
/// </summary>
public static partial class WholesaleBasePriceListStartupSeeding
{
    /// <summary>
    /// Corre bajo el candado de arranque y después de la semilla. El fallo de un tenant se registra como <c>Error</c> con su id y no
    /// frena a los demás ni tumba el arranque, tampoco el fallo de preguntar si el tenant se está eliminando (ante la duda no escribe):
    /// sin marca, el próximo arranque lo reintenta, y lo que falta se puede crear a mano.
    /// La cancelación de quien llama, y un fallo al listar los tenants, sí suben.
    /// </summary>
    public static async Task SeedBasePriceListsAsync(this IServiceProvider services, CancellationToken cancellationToken)
    {
        await using var outer = services.CreateAsyncScope();
        var logger = outer.ServiceProvider
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger(typeof(WholesaleBasePriceListStartupSeeding).FullName!);
        var wholesale = await outer.ServiceProvider.GetRequiredService<IStartupSeedTenantSource>()
            .ListTenantIdsWithModuleAsync(TenantModuleKeys.Wholesale, cancellationToken);
        var seeded = await outer.ServiceProvider.GetRequiredService<IBasePriceListSeedStore>()
            .SeededTenantIdsAsync(cancellationToken);

        var created = 0;
        foreach (var tenantId in wholesale.Where(id => !seeded.Contains(id)))
        {
            try
            {
                // Un scope por tenant: lo que un fallo deja rastreado en el CatalogDbContext no pasa al siguiente.
                await using var scope = services.CreateAsyncScope();

                // La lista de tenants se leyó antes de este recorrido: una eliminación pedida entre la lectura y esta provisión no
                // la excluyó. Se pregunta por tenant, sin caché y antes de abrir la transacción (tarjeta 622). Queda abierta la
                // carrera de milisegundos entre esta pregunta y la escritura (R1 del spec 2026-12-09).
                if (await scope.ServiceProvider.GetRequiredService<ITenantDeletionState>()
                        .IsDeletionRequestedAsync(tenantId, cancellationToken))
                {
                    continue;
                }

                if (await scope.ServiceProvider.GetRequiredService<IBasePriceListProvisioning>()
                        .SeedBaseListOnceAsync(tenantId, cancellationToken) is not null)
                {
                    created++;
                }
            }
            catch (Exception exception)
                when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                LogTenantFailed(logger, tenantId, exception);
            }
        }

        LogSeeded(logger, created);
    }

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "The base price list of tenant {TenantId} was not seeded at startup. The next startup retries it.")]
    private static partial void LogTenantFailed(ILogger logger, Guid tenantId, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Base price lists created at startup: {ListCount}.")]
    private static partial void LogSeeded(ILogger logger, int listCount);
}
