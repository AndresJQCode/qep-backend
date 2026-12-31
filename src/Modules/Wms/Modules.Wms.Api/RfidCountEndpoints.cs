using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Modules.Wms.Application;

namespace Modules.Wms.Api;

/// <summary>El conteo por RFID de una estantería (tarjeta 974): la app de bodega compara lo que leyó y lo envía. Cuelga del grupo
/// <c>/wms</c> de <see cref="WmsEndpoints"/>.</summary>
internal static class RfidCountEndpoints
{
    // El envío válido más grande (2.000 EPC de 124 caracteres, 500 cantidades y 500 «placements») pesa unos 360 KB.
    private const long CountBodyMaxBytes = 512 * 1024;

    public static void Map(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        var counts = group.MapGroup("/warehouses/{warehouseId:guid}");

        // POST y sin Idempotency-Key: no escribe; 2.000 EPC no caben en una URL.
        counts.MapPost("/rfid-counts/preview", PreviewAsync)
            .RequireAuthorization(WmsPermissions.CountPerform)
            .Accepts<PreviewRfidCountRequest>("application/json")
            .Produces<RfidCountPreviewDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithMetadata(new RequestSizeLimitAttribute(CountBodyMaxBytes));

        counts.MapPost("/rfid-counts", SubmitAsync)
            .RequireIdempotencyKey()
            .RequireAuthorization(WmsPermissions.CountPerform)
            .Accepts<SubmitRfidCountRequest>("application/json")
            .Produces<RfidCountDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .WithMetadata(new RequestSizeLimitAttribute(CountBodyMaxBytes));
    }

    private static async Task<IResult> PreviewAsync(
        Guid tenantId,
        Guid warehouseId,
        PreviewRfidCountRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(PreviewRfidCountQuery.From(tenantId, warehouseId, request), cancellationToken));

    private static async Task<IResult> SubmitAsync(
        Guid tenantId,
        Guid warehouseId,
        SubmitRfidCountRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(SubmitRfidCountCommand.From(tenantId, warehouseId, request), cancellationToken));
}
