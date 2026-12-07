using System.Globalization;
using Modules.Wms.Domain.Shifts;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Quien puede recoger. Sin nombre ni membresía es el operario anónimo de un perfil sin operarios.</summary>
internal sealed record SimulationOperator(
    Guid? MemberId,
    string? Name,
    IReadOnlyList<Guid> ZoneLocationIds,
    IReadOnlyList<Guid> EquipmentTypeIds,
    Guid? ShiftId = null);

/// <summary>Lo que no cambia entre corridas. <c>Equipment</c> son los de la bodega (el perfil elige cuáles cuentan), <c>Operators</c>
/// los que recogen, en el orden del perfil, y <c>Shifts</c> los turnos del horario de la bodega (vacío sin horario).</summary>
internal sealed record SimulationSetup(
    OperatingProfileSettings Profile,
    LayoutRouteIndex Index,
    IReadOnlyList<Equipment> Equipment,
    IReadOnlyList<SimulationOperator> Operators,
    PickingMode Mode,
    SimulationGrouping Grouping,
    SimulationRoute Route,
    SimulationAssignment Assignment,
    TimeZoneInfo Zone,
    IReadOnlyList<WarehouseShift> Shifts);

/// <summary>Un día del conjunto. Todas las líneas tienen que ser de ubicaciones que estén en el plano.</summary>
internal sealed record SimulationDay(
    DateOnly Date,
    IReadOnlyList<SimulationOrderFact> Orders,
    IReadOnlyList<SimulationLineFact> Lines);

/// <summary>Un viaje simulado. <c>FinishedAt</c> incluye la clasificación: es cuando sus pedidos quedan listos. <c>ReadyAt</c> es cuando su
/// grupo quedó listo, <c>BusyMinutes</c> lo que ocupa a quien recoge (con la clasificación si es en el equipo), <c>PickingMinutes</c> su
/// recorrido y <c>Units</c> las unidades que lleva a clasificar: la hora pico se mide con ellos.</summary>
internal sealed record SimulationTrip(
    IReadOnlyList<Guid> OrderIds,
    IReadOnlyList<Guid> LineIds,
    Guid? EquipmentId,
    Guid? MemberId,
    decimal DistanceM,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    DateTimeOffset ReadyAt,
    decimal BusyMinutes,
    decimal PickingMinutes,
    int Units);

/// <summary>Lo que la hora pico de un día pide y lo que hay: operarios cuyo turno la cubre, unidades de equipo de la modalidad y las
/// unidades que llegan a clasificar.</summary>
internal sealed record PeakUse(
    DateOnly Day,
    int OperatorsNeeded,
    int OperatorsAvailable,
    int EquipmentNeeded,
    int EquipmentAvailable,
    int SortingUnits);

internal sealed record OperatorDayLoad(Guid? MemberId, string? Name, int Trips, int Lines, decimal Minutes);

/// <summary>Una corrida de un día, sin redondear: <see cref="SimulationRecommender"/> junta los días y redondea. <c>Groups</c> son los
/// grupos formados (antes de partir por zona o por capacidad), <c>GroupedOrders</c> sus pedidos y <c>Shortfalls</c> cuántos pedidos le
/// faltaron a los grupos frente al tamaño pedido, por causa.</summary>
internal sealed record DayRun(
    int GroupSize,
    int Lines,
    decimal DistanceM,
    decimal PickingMinutes,
    decimal SortingMinutes,
    int CutoffOrders,
    int CutoffMet,
    IReadOnlyList<OperatorDayLoad> OperatorLoad,
    int RulesBroken,
    IReadOnlyList<string> DiscardReasons,
    IReadOnlyList<SimulationTrip> Trips,
    int Groups,
    int GroupedOrders,
    IReadOnlyDictionary<string, int> Shortfalls,
    PeakUse? Peak)
{
    /// <summary>Nulo sin horarios de corte: no hay cumplimiento que medir.</summary>
    public decimal? CutoffCompliancePct => CutoffOrders == 0 ? null : CutoffMet * 100m / CutoffOrders;
}

/// <summary>
/// El simulador de estrategias de picking (spec 2026-12-07 §6.3). Puro y determinista: no lee el reloj ni usa azar, y todo orden lleva
/// desempate total (<c>Path</c>, liberación, id). Es un modelo para comparar estrategias, no una promesa de metros ni de minutos.
/// </summary>
internal static class WarehouseSimulator
{
    // Las cuatro restricciones fijas: no son reglas del catálogo, así que viajan como código y no se prenden ni se apagan.
    public const string EquipmentCapacity = "equipment_capacity";
    public const string EquipmentRestrictions = "equipment_restrictions";
    public const string OperatorZones = "operator_zones";
    public const string OperatorEquipment = "operator_equipment";
    public const string MaxOrdersPerGroup = "max_orders_per_group";
    public const string SortingPositions = "sorting_positions";
    public const string EquipmentCompartments = "equipment_compartments";
    public const string NoSortingZone = DiagnosisCodes.NoSortingZone;
    public const string NoEquipmentForMode = DiagnosisCodes.NoEquipmentForMode;

    // Lo que acorta un grupo frente al tamaño pedido. equipment_compartments es también un motivo de descarte.
    public const string MaxWait = "max_wait";
    public const string SortingCapacity = "sorting_capacity";
    public const string EquipmentWeight = "equipment_weight";
    public const string EquipmentVolume = "equipment_volume";

    /// <summary>El desempate entre causas con los mismos pedidos faltantes.</summary>
    public static IReadOnlyList<string> LimitOrder { get; } =
        [MaxWait, SortingCapacity, EquipmentWeight, EquipmentVolume, EquipmentCompartments];

    private static readonly string[] ReasonOrder =
    [
        EquipmentCapacity,
        EquipmentRestrictions,
        OperatorZones,
        OperatorEquipment,
        MaxOrdersPerGroup,
        SortingPositions,
        EquipmentCompartments,
        NoSortingZone,
        NoEquipmentForMode,
    ];

    // Las reglas del catálogo que el cálculo aplica; las demás prendidas salen en RulesNotSimulated. ReleaseOnMaxWait se cumple
    // siempre: M-10 limita cada grupo a la espera máxima con o sin la regla.
    private static readonly string[] Simulated =
    [
        OperatingProfileResources.UrgentOrdersFirst,
        OperatingProfileResources.NoMixCutoffs,
        OperatingProfileResources.ReleaseOnMaxWait,
    ];

    /// <summary>Un pedido por viaje no tiene tamaño de grupo (DV-9).</summary>
    public static IReadOnlyList<int> GroupSizes(PickingMode mode, IReadOnlyList<int>? requested) =>
        mode == PickingMode.SingleOrder ? [1] : [.. (requested ?? []).Distinct().Order()];

    /// <summary>Las reglas activas que la simulación no mira (M-12), en el orden del catálogo.</summary>
    public static IReadOnlyList<string> RulesNotSimulated(OperatingProfileSettings profile) =>
        [.. OperatingProfileCatalog.Rules.Select(rule => rule.Key).Where(key => profile.Rules.Contains(key) && !Simulated.Contains(key))];

    /// <summary>Los motivos de descarte sin repetir y en un orden fijo: las restricciones fijas y después los demás.</summary>
    public static IReadOnlyList<string> OrderReasons(IEnumerable<string> reasons)
    {
        var present = reasons.ToHashSet(StringComparer.Ordinal);
        return [.. ReasonOrder.Where(present.Contains)];
    }

    /// <summary>La operación de hoy con los mismos pedidos: uno por viaje, por <c>Path</c>, a pie y sin aplicar reglas ni
    /// restricciones.</summary>
    public static DayRun Baseline(SimulationSetup setup, SimulationDay day)
    {
        ArgumentNullException.ThrowIfNull(setup);
        var baseline = setup with
        {
            Profile = setup.Profile with { Rules = [] },
            Equipment = [],
            Mode = PickingMode.SingleOrder,
            Assignment = SimulationAssignment.Balanced,
        };
        return Simulate(baseline, day, 1, PickRouteKind.Path, enforceConstraints: false);
    }

    public static DayRun Run(SimulationSetup setup, SimulationDay day, int groupSize)
    {
        ArgumentNullException.ThrowIfNull(setup);
        return Simulate(
            setup,
            day,
            groupSize,
            setup.Route == SimulationRoute.SShape ? PickRouteKind.SShape : PickRouteKind.Shortest,
            enforceConstraints: true);
    }

    /// <summary>M-23: los equipos del perfil con el modo de la corrida, sin tope de peso primero, luego el de más peso, código e id. El
    /// primero es el equipo tope: el que acorta los grupos al armarlos.</summary>
    public static IReadOnlyList<Equipment> Candidates(SimulationSetup setup) =>
        [.. OperatingProfileResources.UsableEquipment(setup.Profile, setup.Equipment)
            .Where(item => item.PickingModes.Contains(setup.Mode))
            .OrderBy(item => item.MaxWeightKg is null ? 0 : 1)
            .ThenByDescending(item => item.MaxWeightKg)
            .ThenBy(item => item.Code, StringComparer.Ordinal)
            .ThenBy(item => item.Id)];

    /// <summary>La duración de unos minutos con fracción.</summary>
    public static TimeSpan Minutes(decimal minutes) => TimeSpan.FromTicks((long)(minutes * TimeSpan.TicksPerMinute));

    /// <summary>Quien cuenta como disponible en una hora: los operarios reales (el anónimo de un perfil sin operarios no) sin turno, con
    /// un turno que ya no está en el horario (el perfil tolera ids borrados) o cuyo turno la cubre entera, empezando ese día o el
    /// anterior.</summary>
    private static int OperatorsCovering(SimulationSetup setup, DateOnly day, SimulationPeak hour) =>
        setup.Operators.Count(who =>
        {
            var shift = setup.Shifts.FirstOrDefault(item => item.Id == who.ShiftId);
            return shift is null
                || new[] { day.AddDays(-1), day }
                    .SelectMany(start => ShiftScheduleCalculator.OccurrencesOn([shift], start, setup.Zone))
                    .Any(occurrence => occurrence.Start <= hour.Start && occurrence.End >= hour.End);
        });

    private static PeakUse? PeakOf(SimulationSetup setup, DateOnly day, IReadOnlyList<SimulationTrip> trips) =>
        SimulationPeakHour.Find(day, trips, setup.Zone) is { } hour
            ? new PeakUse(
                day,
                hour.Trips,
                OperatorsCovering(setup, day, hour),
                hour.EquipmentTrips,
                Candidates(setup).Sum(item => item.Quantity),
                hour.SortingUnits)
            : null;

    private static DayRun Simulate(
        SimulationSetup setup, SimulationDay day, int groupSize, PickRouteKind route, bool enforceConstraints)
    {
        ArgumentNullException.ThrowIfNull(day);

        var run = new RunState(setup, day.Date, groupSize, enforceConstraints);
        var orders = Orders(setup, day);
        var candidates = Candidates(setup).ToList();
        run.CheckRun(candidates.Count);
        var (groups, shortfalls) = Group(setup, orders, groupSize, candidates.Count > 0 ? candidates[0] : null);

        // Los grupos salen a la cola cuando llega su último pedido; OrderBy es estable y conserva el orden en que se armaron.
        foreach (var group in groups.OrderBy(group => group.Max(order => order.ReleasedAt)))
        {
            var ready = group.Max(order => order.ReleasedAt);
            foreach (var part in Partition(setup.Assignment, group))
            {
                var equipment = run.ChooseEquipment(candidates, part);
                foreach (var trip in run.SplitByCapacity(equipment, part))
                {
                    run.Walk(trip, equipment, ready, route);
                }
            }
        }

        return run.Result(orders, groups, shortfalls);
    }

    private static List<SimOrder> Orders(SimulationSetup setup, SimulationDay day)
    {
        var cutoffs = setup.Profile.CutoffTimes
            .Select(time => TimeOnly.ParseExact(time, "HH:mm", CultureInfo.InvariantCulture))
            .Order()
            .ToList();
        var lines = day.Lines
            .Select(line => setup.Index.TryGet(line.LocationId, out var stop)
                ? new SimLine(line, stop)
                : throw new ArgumentException("Every simulated line must be on the layout.", nameof(day)))
            .GroupBy(line => line.Fact.OrderId)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(line => line.Stop.Path, StringComparer.Ordinal).ThenBy(line => line.Fact.LineId).ToList());

        return
        [
            .. day.Orders
                .Where(order => lines.ContainsKey(order.Id))
                .OrderBy(order => order.ReleasedAt)
                .ThenBy(order => order.Id)
                .Select(order => new SimOrder(
                    order.Id,
                    order.ReleasedAt,
                    order.Urgent,
                    CutoffOf(order.ReleasedAt, cutoffs, setup.Zone),
                    lines[order.Id])),
        ];
    }

    /// <summary>El primer corte local en o después de la liberación; pasado el último, el primero del día siguiente (M-13).</summary>
    private static DateTimeOffset? CutoffOf(DateTimeOffset releasedAt, List<TimeOnly> cutoffs, TimeZoneInfo zone)
    {
        if (cutoffs.Count == 0)
        {
            return null;
        }

        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(releasedAt, zone).DateTime);
        foreach (var time in cutoffs)
        {
            var cutoff = ShiftScheduleCalculator.ToUtc(day, time, zone);
            if (cutoff >= releasedAt)
            {
                return cutoff;
            }
        }

        return ShiftScheduleCalculator.ToUtc(day.AddDays(1), cutoffs[0], zone);
    }

    /// <summary>El tope fijo de un grupo en los modos de lote, con su causa: la zona de clasificación (clasificando después) o los
    /// compartimientos del equipo tope (clasificando en el equipo). Acorta, no descarta.</summary>
    private static (int Cap, string? Cause) FixedCap(SimulationSetup setup, Equipment? capEquipment, int groupSize)
    {
        if (setup.Mode == PickingMode.BatchSortAfter && setup.Profile.Sorting is { } sorting)
        {
            var sortingCap = Math.Max(1, Math.Min(sorting.MaxOrdersPerGroup, sorting.Positions / Math.Max(1, sorting.SimultaneousGroups)));
            return sortingCap < groupSize ? (sortingCap, SortingCapacity) : (groupSize, null);
        }

        return setup.Mode == PickingMode.BatchSortOnCart && capEquipment?.Compartments is { } compartments && compartments < groupSize
            ? (Math.Max(1, compartments), EquipmentCompartments)
            : (groupSize, null);
    }

    /// <summary>M-10: la semilla es el pedido más antiguo sin grupo y sólo la acompañan los liberados dentro de la espera máxima, mientras
    /// quepan en el tope fijo y en el peso y el volumen del equipo tope. La semilla entra siempre (si sola no cabe, el viaje se parte).
    /// De cada grupo corto se anota cuántos pedidos le faltaron y por qué.</summary>
    private static (List<List<SimOrder>> Groups, Dictionary<string, int> Shortfalls) Group(
        SimulationSetup setup, List<SimOrder> orders, int groupSize, Equipment? capEquipment)
    {
        var urgentAlone = setup.Profile.Rules.Contains(OperatingProfileResources.UrgentOrdersFirst);
        var sameCutoff = setup.Grouping == SimulationGrouping.Cutoff
            || setup.Profile.Rules.Contains(OperatingProfileResources.NoMixCutoffs);
        var wait = TimeSpan.FromMinutes(setup.Profile.MaxGroupWaitMin);
        var (cap, capCause) = FixedCap(setup, capEquipment, groupSize);

        var pending = orders.ToList();
        var groups = new List<List<SimOrder>>();
        var shortfalls = new Dictionary<string, int>(StringComparer.Ordinal);
        while (pending.Count > 0)
        {
            var seed = pending[0];
            pending.RemoveAt(0);
            var group = new List<SimOrder> { seed };
            // El urgente que va solo por regla no es un grupo acortado.
            if (groupSize > 1 && !(urgentAlone && seed.Urgent))
            {
                var window = pending.Where(order => order.ReleasedAt <= seed.ReleasedAt + wait
                    && !(urgentAlone && order.Urgent)
                    && (!sameCutoff || order.Cutoff == seed.Cutoff));
                var chosen = new List<SimOrder>();
                var (weight, volume) = (seed.WeightKg, seed.VolumeL);
                var (tooHeavy, tooBulky) = (0, 0);
                foreach (var candidate in Closest(setup.Grouping, seed, window))
                {
                    if (chosen.Count + 1 >= cap)
                    {
                        break;
                    }

                    if (capEquipment?.MaxWeightKg is { } maxWeight && weight + candidate.WeightKg > maxWeight)
                    {
                        tooHeavy++;
                    }
                    else if (capEquipment?.MaxVolumeL is { } maxVolume && volume + candidate.VolumeL > maxVolume)
                    {
                        tooBulky++;
                    }
                    else
                    {
                        chosen.Add(candidate);
                        weight += candidate.WeightKg;
                        volume += candidate.VolumeL;
                    }
                }

                group.AddRange(chosen.OrderBy(order => order.ReleasedAt).ThenBy(order => order.Id));
                pending.RemoveAll(chosen.Contains);

                var missing = groupSize - group.Count;
                if (missing > 0)
                {
                    var cause = capCause is not null && group.Count >= cap ? capCause
                        : tooHeavy + tooBulky > 0 ? (tooHeavy >= tooBulky ? EquipmentWeight : EquipmentVolume)
                        : MaxWait;
                    shortfalls[cause] = shortfalls.GetValueOrDefault(cause) + missing;
                }
            }

            groups.Add(group);
        }

        return (groups, shortfalls);
    }

    private static IOrderedEnumerable<SimOrder> Closest(SimulationGrouping grouping, SimOrder seed, IEnumerable<SimOrder> window) =>
        grouping switch
        {
            SimulationGrouping.Cutoff => window.OrderBy(order => order.Cutoff).ThenBy(order => order.ReleasedAt).ThenBy(order => order.Id),
            SimulationGrouping.SharedProducts => window
                .OrderByDescending(order => Jaccard(seed.Variants, order.Variants))
                .ThenBy(order => PickRoutes.Between(seed.Centroid, order.Centroid))
                .ThenBy(order => order.ReleasedAt)
                .ThenBy(order => order.Id),
            _ => window
                .OrderBy(order => PickRoutes.Between(seed.Centroid, order.Centroid))
                .ThenBy(order => order.ReleasedAt)
                .ThenBy(order => order.Id),
        };

    private static decimal Jaccard(HashSet<Guid> first, HashSet<Guid> second)
    {
        var shared = first.Count(second.Contains);
        var union = first.Count + second.Count - shared;
        return union == 0 ? 0m : (decimal)shared / union;
    }

    private static IEnumerable<List<Portion>> Partition(SimulationAssignment assignment, List<SimOrder> group)
    {
        var portions = group.Select(order => new Portion(order, order.Lines)).ToList();
        if (assignment != SimulationAssignment.ByZone)
        {
            return [portions];
        }

        return group
            .SelectMany(order => order.Lines)
            .GroupBy(line => line.Stop.ZoneId)
            .OrderBy(zone => zone.Select(line => line.Stop.Path).Min(StringComparer.Ordinal), StringComparer.Ordinal)
            .Select(zone => portions
                .Select(portion => portion with { Lines = [.. portion.Lines.Where(line => line.Stop.ZoneId == zone.Key)] })
                .Where(portion => portion.Lines.Count > 0)
                .ToList());
    }

    private sealed record SimLine(SimulationLineFact Fact, RouteStop Stop)
    {
        // Una medida que falta cuenta como 0: el diagnóstico es quien la avisa.
        public decimal WeightKg => Fact.Quantity * (Fact.WeightKg ?? 0m);

        public decimal VolumeL => Fact.Quantity * (Fact.VolumeM3 ?? 0m) * 1000m;
    }

    private sealed class SimOrder(Guid id, DateTimeOffset releasedAt, bool urgent, DateTimeOffset? cutoff, List<SimLine> lines)
    {
        public Guid Id { get; } = id;

        public DateTimeOffset ReleasedAt { get; } = releasedAt;

        public bool Urgent { get; } = urgent;

        public DateTimeOffset? Cutoff { get; } = cutoff;

        public List<SimLine> Lines { get; } = lines;

        public decimal WeightKg { get; } = lines.Sum(line => line.WeightKg);

        public decimal VolumeL { get; } = lines.Sum(line => line.VolumeL);

        public HashSet<Guid> Variants { get; } = [.. lines.Select(line => line.Fact.VariantId)];

        public RoutePoint Centroid { get; } =
            new(lines.Average(line => line.Stop.Point.X), lines.Average(line => line.Stop.Point.Z));

        public DateTimeOffset? FinishedAt { get; set; }
    }

    /// <summary>Las líneas de un pedido que van en un viaje.</summary>
    private sealed record Portion(SimOrder Order, List<SimLine> Lines);

    private sealed class Picker(SimulationOperator who, DateTimeOffset freeAt)
    {
        public SimulationOperator Who { get; } = who;

        public DateTimeOffset FreeAt { get; set; } = freeAt;

        public decimal Minutes { get; set; }

        public int Trips { get; set; }

        public int Lines { get; set; }
    }

    /// <summary>El estado de una corrida: operarios, acumulados y restricciones rotas. Los pedidos son propios de cada corrida.</summary>
    private sealed class RunState
    {
        private readonly SimulationSetup _setup;
        private readonly DateOnly _day;
        private readonly int _groupSize;
        private readonly bool _enforceConstraints;
        private readonly List<Picker> _pickers;
        private readonly List<string> _reasons = [];
        private readonly List<SimulationTrip> _trips = [];
        private int _rulesBroken;
        private decimal _distance;
        private decimal _picking;
        private decimal _sorting;

        public RunState(SimulationSetup setup, DateOnly day, int groupSize, bool enforceConstraints)
        {
            _setup = setup;
            _day = day;
            _groupSize = groupSize;
            _enforceConstraints = enforceConstraints;
            var start = ShiftScheduleCalculator.ToUtc(day, TimeOnly.MinValue, setup.Zone);
            IReadOnlyList<SimulationOperator> bag = setup.Operators.Count > 0 ? setup.Operators : [new(null, null, [], [])];
            _pickers = [.. bag.Select(who => new Picker(who, start))];
        }

        /// <summary>Lo que descarta la corrida entera sin ser una regla del catálogo (M-12).</summary>
        public void CheckRun(int equipmentForTheMode)
        {
            var sorting = _setup.Profile.Sorting;
            if (_setup.Mode == PickingMode.SingleOrder)
            {
                return;
            }

            if (_setup.Mode == PickingMode.BatchSortAfter && sorting is null)
            {
                _reasons.Add(NoSortingZone);
            }

            if (equipmentForTheMode == 0)
            {
                _reasons.Add(NoEquipmentForMode);
            }
        }

        /// <summary>M-23: el primero que cumple sus restricciones; sin equipo con el modo, a pie.</summary>
        public Equipment? ChooseEquipment(List<Equipment> candidates, List<Portion> part)
        {
            if (candidates.Count == 0)
            {
                return null;
            }

            var chosen = candidates[0];
            if (_enforceConstraints)
            {
                var lines = part.SelectMany(portion => portion.Lines).ToList();
                var able = candidates.FirstOrDefault(item => item.Restrictions.All(restriction => restriction switch
                {
                    EquipmentRestriction.FloorLevelOnly => lines.All(line => line.Stop.Level == 1),
                    EquipmentRestriction.NoRackAisles => !lines.Any(line => line.Stop.InRackOrAisle),
                    EquipmentRestriction.NoFragile => !lines.Any(line => line.Fact.IsFragile),
                    // El perfil no dice quién está certificado.
                    _ => true,
                }));
                if (able is null)
                {
                    Break(EquipmentRestrictions);
                }
                else
                {
                    chosen = able;
                }
            }

            return chosen;
        }

        /// <summary>§6.3 paso 3: se parte por pedidos; un pedido que solo no cabe, por líneas si la política lo deja.</summary>
        public List<List<Portion>> SplitByCapacity(Equipment? equipment, List<Portion> part)
        {
            if (equipment is null
                || (equipment.MaxWeightKg is null && equipment.MaxVolumeL is null)
                || !_enforceConstraints)
            {
                return [part];
            }

            var trips = new List<List<Portion>>();
            var current = new List<Portion>();

            bool Fits(IEnumerable<SimLine> lines) =>
                (equipment.MaxWeightKg is not { } weight || lines.Sum(line => line.WeightKg) <= weight)
                && (equipment.MaxVolumeL is not { } volume || lines.Sum(line => line.VolumeL) <= volume);

            bool FitsWithCurrent(IEnumerable<SimLine> lines) => Fits([.. current.SelectMany(portion => portion.Lines), .. lines]);

            void Close()
            {
                if (current.Count > 0)
                {
                    trips.Add(current);
                    current = [];
                }
            }

            foreach (var portion in part)
            {
                if (FitsWithCurrent(portion.Lines))
                {
                    current.Add(portion);
                }
                else if (Fits(portion.Lines))
                {
                    Close();
                    current.Add(portion);
                }
                else if (CanSplit())
                {
                    var taken = new List<SimLine>();
                    foreach (var line in portion.Lines)
                    {
                        if (!FitsWithCurrent([.. taken, line]))
                        {
                            if (taken.Count > 0)
                            {
                                current.Add(portion with { Lines = taken });
                                taken = [];
                            }

                            Close();
                        }

                        taken.Add(line);
                        if (!Fits([line]))
                        {
                            Break(EquipmentCapacity);
                        }
                    }

                    current.Add(portion with { Lines = taken });
                }
                else
                {
                    Break(EquipmentCapacity);
                    Close();
                    current.Add(portion);
                    Close();
                }
            }

            Close();
            return trips;
        }

        public void Walk(List<Portion> trip, Equipment? equipment, DateTimeOffset ready, PickRouteKind route)
        {
            // El equipo elegido por restricciones puede tener menos compartimientos que el tope con que se armó el grupo.
            if (_setup.Mode == PickingMode.BatchSortOnCart
                && equipment?.Compartments is { } compartments
                && trip.Select(portion => portion.Order.Id).Distinct().Count() > compartments)
            {
                _reasons.Add(EquipmentCompartments);
            }

            var lines = trip.SelectMany(portion => portion.Lines).ToList();
            var stops = lines.Select(line => line.Stop).DistinctBy(stop => stop.LocationId).ToList();
            var distance = PickRoutes.Distance(route, _setup.Index.Depot, stops, _setup.Index.Aisles);
            var picking = (distance / SimulationAssumptions.WalkingMetersPerMinute)
                + SimulationAssumptions.MinutesPerTrip
                + (SimulationAssumptions.MinutesPerStop * stops.Count)
                + (SimulationAssumptions.MinutesPerLine * lines.Count);
            var sorting = SortingMinutes(lines);

            // Clasificar sobre el carro ocupa a quien recoge; clasificar después lo hace otra persona, sin cola.
            var busy = _setup.Mode == PickingMode.BatchSortOnCart ? picking + sorting : picking;
            var picker = ChoosePicker(lines, equipment);
            var start = picker.FreeAt > ready ? picker.FreeAt : ready;
            var finish = start + Minutes(picking + sorting);

            picker.FreeAt = start + Minutes(busy);
            picker.Minutes += busy;
            picker.Trips++;
            picker.Lines += lines.Count;
            _distance += distance;
            _picking += picking;
            _sorting += sorting;
            foreach (var portion in trip)
            {
                if (portion.Order.FinishedAt is not { } finished || finished < finish)
                {
                    portion.Order.FinishedAt = finish;
                }
            }

            _trips.Add(new SimulationTrip(
                [.. trip.Select(portion => portion.Order.Id)],
                [.. lines.Select(line => line.Fact.LineId)],
                equipment?.Id,
                picker.Who.MemberId,
                distance,
                start,
                finish,
                ready,
                busy,
                picking,
                (int)lines.Sum(line => Math.Ceiling(line.Fact.Quantity))));
        }

        public DayRun Result(List<SimOrder> orders, List<List<SimOrder>> groups, Dictionary<string, int> shortfalls)
        {
            var margin = TimeSpan.FromMinutes(_setup.Profile.CutoffMarginMin);
            var withCutoff = orders.Where(order => order.Cutoff is not null).ToList();
            return new DayRun(
                _groupSize,
                orders.Sum(order => order.Lines.Count),
                _distance,
                _picking,
                _sorting,
                withCutoff.Count,
                withCutoff.Count(order => order.FinishedAt <= order.Cutoff - margin),
                [.. _pickers.Select(picker => new OperatorDayLoad(
                    picker.Who.MemberId, picker.Who.Name, picker.Trips, picker.Lines, picker.Minutes))],
                _rulesBroken,
                OrderReasons(_reasons),
                _trips,
                groups.Count,
                groups.Sum(group => group.Count),
                shortfalls,
                PeakOf(_setup, _day, _trips));
        }

        private void Break(string constraint)
        {
            _rulesBroken++;
            _reasons.Add(constraint);
        }

        // KeepWholesaleWhole se simula como SplitAny: el pedido simulado no trae su tipo (SimulationOrderFact), así que no se sabe cuál
        // es mayorista.
        private bool CanSplit() => _setup.Profile.SplitPolicy is "SplitAny" or "KeepWholesaleWhole";

        private decimal SortingMinutes(List<SimLine> lines) =>
            _setup.Mode switch
            {
                PickingMode.BatchSortAfter when _setup.Profile.Sorting is { UnitsPerHour: > 0 } sorting =>
                    lines.Sum(line => Math.Ceiling(line.Fact.Quantity)) * 60m / sorting.UnitsPerHour,
                PickingMode.BatchSortOnCart => SimulationAssumptions.OnCartSortingMinutesPerLine * lines.Count,
                _ => 0m,
            };

        /// <summary>M-11: entre los habilitados, el que se libera antes; sin ninguno se rompe la restricción y va el que se libera
        /// antes.</summary>
        private Picker ChoosePicker(List<SimLine> lines, Equipment? equipment)
        {
            var zones = lines
                .Select(line => _setup.Index.ZonesOf(line.Stop.LocationId))
                .Where(chain => chain.Count > 0)
                .ToList();
            bool KnowsZones(Picker picker) =>
                !_enforceConstraints || zones.All(chain => OperatingProfileResources.CoversZone(picker.Who.ZoneLocationIds, chain));

            bool KnowsEquipment(Picker picker) =>
                !_enforceConstraints
                || equipment is null
                || picker.Who.EquipmentTypeIds.Count == 0
                || picker.Who.EquipmentTypeIds.Contains(equipment.TypeId);

            var able = _pickers.Where(picker => KnowsZones(picker) && KnowsEquipment(picker)).ToList();
            if (able.Count == 0)
            {
                var zoneCovered = _pickers.Any(KnowsZones);
                var equipmentCovered = _pickers.Any(KnowsEquipment);
                // Si cada condición la cumple alguien pero nadie las dos, las dos quedan rotas.
                var onlyTogether = zoneCovered && equipmentCovered;
                if (!zoneCovered || onlyTogether)
                {
                    Break(OperatorZones);
                }

                if (!equipmentCovered || onlyTogether)
                {
                    Break(OperatorEquipment);
                }

                able = _pickers;
            }

            // OrderBy es estable: el último desempate es el orden del perfil.
            return able.OrderBy(picker => picker.FreeAt).ThenBy(picker => picker.Minutes).First();
        }
    }
}
