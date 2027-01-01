using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;

namespace Modules.Pos.Api;

public static class RestaurantEndpoints
{
    public static IEndpointRouteBuilder MapRestaurantEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Como /pos: el grupo no lleva política; cada ruta declara la suya y el handler la revalida.
        var group = endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/restaurant")
            .WithTags("Restaurant");

        group.MapGet("/floor", GetFloorAsync)
            .RequireAuthorization(RestaurantPermissions.TableRead)
            .Produces<FloorDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPut("/layout", ReplaceLayoutAsync)
            .RequireAuthorization(RestaurantPermissions.LayoutManage)
            .Accepts<FloorLayoutRequest>("application/json")
            .Produces<FloorDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPost("/checks", OpenCheckAsync)
            .RequireAuthorization(RestaurantPermissions.TableServe)
            .Accepts<OpenTableCheckRequest>("application/json")
            .Produces<TableCheckDto>(StatusCodes.Status201Created)
            .Produces<TableCheckDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/checks/{checkId:guid}/move", MoveCheckAsync)
            .RequireAuthorization(RestaurantPermissions.TableServe)
            .Accepts<MoveTableCheckRequest>("application/json")
            .Produces<TableCheckDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/checks/{checkId:guid}/release", ReleaseCheckAsync)
            .RequireAuthorization(RestaurantPermissions.TableServe)
            .Produces<TableCheckDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/checks/{checkId:guid}/request-bill", RequestBillAsync)
            .RequireAuthorization(RestaurantPermissions.TableServe)
            .Produces<TableCheckDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Cobrar es vender (spec 911): el permiso es el de la caja, y el handler revalida la capacidad restaurant.
        group.MapPost("/checks/{checkId:guid}/charge", ChargeCheckAsync)
            .RequireAuthorization(PosPermissions.SaleCreate)
            .Accepts<ChargeTableCheckRequest>("application/json")
            .Produces<PosSaleResponse>(StatusCodes.Status201Created)
            .Produces<PosSaleResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Dividir en partes iguales es parte de cobrar (spec 913): mismo permiso y la misma capacidad que charge.
        group.MapGet("/checks/{checkId:guid}/split", SplitCheckAsync)
            .RequireAuthorization(PosPermissions.SaleCreate)
            .Produces<TableCheckSplitDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Como /pos/products y /pos/categories, para el mesero, que no vende en caja (spec 907).
        group.MapGet("/products", SearchProductsAsync)
            .RequireAuthorization(RestaurantPermissions.TableServe)
            .Produces<PosPage<PosCatalogProductResponse>>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/categories", ListCategoriesAsync)
            .RequireAuthorization(RestaurantPermissions.TableServe)
            .Produces<PosCategoriesResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/checks/{checkId:guid}", GetCheckAsync)
            .RequireAuthorization(RestaurantPermissions.TableRead)
            .Produces<TableCheckDetailDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/checks/{checkId:guid}/rounds", SendRoundAsync)
            .RequireAuthorization(RestaurantPermissions.TableServe)
            .Accepts<SendKitchenRoundRequest>("application/json")
            .Produces<TableCheckDetailDto>(StatusCodes.Status201Created)
            .Produces<TableCheckDetailDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/kitchen", GetKitchenAsync)
            .RequireAuthorization(RestaurantPermissions.KitchenOperate)
            .Produces<KitchenBoardDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/items/{itemId:guid}/ready", MarkReadyAsync)
            .RequireAuthorization(RestaurantPermissions.KitchenOperate)
            .Produces<KitchenTicketDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/items/{itemId:guid}/served", MarkServedAsync)
            .RequireAuthorization(RestaurantPermissions.TableServe)
            .Produces<TableCheckDetailDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/settings", GetSettingsAsync)
            .RequireAuthorization(RestaurantPermissions.LayoutManage)
            .Produces<RestaurantSettingsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPut("/settings", UpdateSettingsAsync)
            .RequireAuthorization(RestaurantPermissions.LayoutManage)
            .Accepts<UpdateRestaurantSettingsRequest>("application/json")
            .Produces<RestaurantSettingsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/items/{itemId:guid}/cancel", CancelItemAsync)
            .RequireAuthorization(RestaurantPermissions.ItemCancel)
            .Accepts<CancelCheckItemRequest>("application/json")
            .Produces<TableCheckDetailDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Spec 980: la comanda dictada. Ninguna de las dos escribe en la cuenta.
        group.MapGet("/ai-status", GetAiStatusAsync)
            .RequireAuthorization(RestaurantPermissions.TableServe)
            .Produces<RestaurantAiStatusDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/checks/{checkId:guid}/round-draft", DraftRoundAsync)
            .RequireAuthorization(RestaurantPermissions.TableServe)
            .Accepts<RoundDraftRequestBody>("application/json")
            .Produces<RoundDraftDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        return endpoints;
    }

    private static async Task<IResult> GetAiStatusAsync(
        Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetRestaurantAiStatusQuery(tenantId), cancellationToken));

    private static async Task<IResult> DraftRoundAsync(
        Guid tenantId,
        Guid checkId,
        RoundDraftRequestBody request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new CreateRoundDraftCommand(tenantId, checkId, request.Text), cancellationToken));

    private static async Task<IResult> SearchProductsAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken,
        string? search = null,
        int page = 1,
        int pageSize = 40,
        Guid? categoryId = null) =>
        Results.Ok(await dispatcher.QueryAsync(
            new SearchRestaurantProductsQuery(tenantId, search, page, pageSize, categoryId), cancellationToken));

    private static async Task<IResult> ListCategoriesAsync(
        Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListRestaurantCategoriesQuery(tenantId), cancellationToken));

    private static async Task<IResult> GetCheckAsync(
        Guid tenantId, Guid checkId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetTableCheckQuery(tenantId, checkId), cancellationToken));

    private static async Task<IResult> SendRoundAsync(
        Guid tenantId,
        Guid checkId,
        SendKitchenRoundRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var sending = await dispatcher.SendAsync(
            new SendKitchenRoundCommand(tenantId, checkId, request.Id, request.Items), cancellationToken);

        // 201 con la cuenta donde quedó la comanda; 200 en la repetición reconocida.
        return sending.Created
            ? Results.Created($"/api/v1/tenants/{tenantId}/restaurant/checks/{sending.Check.Id}", sending.Check)
            : Results.Ok(sending.Check);
    }

    private static async Task<IResult> CancelItemAsync(
        Guid tenantId,
        Guid itemId,
        CancelCheckItemRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new CancelCheckItemCommand(tenantId, itemId, request.Reason), cancellationToken));

    private static async Task<IResult> GetKitchenAsync(
        Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetKitchenQuery(tenantId), cancellationToken));

    private static async Task<IResult> MarkReadyAsync(
        Guid tenantId, Guid itemId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new MarkCheckItemReadyCommand(tenantId, itemId), cancellationToken));

    private static async Task<IResult> MarkServedAsync(
        Guid tenantId, Guid itemId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new MarkCheckItemServedCommand(tenantId, itemId), cancellationToken));

    private static async Task<IResult> GetSettingsAsync(
        Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetRestaurantSettingsQuery(tenantId), cancellationToken));

    private static async Task<IResult> UpdateSettingsAsync(
        Guid tenantId,
        UpdateRestaurantSettingsRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new UpdateRestaurantSettingsCommand(
                tenantId, request.KitchenExcludedCategoryIds, request.SuggestedTipPercentage),
            cancellationToken));

    private static async Task<IResult> OpenCheckAsync(
        Guid tenantId, OpenTableCheckRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var opening = await dispatcher.SendAsync(
            new OpenTableCheckCommand(tenantId, request.Id, request.TableId, request.GuestCount), cancellationToken);

        // 201 la primera vez; 200 en la repetición reconocida.
        return opening.Created
            ? Results.Created($"/api/v1/tenants/{tenantId}/restaurant/checks/{opening.Check.Id}", opening.Check)
            : Results.Ok(opening.Check);
    }

    private static async Task<IResult> MoveCheckAsync(
        Guid tenantId,
        Guid checkId,
        MoveTableCheckRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new MoveTableCheckCommand(tenantId, checkId, request.TableId), cancellationToken));

    private static async Task<IResult> ReleaseCheckAsync(
        Guid tenantId, Guid checkId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new ReleaseTableCheckCommand(tenantId, checkId), cancellationToken));

    private static async Task<IResult> RequestBillAsync(
        Guid tenantId, Guid checkId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new RequestTableCheckBillCommand(tenantId, checkId), cancellationToken));

    private static async Task<IResult> ChargeCheckAsync(
        Guid tenantId,
        Guid checkId,
        ChargeTableCheckRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var creation = await dispatcher.SendAsync(
            new ChargeTableCheckCommand(
                tenantId, checkId, request.Id, request.CashSessionId, request.ExpectedTotal, request.TipAmount,
                request.Payments ?? [], request.CustomerId, request.Items),
            cancellationToken);

        // Como POST /pos/sales: 201 con el tiquete la primera vez; 200 en la repetición reconocida.
        return creation.Created
            ? Results.Created($"/api/v1/tenants/{tenantId}/pos/sales/{creation.Sale.Id}", creation.Sale)
            : Results.Ok(creation.Sale);
    }

    private static async Task<IResult> SplitCheckAsync(
        Guid tenantId,
        Guid checkId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken,
        int? parts = null) =>
        Results.Ok(await dispatcher.QueryAsync(new GetTableCheckSplitQuery(tenantId, checkId, parts), cancellationToken));

    private static async Task<IResult> GetFloorAsync(
        Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetFloorQuery(tenantId), cancellationToken));

    private static async Task<IResult> ReplaceLayoutAsync(
        Guid tenantId,
        FloorLayoutRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        // "0" vale: es el primer guardado de un salón que todavía no tiene fila.
        var expectedVersion = IfMatchPrecondition.RequireVersion(
            httpContext.Request.Headers.IfMatch,
            IfMatchZero.Accepted,
            "A valid If-Match header containing the loaded floor version is required.");

        return Results.Ok(await dispatcher.SendAsync(
            new ReplaceFloorLayoutCommand(tenantId, expectedVersion, request), cancellationToken));
    }
}

public sealed record OpenTableCheckRequest(Guid Id, Guid TableId, int GuestCount);

/// <param name="Text">La comanda dictada.</param>
public sealed record RoundDraftRequestBody(string? Text);

public sealed record MoveTableCheckRequest(Guid TableId);

public sealed record SendKitchenRoundRequest(Guid Id, IReadOnlyList<KitchenRoundItemRequest>? Items);

public sealed record CancelCheckItemRequest(string? Reason);

public sealed record UpdateRestaurantSettingsRequest(
    IReadOnlyList<Guid>? KitchenExcludedCategoryIds, decimal? SuggestedTipPercentage = null);

/// <summary>
/// El cuerpo de cobrar una mesa (spec 911): el total y la propina son obligatorios, ausente no es 0. <c>Items</c> (spec 913) es qué
/// se cobra; sin él, todo lo que falte.
/// </summary>
public sealed record ChargeTableCheckRequest(
    Guid Id,
    Guid CashSessionId,
    Guid? CustomerId,
    decimal? ExpectedTotal,
    decimal? TipAmount,
    IReadOnlyList<PosPaymentRequest>? Payments,
    IReadOnlyList<ChargeItemRequest>? Items = null);
