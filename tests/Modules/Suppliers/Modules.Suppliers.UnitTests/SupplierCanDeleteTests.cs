using BuildingBlocks.Application;
using Modules.Suppliers.Application;
using Modules.Suppliers.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Suppliers.UnitTests;

/// <summary>
/// Spec 2026-12-08: <c>canDelete</c> del detalle coincide con lo que haría el <c>DELETE</c>: sólo un proveedor sin vínculo con
/// un mayorista y sin órdenes de compra.
/// </summary>
public sealed class SupplierCanDeleteTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public async Task DetailSaysCanDeleteOnlyWhenTheDeleteWouldPass(bool linked, bool hasOrders, bool expected)
    {
        var data = new SupplierWriteData(
            "Proveedor", null, "PASAPORTE", "123456", "US", null, "Miami", null, null, null, 0, null, null, [], []);
        var supplier = linked
            ? Supplier.CreateLinked(Tenant, Guid.CreateVersion7(), data, new NoPhones(), Now)
            : Supplier.Create(Tenant, data, new NoPhones(), Now);
        var orders = new FakeOrders(hasOrders);

        var detail = await new GetSupplierHandler(
                new FakeRepository(supplier), new NoGeography(), new Context(), new Directory(), new NoRelationships(), orders)
            .HandleAsync(new GetSupplierQuery(Tenant, supplier.Id.Value), TestContext.Current.CancellationToken);

        Assert.Equal(expected, detail.CanDelete);
        // Vinculado no se puede de todas formas: no cuesta una consulta.
        Assert.Equal(linked ? 0 : 1, orders.Asked);
    }

    private sealed class FakeOrders(bool any) : ISupplierPurchaseOrders
    {
        public int Asked { get; private set; }

        public Task<bool> AnyAsync(Guid tenantId, Guid supplierId, CancellationToken cancellationToken)
        {
            Asked++;
            return Task.FromResult(any);
        }
    }

    private sealed class FakeRepository(Supplier stored) : ISupplierRepository
    {
        public Task<IReadOnlyList<Guid>> ListTenantsLinkedToAsync(Guid linkedTenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Supplier?> GetAsync(Guid tenantId, SupplierId supplierId, CancellationToken cancellationToken) =>
            Task.FromResult<Supplier?>(stored);

        public void Add(Supplier supplier) => throw new NotSupportedException();

        public void Remove(Supplier supplier) => throw new NotSupportedException();

        public Task<Supplier?> FindByLinkedTenantAsync(Guid tenantId, Guid linkedTenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Supplier?> FindByIdentificationAsync(
            Guid tenantId, IdentificationType type, string number, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<(IReadOnlyList<Supplier> Items, int Total)> SearchAsync(
            Guid tenantId, string? search, SupplierStatusFilter? status, string? category, int page, int pageSize,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<string>> ListCategoriesAsync(Guid tenantId, int take, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Supplier>> ListForExportAsync(
            Guid tenantId, string? search, SupplierStatusFilter? status, string? category, int skip, int take,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class NoRelationships : ISupplierRelationshipLookup
    {
        public Task<IReadOnlyDictionary<Guid, string>> FindStatusesAsync(
            Guid tenantId, IReadOnlyCollection<Guid> wholesalerTenantIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
    }

    private sealed class NoGeography : ISupplierGeographyLookup
    {
        public Task<SupplierCityRef?> FindCityAsync(Guid cityId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, SupplierRegionRef>> FindRegionsAsync(
            IReadOnlyCollection<Guid> regionIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, SupplierCityRef>> FindCitiesAsync(
            IReadOnlyCollection<Guid> cityIds, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Directory : ITenantDirectory
    {
        public Task<string?> GetDisplayNameAsync(TenantId tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<string?>("Mayorista Central");

        public Task<string?> GetSlugAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string?> GetTimeZoneAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string?> GetDefaultCurrencyAsync(TenantId tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Guid?> GetLogoFileIdAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TenantStatus?> GetStatusAsync(TenantId tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<TenantRegionalSettings?> GetRegionalSettingsAsync(TenantId tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class Context : IExecutionContext
    {
        public Guid SubjectId => Guid.Parse("01900000-0000-7000-8000-000000000002");

        public TenantId TenantId => new(Tenant);

        public bool HasPermission(string permission) => permission == SuppliersPermissions.Read;
    }

    private sealed class NoPhones : ISupplierPhoneNormalizer
    {
        public string? ToE164(string? phone, string? country) => null;
    }
}
