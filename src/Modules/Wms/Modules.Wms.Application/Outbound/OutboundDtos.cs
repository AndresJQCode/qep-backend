using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using Modules.Wms.Domain;

namespace Modules.Wms.Application;

/// <summary>Cuerpo de <c>POST /outbound-orders</c>. Ruta IK. <c>DueAt</c> es el corte opcional que el supervisor pone al liberar a mano (D-14).</summary>
public sealed record ReleaseOutboundOrderRequest(Guid OrderId, Guid WarehouseId, DateTimeOffset? DueAt) : IIdempotentRequest;

/// <summary>Cuerpo de <c>allocate</c>: la versión que el cliente leyó.</summary>
public sealed record OutboundOrderVersionRequest(long Version);

public sealed record CancelOutboundOrderRequest(string? Reason, long Version);

/// <summary>Un pedido «por preparar». <c>StockState</c> es el de <c>document_stock_states</c> (<c>Reserved</c>, <c>None</c>, …): la pantalla sabe por
/// qué un pedido no se puede liberar sin recorrer el enum del servidor (BFF).</summary>
public sealed record ReleasableOrderDto(
    Guid OrderId,
    string OrderNumber,
    string Source,
    string? CustomerName,
    string? CarrierName,
    DateOnly OrderDate,
    int LineCount,
    long Version,
    string StockState);

public sealed record ReleasableOrderPageDto(IReadOnlyList<ReleasableOrderDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>Los totales (<c>QuantityShort</c> incluido) los calcula el servidor: la pantalla no puede saber qué falta sin conocer reservas,
/// reposiciones y estados (BFF). T6 §6.3: <c>QuantityPicked</c> (entregado en empaque) y <c>QuantityInHand</c> (en la mano de un operario) también:
/// la pantalla no sabe qué ubicación es <c>HANDLING</c> ni que el estado del <c>Pick</c> no dice qué hay en la mano. T8 §6.3:
/// <c>CrossDockWaitingSince</c> es desde cuándo espera en empaque lo cruzado (nulo si no espera o no supera el umbral de la bodega), para que la
/// lista y la ficha no tengan que pedir el tablero.</summary>
public sealed record OutboundOrderSummaryDto(
    Guid Id,
    Guid OrderId,
    string OrderNumber,
    string Source,
    string Status,
    Guid WarehouseId,
    string WarehouseName,
    string? CustomerName,
    string? CarrierName,
    int LineCount,
    decimal QuantityRequested,
    decimal QuantityAllocated,
    decimal QuantityAwaiting,
    decimal QuantityShort,
    DateTimeOffset? DueAt,
    string ReleasedVia,
    DateTimeOffset ReleasedAt,
    bool SourceChanged,
    long Version,
    decimal QuantityPicked = 0,
    decimal QuantityInHand = 0,
    decimal QuantityPacked = 0,
    DateTimeOffset? PackedAt = null,
    int HandlingUnitCount = 0,
    bool Partial = false,
    DateTimeOffset? ShippedAt = null,
    DateTimeOffset? CrossDockWaitingSince = null);

public sealed record OutboundOrderPageDto(IReadOnlyList<OutboundOrderSummaryDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>Lo apartado de una línea en una ubicación y lote. <c>Kind</c> dice si está en picking (<c>Pickable</c>), en reserva esperando
/// reposición (<c>Reserve</c>, T5d: una asignación que una línea abierta de un <c>Replenish</c> va a mover; al confirmarse viaja al bin de picking y
/// pasa a <c>Pickable</c>), en la mano de un operario (<c>InHand</c>, en <c>HANDLING</c>, T6) o entregada en una estación de empaque
/// (<c>Picked</c>, T6), dentro de una placa en la estación (<c>Packed</c>, T7) o en una placa en un carril de despacho (<c>Staged</c>, T7), o en el
/// muelle esperando que un <c>CrossDock</c> la lleve a empaque (<c>CrossDock</c>, T8; suma en <c>QuantityAwaiting</c> de la línea). El
/// servidor lo decide: la pantalla no conoce los roles de las
/// ubicaciones ni las placas.</summary>
public sealed record OutboundAllocationDto(
    Guid LocationId, string LocationCode, Guid? LotId, string? LotCode, DateOnly? ExpiresOn, decimal Quantity, string Kind);

/// <summary>T6 §5.11 (BFF): por línea, lo que salió del bin (<c>QuantityTaken</c> = en la mano + entregado), lo que está en la mano
/// (<c>QuantityInHand</c>, filas en <c>HANDLING</c>) y lo entregado en empaque (<c>QuantityPicked</c>). Una decisión sobre el pedido (despacho
/// parcial, empaque, cancelación) se toma por estas cantidades, nunca por el estado de su <c>Pick</c>.</summary>
public sealed record OutboundOrderLineDto(
    Guid Id,
    Guid OrderLineId,
    int Position,
    Guid VariantId,
    string? VariantCode,
    string? ProductName,
    string? BaseUom,
    decimal QuantityRequested,
    decimal QuantityAllocated,
    decimal QuantityAwaiting,
    decimal QuantityShort,
    string LineStatus,
    IReadOnlyList<OutboundAllocationDto> Allocations,
    decimal QuantityTaken = 0,
    decimal QuantityInHand = 0,
    decimal QuantityPicked = 0,
    decimal QuantityPacked = 0,
    decimal QuantityWaived = 0,
    IReadOnlyList<string>? ShippedSerials = null)
{
    /// <summary>Spec serie §7: las series que salieron con el despacho de esta línea, en orden de texto (vacía si la variante no es por serie
    /// o el pedido no se despachó). La consola las muestra (garantías) sin leer los movimientos del pedido. Siempre presente, nunca nula.</summary>
    public IReadOnlyList<string> ShippedSerials { get; init; } = ShippedSerials ?? [];
}

/// <summary>T7 §6.3 (BFF): <c>HandlingUnits</c> son las placas vivas del pedido (no <c>Closed</c>) con su contenido, porque la pantalla de despacho
/// las dibuja y las verifica sin pedir cada placa; tras el despacho van vacías (se cerraron). <c>Partial</c> dice que el supervisor aceptó
/// despachar con menos (<c>accept-short</c>) y cada línea trae lo renunciado en <c>QuantityWaived</c>.
/// Totales del pedido (spec 2026-12-02, BFF): la pantalla no puede sumarlos sin cargar todas las líneas ni saber que lo cancelado no cuenta ni qué
/// ubicación es <c>HANDLING</c>. Cada uno es la suma de las líneas no canceladas y vale 0 en un pedido cancelado. <c>QuantityTaken</c> =
/// <c>QuantityInHand</c> + <c>QuantityPicked</c> (lo que ya salió hacia empaque; incluye lo cruzado). <c>QuantityPicked</c> es «en empaque»,
/// acumulado: no baja al empacar ni al despachar. <c>QuantityPacked</c> es lo que quedó en placas al terminar el empaque (0 mientras se empaca).
/// <c>QuantityWaived</c> es lo renunciado con <c>accept-short</c>: con él, pedido = asignado + en espera + faltante + renunciado. No se suman entre
/// sí y mezclan unidades base (sirven para comparar el avance contra lo pedido, no como cantidad física). <c>HandlingUnitCount</c>: las placas no
/// cerradas del pedido; despachado, con cuántas salió (placas distintas de sus reservas consumidas); la lista usa la misma regla. 0 es un valor
/// real, nunca nulo.</summary>
public sealed record OutboundOrderDto(
    Guid Id,
    Guid OrderId,
    string OrderNumber,
    string Source,
    string Status,
    Guid WarehouseId,
    string WarehouseName,
    string? CustomerName,
    string? CarrierName,
    int LineCount,
    decimal QuantityRequested,
    decimal QuantityAllocated,
    decimal QuantityAwaiting,
    decimal QuantityShort,
    DateTimeOffset? DueAt,
    string ReleasedVia,
    DateTimeOffset ReleasedAt,
    bool SourceChanged,
    long Version,
    string? CancelReason,
    IReadOnlyList<string> AllowedActions,
    IReadOnlyList<OutboundOrderLineDto> Lines,
    DateTimeOffset? PackedAt = null,
    Guid? PackedBy = null,
    string? PackedByName = null,
    DateTimeOffset? ShippedAt = null,
    Guid? ShippedBy = null,
    string? ShippedByName = null,
    string? TrackingNumber = null,
    bool Partial = false,
    IReadOnlyList<HandlingUnitDto>? HandlingUnits = null,
    DateTimeOffset? CrossDockWaitingSince = null,
    decimal QuantityTaken = 0,
    decimal QuantityInHand = 0,
    decimal QuantityPicked = 0,
    decimal QuantityPacked = 0,
    decimal QuantityWaived = 0,
    int HandlingUnitCount = 0);

/// <summary>422 <c>wms.outbound.order_not_releasable</c>: el pedido no está <c>Open</c> y <c>NotPrepared</c>.</summary>
public sealed class OutboundOrderNotReleasableException(string status, string fulfillmentStatus)
    : DomainException(WmsErrorCodes.OutboundOrderNotReleasable, "El pedido no se puede liberar: tiene que estar abierto y sin preparar."),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } = new Dictionary<string, object?>
    {
        ["status"] = status,
        ["fulfillmentStatus"] = fulfillmentStatus,
    };
}

/// <summary>422 <c>wms.outbound.stock_state_invalid</c>: la fila del inventario básico no está <c>Reserved</c>.</summary>
public sealed class OutboundStockStateInvalidException(string state)
    : DomainException(
        WmsErrorCodes.OutboundStockStateInvalid,
        "El inventario del pedido no está reservado: no se puede liberar a la bodega."),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } = new Dictionary<string, object?> { ["state"] = state };
}

/// <summary>409 <c>wms.outbound.already_released</c>: ya hay un pedido de salida no cancelado de ese pedido.</summary>
public sealed class OutboundAlreadyReleasedException(Guid outboundOrderId)
    : ResourceConflictException(WmsErrorCodes.OutboundAlreadyReleased, "El pedido ya se liberó a la bodega."),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } = new Dictionary<string, object?>
    {
        ["outboundOrderId"] = outboundOrderId,
    };
}
