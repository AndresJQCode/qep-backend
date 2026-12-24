namespace Modules.Projects.Domain;

/// <summary>Lo que un proyecto exige para facturar, leído en vivo (tarjeta 664): las opciones de sus ajustes y las órdenes de compra del cliente
/// vigentes. Lo arma <c>ProjectInvoiceGateReader</c>, el único sitio que las lee; la regla que las usa es <see cref="ProjectCharge.CanInvoice"/>.
/// La vigencia se compara contra <c>PurchaseOrdersInForce</c> y no se deduce de que el cobro tenga un id: así uno que quedó apuntando a una orden
/// anulada nunca se factura por eso. <c>LiveElectronicInvoices</c> son los cobros, de los que le importan a quien lo pide, que tienen una factura
/// electrónica vigente (tarjeta 677).</summary>
public sealed record ProjectInvoiceGate(
    bool PreInvoiceRequired,
    bool PurchaseOrderRequired,
    IReadOnlySet<Guid> PurchaseOrdersInForce,
    IReadOnlySet<Guid> LiveElectronicInvoices);
