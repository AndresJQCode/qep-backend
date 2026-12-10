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
    IReadOnlyList<Guid> ZoneIds,
    IReadOnlyList<Guid> AisleIds,
    IReadOnlyList<Guid> RackIds,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> DisplayStates,
    IReadOnlyList<Guid> VariantIds,
    bool OnlyWithStock,
    bool OnlyEmpty,
    int? Level,
    string? OccupancyBand) : IQuery<LayoutBinsDto>;

/// <summary>
/// El rol, el estado y la franja son texto libre de la query: un valor que no es del enum es 422 con su campo, no un filtro que no
/// filtra. Los filtros de lista se validan con <c>RuleFor</c> sobre la lista entera (no <c>RuleForEach</c>) y la clave del error en
/// singular (<c>Role</c>, <c>DisplayState</c>): con <c>RuleForEach</c> sería <c>DisplayState[1]</c> y el formulario no la encuentra.
/// </summary>
public sealed class ListLayoutBinsValidator : AbstractValidator<ListLayoutBinsQuery>
{
    /// <summary>Cuántas variantes se pueden marcar a la vez en el visor: más que eso es una URL enorme, no un filtro.</summary>
    public const int MaxVariantIds = 100;

    public ListLayoutBinsValidator()
    {
        RuleFor(query => query.VariantIds)
            .Must(ids => ids.Count <= MaxVariantIds)
            .OverridePropertyName("VariantId")
            .WithMessage($"Puedes filtrar por {MaxVariantIds} variantes como máximo.");
        RuleFor(query => query.Roles)
            .Must(values => values.All(value => string.IsNullOrEmpty(value) || LayoutEnumNames.TryParse<LocationRole>(value, out _)))
            .OverridePropertyName("Role")
            .WithMessage("Role is not a known location role.");
        RuleFor(query => query.DisplayStates)
            .Must(values => values.All(value => string.IsNullOrEmpty(value) || LayoutEnumNames.TryParse<LayoutDisplayState>(value, out _)))
            .OverridePropertyName("DisplayState")
            .WithMessage("DisplayState is not a known display state.");
        RuleFor(query => query.Level)
            .GreaterThan(0)
            .When(query => query.Level is not null)
            .WithMessage("Level must be 1 or more.");
        RuleFor(query => query.OccupancyBand)
            .Must(value => string.IsNullOrEmpty(value) || LayoutEnumNames.TryParse<LayoutOccupancyBand>(value, out _))
            .WithMessage("OccupancyBand is not a known occupancy band.");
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

        var view = await LayoutLeaves.LoadAsync(store, query.TenantId, query.WarehouseId, cancellationToken);
        var leaves = view.Leaves;

        var filter = new LayoutBinFilter
        {
            ZoneIds = query.ZoneIds,
            AisleIds = query.AisleIds,
            RackIds = query.RackIds,
            Roles = ParseAll<LocationRole>(query.Roles),
            DisplayStates = ParseAll<LayoutDisplayState>(query.DisplayStates),
            VariantIds = query.VariantIds,
            OnlyWithStock = query.OnlyWithStock,
            OnlyEmpty = query.OnlyEmpty,
            Level = query.Level,
            OccupancyBand = Parse<LayoutOccupancyBand>(query.OccupancyBand),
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

        var totals = LayoutBinProjector.TotalsOf(leaves);
        var groups = LayoutBinProjector.GroupsOf(leaves, view.Locations, view.ElementByLocation);

        return new LayoutBinsDto(
            items, totals, groups.ByZone, groups.ByAisle, groups.ByRack, LayoutBinProjector.AttentionOf(totals, groups.ByZone));
    }

    // Ya validados: un valor vacío no filtra, como cuando el filtro era un solo texto.
    private static List<TEnum> ParseAll<TEnum>(IReadOnlyList<string> values)
        where TEnum : struct, Enum =>
        [.. values.Select(Parse<TEnum>).OfType<TEnum>()];

    private static TEnum? Parse<TEnum>(string? value)
        where TEnum : struct, Enum =>
        !string.IsNullOrEmpty(value) && LayoutEnumNames.TryParse<TEnum>(value, out var parsed) ? parsed : null;
}

/// <summary>Lo que salen de las tres consultas: las ubicaciones, el elemento del plano de cada una y las hojas ya proyectadas.</summary>
internal sealed record LayoutView(
    IReadOnlyList<LayoutLocationFact> Locations,
    IReadOnlyDictionary<Guid, LayoutElementDto> ElementByLocation,
    IReadOnlyList<LayoutLeaf> Leaves);

/// <summary>Carga ubicaciones, plano y saldos de la bodega (tres consultas) y los proyecta a hojas.</summary>
internal static class LayoutLeaves
{
    public static async Task<LayoutView> LoadAsync(
        IWarehouseLayoutReadStore store, Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
        await LoadAsync(
            store, tenantId, warehouseId, await store.ListLocationsAsync(tenantId, warehouseId, cancellationToken), cancellationToken);

    public static async Task<LayoutView> LoadAsync(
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
            .ToDictionary(element => element.LocationId!.Value);

        var leaves = LayoutBinProjector.Project(
            locations,
            elementByLocation.ToDictionary(entry => entry.Key, entry => entry.Value.Id),
            stock.ToDictionary(fact => fact.LocationId));
        return new LayoutView(locations, elementByLocation, leaves);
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
    IStockReadQueries stockQueries,
    IWmsCatalogReader catalog)
    : IQueryHandler<GetLayoutBinQuery, LayoutBinDetailDto>
{
    /// <summary>Cuántos movimientos recientes trae la ficha: los que caben en el panel de «Últimos movimientos» de la maqueta.</summary>
    internal const int RecentMovementsLimit = 10;

    public async Task<LayoutBinDetailDto> HandleAsync(GetLayoutBinQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.DocumentRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        await WmsWarehouseFilter.EnsureOwnedAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);

        var locations = await store.ListLocationsAsync(query.TenantId, query.WarehouseId, cancellationToken);
        var view = await LayoutLeaves.LoadAsync(store, query.TenantId, query.WarehouseId, locations, cancellationToken);
        var leaf = view.Leaves.FirstOrDefault(value => value.Location.Id == query.LocationId)
            ?? throw WmsNotFound.Location(query.LocationId);

        var byId = locations.ToDictionary(location => location.Id);
        string? AncestorCode(LocationKind kind) => leaf.AncestorIds
            .Select(id => byId[id])
            .FirstOrDefault(location => location.Kind == kind)?.Code;

        var balances = await store.ListBalancesAsync(query.TenantId, query.LocationId, cancellationToken);
        var units = await store.ListHandlingUnitsAsync(query.TenantId, query.LocationId, cancellationToken);

        // Reusa la lectura del ledger de GET /stock/movements (ya filtra origen o destino por ubicación y ordena del más nuevo al más
        // viejo): una sola consulta más, y sólo después de comprobar la bodega y la hoja.
        var movements = (await stockQueries.ListMovementsAsync(
            new MovementFilter(
                query.TenantId, query.WarehouseId, null, query.LocationId, null, null, null, null, null, null, null, RecentMovementsLimit),
            cancellationToken)).Rows;

        // Una sola llamada a Catalog para las variantes de los saldos y las de los movimientos.
        var variants = (await catalog.GetVariantsAsync(
            query.TenantId,
            [.. balances.Select(balance => balance.VariantId).Concat(movements.Select(movement => movement.VariantId)).Distinct()],
            cancellationToken))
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
            units.Select(unit => new LayoutBinHandlingUnitDto(unit.Id, unit.Code, unit.Status)).ToList(),
            movements.Select(movement =>
            {
                var variant = variants.GetValueOrDefault(movement.VariantId);
                return new LayoutBinMovementDto(
                    movement.Id,
                    movement.OccurredAt,
                    movement.Reason,
                    movement.Quantity,
                    movement.FromLocationCode,
                    movement.ToLocationCode,
                    movement.VariantId,
                    variant?.ProductName,
                    variant?.Code,
                    movement.LotCode);
            }).ToList());
    }
}
