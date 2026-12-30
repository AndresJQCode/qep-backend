using BuildingBlocks.Domain.Pricing;
using BuildingBlocks.Domain.Taxes;

namespace Modules.Quotations.Domain;

/// <summary>Una línea tal como la pidió el distribuidor en un pedido mayorista (tarjeta 941). Va aparte de las líneas del pedido
/// para que una línea quitada no pierda lo pedido ni el motivo. Sólo <see cref="Order"/> la crea y la muta.</summary>
public sealed class OrderRequestedLine
{
    /// <summary>Compras repite este tope en <c>PurchaseOrderLine.ChangeReasonMaxLength</c>: el contrato entre los dos es el
    /// evento de aprobación.</summary>
    public const int ChangeReasonMaxLength = 200;

    private OrderRequestedLine()
    {
        ProductName = string.Empty;
    }

    private OrderRequestedLine(
        OrderId orderId, Guid variantId, Guid sourcePurchaseOrderLineId, string productName, decimal quantity,
        decimal unitPrice, int position)
    {
        OrderId = orderId;
        VariantId = variantId;
        SourcePurchaseOrderLineId = sourcePurchaseOrderLineId;
        ProductName = productName;
        Quantity = quantity;
        UnitPrice = unitPrice;
        Position = position;
    }

    public OrderId OrderId { get; private set; }

    public Guid VariantId { get; private set; }

    /// <summary>La línea de la orden de compra: a ella llega el motivo.</summary>
    public Guid SourcePurchaseOrderLineId { get; private set; }

    /// <summary>Foto del nombre: la línea quitada ya no está para decirlo.</summary>
    public string ProductName { get; private set; }

    public decimal Quantity { get; private set; }

    /// <summary>Precio con IVA con que nació la línea, con la regla de redondeo del pedido.</summary>
    public decimal UnitPrice { get; private set; }

    public int Position { get; private set; }

    public string? ChangeReason { get; private set; }

    internal static OrderRequestedLine Capture(OrderItem item, Guid sourcePurchaseOrderLineId, int position) =>
        new(
            item.OrderId, item.VariantId, sourcePurchaseOrderLineId, item.ProductName ?? item.ProductCode ?? string.Empty,
            item.Quantity, item.UnitPrice, position);

    internal void RoundPrice(PriceRounding rounding) => UnitPrice = VatIncludedLine.ChargedListPrice(UnitPrice, rounding);

    internal void SetChangeReason(string? changeReason) => ChangeReason = changeReason;
}

/// <summary>Una línea pedida que hoy está cambiada o quitada.</summary>
public sealed record OrderWholesaleAdjustment(
    Guid VariantId,
    Guid SourcePurchaseOrderLineId,
    string ProductName,
    decimal RequestedQuantity,
    string? ChangeReason,
    bool Removed);

/// <summary>Un motivo que cambió, para el historial; <c>ChangeReason</c> null es un motivo que se quitó.</summary>
public sealed record OrderChangeReasonEdit(string ProductName, string? ChangeReason);
