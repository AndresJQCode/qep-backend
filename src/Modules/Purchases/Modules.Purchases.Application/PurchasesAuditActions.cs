namespace Modules.Purchases.Application;

/// <summary>Acciones de auditoría del módulo (D-16): una por escritura, sin eventos de outbox en la fase 1.</summary>
public static class PurchasesAuditActions
{
    public const string Created = "purchases.order.created";

    public const string Updated = "purchases.order.updated";

    public const string Deleted = "purchases.order.deleted";

    public const string Sent = "purchases.order.sent";

    public const string Confirmed = "purchases.order.confirmed";

    public const string Received = "purchases.order.received";

    public const string Cancelled = "purchases.order.cancelled";

    public const string EmailSent = "purchases.order.email_sent";

    public const string EmailFailed = "purchases.order.email_failed";

    public const string SettingsUpdated = "purchases.settings.updated";

    /// <summary>Spec 2026-12-09 §2.5: el mayorista vinculado se eliminó y la orden pasó al flujo externo. Actor: el sistema
    /// (<see cref="Guid.Empty"/>).</summary>
    public const string SupplierTenantReleased = "purchases.order.supplier_tenant_released";

    /// <summary>
    /// Tarjeta 611: una persona vinculó un producto del proveedor con uno propio (existente o por crear). Los vínculos que deja o
    /// completa la confirmación del mayorista no la emiten (tarjeta 627): los cubre <c>purchases.order.confirmed</c>.
    /// </summary>
    public const string SupplierProductLinked = "purchases.supplier_product.linked";

    /// <summary>Tarjeta 615: una persona cambió el código o el costo de un vínculo (los campos cambiados, sin valores).</summary>
    public const string SupplierProductUpdated = "purchases.supplier_product.updated";

    /// <summary>Tarjeta 615: una persona quitó un vínculo. No toca stock ni órdenes.</summary>
    public const string SupplierProductDeleted = "purchases.supplier_product.deleted";

    /// <summary>Tarjeta 615: una persona cambió el proveedor preferido de una variante; el recurso es el vínculo que queda marcado.</summary>
    public const string SupplierProductPreferredChanged = "purchases.supplier_product.preferred_changed";

    /// <summary>Tarjeta 613: se vinculó una línea de una orden confirmada con un producto propio (resuelve también sus hermanas).</summary>
    public const string OrderLineLinked = "purchases.order.line_linked";

    public static class Resources
    {
        public const string SupplierProduct = "supplier_product";

        public const string PurchaseOrder = "purchase_order";

        public const string PurchasesSettings = "purchases_settings";
    }
}
