using Modules.Purchases.Application;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Tarjeta 619, CA-1: qué producto propio hay que revisar. Entra el que tiene al menos un origen sin vínculo que se emparejó por
/// código (ninguna línea de ese origen lo creó); no entra el que creó su único origen, el que ya tiene vínculo ni el que se borró.
/// Un vínculo huérfano (su variante propia ya no existe) cuenta como sin vínculo.
/// </summary>
public sealed class ProductReviewReaderTests
{
    private static readonly Guid TenantId = PurchaseOrderTestData.TenantId;
    private static readonly DateTimeOffset Now = PurchaseOrderTestData.Now;

    private readonly FakeCatalogLookup _catalog = new();
    private readonly FakePurchaseOrderRepository _orders = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ProductReviewReader Reader() => new(_orders, _catalog);

    private UnlinkedSource Source(
        Guid variantId,
        Guid supplierId,
        bool created,
        Guid? linkVariantId = null,
        int days = 0,
        string code = "001",
        string name = "Guante nitrilo") =>
        Add(new UnlinkedSource(
            variantId, supplierId, Guid.CreateVersion7(), linkVariantId, created, Now.AddDays(days), code, name, "COP", 100m));

    private UnlinkedSource Add(UnlinkedSource source)
    {
        _orders.UnlinkedSources.Add(source);
        return source;
    }

    [Fact]
    public async Task AProductBoughtFromTwoWholesalersIsReviewedWithBothSources()
    {
        var product = _catalog.Add("001", "Guante nitrilo M", 0m);
        var creator = Guid.CreateVersion7();
        var matched = Guid.CreateVersion7();
        // El que lo creó compró después: aun así va de primero. El emparejado por código es el que lo hace entrar.
        var created = Source(product.VariantId, creator, created: true, days: 5);
        var byCode = Source(product.VariantId, matched, created: false, days: 1);

        var reviews = await Reader().ListAsync(TenantId, Ct);

        var review = Assert.Single(reviews);
        Assert.Equal(product.VariantId, review.Product.VariantId);
        Assert.Equal(
            [created.SupplierVariantId, byCode.SupplierVariantId],
            review.Sources.Select(source => source.SupplierVariantId).ToArray());
    }

    [Fact]
    public async Task AProductThatAlreadyExistedIsReviewedWithASingleWholesaler()
    {
        var product = _catalog.Add("001", "Guante nitrilo M", 0m);
        var source = Source(product.VariantId, Guid.CreateVersion7(), created: false);

        var review = Assert.Single(await Reader().ListAsync(TenantId, Ct));

        var only = Assert.Single(review.Sources);
        Assert.Equal((source.SupplierId, source.SupplierVariantId, "001", "Guante nitrilo"), (only.SupplierId, only.SupplierVariantId, only.Code, only.Name));
    }

    // Una compra posterior del mismo origen que no lo creó no cambia quién lo creó: CreatedInCatalog ya viene agrupado.
    [Fact]
    public async Task AProductCreatedByItsOnlySourceIsNotReviewed()
    {
        var product = _catalog.Add("001", "Guante nitrilo M", 0m);
        Source(product.VariantId, Guid.CreateVersion7(), created: true);

        Assert.Empty(await Reader().ListAsync(TenantId, Ct));
        Assert.Null(await Reader().FindAsync(TenantId, product.VariantId, Ct));
    }

    [Fact]
    public async Task ALinkedSourceIsNotShownAndAnOrphanLinkCountsAsUnlinked()
    {
        var product = _catalog.Add("001", "Guante nitrilo M", 0m);
        var other = _catalog.Add("002", "Guante nitrilo S", 0m);
        var alone = _catalog.Add("003", "Guante vinilo", 0m);
        var linkedElsewhere = Source(product.VariantId, Guid.CreateVersion7(), created: false, linkVariantId: other.VariantId);
        var orphan = Source(product.VariantId, Guid.CreateVersion7(), created: false, linkVariantId: Guid.CreateVersion7());
        // Un producto cuyo único origen ya tiene un vínculo vivo hacia otro no se revisa.
        Source(alone.VariantId, Guid.CreateVersion7(), created: false, linkVariantId: other.VariantId);

        var review = Assert.Single(await Reader().ListAsync(TenantId, Ct));

        Assert.Equal(product.VariantId, review.Product.VariantId);
        var shown = Assert.Single(review.Sources);
        Assert.Equal(orphan.SupplierVariantId, shown.SupplierVariantId);
        Assert.NotEqual(linkedElsewhere.SupplierVariantId, shown.SupplierVariantId);
    }

    [Fact]
    public async Task ADeletedProductIsNotReviewed()
    {
        Source(Guid.CreateVersion7(), Guid.CreateVersion7(), created: false);

        Assert.Empty(await Reader().ListAsync(TenantId, Ct));
    }

    [Fact]
    public async Task TheListIsOrderedByNameCodeAndIdAndFindReadsOneProduct()
    {
        var zeta = _catalog.Add("010", "Zeta", 0m);
        var beta = _catalog.Add("020", "Beta", 0m);
        var alpha = _catalog.Add("030", "Alpha", 0m);
        foreach (var product in new[] { zeta, beta, alpha })
        {
            Source(product.VariantId, Guid.CreateVersion7(), created: false);
        }

        var reviews = await Reader().ListAsync(TenantId, Ct);

        Assert.Equal(["Alpha", "Beta", "Zeta"], reviews.Select(review => review.Product.Name).ToArray());
        var found = await Reader().FindAsync(TenantId, beta.VariantId, Ct);
        Assert.Equal(beta.VariantId, found!.Product.VariantId);
        Assert.Equal(beta.VariantId, Assert.Single(_orders.UnlinkedSourceRequests.TakeLast(1)));
    }
}
