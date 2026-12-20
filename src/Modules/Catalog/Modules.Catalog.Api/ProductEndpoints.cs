using BuildingBlocks.Application;
using BuildingBlocks.Domain.Catalog;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Catalog.Application;

namespace Modules.Catalog.Api;

public static class ProductEndpoints
{
    private const string IfMatchRequired = "A valid If-Match header containing the loaded product version is required.";

    private static long RequireVersion(HttpContext httpContext) =>
        IfMatchPrecondition.RequireVersion(httpContext.Request.Headers.IfMatch, IfMatchZero.Rejected, IfMatchRequired);

    public static IEndpointRouteBuilder MapCatalogEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/catalog")
            .WithTags("Catalog");

        // Spec D10. Under the catalogue because it is catalogue data. /auth/me already carries it for
        // every member; this route is for screens that refresh it after saving a product.
        group.MapGet("/currencies-in-use", GetCurrenciesInUseAsync)
            .RequireAuthorization(CatalogPermissions.ProductRead)
            .Produces<IReadOnlyList<string>>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/products", ListProductsAsync)
            .RequireAuthorization(CatalogPermissions.ProductRead)
            .Produces<ProductsResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // POST y no GET aunque no lleve cuerpo: tiene efecto (sube un archivo, manda un
        // correo), asi que no es cacheable ni repetible sin consecuencias. Los filtros viajan
        // por query string igual que en el listado.
        group.MapPost("/products/export", ExportProductsAsync)
            .RequireAuthorization(CatalogPermissions.ProductRead)
            .Produces<ProductExportResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Tarjeta 549: importar productos desde Excel, en tres pasos como Empleados y Contratos de servicio: se baja la plantilla, se
        // sube el archivo y se pide una vista previa que no escribe nada, y se confirma reenviando el mismo archivo (todo o nada). Las tres
        // con catalog.product.manage, también la plantilla: quien la baja es quien va a subirla. Antiforgery apagado como en los demás
        // importadores: el CSRF lo frena X-Qep-Client, no el token de formulario.
        group.MapGet("/products/import/template", GetProductImportTemplateAsync)
            .RequireAuthorization(CatalogPermissions.ProductManage)
            .Produces(StatusCodes.Status200OK, contentType: ExcelContentType)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/products/import/preview", PreviewProductImportAsync)
            .RequireAuthorization(CatalogPermissions.ProductManage)
            .Produces<ProductImportPreviewDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .DisableAntiforgery();

        group.MapPost("/products/import", ImportProductsAsync)
            .RequireAuthorization(CatalogPermissions.ProductManage)
            .Produces<ProductImportResultDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .DisableAntiforgery();

        // Tarjeta JOCs7vNS: el formulario avisa mientras se escribe si el código o el código de barras ya es de otro
        // producto. ProductManage y no ProductRead: es ayuda de quien crea o edita, no una búsqueda del catálogo.
        group.MapGet("/products/identifier-availability", GetIdentifierAvailabilityAsync)
            .RequireAuthorization(CatalogPermissions.ProductManage)
            .Produces<ProductIdentifierAvailabilityDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/products/{productId:guid}", GetProductAsync)
            .RequireAuthorization(CatalogPermissions.ProductRead)
            .Produces<ProductResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/products", CreateProductAsync)
            .RequireAuthorization(CatalogPermissions.ProductManage)
            .Accepts<CreateProductRequest>("application/json")
            .Produces<ProductResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPut("/products/{productId:guid}", UpdateProductAsync)
            .RequireAuthorization(CatalogPermissions.ProductManage)
            .Accepts<UpdateProductRequest>("application/json")
            .Produces<ProductResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Borrar es permanente aunque lo usen cotizaciones, pedidos o POS (modelo Shopify, spec 2026-11-08 D-5): las líneas
        // que lo vendieron se quedan con su código y su nombre congelados. El uso en WMS sí lo bloquea (spec 2026-12-11):
        // 409 catalog.product.in_use si alguna variante, activa o no, tiene kárdex, saldos, lotes, ajustes abiertos, tareas,
        // novedades o salidas vivas; la salida que la pantalla ofrece es desactivar el producto. En cambio, deletedVariantIds del PUT sigue
        // desactivando la variante usada en vez de borrarla; la diferencia es deliberada (decisión del owner 6). La
        // versión va en If-Match, como en las categorías: un DELETE no lleva cuerpo.
        group.MapDelete("/products/{productId:guid}", DeleteProductAsync)
            .RequireAuthorization(CatalogPermissions.ProductManage)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        // Un recurso propio y no un PUT por destino: la operación es "copiar estas escalas a
        // estas variantes", y partirla en N escrituras deja al cliente orquestando una
        // transacción que no puede cerrar. Bajo /products y no bajo la variante origen porque
        // escribe en los destinos, que son varios y de varios productos — el origen es un dato
        // del cuerpo (spec 2026-10-20 §4).
        group.MapPost("/products/price-scales/copy", CopyPriceScalesAsync)
            .RequireAuthorization(CatalogPermissions.ProductManage)
            .Accepts<CopyPriceScalesRequest>("application/json")
            .Produces<CopyPriceScalesResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Un lote y no un PUT por producto: cambiar la visibilidad de N productos es una sola
        // operación todo-o-nada, y el PUT reemplaza el recurso entero con variantes y galería.
        group.MapPost("/products/store-visibility", SetStoreVisibilityAsync)
            .RequireAuthorization(CatalogPermissions.ProductManage)
            .Accepts<SetProductsStoreVisibilityRequest>("application/json")
            .Produces<ProductStoreVisibilityResult>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/products/{productId:guid}/deactivate", DeactivateProductAsync)
            .RequireAuthorization(CatalogPermissions.ProductManage)
            .Produces<ProductResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // La vuelta de deactivate (CAT-07). Verbo dedicado y no un isActive editable en el PUT,
        // que es la decisión que CAT-02b ya tomó para el camino de ida: un booleano en el PUT
        // dejaría el cambio de estado sin evento de auditoría propio y sin invariante que lo
        // custodie. Sin permiso nuevo — activar es administrar.
        group.MapPost("/products/{productId:guid}/activate", ActivateProductAsync)
            .RequireAuthorization(CatalogPermissions.ProductManage)
            .Produces<ProductResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        return endpoints;
    }

    private static async Task<IResult> GetCurrenciesInUseAsync(
        Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetCurrenciesInUseQuery(tenantId), cancellationToken));

    private const string ExcelContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private static async Task<IResult> GetProductImportTemplateAsync(
        Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var template = await dispatcher.QueryAsync(new GetProductImportTemplateQuery(tenantId), cancellationToken);

        return Results.File(template.Content, ExcelContentType, template.FileName);
    }

    // IFormFile anulable: sin archivo el handler responde 422 catalog.import.file_required y no un 400 del binding.
    private static async Task<IResult> PreviewProductImportAsync(
        Guid tenantId, IFormFile? file, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        await using var content = file?.OpenReadStream() ?? Stream.Null;
        var preview = await dispatcher.SendAsync(
            new PreviewProductImportCommand(tenantId, new ProductImportFile(file?.FileName ?? string.Empty, file?.Length ?? 0, content)),
            cancellationToken);

        return Results.Ok(preview);
    }

    private static async Task<IResult> ImportProductsAsync(
        Guid tenantId, IFormFile? file, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        await using var content = file?.OpenReadStream() ?? Stream.Null;
        var result = await dispatcher.SendAsync(
            new ImportProductsCommand(tenantId, new ProductImportFile(file?.FileName ?? string.Empty, file?.Length ?? 0, content)),
            cancellationToken);

        return Results.Ok(result);
    }

    private static async Task<IResult> ExportProductsAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken,
        string? search = null,
        string? name = null,
        string? code = null,
        bool? isActive = null,
        string? kind = null)
    {
        // El mismo parseo que el listado: un valor fuera del enum es el mismo 422 con el mapa `errors`.
        var result = await dispatcher.SendAsync(
            new ExportProductsCommand(
                tenantId, search, name, code, isActive,
                CatalogEnumParsing.ParseOptional<ProductKind>(kind, "kind")),
            cancellationToken);

        // 202 y no 200: lo que se acepto es la exportacion. El archivo se sube durante el
        // request pero el correo lo manda el worker despues, asi que la respuesta no trae el
        // resultado final.
        return Results.Accepted(value: new ProductExportResponse(
            result.FileId, result.FileName, result.ProductCount, result.ExpiresAt));
    }

    private static async Task<IResult> ListProductsAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken,
        string? search = null,
        string? name = null,
        string? code = null,
        bool? isActive = null,
        int page = 1,
        int pageSize = ProductPaging.DefaultPageSize,
        bool includeVariants = false,
        string? visibleInStore = null,
        string? kind = null,
        Guid? categoryId = null)
    {
        var result = await dispatcher.QueryAsync(
            new ListProductsQuery(
                tenantId, search, name, code, isActive, page, pageSize, includeVariants,
                ParseVisibleInStore(visibleInStore),
                CatalogEnumParsing.ParseOptional<ProductKind>(kind, "kind"),
                categoryId),
            cancellationToken);

        return Results.Ok(new ProductsResponse(
            result.Items,
            result.Total,
            result.Page,
            result.PageSize));
    }

    private static async Task<IResult> GetIdentifierAvailabilityAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken,
        string? code = null,
        string? barcode = null,
        Guid? excludeProductId = null) =>
        Results.Ok(await dispatcher.QueryAsync(
            new GetProductIdentifierAvailabilityQuery(tenantId, code, barcode, excludeProductId),
            cancellationToken));

    private static async Task<IResult> GetProductAsync(
        Guid tenantId,
        Guid productId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var product = await dispatcher.QueryAsync(
            new GetProductQuery(tenantId, productId),
            cancellationToken);

        return Results.Ok(ToResponse(product));
    }

    private static async Task<IResult> CreateProductAsync(
        Guid tenantId,
        CreateProductRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var product = await dispatcher.SendAsync(
            new CreateProductCommand(
                tenantId,
                request.Name,
                request.Description,
                request.TaxRateId,
                request.CategoryId,
                request.OptionIds,
                request.Variants,
                request.Gallery,
                request.VisibleInStore,
                CatalogEnumParsing.ParseOptional<ProductKind>(request.Kind, nameof(request.Kind)),
                CatalogEnumParsing.ParseOptional<SalesUnit>(request.SalesUnit, nameof(request.SalesUnit)),
                request.TracksInventory),
            cancellationToken);

        return Results.Created(
            $"/api/v1/tenants/{tenantId}/catalog/products/{product.Id}",
            ToResponse(product));
    }

    private static async Task<IResult> UpdateProductAsync(
        Guid tenantId,
        Guid productId,
        UpdateProductRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var product = await dispatcher.SendAsync(
            new UpdateProductCommand(
                tenantId,
                productId,
                request.ExpectedVersion,
                request.Name,
                request.Description,
                request.TaxRateId,
                request.CategoryId,
                request.OptionIds,
                request.Variants,
                request.Gallery,
                request.DeletedVariantIds,
                request.VisibleInStore,
                CatalogEnumParsing.ParseOptional<ProductKind>(request.Kind, nameof(request.Kind)),
                CatalogEnumParsing.ParseOptional<SalesUnit>(request.SalesUnit, nameof(request.SalesUnit)),
                request.TracksInventory),
            cancellationToken);

        return Results.Ok(ToResponse(product));
    }

    private static async Task<IResult> DeleteProductAsync(
        Guid tenantId,
        Guid productId,
        HttpContext httpContext,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        await dispatcher.SendAsync(
            new DeleteProductCommand(tenantId, productId, RequireVersion(httpContext)),
            cancellationToken);

        return Results.NoContent();
    }

    private static async Task<IResult> SetStoreVisibilityAsync(
        Guid tenantId,
        SetProductsStoreVisibilityRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new SetProductsStoreVisibilityCommand(tenantId, request.ProductIds ?? [], request.Visible),
            cancellationToken));

    // string y no bool?: con bool? un valor que no es booleano lo rechaza el binder con 400, y el
    // contrato dice 422 validation.failed como el resto de los filtros inválidos.
    private static bool? ParseVisibleInStore(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        return bool.TryParse(value, out var parsed)
            ? parsed
            : throw new ValidationException(
                [new ValidationFailure("visibleInStore", "visibleInStore tiene que ser true o false.")]);
    }

    private static async Task<IResult> CopyPriceScalesAsync(
        Guid tenantId,
        CopyPriceScalesRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var products = await dispatcher.SendAsync(
            new CopyPriceScalesCommand(
                tenantId,
                request.SourceVariantId,
                request.TargetVariantIds ?? []),
            cancellationToken);

        return Results.Ok(new CopyPriceScalesResponse(
            products.Select(ToResponse).ToArray()));
    }

    private static async Task<IResult> DeactivateProductAsync(
        Guid tenantId,
        Guid productId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var product = await dispatcher.SendAsync(
            new DeactivateProductCommand(tenantId, productId),
            cancellationToken);

        return Results.Ok(ToResponse(product));
    }

    private static async Task<IResult> ActivateProductAsync(
        Guid tenantId,
        Guid productId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var product = await dispatcher.SendAsync(
            new ActivateProductCommand(tenantId, productId),
            cancellationToken);

        return Results.Ok(ToResponse(product));
    }

    private static ProductResponse ToResponse(ProductDto product) => new(
        product.Id,
        product.Name,
        product.IsActive,
        product.VisibleInStore,
        product.ExternalSource,
        product.Description,
        product.ImageFileId,
        product.ImageUrl,
        product.TaxRateId,
        product.CategoryId,
        product.Kind,
        product.SalesUnit,
        product.TracksInventory,
        product.Options,
        product.Variants,
        product.Gallery,
        product.Version,
        product.CreatedAt,
        product.UpdatedAt);
}
