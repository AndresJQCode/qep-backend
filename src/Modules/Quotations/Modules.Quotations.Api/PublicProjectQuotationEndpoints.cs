using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Modules.Quotations.Application;

namespace Modules.Quotations.Api;

/// <summary>
/// La página pública del cliente de una cotización de proyecto (spec 2026-12-15 de envío, D-6): rutas anónimas que la SPA llama desde
/// <c>{App}/cotizacion/{slug}#token=…</c>. Sin sesión: el tenant sale del slug y ningún handler del grupo lee el contexto de ejecución
/// ni la cookie. <b>Con</b> la defensa CSRF puesta: la página vive en la SPA y manda <c>X-Qep-Client</c> como el resto de la API
/// (no hay excepción por prefijo, a diferencia de Soporte, cuya página es otro sitio), y tampoco tiene política CORS propia: la de la
/// SPA ya cubre su origen. El token viaja en el cuerpo, nunca en la ruta. Tope del cuerpo de 16 KB, limitador por IP del visitante y
/// <c>Cache-Control: no-store</c> en toda respuesta (lo pone <c>BuyerNoStoreMiddleware</c>, antes del limitador, así que cubre el 404, el
/// 409 y el 429). El prefijo vive también en Bootstrapper (<c>ProjectPublicPaths.Prefix</c>): una prueba lo ata a
/// <see cref="GroupPattern"/>.
/// </summary>
public static class PublicProjectQuotationEndpoints
{
    /// <summary>El patrón del grupo. Bootstrapper duplica el prefijo (<c>ProjectPublicPaths.Prefix</c>): <c>ProjectPublicPathsTests</c> los
    /// ata.</summary>
    public const string GroupPattern = "/api/v1/public/projects/{tenantSlug}";

    /// <summary>Todo cuerpo cabe de sobra: el token son 43 caracteres, las fases unas docenas de ids y el texto del cliente, a lo sumo
    /// 2000 caracteres (12 KB si viajan escapados como <c>\uXXXX</c>).</summary>
    private const long MaxRequestBodyBytes = 16_384;

    /// <param name="lookupPolicy">Consultar: 30 por minuto por IP del visitante.</param>
    /// <param name="respondPolicy">Aprobar, pedir cambios y rechazar: 10 por minuto por IP del visitante, entre las tres.</param>
    /// <param name="previewPolicy">Vista previa del total: 60 por minuto por IP del visitante (la página la llama en cada casilla).</param>
    public static IEndpointRouteBuilder MapPublicProjectQuotationEndpoints(
        this IEndpointRouteBuilder endpoints, string lookupPolicy, string respondPolicy, string previewPolicy)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(lookupPolicy);
        ArgumentException.ThrowIfNullOrWhiteSpace(respondPolicy);
        ArgumentException.ThrowIfNullOrWhiteSpace(previewPolicy);

        var group = endpoints
            .MapGroup(GroupPattern)
            .WithTags("Projects public")
            .AllowAnonymous()
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBodyBytes));

        group.MapPost("/quotation/lookup", LookupAsync)
            .RequireRateLimiting(lookupPolicy)
            .Accepts<PublicProjectLookupRequest>("application/json")
            .Produces<PublicProjectQuotationDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        group.MapPost("/quotation/approve", ApproveAsync)
            .RequireRateLimiting(respondPolicy)
            .Accepts<PublicProjectApproveRequest>("application/json")
            .Produces<PublicProjectQuotationDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        group.MapPost("/quotation/request-changes", RequestChangesAsync)
            .RequireRateLimiting(respondPolicy)
            .Accepts<PublicProjectChangesRequest>("application/json")
            .Produces<PublicProjectQuotationDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        group.MapPost("/quotation/reject", RejectAsync)
            .RequireRateLimiting(respondPolicy)
            .Accepts<PublicProjectRejectRequest>("application/json")
            .Produces<PublicProjectQuotationDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        group.MapPost("/quotation/preview", PreviewAsync)
            .RequireRateLimiting(previewPolicy)
            .Accepts<PublicProjectApproveRequest>("application/json")
            .Produces<PublicProjectQuotationPreviewDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        return endpoints;
    }

    // El token va en el cuerpo, nunca en la ruta (no queda en los logs de acceso).
    private static async Task<IResult> LookupAsync(
        string tenantSlug, PublicProjectLookupRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(
            new LookupPublicProjectQuotationQuery(tenantSlug, request.Token), cancellationToken));

    private static async Task<IResult> PreviewAsync(
        string tenantSlug, PublicProjectApproveRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(
            new PreviewPublicProjectQuotationQuery(tenantSlug, request.Token, request.AcceptedOptionalPhaseIds), cancellationToken));

    private static async Task<IResult> RequestChangesAsync(
        string tenantSlug, PublicProjectChangesRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new RequestPublicProjectQuotationChangesCommand(tenantSlug, request.Token, request.Comment), cancellationToken));

    private static async Task<IResult> RejectAsync(
        string tenantSlug, PublicProjectRejectRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new RejectPublicProjectQuotationCommand(tenantSlug, request.Token, request.Reason), cancellationToken));

    private static async Task<IResult> ApproveAsync(
        string tenantSlug, PublicProjectApproveRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new ApprovePublicProjectQuotationCommand(tenantSlug, request.Token, request.AcceptedOptionalPhaseIds), cancellationToken));
}
