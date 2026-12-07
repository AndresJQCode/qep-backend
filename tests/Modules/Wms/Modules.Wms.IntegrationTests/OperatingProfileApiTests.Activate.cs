using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.IntegrationTests.OperatingProfileTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Activar una versión del perfil operativo (spec 2026-12-07 §5.5): <c>POST …/versions/{number}/activate</c>.</summary>
public sealed partial class OperatingProfileApiTests
{
    [Fact]
    public async Task ActivatingASavedVersionSupersedesTheActiveOne()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await SaveAsync(client, warehouse.Id, activate: true);
        await SaveAsync(client, warehouse.Id, ValidProfile(profile => profile["cutoffMarginMin"] = 41));

        var reading = await ActivateAsync(client, warehouse.Id, 2);

        Assert.Equal(2, reading.GetProperty("active").GetProperty("number").GetInt32());
        Assert.Equal(41, reading.GetProperty("active").GetProperty("profile").GetProperty("cutoffMarginMin").GetInt32());
        var previous = VersionOf(reading, 1);
        var current = VersionOf(reading, 2);
        Assert.Equal(("Superseded", "Active"), (previous.GetProperty("status").GetString(), current.GetProperty("status").GetString()));
        Assert.Equal("Caller", previous.GetProperty("supersededByName").GetString());
        Assert.Equal(current.GetProperty("activatedAt").GetDateTimeOffset(), previous.GetProperty("supersededAt").GetDateTimeOffset());
        Assert.Equal("Caller", current.GetProperty("activatedByName").GetString());
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operating_profile_versions WHERE status = 'Active'"));
    }

    [Fact]
    public async Task ReactivatingASupersededVersionMakesItActiveAgain()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await SaveAsync(client, warehouse.Id, activate: true);
        await SaveAsync(client, warehouse.Id, activate: true);

        var reading = await ActivateAsync(client, warehouse.Id, 1);

        Assert.Equal(1, reading.GetProperty("active").GetProperty("number").GetInt32());
        var back = VersionOf(reading, 1);
        Assert.Equal("Active", back.GetProperty("status").GetString());
        // Volver a una anterior limpia sus marcas de reemplazo.
        Assert.Equal(JsonValueKind.Null, back.GetProperty("supersededAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, back.GetProperty("supersededByName").ValueKind);
        Assert.Equal("Superseded", VersionOf(reading, 2).GetProperty("status").GetString());
    }

    [Fact]
    public async Task ActivatingTheActiveVersionIs200AndWritesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        var saved = await SaveAsync(client, warehouse.Id, activate: true);
        var id = (await ScalarAsync<Guid>(database, "SELECT id FROM wms.operating_profile_versions")).ToString();

        var reading = await ActivateAsync(client, warehouse.Id, 1);

        Assert.Equal(1, reading.GetProperty("active").GetProperty("number").GetInt32());
        Assert.Equal(
            saved.GetProperty("active").GetProperty("activatedAt").GetDateTimeOffset(),
            reading.GetProperty("active").GetProperty("activatedAt").GetDateTimeOffset());
        Assert.Equal(2L, await ScalarAsync<long>(database, "SELECT version FROM wms.operating_profile_versions"));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.operating_profile.activated", id));
    }

    [Fact]
    public async Task AnUnknownNumberIs404VersionNotFoundAndANumberOfAnotherWarehouseToo()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var here = await CreateWarehouseAsync(manager, "BOG");
        var there = await CreateWarehouseAsync(manager, "MDE");
        await SaveAsync(client, there.Id);

        // La 9 no existe; la 1 es de la otra bodega; 0 y -1 tampoco son versiones.
        foreach (var number in new[] { 9, 1, 0, -1 })
        {
            var response = await client.SendAsync(ActivateRequest(here.Id, number), Ct);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("wms.operating_profile.version_not_found", await CodeOfAsync(response));
        }

        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operating_profile_versions WHERE status = 'Active'"));
    }

    [Fact]
    public async Task TwoActivationsAtOnceLeaveExactlyOneActive()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await SaveAsync(client, warehouse.Id, activate: true);
        await SaveAsync(client, warehouse.Id);
        await SaveAsync(client, warehouse.Id);

        var responses = await Task.WhenAll(
            client.SendAsync(ActivateRequest(warehouse.Id, 2), Ct),
            client.SendAsync(ActivateRequest(warehouse.Id, 3), Ct),
            client.SendAsync(ActivateRequest(warehouse.Id, 2), Ct),
            client.SendAsync(ActivateRequest(warehouse.Id, 3), Ct));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operating_profile_versions WHERE status = 'Active'"));
    }

    [Fact]
    public async Task EveryActivationLeavesAnAuditEntryWithThePreviousNumber()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await SaveAsync(client, warehouse.Id, activate: true);
        await SaveAsync(client, warehouse.Id);

        await ActivateAsync(client, warehouse.Id, 2);

        var second = (await ScalarAsync<Guid>(database, "SELECT id FROM wms.operating_profile_versions WHERE number = 2")).ToString();
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.operating_profile.activated", second));
        var fields = await ScalarAsync<string>(
            database,
            "SELECT changed_fields::text FROM audit.entries WHERE action = 'wms.operating_profile.activated' AND resource_id = @id",
            ("id", second));
        using var document = JsonDocument.Parse(fields);
        Assert.Equal(
            ("2", "1"),
            (document.RootElement.GetProperty("number").GetString(), document.RootElement.GetProperty("previousActiveNumber").GetString()));
        Assert.Equal(warehouse.Id.ToString(), document.RootElement.GetProperty("warehouseId").GetString());
    }

    [Fact]
    public async Task ActivatingCreatesOrChangesNoTask()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        using var client = CreateIntelligence(factory);
        var now = DateTimeOffset.UtcNow;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var pick = WarehouseTask.CreatePick(
                s.TenantId,
                $"T-{Guid.NewGuid():N}"[..32],
                new WarehouseId(s.WarehouseId),
                new OwnerId(s.OwnerId),
                [WarehouseTaskLine.CreatePick(s.VariantId, null, new LocationId(s.BinA), 2m, null)],
                Guid.CreateVersion7(),
                null,
                now);
            scope.ServiceProvider.GetRequiredService<IWarehouseTaskRepository>().Add(pick);
            await scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);
        }

        const string snapshot = "SELECT coalesce(string_agg(id::text || ':' || version::text || ':' || status, ',' ORDER BY id), '') FROM wms.tasks";
        var before = await ScalarAsync<string>(database, snapshot);
        await SaveAsync(client, s.WarehouseId, activate: true);
        await SaveAsync(client, s.WarehouseId);

        await ActivateAsync(client, s.WarehouseId, 2);

        Assert.Equal(before, await ScalarAsync<string>(database, snapshot));
        Assert.NotEmpty(before);
    }

    [Fact]
    public async Task ActivatingNeedsTheManagePermissionAndTheTenantsOwnWarehouse()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        using var reader = CreateIntelligenceReader(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await SaveAsync(client, warehouse.Id);

        var readOnly = await reader.SendAsync(ActivateRequest(warehouse.Id, 1), Ct);
        var unknownWarehouse = await client.SendAsync(ActivateRequest(Guid.CreateVersion7(), 1), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, readOnly.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, unknownWarehouse.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(unknownWarehouse));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operating_profile_versions WHERE status = 'Active'"));
    }
}
