using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>Manda el PDF de una factura al WhatsApp del cliente del pedido (<c>invoicing.invoice.issue</c>).</summary>
public sealed record SendInvoiceWhatsAppCommand(Guid TenantId, Guid OrderId, Guid InvoiceId) : ICommand<InvoiceWhatsAppSent>;

/// <summary>El endpoint responde 204 y no lo mira; existe porque un comando devuelve un resultado.</summary>
public sealed record InvoiceWhatsAppSent(bool Sent);

/// <summary>
/// Manda el PDF de <b>una</b> factura al WhatsApp del cliente del pedido. Mismo permiso y misma doble capa que la descarga (403, nunca 404);
/// la fila tiene que ser de ese pedido y tenant y tener PDF, y si no es 404 sin llamar al proveedor ni al canal. El PDF se pide al proveedor
/// de la fila por el mismo camino que la descarga y viaja en memoria hasta el puerto: no se guarda. Canal, teléfono y plantilla son de
/// Quotations (<see cref="IInvoiceWhatsApp"/>), y sus errores <c>invoice.whatsapp.*</c> salen tal cual. Sólo un envío que salió se audita,
/// sin teléfono, URL ni contenido. No hay deduplicación: dos clics son dos mensajes y dos entradas de auditoría.
/// </summary>
public sealed class SendInvoiceWhatsAppHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    InvoicingAccess access,
    IEnumerable<IInvoicingProvider> providers,
    IInvoiceRepository invoices,
    IInvoiceWhatsApp whatsApp,
    IInvoicingUnitOfWork unitOfWork,
    IInvoicingAuditPublisher auditPublisher,
    IClock clock) : ICommandHandler<SendInvoiceWhatsAppCommand, InvoiceWhatsAppSent>
{
    public async Task<InvoiceWhatsAppSent> HandleAsync(SendInvoiceWhatsAppCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await InvoiceSupport.AuthorizeAsync(executionContext, tenantModules, access, command.TenantId, cancellationToken);

        var row = await InvoiceSupport.FindWithPdfAsync(invoices, command.TenantId, command.OrderId, command.InvoiceId, cancellationToken);
        var pdf = await InvoiceSupport.LoadPdfAsync(providers, row, cancellationToken);

        await whatsApp.SendAsync(command.TenantId, command.OrderId, row.Number ?? string.Empty, row.ProviderTotal, pdf, cancellationToken);

        InvoiceSupport.Audit(auditPublisher, executionContext, row, InvoicingAuditActions.InvoiceWhatsAppSent, clock.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new InvoiceWhatsAppSent(true);
    }
}
