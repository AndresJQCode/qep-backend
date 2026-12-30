using Modules.Purchases.Domain;

namespace Modules.Purchases.Application;

/// <summary>Quién originó la recepción: la consola (<c>Manual</c>) o la recepción con la app del WMS (<c>WmsReceipt</c>, T3).</summary>
public static class PurchaseOrderEventOrigins
{
    public const string Manual = "Manual";

    public const string WmsReceipt = "WmsReceipt";
}

/// <summary>
/// Los eventos de una orden de compra en el outbox de plataforma, cada uno en el mismo <c>SaveChanges</c> que el cambio de
/// estado: <c>purchases.order.received.v1</c> (el inventario básico del WMS suma lo recibido a la bodega principal) y
/// <c>purchases.order.wholesale-confirmed.v1</c> (la campana avisa a quien creó la orden, tarjeta 943).
/// </summary>
public interface IPurchaseOrderEventPublisher
{
    /// <summary>Se llama justo después de <see cref="PurchaseOrder.Receive"/>: la versión del evento es la que dejó esa mutación.</summary>
    void PublishReceived(PurchaseOrder order, string origin, DateTimeOffset occurredAt);

    /// <summary>Se llama sólo cuando <see cref="PurchaseOrder.ApplyWholesalerApproval"/> confirmó la orden.</summary>
    void PublishWholesaleConfirmed(PurchaseOrder order, DateTimeOffset occurredAt);
}

/// <summary>
/// El contrato de <c>purchases.order.received.v1</c>. Los nombres en camelCase son el contrato con el WMS: System.Text.Json
/// serializa los records con el nombre del parámetro tal cual y el consumidor los lee por nombre.
/// </summary>
public sealed record PurchaseOrderReceivedEvent(
    Guid tenantId,
    Guid purchaseOrderId,
    long version,
    string origin,
    DateTimeOffset occurredAt,
    IReadOnlyList<PurchaseOrderReceivedLine> lines)
{
    public const string EventName = "purchases.order.received.v1";

    /// <summary>
    /// Viajan las cantidades <b>confirmadas</b> por el proveedor, no las pedidas, y sin las líneas de cantidad confirmada 0 (las
    /// rechazadas). Una línea vinculada al mayorista puede no tener variante todavía: viaja con <c>variantId</c> nulo y el
    /// consumidor la aparta.
    /// <para>Con <c>origin = WmsReceipt</c> (T3a, spec §5.5) las líneas siguen siendo las cantidades <b>confirmadas</b> de la orden, no lo que
    /// llegó: lo que llegó de verdad (con faltantes y dañados) lo dice el documento de entrada del WMS, que es la verdad del inventario. El
    /// inventario básico aparta este evento si el WMS ya recibió la orden (<c>ReceivedByWms</c>).</para>
    /// </summary>
    public static PurchaseOrderReceivedEvent From(PurchaseOrder order, string origin, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(order);
        return new PurchaseOrderReceivedEvent(
            order.TenantId,
            order.Id.Value,
            order.Version,
            origin,
            occurredAt,
            [.. order.Lines
                .Where(line => line.ConfirmedQuantity is > 0m)
                .Select(line => new PurchaseOrderReceivedLine(line.Id, line.VariantId, line.ConfirmedQuantity!.Value))]);
    }
}

public sealed record PurchaseOrderReceivedLine(Guid lineId, Guid? variantId, decimal quantity);

/// <summary>
/// El contrato de <c>purchases.order.wholesale-confirmed.v1</c>: la aprobación del mayorista confirmó la orden. Los nombres en
/// camelCase son el contrato con la campana. No lleva precios, líneas ni motivos.
/// </summary>
public sealed record PurchaseOrderWholesaleConfirmedEvent(
    Guid tenantId,
    Guid purchaseOrderId,
    string purchaseOrderNumber,
    Guid supplierId,
    Guid createdByMemberId,
    bool withChanges,
    DateTimeOffset occurredAt)
{
    public const string EventName = "purchases.order.wholesale-confirmed.v1";

    /// <summary><c>withChanges</c> es el dato que ya guarda la orden, el mismo que muestra su detalle.
    /// <paramref name="occurredAt"/> es cuándo se confirmó, no cuándo aprobó el mayorista.</summary>
    public static PurchaseOrderWholesaleConfirmedEvent From(PurchaseOrder order, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(order);
        return new PurchaseOrderWholesaleConfirmedEvent(
            order.TenantId,
            order.Id.Value,
            order.Number,
            order.SupplierId,
            order.CreatedByMemberId,
            order.ConfirmedWithChanges,
            occurredAt);
    }
}
