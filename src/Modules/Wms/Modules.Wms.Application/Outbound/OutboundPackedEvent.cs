using System.Diagnostics.CodeAnalysis;

namespace Modules.Wms.Application;

/// <summary>Una línea del pedido al terminar el empaque: lo pedido y lo que quedó en placas.</summary>
[SuppressMessage("Naming", "CA1709:Identifiers should be cased correctly", Justification = "El payload del outbox va en camelCase por nombre de parámetro.")]
[SuppressMessage("Style", "IDE1006:Naming Styles", Justification = "El payload del outbox va en camelCase por nombre de parámetro.")]
public sealed record OutboundPackedLine(Guid orderLineId, Guid variantId, decimal requestedQty, decimal packedQty);

/// <summary>
/// <c>wms.outbound.packed.v1</c> (spec T7 §5.6): el empaque de un pedido de salida terminó. Quotations (T7b) marca el pedido <c>Prepared</c> con
/// <c>origin = WmsPacking</c>, firmado por <c>packedBy</c>. Los nombres van en camelCase porque el outbox serializa el record tal cual y el
/// consumidor lee por nombre; un test fija el contrato. <c>orderVersion</c> es la versión de Quotations que vio <c>finish</c> (o la aceptada);
/// <c>partial</c> es verdadero si alguna línea quedó con menos de lo pedido.
/// </summary>
[SuppressMessage("Naming", "CA1709:Identifiers should be cased correctly", Justification = "El payload del outbox va en camelCase por nombre de parámetro.")]
[SuppressMessage("Style", "IDE1006:Naming Styles", Justification = "El payload del outbox va en camelCase por nombre de parámetro.")]
public sealed record OutboundPackedEvent(
    Guid tenantId,
    Guid outboundOrderId,
    Guid orderId,
    string orderNumber,
    Guid warehouseId,
    DateTimeOffset packedAt,
    Guid packedBy,
    long orderVersion,
    bool partial,
    int handlingUnitCount,
    IReadOnlyList<OutboundPackedLine> lines)
{
    public const string EventName = "wms.outbound.packed.v1";
}
