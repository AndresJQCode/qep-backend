using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Warehousing.Intelligence;

/// <summary>Spec 2026-12-07 (diagnóstico y simulación) §5: qué dispara cada hallazgo y qué no.</summary>
public sealed class DiagnosisRulesTests
{
    /// <summary>Una bodega completa y coherente: zona en el plano, quien recoja, dónde y con qué clasificar y un historial sano.</summary>
    private sealed class Scenario
    {
        public Scenario()
        {
            Zone = Plan.Location("PICK", LocationKind.Zone);
            Rack = Plan.Location("R1", LocationKind.Rack, Zone);
            Bin = Plan.Location("B1", LocationKind.Bin, Rack, allowsPicking: true);
            SortingZone = Plan.Location("SORT", LocationKind.Zone);
            Plan.Element(Rack, 0, 0, width: 4, depth: 1);
            Equipment = [ProfileSamples.Equipment()];
            Profile = ProfileSamples.Settings() with
            {
                CutoffTimes = ["10:00"],
                Sorting = ProfileSamples.Sorting(SortingZone),
                EquipmentIds = [Equipment[0].Id],
                Operators = [ProfileSamples.Operator(Member)],
            };
        }

        public PlanBuilder Plan { get; } = new();

        public Guid Zone { get; }

        public Guid Rack { get; }

        public Guid Bin { get; }

        public Guid SortingZone { get; }

        public Guid Member { get; } = Guid.NewGuid();

        public List<Equipment> Equipment { get; set; }

        public OperatingProfileSettings Profile { get; set; }

        public HashSet<Guid>? ActiveMembers { get; set; }

        public DiagnosisHistory History { get; set; } = new(10, 3, 5, 0);

        public bool WithLayout { get; set; } = true;

        public IReadOnlyList<DiagnosisFinding> Evaluate() =>
            DiagnosisRules.Evaluate(new DiagnosisInput(
                Profile, Plan.Index(WithLayout), Equipment, ActiveMembers ?? [Member], History));
    }

    private static DiagnosisFinding Single(IReadOnlyList<DiagnosisFinding> findings, string code) =>
        Assert.Single(findings, finding => finding.Code == code);

    [Fact]
    public void ACompleteAndCoherentProfileHasNoFindings() => Assert.Empty(new Scenario().Evaluate());

    [Fact]
    public void SortingWithoutAZoneOfTheWarehouseBlocksStepFive()
    {
        var scenario = new Scenario();
        foreach (var zone in new Guid?[] { null, Guid.NewGuid(), scenario.Bin })
        {
            scenario.Profile = scenario.Profile with { Sorting = ProfileSamples.Sorting(zone) };

            var finding = Assert.Single(scenario.Evaluate());

            Assert.Equal(
                (DiagnosisCodes.NoSortingZone, DiagnosisSeverity.Blocking, 5), (finding.Code, finding.Severity, finding.Step));
            Assert.Empty(finding.Params);
        }

        scenario.Profile = scenario.Profile with { Sorting = null };
        Assert.Empty(scenario.Evaluate());
    }

    [Fact]
    public void GroupingWithoutBatchEquipmentBlocksStepFour()
    {
        var scenario = new Scenario
        {
            Equipment =
            [
                ProfileSamples.Equipment("A", [PickingMode.SingleOrder]),
                ProfileSamples.Equipment("B", status: EquipmentStatus.Maintenance),
            ],
        };
        var notInTheProfile = ProfileSamples.Equipment("C");
        scenario.Profile = scenario.Profile with { EquipmentIds = [.. scenario.Equipment.Select(item => item.Id)] };
        scenario.Equipment.Add(notInTheProfile);

        var finding = Assert.Single(scenario.Evaluate());

        Assert.Equal(
            (DiagnosisCodes.NoEquipmentForMode, DiagnosisSeverity.Blocking, 4), (finding.Code, finding.Severity, finding.Step));
        Assert.Equal(["BatchSortAfter", "BatchSortOnCart"], Assert.IsAssignableFrom<IEnumerable<string>>(finding.Params["modes"]));

        scenario.Profile = scenario.Profile with { Sorting = null };
        Assert.Empty(scenario.Evaluate());
    }

    [Fact]
    public void AZoneWithoutAnEnabledPickerBlocksStepSix()
    {
        var scenario = new Scenario();
        var other = scenario.Plan.Location("OTRA", LocationKind.Zone);
        scenario.Plan.Location("B9", LocationKind.Bin, other, allowsPicking: true);
        scenario.Plan.Element(other, 10, 0, kind: "Zone");
        scenario.Profile = scenario.Profile with { Operators = [ProfileSamples.Operator(scenario.Member, zones: [scenario.Zone])] };

        var finding = Assert.Single(scenario.Evaluate());

        Assert.Equal(
            (DiagnosisCodes.NoOperatorForZone, DiagnosisSeverity.Blocking, 6), (finding.Code, finding.Severity, finding.Step));
        Assert.Equal(other, finding.Params["zoneLocationId"]);
        Assert.Equal("OTRA", finding.Params["zoneCode"]);

        scenario.Profile = scenario.Profile with
        {
            Operators = [ProfileSamples.Operator(scenario.Member, zones: [scenario.Zone, other])],
        };
        Assert.Empty(scenario.Evaluate());
    }

    [Fact]
    public void EnablingTheOuterZoneCoversTheZonesInside()
    {
        var scenario = new Scenario();
        var inner = scenario.Plan.Location("SUB", LocationKind.Zone, scenario.Zone);
        scenario.Plan.Location("B2", LocationKind.Bin, inner, allowsPicking: true);
        scenario.Plan.Element(inner, 10, 0, kind: "Zone");
        scenario.Profile = scenario.Profile with { Operators = [ProfileSamples.Operator(scenario.Member, zones: [scenario.Zone])] };

        Assert.Empty(scenario.Evaluate());
    }

    [Fact]
    public void NobodyPickingInUnzonedLocationsIsOnlyAWarning()
    {
        var scenario = new Scenario();
        var rack = scenario.Plan.Location("R9", LocationKind.Rack);
        scenario.Plan.Location("D1", LocationKind.Dock, rack, allowsPicking: true);
        scenario.Plan.Element(rack, 10, 0);
        scenario.Profile = scenario.Profile with
        {
            PickFromLocationTypes = ["Dock"],
            Operators = [ProfileSamples.Operator(scenario.Member, picks: false)],
        };

        var finding = Assert.Single(scenario.Evaluate());

        Assert.Equal(
            (DiagnosisCodes.NoOperatorForZone, DiagnosisSeverity.Warning, 6), (finding.Code, finding.Severity, finding.Step));
        Assert.Null(finding.Params["zoneLocationId"]);
        Assert.Null(finding.Params["zoneCode"]);
    }

    [Fact]
    public void NobodyPickingWithZonedLocationsBlocksEachZone()
    {
        var scenario = new Scenario();
        var other = scenario.Plan.Location("OTRA", LocationKind.Zone);
        scenario.Plan.Location("B9", LocationKind.Bin, other, allowsPicking: true);
        scenario.Plan.Element(other, 10, 0, kind: "Zone");
        scenario.Profile = scenario.Profile with { Operators = [ProfileSamples.Operator(scenario.Member, picks: false)] };

        var findings = scenario.Evaluate();

        Assert.Equal(2, findings.Count);
        Assert.All(findings, finding => Assert.Equal(
            (DiagnosisCodes.NoOperatorForZone, DiagnosisSeverity.Blocking, 6), (finding.Code, finding.Severity, finding.Step)));
        Assert.Equal(
            ["OTRA", "PICK"],
            findings.Select(finding => (string)finding.Params["zoneCode"]!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void PickLocationsOutsideThePlanAreAWarningWithASample()
    {
        var scenario = new Scenario();
        foreach (var number in Enumerable.Range(1, 6).Reverse())
        {
            scenario.Plan.Location($"X{number}", LocationKind.Bin, scenario.Zone, allowsPicking: true);
        }

        scenario.Plan.Location("BLOCKED", LocationKind.Bin, scenario.Zone, status: LocationStatus.Blocked, allowsPicking: true);
        scenario.Plan.Location("VIRT", LocationKind.Bin, scenario.Zone, isVirtual: true, allowsPicking: true);
        scenario.Plan.Location("RESERVA", LocationKind.Bin, scenario.Zone);

        var finding = Single(scenario.Evaluate(), DiagnosisCodes.LocationsOffRoute);

        Assert.Equal((DiagnosisSeverity.Warning, 1), (finding.Severity, finding.Step));
        Assert.Equal((6, 7, true), ((int)finding.Params["count"]!, (int)finding.Params["total"]!, (bool)finding.Params["hasLayout"]!));
        Assert.Equal(["X1", "X2", "X3", "X4", "X5"], Assert.IsAssignableFrom<IEnumerable<string>>(finding.Params["sampleCodes"]));

        scenario.WithLayout = false;
        var without = Single(scenario.Evaluate(), DiagnosisCodes.LocationsOffRoute);
        Assert.Equal((7, 7, false), ((int)without.Params["count"]!, (int)without.Params["total"]!, (bool)without.Params["hasLayout"]!));
    }

    [Fact]
    public void ProductsWithoutMeasuresAreAWarningOnStepThree()
    {
        var scenario = new Scenario { History = new DiagnosisHistory(10, 3, 5, 2) };

        var finding = Assert.Single(scenario.Evaluate());

        Assert.Equal(
            (DiagnosisCodes.ProductsWithoutMeasures, DiagnosisSeverity.Warning, 3), (finding.Code, finding.Severity, finding.Step));
        Assert.Equal((2, 5), ((int)finding.Params["count"]!, (int)finding.Params["total"]!));
    }

    [Fact]
    public void CutoffsWithoutAnyCarrierInTheHistoryAreInfoOnStepTwo()
    {
        var scenario = new Scenario { History = new DiagnosisHistory(10, 0, 5, 0) };

        var finding = Assert.Single(scenario.Evaluate());

        Assert.Equal(
            (DiagnosisCodes.CutoffWithoutCarrier, DiagnosisSeverity.Info, 2), (finding.Code, finding.Severity, finding.Step));
        Assert.Equal(10, finding.Params["orders"]);

        scenario.History = new DiagnosisHistory(0, 0, 0, 0);
        Assert.Empty(scenario.Evaluate());
        scenario.History = new DiagnosisHistory(10, 0, 5, 0);
        scenario.Profile = scenario.Profile with { CutoffTimes = [] };
        Assert.Empty(scenario.Evaluate());
    }

    [Fact]
    public void AnIdThatNoLongerExistsIsIgnored()
    {
        var scenario = new Scenario();
        var gone = Guid.NewGuid();
        scenario.Profile = scenario.Profile with
        {
            EquipmentIds = [gone, scenario.Equipment[0].Id],
            Operators =
            [
                ProfileSamples.Operator(gone),
                ProfileSamples.Operator(scenario.Member, zones: [gone, scenario.Zone], equipmentTypes: [gone]),
            ],
        };

        Assert.Empty(scenario.Evaluate());

        // La membresía que ya no está activa no cubre la zona.
        scenario.ActiveMembers = [];
        Assert.Equal(DiagnosisCodes.NoOperatorForZone, Assert.Single(scenario.Evaluate()).Code);
    }

    [Fact]
    public void BlockingIsTrueOnlyWithABlockingFinding()
    {
        var warnings = new Scenario { History = new DiagnosisHistory(10, 0, 5, 2) };
        var blocked = new Scenario();
        blocked.Profile = blocked.Profile with { Sorting = ProfileSamples.Sorting(null) };

        Assert.False(DiagnosisRules.IsBlocking(warnings.Evaluate()));
        Assert.True(DiagnosisRules.IsBlocking(blocked.Evaluate()));
        Assert.False(DiagnosisRules.IsBlocking([]));
    }

    [Fact]
    public void FindingsComeInTheAgreedOrder()
    {
        var scenario = new Scenario { History = new DiagnosisHistory(10, 0, 5, 2), ActiveMembers = [], Equipment = [] };
        var other = scenario.Plan.Location("OTRA", LocationKind.Zone);
        scenario.Plan.Location("B9", LocationKind.Bin, other, allowsPicking: true);
        scenario.Profile = scenario.Profile with { Sorting = ProfileSamples.Sorting(null) };

        var findings = scenario.Evaluate();

        Assert.Equal(
            [
                DiagnosisCodes.NoEquipmentForMode,
                DiagnosisCodes.NoSortingZone,
                DiagnosisCodes.NoOperatorForZone,
                DiagnosisCodes.NoOperatorForZone,
                DiagnosisCodes.LocationsOffRoute,
                DiagnosisCodes.ProductsWithoutMeasures,
                DiagnosisCodes.CutoffWithoutCarrier,
            ],
            findings.Select(finding => finding.Code));
        var zones = findings
            .Where(finding => finding.Code == DiagnosisCodes.NoOperatorForZone)
            .Select(finding => finding.Params["zoneLocationId"]!.ToString())
            .ToList();
        Assert.Equal(zones.Order(StringComparer.Ordinal), zones);
        Assert.DoesNotContain(findings, finding => finding.Code == DiagnosisCodes.AisleDirectionUndefined);
    }

    private static IReadOnlyList<string> UsableModesOf(IReadOnlyList<Equipment> inProfile, params Equipment[] outside)
    {
        var profile = ProfileSamples.Settings() with { EquipmentIds = [.. inProfile.Select(item => item.Id)] };
        return DiagnosisRules.UsableModes(profile, [.. inProfile, .. outside]);
    }

    [Fact]
    public void UsableModesNeedAnActiveParticipatingEquipmentWithQuantity()
    {
        var inactive = ProfileSamples.Equipment(status: EquipmentStatus.Maintenance);
        var outside = ProfileSamples.Equipment();
        // El dominio no deja crear un equipo sin unidades (Equipment.Create exige 1): se fuerza el dato para probar el filtro.
        var empty = ProfileSamples.Equipment();
        typeof(Equipment).GetProperty(nameof(Domain.Warehousing.Equipment.Quantity))!.SetValue(empty, 0);

        Assert.Empty(UsableModesOf([inactive, empty], outside));
        Assert.Equal(["BatchSortAfter"], UsableModesOf([ProfileSamples.Equipment()]));
    }

    [Fact]
    public void OnCartNeedsMoreThanOneCompartment()
    {
        PickingMode[] onCart = [PickingMode.BatchSortOnCart];

        Assert.Empty(UsableModesOf([ProfileSamples.Equipment(modes: onCart)]));
        Assert.Empty(UsableModesOf([ProfileSamples.Equipment(modes: onCart, compartments: 1)]));
        Assert.Equal(["BatchSortOnCart"], UsableModesOf([ProfileSamples.Equipment(modes: onCart, compartments: 2)]));
    }

    [Fact]
    public void UsableModesFollowTheCatalogOrder() =>
        Assert.Equal(
            ["BatchSortAfter", "BatchSortOnCart"],
            UsableModesOf(
            [
                ProfileSamples.Equipment(modes: [PickingMode.BatchSortOnCart, PickingMode.BatchSortAfter], compartments: 4),
            ]));

    [Fact]
    public void EveryDiagnosisCodeHasAGroupOfTheCatalog()
    {
        var codes = typeof(DiagnosisCodes)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToList();

        Assert.NotEmpty(codes);
        Assert.All(codes, code => Assert.Contains(DiagnosisGroups.Of(code), OperatingProfileCatalog.DiagnosisGroups));
        Assert.Throws<ArgumentOutOfRangeException>(() => DiagnosisGroups.Of("nope"));
    }

    [Theory]
    [InlineData(DiagnosisCodes.NoSortingZone, "MissingInformation")]
    [InlineData(DiagnosisCodes.ProductsWithoutMeasures, "MissingInformation")]
    [InlineData(DiagnosisCodes.NoOperatorForZone, "InsufficientCapacity")]
    [InlineData(DiagnosisCodes.NoEquipmentForMode, "UnusableStrategy")]
    [InlineData(DiagnosisCodes.LocationsOffRoute, "DataToValidate")]
    [InlineData(DiagnosisCodes.AisleDirectionUndefined, "DataToValidate")]
    [InlineData(DiagnosisCodes.CutoffWithoutCarrier, "DataToValidate")]
    public void FindingsCarryTheGroupOfTheMockup(string code, string group) =>
        Assert.Equal(
            group,
            new DiagnosisFinding(code, DiagnosisSeverity.Warning, 1, new Dictionary<string, object?>()).Group);
}
