using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

public sealed record GetWarehouseLayoutQuery(Guid TenantId, Guid WarehouseId) : IQuery<LayoutDto>;

/// <summary>El plano de la bodega (spec 2026-12-06 §4). Sin plano responde versión 0, sin edificio y sin elementos.</summary>
public sealed class GetWarehouseLayoutHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IWarehouseLayoutReadStore store)
    : IQueryHandler<GetWarehouseLayoutQuery, LayoutDto>
{
    public async Task<LayoutDto> HandleAsync(GetWarehouseLayoutQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.DocumentRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        // Una bodega ajena o inexistente es 403, nunca 404: el 404 confirmaría que el id existe en otro tenant.
        await WmsWarehouseFilter.EnsureOwnedAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);

        return await store.GetLayoutAsync(query.TenantId, query.WarehouseId, cancellationToken);
    }
}

public sealed record ListLayoutBinsQuery(
    Guid TenantId,
    Guid WarehouseId,
    Guid? ZoneId,
    Guid? AisleId,
    Guid? RackId,
    string? Role,
    string? DisplayState,
    Guid? VariantId,
    bool OnlyWithStock,
    bool OnlyEmpty) : IQuery<LayoutBinsDto>;

/// <summary>El rol y el estado son texto libre de la query: un valor que no es del enum es 422 con su campo, no un filtro que no filtra.</summary>
public sealed class ListLayoutBinsValidator : AbstractValidator<ListLayoutBinsQuery>
{
    public ListLayoutBinsValidator()
    {
        RuleFor(query => query.Role)
            .Must(value => string.IsNullOrEmpty(value) || LayoutEnumNames.TryParse<LocationRole>(value, out _))
            .WithMessage("Role is not a known location role.");
        RuleFor(query => query.DisplayState)
            .Must(value => string.IsNullOrEmpty(value) || LayoutEnumNames.TryParse<LayoutDisplayState>(value, out _))
            .WithMessage("DisplayState is not a known display state.");
    }
}

internal static class LayoutEnumNames
{
    /// <summary>Nombre exacto del enum: ni números ni otra capitalización, que son los que <c>Enum.TryParse</c> deja pasar.</summary>
    public static bool TryParse<TEnum>(string value, out TEnum result)
        where TEnum : struct, Enum
    {
        result = default;
        return Enum.GetNames<TEnum>().Contains(value, StringComparer.Ordinal) && Enum.TryParse(value, out result);
    }
}

/// <summary>
/// Las hojas dibujables con su estado (spec 2026-12-06 §4). Tres consultas sin importar cuántas ubicaciones haya: ubicaciones, plano y
/// saldos agrupados; el resto se calcula en memoria. Los totales son los de toda la bodega, sin los filtros.
/// </summary>
public sealed class ListLayoutBinsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IWarehouseLayoutReadStore store,
    IValidator<ListLayoutBinsQuery> validator)
    : IQueryHandler<ListLayoutBinsQuery, LayoutBinsDto>
{
    public async Task<LayoutBinsDto> HandleAsync(ListLayoutBinsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.DocumentRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);
        await WmsWarehouseFilter.EnsureOwnedAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);

        var leaves = await LayoutLeaves.LoadAsync(store, query.TenantId, query.WarehouseId, cancellationToken);

        var filter = new LayoutBinFilter
        {
            ZoneIds = query.ZoneId is { } zone ? [zone] : [],
            AisleIds = query.AisleId is { } aisle ? [aisle] : [],
            RackIds = query.RackId is { } rack ? [rack] : [],
            Roles = Parse<LocationRole>(query.Role) is { } role ? [role] : [],
            DisplayStates = Parse<LayoutDisplayState>(query.DisplayState) is { } state ? [state] : [],
            VariantId = query.VariantId,
            OnlyWithStock = query.OnlyWithStock,
            OnlyEmpty = query.OnlyEmpty,
        };

        var items = LayoutBinProjector.Filter(leaves, filter)
            .Select(leaf => new LayoutBinDto(
                leaf.Location.Id,
                leaf.Location.Code,
                leaf.ElementId,
                leaf.Level,
                leaf.Position,
                leaf.Location.Role.ToString(),
                leaf.State.ToString(),
                leaf.OccupancyPct,
                leaf.Units,
                leaf.HandlingUnitCount))
            .ToList();

        return new LayoutBinsDto(items, LayoutBinProjector.TotalsOf(leaves));
    }

    private static TEnum? Parse<TEnum>(string? value)
        where TEnum : struct, Enum =>
        !string.IsNullOrEmpty(value) && LayoutEnumNames.TryParse<TEnum>(value, out var parsed) ? parsed : null;
}

/// <summary>Carga ubicaciones, plano y saldos de la bodega (tres consultas) y los proyecta a hojas.</summary>
internal static class LayoutLeaves
{
    public static async Task<IReadOnlyList<LayoutLeaf>> LoadAsync(
        IWarehouseLayoutReadStore store, Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
        await LoadAsync(
            store, tenantId, warehouseId, await store.ListLocationsAsync(tenantId, warehouseId, cancellationToken), cancellationToken);

    public static async Task<IReadOnlyList<LayoutLeaf>> LoadAsync(
        IWarehouseLayoutReadStore store,
        Guid tenantId,
        Guid warehouseId,
        IReadOnlyList<LayoutLocationFact> locations,
        CancellationToken cancellationToken)
    {
        var layout = await store.GetLayoutAsync(tenantId, warehouseId, cancellationToken);
        var stock = await store.ListStockByLocationAsync(tenantId, warehouseId, cancellationToken);

        var elementByLocation = layout.Elements
            .Where(element => element.LocationId is not null)
            .ToDictionary(element => element.LocationId!.Value, element => element.Id);

        return LayoutBinProjector.Project(locations, elementByLocation, stock.ToDictionary(fact => fact.LocationId));
    }
}

public sealed record GetLayoutBinQuery(Guid TenantId, Guid WarehouseId, Guid LocationId) : IQuery<LayoutBinDetailDto>;

/// <summary>
/// La ficha de una ubicación del visor. Las existencias del contrato ya las filtra <c>GET /stock?locationId=</c>, pero ahí no viajan las
/// placas, así que la ficha trae las dos cosas juntas. Una ubicación que no es de esta bodega o no es dibujable es 404.
/// </summary>
public sealed class GetLayoutBinHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IWarehouseLayoutReadStore store,
    IWmsCatalogReader catalog)
    : IQueryHandler<GetLayoutBinQuery, LayoutBinDetailDto>
{
    public async Task<LayoutBinDetailDto> HandleAsync(GetLayoutBinQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.DocumentRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        await WmsWarehouseFilter.EnsureOwnedAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);

        var locations = await store.ListLocationsAsync(query.TenantId, query.WarehouseId, cancellationToken);
        var leaves = await LayoutLeaves.LoadAsync(store, query.TenantId, query.WarehouseId, locations, cancellationToken);
        var leaf = leaves.FirstOrDefault(value => value.Location.Id == query.LocationId)
            ?? throw WmsNotFound.Location(query.LocationId);

        var byId = locations.ToDictionary(location => location.Id);
        string? AncestorCode(LocationKind kind) => leaf.AncestorIds
            .Select(id => byId[id])
            .FirstOrDefault(location => location.Kind == kind)?.Code;

        var balances = await store.ListBalancesAsync(query.TenantId, query.LocationId, cancellationToken);
        var units = await store.ListHandlingUnitsAsync(query.TenantId, query.LocationId, cancellationToken);
        var variants = (await catalog.GetVariantsAsync(
            query.TenantId, [.. balances.Select(balance => balance.VariantId).Distinct()], cancellationToken))
            .ToDictionary(snapshot => snapshot.VariantId);

        var stock = balances.Select(balance =>
        {
            var variant = variants.GetValueOrDefault(balance.VariantId);
            return new LayoutBinStockDto(
                balance.VariantId,
                variant?.ProductName,
                variant?.VariantName,
                variant?.Code,
                balance.LotId,
                balance.LotCode,
                balance.Status,
                balance.OnHand,
                balance.Reserved,
                balance.HandlingUnitId);
        }).ToList();

        return new LayoutBinDetailDto(
            leaf.Location.Id,
            leaf.Location.Code,
            leaf.Location.Path,
            leaf.Location.Kind.ToString(),
            leaf.Location.Role.ToString(),
            leaf.Location.Status.ToString(),
            leaf.State.ToString(),
            AncestorCode(LocationKind.Zone),
            AncestorCode(LocationKind.Aisle),
            AncestorCode(LocationKind.Rack),
            AncestorCode(LocationKind.Level),
            leaf.Level,
            leaf.Position,
            leaf.Location.MaxUnits,
            leaf.Location.MaxWeightKg,
            leaf.Location.MaxVolumeM3,
            leaf.OccupancyPct,
            leaf.Units,
            stock,
            units.Select(unit => new LayoutBinHandlingUnitDto(unit.Id, unit.Code, unit.Status)).ToList());
    }
}
