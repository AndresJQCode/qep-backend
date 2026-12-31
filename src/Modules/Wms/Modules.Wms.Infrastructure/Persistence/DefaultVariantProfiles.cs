using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;

namespace Modules.Wms.Infrastructure.Persistence;

internal sealed class DefaultVariantProfiles(IVariantProfileRepository profiles, IServiceScopeFactory scopeFactory)
    : IDefaultVariantProfiles
{
    public async Task EnsureAsync(Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        var found = (await profiles.ListAsync(tenantId, variantIds, cancellationToken))
            .Select(profile => profile.VariantId)
            .ToHashSet();
        foreach (var variantId in variantIds.Distinct().Where(id => !found.Contains(id)))
        {
            await CreateAsync(tenantId, variantId, cancellationToken);
        }
    }

    // En un scope y una transacción propios, como IWmsProvisioner: el perfil por defecto no depende del movimiento, y guardarlo aparte
    // es lo que permite recargar. Dentro de la transacción del lote, perder la carrera (412) sólo se vería al confirmar, con los saldos
    // ya escritos y nada que reintentar. Aquí la perdedora relee y encuentra el perfil de la otra petición, que ya commiteó.
    // Invariante: quien llama no puede tener sin confirmar una escritura de perfil o identificador antes de pedirlo (tampoco antes de
    // InventoryLedger.PostAsync). Este scope esperaría esa fila mientras quien llama espera a este scope, y PostgreSQL no ve ese ciclo:
    // termina en el timeout del comando.
    private async Task CreateAsync(Guid tenantId, Guid variantId, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        try
        {
            await scope.ServiceProvider.GetRequiredService<IVariantProfileRepository>()
                .GetOrCreateDefaultAsync(tenantId, variantId, cancellationToken);
            await scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(cancellationToken);
        }
        catch (RequestConcurrencyException)
        {
            // Otra petición lo creó primero: quien llama lo relee.
        }
    }
}
