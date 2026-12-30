using System.Net;
using System.Net.Http.Json;
using Modules.Pos.Application.Restaurant;
using Npgsql;
using Testcontainers.PostgreSql;
using static Modules.Pos.IntegrationTests.PosApiHarness;
using static Modules.Pos.IntegrationTests.RestaurantTenant;

namespace Modules.Pos.IntegrationTests;

/// <summary>Spec 905, las cuentas de mesa: abrir, mover y liberar.</summary>
public sealed class RestaurantChecksApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid TableId = Guid.CreateVersion7();
    private static readonly Guid OtherTableId = Guid.CreateVersion7();

    private static FloorLayoutRequest TwoTables() =>
        Layout(Table(TableId, "Mesa 1", 3m), Table(OtherTableId, "Mesa 2", 6m));

    /// <summary>Un salón con dos mesas y un miembro activo que atiende: el dueño.</summary>
    private static async Task<RestaurantTenant> ArrangeFloorAsync(QepApiFactory factory, PostgreSqlContainer database)
    {
        var restaurant = await ArrangeAsync(factory, database);
        await restaurant.SaveAsync(0, TwoTables());
        return restaurant;
    }

    private static Task<HttpResponseMessage> OpenAsync(
        RestaurantTenant restaurant, HttpClient client, Guid id, Guid tableId, int guests = 3) =>
        client.PostAsJsonAsync($"{restaurant.Url}/checks", new { id, tableId, guestCount = guests }, Ct);

    private static Task<HttpResponseMessage> MoveAsync(
        RestaurantTenant restaurant, HttpClient client, Guid id, Guid tableId) =>
        client.PostAsJsonAsync($"{restaurant.Url}/checks/{id}/move", new { tableId }, Ct);

    private static Task<HttpResponseMessage> ReleaseAsync(RestaurantTenant restaurant, HttpClient client, Guid id) =>
        client.PostAsync($"{restaurant.Url}/checks/{id}/release", content: null, Ct);

    private static async Task<TableCheckDto> CheckAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == status, $"{response.StatusCode}: {text}");
        var check = await response.Content.ReadFromJsonAsync<TableCheckDto>(Ct);
        Assert.NotNull(check);
        return check;
    }

    private static Task<long> ChecksOfAsync(PostgreSqlContainer database, Guid tenantId) =>
        CountAsync(database, "SELECT count(*) FROM pos.table_checks WHERE tenant_id = @tenantId", ("tenantId", tenantId));

    [Fact]
    public async Task OpeningATableOccupiesIt()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeFloorAsync(factory, database);
        var id = Guid.CreateVersion7();

        var response = await OpenAsync(restaurant, restaurant.Manager, id, TableId);
        var check = await CheckAsync(response, HttpStatusCode.Created);

        Assert.EndsWith($"/restaurant/checks/{id}", response.Headers.Location?.ToString(), StringComparison.Ordinal);
        Assert.Equal("Open", check.Status);
        Assert.Equal("Mesa 1", check.TableName);
        var floor = await restaurant.GetAsync();
        var table = floor.Tables[0];
        Assert.Equal("Occupied", table.Status);
        Assert.Equal(id, table.Check?.Id);
        Assert.Equal(3, table.Check?.GuestCount);
        Assert.DoesNotContain("@", table.Check!.WaiterName, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.FromHours(-5), table.Check.OpenedAtLocal.Offset);
        Assert.Equal("Free", floor.Tables[1].Status);
        Assert.Equal(new FloorSummaryDto(2, 1, 3), floor.Summary);
    }

    [Fact]
    public async Task TwoWaitersAtOnceOnlyOneOpensTheTable()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeFloorAsync(factory, database);
        var waiter = await InviteMemberAsync(factory, database, restaurant.Tenant, WaiterPermissions, "cashier");

        var responses = await Task.WhenAll(
            OpenAsync(restaurant, restaurant.Manager, Guid.CreateVersion7(), TableId),
            OpenAsync(restaurant, waiter.Client, Guid.CreateVersion7(), TableId));

        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        await ProblemAsync(
            Assert.Single(responses, response => response.StatusCode != HttpStatusCode.Created),
            HttpStatusCode.UnprocessableEntity, "restaurant.table.occupied");
        Assert.Equal(1, await ChecksOfAsync(database, restaurant.Tenant.TenantId));
    }

    [Fact]
    public async Task RepeatingTheSameIdDoesNotDuplicateTheCheck()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeFloorAsync(factory, database);
        var id = Guid.CreateVersion7();

        var first = await OpenAsync(restaurant, restaurant.Manager, id, TableId);
        var second = await OpenAsync(restaurant, restaurant.Manager, id, TableId);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(id, (await CheckAsync(second, HttpStatusCode.OK)).Id);
        Assert.Equal(1, await ChecksOfAsync(database, restaurant.Tenant.TenantId));

        var other = Guid.CreateVersion7();
        var atOnce = await Task.WhenAll(
            OpenAsync(restaurant, restaurant.Manager, other, OtherTableId),
            OpenAsync(restaurant, restaurant.Manager, other, OtherTableId));

        Assert.Equal(
            [HttpStatusCode.OK, HttpStatusCode.Created],
            atOnce.Select(response => response.StatusCode).Order());
        Assert.Equal(2, await ChecksOfAsync(database, restaurant.Tenant.TenantId));
    }

    [Fact]
    public async Task RetryingAnOpenAfterTheCheckMovedReturnsTheSameCheck()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeFloorAsync(factory, database);
        var id = Guid.CreateVersion7();
        await CheckAsync(await OpenAsync(restaurant, restaurant.Manager, id, TableId), HttpStatusCode.Created);
        await CheckAsync(await MoveAsync(restaurant, restaurant.Manager, id, OtherTableId), HttpStatusCode.OK);

        var retry = await CheckAsync(
            await OpenAsync(restaurant, restaurant.Manager, id, TableId), HttpStatusCode.OK);

        Assert.Equal(OtherTableId, retry.TableId);
        Assert.Equal(1, await ChecksOfAsync(database, restaurant.Tenant.TenantId));
    }

    [Fact]
    public async Task AnOccupiedTableCannotBeRemovedButCanBeMoved()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeFloorAsync(factory, database);
        var id = Guid.CreateVersion7();
        await CheckAsync(await OpenAsync(restaurant, restaurant.Manager, id, TableId), HttpStatusCode.Created);

        var removal = await restaurant.PutAsync(restaurant.Manager, 1, Layout(Table(OtherTableId, "Mesa 2", 6m)));

        var problem = await ProblemAsync(removal, HttpStatusCode.UnprocessableEntity, "restaurant.table.in_use");
        Assert.Equal(TableId, problem.GetProperty("id").GetGuid());

        var moved = await restaurant.SaveAsync(
            1, Layout(Table(TableId, "Mesa 1", 9m), Table(OtherTableId, "Mesa 2", 6m)));

        Assert.Equal(9m, moved.Tables[0].X);
        Assert.Equal(id, moved.Tables[0].Check?.Id);
    }

    [Fact]
    public async Task RemovingATableWhileItIsOpenedNeverLeavesAnOrphanCheck()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeFloorAsync(factory, database);

        var save = restaurant.PutAsync(restaurant.Manager, 1, Layout(Table(OtherTableId, "Mesa 2", 6m)));
        var open = OpenAsync(restaurant, restaurant.Manager, Guid.CreateVersion7(), TableId);
        await Task.WhenAll(save, open);
        var saved = await save;
        var opened = await open;

        var checks = await ChecksOfAsync(database, restaurant.Tenant.TenantId);
        if (opened.StatusCode == HttpStatusCode.Created)
        {
            await ProblemAsync(saved, HttpStatusCode.UnprocessableEntity, "restaurant.table.in_use");
            Assert.Equal(1, checks);
        }
        else
        {
            await ProblemAsync(opened, HttpStatusCode.UnprocessableEntity, "restaurant.table.not_found");
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            Assert.Equal(0, checks);
        }
    }

    [Fact]
    public async Task MovingFreesTheOldTable()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeFloorAsync(factory, database);
        var id = Guid.CreateVersion7();
        await CheckAsync(await OpenAsync(restaurant, restaurant.Manager, id, TableId), HttpStatusCode.Created);

        var moved = await CheckAsync(
            await MoveAsync(restaurant, restaurant.Manager, id, OtherTableId), HttpStatusCode.OK);

        Assert.Equal("Mesa 2", moved.TableName);
        var floor = await restaurant.GetAsync();
        Assert.Equal(["Free", "Occupied"], floor.Tables.Select(table => table.Status));
    }

    [Fact]
    public async Task MovingToAnOccupiedTableIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeFloorAsync(factory, database);
        var id = Guid.CreateVersion7();
        await CheckAsync(await OpenAsync(restaurant, restaurant.Manager, id, TableId), HttpStatusCode.Created);
        await CheckAsync(
            await OpenAsync(restaurant, restaurant.Manager, Guid.CreateVersion7(), OtherTableId), HttpStatusCode.Created);

        var response = await MoveAsync(restaurant, restaurant.Manager, id, OtherTableId);

        await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "restaurant.table.occupied");
    }

    [Fact]
    public async Task ReleasingACheckWithItemsIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeFloorAsync(factory, database);
        var id = Guid.CreateVersion7();
        await CheckAsync(await OpenAsync(restaurant, restaurant.Manager, id, TableId), HttpStatusCode.Created);
        // Nada suma consumo todavía: lo hace la rebanada de comandas.
        await ExecuteSqlAsync(database, "UPDATE pos.table_checks SET items_count = 1 WHERE id = @id", ("id", id));

        var rejected = await ReleaseAsync(restaurant, restaurant.Manager, id);

        await ProblemAsync(rejected, HttpStatusCode.UnprocessableEntity, "restaurant.check.has_items");

        await ExecuteSqlAsync(database, "UPDATE pos.table_checks SET items_count = 0 WHERE id = @id", ("id", id));
        var released = await CheckAsync(await ReleaseAsync(restaurant, restaurant.Manager, id), HttpStatusCode.OK);

        Assert.Equal("Released", released.Status);
        Assert.Equal("Free", (await restaurant.GetAsync()).Tables[0].Status);
    }

    [Fact]
    public async Task ACheckOfAnotherTenantIsNotFound()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var mine = await ArrangeFloorAsync(factory, database);
        var theirs = await ArrangeFloorAsync(factory, database);
        var id = Guid.CreateVersion7();
        await CheckAsync(await OpenAsync(theirs, theirs.Manager, id, TableId), HttpStatusCode.Created);

        var fromMine = await ReleaseAsync(mine, mine.Manager, id);
        var fromTheirRoute = await ReleaseAsync(theirs, mine.Manager, id);

        await ProblemAsync(fromMine, HttpStatusCode.NotFound, "restaurant.check.not_found");
        Assert.Equal(HttpStatusCode.Forbidden, fromTheirRoute.StatusCode);
    }

    [Fact]
    public async Task ServingDoesNotBumpTheLayoutVersion()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeFloorAsync(factory, database);
        var version = (await restaurant.GetAsync()).Version;
        var id = Guid.CreateVersion7();
        await CheckAsync(await OpenAsync(restaurant, restaurant.Manager, id, TableId), HttpStatusCode.Created);

        var saved = await restaurant.SaveAsync(
            version, Layout(Table(TableId, "Mesa 1", 3m), Table(OtherTableId, "Mesa 2", 9m)));

        Assert.Equal(version + 1, saved.Version);
    }

    [Fact]
    public async Task WithRestaurantOffTheCheckRoutesAreForbidden()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenant = await RegisterTenantAsync(factory);
        await EnablePosAsync(database, tenant.TenantId);
        var restaurant = new RestaurantTenant(
            tenant, CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagerPermissions));
        var id = Guid.CreateVersion7();

        var responses = new[]
        {
            await OpenAsync(restaurant, restaurant.Manager, id, TableId),
            await MoveAsync(restaurant, restaurant.Manager, id, TableId),
            await ReleaseAsync(restaurant, restaurant.Manager, id),
        };

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));
    }

    [Fact]
    public async Task ACashierCannotServeTables()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeFloorAsync(factory, database);
        // Lo que el Cajero recibe en el restaurante: sólo ver.
        var cashier = await InviteCashierAsync(factory, database, restaurant.Tenant, RestaurantPermissions.TableRead);
        var id = Guid.CreateVersion7();

        var read = await cashier.Client.GetAsync($"{restaurant.Url}/floor", Ct);
        var responses = new[]
        {
            await OpenAsync(restaurant, cashier.Client, id, TableId),
            await MoveAsync(restaurant, cashier.Client, id, OtherTableId),
            await ReleaseAsync(restaurant, cashier.Client, id),
        };

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));
    }

    [Fact]
    public async Task ReusingTheIdOfAnotherOpeningIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeFloorAsync(factory, database);
        var waiter = await InviteMemberAsync(factory, database, restaurant.Tenant, WaiterPermissions, "cashier");
        var id = Guid.CreateVersion7();
        await CheckAsync(await OpenAsync(restaurant, restaurant.Manager, id, TableId), HttpStatusCode.Created);

        var otherTable = await OpenAsync(restaurant, restaurant.Manager, id, OtherTableId);
        var otherWaiter = await OpenAsync(restaurant, waiter.Client, id, TableId);

        await ProblemAsync(otherTable, HttpStatusCode.UnprocessableEntity, "restaurant.check.id_conflict");
        await ProblemAsync(otherWaiter, HttpStatusCode.UnprocessableEntity, "restaurant.check.id_conflict");
        Assert.Equal(1, await ChecksOfAsync(database, restaurant.Tenant.TenantId));
        Assert.Equal("Free", (await restaurant.GetAsync()).Tables[1].Status);
    }

    [Fact]
    public async Task MovingAReleasedCheckIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeFloorAsync(factory, database);
        var id = Guid.CreateVersion7();
        await CheckAsync(await OpenAsync(restaurant, restaurant.Manager, id, TableId), HttpStatusCode.Created);
        await CheckAsync(await ReleaseAsync(restaurant, restaurant.Manager, id), HttpStatusCode.OK);

        var response = await MoveAsync(restaurant, restaurant.Manager, id, OtherTableId);

        await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "restaurant.check.closed");
        Assert.Equal(["Free", "Free"], (await restaurant.GetAsync()).Tables.Select(table => table.Status));
    }

    /// <summary>Abre una transacción que toma un candado y lo retiene hasta que se deshaga.</summary>
    private static async Task<NpgsqlTransaction> HoldAsync(
        NpgsqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(Ct);
        return transaction;
    }

    private static Task<long> WaitingOnTableChecksAsync(PostgreSqlContainer database) =>
        CountAsync(
            database,
            """
            SELECT count(*) FROM pg_stat_activity
            WHERE datname = current_database() AND wait_event_type = 'Lock' AND query LIKE '%table_checks%'
            """);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MovingAndReleasingAtOnceAreServedOneAfterTheOther(bool releaseFirst)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeFloorAsync(factory, database);
        var id = Guid.CreateVersion7();
        await CheckAsync(await OpenAsync(restaurant, restaurant.Manager, id, TableId), HttpStatusCode.Created);
        Task<HttpResponseMessage> Move() => MoveAsync(restaurant, restaurant.Manager, id, OtherTableId);
        Task<HttpResponseMessage> Release() => ReleaseAsync(restaurant, restaurant.Manager, id);

        // Con la fila retenida las dos peticiones hacen fila, y Postgres las atiende en orden de llegada.
        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await using var held = await HoldAsync(
            holder, "SELECT 1 FROM pos.table_checks WHERE id = @id FOR UPDATE", ("id", id));
        var first = releaseFirst ? Release() : Move();
        await WaitUntilAsync(
            async () => await WaitingOnTableChecksAsync(database) == 1, "the first request to be waiting", first);
        var second = releaseFirst ? Move() : Release();
        await WaitUntilAsync(
            async () => await WaitingOnTableChecksAsync(database) == 2, "both requests to be waiting", first, second);
        await held.RollbackAsync(Ct);

        var released = await (releaseFirst ? first : second);
        var moved = await (releaseFirst ? second : first);

        var check = await CheckAsync(released, HttpStatusCode.OK);
        Assert.Equal("Released", check.Status);
        if (releaseFirst)
        {
            await ProblemAsync(moved, HttpStatusCode.UnprocessableEntity, "restaurant.check.closed");
        }
        else
        {
            await CheckAsync(moved, HttpStatusCode.OK);
            Assert.Equal("Mesa 2", check.TableName);
        }

        var tenantId = restaurant.Tenant.TenantId;
        Assert.Equal(releaseFirst ? 0 : 1, await AuditCountAsync(database, tenantId, "restaurant.check.moved"));
        Assert.Equal(1, await AuditCountAsync(database, tenantId, "restaurant.check.released"));
        Assert.Equal(["Free", "Free"], (await restaurant.GetAsync()).Tables.Select(table => table.Status));
    }

    [Fact]
    public async Task TwoChecksMovingToTheSameTableOnlyOneArrives()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var restaurant = await ArrangeAsync(factory, database);
        var thirdTableId = Guid.CreateVersion7();
        await restaurant.SaveAsync(
            0,
            Layout(Table(TableId, "Mesa 1", 3m), Table(OtherTableId, "Mesa 2", 6m), Table(thirdTableId, "Mesa 3", 9m)));
        Guid[] ids = [Guid.CreateVersion7(), Guid.CreateVersion7()];
        await CheckAsync(await OpenAsync(restaurant, restaurant.Manager, ids[0], TableId), HttpStatusCode.Created);
        await CheckAsync(await OpenAsync(restaurant, restaurant.Manager, ids[1], OtherTableId), HttpStatusCode.Created);

        // SHARE deja pasar la consulta previa (mesa libre para las dos) y frena el UPDATE: decide el índice.
        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await using var held = await HoldAsync(holder, "LOCK TABLE pos.table_checks IN SHARE MODE");
        var requests = ids.Select(id => MoveAsync(restaurant, restaurant.Manager, id, thirdTableId)).ToArray();
        await WaitUntilAsync(
            async () => await WaitingOnTableChecksAsync(database) == 2, "both moves to be waiting", requests);
        await held.RollbackAsync(Ct);
        var responses = await Task.WhenAll(requests);

        var winner = Array.FindIndex(responses, response => response.StatusCode == HttpStatusCode.OK);
        Assert.True(winner >= 0, string.Join(", ", responses.Select(response => response.StatusCode)));
        var loser = 1 - winner;
        await CheckAsync(responses[winner], HttpStatusCode.OK);
        await ProblemAsync(responses[loser], HttpStatusCode.UnprocessableEntity, "restaurant.table.occupied");
        var tables = (await restaurant.GetAsync()).Tables;
        Assert.Equal(ids[winner], tables[2].Check?.Id);
        Assert.Equal(ids[loser], tables[loser].Check?.Id);
        Assert.Equal("Free", tables[winner].Status);
        Assert.Equal(1, await AuditCountAsync(database, restaurant.Tenant.TenantId, "restaurant.check.moved"));
    }
}
