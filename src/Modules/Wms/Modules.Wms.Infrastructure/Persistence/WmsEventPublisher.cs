using System.Text.Json;
using Modules.Wms.Application;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>Acumula los eventos de Bodegas en la proyección del outbox del <see cref="WmsDbContext"/>, para que commiteen atómicos
/// con el cambio y su auditoría. Nombres en minúscula, como el resto de los payloads del outbox: el consumidor los lee por nombre
/// con <c>JsonDocument</c>.</summary>
internal sealed class WmsEventPublisher(WmsDbContext dbContext) : IWmsEventPublisher
{
    private const string AdjustmentPostedEvent = "wms.adjustment.posted.v1";
    private const string BalanceChangedEvent = "wms.balance.changed.v1";
    private const string ExportReadyEvent = "wms.export-ready.v1";
    private const string InventoryEventStoppedEvent = "wms.inventory.event-stopped.v1";
    internal const string TaskNoticeEvent = "wms.task.notice.v1";
    internal const string TaskUrgentFreeEvent = "wms.task.urgent-free.v1";

    public void PublishAdjustmentPosted(Adjustment adjustment, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(adjustment);

        Add(
            AdjustmentPostedEvent,
            new AdjustmentPostedPayload(
                adjustment.TenantId,
                adjustment.Id,
                adjustment.Number,
                adjustment.WarehouseId.Value,
                adjustment.OwnerId.Value,
                adjustment.Reason.ToString(),
                adjustment.BatchId ?? throw new InvalidOperationException("A posted adjustment has a batch."),
                adjustment.Lines.Count,
                adjustment.PostedAt ?? occurredAt),
            occurredAt);
    }

    public void PublishInboundClosed(InboundClosedEvent evt, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(evt);

        // El payload es el record tal cual (camelCase por nombre de parámetro): Compras lo lee por nombre y el contrato lo fija una prueba.
        Add(InboundClosedEvent.EventName, evt, occurredAt, evt.purchaseOrderId.ToString());
    }

    public void PublishOutboundPacked(OutboundPackedEvent evt, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(evt);

        // Como wms.inbound.closed.v1: el record tal cual, camelCase; Quotations lo lee por nombre y una prueba fija el contrato.
        Add(OutboundPackedEvent.EventName, evt, occurredAt, evt.orderId.ToString());
    }

    public void PublishShipmentDispatched(ShipmentDispatchedEvent evt, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(evt);

        // Como wms.outbound.packed.v1: el record tal cual, camelCase; una prueba fija el contrato.
        Add(ShipmentDispatchedEvent.EventName, evt, occurredAt, evt.orderId.ToString());
    }

    public void PublishBalanceChanged(BalanceChangedPayload payload, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(payload);

        Add(
            BalanceChangedEvent,
            new BalanceChangedBody(
                payload.TenantId,
                payload.OwnerId,
                payload.WarehouseId,
                payload.VariantId,
                payload.OnHand,
                payload.Reserved,
                payload.Available,
                payload.ChangedAt),
            occurredAt);
    }

    public void PublishExportReady(
        Guid tenantId,
        Guid subjectId,
        Guid fileId,
        string downloadUrl,
        string fileName,
        int rowCount,
        DateTimeOffset expiresAt,
        DateTimeOffset occurredAt) =>
        Add(ExportReadyEvent, new ExportReadyPayload(tenantId, subjectId, fileId, downloadUrl, fileName, rowCount, expiresAt), occurredAt);

    // Sólo ids y el tipo de documento: el error y el nombre del evento se leen en la consola, detrás del permiso.
    public void PublishInventoryEventStopped(Guid memberId, InventoryEventStop inventoryStop, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(inventoryStop);

        Add(
            InventoryEventStoppedEvent,
            new InventoryEventStoppedPayload(
                inventoryStop.TenantId, memberId, inventoryStop.Id, inventoryStop.DocumentType, inventoryStop.DocumentId, inventoryStop.StoppedAt),
            occurredAt);
    }

    // Nombres en minúscula como el resto. `kind` viaja por nombre; el número de la tarea es inmutable y ya lo ve quien tiene el permiso por HTTP.
    public void PublishTaskNotice(
        Guid tenantId,
        Guid memberId,
        Guid taskId,
        string taskNumber,
        Guid warehouseId,
        WmsTaskNoticeKind kind,
        Guid eventId,
        DateTimeOffset occurredAt) =>
        Add(TaskNoticeEvent, new TaskNoticePayload(tenantId, memberId, taskId, taskNumber, warehouseId, kind.ToString(), eventId), occurredAt);

    // Sólo ids: el push no lleva el número ni nada de negocio.
    public void PublishTaskUrgentFree(
        Guid tenantId, Guid memberId, Guid taskId, Guid warehouseId, Guid eventId, DateTimeOffset occurredAt) =>
        Add(TaskUrgentFreeEvent, new TaskUrgentFreePayload(tenantId, memberId, taskId, warehouseId, eventId), occurredAt);

    private void Add<TPayload>(string eventName, TPayload payload, DateTimeOffset occurredAt, string? correlationId = null) =>
        dbContext.Outbox.Add(new WmsOutboxMessage
        {
            Id = Guid.CreateVersion7(),
            EventName = eventName,
            PayloadJson = JsonSerializer.Serialize(payload),
            CorrelationId = correlationId ?? Guid.NewGuid().ToString(),
            OccurredAt = occurredAt,
        });

    private sealed record AdjustmentPostedPayload(
        Guid tenantId,
        Guid adjustmentId,
        string number,
        Guid warehouseId,
        Guid ownerId,
        string reason,
        Guid batchId,
        int lineCount,
        DateTimeOffset postedAt);

    private sealed record BalanceChangedBody(
        Guid tenantId,
        Guid ownerId,
        Guid warehouseId,
        Guid variantId,
        decimal onHand,
        decimal reserved,
        decimal available,
        DateTimeOffset changedAt);

    private sealed record InventoryEventStoppedPayload(
        Guid tenantId,
        Guid memberId,
        Guid stopId,
        string documentType,
        Guid documentId,
        DateTimeOffset stoppedAt);

    private sealed record TaskUrgentFreePayload(Guid tenantId, Guid memberId, Guid taskId, Guid warehouseId, Guid eventId);

    private sealed record TaskNoticePayload(
        Guid tenantId,
        Guid memberId,
        Guid taskId,
        string taskNumber,
        Guid warehouseId,
        string kind,
        Guid eventId);

    private sealed record ExportReadyPayload(
        Guid tenantId,
        Guid subjectId,
        Guid fileId,
        string downloadUrl,
        string fileName,
        int rowCount,
        DateTimeOffset expiresAt);
}
