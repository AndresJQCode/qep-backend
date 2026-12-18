using BuildingBlocks.Domain.Catalog;
using Modules.Catalog.Application;
using Modules.Catalog.Domain;

namespace Modules.Catalog.UnitTests;

// Doble a mano del repositorio de productos, compartido por las pruebas de handlers y del escritor externo; sin librería de mocking, como el resto del
// repositorio. Lo que esas pruebas no usan lanza.
internal sealed class FakeProductRepository : IProductRepository
{
    private readonly List<Product> _seeded = [];

    public List<Product> Added { get; } = [];

    public List<Product> Removed { get; } = [];

    public void Seed(Product product) => _seeded.Add(product);

    public Task<Product?> FindVariantByCodeAsync(Guid tenantId, string code, CancellationToken cancellationToken) =>
        Task.FromResult(_seeded.Concat(Added).FirstOrDefault(product => product.TenantId == tenantId
            && product.Variants.Any(variant => string.Equals(variant.Code, code, StringComparison.Ordinal))));

    public Task<IReadOnlySet<string>> FindExistingCodesAsync(
        Guid tenantId, IReadOnlyCollection<string> codes, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<string>>(_seeded.Concat(Added)
            .Where(product => product.TenantId == tenantId)
            .SelectMany(product => product.Variants)
            .Select(variant => variant.Code)
            .Where(codes.Contains)
            .ToHashSet(StringComparer.Ordinal));

    // Los códigos de barras que ya tienen las variantes del tenant, como la consulta de la base.
    public Task<IReadOnlySet<string>> FindExistingBarcodesAsync(
        Guid tenantId, IReadOnlyCollection<string> barcodes, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<string>>(_seeded.Concat(Added)
            .Where(product => product.TenantId == tenantId)
            .SelectMany(product => product.Variants)
            .Select(variant => variant.Barcode)
            .OfType<string>()
            .Where(barcodes.Contains)
            .ToHashSet(StringComparer.Ordinal));

    // Los productos de las variantes con esos códigos, cada uno con todas las suyas (la importación de productos).
    public Task<IReadOnlyList<Product>> FindByVariantCodesForUpdateAsync(
        Guid tenantId, IReadOnlyCollection<string> codes, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Product>>(_seeded.Concat(Added)
            .Where(product => product.TenantId == tenantId && product.Variants.Any(variant => codes.Contains(variant.Code)))
            .ToArray());

    public Task<Product?> FindAsync(Guid tenantId, ProductId productId, CancellationToken cancellationToken) =>
        Task.FromResult(_seeded.Concat(Added).FirstOrDefault(product => product.TenantId == tenantId && product.Id == productId));

    public void Add(Product product) => Added.Add(product);

    public Task<Product?> FindVariantByBarcodeAsync(Guid tenantId, string barcode, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<Product>> FindVariantsByIdsAsync(
        Guid tenantId, IReadOnlyCollection<VariantId> variantIds, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<(IReadOnlyList<Product> Items, int Total)> SearchAsync(
        Guid tenantId, string? search, string? name, string? code, bool? isActive, IReadOnlyCollection<Guid>? categoryIds, int page, int pageSize,
        CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<(IReadOnlyList<Product> Items, int Total)> SearchForSaleAsync(
        Guid tenantId, string? search, IReadOnlyCollection<Guid>? categoryIds, int page, int pageSize, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<(IReadOnlyList<Product> Items, int Total)> SearchActiveFilteredAsync(
        Guid tenantId, string? search, string? pricedInCurrency, IReadOnlyCollection<Guid>? categoryIds,
        IReadOnlyCollection<Guid>? excludedCategoryIds, IReadOnlyCollection<Guid>? excludedProductIds, bool orderByName, int page,
        int pageSize, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<ProductBasics>> FindBasicsByIdsAsync(
        Guid tenantId, IReadOnlyCollection<ProductId> productIds, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<Product>> ListForExportAsync(
        Guid tenantId, string? search, string? name, string? code, bool? isActive, ProductKind? kind, int skip, int take,
        CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<Product>> FindVariantsByIdsForUpdateAsync(
        Guid tenantId, IReadOnlyCollection<VariantId> variantIds, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<SellableVariantSummary>> ListActiveVariantsAsync(
        Guid tenantId, IReadOnlyCollection<ProductId> productIds, bool includeCosts, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<(IReadOnlyList<ProductSummary> Items, int Total)> SearchSummariesAsync(
        Guid tenantId,
        string? search,
        string? name,
        string? code,
        bool? isActive,
        bool? visibleInStore,
        BuildingBlocks.Domain.Catalog.ProductKind? kind,
        IReadOnlyCollection<Guid>? categoryIds,
        int page,
        int pageSize,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<Product>> FindManyForUpdateAsync(
        Guid tenantId, IReadOnlyCollection<ProductId> productIds, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<(IReadOnlyList<Product> Items, int Total)> SearchStoreVisibleAsync(
        Guid tenantId, string currency, string? search, IReadOnlyCollection<Guid>? categoryIds, int page, int pageSize,
        CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyDictionary<ProductCategoryId, int>> CountStoreVisibleByCategoryAsync(
        Guid tenantId, string currency, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<Product?> FindStoreVisibleAsync(
        Guid tenantId, ProductId id, string currency, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<Product>> FindStoreVisibleVariantsAsync(
        Guid tenantId, string currency, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public void Remove(Product product) => Removed.Add(product);

    // El escritor externo anota el historial en toda actualización; la importación de productos sí lo afirma.
    public List<ProductPriceChange> PriceChanges { get; } = [];

    public void AddPriceChanges(IReadOnlyList<ProductPriceChange> changes) => PriceChanges.AddRange(changes);

    public Task<bool> AnyWithTaxRateAsync(Guid tenantId, TaxRateId taxRateId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<int> CountActiveAsync(Guid tenantId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}
