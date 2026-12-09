using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Tenancy.Application;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Adapta las tablas de los módulos sin purgador al puerto <see cref="ITenantPendingData"/> de Tenancy, que no los referencia (spec
/// 2026-12-08 §2.6). Es SQL crudo sobre la conexión de <see cref="TenancyDbContext"/> y conoce por nombre cada tabla de
/// <see cref="Tables"/> y de <see cref="CountAsync"/>: renombrar una columna compila y deja la vista previa y la solicitud de
/// eliminación respondiendo 500 (<c>42703</c>). Lo amarra <c>TenantDeletionPendingDataTests</c>.
/// </summary>
internal sealed class TenantDeletionPendingData(TenancyDbContext tenancy) : ITenantPendingData
{
    private static readonly TenantDataTable[] Pending =
    [
        // Rebanada 2: ventas y catálogo.
        new("catalog", "products"),
        new("customers", "customers"),
        new("pos", "sales"),
        new("quotations", "orders"),
        new("quotations", "orders", "buyer_tenant_id"),
        new("quotations", "quotations"),
        new("siigo", "invoices"),

        // Rebanada 3: mensajería y automatización.
        new("messaging", "conversations"),

        // Rebanada 4: nómina, RRHH y bodega.
        new("payroll", "periods"),

        // Rebanada 5: vínculos con proveedores y otras empresas.
        new("integrations", "shopify_installs", "initiated_tenant_id"),
        new("purchases", "purchase_orders", "supplier_tenant_id"),
        new("suppliers", "suppliers", "linked_tenant_id"),
        new("wholesale", "distributors", "distributor_tenant_id"),
    ];

    public IReadOnlyCollection<TenantDataTable> Tables => Pending;

    public async Task<IReadOnlyList<string>> FindTablesWithDataAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var found = new List<string>();
        foreach (var table in Pending)
        {
            // Los identificadores salen de la lista de arriba, nunca de una entrada; el id va como parámetro.
            var sql = $"SELECT EXISTS (SELECT 1 FROM \"{table.Schema}\".\"{table.Table}\" WHERE \"{table.Column}\" = {{0}}) AS \"Value\"";
            if (await tenancy.Database.SqlQueryRaw<bool>(sql, tenantId).SingleAsync(cancellationToken))
            {
                found.Add($"{table.Schema}.{table.Table}.{table.Column}");
            }
        }

        return found;
    }

    public async Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var row = await tenancy.Database.SqlQuery<CountRow>($"""
            SELECT
                (SELECT count(*) FROM siigo.invoices WHERE tenant_id = {tenantId})::int AS "Invoices",
                (SELECT count(*) FROM quotations.orders WHERE tenant_id = {tenantId})::int AS "Orders",
                ((SELECT count(*) FROM quotations.order_payment_proofs p
                    JOIN quotations.orders o ON o.id = p.order_id WHERE o.tenant_id = {tenantId})
                 + (SELECT count(*) FROM pos.sale_payments p
                    JOIN pos.sales s ON s.id = p.sale_id WHERE s.tenant_id = {tenantId}))::int AS "Payments",
                (SELECT count(*) FROM payroll.periods WHERE tenant_id = {tenantId})::int AS "PayrollPeriods",
                (SELECT count(*) FROM customers.customers WHERE tenant_id = {tenantId})::int AS "Customers",
                (SELECT count(*) FROM catalog.products WHERE tenant_id = {tenantId})::int AS "Products",
                (SELECT count(*) FROM quotations.quotations WHERE tenant_id = {tenantId})::int AS "Quotations",
                (SELECT count(*) FROM messaging.conversations WHERE tenant_id = {tenantId})::int AS "Conversations"
            """).ToListAsync(cancellationToken);

        var counts = row[0];
        // Files lo cuenta el purgador de Storage.
        return new TenantDataCounts(
            counts.Invoices, counts.Orders, counts.Payments, counts.PayrollPeriods, counts.Customers, counts.Products,
            counts.Quotations, counts.Conversations, Files: 0);
    }

    private sealed class CountRow
    {
        public int Invoices { get; init; }

        public int Orders { get; init; }

        public int Payments { get; init; }

        public int PayrollPeriods { get; init; }

        public int Customers { get; init; }

        public int Products { get; init; }

        public int Quotations { get; init; }

        public int Conversations { get; init; }
    }
}
