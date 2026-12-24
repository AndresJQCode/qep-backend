namespace Modules.Wms.Domain.Inventory;

/// <summary>Los tipos de evento que mueven stock: son once para doce eventos, porque <c>order.deleted</c> entra como
/// <see cref="InventoryEventKind.OrderCancelled"/>. <c>wholesale-cancelled</c> no está: el <c>cancelled</c> ya libera.</summary>
public enum InventoryEventKind
{
    OrderCreated,
    OrderWholesaleApproved,
    OrderEdited,
    OrderPrepared,
    OrderUnprepared,
    OrderCancelled,
    OrderArchived,
    OrderUnarchived,
    PurchaseReceived,
    PosCreated,
    PosVoided,
}

/// <summary>Lo que la máquina necesita de un evento: su tipo y los pocos datos que deciden (el resto, las líneas, las usa el aplicador).</summary>
public sealed record InventoryEvent(
    InventoryEventKind Kind,
    long Version,
    string? Origin,
    bool IsPrepared,
    bool FromPlatform,
    bool AwaitingWholesaleApproval);

/// <summary>Qué hace el aplicador con el documento.</summary>
public enum StockAction
{
    None,
    Reserve,
    ReplaceReservation,
    TakeOut,
    CompensateAndReserve,
    Release,
    Receive,
    Ship,
    Compensate,

    /// <summary>La anulación llegó con el pedido ya en el pedido de salida (spec T5 §5.8): se cancela, con sus asignaciones y su demanda.</summary>
    CancelOutbound,

    /// <summary>Un cambio del pedido llegó con el pedido ya en el pedido de salida (D-9): sólo prende la bandera, no cambia lo apartado.</summary>
    MarkSourceChanged,
}

public sealed record StockDecision(StockAction Action, DocumentStockStatus Next);
