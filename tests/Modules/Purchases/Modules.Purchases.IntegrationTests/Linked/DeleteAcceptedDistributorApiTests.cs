using System.Net;

namespace Modules.Purchases.IntegrationTests.Linked;

/// <summary>
/// Spec 2026-12-07: el mayorista elimina un distribuidor aceptado que nunca le hizo pedidos. Corre contra el host real, con el
/// lector de <c>quotations.orders</c> y el desvinculador del proveedor de Bootstrapper sobre el esquema migrado.
/// </summary>
public sealed class DeleteAcceptedDistributorApiTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private PurchasesApiHarness.QepApiFactory Factory => host.Factory;

    [Fact]
    public async Task AnActiveDistributorWithoutOrdersIsDeletedAndOnlyLosesTheLink()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var detail = await world.DistributorDetailAsync();
        var supplierName = await SupplierNameAsync(world);

        var deleted = await world.DeleteDistributorAsync(detail.Version);

        Assert.True(
            deleted.StatusCode == HttpStatusCode.NoContent, await PurchasesApiHarness.BodyAsync(deleted));
        Assert.Equal(HttpStatusCode.NotFound, (await world.Wholesaler.GetAsync(world.DistributorUrl(), Ct)).StatusCode);
        Assert.Null(await LinkedTenantAsync(world));
        Assert.Equal(supplierName, await SupplierNameAsync(world));
        Assert.Equal(1, await PurchasesApiHarness.ScalarAsync<int>(
            Factory,
            $"""
            SELECT count(*)::int AS "Value" FROM customers.customers
            WHERE tenant_id = {world.WholesalerTenant.TenantId} AND id = {detail.CustomerId!.Value}
            """));
        Assert.Equal(1, await AuditCountAsync(world.WholesalerTenant.TenantId, "wholesale.distributor.deleted"));
        Assert.Equal(1, await SupplierUnlinkAuditCountAsync(world.BuyerTenant.TenantId));

        var catalog = await world.Buyer.GetAsync(world.CatalogUrl(), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, catalog.StatusCode);
        Assert.Equal("purchases.order.supplier_not_linked", await PurchasesApiHarness.CodeOfAsync(catalog));
    }

    [Fact]
    public async Task ABlockedDistributorWithoutOrdersIsDeleted()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        await world.BlockRelationshipAsync();
        var detail = await world.DistributorDetailAsync();

        var deleted = await world.DeleteDistributorAsync(detail.Version);

        Assert.True(
            deleted.StatusCode == HttpStatusCode.NoContent, await PurchasesApiHarness.BodyAsync(deleted));
        Assert.Null(await LinkedTenantAsync(world));
    }

    // Un pedido anulado también cuenta: la relación tiene historia.
    [Fact]
    public async Task ADistributorWithACancelledWholesaleOrderIs409AndNothingChanges()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var draft = await world.CreateDraftAsync((world.VariantA, 2m));
        var sent = await PurchasesApiHarness.TransitionAsync(world.Buyer, world.BuyerTenant.TenantId, draft, "send");
        await PurchasesApiHarness.TransitionAsync(world.Buyer, world.BuyerTenant.TenantId, sent, "cancel");
        var before = await world.DistributorDetailAsync();

        var refused = await world.DeleteDistributorAsync(before.Version);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("wholesale.distributor.has_orders", await PurchasesApiHarness.CodeOfAsync(refused));
        var after = await world.DistributorDetailAsync();
        Assert.Equal((before.Version, before.Status), (after.Version, after.Status));
        Assert.Equal(world.WholesalerTenant.TenantId, await LinkedTenantAsync(world));
        Assert.Equal(0, await AuditCountAsync(world.WholesalerTenant.TenantId, "wholesale.distributor.deleted"));
        Assert.Equal(0, await SupplierUnlinkAuditCountAsync(world.BuyerTenant.TenantId));
    }

    [Fact]
    public async Task AllowedActionsOfferDeleteOnlyWhenTheDeleteWouldPass()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var accepted = await world.DistributorDetailAsync();
        var draft = await world.CreateDraftAsync((world.VariantA, 2m));
        await PurchasesApiHarness.TransitionAsync(world.Buyer, world.BuyerTenant.TenantId, draft, "send");

        var withOrder = await world.DistributorDetailAsync();

        Assert.Equal(["edit", "block", "delete"], accepted.AllowedActions);
        Assert.Equal(["edit", "block"], withOrder.AllowedActions);
    }

    [Fact]
    public async Task TheSameCompanyCanBeInvitedAndAcceptedAgainAfterTheDelete()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var previous = await world.DistributorDetailAsync();
        await LinkedPurchasesHarness.EnsureSuccessAsync(await world.DeleteDistributorAsync(previous.Version));

        var again = await world.InviteAndAcceptAgainAsync(previous);

        Assert.NotEqual(previous.Id, again.Id);
        Assert.Equal("Active", again.Status);
        Assert.Equal(previous.CustomerId, again.CustomerId);
        Assert.Equal(world.SupplierId, await PurchasesApiHarness.ScalarAsync<Guid>(
            Factory,
            $"""
            SELECT id AS "Value" FROM suppliers.suppliers
            WHERE tenant_id = {world.BuyerTenant.TenantId} AND linked_tenant_id = {world.WholesalerTenant.TenantId}
            """));
    }

    private async Task<Guid?> LinkedTenantAsync(LinkedPurchasesHarness.LinkedWorld world) =>
        await PurchasesApiHarness.ScalarAsync<Guid?>(
            Factory,
            $"""SELECT linked_tenant_id AS "Value" FROM suppliers.suppliers WHERE id = {world.SupplierId}""");

    private Task<string> SupplierNameAsync(LinkedPurchasesHarness.LinkedWorld world) =>
        PurchasesApiHarness.ScalarAsync<string>(
            Factory, $"""SELECT name AS "Value" FROM suppliers.suppliers WHERE id = {world.SupplierId}""");

    private Task<int> AuditCountAsync(Guid tenantId, string action) =>
        PurchasesApiHarness.ScalarAsync<int>(
            Factory,
            $"""SELECT count(*)::int AS "Value" FROM audit.entries WHERE tenant_id = {tenantId} AND action = {action}""");

    // Suppliers audita por outbox: la fila que confirma con el cambio es el evento, no la entrada de auditoría.
    private Task<int> SupplierUnlinkAuditCountAsync(Guid tenantId) =>
        PurchasesApiHarness.ScalarAsync<int>(
            Factory,
            $"""
            SELECT count(*)::int AS "Value" FROM platform.outbox_messages
            WHERE event_name = 'platform.audit.recorded.v1' AND payload ->> 'action' = 'suppliers.supplier.unlinked'
              AND payload ->> 'tenantId' = {tenantId.ToString()}
            """);
}
