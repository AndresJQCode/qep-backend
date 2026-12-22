using BuildingBlocks.Application;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Tarjeta 619, CA-2, CA-6 y CA-7: <c>confirm</c> («son el mismo producto») vincula todos los orígenes con el producto revisado, en un
/// solo guardado, con auditoría y un solo preferido. Si la revisión ya la resolvió otra persona, es 409 y no se guarda nada.
/// </summary>
public sealed class ConfirmProductReviewHandlerTests
{
    private static readonly Guid TenantId = PurchaseOrderTestData.TenantId;
    private static readonly DateTimeOffset Now = PurchaseOrderTestData.Now;

    private readonly FakeCatalogLookup _catalog = new();
    private readonly FakeSupplierProductRepository _links = new();
    private readonly FakePurchaseOrderRepository _orders = new();
    private readonly FakePurchasesUnitOfWork _unitOfWork = new();
    private readonly FakePurchasesAudit _audit = new();
    private readonly FakePurchasesCatalogWriter _writer = new();
    private readonly FakeStartedReceptions _started = new();
    private readonly FakeSupplierLookup _suppliers = new();

    private static readonly string[] LinkedFields = ["supplierId", "supplierVariantId", "variantId"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeExecutionContext Context(Guid? tenantId, string[] permissions) =>
        new(tenantId ?? TenantId, permissions.Length == 0 ? [PurchasesPermissions.OrderManage] : permissions);

    private ConfirmProductReviewHandler Handler(Guid? tenantId = null, params string[] permissions)
    {
        var context = Context(tenantId, permissions);
        return new ConfirmProductReviewHandler(context, Resolver(context));
    }

    // El resolutor con sus colaboradores en memoria; el reloj es fijo.
    private ProductReviewResolver Resolver(FakeExecutionContext context) =>
        new(
            context,
            new FakePurchasesClock(Now),
            new ProductReviewReader(_orders, _catalog),
            _catalog,
            _links,
            _unitOfWork,
            _audit,
            new SupplierProductPreference(_links),
            _orders,
            _started,
            _writer,
            new OwnCodeSuggester(_catalog, _links),
            _suppliers,
            new CreatedProductImageCopier(
                new FakePurchasesProductImages(), new FakeWholesaleCatalog(), NullLogger<CreatedProductImageCopier>.Instance));

    private Task<bool> RunAsync(Guid variantId, Guid? tenantId = null, params string[] permissions) =>
        Handler(tenantId, permissions).HandleAsync(new ConfirmProductReviewCommand(TenantId, variantId), Ct);

    private UnlinkedSource PendingSource(PurchasesVariantRef product, string code = "001", int days = 0, bool created = false)
    {
        var source = new UnlinkedSource(
            product.VariantId, Guid.CreateVersion7(), Guid.CreateVersion7(), null, created, Now.AddDays(days), code, "Producto " + code, "COP", 100m);
        _orders.UnlinkedSources.Add(source);
        return source;
    }

    [Fact]
    public async Task EverySourceIsLinkedToTheProductAndAudited()
    {
        var product = _catalog.Add("001", "Guante nitrilo M", 0m);
        var creator = PendingSource(product, created: true);
        var matched = PendingSource(product, days: 1);

        await RunAsync(product.VariantId);

        Assert.Equal(
            [creator.SupplierVariantId, matched.SupplierVariantId],
            _links.Links.Select(link => link.SupplierVariantId!.Value).ToArray());
        Assert.All(_links.Links, link => Assert.Equal(product.VariantId, link.VariantId));
        // Un solo preferido por variante: el primero, que es el que creó el producto.
        Assert.Equal([true, false], _links.Links.Select(link => link.IsPreferred).ToArray());
        Assert.Equal(("001", "001"), (_links.Links[0].SupplierCode, _links.Links[1].SupplierCode));
        // Una transacción, un guardado, una auditoría por vínculo con el actor y sin valores.
        Assert.Equal((1, 1), (_unitOfWork.Transactions, _unitOfWork.Saves));
        Assert.Equal(2, _audit.Entries.Count);
        Assert.All(_audit.Entries, entry =>
        {
            Assert.Equal((TenantId, PurchasesAuditActions.SupplierProductLinked), (entry.TenantId, entry.Action));
            Assert.Equal(LinkedFields, entry.ChangedFields);
        });
    }

    [Fact]
    public async Task AnOrphanLinkIsReused()
    {
        var product = _catalog.Add("001", "Guante nitrilo M", 0m);
        var source = PendingSource(product);
        // El vínculo huérfano: apunta a una variante propia que ya no existe. Se completa en vez de crear otro.
        var orphan = _links.Seed(SupplierProduct.LinkedTo(
            TenantId, source.SupplierId, source.SupplierVariantId, "VIEJO", Guid.CreateVersion7(), Now.AddDays(-30)));

        await RunAsync(product.VariantId);

        var link = Assert.Single(_links.Links);
        Assert.Same(orphan, link);
        Assert.Equal(product.VariantId, link.VariantId);
        Assert.True(link.IsPreferred);
    }

    [Fact]
    public async Task AProductWithoutAPendingReviewIs409()
    {
        var product = _catalog.Add("001", "Guante nitrilo M", 0m);

        var conflict = await Assert.ThrowsAsync<ResourceConflictException>(() => RunAsync(product.VariantId));

        Assert.Equal(PurchasesErrorCodes.ProductReviewResolved, conflict.Code);
        Assert.Equal((0, 0), (_unitOfWork.Transactions, _unitOfWork.Saves));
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
        var product = _catalog.Add("001", "Guante nitrilo M", 0m);
        PendingSource(product);
        _links.AfterLock = () => _orders.UnlinkedSources.Clear();

        var conflict = await Assert.ThrowsAsync<ResourceConflictException>(() => RunAsync(product.VariantId));

        Assert.Equal(PurchasesErrorCodes.ProductReviewResolved, conflict.Code);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_links.Links);
        Assert.Empty(_audit.Entries);
    }

    // Otra persona vinculó el origen por otra ruta (POST /supplier-products, link de una línea): el índice único lo frena al guardar.
    [Fact]
    public async Task ASourceLinkedByAnotherRouteIs409Resolved()
    {
        var product = _catalog.Add("001", "Guante nitrilo M", 0m);
        PendingSource(product);
        _unitOfWork.SaveFailure = new SupplierProductLinkConflictException(new InvalidOperationException("23505"));

        var conflict = await Assert.ThrowsAsync<ResourceConflictException>(() => RunAsync(product.VariantId));

        Assert.Equal(PurchasesErrorCodes.ProductReviewResolved, conflict.Code);
    }

    [Fact]
    public async Task ConfirmingNeedsOrderManageInTheActiveTenant()
    {
        var product = _catalog.Add("001", "Guante nitrilo M", 0m);
        PendingSource(product);

        await Assert.ThrowsAsync<RequestForbiddenException>(() => RunAsync(product.VariantId, tenantId: Guid.CreateVersion7()));
        await Assert.ThrowsAsync<RequestForbiddenException>(
            () => RunAsync(product.VariantId, permissions: PurchasesPermissions.OrderRead));
        Assert.Equal((0, 0), (_unitOfWork.Transactions, _unitOfWork.Saves));
        Assert.Empty(_orders.UnlinkedSourceRequests);
    }
}
