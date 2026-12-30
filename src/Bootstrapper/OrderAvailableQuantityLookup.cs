using Microsoft.EntityFrameworkCore;
using Modules.Quotations.Application;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper;

/// <summary>
/// Wms → Quotations (puerto <see cref="IOrderAvailableQuantityLookup"/>, tarjeta 939), sólo lectura: lo disponible de cada variante
/// para el detalle del pedido. Quotations no referencia al WMS, así que el composition root lee <c>wms.v_stock_summary (tenant_id,
/// variant_id, owner_id, available)</c> y <c>wms.owners (id, tenant_id, kind)</c> por nombre de columna sobre la conexión del
/// <see cref="QuotationsDbContext"/>, como <see cref="PurchasesStockReader"/>: renombrarlas compila y la consulta falla en
/// ejecución (42703, un 500; lo amarra <c>OrderAvailableQuantityLookupTests</c>). Una sola consulta para todas las variantes. Suma
/// entre bodegas antes de que nadie recorte, porque la reserva de un pedido cae en la bodega principal aunque la mercancía esté en
/// otra. Sólo el dueño propio (<c>kind = 'Self'</c>): la consignación de un cliente no es del tenant. Devuelve <c>null</c> con el
/// módulo <c>wms</c> del tenant apagado: una fila vieja no cuenta como inventario.
/// </summary>
internal sealed class OrderAvailableQuantityLookup(QuotationsDbContext quotations, ITenantModules modules)
    : IOrderAvailableQuantityLookup
{
    public async Task<IReadOnlyDictionary<Guid, decimal>?> FindAvailableAsync(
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
        var rows = await quotations.Database.SqlQuery<AvailableRow>($"""
            SELECT s.variant_id AS "VariantId", sum(s.available) AS "Available"
            FROM wms.v_stock_summary s
            JOIN wms.owners o ON o.id = s.owner_id AND o.tenant_id = s.tenant_id
            WHERE s.tenant_id = {tenantId} AND o.kind = 'Self' AND s.variant_id = ANY({wanted})
            GROUP BY s.variant_id
            """).ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.VariantId, row => row.Available);
    }

    private sealed record AvailableRow(Guid VariantId, decimal Available);
}
