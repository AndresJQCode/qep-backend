using System.Globalization;
using Modules.Wms.Domain.Shifts;

namespace Modules.Wms.UnitTests.Shifts;

/// <summary>Spec 2026-12-01 §4.3: el horario de una bodega se reemplaza entero, conserva los ids de los turnos que siguen y sólo sube la
/// versión si algo cambió.</summary>
public sealed class WarehouseShiftScheduleTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Warehouse = Guid.Parse("01900000-0000-7000-8000-0000000000aa");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);

    private static ShiftDefinition Define(Guid? id, string name, string startsAt, string endsAt, params DayOfWeek[] days) =>
        new(id, name, TimeOnly.Parse(startsAt, CultureInfo.InvariantCulture), TimeOnly.Parse(endsAt, CultureInfo.InvariantCulture), days);

    [Fact]
    public void ANewScheduleIsEmptyAtVersionZero()
    {
        var schedule = WarehouseShiftSchedule.Create(Tenant, Warehouse, Now);

        Assert.Equal((0L, (string?)null), (schedule.Version, schedule.TimeZone));
        Assert.Empty(schedule.Shifts);
    }

    [Fact]
    public void ReplacingAddsInOrderAndBumpsTheVersionOnce()
    {
        var schedule = WarehouseShiftSchedule.Create(Tenant, Warehouse, Now);

        var changed = schedule.Replace(
            "America/Bogota",
            [Define(null, " Mañana ", "06:00", "14:00", DayOfWeek.Tuesday, DayOfWeek.Monday), Define(null, "Tarde", "14:00", "22:00", DayOfWeek.Monday)],
            Now);

        Assert.True(changed);
        Assert.Equal(1, schedule.Version);
        Assert.Equal("America/Bogota", schedule.TimeZone);
        Assert.Equal(["Mañana", "Tarde"], schedule.Shifts.Select(shift => shift.Name));
        Assert.Equal([0, 1], schedule.Shifts.Select(shift => (int)shift.Position));
        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Tuesday], schedule.Shifts[0].DaysOfWeek);
        Assert.All(schedule.Shifts, shift => Assert.Equal((Tenant, Warehouse), (shift.TenantId, shift.WarehouseId)));
    }

    [Fact]
    public void RepeatingTheSameScheduleDoesNotBumpTheVersion()
    {
        var schedule = WarehouseShiftSchedule.Create(Tenant, Warehouse, Now);
        schedule.Replace(null, [Define(null, "Mañana", "06:00", "14:00", DayOfWeek.Monday)], Now);
        var id = schedule.Shifts[0].Id;

        var changed = schedule.Replace(null, [Define(id, "Mañana", "06:00", "14:00", DayOfWeek.Monday)], Now.AddMinutes(5));

        Assert.False(changed);
        Assert.Equal(1, schedule.Version);
    }

    [Fact]
    public void AnEmptyPutOnANewScheduleChangesNothing()
    {
        var schedule = WarehouseShiftSchedule.Create(Tenant, Warehouse, Now);

        Assert.False(schedule.Replace(null, [], Now));
        Assert.Equal(0, schedule.Version);
    }

    [Fact]
    public void KeptShiftsKeepTheirIdAndMissingOnesAreRemoved()
    {
        var schedule = WarehouseShiftSchedule.Create(Tenant, Warehouse, Now);
        schedule.Replace(null, [Define(null, "Mañana", "06:00", "14:00", DayOfWeek.Monday), Define(null, "Tarde", "14:00", "22:00", DayOfWeek.Monday)], Now);
        var (morning, afternoon) = (schedule.Shifts[0].Id, schedule.Shifts[1].Id);

        var changed = schedule.Replace(
            null, [Define(null, "Noche", "22:00", "06:00", DayOfWeek.Monday), Define(morning, "Mañana", "07:00", "15:00", DayOfWeek.Monday)], Now);

        Assert.True(changed);
        Assert.Equal(2, schedule.Version);
        Assert.Equal(["Noche", "Mañana"], schedule.Shifts.Select(shift => shift.Name));
        Assert.Equal(morning, schedule.Shifts[1].Id);
        Assert.Equal(new TimeOnly(7, 0), schedule.Shifts[1].StartsAt);
        Assert.DoesNotContain(schedule.Shifts, shift => shift.Id == afternoon);
    }

    [Fact]
    public void ReleasingNamesRemovesTheMissingAndParksTheRenamed()
    {
        var schedule = WarehouseShiftSchedule.Create(Tenant, Warehouse, Now);
        schedule.Replace(
            null,
            [Define(null, "Mañana", "06:00", "14:00", DayOfWeek.Monday), Define(null, "Tarde", "14:00", "22:00", DayOfWeek.Monday), Define(null, "Noche", "22:00", "06:00", DayOfWeek.Monday)],
            Now);
        var (morning, afternoon) = (schedule.Shifts[0].Id, schedule.Shifts[1].Id);
        var swap = new[] { Define(morning, "Tarde", "06:00", "14:00", DayOfWeek.Monday), Define(afternoon, "Mañana", "14:00", "22:00", DayOfWeek.Monday) };

        var released = schedule.ReleaseNames(swap);

        Assert.True(released);
        Assert.Equal(2, schedule.Shifts.Count);
        Assert.All(schedule.Shifts, shift => Assert.StartsWith("~", shift.Name, StringComparison.Ordinal));
        Assert.True(schedule.Replace(null, swap, Now));
        Assert.Equal(["Tarde", "Mañana"], schedule.Shifts.Select(shift => shift.Name));
    }

    [Fact]
    public void ReleasingAndReplacingWithOnlyDeletionsIsAChange()
    {
        var schedule = WarehouseShiftSchedule.Create(Tenant, Warehouse, Now);
        schedule.Replace(null, [Define(null, "Mañana", "06:00", "14:00", DayOfWeek.Monday), Define(null, "Tarde", "14:00", "22:00", DayOfWeek.Monday)], Now);
        var morning = schedule.Shifts[0].Id;
        var onlyMorning = new[] { Define(morning, "Mañana", "06:00", "14:00", DayOfWeek.Monday) };

        Assert.True(schedule.ReleaseNames(onlyMorning));
        Assert.True(schedule.Replace(null, onlyMorning, Now));
        Assert.Equal(2, schedule.Version);
        Assert.Equal([morning], schedule.Shifts.Select(shift => shift.Id));
    }

    [Fact]
    public void ReleasingAndReplacingWithNoShiftsIsAChange()
    {
        var schedule = WarehouseShiftSchedule.Create(Tenant, Warehouse, Now);
        schedule.Replace("America/Bogota", [Define(null, "Mañana", "06:00", "14:00", DayOfWeek.Monday)], Now);

        Assert.True(schedule.ReleaseNames([]));
        Assert.True(schedule.Replace("America/Bogota", [], Now));
        Assert.Equal(2, schedule.Version);
        Assert.Empty(schedule.Shifts);
    }

    [Fact]
    public void NothingToReleaseWhenNamesStay()
    {
        var schedule = WarehouseShiftSchedule.Create(Tenant, Warehouse, Now);
        schedule.Replace(null, [Define(null, "Mañana", "06:00", "14:00", DayOfWeek.Monday)], Now);
        var id = schedule.Shifts[0].Id;

        Assert.False(schedule.ReleaseNames([Define(id, "Mañana", "07:00", "15:00", DayOfWeek.Monday), Define(null, "Tarde", "15:00", "22:00", DayOfWeek.Monday)]));
        Assert.Equal("Mañana", schedule.Shifts[0].Name);
    }

    [Fact]
    public void ChangingOnlyTheTimeZoneIsAChange()
    {
        var schedule = WarehouseShiftSchedule.Create(Tenant, Warehouse, Now);
        schedule.Replace(null, [Define(null, "Mañana", "06:00", "14:00", DayOfWeek.Monday)], Now);
        var id = schedule.Shifts[0].Id;

        Assert.True(schedule.Replace("America/Santiago", [Define(id, "Mañana", "06:00", "14:00", DayOfWeek.Monday)], Now));
        Assert.Equal(2, schedule.Version);
    }

    [Fact]
    public void AnIdFromAnotherScheduleIsRefused()
    {
        var schedule = WarehouseShiftSchedule.Create(Tenant, Warehouse, Now);

        Assert.Throws<ArgumentException>(() => schedule.Replace(null, [Define(Guid.CreateVersion7(), "Mañana", "06:00", "14:00", DayOfWeek.Monday)], Now));
    }
}
