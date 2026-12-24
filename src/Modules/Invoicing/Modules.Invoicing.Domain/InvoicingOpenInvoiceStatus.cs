using System.Text.Json.Serialization;

namespace Modules.Invoicing.Domain;

/// <summary>Cómo está una factura abierta de una conexión. Viaja con su nombre (<c>Sending</c>, <c>ToConfirm</c>) en el 409
/// <c>invoicing.assignment.open_invoices</c> y en la lista de facturas abiertas; el converter va en el tipo para no depender del global.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<InvoicingOpenInvoiceStatus>))]
public enum InvoicingOpenInvoiceStatus
{
    /// <summary>Está saliendo: todas sus filas siguen <c>Pending</c>.</summary>
    Sending,

    /// <summary>Sin resolver: una persona tiene que mirar en el proveedor si la factura salió.</summary>
    ToConfirm,
}
