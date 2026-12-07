using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Realtime;

/// <summary>Spec 2026-11-28 §4.3: la decisión del tópico de una bodega, sin hub ni base.</summary>
public sealed class WmsRealtimeAccessTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Member = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Warehouse = Guid.Parse("88888888-8888-8888-8888-888888888888");

    private static WmsRealtimeAccess Access(bool moduleOn = true, bool canRead = true, bool warehouseExists = true, bool tenantRow = true) =>
        new(new FakeModules(moduleOn, tenantRow), new FakeDirectory(canRead), new FakeWarehouses(warehouseExists));

    [Fact]
    public async Task AMemberWithTheModuleThePermissionAndTheWarehouseMaySubscribe() =>
        Assert.True(await Access().CanSubscribeAsync(Tenant, Member, WmsRealtimeTopics.WarehouseOf(Warehouse), TestContext.Current.CancellationToken));

    [Fact]
    public async Task WithoutTheWmsModuleItIsForbidden() =>
        Assert.False(await Access(moduleOn: false).CanSubscribeAsync(Tenant, Member, WmsRealtimeTopics.WarehouseOf(Warehouse), TestContext.Current.CancellationToken));

    [Fact]
    public async Task ATenantWithoutARowCannotBeDeniedByModule() =>
        Assert.True(await Access(moduleOn: false, tenantRow: false).CanSubscribeAsync(
            Tenant, Member, WmsRealtimeTopics.WarehouseOf(Warehouse), TestContext.Current.CancellationToken));

    [Fact]
    public async Task WithoutDocumentReadItIsForbidden() =>
        Assert.False(await Access(canRead: false).CanSubscribeAsync(Tenant, Member, WmsRealtimeTopics.WarehouseOf(Warehouse), TestContext.Current.CancellationToken));

    [Fact]
    public async Task AWarehouseOfAnotherTenantIsTheSameAsOneThatDoesNotExist() =>
        Assert.False(await Access(warehouseExists: false).CanSubscribeAsync(Tenant, Member, WmsRealtimeTopics.WarehouseOf(Warehouse), TestContext.Current.CancellationToken));

    [Theory]
    [InlineData("wms")]
    [InlineData("wms:warehouse")]
    [InlineData("wms:warehouse:")]
    [InlineData("wms:warehouse:not-a-guid")]
    [InlineData("wms:warehouse:88888888-8888-8888-8888-888888888888:extra")]
    [InlineData("wms:warehouse:{88888888-8888-8888-8888-888888888888}")]
    [InlineData("wms:warehouse:88888888888888888888888888888888")]
    [InlineData("wms:tasks:88888888-8888-8888-8888-888888888888")]
    [InlineData("support:warehouse:88888888-8888-8888-8888-888888888888")]
    public async Task AMalformedTopicIsForbidden(string topic) =>
        Assert.False(await Access().CanSubscribeAsync(Tenant, Member, topic, TestContext.Current.CancellationToken));

    [Fact]
    public async Task OnlyTheCanonicalSpellingOfTheGuidIsAccepted() =>
        Assert.False(await Access().CanSubscribeAsync(
            Tenant, Member, "wms:warehouse:" + Warehouse.ToString("D").ToUpperInvariant().Replace('8', 'A'), TestContext.Current.CancellationToken));

    [Fact]
    public void TheTopicOfAWarehouseRoundTrips()
    {
        var topic = WmsRealtimeTopics.WarehouseOf(Warehouse);

        Assert.Equal($"wms:warehouse:{Warehouse}", topic);
        Assert.True(WmsRealtimeTopics.TryParseWarehouse(topic, out var parsed));
        Assert.Equal(Warehouse, parsed);
    }

    private sealed class FakeModules(bool moduleOn, bool tenantRow) : ITenantModules
    {
        public Task<TenantModuleSet?> FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<TenantModuleSet?>(
                tenantRow ? TenantModuleSet.FromStored(moduleOn ? [TenantModuleKeys.Catalog, TenantModuleKeys.Wms] : [TenantModuleKeys.Catalog]) : null);
    }

    private sealed class FakeDirectory(bool canRead) : IWmsMemberDirectory
    {
        public Task<IReadOnlyDictionary<Guid, string>> FindNamesAsync(Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<bool> CanPerformAsync(Guid tenantId, Guid memberId, string permission, CancellationToken ct) =>
            Task.FromResult(canRead && permission == WmsPermissions.DocumentRead);

        public Task<IReadOnlySet<Guid>> FindActiveAsync(Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListWithPermissionAsync(Guid tenantId, string permission, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class FakeWarehouses(bool exists) : IWarehouseRepository
    {
        public Task<bool> ExistsAsync(Guid tenantId, WarehouseId id, CancellationToken ct) => Task.FromResult(exists);

        public void Add(Warehouse warehouse) => throw new NotSupportedException();

        public Task<Warehouse?> GetAsync(Guid tenantId, WarehouseId id, CancellationToken ct) => throw new NotSupportedException();

        public Task<Warehouse?> FindPrincipalAsync(Guid tenantId, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<Warehouse>> ListAsync(Guid tenantId, bool includeInactive, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<Location?> GetLocationAsync(Guid tenantId, LocationId id, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<LocationId, string>> FindLocationCodesAsync(
            Guid tenantId, IReadOnlyCollection<LocationId> ids, CancellationToken ct) => throw new NotSupportedException();

        public Task<Location?> GetVirtualLocationAsync(Guid tenantId, WarehouseId warehouseId, LocationRole role, CancellationToken ct) =>
            throw new NotSupportedException();

        public void RemoveLocation(Location location) => throw new NotSupportedException();

        public Task<Location?> FindLocationByCodeAsync(Guid tenantId, WarehouseId warehouseId, string code, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
