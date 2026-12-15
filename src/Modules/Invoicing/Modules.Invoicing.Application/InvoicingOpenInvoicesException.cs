using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.Application;

/// <summary>
/// 409 <c>invoicing.assignment.open_invoices</c>: la conexión que se suelta tiene facturas en envío o por confirmar, y cambiar el
/// proveedor las dejaría sin dueño. Lleva la lista (<c>openInvoices</c>) para que la pantalla diga cuáles son sin otra consulta. Calco de
/// <c>HandlingUnitHasOpenTaskException</c>, pero un 409: el cliente lo resuelve esperando o resolviendo esas facturas, no cambiando el
/// cuerpo del pedido.
/// </summary>
public sealed class InvoicingOpenInvoicesException : ResourceConflictException, IHasProblemExtensions
{
    public InvoicingOpenInvoicesException(IReadOnlyList<InvoicingOpenInvoice> openInvoices)
        : base(
            InvoicingErrorCodes.AssignmentOpenInvoices,
            "Esta empresa tiene facturas en envío o por confirmar. Resuélvelas antes de cambiar el proveedor de facturación.")
    {
        OpenInvoices = openInvoices;
        ProblemExtensions = new Dictionary<string, object?> { ["openInvoices"] = openInvoices };
    }

    public IReadOnlyList<InvoicingOpenInvoice> OpenInvoices { get; }

    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; }
}
