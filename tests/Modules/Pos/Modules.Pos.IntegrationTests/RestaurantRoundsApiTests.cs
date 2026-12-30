using System.Net;
using System.Net.Http.Json;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Npgsql;
using Testcontainers.PostgreSql;
using static Modules.Pos.IntegrationTests.PosApiHarness;
using static Modules.Pos.IntegrationTests.RestaurantTenant;

namespace Modules.Pos.IntegrationTests;

/// <summary>Spec 907, las comandas de punta a punta: Hamburguesa a 18.500 y Limonada a 6.000, en COP.</summary>
public sealed class RestaurantRoundsApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid TableId = Guid.CreateVersion7();

    private sealed record Scene(RestaurantTenant Restaurant, Guid BurgerId, Guid LemonadeId, Guid CheckId)
    {
        public HttpClient Manager => Restaurant.Manager;

        public Guid TenantId => Restaurant.Tenant.TenantId;

        public string Url => Restaurant.Url;
    }

    /// <summary>Un salón con una mesa ocupada y dos productos; la cuenta la abre el dueño.</summary>
    private static async Task<Scene> ArrangeSceneAsync(QepApiFactory factory, PostgreSqlContainer database)
    {
        var restaurant = await ArrangeAsync(factory, database);
        await restaurant.SaveAsync(0, Layout(Table(TableId, "Mesa 1", 3m)));
        var tenant = restaurant.Tenant;
        var burger = await CreateProductAsync(tenant.Seeder, tenant.TenantId, "HAM-1", "Hamburguesa", 18_500m, null);
        var lemonade = await CreateProductAsync(tenant.Seeder, tenant.TenantId, "LIM-1", "Limonada", 6_000m, null);
        var checkId = Guid.CreateVersion7();
        var opened = await restaurant.Manager.PostAsJsonAsync(
            $"{restaurant.Url}/checks", new { id = checkId, tableId = TableId, guestCount = 3 }, Ct);
        Assert.Equal(HttpStatusCode.Created, opened.StatusCode);
        return new Scene(
            restaurant,
            await VariantOfAsync(restaurant, "Hamburguesa"),
            await VariantOfAsync(restaurant, "Limonada"),
            checkId);
    }

    private static async Task<Guid> VariantOfAsync(RestaurantTenant restaurant, string name)
    {
        var page = await restaurant.Manager.GetFromJsonAsync<PosPage<PosCatalogProductResponse>>(
            $"{restaurant.Url}/products?search={name}", Ct);
        return Assert.Single(Assert.Single(page!.Items).Variants).VariantId;
    }

    private static object Item(Guid variantId, decimal quantity = 1m, string? note = null) =>
        new { variantId, quantity, note };

    private static Task<HttpResponseMessage> SendAsync(
        string url, HttpClient client, Guid checkId, Guid roundId, params object[] items) =>
        client.PostAsJsonAsync($"{url}/checks/{checkId}/rounds", new { id = roundId, items }, Ct);

    private static Task<HttpResponseMessage> CancelAsync(string url, HttpClient client, Guid itemId, string? reason) =>
        client.PostAsJsonAsync($"{url}/items/{itemId}/cancel", new { reason }, Ct);

    private static Task<HttpResponseMessage> ReleaseAsync(Scene scene) =>
        scene.Manager.PostAsync($"{scene.Url}/checks/{scene.CheckId}/release", content: null, Ct);

    private static async Task<TableCheckDetailDto> DetailAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == status, $"{response.StatusCode}: {text}");
        var check = await response.Content.ReadFromJsonAsync<TableCheckDetailDto>(Ct);
        Assert.NotNull(check);
        return check;
    }

    private static async Task<TableCheckDetailDto> ReadAsync(Scene scene) =>
        await DetailAsync(await scene.Manager.GetAsync($"{scene.Url}/checks/{scene.CheckId}", Ct), HttpStatusCode.OK);

    private static Task<long> RoundsOfAsync(PostgreSqlContainer database, Guid tenantId) =>
        CountAsync(database, "SELECT count(*) FROM pos.kitchen_rounds WHERE tenant_id = @tenantId", ("tenantId", tenantId));

    private static Task<NpgsqlTransaction> HoldCheckAsync(NpgsqlConnection holder, Scene scene) =>
        HoldAsync(holder, "SELECT 1 FROM pos.table_checks WHERE id = @id FOR UPDATE", ("id", scene.CheckId));

    private static Task WaitForLockQueueAsync(
        PostgreSqlContainer database, long length, params Task<HttpResponseMessage>[] requests) =>
        WaitUntilAsync(
            async () => await WaitingOnTableChecksAsync(database) == length,
            $"{length} requests to be waiting on the check", requests);

    [Fact]
    public async Task AWaiterSendsARoundAndReadsTheCheck()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeSceneAsync(factory, database);
        var waiter = await InviteMemberAsync(factory, database, scene.Restaurant.Tenant, WaiterPermissions, "cashier");
        var roundId = Guid.CreateVersion7();

        var response = await SendAsync(
            scene.Url, waiter.Client, scene.CheckId, roundId,
            Item(scene.BurgerId, 2m, "sin cebolla"), Item(scene.LemonadeId));

        var sent = await DetailAsync(response, HttpStatusCode.Created);
        Assert.EndsWith($"/restaurant/checks/{scene.CheckId}", response.Headers.Location?.ToString(), StringComparison.Ordinal);
        var read = await DetailAsync(
            await waiter.Client.GetAsync($"{scene.Url}/checks/{scene.CheckId}", Ct), HttpStatusCode.OK);
        foreach (var check in new[] { sent, read })
        {
            Assert.Equal(("COP", 43_000m, true, "Mesa 1"), (check.Currency, check.Total, check.HasItems, check.TableName));
            var round = Assert.Single(check.Rounds);
            Assert.Equal(roundId, round.Id);
            Assert.Equal(TimeSpan.FromHours(-5), round.SentAtLocal.Offset);
            Assert.Equal(
                [("Hamburguesa", 37_000m, "sin cebolla", "Sent"), ("Limonada", 6_000m, null, "Sent")],
                round.Items.Select(item => (item.ProductName, item.LineTotal, item.Note, item.Status)));
        }

        var floorCheck = (await scene.Restaurant.GetAsync()).Tables[0].Check;
        Assert.Equal(("COP", 43_000m), (floorCheck!.Currency, floorCheck.Total));

        var products = await waiter.Client.GetAsync($"{scene.Url}/products", Ct);
        var categories = await waiter.Client.GetAsync($"{scene.Url}/categories", Ct);
        var posProducts = await waiter.Client.GetAsync($"{PosUrl(scene.TenantId)}/products", Ct);
        Assert.Equal(HttpStatusCode.OK, products.StatusCode);
        Assert.Equal(2, (await products.Content.ReadFromJsonAsync<PosPage<PosCatalogProductResponse>>(Ct))!.Total);
        Assert.Equal(HttpStatusCode.OK, categories.StatusCode);
        Assert.Equal(2, (await categories.Content.ReadFromJsonAsync<PosCategoriesResponse>(Ct))!.Total);
        Assert.Equal(HttpStatusCode.Forbidden, posProducts.StatusCode);
    }

    [Fact]
    public async Task RepeatingARoundDoesNotDuplicateIt()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeSceneAsync(factory, database);
        var roundId = Guid.CreateVersion7();
        Task<HttpResponseMessage> Send(Guid id) =>
            SendAsync(scene.Url, scene.Manager, scene.CheckId, id, Item(scene.LemonadeId));

        await DetailAsync(await Send(roundId), HttpStatusCode.Created);
        var again = await DetailAsync(await Send(roundId), HttpStatusCode.OK);

        Assert.Equal(6_000m, again.Total);
        Assert.Equal(1, await RoundsOfAsync(database, scene.TenantId));

        // Los dos envíos a la vez: con la cuenta retenida hacen fila, y el segundo ya la encuentra enviada.
        var other = Guid.CreateVersion7();
        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await using var held = await HoldCheckAsync(holder, scene);
        var first = Send(other);
        await WaitForLockQueueAsync(database, 1, first);
        var second = Send(other);
        await WaitForLockQueueAsync(database, 2, first, second);
        await held.RollbackAsync(Ct);

        await DetailAsync(await first, HttpStatusCode.Created);
        Assert.Equal(12_000m, (await DetailAsync(await second, HttpStatusCode.OK)).Total);
        Assert.Equal(2, await RoundsOfAsync(database, scene.TenantId));
        Assert.Equal(2, await AuditCountAsync(database, scene.TenantId, "restaurant.round.sent"));
    }

    [Fact]
    public async Task APriceChangeDoesNotTouchWhatWasSent()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeSceneAsync(factory, database);
        await DetailAsync(
            await SendAsync(scene.Url, scene.Manager, scene.CheckId, Guid.CreateVersion7(), Item(scene.BurgerId)),
            HttpStatusCode.Created);

        await ExecuteSqlAsync(
            database, "UPDATE catalog.product_prices SET amount = 25000 WHERE variant_id = @id AND currency = 'COP'",
            ("id", scene.BurgerId));

        Assert.Equal(18_500m, (await ReadAsync(scene)).Total);
        var after = await DetailAsync(
            await SendAsync(scene.Url, scene.Manager, scene.CheckId, Guid.CreateVersion7(), Item(scene.BurgerId)),
            HttpStatusCode.Created);
        Assert.Equal([18_500m, 25_000m], after.Rounds.Select(round => round.Items[0].UnitPrice));
        Assert.Equal(43_500m, after.Total);
    }

    [Fact]
    public async Task AnInactiveOrUnpricedProductIsUnavailable()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeSceneAsync(factory, database);
        var tenant = scene.Restaurant.Tenant;
        await CreateProductAsync(
            tenant.Seeder, tenant.TenantId, "VIN-1", "Vino", 0m, null,
            prices: new Dictionary<string, decimal> { ["EUR"] = 10m });
        var unpriced = await VariantOfAsync(scene.Restaurant, "Vino");
        await ExecuteSqlAsync(database, "UPDATE catalog.products SET is_active = false WHERE id = (SELECT product_id FROM catalog.product_variants WHERE id = @id)", ("id", scene.LemonadeId));

        foreach (var variantId in new[] { scene.LemonadeId, unpriced })
        {
            var response = await SendAsync(
                scene.Url, scene.Manager, scene.CheckId, Guid.CreateVersion7(), Item(variantId), Item(scene.BurgerId));

            var problem = await ProblemAsync(
                response, HttpStatusCode.UnprocessableEntity, "restaurant.item.product_unavailable");
            var field = Assert.Single(problem.GetProperty("errors").EnumerateObject());
            Assert.Equal("items[0].variantId", field.Name);
        }

        Assert.Equal(0, await RoundsOfAsync(database, scene.TenantId));
    }

    [Fact]
    public async Task CancellingNeedsAReasonAndKeepsTheItemVisible()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeSceneAsync(factory, database);
        var sent = await DetailAsync(
            await SendAsync(
                scene.Url, scene.Manager, scene.CheckId, Guid.CreateVersion7(),
                Item(scene.BurgerId, 2m), Item(scene.LemonadeId)),
            HttpStatusCode.Created);
        var burger = sent.Rounds[0].Items[0].Id;

        var blank = await CancelAsync(scene.Url, scene.Manager, burger, "  ");

        var problem = await ProblemAsync(blank, HttpStatusCode.UnprocessableEntity, "restaurant.item.reason_required");
        Assert.True(problem.GetProperty("errors").TryGetProperty("reason", out _));

        await DetailAsync(await CancelAsync(scene.Url, scene.Manager, burger, "cliente cambió"), HttpStatusCode.OK);

        var read = await ReadAsync(scene);
        Assert.Equal((6_000m, true), (read.Total, read.HasItems));
        var item = read.Rounds[0].Items[0];
        Assert.Equal(("Cancelled", "cliente cambió", 37_000m), (item.Status, item.CancelReason, item.LineTotal));
        Assert.Equal(TimeSpan.FromHours(-5), item.CancelledAtLocal!.Value.Offset);
        Assert.Equal(1, await AuditCountAsync(database, scene.TenantId, "restaurant.item.cancelled"));
    }

    [Fact]
    public async Task CancellingTwiceAtOnceCancelsOnce()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeSceneAsync(factory, database);
        var sent = await DetailAsync(
            await SendAsync(scene.Url, scene.Manager, scene.CheckId, Guid.CreateVersion7(), Item(scene.LemonadeId)),
            HttpStatusCode.Created);
        var itemId = sent.Rounds[0].Items[0].Id;

        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await using var held = await HoldCheckAsync(holder, scene);
        var first = CancelAsync(scene.Url, scene.Manager, itemId, "uno");
        await WaitForLockQueueAsync(database, 1, first);
        var second = CancelAsync(scene.Url, scene.Manager, itemId, "dos");
        await WaitForLockQueueAsync(database, 2, first, second);
        await held.RollbackAsync(Ct);

        await DetailAsync(await first, HttpStatusCode.OK);
        await ProblemAsync(await second, HttpStatusCode.UnprocessableEntity, "restaurant.item.already_cancelled");
        Assert.Equal("uno", (await ReadAsync(scene)).Rounds[0].Items[0].CancelReason);
        Assert.Equal(1, await AuditCountAsync(database, scene.TenantId, "restaurant.item.cancelled"));
    }

    [Fact]
    public async Task AWaiterCannotCancelAnItem()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeSceneAsync(factory, database);
        var waiter = await InviteMemberAsync(factory, database, scene.Restaurant.Tenant, WaiterPermissions, "cashier");
        var sent = await DetailAsync(
            await SendAsync(scene.Url, waiter.Client, scene.CheckId, Guid.CreateVersion7(), Item(scene.LemonadeId)),
            HttpStatusCode.Created);

        var response = await CancelAsync(scene.Url, waiter.Client, sent.Rounds[0].Items[0].Id, "error");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("Sent", (await ReadAsync(scene)).Rounds[0].Items[0].Status);
    }

    [Fact]
    public async Task ACheckWithItemsCannotBeReleased()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeSceneAsync(factory, database);
        var sent = await DetailAsync(
            await SendAsync(scene.Url, scene.Manager, scene.CheckId, Guid.CreateVersion7(), Item(scene.LemonadeId)),
            HttpStatusCode.Created);

        await ProblemAsync(await ReleaseAsync(scene), HttpStatusCode.UnprocessableEntity, "restaurant.check.has_items");

        await DetailAsync(
            await CancelAsync(scene.Url, scene.Manager, sent.Rounds[0].Items[0].Id, "se fueron"), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.OK, (await ReleaseAsync(scene)).StatusCode);
        Assert.Equal("Released", (await ReadAsync(scene)).Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SendingWhileReleasingNeverLeavesItemsInAReleasedCheck(bool sendFirst)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeSceneAsync(factory, database);
        Task<HttpResponseMessage> Send() =>
            SendAsync(scene.Url, scene.Manager, scene.CheckId, Guid.CreateVersion7(), Item(scene.LemonadeId));
        Task<HttpResponseMessage> Release() => ReleaseAsync(scene);

        // Con la fila retenida las dos peticiones hacen fila, y Postgres las atiende en orden de llegada.
        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await using var held = await HoldCheckAsync(holder, scene);
        var first = sendFirst ? Send() : Release();
        await WaitForLockQueueAsync(database, 1, first);
        var second = sendFirst ? Release() : Send();
        await WaitForLockQueueAsync(database, 2, first, second);
        await held.RollbackAsync(Ct);

        var sent = await (sendFirst ? first : second);
        var released = await (sendFirst ? second : first);
        if (sendFirst)
        {
            await DetailAsync(sent, HttpStatusCode.Created);
            await ProblemAsync(released, HttpStatusCode.UnprocessableEntity, "restaurant.check.has_items");
        }
        else
        {
            Assert.Equal(HttpStatusCode.OK, released.StatusCode);
            await ProblemAsync(sent, HttpStatusCode.UnprocessableEntity, "restaurant.check.closed");
        }

        var check = await ReadAsync(scene);
        Assert.Equal(sendFirst ? ("Open", 1) : ("Released", 0), (check.Status, check.Rounds.Count));
    }

    [Fact]
    public async Task AnotherTenantIsForbidden()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var mine = await ArrangeSceneAsync(factory, database);
        var theirs = await ArrangeSceneAsync(factory, database);
        var sent = await DetailAsync(
            await SendAsync(theirs.Url, theirs.Manager, theirs.CheckId, Guid.CreateVersion7(), Item(theirs.LemonadeId)),
            HttpStatusCode.Created);
        var theirItem = sent.Rounds[0].Items[0].Id;

        var onTheirRoute = new[]
        {
            await mine.Manager.GetAsync($"{theirs.Url}/products", Ct),
            await mine.Manager.GetAsync($"{theirs.Url}/categories", Ct),
            await mine.Manager.GetAsync($"{theirs.Url}/checks/{theirs.CheckId}", Ct),
            await SendAsync(theirs.Url, mine.Manager, theirs.CheckId, Guid.CreateVersion7(), Item(theirs.LemonadeId)),
            await CancelAsync(theirs.Url, mine.Manager, theirItem, "error"),
        };
        var onMyRoute = new[]
        {
            await mine.Manager.GetAsync($"{mine.Url}/checks/{theirs.CheckId}", Ct),
            await SendAsync(mine.Url, mine.Manager, theirs.CheckId, Guid.CreateVersion7(), Item(mine.LemonadeId)),
            await CancelAsync(mine.Url, mine.Manager, theirItem, "error"),
        };

        Assert.All(onTheirRoute, response => Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));
        foreach (var response in onMyRoute)
        {
            await ProblemAsync(response, HttpStatusCode.NotFound, "restaurant.check.not_found");
        }
    }

    [Fact]
    public async Task WithRestaurantOffTheRoutesAreForbidden()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenant = await RegisterTenantAsync(factory);
        await EnablePosAsync(database, tenant.TenantId);
        using var client = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagerPermissions);
        var url = new RestaurantTenant(tenant, client).Url;
        var id = Guid.CreateVersion7();

        var responses = new[]
        {
            await client.GetAsync($"{url}/products", Ct),
            await client.GetAsync($"{url}/categories", Ct),
            await client.GetAsync($"{url}/checks/{id}", Ct),
            await SendAsync(url, client, id, id, Item(id)),
            await CancelAsync(url, client, id, "error"),
        };

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));
    }
}
