namespace Modules.Payroll.Domain.Engine;

/// <summary>
/// Una ausencia como la lee el motor, recortada a [1.º del mes, fin de la quincena]: lo que pase después no cambia esta quincena ni su
/// huella. La nota no viaja nunca (spec 2026-12-03, «Aislamiento, auditoría y datos de salud»).
/// </summary>
/// <param name="FirstDayNumber">El ordinal de <paramref name="StartDate"/> (ya recortada) en la cadena; 1 es el primer día.</param>
/// <param name="PreviousMonthIbc">El IBC del mes anterior al inicio de la cadena, o el salario si no hay otro (ver <paramref name="PreviousIbcSource"/>).</param>
/// <param name="PreviousMonthDays">Los días que cotizó ese IBC: el valor diario es uno entre el otro (30 si el mes fue completo o no es de QEP).</param>
/// <param name="TopUp">
/// El ajuste de la empresa, sólo donde aplica en esta quincena (spec 2026-12-13). Va al final y en <c>None</c> por defecto: sin él, la
/// huella es la de antes.
/// </param>
public sealed record AbsenceInput(
    Guid AbsenceId,
    AbsenceType Type,
    DateOnly StartDate,
    DateOnly EndDate,
    int FirstDayNumber,
    decimal PreviousMonthIbc,
    int PreviousMonthDays,
    VacationIbcSource PreviousIbcSource,
    GeneralIllnessTopUp TopUp = GeneralIllnessTopUp.None);
