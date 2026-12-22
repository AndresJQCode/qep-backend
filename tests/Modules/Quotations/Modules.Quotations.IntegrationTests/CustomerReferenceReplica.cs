using Microsoft.EntityFrameworkCore;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Persistence;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Las pruebas de persistencia que migran sólo el esquema de Quotations no tienen <c>customers.customers</c>, y desde borrar
/// clientes (spec 2026-11-10, P1/P2) <see cref="QuotationsUnitOfWork"/> comprueba que el cliente de cada cotización o pedido
/// nuevo exista antes de guardarlo (<c>CustomerReferenceWrites</c>). Esta réplica arma la tabla con las columnas que esa
/// comprobación lee y da de alta a los clientes de lo que se va a insertar, y después guarda por el UoW real.
/// Lo mismo con <c>companies.companies</c> y la empresa de la cuenta de cobro (<c>CompanyReferenceLock</c>, 2026-12-11): sin esa fila el
/// guardado responde que la empresa no existe en el tenant.
/// </summary>
internal static class CustomerReferenceReplica
{
    public static async Task SaveAsync(QuotationsDbContext context)
    {
        var clients = context.ChangeTracker.Entries()
            .Where(entry => entry.State == EntityState.Added)
            .Select(entry => entry.Entity switch
            {
                Quotation quotation => (quotation.TenantId, quotation.ClientId),
                Order order => (order.TenantId, order.ClientId),
                _ => ((Guid, Guid)?)null
            })
            .OfType<(Guid TenantId, Guid ClientId)>()
            .Distinct()
            .ToArray();

        var companies = context.ChangeTracker.Entries()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified)
            .Select(entry => entry.Entity switch
            {
                Quotation { BillingAccount: { } account } quotation => (quotation.TenantId, account.CompanyId),
                Order { BillingAccount: { } account } order => (order.TenantId, account.CompanyId),
                _ => ((Guid, Guid)?)null
            })
            .OfType<(Guid TenantId, Guid CompanyId)>()
            .Distinct()
            .ToArray();

        await context.Database.ExecuteSqlRawAsync(
            "CREATE SCHEMA IF NOT EXISTS customers; "
            + "CREATE TABLE IF NOT EXISTS customers.customers (id uuid PRIMARY KEY, tenant_id uuid NOT NULL, is_active boolean NOT NULL DEFAULT true); "
            + "CREATE SCHEMA IF NOT EXISTS companies; "
            + "CREATE TABLE IF NOT EXISTS companies.companies (id uuid PRIMARY KEY, tenant_id uuid NOT NULL);",
            TestContext.Current.CancellationToken);
        foreach (var (tenantId, companyId) in companies)
        {
            await context.Database.ExecuteSqlAsync(
                $"INSERT INTO companies.companies (id, tenant_id) VALUES ({companyId}, {tenantId}) ON CONFLICT DO NOTHING",
                TestContext.Current.CancellationToken);
        }

        foreach (var (tenantId, clientId) in clients)
        {
            await context.Database.ExecuteSqlAsync(
                $"INSERT INTO customers.customers (id, tenant_id) VALUES ({clientId}, {tenantId}) ON CONFLICT DO NOTHING",
                TestContext.Current.CancellationToken);
        }

        await new QuotationsUnitOfWork(context).SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}
