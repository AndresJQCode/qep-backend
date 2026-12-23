using Microsoft.Extensions.Logging;
using Modules.Purchases.Domain;

namespace Modules.Purchases.Application;

/// <summary><c>wms.inbound.closed.v1</c> ya leído del outbox (spec T3a §5.5): el documento de entrada de la orden se cerró en el WMS.
/// <c>ClosedBy</c> es la membresía que lo cerró y queda como autor del paso «Recibida».</summary>
public sealed record WmsInboundClosed(Guid TenantId, Guid InboundDocumentId, Guid PurchaseOrderId, Guid ClosedBy, DateTimeOffset ClosedAt);

/// <summary>Qué pasó con el evento: <see cref="Applied"/> recibió la orden; <see cref="Ignored"/> la dejó como estaba (y el mensaje se marca procesado).</summary>
public enum InboundClosedOutcome
{
    Applied,
    Ignored,
}

/// <summary>
/// Lo que hace en Compras el cierre de un documento de entrada del WMS (spec T3a §5.5, §10b.9, §12 Q3). No abre transacción: la abre el
/// procesador, que marca el mensaje procesado en el mismo guardado que el efecto.
/// <list type="bullet">
/// <item>Orden <c>Confirmed</c>: se recibe con <c>ClosedBy</c> como autor, sale <c>purchases.order.received.v1</c> con
/// <c>origin = WmsReceipt</c> y queda la auditoría, firmada por quien cerró.</item>
/// <item>Orden que no existe, ya recibida o cancelada (el WMS también publica el cierre de una orden cancelada, §12 Q3): se ignora y se
/// registra. El consumidor nunca deshace lo que hizo el WMS ni resucita una orden cancelada.</item>
/// </list>
/// </summary>
public sealed partial class WmsInboundClosedApplier(
    IPurchaseOrderRepository orders,
    IPurchaseOrderEventPublisher events,
    IPurchasesAuditPublisher auditPublisher,
    IPurchasesUnitOfWork unitOfWork,
    ILogger<WmsInboundClosedApplier> logger)
{
    private static readonly string[] StatusField = ["status"];

    public async Task<InboundClosedOutcome> ApplyAsync(WmsInboundClosed evt, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(evt);
        var order = await orders.GetAsync(evt.TenantId, new PurchaseOrderId(evt.PurchaseOrderId), cancellationToken);
        if (order is null)
        {
            LogOrderNotFound(logger, evt.TenantId, evt.PurchaseOrderId, evt.InboundDocumentId);
            return InboundClosedOutcome.Ignored;
        }

        if (order.Status != PurchaseOrderStatus.Confirmed)
        {
            LogLeftAlone(logger, evt.TenantId, evt.PurchaseOrderId, order.Status, evt.InboundDocumentId);
            return InboundClosedOutcome.Ignored;
        }

        // Tarjeta 613: contar en la bodega ya pasó. No pasa por la guarda de líneas por vincular de Receive, o el evento se
        // reintentaría sin fin con la mercancía ya contada; la línea sin vincular viaja con variante nula y no suma stock.
        order.ReceiveFromWarehouse(evt.ClosedBy, now);
        // Justo después de la mutación: la versión del evento es la que dejó Receive. Sale en el mismo SaveChanges.
        events.PublishReceived(order, PurchaseOrderEventOrigins.WmsReceipt, now);
        auditPublisher.Publish(
            order.TenantId,
            evt.ClosedBy,
            PurchasesAuditActions.Received,
            PurchasesAuditActions.Resources.PurchaseOrder,
            order.Id.ToString(),
            "success",
            StatusField,
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return InboundClosedOutcome.Applied;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Inbound document {InboundDocumentId} closed for purchase order {PurchaseOrderId} of tenant {TenantId}, but the order does not exist; ignored.")]
    private static partial void LogOrderNotFound(ILogger logger, Guid tenantId, Guid purchaseOrderId, Guid inboundDocumentId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Inbound document {InboundDocumentId} closed for purchase order {PurchaseOrderId} of tenant {TenantId}, but the order is {Status}; left as it is.")]
    private static partial void LogLeftAlone(
        ILogger logger, Guid tenantId, Guid purchaseOrderId, PurchaseOrderStatus status, Guid inboundDocumentId);
}
