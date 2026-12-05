using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Shopify.Infrastructure.Workers;
using Qep.Testing;
using static Modules.Shopify.IntegrationTests.ShopifyApiHarness;

namespace Modules.Shopify.IntegrationTests;

/// <summary>
/// Spec 2026-12-05 §3.2 a §3.4 (CA-7 y CA-8) de punta a punta: la IP del navegador que trae Shopify llega a la fila de
/// <c>GET /orders</c> por el webhook (REST, <c>browser_ip</c> o <c>client_details.browser_ip</c>) y por la conciliación (GraphQL,
/// <c>clientIp</c>), canónica o <c>null</c> si no es IP, sin rechazar el pedido y sin quedar en el espejo; y <c>storeName</c> es el
/// <c>shopName</c> de la conexión, que resuelve el adaptador real de Bootstrapper (no el respaldo de Quotations, que da <c>null</c>).
/// </summary>
public sealed class ShopifyOrderBrowserIpTests
{
    private const string StoreName = "Tienda Verde Oficial";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AWebhookOrderWithBrowserIpListsItsIpAndTheShopNameOfItsStore()
    {
        await using var lease = await RentAsync();
        var (factory, connectionString, world) = await ArrangeAsync(lease);

        await DeliverAsync(factory, "wh-ip-1", Order(order => order["browser_ip"] = "203.0.113.7"));

        var row = await SingleRowAsync(factory, world);
        Assert.Equal(
            ("Shopify", "203.0.113.7", 1, StoreName),
            (row["source"]!.GetValue<string>(), row["browserIp"]?.GetValue<string>(), row["browserIpOrderCount"]?.GetValue<int>(),
                row["storeName"]?.GetValue<string>()));
        // §3.2: la IP vive sólo en el pedido de QEP; el espejo de Shopify no la guarda.
        Assert.Equal(
            "false",
            await ScalarAsync<string>(
                connectionString,
                "SELECT (payload::text LIKE '%203.0.113.7%')::text FROM shopify.orders WHERE connection_id = @c",
                ("c", world.ConnectionId)));
    }

    // Sin browser_ip, el respaldo client_details.browser_ip; el dominio la guarda canónica (IPv6 comprimida y en minúsculas).
    [Fact]
    public async Task AWebhookOrderWithOnlyClientDetailsBrowserIpStoresIt()
    {
        await using var lease = await RentAsync();
        var (factory, _, world) = await ArrangeAsync(lease);

        await DeliverAsync(factory, "wh-ip-2", Order(order =>
        {
            order.Remove("browser_ip");
            order["client_details"] = new JsonObject { ["browser_ip"] = "2001:DB8:0:0:0:0:0:1" };
        }));

        Assert.Equal("2001:db8::1", (await SingleRowAsync(factory, world))["browserIp"]?.GetValue<string>());
    }

    // CA-7: una IP que no es IP no rechaza el pedido: entra con null.
    [Fact]
    public async Task AnInvalidIpStillImportsTheOrderWithoutIp()
    {
        await using var lease = await RentAsync();
        var (factory, connectionString, world) = await ArrangeAsync(lease);

        await DeliverAsync(factory, "wh-ip-3", Order(order => order["browser_ip"] = "no-es-ip"));

        Assert.Equal(
            "Imported",
            await ScalarAsync<string>(
                connectionString, "SELECT import_state FROM shopify.orders WHERE connection_id = @c", ("c", world.ConnectionId)));
        var row = await SingleRowAsync(factory, world);
        Assert.Null(row["browserIp"]);
        Assert.Null(row["browserIpOrderCount"]);
    }

    // CA-7: la conciliación (GraphQL) lee clientIp. Host propio: Shopify es un doble detrás del cliente GraphQL
    // (ConfigureTestServices), que un host del pool no admite.
    [Fact]
    public async Task TheReconciliationStoresTheClientIp()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var order = GraphQlFixture("taxes-included");
        order["clientIp"] = "198.51.100.4";
        var shopify = new FakeShopifyAdmin().WithOrder(Shop, order);
        using var factory = shopify.Factory(connectionString);
        var world = await ShopifyWorld.ArrangeAsync(factory, connectionString, shopName: StoreName);
        await world.ConfigureStoreAsync(factory);

        var worker = ActivatorUtilities.CreateInstance<ShopifyReconcileWorker>(factory.Services);
        await worker.RunOnceAsync(Ct);

        var row = await SingleRowAsync(factory, world);
        Assert.Equal(
            ("198.51.100.4", 1, StoreName),
            (row["browserIp"]?.GetValue<string>(), row["browserIpOrderCount"]?.GetValue<int>(), row["storeName"]?.GetValue<string>()));
    }

    // CA-13 (spec 2026-12-05 §6): customers/redact borra la IP del pedido que nombra, y sólo de ése: el otro pedido de la misma
    // tienda la conserva (y su conteo ya no suma al borrado). Un orders/updated posterior del pedido borrado, que vuelve a traer
    // browser_ip, no la revive: la edición de Shopify no toca la IP.
    [Fact]
    public async Task CustomersRedactClearsTheIpOfTheNamedOrderOnlyAndALaterUpdateDoesNotReviveIt()
    {
        await using var lease = await RentAsync();
        var (factory, connectionString, world) = await ArrangeAsync(lease);
        const long Named = 5550000000001L;
        const long Kept = 5550000000002L;
        await DeliverAsync(factory, "orders/create", "wh-redact-1", Order(order => order["browser_ip"] = "203.0.113.7"));
        await DeliverAsync(factory, "orders/create", "wh-redact-2", Order(order =>
        {
            order["id"] = Kept;
            order["admin_graphql_api_id"] = $"gid://shopify/Order/{Kept}";
            order["name"] = "#1002";
            order["browser_ip"] = "203.0.113.7";
        }));

        await DeliverAsync(factory, "customers/redact", "wh-redact-3", new JsonObject
        {
            ["shop_id"] = 954889,
            ["shop_domain"] = Shop,
            ["customer"] = new JsonObject { ["id"] = 7770000000001L },
            ["orders_to_redact"] = new JsonArray(Named),
        });
        await DeliverAsync(factory, "orders/updated", "wh-redact-4", Order(order =>
        {
            order["browser_ip"] = "203.0.113.7";
            order["updated_at"] = "2026-10-01T11:00:00-05:00";
        }));

        var rows = await RowsAsync(factory, world);
        var named = rows[await QepOrderIdAsync(connectionString, world, Named)];
        var kept = rows[await QepOrderIdAsync(connectionString, world, Kept)];
        Assert.Equal((null, null), (named["browserIp"]?.GetValue<string>(), named["browserIpOrderCount"]?.GetValue<int>()));
        Assert.Equal(("203.0.113.7", 1), (kept["browserIp"]?.GetValue<string>(), kept["browserIpOrderCount"]?.GetValue<int>()));
        // El orders/updated sí llegó al espejo: lo que no hizo fue revivir la IP.
        Assert.Equal(
            new DateTime(2026, 10, 1, 16, 0, 0, DateTimeKind.Utc),
            await ScalarAsync<DateTime>(
                connectionString,
                "SELECT shopify_updated_at FROM shopify.orders WHERE connection_id = @c AND shopify_order_id = @o",
                ("c", world.ConnectionId), ("o", Named)));
    }

    private static async Task<(QepApiFactory Factory, string ConnectionString, ShopifyWorld World)> ArrangeAsync(PooledLease lease)
    {
        var connectionString = lease.Database.GetConnectionString();
        var world = await ShopifyWorld.ArrangeAsync(lease.Factory, connectionString, shopName: StoreName);
        await world.ConfigureStoreAsync(lease.Factory);
        return (lease.Factory, connectionString, world);
    }

    private static JsonObject Order(Action<JsonObject> edit)
    {
        var order = (JsonObject)JsonNode.Parse(OrderFixture("taxes-included"))!;
        edit(order);
        return order;
    }

    /// <summary>El webhook firmado y el worker de entregas corrido a mano hasta vaciar la cola.</summary>
    private static Task DeliverAsync(QepApiFactory factory, string webhookId, JsonObject order) =>
        DeliverAsync(factory, "orders/create", webhookId, order);

    private static async Task DeliverAsync(QepApiFactory factory, string topic, string webhookId, JsonObject body)
    {
        using var client = factory.CreateUntrackedClient();
        var response = await PostWebhookAsync(client, topic, webhookId, Encoding.UTF8.GetBytes(body.ToJsonString()));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var worker = ActivatorUtilities.CreateInstance<ShopifyWebhookDeliveryWorker>(factory.Services);
        await worker.DrainAsync(Ct);
    }

    private static async Task<JsonObject> SingleRowAsync(QepApiFactory factory, ShopifyWorld world) =>
        Assert.Single((await RowsAsync(factory, world)).Values);

    /// <summary>Las filas de <c>GET /orders</c> por id del pedido de QEP.</summary>
    private static async Task<Dictionary<Guid, JsonObject>> RowsAsync(QepApiFactory factory, ShopifyWorld world)
    {
        using var client = CreateClient(factory, world.Tenant.OwnerUserId, world.TenantId, [.. SeedPermissions, OrdersPermissions.OrderRead]);
        var page = await client.GetFromJsonAsync<JsonObject>($"/api/v1/tenants/{world.TenantId}/orders", Ct);
        return page!["items"]!.AsArray()
            .Select(item => item!.AsObject())
            .ToDictionary(item => item["id"]!.GetValue<Guid>());
    }

    private static Task<Guid> QepOrderIdAsync(string connectionString, ShopifyWorld world, long shopifyOrderId) =>
        ScalarAsync<Guid>(
            connectionString,
            "SELECT qep_order_id FROM shopify.orders WHERE connection_id = @c AND shopify_order_id = @o",
            ("c", world.ConnectionId), ("o", shopifyOrderId));
}
