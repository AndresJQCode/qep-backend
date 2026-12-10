using System.Net;
using Modules.Tenancy.Domain;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.OperatingProfileTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec 2026-12-07 (perfil operativo) §9.2: las rutas del perfil operativo de una bodega por HTTP.</summary>
public sealed partial class OperatingProfileApiTests
{
    [Fact]
    public async Task AWarehouseWithoutVersionsReadsNullActiveEmptyVersionsAndTheCatalogs()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        using var client = CreateIntelligenceReader(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");

        var reading = await ReadProfileAsync(client, warehouse.Id);

        Assert.Equal(System.Text.Json.JsonValueKind.Null, reading.GetProperty("active").ValueKind);
        Assert.Empty(reading.GetProperty("versions").EnumerateArray());
        var catalogs = reading.GetProperty("catalogs");
        string[] KeysOf(string list) => [.. catalogs.GetProperty(list).EnumerateArray().Select(item => item.GetProperty("key").GetString()!)];
        Assert.Equal(
            [
                "MeetCutoffs", "ShortenPickingTime", "ShortenTravel", "MoreLinesPerHour", "BalanceWorkload", "ShortenSortingTime",
                "ReduceAisleCongestion",
            ],
            KeysOf("goals"));
        Assert.Equal("Cumplir los horarios de despacho", catalogs.GetProperty("goals")[0].GetProperty("text").GetString());
        Assert.Equal(["Combine", "Carry", "Priority", "Release", "Lot", "Replan"], KeysOf("ruleGroups"));
        var groups = catalogs.GetProperty("ruleGroups");
        Assert.Equal("Incluye transportadora y destino.", groups[0].GetProperty("note").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, groups[3].GetProperty("note").ValueKind);
        Assert.Equal(
            [
                "NoMixWholesale", "NoMixCarriers", "NoMixCutoffs", "NoMixLocalAndOutOfTown", "NoFragileWithBulky",
                "SpecialHandlingAlone", "UrgentOrdersFirst", "WholesaleAppointmentBeforeCutoff", "ReleaseOnMaxWait", "ReleaseNearCutoff",
                "ReleaseOnIdleOperator", "StrictFefo", "OneLotPerProductPerOrder", "ReplanOnUrgentOrder", "ReplanOnShortLocation",
                "ReplanOnCancelledOrder",
            ],
            KeysOf("rules"));
        var rule = catalogs.GetProperty("rules")[0];
        Assert.Equal(
            ("Combine", "Mayorista no se mezcla con otros tipos"),
            (rule.GetProperty("group").GetString(), rule.GetProperty("summary").GetString()));
        Assert.Equal(["SingleOrder", "BatchSortAfter", "BatchSortOnCart"], KeysOf("pickingModes"));
        Assert.Equal(["PrintedLabel", "ContainerBarcode", "NumberedPosition"], KeysOf("idMethods"));
        Assert.Equal(["ScanEachUnit", "CountUnits", "CheckLotAndExpiry", "OnlyCompleteOrders"], KeysOf("checks"));
        Assert.Equal(["SplitAny", "KeepAllWhole", "KeepWholesaleWhole"], KeysOf("splitPolicies"));
        Assert.Equal(["Fifo", "NearestLocation"], KeysOf("allocations"));
        Assert.Equal(["OutboundOrders", "PickTasks"], KeysOf("factSources"));
        Assert.Equal("Historial de pedidos · 90 días", catalogs.GetProperty("factSources")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task AnotherTenantsRouteOrWarehouseIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await SeedTenantAsync(factory, OtherTenantId);
        using var outsider = CreateClient(
            factory, OtherSubjectId, OtherTenantId, WmsPermissions.IntelligenceRead, WmsPermissions.IntelligenceManage);
        using var client = CreateIntelligenceReader(factory);

        // Quien opera en otro tenant y apunta a la ruta de éste: 403, nunca 404; igual que una bodega que no es del tenant.
        var foreignRoute = await outsider.GetAsync(ProfileUrl(warehouse.Id), Ct);
        var foreignFacts = await outsider.GetAsync(FactsUrl(warehouse.Id), Ct);
        var unknownWarehouse = await client.GetAsync(ProfileUrl(Guid.CreateVersion7()), Ct);
        var unknownFacts = await client.GetAsync(FactsUrl(Guid.CreateVersion7()), Ct);

        foreach (var response in new[] { foreignRoute, foreignFacts, unknownWarehouse, unknownFacts })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        Assert.Equal("authorization.denied", await CodeOfAsync(foreignRoute));
        Assert.Equal("authorization.denied", await CodeOfAsync(unknownWarehouse));
    }

    [Fact]
    public async Task WithWmsOffItIs403()
    {
        var (database, factory) = await OpenAsync(TenantModuleKeys.All.Where(key => key != TenantModuleKeys.Wms));
        await using var _ = database;
        using var __ = factory;
        using var client = CreateIntelligence(factory);

        // Con el módulo apagado la máscara de entitlements quita el permiso antes de que llegue el handler.
        var read = await client.GetAsync(ProfileUrl(Guid.CreateVersion7()), Ct);
        var facts = await client.GetAsync(FactsUrl(Guid.CreateVersion7()), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, facts.StatusCode);
    }

    [Fact]
    public async Task WithoutTheReadPermissionNothingIsReadable()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        // Con el permiso de gestionar equipos y bodegas pero sin wms.intelligence.read: la política frena antes del handler.
        using var client = CreateClient(factory, SubjectId, WmsApiHarness.TenantId, WmsPermissions.WarehouseManage, WmsPermissions.IntelligenceManage);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(ProfileUrl(warehouse.Id), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(FactsUrl(warehouse.Id), Ct)).StatusCode);
    }
}
