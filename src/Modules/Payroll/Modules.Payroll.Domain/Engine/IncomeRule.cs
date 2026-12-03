namespace Modules.Payroll.Domain.Engine;

/// <param name="NonSalaryIncome">Lo no constitutivo <b>sin</b> lo ocasional: lo que se mide contra el 40 %.</param>
/// <param name="OccasionalIncome">Lo ocasional o por mera liberalidad: devengado y neto, ninguna base.</param>
public sealed record IncomeOutcome(
    IReadOnlyList<PayrollLine> Lines, decimal SalaryIncome, decimal NonSalaryIncome, decimal OccasionalIncome);

/// <summary>
/// Paso 3 (parte capturada): cada ingreso capturado es una línea redondeada al peso, constitutiva, no constitutiva u ocasional según
/// lo elegido.
/// </summary>
public static class IncomeRule
{
    public const string SeverancePaymentPrefix = "severance_payment";
    public const string SeveranceInterestPaymentPrefix = "severance_interest_payment";

    private const string Formula = "redondeo al peso(valor capturado)";

    private const string OccasionalNote =
        "Ocasional o por mera liberalidad (CST art. 128): no suma al IBC ni al total del 40 %. Depende de los hechos: si es habitual, la UGPP puede sumarlo";

    private const string BenefitNote =
        "Prestación social (CST art. 128): fuera del IBC y del 40 %. La ley manda consignar las cesantías al fondo (Ley 50 art. 99)";

    public static IncomeOutcome Compute(EngineInput input)
    {
        var lines = new List<PayrollLine>(input.Incomes.Count);
        var salaryIncome = 0m;
        var nonSalaryIncome = 0m;
        var occasionalIncome = 0m;
        for (var position = 0; position < input.Incomes.Count; position++)
        {
            var income = input.Incomes[position];
            var amount = PayrollRounding.ToPeso(income.Amount);

            // L-6 to L-8 (spec 2026-12-03): a paid severance or its interest is a benefit, not salary: its own line, in no base.
            if (BenefitCode(income.ConceptId) is { } benefit)
            {
                lines.Add(new PayrollLine(
                    $"{benefit}:{position}",
                    PayrollLineGroup.Earning,
                    income.ConceptName,
                    amount,
                    false,
                    new LineTrace(Formula, [new TraceInput("Valor capturado", income.Amount)], [], BenefitNote)));
                continue;
            }

            var occasional = income.Occasional && !income.SalaryConstitutive;
            if (income.SalaryConstitutive)
            {
                salaryIncome += amount;
            }
            else if (occasional)
            {
                occasionalIncome += amount;
            }
            else
            {
                nonSalaryIncome += amount;
            }

            // The trace names the mark only when it is there: every other line stays identical to the previous engine's.
            var inputs = new List<TraceInput>
            {
                new("Valor capturado", income.Amount),
                new("Constitutivo de salario", income.SalaryConstitutive),
            };
            if (occasional)
            {
                inputs.Add(new TraceInput("Pago ocasional", true));
            }

            lines.Add(new PayrollLine(
                $"income:{income.ConceptId}:{position}",
                PayrollLineGroup.Earning,
                income.ConceptName,
                amount,
                income.SalaryConstitutive,
                new LineTrace(Formula, inputs, [], occasional ? OccasionalNote : null)));
        }

        return new IncomeOutcome(lines, salaryIncome, nonSalaryIncome, occasionalIncome);
    }

    private static string? BenefitCode(Guid conceptId) =>
        conceptId == SystemConcepts.SeverancePaymentId ? SeverancePaymentPrefix
        : conceptId == SystemConcepts.SeveranceInterestPaymentId ? SeveranceInterestPaymentPrefix
        : null;
}
