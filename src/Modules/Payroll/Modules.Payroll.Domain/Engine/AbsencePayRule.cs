using System.Globalization;

namespace Modules.Payroll.Domain.Engine;

/// <summary>Lo que las ausencias pagan en la quincena y lo que aportan a las bases del mes.</summary>
/// <param name="MonthIbcPart">La parte de las ausencias en el IBC del mes: lo pagado, salvo la licencia remunerada, que va al IBC anterior.</param>
/// <param name="MonthPaidLeave">Lo pagado en el mes por licencia remunerada: entra al total del 40 % y a caja, ICBF y SENA.</param>
/// <param name="ServiceValue">Los días de esta quincena a salario vigente: son tiempo de servicio para las provisiones (C-8).</param>
/// <param name="Month">Lo pagado en el mes por cada ausencia, para el acumulado que lee la segunda quincena; nulo si no hay ninguna.</param>
/// <param name="MonthTopUp">El complemento de la empresa pagado en el mes (spec 2026-12-13): entra al IBC de seguridad social.</param>
public sealed record AbsencePayOutcome(
    IReadOnlyList<PayrollLine> Lines,
    decimal MonthIbcPart,
    decimal MonthPaidLeave,
    decimal ServiceValue,
    IReadOnlyList<MonthAbsence>? Month,
    decimal MonthTopUp)
{
    public static AbsencePayOutcome None { get; } = new([], 0m, 0m, 0m, null, 0m);
}

/// <summary>
/// El valor de cada ausencia en la quincena (spec 2026-12-03, «Cálculo»): cada quincena paga sus días, sin anticipo. La segunda paga el
/// valor del mes menos lo que la primera pagó de verdad, para que el mes cierre exacto aunque la base haya cambiado entre las dos (R-2).
/// Nunca devuelve plata: si la primera pagó de más, la segunda paga 0 y el mes se queda en lo pagado.
/// </summary>
public static class AbsencePayRule
{
    public const string CodePrefix = "absence:";
    public const string TopUpCodePrefix = "absence_complement:";

    private const decimal DaysPerMonth = 30m;
    private const int LastDayOfTheFirstRate = 90;
    private const int LastToppedUpDay = 2;

    private const string FallbackNote = "Sin IBC del mes anterior en QEP: se usa el salario";
    private const string Formula =
        "máximo(0; redondeo al peso(valor de los días del mes hasta esta quincena) − pagado en la primera quincena)";

    // Generic on purpose (D-16): the line travels in the period, the detail and the trace; the type has its own field in AbsenceDto.
    private const string Label = "Ausencia";
    private const string TopUpLabel = "Complemento de ausencia";
    private const string TopUpFormula =
        "máximo(0; redondeo al peso(salario vigente de los días completados ÷ 30 − valor legal de esos días))";
    private const string TopUpNote = "Ajuste de la empresa: completa hasta el salario ÷ 30; no es un auxilio legal";

    public static AbsencePayOutcome Compute(EngineInput input, AbsenceDaysOutcome days)
    {
        if (input.Absences.Count == 0)
        {
            return AbsencePayOutcome.None;
        }

        var lines = new List<PayrollLine>();
        var ibcPart = 0m;
        var paidLeave = 0m;
        var toppedUp = 0m;
        var months = new List<MonthAbsence>();
        foreach (var absence in input.Absences.OrderBy(item => item.StartDate).ThenBy(item => item.AbsenceId))
        {
            var before = Of(days.Before, absence);
            var here = Of(days.Here, absence);
            if (before.Count + here.Count == 0)
            {
                continue;
            }

            // Without the saved amount (a month liquidated before the field existed) the first half is worth what it is worth today.
            var saved = before.Count == 0 ? null : input.Prior.Absences?.FirstOrDefault(item => item.AbsenceId == absence.AbsenceId);
            var paidBefore = saved?.Paid ?? PayrollRounding.ToPeso(Value(absence, before, input.Legal, input.Salaries));
            var amount = 0m;
            if (here.Count > 0)
            {
                amount = Amount(absence, before, here, input.Legal, input.Salaries, paidBefore);
                lines.Add(Line(input, absence, before, here, paidBefore, amount));
            }

            // The company's top-up of the month: what the first half saved plus this one's. The line goes even at 0, to explain why.
            var completed = ToppedUpDays(absence, here);
            var topUp = TopUp(absence, here, input.Legal, input.Salaries);
            if (completed.Count > 0)
            {
                lines.Add(TopUpLine(input, absence, completed, topUp));
            }

            var monthTopUp = (saved?.TopUp ?? 0m) + topUp;

            // The base of the month follows what was paid. The paid leave is the exception (C-4), and one without days here has no line
            // to adjust on: it keeps the part of the first half.
            var paid = paidBefore + amount;
            var part = absence.Type != AbsenceType.PaidLeave
                ? paid
                : here.Count == 0 && saved is not null
                    ? saved.IbcPart
                    : absence.PreviousMonthIbc * (before.Count + here.Count) / absence.PreviousMonthDays;
            months.Add(new MonthAbsence(absence.AbsenceId, paid, part, monthTopUp));
            toppedUp += monthTopUp;
            ibcPart += part;
            paidLeave += absence.Type == AbsenceType.PaidLeave ? paid : 0m;
        }

        var service = days.Here.Sum(day => SalaryOn(input.Salaries, day.Date)) / DaysPerMonth;
        return new AbsencePayOutcome(lines, ibcPart, paidLeave, service, months.Count == 0 ? null : months, toppedUp);
    }

    /// <summary>
    /// Lo que paga una quincena por <paramref name="absence"/>. Lo usan la línea y la previsualización, para que digan lo mismo.
    /// </summary>
    /// <param name="before">Sus días de la primera quincena cuando ésta es la segunda del mismo mes; vacía si no.</param>
    /// <param name="paidBefore">Lo que la primera pagó de verdad; nulo si no se sabe y hay que calcularlo con lo de hoy.</param>
    public static decimal Amount(
        AbsenceInput absence,
        IReadOnlyList<AbsenceDay> before,
        IReadOnlyList<AbsenceDay> here,
        LegalValueSet legal,
        IReadOnlyList<SalarySegmentSource> salaries,
        decimal? paidBefore = null) =>
        Math.Max(
            0m,
            PayrollRounding.ToPeso(Value(absence, [.. before, .. here], legal, salaries))
                - (paidBefore ?? PayrollRounding.ToPeso(Value(absence, before, legal, salaries))));

    /// <summary>Lo que la empresa completa en <paramref name="here"/>; lo usan la línea y la previsualización.</summary>
    public static decimal TopUp(
        AbsenceInput absence, IReadOnlyList<AbsenceDay> here, LegalValueSet legal, IReadOnlyList<SalarySegmentSource> salaries)
    {
        var completed = ToppedUpDays(absence, here);
        return completed.Count == 0
            ? 0m
            : Math.Max(0m, PayrollRounding.ToPeso(SalaryOf(completed, salaries) - Value(absence, completed, legal, salaries)));
    }

    private static List<AbsenceDay> ToppedUpDays(AbsenceInput absence, IReadOnlyList<AbsenceDay> here) =>
        absence is { TopUp: GeneralIllnessTopUp.FirstTwoDays, Type: AbsenceType.GeneralIllness }
            ? here.Where(day => day.DayNumber <= LastToppedUpDay).ToList()
            : [];

    // The salary in force of each day ÷ 30, like the paid leave. One division.
    private static decimal SalaryOf(IReadOnlyList<AbsenceDay> days, IReadOnlyList<SalarySegmentSource> salaries) =>
        days.Sum(day => SalaryOn(salaries, day.Date)) / DaysPerMonth;

    private static PayrollLine TopUpLine(EngineInput input, AbsenceInput absence, List<AbsenceDay> completed, decimal amount)
    {
        TraceInput[] inputs =
        [
            new("Días completados", completed.Count),
            new("Salario de esos días", SalaryOf(completed, input.Salaries)),
            new("Valor legal de esos días", Value(absence, completed, input.Legal, input.Salaries)),
        ];
        return new PayrollLine(
            TopUpCodePrefix + absence.AbsenceId,
            PayrollLineGroup.Earning,
            TopUpLabel,
            amount,
            null,
            new LineTrace(TopUpFormula, inputs, LegalValuesOf(absence.Type, completed, input.Legal), TopUpNote));
    }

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
            // Without the type: the message reaches the logs, and the type of an absence says something about a person's health.
            throw new InvalidOperationException(
                $"Day {closed.DayNumber} of absence {absence.AbsenceId} is not liquidated: the employee must be blocked.");
        }

        return absence.Type switch
        {
            AbsenceType.GeneralIllness => Illness(absence, days, legal),
            AbsenceType.WorkAccident => Math.Max(
                absence.PreviousMonthIbc * days.Count / absence.PreviousMonthDays,
                MinimumWageFloor(legal, days.Count)),
            AbsenceType.PaidLeave => SalaryOf(days, salaries),
            _ => 0m,
        };
    }

    private static decimal Illness(AbsenceInput absence, IReadOnlyList<AbsenceDay> days, LegalValueSet legal)
    {
        decimal Part(int count, LegalValue? rate) => count == 0
            ? 0m
            : Math.Max(
                absence.PreviousMonthIbc * Required(rate).Value * count / absence.PreviousMonthDays,
                MinimumWageFloor(legal, count));

        var first = days.Count(day => day.DayNumber <= LastDayOfTheFirstRate);
        return Part(first, legal.GeneralIllnessFirst90DaysRate) + Part(days.Count - first, legal.GeneralIllnessAfter90DaysRate);
    }

    // No day of an illness or a work accident pays less than SMMLV ÷ 30. Unrounded, one division, like the rest of Value.
    private static decimal MinimumWageFloor(LegalValueSet legal, int count) => legal.Smmlv.Value * count / DaysPerMonth;

    private static LegalValue Required(LegalValue? rate) =>
        rate ?? throw new InvalidOperationException("A general illness needs its legal rate: complete the legal photo first.");

    // The first record also rules the days before its date, like SalaryRule.
    private static decimal SalaryOn(IReadOnlyList<SalarySegmentSource> salaries, DateOnly date) =>
        (salaries.Where(record => record.EffectiveDate <= date).MaxBy(record => record.EffectiveDate)
            ?? salaries.MinBy(record => record.EffectiveDate)!).MonthlyAmount;

    private static PayrollLine Line(
        EngineInput input, AbsenceInput absence, List<AbsenceDay> before, List<AbsenceDay> here, decimal paidBefore, decimal amount)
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
            inputs.Add(new TraceInput("Pagado en la primera quincena", paidBefore));
            var adjustment = PayrollRounding.ToPeso(Value(absence, before, legal, input.Salaries)) - paidBefore;
            if (adjustment != 0m)
            {
                inputs.Add(new TraceInput("Ajuste de la primera quincena", adjustment));
            }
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
            amount,
            null,
            new LineTrace(Formula, inputs, LegalValuesOf(absence.Type, [.. before, .. here], legal), note));
    }

    private static List<LegalValue> LegalValuesOf(AbsenceType type, IReadOnlyList<AbsenceDay> days, LegalValueSet legal)
    {
        if (type == AbsenceType.WorkAccident)
        {
            return [legal.Smmlv];
        }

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
        AbsenceType.WorkAccident => "Ley 776/2002 art. 3 y Ley 1562/2012 art. 5: 100 % de la base, a cargo de la ARL; nunca menos de SMMLV ÷ 30 por día (C-543/2007)",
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
