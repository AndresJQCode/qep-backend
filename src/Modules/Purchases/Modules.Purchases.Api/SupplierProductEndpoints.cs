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
    private const string Resource = "supplier product";
    private const string IfMatchRequired = $"A valid If-Match header containing the loaded {Resource} version is required.";

    private static long RequireVersion(HttpContext httpContext) =>
        IfMatchPrecondition.RequireVersion(httpContext.Request.Headers.IfMatch, IfMatchZero.Rejected, IfMatchRequired);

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

        // Tarjeta 615: editar, preferir y quitar un vínculo. Las tres con If-Match (428 sin él, 412 con una versión vieja); el 404 es del
        // vínculo (un pendiente o huérfano no pertenece a ningún producto). PUT y preferred devuelven toda la lista del producto.
        var supplierProducts = endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/purchases/supplier-products")
            .WithTags("Purchases");

        supplierProducts.MapPut("/{id:guid}", UpdateAsync)
            .RequireAuthorization(PurchasesPermissions.OrderManage)
            .Accepts<UpdateSupplierProductRequest>("application/json")
            .Produces<ProductSuppliersDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        supplierProducts.MapPut("/{id:guid}/preferred", SetPreferredAsync)
            .RequireAuthorization(PurchasesPermissions.OrderManage)
            .Produces<ProductSuppliersDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        supplierProducts.MapDelete("/{id:guid}", DeleteAsync)
            .RequireAuthorization(PurchasesPermissions.OrderManage)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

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

        // Tarjeta 617: quién más vende un producto propio y a qué costo, para comparar al armar una orden (por eso exige gestionar y no
        // sólo leer). 404 catalog.product.not_found si la variante no es del tenant; sin proveedores es 200 con items: [].
        endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/purchases/variants")
            .WithTags("Purchases")
            .MapGet("/{variantId:guid}/offers", ListVariantOffersAsync)
            .RequireAuthorization(PurchasesPermissions.OrderManage)
            .Produces<VariantOffersDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return endpoints;
    }

    private static async Task<IResult> ListVariantOffersAsync(
        Guid tenantId, Guid variantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListVariantOffersQuery(tenantId, variantId), cancellationToken));

    private static async Task<IResult> UpdateAsync(
        Guid tenantId,
        Guid id,
        UpdateSupplierProductRequest request,
        HttpContext httpContext,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var version = RequireVersion(httpContext);
        return Results.Ok(await dispatcher.SendAsync(
            new UpdateSupplierProductCommand(tenantId, id, version, request.SupplierCode, request.UnitCost, request.Currency),
            cancellationToken));
    }

    private static async Task<IResult> SetPreferredAsync(
        Guid tenantId, Guid id, HttpContext httpContext, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var version = RequireVersion(httpContext);
        return Results.Ok(await dispatcher.SendAsync(
            new SetPreferredSupplierProductCommand(tenantId, id, version), cancellationToken));
    }

    private static async Task<IResult> DeleteAsync(
        Guid tenantId, Guid id, HttpContext httpContext, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var version = RequireVersion(httpContext);
        await dispatcher.SendAsync(new DeleteSupplierProductCommand(tenantId, id, version), cancellationToken);
        return Results.NoContent();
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
