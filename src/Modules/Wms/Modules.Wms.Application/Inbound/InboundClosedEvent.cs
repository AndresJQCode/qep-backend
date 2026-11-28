using System.Diagnostics.CodeAnalysis;

namespace Modules.Wms.Application;

/// <summary>Una línea del documento al cerrarse. <c>damagedQty</c> viaja aparte de <c>receivedQty</c>: lo dañado llegó pero no entró como
/// recibido (spec T3a §12 Q1).</summary>
[SuppressMessage("Naming", "CA1709:Identifiers should be cased correctly", Justification = "El payload del outbox va en camelCase por nombre de parámetro.")]
[SuppressMessage("Style", "IDE1006:Naming Styles", Justification = "El payload del outbox va en camelCase por nombre de parámetro.")]
public sealed record InboundClosedLine(Guid sourceLineId, decimal expectedQty, decimal receivedQty, decimal damagedQty);

/// <summary>
/// <c>wms.inbound.closed.v1</c> (spec T3a §5.5, §10b.9, §12 Q1): el documento de entrada de una orden de compra se cerró. Compras marca la
/// orden <c>Received</c> con <c>closedBy</c> como actor. Los nombres van en camelCase porque el outbox serializa el record tal cual y el
/// consumidor lee por nombre; un test fija el contrato. <c>closedWithShortfall</c> es verdadero si alguna línea cerró corta (lo dañado
/// cuenta como llegado) y falso si la orden estaba cancelada.
/// </summary>
[SuppressMessage("Naming", "CA1709:Identifiers should be cased correctly", Justification = "El payload del outbox va en camelCase por nombre de parámetro.")]
[SuppressMessage("Style", "IDE1006:Naming Styles", Justification = "El payload del outbox va en camelCase por nombre de parámetro.")]
public sealed record InboundClosedEvent(
    Guid tenantId,
    Guid inboundDocumentId,
    Guid purchaseOrderId,
    Guid warehouseId,
    DateTimeOffset closedAt,
    Guid closedBy,
    bool closedWithShortfall,
    IReadOnlyList<InboundClosedLine> lines)
{
    public const string EventName = "wms.inbound.closed.v1";
}
