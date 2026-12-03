namespace Modules.Payroll.Domain;

/// <summary>
/// Los tipos y días de ausencia que la nómina liquida (spec 2026-12-03, «Qué tipos se pueden abrir»): <c>GeneralIllness</c> hasta el
/// día 180 de su cadena, <c>WorkAccident</c> y <c>PaidLeave</c>. Lo demás deja al empleado en <c>AbsenceNotSupported</c>: frenar es mejor
/// que pagar o cotizar una cifra que nadie aprobó.
/// </summary>
public static class AbsenceSupport
{
    /// <param name="dayNumber">El ordinal del día en la cadena: 1 es el primero.</param>
    public static bool IsLiquidated(AbsenceType type, int dayNumber) => type switch
    {
        AbsenceType.GeneralIllness => dayNumber < AbsenceCalendar.PensionFundFrom,
        AbsenceType.WorkAccident or AbsenceType.PaidLeave => true,
        _ => false,
    };

    /// <summary>
    /// Si se liquida una ausencia hasta <paramref name="last"/>. Los tipos sólo se cierran desde un ordinal en adelante, así que el último
    /// día calendario responde por todos, también si cae en un 31 que la nómina no paga: bloquear y previsualizar usan este mismo criterio.
    /// </summary>
    /// <param name="firstDayNumber">El ordinal en la cadena de <paramref name="start"/>.</param>
    public static bool IsLiquidatedUpTo(AbsenceType type, int firstDayNumber, DateOnly start, DateOnly last) =>
        IsLiquidated(type, firstDayNumber + (last.DayNumber - start.DayNumber));
}
