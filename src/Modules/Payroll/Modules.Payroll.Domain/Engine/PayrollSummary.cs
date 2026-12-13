namespace Modules.Payroll.Domain.Engine;

/// <summary>Los totales de una liquidación, con la misma forma que <c>PayrollTotalsDto</c>. Se derivan de las líneas, nunca se calculan aparte.</summary>
/// <param name="NonSalaryIncome">
/// Todo lo no constitutivo de la quincena, <b>con</b> lo ocasional: así cuadran devengado y neto. No es
/// <see cref="MonthAccumulators.NonSalaryIncome"/>, que es lo que se mide contra el 40 % y lo deja por fuera.
/// </param>
/// <param name="AbsencePay">
/// Lo pagado por ausencias, ya dentro de devengado y neto. Va al final y con valor por defecto: un resultado guardado antes de que
/// existiera se lee como 0.
/// </param>
/// <param name="CompensatedVacationPay">
/// Vacaciones compensadas en dinero (spec 2026-12-03). Con <paramref name="SeverancePayment"/> y
/// <paramref name="SeveranceInterestPayment"/> suma a devengado y neto, no a <paramref name="NonSalaryIncome"/>, y sale de
/// <paramref name="EmployerCost"/> (D-1): saldan lo ya provisionado. Van al final y en 0: un resultado guardado antes se lee igual.
/// </param>
public sealed record PayrollSummary(
    decimal Salary,
    decimal VacationPay,
    decimal TransportAllowance,
    decimal Overtime,
    decimal OtherSalaryIncome,
    decimal NonSalaryIncome,
    decimal TotalEarned,
    decimal HealthEmployee,
    decimal PensionEmployee,
    decimal SolidarityFund,
    decimal OtherDeductions,
    decimal TotalDeductions,
    decimal Net,
    decimal HealthEmployer,
    decimal PensionEmployer,
    decimal Arl,
    decimal CompensationFund,
    decimal Icbf,
    decimal Sena,
    decimal Severance,
    decimal SeveranceInterest,
    decimal Premium,
    decimal Vacation,
    decimal EmployerCost,
    decimal AbsencePay = 0m,
    decimal CompensatedVacationPay = 0m,
    decimal SeverancePayment = 0m,
    decimal SeveranceInterestPayment = 0m)
{
    public static PayrollSummary From(IReadOnlyList<PayrollLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        decimal Of(string code) => lines.Where(line => line.Code == code).Sum(line => line.Amount);

        bool IsCaptured(PayrollLine line) =>
            line.Code.StartsWith("income:", StringComparison.Ordinal) || line.Code.StartsWith("recurring:", StringComparison.Ordinal);

        var earnings = lines.Where(line => line.Group == PayrollLineGroup.Earning).ToList();
        var salary = Of("salary");
        var vacationPay = earnings.Where(line => line.Code.StartsWith(VacationPayRule.CodePrefix, StringComparison.Ordinal)).Sum(line => line.Amount);
        var transport = Of("transport_allowance") + Of("connectivity_allowance");
        var overtime = earnings.Where(line => line.Code.StartsWith(OvertimeRule.CodePrefix, StringComparison.Ordinal)).Sum(line => line.Amount);
        var salaryIncome = earnings.Where(line => IsCaptured(line) && line.SalaryConstitutive == true).Sum(line => line.Amount);
        var nonSalaryIncome = earnings.Where(line => IsCaptured(line) && line.SalaryConstitutive != true).Sum(line => line.Amount);
        var absencePay = earnings.Where(line => line.Code.StartsWith(AbsencePayRule.CodePrefix, StringComparison.Ordinal)).Sum(line => line.Amount);
        var compensatedVacationPay = PrefixSum(earnings, CompensatedVacationRule.CodePrefix);
        var severancePayment = PrefixSum(earnings, IncomeRule.SeverancePaymentPrefix + ":");
        var severanceInterestPayment = PrefixSum(earnings, IncomeRule.SeveranceInterestPaymentPrefix + ":");
        var payments = compensatedVacationPay + severancePayment + severanceInterestPayment;
        var totalEarned = salary + vacationPay + absencePay + transport + overtime + salaryIncome + nonSalaryIncome + payments;

        // What the colilla withholds: the regular lines plus the advance withheld for the vacation days of other quincenas.
        var health = Of("health_employee") + Of(VacationAdvanceRule.HealthCode);
        var pension = Of("pension_employee") + Of(VacationAdvanceRule.PensionCode);
        var fund = Of("solidarity_fund") + Of(VacationAdvanceRule.SolidarityFundCode);
        var otherDeductions = lines
            .Where(line => line.Group == PayrollLineGroup.Deduction && IsOther(line.Code))
            .Sum(line => line.Amount);
        var totalDeductions = health + pension + fund + otherDeductions;

        var healthEmployer = Of("health_employer");
        var pensionEmployer = Of("pension_employer");
        var arl = Of("arl");
        var compensationFund = Of("compensation_fund");
        var icbf = Of("icbf");
        var sena = Of("sena");
        var severance = Of("severance");
        var severanceInterest = Of("severance_interest");
        var premium = Of("premium");
        var vacation = Of("vacation");

        return new PayrollSummary(
            salary,
            vacationPay,
            transport,
            overtime,
            salaryIncome,
            nonSalaryIncome,
            totalEarned,
            health,
            pension,
            fund,
            otherDeductions,
            totalDeductions,
            totalEarned - totalDeductions,
            healthEmployer,
            pensionEmployer,
            arl,
            compensationFund,
            icbf,
            sena,
            severance,
            severanceInterest,
            premium,
            vacation,
            // D-1 (spec 2026-12-03): the three payments settle what was already provisioned; counting them would count it twice.
            totalEarned - payments + healthEmployer + pensionEmployer + arl + compensationFund + icbf + sena
                + severance + severanceInterest + premium + vacation,
            absencePay,
            compensatedVacationPay,
            severancePayment,
            severanceInterestPayment);
    }

    public static PayrollSummary Sum(IEnumerable<PayrollSummary> summaries)
    {
        ArgumentNullException.ThrowIfNull(summaries);

        var all = summaries.ToList();
        return new PayrollSummary(
            all.Sum(item => item.Salary),
            all.Sum(item => item.VacationPay),
            all.Sum(item => item.TransportAllowance),
            all.Sum(item => item.Overtime),
            all.Sum(item => item.OtherSalaryIncome),
            all.Sum(item => item.NonSalaryIncome),
            all.Sum(item => item.TotalEarned),
            all.Sum(item => item.HealthEmployee),
            all.Sum(item => item.PensionEmployee),
            all.Sum(item => item.SolidarityFund),
            all.Sum(item => item.OtherDeductions),
            all.Sum(item => item.TotalDeductions),
            all.Sum(item => item.Net),
            all.Sum(item => item.HealthEmployer),
            all.Sum(item => item.PensionEmployer),
            all.Sum(item => item.Arl),
            all.Sum(item => item.CompensationFund),
            all.Sum(item => item.Icbf),
            all.Sum(item => item.Sena),
            all.Sum(item => item.Severance),
            all.Sum(item => item.SeveranceInterest),
            all.Sum(item => item.Premium),
            all.Sum(item => item.Vacation),
            all.Sum(item => item.EmployerCost),
            all.Sum(item => item.AbsencePay),
            all.Sum(item => item.CompensatedVacationPay),
            all.Sum(item => item.SeverancePayment),
            all.Sum(item => item.SeveranceInterestPayment));
    }

    private static decimal PrefixSum(IEnumerable<PayrollLine> lines, string prefix) =>
        lines.Where(line => line.Code.StartsWith(prefix, StringComparison.Ordinal)).Sum(line => line.Amount);

    private static bool IsOther(string code) =>
        code.StartsWith("deduction:", StringComparison.Ordinal) || code.StartsWith("recurring:", StringComparison.Ordinal);
}
