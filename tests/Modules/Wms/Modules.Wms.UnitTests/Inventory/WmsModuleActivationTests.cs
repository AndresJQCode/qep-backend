using BuildingBlocks.Application;
using Microsoft.Extensions.Logging;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Inventory;

/// <summary>
/// Spec 2026-12-04 (semilla inicial) §3.a: prender <c>wms</c> en un tenant siembra la bodega principal con el mismo
/// <see cref="PrincipalWarehouseProvisioner"/> del inventario básico, en una transacción propia; un fallo queda en el log y no sube.
/// </summary>
public sealed class WmsModuleActivationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 15, 0, 0, TimeSpan.Zero);
    private static readonly TenantId Tenant = TenantId.New();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TurningOnWmsProvisionsThePrincipalInItsOwnTransaction()
    {
        var world = new World();

        await world.Activation.OnActivatedAsync(Tenant, [TenantModuleKeys.Wms], Ct);

        var principal = Assert.Single(world.Warehouses.All);
        Assert.Equal(("PRINCIPAL", "Principal", true, true), (principal.Code, principal.Name, principal.IsPrincipal, principal.IsActive));
        Assert.NotNull(principal.GeneralLocationId);
        Assert.Equal(LocationCodes.General, principal.FindLocation(principal.GeneralLocationId!.Value)!.Code);
        Assert.Equal([Tenant.Value], world.Provisioner.Tenants);
        var audit = Assert.Single(world.Audit.Entries);
        Assert.Equal(
            (Tenant.Value, Guid.Empty, WmsActorType.System, WmsAuditActions.WarehouseCreated, principal.Id.Value.ToString()),
            (audit.TenantId, audit.ActorId, audit.ActorType, audit.Action, audit.ResourceId));
        // Abre, toma el candado de la principal, guarda (que confirma) y sólo después suelta la transacción.
        Assert.Equal("begin", world.UnitOfWork.Steps[0]);
        Assert.Contains(SetPrincipalWarehouseHandler.LockKey(Tenant.Value), world.UnitOfWork.Steps);
        Assert.Equal(["save", "dispose"], world.UnitOfWork.Steps[^2..]);
        Assert.Empty(world.Logger.Errors);
    }

    // Spec 2026-12-05 (país de la bodega), regla 7 y D-4: la principal nace con el país del tenant.
    [Fact]
    public async Task TurningOnWmsSeedsThePrincipalWithTheTenantCountry()
    {
        var world = new World(new TenantRegionalSettings("Europe/Madrid", "dd/MM/yyyy", "EUR", "es-ES", Country: "ES"));

        await world.Activation.OnActivatedAsync(Tenant, [TenantModuleKeys.Wms], Ct);

        var principal = Assert.Single(world.Warehouses.All);
        Assert.Equal("ES", principal.Country);
        Assert.Null(principal.CityId);
        Assert.Equal([Tenant], world.Tenants.Asked);
        var audit = Assert.Single(world.Audit.Entries);
        Assert.Equal("ES", audit.Changes["country"]);
    }

    // D-4: sin ajustes regionales (el tenant simulado del stub no tiene fila) la principal es colombiana.
    [Fact]
    public async Task WithoutRegionalSettingsThePrincipalIsColombian()
    {
        var world = new World(regional: null);

        await world.Activation.OnActivatedAsync(Tenant, [TenantModuleKeys.Wms], Ct);

        Assert.Equal("CO", Assert.Single(world.Warehouses.All).Country);
        Assert.Equal("CO", Assert.Single(world.Audit.Entries).Changes["country"]);
    }

    [Fact]
    public async Task TurningOnOtherModulesSeedsNothing()
    {
        var world = new World();

        await world.Activation.OnActivatedAsync(Tenant, [TenantModuleKeys.Pos, TenantModuleKeys.Suppliers], Ct);

        Assert.Empty(world.Warehouses.All);
        Assert.Empty(world.UnitOfWork.Steps);
        Assert.Empty(world.Provisioner.Tenants);
    }

    [Fact]
    public async Task TurningOnWmsWithAPrincipalAlreadyThereCreatesNothing()
    {
        var world = new World();
        await world.Activation.OnActivatedAsync(Tenant, [TenantModuleKeys.Wms], Ct);

        await world.Activation.OnActivatedAsync(Tenant, [TenantModuleKeys.Wms], Ct);

        Assert.Single(world.Warehouses.All);
        Assert.Single(world.Audit.Entries);
    }

    [Fact]
    public async Task AFailureIsLoggedWithTheTenantAndDoesNotEscape()
    {
        var world = new World();
        world.Provisioner.Failure = new InvalidOperationException("The database is down.");

        await world.Activation.OnActivatedAsync(Tenant, [TenantModuleKeys.Wms], Ct);

        Assert.Empty(world.Warehouses.All);
        Assert.DoesNotContain("save", world.UnitOfWork.Steps);
        Assert.Equal(["discard"], world.UnitOfWork.Steps.Where(step => step == "discard"));
        var error = Assert.Single(world.Logger.Errors);
        Assert.Contains(Tenant.Value.ToString(), error.Message, StringComparison.Ordinal);
        Assert.Same(world.Provisioner.Failure, error.Exception);
    }

    [Fact]
    public async Task ACancellationRequestedByTheCallerEscapes()
    {
        var world = new World();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        world.Provisioner.Failure = new OperationCanceledException(cancellation.Token);

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => world.Activation.OnActivatedAsync(Tenant, [TenantModuleKeys.Wms], cancellation.Token));

        Assert.Empty(world.Logger.Errors);
    }

    // Spec 2026-12-07 §3.2: los seis tipos de equipo nacen al prender wms, en un try/catch propio.
    [Fact]
    public async Task TurningOnWmsSeedsTheEquipmentTypes()
    {
        var world = new World();

        await world.Activation.OnActivatedAsync(Tenant, [TenantModuleKeys.Wms], Ct);

        Assert.Equal([Tenant.Value], world.EquipmentSeeds.Tenants);
        Assert.Single(world.Warehouses.All);
        Assert.Empty(world.Logger.Errors);
    }

    [Fact]
    public async Task AFailedEquipmentSeedIsLoggedAndKeepsThePrincipal()
    {
        var world = new World();
        world.EquipmentSeeds.Failure = new InvalidOperationException("The seeds failed.");

        await world.Activation.OnActivatedAsync(Tenant, [TenantModuleKeys.Wms], Ct);

        Assert.Single(world.Warehouses.All);
        var error = Assert.Single(world.Logger.Errors);
        Assert.Contains(Tenant.Value.ToString(), error.Message, StringComparison.Ordinal);
        Assert.Same(world.EquipmentSeeds.Failure, error.Exception);
    }

    [Fact]
    public async Task AFailedPrincipalDoesNotStopTheEquipmentSeed()
    {
        var world = new World();
        world.Provisioner.Failure = new InvalidOperationException("The database is down.");

        await world.Activation.OnActivatedAsync(Tenant, [TenantModuleKeys.Wms], Ct);

        Assert.Equal([Tenant.Value], world.EquipmentSeeds.Tenants);
        Assert.Single(world.Logger.Errors);
    }

    [Fact]
    public async Task AnEquipmentSeedCancellationRequestedByTheCallerEscapes()
    {
        var world = new World();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        world.EquipmentSeeds.Failure = new OperationCanceledException(cancellation.Token);

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => world.Activation.OnActivatedAsync(Tenant, [TenantModuleKeys.Wms], cancellation.Token));

        Assert.Empty(world.Logger.Errors);
    }

    [Fact]
    public async Task TurningOnOtherModulesSeedsNoEquipmentTypes()
    {
        var world = new World();

        await world.Activation.OnActivatedAsync(Tenant, [TenantModuleKeys.Pos, TenantModuleKeys.Suppliers], Ct);

        Assert.Empty(world.EquipmentSeeds.Tenants);
    }

    private sealed class FakeEquipmentSeeds : IEquipmentTypeSeeds
    {
        public List<Guid> Tenants { get; } = [];
        public Exception? Failure { get; set; }

        public Task EnsureAsync(Guid tenantId, CancellationToken ct)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            Tenants.Add(tenantId);
            return Task.CompletedTask;
        }
    }

    private sealed class World
    {
        public World(TenantRegionalSettings? regional = null)
        {
            var clock = new FixedClock(Now);
            UnitOfWork.Warehouses = Warehouses;
            Tenants = new FakeTenantDirectory(regional);
            Activation = new WmsModuleActivation(
                new PrincipalWarehouseProvisioner(Warehouses, Provisioner, Audit, UnitOfWork, clock, Tenants), EquipmentSeeds, UnitOfWork, Logger);
        }

        public FakeEquipmentSeeds EquipmentSeeds { get; } = new();

        public FakeTenantDirectory Tenants { get; }

        public FakeWarehouses Warehouses { get; } = new();
        public FakeProvisioner Provisioner { get; } = new();
        public FakeAudit Audit { get; } = new();
        public StepsUnitOfWork UnitOfWork { get; } = new();
        public RecordingLogger Logger { get; } = new();
        public WmsModuleActivation Activation { get; }
    }

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }

    private sealed class FakeProvisioner : IWmsProvisioner
    {
        public List<Guid> Tenants { get; } = [];
        public Exception? Failure { get; set; }

        public Task EnsureAsync(Guid tenantId, CancellationToken ct)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            Tenants.Add(tenantId);
            return Task.CompletedTask;
        }
    }

    private sealed record AuditEntry(
        Guid TenantId, Guid ActorId, WmsActorType ActorType, string Action, string ResourceId, IReadOnlyDictionary<string, string?> Changes);

    private sealed class FakeAudit : IWmsAuditRecorder
    {
        public List<AuditEntry> Entries { get; } = [];

        public void Record(
            Guid tenantId,
            Guid actorId,
            WmsActorType actorType,
            string action,
            string resourceType,
            string resourceId,
            IReadOnlyDictionary<string, string?> changedFields,
            DateTimeOffset occurredAt) =>
            Entries.Add(new AuditEntry(tenantId, actorId, actorType, action, resourceId, changedFields));
    }

    /// <summary>Sólo los ajustes regionales: es lo único que el aprovisionador lee de Tenancy.</summary>
    private sealed class FakeTenantDirectory(TenantRegionalSettings? regional) : ITenantDirectory
    {
        public List<TenantId> Asked { get; } = [];

        public Task<TenantRegionalSettings?> GetRegionalSettingsAsync(TenantId tenantId, CancellationToken cancellationToken)
        {
            Asked.Add(tenantId);
            return Task.FromResult(regional);
        }

        public Task<string?> GetSlugAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string?> GetDisplayNameAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string?> GetTimeZoneAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string?> GetDefaultCurrencyAsync(TenantId tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Guid?> GetLogoFileIdAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TenantStatus?> GetStatusAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    /// <summary>Lo guardado sólo cuenta después de <c>SaveChangesAsync</c>: lo agregado y no guardado se pierde al descartar.</summary>
    private sealed class FakeWarehouses : IWarehouseRepository
    {
        private readonly List<Warehouse> _pending = [];

        public List<Warehouse> All { get; } = [];

        public void Commit()
        {
            All.AddRange(_pending);
            _pending.Clear();
        }

        public void Discard() => _pending.Clear();

        public void Add(Warehouse warehouse) => _pending.Add(warehouse);

        public Task<Warehouse?> GetAsync(Guid tenantId, WarehouseId id, CancellationToken ct) =>
            Task.FromResult(All.SingleOrDefault(warehouse => warehouse.TenantId == tenantId && warehouse.Id == id));

        public Task<bool> ExistsAsync(Guid tenantId, WarehouseId id, CancellationToken ct) =>
            Task.FromResult(All.Any(warehouse => warehouse.TenantId == tenantId && warehouse.Id == id));

        public Task<Warehouse?> FindPrincipalAsync(Guid tenantId, CancellationToken ct) =>
            Task.FromResult(All.SingleOrDefault(warehouse => warehouse.TenantId == tenantId && warehouse.IsPrincipal));

        public Task<IReadOnlyList<Warehouse>> ListAsync(Guid tenantId, bool includeInactive, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Warehouse>>(
                All.Where(warehouse => warehouse.TenantId == tenantId && (includeInactive || warehouse.IsActive)).ToList());

        public Task<Location?> GetLocationAsync(Guid tenantId, LocationId id, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<LocationId, string>> FindLocationCodesAsync(
            Guid tenantId, IReadOnlyCollection<LocationId> ids, CancellationToken ct) => throw new NotSupportedException();

        public Task<Location?> GetVirtualLocationAsync(Guid tenantId, WarehouseId warehouseId, LocationRole role, CancellationToken ct) =>
            throw new NotSupportedException();

        public void RemoveLocation(Location location) => throw new NotSupportedException();

        public Task<Location?> FindLocationByCodeAsync(Guid tenantId, WarehouseId warehouseId, string code, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class StepsUnitOfWork : IWmsUnitOfWork
    {
        public List<string> Steps { get; } = [];
        public FakeWarehouses? Warehouses { get; set; }

        public Task<IAsyncDisposable> BeginTransactionAsync(CancellationToken cancellationToken)
        {
            Steps.Add("begin");
            return Task.FromResult<IAsyncDisposable>(new Transaction(Steps));
        }

        public Task LockAsync(string key, CancellationToken cancellationToken)
        {
            Steps.Add(key);
            return Task.CompletedTask;
        }

        public Task LockAllAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task LockAllSharedAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task FlushAsync(CancellationToken cancellationToken)
        {
            Steps.Add("flush");
            return Task.CompletedTask;
        }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            Steps.Add("save");
            Warehouses?.Commit();
            return Task.FromResult(1);
        }

        public void DiscardPendingChanges()
        {
            Steps.Add("discard");
            Warehouses?.Discard();
        }

        public Task<bool> TryLockDocumentAsync(Guid documentId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task LockDocumentAsync(Guid documentId, CancellationToken cancellationToken) => throw new NotSupportedException();

        private sealed class Transaction(List<string> steps) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                steps.Add("dispose");
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed record LoggedError(string Message, Exception? Exception);

    private sealed class RecordingLogger : ILogger<WmsModuleActivation>
    {
        public List<LoggedError> Errors { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Error)
            {
                Errors.Add(new LoggedError(formatter(state, exception), exception));
            }
        }
    }
}
