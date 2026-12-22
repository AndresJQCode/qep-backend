using System.Net;
using System.Net.Http.Json;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;
using Qep.Testing;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests.Linked;

/// <summary>
/// Tarjeta 619, por HTTP y con los adaptadores reales de Catalog, WMS, Wholesale y Suppliers: revisar y separar los productos que
/// las compras anteriores emparejaron sólo por código. Los datos son los de seed del harness; la línea emparejada por código se
/// siembra con <see cref="LinkedPurchasesHarness.LinkedWorld.MatchLineByCodeAsync"/> porque ese camino ya no existe.
/// </summary>
public sealed class ProductReviewApiTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QepApiFactory Factory => host.Factory;

    private static string ReviewsUrl(Guid tenantId, string query = "") =>
        $"/api/v1/tenants/{tenantId}/purchases/product-reviews{query}";

    /// <summary>
    /// Dos mayoristas del mismo distribuidor y dos productos por revisar: «Guante nitrilo M» lo creó Mayorista Central y la línea de
    /// Mayorista Andina se emparejó con él por código; «Guante vinilo» ya existía y una línea de Central se emparejó con él.
    /// </summary>
    private sealed record Seeded(
        LinkedPurchasesHarness.LinkedWorld Central,
        LinkedPurchasesHarness.LinkedWorld Andina,
        Guid SharedVariantId,
        Guid ExistingVariantId,
        PurchaseOrderDetailDto CentralOrder,
        PurchaseOrderDetailDto AndinaOrder,
        PurchaseOrderDetailDto ExistingOrder) : IDisposable
    {
        public Guid TenantId => Central.BuyerTenant.TenantId;

        public void Dispose()
        {
            Central.Dispose();
            Andina.Dispose();
        }
    }

    private async Task<Seeded> SeedAsync()
    {
        var central = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var andina = await LinkedPurchasesHarness.AddWholesalerAsync(Factory, central);
        var tenantId = central.BuyerTenant.TenantId;
        await central.LinkNewProductAsync(central.VariantA, "Guante nitrilo M", "001");
        var centralOrder = await central.ConfirmedOrderAsync((central.VariantA, 2m));
        var shared = centralOrder.Lines.Single().VariantId!.Value;
        // Como los datos de antes de la 611: el producto que creó una compra quedó sin vínculo cuando había dos mayoristas.
        await central.ForgetLinkAsync(central.VariantA);

        var andinaOrder = await andina.ConfirmedOrderAsync((andina.VariantA, 1m));
        await andina.MatchLineByCodeAsync(andinaOrder.Id, andina.VariantA, shared);

        var existing = await CreateVariantAsync(central.Buyer, tenantId, "002", "Guante vinilo", null);
        var existingOrder = await central.ConfirmedOrderAsync((central.VariantB, 3m));
        await central.MatchLineByCodeAsync(existingOrder.Id, central.VariantB, existing);
        return new Seeded(central, andina, shared, existing, centralOrder, andinaOrder, existingOrder);
    }

    private static async Task<(HttpResponseMessage Response, ProductReviewsResponse? Body)> ListAsync(
        HttpClient client, Guid tenantId, string query = "", string? evidence = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ReviewsUrl(tenantId, query));
        var response = await client.SendAsync(request, Ct);
        if (evidence is not null)
        {
            await ApiEvidence.WriteAsync(evidence, request, null, response);
        }

        return (response, response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<ProductReviewsResponse>(Ct) : null);
    }

    // CA-1: el producto que dos mayoristas compraron (el que lo creó va de primero) y el que ya existía y se emparejó con uno solo.
    [Fact]
    public async Task TheListShowsTheProductsMatchedByCode()
    {
        using var seeded = await SeedAsync();

        var (response, body) = await ListAsync(seeded.Central.Buyer, seeded.TenantId, evidence: "ProductReviews_lista_200.json");

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        Assert.Equal((2, 1, 50), (body!.Total, body.Page, body.PageSize));
        var shared = body.Items[0];
        // Sin wms.stock.read el existente viaja null, aunque el producto maneje inventario.
        Assert.Equal((seeded.SharedVariantId, "001", "Guante nitrilo M", (decimal?)null), (shared.VariantId, shared.Code, shared.Name, shared.Stock));
        Assert.Equal(
            [
                new ProductReviewSourceDto(
                    seeded.Central.SupplierId, "Mayorista Central", seeded.Central.VariantA, "ACE-1", "Aceite", 0m, "ACE-1"),
                new ProductReviewSourceDto(
                    seeded.Andina.SupplierId, "Mayorista Andina", seeded.Andina.VariantA, "ACE-1", "Aceite", 0m, "ACE-1-2"),
            ],
            shared.Sources);
        var existing = body.Items[1];
        Assert.Equal((seeded.ExistingVariantId, "002", "Guante vinilo"), (existing.VariantId, existing.Code, existing.Name));
        Assert.Equal(
            [new ProductReviewSourceDto(seeded.Central.SupplierId, "Mayorista Central", seeded.Central.VariantB, "JAB-2", "Jabón", 0m, "JAB-2")],
            existing.Sources);
    }

    [Fact]
    public async Task WithoutPendingProductsTheListIsEmpty()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);

        var (response, body) = await ListAsync(
            world.Buyer, world.BuyerTenant.TenantId, evidence: "ProductReviews_vacia_200.json");

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        Assert.Empty(body!.Items);
        Assert.Equal(0, body.Total);
    }

    [Fact]
    public async Task ThePageSizeIsCappedAndTheTotalIsWhole()
    {
        using var seeded = await SeedAsync();

        var (_, first) = await ListAsync(seeded.Central.Buyer, seeded.TenantId, "?pageSize=1");
        var (_, second) = await ListAsync(seeded.Central.Buyer, seeded.TenantId, "?page=2&pageSize=1");

        Assert.Equal((1, 2, 1), (first!.Items.Count, first.Total, first.PageSize));
        Assert.Equal(seeded.SharedVariantId, first.Items[0].VariantId);
        Assert.Equal(seeded.ExistingVariantId, Assert.Single(second!.Items).VariantId);
    }

    // CA-7: otro tenant (con el permiso en el suyo) o quien no lee órdenes: 403, nunca 404.
    [Fact]
    public async Task AnotherTenantCannotReadTheReviews()
    {
        using var seeded = await SeedAsync();
        using var otherTenant = CreateClient(
            Factory,
            seeded.Central.WholesalerTenant.SubjectId,
            seeded.Central.WholesalerTenant.TenantId,
            PurchasesPermissions.OrderManage,
            PurchasesPermissions.OrderRead);
        using var withoutPermission = CreateClient(
            Factory, seeded.Central.BuyerTenant.SubjectId, seeded.TenantId, PurchasesPermissions.OrderManage);

        var (foreign, _) = await ListAsync(otherTenant, seeded.TenantId, evidence: "ProductReviews_otro_tenant_403.json");
        var (denied, _) = await ListAsync(withoutPermission, seeded.TenantId);

        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }
}
