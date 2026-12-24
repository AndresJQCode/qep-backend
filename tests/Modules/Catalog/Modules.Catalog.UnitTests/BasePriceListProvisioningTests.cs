using BuildingBlocks.Application;
using Modules.Catalog.Application;
using Modules.Catalog.Domain;

namespace Modules.Catalog.UnitTests;

/// <summary>
/// Spec 2026-12-18 (maestros por defecto), bloque A: la lista «Lista base» nace sola cuando el espacio de trabajo no tiene
/// ninguna lista de precios, con ajuste 0 % y auditada como alta del sistema.
/// </summary>
public sealed class BasePriceListProvisioningTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid OtherTenantId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    private readonly FakePriceLists _priceLists = new();
    private readonly FakeSeedStore _seeds = new();
    private readonly RecordingUnitOfWork _unitOfWork = new();
    private readonly RecordingAudit _audit = new();

    private BasePriceListProvisioning Provisioning() => new(_priceLists, _seeds, _unitOfWork, _audit, new FixedClock());

    private static PriceList ListOf(Guid tenantId, string name) =>
        PriceList.Create(tenantId, name, 5m, PriceListVisibility.AllActive, [], Now);

    [Fact]
    public async Task CreatesTheBaseListWhenTheTenantHasNone()
    {
        var id = await Provisioning().EnsureBaseListAsync(TenantId, TestContext.Current.CancellationToken);

        var list = Assert.Single(_priceLists.Items);
        Assert.Equal(id, list.Id.Value);
        Assert.Equal(TenantId, list.TenantId);
        Assert.Equal("Lista base", list.Name);
        Assert.Equal(0m, list.AdjustmentPercent);
        Assert.Equal(PriceListVisibility.AllActive, list.Visibility);
        Assert.Empty(list.CategoryIds);
        Assert.Empty(list.Exclusions);
        Assert.True(list.ShowPrices);
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Equal(1, _unitOfWork.Commits);
    }

    [Fact]
    public async Task AuditsTheBaseListAsCreatedBySystem()
    {
        var id = await Provisioning().EnsureBaseListAsync(TenantId, TestContext.Current.CancellationToken);

        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(TenantId, entry.TenantId);
        Assert.Equal(Guid.Empty, entry.ActorId);
        Assert.Equal("catalog.price_list.created", entry.Action);
        Assert.Equal("price_list", entry.ResourceType);
        Assert.Equal(id.ToString(), entry.ResourceId);
        Assert.Equal(
            ["name", "adjustmentPercent", "visibility", "categoryIds", "showPrices", "exclusions"], entry.ChangedFields);
    }

    [Fact]
    public async Task ATenantWithAListOnlyGetsTheMark()
    {
        _priceLists.Items.Add(ListOf(TenantId, "Mayoristas"));

        var id = await Provisioning().EnsureBaseListAsync(TenantId, TestContext.Current.CancellationToken);

        Assert.Null(id);
        Assert.Equal("Mayoristas", Assert.Single(_priceLists.Items).Name);
        Assert.Empty(_audit.Entries);
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Equal(TenantId, Assert.Single(_seeds.Marked));
    }

    [Fact]
    public async Task SeedingOnceCreatesTheBaseListAndMarksTheTenant()
    {
        var id = await Provisioning().SeedBaseListOnceAsync(TenantId, TestContext.Current.CancellationToken);

        var list = Assert.Single(_priceLists.Items);
        Assert.Equal(id, list.Id.Value);
        Assert.Equal("Lista base", list.Name);
        Assert.Equal(0m, list.AdjustmentPercent);
        Assert.Equal(list.Id.Value.ToString(), Assert.Single(_audit.Entries).ResourceId);
        Assert.Equal(TenantId, Assert.Single(_seeds.Marked));
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Equal(1, _unitOfWork.Commits);
    }

    [Fact]
    public async Task SeedingOnceDoesNotReviveADeletedList()
    {
        _seeds.Marked.Add(TenantId);

        var id = await Provisioning().SeedBaseListOnceAsync(TenantId, TestContext.Current.CancellationToken);

        Assert.Null(id);
        Assert.Empty(_priceLists.Items);
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task SeedingOnceMarksATenantThatAlreadyHasAList()
    {
        _priceLists.Items.Add(ListOf(TenantId, "Mayoristas"));

        var id = await Provisioning().SeedBaseListOnceAsync(TenantId, TestContext.Current.CancellationToken);

        Assert.Null(id);
        Assert.Equal("Mayoristas", Assert.Single(_priceLists.Items).Name);
        Assert.Empty(_audit.Entries);
        Assert.Equal(TenantId, Assert.Single(_seeds.Marked));
    }

    [Fact]
    public async Task TurningOnWholesaleAgainCreatesTheListEvenWhenMarked()
    {
        _seeds.Marked.Add(TenantId);

        var id = await Provisioning().EnsureBaseListAsync(TenantId, TestContext.Current.CancellationToken);

        Assert.NotNull(id);
        Assert.Equal("Lista base", Assert.Single(_priceLists.Items).Name);
        Assert.Single(_audit.Entries);
        Assert.Equal(TenantId, Assert.Single(_seeds.Marked));
    }

    [Fact]
    public async Task ListsOfAnotherTenantDoNotCount()
    {
        _priceLists.Items.Add(ListOf(OtherTenantId, "Mayoristas"));

        var id = await Provisioning().EnsureBaseListAsync(TenantId, TestContext.Current.CancellationToken);

        Assert.NotNull(id);
        Assert.Equal("Lista base", Assert.Single(_priceLists.Items, list => list.TenantId == TenantId).Name);
    }

    private sealed class FakeSeedStore : IBasePriceListSeedStore
    {
        public HashSet<Guid> Marked { get; } = [];

        public Task<bool> IsSeededAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(Marked.Contains(tenantId));

        public Task<IReadOnlySet<Guid>> SeededTenantIdsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<Guid>>(Marked);

        public void Add(Guid tenantId, DateTimeOffset seededAt) => Marked.Add(tenantId);
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }

    private sealed class RecordingUnitOfWork : ICatalogUnitOfWork
    {
        public int Saves { get; private set; }

        public int Commits { get; private set; }

        public Task LockPriceListProvisioningAsync(Guid tenantId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            Saves++;
            return Task.FromResult(1);
        }

        public Task<ICatalogTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
            Task.FromResult<ICatalogTransaction>(new Transaction(this));

        private sealed class Transaction(RecordingUnitOfWork owner) : ICatalogTransaction
        {
            public Task CommitAsync(CancellationToken cancellationToken)
            {
                owner.Commits++;
                return Task.CompletedTask;
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed record AuditEntry(
        Guid TenantId,
        Guid ActorId,
        string Action,
        string ResourceType,
        string ResourceId,
        IReadOnlyCollection<string> ChangedFields);

    private sealed class RecordingAudit : ICatalogAuditPublisher
    {
        public List<AuditEntry> Entries { get; } = [];

        public void Publish(
            Guid tenantId, Guid actorId, string action, string resourceId, string outcome, DateTimeOffset occurredAt) =>
            throw new NotSupportedException();

        public void PublishResource(
            Guid tenantId,
            Guid actorId,
            string action,
            string resourceType,
            string resourceId,
            IReadOnlyCollection<string> changedFields,
            DateTimeOffset occurredAt) =>
            Entries.Add(new AuditEntry(tenantId, actorId, action, resourceType, resourceId, changedFields));
    }

    private sealed class FakePriceLists : IPriceListRepository
    {
        public List<PriceList> Items { get; } = [];

        public Task<IReadOnlyList<PriceList>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PriceList>>([.. Items.Where(list => list.TenantId == tenantId)]);

        public void Add(PriceList list) => Items.Add(list);

        public Task<PriceList?> GetAsync(Guid tenantId, PriceListId id, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> NameExistsAsync(
            Guid tenantId, string name, PriceListId? except, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Remove(PriceList list) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<PriceListId, int>> CountOverridesAsync(
            Guid tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<(IReadOnlyList<PriceListOverrideRow> Items, int Total)> PageOverridesAsync(
            Guid tenantId, PriceListId id, string? search, int page, int pageSize, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<PriceListOverride>> FindOverridesForUpdateAsync(
            Guid tenantId, PriceListId id, IReadOnlyCollection<VariantId> variantIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<(Guid VariantId, string Currency), decimal>> FindOverrideAmountsAsync(
            Guid tenantId, PriceListId id, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, PriceListVariantRef>> FindVariantsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void AddOverride(PriceListOverride item) => throw new NotSupportedException();

        public void RemoveOverride(PriceListOverride item) => throw new NotSupportedException();

        public Task<IReadOnlyList<ChannelPriceList>> ListChannelsAsync(Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void AddChannel(ChannelPriceList assignment) => throw new NotSupportedException();

        public void RemoveChannel(ChannelPriceList assignment) => throw new NotSupportedException();
    }
}
