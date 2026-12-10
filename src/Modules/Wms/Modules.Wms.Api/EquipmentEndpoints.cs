using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Wms.Application;

namespace Modules.Wms.Api;

/// <summary>
/// Los tipos de equipo del tenant y los equipos de picking de una bodega (spec 2026-12-07 §3.4). Cuelga del grupo <c>/wms</c> de
/// <see cref="WmsEndpoints"/>. El permiso de la ruta frena a quien no lo tiene y el handler revalida tenant, permiso y bodega (403,
/// nunca 404). Las cuatro rutas de tipos llaman la siembra de reparación dentro del handler (P-8).
/// </summary>
internal static class EquipmentEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapGet("/equipment-types", ListTypesAsync)
            .RequireAuthorization(WmsPermissions.DocumentRead)
            .Produces<EquipmentTypesDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/equipment-types", CreateTypeAsync)
            .RequireAuthorization(WmsPermissions.WarehouseManage)
            .Accepts<CreateEquipmentTypeRequest>("application/json")
            .Produces<EquipmentTypeDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPut("/equipment-types/{id:guid}", UpdateTypeAsync)
            .RequireAuthorization(WmsPermissions.WarehouseManage)
            .Accepts<UpdateEquipmentTypeRequest>("application/json")
            .Produces<EquipmentTypeDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapDelete("/equipment-types/{id:guid}", DeleteTypeAsync)
            .RequireAuthorization(WmsPermissions.WarehouseManage)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/warehouses/{warehouseId:guid}/equipment", ListEquipmentAsync)
            .RequireAuthorization(WmsPermissions.DocumentRead)
            .Produces<WarehouseEquipmentDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/warehouses/{warehouseId:guid}/equipment", CreateEquipmentAsync)
            .RequireAuthorization(WmsPermissions.WarehouseManage)
            .Accepts<CreateEquipmentRequest>("application/json")
            .Produces<EquipmentDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPut("/warehouses/{warehouseId:guid}/equipment/{equipmentId:guid}", UpdateEquipmentAsync)
            .RequireAuthorization(WmsPermissions.WarehouseManage)
            .Accepts<UpdateEquipmentRequest>("application/json")
            .Produces<EquipmentDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapDelete("/warehouses/{warehouseId:guid}/equipment/{equipmentId:guid}", DeleteEquipmentAsync)
            .RequireAuthorization(WmsPermissions.WarehouseManage)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> ListTypesAsync(Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListEquipmentTypesQuery(tenantId), cancellationToken));

    private static async Task<IResult> CreateTypeAsync(
        Guid tenantId, CreateEquipmentTypeRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var type = await dispatcher.SendAsync(CreateEquipmentTypeCommand.From(tenantId, request), cancellationToken);

        return Results.Created($"/api/v1/tenants/{tenantId}/wms/equipment-types/{type.Id}", type);
    }

    private static async Task<IResult> UpdateTypeAsync(
        Guid tenantId, Guid id, UpdateEquipmentTypeRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(UpdateEquipmentTypeCommand.From(tenantId, id, request), cancellationToken));

    private static async Task<IResult> DeleteTypeAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        await dispatcher.SendAsync(new DeleteEquipmentTypeCommand(tenantId, id), cancellationToken);

        return Results.NoContent();
    }

    private static async Task<IResult> ListEquipmentAsync(
        Guid tenantId, Guid warehouseId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListWarehouseEquipmentQuery(tenantId, warehouseId), cancellationToken));

    private static async Task<IResult> CreateEquipmentAsync(
        Guid tenantId, Guid warehouseId, CreateEquipmentRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var equipment = await dispatcher.SendAsync(CreateEquipmentCommand.From(tenantId, warehouseId, request), cancellationToken);

        return Results.Created($"/api/v1/tenants/{tenantId}/wms/warehouses/{warehouseId}/equipment/{equipment.Id}", equipment);
    }

    private static async Task<IResult> UpdateEquipmentAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid equipmentId,
        UpdateEquipmentRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(UpdateEquipmentCommand.From(tenantId, warehouseId, equipmentId, request), cancellationToken));

    private static async Task<IResult> DeleteEquipmentAsync(
        Guid tenantId, Guid warehouseId, Guid equipmentId, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        await dispatcher.SendAsync(new DeleteEquipmentCommand(tenantId, warehouseId, equipmentId), cancellationToken);

        return Results.NoContent();
    }
}
