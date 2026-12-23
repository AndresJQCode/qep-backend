using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Integrations.Application;
using Modules.Integrations.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Spec 2026-12-15 (cambiar de proveedor): si una conexión tiene facturas, leído de <c>invoicing.invoices</c> sobre la conexión del
/// <see cref="IntegrationsDbContext"/> de la petición. Vive acá porque Integrations no ve Facturación electrónica
/// (<c>IntegrationsLayerTests</c>).
///
/// **Cuentan las vigentes**, todo menos <c>Rejected</c>, <c>Failed</c> y <c>Annulled</c>: saliendo, por confirmar o ya emitidas. Es la misma
/// lista de <c>Invoice.IsLive</c>, de <see cref="InvoicingOpenInvoiceCheck"/> y de los índices <c>IX_invoices_tenant_order_kind</c> e
/// <c>IX_invoices_tenant_project_charge</c>: un estado nuevo se decide en los cinco. Cuentan también las de Cobros de proyecto, que no
/// tienen pedido. <c>Annulled</c> ya se verificó en el proveedor y nada de QEP vuelve a consultarla.
///
/// **No depende del módulo prendido** (a diferencia de <see cref="InvoicingOpenInvoiceCheck"/>): una factura es un documento legal y, con
/// el módulo apagado y prendido después, tiene que seguir consultándose.
///
/// Antes de leer, <see cref="HasInvoicesHoldingAssignmentAsync"/> toma exclusivo <see cref="InvoicingAssignmentLock"/> de la empresa que
/// factura con la conexión, el que la emisión toma compartido hasta guardar su factura. Sin empresa toma exclusivo
/// <see cref="IntegrationConnectionReferenceLock"/> (el compartido lo toma quien asigna la conexión) y vuelve a leer la empresa: si una
/// asignación confirmó mientras esperaba es 412 <c>concurrency.conflict</c>, sin tomar entonces el candado de la asignación. **Orden
/// sin ciclo:** quien asigna toma asignación → referencia de la empresa → referencia de la conexión; el borrado toma las ranuras de
/// bots y después **uno** de los dos, el de la asignación (con empresa) o el de la referencia (sin empresa).
///
/// **Acoplamiento por nombre** con <c>invoicing.company_providers</c> (<c>tenant_id</c>, <c>connection_id</c>, <c>company_id</c>) e
/// <c>invoicing.invoices</c> (<c>tenant_id</c>, <c>connection_id</c>, <c>status</c>): renombrar una de esas columnas compila y deja el
/// <c>DELETE</c> de toda conexión en 500 (<c>42703</c>). Lo amarra <c>DeleteConnectionWithInvoicesApiTests</c>, contra el esquema migrado.
/// <see cref="ListLatestIssuedIdsAsync"/> (la guarda del cambio de credenciales de Siigo) usa además <c>provider_key</c>,
/// <c>provider_invoice_id</c> y <c>created_at</c> de <c>invoicing.invoices</c>; lo amarra <c>SiigoAccountChangeApiTests</c>.
/// </summary>
internal sealed class IntegrationsConnectionInvoiceUsage(IntegrationsDbContext integrations)
    : IConnectionInvoiceUsage, IConnectionIssuedInvoices
{
    public Task<bool> HasInvoicesAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
        integrations.Database
            .SqlQuery<int>(
                $"""
                 SELECT 1 AS "Value"
                 FROM invoicing.invoices
                 WHERE tenant_id = {tenantId} AND connection_id = {connectionId} AND status NOT IN ('Rejected', 'Failed', 'Annulled')
                 LIMIT 1
                 """)
            .AnyAsync(cancellationToken);

    public async Task<IReadOnlyList<string>> ListLatestIssuedIdsAsync(
        Guid tenantId, Guid connectionId, string providerKey, int limit, CancellationToken cancellationToken) =>
        await integrations.Database
            .SqlQuery<string>(
                $"""
                 SELECT provider_invoice_id AS "Value"
                 FROM invoicing.invoices
                 WHERE tenant_id = {tenantId} AND connection_id = {connectionId} AND provider_key = {providerKey}
                   AND status IN ('Created', 'Stamped', 'StampRejected') AND provider_invoice_id IS NOT NULL
                 ORDER BY created_at DESC
                 LIMIT {limit}
                 """)
            .ToListAsync(cancellationToken);

    public async Task<bool> HasInvoicesHoldingAssignmentAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        // Without a transaction the advisory lock would be released at the end of its own statement and serialize nothing.
        if (integrations.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "The invoice usage check requires the transaction of IIntegrationsUnitOfWork.BeginTransactionAsync.");
        }

        if (await FindCompanyAsync(tenantId, connectionId, cancellationToken) is { } companyId)
        {
            await integrations.Database.ExecuteSqlAsync(InvoicingAssignmentLock.Exclusive(tenantId, companyId), cancellationToken);
            // La conexión pasó a otra empresa mientras se esperaba: no se persigue su candado (podría abrazarse con esa reasignación).
            if (await FindCompanyAsync(tenantId, connectionId, cancellationToken) != companyId)
            {
                throw ConnectionChanged();
            }
        }
        else
        {
            await integrations.Database.ExecuteSqlAsync(
                IntegrationConnectionReferenceLock.Protocol.Exclusive(tenantId, connectionId), cancellationToken);
            // Una asignación confirmó mientras se esperaba. En sentencia aparte, después del candado.
            if (await FindCompanyAsync(tenantId, connectionId, cancellationToken) is not null)
            {
                throw ConnectionChanged();
            }
        }

        return await HasInvoicesAsync(tenantId, connectionId, cancellationToken);
    }

    private static RequestConcurrencyException ConnectionChanged() =>
        new("concurrency.conflict", "La conexión cambió mientras se guardaba. Recarga e intenta de nuevo.");

    // A lo sumo una, por IX_company_providers_tenant_connection.
    private async Task<Guid?> FindCompanyAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        var companies = await integrations.Database
            .SqlQuery<Guid>(
                $"""
                 SELECT company_id AS "Value"
                 FROM invoicing.company_providers
                 WHERE tenant_id = {tenantId} AND connection_id = {connectionId}
                 """)
            .ToListAsync(cancellationToken);
        return companies is [var companyId] ? companyId : null;
    }
}
