using BuildingBlocks.Application;
using Modules.Suppliers.Application;
using Modules.Suppliers.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Suppliers.UnitTests;

/// <summary>
/// Spec 2026-12-08: un proveedor se elimina sólo si no está vinculado a un mayorista y no tiene órdenes de compra de ningún
/// estado. Las órdenes se miran antes de abrir la transacción y otra vez bajo el candado del proveedor.
/// </summary>
public sealed class DeleteSupplierHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Actor = Guid.Parse("01900000-0000-7000-8000-000000000002");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly List<string> _log = [];
    private readonly FakeRepository _repository = new();
    private readonly FakeOrders _orders;
    private readonly FakeCleanup _cleanup;
    private readonly FakeUnitOfWork _unitOfWork;
    private readonly FakeAudit _audit = new();
    private readonly Context _context = new();

    public DeleteSupplierHandlerTests()
    {
        _orders = new FakeOrders(_log);
        _cleanup = new FakeCleanup(_log);
        _unitOfWork = new FakeUnitOfWork(_log);
    }

    private static SupplierWriteData Data() => new(
        "Proveedor", null, "PASAPORTE", "123456", "US", null, "Miami", null, null, null, 0, null, null, [], []);

    private Supplier SeedExternal()
    {
        var supplier = Supplier.Create(Tenant, Data(), new NoPhones(), Now);
        _repository.Stored.Add(supplier);
        return supplier;
    }

    private Task<bool> DeleteAsync(Guid supplierId) =>
        new DeleteSupplierHandler(_context, new FixedClock(), _repository, _orders, _cleanup, _unitOfWork, _audit)
            .HandleAsync(new DeleteSupplierCommand(Tenant, supplierId), Ct);

    // Tarjeta 611: los vínculos del proveedor se borran con él, ya con el candado exclusivo, después de volver a mirar las órdenes
    // y antes de quitar al proveedor y guardar. Un vínculo no impide el borrado: sólo lo impiden las órdenes.
    [Fact]
    public async Task TheLinksAreRemovedUnderTheLockAndBeforeTheSupplier()
    {
        var supplier = SeedExternal();

        await DeleteAsync(supplier.Id.Value);

        Assert.Equal(
            [
                "AnyOrders",
                "Begin",
                $"LockSupplierReferences({Tenant}, {supplier.Id.Value})",
                "AnyOrders",
                $"RemoveLinks({Tenant}, {supplier.Id.Value})",
                "Save",
                "Commit",
                "Dispose",
            ],
            _log);
    }

    [Fact]
    public async Task ASupplierWithOrdersKeepsItsLinks()
    {
        var supplier = SeedExternal();
        _orders.Answers.Enqueue(false);
        _orders.Answers.Enqueue(true);

        await Assert.ThrowsAsync<ResourceConflictException>(() => DeleteAsync(supplier.Id.Value));

        Assert.DoesNotContain(_log, entry => entry.StartsWith("RemoveLinks", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeleteASupplierWithoutOrdersRemovesItInOneTransactionAndAudits()
    {
        var supplier = SeedExternal();

        var deleted = await DeleteAsync(supplier.Id.Value);

        Assert.True(deleted);
        Assert.Equal(
            [
                "AnyOrders",
                "Begin",
                $"LockSupplierReferences({Tenant}, {supplier.Id.Value})",
                "AnyOrders",
                $"RemoveLinks({Tenant}, {supplier.Id.Value})",
                "Save",
                "Commit",
                "Dispose",
            ],
            _log);
        Assert.Empty(_repository.Stored);
        Assert.Equal(
            (Tenant, Actor, "suppliers.supplier.deleted", supplier.Id.ToString(), "success"),
            Assert.Single(_audit.Entries));
    }

    [Fact]
    public async Task DeleteASupplierWithOrdersIs409InUseAndWritesNothing()
    {
        var supplier = SeedExternal();
        _orders.Answers.Enqueue(true);

        var failure = await Assert.ThrowsAsync<ResourceConflictException>(() => DeleteAsync(supplier.Id.Value));

        Assert.Equal("suppliers.supplier.in_use", failure.Code);
        Assert.Equal(["AnyOrders"], _log);
        Assert.Same(supplier, Assert.Single(_repository.Stored));
        Assert.Empty(_audit.Entries);
    }

    // La carrera: la orden apareció entre el pre-chequeo y el candado.
    [Fact]
    public async Task DeleteWhenAnOrderAppearsUnderTheLockIs409InUseAndRollsBack()
    {
        var supplier = SeedExternal();
        _orders.Answers.Enqueue(false);
        _orders.Answers.Enqueue(true);

        var failure = await Assert.ThrowsAsync<ResourceConflictException>(() => DeleteAsync(supplier.Id.Value));

        Assert.Equal("suppliers.supplier.in_use", failure.Code);
        Assert.Equal(
            ["AnyOrders", "Begin", $"LockSupplierReferences({Tenant}, {supplier.Id.Value})", "AnyOrders", "Dispose"],
            _log);
        Assert.Same(supplier, Assert.Single(_repository.Stored));
        Assert.Empty(_audit.Entries);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteALinkedSupplierIs409LinkedWithoutAskingForOrders(bool hasOrders)
    {
        var supplier = Supplier.CreateLinked(Tenant, Guid.CreateVersion7(), Data(), new NoPhones(), Now);
        _repository.Stored.Add(supplier);
        _orders.Answers.Enqueue(hasOrders);

        var failure = await Assert.ThrowsAsync<ResourceConflictException>(() => DeleteAsync(supplier.Id.Value));

        Assert.Equal("suppliers.supplier.linked", failure.Code);
        Assert.Empty(_log);
        Assert.Same(supplier, Assert.Single(_repository.Stored));
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task DeleteAnUnknownSupplierIs404()
    {
        var failure = await Assert.ThrowsAsync<ResourceNotFoundException>(() => DeleteAsync(Guid.CreateVersion7()));

        Assert.Equal("suppliers.supplier.not_found", failure.Code);
        Assert.Empty(_log);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task DeleteWithoutManageIs403BeforeLoading()
    {
        var supplier = SeedExternal();
        _context.Granted = SuppliersPermissions.Read;

        await Assert.ThrowsAsync<RequestForbiddenException>(() => DeleteAsync(supplier.Id.Value));

        Assert.Equal(0, _repository.Loads);
        Assert.Empty(_log);
        Assert.Same(supplier, Assert.Single(_repository.Stored));
    }

    private sealed class FakeRepository : ISupplierRepository
    {
        public Task<IReadOnlyList<Guid>> ListTenantsLinkedToAsync(Guid linkedTenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public List<Supplier> Stored { get; } = [];

        public int Loads { get; private set; }

        public Task<Supplier?> GetAsync(Guid tenantId, SupplierId supplierId, CancellationToken cancellationToken)
        {
            Loads++;
            return Task.FromResult(
                Stored.SingleOrDefault(supplier => supplier.TenantId == tenantId && supplier.Id == supplierId));
        }

        public void Remove(Supplier supplier) => Stored.Remove(supplier);

        public void Add(Supplier supplier) => throw new NotSupportedException();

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

    /// <summary>Responde en orden lo que haya en <see cref="Answers"/>; agotado, «sin órdenes».</summary>
    private sealed class FakeOrders(List<string> log) : ISupplierPurchaseOrders
    {
        public Queue<bool> Answers { get; } = new();

        public Task<bool> AnyAsync(Guid tenantId, Guid supplierId, CancellationToken cancellationToken)
        {
            log.Add("AnyOrders");
            return Task.FromResult(Answers.TryDequeue(out var answer) && answer);
        }
    }

    private sealed class FakeCleanup(List<string> log) : ISupplierDeletionCleanup
    {
        public Task RemoveLinksAsync(Guid tenantId, Guid supplierId, CancellationToken cancellationToken)
        {
            log.Add($"RemoveLinks({tenantId}, {supplierId})");
            return Task.CompletedTask;
        }
    }

    private sealed class FakeUnitOfWork(List<string> log) : ISuppliersUnitOfWork
    {
        public Task SaveChangesAsync(CancellationToken cancellationToken)
        {
            log.Add("Save");
            return Task.CompletedTask;
        }

        public Task<ISuppliersTransaction> BeginTransactionAsync(CancellationToken cancellationToken)
        {
            log.Add("Begin");
            return Task.FromResult<ISuppliersTransaction>(new FakeTransaction(log));
        }

        public Task LockSupplierReferencesAsync(Guid tenantId, Guid supplierId, CancellationToken cancellationToken)
        {
            log.Add($"LockSupplierReferences({tenantId}, {supplierId})");
            return Task.CompletedTask;
        }

        public void DiscardPendingChanges() => throw new NotSupportedException();
    }

    private sealed class FakeTransaction(List<string> log) : ISuppliersTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken)
        {
            log.Add("Commit");
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            log.Add("Dispose");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeAudit : ISuppliersAuditPublisher
    {
        public List<(Guid Tenant, Guid Actor, string Action, string ResourceId, string Outcome)> Entries { get; } = [];

        public void Publish(
            Guid tenantId, Guid actorId, string action, string resourceId, string outcome, DateTimeOffset occurredAt) =>
            Entries.Add((tenantId, actorId, action, resourceId, outcome));
    }

    private sealed class Context : IExecutionContext
    {
        public string Granted { get; set; } = SuppliersPermissions.Manage;

        public Guid SubjectId => Actor;

        public TenantId TenantId => new(Tenant);

        public bool HasPermission(string permission) => permission == Granted;
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }

    private sealed class NoPhones : ISupplierPhoneNormalizer
    {
        public string? ToE164(string? phone, string? country) => null;
    }
}
