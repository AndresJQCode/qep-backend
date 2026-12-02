namespace Modules.Wms.Domain.Shifts;

/// <summary>Una ocurrencia concreta de un turno: el día local en que empieza y sus instantes en UTC.</summary>
public sealed record ShiftOccurrence(WarehouseShift Shift, DateOnly Day, DateTimeOffset Start, DateTimeOffset End);

/// <summary>
/// Spec 2026-12-01 §4.5: el turno que abre quien pulsa «Iniciar turno». Con turno del horario, <see cref="EndKind"/> es
/// <see cref="ShiftEndKind.Schedule"/> y <see cref="BusinessDay"/> es el día en que la ocurrencia <b>empieza</b> (decisión 3); sin turno,
/// <see cref="ShiftEndKind.MaxDuration"/> desde el inicio y <see cref="OutOfSchedule"/> sólo si la bodega tiene turnos (en una sin turnos
/// no hay horario del que estar fuera).
/// </summary>
public sealed record OpenedShift(
    Guid? ScheduleShiftId,
    string? Name,
    TimeOnly? StartsAtLocal,
    TimeOnly? EndsAtLocal,
    DateOnly BusinessDay,
    DateTimeOffset EndsAt,
    ShiftEndKind EndKind,
    bool OutOfSchedule)
{
    public DateTimeOffset ClosesAt(int graceMinutes) => ShiftClosePolicy.ClosesAt(EndsAt, EndKind, graceMinutes);

    public DateTimeOffset WarnAt(int graceMinutes) => ShiftClosePolicy.WarnAt(ClosesAt(graceMinutes));
}

/// <summary>Lo que el validador compara para los solapes: un turno por su nombre, sus horas y su máscara de días.</summary>
public sealed record ShiftSlot(string Name, TimeOnly StartsAt, TimeOnly EndsAt, short Days);

/// <summary>El primer solape encontrado: la ocurrencia del turno de la posición <see cref="Index"/> que empieza el día <see cref="Day"/>
/// choca con <see cref="OtherName"/>.</summary>
public sealed record ShiftOverlap(int Index, string OtherName, DayOfWeek Day);

/// <summary>
/// El cálculo puro de los turnos (spec 2026-12-01 §4.3 y §4.5): recibe el instante y la zona, no lee el reloj. Las horas locales pasan a UTC
/// con las reglas de <c>TenantCalendar.StartOfDayUtc</c>: un hueco del horario de verano avanza al primer instante válido y una hora ambigua
/// toma la <b>primera</b> ocurrencia. La duración real sale de restar instantes, así que una noche con cambio de hora dura 7 u 9 h y el fin
/// respeta la hora de pared.
/// </summary>
public static class ShiftScheduleCalculator
{
    private const int MinutesPerDay = 24 * 60;
    private const int MinutesPerWeek = 7 * MinutesPerDay;

    /// <summary>La hora local <paramref name="time"/> del día <paramref name="date"/> en <paramref name="zone"/>, como instante UTC.</summary>
    public static DateTimeOffset ToUtc(DateOnly date, TimeOnly time, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var local = date.ToDateTime(time, DateTimeKind.Unspecified);

        // Los huecos son de minutos enteros: avanzar de a uno llega al primer instante válido.
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(1);
        }

        if (zone.IsAmbiguousTime(local))
        {
            // El offset mayor es el de la primera ocurrencia: UTC = local − offset.
            return new DateTimeOffset(local, zone.GetAmbiguousTimeOffsets(local).Max()).ToUniversalTime();
        }

        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }

    /// <summary>Las ocurrencias de los turnos que empiezan el día local <paramref name="day"/>.</summary>
    public static IEnumerable<ShiftOccurrence> OccurrencesOn(IEnumerable<WarehouseShift> shifts, DateOnly day, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(shifts);
        foreach (var shift in shifts.Where(shift => ShiftDays.Contains(shift.Days, day.DayOfWeek)))
        {
            var start = ToUtc(day, shift.StartsAt, zone);
            var end = ToUtc(shift.CrossesMidnight ? day.AddDays(1) : day, shift.EndsAt, zone);
            yield return new ShiftOccurrence(shift, day, start, end);
        }
    }

    /// <summary>
    /// El turno vigente en <paramref name="startedAt"/>: la ocurrencia de <c>L − 1</c>, <c>L</c> o <c>L + 1</c> con
    /// <c>start ≤ startedAt &lt; end</c>; si no hay, la que empieza dentro de la tolerancia (inicio anticipado, D-3). Con solapes prohibidos
    /// hay a lo sumo una de cada clase, y gana la que ya empezó.
    /// </summary>
    public static OpenedShift Resolve(
        IReadOnlyCollection<WarehouseShift> shifts, TimeZoneInfo zone, DateTimeOffset startedAt, int graceMinutes, int maxShiftMinutes)
    {
        ArgumentNullException.ThrowIfNull(shifts);
        ArgumentNullException.ThrowIfNull(zone);
        startedAt = startedAt.ToUniversalTime();
        var localDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(startedAt, zone).DateTime);

        var occurrences = new[] { localDay.AddDays(-1), localDay, localDay.AddDays(1) }
            .SelectMany(day => OccurrencesOn(shifts, day, zone))
            .ToList();
        var chosen = occurrences
                .Where(occurrence => occurrence.Start <= startedAt && startedAt < occurrence.End)
                .OrderByDescending(occurrence => occurrence.Start)
                .FirstOrDefault()
            ?? occurrences
                .Where(occurrence => occurrence.Start.AddMinutes(-graceMinutes) <= startedAt && startedAt < occurrence.Start)
                .OrderBy(occurrence => occurrence.Start)
                .FirstOrDefault();

        return chosen is null
            ? new OpenedShift(null, null, null, null, localDay, startedAt.AddMinutes(maxShiftMinutes), ShiftEndKind.MaxDuration, shifts.Count > 0)
            : new OpenedShift(
                chosen.Shift.Id, chosen.Shift.Name, chosen.Shift.StartsAt, chosen.Shift.EndsAt, chosen.Day, chosen.End, ShiftEndKind.Schedule, false);
    }

    /// <summary>
    /// D-2: dos ocurrencias del mismo horario no pueden solaparse en ningún día de la semana. Se compara en minutos de pared de una semana
    /// circular (lunes 00:00 = 0), así que la noche del domingo cuenta contra la mañana del lunes siguiente. Devuelve el primer choque del
    /// turno de mayor posición, o <c>null</c>. Dos turnos que sólo se tocan (14:00 y 14:00) no se solapan.
    /// </summary>
    public static ShiftOverlap? FindOverlap(IReadOnlyList<ShiftSlot> slots)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var intervals = slots
            .SelectMany((slot, index) => ShiftDays.FromMask(slot.Days).Select(day => (Index: index, slot.Name, Day: day, Range: RangeOf(slot, day))))
            .ToList();

        for (var index = 1; index < slots.Count; index++)
        {
            foreach (var mine in intervals.Where(interval => interval.Index == index))
            {
                foreach (var other in intervals.Where(interval => interval.Index < index))
                {
                    if (Overlaps(mine.Range, other.Range))
                    {
                        return new ShiftOverlap(index, other.Name, mine.Day);
                    }
                }
            }
        }

        return null;
    }

    private static (int Start, int End) RangeOf(ShiftSlot slot, DayOfWeek day)
    {
        var dayIndex = ((int)day + 6) % 7; // lunes = 0
        var start = (dayIndex * MinutesPerDay) + (slot.StartsAt.Hour * 60) + slot.StartsAt.Minute;
        var length = ((slot.EndsAt.Hour * 60) + slot.EndsAt.Minute) - ((slot.StartsAt.Hour * 60) + slot.StartsAt.Minute);
        if (length <= 0)
        {
            length += MinutesPerDay;
        }

        return (start, start + length);
    }

    private static bool Overlaps((int Start, int End) a, (int Start, int End) b) =>
        new[] { -MinutesPerWeek, 0, MinutesPerWeek }.Any(shift => a.Start < b.End + shift && b.Start + shift < a.End);
}
