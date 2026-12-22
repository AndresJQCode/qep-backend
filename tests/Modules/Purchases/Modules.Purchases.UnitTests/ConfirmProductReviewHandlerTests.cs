using BuildingBlocks.Application;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Tarjeta 619, CA-2, CA-6 y CA-7: <c>confirm</c> («son el mismo producto») vincula todos los orígenes con el producto revisado, en un
/// solo guardado, con auditoría y un solo preferido. Si la revisión ya la resolvió otra persona, es 409 y no se guarda nada.
/// </summary>
public sealed class ConfirmProductReviewHandlerTests
{
    private static readonly string[] LinkedFields = ["supplierId", "supplierVariantId", "variantId"];

    private readonly ProductReviewFixture _fixture = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ConfirmProductReviewHandler Handler(Guid? tenantId = null, params string[] permissions)
    {
        var context = _fixture.Context(tenantId, permissions);
        return new ConfirmProductReviewHandler(context, _fixture.Resolver(context));
    }

    private Task<bool> RunAsync(Guid variantId, Guid? tenantId = null, params string[] permissions) =>
        Handler(tenantId, permissions).HandleAsync(new ConfirmProductReviewCommand(_fixture.TenantId, variantId), Ct);

    private UnlinkedSource PendingSource(PurchasesVariantRef product, string code = "001", int days = 0, bool created = false) =>
        _fixture.PendingSource(product, code, days, created);

    [Fact]
    public async Task EverySourceIsLinkedToTheProductAndAudited()
    {
        var product = _fixture.Catalog.Add("001", "Guante nitrilo M", 0m);
        var creator = PendingSource(product, created: true);
        var matched = PendingSource(product, days: 1);

        await RunAsync(product.VariantId);

        Assert.Equal(
            [creator.SupplierVariantId, matched.SupplierVariantId],
            _fixture.Links.Links.Select(link => link.SupplierVariantId!.Value).ToArray());
        Assert.All(_fixture.Links.Links, link => Assert.Equal(product.VariantId, link.VariantId));
        // Un solo preferido por variante: el primero, que es el que creó el producto.
        Assert.Equal([true, false], _fixture.Links.Links.Select(link => link.IsPreferred).ToArray());
        Assert.Equal(("001", "001"), (_fixture.Links.Links[0].SupplierCode, _fixture.Links.Links[1].SupplierCode));
        // Una auditoría por vínculo, con el actor y sin valores.
        Assert.Equal(2, _fixture.Audit.Entries.Count);
        Assert.All(_fixture.Audit.Entries, entry =>
        {
            Assert.Equal((_fixture.TenantId, PurchasesAuditActions.SupplierProductLinked), (entry.TenantId, entry.Action));
            Assert.Equal(LinkedFields, entry.ChangedFields);
        });
    }

    [Fact]
    public async Task AnOrphanLinkIsReused()
    {
        var product = _fixture.Catalog.Add("001", "Guante nitrilo M", 0m);
        var source = PendingSource(product);
        // El vínculo huérfano: apunta a una variante propia que ya no existe. Se completa en vez de crear otro.
        var orphan = _fixture.Links.Seed(SupplierProduct.LinkedTo(
            _fixture.TenantId, source.SupplierId, source.SupplierVariantId, "VIEJO", Guid.CreateVersion7(), _fixture.Now.AddDays(-30)));

        await RunAsync(product.VariantId);

        var link = Assert.Single(_fixture.Links.Links);
        Assert.Same(orphan, link);
        Assert.Equal(product.VariantId, link.VariantId);
        Assert.True(link.IsPreferred);
    }

    [Fact]
    public async Task AProductWithoutAPendingReviewIs409()
    {
        var product = _fixture.Catalog.Add("001", "Guante nitrilo M", 0m);

        var conflict = await Assert.ThrowsAsync<ResourceConflictException>(() => RunAsync(product.VariantId));

        Assert.Equal(PurchasesErrorCodes.ProductReviewResolved, conflict.Code);
        Assert.Equal((0, 0), (_fixture.UnitOfWork.Transactions, _fixture.UnitOfWork.Saves));
    }

    [Fact]
    public async Task AnUnknownVariantIs404()
    {
        var missing = await Assert.ThrowsAsync<ResourceNotFoundException>(() => RunAsync(Guid.CreateVersion7()));

        Assert.Equal("catalog.product.not_found", missing.Code);
    }

    // CA-6: otra persona lo resuelve mientras esta espera los candados; al volver a leer la revisión, ya no está pendiente.
    [Fact]
    public async Task AReviewResolvedWhileWaitingIs409AndSavesNothing()
    {
        var product = _fixture.Catalog.Add("001", "Guante nitrilo M", 0m);
        PendingSource(product);
        _fixture.Links.AfterLock = () => _fixture.Orders.UnlinkedSources.Clear();

        var conflict = await Assert.ThrowsAsync<ResourceConflictException>(() => RunAsync(product.VariantId));

        Assert.Equal(PurchasesErrorCodes.ProductReviewResolved, conflict.Code);
        Assert.Equal(0, _fixture.UnitOfWork.Saves);
        Assert.Empty(_fixture.Links.Links);
        Assert.Empty(_fixture.Audit.Entries);
    }

    // Otra persona vinculó el origen por otra ruta (POST /supplier-products, link de una línea): el índice único lo frena al guardar.
    [Fact]
    public async Task ASourceLinkedByAnotherRouteIs409Resolved()
    {
        var product = _fixture.Catalog.Add("001", "Guante nitrilo M", 0m);
        PendingSource(product);
        _fixture.UnitOfWork.SaveFailure = new SupplierProductLinkConflictException(new InvalidOperationException("23505"));

        var conflict = await Assert.ThrowsAsync<ResourceConflictException>(() => RunAsync(product.VariantId));

        Assert.Equal(PurchasesErrorCodes.ProductReviewResolved, conflict.Code);
    }

    [Fact]
    public async Task ConfirmingNeedsOrderManageInTheActiveTenant()
    {
        var product = _fixture.Catalog.Add("001", "Guante nitrilo M", 0m);
        PendingSource(product);

        await Assert.ThrowsAsync<RequestForbiddenException>(() => RunAsync(product.VariantId, tenantId: Guid.CreateVersion7()));
        await Assert.ThrowsAsync<RequestForbiddenException>(
            () => RunAsync(product.VariantId, permissions: PurchasesPermissions.OrderRead));
        Assert.Equal((0, 0), (_fixture.UnitOfWork.Transactions, _fixture.UnitOfWork.Saves));
        Assert.Empty(_fixture.Orders.UnlinkedSourceRequests);
    }
}
