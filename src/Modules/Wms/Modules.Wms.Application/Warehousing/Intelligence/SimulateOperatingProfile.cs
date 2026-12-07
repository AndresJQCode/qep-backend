using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Aplanada: la clave del mapa <c>errors</c> es <c>dataset</c> o <c>groupSizes[1]</c>, como el cuerpo.</summary>
public sealed record SimulateOperatingProfileQuery(
    Guid TenantId,
    Guid WarehouseId,
    OperatingProfileSettingsRequest? Profile,
    string? Dataset,
    string? Mode,
    string? Grouping,
    string? Route,
    string? Assignment,
    IReadOnlyList<int>? GroupSizes) : IQuery<OperatingProfileSimulationDto>;

/// <summary>Los parámetros de la simulación (spec 2026-12-07 §6.1): cada uno el nombre exacto de su enum. El perfil no se mira acá: lo
/// revisa <see cref="OperatingProfileDraftValidator"/> con sus propios códigos.</summary>
public sealed class SimulateOperatingProfileValidator : AbstractValidator<SimulateOperatingProfileQuery>
{
    private const int MaxGroupSizes = 5;
    private const int MaxGroupSize = 100;

    public SimulateOperatingProfileValidator()
    {
        RuleFor(query => query.Dataset).Custom((value, context) => CheckName<SimulationDataset>(value, "dataset", context));
        RuleFor(query => query.Mode).Custom((value, context) => CheckName<PickingMode>(value, "mode", context));
        RuleFor(query => query.Grouping).Custom((value, context) => CheckName<SimulationGrouping>(value, "grouping", context));
        RuleFor(query => query.Route).Custom((value, context) => CheckName<SimulationRoute>(value, "route", context));
        RuleFor(query => query.Assignment).Custom((value, context) => CheckName<SimulationAssignment>(value, "assignment", context));
        // Pedido por pedido no tiene tamaño de grupo (DV-9).
        RuleFor(query => query.GroupSizes)
            .Custom(CheckGroupSizes)
            .When(query => query.Mode is nameof(PickingMode.BatchSortAfter) or nameof(PickingMode.BatchSortOnCart));
    }

    // Por nombre y no con Enum.TryParse, que también aceptaría "0" o "ByZone,Balanced".
    private static void CheckName<TEnum>(string? value, string path, ValidationContext<SimulateOperatingProfileQuery> context)
        where TEnum : struct, Enum
    {
        var names = Enum.GetNames<TEnum>();
        if (value is null || !names.Contains(value, StringComparer.Ordinal))
        {
            context.AddFailure(path, $"Elige uno de: {string.Join(", ", names)}.");
        }
    }

    private static void CheckGroupSizes(IReadOnlyList<int>? sizes, ValidationContext<SimulateOperatingProfileQuery> context)
    {
        // Ninguno también vale: la pantalla pide sólo la línea base.
        if (sizes is null || sizes.Count > MaxGroupSizes)
        {
            context.AddFailure("groupSizes", $"Indica hasta {MaxGroupSizes} tamaños de grupo.");
            return;
        }

        var seen = new HashSet<int>();
        for (var index = 0; index < sizes.Count; index++)
        {
            if (sizes[index] is < 1 or > MaxGroupSize)
            {
                context.AddFailure($"groupSizes[{index}]", $"El tamaño va de 1 a {MaxGroupSize}.");
            }
            else if (!seen.Add(sizes[index]))
            {
                context.AddFailure($"groupSizes[{index}]", "Ese tamaño está repetido.");
            }
        }
    }
}

/// <summary>
/// <c>POST /warehouses/{warehouseId}/operating-profile/simulations</c> (spec 2026-12-07 §3.2 y §6.2). Reproduce los pedidos de un conjunto
/// del historial con el borrador del cuerpo. Es una consulta: nunca guarda ni audita. Orden: permiso → bodega del tenant (403) →
/// parámetros (<c>validation.failed</c>) → perfil (<c>wms.operating_profile.*</c>) → plano (<c>no_layout</c>) → conjunto
/// (<c>no_history</c>, <c>too_large</c>) → líneas (<c>no_layout</c> si ningún pedido está entero en el plano).
/// </summary>
public sealed class SimulateOperatingProfileHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IValidator<SimulateOperatingProfileQuery> validator,
    OperatingProfileDraftValidator drafts,
    IWarehouseLayoutReadStore layouts,
    IWarehouseShiftScheduleRepository schedules,
    ITenantClock tenantClock,
    IWarehouseIntelligenceReader history,
    IEquipmentRepository equipment,
    IWmsMemberDirectory members,
    IClock clock)
    : IQueryHandler<SimulateOperatingProfileQuery, OperatingProfileSimulationDto>
{
    public async Task<OperatingProfileSimulationDto> HandleAsync(
        SimulateOperatingProfileQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.IntelligenceRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        var warehouse = await warehouses.GetAsync(query.TenantId, new WarehouseId(query.WarehouseId), cancellationToken)
            ?? throw WmsAuthorization.Denied();
        await validator.ValidateAndThrowAsync(query, cancellationToken);
        var settings = await drafts.ValidateAsync(query.TenantId, warehouse, query.Profile, cancellationToken);

        var layout = await layouts.GetLayoutAsync(query.TenantId, query.WarehouseId, cancellationToken);
        if (layout.Building is null)
        {
            throw NoLayout();
        }

        var schedule = await schedules.FindAsync(query.TenantId, query.WarehouseId, cancellationToken);
        var zone = await ShiftZones.EffectiveAsync(tenantClock, query.TenantId, schedule, cancellationToken);
        var windows = await WindowsAsync(query, Enum.Parse<SimulationDataset>(query.Dataset!), zone, cancellationToken);
        var (from, to) = (windows[0].From, windows[^1].To);
        var (orders, lines) = await ReadAsync(query, from, to, cancellationToken);

        // M-8: un pedido sin líneas, o con alguna fuera del plano, no entra en la base ni en las corridas. Nunca se inventa una distancia.
        var index = LayoutRouteIndex.Build([.. warehouse.Locations.Select(RouteLocationFact.From)], layout);
        var linesByOrder = lines.ToLookup(line => line.OrderId);
        var simulated = orders
            .Where(order => linesByOrder[order.Id].Any()
                && linesByOrder[order.Id].All(line => index.TryGet(line.LocationId, out _)))
            .ToList();
        if (simulated.Count == 0)
        {
            throw NoLayout();
        }

        var days = windows
            .Select(window =>
            {
                var own = simulated.Where(order => order.ReleasedAt >= window.From && order.ReleasedAt < window.To).ToList();
                return new SimulationDay(window.Day, own, [.. own.SelectMany(order => linesByOrder[order.Id])]);
            })
            .Where(day => day.Orders.Count > 0)
            .ToList();

        var mode = Enum.Parse<PickingMode>(query.Mode!);
        var setup = new SimulationSetup(
            settings,
            index,
            await equipment.ListAsync(query.TenantId, query.WarehouseId, cancellationToken),
            await OperatorsAsync(query.TenantId, settings, cancellationToken),
            mode,
            Enum.Parse<SimulationGrouping>(query.Grouping!),
            Enum.Parse<SimulationRoute>(query.Route!),
            Enum.Parse<SimulationAssignment>(query.Assignment!),
            zone,
            schedule?.Shifts ?? []);

        var baseline = SimulationRecommender.Combine(setup, [.. days.Select(day => WarehouseSimulator.Baseline(setup, day))], true);
        var runs = WarehouseSimulator.GroupSizes(mode, query.GroupSizes)
            .Select(size => SimulationRecommender.Combine(setup, [.. days.Select(day => WarehouseSimulator.Run(setup, day, size))], false))
            .ToList();

        return new OperatingProfileSimulationDto(
            baseline,
            runs,
            SimulationRecommender.Recommend(runs, settings.Goals),
            simulated.Count,
            days.Sum(day => day.Lines.Count),
            orders.Count - simulated.Count,
            days.Count,
            from,
            to,
            WarehouseSimulator.RulesNotSimulated(settings));
    }

    private async Task<IReadOnlyList<SimulationWindow>> WindowsAsync(
        SimulateOperatingProfileQuery query, SimulationDataset dataset, TimeZoneInfo zone, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        DateOnly? peak = null;
        if (dataset == SimulationDataset.PeakDayOfMonth)
        {
            var search = SimulationDatasets.PeakSearch(now, zone);
            peak = await history.FindPeakDayAsync(
                query.TenantId, query.WarehouseId, search.From, search.To, zone.Id, cancellationToken);
        }

        var windows = SimulationDatasets.Resolve(dataset, now, zone, peak);
        return windows.Count > 0 ? windows : throw NoHistory();
    }

    /// <summary>Los topes (M-9) se miran antes de seguir: con demasiados pedidos las líneas ni se leen.</summary>
    private async Task<(IReadOnlyList<SimulationOrderFact> Orders, IReadOnlyList<SimulationLineFact> Lines)> ReadAsync(
        SimulateOperatingProfileQuery query, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var count = await history.CountOrdersAsync(query.TenantId, query.WarehouseId, from, to, cancellationToken);
        if (count == 0)
        {
            throw NoHistory();
        }

        if (count > SimulationAssumptions.MaxOrders)
        {
            throw TooLarge(count, null);
        }

        var orders = await history.ListOrdersAsync(query.TenantId, query.WarehouseId, from, to, cancellationToken);
        var lines = await history.ListPickLinesAsync(query.TenantId, [.. orders.Select(order => order.Id)], cancellationToken);
        return lines.Count > SimulationAssumptions.MaxLines ? throw TooLarge(orders.Count, lines.Count) : (orders, lines);
    }

    private async Task<IReadOnlyList<SimulationOperator>> OperatorsAsync(
        Guid tenantId, OperatingProfileSettings settings, CancellationToken cancellationToken)
    {
        var ids = settings.Operators.Select(item => item.MemberId).Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var active = await members.FindActiveAsync(tenantId, ids, cancellationToken);
        var names = await members.FindNamesAsync(tenantId, ids, cancellationToken);
        return
        [
            .. OperatingProfileResources.Pickers(settings, active).Select(picker => new SimulationOperator(
                picker.MemberId,
                names.TryGetValue(picker.MemberId, out var name) ? name : null,
                picker.ZoneLocationIds,
                picker.EquipmentTypeIds,
                picker.ShiftId)),
        ];
    }

    private static WmsDomainException NoLayout() =>
        new(WmsErrorCodes.SimulationNoLayout, "El plano de la bodega no cubre las ubicaciones que hay que recorrer.");

    private static WmsDomainException NoHistory() =>
        new(WmsErrorCodes.SimulationNoHistory, "No hay pedidos en el período elegido.");

    private static SimulationTooLargeException TooLarge(int orders, int? lines) =>
        new(orders, lines, SimulationAssumptions.MaxOrders, SimulationAssumptions.MaxLines);
}
