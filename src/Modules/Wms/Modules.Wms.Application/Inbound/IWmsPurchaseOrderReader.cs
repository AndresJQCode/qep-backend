namespace Modules.Wms.Application;

/// <summary>El estado de la orden de compra tal como el WMS lo necesita saber. El adaptador lo mapea por nombre desde Compras.</summary>
public enum WmsPurchaseOrderStatus
{
    Draft,
    Sent,
    Confirmed,
    Received,
    Cancelled,
}

/// <summary>Una orden que se puede recibir, para la lista de la pantalla de recepción (spec T3a §10b.11).</summary>
public sealed record WmsReceivableOrder(Guid Id, string Number, string SupplierName, DateTimeOffset ConfirmedAt, int LineCount);

/// <summary>Una línea de la orden. <c>Quantity</c> ya es la confirmada (<c>ConfirmedQuantity ?? Quantity</c>), en la unidad base del
/// perfil (spec T3a §10b.10). El adaptador no devuelve las líneas rechazadas ni las sin cantidad.</summary>
public sealed record WmsPurchaseOrderLine(Guid LineId, Guid? VariantId, string Code, string Name, decimal Quantity);

public sealed record WmsPurchaseOrder(
    Guid Id, string Number, WmsPurchaseOrderStatus Status, string SupplierName, IReadOnlyList<WmsPurchaseOrderLine> Lines);

/// <summary>
/// Compras visto desde el WMS: sólo lectura. El adaptador vive en Bootstrapper porque el WMS nunca referencia Compras
/// (<c>WmsLayerTests</c>). Todo acotado al tenant: la orden de otro tenant llega como «no existe».
/// </summary>
public interface IWmsPurchaseOrderReader
{
    /// <summary>Las órdenes <c>Confirmed</c> (también las vinculadas al mayorista), la confirmada más reciente primero. <paramref name="search"/>
    /// busca por número o por nombre del proveedor.</summary>
    Task<(IReadOnlyList<WmsReceivableOrder> Items, int Total)> ListReceivableAsync(
        Guid tenantId, string? search, int page, int pageSize, CancellationToken cancellationToken);

    Task<WmsPurchaseOrder?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);
}
