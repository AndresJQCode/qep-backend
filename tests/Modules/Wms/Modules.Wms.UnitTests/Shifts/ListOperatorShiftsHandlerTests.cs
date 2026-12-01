using FluentValidation;
using Modules.Wms.Application;
using Modules.Wms.Domain.Shifts;
using Modules.Wms.UnitTests.Availability;
using Modules.Wms.UnitTests.Tasks;

namespace Modules.Wms.UnitTests.Shifts;

/// <summary>
/// Spec 2026-12-01 §7.5 (S3) con dobles en memoria: <c>GET /warehouses/{id}/operator-shifts?day=</c> lista los turnos que pertenecen a ese día
/// en la bodega donde se iniciaron, con sus extensiones; sin <c>day</c>, el hoy de la zona efectiva (Bogotá en <see cref="TaskWorld"/>).
/// <see cref="TaskWorld.Start"/> es jueves 2026-11-26 07:00 en Bogotá.
/// </summary>
public sealed class ListOperatorShiftsHandlerTests
{
    private static readonly DateOnly Thursday = new(2026, 11, 26);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ListOperatorShiftsQuery Query(Guid warehouse, string? day) => new(TaskWorld.Tenant, warehouse, day);

    [Fact]
    public async Task WithoutADayItIsTodayInTheWarehouseZone()
    {
        var world = new AvailabilityWorld();
        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);

        var list = await world.DayListHandler().HandleAsync(Query(world.WarehouseId, null), Ct);

        Assert.Equal((world.WarehouseId, Thursday, "America/Bogota"), (list.WarehouseId, list.Day, list.TimeZone));
        var item = Assert.Single(list.Items);
        var shift = Assert.Single(world.Shifts);
        // Bodega sin horario: MaxDuration sin la marca de fuera de horario.
        Assert.Equal((shift.Id, TaskWorld.Member, (string?)null, false), (item.Id, item.MemberId, item.ShiftName, item.OutOfSchedule));
        Assert.Equal((TaskWorld.Start, shift.ScheduledEndsAt, shift.EndsAt, (DateTimeOffset?)null, (string?)null), (item.StartedAt, item.ScheduledEndsAt, item.EndsAt, item.EndedAt, item.EndReason));
        Assert.Empty(item.Extensions);
    }

    [Fact]
    public async Task AnotherDayIsEmptyAndTheExtensionsComeInOrder()
    {
        var world = new AvailabilityWorld();
        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);
        var shift = Assert.Single(world.Shifts);
        world.Tasks.Now = shift.WarnAt(30).AddMinutes(1);
        await world.ExtendHandler().HandleAsync(new ExtendMyShiftCommand(TaskWorld.Tenant, shift.EndsAt, TaskWorld.Device), Ct);
        await world.ChangeHandler().HandleAsync(world.Command("OffShift"), Ct);

        var friday = await world.DayListHandler().HandleAsync(Query(world.WarehouseId, "2026-11-27"), Ct);
        var thursday = await world.DayListHandler().HandleAsync(Query(world.WarehouseId, "2026-11-26"), Ct);

        Assert.Empty(friday.Items);
        var item = Assert.Single(thursday.Items);
        Assert.Equal(nameof(ShiftEndReason.Operator), item.EndReason);
        var extension = Assert.Single(item.Extensions);
        Assert.Equal((60, shift.ScheduledEndsAt, shift.ScheduledEndsAt.AddHours(1)), (extension.Minutes, extension.PreviousEndsAt, extension.NewEndsAt));
    }

    [Theory]
    [InlineData("26/11/2026")]
    [InlineData("2026-13-01")]
    [InlineData("hoy")]
    public async Task ADayThatIsNotADateIsAValidationError(string day)
    {
        var world = new AvailabilityWorld();

        var error = await Assert.ThrowsAsync<ValidationException>(() => world.DayListHandler().HandleAsync(Query(world.WarehouseId, day), Ct));

        Assert.Equal(["day"], error.Errors.Select(failure => failure.PropertyName).Distinct());
    }

    // Como los demás handlers: la bodega ajena es 403 antes que el 422 del día (un 422 confirmaría que la ruta llegó a validar).
    [Fact]
    public async Task AForeignWarehouseIs403BeforeABadDay()
    {
        var world = new AvailabilityWorld();

        var error = await Assert.ThrowsAsync<BuildingBlocks.Application.RequestForbiddenException>(
            () => world.DayListHandler().HandleAsync(Query(Guid.CreateVersion7(), "hoy"), Ct));

        Assert.Equal("authorization.denied", error.Code);
    }
}
