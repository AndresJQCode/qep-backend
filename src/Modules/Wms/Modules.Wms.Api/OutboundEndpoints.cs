using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Wms.Application;

namespace Modules.Wms.Api;

/// <summary>Pedidos de salida (spec T5 §7). Liberar, asignar, cancelar y la lista «por preparar» usan <c>wms.outbound.manage</c>; leer,
/// <c>wms.document.read</c>. Cada handler revalida tenant y permiso: otro tenant es 403, nunca 404. Las reglas por fuente
/// (<c>/outbound-rules</c>, T5c) también piden <c>wms.outbound.manage</c>.</summary>
internal static class OutboundEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapGet("/outbound-rules", ListRulesAsync)
            .RequireAuthorization(WmsPermissions.OutboundManage)
            .Produces<OutboundRuleListDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPut("/outbound-rules/{source}", UpdateRuleAsync)
            .RequireAuthorization(WmsPermissions.OutboundManage)
            .Accepts<UpdateOutboundRuleRequest>("application/json")
            .Produces<OutboundRuleDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/outbound-orders/releasable", ListReleasableAsync)
            .RequireAuthorization(WmsPermissions.OutboundManage)
            .Produces<ReleasableOrderPageDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/outbound-orders", ReleaseAsync)
            .RequireIdempotencyKey()
            .RequireAuthorization(WmsPermissions.OutboundManage)
            .Accepts<ReleaseOutboundOrderRequest>("application/json")
            .Produces<OutboundOrderDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapGet("/outbound-orders", ListAsync)
            .RequireAuthorization(WmsPermissions.DocumentRead)
            .Produces<OutboundOrderPageDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/outbound-orders/{id:guid}", GetAsync)
            .RequireAuthorization(WmsPermissions.DocumentRead)
            .Produces<OutboundOrderDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/outbound-orders/{id:guid}/allocate", AllocateAsync)
            .RequireAuthorization(WmsPermissions.OutboundManage)
            .Accepts<OutboundOrderVersionRequest>("application/json")
            .Produces<OutboundOrderDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // T7 §5.8: SK, la clave sale de la versión del cuerpo (outbound-order:{id}:dispatch:{version}).
        group.MapPost("/outbound-orders/{id:guid}/dispatch", DispatchAsync)
            .UseServerIdempotencyKey("outbound-order", "dispatch")
            .RequireAuthorization(WmsPermissions.ShipmentDispatch)
            .Accepts<DispatchOutboundOrderRequest>("application/json")
            .Produces<OutboundOrderDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // T7 §5.9: aceptar el faltante y seguir con lo que hay (sólo con el despacho parcial encendido).
        group.MapPost("/outbound-orders/{id:guid}/accept-short", AcceptShortAsync)
            .RequireAuthorization(WmsPermissions.OutboundManage)
            .Accepts<AcceptShortOutboundOrderRequest>("application/json")
            .Produces<OutboundOrderDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/outbound-orders/{id:guid}/cancel", CancelAsync)
            .RequireAuthorization(WmsPermissions.OutboundManage)
            .Accepts<CancelOutboundOrderRequest>("application/json")
            .Produces<OutboundOrderDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<IResult> ListRulesAsync(Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListOutboundRulesQuery(tenantId), cancellationToken));

    private static async Task<IResult> UpdateRuleAsync(
        Guid tenantId, string source, UpdateOutboundRuleRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(UpdateOutboundRuleCommand.From(tenantId, source, request), cancellationToken));

    private static async Task<IResult> ListReleasableAsync(
        Guid tenantId, string? search, int? page, int? pageSize, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(
            new ListReleasableOrdersQuery(tenantId, search, page ?? 1, pageSize ?? WmsPaging.DefaultPageSize), cancellationToken));

    private static async Task<IResult> ReleaseAsync(
        Guid tenantId, ReleaseOutboundOrderRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var dto = await dispatcher.SendAsync(ReleaseOutboundOrderCommand.From(tenantId, request), cancellationToken);
        return Results.Created($"/api/v1/tenants/{tenantId}/wms/outbound-orders/{dto.Id}", dto);
    }

    private static async Task<IResult> ListAsync(
        Guid tenantId,
        Guid? warehouseId,
        string? status,
        string? source,
        string? search,
        int? page,
        int? pageSize,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(
            new ListOutboundOrdersQuery(tenantId, warehouseId, status, source, search, page ?? 1, pageSize ?? WmsPaging.DefaultPageSize),
            cancellationToken));

    private static async Task<IResult> GetAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetOutboundOrderQuery(tenantId, id), cancellationToken));

    private static async Task<IResult> AllocateAsync(
        Guid tenantId, Guid id, OutboundOrderVersionRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new AllocateOutboundOrderCommand(tenantId, id, request.Version), cancellationToken));

    private static async Task<IResult> DispatchAsync(
        Guid tenantId, Guid id, DispatchOutboundOrderRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(DispatchOutboundOrderCommand.From(tenantId, id, request), cancellationToken));

    private static async Task<IResult> AcceptShortAsync(
        Guid tenantId, Guid id, AcceptShortOutboundOrderRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(AcceptShortOutboundOrderCommand.From(tenantId, id, request), cancellationToken));

    private static async Task<IResult> CancelAsync(
        Guid tenantId, Guid id, CancelOutboundOrderRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(CancelOutboundOrderCommand.From(tenantId, id, request), cancellationToken));
}
