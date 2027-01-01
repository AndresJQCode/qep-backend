using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Wms.Application;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>Quién llama, la persistencia de tareas, la unidad de trabajo y la auditoría, en memoria.</summary>
internal sealed partial class TaskWorld
{
    /// <summary>La membresía de quien llama.</summary>
    public Guid CallerMember { get; set; } = Member;

    public HashSet<string> Permissions { get; } =
        [WmsPermissions.DocumentRead, WmsPermissions.PutawayPerform, WmsPermissions.TaskManage];

    /// <summary>Las membresías que pueden hacer una tarea.</summary>
    public HashSet<Guid> Eligible { get; } = [Member];

    /// <summary>Las membresías que pueden hacer una tarea pero ya no tienen <c>wms.document.read</c>, que exige toda ruta de tareas.
    /// </summary>
    public HashSet<Guid> WithoutDocumentRead { get; } = [];

    /// <summary>Cuántas veces se pidió la lista de elegibles de un permiso.</summary>
    public int PermissionLookups { get; set; }

    /// <summary>Cuántas veces se pidió el último avance: el tablero lo pide una sola vez para todas las tareas en curso.</summary>
    public int ProgressReads { get; set; }

    public List<(string Action, IReadOnlyDictionary<string, string?> Fields)> Audit { get; } = [];

    /// <summary>La que devuelve «la mejor candidata».</summary>
    public Guid? Candidate { get; set; }

    /// <summary>Spec 2026-11-30 §5.1: los modos configurados del tenant (un tipo sin entrada vale su valor por defecto, <c>Free</c>).</summary>
    public Dictionary<WarehouseTaskType, TaskAssignmentMode> AssignmentModes { get; } = [];

    /// <summary>Con qué tipos se pidió cada candidata: los del pool y los que sólo cuentan si ya están asignados.</summary>
    public List<(IReadOnlyCollection<WarehouseTaskType> Pool, IReadOnlyCollection<WarehouseTaskType> AssignedOnly)> CandidateRequests { get; } = [];

    public ITaskAssignmentModeRepository AssignmentModeRepository() => new FakeAssignmentModes(this);

    private sealed class FakeAssignmentModes(TaskWorld world) : ITaskAssignmentModeRepository
    {
        public Task<IReadOnlyDictionary<WarehouseTaskType, TaskAssignmentMode>> FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<WarehouseTaskType, TaskAssignmentMode>>(new Dictionary<WarehouseTaskType, TaskAssignmentMode>(world.AssignmentModes));

        public Task<IReadOnlyList<TaskAssignmentModeSetting>> ListForUpdateAsync(Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Add(TaskAssignmentModeSetting setting) => throw new NotSupportedException();
    }

    /// <summary>Lo que pasa con una tarea justo antes de que el repositorio la entregue al cargarla: el barrido o un supervisor que
    /// actúan entre la lectura y el bloqueo de quien la reclama.</summary>
    public Action<WarehouseTask>? OnLoadTask { get; set; }

    /// <summary>Las tareas que otra transacción tiene bloqueadas: las lecturas con <c>SKIP LOCKED</c> las saltan.</summary>
    public HashSet<Guid> LockedElsewhere { get; } = [];

    /// <summary>Los ganchos que corren cuando una tarea se cierra, en orden de registro.</summary>
    public List<ITaskClosedHook> Hooks { get; } = [];

    public TaskClosedNotifier Notifier() => new(Hooks);

    /// <summary>Los ganchos que corren cuando una tarea se reclama de cero, en orden de registro.</summary>
    public List<ITaskClaimedHook> ClaimedHooks { get; } = [];

    public TaskClaimedNotifier ClaimedNotifier() => new(ClaimedHooks);

    /// <summary>Lo que el lector de candidatas de putaway devuelve a quien lo pida.</summary>
    public List<Modules.Wms.Domain.Tasks.PutawayCandidate> PutawayCandidates { get; } = [];

    public IPutawayCandidateReader CandidateReader() => new FakeCandidates(this);

    public PutawaySuggester Suggester() => new(CandidateReader(), Profiles(), IncidentRepository(), HandlingUnitRepository());

    /// <summary>Cuántas veces se pidió una consulta de candidatas por línea (<c>FindAsync</c>) y cuántas en lote (<c>FindForLinesAsync</c>).</summary>
    public int PutawaySingleReads { get; set; }

    public int PutawayBatchReads { get; set; }

    private sealed class FakeCandidates(TaskWorld world) : IPutawayCandidateReader
    {
        public Task<IReadOnlyList<Modules.Wms.Domain.Tasks.PutawayCandidate>> FindAsync(
            Guid tenantId,
            Guid warehouseId,
            Guid ownerId,
            Guid variantId,
            Guid? lotId,
            IReadOnlyCollection<Guid> excludedLocationIds,
            IReadOnlyCollection<Guid>? onlyLocationIds,
            CancellationToken cancellationToken)
        {
            world.PutawaySingleReads++;
            return Task.FromResult<IReadOnlyList<Modules.Wms.Domain.Tasks.PutawayCandidate>>(
            [
                .. world.PutawayCandidates.Where(candidate =>
                    !excludedLocationIds.Contains(candidate.Id.Value)
                    && (onlyLocationIds is null || onlyLocationIds.Contains(candidate.Id.Value))),
            ]);
        }

        public Task<IReadOnlyDictionary<PutawayLineKey, IReadOnlyList<Modules.Wms.Domain.Tasks.PutawayCandidate>>> FindForLinesAsync(
            Guid tenantId,
            Guid warehouseId,
            Guid ownerId,
            IReadOnlyCollection<PutawayLineKey> keys,
            IReadOnlyCollection<Guid> onlyLocationIds,
            CancellationToken cancellationToken)
        {
            world.PutawayBatchReads++;
            IReadOnlyList<Modules.Wms.Domain.Tasks.PutawayCandidate> found =
                [.. world.PutawayCandidates.Where(candidate => onlyLocationIds.Contains(candidate.Id.Value))];
            return Task.FromResult<IReadOnlyDictionary<PutawayLineKey, IReadOnlyList<Modules.Wms.Domain.Tasks.PutawayCandidate>>>(
                keys.ToDictionary(key => key, _ => found));
        }
    }

    public OperatorLineRunner LineRunner(string? key = "key-1") =>
        new(
            Context(),
            Authorization,
            Caller(),
            UnitOfWork(),
            new IdempotencyScope { Key = key },
            ReceiptStore(),
            Repository(),
            new OperatorTaskGuard(Context(), Authorization),
            Metrics,
            Clock(),
            Composer(),
            Notifier(),
            IncidentRecorder(),
            DocumentLock());

    /// <summary>Las novedades que se agregaron, en orden. El doble no anota nada en <see cref="Log"/>: el orden que importa en las
    /// pruebas es el de los bloqueos, el ledger, el recibo y el guardado.</summary>
    public List<Incident> Incidents { get; } = [];

    public TaskIncidentRecorder IncidentRecorder() =>
        new(new FakeIncidents(this), new FakeEvidence(), new FakeProfiles(this), new FakeTasks(this), new FakeUnitOfWork(this), NumberingDay(), Warehouses());

    public static WmsNumberingDay NumberingDay() => new(new FakeTenantClock());

    /// <summary>El reloj del tenant de prueba (Colombia).</summary>
    public static ITenantClock TenantClock() => new FakeTenantClock();

    public IIncidentRepository IncidentRepository() => new FakeIncidents(this);

    public SupervisorTaskRunner SupervisorRunner() =>
        new(Context(), Authorization, Repository(), UnitOfWork(), Recorder(), Clock(), Caller(), Composer(), Notifier(), DocumentLock());

    public TaskDocumentLock DocumentLock() => new(Repository(), new FakeOutbound(this), UnitOfWork());

    /// <summary>T6 §5.9: el que suelta lo no tomado de un <c>Pick</c> cancelado. Las tareas de este mundo no son picking de un pedido de salida,
    /// así que sale antes de tocar asignaciones o demanda (por eso no tienen doble).</summary>
    public PickCancellationReleaser PickReleaser() =>
        new(new FakeOutbound(this), new PickReleases(null!, null!), Repository(), Ledger(), null!);

    // Sólo responde por el pedido de Quotations de un pedido de salida (lo único que el candado del documento le pide) y por los
    // números de los pedidos, que anota en OutboundNumberReads con los ids pedidos (aparte de Log, que fija el orden de los bloqueos).
    private sealed class FakeOutbound(TaskWorld world) : Modules.Wms.Application.IOutboundOrderRepository
    {
        public Task<IReadOnlyDictionary<Guid, string>> FindOrderNumbersAsync(
            Guid tenantId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        {
            world.OutboundNumberReads.Add(ids);
            return Task.FromResult<IReadOnlyDictionary<Guid, string>>(
                tenantId == Tenant
                    ? world.OutboundNumbers.Where(entry => ids.Contains(entry.Key)).ToDictionary(entry => entry.Key, entry => entry.Value)
                    : new Dictionary<Guid, string>());
        }

        public Task<Guid?> FindSourceOrderIdAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(world.OrderOfOutbound.TryGetValue(id, out var orderId) ? (Guid?)orderId : null);

        public void Add(Modules.Wms.Domain.Outbound.OutboundOrder order) => throw new NotSupportedException();

        // Ningún pedido de salida existe en este mundo: la ficha de un Pick entrega en empaque.
        public Task<Modules.Wms.Domain.Outbound.OutboundOrderStatus?> FindStatusAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
            Task.FromResult<Modules.Wms.Domain.Outbound.OutboundOrderStatus?>(null);

        public Task<Modules.Wms.Domain.Outbound.OutboundOrder?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Modules.Wms.Domain.Outbound.OutboundOrder?> FindUntrackedAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Modules.Wms.Domain.Outbound.OutboundOrder?> FindActiveByOrderAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<(IReadOnlyList<Modules.Wms.Domain.Outbound.OutboundOrder> Items, int Total)> ListAsync(
            Guid tenantId,
            Guid? warehouseId,
            Modules.Wms.Domain.Outbound.OutboundOrderStatus? status,
            string? source,
            string? search,
            int page,
            int pageSize,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<CrossDockCandidate>> ListCrossDockCandidatesAsync(
            Guid tenantId, Guid warehouseId, Guid ownerId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    // Sólo responde por los números de los documentos de entrada, que anota en ReceiptNumberReads con los ids pedidos (aparte de Log, que fija el orden de los bloqueos).
    private sealed class FakeReceiptRepository(TaskWorld world) : Modules.Wms.Application.IReceiptRepository
    {
        public Task<IReadOnlyDictionary<Guid, string>> FindDocumentNumbersAsync(
            Guid tenantId, IReadOnlyCollection<Guid> receiptIds, CancellationToken cancellationToken)
        {
            world.ReceiptNumberReads.Add(receiptIds);
            return Task.FromResult<IReadOnlyDictionary<Guid, string>>(
                tenantId == Tenant
                    ? world.ReceiptNumbers.Where(entry => receiptIds.Contains(entry.Key)).ToDictionary(entry => entry.Key, entry => entry.Value)
                    : new Dictionary<Guid, string>());
        }

        public void Add(Modules.Wms.Domain.Inbound.Receipt receipt) => throw new NotSupportedException();

        public void AddCount(Modules.Wms.Domain.Inbound.ReceiptCount count) => throw new NotSupportedException();

        public Task<bool> LockAsync(Guid tenantId, Guid receiptId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Guid?> FindDocumentIdAsync(Guid tenantId, Guid receiptId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Modules.Wms.Domain.Inbound.Receipt?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Modules.Wms.Domain.Inbound.Receipt?> FindCountingAsync(
            Guid tenantId, Guid inboundDocumentId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<Modules.Wms.Domain.Inbound.Receipt>> ListByDocumentAsync(
            Guid tenantId, Guid inboundDocumentId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<Modules.Wms.Domain.Inbound.ReceiptCount>> ListCountsAsync(
            Guid tenantId, Guid receiptId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, decimal>> SumCountingByLineAsync(
            Guid tenantId, Guid inboundDocumentId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    public IExecutionContext Context() => new FakeContext(this);

    public WmsAuthorization Authorization { get; } = new(new FakeModules());

    public WmsCaller Caller() => new(new FakeMemberships(this), Context());

    public IWarehouseTaskRepository Repository() => new FakeTasks(this);

    public IWmsUnitOfWork UnitOfWork() => new FakeUnitOfWork(this);

    public IWmsMemberDirectory Members() => new FakeMembers(this);

    public IWarehouseRepository Warehouses() => new FakeWarehouses(this);

    public IClock Clock() => new FakeClock(this);

    public IWmsAuditRecorder Recorder() => new FakeAudit(this);

    private sealed class FakeContext(TaskWorld world) : IExecutionContext
    {
        public Guid SubjectId { get; } = Guid.Parse("99999999-9999-9999-9999-999999999999");

        public TenantId TenantId => new(Tenant);

        public bool HasPermission(string permission) => world.Permissions.Contains(permission);
    }

    private sealed class FakeModules : ITenantModules
    {
        // null: un tenant sin fila, que el guard deja pasar.
        public Task<TenantModuleSet?> FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<TenantModuleSet?>(null);
    }

    private sealed class FakeMemberships(TaskWorld world) : IMembershipDirectory
    {
        public Task<Guid?> FindActiveMembershipIdAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<Guid?>(world.CallerMember);

        public Task<IReadOnlyCollection<string>?> FindActiveRolesAsync(
            Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListMembershipIdsByUserAsync(Guid userId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeAudit(TaskWorld world) : IWmsAuditRecorder
    {
        public void Record(
            Guid tenantId,
            Guid actorId,
            WmsActorType actorType,
            string action,
            string resourceType,
            string resourceId,
            IReadOnlyDictionary<string, string?> changedFields,
            DateTimeOffset occurredAt) => world.Audit.Add((action, changedFields));
    }

    private sealed class FakeUnitOfWork(TaskWorld world) : IWmsUnitOfWork
    {
        public Task<IAsyncDisposable> BeginTransactionAsync(CancellationToken cancellationToken)
        {
            world.Log.Add("begin");
            return Task.FromResult<IAsyncDisposable>(new Transaction());
        }

        public Task LockAsync(string key, CancellationToken cancellationToken)
        {
            world.Log.Add($"lock {key}");
            return Task.CompletedTask;
        }

        public Task LockAllAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken)
        {
            world.Log.AddRange(keys.Select(key => $"lock {key}"));
            return Task.CompletedTask;
        }

        public Task LockAllSharedAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken)
        {
            world.Log.AddRange(keys.Select(key => $"lock-shared {key}"));
            return Task.CompletedTask;
        }

        public void DiscardPendingChanges() => world.Log.Add("discard");

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            world.Log.Add("save");
            return Task.FromResult(1);
        }

        public Task FlushAsync(CancellationToken cancellationToken)
        {
            world.Log.Add("flush");
            return Task.CompletedTask;
        }

        public Task<bool> TryLockDocumentAsync(Guid documentId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task LockDocumentAsync(Guid documentId, CancellationToken cancellationToken) => throw new NotSupportedException();

        private sealed class Transaction : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class FakeIncidents(TaskWorld world) : IIncidentRepository
    {
        public void Add(Incident incident) => world.Incidents.Add(incident);

        public Task<IReadOnlyDictionary<Guid, IReadOnlyCollection<Guid>>> ListOpenReceivingIdsByHandlingUnitAsync(
            Guid tenantId, IReadOnlyCollection<Guid> handlingUnitIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyCollection<Guid>>>(world.Incidents
                .Where(incident => incident.TenantId == tenantId
                    && incident.HandlingUnitId is { } unit
                    && handlingUnitIds.Contains(unit)
                    && IncidentCatalog.IsReceiving(incident.Type)
                    && incident.Status is IncidentStatus.Open or IncidentStatus.InReview)
                .GroupBy(incident => incident.HandlingUnitId!.Value)
                .ToDictionary(group => group.Key, group => (IReadOnlyCollection<Guid>)[.. group.Select(incident => incident.Id)]));

        public Task<Incident?> GetWithEventsAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(world.Incidents.Find(incident => incident.TenantId == tenantId && incident.Id == id));

        public Task<Incident?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
            GetWithEventsAsync(tenantId, id, cancellationToken);

        public Task<IncidentPage> ListAsync(
            Guid tenantId,
            Guid? warehouseId,
            IncidentStatus? status,
            IncidentType? type,
            Guid? inboundDocumentId,
            int page,
            int pageSize,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> CountOpenByInboundAsync(
            Guid tenantId, Guid inboundDocumentId, IReadOnlyCollection<IncidentType> types, CancellationToken cancellationToken) =>
            Task.FromResult(world.Incidents.Count(incident =>
                incident.TenantId == tenantId
                && incident.InboundDocumentId == inboundDocumentId
                && types.Contains(incident.Type)
                && incident.Status is IncidentStatus.Open or IncidentStatus.InReview));

        public Task<int> CountOpenAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
            Task.FromResult(world.Incidents.Count(incident =>
                incident.TenantId == tenantId
                && incident.WarehouseId.Value == warehouseId
                && incident.Status is IncidentStatus.Open or IncidentStatus.InReview));

        public Task<IReadOnlyList<Incident>> ListBySourceTaskAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Incident>>([.. world.Incidents.Where(incident => incident.TenantId == tenantId && incident.SourceTaskId == taskId)]);

        public Task<bool> ExistsWithOperationKeyAsync(Guid tenantId, string operationKey, CancellationToken cancellationToken) =>
            Task.FromResult(world.Incidents.Exists(incident => incident.TenantId == tenantId && incident.OperationKey == operationKey));

        public Task<Incident?> FindByFollowUpTaskAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken) =>
            Task.FromResult(world.Incidents.Find(incident => incident.TenantId == tenantId && incident.FollowUpTaskId == taskId));

        public Task<IReadOnlyList<Guid>> ListOpenWrongItemsOfOrderAsync(Guid tenantId, Guid outboundOrderId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<IReadOnlyList<Incident>> ListOpenVerifiedByAsync(
            Guid tenantId, Guid countTaskId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Incident>>(
            [
                .. world.Incidents.Where(incident =>
                    incident.TenantId == tenantId
                    && incident.VerificationTaskId == countTaskId
                    && incident.Status is IncidentStatus.Open or IncidentStatus.InReview),
            ]);

        public Task<IReadOnlyList<Incident>> ListVerifiedByAsync(
            Guid tenantId, Guid countTaskId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Incident>>(
                [.. world.Incidents.Where(incident => incident.TenantId == tenantId && incident.VerificationTaskId == countTaskId)]);

        public Task<IReadOnlyList<Incident>> ListRecountedByAsync(Guid tenantId, Guid countTaskId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Incident>>(
                [.. world.Incidents.Where(incident => incident.TenantId == tenantId && incident.RecountTaskId == countTaskId)]);

        public Task<IReadOnlyList<CountTrace>> ListTracesOfRecountAsync(
            Guid tenantId, Guid countTaskId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<CountTrace>> ListTracesOfKeyAsync(
            Guid tenantId,
            Modules.Wms.Domain.Inventory.StockKey key,
            IReadOnlyCollection<Modules.Wms.Domain.Inventory.StockStatus> statuses,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Incident?> FindByAdjustmentAsync(Guid tenantId, Guid adjustmentId, CancellationToken cancellationToken) =>
            Task.FromResult(world.Incidents.Find(incident => incident.TenantId == tenantId && incident.AdjustmentId == adjustmentId));

        public Task<IReadOnlyList<Guid>> ListFullLocationsOfLineAsync(
            Guid tenantId, Guid taskLineId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>(
            [
                .. world.Incidents
                    .Where(incident => incident.TenantId == tenantId
                        && incident.Type == IncidentType.LocationFull
                        && incident.SourceTaskLineId == taskLineId
                        && incident.LocationId is not null)
                    .Select(incident => incident.LocationId!.Value.Value)
                    .Distinct(),
            ]);

        public Task<IReadOnlyList<Guid>> ListReportersVerifiedByAsync(
            Guid tenantId, Guid countTaskId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>(
            [
                .. world.Incidents
                    .Where(incident => incident.TenantId == tenantId && incident.VerificationTaskId == countTaskId)
                    .Select(incident => incident.ReportedBy)
                    .Distinct(),
            ]);

        public Task<bool> HasReportedVerifiedByAsync(
            Guid tenantId, Guid countTaskId, Guid memberId, CancellationToken cancellationToken) =>
            Task.FromResult(world.Incidents.Exists(incident =>
                incident.TenantId == tenantId && incident.VerificationTaskId == countTaskId && incident.ReportedBy == memberId));

        public Task<string> NextNumberAsync(Guid tenantId, DateOnly today, CancellationToken cancellationToken) =>
            Task.FromResult($"NOV-{today:yyyyMMdd}-{world.Incidents.Count + 1:D4}");

        public Task<IReadOnlyList<string>> NextNumbersAsync(
            Guid tenantId, DateOnly today, int count, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>(
                [.. Enumerable.Range(0, count).Select(offset => $"NOV-{today:yyyyMMdd}-{world.Incidents.Count + 1 + offset:D4}")]);

        public Task<IReadOnlyList<OpenCountVariance>> ListOpenCountVariancesAsync(
            Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    /// <summary>Estas pruebas no adjuntan fotos: ningún id es evidencia.</summary>
    private sealed class FakeEvidence : IWmsEvidenceLookup
    {
        public Task<IReadOnlySet<Guid>> FindEvidenceAsync(
            Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());

        public Task<IReadOnlyDictionary<Guid, string>> ReadUrlsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
    }

    private sealed class FakeTasks(TaskWorld world) : IWarehouseTaskRepository
    {
        private WarehouseTask? Find(Guid tenantId, Guid id) =>
            world.Tasks.Find(task => task.TenantId == tenantId && task.Id == id);

        public void Add(WarehouseTask task) => world.Tasks.Add(task);

        public Task<IReadOnlyDictionary<Guid, HandlingUnitPutawayRef>> FindOpenHandlingUnitPutawaysAsync(
            Guid tenantId, IReadOnlyCollection<Guid> handlingUnitIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, HandlingUnitPutawayRef>>(world.Tasks
                .Where(task => task.TenantId == tenantId
                    && task.Type == WarehouseTaskType.Putaway
                    && task.Status is not (WarehouseTaskStatus.Done or WarehouseTaskStatus.Cancelled))
                .SelectMany(task => task.Lines
                    .Where(line => line.Status == TaskLineStatus.Open
                        && line.IsHandlingUnitLine
                        && handlingUnitIds.Contains(line.HandlingUnitId!.Value))
                    .Select(line => (Unit: line.HandlingUnitId!.Value, Ref: new HandlingUnitPutawayRef(task.Id, task.Number))))
                .GroupBy(row => row.Unit)
                .ToDictionary(group => group.Key, group => group.First().Ref));

        public Task<TaskOrigin?> FindOriginAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken) =>
            Task.FromResult(Find(tenantId, taskId) is { } task ? new TaskOrigin(task.Type, task.SourceType, task.SourceId) : null);

        public void AddDependency(TaskDependency dependency) => world.Dependencies.Add(dependency);

        public Task LockDependentsAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken)
        {
            world.Log.Add("lock-dependents");
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<WarehouseTask>> ListBlockedDependentsAsync(
            Guid tenantId, Guid taskId, CancellationToken cancellationToken)
        {
            world.Log.Add("list-dependents");
            return Task.FromResult<IReadOnlyList<WarehouseTask>>(
            [
                .. world.Dependencies
                    .Where(dependency => dependency.TenantId == tenantId && dependency.DependsOnTaskId == taskId)
                    .Select(dependency => Find(tenantId, dependency.TaskId))
                    .OfType<WarehouseTask>()
                    .Where(task => task.Status == WarehouseTaskStatus.Blocked)
                    .OrderBy(task => task.Id),
            ]);
        }

        public Task<IReadOnlyList<WarehouseTask>> ListDependenciesAsync(
            Guid tenantId, Guid taskId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<WarehouseTask>>(
            [
                .. world.Dependencies
                    .Where(dependency => dependency.TenantId == tenantId && dependency.TaskId == taskId)
                    .Select(dependency => Find(tenantId, dependency.DependsOnTaskId))
                    .OfType<WarehouseTask>(),
            ]);

        public Task<Guid?> FindOpenPickIdAsync(Guid tenantId, Guid outboundOrderId, CancellationToken cancellationToken) =>
            Task.FromResult(OpenOfOrder(tenantId, outboundOrderId, WarehouseTaskType.Pick).Select(task => (Guid?)task.Id).FirstOrDefault());

        public Task<Guid?> FindOpenPackIdAsync(Guid tenantId, Guid outboundOrderId, CancellationToken cancellationToken) =>
            Task.FromResult(OpenOfOrder(tenantId, outboundOrderId, WarehouseTaskType.Pack).Select(task => (Guid?)task.Id).FirstOrDefault());

        public Task<bool> HasOpenReplenishAsync(Guid tenantId, Guid outboundOrderId, CancellationToken cancellationToken) =>
            Task.FromResult(OpenOfOrder(tenantId, outboundOrderId, WarehouseTaskType.Replenish).Any());

        public Task<bool> HasCrossDockUnderwayAsync(Guid tenantId, Guid outboundOrderId, CancellationToken cancellationToken) =>
            Task.FromResult(OpenOfOrder(tenantId, outboundOrderId, WarehouseTaskType.CrossDock)
                .Any(task => task.Lines.Any(line => line.QuantityConfirmed > 0m)));

        public Task<IReadOnlyList<CrossDockWaitingRef>> ListCrossDockWaitingAsync(
            Guid tenantId, Guid warehouseId, DateTimeOffset completedBefore, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CrossDockWaitingRef>>([]);

        public Task<IReadOnlyDictionary<Guid, DateTimeOffset>> FindCrossDockedAtAsync(
            Guid tenantId, IReadOnlyCollection<Guid> outboundOrderIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, DateTimeOffset>>(new Dictionary<Guid, DateTimeOffset>());

        public Task<IReadOnlyCollection<Guid>> ListOpenLineReservationsAsync(
            Guid tenantId, Guid outboundOrderId, WarehouseTaskType type, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<Guid>>(
            [
                .. OpenOfOrder(tenantId, outboundOrderId, type)
                    .SelectMany(task => task.Lines)
                    .Where(line => line.Status == TaskLineStatus.Open && line.ReservationId is not null)
                    .Select(line => line.ReservationId!.Value),
            ]);

        public Task<IReadOnlyList<WarehouseTask>> ListOfOrderAsync(
            Guid tenantId, Guid outboundOrderId, WarehouseTaskType type, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<WarehouseTask>>(
            [
                .. world.Tasks.Where(task => task.TenantId == tenantId && task.Type == type
                    && task.SourceType == TaskSourceType.OutboundOrder && task.SourceId == outboundOrderId),
            ]);

        public Task<TaskLineTake?> FindLastTakeAsync(Guid tenantId, Guid taskId, Guid lineId, CancellationToken cancellationToken) =>
            Task.FromResult<TaskLineTake?>(null);

        private IEnumerable<WarehouseTask> OpenOfOrder(Guid tenantId, Guid outboundOrderId, WarehouseTaskType type) =>
            world.Tasks.Where(task => task.TenantId == tenantId && task.Type == type
                && task.SourceType == TaskSourceType.OutboundOrder && task.SourceId == outboundOrderId
                && task.Status is not (WarehouseTaskStatus.Done or WarehouseTaskStatus.Cancelled));

        public Task<IReadOnlyList<Guid>> ListOpenIdsBySourceAsync(
            Guid tenantId, TaskSourceType sourceType, Guid sourceId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>(
            [
                .. world.Tasks
                    .Where(task => task.TenantId == tenantId && task.SourceType == sourceType && task.SourceId == sourceId
                        && task.Status is not (WarehouseTaskStatus.Done or WarehouseTaskStatus.Cancelled))
                    .Select(task => task.Id)
                    .Order(),
            ]);

        public Task<IReadOnlyDictionary<Guid, string>> FindNumbersAsync(
            Guid tenantId, IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, TaskRef>> FindRefsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, TaskRef>>(
                world.Tasks
                    .Where(task => task.TenantId == tenantId && taskIds.Contains(task.Id))
                    .ToDictionary(task => task.Id, task => new TaskRef(task.Number, task.Status)));

        public Task<Guid?> FindWarehouseOfAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken) =>
            Task.FromResult<Guid?>(Find(tenantId, taskId)?.WarehouseId.Value);

        public Task<IReadOnlyDictionary<Guid, TaskLineFacts>> FindLineFactsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> lineIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> LockAsync(Guid tenantId, Guid id, CancellationToken cancellationToken)
        {
            world.Log.Add("lock-task");
            return Task.FromResult(Find(tenantId, id) is not null);
        }

        public Task<IReadOnlyList<Guid>> LockManyAsync(
            Guid tenantId, IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken)
        {
            Guid[] found = [.. taskIds.Where(id => Find(tenantId, id) is not null).Order()];
            world.Log.AddRange(found.Select(_ => "lock-task"));
            return Task.FromResult<IReadOnlyList<Guid>>(found);
        }

        public Task<WarehouseTask?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken)
        {
            world.Log.Add("load-task");
            var task = Find(tenantId, id);
            if (task is not null)
            {
                world.OnLoadTask?.Invoke(task);
            }

            return Task.FromResult(task);
        }

        public Task<WarehouseTask?> GetWithEventsAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Find(tenantId, id));

        public Task<IReadOnlyList<TaskInHandRef>> ListWithStockInHandAsync(
            Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TaskInHandRef>>(
            [
                .. world.Tasks
                    .Where(task => task.WarehouseId.Value == warehouseId && task.HasStockInHand
                        && task.Status is not (WarehouseTaskStatus.InProgress or WarehouseTaskStatus.Done or WarehouseTaskStatus.Cancelled))
                    .Select(task => new TaskInHandRef(
                        task.Id,
                        task.Number,
                        task.Type,
                        task.Status,
                        task.Status == WarehouseTaskStatus.NeedsRecovery ? task.ClaimedByMemberId : task.AssignedMemberId,
                        task.QuantityInHand,
                        task.LastActivityAt ?? task.CreatedAt)),
            ]);

        public Task<WarehouseTask?> FindNeedsRecoveryOfMemberAsync(
            Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
            Task.FromResult(world.Tasks.Find(task =>
                task.Status == WarehouseTaskStatus.NeedsRecovery && task.ClaimedByMemberId == memberId));

        public Task<WarehouseTask?> FindInProgressOfMemberAsync(
            Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
            Task.FromResult(world.Tasks.Find(task =>
                task.Status == WarehouseTaskStatus.InProgress && task.ClaimedByMemberId == memberId));

        public Task<IReadOnlyList<Guid>> ListOffersToMemberAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>(
            [
                .. world.Tasks
                    .Where(task => task.TenantId == tenantId && task.Status == WarehouseTaskStatus.Assigned
                        && task.AssignedMemberId == memberId && task.OfferExpiresAt is not null)
                    .Select(task => task.Id)
                    .Order(),
            ]);

        public Task<IReadOnlyList<OpenCountRef>> FindOpenCountsAsync(
            Guid tenantId,
            Guid warehouseId,
            IReadOnlyCollection<Modules.Wms.Domain.Inventory.StockKey> keys,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<OpenCountRef>>(
            [
                .. world.Tasks
                    .Where(task => task.TenantId == tenantId
                        && task.Type == WarehouseTaskType.Count
                        && task.WarehouseId.Value == warehouseId
                        && task.Status is not (WarehouseTaskStatus.Done or WarehouseTaskStatus.Cancelled))
                    .SelectMany(task => task.Lines
                        .Where(line => line.Status == TaskLineStatus.Open)
                        .Select(line => new OpenCountRef(
                            task.Id,
                            new Modules.Wms.Domain.Inventory.StockKey(
                                task.OwnerId.Value,
                                line.FromLocationId.Value,
                                line.VariantId!.Value,
                                line.LotId?.Value,
                                line.StockStatus))))
                    .Where(found => keys.Contains(found.Key))
                    .Distinct(),
            ]);

        public Task<IReadOnlyList<Modules.Wms.Domain.Control.AskedCount>> FindLastCountsAsync(
            Guid tenantId,
            Guid warehouseId,
            IReadOnlyCollection<Modules.Wms.Domain.Inventory.StockKey> keys,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Modules.Wms.Domain.Control.AskedCount>>(
            [
                .. world.Tasks
                    .Where(task => task.TenantId == tenantId
                        && task.Type == WarehouseTaskType.Count
                        && task.WarehouseId.Value == warehouseId)
                    .SelectMany(task => task.Lines.Select(line => (
                        Key: new Modules.Wms.Domain.Inventory.StockKey(
                            task.OwnerId.Value, line.FromLocationId.Value, line.VariantId!.Value, line.LotId?.Value, line.StockStatus),
                        task.CreatedAt)))
                    .GroupBy(asked => asked.Key)
                    .Select(group => new Modules.Wms.Domain.Control.AskedCount(group.Key, group.Max(asked => asked.CreatedAt))),
            ]);

        public Task<bool> HasMemberClaimedAsync(Guid tenantId, Guid taskId, Guid memberId, CancellationToken cancellationToken) =>
            Task.FromResult(Find(tenantId, taskId)?.Events.Any(value => value.Kind == TaskEventKind.Claimed && value.MemberId == memberId) == true);

        public Task<Guid?> LockNextCandidateAsync(
            Guid tenantId,
            Guid warehouseId,
            Guid memberId,
            IReadOnlyCollection<WarehouseTaskType> poolTypes,
            IReadOnlyCollection<WarehouseTaskType> assignedOnlyTypes,
            DateTimeOffset now,
            CancellationToken cancellationToken)
        {
            world.Log.Add("candidate");
            world.CandidateRequests.Add((poolTypes, assignedOnlyTypes));
            return Task.FromResult(world.Candidate);
        }

        public Task<IReadOnlyList<WarehouseTask>> ListAssignedToAsync(
            Guid tenantId, Guid warehouseId, Guid memberId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<WarehouseTask>>(
            [
                .. world.Tasks.Where(task =>
                    task.Status == WarehouseTaskStatus.Assigned && task.AssignedMemberId == memberId),
            ]);

        public Task<IReadOnlyList<WarehouseTask>> ListInProgressAsync(
            Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<WarehouseTask>>(
                [.. world.Tasks.Where(task => task.Status == WarehouseTaskStatus.InProgress)]);

        public Task<IReadOnlyList<AssignedTaskRef>> ListAssignedOpenAsync(
            Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AssignedTaskRef>>(
            [
                .. world.Tasks
                    .Where(task => task.Status is WarehouseTaskStatus.Planned or WarehouseTaskStatus.Assigned
                        && task.AssignedMemberId is not null)
                    .OrderBy(task => task.Number, StringComparer.Ordinal)
                    .Select(task => new AssignedTaskRef(task.Id, task.Number, task.Type, task.AssignedMemberId!.Value)),
            ]);

        public Task<IReadOnlyList<TaskStatusCount>> CountByStatusAsync(
            Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TaskStatusCount>>(
                [.. world.Tasks.GroupBy(task => task.Status).Select(group => new TaskStatusCount(group.Key, group.Count()))]);

        public Task<IReadOnlyList<TaskStatusCount>> CountListByStatusAsync(
            Guid tenantId,
            Guid? warehouseId,
            WarehouseTaskType? type,
            Guid? assignedMemberId,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TaskStatusCount>>(
            [
                .. world.Tasks
                    .Where(task => task.TenantId == tenantId
                        && (warehouseId is null || task.WarehouseId.Value == warehouseId)
                        && (type is null || task.Type == type)
                        && (assignedMemberId is null || task.AssignedMemberId == assignedMemberId))
                    .GroupBy(task => task.Status)
                    .Select(group => new TaskStatusCount(group.Key, group.Count())),
            ]);

        public Task<IReadOnlyList<TaskTypeCount>> CountOpenByTypeAsync(
            Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TaskTypeCount>>(
            [
                .. world.Tasks
                    .Where(task => task.Status is not (WarehouseTaskStatus.Done or WarehouseTaskStatus.Cancelled))
                    .GroupBy(task => task.Type)
                    .Select(group => new TaskTypeCount(group.Key, group.Count())),
            ]);

        public Task<IReadOnlyDictionary<Guid, DateTimeOffset>> FindClaimedAtAsync(
            Guid tenantId, IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, DateTimeOffset>>(world.Tasks
                .Where(task => taskIds.Contains(task.Id) && task.Events.Any(value => value.Kind == TaskEventKind.Claimed))
                .ToDictionary(
                    task => task.Id,
                    task => task.Events.Where(value => value.Kind == TaskEventKind.Claimed).Max(value => value.OccurredAt)));

        public Task<IReadOnlyDictionary<Guid, DateTimeOffset>> FindLastProgressAtAsync(
            Guid tenantId, IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken)
        {
            world.ProgressReads++;
            TaskEventKind[] kinds =
                [TaskEventKind.Claimed, TaskEventKind.LeaseResumed, TaskEventKind.LineConfirmed, TaskEventKind.LineShort, TaskEventKind.LineCancelled];
            return Task.FromResult<IReadOnlyDictionary<Guid, DateTimeOffset>>(world.Tasks
                .Where(task => taskIds.Contains(task.Id) && task.Events.Any(value => kinds.Contains(value.Kind)))
                .ToDictionary(task => task.Id, task => task.Events.Where(value => kinds.Contains(value.Kind)).Max(value => value.RecordedAt)));
        }

        public Task<WarehouseTaskPage> ListAsync(
            Guid tenantId,
            Guid? warehouseId,
            WarehouseTaskStatus? status,
            WarehouseTaskType? type,
            Guid? assignedMemberId,
            int page,
            int pageSize,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<RenewableTaskLease>> LockRenewableAsync(
            DateTimeOffset now, TimeSpan margin, RenewableTaskLease? after, int limit, CancellationToken cancellationToken)
        {
            world.Log.Add("lock-renewable");
            return Task.FromResult<IReadOnlyList<RenewableTaskLease>>(
            [
                .. world.Tasks
                    .Where(task => task.Status == WarehouseTaskStatus.InProgress && task.LeaseExpiresAt < now + margin
                        && task.ClaimedByMemberId is not null && !world.LockedElsewhere.Contains(task.Id))
                    .Select(task => new RenewableTaskLease(task.TenantId, task.Id, task.ClaimedByMemberId!.Value, task.LeaseExpiresAt!.Value))
                    .OrderBy(lease => lease.LeaseExpiresAt)
                    .ThenBy(lease => lease.TaskId)
                    .Where(lease => after is null || lease.LeaseExpiresAt > after.LeaseExpiresAt
                        || (lease.LeaseExpiresAt == after.LeaseExpiresAt && lease.TaskId.CompareTo(after.TaskId) > 0))
                    .Take(limit),
            ]);
        }

        public Task<Guid?> LockInProgressOfMemberSkipLockedAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)
        {
            world.Log.Add("lock-in-progress-skip-locked");
            return Task.FromResult(world.Tasks
                .Where(task => task.TenantId == tenantId && task.Status == WarehouseTaskStatus.InProgress
                    && task.ClaimedByMemberId == memberId && !world.LockedElsewhere.Contains(task.Id))
                .Select(task => (Guid?)task.Id)
                .FirstOrDefault());
        }

        public Task<string> NextNumberAsync(Guid tenantId, DateOnly today, CancellationToken cancellationToken)
        {
            world.Log.Add("task-number");
            return Task.FromResult($"TSK-{today:yyyyMMdd}-{world.Tasks.Count + 1:D4}");
        }

        public Task LockNumberingAsync(Guid tenantId, CancellationToken cancellationToken)
        {
            world.Log.Add("lock-numbering");
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<string>> NextNumbersAsync(
            Guid tenantId, DateOnly today, int count, CancellationToken cancellationToken)
        {
            world.Log.Add("task-numbers");
            return Task.FromResult<IReadOnlyList<string>>(
                [.. Enumerable.Range(0, count).Select(offset => $"TSK-{today:yyyyMMdd}-{world.Tasks.Count + 1 + offset:D4}")]);
        }
    }
}
