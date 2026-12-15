using Microsoft.EntityFrameworkCore;
using Modules.Invoicing.Domain;
using Modules.Invoicing.Infrastructure.Persistence;

namespace Modules.Invoicing.UnitTests;

/// <summary>
/// El modelo de EF de Invoicing contra el snapshot, sin abrir una base (mismo criterio que <c>SiigoDbContextMappingTests</c>), y las
/// columnas con que la migración <c>MoveInvoicesFromSiigo</c> deja las facturas y las tandas movidas de esquema.
/// </summary>
public sealed class InvoicingDbContextMappingTests
{
    private static readonly string[] InvoiceColumns =
    [
        "id", "tenant_id", "provider_key", "connection_id", "stale_after", "send_lease", "missing_resolution_delay", "order_id", "kind",
        "status", "idempotency_key", "request_json", "provider_invoice_id", "number", "cufe", "provider_total",
        "expected_payments_total", "error_code", "error_detail", "attempts", "order_version", "order_changed", "sending_since",
        "unanswered_at", "last_unanswered_at", "created_by", "created_at", "updated_at",
    ];

    private static InvoicingDbContext NewContext() => new InvoicingDbContextFactory().CreateDbContext([]);

    [Fact]
    public void TheModelHasNoChangesPendingAMigration()
    {
        using var context = NewContext();

        Assert.False(context.Database.HasPendingModelChanges());
    }

    [Fact]
    public void TheInvoicesMapToTheirTableWithTheColumnsTheMigrationLeft()
    {
        using var context = NewContext();

        var invoice = context.Model.FindEntityType(typeof(Invoice))!;

        Assert.Equal(("invoices", "invoicing"), (invoice.GetTableName(), invoice.GetSchema()));
        Assert.Equal("PK_invoices", invoice.FindPrimaryKey()!.GetName());
        Assert.Equal(
            InvoiceColumns.Order(StringComparer.Ordinal),
            invoice.GetProperties().Select(property => property.GetColumnName()).Order(StringComparer.Ordinal));
        Assert.Equal(
            ("provider_key", false, 40),
            (invoice.FindProperty(nameof(Invoice.ProviderKey))!.GetColumnName(),
                invoice.FindProperty(nameof(Invoice.ProviderKey))!.IsNullable,
                invoice.FindProperty(nameof(Invoice.ProviderKey))!.GetMaxLength()));
        Assert.Equal("text", invoice.FindProperty(nameof(Invoice.RequestJson))!.GetColumnType());
        Assert.Equal("interval", invoice.FindProperty(nameof(Invoice.StaleAfter))!.GetColumnType());
        Assert.Equal("interval", invoice.FindProperty(nameof(Invoice.SendLease))!.GetColumnType());
        Assert.Equal("interval", invoice.FindProperty(nameof(Invoice.MissingResolutionDelay))!.GetColumnType());
    }

    // Una anulada no es vigente, así que no ocupa el lugar de la factura nueva del pedido.
    [Fact]
    public void TheCurrentInvoiceIndexLeavesOutRejectedFailedAndAnnulledRows()
    {
        using var context = NewContext();

        var invoice = context.Model.FindEntityType(typeof(Invoice))!;

        var index = Assert.Single(invoice.GetIndexes(), value => value.GetDatabaseName() == InvoicingDbContext.InvoicesTenantOrderKindIndex);
        Assert.True(index.IsUnique);
        Assert.Equal(["TenantId", "OrderId", "Kind"], index.Properties.Select(property => property.Name));
        Assert.Equal("status NOT IN ('Rejected', 'Failed', 'Annulled')", index.GetFilter());
        Assert.Contains(invoice.GetIndexes(), value => value.GetDatabaseName() == "IX_invoices_tenant_order");
        var open = Assert.Single(invoice.GetIndexes(), value => value.GetDatabaseName() == "IX_invoices_tenant_connection_status");
        Assert.Equal("status IN ('Pending', 'Unknown')", open.GetFilter());
    }

    [Fact]
    public void TheBatchItemsKeepTheirColumnsAndTheOpenOrderIndex()
    {
        using var context = NewContext();

        var batch = context.Model.FindEntityType(typeof(InvoiceBatch))!;
        var item = context.Model.FindEntityType(typeof(InvoiceBatchItem))!;

        Assert.Equal(("invoice_batches", "invoicing"), (batch.GetTableName(), batch.GetSchema()));
        Assert.Equal(("invoice_batch_items", "invoicing"), (item.GetTableName(), item.GetSchema()));
        var invoiceId = item.FindProperty(nameof(InvoiceBatchItem.InvoiceId))!;
        Assert.Equal(("invoice_id", true), (invoiceId.GetColumnName(), invoiceId.IsNullable));
        Assert.DoesNotContain(item.GetForeignKeys(), key => key.Properties.Contains(invoiceId));
        var markFailed = item.FindProperty(nameof(InvoiceBatchItem.OrderMarkFailed))!;
        Assert.Equal(("order_mark_failed", false, false), (markFailed.GetColumnName(), markFailed.IsNullable, markFailed.GetDefaultValue()));
        Assert.Equal("text", item.FindProperty(nameof(InvoiceBatchItem.PaymentsJson))!.GetColumnType());

        var open = Assert.Single(
            item.GetIndexes(), value => value.GetDatabaseName() == InvoicingDbContext.InvoiceBatchItemsTenantOrderOpenIndex);
        Assert.True(open.IsUnique);
        Assert.Equal("status IN ('Pending', 'Sending')", open.GetFilter());
        Assert.Contains(item.GetIndexes(), value => value.GetDatabaseName() == "IX_invoice_batch_items_claim");
        Assert.Contains(item.GetIndexes(), value => value.GetDatabaseName() == "IX_invoice_batch_items_batch_order");
        Assert.Contains(batch.GetIndexes(), value => value.GetDatabaseName() == "IX_invoice_batches_tenant_created");
    }
}
