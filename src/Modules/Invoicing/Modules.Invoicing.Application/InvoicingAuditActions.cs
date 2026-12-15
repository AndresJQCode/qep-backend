namespace Modules.Invoicing.Application;

/// <summary>Las acciones de auditoría de Facturación electrónica (spec 2026-12-15 §2). Son contrato con la pantalla de auditoría: no se
/// renombran.</summary>
public static class InvoicingAuditActions
{
    /// <summary>Una empresa cambió de proveedor de facturación o de conexión, o dejó de facturar. Lleva los nombres de lo que cambió, nunca
    /// ids ni credenciales.</summary>
    public const string AssignmentChanged = "invoicing.assignment.changed";

    /// <summary>El recurso de la entrada: la empresa a la que se le cambió la asignación.</summary>
    public const string CompanyResourceType = "company";

    /// <summary>El proveedor creó la factura (con o sin envío a la DIAN).</summary>
    public const string InvoiceCreated = "invoicing.invoice.created";

    public const string InvoiceRejected = "invoicing.invoice.rejected";

    /// <summary>La factura quedó por confirmar: la primera vez que no se sabe si salió, o cuando un rechazo se retiene por un envío anterior
    /// sin respuesta.</summary>
    public const string InvoiceUnanswered = "invoicing.invoice.unanswered";

    /// <summary>El proveedor rechazó los pagos por una diferencia de redondeo (hasta un peso) y la factura salió otra vez con su total.</summary>
    public const string InvoicePaymentsAdjusted = "invoicing.invoice.payments_adjusted";

    public const string InvoiceResolved = "invoicing.invoice.resolved";

    /// <summary>Se verificó en el proveedor que la factura se anuló o se borró: una por fila, con <c>outcome</c> <c>annulled</c> o
    /// <c>deleted</c> y el estado del que venía.</summary>
    public const string InvoiceAnnulled = "invoicing.invoice.annulled";

    /// <summary>Se mandó el PDF de la factura al WhatsApp del cliente. Sólo el pedido, el tipo, el estado y el número: nunca el teléfono, la
    /// URL ni el contenido.</summary>
    public const string InvoiceWhatsAppSent = "invoicing.invoice.whatsapp_sent";

    /// <summary>Se pidió una tanda de facturación; lleva cuántos pedidos, nunca cuáles facturas salieron (esas llevan la suya).</summary>
    public const string InvoiceBatchRequested = "invoicing.invoice_batch.requested";

    /// <summary>El recurso de las entradas de factura: la fila de <c>invoicing.invoices</c>.</summary>
    public const string InvoiceResourceType = "invoice";

    /// <summary>El recurso de las entradas de tanda: la fila de <c>invoicing.invoice_batches</c>.</summary>
    public const string InvoiceBatchResourceType = "invoice_batch";
}
