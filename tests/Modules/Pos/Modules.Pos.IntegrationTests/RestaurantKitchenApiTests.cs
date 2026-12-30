using System.Net;
using System.Net.Http.Json;
using Modules.Pos.Application.Restaurant;
using Npgsql;
using static Modules.Pos.IntegrationTests.PosApiHarness;
using static Modules.Pos.IntegrationTests.RestaurantScene;
using static Modules.Pos.IntegrationTests.RestaurantTenant;

namespace Modules.Pos.IntegrationTests;

/// <summary>Spec 909, la cocina de punta a punta.</summary>
public sealed class RestaurantKitchenApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<HttpResponseMessage> ReadyAsync(string url, HttpClient client, Guid itemId) =>
        client.PostAsync($"{url}/items/{itemId}/ready", content: null, Ct);

    private static Task<HttpResponseMessage> ServedAsync(string url, HttpClient client, Guid itemId) =>
        client.PostAsync($"{url}/items/{itemId}/served", content: null, Ct);

    private static Task<HttpResponseMessage> PutSettingsAsync(string url, HttpClient client, params Guid[] categoryIds) =>
        client.PutAsJsonAsync($"{url}/settings", new { kitchenExcludedCategoryIds = categoryIds }, Ct);

    private static async Task<T> OkAsync<T>(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {text}");
        var body = await response.Content.ReadFromJsonAsync<T>(Ct);
        Assert.NotNull(body);
        return body;
    }

    private static async Task<KitchenBoardDto> KitchenAsync(RestaurantScene scene) =>
        await OkAsync<KitchenBoardDto>(await scene.Manager.GetAsync($"{scene.Url}/kitchen", Ct));

    private static async Task<bool> HasReadyItemsAsync(RestaurantScene scene) =>
        (await scene.Restaurant.GetAsync()).Tables[0].Check!.HasReadyItems;

    private static async Task<TableCheckDetailDto> SendRoundAsync(RestaurantScene scene, params object[] items) =>
        await DetailAsync(
            await SendAsync(scene.Url, scene.Manager, scene.CheckId, Guid.CreateVersion7(), items),
            HttpStatusCode.Created);

    [Fact]
    public async Task TheKitchenPreparesWhatTheWaiterSends()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeSceneAsync(factory, database);
        await SendRoundAsync(scene, Item(scene.BurgerId, 2m, "sin cebolla"));
        var sent = await SendRoundAsync(scene, Item(scene.LemonadeId));
        var burger = sent.Rounds[0].Items[0].Id;

        var board = await KitchenAsync(scene);

        Assert.Equal(["Hamburguesa", "Limonada"], board.Rounds.Select(round => Assert.Single(round.Items).ProductName));
        Assert.Equal(("Mesa 1", "sin cebolla", "Sent"),
            (board.Rounds[0].TableName, board.Rounds[0].Items[0].Note, board.Rounds[0].Items[0].Status));
        Assert.False(await HasReadyItemsAsync(scene));

        var ticket = await OkAsync<KitchenTicketDto>(await ReadyAsync(scene.Url, scene.Manager, burger));
        Assert.Equal("Ready", Assert.Single(ticket.Items).Status);
        Assert.True(await HasReadyItemsAsync(scene));
        Assert.Equal("Limonada", Assert.Single(Assert.Single((await KitchenAsync(scene)).Rounds).Items).ProductName);

        var served = await OkAsync<TableCheckDetailDto>(await ServedAsync(scene.Url, scene.Manager, burger));
        Assert.Equal("Served", served.Rounds[0].Items[0].Status);
        Assert.False(await HasReadyItemsAsync(scene));
        Assert.Equal(1, await AuditCountAsync(database, scene.TenantId, "restaurant.item.ready"));
        Assert.Equal(1, await AuditCountAsync(database, scene.TenantId, "restaurant.item.served"));
    }

    [Fact]
    public async Task AnExcludedCategoryNeverReachesTheKitchenAndIsServed()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeSceneAsync(factory, database);
        var tenant = scene.Restaurant.Tenant;
        var drinks = await CreateCategoryAsync(tenant.Seeder, tenant.TenantId, "Bebidas");
        var juices = await CreateCategoryAsync(tenant.Seeder, tenant.TenantId, "Jugos", drinks);
        await CreateProductAsync(tenant.Seeder, tenant.TenantId, "JUG-1", "Jugo", 5_000m, null, categoryId: juices);
        var juice = await VariantOfAsync(scene.Restaurant, "Jugo");

        var saved = await OkAsync<RestaurantSettingsDto>(await PutSettingsAsync(scene.Url, scene.Manager, drinks));
        Assert.Equal([drinks], saved.KitchenExcludedCategoryIds);
        var read = await OkAsync<RestaurantSettingsDto>(await scene.Manager.GetAsync($"{scene.Url}/settings", Ct));
        Assert.Equal([drinks], read.KitchenExcludedCategoryIds);

        var sent = await SendRoundAsync(scene, Item(juice));
        var item = sent.Rounds[0].Items[0];
        Assert.True(item.SkipsKitchen);
        Assert.Empty((await KitchenAsync(scene)).Rounds);
        await ProblemAsync(
            await ReadyAsync(scene.Url, scene.Manager, item.Id), HttpStatusCode.UnprocessableEntity,
            "restaurant.item.invalid_status");

        var served = await OkAsync<TableCheckDetailDto>(await ServedAsync(scene.Url, scene.Manager, item.Id));
        Assert.Equal(("Served", 5_000m), (served.Rounds[0].Items[0].Status, served.Total));
    }

    [Fact]
    public async Task AnUnknownCategoryIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeSceneAsync(factory, database);

        var response = await PutSettingsAsync(scene.Url, scene.Manager, Guid.CreateVersion7());

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.True(problem.GetProperty("errors").TryGetProperty("kitchenExcludedCategoryIds", out _));
    }

    // E5: cocina ve el plato cancelado y no lo prepara.
    [Fact]
    public async Task TheKitchenSeesACancelledItem()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeSceneAsync(factory, database);
        var sent = await SendRoundAsync(scene, Item(scene.BurgerId));

        await DetailAsync(
            await CancelAsync(scene.Url, scene.Manager, sent.Rounds[0].Items[0].Id, "cambió"), HttpStatusCode.OK);

        var item = Assert.Single(Assert.Single((await KitchenAsync(scene)).Rounds).Items);
        Assert.Equal("Cancelled", item.Status);
    }

    [Fact]
    public async Task ACancelledItemCannotBeMarked()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeSceneAsync(factory, database);
        var sent = await SendRoundAsync(scene, Item(scene.BurgerId));
        var item = sent.Rounds[0].Items[0].Id;
        await DetailAsync(await CancelAsync(scene.Url, scene.Manager, item, "cambió"), HttpStatusCode.OK);

        foreach (var response in new[]
        {
            await ReadyAsync(scene.Url, scene.Manager, item),
            await ServedAsync(scene.Url, scene.Manager, item),
        })
        {
            await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "restaurant.item.invalid_status");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MarkingReadyAndCancellingAtOnceAreServedOneAfterTheOther(bool cancelFirst)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeSceneAsync(factory, database);
        var sent = await SendRoundAsync(scene, Item(scene.BurgerId));
        var itemId = sent.Rounds[0].Items[0].Id;
        Task<HttpResponseMessage> Cancel() => CancelAsync(scene.Url, scene.Manager, itemId, "cambió");
        Task<HttpResponseMessage> Ready() => ReadyAsync(scene.Url, scene.Manager, itemId);

        // Con la fila de la cuenta retenida las dos peticiones hacen fila, y Postgres las atiende en orden de llegada.
        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await using var held = await HoldCheckAsync(holder, scene);
        var first = cancelFirst ? Cancel() : Ready();
        await WaitForLockQueueAsync(database, 1, first);
        var second = cancelFirst ? Ready() : Cancel();
        await WaitForLockQueueAsync(database, 2, first, second);
        await held.RollbackAsync(Ct);

        var cancelled = await (cancelFirst ? first : second);
        var ready = await (cancelFirst ? second : first);
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        if (cancelFirst)
        {
            await ProblemAsync(ready, HttpStatusCode.UnprocessableEntity, "restaurant.item.invalid_status");
        }
        else
        {
            Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        }

        Assert.Equal(cancelFirst ? 0 : 1, await AuditCountAsync(database, scene.TenantId, "restaurant.item.ready"));
        Assert.Equal("Cancelled", (await ReadAsync(scene)).Rounds[0].Items[0].Status);
        Assert.False(await HasReadyItemsAsync(scene));
    }

    [Fact]
    public async Task MarkingReadyTwiceAtOnceMarksOnce()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeSceneAsync(factory, database);
        var sent = await SendRoundAsync(scene, Item(scene.BurgerId));
        var itemId = sent.Rounds[0].Items[0].Id;

        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await using var held = await HoldCheckAsync(holder, scene);
        var first = ReadyAsync(scene.Url, scene.Manager, itemId);
        await WaitForLockQueueAsync(database, 1, first);
        var second = ReadyAsync(scene.Url, scene.Manager, itemId);
        await WaitForLockQueueAsync(database, 2, first, second);
        await held.RollbackAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, (await first).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await second).StatusCode);
        Assert.Equal(1, await AuditCountAsync(database, scene.TenantId, "restaurant.item.ready"));
    }

    [Fact]
    public async Task TwoFirstSettingsAtOnceKeepOneRow()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var scene = await ArrangeSceneAsync(factory, database);
        var tenant = scene.Restaurant.Tenant;
        var drinks = await CreateCategoryAsync(tenant.Seeder, tenant.TenantId, "Bebidas");
        var desserts = await CreateCategoryAsync(tenant.Seeder, tenant.TenantId, "Postres");
        Task<HttpResponseMessage> Put(Guid category) => PutSettingsAsync(scene.Url, scene.Manager, category);
        Task WaitForInsertsAsync(long length, params Task<HttpResponseMessage>[] requests) =>
            WaitUntilAsync(
                async () => await WaitingOnAsync(database, "restaurant_settings") == length,
                $"{length} requests to be waiting to insert the settings", requests);

        // SHARE deja leer (FOR UPDATE incluido) y detiene los inserts: las dos ven que no hay fila.
        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await using var held = await HoldAsync(holder, "LOCK TABLE pos.restaurant_settings IN SHARE MODE");
        var first = Put(drinks);
        await WaitForInsertsAsync(1, first);
        var second = Put(desserts);
        await WaitForInsertsAsync(2, first, second);
        await held.RollbackAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, (await first).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await second).StatusCode);
        Assert.Equal(
            1,
            await CountAsync(
                database, "SELECT count(*) FROM pos.restaurant_settings WHERE tenant_id = @tenantId",
                ("tenantId", scene.TenantId)));
        Assert.Equal(2, await AuditCountAsync(database, scene.TenantId, "restaurant.settings.updated"));
        var stored = (await OkAsync<RestaurantSettingsDto>(await scene.Manager.GetAsync($"{scene.Url}/settings", Ct)))
            .KitchenExcludedCategoryIds;
        Assert.Contains(Assert.Single(stored), new[] { drinks, desserts });
    }

    [Fact]
    public async Task AnotherTenantIsForbidden()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var mine = await ArrangeSceneAsync(factory, database);
        var theirs = await ArrangeSceneAsync(factory, database);
        var sent = await SendRoundAsync(theirs, Item(theirs.LemonadeId));
        var theirItem = sent.Rounds[0].Items[0].Id;

        var onTheirRoute = new[]
        {
            await mine.Manager.GetAsync($"{theirs.Url}/kitchen", Ct),
            await ReadyAsync(theirs.Url, mine.Manager, theirItem),
            await ServedAsync(theirs.Url, mine.Manager, theirItem),
            await mine.Manager.GetAsync($"{theirs.Url}/settings", Ct),
            await PutSettingsAsync(theirs.Url, mine.Manager),
        };
        var onMyRoute = new[]
        {
            await ReadyAsync(mine.Url, mine.Manager, theirItem),
            await ServedAsync(mine.Url, mine.Manager, theirItem),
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
            await client.GetAsync($"{url}/kitchen", Ct),
            await ReadyAsync(url, client, id),
            await ServedAsync(url, client, id),
            await client.GetAsync($"{url}/settings", Ct),
            await PutSettingsAsync(url, client),
        };

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));
    }
}
