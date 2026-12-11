using BuildingBlocks.Application;
using BuildingBlocks.Domain.Catalog;
using Modules.Catalog.Application;
using Modules.Catalog.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Catalog.UnitTests;

/// <summary>
/// Spec 2026-12-11: borrar un producto con alguna variante usada por WMS responde 409 <c>catalog.product.in_use</c> y no escribe
/// nada; el uso en cotizaciones, pedidos y POS no bloquea (D-5 del spec 2026-11-08), así que sin uso de WMS el borrado sigue igual.
/// </summary>
public sealed class DeleteProductHandlerTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ActorId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    private readonly DeleteProductRepository _products = new();
    private readonly RecordingCleanup _cleanup = new();
    private readonly RecordingImages _images = new();
    private readonly RecordingUnitOfWork _unitOfWork = new();
    private readonly RecordingAudit _audit = new();
    private readonly ScriptedWmsChecker _wms;

    public DeleteProductHandlerTests() => _wms = new ScriptedWmsChecker(_unitOfWork);

    private DeleteProductHandler Handler(bool permitted = true) =>
        new(_products, _cleanup, _wms, _images, _unitOfWork, _audit, new Context(permitted), new FixedClock());

    private static ProductPricing Priced() =>
        new() { Prices = new Dictionary<string, decimal> { ["COP"] = 1_000m } };

    // Dos variantes: la del producto (id del producto) y una segunda, activa o no.
    private Product SeededProduct(bool secondVariantActive = true)
    {
        var product = Product.Create(
            ProductId.New(),
            TenantId,
            "Vela",
            ProductDetails.Empty,
            new ProductVariantInput { Code = "V-1", Pricing = Priced() },
            [Guid.CreateVersion7()],
            Now);
        product.Update(
            "Vela",
            ProductDetails.Empty,
            [Guid.CreateVersion7()],
            [
                new ProductVariantInput
                {
                    Id = product.Id.Value, Code = "V-1", OptionValueIds = [Guid.CreateVersion7()], Pricing = Priced(),
                },
                new ProductVariantInput
                {
                    Code = "V-2", OptionValueIds = [Guid.CreateVersion7()], Pricing = Priced(), IsActive = secondVariantActive,
                },
            ],
            [],
            Now.AddMinutes(1));
        _products.Seed(product);
        return product;
    }

    private static DeleteProductCommand Delete(Product product, long? version = null) =>
        new(TenantId, product.Id.Value, version ?? product.Version);

    [Fact]
    public async Task AProductWithAVariantUsedByWmsIsRejectedWithProductInUseAndNothingIsWritten()
    {
        var product = SeededProduct();
        _wms.Used.Add(product.Variants[1].Id.Value);

        var error = await Assert.ThrowsAsync<ResourceConflictException>(() =>
            Handler().HandleAsync(Delete(product), CancellationToken.None));

        Assert.Equal("catalog.product.in_use", error.Code);
        Assert.Equal(0, _cleanup.Calls);
        Assert.Empty(_products.Removed);
        Assert.Empty(_images.Published);
        Assert.Empty(_audit.Actions);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Equal(0, _unitOfWork.Commits);
    }

    [Fact]
    public async Task AnInactiveVariantUsedByWmsAlsoBlocks()
    {
        var product = SeededProduct(secondVariantActive: false);
        var inactive = product.Variants.Single(variant => !variant.IsActive);
        _wms.Used.Add(inactive.Id.Value);

        var error = await Assert.ThrowsAsync<ResourceConflictException>(() =>
            Handler().HandleAsync(Delete(product), CancellationToken.None));

        Assert.Equal("catalog.product.in_use", error.Code);
        Assert.Empty(_products.Removed);
    }

    [Fact]
    public async Task TheWmsCheckReceivesEveryVariantInsideTheTransaction()
    {
        var product = SeededProduct(secondVariantActive: false);

        await Handler().HandleAsync(Delete(product), CancellationToken.None);

        Assert.Equal(
            product.Variants.Select(variant => variant.Id.Value).Order(),
            _wms.Received.Order());
        Assert.Equal(2, _wms.Received.Count);
        Assert.True(_wms.TransactionWasOpen);
    }

    [Fact]
    public async Task AProductWithoutWmsUseIsDeleted()
    {
        var product = SeededProduct();

        var result = await Handler().HandleAsync(Delete(product), CancellationToken.None);

        Assert.True(result.Deleted);
        Assert.Equal(
            product.Variants.Select(variant => variant.Id.Value).Order(),
            _cleanup.VariantIds.Order());
        Assert.Same(product, Assert.Single(_products.Removed));
        Assert.Equal(["catalog.product.deleted"], _audit.Actions);
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Equal(1, _unitOfWork.Commits);
    }

    [Fact]
    public async Task AStaleVersionIs412BeforeAskingWms()
    {
        var product = SeededProduct();
        _wms.Used.Add(product.Variants[0].Id.Value);

        await Assert.ThrowsAsync<RequestConcurrencyException>(() =>
            Handler().HandleAsync(Delete(product, product.Version - 1), CancellationToken.None));

        Assert.Equal(0, _wms.Calls);
    }

    [Fact]
    public async Task AnUnknownProductIs404BeforeAskingWms()
    {
        var product = SeededProduct();

        await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            Handler().HandleAsync(new DeleteProductCommand(TenantId, Guid.CreateVersion7(), product.Version), CancellationToken.None));

        Assert.Equal(0, _wms.Calls);
    }

    [Fact]
    public async Task WithoutPermissionIs403BeforeAskingWms()
    {
        var product = SeededProduct();

        await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(permitted: false).HandleAsync(Delete(product), CancellationToken.None));

        Assert.Equal(0, _wms.Calls);
    }

    private sealed class Context(bool permitted) : IExecutionContext
    {
        public Guid SubjectId => ActorId;

        public TenantId TenantId => new(DeleteProductHandlerTests.TenantId);

        public bool HasPermission(string permission) => permitted && permission == CatalogPermissions.ProductManage;
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => Now.AddHours(1);
    }

    private sealed class RecordingCleanup : IProductDeletionCleanup
    {
        public int Calls { get; private set; }

        public List<Guid> VariantIds { get; } = [];

        public Task ApplyAsync(
            Guid tenantId, IReadOnlyCollection<Guid> variantIds, DateTimeOffset occurredAt, CancellationToken cancellationToken)
        {
            Calls++;
            VariantIds.AddRange(variantIds);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingImages : IProductImageReleasePublisher
    {
        public List<Guid> Published { get; } = [];

        public void Publish(Guid tenantId, IReadOnlyCollection<Guid> fileIds, DateTimeOffset occurredAt) =>
            Published.AddRange(fileIds);
    }

    private sealed class RecordingAudit : ICatalogAuditPublisher
    {
        public List<string> Actions { get; } = [];

        public void Publish(
            Guid tenantId, Guid actorId, string action, string resourceId, string outcome, DateTimeOffset occurredAt) =>
            Actions.Add(action);
    }

    private sealed class RecordingUnitOfWork : ICatalogUnitOfWork
    {
        public bool TransactionOpen { get; private set; }

        public int Saves { get; private set; }

        public int Commits { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            Saves++;
            return Task.FromResult(1);
        }

        public Task<ICatalogTransaction> BeginTransactionAsync(CancellationToken cancellationToken)
        {
            TransactionOpen = true;
            return Task.FromResult<ICatalogTransaction>(new Transaction(this));
        }

        private sealed class Transaction(RecordingUnitOfWork owner) : ICatalogTransaction
        {
            public Task CommitAsync(CancellationToken cancellationToken)
            {
                owner.Commits++;
                return Task.CompletedTask;
            }

            public ValueTask DisposeAsync()
            {
                owner.TransactionOpen = false;
                return ValueTask.CompletedTask;
            }
        }
    }

    // Devuelve los ids que se le guionan; anota qué recibió y si la transacción del handler ya estaba abierta.
    private sealed class ScriptedWmsChecker(RecordingUnitOfWork unitOfWork) : IVariantWmsUsageChecker
    {
        public HashSet<Guid> Used { get; } = [];

        public List<Guid> Received { get; } = [];

        public int Calls { get; private set; }

        public bool TransactionWasOpen { get; private set; }

        public Task<IReadOnlySet<Guid>> FindUsedByWmsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
        {
            Calls++;
            TransactionWasOpen = unitOfWork.TransactionOpen;
            Received.AddRange(variantIds);
            return Task.FromResult<IReadOnlySet<Guid>>(variantIds.Where(Used.Contains).ToHashSet());
        }
    }
}

// Doble a mano del repositorio, sin librería de mocking, como el resto del repositorio. Lo que el borrado no usa lanza.
internal sealed class DeleteProductRepository : IProductRepository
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

    public Task<IReadOnlySet<string>> FindExistingBarcodesAsync(
        Guid tenantId, IReadOnlyCollection<string> barcodes, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));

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

    public void AddPriceChanges(IReadOnlyList<ProductPriceChange> changes) => throw new NotSupportedException();

    public Task<bool> AnyWithTaxRateAsync(Guid tenantId, TaxRateId taxRateId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<int> CountActiveAsync(Guid tenantId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}
