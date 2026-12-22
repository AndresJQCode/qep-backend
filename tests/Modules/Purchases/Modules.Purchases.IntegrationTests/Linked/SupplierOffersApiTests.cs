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
}
