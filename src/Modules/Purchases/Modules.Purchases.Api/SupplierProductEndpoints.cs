using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.Api;

/// <summary>
/// Tarjeta 611: los productos del proveedor, el vínculo entre un producto propio y el que vende un proveedor. Tenant en la ruta y
/// <c>purchases.order.manage</c> en la política; el handler revalida el tenant y el permiso (403, nunca 404). Los 404 y 422 del
/// proveedor y del producto del mayorista son los del catálogo del mayorista.
/// </summary>
public static class SupplierProductEndpoints
{
    public static IEndpointRouteBuilder MapSupplierProductEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Los productos propios que se pueden elegir para un producto del mayorista, y el código sugerido si se crea uno nuevo.
        endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/purchases/suppliers")
            .WithTags("Purchases")
            .MapGet("/{supplierId:guid}/link-candidates", ListLinkCandidatesAsync)
            .RequireAuthorization(PurchasesPermissions.OrderManage)
            .Produces<LinkCandidatesDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // El alta: con un producto propio (variantId) o con uno nuevo que se crea cuando el mayorista confirme (newProduct). 201 sin
        // Location: no hay GET del recurso, el vínculo se lee en el catálogo del mayorista. 409 si ya está vinculado (con su ownProduct)
        // o si el código propio está en uso.
        endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/purchases/supplier-products")
            .WithTags("Purchases")
            .MapPost("/", LinkAsync)
            .RequireAuthorization(PurchasesPermissions.OrderManage)
            .Accepts<LinkSupplierProductRequest>("application/json")
            .Produces<SupplierProductDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Tarjeta 615: los proveedores de un producto propio. Lo lee quien ve órdenes; 404 si el producto no es del tenant. El costo de
        // un mayorista viaja nulo (no falla) si ocultó los precios o la relación no está activa.
        endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/purchases/products")
            .WithTags("Purchases")
            .MapGet("/{productId:guid}/suppliers", ListProductSuppliersAsync)
            .RequireAuthorization(PurchasesPermissions.OrderRead)
            .Produces<ProductSuppliersDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return endpoints;
    }

    private static async Task<IResult> ListProductSuppliersAsync(
        Guid tenantId, Guid productId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListProductSuppliersQuery(tenantId, productId), cancellationToken));

    private static async Task<IResult> LinkAsync(
        Guid tenantId, LinkSupplierProductRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Json(
            await dispatcher.SendAsync(LinkSupplierProductCommand.From(tenantId, request), cancellationToken),
            statusCode: StatusCodes.Status201Created);

    private static async Task<IResult> ListLinkCandidatesAsync(
        Guid tenantId,
        Guid supplierId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken,
        Guid? supplierVariantId = null,
        string? search = null) =>
        // Sin supplierVariantId el producto no existe para el mayorista: Guid.Empty cae en 422 wholesale.product.not_visible.
        Results.Ok(await dispatcher.QueryAsync(
            new ListLinkCandidatesQuery(tenantId, supplierId, supplierVariantId ?? Guid.Empty, search), cancellationToken));
}
