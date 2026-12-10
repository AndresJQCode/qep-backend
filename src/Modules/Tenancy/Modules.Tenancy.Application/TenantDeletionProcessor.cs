using BuildingBlocks.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

/// <summary>
/// Spec 2026-12-08 §2.3.3: un intento de eliminación. Cada módulo borra y commitea lo suyo y el cierre de Tenancy va último, así
/// que un intento que cae a mitad deja la empresa en pie y el siguiente vuelve a correr todo. Nada se traga: lo que falla sube,
/// para que cuente como intento.
/// </summary>
/// <remarks>
/// Spec 2026-12-10 §2.4: antes de purgar, la baja ante los proveedores (<see cref="ITenantProviderOffboarding"/>), una sola vez por
/// eliminación. Su resultado se commitea antes del primer purgador: un reintento ve el registro y no vuelve a llamar, porque repetir
/// una baja exitosa da un fallo falso y para entonces los tokens pueden estar borrados.
/// </remarks>
public sealed class TenantDeletionProcessor(
    ITenantPendingData pendingData,
    IEnumerable<ITenantDataPurger> purgers,
    IEnumerable<ITenantProviderOffboarding> offboardings,
    ITenancyUnitOfWork unitOfWork,
    TenantDeletionCompletion completion)
{
    public async Task ProcessAsync(TenantDeletion deletion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deletion);
        var tenantId = deletion.TenantId.Value;

        // La solicitud ya lo preguntó; entre ella y este intento pudo aparecer algo.
        await TenantDeletionGuard.EnsureNoPendingDataAsync(pendingData, tenantId, cancellationToken);

        if (deletion.ProviderOffboarding is null)
        {
            var entries = new List<TenantDeletionProviderEntry>();
            foreach (var offboarding in offboardings)
            {
                foreach (var result in await offboarding.OffboardAsync(tenantId, cancellationToken))
                {
                    entries.Add(new TenantDeletionProviderEntry(
                        result.Provider, result.Account, result.Outcome.ToString(), result.Reason));
                }
            }

            deletion.RecordProviderOffboarding(entries);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        var purgedRows = new Dictionary<string, int>(StringComparer.Ordinal);
        // OrderBy es estable: dentro de una etapa corre el orden de registro. Las FK entre módulos se declaran en Stage.
        foreach (var purger in purgers.OrderBy(purger => purger.Stage))
        {
            purgedRows[purger.Source] = await purger.PurgeAsync(tenantId, cancellationToken);
        }

        await completion.CompleteAsync(deletion, purgedRows, cancellationToken);
    }
}
