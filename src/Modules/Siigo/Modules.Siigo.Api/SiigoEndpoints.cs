using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Siigo.Application;
using Modules.Siigo.Application.Products;
using Modules.Siigo.Application.Settings;

namespace Modules.Siigo.Api;

/// <summary>
/// Las rutas de Siigo dentro de su tenant (spec 2026-11-18 §5). Tenant en la ruta: la política frena a quien no tiene el permiso (y,
/// con el módulo apagado, <c>ModuleEntitlementMask</c> ya se lo quitó) y el handler (<c>SiigoAuthorization</c>) a quien lo tiene en
/// otro tenant, con 403 y nunca 404. La configuración de una conexión vive bajo
/// <c>/api/v1/tenants/{tenantId}/siigo/connections/{connectionId}</c>, con <c>invoicing.settings.manage</c>; los <c>PUT</c> llevan
/// <c>If-Match</c> con la versión (sin él, 428; con una vieja, 412). Los vínculos de productos están bajo <c>…/products</c>. Las facturas, las tandas y las llamadas fallidas son de
/// Facturación electrónica y no tienen rutas aquí.
/// </summary>
public static class SiigoEndpoints
{
    public static IEndpointRouteBuilder MapSiigoEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/siigo/connections/{connectionId:guid}")
            .WithTags("Siigo")
            .RequireAuthorization(SiigoPermissions.SettingsManage);

        group.MapGet("/settings", GetSettingsAsync)
            .Produces<SiigoSettingsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPut("/document", UpdateDocumentAsync)
            .Produces<SiigoSettingsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPut("/taxes", UpdateTaxesAsync)
            .Produces<SiigoSettingsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPut("/payments", UpdatePaymentsAsync)
            .Produces<SiigoSettingsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPut("/sellers", UpdateSellersAsync)
            .Produces<SiigoSettingsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPost("/sellers/auto-link", AutoLinkSellersAsync)
            .Produces<SiigoSellerAutoLinkResultDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/options/{list}", ListOptionsAsync)
            .Produces<IReadOnlyList<SiigoOptionDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Paso 6 (spec 2026-11-18 §5.3): el vínculo de cada variante de QEP con un producto de Siigo. Sin If-Match: el vínculo de una
        // fila no pisa lo que otra pestaña editó en otra fila, y la versión de la configuración sube igual.
        group.MapGet("/products", ListProductsAsync)
            .Produces<SiigoVariantLinksPageDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // El selector de la modal «Vincular»: los productos activos que Siigo tiene hoy. `refresh=true` se salta la copia de 60 s.
        group.MapGet("/siigo-products", SearchSiigoProductsAsync)
            .Produces<SiigoProductCandidatesPageDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPut("/products/{variantId:guid}/link", LinkProductAsync)
            .Produces<SiigoVariantLinkDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapDelete("/products/{variantId:guid}/link", UnlinkProductAsync)
            .Produces<SiigoCoverageDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed);

        group.MapPost("/products/auto-link", AutoLinkProductsAsync)
            .Produces<SiigoAutoLinkResultDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return endpoints;
    }

    // Las listas de los cuerpos. Un elemento nulo (`[null]`) sigue nulo: lo rechaza el validador en su campo; leerlo aquí sería un 500.
    private static TInput[]? MapElements<TRequest, TInput>(IReadOnlyList<TRequest?>? items, Func<TRequest, TInput> map)
        where TRequest : class
        where TInput : class =>
        items?.Select(item => item is null ? null! : map(item)).ToArray();

    private static async Task<IResult> ListProductsAsync(
        Guid tenantId,
        Guid connectionId,
        string? search,
        string? filter,
        int? page,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListSiigoVariantLinksQuery(tenantId, connectionId, search, filter, page), cancellationToken));

    private static async Task<IResult> SearchSiigoProductsAsync(
        Guid tenantId,
        Guid connectionId,
        string? search,
        int? page,
        bool? refresh,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(
            new SearchSiigoProductsQuery(tenantId, connectionId, search, page, refresh ?? false), cancellationToken));

    private static async Task<IResult> LinkProductAsync(
        Guid tenantId,
        Guid connectionId,
        Guid variantId,
        SiigoProductLinkRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Json(
            await dispatcher.SendAsync(
                new LinkSiigoVariantCommand(tenantId, connectionId, variantId, request.SiigoProductId, request.Code, request.Name), cancellationToken),
            statusCode: StatusCodes.Status201Created);

    private static async Task<IResult> UnlinkProductAsync(
        Guid tenantId, Guid connectionId, Guid variantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new UnlinkSiigoVariantCommand(tenantId, connectionId, variantId), cancellationToken));

    private static async Task<IResult> AutoLinkProductsAsync(
        Guid tenantId, Guid connectionId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new AutoLinkSiigoVariantsByCodeCommand(tenantId, connectionId), cancellationToken));

    private static async Task<IResult> GetSettingsAsync(
        Guid tenantId, Guid connectionId, IRequestDispatcher dispatcher, HttpContext httpContext, CancellationToken cancellationToken) =>
        Respond(httpContext, await dispatcher.QueryAsync(new GetSiigoSettingsQuery(tenantId, connectionId), cancellationToken));

    private static async Task<IResult> UpdateDocumentAsync(
        Guid tenantId,
        Guid connectionId,
        SiigoDocumentRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Respond(
            httpContext,
            await dispatcher.SendAsync(
                new UpdateSiigoDocumentCommand(
                    tenantId,
                    connectionId,
                    request.DocumentTypeId,
                    request.CostCenterId,
                    request.WarehouseId,
                    request.SendToDian ?? false,
                    request.SendMail ?? false,
                    request.FreightSeparateInvoice ?? false,
                    request.FreightProductCode,
                    request.PriceMode,
                    RequireVersion(httpContext)),
                cancellationToken));

    private static async Task<IResult> UpdateTaxesAsync(
        Guid tenantId,
        Guid connectionId,
        SiigoTaxesRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Respond(
            httpContext,
            await dispatcher.SendAsync(
                new UpdateSiigoTaxesCommand(
                    tenantId,
                    connectionId,
                    MapElements(request.Vat, link => new SiigoVatLinkInput(link.TaxPercentage ?? -1, link.SiigoTaxId)),
                    MapElements(request.Withholdings, link => new SiigoWithholdingLinkInput(link.TaxRateId ?? Guid.Empty, link.SiigoTaxId)),
                    RequireVersion(httpContext)),
                cancellationToken));

    private static async Task<IResult> UpdatePaymentsAsync(
        Guid tenantId,
        Guid connectionId,
        SiigoPaymentsRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Respond(
            httpContext,
            await dispatcher.SendAsync(
                new UpdateSiigoPaymentsCommand(
                    tenantId,
                    connectionId,
                    MapElements(request.Accounts, account => new SiigoAccountLinkInput(account.BankAccountKey, account.SiigoPaymentTypeId)),
                    request.CreditPaymentTypeId,
                    request.CreditDays,
                    request.CashOnDeliveryPaymentTypeId,
                    request.DefaultPaymentTypeId,
                    RequireVersion(httpContext)),
                cancellationToken));

    private static async Task<IResult> UpdateSellersAsync(
        Guid tenantId,
        Guid connectionId,
        SiigoSellersRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
        Respond(
            httpContext,
            await dispatcher.SendAsync(
                new UpdateSiigoSellersCommand(
                    tenantId,
                    connectionId,
                    MapElements(request.Sellers, seller => new SiigoSellerLinkInput(seller.MembershipId, seller.SiigoUserId, seller.SiigoUserName)),
                    RequireVersion(httpContext)),
                cancellationToken));

    private static async Task<IResult> AutoLinkSellersAsync(
        Guid tenantId, Guid connectionId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new AutoLinkSiigoSellersByEmailCommand(tenantId, connectionId), cancellationToken));

    private static async Task<IResult> ListOptionsAsync(
        Guid tenantId, Guid connectionId, string list, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListSiigoOptionsQuery(tenantId, connectionId, list), cancellationToken));

    // El ETag es la versión: lo que la pantalla manda de vuelta en If-Match.
    private static IResult Respond(HttpContext httpContext, SiigoSettingsDto settings)
    {
        httpContext.Response.Headers.ETag = $"\"{settings.Version}\"";
        return Results.Ok(settings);
    }

    // Sin If-Match válido, 428 con el mensaje de este módulo; la versión vieja es 412 en el handler. A diferencia de otras
    // entidades, la configuración nace en versión 0, así que el 0 es una versión válida.
    private static long RequireVersion(HttpContext httpContext) =>
        IfMatchPrecondition.RequireVersion(
            httpContext.Request.Headers.IfMatch,
            IfMatchZero.Accepted,
            "A valid If-Match header containing the loaded settings version is required.");
}

/// <summary>El cuerpo de <c>PUT …/products/{variantId}/link</c>: el producto de Siigo elegido (id, código y nombre).</summary>
public sealed record SiigoProductLinkRequest(string? SiigoProductId, string? Code, string? Name);

/// <summary>El cuerpo de <c>PUT …/document</c>. Los interruptores ausentes valen <c>false</c>, como de fábrica; un <c>priceMode</c> ausente conserva el guardado. Un <c>sellerId</c> (frontend
/// anterior a la spec 2026-11-20) se ignora: el vendedor es el asesor de cada pedido.</summary>
public sealed record SiigoDocumentRequest(
    string? DocumentTypeId,
    string? CostCenterId,
    string? WarehouseId,
    bool? SendToDian,
    bool? SendMail,
    bool? FreightSeparateInvoice,
    string? FreightProductCode,
    string? PriceMode);

public sealed record SiigoVatLinkRequest(int? TaxPercentage, string? SiigoTaxId);

public sealed record SiigoWithholdingLinkRequest(Guid? TaxRateId, string? SiigoTaxId);

/// <summary>El cuerpo de <c>PUT …/taxes</c>: las dos listas vuelven enteras.</summary>
public sealed record SiigoTaxesRequest(IReadOnlyList<SiigoVatLinkRequest>? Vat, IReadOnlyList<SiigoWithholdingLinkRequest>? Withholdings);

public sealed record SiigoAccountLinkRequest(string? BankAccountKey, string? SiigoPaymentTypeId);

/// <summary>Una fila del cuerpo de <c>PUT …/sellers</c>.</summary>
public sealed record SiigoSellerLinkRequest(Guid MembershipId, string? SiigoUserId, string? SiigoUserName);

/// <summary>El cuerpo de <c>PUT …/sellers</c> (spec 2026-11-20 §4.2).</summary>
public sealed record SiigoSellersRequest(IReadOnlyList<SiigoSellerLinkRequest>? Sellers);

/// <summary>El cuerpo de <c>PUT …/payments</c>.</summary>
public sealed record SiigoPaymentsRequest(
    IReadOnlyList<SiigoAccountLinkRequest>? Accounts,
    string? CreditPaymentTypeId,
    int? CreditDays,
    string? CashOnDeliveryPaymentTypeId,
    string? DefaultPaymentTypeId);
