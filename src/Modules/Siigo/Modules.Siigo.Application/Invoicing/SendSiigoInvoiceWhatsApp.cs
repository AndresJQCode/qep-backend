using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Siigo.Application.Invoicing;

/// <summary><c>POST …/orders/{orderId}/siigo-invoice/{invoiceId}/send-whatsapp</c> (<c>siigo.invoice.issue</c>).</summary>
public sealed record SendSiigoInvoiceWhatsAppCommand(Guid TenantId, Guid OrderId, Guid InvoiceId) : ICommand<SiigoInvoiceWhatsAppSent>;

/// <summary>El endpoint responde 204 y no lo mira; existe porque un comando devuelve un resultado.</summary>
public sealed record SiigoInvoiceWhatsAppSent(bool Sent);

/// <summary>La fachada de la ruta vieja: autoriza y el envío lo hace Facturación electrónica.</summary>
public sealed class SendSiigoInvoiceWhatsAppHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ISiigoInvoicing invoicing) : ICommandHandler<SendSiigoInvoiceWhatsAppCommand, SiigoInvoiceWhatsAppSent>
{
    public async Task<SiigoInvoiceWhatsAppSent> HandleAsync(SendSiigoInvoiceWhatsAppCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await SiigoInvoiceSupport.AuthorizeAsync(executionContext, tenantModules, command.TenantId, cancellationToken);
        await invoicing.SendWhatsAppAsync(command.TenantId, command.OrderId, command.InvoiceId, cancellationToken);
        return new SiigoInvoiceWhatsAppSent(true);
    }
}
