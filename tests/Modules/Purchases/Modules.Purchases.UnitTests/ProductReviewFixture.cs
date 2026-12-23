using Microsoft.Extensions.Logging.Abstractions;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Lo que arman a mano las pruebas de <c>confirm</c> y <c>split</c> (tarjeta 619): los dobles en memoria, el contexto de ejecución, el
/// resolutor con todos sus colaboradores y un origen pendiente. Una instancia por prueba: los dobles acumulan estado.
/// </summary>
internal sealed class ProductReviewFixture
{
    public Guid TenantId { get; } = PurchaseOrderTestData.TenantId;

    public DateTimeOffset Now { get; } = PurchaseOrderTestData.Now;

    public FakeCatalogLookup Catalog { get; } = new();

    public FakeSupplierProductRepository Links { get; } = new();

    public FakePurchaseOrderRepository Orders { get; } = new();

    public FakePurchasesUnitOfWork UnitOfWork { get; } = new();

    public FakePurchasesAudit Audit { get; } = new();

    public FakePurchasesCatalogWriter Writer { get; } = new();

    public FakeStartedReceptions Started { get; } = new();

    public FakeSupplierLookup Suppliers { get; } = new();

    public FakeWholesaleCatalog Wholesale { get; } = new();

    public FakePurchasesProductImages Images { get; } = new();

    /// <summary>Sin permisos pedidos, el de <c>purchases.order.manage</c>; sin tenant, el de la prueba.</summary>
    public FakeExecutionContext Context(Guid? tenantId, string[] permissions) =>
        new(tenantId ?? TenantId, permissions.Length == 0 ? [PurchasesPermissions.OrderManage] : permissions);

    /// <summary>El resolutor con sus colaboradores en memoria; el reloj es fijo.</summary>
    public ProductReviewResolver Resolver(FakeExecutionContext context, IPurchasesProductImages? images = null) =>
        new(
            context,
            new FakePurchasesClock(Now),
            new ProductReviewReader(Orders, Catalog),
            Catalog,
            Links,
            UnitOfWork,
            Audit,
            new SupplierProductPreference(Links),
            Orders,
            Started,
            Writer,
            new OwnCodeSuggester(Catalog, Links),
            Suppliers,
            new CreatedProductImageCopier(images ?? Images, Wholesale, NullLogger<CreatedProductImageCopier>.Instance));

    /// <summary>Un origen pendiente del producto, ya en la lista de la consulta.</summary>
    public UnlinkedSource PendingSource(
        PurchasesVariantRef product, string code = "001", int days = 0, bool created = false, decimal cost = 100m, string currency = "COP")
    {
        var source = new UnlinkedSource(
            product.VariantId, Guid.CreateVersion7(), Guid.CreateVersion7(), null, created, Now.AddDays(days), code, "Producto " + code, currency, cost);
        Orders.UnlinkedSources.Add(source);
        return source;
    }
}
