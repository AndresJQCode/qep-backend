using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.Api;

/// <summary>
/// Tarjeta 619: revisar y separar los productos que las compras anteriores emparejaron sólo por código. Tenant en la ruta; la lista
/// pide <c>purchases.order.read</c> y resolver (<c>confirm</c>, <c>split</c>) <c>purchases.order.manage</c> en la política, y el
/// handler revalida el tenant y el permiso (403, nunca 404). Resolver no lleva <c>If-Match</c>: no hay un recurso que versionar y el
/// 409 <c>purchases.product_review.resolved</c> cumple ese papel.
/// </summary>
public static class ProductReviewEndpoints
{
    public static IEndpointRouteBuilder MapProductReviewEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var reviews = endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/purchases/product-reviews")
            .WithTags("Purchases");

        // Los productos por revisar con sus orígenes, paginados. El total cuenta todos los pendientes, no sólo los de la página.
        reviews.MapGet("/", ListAsync)
            .RequireAuthorization(PurchasesPermissions.OrderRead)
            .Produces<ProductReviewsResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // «Son el mismo producto»: vincula todos los orígenes con el producto revisado. 204; el producto sale de la lista.
        reviews.MapPost("/{variantId:guid}/confirm", ConfirmAsync)
            .RequireAuthorization(PurchasesPermissions.OrderManage)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // «Son distintos»: cada origen nombrado va a su producto (existente o nuevo) en un solo guardado; lo que no se nombra se queda.
        // 204. 422 con `errors["moves[i]…"]`; 409 si ya está resuelto o el código del producto nuevo está en uso.
        reviews.MapPost("/{variantId:guid}/split", SplitAsync)
            .RequireAuthorization(PurchasesPermissions.OrderManage)
            .Accepts<SplitProductReviewRequest>("application/json")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        return endpoints;
    }

    private static async Task<IResult> SplitAsync(
        Guid tenantId,
        Guid variantId,
        SplitProductReviewRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        await dispatcher.SendAsync(SplitProductReviewCommand.From(tenantId, variantId, request), cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> ConfirmAsync(
        Guid tenantId, Guid variantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        await dispatcher.SendAsync(new ConfirmProductReviewCommand(tenantId, variantId), cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> ListAsync(
        Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken, int page = 1, int pageSize = 50) =>
        Results.Ok(await dispatcher.QueryAsync(new ListProductReviewsQuery(tenantId, page, pageSize), cancellationToken));
}
