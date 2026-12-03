namespace Modules.Wms.Domain.Shifts;

/// <summary>
/// Spec 2026-12-01 §4.3 y §4.8: los días de un turno se guardan como máscara (<c>days smallint</c>, bit <c>1 &lt;&lt; DayOfWeek</c>,
/// <c>CK_warehouse_shifts_days</c> en 1–127) y viajan por nombre de <see cref="DayOfWeek"/>, de lunes a domingo. Son los días en que el
/// turno <b>empieza</b> (decisión 3 del owner).
/// </summary>
public static class ShiftDays
{
    /// <summary>El orden en que la pantalla los dibuja y la API los devuelve.</summary>
    public static readonly IReadOnlyList<DayOfWeek> WeekOrder =
    [
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday,
        DayOfWeek.Saturday,
        DayOfWeek.Sunday,
    ];

    public const short AllDays = 127;

    public static short ToMask(IEnumerable<DayOfWeek> days)
    {
        ArgumentNullException.ThrowIfNull(days);
        var mask = 0;
        foreach (var day in days)
        {
            mask |= 1 << (int)day;
        }

        return (short)mask;
    }

    public static IReadOnlyList<DayOfWeek> FromMask(short mask) => [.. WeekOrder.Where(day => Contains(mask, day))];

    public static bool Contains(short mask, DayOfWeek day) => (mask & (1 << (int)day)) != 0;
}
