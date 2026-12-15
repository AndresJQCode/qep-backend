using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Customers.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 §2.3: todos los clientes de la empresa con lo que cuelga de ellos. No toma los candados de referencias
/// (<c>CustomerReferenceLock</c>): la empresa está suspendida y la eliminación es lo único que escribe en ella.
/// </summary>
internal sealed class CustomersTenantDataPurger(CustomersDbContext dbContext) : ITenantDataPurger
{
    public string Source => "customers";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("customers", "client_classifications"),
        new("customers", "cuc_counters"),
        new("customers", "customer_billing_profile_tax_rates"),
        new("customers", "customer_notes"),
        new("customers", "customer_tags"),
        new("customers", "customer_tax_rates"),
        new("customers", "customer_withholding_agent_cities"),
        new("customers", "customers"),
        new("customers", "data_consents"),
        new("customers", "tags"),
    ];

    public async Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var customers = await dbContext.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM customers.customers WHERE tenant_id = {tenantId}")
            .SingleAsync(cancellationToken);
        return TenantDataCounts.Zero with { Customers = customers };
    }

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = 0;

        // Cascada a direcciones, perfiles de facturación (y sus impuestos), notas, etiquetas y los hijos propios del cliente;
        // el company_id entre clientes de la misma empresa es SET NULL.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM customers.customers WHERE tenant_id = {tenantId}", cancellationToken);

        // Sin clientes que las referencien: la FK compuesta de la clasificación ya no tiene a quién rechazar.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM customers.tags WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM customers.client_classifications WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM customers.data_consents WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM customers.cuc_counters WHERE tenant_id = {tenantId}", cancellationToken);

        return rows;
    }
}
