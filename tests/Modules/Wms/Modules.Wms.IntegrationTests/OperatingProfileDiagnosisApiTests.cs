using System.Net;
using System.Text.Json;
using Modules.Wms.Application;
using Testcontainers.PostgreSql;
using Equipment = Modules.Wms.IntegrationTests.EquipmentTestSupport;
using static Modules.Wms.IntegrationTests.IntelligenceTestSupport;
using static Modules.Wms.IntegrationTests.LayoutTestSupport;
using static Modules.Wms.IntegrationTests.OperatingProfileTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec 2026-12-07 (diagnóstico y simulación) §3.1 y §13: <c>POST …/operating-profile/diagnosis</c> por HTTP.</summary>
public sealed class OperatingProfileDiagnosisApiTests
{
    private static readonly string[] RepeatedCutoff = ["10:00", "10:00"];

    /// <summary>Un perfil completo y coherente sobre el plano: equipo de lote, zona de clasificación, quien recoge en todas las zonas y un
    /// historial con medidas y transportadora.</summary>
    private static async Task<(Plan Plan, Dictionary<string, object?> Profile)> ArrangeCoherentAsync(
        PostgreSqlContainer database, QepApiFactory factory)
    {
        var plan = await ArrangePlanAsync(database, factory);
        var s = plan.Setup;
        var type = (await Equipment.CreateTypeAsync(s.Manager, "Carro de prueba")).GetProperty("id").GetGuid();
        var cart = (await Equipment.CreateEquipmentAsync(s.Manager, s.WarehouseId, "CAR-01", type)).GetProperty("id").GetGuid();
        var picker = await SeedCallerMembershipAsync(factory, subjectId: Guid.CreateVersion7().ToString());
        await SeedMeasuresAsync(database, s.TenantId, s.VariantId, 1m, 0.001m);
        await SeedPickedOrderAsync(
            factory, s, DateTimeOffset.UtcNow.AddDays(-2), [new(s.VariantId, s.BinA, 2m)], carrier: "Coordinadora");

        var profile = ValidProfile(value =>
        {
            value["equipmentIds"] = new[] { cart };
            value["sorting"] = Sorting(plan.Zone);
            value["operators"] = new[]
            {
                new { memberId = picker, picks = true, shiftId = (Guid?)null, zoneLocationIds = Array.Empty<Guid>(), equipmentTypeIds = Array.Empty<Guid>() },
            };
        });
        return (plan, profile);
    }

    private static object Sorting(Guid? zone) =>
        new
        {
            zoneLocationId = zone,
            positions = 12,
            simultaneousGroups = 1,
            maxOrdersPerGroup = 10,
            idMethod = "PrintedLabel",
            checks = new[] { "ScanEachUnit" },
            readers = 1,
            staff = 1,
            unitsPerHour = 600,
        };

    private static async Task<JsonElement> DiagnoseAsync(HttpClient client, Guid warehouseId, object? profile) =>
        await JsonAsync(await PostAsync(client, DiagnosisUrl(warehouseId), new { profile }), HttpStatusCode.OK);

    [Fact]
    public async Task ACompleteAndCoherentProfileAnswersNoFindings()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (plan, profile) = await ArrangeCoherentAsync(database, factory);
        using var client = CreateIntelligenceReader(factory);

        var diagnosis = await DiagnoseAsync(client, plan.Setup.WarehouseId, profile);

        Assert.Empty(diagnosis.GetProperty("findings").EnumerateArray());
        Assert.False(diagnosis.GetProperty("blocking").GetBoolean());
    }

    [Fact]
    public async Task SortingWithoutZoneIsBlockingOnStepFive()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (plan, profile) = await ArrangeCoherentAsync(database, factory);
        profile["sorting"] = Sorting(null);
        using var client = CreateIntelligenceReader(factory);

        var diagnosis = await DiagnoseAsync(client, plan.Setup.WarehouseId, profile);

        var finding = Assert.Single(diagnosis.GetProperty("findings").EnumerateArray());
        Assert.Equal("no_sorting_zone", finding.GetProperty("code").GetString());
        Assert.Equal("Blocking", finding.GetProperty("severity").GetString());
        Assert.Equal(5, finding.GetProperty("step").GetInt32());
        Assert.Empty(finding.GetProperty("params").EnumerateObject());
        Assert.True(diagnosis.GetProperty("blocking").GetBoolean());
    }

    [Fact]
    public async Task TheDiagnosisCarriesGroupSummaryStepsAndUsableModes()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (plan, profile) = await ArrangeCoherentAsync(database, factory);
        profile["sorting"] = Sorting(null);
        using var client = CreateIntelligenceReader(factory);

        var diagnosis = await DiagnoseAsync(client, plan.Setup.WarehouseId, profile);

        var finding = Assert.Single(diagnosis.GetProperty("findings").EnumerateArray());
        Assert.Equal("MissingInformation", finding.GetProperty("group").GetString());
        var summary = diagnosis.GetProperty("summary");
        Assert.Equal((1, 0), (summary.GetProperty("blocking").GetInt32(), summary.GetProperty("warnings").GetInt32()));
        var step = Assert.Single(diagnosis.GetProperty("steps").EnumerateArray());
        Assert.Equal((5, 1), (step.GetProperty("step").GetInt32(), step.GetProperty("issues").GetInt32()));
        // El carro del perfil clasifica en el equipo (4 compartimientos) y no clasificando después.
        Assert.Equal(["BatchSortOnCart"], StringsOf(diagnosis.GetProperty("usableModes")));
    }

    [Fact]
    public async Task TheDiagnosisAcceptsAStrategyAndIgnoresIt()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (plan, profile) = await ArrangeCoherentAsync(database, factory);
        using var client = CreateIntelligenceReader(factory);
        var withStrategy = new Dictionary<string, object?>(profile) { ["strategy"] = StrategyFor(profile) };

        var without = await PostAsync(client, DiagnosisUrl(plan.Setup.WarehouseId), new { profile });
        var with = await PostAsync(client, DiagnosisUrl(plan.Setup.WarehouseId), new { profile = withStrategy });

        Assert.Equal(HttpStatusCode.OK, with.StatusCode);
        Assert.Equal(await BodyAsync(without), await BodyAsync(with));
    }

    [Fact]
    public async Task PickLocationsOutsideTheLayoutAreAWarning()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (plan, profile) = await ArrangeCoherentAsync(database, factory);
        // La zona B no tiene elemento en el plano: su bin queda fuera de ruta.
        await CreateBinAsync(plan.Setup.Manager, plan.Setup.WarehouseId, "B", "B-01-01");
        using var client = CreateIntelligenceReader(factory);

        var diagnosis = await DiagnoseAsync(client, plan.Setup.WarehouseId, profile);

        var finding = Assert.Single(diagnosis.GetProperty("findings").EnumerateArray());
        Assert.Equal("locations_off_route", finding.GetProperty("code").GetString());
        Assert.Equal("Warning", finding.GetProperty("severity").GetString());
        Assert.Equal(1, finding.GetProperty("step").GetInt32());
        var parameters = finding.GetProperty("params");
        Assert.Equal(1, parameters.GetProperty("count").GetInt32());
        Assert.Equal(2, parameters.GetProperty("total").GetInt32());
        Assert.Equal(["B-01-01"], StringsOf(parameters.GetProperty("sampleCodes")));
        Assert.True(parameters.GetProperty("hasLayout").GetBoolean());
        Assert.False(diagnosis.GetProperty("blocking").GetBoolean());
    }

    [Fact]
    public async Task AnInvalidDraftIs422InvalidWithItsPath()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        using var client = CreateIntelligenceReader(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");

        var invalid = await JsonAsync(
            await PostAsync(client, DiagnosisUrl(warehouse.Id), new { profile = ValidProfile(value => value["cutoffMarginMin"] = -1) }),
            HttpStatusCode.UnprocessableEntity);
        var missing = await JsonAsync(
            await PostAsync(client, DiagnosisUrl(warehouse.Id), new { }), HttpStatusCode.UnprocessableEntity);
        var repeated = await JsonAsync(
            await PostAsync(
                client,
                DiagnosisUrl(warehouse.Id),
                new { profile = ValidProfile(value => value["cutoffTimes"] = RepeatedCutoff) }),
            HttpStatusCode.UnprocessableEntity);

        Assert.Equal("wms.operating_profile.invalid", invalid.GetProperty("code").GetString());
        Assert.Equal(["profile.cutoffMarginMin"], ErrorKeysOf(invalid));
        Assert.Equal("wms.operating_profile.invalid", missing.GetProperty("code").GetString());
        Assert.Equal(["profile"], ErrorKeysOf(missing));
        Assert.Equal("wms.operating_profile.cutoff_duplicated", repeated.GetProperty("code").GetString());
        Assert.Equal(["profile.cutoffTimes[1]"], ErrorKeysOf(repeated));
    }

    [Fact]
    public async Task WithoutReadPermissionIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        using var client = CreateClient(
            factory, SubjectId, WmsApiHarness.TenantId, WmsPermissions.WarehouseManage, WmsPermissions.IntelligenceManage);

        var response = await PostAsync(client, DiagnosisUrl(warehouse.Id), new { profile = ValidProfile() });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AnotherTenantsWarehouseIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await SeedTenantAsync(factory, OtherTenantId);
        using var outsider = CreateClient(factory, OtherSubjectId, OtherTenantId, WmsPermissions.IntelligenceRead);
        using var client = CreateIntelligenceReader(factory);
        var body = new { profile = ValidProfile() };

        // La ruta de otro tenant, la bodega ajena por la ruta propia y una bodega que no existe: 403, nunca 404.
        var foreignRoute = await PostAsync(outsider, DiagnosisUrl(warehouse.Id), body);
        var foreignWarehouse = await PostAsync(outsider, DiagnosisUrl(warehouse.Id, OtherTenantId), body);
        var unknown = await PostAsync(client, DiagnosisUrl(Guid.CreateVersion7()), body);

        foreach (var response in new[] { foreignRoute, foreignWarehouse, unknown })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("authorization.denied", await CodeOfAsync(response));
        }
    }

    [Fact]
    public async Task DiagnosisWritesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (plan, profile) = await ArrangeCoherentAsync(database, factory);
        profile["sorting"] = Sorting(null);
        using var client = CreateIntelligenceReader(factory);
        var before = await RowCountsAsync(database);

        var diagnosis = await DiagnoseAsync(client, plan.Setup.WarehouseId, profile);

        Assert.True(diagnosis.GetProperty("blocking").GetBoolean());
        Assert.Equal(before, await RowCountsAsync(database));
    }
}
