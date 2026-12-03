using System.Globalization;

namespace Modules.Payroll.Domain.Engine;

/// <summary>Lo que las ausencias pagan en la quincena y lo que aportan a las bases del mes.</summary>
/// <param name="MonthIbcPart">La parte de las ausencias en el IBC del mes: lo pagado, salvo la licencia remunerada, que va al IBC anterior.</param>
/// <param name="MonthPaidLeave">Lo pagado en el mes por licencia remunerada: entra al total del 40 % y a caja, ICBF y SENA.</param>
/// <param name="ServiceValue">Los días de esta quincena a salario vigente: son tiempo de servicio para las provisiones (C-8).</param>
public sealed record AbsencePayOutcome(
    IReadOnlyList<PayrollLine> Lines, decimal MonthIbcPart, decimal MonthPaidLeave, decimal ServiceValue)
{
    public static AbsencePayOutcome None { get; } = new([], 0m, 0m, 0m);
}

/// <summary>
/// El valor de cada ausencia en la quincena (spec 2026-12-03, «Cálculo»): cada quincena paga sus días, sin anticipo, y se redondea sobre
/// el acumulado del mes para que el mes cierre exacto.
/// </summary>
public static class AbsencePayRule
{
    public const string CodePrefix = "absence:";

    private const decimal DaysPerMonth = 30m;
    private const int LastDayOfTheFirstRate = 90;

    private const string FallbackNote = "Sin IBC del mes anterior en QEP: se usa el salario";
    private const string Formula =
        "redondeo al peso(valor de los días del mes hasta esta quincena) − redondeo al peso(valor de los días de la primera quincena)";

    // Generic on purpose (D-16): the line travels in the period, the detail and the trace; the type has its own field in AbsenceDto.
    private const string Label = "Ausencia";

    public static AbsencePayOutcome Compute(EngineInput input, AbsenceDaysOutcome days)
    {
        if (input.Absences.Count == 0)
        {
            return AbsencePayOutcome.None;
        }

        var lines = new List<PayrollLine>();
        var ibcPart = 0m;
        var paidLeave = 0m;
        foreach (var absence in input.Absences.OrderBy(item => item.StartDate).ThenBy(item => item.AbsenceId))
        {
            var before = Of(days.Before, absence);
            var here = Of(days.Here, absence);
            var month = PayrollRounding.ToPeso(Value(absence, [.. before, .. here], input.Legal, input.Salaries));
            if (absence.Type == AbsenceType.PaidLeave)
            {
                paidLeave += month;
                ibcPart += absence.PreviousMonthIbc * (before.Count + here.Count) / absence.PreviousMonthDays;
            }
            else
            {
                ibcPart += month;
            }

            if (here.Count > 0)
            {
                lines.Add(Line(input, absence, before, here));
            }
        }

        var service = days.Here.Sum(day => SalaryOn(input.Salaries, day.Date)) / DaysPerMonth;
        return new AbsencePayOutcome(lines, ibcPart, paidLeave, service);
    }

    /// <summary>
    /// Lo que paga una quincena por <paramref name="absence"/>. Lo usan la línea y la previsualización, para que digan lo mismo.
    /// </summary>
    /// <param name="before">Sus días de la primera quincena cuando ésta es la segunda del mismo mes; vacía si no.</param>
    public static decimal Amount(
        AbsenceInput absence,
        IReadOnlyList<AbsenceDay> before,
        IReadOnlyList<AbsenceDay> here,
        LegalValueSet legal,
        IReadOnlyList<SalarySegmentSource> salaries) =>
        PayrollRounding.ToPeso(Value(absence, [.. before, .. here], legal, salaries))
            - PayrollRounding.ToPeso(Value(absence, before, legal, salaries));

    private static List<AbsenceDay> Of(IReadOnlyList<AbsenceDay> days, AbsenceInput absence) =>
        days.Where(day => day.Id.Value == absence.AbsenceId).ToList();

    // Unrounded. Multiply first and divide once, like SalaryRule: one division keeps exact halves exact.
    private static decimal Value(
        AbsenceInput absence,
        IReadOnlyList<AbsenceDay> days,
        LegalValueSet legal,
        IReadOnlyList<SalarySegmentSource> salaries)
    {
        if (days.FirstOrDefault(day => !AbsenceSupport.IsLiquidated(absence.Type, day.DayNumber)) is { } closed)
        {
            throw new InvalidOperationException(
                $"Day {closed.DayNumber} of an absence of type {absence.Type} is not liquidated: the employee must be blocked.");
        }

        return absence.Type switch
        {
            AbsenceType.GeneralIllness => Illness(absence, days, legal),
            AbsenceType.WorkAccident => absence.PreviousMonthIbc * days.Count / absence.PreviousMonthDays,
            AbsenceType.PaidLeave => days.Sum(day => SalaryOn(salaries, day.Date)) / DaysPerMonth,
            _ => 0m,
        };
    }

    private static decimal Illness(AbsenceInput absence, IReadOnlyList<AbsenceDay> days, LegalValueSet legal)
    {
        decimal Part(int count, LegalValue? rate) => count == 0
            ? 0m
            : Math.Max(
                absence.PreviousMonthIbc * Required(rate).Value * count / absence.PreviousMonthDays,
                legal.Smmlv.Value * count / DaysPerMonth);

        var first = days.Count(day => day.DayNumber <= LastDayOfTheFirstRate);
        return Part(first, legal.GeneralIllnessFirst90DaysRate) + Part(days.Count - first, legal.GeneralIllnessAfter90DaysRate);
    }

    private static LegalValue Required(LegalValue? rate) =>
        rate ?? throw new InvalidOperationException("A general illness needs its legal rate: complete the legal photo first.");

    // The first record also rules the days before its date, like SalaryRule.
    private static decimal SalaryOn(IReadOnlyList<SalarySegmentSource> salaries, DateOnly date) =>
        (salaries.Where(record => record.EffectiveDate <= date).MaxBy(record => record.EffectiveDate)
            ?? salaries.MinBy(record => record.EffectiveDate)!).MonthlyAmount;

    private static PayrollLine Line(
        EngineInput input, AbsenceInput absence, List<AbsenceDay> before, List<AbsenceDay> here)
    {
        var legal = input.Legal;
        var inputs = new List<TraceInput>
        {
            new("Inicio", here[0].Date),
            new("Fin", here[^1].Date),
            new("Día de ausencia en que empieza", here[0].DayNumber),
            new("Días de ausencia", here.Count),
        };

        // C-10: the trace says how much of the value each payer answers for, so the company knows what it can claim back.
        foreach (var group in here.Where(day => day.Payer is not null).GroupBy(day => day.Payer!.Value).OrderBy(group => group.Key))
        {
            var payer = PayerName(group.Key);
            var days = group.ToList();
            inputs.Add(new TraceInput($"Días a cargo de {payer}", days.Count));
            inputs.Add(new TraceInput($"Valor a cargo de {payer}", Value(absence, days, legal, input.Salaries)));
        }

        inputs.Add(new TraceInput("IBC del mes anterior", absence.PreviousMonthIbc));
        inputs.Add(new TraceInput("Días cotizados del mes anterior", absence.PreviousMonthDays));
        inputs.Add(new TraceInput("Fuente de la base", SourceName(absence.PreviousIbcSource)));
        if (absence.Type == AbsenceType.PaidLeave)
        {
            inputs.AddRange(here
                .GroupBy(day => SalaryOn(input.Salaries, day.Date))
                .Select(group => new TraceInput(
                    $"Días a salario {group.Key.ToString("0.##", CultureInfo.InvariantCulture)}", group.Count())));
        }

        if (before.Count > 0)
        {
            inputs.Add(new TraceInput("Días de la primera quincena", before.Count));
            inputs.Add(new TraceInput(
                "Pagado en la primera quincena", PayrollRounding.ToPeso(Value(absence, before, legal, input.Salaries))));
        }

        var note = BasisOf(absence.Type);
        if (absence.PreviousIbcSource == VacationIbcSource.Salary)
        {
            note = $"{note}; {FallbackNote}";
        }

        return new PayrollLine(
            CodePrefix + absence.AbsenceId,
            PayrollLineGroup.Earning,
            Label,
            Amount(absence, before, here, legal, input.Salaries),
            null,
            new LineTrace(Formula, inputs, LegalValuesOf(absence.Type, [.. before, .. here], legal), note));
    }

    private static List<LegalValue> LegalValuesOf(AbsenceType type, IReadOnlyList<AbsenceDay> days, LegalValueSet legal)
    {
        if (type != AbsenceType.GeneralIllness)
        {
            return [];
        }

        var values = new List<LegalValue>();
        if (days.Any(day => day.DayNumber <= LastDayOfTheFirstRate))
        {
            values.Add(Required(legal.GeneralIllnessFirst90DaysRate));
        }

        if (days.Any(day => day.DayNumber > LastDayOfTheFirstRate))
        {
            values.Add(Required(legal.GeneralIllnessAfter90DaysRate));
        }

        values.Add(legal.Smmlv);
        return values;
    }

    private static string BasisOf(AbsenceType type) => type switch
    {
        AbsenceType.GeneralIllness => "CST art. 227; Decreto 780/2016 art. 2.2.3.3.1; nunca menos de SMMLV ÷ 30 por día",
        AbsenceType.WorkAccident => "Ley 1562/2012 art. 5: 100 % de la base, a cargo de la ARL",
        _ => "Licencia remunerada: salario vigente de cada día ÷ 30",
    };

    private static string PayerName(AbsencePayer payer) => payer switch
    {
        AbsencePayer.Employer => "la empresa",
        AbsencePayer.Eps => "la EPS",
        AbsencePayer.Arl => "la ARL",
        _ => "el fondo de pensiones",
    };

    private static string SourceName(VacationIbcSource source) => source switch
    {
        VacationIbcSource.Qep => "IBC de QEP",
        VacationIbcSource.Typed => "IBC tecleado",
        _ => "Salario",
    };
}
