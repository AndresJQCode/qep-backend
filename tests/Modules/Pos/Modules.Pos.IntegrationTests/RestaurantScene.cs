using System.Net;
using System.Net.Http.Json;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Npgsql;
using Testcontainers.PostgreSql;
using static Modules.Pos.IntegrationTests.PosApiHarness;
using static Modules.Pos.IntegrationTests.RestaurantTenant;

namespace Modules.Pos.IntegrationTests;

/// <summary>Un salón con una mesa ocupada y dos productos (Hamburguesa a 18.500 y Limonada a 6.000, en COP), y cómo se usan.</summary>
internal sealed record RestaurantScene(RestaurantTenant Restaurant, Guid BurgerId, Guid LemonadeId, Guid CheckId)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public HttpClient Manager => Restaurant.Manager;

    public Guid TenantId => Restaurant.Tenant.TenantId;

    public string Url => Restaurant.Url;

    public static readonly Guid TableId = Guid.CreateVersion7();

    /// <summary>Un salón con una mesa ocupada y dos productos; la cuenta la abre el dueño.</summary>
    public static async Task<RestaurantScene> ArrangeSceneAsync(QepApiFactory factory, PostgreSqlContainer database)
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
        return new RestaurantScene(
            restaurant,
            await VariantOfAsync(restaurant, "Hamburguesa"),
            await VariantOfAsync(restaurant, "Limonada"),
            checkId);
    }

    public static async Task<Guid> VariantOfAsync(RestaurantTenant restaurant, string name)
    {
        var page = await restaurant.Manager.GetFromJsonAsync<PosPage<PosCatalogProductResponse>>(
            $"{restaurant.Url}/products?search={name}", Ct);
        return Assert.Single(Assert.Single(page!.Items).Variants).VariantId;
    }

    public static object Item(Guid variantId, decimal quantity = 1m, string? note = null) =>
        new { variantId, quantity, note };

    public static Task<HttpResponseMessage> SendAsync(
        string url, HttpClient client, Guid checkId, Guid roundId, params object[] items) =>
        client.PostAsJsonAsync($"{url}/checks/{checkId}/rounds", new { id = roundId, items }, Ct);

    public static Task<HttpResponseMessage> CancelAsync(string url, HttpClient client, Guid itemId, string? reason) =>
        client.PostAsJsonAsync($"{url}/items/{itemId}/cancel", new { reason }, Ct);

    public static Task<HttpResponseMessage> ReleaseAsync(RestaurantScene scene) =>
        scene.Manager.PostAsync($"{scene.Url}/checks/{scene.CheckId}/release", content: null, Ct);

    public static async Task<TableCheckDetailDto> DetailAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == status, $"{response.StatusCode}: {text}");
        var check = await response.Content.ReadFromJsonAsync<TableCheckDetailDto>(Ct);
        Assert.NotNull(check);
        return check;
    }

    public static async Task<TableCheckDetailDto> ReadAsync(RestaurantScene scene) =>
        await DetailAsync(await scene.Manager.GetAsync($"{scene.Url}/checks/{scene.CheckId}", Ct), HttpStatusCode.OK);

    public static Task<long> RoundsOfAsync(PostgreSqlContainer database, Guid tenantId) =>
        CountAsync(database, "SELECT count(*) FROM pos.kitchen_rounds WHERE tenant_id = @tenantId", ("tenantId", tenantId));

    public static Task<NpgsqlTransaction> HoldCheckAsync(NpgsqlConnection holder, RestaurantScene scene) =>
        HoldAsync(holder, "SELECT 1 FROM pos.table_checks WHERE id = @id FOR UPDATE", ("id", scene.CheckId));

    public static Task WaitForLockQueueAsync(
        PostgreSqlContainer database, long length, params Task<HttpResponseMessage>[] requests) =>
        WaitUntilAsync(
            async () => await WaitingOnTableChecksAsync(database) == length,
            $"{length} requests to be waiting on the check", requests);
}
