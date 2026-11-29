namespace Modules.Wms.Application;

public enum WmsOrderStatus
{
    Open,
    Archived,
    Cancelled,
}

public enum WmsOrderFulfillment
{
    NotPrepared,
    Prepared,
}

/// <summary>Una línea del pedido de Quotations. <c>IsPhysical</c> falso (un servicio) no entra al pedido de salida.</summary>
public sealed record WmsOrderLine(Guid LineId, Guid VariantId, decimal Quantity, bool IsPhysical);

/// <summary>El pedido de Quotations tal como el pedido de salida lo necesita: foto de lo que hay que sacar de la bodega. <c>Version</c> es la
/// <c>Order.Version</c>: sube en cada mutación y se compara con la última versión que el consumidor del inventario aplicó.</summary>
public sealed record WmsSourceOrder(
    Guid Id,
    string Number,
    string Source,
    WmsOrderStatus Status,
    WmsOrderFulfillment Fulfillment,
    long Version,
    string? CustomerName,
    string? CarrierName,
    DateOnly OrderDate,
    IReadOnlyList<WmsOrderLine> Lines);

/// <summary>Un pedido «por preparar» para la lista de la pantalla.</summary>
public sealed record WmsReleasableOrder(
    Guid OrderId,
    string OrderNumber,
    string Source,
    string? CustomerName,
    string? CarrierName,
    DateOnly OrderDate,
    int LineCount,
    long Version);

/// <summary>
/// Quotations visto desde el WMS (spec T5 §5): sólo lectura. El adaptador vive en Bootstrapper porque el WMS nunca referencia Quotations
/// (<c>WmsLayerTests</c>) y lee por <c>IOrderRepository</c>, sin columnas. Todo acotado al tenant: el pedido de otro tenant llega como
/// «no existe».
/// </summary>
public interface IWmsOrderReader
{
    /// <summary>Los pedidos <c>Open</c> y <c>NotPrepared</c>, el más reciente primero. <paramref name="search"/> filtra por número.</summary>
    Task<(IReadOnlyList<WmsReleasableOrder> Items, int Total)> ListReleasableAsync(
        Guid tenantId, string? search, int page, int pageSize, CancellationToken cancellationToken);

    Task<WmsSourceOrder?> GetAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken);
}
