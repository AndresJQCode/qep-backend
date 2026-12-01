using Modules.Wms.Application;
using Modules.Wms.Domain.Availability;
using Modules.Wms.UnitTests.Tasks;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>El mundo de tareas (<see cref="TaskWorld"/>: quién llama, permisos, bodegas, reloj, unidad de trabajo) más la disponibilidad en
/// memoria. Sin base ni transacciones: el orden de bloqueos y guardados queda en <see cref="TaskWorld.Log"/>.</summary>
internal sealed class AvailabilityWorld
{
    public TaskWorld Tasks { get; } = new();

    public Dictionary<Guid, OperatorAvailability> Rows { get; } = [];

    public List<OperatorAvailabilityEvent> History { get; } = [];

    public Dictionary<Guid, OperatorTaskInProgress> InProgress { get; } = [];

    public Dictionary<Guid, OperatorPendingOffer> Offers { get; } = [];

    public int CompletedTasks { get; set; }

    public Guid WarehouseId => Tasks.Warehouse.Id.Value;

    public IOperatorAvailabilityRepository Repository() => new FakeAvailability(this);

    /// <summary>El umbral de «Sin señal» del tenant (spec §6.4): 10 por defecto.</summary>
    public int SignalLostMinutes { get; set; } = 10;

    /// <summary>Los miembros que el hub ve conectados; con <see cref="PresenceFails"/> la pregunta lanza.</summary>
    public HashSet<Guid> Connected { get; } = [];

    public bool PresenceFails { get; set; }

    public IWmsOperatorReachability Reachability() => new FakeReachability(this);

    private sealed class FakeReachability(AvailabilityWorld world) : IWmsOperatorReachability
    {
        public Task<IReadOnlySet<Guid>> FindConnectedAsync(Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken) =>
            world.PresenceFails
                ? throw new InvalidOperationException("Valkey is down.")
                : Task.FromResult<IReadOnlySet<Guid>>(memberIds.Where(world.Connected.Contains).ToHashSet());

        public Task<IReadOnlySet<Guid>> FindReachableAsync(Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken) =>
            FindConnectedAsync(tenantId, memberIds, cancellationToken);
    }

    public GetMyAvailabilityHandler GetHandler() =>
        new(Tasks.Context(), Tasks.Authorization, Tasks.Caller(), Repository(), Tasks.Clock());

    public ChangeMyAvailabilityHandler ChangeHandler() =>
        new(Tasks.Context(), Tasks.Authorization, Tasks.Warehouses(), Tasks.Caller(), Tasks.UnitOfWork(), Repository(), Tasks.Repository(),
            Tasks.Clock(), new ChangeMyAvailabilityValidator());

    public ChangeMyAvailabilityCommand Command(string state, string? reason = null, Guid? warehouse = null, string device = TaskWorld.Device) =>
        new(TaskWorld.Tenant, state, reason, state == "OffShift" ? warehouse : warehouse ?? WarehouseId, device);

    private sealed class FakeAvailability(AvailabilityWorld world) : IOperatorAvailabilityRepository
    {
        public Task<OperatorAvailability?> FindAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
            Task.FromResult(tenantId == TaskWorld.Tenant ? world.Rows.GetValueOrDefault(memberId) : null);

        public Task<OperatorAvailability?> LockForUpdateAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)
        {
            world.Tasks.Log.Add("lock-availability-row");
            return FindAsync(tenantId, memberId, cancellationToken);
        }

        public void Add(OperatorAvailability availability) => world.Rows.Add(availability.MemberId, availability);

        public void AddEvent(OperatorAvailabilityEvent entry) => world.History.Add(entry);

        public Task<IReadOnlyList<ShiftChange>> ListChangesAsync(
            Guid tenantId, Guid memberId, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ShiftChange>>(
            [
                .. world.History
                    .Where(entry => entry.MemberId == memberId && entry.OccurredAt >= since && entry.OccurredAt <= until)
                    .OrderBy(entry => entry.OccurredAt)
                    .Select(entry => new ShiftChange(entry.OccurredAt, entry.State)),
            ]);

        public Task<IReadOnlyList<OperatorAvailability>> ListOfWarehouseAsync(
            Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<OperatorAvailability>>([.. world.Rows.Values.Where(row => row.WarehouseId == warehouseId)]);

        public Task<IReadOnlyDictionary<Guid, OperatorAvailability>> FindManyAsync(
            Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, OperatorAvailability>>(
                world.Rows.Where(pair => memberIds.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value));

        public Task<IReadOnlyDictionary<Guid, OperatorTaskInProgress>> ListTasksInProgressAsync(
            Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, OperatorTaskInProgress>>(
                world.InProgress.Where(pair => memberIds.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value));

        public Task<IReadOnlyDictionary<Guid, OperatorPendingOffer>> ListPendingOffersAsync(
            Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, OperatorPendingOffer>>(
                world.Offers.Where(pair => memberIds.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value));

        public Task<IReadOnlyList<OperatorAvailability>> LockSignalSweepAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken)
        {
            world.Tasks.Log.Add("lock-signal-sweep");
            return Task.FromResult<IReadOnlyList<OperatorAvailability>>(
            [
                .. world.Rows.Values
                    .Where(row => row.SignalLostAt is null && row.State != OperatorAvailabilityState.OffShift
                        && row.SignalSeenAt < now.AddMinutes(-world.SignalLostMinutes))
                    .OrderBy(row => row.SignalSeenAt)
                    .Take(limit),
            ]);
        }

        public Task<DateTimeOffset?> NextSignalDueAsync(CancellationToken cancellationToken) =>
            Task.FromResult(
                world.Rows.Values
                    .Where(row => row.SignalLostAt is null && row.State != OperatorAvailabilityState.OffShift)
                    .Select(row => (DateTimeOffset?)row.SignalSeenAt.AddMinutes(world.SignalLostMinutes))
                    .Min());

        public Task<int> CountCompletedTasksAsync(
            Guid tenantId, Guid memberId, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken) =>
            Task.FromResult(world.CompletedTasks);
    }
}
