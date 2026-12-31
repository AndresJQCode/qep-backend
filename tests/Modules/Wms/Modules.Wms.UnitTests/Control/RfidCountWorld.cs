using BuildingBlocks.Domain.Catalog;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Control;

internal static class RfidCountWorldProfiles
{
    public static VariantLogisticsProfile Serial(Guid variantId) =>
        VariantLogisticsProfile.Create(
            RfidCountWorld.Tenant,
            variantId,
            variantId,
            new ProfileChanges(
                UomCode.Parse("UND"), 0, TrackingPolicy.Serial, false, null, null, null, null, null, null, null, []),
            RfidCountWorld.Now);
}

/// <summary>Los dobles en memoria de lo que lee un conteo por RFID: etiquetas RFID, saldos, perfiles y Catalog.</summary>
internal sealed class RfidCountWorld : IRfidTagRepository, IStockReadQueries, IVariantProfileRepository, IWmsCatalogReader
{
    public static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    public static readonly Guid Owner = Guid.Parse("01900000-0000-7000-8000-0000000000c1");
    public static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    public Guid Bin { get; } = Guid.CreateVersion7();

    public List<RfidTag> Tags { get; } = [];

    public List<StockOnHand> Balances { get; } = [];

    public List<VariantLogisticsProfile> Profiles { get; } = [];

    public List<WmsVariantSnapshot> Variants { get; } = [];

    /// <summary>Los ids que se le han pedido a Catalog, por consulta: es el borde que la lectura no puede repetir.</summary>
    public List<IReadOnlyCollection<Guid>> CatalogRequests { get; } = [];

    public RfidCountReader Reader() => new(this, this, this, this);

    public Guid Variant(string productName, string variantName = "Única", string code = "C", SalesUnit unit = SalesUnit.Unit)
    {
        var id = Guid.CreateVersion7();
        Variants.Add(new WmsVariantSnapshot(id, id, productName, variantName, code, null, [], IsActive: true, SalesUnit: unit));
        return id;
    }

    public void Tag(string epc, Guid variantId) =>
        Tags.Add(RfidTag.Create(Guid.CreateVersion7(), Tenant, epc, variantId, Guid.CreateVersion7(), Now));

    public void Stock(Guid variantId, decimal onHand) =>
        Balances.Add(new StockOnHand(new StockKey(Owner, Bin, variantId, null, StockStatus.Available), onHand));

    public Task<IReadOnlyList<RfidTag>> ListAsync(Guid tenantId, IReadOnlyCollection<string> epcs, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RfidTag>>([.. Tags.Where(tag => tag.TenantId == tenantId && epcs.Contains(tag.Epc))]);

    public Task<IReadOnlySet<Guid>> FindTaggedVariantsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken ct) =>
        Task.FromResult<IReadOnlySet<Guid>>(
            Tags.Where(tag => tag.TenantId == tenantId && variantIds.Contains(tag.VariantId))
                .Select(tag => tag.VariantId)
                .ToHashSet());

    public Task<IReadOnlyList<StockOnHand>> ListByLocationsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> locationIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<StockOnHand>>([.. Balances.Where(balance => locationIds.Contains(balance.Key.LocationId))]);

    public Task<IReadOnlyList<VariantLogisticsProfile>> ListAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<VariantLogisticsProfile>>(
            [.. Profiles.Where(profile => profile.TenantId == tenantId && variantIds.Contains(profile.VariantId))]);

    public Task<IReadOnlyList<WmsVariantSnapshot>> GetVariantsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken ct)
    {
        CatalogRequests.Add([.. variantIds]);
        return Task.FromResult<IReadOnlyList<WmsVariantSnapshot>>(
            [.. Variants.Where(variant => variantIds.Contains(variant.VariantId))]);
    }

    public Task<IReadOnlyList<RfidTag>> ListForUpdateAsync(Guid tenantId, IReadOnlyCollection<string> epcs, CancellationToken ct) =>
        throw new NotSupportedException();

    public void AddRange(IEnumerable<RfidTag> tags) => throw new NotSupportedException();

    public void Add(VariantLogisticsProfile profile) => throw new NotSupportedException();

    public Task<VariantLogisticsProfile?> FindAsync(Guid tenantId, Guid variantId, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<VariantLogisticsProfile> GetOrCreateDefaultAsync(Guid tenantId, Guid variantId, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<WmsVariantPage> SearchVariantsAsync(
        Guid tenantId, string? search, bool activeOnly, IReadOnlyCollection<Guid>? onlyVariantIds, int page, int pageSize,
        CancellationToken ct) => throw new NotSupportedException();

    public Task<IReadOnlyList<WmsVariantSnapshot>> FindVariantsByCodesAsync(
        Guid tenantId, IReadOnlyCollection<string> codes, CancellationToken ct) => throw new NotSupportedException();

    public Task<StockSearchResult> SearchAsync(StockFilter filter, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<StockSummaryRow> SummarizeAsync(
        Guid tenantId, Guid? warehouseId, Guid? ownerId, Guid? variantId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<MovementSearchResult> ListMovementsAsync(MovementFilter filter, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<decimal> FindOnHandAsync(Guid tenantId, StockKey key, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<decimal> FindUnreservedAsync(Guid tenantId, StockKey key, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task LockBalancesAsync(Guid tenantId, IReadOnlyCollection<StockKey> keys, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlySet<(Guid VariantId, Guid LocationId, Guid? LotId)>> FindNonZeroBalanceKeysAsync(
        Guid tenantId, Guid ownerId, IReadOnlyCollection<Guid> variantIds, IReadOnlyCollection<Guid> locationIds,
        CancellationToken cancellationToken) => throw new NotSupportedException();
}
