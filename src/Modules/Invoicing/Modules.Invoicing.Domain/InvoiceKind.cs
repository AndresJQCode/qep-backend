namespace Modules.Invoicing.Domain;

/// <summary>Qué factura es: la del pedido, la de flete cuando la conexión factura el flete aparte (spec 2026-11-18 §5.6) o la de un
/// Cobro de proyecto. Se guarda por nombre: no se reordena.</summary>
public enum InvoiceKind
{
    Order,
    Freight,
    ProjectCharge,
}
