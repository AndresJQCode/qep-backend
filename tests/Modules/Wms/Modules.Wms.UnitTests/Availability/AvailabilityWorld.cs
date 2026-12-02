using Modules.Wms.Application;
using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Shifts;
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

    /// <summary>Los turnos de los operarios (spec 2026-12-01 §4.6), en el orden en que se abrieron.</summary>
    public List<OperatorShift> Shifts { get; } = [];

    /// <summary>Los horarios de turnos por bodega (spec 2026-12-01 §4.3).</summary>
    public Dictionary<Guid, WarehouseShiftSchedule> Schedules { get; } = [];

    /// <summary>La fila de ajustes del tenant; <c>null</c> = los valores por defecto.</summary>
    public WmsSettings? Settings { get; set; }

    public IOperatorShiftRepository ShiftRepository() => new FakeShifts(this);

    public IWmsSettingsRepository SettingsRepository() => new FakeSettings(this);

    public MyAvailabilityComposer Composer() => new(Repository(), ShiftRepository(), SettingsRepository());

    public OperatorShiftLifecycle Lifecycle() =>
        new(ShiftRepository(), new FakeSchedules(this), SettingsRepository(), TaskWorld.TenantClock(), Tasks.UnitOfWork());

    public GetMyAvailabilityHandler GetHandler() =>
        new(Tasks.Context(), Tasks.Authorization, Tasks.Caller(), Repository(), Composer(), Tasks.Clock());

    public ChangeMyAvailabilityHandler ChangeHandler() =>
        new(Tasks.Context(), Tasks.Authorization, Tasks.Warehouses(), Tasks.Caller(), Tasks.UnitOfWork(), Repository(), Lifecycle(),
            new OperatorStopsWorking(Tasks.Repository()), Composer(), Tasks.Clock(), new ChangeMyAvailabilityValidator());

    /// <summary>Las extensiones de turno (spec 2026-12-01 §4.6, S3), en el orden en que se registraron.</summary>
    public List<OperatorShiftExtension> Extensions { get; } = [];

    public ExtendMyShiftHandler ExtendHandler() =>
        new(Tasks.Context(), Tasks.Authorization, Tasks.Caller(), Tasks.UnitOfWork(), Repository(), ShiftRepository(), SettingsRepository(),
            Composer(), Tasks.Clock(), new ExtendMyShiftValidator());

    public ListOperatorShiftsHandler DayListHandler() =>
        new(Tasks.Context(), Tasks.Authorization, Tasks.Warehouses(), Tasks.Members(), ShiftRepository(), new FakeSchedules(this),
            TaskWorld.TenantClock(), Tasks.Clock(), new ListOperatorShiftsValidator());

    public ShiftCloser Closer() =>
        new(Tasks.UnitOfWork(), Repository(), ShiftRepository(), SettingsRepository(), new OperatorStopsWorking(Tasks.Repository()));

    public ListWarehouseOperatorsHandler BoardHandler() =>
        new(Tasks.Context(), Tasks.Authorization, Tasks.Warehouses(), Tasks.Members(), Repository(), ShiftRepository(), SettingsRepository());

    private sealed class FakeShifts(AvailabilityWorld world) : IOperatorShiftRepository
    {
        public Task<OperatorShift?> FindLatestAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
            Task.FromResult(world.Shifts.Where(shift => shift.MemberId == memberId).OrderByDescending(shift => shift.StartedAt).FirstOrDefault());

        public Task<OperatorShift?> LockOpenAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)
        {
            world.Tasks.Log.Add("lock-open-shift");
            return Task.FromResult(world.Shifts.Find(shift => shift.MemberId == memberId && shift.IsOpen));
        }

        public void Add(OperatorShift shift) => world.Shifts.Add(shift);

        public void AddExtension(OperatorShiftExtension extension) => world.Extensions.Add(extension);

        public Task<IReadOnlyDictionary<Guid, IReadOnlyList<OperatorShiftExtension>>> ListExtensionsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> shiftIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<OperatorShiftExtension>>>(
                world.Extensions
                    .Where(extension => shiftIds.Contains(extension.OperatorShiftId))
                    .GroupBy(extension => extension.OperatorShiftId)
                    .ToDictionary(group => group.Key, group => (IReadOnlyList<OperatorShiftExtension>)[.. group.OrderBy(extension => extension.OccurredAt)]));

        public Task<IReadOnlyList<OperatorShift>> ListOfDayAsync(
            Guid tenantId, Guid warehouseId, DateOnly day, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<OperatorShift>>(
                [.. world.Shifts.Where(shift => shift.WarehouseId == warehouseId && shift.BusinessDay == day).OrderBy(shift => shift.StartedAt)]);

        public Task<IReadOnlyDictionary<Guid, OperatorShift>> ListOpenAsync(
            Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, OperatorShift>>(
                world.Shifts.Where(shift => shift.IsOpen && memberIds.Contains(shift.MemberId)).ToDictionary(shift => shift.MemberId));

        public Task<IReadOnlyList<DueOperatorShift>> ListDueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken)
        {
            int grace = world.Settings?.ShiftGraceMinutes ?? WmsSettings.DefaultShiftGraceMinutes;
            return Task.FromResult<IReadOnlyList<DueOperatorShift>>(
            [
                .. world.Shifts
                    .Where(shift => shift.IsDue(now, grace))
                    .OrderBy(shift => shift.ClosesAt(grace))
                    .Take(limit)
                    .Select(shift => new DueOperatorShift(shift.TenantId, shift.MemberId, shift.Id, shift.ClosesAt(grace))),
            ]);
        }

        public Task<DateTimeOffset?> NextDueAsync(CancellationToken cancellationToken)
        {
            int grace = world.Settings?.ShiftGraceMinutes ?? WmsSettings.DefaultShiftGraceMinutes;
            return Task.FromResult(world.Shifts.Where(shift => shift.IsOpen).Select(shift => (DateTimeOffset?)shift.ClosesAt(grace)).Min());
        }
    }

    private sealed class FakeSchedules(AvailabilityWorld world) : IWarehouseShiftScheduleRepository
    {
        public Task<WarehouseShiftSchedule?> FindAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
            Task.FromResult(world.Schedules.GetValueOrDefault(warehouseId));

        public Task<WarehouseShiftSchedule?> FindForUpdateAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
            FindAsync(tenantId, warehouseId, cancellationToken);

        public void Add(WarehouseShiftSchedule schedule) => world.Schedules[schedule.WarehouseId] = schedule;
    }

    private sealed class FakeSettings(AvailabilityWorld world) : IWmsSettingsRepository
    {
        public Task<WmsSettings?> FindAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(world.Settings);

        public Task<WmsSettings?> FindForUpdateAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(world.Settings);

        public void Add(WmsSettings settings) => world.Settings = settings;
    }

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
