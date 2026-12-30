using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Quotations.Application;

namespace Modules.Quotations.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 §2.3 y §2.7: todo lo que Quotations guarda de la empresa, con sus archivos de R2 que ninguna fila de Storage
/// nombra: la copia pública de los comprobantes de pago (<c>payment-proofs/</c>, por la clave guardada en el comprobante, que
/// cubre también la copia de un comprobante <c>User</c> v1) y los PDF de cotización guardados (bucket privado). R2 va primero y
/// por lotes: un fallo sube antes de borrar las filas, así que el reintento vuelve a borrar lo mismo (borrar una clave que ya no
/// existe no falla). El lease de la eliminación no se renueva: lo borrado en R2 tiene que caber en él. Los pedidos de OTRA empresa que
/// ésta compró como distribuidor (<c>orders.buyer_tenant_id</c>) no se borran: se les suelta el vínculo con
/// <see cref="WholesaleBuyerRelease"/>.
/// </summary>
internal sealed class QuotationsTenantDataPurger(
    QuotationsDbContext dbContext,
    IPaymentProofPublisher paymentProofPublisher,
    IQuotationPdfStorage pdfStorage,
    WholesaleBuyerRelease wholesaleBuyerRelease) : ITenantDataPurger
{
    private const int KeyBatchSize = 200;

    public string Source => "quotations";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("quotations", "carrier_names"),
        new("quotations", "carriers"),
        new("quotations", "document_numbering_formats"),
        new("quotations", "document_send_leases"),
        new("quotations", "draft_catalog_refreshes"),
        new("quotations", "export_jobs"),
        new("quotations", "order_number_counters"),
        new("quotations", "orders"),
        new("quotations", "orders", "buyer_tenant_id"),
        new("quotations", "orders_export_layouts"),
        new("quotations", "pdf_payment_account"),
        new("quotations", "pdf_sections"),
        // Spec 2026-12-15 §2: el hilo de comentarios de una cotización con plan. Lleva tenant_id, así que se declara; el borrado de
        // quotations.quotations lo arrastra en cascada (y sus archivos con él), sin DELETE propio.
        new("quotations", "project_quotation_comments"),
        // Spec 2026-12-15 de envío: los enlaces de aprobación llevan tenant_id; el borrado de quotations.quotations los arrastra en
        // cascada, sin DELETE propio.
        new("quotations", "project_approval_links"),
        new("quotations", "quotation_number_counters"),
        new("quotations", "quotation_pdfs"),
        new("quotations", "quotations"),
        new("quotations", "tenant_minimum_totals"),
        new("quotations", "tenant_quotation_settings"),
        new("quotations", "tenant_whatsapp_channels"),
    ];

    /// <summary>Los pedidos y las cotizaciones de la empresa (no los pedidos de otra empresa que ella compró: esos son de la otra) y
    /// los comprobantes de pago de sus pedidos. Los pagos de caja los cuenta Pos.</summary>
    public async Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var row = await dbContext.Database.SqlQuery<CountRow>($"""
            SELECT
                (SELECT count(*) FROM quotations.orders WHERE tenant_id = {tenantId} AND deleted_at IS NULL)::int AS "Orders",
                (SELECT count(*) FROM quotations.order_payment_proofs p
                    JOIN quotations.orders o ON o.id = p.order_id WHERE o.tenant_id = {tenantId})::int AS "Payments",
                (SELECT count(*) FROM quotations.quotations WHERE tenant_id = {tenantId} AND deleted_at IS NULL)::int AS "Quotations"
            """).SingleAsync(cancellationToken);
        return TenantDataCounts.Zero with { Orders = row.Orders, Payments = row.Payments, Quotations = row.Quotations };
    }

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        // Antes de todo (spec 2026-12-09 §2.5): si la eliminada es un distribuidor, los pedidos que su orden de compra creó en el
        // mayorista se conservan sin el vínculo. Es una escritura por el agregado y su commit propio; en un reintento no hay nada que
        // soltar y devuelve 0.
        var rows = await wholesaleBuyerRelease.ReleaseAsync(tenantId, cancellationToken);

        await DeletePublicPaymentProofsAsync(tenantId, cancellationToken);
        await DeleteSavedPdfsAsync(tenantId, cancellationToken);

        // Cascada a los ítems, las partes, las líneas pedidas, el historial y los comprobantes del pedido.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM quotations.orders WHERE tenant_id = {tenantId}", cancellationToken);

        // RESTRICT desde orders: por eso va después. Cascada a ítems, partes, historial, quotation_pdfs y el hilo de comentarios con
        // sus archivos (project_quotation_comments y project_quotation_comment_files).
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM quotations.quotations WHERE tenant_id = {tenantId}", cancellationToken);

        // Sin FK a quotations: el borrado de arriba no la arrastra.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM quotations.draft_catalog_refreshes WHERE tenant_id = {tenantId}", cancellationToken);

        // Cascada a carrier_names.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM quotations.carriers WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM quotations.document_numbering_formats WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM quotations.document_send_leases WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM quotations.export_jobs WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM quotations.order_number_counters WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM quotations.orders_export_layouts WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM quotations.pdf_payment_account WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM quotations.pdf_sections WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM quotations.quotation_number_counters WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM quotations.tenant_whatsapp_channels WHERE tenant_id = {tenantId}", cancellationToken);

        // Los dos de la alta de la empresa: el mínimo cuelga de los ajustes.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM quotations.tenant_minimum_totals WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM quotations.tenant_quotation_settings WHERE tenant_id = {tenantId}", cancellationToken);

        return rows;
    }

    /// <summary>Borra del bucket público la copia de cada comprobante de pago de los pedidos de la empresa.</summary>
    private async Task DeletePublicPaymentProofsAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var last = string.Empty;
        while (true)
        {
            // Las filas siguen en pie hasta que todo R2 salió bien, así que se avanza por clave y no por posición.
            var keys = await dbContext.Database.SqlQuery<string>($"""
                SELECT p.public_storage_key AS "Value"
                FROM quotations.order_payment_proofs p
                JOIN quotations.orders o ON o.id = p.order_id
                WHERE o.tenant_id = {tenantId} AND p.public_storage_key IS NOT NULL AND p.public_storage_key > {last}
                ORDER BY p.public_storage_key
                LIMIT {KeyBatchSize}
                """).ToListAsync(cancellationToken);
            if (keys.Count == 0)
            {
                return;
            }

            foreach (var key in keys)
            {
                await paymentProofPublisher.DeleteAsync(key, cancellationToken);
            }

            last = keys[^1];
        }
    }

    /// <summary>Borra del bucket privado cada PDF de cotización guardado de la empresa.</summary>
    private async Task DeleteSavedPdfsAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var last = string.Empty;
        while (true)
        {
            var keys = await dbContext.Database.SqlQuery<string>($"""
                SELECT storage_key AS "Value"
                FROM quotations.quotation_pdfs
                WHERE tenant_id = {tenantId} AND storage_key > {last}
                ORDER BY storage_key
                LIMIT {KeyBatchSize}
                """).ToListAsync(cancellationToken);
            if (keys.Count == 0)
            {
                return;
            }

            foreach (var key in keys)
            {
                await pdfStorage.DeleteAsync(key, cancellationToken);
            }

            last = keys[^1];
        }
    }

    private sealed class CountRow
    {
        public int Orders { get; init; }

        public int Payments { get; init; }

        public int Quotations { get; init; }
    }
}
