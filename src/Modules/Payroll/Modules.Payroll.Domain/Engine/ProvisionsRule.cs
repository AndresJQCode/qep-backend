namespace Modules.Payroll.Domain.Engine;

/// <summary>Paso 12 (R-21): las cuatro provisiones del período, siempre, sin acumular el mes.</summary>
public static class ProvisionsRule
{
    private const string Formula = "redondeo al peso(base × tasa)";

    public static IReadOnlyList<PayrollLine> Compute(
        EngineInput input,
        decimal salary,
        decimal transport,
        decimal overtime,
        decimal salaryIncome) =>
        Compute(input, salary, transport, overtime, salaryIncome, 0m);

    /// <param name="serviceValue">
    /// What the vacation days of this quincena are worth (salary of the start ÷ 30 × days). They count as service time (CST art. 186),
    /// so they enter every base; the <c>vacation_pay</c> line itself never does, or December would provision January.
    /// </param>
    /// <param name="absenceServiceValue">
    /// What the absence days of this quincena are worth at the salary in force ÷ 30 (C-8): service time too, and never the value of the
    /// illness subsidy.
    /// </param>
    public static IReadOnlyList<PayrollLine> Compute(
        EngineInput input,
        decimal salary,
        decimal transport,
        decimal overtime,
        decimal salaryIncome,
        decimal serviceValue,
        decimal absenceServiceValue = 0m)
    {
        var legal = input.Legal;
        var fullBase = salary + transport + overtime + salaryIncome + serviceValue + absenceServiceValue;
        var vacationBase = salary + salaryIncome + serviceValue + absenceServiceValue;

        PayrollLine Line(string code, string label, string baseName, decimal baseAmount, LegalValue rate) =>
            ProvisionsRule.Line(code, label, baseName, baseAmount, rate, serviceValue, absenceServiceValue);

        return
        [
            Line("severance", "Cesantías", "Salario, horas, ingresos salariales y auxilio", fullBase, legal.SeveranceProvisionRate),
            Line("severance_interest", "Intereses a las cesantías", "Salario, horas, ingresos salariales y auxilio", fullBase, legal.SeveranceInterestProvisionRate),
            Line("premium", "Prima de servicios", "Salario, horas, ingresos salariales y auxilio", fullBase, legal.PremiumProvisionRate),
            Line("vacation", "Vacaciones", "Salario e ingresos salariales", vacationBase, legal.VacationProvisionRate),
        ];
    }

    private static PayrollLine Line(
        string code,
        string label,
        string baseName,
        decimal baseAmount,
        LegalValue rate,
        decimal serviceValue,
        decimal absenceServiceValue)
    {
        var inputs = new List<TraceInput> { new(baseName, baseAmount), new("Tasa", rate.Value) };
        if (serviceValue > 0m)
        {
            inputs.Add(new TraceInput("Días de vacaciones como tiempo de servicio", serviceValue));
        }

        if (absenceServiceValue > 0m)
        {
            inputs.Add(new TraceInput("Días de ausencia como tiempo de servicio", absenceServiceValue));
        }

        return new PayrollLine(
            code,
            PayrollLineGroup.Provision,
            label,
            PayrollRounding.ToPeso(baseAmount * rate.Value),
            null,
            new LineTrace(Formula, inputs, [rate], null));
    }
}
