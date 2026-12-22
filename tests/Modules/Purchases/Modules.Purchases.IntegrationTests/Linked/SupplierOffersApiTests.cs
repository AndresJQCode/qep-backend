using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;
using Qep.Testing;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests.Linked;

/// <summary>
/// Tarjeta 617, por HTTP y con los adaptadores reales de Catalog, Wholesale y Suppliers: comparar los proveedores de un producto
/// propio (<c>offers</c>), el conteo de otros proveedores en el catálogo del mayorista y llevar el producto al borrador de otro
/// proveedor (<c>draft-lines</c>). Los datos son los de seed del harness.
/// </summary>
public sealed class SupplierOffersApiTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QepApiFactory Factory => host.Factory;

    private static string OffersUrl(Guid tenantId, Guid variantId) =>
        $"/api/v1/tenants/{tenantId}/purchases/variants/{variantId}/offers";

    private static string DraftLinesUrl(Guid tenantId) => $"{OrderUrl(tenantId)}/draft-lines";

    // Un proveedor externo con vínculo ya guardado, sembrado por SQL: acá lo que se prueba es la lectura y el borrador.
    private Task InsertExternalAsync(
        Guid tenantId, Guid supplierId, Guid variantId, string? code, decimal cost, string currency = "COP", bool preferred = false) =>
        ExecuteAsync(
            Factory,
            $"""
            INSERT INTO purchases.supplier_products
                (id, tenant_id, supplier_id, supplier_variant_id, supplier_code, variant_id, unit_cost, currency, is_preferred,
                 version, created_at, updated_at)
            VALUES ({Guid.CreateVersion7()}, {tenantId}, {supplierId}, NULL, {code}, {variantId}, {cost}, {currency}, {preferred},
                    1, {Now}, {Now})
            """);

    // El producto propio SEG-008 que vende el mayorista (su ACE-1) y un externo preferido a 12.500; devuelve ese producto propio.
    private async Task<(Guid VariantId, Guid ExternalId)> SeedWholesalerAndExternalAsync(LinkedPurchasesHarness.LinkedWorld world)
    {
        var buyerTenant = world.BuyerTenant.TenantId;
        var variantId = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-008", "Guante nitrilo M (par)", null);
        var externalId = await CreateSupplierAsync(world.Buyer, buyerTenant, "Textiles Andinos");
        // El externo va primero: el primer vínculo de una variante queda preferido y el del mayorista llega como segundo.
        await InsertExternalAsync(buyerTenant, externalId, variantId, "TA-10", 12500m, preferred: true);
        await world.LinkOwnProductAsync(world.VariantA, variantId);
        return (variantId, externalId);
    }

    private static async Task<(HttpResponseMessage Response, VariantOffersDto? Body)> GetOffersAsync(
        HttpClient client, Guid tenantId, Guid variantId, string? evidence = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, OffersUrl(tenantId, variantId));
        var response = await client.SendAsync(request, Ct);
        if (evidence is not null)
        {
            await ApiEvidence.WriteAsync(evidence, request, null, response);
        }

        return (response, response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<VariantOffersDto>(Ct) : null);
    }

    // CA-7: el conteo viaja en el catálogo del mayorista, sin una lectura aparte por producto.
    [Fact]
    public async Task TheCatalogCountsTheOtherSuppliers()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        await SeedWholesalerAndExternalAsync(world);

        using var request = new HttpRequestMessage(HttpMethod.Get, world.CatalogUrl());
        var response = await world.Buyer.SendAsync(request, Ct);
        await ApiEvidence.WriteAsync("SupplierCatalog_otros_proveedores_200.json", request, null, response);

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        using var document = JsonDocument.Parse(await BodyAsync(response));
        var items = document.RootElement.GetProperty("items").EnumerateArray().ToList();
        // ACE-1 es el que se vinculó al producto propio que también vende el externo; JAB-2 y SAL-3 no están vinculados.
        Assert.Equal(
            new[] { ("ACE-1", 1), ("JAB-2", 0), ("SAL-3", 0) },
            items
                .Select(item => (item.GetProperty("code").GetString()!, item.GetProperty("otherSupplierCount").GetInt32()))
                .OrderBy(pair => pair.Item1, StringComparer.Ordinal));
    }

    // CA-1 y CA-2: el preferido primero y luego por costo ascendente; el del mayorista sale sin IVA (8.500 con IVA del 19 %).
    [Fact]
    public async Task TheOffersOfAProductComeInOrder()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var (variantId, externalId) = await SeedWholesalerAndExternalAsync(world);
        var cheapId = await CreateSupplierAsync(world.Buyer, buyerTenant, "Cacharreria Sur");
        await InsertExternalAsync(buyerTenant, cheapId, variantId, "CS-1", 6000m);

        var (response, body) = await GetOffersAsync(world.Buyer, buyerTenant, variantId, "VariantOffers_lista_200.json");

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        Assert.Equal(
            new VariantOfferProductDto(variantId, "SEG-008", "Guante nitrilo M (par)", null), body!.Product);
        Assert.Equal([externalId, cheapId, world.SupplierId], body.Items.Select(offer => offer.Supplier.Id));
        var preferred = body.Items[0];
        Assert.Equal(
            ("Textiles Andinos", false, "TA-10", 12500m, "COP", true),
            (preferred.Supplier.Name, preferred.Supplier.IsLinked, preferred.SupplierCode, preferred.UnitCost, preferred.Currency, preferred.IsPreferred));
        var wholesaler = body.Items[2];
        Assert.Equal(("Mayorista Central", true, "ACE-1", 7142.86m, false), (
            wholesaler.Supplier.Name, wholesaler.Supplier.IsLinked, wholesaler.SupplierCode, wholesaler.UnitCost, wholesaler.IsPreferred));
        Assert.False(string.IsNullOrEmpty(wholesaler.Currency));
        // Los null viajan explícitos: la pantalla distingue «sin dato» de «campo que no existe».
        using var document = JsonDocument.Parse(await BodyAsync(response));
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("product").GetProperty("stock").ValueKind);
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("items")[0].GetProperty("lastPurchasedAt").ValueKind);
    }

    [Fact]
    public async Task HiddenPricesComeWithoutCostAtTheEnd()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var (variantId, externalId) = await SeedWholesalerAndExternalAsync(world);
        var cheapId = await CreateSupplierAsync(world.Buyer, buyerTenant, "Cacharreria Sur");
        await InsertExternalAsync(buyerTenant, cheapId, variantId, "CS-1", 6000m);
        await world.SetShowPricesAsync(false);

        var (response, body) = await GetOffersAsync(world.Buyer, buyerTenant, variantId, "VariantOffers_sin_precio_200.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([externalId, cheapId, world.SupplierId], body!.Items.Select(offer => offer.Supplier.Id));
        var wholesaler = body.Items[2];
        Assert.Equal((null, null, "ACE-1"), (wholesaler.UnitCost, wholesaler.Currency, wholesaler.SupplierCode));
    }

    [Fact]
    public async Task AVariantWithoutSuppliersIsAnEmptyList()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var variantId = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-009", "Guante sin proveedores", null);

        var (response, body) = await GetOffersAsync(world.Buyer, buyerTenant, variantId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(body!.Items);
        using var document = JsonDocument.Parse(await BodyAsync(response));
        Assert.Equal(JsonValueKind.Array, document.RootElement.GetProperty("items").ValueKind);
    }

    [Fact]
    public async Task AnUnknownVariantIs404()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);

        var (response, _) = await GetOffersAsync(world.Buyer, world.BuyerTenant.TenantId, Guid.CreateVersion7());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("catalog.product.not_found", await CodeOfAsync(response));
    }

    // CA-8: otro tenant (con el permiso en el suyo) o quien sólo puede leer órdenes: 403, nunca 404.
    [Fact]
    public async Task AnotherTenantOrAReaderCannotCompare()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var (variantId, _) = await SeedWholesalerAndExternalAsync(world);
        using var otherTenant = CreateClient(
            Factory, world.WholesalerTenant.SubjectId, world.WholesalerTenant.TenantId, PurchasesPermissions.OrderManage, PurchasesPermissions.OrderRead);
        using var reader = CreateClient(Factory, world.BuyerTenant.SubjectId, buyerTenant, PurchasesPermissions.OrderRead);

        var (evidence, _) = await GetOffersAsync(otherTenant, buyerTenant, variantId, "VariantOffers_otro_tenant_403.json");
        var asReader = await GetOffersAsync(reader, buyerTenant, variantId);
        var catalogOfOtherTenant = await otherTenant.GetAsync(world.CatalogUrl(), Ct);
        var catalogAsReader = await reader.GetAsync(world.CatalogUrl(), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, evidence.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, asReader.Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, catalogOfOtherTenant.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, catalogAsReader.StatusCode);
    }

    // ----- Llevar el producto al borrador de otro proveedor (draft-lines) -----

    private static async Task<(HttpResponseMessage Response, DraftLineDto? Body)> AddLineAsync(
        HttpClient client, Guid tenantId, Guid supplierId, Guid variantId, decimal quantity, string? evidence = null)
    {
        var body = new { supplierId, variantId, quantity };
        using var request = new HttpRequestMessage(HttpMethod.Post, DraftLinesUrl(tenantId)) { Content = JsonContent.Create(body) };
        var response = await client.SendAsync(request, Ct);
        if (evidence is not null)
        {
            await ApiEvidence.WriteAsync(evidence, request, body, response);
        }

        return (response, response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<DraftLineDto>(Ct) : null);
    }

    private Task<int> DraftCountAsync(Guid tenantId, Guid supplierId) =>
        ScalarAsync<int>(
            Factory,
            $"""
            SELECT count(*)::int AS "Value" FROM purchases.purchase_orders
            WHERE tenant_id = {tenantId} AND supplier_id = {supplierId} AND status = 'Draft'
            """);

    [Fact]
    public async Task AnExternalProductCreatesItsDraft()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var (variantId, externalId) = await SeedWholesalerAndExternalAsync(world);

        var (response, body) = await AddLineAsync(
            world.Buyer, buyerTenant, externalId, variantId, 2m, "DraftLines_crea_borrador_200.json");

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        Assert.True(body!.Created);
        var order = await GetOrderAsync(world.Buyer, buyerTenant, body.OrderId);
        Assert.Equal((body.Number, "Draft", "External", "COP"), (order.Number, order.Status, order.Mode, order.Currency));
        // La línea trae la variante propia y el costo del vínculo (12.500), no el de otra oferta.
        var line = Assert.Single(order.Lines);
        Assert.Equal((variantId, 2m, 12500m, "SEG-008"), (line.VariantId, line.Quantity, line.UnitCost, line.Code));
        Assert.Equal(externalId, order.Supplier.Id);
    }

    // CA-4: el segundo clic no crea otro borrador ni otra línea: suma la cantidad a la que ya estaba.
    [Fact]
    public async Task TheSameProductAddsToItsLine()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var (variantId, externalId) = await SeedWholesalerAndExternalAsync(world);
        var (_, first) = await AddLineAsync(world.Buyer, buyerTenant, externalId, variantId, 2m);

        var (response, second) = await AddLineAsync(
            world.Buyer, buyerTenant, externalId, variantId, 3m, "DraftLines_suma_cantidad_200.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(second!.Created);
        Assert.Equal((first!.OrderId, first.Number), (second.OrderId, second.Number));
        var order = await GetOrderAsync(world.Buyer, buyerTenant, second.OrderId);
        var line = Assert.Single(order.Lines);
        Assert.Equal((5m, 12500m), (line.Quantity, line.UnitCost));
        Assert.Equal(1, await DraftCountAsync(buyerTenant, externalId));
        // El borrador cambió dos veces: nació en la versión 1 y la suma la subió una vez.
        Assert.Equal(2L, order.Version);
    }

    // CA-5: con un mayorista la línea es la de su catálogo (la variante del vínculo, su lista sin IVA), no la variante propia.
    [Fact]
    public async Task AWholesalerProductCarriesHisVariant()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var (variantId, _) = await SeedWholesalerAndExternalAsync(world);

        var (response, body) = await AddLineAsync(
            world.Buyer, buyerTenant, world.SupplierId, variantId, 4m, "DraftLines_mayorista_200.json");

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        Assert.True(body!.Created);
        var order = await GetOrderAsync(world.Buyer, buyerTenant, body.OrderId);
        Assert.Equal(("Linked", "Draft"), (order.Mode, order.Status));
        var line = Assert.Single(order.Lines);
        Assert.Equal((world.VariantA, 4m, 7142.86m, "ACE-1"), (line.SupplierVariantId, line.Quantity, line.UnitCost, line.Code));
        Assert.Null(line.VariantId);
    }

    // CA-3: el borrador de otra persona del mismo tenant no se usa, no se toca y no se revela.
    [Fact]
    public async Task AnotherPersonsDraftIsNotTouched()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var (variantId, externalId) = await SeedWholesalerAndExternalAsync(world);
        var colleague = await AddMemberAsync(Factory, buyerTenant, "Beatriz Compras");
        using var colleagueClient = CreateManager(Factory, colleague);
        var theirs = await CreateOrderAsync(colleagueClient, buyerTenant, OrderBody(externalId, (variantId, 9m, 11000m)));

        var (response, body) = await AddLineAsync(world.Buyer, buyerTenant, externalId, variantId, 2m);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(body!.Created);
        Assert.NotEqual(theirs.Id, body.OrderId);
        var untouched = await GetOrderAsync(colleagueClient, buyerTenant, theirs.Id);
        Assert.Equal((theirs.Version, theirs.Number), (untouched.Version, untouched.Number));
        var theirLine = Assert.Single(untouched.Lines);
        Assert.Equal((9m, 11000m), (theirLine.Quantity, theirLine.UnitCost));
        Assert.Equal(2, await DraftCountAsync(buyerTenant, externalId));
    }

    // CA-6: seis clics a la vez de dos productos, sin borrador: una sola orden con las dos líneas y toda la cantidad.
    [Fact]
    public async Task CallsAtTheSameTimeLeaveOneDraftWithTheWholeQuantity()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var externalId = await CreateSupplierAsync(world.Buyer, buyerTenant, "Textiles Andinos");
        var first = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-008", "Guante M", null);
        var second = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-009", "Guante L", null);
        await InsertExternalAsync(buyerTenant, externalId, first, "TA-8", 12500m);
        await InsertExternalAsync(buyerTenant, externalId, second, "TA-9", 14000m);

        var calls = new[] { (first, 1m), (first, 2m), (first, 3m), (second, 1m), (second, 2m), (second, 3m) }
            .Select(call => AddLineAsync(world.Buyer, buyerTenant, externalId, call.Item1, call.Item2))
            .ToArray();
        var results = await Task.WhenAll(calls);

        Assert.All(results, result => Assert.Equal(HttpStatusCode.OK, result.Response.StatusCode));
        Assert.Single(results.Select(result => result.Body!.OrderId).Distinct());
        Assert.Equal(1, results.Count(result => result.Body!.Created));
        Assert.Equal(1, await DraftCountAsync(buyerTenant, externalId));
        var order = await GetOrderAsync(world.Buyer, buyerTenant, results[0].Body!.OrderId);
        Assert.Equal(
            new[] { (first, 6m), (second, 6m) }.OrderBy(pair => pair.Item1),
            order.Lines.Select(line => (line.VariantId!.Value, line.Quantity!.Value)).OrderBy(pair => pair.Item1));
    }

    // Quien tenía el borrador abierto con una versión anterior recibe el 412 de siempre al guardar; la línea agregada sigue.
    [Fact]
    public async Task AnEditLoadedBeforeTheNewLineIs412()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var externalId = await CreateSupplierAsync(world.Buyer, buyerTenant, "Textiles Andinos");
        var first = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-008", "Guante M", null);
        var second = await CreateVariantAsync(world.Buyer, buyerTenant, "SEG-009", "Guante L", null);
        await InsertExternalAsync(buyerTenant, externalId, first, "TA-8", 12500m);
        await InsertExternalAsync(buyerTenant, externalId, second, "TA-9", 14000m);
        var loaded = await CreateOrderAsync(world.Buyer, buyerTenant, OrderBody(externalId, (first, 1m, 12500m)));

        var (added, body) = await AddLineAsync(world.Buyer, buyerTenant, externalId, second, 2m);
        var edit = await WriteAsync(
            world.Buyer,
            HttpMethod.Put,
            OrderUrl(buyerTenant, loaded.Id),
            loaded.Version,
            OrderBody(externalId, (first, 5m, 12500m)));

        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        Assert.Equal((loaded.Id, false), (body!.OrderId, body.Created));
        Assert.Equal(HttpStatusCode.PreconditionFailed, edit.StatusCode);
        var order = await GetOrderAsync(world.Buyer, buyerTenant, loaded.Id);
        Assert.Equal([first, second], order.Lines.Select(line => line.VariantId!.Value));
        Assert.Equal(loaded.Version + 1, order.Version);
    }

    [Fact]
    public async Task AnInactiveSupplierIs422()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var (variantId, externalId) = await SeedWholesalerAndExternalAsync(world);
        await DeactivateSupplierAsync(world.Buyer, buyerTenant, externalId);
        var numbersBefore = await ScalarAsync<long>(
            Factory,
            $"""SELECT coalesce(max(next_value), 0)::bigint AS "Value" FROM purchases.order_number_counters WHERE tenant_id = {buyerTenant}""");

        var (response, _) = await AddLineAsync(
            world.Buyer, buyerTenant, externalId, variantId, 2m, "DraftLines_proveedor_inactivo_422.json");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("purchases.order.supplier_inactive", await CodeOfAsync(response));
        // Sin orden y sin número gastado.
        Assert.Equal(0, await DraftCountAsync(buyerTenant, externalId));
        Assert.Equal(
            numbersBefore,
            await ScalarAsync<long>(
                Factory,
                $"""SELECT coalesce(max(next_value), 0)::bigint AS "Value" FROM purchases.order_number_counters WHERE tenant_id = {buyerTenant}"""));
    }

    // Una relación bloqueada es 403 y un producto que el mayorista ya no deja ver es 422, con las respuestas del catálogo del mayorista.
    [Fact]
    public async Task ABlockedRelationshipIs403AndAHiddenProductIs422()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var (variantId, _) = await SeedWholesalerAndExternalAsync(world);
        await world.DeactivateWholesalerProductAsync(world.VariantA);

        var (hidden, _) = await AddLineAsync(
            world.Buyer, buyerTenant, world.SupplierId, variantId, 2m, "DraftLines_no_visible_422.json");
        await world.BlockRelationshipAsync();
        var (blocked, _) = await AddLineAsync(world.Buyer, buyerTenant, world.SupplierId, variantId, 2m);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, hidden.StatusCode);
        Assert.Equal("wholesale.product.not_visible", await CodeOfAsync(hidden));
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        Assert.Equal("wholesale.relationship.inactive", await CodeOfAsync(blocked));
        Assert.Equal(0, await DraftCountAsync(buyerTenant, world.SupplierId));
    }

    [Fact]
    public async Task ASupplierWithoutALinkIs404()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var (variantId, _) = await SeedWholesalerAndExternalAsync(world);
        var stranger = await CreateSupplierAsync(world.Buyer, buyerTenant, "Sin vinculo");

        var (response, _) = await AddLineAsync(world.Buyer, buyerTenant, stranger, variantId, 2m);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("purchases.supplier_product.not_found", await CodeOfAsync(response));
        Assert.Equal(0, await DraftCountAsync(buyerTenant, stranger));
    }

    // CA-8: otro tenant (con el permiso en el suyo) o quien sólo puede leer órdenes: 403, nunca 404, y no se crea nada.
    [Fact]
    public async Task AnotherTenantOrAReaderCannotAddLines()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var (variantId, externalId) = await SeedWholesalerAndExternalAsync(world);
        using var otherTenant = CreateClient(
            Factory, world.WholesalerTenant.SubjectId, world.WholesalerTenant.TenantId, PurchasesPermissions.OrderManage, PurchasesPermissions.OrderRead);
        using var reader = CreateClient(Factory, world.BuyerTenant.SubjectId, buyerTenant, PurchasesPermissions.OrderRead);

        var (foreign, _) = await AddLineAsync(
            otherTenant, buyerTenant, externalId, variantId, 2m, "DraftLines_otro_tenant_403.json");
        var (asReader, _) = await AddLineAsync(reader, buyerTenant, externalId, variantId, 2m);

        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, asReader.StatusCode);
        Assert.Equal(0, await DraftCountAsync(buyerTenant, externalId));
    }
}
