using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Modules.Projects.Application;

namespace Modules.Projects.Api;

/// <summary>
/// La página pública de la prefactura (spec 2026-12-23, tarjeta 662): rutas anónimas que la SPA llama desde <c>{App}/prefactura/{slug}#token=…</c>.
/// Sin sesión: el tenant sale del slug y ningún handler del grupo lee el contexto de ejecución ni la cookie. <b>Con</b> la defensa CSRF puesta
/// (la página manda <c>X-Qep-Client</c>). El token viaja en el cuerpo, nunca en la ruta. Tope del cuerpo de 16 KB, limitador por IP del visitante
/// y <c>Cache-Control: no-store</c> en toda respuesta: el grupo cuelga de <c>/api/v1/public/projects/</c> (<c>ProjectPublicPaths.Prefix</c>),
/// que ya trae el <c>no-store</c>, el <c>Retry-After</c> del 429 y el log de fallas.
/// </summary>
public static class PublicProjectPreInvoiceEndpoints
{
    /// <summary>El patrón del grupo. <c>ProjectPublicPathsTests</c> lo ata al prefijo que duplica Bootstrapper.</summary>
    public const string GroupPattern = "/api/v1/public/projects/{tenantSlug}/pre-invoice";

    private const long MaxRequestBodyBytes = 16_384;

    /// <param name="lookupPolicy">Consultar: 30 por minuto por IP del visitante.</param>
    /// <param name="respondPolicy">Aceptar y pedir cambios comparten cupo: 10 por minuto por IP del visitante.</param>
    public static IEndpointRouteBuilder MapPublicProjectPreInvoiceEndpoints(
        this IEndpointRouteBuilder endpoints, string lookupPolicy, string respondPolicy)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(lookupPolicy);
        ArgumentException.ThrowIfNullOrWhiteSpace(respondPolicy);

        var group = endpoints
            .MapGroup(GroupPattern)
            .WithTags("Projects public")
            .AllowAnonymous()
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBodyBytes));

        group.MapPost("/lookup", LookupAsync)
            .RequireRateLimiting(lookupPolicy)
            .Accepts<PublicProjectPreInvoiceRequest>("application/json")
            .Produces<PublicProjectPreInvoiceDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        group.MapPost("/accept", AcceptAsync)
            .RequireRateLimiting(respondPolicy)
            .Accepts<PublicProjectPreInvoiceRequest>("application/json")
            .Produces<PublicProjectPreInvoiceDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        group.MapPost("/request-changes", RequestChangesAsync)
            .RequireRateLimiting(respondPolicy)
            .Accepts<PublicProjectPreInvoiceChangesRequest>("application/json")
            .Produces<PublicProjectPreInvoiceDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        return endpoints;
    }

    // El token va en el cuerpo, nunca en la ruta (no queda en los logs de acceso).
    private static async Task<IResult> LookupAsync(
        string tenantSlug, PublicProjectPreInvoiceRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(
            new LookupPublicProjectPreInvoiceQuery(tenantSlug, request.Token), cancellationToken));

    private static async Task<IResult> AcceptAsync(
        string tenantSlug, PublicProjectPreInvoiceRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new AcceptPublicProjectPreInvoiceCommand(tenantSlug, request.Token), cancellationToken));

    private static async Task<IResult> RequestChangesAsync(
        string tenantSlug, PublicProjectPreInvoiceChangesRequest request, IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new RequestPublicProjectPreInvoiceChangesCommand(tenantSlug, request.Token, request.Comment), cancellationToken));
}
