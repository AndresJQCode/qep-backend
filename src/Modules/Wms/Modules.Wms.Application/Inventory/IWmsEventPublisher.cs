using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

/// <summary>Lo que cambió en el saldo de una variante, agregado por dueño y bodega: el cuerpo de <c>wms.balance.changed.v1</c>.</summary>
public sealed record BalanceChangedPayload(
    Guid TenantId,
    Guid OwnerId,
    Guid WarehouseId,
    Guid VariantId,
    decimal OnHand,
    decimal Reserved,
    decimal Available,
    DateTimeOffset ChangedAt);

/// <summary>Los eventos de Bodegas hacia el resto del sistema (S19). Acumulan en la proyección del outbox del <c>WmsDbContext</c> sin
/// guardar: los commitea el <c>SaveChangesAsync</c> del handler, junto con el cambio y su auditoría.</summary>
public interface IWmsEventPublisher
{
    void PublishAdjustmentPosted(Adjustment adjustment, DateTimeOffset occurredAt);

    /// <summary>Al cerrar un documento de entrada (spec T3a §5.5): Compras marca la orden <c>Received</c>. <c>CorrelationId</c> es la orden.</summary>
    void PublishInboundClosed(InboundClosedEvent evt, DateTimeOffset occurredAt);

    /// <summary>Al terminar el empaque de un pedido de salida (spec T7 §5.6): Quotations lo marca <c>Prepared</c> con <c>WmsPacking</c>.
    /// <c>CorrelationId</c> es el pedido de Quotations.</summary>
    void PublishOutboundPacked(OutboundPackedEvent evt, DateTimeOffset occurredAt);

    /// <summary>Al despachar un pedido de salida (spec T7 §5.8). Sin consumidor en T7 (D-14). <c>CorrelationId</c> es el pedido de Quotations.</summary>
    void PublishShipmentDispatched(ShipmentDispatchedEvent evt, DateTimeOffset occurredAt);

    void PublishBalanceChanged(BalanceChangedPayload payload, DateTimeOffset occurredAt);

    void PublishExportReady(
        Guid tenantId,
        Guid subjectId,
        Guid fileId,
        string downloadUrl,
        string fileName,
        int rowCount,
        DateTimeOffset expiresAt,
        DateTimeOffset occurredAt);

    /// <summary>Spec 2026-11-28 §2: avisa a <paramref name="memberId"/> que un evento de inventario se detuvo
    /// (<c>wms.inventory.event-stopped.v1</c>). Un mensaje por miembro: Notifications no mira roles.</summary>
    void PublishInventoryEventStopped(Guid memberId, InventoryEventStop inventoryStop, DateTimeOffset occurredAt);

    /// <summary>Spec 2026-11-28 §4.4: avisa a <paramref name="memberId"/> de un cambio de su tarea (<c>wms.task.notice.v1</c>), en la misma
    /// transacción que el cambio. Un mensaje por miembro. <paramref name="eventId"/> es el hecho de la historia que lo causó: es la llave
    /// de deduplicación de la campana. Sólo ids y el número de la tarea, que es inmutable: nunca cantidades, productos ni ubicaciones.</summary>
    void PublishTaskNotice(
        Guid tenantId,
        Guid memberId,
        Guid taskId,
        string taskNumber,
        Guid warehouseId,
        WmsTaskNoticeKind kind,
        Guid eventId,
        DateTimeOffset occurredAt);

    /// <summary>Spec 2026-11-28 §4.7: avisa a <paramref name="memberId"/> que una tarea que nadie tiene pasó a urgente
    /// (<c>wms.task.urgent-free.v1</c>), sólo por push (no hay entrada de campana: no hay asignado al que ponérsela). Un mensaje por operario,
    /// en la misma transacción que el cambio; sólo ids (nunca el número, que el push no lleva).</summary>
    void PublishTaskUrgentFree(
        Guid tenantId, Guid memberId, Guid taskId, Guid warehouseId, Guid eventId, DateTimeOffset occurredAt);
}

/// <summary><c>WmsMetrics</c> es interno de Infrastructure: los handlers que confirman un documento contra el ledger miden por este
/// puerto (RNF-07, <c>qep.wms.confirm.duration</c>).</summary>
public interface IWmsConfirmMetrics
{
    void RecordConfirmDuration(double milliseconds);
}
