using Microsoft.EntityFrameworkCore;
using Modules.Purchases.Application;
using Modules.Purchases.Infrastructure.Persistence;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper;

/// <summary>
/// Wms → Purchases (puerto <see cref="IPurchasesStockReader"/>, tarjeta 611), sólo lectura: el existente propio de cada variante
/// para los candidatos de «Vincular». Compras no referencia al WMS, así que el composition root lee <c>wms.v_stock_summary
/// (tenant_id, owner_id, variant_id, on_hand)</c> y <c>wms.owners (id, tenant_id, kind)</c> por nombre de columna sobre la
/// conexión del <see cref="PurchasesDbContext"/>, como <see cref="PurchasesReceivingModeReader"/>: renombrarlas compila y la consulta falla
/// en ejecución (42703, un 500; lo amarra <c>SupplierProductApiTests.CandidatesMarkTheSameCodeAndSuggestAFreeOne</c>). Una sola consulta
/// para todas las variantes. Suma entre bodegas el dueño propio (<c>kind = 'Self'</c>): el stock en consignación de un cliente no
/// es del distribuidor. Devuelve <c>null</c> con el módulo <c>wms</c> del tenant apagado: una fila vieja no cuenta como inventario.
/// </summary>
internal sealed class PurchasesStockReader(PurchasesDbContext purchases, ITenantModules modules) : IPurchasesStockReader
{
    public async Task<IReadOnlyDictionary<Guid, decimal>?> FindOnHandAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        if ((await modules.FindAsync(tenantId, cancellationToken))?.IsEnabled(TenantModuleKeys.Wms) != true)
        {
            return null;
        }

        if (variantIds.Count == 0)
        {
            return new Dictionary<Guid, decimal>();
        }

        var wanted = variantIds.Distinct().ToArray();
        var rows = await purchases.Database.SqlQuery<OnHandRow>($"""
            SELECT s.variant_id AS "VariantId", sum(s.on_hand) AS "OnHand"
            FROM wms.v_stock_summary s
            JOIN wms.owners o ON o.id = s.owner_id AND o.tenant_id = s.tenant_id
            WHERE s.tenant_id = {tenantId} AND o.kind = 'Self' AND s.variant_id = ANY({wanted})
            GROUP BY s.variant_id
            """).ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.VariantId, row => row.OnHand);
    }

    private sealed record OnHandRow(Guid VariantId, decimal OnHand);
}
