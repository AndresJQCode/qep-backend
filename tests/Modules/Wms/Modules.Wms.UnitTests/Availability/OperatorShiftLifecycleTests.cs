using Modules.Wms.Application;
using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Shifts;
using Modules.Wms.UnitTests.Tasks;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>
/// Spec 2026-12-01 §4.6 (S2) con dobles en memoria: el <c>PUT /me/availability</c> que inicia turno lo abre con el turno vigente de la bodega
/// (Bogotá; <see cref="TaskWorld.Start"/> es jueves 07:00), el que sale lo cierra con <c>Operator</c>, pausar o volver no lo toca, y el turno
/// sale en <c>shift</c> y en el tablero. Lo que depende de la base lo prueban las de integración.
/// </summary>
public sealed class OperatorShiftLifecycleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Schedule(AvailabilityWorld world, string name, int fromHour, int toHour)
    {
        var schedule = WarehouseShiftSchedule.Create(TaskWorld.Tenant, world.WarehouseId, TaskWorld.Start);
        schedule.Replace(null, [new ShiftDefinition(null, name, new TimeOnly(fromHour, 0), new TimeOnly(toHour, 0), [DayOfWeek.Thursday])], TaskWorld.Start);
        world.Schedules[world.WarehouseId] = schedule;
    }

    [Fact]
    public async Task StartingInsideAShiftOpensItUnderTheOperatorAndRowLocks()
    {
        var world = new AvailabilityWorld();
        Schedule(world, "Mañana", 6, 14);

        var dto = await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);

        var shift = Assert.Single(world.Shifts);
        Assert.Equal(("Mañana", ShiftEndKind.Schedule, false, true), (shift.ShiftName, shift.EndKind, shift.OutOfSchedule, shift.IsOpen));
        Assert.Equal((TaskWorld.Start, world.WarehouseId), (shift.StartedAt, shift.WarehouseId));
        var summary = dto.Shift!;
        Assert.Equal(((Guid?)shift.Id, "Mañana", (DateOnly?)new DateOnly(2026, 11, 26), (bool?)false), (summary.Id, summary.Name, summary.BusinessDay, summary.OutOfSchedule));
        Assert.Equal("Schedule", summary.EndKind);
        Assert.Equal(new DateTimeOffset(2026, 11, 26, 19, 0, 0, TimeSpan.Zero), summary.EndsAt);
        Assert.Equal(new DateTimeOffset(2026, 11, 26, 19, 30, 0, TimeSpan.Zero), summary.ClosesAt);
        Assert.Equal(new DateTimeOffset(2026, 11, 26, 19, 15, 0, TimeSpan.Zero), summary.WarnAt);
        Assert.Equal((0, (string?)null), (summary.ExtendedMinutes, summary.EndReason));
        Assert.Equal(
            ["begin", $"lock task-member:{TaskWorld.Member:D}", "lock-availability-row", "lock-open-shift", "save"],
            world.Tasks.Log.Where(step => step != "warehouse-tree"));
    }

    [Fact]
    public async Task StartingOutsideTheScheduleIsMarkedAndEndsAtTheMaxDuration()
    {
        var world = new AvailabilityWorld();
        Schedule(world, "Tarde", 14, 22);
        world.Settings = WmsSettings.Create(TaskWorld.Tenant, TaskWorld.Start);
        world.Settings.SetShiftLimits(30, 480);

        var dto = await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);

        var shift = Assert.Single(world.Shifts);
        Assert.Equal(((string?)null, ShiftEndKind.MaxDuration, true), (shift.ShiftName, shift.EndKind, shift.OutOfSchedule));
        Assert.Equal(TaskWorld.Start.AddHours(8), shift.EndsAt);
        Assert.Equal(("MaxDuration", (bool?)true, (DateTimeOffset?)TaskWorld.Start.AddHours(8)), (dto.Shift!.EndKind, dto.Shift.OutOfSchedule, dto.Shift.ClosesAt));
        Assert.Null(dto.Shift.Name);
    }

    [Fact]
    public async Task AWarehouseWithoutShiftsIsMaxDurationWithoutTheMark()
    {
        var world = new AvailabilityWorld();

        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);

        var shift = Assert.Single(world.Shifts);
        Assert.Equal((ShiftEndKind.MaxDuration, false, TaskWorld.Start.AddHours(10)), (shift.EndKind, shift.OutOfSchedule, shift.EndsAt));
    }

    [Fact]
    public async Task PausingAndComingBackKeepTheSameShift()
    {
        var world = new AvailabilityWorld();
        Schedule(world, "Mañana", 6, 14);
        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);
        world.Tasks.Now = TaskWorld.Start.AddMinutes(30);
        await world.ChangeHandler().HandleAsync(world.Command("Paused", "Meal"), Ct);
        world.Tasks.Now = TaskWorld.Start.AddMinutes(60);

        var dto = await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);

        var shift = Assert.Single(world.Shifts);
        Assert.True(shift.IsOpen);
        Assert.Equal((Guid?)shift.Id, dto.Shift!.Id);
    }

    [Fact]
    public async Task GoingOffShiftClosesItAsOperator()
    {
        var world = new AvailabilityWorld();
        Schedule(world, "Mañana", 6, 14);
        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);
        world.Tasks.Now = TaskWorld.Start.AddHours(2);
        world.Tasks.Log.Clear();

        var dto = await world.ChangeHandler().HandleAsync(world.Command("OffShift"), Ct);

        var shift = Assert.Single(world.Shifts);
        Assert.Equal(((DateTimeOffset?)TaskWorld.Start.AddHours(2), (ShiftEndReason?)ShiftEndReason.Operator), (shift.EndedAt, shift.EndReason));
        Assert.Equal(("Operator", (DateTimeOffset?)TaskWorld.Start.AddHours(2)), (dto.Shift!.EndReason, dto.Shift.EndedAt));
        Assert.Equal(
            ["begin", $"lock task-member:{TaskWorld.Member:D}", "lock-availability-row", "lock-open-shift", "save"],
            world.Tasks.Log.Where(step => step != "warehouse-tree"));
    }

    // Un turno que quedó abierto con la fila fuera de turno (una carrera o un despliegue a medias) se cierra antes de abrir el nuevo, y ese
    // cierre se manda primero: EF no conoce el orden que pide el índice único parcial.
    [Fact]
    public async Task OnlyOneOpenShiftPerMember()
    {
        var world = new AvailabilityWorld();
        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);
        world.Rows[TaskWorld.Member].Change(
            OperatorAvailabilityState.OffShift, null, null, null, AvailabilitySource.System, TaskWorld.Start.AddHours(1));
        var stale = Assert.Single(world.Shifts);
        world.Tasks.Now = TaskWorld.Start.AddHours(2);
        world.Tasks.Log.Clear();

        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);

        Assert.Single(world.Shifts, shift => shift.IsOpen);
        Assert.Equal(((DateTimeOffset?)TaskWorld.Start.AddHours(2), (ShiftEndReason?)ShiftEndReason.Operator), (stale.EndedAt, stale.EndReason));
        Assert.Contains("flush", world.Tasks.Log);
    }

    [Fact]
    public async Task AShiftFromBeforeTheCardHasNoRecordAndTheNewFieldsGoNull()
    {
        var world = new AvailabilityWorld();
        var row = OperatorAvailability.Create(TaskWorld.Tenant, TaskWorld.Member, TaskWorld.Start);
        row.Change(OperatorAvailabilityState.Available, null, world.WarehouseId, TaskWorld.Device, AvailabilitySource.Operator, TaskWorld.Start);
        world.Rows[TaskWorld.Member] = row;

        var dto = await world.GetHandler().HandleAsync(new GetMyAvailabilityQuery(TaskWorld.Tenant), Ct);

        Assert.Equal(TaskWorld.Start, dto.Shift!.StartedAt);
        Assert.Equal(((Guid?)null, (string?)null, (bool?)null, (DateTimeOffset?)null, 0), (dto.Shift.Id, dto.Shift.EndKind, dto.Shift.OutOfSchedule, dto.Shift.WarnAt, dto.Shift.ExtendedMinutes));
    }

    [Fact]
    public async Task TheBoardShowsTheOpenShiftAndNothingForWhoIsOffShift()
    {
        var world = new AvailabilityWorld();
        Schedule(world, "Tarde", 14, 22);
        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);

        var board = await world.BoardHandler().HandleAsync(new ListWarehouseOperatorsQuery(TaskWorld.Tenant, world.WarehouseId), Ct);

        var shift = Assert.Single(board.Operators).Shift!;
        Assert.Equal(((string?)null, true, TaskWorld.Start, TaskWorld.Start.AddHours(10)), (shift.Name, shift.OutOfSchedule, shift.StartedAt, shift.ClosesAt));
        Assert.Equal((new DateOnly(2026, 11, 26), 0), (shift.BusinessDay, shift.ExtendedMinutes));

        await world.ChangeHandler().HandleAsync(world.Command("OffShift"), Ct);
        var after = await world.BoardHandler().HandleAsync(new ListWarehouseOperatorsQuery(TaskWorld.Tenant, world.WarehouseId), Ct);

        Assert.Null(Assert.Single(after.Operators).Shift);
    }
}
