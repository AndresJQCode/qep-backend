using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Realtime;

/// <summary>Spec 2026-11-30 §7.4: el tópico del tablero de operarios, <c>wms:operators:{warehouseId}</c>. Pide <c>wms.task.manage</c> (el
/// estado de los compañeros es dato del supervisor), el módulo y una bodega del tenant; sólo la forma canónica del Guid.</summary>
public sealed class OperatorsTopicAccessTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Member = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Warehouse = Guid.Parse("88888888-8888-8888-8888-888888888888");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WmsRealtimeAccess Access(string[] permissions, bool moduleOn = true, bool warehouseExists = true) =>
        new(new FakeModules(moduleOn), new FakeDirectory(permissions), new FakeWarehouses(warehouseExists));

    [Fact]
    public void TheTopicOfTheOperatorsBoardRoundTrips()
    {
        var topic = WmsRealtimeTopics.OperatorsOf(Warehouse);

        Assert.Equal($"wms:operators:{Warehouse}", topic);
        Assert.True(WmsRealtimeTopics.TryParseOperators(topic, out var parsed));
        Assert.Equal(Warehouse, parsed);
        Assert.False(WmsRealtimeTopics.TryParseWarehouse(topic, out _));
    }

    [Fact]
    public async Task OperatorsTopicNeedsTaskManage()
    {
        var topic = WmsRealtimeTopics.OperatorsOf(Warehouse);

        Assert.True(await Access([WmsPermissions.TaskManage]).CanSubscribeAsync(Tenant, Member, topic, Ct));
        Assert.False(await Access([WmsPermissions.DocumentRead]).CanSubscribeAsync(Tenant, Member, topic, Ct));
    }

    [Fact]
    public async Task TheWarehouseTopicStillOnlyNeedsDocumentRead()
    {
        var topic = WmsRealtimeTopics.WarehouseOf(Warehouse);

        Assert.True(await Access([WmsPermissions.DocumentRead]).CanSubscribeAsync(Tenant, Member, topic, Ct));
        Assert.False(await Access([WmsPermissions.TaskManage]).CanSubscribeAsync(Tenant, Member, topic, Ct));
    }

    [Fact]
    public async Task OperatorsTopicOfAnotherTenantIsForbidden() =>
        Assert.False(await Access([WmsPermissions.TaskManage], warehouseExists: false)
            .CanSubscribeAsync(Tenant, Member, WmsRealtimeTopics.OperatorsOf(Warehouse), Ct));

    [Fact]
    public async Task WithoutTheModuleTheOperatorsTopicIsForbidden() =>
        Assert.False(await Access([WmsPermissions.TaskManage], moduleOn: false)
            .CanSubscribeAsync(Tenant, Member, WmsRealtimeTopics.OperatorsOf(Warehouse), Ct));

    [Theory]
    [InlineData("wms:operators")]
    [InlineData("wms:operators:")]
    [InlineData("wms:operators:not-a-guid")]
    [InlineData("wms:operators:88888888-8888-8888-8888-888888888888:extra")]
    [InlineData("wms:operators:{88888888-8888-8888-8888-888888888888}")]
    [InlineData("wms:operators:88888888888888888888888888888888")]
    [InlineData("wms:operators:AAAAAAAA-8888-8888-8888-888888888888")]
    public async Task AMalformedOperatorsTopicIsForbidden(string topic) =>
        Assert.False(await Access([WmsPermissions.TaskManage]).CanSubscribeAsync(Tenant, Member, topic, Ct));

    private sealed class FakeModules(bool moduleOn) : ITenantModules
    {
        public Task<TenantModuleSet?> FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<TenantModuleSet?>(
                TenantModuleSet.FromStored(moduleOn ? [TenantModuleKeys.Catalog, TenantModuleKeys.Wms] : [TenantModuleKeys.Catalog]));
    }

    private sealed class FakeDirectory(string[] permissions) : IWmsMemberDirectory
    {
        public Task<IReadOnlyDictionary<Guid, string>> FindNamesAsync(Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<bool> CanPerformAsync(Guid tenantId, Guid memberId, string permission, CancellationToken ct) =>
            Task.FromResult(permissions.Contains(permission));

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
