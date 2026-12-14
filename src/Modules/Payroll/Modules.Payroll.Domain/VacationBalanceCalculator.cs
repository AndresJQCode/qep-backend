namespace Modules.Payroll.Domain;

/// <summary>Un contrato del empleado en la compañía, como lo necesita el saldo de vacaciones.</summary>
public sealed record VacationAccrualSpan(string ContractType, DateOnly StartDate, DateOnly? EndedOn);

/// <summary>
/// Las cifras del saldo en una compañía. <see cref="InitialDays"/> y <see cref="AsOfDate"/> son nulos si nunca se cargó un saldo
/// inicial. <see cref="EnjoyedThisYearDays"/> sólo se muestra: no entra en el disponible.
/// </summary>
public sealed record VacationBalanceFigures(
    decimal? InitialDays,
    DateOnly? AsOfDate,
    decimal AccruedDays,
    decimal TakenDays,
    decimal AvailableDays,
    decimal EnjoyedThisYearDays);

/// <summary>
/// Saldo de vacaciones (spec 2026-12-13 § 2), función pura: inicial + causados − tomados. Se causan 15 días hábiles por año
/// comercial trabajado (30E/360) con contrato <c>Employee</c>, el único que la nómina liquida; puede salir negativo.
/// </summary>
public static class VacationBalanceCalculator
{
    private const decimal DaysPerYear = 15m;

    private const decimal CommercialYearDays = 360m;

    /// <summary>
    /// <paramref name="contracts"/> y <paramref name="vacations"/> son los de una sola compañía. Con saldo inicial, lo anterior a su
    /// fecha (y las vacaciones que empiezan ese día o antes) ya está contado en él.
    /// </summary>
    public static VacationBalanceFigures Compute(
        IReadOnlyList<VacationAccrualSpan> contracts,
        VacationBalance? initial,
        IReadOnlyList<Vacation> vacations,
        DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(contracts);
        ArgumentNullException.ThrowIfNull(vacations);

        var baseDate = initial?.AsOfDate;
        var workedDays = contracts
            .Where(contract => contract.ContractType == "Employee")
            .Sum(contract => WorkedDays(contract, baseDate, today));
        var accrued = Math.Round(DaysPerYear * workedDays / CommercialYearDays, 2, MidpointRounding.AwayFromZero);

        var taken = vacations
            .Where(vacation => baseDate is null || vacation.StartDate > baseDate)
            .Sum(vacation => vacation.Kind == VacationKind.Compensated ? vacation.CompensatedDays ?? 0m : vacation.BusinessDays);

        var firstOfYear = new DateOnly(today.Year, 1, 1);
        var enjoyedThisYear = vacations
            .Where(vacation => vacation.Kind == VacationKind.Enjoyed
                && vacation.StartDate >= firstOfYear
                && vacation.StartDate <= today)
            .Sum(vacation => (decimal)vacation.BusinessDays);

        return new VacationBalanceFigures(
            initial?.InitialDays,
            baseDate,
            accrued,
            taken,
            (initial?.InitialDays ?? 0m) + accrued - taken,
            enjoyedThisYear);
    }

    /// <summary>
    /// Días de <paramref name="from"/> a <paramref name="to"/> (sin incluirlo) en año de 360 días y meses de 30. Sólo se recorta a 30 el
    /// inicio: recortar el extremo exclusivo le quitaría un día al tramo que termina el 30.
    /// </summary>
    public static int Days360(DateOnly from, DateOnly to) =>
        (to.Year - from.Year) * 360
        + (to.Month - from.Month) * 30
        + (to.Day - Math.Min(from.Day, 30));

    // El tramo es [desde, hasta): el contrato terminado causa hasta su último día inclusive.
    private static int WorkedDays(VacationAccrualSpan contract, DateOnly? baseDate, DateOnly today)
    {
        var from = baseDate is { } asOf && asOf > contract.StartDate ? asOf : contract.StartDate;
        var to = contract.EndedOn is { } endedOn && endedOn.AddDays(1) < today ? endedOn.AddDays(1) : today;
        return to <= from ? 0 : Days360(from, to);
    }
}
