using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Modules.Wms.Application;

namespace Modules.Wms.Api;

/// <summary>El registro de etiquetas RFID (spec 967): la app de bodega las asocia a un producto y las consulta. Cuelga del grupo
/// <c>/wms</c> de <see cref="WmsEndpoints"/>.</summary>
internal static class RfidTagEndpoints
{
    // El lote válido más grande (500 EPC de 124 caracteres) pesa unos 64 KB.
    private const long TagsBodyMaxBytes = 128 * 1024;

    public static void Map(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        // POST y sin Idempotency-Key: no escribe; 500 EPC no caben en una URL.
        group.MapPost("/rfid-tags/lookup", LookupAsync)
            .RequireAuthorization(WmsPermissions.DocumentRead)
            .Accepts<LookupRfidTagsRequest>("application/json")
            .Produces<RfidTagLookupDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithMetadata(new RequestSizeLimitAttribute(TagsBodyMaxBytes));

        group.MapPost("/rfid-tags", AssignAsync)
            .RequireIdempotencyKey()
            .RequireAuthorization(WmsPermissions.ReceiptPerform)
            .Accepts<AssignRfidTagsRequest>("application/json")
            .Produces<RfidTagAssignmentDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .WithMetadata(new RequestSizeLimitAttribute(TagsBodyMaxBytes));
    }

    private static async Task<IResult> LookupAsync(
        Guid tenantId, LookupRfidTagsRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(LookupRfidTagsQuery.From(tenantId, request), cancellationToken));

    private static async Task<IResult> AssignAsync(
        Guid tenantId, AssignRfidTagsRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(AssignRfidTagsCommand.From(tenantId, request), cancellationToken));
}
