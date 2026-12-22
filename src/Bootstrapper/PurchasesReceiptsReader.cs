using Microsoft.EntityFrameworkCore;
using Modules.Purchases.Application;
using Modules.Purchases.Infrastructure.Persistence;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper;

/// <summary>
/// Wms → Purchases (puerto <see cref="IPurchasesReceiptsReader"/>, tarjeta 615), sólo lectura: lo que el ledger del WMS dice que entró
/// de cada proveedor, por variante propia. Compras no referencia al WMS ni el WMS a Compras (<c>WmsLayerTests</c>), y el dato cruza los
/// dos esquemas en una suma, así que el composition root lo lee por nombre de columna sobre la conexión del
/// <see cref="PurchasesDbContext"/>, como <see cref="PurchasesStockReader"/>: renombrar una columna compila y la consulta falla en
/// ejecución (42703, un 500; lo amarra <c>PurchasesReceiptsReaderTests</c> del WMS). Ver <c>.claude/rules/sql-entre-modulos.md</c>.
/// <para>El ledger guarda la orden de dos formas y las dos cuentan: el inventario básico (<c>document_type = 'PurchaseOrder'</c>,
/// <c>document_id</c> = la orden) y la recepción del WMS (<c>'InboundDocument'</c>, <c>document_id</c> = <c>wms.receipts.id</c>, que llega a
/// la orden por <c>wms.inbound_documents.source_id</c>). <c>Receipt</c> suma y <c>ReturnToSupplier</c> resta; lo dañado o dado de baja no
/// resta: entró, y el WMS ya lo cuenta como llegado. Una sola consulta para todas las variantes. Devuelve <c>null</c> con el módulo
/// <c>wms</c> del tenant apagado: una fila vieja no cuenta como inventario.</para>
/// <para>El filtro por <c>(tenant_id, variant_id)</c> usa <c>IX_stock_movements_tenant_variant_occurred</c> y recorre las particiones
/// porque el acumulado es histórico.</para>
/// </summary>
internal sealed class PurchasesReceiptsReader(PurchasesDbContext purchases, ITenantModules modules) : IPurchasesReceiptsReader
{
    public async Task<IReadOnlyDictionary<(Guid SupplierId, Guid VariantId), decimal>?> SumReceivedAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        if ((await modules.FindAsync(tenantId, cancellationToken))?.IsEnabled(TenantModuleKeys.Wms) != true)
        {
            return null;
        }

        if (variantIds.Count == 0)
        {
            return new Dictionary<(Guid SupplierId, Guid VariantId), decimal>();
        }

        var wanted = variantIds.Distinct().ToArray();
        var rows = await purchases.Database.SqlQuery<ReceivedRow>($"""
            SELECT o.supplier_id AS "SupplierId", m.variant_id AS "VariantId",
                   sum(CASE m.reason WHEN 'Receipt' THEN m.quantity ELSE -m.quantity END) AS "Quantity"
            FROM wms.stock_movements m
            LEFT JOIN wms.receipts r
                   ON m.document_type = 'InboundDocument' AND r.id = m.document_id AND r.tenant_id = m.tenant_id
            LEFT JOIN wms.inbound_documents d
                   ON d.id = r.inbound_document_id AND d.tenant_id = m.tenant_id AND d.source_type = 'PurchaseOrder'
            JOIN purchases.purchase_orders o
                   ON o.tenant_id = m.tenant_id
                  AND o.id = CASE m.document_type WHEN 'PurchaseOrder' THEN m.document_id ELSE d.source_id END
            WHERE m.tenant_id = {tenantId} AND m.variant_id = ANY({wanted})
              AND m.reason IN ('Receipt', 'ReturnToSupplier')
              AND m.document_type IN ('PurchaseOrder', 'InboundDocument')
            GROUP BY o.supplier_id, m.variant_id
            """).ToListAsync(cancellationToken);
        return rows.ToDictionary(row => (row.SupplierId, row.VariantId), row => row.Quantity);
    }

    private sealed record ReceivedRow(Guid SupplierId, Guid VariantId, decimal Quantity);
}
