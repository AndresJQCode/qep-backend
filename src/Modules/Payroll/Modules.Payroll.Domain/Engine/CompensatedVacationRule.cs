namespace Modules.Payroll.Domain.Engine;

public sealed record CompensatedVacationOutcome(IReadOnlyList<PayrollLine> Lines, decimal Total);

/// <summary>
/// Vacaciones compensadas en dinero (spec 2026-12-03, «Motor»): salario del día del pago × días ÷ 30, en la quincena del pago. No cambia
/// días trabajados, salario, auxilio, recurrentes ni el tope del auxilio; sólo suma a la base de parafiscales (<see cref="IbcRule"/>).
/// </summary>
public static class CompensatedVacationRule
{
    public const string CodePrefix = "vacation_compensation:";

    private const string Formula = "redondeo al peso(salario del pago × días ÷ 30)";

    // D-2 (spec 2026-12-03): QEP keeps no balance of vacation days, so it cannot check the half cap; it says so instead of blocking.
    private const string Note =
        "CST art. 189; no cotiza salud, pensión ni ARL; sí parafiscales. QEP no verifica el tope de la mitad de las vacaciones durante el contrato: revísalo";

    public static CompensatedVacationOutcome Compute(EngineInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var lines = new List<PayrollLine>(input.CompensatedVacations.Count);
        foreach (var vacation in input.CompensatedVacations.OrderBy(item => item.PaymentDate).ThenBy(item => item.VacationId))
        {
            // Multiply first: one division keeps exact halves exact (see SalaryRule).
            var amount = PayrollRounding.ToPeso(vacation.SalaryAtPayment * vacation.Days / 30m);
            lines.Add(new PayrollLine(
                CodePrefix + vacation.VacationId,
                PayrollLineGroup.Earning,
                "Vacaciones compensadas en dinero",
                amount,
                null,
                new LineTrace(
                    Formula,
                    [
                        new TraceInput("Fecha de pago", vacation.PaymentDate),
                        new TraceInput("Días compensados", vacation.Days),
                        new TraceInput("Salario del pago", vacation.SalaryAtPayment),
                        new TraceInput("Registro del salario del pago", vacation.SalaryRecordDate),
                    ],
                    [],
                    Note)));
        }

        return new CompensatedVacationOutcome(lines, lines.Sum(line => line.Amount));
    }
}
