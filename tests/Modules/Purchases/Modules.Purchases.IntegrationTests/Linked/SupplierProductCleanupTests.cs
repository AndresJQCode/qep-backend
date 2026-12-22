using System.Net;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests.Linked;

/// <summary>
/// Tarjeta 611, regla cerrada de la necesidad: «un vínculo no impide borrar el producto ni el proveedor, se borra con ellos». Corre
/// los adaptadores de Bootstrapper (<c>CatalogProductDeletionCleanup</c> y <c>SupplierDeletionCleanup</c>) sobre el esquema
/// migrado.
/// </summary>
public sealed class SupplierProductCleanupTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QepApiFactory Factory => host.Factory;

    [Fact]
    public async Task DeletingTheOwnProductRemovesItsLinksAndKeepsTheOthers()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var otherSupplier = await CreateSupplierAsync(scenario.Manager, scenario.TenantId, "Hilos del Sur");
        // Dos vínculos hacia el producto que se borra (de dos proveedores) y uno hacia otro producto.
        await InsertLinkAsync(scenario.TenantId, scenario.SupplierId, scenario.VariantA);
        await InsertLinkAsync(scenario.TenantId, otherSupplier, scenario.VariantA);
        await InsertLinkAsync(scenario.TenantId, scenario.SupplierId, scenario.VariantB);
        var productId = await ScalarAsync<Guid>(
            Factory, $"""SELECT product_id AS "Value" FROM catalog.product_variants WHERE id = {scenario.VariantA}""");
        var version = await ScalarAsync<long>(
            Factory, $"""SELECT version AS "Value" FROM catalog.products WHERE id = {productId}""");

        var request = new HttpRequestMessage(
            HttpMethod.Delete, $"/api/v1/tenants/{scenario.TenantId}/catalog/products/{productId}");
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        var response = await scenario.Manager.SendAsync(request, Ct);

        Assert.True(response.StatusCode == HttpStatusCode.NoContent, await BodyAsync(response));
        Assert.Equal(0, await LinksToAsync(scenario.TenantId, scenario.VariantA));
        Assert.Equal(1, await LinksToAsync(scenario.TenantId, scenario.VariantB));
    }

    [Fact]
    public async Task DeletingAnUnlinkedSupplierRemovesItsLinks()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var buyerTenant = world.BuyerTenant.TenantId;
        var otherSupplier = await CreateSupplierAsync(world.Buyer, buyerTenant, "Hilos del Sur");
        await InsertLinkAsync(buyerTenant, world.SupplierId, Guid.NewGuid());
        await InsertLinkAsync(buyerTenant, world.SupplierId, Guid.NewGuid());
        await InsertLinkAsync(buyerTenant, otherSupplier, Guid.NewGuid());

        // El mayorista elimina al distribuidor (nunca le hizo pedidos): el proveedor del distribuidor se desvincula, pero sus
        // vínculos siguen. Un proveedor vinculado no se borra; uno desvinculado y sin órdenes sí.
        var detail = await world.DistributorDetailAsync();
        await LinkedPurchasesHarness.EnsureSuccessAsync(await world.DeleteDistributorAsync(detail.Version));
        Assert.Equal(2, await LinksOfSupplierAsync(buyerTenant, world.SupplierId));

        var response = await world.Buyer.DeleteAsync(
            $"/api/v1/tenants/{buyerTenant}/suppliers/{world.SupplierId}", Ct);

        Assert.True(response.StatusCode == HttpStatusCode.NoContent, await BodyAsync(response));
        Assert.Equal(0, await LinksOfSupplierAsync(buyerTenant, world.SupplierId));
        Assert.Equal(1, await LinksOfSupplierAsync(buyerTenant, otherSupplier));
    }

    // Tarjeta 615, CA-6: la limpieza borra por (tenant, variante propia) y por (tenant, proveedor), y los vínculos de un proveedor externo
    // (sin variante del proveedor) caben en las dos. Sembrados por el POST real, con el costo y el preferido que deja el alta.
    [Fact]
    public async Task DeletingTheProductRemovesItsExternalLinks()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var otherSupplier = await CreateSupplierAsync(scenario.Manager, scenario.TenantId, "Hilos del Sur");
        await PostExternalAsync(scenario, scenario.SupplierId, scenario.VariantA);
        await PostExternalAsync(scenario, otherSupplier, scenario.VariantA);
        await PostExternalAsync(scenario, scenario.SupplierId, scenario.VariantB);
        var productId = await ScalarAsync<Guid>(
            Factory, $"""SELECT product_id AS "Value" FROM catalog.product_variants WHERE id = {scenario.VariantA}""");
        var version = await ScalarAsync<long>(
            Factory, $"""SELECT version AS "Value" FROM catalog.products WHERE id = {productId}""");

        var request = new HttpRequestMessage(
            HttpMethod.Delete, $"/api/v1/tenants/{scenario.TenantId}/catalog/products/{productId}");
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        var response = await scenario.Manager.SendAsync(request, Ct);

        Assert.True(response.StatusCode == HttpStatusCode.NoContent, await BodyAsync(response));
        Assert.Equal(0, await LinksToAsync(scenario.TenantId, scenario.VariantA));
        Assert.Equal(1, await LinksToAsync(scenario.TenantId, scenario.VariantB));
    }

    [Fact]
    public async Task DeletingAnExternalSupplierWithoutOrdersRemovesItsLinks()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var otherSupplier = await CreateSupplierAsync(scenario.Manager, scenario.TenantId, "Hilos del Sur");
        await PostExternalAsync(scenario, scenario.SupplierId, scenario.VariantA);
        await PostExternalAsync(scenario, scenario.SupplierId, scenario.VariantB);
        await PostExternalAsync(scenario, otherSupplier, scenario.VariantA);

        var response = await scenario.Manager.DeleteAsync(
            $"/api/v1/tenants/{scenario.TenantId}/suppliers/{scenario.SupplierId}", Ct);

        Assert.True(response.StatusCode == HttpStatusCode.NoContent, await BodyAsync(response));
        Assert.Equal(0, await LinksOfSupplierAsync(scenario.TenantId, scenario.SupplierId));
        Assert.Equal(1, await LinksOfSupplierAsync(scenario.TenantId, otherSupplier));
    }

    private static async Task PostExternalAsync(PurchasesScenario scenario, Guid supplierId, Guid variantId) =>
        await LinkedPurchasesHarness.EnsureCreatedAsync(await LinkedPurchasesHarness.PostLinkAsync(
            scenario.Manager,
            scenario.TenantId,
            new { supplierId, variantId, supplierCode = "TA-10", unitCost = 12500m, currency = "COP" }));

    // Por SQL, sólo con las columnas que lee la limpieza: el sembrado no depende de las reglas del alta.
    private Task InsertLinkAsync(Guid tenantId, Guid supplierId, Guid variantId) =>
        ExecuteAsync(
            Factory,
            $"""
            INSERT INTO purchases.supplier_products
                (id, tenant_id, supplier_id, supplier_variant_id, supplier_code, variant_id, created_at, updated_at)
            VALUES ({Guid.CreateVersion7()}, {tenantId}, {supplierId}, {Guid.NewGuid()}, 'SP-001', {variantId}, now(), now())
            """);

    private Task<int> LinksToAsync(Guid tenantId, Guid variantId) =>
        ScalarAsync<int>(
            Factory,
            $"""
            SELECT count(*)::int AS "Value" FROM purchases.supplier_products
            WHERE tenant_id = {tenantId} AND variant_id = {variantId}
            """);

    private Task<int> LinksOfSupplierAsync(Guid tenantId, Guid supplierId) =>
        ScalarAsync<int>(
            Factory,
            $"""
            SELECT count(*)::int AS "Value" FROM purchases.supplier_products
            WHERE tenant_id = {tenantId} AND supplier_id = {supplierId}
            """);
}
