using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;
using Qep.Testing;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests.Linked;

/// <summary>
/// Tarjeta 615, por HTTP y con los adaptadores reales de Catalog, WMS, Wholesale y Suppliers: la lista de proveedores de un producto
/// (mayorista y externo), su costo, el preferido y lo recibido de cada uno, y la edición, el cambio de preferido y el borrado de un
/// vínculo. Los datos son los de seed del harness.
/// </summary>
public sealed class ProductSuppliersApiTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    // El worker de WMS que aplica el stock del host espera WorkerStartupSeconds (30 s) antes de su primera pasada.
    private static readonly TimeSpan StockTimeout = TimeSpan.FromSeconds(150);

    private static readonly string[] SizeValues = ["M", "L"];

    private static readonly string[] ColorValues = ["Azul"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QepApiFactory Factory => host.Factory;

    private static string SuppliersUrl(Guid tenantId, Guid productId) =>
        $"/api/v1/tenants/{tenantId}/purchases/products/{productId}/suppliers";

    private Task<Guid> ProductOfAsync(Guid variantId) =>
        ScalarAsync<Guid>(Factory, $"""SELECT product_id AS "Value" FROM catalog.product_variants WHERE id = {variantId}""");

    // Un proveedor externo con vínculo ya guardado, sembrado por SQL: acá lo que se prueba es la lectura.
    private Task InsertExternalAsync(
        Guid tenantId, Guid supplierId, Guid variantId, string? code, decimal cost, string currency, bool preferred = false) =>
        ExecuteAsync(
            Factory,
            $"""
            INSERT INTO purchases.supplier_products
                (id, tenant_id, supplier_id, supplier_variant_id, supplier_code, variant_id, unit_cost, currency, is_preferred,
                 version, created_at, updated_at)
            VALUES ({Guid.CreateVersion7()}, {tenantId}, {supplierId}, NULL, {code}, {variantId}, {cost}, {currency}, {preferred},
                    1, {Now}, {Now})
            """);

    private static async Task<(HttpResponseMessage Response, ProductSuppliersDto? Body)> GetAsync(
        HttpClient client, Guid tenantId, Guid productId, string? evidence = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, SuppliersUrl(tenantId, productId));
        var response = await client.SendAsync(request, Ct);
        if (evidence is not null)
        {
            await ApiEvidence.WriteAsync(evidence, request, null, response);
        }

        return (response, response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<ProductSuppliersDto>(Ct) : null);
    }

    // El mayorista vinculado del mundo, el producto propio al que apunta su producto ACE-1 y un proveedor externo. Devuelve el
    // producto propio, su variante y el proveedor externo.
    private async Task<(Guid ProductId, Guid VariantId, Guid ExternalId)> SeedAsync(
        LinkedPurchasesHarness.LinkedWorld world, bool externalIsPreferred = true)
    {
        var buyerTenant = world.BuyerTenant.TenantId;
        var variantId = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-008", "Guante nitrilo M (par)", null);
        await world.LinkOwnProductAsync(world.VariantA, variantId);
        var externalId = await CreateSupplierAsync(world.Buyer, buyerTenant, "Textiles Andinos");
        await InsertExternalAsync(buyerTenant, externalId, variantId, "TA-10", 12500m, "COP", externalIsPreferred);
        return (await ProductOfAsync(variantId), variantId, externalId);
    }

    [Fact]
    public async Task TheProductListsItsWholesalerAndItsExternalSupplier()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var (productId, variantId, externalId) = await SeedAsync(world);

        var (response, body) = await GetAsync(world.Buyer, buyerTenant, productId, "ProductSuppliers_lista_200.json");

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        // El preferido primero: el externo; luego el mayorista.
        var rows = body!.Items;
        Assert.Equal(2, rows.Count);
        var external = rows[0];
        Assert.Equal(
            (variantId, (string?)null, "TA-10", 12500m, "COP", true, 0m, (DateTimeOffset?)null, 1L),
            (external.VariantId, external.VariantName, external.SupplierCode, external.UnitCost, external.Currency, external.IsPreferred,
                external.ReceivedQuantity, external.LastPurchasedAt, external.Version));
        Assert.Equal(new ProductSupplierRefDto(externalId, "Textiles Andinos", false, true), external.Supplier);
        var wholesaler = rows[1];
        Assert.Equal(("ACE-1", false, 0m, 1L), (wholesaler.SupplierCode, wholesaler.IsPreferred, wholesaler.ReceivedQuantity, wholesaler.Version));
        Assert.Equal(new ProductSupplierRefDto(world.SupplierId, "Mayorista Central", true, true), wholesaler.Supplier);
        // El costo de lista del mayorista: 10.000 con IVA al 19 % menos el 15 % de la lista = 8.500 con IVA = 7.142,86 sin IVA.
        Assert.Equal(7142.86m, wholesaler.UnitCost);
        Assert.False(string.IsNullOrEmpty(wholesaler.Currency));
        // Los null viajan explícitos: la pantalla distingue «sin dato» de «campo que no existe».
        using var document = JsonDocument.Parse(await BodyAsync(response));
        var first = document.RootElement.GetProperty("items")[0];
        Assert.Equal(JsonValueKind.Null, first.GetProperty("variantName").ValueKind);
        Assert.Equal(JsonValueKind.Null, first.GetProperty("lastPurchasedAt").ValueKind);
    }

    [Fact]
    public async Task AVariantWithOptionsShowsItsName()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var supplierId = await CreateSupplierAsync(world.Buyer, buyerTenant, "Textiles Andinos");
        var (productId, medium, large) = await CreateShirtAsync(world.Buyer, buyerTenant);
        await InsertExternalAsync(buyerTenant, supplierId, medium, "CAM-M", 30000m, "COP");
        await InsertExternalAsync(buyerTenant, supplierId, large, "CAM-L", 32000m, "COP");

        var (_, body) = await GetAsync(world.Buyer, buyerTenant, productId);

        Assert.Equal(
            new (Guid, string?)[] { (medium, "M / Azul"), (large, "L / Azul") },
            body!.Items.Select(row => (row.VariantId, row.VariantName)));
    }

    [Fact]
    public async Task HiddenPricesAnswer200WithoutCost()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var (productId, _, externalId) = await SeedAsync(world);
        await world.SetShowPricesAsync(false);

        var (response, body) = await GetAsync(
            world.Buyer, buyerTenant, productId, "ProductSuppliers_precios_ocultos_200.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var wholesaler = body!.Items.Single(row => row.Supplier.Id == world.SupplierId);
        Assert.Equal((null, null), (wholesaler.UnitCost, wholesaler.Currency));
        Assert.Equal("ACE-1", wholesaler.SupplierCode);
        // El externo conserva el suyo.
        Assert.Equal(12500m, body.Items.Single(row => row.Supplier.Id == externalId).UnitCost);
    }

    [Fact]
    public async Task ABlockedRelationshipAnswers200WithoutCost()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var (productId, _, externalId) = await SeedAsync(world);
        await world.BlockRelationshipAsync();

        var (response, body) = await GetAsync(world.Buyer, buyerTenant, productId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var wholesaler = body!.Items.Single(row => row.Supplier.Id == world.SupplierId);
        Assert.Equal((null, null), (wholesaler.UnitCost, wholesaler.Currency));
        Assert.Equal(12500m, body.Items.Single(row => row.Supplier.Id == externalId).UnitCost);
    }

    [Fact]
    public async Task AProductWithoutSuppliersIsAnEmptyList()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var variantId = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-009", "Guante sin proveedores", null);

        var (response, body) = await GetAsync(world.Buyer, buyerTenant, await ProductOfAsync(variantId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(body!.Items);
        using var document = JsonDocument.Parse(await BodyAsync(response));
        Assert.Equal(JsonValueKind.Array, document.RootElement.GetProperty("items").ValueKind);
    }

    // CA-4: la entrada real de inventario, y no la orden, es lo que dice cuánto entró. Se recibe una orden externa por el inventario
    // básico y el worker de WMS del host aplica el stock; la cantidad llega cuando el ledger la tiene.
    [Fact]
    public async Task ReceivingAnOrderAddsToItsSupplier()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var variantId = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-010", "Guante nitrilo L (par)", null);
        var supplierId = await CreateSupplierAsync(world.Buyer, buyerTenant, "Textiles Andinos");
        var productId = await ProductOfAsync(variantId);
        await InsertExternalAsync(buyerTenant, supplierId, variantId, "TA-10", 9000m, "COP", preferred: true);
        var draft = await CreateOrderAsync(world.Buyer, buyerTenant, OrderBody(supplierId, (variantId, 5m, 9000m)));
        var sent = await TransitionAsync(world.Buyer, buyerTenant, draft, "send");
        var confirmed = await ConfirmAsIsAsync(world.Buyer, buyerTenant, sent);
        await TransitionAsync(world.Buyer, buyerTenant, confirmed, "receive");

        // El stock lo aplica el worker de WMS del host: se sondea hasta que el ledger tenga la entrada.
        var deadline = DateTimeOffset.UtcNow + StockTimeout;
        ProductSupplierDto? row;
        do
        {
            row = (await GetAsync(world.Buyer, buyerTenant, productId)).Body!.Items.SingleOrDefault();
            if (row?.ReceivedQuantity > 0m || DateTimeOffset.UtcNow >= deadline)
            {
                break;
            }

            await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        }
        while (true);

        Assert.Equal(5m, row!.ReceivedQuantity);
        Assert.NotNull(row.LastPurchasedAt);
        // La evidencia de la última lectura, con la cantidad ya recibida.
        await GetAsync(world.Buyer, buyerTenant, productId, "ProductSuppliers_recibido_200.json");
    }

    [Fact]
    public async Task AnUnknownProductIs404()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);

        var (response, _) = await GetAsync(world.Buyer, world.BuyerTenant.TenantId, Guid.CreateVersion7());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("catalog.product.not_found", await CodeOfAsync(response));
    }

    // CA-7: otro tenant (con el permiso en el suyo) o quien no puede leer órdenes: 403, nunca 404.
    [Fact]
    public async Task AnotherTenantOrWithoutPermissionIs403OnRead()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var (productId, _, _) = await SeedAsync(world);
        using var otherTenant = CreateClient(
            Factory, world.WholesalerTenant.SubjectId, world.WholesalerTenant.TenantId, PurchasesPermissions.OrderManage, PurchasesPermissions.OrderRead);
        using var noPermission = CreateClient(Factory, world.BuyerTenant.SubjectId, buyerTenant);

        var (evidence, _) = await GetAsync(otherTenant, buyerTenant, productId, "ProductSuppliers_otro_tenant_403.json");

        Assert.Equal(HttpStatusCode.Forbidden, evidence.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(noPermission, buyerTenant, productId)).Response.StatusCode);
    }

    // Un producto con las opciones «Talla» y «Color» y dos variantes (M / Azul y L / Azul), como en Cotizaciones.
    private static async Task<(Guid ProductId, Guid Medium, Guid Large)> CreateShirtAsync(HttpClient client, Guid tenantId)
    {
        var size = await ReadAsync(await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/options", new { name = "Talla", values = SizeValues }, Ct));
        var color = await ReadAsync(await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/options", new { name = "Color", values = ColorValues }, Ct));
        Guid ValueOf(JsonElement option, string name) =>
            option.GetProperty("values").EnumerateArray().Single(value => value.GetProperty("name").GetString() == name).GetProperty("id").GetGuid();
        var pricing = new
        {
            prices = new Dictionary<string, decimal> { ["COP"] = 30_000m },
            scales = new object[] { new { fromUnit = 1, toUnit = 999_999, discount = 0m, restriction = "multiple", multiple = 1 } },
            packagingUnits = Array.Empty<int>(),
        };
        var product = await ReadAsync(await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/products",
            new
            {
                name = "Camiseta",
                optionIds = new[] { size.GetProperty("id").GetGuid(), color.GetProperty("id").GetGuid() },
                variants = new object[]
                {
                    new { code = "CAM-M", optionValueIds = new[] { ValueOf(size, "M"), ValueOf(color, "Azul") }, pricing },
                    new { code = "CAM-L", optionValueIds = new[] { ValueOf(size, "L"), ValueOf(color, "Azul") }, pricing },
                },
            },
            Ct));
        Guid VariantOf(string code) =>
            product.GetProperty("variants").EnumerateArray().Single(variant => variant.GetProperty("code").GetString() == code).GetProperty("id").GetGuid();
        return (product.GetProperty("id").GetGuid(), VariantOf("CAM-M"), VariantOf("CAM-L"));
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var body = await BodyAsync(response);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }
}
