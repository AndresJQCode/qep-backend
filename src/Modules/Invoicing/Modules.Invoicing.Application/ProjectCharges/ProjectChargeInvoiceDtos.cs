namespace Modules.Invoicing.Application;

/// <summary>
/// Si la factura de un cobro se puede emitir y, si no, todo lo que falta (spec 2026-12-23, tarjeta 676). BFF: a diferencia de la de un pedido no
/// lleva <c>reason</c> ni <c>queuedBatchId</c>, sino <paramref name="Missing"/> completa (un solo motivo obligaría a la pantalla a preguntar
/// varias veces, y un cobro no entra en tandas). <paramref name="CompanyName"/> y <paramref name="Provider"/> van porque la pantalla dice con
/// quién factura sin pedir la asignación; <paramref name="Provider"/> nulo es «sin proveedor».
/// </summary>
public sealed record ProjectChargeInvoiceAvailabilityDto(
    bool Available,
    IReadOnlyList<InvoiceMissingDto> Missing,
    string? CompanyName,
    InvoicingProviderRefDto? Provider);

/// <summary>Una línea de la factura de un cobro: <paramref name="Base"/> es antes de IVA.</summary>
public sealed record ProjectChargeInvoiceLineDto(string Description, decimal Quantity, decimal Base, int TaxPercentage, decimal TaxAmount);

/// <summary>Una retención que el proveedor va a aplicar, con su monto.</summary>
public sealed record ProjectChargeInvoiceWithholdingDto(string Name, string Type, decimal Percentage, decimal Amount);

/// <summary>La factura de un cobro tal como la armó el proveedor. BFF: <c>subtotal</c>, <c>taxAmount</c> y <c>total</c> son los del cobro (lo que
/// el cliente aceptó); <c>netTotal</c> es <c>total</c> menos las retenciones y es lo que suman los pagos. Los pagos tienen la forma de los de un
/// pedido, sin comprobante.</summary>
public sealed record ProjectChargeInvoiceDraftDto(
    string Kind,
    string Currency,
    IReadOnlyList<ProjectChargeInvoiceLineDto> Lines,
    decimal Subtotal,
    decimal TaxAmount,
    decimal Total,
    IReadOnlyList<ProjectChargeInvoiceWithholdingDto> Withholdings,
    decimal WithholdingAmount,
    decimal NetTotal,
    string Observations,
    IReadOnlyList<InvoiceDraftPaymentDto> Payments);

/// <summary>BFF: la pantalla dibuja la factura y, al lado, lo que falta: por eso <paramref name="Draft"/> sale aunque falte la prefactura, la
/// orden o la conexión esté pausada, y <paramref name="Missing"/> es la misma lista de la disponibilidad. <paramref name="TotalsMismatch"/> sólo
/// viaja si la factura no suma el total del cobro.</summary>
public sealed record ProjectChargeInvoicePreviewDto(
    ProjectChargeInvoiceDraftDto? Draft,
    IReadOnlyList<InvoiceMissingDto> Missing,
    InvoiceTotalsMismatchDto? TotalsMismatch);
