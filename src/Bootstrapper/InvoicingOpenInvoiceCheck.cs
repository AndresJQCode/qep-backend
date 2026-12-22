using Microsoft.EntityFrameworkCore;
using Modules.Invoicing.Application;
using Modules.Invoicing.Infrastructure.Persistence;
using Modules.Quotations.Application;
using Modules.Tenancy.Application;

namespace Bootstrapper;

/// <summary>
/// El adaptador de <see cref="IExternalInvoiceStatus"/>: ¿hay una factura viva (todo menos <c>Rejected</c>, <c>Failed</c> y
/// <c>Annulled</c>: saliendo, sin resolver o ya creada) para el pedido? Bloquea la marca manual y la anulación. Es SQL crudo sobre
/// <c>invoicing.invoices</c> por nombre (Quotations no referencia a Invoicing): renombrar <c>status</c>, <c>order_id</c> o
/// <c>tenant_id</c> compila y deja la marca manual del pedido en 500 (<c>42703</c>); lo amarra
/// <c>SiigoInvoiceApiTests.TheRealStatusAdapterSeesOpenInvoices</c>. Una <c>Pending</c> de más de 24 horas sin leerse también cuenta: la
/// transición a <c>Unknown</c> es perezosa. La factura de un Cobro de proyecto no tiene <c>order_id</c>: no bloquea ningún pedido. <b>Con el módulo <c>invoicing</c> y todo módulo alias apagados no bloquea nada</b>: sin módulo
/// no hay pantalla para resolver una factura <c>Pending</c> o <c>Unknown</c>, así que seguiría bloqueando la marca manual y la anulación
/// para siempre. Un tenant que nunca facturó no tiene filas y sigue igual.
/// </summary>
internal sealed class InvoicingOpenInvoiceCheck(
    InvoicingDbContext dbContext, ITenantModules tenantModules, InvoicingAccess access) : IExternalInvoiceStatus
{
    public async Task<bool> HasOpenInvoiceAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken)
    {
        var modules = await tenantModules.FindAsync(tenantId, cancellationToken);
        if (modules is not null && !access.AcceptedModules.Any(modules.IsEnabled))
        {
            return false;
        }

        return await dbContext.Database
            .SqlQuery<int>(
                $"""
                 SELECT 1 AS "Value"
                 FROM invoicing.invoices
                 WHERE tenant_id = {tenantId} AND order_id = {orderId} AND status NOT IN ('Rejected', 'Failed', 'Annulled')
                 LIMIT 1
                 """)
            .AnyAsync(cancellationToken);
    }
}
