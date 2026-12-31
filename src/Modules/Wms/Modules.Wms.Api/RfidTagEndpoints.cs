using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Wms.Application;

namespace Modules.Wms.Api;

/// <summary>El registro de etiquetas RFID (spec 967): la app de bodega las asocia a un producto y las consulta. Cuelga del grupo
/// <c>/wms</c> de <see cref="WmsEndpoints"/>.</summary>
internal static class RfidTagEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        // POST y sin Idempotency-Key: no escribe; 500 EPC no caben en una URL.
        group.MapPost("/rfid-tags/lookup", LookupAsync)
            .RequireAuthorization(WmsPermissions.DocumentRead)
            .Accepts<LookupRfidTagsRequest>("application/json")
            .Produces<RfidTagLookupDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/rfid-tags", AssignAsync)
            .RequireIdempotencyKey()
            .RequireAuthorization(WmsPermissions.ReceiptPerform)
            .Accepts<AssignRfidTagsRequest>("application/json")
            .Produces<RfidTagAssignmentDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);
    }

    private static async Task<IResult> LookupAsync(
        Guid tenantId, LookupRfidTagsRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(LookupRfidTagsQuery.From(tenantId, request), cancellationToken));

    private static async Task<IResult> AssignAsync(
        Guid tenantId, AssignRfidTagsRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(AssignRfidTagsCommand.From(tenantId, request), cancellationToken));
}
