using Modules.Wms.Application;
using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Shifts;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.UnitTests.Availability;
using Modules.Wms.UnitTests.Tasks;

namespace Modules.Wms.UnitTests.Shifts;

/// <summary>
/// Spec 2026-12-01 §5.3 con dobles en memoria: el cierre automático de un turno vencido toma el candado del operario, la fila de
/// disponibilidad y el turno, en ese orden, revalida, pasa a <c>OffShift</c> por <see cref="AvailabilitySource.System"/> y suelta la oferta
/// pendiente, igual que un cierre manual. <see cref="TaskWorld.Start"/> es jueves 07:00 en Bogotá; la Mañana 06:00–14:00 cierra a las 19:30Z.
/// </summary>
public sealed class ShiftCloserTests
{
    private static readonly DateTimeOffset MorningCloses = new(2026, 11, 26, 19, 30, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(AvailabilityWorld World, OperatorShift Shift)> OnShiftAsync(bool withSchedule = true)
    {
        var world = new AvailabilityWorld();
        if (withSchedule)
        {
            var schedule = WarehouseShiftSchedule.Create(TaskWorld.Tenant, world.WarehouseId, TaskWorld.Start);
            schedule.Replace(null, [new ShiftDefinition(null, "Mañana", new TimeOnly(6, 0), new TimeOnly(14, 0), [DayOfWeek.Thursday])], TaskWorld.Start);
            world.Schedules[world.WarehouseId] = schedule;
        }

        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);
        world.Tasks.Log.Clear();
        return (world, Assert.Single(world.Shifts));
    }

    private static DueOperatorShift Due(OperatorShift shift, DateTimeOffset closesAt) => new(shift.TenantId, shift.MemberId, shift.Id, closesAt);

    [Fact]
    public async Task ClosesAfterTheGraceAsShiftEndUnderTheLocksInOrder()
    {
        var (world, shift) = await OnShiftAsync();

        var closed = await world.Closer().CloseAsync(Due(shift, MorningCloses), MorningCloses, Ct);

        Assert.True(closed);
        Assert.Equal(((DateTimeOffset?)MorningCloses, (ShiftEndReason?)ShiftEndReason.ShiftEnd), (shift.EndedAt, shift.EndReason));
        var row = world.Rows[TaskWorld.Member];
        Assert.Equal((OperatorAvailabilityState.OffShift, (string?)null, 2L), (row.State, row.DeviceId, row.Version));
        var entry = world.History[^1];
        Assert.Equal((OperatorAvailabilityState.OffShift, AvailabilitySource.System, (string?)null), (entry.State, entry.Source, entry.DeviceId));
        Assert.Equal(
            ["begin", $"lock task-member:{TaskWorld.Member:D}", "lock-availability-row", "lock-open-shift", "save"],
            world.Tasks.Log.Where(step => step != "warehouse-tree"));
    }

    [Fact]
    public async Task BeforeTheCloseNothingChanges()
    {
        var (world, shift) = await OnShiftAsync();

        var closed = await world.Closer().CloseAsync(Due(shift, MorningCloses), MorningCloses.AddSeconds(-1), Ct);

        Assert.False(closed);
        Assert.True(shift.IsOpen);
        Assert.Equal(OperatorAvailabilityState.Available, world.Rows[TaskWorld.Member].State);
        Assert.DoesNotContain("save", world.Tasks.Log);
    }

    // La tolerancia se lee al cerrar: una tolerancia mayor que la de la lista saca el turno (spec §4.4).
    [Fact]
    public async Task ALongerGraceReadUnderTheLockKeepsItOpen()
    {
        var (world, shift) = await OnShiftAsync();
        world.Settings = Domain.Inbound.WmsSettings.Create(TaskWorld.Tenant, TaskWorld.Start);
        world.Settings.SetShiftLimits(60, 600);

        Assert.False(await world.Closer().CloseAsync(Due(shift, MorningCloses), MorningCloses, Ct));
        Assert.True(shift.IsOpen);
    }

    [Fact]
    public async Task AShiftThatIsNoLongerTheOpenOneIsLeftAlone()
    {
        var (world, shift) = await OnShiftAsync();
        var other = new DueOperatorShift(shift.TenantId, shift.MemberId, Guid.CreateVersion7(), MorningCloses);

        Assert.False(await world.Closer().CloseAsync(other, MorningCloses, Ct));
        Assert.True(shift.IsOpen);
    }

    [Fact]
    public async Task MaxDurationClosesAsMaxDurationWithoutGrace()
    {
        var (world, shift) = await OnShiftAsync(withSchedule: false);
        var at = TaskWorld.Start.AddHours(10);

        Assert.True(await world.Closer().CloseAsync(Due(shift, at), at, Ct));
        Assert.Equal((ShiftEndReason?)ShiftEndReason.MaxDuration, shift.EndReason);
    }

    [Fact]
    public async Task APausedOperatorIsClosedToo()
    {
        var (world, shift) = await OnShiftAsync();
        world.Tasks.Now = TaskWorld.Start.AddHours(1);
        await world.ChangeHandler().HandleAsync(world.Command("Paused", "Meal"), Ct);

        Assert.True(await world.Closer().CloseAsync(Due(shift, MorningCloses), MorningCloses, Ct));
        Assert.Equal((OperatorAvailabilityState.OffShift, (PauseReason?)null), (world.Rows[TaskWorld.Member].State, world.Rows[TaskWorld.Member].PauseReason));
    }

    [Fact]
    public async Task ThePendingOfferIsReleasedLikeAManualClose()
    {
        var (world, shift) = await OnShiftAsync();
        var offered = world.Tasks.AddTask();
        offered.OfferTo(TaskWorld.Member, TaskWorld.Start);

        await world.Closer().CloseAsync(Due(shift, MorningCloses), MorningCloses, Ct);

        Assert.Equal((WarehouseTaskStatus.Ready, (Guid?)null), (offered.Status, offered.AssignedMemberId));
        Assert.Equal(AutoAssignmentPolicy.OfferReleased, offered.Events[^1].Detail);
    }

    // Spec 2026-12-01 (disponibilidad) §4.7: un cierre del sistema hace correr el plazo del reclamo desde el cierre, igual que el PUT que sale
    // a mano. La tarea sigue suya (no es un Unclaim) y el orden de candados es operario → fila → turno → tarea.
    [Fact]
    public async Task AutoCloseStartsTheClaimLeaseLikeAManualClose()
    {
        var (world, shift) = await OnShiftAsync();
        var task = world.Tasks.AddTask();
        task.Claim(TaskWorld.Member, TaskWorld.Device, TaskWorld.Start);
        var version = task.Version;
        world.Tasks.Log.Clear();

        Assert.True(await world.Closer().CloseAsync(Due(shift, MorningCloses), MorningCloses, Ct));

        Assert.Equal((WarehouseTaskStatus.InProgress, (Guid?)TaskWorld.Member), (task.Status, task.ClaimedByMemberId));
        Assert.Equal(MorningCloses.AddMinutes(15), task.LeaseExpiresAt);
        Assert.Equal(version, task.Version);
        Assert.Equal(
            ["begin", $"lock task-member:{TaskWorld.Member:D}", "lock-availability-row", "lock-open-shift", "lock-task", "load-task", "save"],
            world.Tasks.Log.Where(step => step != "warehouse-tree"));
    }

    // Un pod viejo (sin turnos) cerró y abrió otra sesión en la fila sin tocar el turno: el turno abierto es de la sesión anterior. Como en
    // el composer, sólo cuenta si su inicio es el de la fila; se cierra ese turno viejo y la sesión nueva sigue (ni versión ni historial).
    [Fact]
    public async Task AShiftOfAnEarlierSessionDoesNotCloseTheNewOne()
    {
        var (world, shift) = await OnShiftAsync();
        var row = world.Rows[TaskWorld.Member];
        row.Change(OperatorAvailabilityState.OffShift, null, null, TaskWorld.Device, AvailabilitySource.Operator, TaskWorld.Start.AddHours(1));
        row.Change(OperatorAvailabilityState.Available, null, world.WarehouseId, TaskWorld.Device, AvailabilitySource.Operator, TaskWorld.Start.AddHours(2));
        var (version, history) = (row.Version, world.History.Count);

        await world.Closer().CloseAsync(Due(shift, MorningCloses), MorningCloses, Ct);

        Assert.Equal((OperatorAvailabilityState.Available, version, history), (row.State, row.Version, world.History.Count));
        Assert.False(shift.IsOpen);
    }

    // Una carrera dejó la fila fuera de turno con el turno abierto: se cierra el turno y la fila no cambia (ni versión ni historial).
    [Fact]
    public async Task AlreadyOffShiftOnlyClosesTheShift()
    {
        var (world, shift) = await OnShiftAsync();
        var row = world.Rows[TaskWorld.Member];
        row.Change(OperatorAvailabilityState.OffShift, null, null, null, AvailabilitySource.System, TaskWorld.Start.AddHours(1));
        var version = row.Version;
        var history = world.History.Count;

        Assert.True(await world.Closer().CloseAsync(Due(shift, MorningCloses), MorningCloses, Ct));
        Assert.Equal((version, history), (row.Version, world.History.Count));
        Assert.False(shift.IsOpen);
    }
}
