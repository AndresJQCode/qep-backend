using FluentValidation;
using Modules.Wms.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Shifts;
using Modules.Wms.UnitTests.Availability;
using Modules.Wms.UnitTests.Tasks;

namespace Modules.Wms.UnitTests.Shifts;

/// <summary>
/// Spec 2026-12-01 §7.4 (S3) con dobles en memoria: <c>POST /me/shift/extensions</c> extiende el turno abierto bajo el candado del operario,
/// la fila de disponibilidad y el turno (el orden de <c>wms.md</c>), registra la extensión y sube la versión de la disponibilidad. La Mañana
/// 06:00–14:00 del jueves en Bogotá (<see cref="TaskWorld.Start"/> es 07:00) avisa a las 19:15Z y cierra a las 19:30Z.
/// </summary>
public sealed class ExtendMyShiftHandlerTests
{
    private static readonly DateTimeOffset MorningEnds = new(2026, 11, 26, 19, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset MorningWarns = new(2026, 11, 26, 19, 15, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<AvailabilityWorld> OnShiftAsync()
    {
        var world = new AvailabilityWorld();
        var schedule = WarehouseShiftSchedule.Create(TaskWorld.Tenant, world.WarehouseId, TaskWorld.Start);
        schedule.Replace(null, [new ShiftDefinition(null, "Mañana", new TimeOnly(6, 0), new TimeOnly(14, 0), [DayOfWeek.Thursday])], TaskWorld.Start);
        world.Schedules[world.WarehouseId] = schedule;
        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);
        world.Tasks.Log.Clear();
        return world;
    }

    private static ExtendMyShiftCommand Command(DateTimeOffset? endsAt, string device = TaskWorld.Device) =>
        new(TaskWorld.Tenant, endsAt, device);

    [Fact]
    public async Task ExtendingInTheWindowMovesTheCloseAndBumpsTheVersionUnderTheLocks()
    {
        var world = await OnShiftAsync();
        var version = world.Rows[TaskWorld.Member].Version;
        world.Tasks.Now = MorningWarns.AddMinutes(1);

        var dto = await world.ExtendHandler().HandleAsync(Command(MorningEnds), Ct);

        var shift = Assert.Single(world.Shifts);
        Assert.Equal((MorningEnds.AddHours(1), 60), (shift.EndsAt, shift.ExtendedMinutes));
        var extension = Assert.Single(world.Extensions);
        Assert.Equal((shift.Id, TaskWorld.Member, 60, TaskWorld.Device), (extension.OperatorShiftId, extension.MemberId, extension.Minutes, extension.DeviceId));
        Assert.Equal(version + 1, world.Rows[TaskWorld.Member].Version);
        Assert.Equal((MorningEnds.AddHours(1), MorningEnds.AddHours(1).AddMinutes(30), 60), (dto.Shift!.EndsAt, dto.Shift.ClosesAt, dto.Shift.ExtendedMinutes));
        Assert.Equal(version + 1, dto.Version);
        Assert.Equal(
            ["begin", $"lock task-member:{TaskWorld.Member:D}", "lock-availability-row", "lock-open-shift", "save"],
            world.Tasks.Log.Where(step => step != "warehouse-tree"));
    }

    [Fact]
    public async Task AStaleEndsAtChangesNothing()
    {
        var world = await OnShiftAsync();
        world.Tasks.Now = MorningWarns.AddMinutes(1);
        await world.ExtendHandler().HandleAsync(Command(MorningEnds), Ct);
        var version = world.Rows[TaskWorld.Member].Version;
        world.Tasks.Log.Clear();

        var dto = await world.ExtendHandler().HandleAsync(Command(MorningEnds, "other-phone"), Ct);

        Assert.Single(world.Extensions);
        Assert.Equal((version, MorningEnds.AddHours(1)), (dto.Version, dto.Shift!.EndsAt));
        Assert.DoesNotContain("save", world.Tasks.Log);
    }

    [Fact]
    public async Task BeforeTheWarningIsNotDue()
    {
        var world = await OnShiftAsync();
        world.Tasks.Now = MorningWarns.AddMinutes(-1);

        var error = await Assert.ThrowsAsync<WmsDomainException>(() => world.ExtendHandler().HandleAsync(Command(MorningEnds), Ct));

        Assert.Equal(WmsErrorCodes.ShiftExtensionNotDue, error.Code);
        Assert.Empty(world.Extensions);
    }

    [Fact]
    public async Task OffShiftIsNotOpen()
    {
        var world = await OnShiftAsync();
        await world.ChangeHandler().HandleAsync(world.Command("OffShift"), Ct);
        world.Tasks.Now = MorningWarns.AddMinutes(1);

        var error = await Assert.ThrowsAsync<WmsDomainException>(() => world.ExtendHandler().HandleAsync(Command(MorningEnds), Ct));

        Assert.Equal(WmsErrorCodes.ShiftNotOpen, error.Code);
    }

    [Fact]
    public async Task WithoutARowIsNotOpen()
    {
        var world = new AvailabilityWorld();

        var error = await Assert.ThrowsAsync<WmsDomainException>(() => world.ExtendHandler().HandleAsync(Command(MorningEnds), Ct));

        Assert.Equal(WmsErrorCodes.ShiftNotOpen, error.Code);
    }

    // Spec §7.5 (S3): el tablero dice cuántas veces extendió y cuánto suman.
    [Fact]
    public async Task TheBoardCountsTheExtensions()
    {
        var world = await OnShiftAsync();
        world.Tasks.Now = MorningWarns.AddMinutes(1);
        await world.ExtendHandler().HandleAsync(Command(MorningEnds), Ct);
        world.Tasks.Now = MorningWarns.AddMinutes(61);
        await world.ExtendHandler().HandleAsync(Command(MorningEnds.AddHours(1)), Ct);

        var board = await world.BoardHandler().HandleAsync(new ListWarehouseOperatorsQuery(TaskWorld.Tenant, world.WarehouseId), Ct);

        var shift = Assert.Single(board.Operators).Shift!;
        Assert.Equal((2, 120, MorningEnds.AddHours(2)), (shift.Extensions, shift.ExtendedMinutes, shift.EndsAt));
    }

    [Fact]
    public async Task AMissingEndsAtOrDeviceIsAValidationError()
    {
        var world = await OnShiftAsync();

        var error = await Assert.ThrowsAsync<ValidationException>(() => world.ExtendHandler().HandleAsync(Command(null, " "), Ct));

        Assert.Equal(["deviceId", "endsAt"], error.Errors.Select(failure => failure.PropertyName).Distinct().Order(StringComparer.Ordinal));
    }
}
