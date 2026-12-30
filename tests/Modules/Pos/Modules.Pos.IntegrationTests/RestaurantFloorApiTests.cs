using System.Net;
using System.Net.Http.Json;
using Modules.Pos.Application.Restaurant;
using static Modules.Pos.IntegrationTests.PosApiHarness;
using static Modules.Pos.IntegrationTests.RestaurantTenant;

namespace Modules.Pos.IntegrationTests;

/// <summary>Spec 905, <c>GET /floor</c> y <c>PUT /layout</c>.</summary>
public sealed class RestaurantFloorApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid Terrace = Guid.CreateVersion7();
    private static readonly Guid TableId = Guid.CreateVersion7();
    private static readonly Guid OtherTableId = Guid.CreateVersion7();

    private static FloorLayoutRequest FullLayout() =>
        new(
            20.5m,
            13.25m,
            [new(Terrace, "Terraza", 15m, 6m, 6m, 12m, "Terrace")],
            [
                new(TableId, "Mesa 10", 4, "Round", 14.2m, 2.7m, 1.02m, 1.02m, 33.33m),
                new(OtherTableId, "Mesa 2", 2, "Rectangular", 3m, 3m, 1.5m, 0.75m, 90m),
            ],
            [
                new(Guid.CreateVersion7(), "Wall", null, 9m, 0m, 18m, 0.14m, 0m),
                new(Guid.CreateVersion7(), "Plant", "Palma", 8m, 8m, 0.5m, 0.5m, 45m),
            ]);

    [Fact]
    public async Task ANewTenantReadsTheDefaultFloor()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeAsync(factory, database);

        var floor = await restaurant.GetAsync();

        Assert.Equal(0, floor.Version);
        Assert.Equal(18m, floor.WidthM);
        Assert.Equal(12m, floor.LengthM);
        Assert.Empty(floor.Zones);
        Assert.Empty(floor.Tables);
        Assert.Empty(floor.Elements);
        Assert.Equal(new FloorSummaryDto(0, 0, 0), floor.Summary);
    }

    [Fact]
    public async Task WhatIsSavedComesBackTheSame()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeAsync(factory, database);
        var sent = FullLayout();

        var saved = await restaurant.SaveAsync(0, sent);
        var read = await restaurant.GetAsync();

        Assert.Equal(1, read.Version);
        Assert.Equal(saved.Zones, read.Zones);
        Assert.Equal(saved.Tables, read.Tables);
        Assert.Equal(saved.Elements, read.Elements);
        Assert.Equal(saved.Summary, read.Summary);
        Assert.Equal(sent.WidthM, read.WidthM);
        Assert.Equal(sent.LengthM, read.LengthM);
        Assert.Equal(
            sent.Zones!.Select(zone => (zone.Id, zone.Name!, zone.X, zone.Z, zone.WidthM, zone.DepthM, zone.FloorStyle!)),
            read.Zones.Select(zone => (zone.Id, zone.Name, zone.X, zone.Z, zone.WidthM, zone.DepthM, zone.FloorStyle)));
        Assert.Equal(
            sent.Tables!.Select(table => (table.Id, table.Name!, table.Seats, table.Shape!, table.X, table.Z, table.RotationDeg)),
            read.Tables.Select(table => (table.Id, table.Name, table.Seats, table.Shape, table.X, table.Z, table.RotationDeg)));
        Assert.Equal(
            sent.Elements!.Select(element => (element.Id, element.Kind!, element.Name, element.WidthM, element.RotationDeg)),
            read.Elements.Select(element => (element.Id, element.Kind, element.Name, element.WidthM, element.RotationDeg)));
    }

    [Fact]
    public async Task TheZoneOfATableIsCalculated()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeAsync(factory, database);

        var saved = await restaurant.SaveAsync(0, FullLayout());

        Assert.Equal(Terrace, saved.Tables[0].ZoneId);
        Assert.Null(saved.Tables[1].ZoneId);
    }

    [Fact]
    public async Task SavingWithoutIfMatchIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeAsync(factory, database);

        var response = await restaurant.PutAsync(restaurant.Manager, version: null, Layout());

        await ProblemAsync(response, HttpStatusCode.PreconditionRequired, "precondition.if_match_required");
    }

    [Fact]
    public async Task AStaleVersionIsAConflict()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeAsync(factory, database);
        await restaurant.SaveAsync(0, Layout(Table(TableId, "Mesa 1", 3m)));

        var response = await restaurant.PutAsync(restaurant.Manager, 0, Layout());

        await ProblemAsync(response, HttpStatusCode.PreconditionFailed, "concurrency.conflict");
        Assert.Single((await restaurant.GetAsync()).Tables);
    }

    [Fact]
    public async Task TwoFirstSavesAtOnceKeepOne()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeAsync(factory, database);

        var responses = await Task.WhenAll(
            restaurant.PutAsync(restaurant.Manager, 0, Layout(Table(TableId, "Mesa 1", 3m))),
            restaurant.PutAsync(restaurant.Manager, 0, Layout(Table(OtherTableId, "Mesa 2", 6m))));

        Assert.Equal(
            [HttpStatusCode.OK, HttpStatusCode.PreconditionFailed],
            responses.Select(response => response.StatusCode).Order());
        Assert.Single((await restaurant.GetAsync()).Tables);
    }

    [Fact]
    public async Task EachLayoutRuleAnswersItsCode()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeAsync(factory, database);

        var repeated = await ProblemAsync(
            await restaurant.PutAsync(restaurant.Manager, 0,
                Layout(Table(TableId, "Mesa 1", 3m), Table(OtherTableId, "mesa 1", 6m))),
            HttpStatusCode.UnprocessableEntity, "restaurant.table.name_taken");
        Assert.True(repeated.GetProperty("errors").TryGetProperty("tables[1].name", out _));
        Assert.Equal(OtherTableId, repeated.GetProperty("id").GetGuid());

        var outside = await ProblemAsync(
            await restaurant.PutAsync(restaurant.Manager, 0, Layout(Table(TableId, "Mesa 1", 17.9m))),
            HttpStatusCode.UnprocessableEntity, "restaurant.layout.out_of_bounds");
        Assert.Equal(TableId, outside.GetProperty("id").GetGuid());

        // Sin giro no se tocan; la primera, girada 90 grados, queda a lo largo de z y alcanza a la segunda.
        var turned = new FloorLayoutRequest(
            18m, 12m, [],
            [
                new(TableId, "Mesa 1", 4, "Rectangular", 4m, 4m, 2m, 0.6m, 90m),
                new(OtherTableId, "Mesa 2", 4, "Square", 4m, 5m, 0.6m, 0.6m, 0m),
            ],
            []);
        var overlap = await ProblemAsync(
            await restaurant.PutAsync(restaurant.Manager, 0, turned),
            HttpStatusCode.UnprocessableEntity, "restaurant.layout.overlap");
        Assert.Equal(TableId, overlap.GetProperty("id").GetGuid());
        Assert.Equal(OtherTableId, overlap.GetProperty("otherId").GetGuid());

        Assert.Equal(0, (await restaurant.GetAsync()).Version);
    }

    [Fact]
    public async Task SwappingTwoTableNamesIsAccepted()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeAsync(factory, database);
        await restaurant.SaveAsync(0, Layout(Table(TableId, "Mesa 1", 3m), Table(OtherTableId, "Mesa 2", 6m)));

        var saved = await restaurant.SaveAsync(1, Layout(Table(TableId, "Mesa 2", 3m), Table(OtherTableId, "Mesa 1", 6m)));

        Assert.Equal(["Mesa 2", "Mesa 1"], saved.Tables.Select(table => table.Name));
    }

    [Fact]
    public async Task ShrinkingTheRoomNamesThePieceLeftOutside()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeAsync(factory, database);
        var layout = Layout(Table(TableId, "Mesa 1", 3m), Table(OtherTableId, "Mesa 2", 16m));
        await restaurant.SaveAsync(0, layout);

        var response = await restaurant.PutAsync(restaurant.Manager, 1, layout with { WidthM = 10m });

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "restaurant.layout.out_of_bounds");
        Assert.Equal(OtherTableId, problem.GetProperty("id").GetGuid());
        var read = await restaurant.GetAsync();
        Assert.Equal(18m, read.WidthM);
        Assert.Equal(1, read.Version);
    }

    [Fact]
    public async Task WithRestaurantOffNoRouteAnswersData()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());

        var onlyPos = await RegisterTenantAsync(factory);
        await EnablePosAsync(database, onlyPos.TenantId);
        var posOff = await RegisterTenantAsync(factory);
        await EnablePosAsync(database, posOff.TenantId);
        await EnableRestaurantAsync(database, posOff.TenantId);
        await DisablePosAsync(database, posOff.TenantId);

        foreach (var tenant in new[] { onlyPos, posOff })
        {
            var restaurant = new RestaurantTenant(
                tenant, CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagerPermissions));
            var read = await restaurant.Manager.GetAsync($"{restaurant.Url}/floor", Ct);
            var write = await restaurant.PutAsync(restaurant.Manager, 0, Layout());

            Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        }
    }

    [Fact]
    public async Task AWaiterReadsTheFloorButCannotSaveIt()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeAsync(factory, database);
        var waiter = await InviteMemberAsync(factory, database, restaurant.Tenant, WaiterPermissions, "cashier");

        var read = await waiter.Client.GetAsync($"{restaurant.Url}/floor", Ct);
        var write = await restaurant.PutAsync(waiter.Client, 0, Layout());

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
    }

    [Fact]
    public async Task AnotherTenantIsForbidden()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var mine = await ArrangeAsync(factory, database);
        var theirs = await ArrangeAsync(factory, database);

        var read = await mine.Manager.GetAsync($"{theirs.Url}/floor", Ct);
        var write = await theirs.PutAsync(mine.Manager, 0, Layout());

        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        Assert.Equal(0, (await theirs.GetAsync()).Version);
    }
}
