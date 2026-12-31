using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Pos.UnitTests.Restaurant;

internal sealed class InMemoryFloorRepository : IFloorRepository
{
    public List<Floor> Stored { get; } = [];

    public List<Floor> Added { get; } = [];

    public int Reads { get; private set; }

    public Task<Floor?> FindAsync(Guid tenantId, FloorLock rowLock, CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult(Stored.SingleOrDefault(floor => floor.TenantId == tenantId));
    }

    public Task<string?> FindTableNameAsync(Guid tenantId, Guid tableId, CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult(Stored.SingleOrDefault(floor => floor.TenantId == tenantId)?.FindTable(tableId)?.Name);
    }

    public void Add(Floor floor) => Added.Add(floor);
}

/// <summary>Lo agregado queda en <see cref="Added"/> y no se ve al leer: la prueba decide qué ganó la carrera.</summary>
internal sealed class InMemoryTableCheckRepository : ITableCheckRepository
{
    public List<TableCheck> Stored { get; } = [];

    public List<TableCheck> Added { get; } = [];

    public int Reads { get; private set; }

    public Task<TableCheck?> FindAsync(Guid tenantId, TableCheckId id, bool forUpdate, CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult(Stored.SingleOrDefault(check => check.TenantId == tenantId && check.Id == id));
    }

    public Task<TableCheck?> FindWithRoundsAsync(
        Guid tenantId, TableCheckId id, bool forUpdate, CancellationToken cancellationToken) =>
        FindAsync(tenantId, id, forUpdate, cancellationToken);

    public Task<TableCheckId?> FindIdByItemAsync(Guid tenantId, CheckItemId itemId, CancellationToken cancellationToken)
    {
        Reads++;
        var found = Stored.SingleOrDefault(check =>
            check.TenantId == tenantId && check.Rounds.Any(round => round.Items.Any(item => item.Id == itemId)));
        return Task.FromResult(found?.Id);
    }

    public Task<IReadOnlyList<TableCheck>> ListOpenAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult<IReadOnlyList<TableCheck>>(Stored
            .Where(check => check.TenantId == tenantId && check.Status == TableCheckStatus.Open)
            .ToList());
    }

    public Task<bool> HasOpenAsync(Guid tenantId, Guid tableId, CancellationToken cancellationToken) =>
        Task.FromResult(Stored.Any(check =>
            check.TenantId == tenantId && check.TableId == tableId && check.Status == TableCheckStatus.Open));

    public void Add(TableCheck check) => Added.Add(check);
}

/// <summary>Como la de cuentas: lo agregado queda en <see cref="Added"/> y no se ve al leer.</summary>
internal sealed class InMemoryRestaurantSettingsRepository : IRestaurantSettingsRepository
{
    public List<RestaurantSettings> Stored { get; } = [];

    public List<RestaurantSettings> Added { get; } = [];

    public int Reads { get; private set; }

    public Task<RestaurantSettings?> FindAsync(Guid tenantId, bool forUpdate, CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult(Stored.SingleOrDefault(settings => settings.TenantId == tenantId));
    }

    public void Add(RestaurantSettings settings) => Added.Add(settings);
}

internal sealed class FakeKitchenBoardReader : IKitchenBoardReader
{
    public List<KitchenBoardRound> Rounds { get; } = [];

    public List<(Guid TenantId, DateTimeOffset CancelledSince)> Calls { get; } = [];

    public Task<IReadOnlyList<KitchenBoardRound>> ListAsync(
        Guid tenantId, DateTimeOffset cancelledSince, CancellationToken cancellationToken)
    {
        Calls.Add((tenantId, cancelledSince));
        return Task.FromResult<IReadOnlyList<KitchenBoardRound>>(Rounds);
    }
}

/// <summary>Un aviso con el estado de la unidad de trabajo en el momento de publicarlo.</summary>
internal sealed record RealtimeNotice(string Topic, Guid? CheckId, int Commits, bool InTransaction);

internal sealed class FakeRestaurantRealtime(FakeUnitOfWork unitOfWork) : IRestaurantRealtime
{
    public List<RealtimeNotice> Notices { get; } = [];

    public Task FloorChangedAsync(Guid tenantId, Guid? checkId) => Record("floor", checkId);

    public Task KitchenChangedAsync(Guid tenantId, Guid? checkId) => Record("kitchen", checkId);

    private Task Record(string topic, Guid? checkId)
    {
        Notices.Add(new RealtimeNotice(topic, checkId, unitOfWork.Commits, unitOfWork.InTransaction));
        return Task.CompletedTask;
    }
}

internal sealed class RecordingCheckItemEvents : ICheckItemEventPublisher
{
    public List<CheckItemReadyEvent> Ready { get; } = [];

    public void PublishReady(KitchenRound round, CheckItem item, DateTimeOffset occurredAt) =>
        Ready.Add(CheckItemEvents.Ready(round, item, occurredAt));
}

/// <summary>Las capacidades del tenant; <c>null</c> es el tenant sin fila (el stub de desarrollo).</summary>
internal sealed class FakeTenantModules : ITenantModules
{
    public IReadOnlyCollection<TenantModuleKey>? Stored { get; set; }

    public Task<TenantModuleSet?> FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(Stored is null ? null : TenantModuleSet.FromStored(Stored));
}

/// <summary>El puerto de IA: <see cref="Availability"/> es lo que dice del tenant y <see cref="Result"/>, lo que contesta.</summary>
internal sealed class FakeRestaurantAiAnalyst(FakeUnitOfWork unitOfWork) : IRestaurantAiAnalyst
{
    public RestaurantAiAvailability Availability { get; set; } = new(true, null);

    public RestaurantAiResult Result { get; set; } = Answer("""{"items":[],"questions":[],"unmatched":[]}""");

    /// <summary>Lo que pasa mientras el proveedor «piensa».</summary>
    public Action? WhileThinking { get; set; }

    public List<RestaurantAiAsk> Asks { get; } = [];

    public List<(bool InTransaction, int Commits, bool Cancellable)> CallStates { get; } = [];

    public static RestaurantAiResult Answer(string json) =>
        new(RestaurantAiOutcome.Ok, json, null, null, "anthropic", "claude-opus-5-5", 11, 22);

    public static RestaurantAiResult Failure(RestaurantAiOutcome outcome, string? reason = null, TimeSpan? retryAfter = null) =>
        new(outcome, null, reason, retryAfter, "anthropic", "claude-opus-5-5", 11, 0);

    public Task<RestaurantAiAvailability> DescribeAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(Availability);

    public Task<RestaurantAiResult> AnalyzeAsync(RestaurantAiAsk ask, CancellationToken cancellationToken)
    {
        Asks.Add(ask);
        CallStates.Add((unitOfWork.InTransaction, unitOfWork.Commits, cancellationToken.CanBeCanceled));
        WhileThinking?.Invoke();
        return Task.FromResult(Result);
    }
}

internal sealed class FakeRestaurantMenuReader : IRestaurantMenuReader
{
    public List<RestaurantMenuProduct> Products { get; } = [];

    public List<(string Currency, int Limit)> Reads { get; } = [];

    public Task<IReadOnlyList<RestaurantMenuProduct>> ListAsync(
        Guid tenantId, string currency, int limit, CancellationToken cancellationToken)
    {
        Reads.Add((currency, limit));
        return Task.FromResult<IReadOnlyList<RestaurantMenuProduct>>(Products);
    }
}

internal sealed class InMemoryRoundDraftRequestRepository(FakeUnitOfWork unitOfWork) : IRoundDraftRequestRepository
{
    public List<RoundDraftRequest> Stored { get; } = [];

    public void Add(RoundDraftRequest request) => Stored.Add(request);

    public Task LockMemberAsync(Guid tenantId, MemberId member, CancellationToken cancellationToken) =>
        unitOfWork.InTransaction
            ? Task.CompletedTask
            : throw new InvalidOperationException("The member lock needs an open transaction.");

    public Task<IReadOnlyList<DateTimeOffset>> ListMemberTimesAsync(
        Guid tenantId, MemberId member, DateTimeOffset since, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DateTimeOffset>>(Stored
            .Where(request => request.TenantId == tenantId && request.MemberId == member && request.CreatedAt >= since)
            .Select(request => request.CreatedAt)
            .ToList());
}

/// <summary>Un catálogo que falla al comprobar lo que el modelo eligió.</summary>
internal sealed class FailingProductLookup(Exception failure) : IPosProductLookup
{
    public Task<IReadOnlyDictionary<Guid, PosProductRef>> FindManyAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken) => throw failure;

    public Task<(IReadOnlyList<PosCatalogProductRef> Items, int Total)> SearchAsync(
        Guid tenantId, string? search, Guid? categoryId, int page, int pageSize, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<PosProductRef?> FindByCodeAsync(Guid tenantId, string code, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}

/// <summary>Como la base: no escribe con un token ya cancelado.</summary>
internal sealed class CancellationAwareUnitOfWork(IPosUnitOfWork inner) : IPosUnitOfWork
{
    public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return inner.SaveChangesAsync(cancellationToken);
    }

    public Task<IPosTransaction> BeginTransactionAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return inner.BeginTransactionAsync(cancellationToken);
    }

    public Task ResetAsync(CancellationToken cancellationToken) => inner.ResetAsync(cancellationToken);
}

/// <summary>Un tenant con un mesero activo y los dobles que comparten los casos de uso del restaurante.</summary>
internal sealed class RestaurantWorld
{
    public static readonly DateTimeOffset Now = new(2026, 12, 30, 18, 5, 0, TimeSpan.Zero);

    public RestaurantWorld()
    {
        Members.Active[(SubjectId, TenantId)] = WaiterId;
        Waiters.Names[WaiterId] = "Laura Gómez";
        // La unidad de trabajo es la de la caja: las ventas de las mesas pasan por ella (spec 911).
        Sales = new InMemoryPosSaleRepository(Sessions, Calls);
        UnitOfWork = new FakeUnitOfWork(Sales, Calls);
        SaleIdLock = new FakeSaleIdLock(UnitOfWork, Calls);
        Realtime = new FakeRestaurantRealtime(UnitOfWork);
        Analyst = new FakeRestaurantAiAnalyst(UnitOfWork);
        DraftRequests = new InMemoryRoundDraftRequestRepository(UnitOfWork);
    }

    public List<string> Calls { get; } = [];

    public InMemoryCashSessionRepository Sessions { get; } = new();

    public InMemoryPosSaleRepository Sales { get; }

    public FakeSaleIdLock SaleIdLock { get; }

    public FakeNumberGenerator Numbers { get; } = new();

    public RecordingSaleEvents SaleEvents { get; } = new();

    public FakeVariantCostLookup Costs { get; } = new();

    public FakeCustomerLookup Customers { get; } = new();

    public FakeTenantDirectory TenantDirectory { get; } = new();

    public FakeTenantModules Modules { get; } = new();

    /// <summary>La caja abierta de quien atiende, que también cobra.</summary>
    public CashSession OpenRegister(string currency = "COP", bool chargesVat = true)
    {
        var session = CashSession.Open(
            CashSessionId.New(), TenantId, new MemberId(WaiterId), "Laura Gómez",
            PosFixtures.Company with { ChargesVat = chargesVat }, currency, 100_000m, Now);
        Sessions.Add(session);
        return session;
    }

    public PosSaleCheckout Checkout(params string[] permissions) =>
        new(Sessions, Sales, Numbers, UnitOfWork, SaleIdLock, Audit, SaleEvents, Waiters, Customers, TenantDirectory,
            Context(permissions), Clock, TenantClock);

    public FakeRestaurantRealtime Realtime { get; }

    public Guid TenantId { get; } = Guid.CreateVersion7();

    public Guid SubjectId { get; } = Guid.CreateVersion7();

    public Guid WaiterId { get; } = Guid.CreateVersion7();

    public InMemoryFloorRepository Floors { get; } = new();

    public InMemoryTableCheckRepository Checks { get; } = new();

    public FakeUnitOfWork UnitOfWork { get; }

    public RecordingAuditPublisher Audit { get; } = new();

    public RecordingCheckItemEvents CheckItemEvents { get; } = new();

    public FakeMembershipDirectory Members { get; } = new();

    public FakeCashierLookup Waiters { get; } = new();

    public FakeRestaurantAiAnalyst Analyst { get; }

    public FakeRestaurantMenuReader Menu { get; } = new();

    public InMemoryRoundDraftRequestRepository DraftRequests { get; }

    public FakeProductLookup Products { get; } = new();

    public FakeCategoryLookup Categories { get; } = new();

    public InMemoryRestaurantSettingsRepository Settings { get; } = new();

    public FakeKitchenBoardReader Kitchen { get; } = new();

    /// <summary>La moneda del tenant; se reemplaza para probar que la cuenta conserva la de su primera comanda.</summary>
    public FakeTenantDefaultCurrency DefaultCurrency { get; set; } = new();

    public FakeTenantPriceRounding PriceRounding { get; } = new();

    public FakeClock Clock { get; } = new(Now);

    public FakeTenantClock TenantClock { get; } = new(Now);

    public FakeExecutionContext Context(params string[] permissions) => new(TenantId, SubjectId, permissions);

    public TableCheckDetails Details(params string[] permissions) =>
        new(Floors, Settings, Sessions, Members, DefaultCurrency, PriceRounding, TenantClock, Context(permissions));

    /// <summary>Un salón guardado (versión 1) con dos mesas.</summary>
    public Floor SeedFloor()
    {
        var floor = Floor.CreateDefault(TenantId);
        floor.Replace(
            RestaurantLayouts.Layout([RestaurantLayouts.Table("Mesa 1", 3m, 3m), RestaurantLayouts.Table("Mesa 2", 6m, 3m)]),
            RestaurantLayouts.NoneOccupied,
            Now);
        Floors.Stored.Add(floor);
        return floor;
    }

    public TableCheck NewCheck(DiningTable table, Guid? id = null, Guid? waiter = null) =>
        TableCheck.Open(
            new TableCheckId(id ?? Guid.CreateVersion7()), TenantId, table, 3, new MemberId(waiter ?? WaiterId),
            "Laura Gómez", Now);
}
