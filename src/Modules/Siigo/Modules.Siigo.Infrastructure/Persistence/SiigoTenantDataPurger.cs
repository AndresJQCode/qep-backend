using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Siigo.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 §2.3 y D2: la configuración de Siigo de la empresa y el registro de llamadas fallidas. Las facturas y sus tandas son de
/// Facturación electrónica y las purga <c>InvoicingTenantDataPurger</c>. La conexión (<c>integrations.connections</c>) la borra el
/// purgador de Integrations.
/// </summary>
internal sealed class SiigoTenantDataPurger(SiigoDbContext dbContext) : ITenantDataPurger
{
    public string Source => "siigo";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("siigo", "call_failures"),
        new("siigo", "payment_links"),
        new("siigo", "seller_links"),
        new("siigo", "settings"),
        new("siigo", "tax_links"),
        new("siigo", "variant_links"),
        new("siigo", "withholding_links"),
    ];

    /// <summary>Nada de lo que la vista previa cuenta es de Siigo: las facturas las cuenta Facturación electrónica.</summary>
    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = 0;

        // Cascada a los vínculos de vendedor, impuesto, variante, retención y forma de pago.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM siigo.settings WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM siigo.call_failures WHERE tenant_id = {tenantId}", cancellationToken);

        return rows;
    }
}
