using System.Globalization;
using Modules.Wms.Domain.Shifts;

namespace Modules.Wms.UnitTests.Shifts;

/// <summary>Spec 2026-12-01 §4.3 y §4.5: el turno vigente al pulsar «Iniciar turno», el día al que pertenece, su fin, su cierre y su aviso.
/// Puro, con zonas reales: <c>America/Bogota</c> (sin horario de verano) y <c>America/Santiago</c> (con cambios de hora). El martes
/// 2026-12-01 es el día de referencia.</summary>
public sealed class ShiftScheduleCalculatorTests
{
    private static readonly TimeZoneInfo Bogota = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");
    private static readonly TimeZoneInfo Santiago = TimeZoneInfo.FindSystemTimeZoneById("America/Santiago");

    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Warehouse = Guid.Parse("01900000-0000-7000-8000-0000000000aa");

    private static readonly DayOfWeek[] Weekdays =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];

    private static readonly DayOfWeek[] EveryDay = [.. Weekdays, DayOfWeek.Saturday, DayOfWeek.Sunday];

    private static WarehouseShift Shift(string name, string startsAt, string endsAt, params DayOfWeek[] days) =>
        WarehouseShift.Create(Guid.CreateVersion7(), Tenant, Warehouse, name, TimeOnly.Parse(startsAt, CultureInfo.InvariantCulture), TimeOnly.Parse(endsAt, CultureInfo.InvariantCulture), days, 0);

    /// <summary>Hora de pared de Bogotá (UTC−5) como instante.</summary>
    private static DateTimeOffset BogotaAt(int day, int hour, int minute = 0) => new(2026, 12, day, hour, minute, 0, TimeSpan.FromHours(-5));

    [Fact]
    public void ShiftThatEndsBeforeItStartsCrossesMidnight()
    {
        Assert.True(Shift("Noche", "22:00", "06:00", DayOfWeek.Monday).CrossesMidnight);
        Assert.False(Shift("Mañana", "06:00", "14:00", DayOfWeek.Monday).CrossesMidnight);
    }

    [Fact]
    public void StartingInsideAShiftTakesItWithItsEnd()
    {
        var morning = Shift("Mañana", "06:00", "14:00", Weekdays);

        var opened = ShiftScheduleCalculator.Resolve([morning], Bogota, BogotaAt(1, 6, 10), graceMinutes: 30, maxShiftMinutes: 600);

        Assert.Equal((morning.Id, "Mañana", ShiftEndKind.Schedule, false), (opened.ScheduleShiftId, opened.Name, opened.EndKind, opened.OutOfSchedule));
        Assert.Equal(new DateOnly(2026, 12, 1), opened.BusinessDay);
        Assert.Equal(BogotaAt(1, 14), opened.EndsAt);
        Assert.Equal(BogotaAt(1, 14, 30), opened.ClosesAt(30));
        Assert.Equal(BogotaAt(1, 14, 15), opened.WarnAt(30));
    }

    [Fact]
    public void NightShiftAtOneBelongsToTheDayItStarted()
    {
        var night = Shift("Noche", "22:00", "06:00", Weekdays);

        // Sábado 01:30: la ocurrencia es la del viernes (L − 1).
        var opened = ShiftScheduleCalculator.Resolve([night], Bogota, BogotaAt(5, 1, 30), 30, 600);

        Assert.Equal(("Noche", ShiftEndKind.Schedule), (opened.Name, opened.EndKind));
        Assert.Equal(new DateOnly(2026, 12, 4), opened.BusinessDay);
        Assert.Equal(BogotaAt(5, 6), opened.EndsAt);
        Assert.Equal(BogotaAt(5, 6, 30), opened.ClosesAt(30));
    }

    [Fact]
    public void SundayWithoutNightIsOutOfSchedule()
    {
        var night = Shift("Noche", "22:00", "06:00", Weekdays);

        // Lunes 01:30: el domingo no tiene Noche.
        var opened = ShiftScheduleCalculator.Resolve([night], Bogota, BogotaAt(7, 1, 30), 30, 600);

        Assert.Equal((ShiftEndKind.MaxDuration, true), (opened.EndKind, opened.OutOfSchedule));
        Assert.Null(opened.ScheduleShiftId);
        Assert.Null(opened.Name);
        Assert.Equal(new DateOnly(2026, 12, 7), opened.BusinessDay);
        Assert.Equal(BogotaAt(7, 11, 30), opened.EndsAt);
        // Sin tolerancia encima: la decisión 6 dice «al cumplirse».
        Assert.Equal(BogotaAt(7, 11, 30), opened.ClosesAt(30));
    }

    [Fact]
    public void EarlyStartWithinTheGraceTakesTheShift()
    {
        var morning = Shift("Mañana", "06:00", "14:00", Weekdays);

        var early = ShiftScheduleCalculator.Resolve([morning], Bogota, BogotaAt(1, 5, 45), 30, 600);
        var tooEarly = ShiftScheduleCalculator.Resolve([morning], Bogota, BogotaAt(1, 5, 29), 30, 600);

        Assert.Equal(("Mañana", false, new DateOnly(2026, 12, 1)), (early.Name, early.OutOfSchedule, early.BusinessDay));
        Assert.Equal(BogotaAt(1, 14), early.EndsAt);
        Assert.Equal((ShiftEndKind.MaxDuration, true), (tooEarly.EndKind, tooEarly.OutOfSchedule));
    }

    [Fact]
    public void AShiftAlreadyRunningWinsOverTheNextEarlyStart()
    {
        var morning = Shift("Mañana", "06:00", "14:00", Weekdays);
        var afternoon = Shift("Tarde", "14:00", "22:00", Weekdays);

        var opened = ShiftScheduleCalculator.Resolve([afternoon, morning], Bogota, BogotaAt(1, 13, 50), 30, 600);

        Assert.Equal("Mañana", opened.Name);
    }

    [Fact]
    public void WarehouseWithoutShiftsUsesTheMaxDurationWithoutTheMark()
    {
        var opened = ShiftScheduleCalculator.Resolve([], Bogota, BogotaAt(2, 8), 30, 600);

        Assert.Equal((ShiftEndKind.MaxDuration, false), (opened.EndKind, opened.OutOfSchedule));
        Assert.Equal(BogotaAt(2, 18), opened.EndsAt);
        Assert.Equal(BogotaAt(2, 17, 45), opened.WarnAt(30));
        Assert.Equal(new DateOnly(2026, 12, 2), opened.BusinessDay);
    }

    [Fact]
    public void ClosesAtAddsTheGraceOnlyForSchedule()
    {
        var end = BogotaAt(1, 14);

        Assert.Equal(end.AddMinutes(45), ShiftClosePolicy.ClosesAt(end, ShiftEndKind.Schedule, 45));
        Assert.Equal(end, ShiftClosePolicy.ClosesAt(end, ShiftEndKind.MaxDuration, 45));
    }

    [Fact]
    public void WarnAtIsFifteenMinutesBeforeTheClose()
    {
        var closes = BogotaAt(1, 14, 30);

        Assert.Equal(TimeSpan.FromMinutes(15), ShiftClosePolicy.Warning);
        Assert.Equal(BogotaAt(1, 14, 15), ShiftClosePolicy.WarnAt(closes));
    }

    [Fact]
    public void DaylightSavingNightEndsAtWallClock()
    {
        // La noche en que Santiago atrasa el reloj: la toma la base de zonas, no una fecha escrita a mano.
        var night = FirstDayWhere(day => Santiago.GetUtcOffset(LocalInstant(day, new TimeOnly(22, 0)))
            != Santiago.GetUtcOffset(LocalInstant(day.AddDays(1), new TimeOnly(6, 0))) && Santiago.GetUtcOffset(LocalInstant(day, new TimeOnly(22, 0)))
            > Santiago.GetUtcOffset(LocalInstant(day.AddDays(1), new TimeOnly(6, 0))));
        var shift = Shift("Noche", "22:00", "06:00", EveryDay);
        var startedAt = ShiftScheduleCalculator.ToUtc(night, new TimeOnly(22, 5), Santiago);

        var opened = ShiftScheduleCalculator.Resolve([shift], Santiago, startedAt, 30, 600);

        Assert.Equal(night, opened.BusinessDay);
        var endLocal = TimeZoneInfo.ConvertTime(opened.EndsAt, Santiago);
        Assert.Equal((night.AddDays(1), new TimeOnly(6, 0)), (DateOnly.FromDateTime(endLocal.DateTime), TimeOnly.FromDateTime(endLocal.DateTime)));
        var start = ShiftScheduleCalculator.ToUtc(night, new TimeOnly(22, 0), Santiago);
        Assert.Equal(TimeSpan.FromHours(9), opened.EndsAt - start);
    }

    [Fact]
    public void GapStartMovesToTheFirstValidInstant()
    {
        // El día en que Santiago adelanta el reloj a medianoche: 00:30 no existe.
        var day = FirstDayWhere(candidate => Santiago.IsInvalidTime(candidate.ToDateTime(new TimeOnly(0, 30))));

        var start = ShiftScheduleCalculator.ToUtc(day, new TimeOnly(0, 30), Santiago);

        var local = TimeZoneInfo.ConvertTime(start, Santiago);
        Assert.Equal(day, DateOnly.FromDateTime(local.DateTime));
        Assert.Equal(new TimeOnly(1, 0), TimeOnly.FromDateTime(local.DateTime));
    }

    [Fact]
    public void AmbiguousTimeTakesTheFirstOccurrence()
    {
        var day = FirstDayWhere(candidate => Santiago.IsAmbiguousTime(candidate.AddDays(-1).ToDateTime(new TimeOnly(23, 30))));
        var local = day.AddDays(-1).ToDateTime(new TimeOnly(23, 30));

        var instant = ShiftScheduleCalculator.ToUtc(day.AddDays(-1), new TimeOnly(23, 30), Santiago);

        Assert.Equal(Santiago.GetAmbiguousTimeOffsets(local).Max(), TimeZoneInfo.ConvertTime(instant, Santiago).Offset);
    }

    [Fact]
    public void OverlappingShiftsAreRejected()
    {
        var overlap = ShiftScheduleCalculator.FindOverlap(
        [
            new ShiftSlot("Mañana", new TimeOnly(6, 0), new TimeOnly(14, 0), ShiftDays.ToMask(Weekdays)),
            new ShiftSlot("Intermedio", new TimeOnly(10, 0), new TimeOnly(18, 0), ShiftDays.ToMask([DayOfWeek.Wednesday])),
        ]);

        Assert.NotNull(overlap);
        Assert.Equal((1, "Mañana", DayOfWeek.Wednesday), (overlap.Index, overlap.OtherName, overlap.Day));
    }

    [Fact]
    public void ANightOnSundayOverlapsMondayMorning()
    {
        var overlap = ShiftScheduleCalculator.FindOverlap(
        [
            new ShiftSlot("Mañana", new TimeOnly(5, 0), new TimeOnly(13, 0), ShiftDays.ToMask([DayOfWeek.Monday])),
            new ShiftSlot("Noche", new TimeOnly(22, 0), new TimeOnly(6, 0), ShiftDays.ToMask([DayOfWeek.Sunday])),
        ]);

        Assert.NotNull(overlap);
        Assert.Equal((1, "Mañana", DayOfWeek.Sunday), (overlap.Index, overlap.OtherName, overlap.Day));
    }

    [Fact]
    public void ShiftsThatTouchDoNotOverlap()
    {
        var overlap = ShiftScheduleCalculator.FindOverlap(
        [
            new ShiftSlot("Mañana", new TimeOnly(6, 0), new TimeOnly(14, 0), ShiftDays.ToMask(EveryDay)),
            new ShiftSlot("Tarde", new TimeOnly(14, 0), new TimeOnly(22, 0), ShiftDays.ToMask(EveryDay)),
            new ShiftSlot("Noche", new TimeOnly(22, 0), new TimeOnly(6, 0), ShiftDays.ToMask(EveryDay)),
        ]);

        Assert.Null(overlap);
    }

    [Fact]
    public void DaysTravelAsAMaskFromMondayToSunday()
    {
        var mask = ShiftDays.ToMask([DayOfWeek.Sunday, DayOfWeek.Monday]);

        Assert.Equal((short)((1 << (int)DayOfWeek.Sunday) | (1 << (int)DayOfWeek.Monday)), mask);
        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Sunday], ShiftDays.FromMask(mask));
        Assert.Equal(EveryDay, ShiftDays.FromMask(ShiftDays.ToMask(EveryDay)));
    }

    [Fact]
    public void TimeZonesAreNormalizedAndOnlyIanaPasses()
    {
        Assert.True(ShiftTimeZones.TryNormalize(" America/Bogota ", out var id));
        Assert.Equal("America/Bogota", id);
        Assert.False(ShiftTimeZones.TryNormalize("Mars/Olympus", out _));
        Assert.False(ShiftTimeZones.TryNormalize("   ", out _));
    }

    private static DateTime LocalInstant(DateOnly day, TimeOnly time) => TimeZoneInfo.ConvertTimeToUtc(
        Santiago.IsInvalidTime(day.ToDateTime(time)) ? day.ToDateTime(time).AddHours(1) : day.ToDateTime(time), Santiago);

    private static DateOnly FirstDayWhere(Func<DateOnly, bool> predicate)
    {
        for (var day = new DateOnly(2026, 1, 1); day < new DateOnly(2028, 1, 1); day = day.AddDays(1))
        {
            if (predicate(day))
            {
                return day;
            }
        }

        throw new InvalidOperationException("The time zone database has no such day in 2026–2027.");
    }
}
