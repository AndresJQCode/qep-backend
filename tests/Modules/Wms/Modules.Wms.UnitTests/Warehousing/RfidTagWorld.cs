using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Warehousing;

/// <summary>Los dobles en memoria de los puertos de los dos handlers de etiquetas RFID: lo guardado sólo aparece en
/// <see cref="Tags"/> al llamar a <c>SaveChangesAsync</c>.</summary>
internal sealed class RfidTagWorld : IRfidTagRepository, IWmsCatalogReader, IWmsUnitOfWork, IWmsAuditRecorder, IOperationReceipts,
    IExecutionContext, IClock, IMembershipDirectory
{
    public static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    public static readonly Guid Member = Guid.Parse("01900000-0000-7000-8000-0000000000b1");

    private readonly List<RfidTag> _pending = [];

    public List<RfidTag> Tags { get; } = [];

    public List<WmsVariantSnapshot> Variants { get; } = [];

    public List<(string Action, string ResourceType, string ResourceId, IReadOnlyDictionary<string, string?> Fields)> Audits { get; } = [];

    public List<object?> Receipts { get; } = [];

    public bool Denied { get; set; }

    public bool HasMembership { get; set; } = true;

    /// <summary>Lo que otra petición confirmó mientras esta esperaba el candado.</summary>
    public Action? WhileWaitingForTheLock { get; set; }

    public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    public Guid SubjectId { get; } = Guid.Parse("01900000-0000-7000-8000-000000000002");

    public TenantId TenantId => new(Tenant);

    public bool HasPermission(string permission) => true;

    /// <summary>La última autorización pedida: cada handler pide el permiso de su ruta.</summary>
    public string? Permission { get; private set; }

    public Guid Variant(string productName, string variantName, string code)
    {
        var id = Guid.CreateVersion7();
        Variants.Add(new WmsVariantSnapshot(id, id, productName, variantName, code, null, [], IsActive: true));
        return id;
    }

    public RfidTag Tag(string epc, Guid variantId, Guid? assignedBy = null, DateTimeOffset? at = null)
    {
        var tag = RfidTag.Create(
            Guid.CreateVersion7(), Tenant, epc, variantId, assignedBy ?? Guid.CreateVersion7(), at ?? UtcNow.AddDays(-1));
        Tags.Add(tag);
        return tag;
    }

    public WmsAuthorization Authorization() => new DenyableAuthorization(this);

    public WmsCaller Caller() => new(this, this);

    public void AddRange(IEnumerable<RfidTag> tags) => _pending.AddRange(tags);

    public Task<IReadOnlyList<RfidTag>> ListForUpdateAsync(Guid tenantId, IReadOnlyCollection<string> epcs, CancellationToken ct) =>
        ListAsync(tenantId, epcs, ct);

    public Task<IReadOnlyList<RfidTag>> ListAsync(Guid tenantId, IReadOnlyCollection<string> epcs, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RfidTag>>([.. Tags.Where(tag => tag.TenantId == tenantId && epcs.Contains(tag.Epc))]);

    public Task<IReadOnlyList<WmsVariantSnapshot>> GetVariantsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<WmsVariantSnapshot>>([.. Variants.Where(variant => variantIds.Contains(variant.VariantId))]);

    public Task<WmsVariantPage> SearchVariantsAsync(
        Guid tenantId, string? search, bool activeOnly, IReadOnlyCollection<Guid>? onlyVariantIds, int page, int pageSize,
        CancellationToken ct) => throw new NotSupportedException();

    public Task<IReadOnlyList<WmsVariantSnapshot>> FindVariantsByCodesAsync(
        Guid tenantId, IReadOnlyCollection<string> codes, CancellationToken ct) => throw new NotSupportedException();

    public Task<IReadOnlySet<Guid>> FindTaggedVariantsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken ct) => throw new NotSupportedException();

    public Task<IAsyncDisposable> BeginTransactionAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IAsyncDisposable>(new Transaction(this));

    public Task LockAsync(string key, CancellationToken cancellationToken)
    {
        WhileWaitingForTheLock?.Invoke();
        return Task.CompletedTask;
    }

    public Task LockAllAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task LockAllSharedAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
    {
        Tags.AddRange(_pending);
        _pending.Clear();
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
        DateTimeOffset occurredAt) => Audits.Add((action, resourceType, resourceId, changedFields));

    public void Record<TResponse>(TResponse response) => Receipts.Add(response);

    public Task<OperationReceipt?> FindAsync(Guid tenantId, string key, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<int> PurgeOlderThanAsync(DateTimeOffset cutoff, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<Guid?> FindActiveMembershipIdAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<Guid?>(HasMembership ? Member : null);

    public Task<IReadOnlyCollection<string>?> FindActiveRolesAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<Guid>> ListMembershipIdsByUserAsync(Guid userId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    // La regla de tenant y módulo se prueba por HTTP: aquí sólo se niega cuando la prueba lo pide.
    private sealed class DenyableAuthorization(RfidTagWorld world) : WmsAuthorization(null!)
    {
        public override Task EnsureAsync(
            IExecutionContext ctx, Guid tenantId, string permission, Guid? ownerId = null, Guid? warehouseId = null,
            CancellationToken ct = default)
        {
            world.Permission = permission;
            return world.Denied ? Task.FromException(Denied()) : Task.CompletedTask;
        }
    }

    private sealed class Transaction(RfidTagWorld world) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            world._pending.Clear();
            return ValueTask.CompletedTask;
        }
    }
}
