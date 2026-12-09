using BuildingBlocks.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

/// <summary>
/// Spec 2026-12-08 §2.3.3: un intento de eliminación. Cada módulo borra y commitea lo suyo y el cierre de Tenancy va último, así
/// que un intento que cae a mitad deja la empresa en pie y el siguiente vuelve a correr todo. Nada se traga: lo que falla sube,
/// para que cuente como intento.
/// </summary>
public sealed class TenantDeletionProcessor(
    ITenantPendingData pendingData,
    IEnumerable<ITenantDataPurger> purgers,
    TenantDeletionCompletion completion)
{
    public async Task ProcessAsync(TenantDeletion deletion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deletion);
        var tenantId = deletion.TenantId.Value;

        // La solicitud ya lo preguntó; entre ella y este intento pudo aparecer algo.
        await TenantDeletionGuard.EnsureNoPendingDataAsync(pendingData, tenantId, cancellationToken);

        var purgedRows = new Dictionary<string, int>(StringComparer.Ordinal);
        // OrderBy es estable: dentro de una etapa corre el orden de registro. Las FK entre módulos se declaran en Stage.
        foreach (var purger in purgers.OrderBy(purger => purger.Stage))
        {
            purgedRows[purger.Source] = await purger.PurgeAsync(tenantId, cancellationToken);
        }

        await completion.CompleteAsync(deletion, purgedRows, cancellationToken);
    }
}
