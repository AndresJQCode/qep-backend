using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Invoicing.Infrastructure.Persistence;

/// <summary>Todo lo que Facturación electrónica guarda de la empresa (el tenant que se elimina): las asignaciones de cada empresa a su
/// proveedor, las tandas, las facturas y las llamadas fallidas. <c>invoicing.invoices</c> es el registro de documentos legales y esta es la única purga que
/// tiene: borrarlo aquí no anula la factura en el proveedor ni en la DIAN. Ninguna fila guarda objetos en R2.</summary>
internal sealed class InvoicingTenantDataPurger(InvoicingDbContext dbContext) : ITenantDataPurger
{
    public string Source => "invoicing";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("invoicing", "call_failures"),
        new("invoicing", "company_providers"),
        new("invoicing", "invoice_batch_items"),
        new("invoicing", "invoice_batches"),
        new("invoicing", "invoices"),
    ];

    /// <summary>Las facturas de la empresa, que es lo que la vista previa de la eliminación cuenta.</summary>
    public async Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var invoices = await dbContext.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM invoicing.invoices WHERE tenant_id = {tenantId}")
            .SingleAsync(cancellationToken);
        return TenantDataCounts.Zero with { Invoices = invoices };
    }

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = 0;

        // Cascada a los ítems de la tanda.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM invoicing.invoice_batches WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM invoicing.invoices WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM invoicing.call_failures WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM invoicing.company_providers WHERE tenant_id = {tenantId}", cancellationToken);
        return rows;
    }
}
