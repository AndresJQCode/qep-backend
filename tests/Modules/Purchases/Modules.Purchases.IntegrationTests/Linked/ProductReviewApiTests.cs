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

    private static string ResolveUrl(Guid tenantId, Guid variantId, string action) =>
        $"{ReviewsUrl(tenantId)}/{variantId}/{action}";

    private static async Task<HttpResponseMessage> ConfirmAsync(
        HttpClient client, Guid tenantId, Guid variantId, string? evidence = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ResolveUrl(tenantId, variantId, "confirm"));
        var response = await client.SendAsync(request, Ct);
        if (evidence is not null)
        {
            await ApiEvidence.WriteAsync(evidence, request, null, response);
        }

        return response;
    }

    private Task<int> LinkCountAsync(Guid tenantId, Guid variantId) =>
        ScalarAsync<int>(
            Factory,
            $"""
            SELECT count(*)::int AS "Value" FROM purchases.supplier_products
            WHERE tenant_id = {tenantId} AND variant_id = {variantId}
            """);

    private Task<Guid> ProductIdOfAsync(Guid variantId) =>
        ScalarAsync<Guid>(
            Factory, $"""SELECT product_id AS "Value" FROM catalog.product_variants WHERE id = {variantId}""");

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

    // ----- confirm: «son el mismo producto» -----

    // CA-2: todos los orígenes quedan vinculados con el producto, uno solo preferido, y el producto sale de la lista.
    [Fact]
    public async Task ConfirmingLinksEverySourceAndLeavesTheList()
    {
        using var seeded = await SeedAsync();

        var response = await ConfirmAsync(
            seeded.Central.Buyer, seeded.TenantId, seeded.SharedVariantId, "ProductReviews_confirmar_204.json");

        Assert.True(response.StatusCode == HttpStatusCode.NoContent, await BodyAsync(response));
        var suppliers = await seeded.Central.Buyer.GetFromJsonAsync<ProductSuppliersDto>(
            $"/api/v1/tenants/{seeded.TenantId}/purchases/products/{await ProductIdOfAsync(seeded.SharedVariantId)}/suppliers", Ct);
        Assert.Equal(
            [seeded.Central.SupplierId, seeded.Andina.SupplierId],
            suppliers!.Items.Select(item => item.Supplier.Id).Order());
        Assert.Equal(1, suppliers.Items.Count(item => item.IsPreferred));
        var (_, list) = await ListAsync(seeded.Central.Buyer, seeded.TenantId);
        Assert.Equal(seeded.ExistingVariantId, Assert.Single(list!.Items).VariantId);
        Assert.Equal(1, list.Total);
    }

    [Fact]
    public async Task ConfirmingTwiceIs409()
    {
        using var seeded = await SeedAsync();
        await ConfirmAsync(seeded.Central.Buyer, seeded.TenantId, seeded.SharedVariantId);

        var second = await ConfirmAsync(
            seeded.Central.Buyer, seeded.TenantId, seeded.SharedVariantId, "ProductReviews_ya_revisado_409.json");

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(PurchasesErrorCodes.ProductReviewResolved, await CodeOfAsync(second));
        Assert.Equal(2, await LinkCountAsync(seeded.TenantId, seeded.SharedVariantId));
    }

    // CA-6: dos personas a la vez: una lo resuelve y la otra recibe 409, con los vínculos de una sola decisión.
    [Fact]
    public async Task TwoPeopleAtTheSameTimeResolveItOnce()
    {
        using var seeded = await SeedAsync();
        using var other = CreateManager(Factory, seeded.Central.BuyerTenant);

        var responses = await Task.WhenAll(
            ConfirmAsync(seeded.Central.Buyer, seeded.TenantId, seeded.SharedVariantId),
            ConfirmAsync(other, seeded.TenantId, seeded.SharedVariantId));

        Assert.Equal(
            [HttpStatusCode.NoContent, HttpStatusCode.Conflict],
            responses.Select(response => response.StatusCode).Order());
        Assert.Equal(2, await LinkCountAsync(seeded.TenantId, seeded.SharedVariantId));
    }

    // CA-7: otro tenant o quien sólo lee órdenes: 403, nunca 404, y no se vincula nada.
    [Fact]
    public async Task AnotherTenantOrAReaderCannotResolve()
    {
        using var seeded = await SeedAsync();
        using var otherTenant = CreateClient(
            Factory,
            seeded.Central.WholesalerTenant.SubjectId,
            seeded.Central.WholesalerTenant.TenantId,
            PurchasesPermissions.OrderManage,
            PurchasesPermissions.OrderRead);
        using var reader = CreateClient(Factory, seeded.Central.BuyerTenant.SubjectId, seeded.TenantId, PurchasesPermissions.OrderRead);

        var foreign = await ConfirmAsync(
            otherTenant, seeded.TenantId, seeded.SharedVariantId, "ProductReviews_confirmar_sin_permiso_403.json");
        var asReader = await ConfirmAsync(reader, seeded.TenantId, seeded.SharedVariantId);

        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, asReader.StatusCode);
        Assert.Equal(0, await LinkCountAsync(seeded.TenantId, seeded.SharedVariantId));
    }
}
