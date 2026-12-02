using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary><c>wms.outbound.packed.v1</c> ya leído del outbox (spec WMS T7 §5.6): el empaque del pedido terminó en la bodega. <c>PackedBy</c> es la
/// membresía que lo terminó y firma la preparación. <c>Partial</c> viaja por si el owner pide mostrarlo (D-13): no cambia lo que se hace.</summary>
public sealed record WmsOrderPacked(Guid TenantId, Guid OrderId, Guid OutboundOrderId, Guid PackedBy, DateTimeOffset PackedAt, bool Partial);

/// <summary>Qué pasó con el evento: <see cref="Applied"/> preparó el pedido; los demás lo dejaron como estaba (el procesador lo registra: este
/// assembly no loguea).</summary>
public enum WmsOrderPackedOutcome
{
    Applied,
    OrderNotFound,
    LeftAlone,
}

/// <summary>
/// Lo que hace en Quotations el empaque terminado en el WMS (spec WMS T7 §5.6). No abre transacción: la abre el procesador, que marca el mensaje
/// procesado en el mismo guardado que el efecto.
/// <list type="bullet">
/// <item>Pedido <c>Open</c> y <c>NotPrepared</c>: se prepara firmado por <c>PackedBy</c>, sale <c>quotations.order.prepared.v1</c> con
/// <c>origin = WmsPacking</c> justo después de la mutación (el inventario básico no descuenta: el WMS saca la mercancía al despachar), queda la
/// historia <c>Prepared</c> y la auditoría <c>quotation.order.prepared</c>, y se aplica el archivado automático como en «Preparar» (D-16). Un
/// empaque parcial se prepara igual (D-13).</item>
/// <item>Pedido que no existe, no está abierto o ya está preparado (D-15, la consola lo preparó a mano): se ignora y se registra; nunca se
/// deshace nada.</item>
/// </list>
/// </summary>
public sealed class WmsOrderPackedApplier(
    IOrderRepository orders,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IQuotationSettingsStore settingsStore,
    IQuotationLifecycleEventPublisher lifecycleEvents)
{
    public async Task<WmsOrderPackedOutcome> ApplyAsync(WmsOrderPacked evt, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(evt);
        var order = await orders.FindByIdAsync(evt.TenantId, new OrderId(evt.OrderId), cancellationToken);
        if (order is null)
        {
            return WmsOrderPackedOutcome.OrderNotFound;
        }

        if (order.Status != OrderStatus.Open || order.IsPrepared)
        {
            return WmsOrderPackedOutcome.LeftAlone;
        }

        var actor = new MemberId(evt.PackedBy);
        order.Prepare(actor, now);
        lifecycleEvents.PublishOrderPrepared(order, OrderEventOrigins.WmsPacking, now);
        OrderStateAction.Record(
            orders, auditPublisher, evt.PackedBy, evt.TenantId, order, actor, OrderHistoryEventType.Prepared, OrderChangeSummary.Prepared(),
            "quotation.order.prepared", now);
        var settings = await settingsStore.GetOrderSettingsAsync(evt.TenantId, cancellationToken);
        OrderAutoArchive.Apply(settings, orders, auditPublisher, lifecycleEvents, evt.PackedBy, evt.TenantId, order, actor, now);

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return WmsOrderPackedOutcome.Applied;
    }
}
