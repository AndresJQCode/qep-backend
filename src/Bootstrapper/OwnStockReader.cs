using Microsoft.EntityFrameworkCore;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper;

/// <summary>
/// Las existencias propias por variante que leen del WMS Compras (<see cref="PurchasesStockReader"/>, tarjeta 611) y el detalle
/// del pedido (<see cref="OrderAvailableQuantityLookup"/>, tarjeta 939): una sola consulta, para que las dos no se desalineen.
/// Ninguno de esos módulos referencia al WMS, así que el composition root lee <c>wms.v_stock_summary (tenant_id, owner_id,
/// variant_id, on_hand, available)</c> y <c>wms.owners (id, tenant_id, kind)</c> por nombre de columna sobre la conexión del
/// contexto de quien llama: renombrarlas compila y la consulta falla en ejecución (42703, un 500). Lo amarran
/// <c>SupplierProductApiTests.CandidatesMarkTheSameCodeAndSuggestAFreeOne</c> y
/// <c>SupplierProductConfirmationTests.TwoWholesalersWithTheSameCodeEndInTwoVariantsAndSeparateStocks</c> (Compras) y
/// <c>OrderAvailableQuantityLookupTests</c> (pedidos). Suma entre bodegas antes de que nadie recorte, porque la reserva de un
/// pedido cae en la bodega principal aunque la mercancía esté en otra. Sólo el dueño propio (<c>kind = 'Self'</c>): la
/// consignación de un cliente no es del tenant. Devuelve <c>null</c> con el módulo <c>wms</c> del tenant apagado: una fila vieja
/// no cuenta como inventario.
/// </summary>
internal static class OwnStockReader
{
    public static async Task<IReadOnlyList<Row>?> ReadAsync(
        DbContext context,
        ITenantModules modules,
        Guid tenantId,
        IReadOnlyCollection<Guid> variantIds,
        CancellationToken cancellationToken)
    {
        if ((await modules.FindAsync(tenantId, cancellationToken))?.IsEnabled(TenantModuleKeys.Wms) != true)
        {
            return null;
        }

        if (variantIds.Count == 0)
        {
            return [];
        }

        var wanted = variantIds.Distinct().ToArray();
        return await context.Database.SqlQuery<Row>($"""
            SELECT s.variant_id AS "VariantId", sum(s.on_hand) AS "OnHand", sum(s.available) AS "Available"
            FROM wms.v_stock_summary s
            JOIN wms.owners o ON o.id = s.owner_id AND o.tenant_id = s.tenant_id
            WHERE s.tenant_id = {tenantId} AND o.kind = 'Self' AND s.variant_id = ANY({wanted})
            GROUP BY s.variant_id
            """).ToListAsync(cancellationToken);
    }

    /// <summary>Lo físico y lo disponible de una variante; lo reservado de más deja <paramref name="Available"/> en negativo.</summary>
    internal sealed record Row(Guid VariantId, decimal OnHand, decimal Available);
}
