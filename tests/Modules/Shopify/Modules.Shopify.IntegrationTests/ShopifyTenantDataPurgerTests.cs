using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Quotations.Application;
using Modules.Shopify.Application;
using Modules.Shopify.Domain;
using Modules.Shopify.Infrastructure.Workers;
using Modules.Storage.Application;
using Qep.Testing;
using static Modules.Shopify.IntegrationTests.ShopifyApiHarness;

namespace Modules.Shopify.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 (mensajería) §2.3 y D3: el purgador de Shopify deja sin filas lo de la empresa que se elimina, también las entregas
/// de webhook de su tienda (no tienen <c>tenant_id</c> pero guardan pedidos con datos del comprador), y no toca nada de la otra. Cada
/// empresa tiene su tienda enlazada y configurada, un pedido entrado por el webhook con una edición de Shopify y un envío a Shopify, una
/// importación de productos con un vínculo y un problema, una corrección de ciudad con su trabajo y un mapeo de línea personalizada.
/// </summary>
public sealed class ShopifyTenantDataPurgerTests
{
    private const string TenantShop = "tienda-que-se-elimina.myshopify.com";
    private const string WitnessShop = "tienda-testigo.myshopify.com";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThePurgeLeavesNoShopifyRowOfTheTenantAndKeepsTheOtherOne()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = Factory(connectionString);
        var tenant = await SeedAsync(factory, connectionString, TenantShop);
        var witness = await SeedAsync(factory, connectionString, WitnessShop);
        using var scope = factory.Services.CreateScope();
        var purger = PurgerOf(scope);
        var witnessBefore = await TenantDataPurgerRows.OfAsync(connectionString, purger, witness);
        var before = await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant);
        // Sin esto la prueba afirmaría ceros sobre tablas que nunca tuvieron filas.
        Assert.All(before, row => Assert.True(row.Value > 0, $"{row.Key} was not seeded"));
        Assert.True(await ScalarAsync<long>(
            connectionString,
            "SELECT count(*) FROM shopify.product_import_issues i JOIN shopify.product_imports p ON p.id = i.import_id WHERE p.tenant_id = @t",
            ("t", tenant)) > 0);

        var purged = await purger.PurgeAsync(tenant, Ct);

        Assert.True(purged > 0);
        Assert.All(await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant), row => Assert.Equal(0, row.Value));
        // Los problemas de la importación no tienen tenant_id: se fueron en cascada con ella.
        Assert.Equal(0L, await ScalarAsync<long>(
            connectionString,
            "SELECT count(*) FROM shopify.product_import_issues i WHERE NOT EXISTS (SELECT 1 FROM shopify.product_imports p WHERE p.id = i.import_id)"));
        Assert.Equal(witnessBefore, await TenantDataPurgerRows.OfAsync(connectionString, purger, witness));
        Assert.Equal(0, await purger.PurgeAsync(tenant, Ct));
    }

    [Fact]
    public async Task TheTenantWebhookDeliveriesLeaveAndTheOtherShopStays()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = Factory(connectionString);
        var tenant = await SeedAsync(factory, connectionString, TenantShop);
        await SeedAsync(factory, connectionString, WitnessShop);
        var witnessDeliveries = await DeliveriesOfAsync(connectionString, WitnessShop);
        Assert.True(await DeliveriesOfAsync(connectionString, TenantShop) > 0);
        Assert.True(witnessDeliveries > 0);
        using var scope = factory.Services.CreateScope();

        await PurgerOf(scope).PurgeAsync(tenant, Ct);

        Assert.Equal(0L, await DeliveriesOfAsync(connectionString, TenantShop));
        Assert.Equal(witnessDeliveries, await DeliveriesOfAsync(connectionString, WitnessShop));
    }

    // Tarjeta gXTzsqKn, caso 4: el contador de pedidos que siguen fallando en la conciliación tiene tenant_id y se purga con la empresa.
    [Fact]
    public async Task ThePurgeRemovesReconcileOrderFailures()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = Factory(connectionString);
        var tenantId = Guid.CreateVersion7();
        var witnessId = Guid.CreateVersion7();
        var updatedAt = new DateTimeOffset(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);
        using var scope = factory.Services.CreateScope();
        var failures = scope.ServiceProvider.GetRequiredService<IShopifyReconcileFailures>();
        await failures.RecordAsync(tenantId, Guid.CreateVersion7(), 1, updatedAt, "InvalidOperationException", Ct);
        await failures.RecordAsync(witnessId, Guid.CreateVersion7(), 1, updatedAt, "InvalidOperationException", Ct);

        await PurgerOf(scope).PurgeAsync(tenantId, Ct);

        Assert.Equal(0L, await ScalarAsync<long>(
            connectionString, "SELECT count(*) FROM shopify.reconcile_order_failures WHERE tenant_id = @t", ("t", tenantId)));
        Assert.Equal(1L, await ScalarAsync<long>(
            connectionString, "SELECT count(*) FROM shopify.reconcile_order_failures WHERE tenant_id = @t", ("t", witnessId)));
    }

    private static ITenantDataPurger PurgerOf(IServiceScope scope) =>
        scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "shopify");

    // Host propio, como el Flow de ShopifyEditSyncFlowTests: sustituye el bucket y el Shopify de productos.
    private static QepApiFactory Factory(string connectionString) =>
        new(connectionString)
        {
            ConfigureTestServices = services =>
            {
                services.RemoveAll<IObjectStorage>();
                services.AddSingleton<IObjectStorage>(new InMemoryObjectStorage());
                services.RemoveAll<IShopifyProductsSource>();
                services.AddSingleton<IShopifyProductsSource>(new ProductsSource());
            },
        };

    private static Task<long> DeliveriesOfAsync(string connectionString, string shop) =>
        ScalarAsync<long>(connectionString, "SELECT count(*) FROM shopify.webhook_deliveries WHERE shop_domain = @shop", ("shop", shop));

    private static async Task<Guid> SeedAsync(QepApiFactory factory, string connectionString, string shop)
    {
        var world = await ShopifyWorld.ArrangeAsync(factory, connectionString, scopes: "read_orders,read_customers,read_products", shop: shop);
        await world.ConfigureStoreAsync(factory);
        var tenantId = world.TenantId;

        // El pedido por el webhook (espejo y pedido de QEP), y su edición en Shopify (un cambio pendiente), como ShopifyEditSyncFlowTests.
        using (var webhooks = factory.CreateClient())
        {
            var order = (JsonObject)JsonNode.Parse(OrderFixture("taxes-included"))!;
            Assert.Equal(HttpStatusCode.OK, (await PostWebhookAsync(
                webhooks, "orders/create", $"wh-{shop}-1", Encoding.UTF8.GetBytes(order.ToJsonString()), shop: shop)).StatusCode);
            await DrainDeliveriesAsync(factory);
            order["updated_at"] = "2026-10-01T10:30:00-05:00";
            order["line_items"]![0]!["current_quantity"] = 1;
            Assert.Equal(HttpStatusCode.OK, (await PostWebhookAsync(
                webhooks, "orders/updated", $"wh-{shop}-2", Encoding.UTF8.GetBytes(order.ToJsonString()), shop: shop)).StatusCode);
            await DrainDeliveriesAsync(factory);
        }

        // Una corrección del asesor sobre el pedido: encola su envío a Shopify (ShopifyOrderPushWorkerTests.CorrectTheNoteAsync).
        var mirrorId = await ScalarAsync<Guid>(
            connectionString, "SELECT id FROM shopify.orders WHERE tenant_id = @t", ("t", tenantId));
        var orderVersion = await ScalarAsync<long>(
            connectionString,
            "SELECT o.version FROM quotations.orders o JOIN shopify.orders m ON m.qep_order_id = o.id WHERE m.id = @m",
            ("m", mirrorId));
        using (var client = CreateClient(
            factory, world.Tenant.OwnerUserId, tenantId, [.. SeedPermissions, OrdersPermissions.OrderRead, OrdersPermissions.OrderManage]))
        {
            var correction = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/tenants/{tenantId}/shopify/orders/{mirrorId}/corrections")
            {
                Content = JsonContent.Create(new JsonObject
                {
                    ["shippingParty"] = null,
                    ["buyerNotes"] = "Llamar antes",
                    ["attributes"] = new JsonArray(
                        new JsonObject { ["key"] = "documento", ["value"] = "1036000111" },
                        new JsonObject { ["key"] = "tipo_documento", ["value"] = "CC" }),
                }),
            };
            correction.Headers.TryAddWithoutValidation("If-Match", $"\"{orderVersion}\"");
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(correction, Ct)).StatusCode);

            // Un mapeo de línea personalizada, por la ruta (ShopifyCustomLineMappingsApiTests).
            var mapping = await client.PostAsJsonAsync(
                $"/api/v1/tenants/{tenantId}/shopify/stores/{world.ConnectionId}/custom-line-mappings",
                new { title = "Garantía por 1 año", variantId = world.Gorra },
                Ct);
            Assert.Equal(HttpStatusCode.Created, mapping.StatusCode);
        }

        // La importación de productos por el worker contra el Shopify falso: un producto vinculado y uno rechazado por Catalog
        // (ShopifyProductImportFlowTests).
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var import = ShopifyProductImport.Request(
                tenantId, world.ConnectionId, ShopifyProductImportMode.All, world.AdvisorMembershipId, world.Tenant.OwnerUserId, DateTimeOffset.UtcNow);
            scope.ServiceProvider.GetRequiredService<IShopifyProductImportRepository>().Add(import);
            await scope.ServiceProvider.GetRequiredService<IShopifyUnitOfWork>().SaveChangesAsync(Ct);
        }

        await ActivatorUtilities.CreateInstance<ShopifyProductImportWorker>(factory.Services).DrainAsync(Ct);

        // Una corrección de ciudad del cliente del pedido con su trabajo, por los repositorios, como ShopifyCityCorrectionFlowTests.
        var customerId = await ScalarAsync<Guid>(
            connectionString, "SELECT qep_customer_id FROM shopify.orders WHERE id = @m", ("m", mirrorId));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var now = DateTimeOffset.UtcNow;
            var synonymId = Guid.CreateVersion7();
            scope.ServiceProvider.GetRequiredService<IShopifyCityCorrectionRepository>().Add(ShopifyCityCorrection.ForCustomer(
                tenantId, synonymId, ShopifyCityCorrectionOrigin.Correction, customerId, mirrorId, Guid.CreateVersion7(), Guid.CreateVersion7(), 1, now));
            scope.ServiceProvider.GetRequiredService<IShopifyCityCorrectionJobRepository>().Add(ShopifyCityCorrectionJob.Resolve(
                tenantId, synonymId, ShopifyCityCorrectionTarget.Customer, customerId, mirrorId, Guid.CreateVersion7(), Guid.CreateVersion7(), now));
            await scope.ServiceProvider.GetRequiredService<IShopifyUnitOfWork>().SaveChangesAsync(Ct);
        }

        // Un pedido que la conciliación vio fallar (tarjeta gXTzsqKn): el contador por pedido, que también lleva tenant_id.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IShopifyReconcileFailures>().RecordAsync(
                tenantId, world.ConnectionId, 1, DateTimeOffset.UtcNow, "InvalidOperationException", Ct);
        }

        world.Tenant.Seeder.Dispose();
        return tenantId;
    }

    private static Task<bool> DrainDeliveriesAsync(QepApiFactory factory) =>
        ActivatorUtilities.CreateInstance<ShopifyWebhookDeliveryWorker>(factory.Services).DrainAsync(Ct);

    /// <summary>Shopify falso de productos, una sola página: el 1 se importa y queda vinculado; el 2 trae un nombre que Catalog rechaza
    /// y queda como problema de la importación.</summary>
    private sealed class ProductsSource : IShopifyProductsSource
    {
        private static readonly ShopifyProductSnapshot[] Products = [Product(1, "Jabón de avena"), Product(2, new string('x', 201))];

        private static ShopifyProductSnapshot Product(long id, string title) =>
            new(
                id,
                title,
                ShopifyProductStatus.Active,
                new DateTimeOffset(2026, 11, 17, 12, 0, 0, TimeSpan.Zero),
                [],
                [new ShopifyVariantSnapshot(id * 10, $"IMP-{id}", null, 25_000m, true, [])],
                null);

        public Task<ShopifyShopInfo> ReadShopAsync(ShopifyConnectionRef connection, CancellationToken cancellationToken) =>
            Task.FromResult(new ShopifyShopInfo("COP", true, Products.Length));

        public Task<bool> HasTaxableVariantAsync(ShopifyConnectionRef connection, CancellationToken cancellationToken) =>
            Task.FromResult(false);

        public Task<ShopifyProductsPage> FetchProductsAsync(ShopifyConnectionRef connection, string? cursor, CancellationToken cancellationToken) =>
            Task.FromResult(new ShopifyProductsPage(Products, null));

        public Task<ShopifyProductSnapshot?> ReadProductAsync(ShopifyConnectionRef connection, long productId, CancellationToken cancellationToken) =>
            Task.FromResult(Products.FirstOrDefault(product => product.Id == productId));

        public Task<ShopifyVariantKeysPage> ListVariantKeysAsync(ShopifyConnectionRef connection, string? cursor, CancellationToken cancellationToken) =>
            Task.FromResult(new ShopifyVariantKeysPage(
                [.. Products.SelectMany(product => product.Variants.Select(variant => new ShopifyVariantKey(variant.Id, variant.Sku, product.Title)))],
                null));
    }
}
