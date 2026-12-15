using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Siigo.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 §2.3 y D2: la configuración de Siigo de la empresa, sus tandas de facturación, las facturas y el registro de
/// llamadas fallidas. <c>siigo.invoices</c> es el registro de un documento legal y la única purga que tiene es la eliminación de la
/// empresa: borrarlo aquí no anula la factura en Siigo ni en la DIAN. La conexión (<c>integrations.connections</c>) la borra el
/// purgador de Integrations.
/// </summary>
internal sealed class SiigoTenantDataPurger(SiigoDbContext dbContext) : ITenantDataPurger
{
    public string Source => "siigo";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("siigo", "call_failures"),
        new("siigo", "invoice_batch_items"),
        new("siigo", "invoice_batches"),
        new("siigo", "invoices"),
        new("siigo", "payment_links"),
        new("siigo", "seller_links"),
        new("siigo", "settings"),
        new("siigo", "tax_links"),
        new("siigo", "variant_links"),
        new("siigo", "withholding_links"),
    ];

    public async Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var invoices = await dbContext.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM siigo.invoices WHERE tenant_id = {tenantId}")
            .SingleAsync(cancellationToken);
        return TenantDataCounts.Zero with { Invoices = invoices };
    }

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = 0;

        // Cascada a los ítems de la tanda.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM siigo.invoice_batches WHERE tenant_id = {tenantId}", cancellationToken);

        // Cascada a los vínculos de vendedor, impuesto, variante, retención y forma de pago.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM siigo.settings WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM siigo.invoices WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM siigo.call_failures WHERE tenant_id = {tenantId}", cancellationToken);

        return rows;
    }
}
