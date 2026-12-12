using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Wms.Application;

namespace Modules.Wms.Api;

/// <summary>Las placas (spec T7 §6.1). Leer exige ver documentos; imprimir la etiqueta, empacar.</summary>
internal static class HandlingUnitEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/handling-units/by-code", ByCodeAsync)
            .RequireAuthorization(WmsPermissions.DocumentRead)
            .Produces<HandlingUnitDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/handling-units/{id:guid}", GetAsync)
            .RequireAuthorization(WmsPermissions.DocumentRead)
            .Produces<HandlingUnitDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/handling-units/labels", LabelsAsync)
            .RequireAuthorization(WmsPermissions.PackPerform)
            .Accepts<HandlingUnitLabelsRequest>("application/json")
            .Produces(StatusCodes.Status200OK, contentType: "application/pdf")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            // `qcode-pdf` caído, rechazado o sin respuesta: `wms.label.render_failed` (UpstreamServiceException).
            .ProducesProblem(StatusCodes.Status502BadGateway);
    }

    private static async Task<IResult> GetAsync(Guid tenantId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetHandlingUnitQuery(tenantId, id), cancellationToken));

    private static async Task<IResult> ByCodeAsync(Guid tenantId, string? code, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new FindHandlingUnitByCodeQuery(tenantId, code ?? string.Empty), cancellationToken));

    private static async Task<IResult> LabelsAsync(
        Guid tenantId, HandlingUnitLabelsRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var pdf = await dispatcher.SendAsync(RenderHandlingUnitLabelsCommand.From(tenantId, request), cancellationToken);
        return Results.File(pdf.Content, "application/pdf", pdf.FileName);
    }
}
