namespace Modules.Wms.Domain.Inventory;

/// <summary>
/// Los tres documentos que mueven stock en el inventario básico. El valor es el que viaja en <c>LedgerDocument.Type</c>, en
/// <c>reservations.demand_type</c> y en <c>document_stock_states.document_type</c>: no se renombra.
/// </summary>
public static class InventoryDocumentTypes
{
    public const string PurchaseOrder = "PurchaseOrder";
    public const string Order = "Order";
    public const string PosSale = "PosSale";

    /// <summary>El documento de entrada de la recepción (T3a): lo que asienta se deshace con las novedades de la recepción. Va fuera de
    /// <see cref="All"/> a propósito: no es un documento del inventario básico, así que <c>CK_document_stock_states_type</c> y
    /// <c>reservations.demand_type</c> no cambian (spec T3a §12 I3).</summary>
    public const string InboundDocument = "InboundDocument";

    /// <summary>T7 §5.8 (D-3): el pedido de salida, documento de la salida del ledger al despachar. Fuera de <see cref="All"/> como
    /// <see cref="InboundDocument"/>: no entra en <c>IsSaleDebit</c>, así que conserva el freno de saldo negativo.</summary>
    public const string OutboundOrder = "OutboundOrder";

    public static readonly IReadOnlyList<string> All = [PurchaseOrder, Order, PosSale];

    /// <summary>Un movimiento de uno de estos documentos se deshace desde el documento, no a mano (<c>wms.movement.reverse_from_document</c>).</summary>
    public static bool IsInventoryDocument(string? documentType) =>
        documentType is not null && All.Contains(documentType, StringComparer.Ordinal);

    /// <summary>Un movimiento de un documento del inventario básico o de una recepción no se reversa a mano.</summary>
    public static bool IsReversedFromDocument(string? documentType) =>
        IsInventoryDocument(documentType) || documentType == InboundDocument;
}
