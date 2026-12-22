using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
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

    // Dos personas cambian el preferido a la vez: quien llega segundo gana o recibe 412, nunca un 500.
    private static readonly HttpStatusCode[] OkOrStale = [HttpStatusCode.OK, HttpStatusCode.PreconditionFailed];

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
        var externalId = await CreateSupplierAsync(world.Buyer, buyerTenant, "Textiles Andinos");
        // El externo va primero: el primer vínculo de una variante queda preferido, y el del mayorista llega como segundo.
        await InsertExternalAsync(buyerTenant, externalId, variantId, "TA-10", 12500m, "COP", externalIsPreferred);
        await world.LinkOwnProductAsync(world.VariantA, variantId);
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

    // ----- Mantener: alta de un externo, editar, preferir y quitar -----

    private static string LinkUrl(Guid tenantId, Guid id, string? suffix = null) =>
        $"/api/v1/tenants/{tenantId}/purchases/supplier-products/{id}{suffix}";

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string url, long? version, object? body = null, string? evidence = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (version is { } value)
        {
            WithIfMatch(request, value);
        }

        var response = await client.SendAsync(request, Ct);
        if (evidence is not null)
        {
            await ApiEvidence.WriteAsync(evidence, request, body, response);
        }

        return response;
    }

    private static object ExternalBody(Guid supplierId, Guid variantId, string? code = "TA-10", decimal cost = 12500m) =>
        new { supplierId, variantId, supplierCode = code, unitCost = cost, currency = "COP" };

    private static async Task<ProductSuppliersDto> ListAsync(HttpClient client, Guid tenantId, Guid productId) =>
        (await GetAsync(client, tenantId, productId)).Body!;

    // CA-2 y CA-7: el alta de un proveedor externo, que queda como el preferido por ser el primero de la variante.
    [Fact]
    public async Task AnExternalSupplierIsAdded()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var variantId = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-008", "Guante nitrilo M (par)", null);
        var supplierId = await CreateSupplierAsync(world.Buyer, buyerTenant, "Textiles Andinos");

        var response = await LinkedPurchasesHarness.PostLinkAsync(
            world.Buyer, buyerTenant, ExternalBody(supplierId, variantId), "SupplierProduct_externo_201.json");

        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        var created = (await response.Content.ReadFromJsonAsync<SupplierProductDto>(Ct))!;
        Assert.Equal((supplierId, (Guid?)null), (created.SupplierId, created.SupplierVariantId));
        Assert.Equal(new OwnProductDto(variantId, "SEG-008", "Guante nitrilo M (par)", false), created.OwnProduct);
        using var document = JsonDocument.Parse(await BodyAsync(response));
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("supplierVariantId").ValueKind);
        var row = Assert.Single((await ListAsync(world.Buyer, buyerTenant, await ProductOfAsync(variantId))).Items);
        Assert.Equal((created.Id, "TA-10", 12500m, "COP", true), (row.Id, row.SupplierCode, row.UnitCost, row.Currency, row.IsPreferred));
    }

    [Fact]
    public async Task AWholesalerCannotBeLinkedWithoutItsCatalogProductNorWithACost()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var variantId = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-008", "Guante nitrilo M (par)", null);

        var withoutCatalog = await LinkedPurchasesHarness.PostLinkAsync(
            world.Buyer, buyerTenant, ExternalBody(world.SupplierId, variantId));
        var withCost = await LinkedPurchasesHarness.PostLinkAsync(
            world.Buyer,
            buyerTenant,
            new { supplierId = world.SupplierId, supplierVariantId = world.VariantA, variantId, unitCost = 8500m, currency = "COP" });
        var withCode = await LinkedPurchasesHarness.PostLinkAsync(
            world.Buyer,
            buyerTenant,
            new { supplierId = world.SupplierId, supplierVariantId = world.VariantA, variantId, supplierCode = "OTRO" });

        Assert.Equal((HttpStatusCode)422, withoutCatalog.StatusCode);
        Assert.Equal(["supplierVariantId"], await ErrorKeysAsync(withoutCatalog));
        Assert.Equal((HttpStatusCode)422, withCost.StatusCode);
        Assert.Equal(PurchasesErrorCodes.SupplierProductCostFromWholesaler, await CodeOfAsync(withCost));
        Assert.Equal((HttpStatusCode)422, withCode.StatusCode);
        Assert.Equal(["supplierCode"], await ErrorKeysAsync(withCode));
        Assert.Equal(0, await ScalarAsync<int>(
            Factory, $"""SELECT count(*)::int AS "Value" FROM purchases.supplier_products WHERE tenant_id = {buyerTenant}"""));
    }

    [Fact]
    public async Task AnExternalWithoutCostIsAFieldError()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var variantId = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-008", "Guante nitrilo M (par)", null);
        var supplierId = await CreateSupplierAsync(world.Buyer, buyerTenant, "Textiles Andinos");

        var response = await LinkedPurchasesHarness.PostLinkAsync(
            world.Buyer, buyerTenant, new { supplierId, variantId, supplierCode = "TA-10" });

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal(["currency", "unitCost"], (await ErrorKeysAsync(response)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task TheSameExternalSupplierTwiceIs409()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var variantId = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-008", "Guante nitrilo M (par)", null);
        var supplierId = await CreateSupplierAsync(world.Buyer, buyerTenant, "Textiles Andinos");
        await LinkedPurchasesHarness.EnsureCreatedAsync(
            await LinkedPurchasesHarness.PostLinkAsync(world.Buyer, buyerTenant, ExternalBody(supplierId, variantId)));

        var response = await LinkedPurchasesHarness.PostLinkAsync(
            world.Buyer, buyerTenant, ExternalBody(supplierId, variantId, "TA-99", 99m), "SupplierProduct_externo_repetido_409.json");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var problem = JsonDocument.Parse(await BodyAsync(response));
        Assert.Equal(PurchasesErrorCodes.SupplierProductAlreadyLinked, problem.RootElement.GetProperty("code").GetString());
        var own = problem.RootElement.GetProperty("ownProduct");
        Assert.Equal((variantId, "SEG-008", false), (own.GetProperty("variantId").GetGuid(), own.GetProperty("code").GetString(), own.GetProperty("pending").GetBoolean()));
        Assert.Equal(12500m, Assert.Single((await ListAsync(world.Buyer, buyerTenant, await ProductOfAsync(variantId))).Items).UnitCost);
    }

    // CA-2: dos primeros vínculos de la misma variante a la vez, de proveedores distintos: los dos se crean y sólo uno queda preferido.
    [Fact]
    public async Task TwoFirstLinksAtTheSameTimeLeaveOnePreferred()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var variantId = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-008", "Guante nitrilo M (par)", null);
        var first = await CreateSupplierAsync(world.Buyer, buyerTenant, "Textiles Andinos");
        var second = await CreateSupplierAsync(world.Buyer, buyerTenant, "Hilos del Sur");

        var responses = await Task.WhenAll(
            Task.Run(() => LinkedPurchasesHarness.PostLinkAsync(world.Buyer, buyerTenant, ExternalBody(first, variantId)), Ct),
            Task.Run(() => LinkedPurchasesHarness.PostLinkAsync(world.Buyer, buyerTenant, ExternalBody(second, variantId)), Ct));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        var rows = (await ListAsync(world.Buyer, buyerTenant, await ProductOfAsync(variantId))).Items;
        Assert.Equal(2, rows.Count);
        Assert.Equal(1, rows.Count(row => row.IsPreferred));
    }

    [Fact]
    public async Task EditingAnExternalReturnsTheWholeList()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var (productId, _, externalId) = await SeedAsync(world);
        var before = (await ListAsync(world.Buyer, buyerTenant, productId)).Items.Single(row => row.Supplier.Id == externalId);

        var response = await SendAsync(
            world.Buyer,
            HttpMethod.Put,
            LinkUrl(buyerTenant, before.Id),
            before.Version,
            new { supplierCode = "TA-11", unitCost = 13000.5m, currency = "USD" },
            "SupplierProduct_editar_200.json");

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var list = (await response.Content.ReadFromJsonAsync<ProductSuppliersDto>(Ct))!;
        // Toda la lista del producto (el mayorista también), con la fila editada en la versión nueva.
        Assert.Equal(2, list.Items.Count);
        var edited = list.Items.Single(row => row.Id == before.Id);
        Assert.Equal(("TA-11", 13000.5m, "USD", before.Version + 1), (edited.SupplierCode, edited.UnitCost, edited.Currency, edited.Version));
        // Sin cambios: 200 y la misma versión.
        var repeated = await SendAsync(
            world.Buyer, HttpMethod.Put, LinkUrl(buyerTenant, before.Id), edited.Version,
            new { supplierCode = "TA-11", unitCost = 13000.5m, currency = "USD" });
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(
            edited.Version,
            (await repeated.Content.ReadFromJsonAsync<ProductSuppliersDto>(Ct))!.Items.Single(row => row.Id == before.Id).Version);
        // Un código vacío queda nulo.
        var cleared = await SendAsync(
            world.Buyer, HttpMethod.Put, LinkUrl(buyerTenant, before.Id), edited.Version,
            new { supplierCode = "", unitCost = 13000.5m, currency = "USD" });
        Assert.Null((await cleared.Content.ReadFromJsonAsync<ProductSuppliersDto>(Ct))!.Items.Single(row => row.Id == before.Id).SupplierCode);
    }

    // CA-1: el costo de un mayorista sale de su lista; escribirlo es 422 aunque el valor sea el mismo, y la fila no cambia.
    [Fact]
    public async Task EditingTheCostOfAWholesalerIs422()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var (productId, _, _) = await SeedAsync(world);
        var wholesaler = (await ListAsync(world.Buyer, buyerTenant, productId)).Items.Single(row => row.Supplier.Id == world.SupplierId);

        var response = await SendAsync(
            world.Buyer,
            HttpMethod.Put,
            LinkUrl(buyerTenant, wholesaler.Id),
            wholesaler.Version,
            new { supplierCode = "ACE-1", unitCost = wholesaler.UnitCost, currency = wholesaler.Currency },
            "SupplierProduct_costo_mayorista_422.json");

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal(PurchasesErrorCodes.SupplierProductCostFromWholesaler, await CodeOfAsync(response));
        Assert.Equal(
            (1L, 0),
            (
                await ScalarAsync<long>(Factory, $"""SELECT version AS "Value" FROM purchases.supplier_products WHERE id = {wholesaler.Id}"""),
                await ScalarAsync<int>(
                    Factory,
                    $"""SELECT count(*)::int AS "Value" FROM purchases.supplier_products WHERE id = {wholesaler.Id} AND unit_cost IS NOT NULL""")));
        // Sólo con el código es 200, y el costo de la respuesta sigue siendo el de la lista.
        var onlyCode = await SendAsync(
            world.Buyer, HttpMethod.Put, LinkUrl(buyerTenant, wholesaler.Id), wholesaler.Version, new { supplierCode = "ACE-1B" });
        Assert.Equal(HttpStatusCode.OK, onlyCode.StatusCode);
        var edited = (await onlyCode.Content.ReadFromJsonAsync<ProductSuppliersDto>(Ct))!.Items.Single(row => row.Id == wholesaler.Id);
        Assert.Equal(("ACE-1B", wholesaler.UnitCost, wholesaler.Version + 1), (edited.SupplierCode, edited.UnitCost, edited.Version));
    }

    [Fact]
    public async Task ChangingThePreferredUnmarksThePrevious()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var (productId, _, externalId) = await SeedAsync(world);
        var before = (await ListAsync(world.Buyer, buyerTenant, productId)).Items;
        var previous = before.Single(row => row.Supplier.Id == externalId);
        var chosen = before.Single(row => row.Supplier.Id == world.SupplierId);
        Assert.True(previous.IsPreferred);

        var response = await SendAsync(
            world.Buyer,
            HttpMethod.Put,
            LinkUrl(buyerTenant, chosen.Id, "/preferred"),
            chosen.Version,
            evidence: "SupplierProduct_preferido_200.json");

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var after = (await response.Content.ReadFromJsonAsync<ProductSuppliersDto>(Ct))!.Items;
        Assert.Equal([chosen.Id], after.Where(row => row.IsPreferred).Select(row => row.Id));
        // Las dos versiones cambian: por eso la respuesta es toda la lista.
        Assert.Equal(previous.Version + 1, after.Single(row => row.Id == previous.Id).Version);
        Assert.Equal(chosen.Version + 1, after.Single(row => row.Id == chosen.Id).Version);
        // El preferido sale primero.
        Assert.Equal(chosen.Id, after[0].Id);
        // Marcar el que ya lo es: 200 sin subir la versión.
        var again = await SendAsync(world.Buyer, HttpMethod.Put, LinkUrl(buyerTenant, chosen.Id, "/preferred"), chosen.Version + 1);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(
            chosen.Version + 1,
            (await again.Content.ReadFromJsonAsync<ProductSuppliersDto>(Ct))!.Items.Single(row => row.Id == chosen.Id).Version);
    }

    // Dos personas cambian el preferido a la vez: nunca un 500 y queda uno solo marcado.
    [Fact]
    public async Task TwoPreferredAtTheSameTimeLeaveOne()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var variantId = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-008", "Guante nitrilo M (par)", null);
        var names = new[] { "Textiles Andinos", "Hilos del Sur", "Cintas del Valle" };
        foreach (var name in names)
        {
            var supplierId = await CreateSupplierAsync(world.Buyer, buyerTenant, name);
            await LinkedPurchasesHarness.EnsureCreatedAsync(
                await LinkedPurchasesHarness.PostLinkAsync(world.Buyer, buyerTenant, ExternalBody(supplierId, variantId)));
        }

        var productId = await ProductOfAsync(variantId);
        var rows = (await ListAsync(world.Buyer, buyerTenant, productId)).Items;
        var contenders = rows.Where(row => !row.IsPreferred).ToList();

        var responses = await Task.WhenAll(contenders.Select(row => Task.Run(
            () => SendAsync(world.Buyer, HttpMethod.Put, LinkUrl(buyerTenant, row.Id, "/preferred"), row.Version), Ct)));

        Assert.All(responses, response => Assert.Contains(response.StatusCode, OkOrStale));
        Assert.Equal(1, (await ListAsync(world.Buyer, buyerTenant, productId)).Items.Count(row => row.IsPreferred));
        Assert.Equal(
            1,
            await ScalarAsync<int>(
                Factory,
                $"""SELECT count(*)::int AS "Value" FROM purchases.supplier_products WHERE variant_id = {variantId} AND is_preferred"""));
    }

    [Fact]
    public async Task AStaleVersionIs412AndAMissingOneIs428()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var (productId, _, externalId) = await SeedAsync(world);
        var external = (await ListAsync(world.Buyer, buyerTenant, productId)).Items.Single(row => row.Supplier.Id == externalId);
        var url = LinkUrl(buyerTenant, external.Id);
        var update = new { supplierCode = "NUEVO", unitCost = 1m, currency = "COP" };

        var stalePut = await SendAsync(world.Buyer, HttpMethod.Put, url, external.Version + 5, update, "SupplierProduct_version_vieja_412.json");
        var stalePreferred = await SendAsync(world.Buyer, HttpMethod.Put, LinkUrl(buyerTenant, external.Id, "/preferred"), external.Version + 5);
        var staleDelete = await SendAsync(world.Buyer, HttpMethod.Delete, url, external.Version + 5);
        var noPut = await SendAsync(world.Buyer, HttpMethod.Put, url, null, update);
        var noPreferred = await SendAsync(world.Buyer, HttpMethod.Put, LinkUrl(buyerTenant, external.Id, "/preferred"), null);
        var noDelete = await SendAsync(world.Buyer, HttpMethod.Delete, url, null);

        foreach (var response in new[] { stalePut, stalePreferred, staleDelete })
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
            Assert.Equal("concurrency.conflict", await CodeOfAsync(response));
        }

        foreach (var response in new[] { noPut, noPreferred, noDelete })
        {
            Assert.Equal(HttpStatusCode.PreconditionRequired, response.StatusCode);
        }

        // Nada cambió.
        var after = (await ListAsync(world.Buyer, buyerTenant, productId)).Items.Single(row => row.Id == external.Id);
        Assert.Equal((external.Version, external.SupplierCode, external.UnitCost), (after.Version, after.SupplierCode, after.UnitCost));
    }

    [Fact]
    public async Task AnUnknownLinkIs404InTheThreeRoutes()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var unknown = Guid.CreateVersion7();

        var put = await SendAsync(world.Buyer, HttpMethod.Put, LinkUrl(buyerTenant, unknown), 1, new { supplierCode = "A", unitCost = 1m, currency = "COP" });
        var preferred = await SendAsync(world.Buyer, HttpMethod.Put, LinkUrl(buyerTenant, unknown, "/preferred"), 1);
        var delete = await SendAsync(world.Buyer, HttpMethod.Delete, LinkUrl(buyerTenant, unknown), 1);

        foreach (var response in new[] { put, preferred, delete })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(PurchasesErrorCodes.SupplierProductNotFound, await CodeOfAsync(response));
        }
    }

    // Un vínculo pendiente (sin variante) no aparece en ninguna lista: PUT y preferred responden 404, pero DELETE sí lo quita.
    [Fact]
    public async Task APendingLinkIs404ToEditAndPreferButCanBeRemoved()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        await world.LinkNewProductAsync(world.VariantB, "Jabón nuevo", "JAB-2-2");
        var id = await ScalarAsync<Guid>(
            Factory, $"""SELECT id AS "Value" FROM purchases.supplier_products WHERE tenant_id = {buyerTenant} AND new_product_code = 'JAB-2-2'""");

        var put = await SendAsync(world.Buyer, HttpMethod.Put, LinkUrl(buyerTenant, id), 1, new { supplierCode = "A" });
        var preferred = await SendAsync(world.Buyer, HttpMethod.Put, LinkUrl(buyerTenant, id, "/preferred"), 1);
        var delete = await SendAsync(world.Buyer, HttpMethod.Delete, LinkUrl(buyerTenant, id), 1);

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (put.StatusCode, preferred.StatusCode));
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(
            0,
            await ScalarAsync<int>(Factory, $"""SELECT count(*)::int AS "Value" FROM purchases.supplier_products WHERE id = {id}"""));
    }

    // CA-5: quitar un vínculo no toca la orden ni sus líneas ni el WMS, y el catálogo del mayorista vuelve a traer «sin vincular».
    [Fact]
    public async Task RemovingALinkKeepsOrdersAndStock()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var own = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-008", "Guante nitrilo M (par)", null);
        await world.LinkOwnProductAsync(world.VariantA, own);
        var order = await SendAndApproveAsync(world, (world.VariantA, 5m));
        Assert.Equal(own, Assert.Single(order.Lines).VariantId);
        // Antes de quitar el vínculo, un ingreso real: se recibe la orden y se espera a que el worker de WMS aplique la entrada.
        await TransitionAsync(world.Buyer, buyerTenant, order, "receive");
        var deadline = DateTimeOffset.UtcNow + StockTimeout;
        while (await ScalarAsync<int>(
                   Factory, $"""SELECT count(*)::int AS "Value" FROM wms.stock_movements WHERE tenant_id = {buyerTenant}""") == 0
               && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        }

        var link = (await ListAsync(world.Buyer, buyerTenant, await ProductOfAsync(own))).Items.Single();
        var orderBefore = await FingerprintAsync("purchases.purchase_orders", $"tenant_id = '{buyerTenant}'");
        var linesBefore = await FingerprintAsync("purchases.purchase_order_lines", $"order_id = '{order.Id}'");
        var stockBefore = await FingerprintAsync("wms.stock_movements", $"tenant_id = '{buyerTenant}'");
        var balancesBefore = await FingerprintAsync("wms.stock_balances", $"tenant_id = '{buyerTenant}'");
        Assert.False(stockBefore.StartsWith("0:", StringComparison.Ordinal), "The receipt must have reached the ledger before the link is removed.");
        Assert.False(balancesBefore.StartsWith("0:", StringComparison.Ordinal), "The receipt must have produced a balance.");

        var response = await SendAsync(
            world.Buyer, HttpMethod.Delete, LinkUrl(buyerTenant, link.Id), link.Version, evidence: "SupplierProduct_quitar_204.json");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(orderBefore, await FingerprintAsync("purchases.purchase_orders", $"tenant_id = '{buyerTenant}'"));
        Assert.Equal(linesBefore, await FingerprintAsync("purchases.purchase_order_lines", $"order_id = '{order.Id}'"));
        Assert.Equal(stockBefore, await FingerprintAsync("wms.stock_movements", $"tenant_id = '{buyerTenant}'"));
        Assert.Equal(balancesBefore, await FingerprintAsync("wms.stock_balances", $"tenant_id = '{buyerTenant}'"));
        Assert.Empty((await ListAsync(world.Buyer, buyerTenant, await ProductOfAsync(own))).Items);
        var page = (await world.Buyer.GetFromJsonAsync<SupplierCatalogPageDto>(world.CatalogUrl(), Ct))!;
        Assert.Null(page.Items.Single(item => item.VariantId == world.VariantA).OwnProduct);
        // La orden sigue recibida con su producto propio.
        Assert.Equal(own, Assert.Single((await GetOrderAsync(world.Buyer, buyerTenant, order.Id)).Lines).VariantId);
    }

    [Fact]
    public async Task AfterRemovingTheNextPurchaseAsksAgain()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var own = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-008", "Guante nitrilo M (par)", null);
        await world.LinkOwnProductAsync(world.VariantA, own);
        var link = (await ListAsync(world.Buyer, buyerTenant, await ProductOfAsync(own))).Items.Single();
        var removed = await SendAsync(world.Buyer, HttpMethod.Delete, LinkUrl(buyerTenant, link.Id), link.Version);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);

        var order = await SendAndApproveAsync(world, (world.VariantA, 5m));

        // Sin vínculo no se empareja por código: la línea queda por vincular y la orden no se puede recibir.
        var line = Assert.Single(order.Lines);
        Assert.Null(line.VariantId);
        Assert.Equal(1, order.UnlinkedLineCount);
    }

    // CA-7: otro tenant (con el permiso en el suyo) o quien sólo lee: 403 en el alta, la edición, preferir y quitar; nunca 404.
    [Fact]
    public async Task AnotherTenantOrAReaderCannotWrite()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var (productId, variantId, externalId) = await SeedAsync(world);
        var link = (await ListAsync(world.Buyer, buyerTenant, productId)).Items.Single(row => row.Supplier.Id == externalId);
        using var otherTenant = CreateClient(
            Factory, world.WholesalerTenant.SubjectId, world.WholesalerTenant.TenantId, PurchasesPermissions.OrderManage, PurchasesPermissions.OrderRead);
        using var reader = CreateReader(Factory, world.BuyerTenant);
        var update = new { supplierCode = "A", unitCost = 1m, currency = "COP" };

        var evidence = await SendAsync(
            otherTenant, HttpMethod.Put, LinkUrl(buyerTenant, link.Id), link.Version, update, "SupplierProduct_escribir_otro_tenant_403.json");
        Assert.Equal(HttpStatusCode.Forbidden, evidence.StatusCode);
        foreach (var client in new[] { otherTenant, reader })
        {
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await LinkedPurchasesHarness.PostLinkAsync(client, buyerTenant, ExternalBody(externalId, variantId))).StatusCode);
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await SendAsync(client, HttpMethod.Put, LinkUrl(buyerTenant, link.Id), link.Version, update)).StatusCode);
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await SendAsync(client, HttpMethod.Put, LinkUrl(buyerTenant, link.Id, "/preferred"), link.Version)).StatusCode);
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await SendAsync(client, HttpMethod.Delete, LinkUrl(buyerTenant, link.Id), link.Version)).StatusCode);
        }

        var after = (await ListAsync(world.Buyer, buyerTenant, productId)).Items.Single(row => row.Id == link.Id);
        Assert.Equal((link.Version, link.UnitCost), (after.Version, after.UnitCost));
    }

    // ----- Confirmar una orden externa -----

    // Lo que Catalog guarda de esas variantes (su fila, y sus costos si los hay), para probar que confirmar no lo toca.
    private async Task<string> CatalogFingerprintAsync(params Guid[] variantIds)
    {
        var fingerprints = new List<string>();
        foreach (var variantId in variantIds)
        {
            fingerprints.Add(await FingerprintAsync("catalog.product_variants", $"id = '{variantId}'"));
            fingerprints.Add(await FingerprintAsync("catalog.product_variant_costs", $"row_data::text LIKE '%{variantId}%'"));
        }

        return string.Join('|', fingerprints);
    }

    // CA-3: confirmar una orden externa deja el costo confirmado en el vínculo (y lo crea si faltaba); el costo del producto en
    // Catalog no cambia.
    [Fact]
    public async Task ConfirmingAnExternalOrderUpdatesTheLinkAndNotTheProduct()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var linked = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-008", "Guante nitrilo M (par)", null);
        var missing = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-009", "Guante nitrilo L (par)", null);
        var supplierId = await CreateSupplierAsync(world.Buyer, buyerTenant, "Textiles Andinos");
        await LinkedPurchasesHarness.EnsureCreatedAsync(
            await LinkedPurchasesHarness.PostLinkAsync(world.Buyer, buyerTenant, ExternalBody(supplierId, linked, "TA-10", 9000m)));
        var catalogBefore = await CatalogFingerprintAsync(linked, missing);
        var linkBefore = Assert.Single((await ListAsync(world.Buyer, buyerTenant, await ProductOfAsync(linked))).Items);
        var draft = await CreateOrderAsync(
            world.Buyer, buyerTenant, OrderBody(supplierId, (linked, 5m, 9000m), (missing, 2m, 4000m)));
        var sent = await TransitionAsync(world.Buyer, buyerTenant, draft, "send");

        var response = await WriteAsync(
            world.Buyer,
            HttpMethod.Post,
            $"{OrderUrl(buyerTenant, sent.Id)}/confirm",
            sent.Version,
            ConfirmBody(
                (sent.Lines.Single(line => line.VariantId == linked).Id, 5m, 9500m),
                (sent.Lines.Single(line => line.VariantId == missing).Id, 2m, 4100m)));

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        var (evidence, updatedBody) = await GetAsync(
            world.Buyer, buyerTenant, await ProductOfAsync(linked), "ProductSuppliers_costo_confirmado_200.json");
        Assert.Equal(HttpStatusCode.OK, evidence.StatusCode);
        var updated = Assert.Single(updatedBody!.Items);
        // El código que escribió una persona se conserva: sólo cambia el costo.
        Assert.Equal(
            ("TA-10", 9500m, "COP", true, linkBefore.Version + 1),
            (updated.SupplierCode, updated.UnitCost, updated.Currency, updated.IsPreferred, updated.Version));
        // El producto que no tenía vínculo lo recibe, sin código y preferido por ser el primero de su variante.
        var created = Assert.Single((await ListAsync(world.Buyer, buyerTenant, await ProductOfAsync(missing))).Items);
        Assert.Equal(((string?)null, 4100m, "COP", true), (created.SupplierCode, created.UnitCost, created.Currency, created.IsPreferred));
        Assert.Equal(supplierId, created.Supplier.Id);
        Assert.Equal(catalogBefore, await CatalogFingerprintAsync(linked, missing));
    }

    // La orden confirmada con una línea rechazada no toca el vínculo de esa línea.
    [Fact]
    public async Task ARejectedLineKeepsItsLinkAsItWas()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var variantId = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-008", "Guante nitrilo M (par)", null);
        var supplierId = await CreateSupplierAsync(world.Buyer, buyerTenant, "Textiles Andinos");
        await LinkedPurchasesHarness.EnsureCreatedAsync(
            await LinkedPurchasesHarness.PostLinkAsync(world.Buyer, buyerTenant, ExternalBody(supplierId, variantId, "TA-10", 9000m)));
        var before = Assert.Single((await ListAsync(world.Buyer, buyerTenant, await ProductOfAsync(variantId))).Items);
        var draft = await CreateOrderAsync(world.Buyer, buyerTenant, OrderBody(supplierId, (variantId, 5m, 9000m)));
        var sent = await TransitionAsync(world.Buyer, buyerTenant, draft, "send");

        var response = await WriteAsync(
            world.Buyer,
            HttpMethod.Post,
            $"{OrderUrl(buyerTenant, sent.Id)}/confirm",
            sent.Version,
            ConfirmBody((sent.Lines[0].Id, 0m, 9900m)));

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        var row = Assert.Single((await ListAsync(world.Buyer, buyerTenant, await ProductOfAsync(variantId))).Items);
        Assert.Equal((before.UnitCost, before.Version), (row.UnitCost, row.Version));
    }

    // CA-3: el otro camino que confirma una orden externa. Con el ajuste «confirmar al enviar» encendido, enviar crea el vínculo.
    [Fact]
    public async Task ConfirmingOnSendCreatesTheLink()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var variantId = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-008", "Guante nitrilo M (par)", null);
        var supplierId = await CreateSupplierAsync(world.Buyer, buyerTenant, "Textiles Andinos");
        using (var settings = CreateClient(
            Factory, world.BuyerTenant.SubjectId, buyerTenant, PurchasesPermissions.OrderRead, PurchasesPermissions.SettingsManage))
        {
            var enabled = await settings.PutAsJsonAsync(
                $"/api/v1/tenants/{buyerTenant}/purchases/settings", new { autoConfirmOnSend = true, version = 0 }, Ct);
            Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
        }

        var draft = await CreateOrderAsync(world.Buyer, buyerTenant, OrderBody(supplierId, (variantId, 3m, 7000m)));
        var confirmed = await TransitionAsync(world.Buyer, buyerTenant, draft, "send");

        Assert.Equal("Confirmed", confirmed.Status);
        var row = Assert.Single((await ListAsync(world.Buyer, buyerTenant, await ProductOfAsync(variantId))).Items);
        Assert.Equal(((string?)null, 7000m, "COP", true, supplierId), (row.SupplierCode, row.UnitCost, row.Currency, row.IsPreferred, row.Supplier.Id));
    }

    // Tarjeta 680, CA-1: el proveedor se vinculó con un mayorista después de enviar la orden externa. Confirmarla responde bien y no deja
    // un vínculo externo para un mayorista vinculado (el POST de vínculos lo rechazaría con 422).
    [Fact]
    public async Task ConfirmingAfterTheSupplierWasLinkedCreatesNoLink()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var variantId = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-008", "Guante nitrilo M (par)", null);
        var supplierId = await CreateSupplierAsync(world.Buyer, buyerTenant, "Textiles Andinos");
        var draft = await CreateOrderAsync(world.Buyer, buyerTenant, OrderBody(supplierId, (variantId, 5m, 9000m)));
        var sent = await TransitionAsync(world.Buyer, buyerTenant, draft, "send");
        // Se vincula después de enviar: apunta a otro tenant, como lo deja la aceptación de una invitación.
        var stranger = await LinkedPurchasesHarness.NewTenantAsync(Factory, "otro-mayorista");
        await ExecuteAsync(
            Factory, $"UPDATE suppliers.suppliers SET linked_tenant_id = {stranger.TenantId} WHERE id = {supplierId}");

        var response = await WriteAsync(
            world.Buyer,
            HttpMethod.Post,
            $"{OrderUrl(buyerTenant, sent.Id)}/confirm",
            sent.Version,
            ConfirmBody((sent.Lines[0].Id, 5m, 9500m)));

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        Assert.Empty((await ListAsync(world.Buyer, buyerTenant, await ProductOfAsync(variantId))).Items);
    }

    // Tarjeta 680, CA-5: quitar el preferido se turna con el alta de otro vínculo de la misma variante. El DELETE de A queda detenido en su
    // fila (la tiene otra transacción) con el candado de la variante ya tomado; el alta de B espera ese candado, así que cuando A se va B
    // ve la variante vacía y queda preferido. Sin el candado en el DELETE, B no esperaría, vería a A y quedaría sin preferencia.
    [Fact]
    public async Task ALinkAddedWhileThePreferredIsRemovedBecomesPreferred()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var variantId = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-008", "Guante nitrilo M (par)", null);
        var productId = await ProductOfAsync(variantId);
        var firstSupplier = await CreateSupplierAsync(world.Buyer, buyerTenant, "Textiles Andinos");
        var secondSupplier = await CreateSupplierAsync(world.Buyer, buyerTenant, "Hilos del Sur");
        await InsertExternalAsync(buyerTenant, firstSupplier, variantId, "TA-10", 12500m, "COP", preferred: true);
        var preferred = Assert.Single((await ListAsync(world.Buyer, buyerTenant, productId)).Items);

        // Otra transacción tiene la fila de A: quien intente borrarla se detiene ahí.
        await using var scope = Factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database;
        await using var holder = await database.BeginTransactionAsync(Ct);
        await database.ExecuteSqlAsync($"SELECT 1 FROM purchases.supplier_products WHERE id = {preferred.Id} FOR UPDATE", Ct);

        var delete = SendAsync(world.Buyer, HttpMethod.Delete, LinkUrl(buyerTenant, preferred.Id), preferred.Version);
        await WaitUntilAsync(
            delete,
            $"""
            SELECT count(*)::int AS "Value" FROM pg_stat_activity
            WHERE wait_event_type = 'Lock' AND query ILIKE '%FROM purchases.supplier_products%FOR UPDATE%'
            """,
            "The delete never stopped on the row of the link.");
        var post = SendAsync(
            world.Buyer, HttpMethod.Post, $"/api/v1/tenants/{buyerTenant}/purchases/supplier-products", null,
            ExternalBody(secondSupplier, variantId, "HS-1", 9000m));
        var variantKey = $"{buyerTenant:D}:{variantId:D}";
        await WaitUntilAsync(
            post,
            $"""
            SELECT count(*)::int AS "Value" FROM pg_locks
            WHERE locktype = 'advisory' AND NOT granted AND classid::bigint = {AdvisoryLockNamespaces.SupplierProductVariant}
              AND objid::bigint = (hashtext({variantKey})::bigint & 4294967295)
            """,
            "The create never stopped on the lock of the variant.");
        await holder.CommitAsync(Ct);

        Assert.Equal(HttpStatusCode.NoContent, (await delete).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await post).StatusCode);
        var row = Assert.Single((await ListAsync(world.Buyer, buyerTenant, productId)).Items);
        Assert.Equal((secondSupplier, "HS-1", true), (row.Supplier.Id, row.SupplierCode, row.IsPreferred));
    }

    // Espera, sondeando la base y sin una pausa fija, a que la consulta dé más de 0, o a que la petición ya haya terminado (sin esperar):
    // en ese caso la aserción de quien llama dice qué se rompió.
    private async Task WaitUntilAsync(Task request, FormattableString probe, string timeoutMessage)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (!request.IsCompleted && await ScalarAsync<int>(Factory, probe) == 0)
        {
            Assert.False(timeout.IsCancellationRequested, timeoutMessage);
            await Task.Delay(TimeSpan.FromMilliseconds(50), Ct);
        }
    }

    // Aprueba una orden del mayorista y deja que Compras procese el evento: la orden queda confirmada.
    private static async Task<PurchaseOrderDetailDto> SendAndApproveAsync(
        LinkedPurchasesHarness.LinkedWorld world, params (Guid VariantId, decimal Quantity)[] lines)
    {
        var buyerTenant = world.BuyerTenant.TenantId;
        var draft = await world.CreateDraftAsync(lines);
        await TransitionAsync(world.Buyer, buyerTenant, draft, "send");
        await world.ApproveAsync(draft.Id);
        await world.ProcessEventsAsync();
        return await GetOrderAsync(world.Buyer, buyerTenant, draft.Id);
    }

    // Una huella de las filas de una tabla (cuántas y su contenido), para comparar antes y después sin listar columnas.
    private async Task<string> FingerprintAsync(string table, string where) =>
        await ScalarAsync<string>(
            Factory,
            System.Runtime.CompilerServices.FormattableStringFactory.Create(
                $"""
                SELECT count(*)::text || ':' || coalesce(md5(string_agg(row_data::text, '|' ORDER BY row_data::text)), '') AS "Value"
                FROM {table} row_data WHERE {where}
                """));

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
