using System.Text.Json;
using Modules.Wms.Application;
using Modules.Wms.Domain.Shifts;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Warehousing.Intelligence;

/// <summary>Spec 2026-12-07 (diagnóstico y simulación) §6.3 y M-10 a M-13: cómo se arma, se reparte y se mide una corrida.</summary>
public sealed class WarehouseSimulatorTests
{
    private static readonly DateOnly Day = new(2026, 12, 6);

    /// <summary>Dos zonas con una estantería cada una; el depósito es la esquina (0, 0). A1..A4 quedan en x = 1, 3, 5, 7 y C1 en x = 21,
    /// todos en z = 10,5.</summary>
    private sealed class Floor
    {
        private readonly List<SimulationOrderFact> _orders = [];
        private readonly List<SimulationLineFact> _lines = [];

        public Floor()
        {
            ZoneA = Plan.Location("ZA", LocationKind.Zone);
            ZoneC = Plan.Location("ZC", LocationKind.Zone);
            var rackA = Plan.Location("RA", LocationKind.Rack, ZoneA);
            var rackC = Plan.Location("RC", LocationKind.Rack, ZoneC);
            A = [.. Enumerable.Range(1, 4).Select(i => Plan.Location($"A{i}", LocationKind.Bin, rackA, allowsPicking: true))];
            C = Plan.Location("C1", LocationKind.Bin, rackC, allowsPicking: true);
            Plan.Element(rackA, 0, 10, width: 8, depth: 1, positions: 4);
            Plan.Element(rackC, 20, 10, width: 2, depth: 1, positions: 1);
        }

        public PlanBuilder Plan { get; } = new();

        public Guid ZoneA { get; }

        public Guid ZoneC { get; }

        public List<Guid> A { get; }

        public Guid C { get; }

        public List<Equipment> Equipment { get; } = [ProfileSamples.Equipment()];

        public List<SimulationOperator> Operators { get; } = [];

        public List<WarehouseShift> Shifts { get; } = [];

        public OperatingProfileSettings Profile { get; set; } = ProfileSamples.Settings();

        public PickingMode Mode { get; set; } = PickingMode.BatchSortAfter;

        public SimulationGrouping Grouping { get; set; } = SimulationGrouping.Proximity;

        public SimulationAssignment Assignment { get; set; } = SimulationAssignment.Balanced;

        public bool WithSorting { get; set; } = true;

        public SortingSettings Sorting { get; set; } = ProfileSamples.Sorting(null);

        public static Guid Id(int number) => new($"00000000-0000-0000-0000-{number:D12}");

        public Guid Order(int number, string releasedAt = "08:00", bool urgent = false)
        {
            var release = new DateTimeOffset(Day.ToDateTime(TimeOnly.Parse(releasedAt, System.Globalization.CultureInfo.InvariantCulture)), TimeSpan.Zero);
            _orders.Add(new SimulationOrderFact(Id(number), release, urgent));
            return Id(number);
        }

        public Guid Line(
            Guid order, Guid location, decimal quantity = 1, decimal? weightKg = null, Guid? variant = null, bool fragile = false,
            decimal? volumeM3 = null)
        {
            var id = Id(1000 + _lines.Count);
            _lines.Add(new SimulationLineFact(id, order, variant ?? Guid.NewGuid(), location, quantity, weightKg, volumeM3, fragile));
            return id;
        }

        public SimulationSetup Setup() =>
            new(
                Profile with { EquipmentIds = [.. Equipment.Select(item => item.Id)], Sorting = WithSorting ? Sorting : null },
                Plan.Index(),
                Equipment,
                Operators,
                Mode,
                Grouping,
                SimulationRoute.Shortest,
                Assignment,
                TimeZoneInfo.Utc,
                Shifts);

        public SimulationDay Facts() => new(Day, _orders, _lines);

        public SimulationDay ReversedFacts() => new(Day, [.. Enumerable.Reverse(_orders)], [.. Enumerable.Reverse(_lines)]);

        public DayRun Run(int groupSize) => WarehouseSimulator.Run(Setup(), Facts(), groupSize);
    }

    private static List<string> Groups(DayRun run) =>
        [.. run.Trips.Select(trip => string.Join("+", trip.OrderIds.Select(id => int.Parse(id.ToString()[24..], System.Globalization.CultureInfo.InvariantCulture)).Order()))];

    [Fact]
    public void TheBaselineIsOneOrderPerTripByPath()
    {
        var floor = new Floor();
        floor.Operators.Add(new SimulationOperator(Guid.NewGuid(), "Ana", [Guid.NewGuid()], []));
        var first = floor.Order(1);
        floor.Line(first, floor.C, weightKg: 900);
        floor.Line(first, floor.A[0], weightKg: 900);
        var second = floor.Order(2);
        floor.Line(second, floor.A[1]);

        var baseline = WarehouseSimulator.Baseline(floor.Setup(), floor.Facts());

        Assert.Equal(["1", "2"], Groups(baseline));
        Assert.Equal((1, 3, 0), (baseline.GroupSize, baseline.Lines, baseline.RulesBroken));
        Assert.Empty(baseline.DiscardReasons);
        Assert.All(baseline.Trips, trip => Assert.Null(trip.EquipmentId));
        // Pedido 1 por Path (ZA/A1 antes que ZC/C1): 11,5 + 20 + 31,5 = 63. Pedido 2: ida y vuelta a (3; 10,5) = 27.
        Assert.Equal(90m, baseline.DistanceM);
        Assert.Equal(0m, baseline.SortingMinutes);
    }

    /// <summary>La línea base es la operación de hoy: no aplica ni las restricciones fijas.</summary>
    [Fact]
    public void TheBaselineNeverAppliesTheConstraints()
    {
        var floor = new Floor();
        floor.Equipment[0] = ProfileSamples.Equipment(maxWeightKg: 1, modes: [PickingMode.SingleOrder]);
        floor.Operators.Add(new SimulationOperator(Guid.NewGuid(), "Ana", [floor.ZoneC], [Guid.NewGuid()]));
        floor.Line(floor.Order(1), floor.A[0], weightKg: 5);

        var baseline = WarehouseSimulator.Baseline(floor.Setup(), floor.Facts());

        Assert.Equal(0, baseline.RulesBroken);
        Assert.Empty(baseline.DiscardReasons);
    }

    [Fact]
    public void RulesNotSimulatedAreTheActiveOnesButTheSimulated()
    {
        var all = ProfileSamples.Settings() with { Rules = [.. OperatingProfileCatalog.Rules.Select(rule => rule.Key)] };

        Assert.Equal(
            [
                "NoMixWholesale", "NoMixCarriers", "NoMixLocalAndOutOfTown", "NoFragileWithBulky", "SpecialHandlingAlone",
                "WholesaleAppointmentBeforeCutoff", "ReleaseNearCutoff", "ReleaseOnIdleOperator", "StrictFefo", "OneLotPerProductPerOrder",
                "ReplanOnUrgentOrder", "ReplanOnShortLocation", "ReplanOnCancelledOrder",
            ],
            WarehouseSimulator.RulesNotSimulated(all));
        Assert.Empty(WarehouseSimulator.RulesNotSimulated(ProfileSamples.Settings()));
    }

    [Fact]
    public void ReasonsComeInTheFixedOrder() =>
        Assert.Equal(
            ["equipment_capacity", "operator_zones", "no_sorting_zone"],
            WarehouseSimulator.OrderReasons(["no_sorting_zone", "operator_zones", "equipment_capacity", "operator_zones"]));

    [Fact]
    public void MinutesFollowTheAssumptions()
    {
        var floor = new Floor { Sorting = ProfileSamples.Sorting(null, unitsPerHour: 120) };
        var order = floor.Order(1);
        floor.Line(order, floor.A[0], quantity: 2.5m);
        floor.Line(order, floor.A[0], quantity: 1);

        var after = floor.Run(1);

        // 23 m a 60 m/min, 1 de alistar, 0,25 por la parada y 0,15 por cada línea; 4 unidades a 120 por hora son 2 min.
        Assert.Equal(23m, after.DistanceM);
        Assert.Equal((23m / 60m) + 1m + 0.25m + 0.30m, after.PickingMinutes);
        Assert.Equal(2m, after.SortingMinutes);

        floor.Mode = PickingMode.BatchSortOnCart;
        floor.Equipment[0] = ProfileSamples.Equipment(modes: [PickingMode.BatchSortOnCart]);
        Assert.Equal(0.20m, floor.Run(1).SortingMinutes);
    }

    [Fact]
    public void UrgentOrdersGoAlone()
    {
        var floor = new Floor { Profile = ProfileSamples.Settings() with { Rules = ["UrgentOrdersFirst"] } };
        floor.Line(floor.Order(1), floor.A[0]);
        floor.Line(floor.Order(2, urgent: true), floor.A[0]);
        floor.Line(floor.Order(3), floor.A[0]);

        Assert.Equal(["1+3", "2"], Groups(floor.Run(3)));

        floor.Profile = floor.Profile with { Rules = [] };
        Assert.Equal(["1+2+3"], Groups(floor.Run(3)));
    }

    [Fact]
    public void GroupsNeverMixCutoffsWhenTheRuleIsOn()
    {
        var floor = new Floor { Profile = ProfileSamples.Settings() with { CutoffTimes = ["10:00", "15:00"] } };
        floor.Line(floor.Order(1, "09:50"), floor.A[0]);
        floor.Line(floor.Order(2, "10:10"), floor.A[0]);

        Assert.Equal(["1+2"], Groups(floor.Run(2)));

        floor.Grouping = SimulationGrouping.Cutoff;
        Assert.Equal(["1", "2"], Groups(floor.Run(2)));

        floor.Grouping = SimulationGrouping.Proximity;
        floor.Profile = floor.Profile with { Rules = ["NoMixCutoffs"] };
        Assert.Equal(["1", "2"], Groups(floor.Run(2)));
    }

    [Fact]
    public void AGroupOnlyTakesOrdersReleasedWithinTheWaitOfItsSeed()
    {
        var floor = new Floor { Profile = ProfileSamples.Settings() with { MaxGroupWaitMin = 15 } };
        floor.Line(floor.Order(1, "08:00"), floor.A[0]);
        floor.Line(floor.Order(2, "08:15"), floor.A[0]);
        floor.Line(floor.Order(3, "08:16"), floor.A[0]);

        Assert.Equal(["1+2", "3"], Groups(floor.Run(3)));
    }

    [Fact]
    public void TheGroupingStrategyChoosesTheCompanionOfTheSeed()
    {
        var floor = new Floor();
        var shared = Guid.NewGuid();
        floor.Line(floor.Order(1), floor.A[0], variant: shared);
        floor.Line(floor.Order(2), floor.C, variant: shared);
        floor.Line(floor.Order(3), floor.A[1]);

        Assert.Equal(["1+3", "2"], Groups(floor.Run(2)));

        floor.Grouping = SimulationGrouping.SharedProducts;
        Assert.Equal(["1+2", "3"], Groups(floor.Run(2)));
    }

    [Fact]
    public void ByZoneMakesOneTripPerZoneOfTheGroup()
    {
        var floor = new Floor { Assignment = SimulationAssignment.ByZone };
        var first = floor.Order(1);
        floor.Line(first, floor.A[0]);
        floor.Line(first, floor.C);
        floor.Line(floor.Order(2), floor.A[1]);

        var run = floor.Run(2);

        Assert.Equal(["1+2", "1"], Groups(run));
        Assert.Equal([2, 1], run.Trips.Select(trip => trip.LineIds.Count));
    }

    [Fact]
    public void CapacityAlwaysSplitsTripsAndAnUnsplittableOrderDiscardsTheRun()
    {
        var floor = new Floor();
        floor.Equipment[0] = ProfileSamples.Equipment(maxWeightKg: 10, maxVolumeL: 1000);
        floor.Line(floor.Order(1), floor.A[0], weightKg: 6);
        floor.Line(floor.Order(2), floor.A[1], weightKg: 6);

        var split = floor.Run(2);

        Assert.Equal(["1", "2"], Groups(split));
        Assert.Equal(0, split.RulesBroken);

        var heavy = floor.Order(3);
        floor.Line(heavy, floor.A[0], weightKg: 8);
        floor.Line(heavy, floor.A[1], quantity: 2, weightKg: 4);
        var byLines = floor.Run(1);
        Assert.Equal(["1", "2", "3", "3"], Groups(byLines));
        Assert.Equal(0, byLines.RulesBroken);

        floor.Profile = floor.Profile with { SplitPolicy = "KeepAllWhole" };
        var whole = floor.Run(1);
        Assert.Equal(["1", "2", "3"], Groups(whole));
        Assert.Equal(1, whole.RulesBroken);
        Assert.Equal(["equipment_capacity"], whole.DiscardReasons);

        // Una línea que sola no cabe rompe la restricción aunque se pueda partir.
        floor.Profile = floor.Profile with { SplitPolicy = "SplitAny" };
        floor.Line(floor.Order(4), floor.A[0], volumeM3: 2);
        Assert.Equal(1, floor.Run(1).RulesBroken);
    }

    /// <summary>El simulador no conoce el tipo de pedido, así que no puede saber cuál es mayorista: parte como <c>SplitAny</c>.</summary>
    [Fact]
    public void KeepWholesaleWholeSplitsBecauseTheOrderTypeIsUnknown()
    {
        var floor = new Floor { Profile = ProfileSamples.Settings() with { SplitPolicy = "KeepWholesaleWhole" } };
        floor.Equipment[0] = ProfileSamples.Equipment(maxWeightKg: 10);
        var urgent = floor.Order(1, urgent: true);
        floor.Line(urgent, floor.A[0], weightKg: 8);
        floor.Line(urgent, floor.A[1], weightKg: 8);

        var run = floor.Run(1);

        Assert.Equal(["1", "1"], Groups(run));
        Assert.Empty(run.DiscardReasons);
    }

    [Fact]
    public void KeepAllWholeNeverSplitsAnOrder()
    {
        var floor = new Floor { Profile = ProfileSamples.Settings() with { SplitPolicy = "KeepAllWhole" } };
        floor.Equipment[0] = ProfileSamples.Equipment(maxWeightKg: 10);
        var order = floor.Order(1);
        floor.Line(order, floor.A[0], weightKg: 8);
        floor.Line(order, floor.A[1], weightKg: 8);

        var run = floor.Run(1);

        Assert.Equal(["1"], Groups(run));
        Assert.Equal(["equipment_capacity"], run.DiscardReasons);
    }

    [Fact]
    public void TheEquipmentAlwaysRespectsItsRestrictions()
    {
        var floor = new Floor();
        floor.Equipment[0] = ProfileSamples.Equipment("GRANDE", restrictions: [EquipmentRestriction.NoRackAisles]);
        floor.Equipment.Add(ProfileSamples.Equipment("CHICO", maxWeightKg: 5, restrictions: [EquipmentRestriction.NoFragile]));
        floor.Line(floor.Order(1), floor.A[0]);

        var run = floor.Run(1);

        Assert.Equal(floor.Equipment[1].Id, Assert.Single(run.Trips).EquipmentId);
        Assert.Equal(0, run.RulesBroken);

        floor.Line(floor.Order(2), floor.A[0], fragile: true);
        var broken = floor.Run(1);
        Assert.Equal(1, broken.RulesBroken);
        Assert.Equal(["equipment_restrictions"], broken.DiscardReasons);
    }

    [Fact]
    public void AZoneWithoutQualifiedOperatorDiscardsTheRun()
    {
        var floor = new Floor();
        var member = Guid.NewGuid();
        floor.Operators.Add(new SimulationOperator(member, "Ana", [floor.ZoneA], []));
        floor.Line(floor.Order(1), floor.A[0]);

        Assert.Equal(0, floor.Run(1).RulesBroken);

        floor.Line(floor.Order(2), floor.C);
        var run = floor.Run(1);

        Assert.Equal(1, run.RulesBroken);
        Assert.Equal(["operator_zones"], run.DiscardReasons);
        Assert.All(run.Trips, trip => Assert.Equal(member, trip.MemberId));
    }

    [Fact]
    public void AnOperatorOnlyTakesTheEquipmentTypesTheyKnow()
    {
        var floor = new Floor();
        var able = Guid.NewGuid();
        floor.Operators.Add(new SimulationOperator(Guid.NewGuid(), "Ana", [], [Guid.NewGuid()]));
        floor.Operators.Add(new SimulationOperator(able, "Beto", [], [floor.Equipment[0].TypeId]));
        floor.Line(floor.Order(1), floor.A[0]);
        floor.Line(floor.Order(2), floor.A[0]);

        var run = floor.Run(1);

        Assert.All(run.Trips, trip => Assert.Equal(able, trip.MemberId));
        Assert.Equal(0, run.RulesBroken);

        floor.Operators.RemoveAt(1);
        Assert.Equal(["operator_equipment"], floor.Run(1).DiscardReasons);
    }

    /// <summary>El equipo tope y las causas: los pedidos de cada grupo y lo que le faltó para el tamaño pedido.</summary>
    private static List<int> Sizes(DayRun run) => [.. run.Trips.Select(trip => trip.OrderIds.Count)];

    private static Floor FloorWith(int orders, string releasedAt = "08:00")
    {
        var floor = new Floor();
        foreach (var number in Enumerable.Range(1, orders))
        {
            floor.Line(floor.Order(number, releasedAt), floor.A[0]);
        }

        return floor;
    }

    private static SimulationLimitDto? LimitOf(Floor floor, int groupSize) =>
        SimulationRecommender.Combine(floor.Setup(), [floor.Run(groupSize)], baseline: false).LimitedBy;

    [Fact]
    public void GroupsAndGroupedOrdersComeOutOfTheRun()
    {
        var run = FloorWith(7).Run(3);

        Assert.Equal([3, 3, 1], Sizes(run));
        Assert.Equal((3, 7), (run.Groups, run.GroupedOrders));
        Assert.Equal(2, run.Shortfalls["max_wait"]);
    }

    /// <summary>DV-11: la clasificación acorta los grupos en vez de descartar la corrida.</summary>
    [Fact]
    public void TheSortingCapacityCapsTheGroup()
    {
        var floor = FloorWith(8);
        floor.Sorting = ProfileSamples.Sorting(null, positions: 8, maxOrders: 10) with { SimultaneousGroups = 2 };

        var run = floor.Run(6);

        Assert.Empty(run.DiscardReasons);
        Assert.Equal([4, 4], Sizes(run));
        Assert.Equal(4, Assert.Single(run.Shortfalls).Value);
        Assert.Equal(new SimulationLimitDto("sorting_capacity", null), LimitOf(floor, 6));
    }

    [Fact]
    public void TheMaxOrdersPerGroupCapsTheGroup()
    {
        var floor = FloorWith(4);
        floor.Sorting = ProfileSamples.Sorting(null, positions: 20, maxOrders: 2);

        Assert.Equal([2, 2], Sizes(floor.Run(6)));
        Assert.Equal(new SimulationLimitDto("sorting_capacity", null), LimitOf(floor, 6));
    }

    [Fact]
    public void TheCompartmentsOfTheCapEquipmentCapTheGroupOnCart()
    {
        var floor = FloorWith(8);
        floor.Mode = PickingMode.BatchSortOnCart;
        floor.Equipment[0] = ProfileSamples.Equipment("CARRO-4", modes: [PickingMode.BatchSortOnCart], compartments: 4);

        var run = floor.Run(6);

        Assert.Empty(run.DiscardReasons);
        Assert.Equal([4, 4], Sizes(run));
        Assert.Equal(new SimulationLimitDto("equipment_compartments", "CARRO-4"), LimitOf(floor, 6));
    }

    [Fact]
    public void AnOrderThatDoesNotFitTheCapEquipmentIsSkipped()
    {
        var floor = new Floor();
        floor.Equipment[0] = ProfileSamples.Equipment("CARGA", maxWeightKg: 10);
        floor.Line(floor.Order(1), floor.A[0], weightKg: 5);
        floor.Line(floor.Order(2), floor.A[0], weightKg: 8);
        floor.Line(floor.Order(3), floor.A[0], weightKg: 4);

        var run = floor.Run(3);

        // El de 8 kg se salta, entra el siguiente que cabe.
        Assert.Equal(["1+3", "2"], Groups(run));
        Assert.Equal(1, run.Shortfalls["equipment_weight"]);

        var heavy = new Floor();
        heavy.Equipment[0] = floor.Equipment[0];
        foreach (var number in Enumerable.Range(1, 3))
        {
            heavy.Line(heavy.Order(number), heavy.A[0], weightKg: 8);
        }

        Assert.Equal(new SimulationLimitDto("equipment_weight", "CARGA"), LimitOf(heavy, 2));

        var bulky = new Floor();
        bulky.Equipment[0] = ProfileSamples.Equipment("VOLUMEN", maxVolumeL: 10);
        foreach (var number in Enumerable.Range(1, 3))
        {
            bulky.Line(bulky.Order(number), bulky.A[0], volumeM3: 0.008m);
        }

        Assert.Equal(new SimulationLimitDto("equipment_volume", "VOLUMEN"), LimitOf(bulky, 2));
    }

    [Fact]
    public void AGroupClosedByTheWaitIsLimitedByMaxWait()
    {
        var floor = new Floor { Profile = ProfileSamples.Settings() with { MaxGroupWaitMin = 15 } };
        floor.Line(floor.Order(1, "08:00"), floor.A[0]);
        floor.Line(floor.Order(2, "09:00"), floor.A[0]);

        Assert.Equal(["1", "2"], Groups(floor.Run(2)));
        Assert.Equal(new SimulationLimitDto("max_wait", null), LimitOf(floor, 2));
    }

    [Fact]
    public void UrgentOrdersAloneAreNotShortened()
    {
        var floor = new Floor { Profile = ProfileSamples.Settings() with { Rules = ["UrgentOrdersFirst"] } };
        floor.Line(floor.Order(1, urgent: true), floor.A[0]);

        var run = floor.Run(3);

        Assert.Empty(run.Shortfalls);
        Assert.Null(LimitOf(floor, 3));
    }

    [Fact]
    public void AChosenEquipmentWithFewerCompartmentsStillDiscards()
    {
        var floor = new Floor { Mode = PickingMode.BatchSortOnCart };
        floor.Equipment[0] = ProfileSamples.Equipment(
            "A-GRANDE", modes: [PickingMode.BatchSortOnCart], compartments: 6, restrictions: [EquipmentRestriction.NoFragile]);
        floor.Equipment.Add(ProfileSamples.Equipment("B-CHICO", modes: [PickingMode.BatchSortOnCart], compartments: 2));
        foreach (var number in Enumerable.Range(1, 3))
        {
            floor.Line(floor.Order(number), floor.A[0], fragile: true);
        }

        Assert.Equal(["equipment_compartments"], floor.Run(3).DiscardReasons);
        Assert.Empty(floor.Run(2).DiscardReasons);
    }

    /// <summary>DV-12: los pedidos por grupo son de la zona donde se clasifica después.</summary>
    [Fact]
    public void MaxOrdersPerGroupDoesNotApplyOnCart()
    {
        var floor = FloorWith(4);
        floor.Mode = PickingMode.BatchSortOnCart;
        floor.Sorting = ProfileSamples.Sorting(null, positions: 2, maxOrders: 1);
        floor.Equipment[0] = ProfileSamples.Equipment(modes: [PickingMode.BatchSortOnCart], compartments: 4);

        var run = floor.Run(4);

        Assert.Equal([4], Sizes(run));
        Assert.Empty(run.DiscardReasons);
    }

    [Fact]
    public void BatchWithoutEquipmentForTheModeIsDiscarded()
    {
        var floor = new Floor { WithSorting = false };
        floor.Equipment[0] = ProfileSamples.Equipment(modes: [PickingMode.SingleOrder]);
        floor.Line(floor.Order(1), floor.A[0]);

        Assert.Equal(["no_sorting_zone", "no_equipment_for_mode"], floor.Run(2).DiscardReasons);

        floor.Mode = PickingMode.SingleOrder;
        floor.Equipment.Clear();
        var onFoot = floor.Run(1);
        Assert.Empty(onFoot.DiscardReasons);
        Assert.Null(Assert.Single(onFoot.Trips).EquipmentId);
    }

    [Fact]
    public void SingleOrderIgnoresGroupSizes()
    {
        Assert.Equal([1], WarehouseSimulator.GroupSizes(PickingMode.SingleOrder, [4, 8]));
        Assert.Equal([1], WarehouseSimulator.GroupSizes(PickingMode.SingleOrder, null));
        Assert.Equal([2, 4, 8], WarehouseSimulator.GroupSizes(PickingMode.BatchSortAfter, [8, 2, 4]));
    }

    [Fact]
    public void CutoffComplianceUsesTheMargin()
    {
        var floor = new Floor
        {
            Mode = PickingMode.SingleOrder,
            Profile = ProfileSamples.Settings() with { CutoffTimes = ["08:03"] },
        };
        floor.Line(floor.Order(1, "08:00"), floor.A[0]);

        // El viaje dura 23/60 + 1 + 0,25 + 0,15 = 1,78 min.
        Assert.Equal(100m, floor.Run(1).CutoffCompliancePct);

        floor.Profile = floor.Profile with { CutoffMarginMin = 2 };
        Assert.Equal(0m, floor.Run(1).CutoffCompliancePct);

        // Liberado después del último corte: le toca el primero del día siguiente.
        floor.Line(floor.Order(2, "09:00"), floor.A[0]);
        Assert.Equal(50m, floor.Run(1).CutoffCompliancePct);
    }

    [Fact]
    public void NoCutoffsGiveNullCompliance()
    {
        var floor = new Floor();
        floor.Line(floor.Order(1), floor.A[0]);

        Assert.Null(floor.Run(1).CutoffCompliancePct);
    }

    [Fact]
    public void OperatorLoadListsEveryOperatorEvenAtZero()
    {
        var floor = new Floor();
        floor.Line(floor.Order(1), floor.A[0]);

        var anonymous = Assert.Single(floor.Run(1).OperatorLoad);
        Assert.Equal((null, null, 1, 1), (anonymous.MemberId, anonymous.Name, anonymous.Trips, anonymous.Lines));

        var (ana, beto) = (Guid.NewGuid(), Guid.NewGuid());
        floor.Operators.Add(new SimulationOperator(ana, "Ana", [], []));
        floor.Operators.Add(new SimulationOperator(beto, "Beto", [], []));
        var load = floor.Run(1).OperatorLoad;

        Assert.Equal([ana, beto], load.Select(item => item.MemberId!.Value));
        Assert.Equal((1, 0, 0m), (load[0].Trips, load[1].Trips, load[1].Minutes));
    }

    [Fact]
    public void TheSameInputGivesTheSameOutput()
    {
        var floor = new Floor { Profile = ProfileSamples.Settings() with { CutoffTimes = ["10:00"] } };
        foreach (var number in Enumerable.Range(1, 9))
        {
            var order = floor.Order(number);
            floor.Line(order, floor.A[number % 4]);
            floor.Line(order, floor.C);
        }

        var setup = floor.Setup();

        Assert.Equal(
            JsonSerializer.Serialize(WarehouseSimulator.Run(setup, floor.Facts(), 3)),
            JsonSerializer.Serialize(WarehouseSimulator.Run(setup, floor.ReversedFacts(), 3)));
    }

    private static WarehouseShift Shift(string startsAt, string endsAt) =>
        WarehouseShift.Create(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Turno",
            TimeOnly.Parse(startsAt, System.Globalization.CultureInfo.InvariantCulture),
            TimeOnly.Parse(endsAt, System.Globalization.CultureInfo.InvariantCulture),
            Enum.GetValues<DayOfWeek>(), 0);

    /// <summary>Cuántos operarios cuentan en la hora pico de un único pedido liberado a esa hora.</summary>
    private static int AvailableAt(string releasedAt, Guid? shiftId, params WarehouseShift[] shifts)
    {
        var floor = new Floor();
        floor.Shifts.AddRange(shifts);
        floor.Operators.Add(new SimulationOperator(Guid.NewGuid(), "Ana", [], [], shiftId));
        floor.Line(floor.Order(1, releasedAt), floor.A[0]);

        return floor.Run(1).Peak!.OperatorsAvailable;
    }

    [Fact]
    public void AvailableOperatorsAreThePickersWhoseShiftCoversTheHour()
    {
        var morning = Shift("06:00", "14:00");
        var night = Shift("22:00", "06:00");

        Assert.Equal(1, AvailableAt("10:00", null, morning));
        Assert.Equal(1, AvailableAt("10:00", morning.Id, morning));
        Assert.Equal(0, AvailableAt("15:00", morning.Id, morning));
        // El turno de la noche del día anterior cubre las 02:00.
        Assert.Equal(1, AvailableAt("02:00", night.Id, night));
        // Un turno que ya no está en el horario no deja a nadie por fuera.
        Assert.Equal(1, AvailableAt("15:00", Guid.NewGuid(), morning));
    }

    [Fact]
    public void AvailableEquipmentIsTheQuantityOfTheUsableEquipmentOfTheMode()
    {
        var floor = new Floor();
        floor.Equipment[0] = ProfileSamples.Equipment("A", quantity: 3);
        floor.Equipment.Add(ProfileSamples.Equipment("B", quantity: 2));
        floor.Equipment.Add(ProfileSamples.Equipment("C", quantity: 9, status: EquipmentStatus.Maintenance));
        floor.Equipment.Add(ProfileSamples.Equipment("D", quantity: 9, modes: [PickingMode.SingleOrder]));
        floor.Line(floor.Order(1), floor.A[0]);

        var peak = floor.Run(2).Peak!;

        Assert.Equal((1, 5), (peak.EquipmentNeeded, peak.EquipmentAvailable));
    }

    [Fact]
    public void TheBaselineHasNoPeakEquipment()
    {
        var floor = new Floor();
        floor.Line(floor.Order(1), floor.A[0]);
        var setup = floor.Setup();

        var baseline = SimulationRecommender.Combine(setup, [WarehouseSimulator.Baseline(setup, floor.Facts())], baseline: true);

        Assert.Null(baseline.PeakEquipment);
        Assert.NotNull(baseline.PeakOperators);
    }

    [Fact]
    public void AProfileWithoutOperatorsHasNoneAvailable()
    {
        var floor = new Floor();
        floor.Line(floor.Order(1), floor.A[0]);

        var run = SimulationRecommender.Combine(floor.Setup(), [floor.Run(2)], baseline: false);

        Assert.Equal(new SimulationPeakUseDto(1, 0, true), run.PeakOperators);
        Assert.True(run.ExceedsPeakResources);
    }

    [Fact]
    public void TheTripCarriesItsDemandAndItsUnits()
    {
        var floor = new Floor { Sorting = ProfileSamples.Sorting(null, unitsPerHour: 120) };
        var order = floor.Order(1);
        floor.Line(order, floor.A[0], quantity: 2.5m);

        var run = floor.Run(1);

        var trip = Assert.Single(run.Trips);
        Assert.Equal(new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero), trip.ReadyAt);
        Assert.Equal((run.PickingMinutes, run.PickingMinutes, 3), (trip.BusyMinutes, trip.PickingMinutes, trip.Units));
    }
}
