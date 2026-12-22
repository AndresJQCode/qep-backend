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

        return endpoints;
    }

    private static async Task<IResult> ListAsync(
        Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken, int page = 1, int pageSize = 50) =>
        Results.Ok(await dispatcher.QueryAsync(new ListProductReviewsQuery(tenantId, page, pageSize), cancellationToken));
}
