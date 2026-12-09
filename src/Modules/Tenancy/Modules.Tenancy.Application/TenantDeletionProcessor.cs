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
        var tablesWithData = await pendingData.FindTablesWithDataAsync(tenantId, cancellationToken);
        if (tablesWithData.Count > 0)
        {
            throw new TenantDomainException(
                "tenancy.tenant.deletion_unsupported_data",
                $"The tenant has data that cannot be deleted yet: {string.Join(", ", tablesWithData)}.");
        }

        var purgedRows = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var purger in purgers)
        {
            purgedRows[purger.Source] = await purger.PurgeAsync(tenantId, cancellationToken);
        }

        await completion.CompleteAsync(deletion, purgedRows, cancellationToken);
    }
}
