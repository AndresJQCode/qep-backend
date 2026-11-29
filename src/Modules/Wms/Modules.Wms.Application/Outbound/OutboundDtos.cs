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
/// reposiciones y estados (BFF).</summary>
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
    long Version);

public sealed record OutboundOrderPageDto(IReadOnlyList<OutboundOrderSummaryDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>Lo apartado de una línea en una ubicación y lote. <c>Kind</c> dice si está en picking (<c>Pickable</c>) o en reserva esperando
/// reposición (<c>Reserve</c>, T5d): una asignación que una línea abierta de un <c>Replenish</c> va a mover. Al confirmarse viaja al bin de picking y pasa a
/// <c>Pickable</c>.</summary>
public sealed record OutboundAllocationDto(
    Guid LocationId, string LocationCode, Guid? LotId, string? LotCode, DateOnly? ExpiresOn, decimal Quantity, string Kind);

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
    IReadOnlyList<OutboundAllocationDto> Allocations);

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
    IReadOnlyList<OutboundOrderLineDto> Lines);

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
