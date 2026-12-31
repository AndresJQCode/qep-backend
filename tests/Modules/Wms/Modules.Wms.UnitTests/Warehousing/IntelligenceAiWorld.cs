using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests;

/// <summary>
/// Los dobles de la IA de la reubicación (spec 2026-12-07 §6.7 y §6.8): un solo mundo con una bitácora, para comprobar el orden entre
/// la autorización, el puerto de IA, las transacciones, el registro y la auditoría.
/// </summary>
internal sealed class IntelligenceAiWorld : IWarehouseAiAnalyst, IIntelligenceAiRequestRepository, IWmsUnitOfWork, IWmsAuditRecorder,
    IExecutionContext, IClock, IMembershipDirectory, IRelocationProposalRepository, IWmsCatalogReader
{
    public const string Recommended =
        """
        {"objective":"LessTravel","scope":"ClassA","maxMoves":5,"rules":{"comfortLevelsOnly":true,"sameAisleOnly":false},"explanation":["Acerca lo que más rota."],"evidence":["f1"]}
        """;

    public static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    public static readonly Guid WarehouseKey = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    public static readonly Guid Member = Guid.Parse("01900000-0000-7000-8000-0000000000b1");

    private readonly List<IntelligenceAiRequest> _added = [];

    public List<string> Log { get; } = [];

    public List<IntelligenceAiRequest> Rows { get; } = [];

    public List<WarehouseAiAsk> Asks { get; } = [];

    public List<(string Action, string ResourceType, string ResourceId, IReadOnlyDictionary<string, string?> Fields)> Audits { get; } = [];

    public List<DateTimeOffset> MemberTimes { get; } = [];

    public WarehouseAiAvailability Availability { get; set; } = new(true, null);

    public WarehouseAiResult Result { get; set; } = Ok(Recommended);

    public Action? DuringAnalyze { get; set; }

    public int OpenTransactions { get; private set; }

    public IntelligenceAiStatus? StatusWhileAnalyzing { get; private set; }

    public int TransactionsWhileAnalyzing { get; private set; }

    public DateTimeOffset UtcNow { get; set; } = RelocationTestData.Now;

    public Guid SubjectId { get; } = Guid.Parse("01900000-0000-7000-8000-000000000002");

    public TenantId TenantId => new(Tenant);

    public bool HasPermission(string permission) => true;

    public IntelligenceAiLimits Limits { get; set; } = new(20, 100);

    public IntelligenceAiRunner Runner() => new(this, this, this, this, this, Limits, this);

    public static WarehouseAiResult Ok(string json) =>
        new(WarehouseAiOutcome.Ok, json, null, null, "anthropic", "claude-curated", 120, 45);

    public static WarehouseAiResult Failed(WarehouseAiOutcome outcome, string? reason = null, TimeSpan? retryAfter = null) =>
        new(outcome, null, reason, retryAfter, "anthropic", "claude-curated", 100, null);

    public Task<WarehouseAiAvailability> DescribeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        Log.Add("describe");
        return Task.FromResult(Availability);
    }

    public Task<WarehouseAiResult> AnalyzeAsync(WarehouseAiAsk ask, CancellationToken cancellationToken)
    {
        Log.Add("analyze");
        Asks.Add(ask);
        StatusWhileAnalyzing = Rows.Count == 0 ? null : Rows[^1].Status;
        TransactionsWhileAnalyzing = OpenTransactions;
        DuringAnalyze?.Invoke();
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Result);
    }

    public void Add(IntelligenceAiRequest request)
    {
        Log.Add("add");
        _added.Add(request);
    }

    public Task<IntelligenceAiRequest?> FindAsync(
        Guid tenantId, Guid warehouseId, Guid id, bool tracked, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Log.Add(tracked ? "find-tracked" : "find");
        return Task.FromResult(Rows.SingleOrDefault(row => row.TenantId == tenantId && row.WarehouseId == warehouseId && row.Id == id));
    }

    public Task<IReadOnlyList<DateTimeOffset>> ListMemberTimesAsync(
        Guid tenantId, Guid memberId, DateTimeOffset since, CancellationToken cancellationToken)
    {
        Log.Add($"times since {UtcNow - since}");
        return Task.FromResult<IReadOnlyList<DateTimeOffset>>([.. MemberTimes.Where(at => at > since)]);
    }

    public Task<IReadOnlyList<IntelligenceAiRequest>> ListAsync(
        Guid tenantId, Guid warehouseId, IntelligenceAiCursor? after, int take, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IAsyncDisposable> BeginTransactionAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Log.Add("begin");
        OpenTransactions++;
        return Task.FromResult<IAsyncDisposable>(new Transaction(this));
    }

    public Task LockAsync(string key, CancellationToken cancellationToken)
    {
        Log.Add($"lock {key}");
        return Task.CompletedTask;
    }

    public Task LockAllAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task LockAllSharedAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Log.Add("save");
        Rows.AddRange(_added);
        _added.Clear();
        return Task.FromResult(1);
    }

    public Task FlushAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> TryLockDocumentAsync(Guid documentId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task LockDocumentAsync(Guid documentId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public void DiscardPendingChanges() => throw new NotSupportedException();

    public void Record(
        Guid tenantId,
        Guid actorId,
        WmsActorType actorType,
        string action,
        string resourceType,
        string resourceId,
        IReadOnlyDictionary<string, string?> changedFields,
        DateTimeOffset occurredAt)
    {
        Log.Add("audit");
        Audits.Add((action, resourceType, resourceId, changedFields));
    }

    public Task<Guid?> FindActiveMembershipIdAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken)
    {
        Log.Add("member");
        return Task.FromResult<Guid?>(Member);
    }

    public Task<IReadOnlyCollection<string>?> FindActiveRolesAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<Guid>> ListMembershipIdsByUserAsync(Guid userId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public bool Denied { get; set; }

    public bool WarehouseExists { get; set; } = true;

    public WmsAuthorization Authorization() => new LoggingAuthorization(this);

    public WmsCaller Caller() => new(this, this);

    public IWarehouseRepository Warehouses() => new FakeWarehouses(this);

    /// <summary>Una bodega con plano y, salvo que se pida otra cosa, con un perfil activo.</summary>
    public static RelocationSnapshotLoaderTests.FakeStores Stores(bool withProfile = true)
    {
        var stores = RelocationSnapshotLoaderTests.Warehouse();
        if (withProfile)
        {
            var version = OperatingProfileVersion.Save(
                Guid.CreateVersion7(), Tenant, WarehouseKey, 3,
                new OperatingProfileSettings(
                    new OperatingProfileOverrides(null, null, null, null, null),
                    [], 0, 0, ["Bin"], "Fefo", [], null, [], [], "SplitAny", [.. OperatingProfileCatalog.Goals]),
                "PRM-ABC123", "1.0.0", Member, RelocationTestData.Now);
            version.Activate(Member, RelocationTestData.Now);
            stores.Active = version;
        }

        return stores;
    }

    public RelocationProposal? Proposal { get; set; }

    /// <summary>Un borrador calculado sobre el plano y el perfil de <see cref="Stores"/>, con un movimiento.</summary>
    public RelocationProposal Draft()
    {
        Proposal = RelocationProposal.CreateDraft(
            Guid.CreateVersion7(), Tenant, WarehouseKey, RelocationObjective.LessTravel, RelocationScope.All, 10,
            new RelocationRules(false, false), 3, 4, UtcNow.AddDays(-90), UtcNow, 10, "Packing",
            new RelocationMetrics(90m, 1m, 0m), new RelocationMetrics(10m, 0.5m, 50m),
            [
                RelocationMove.Create(
                    1, RelocationTestData.OwnerId(1), RelocationTestData.VariantId(1), RelocationTestData.BinId(1),
                    RelocationTestData.BinId(2), "A", pickLines: 4, [new RelocationMoveLine(null, 5m)], rejection: null,
                    savedMetersPerDay: 12m),
            ],
            Member, UtcNow);
        return Proposal;
    }

    public RelocationComposer Composer(IWarehouseLayoutReadStore layouts) => new(layouts, this);

    public Task<RelocationProposal?> FindUntrackedAsync(
        Guid tenantId, Guid warehouseId, Guid id, CancellationToken cancellationToken)
    {
        Log.Add("proposal");
        return Task.FromResult(
            Proposal is { } found && found.TenantId == tenantId && found.WarehouseId == warehouseId && found.Id == id ? found : null);
    }

    void IRelocationProposalRepository.Add(RelocationProposal proposal) => throw new NotSupportedException();

    Task<RelocationProposal?> IRelocationProposalRepository.FindAsync(
        Guid tenantId, Guid warehouseId, Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<WmsVariantSnapshot>> GetVariantsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<WmsVariantSnapshot>>([]);

    public Task<WmsVariantPage> SearchVariantsAsync(
        Guid tenantId, string? search, bool activeOnly, IReadOnlyCollection<Guid>? onlyVariantIds, int page, int pageSize,
        CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<WmsVariantSnapshot>> FindVariantsByCodesAsync(
        Guid tenantId, IReadOnlyCollection<string> codes, CancellationToken ct) => throw new NotSupportedException();

    // Sólo registra: la regla de tenant, permiso y módulo se prueba por HTTP.
    private sealed class LoggingAuthorization(IntelligenceAiWorld world) : WmsAuthorization(null!)
    {
        public override Task EnsureAsync(
            IExecutionContext ctx, Guid tenantId, string permission, Guid? ownerId = null, Guid? warehouseId = null,
            CancellationToken ct = default)
        {
            world.Log.Add($"authorize {permission}");
            return world.Denied ? Task.FromException(Denied()) : Task.CompletedTask;
        }
    }

    private sealed class FakeWarehouses(IntelligenceAiWorld world) : IWarehouseRepository
    {
        public Task<bool> ExistsAsync(Guid tenantId, WarehouseId id, CancellationToken ct)
        {
            world.Log.Add("warehouse");
            return Task.FromResult(world.WarehouseExists);
        }

        void IWarehouseRepository.Add(Warehouse warehouse) => throw new NotSupportedException();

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

    private sealed class Transaction(IntelligenceAiWorld world) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            world.Log.Add("end");
            world.OpenTransactions--;
            world._added.Clear();
            return ValueTask.CompletedTask;
        }
    }
}
