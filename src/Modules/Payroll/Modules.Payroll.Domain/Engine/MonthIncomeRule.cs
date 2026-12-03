namespace Modules.Payroll.Domain.Engine;

/// <summary>Los acumulados del mes que usan la exoneración, el tope del auxilio y el IBC (paso 4).</summary>
/// <param name="NonSalaryIncomeMonth">Lo no constitutivo que se mide contra el 40 %: sin lo ocasional.</param>
/// <param name="OccasionalIncomeMonth">Lo ocasional del mes: ninguna regla lo suma, el IBC sólo lo muestra en su rastro.</param>
public sealed record MonthIncome(
    decimal SalaryIncomeMonth,
    decimal OvertimeMonth,
    decimal NonSalaryIncomeMonth,
    decimal OccasionalIncomeMonth,
    decimal MonthSalaryIncome,
    decimal TransportCapIncome);

/// <summary>Paso 4: lo de la primera quincena más lo de ésta. No redondea: suma montos ya redondeados.</summary>
public static class MonthIncomeRule
{
    public static MonthIncome Compute(
        EngineInput input,
        decimal salaryInForce,
        decimal salaryIncome,
        decimal overtime,
        decimal nonSalaryIncome,
        decimal occasionalIncome)
    {
        var salaryIncomeMonth = input.Prior.SalaryIncome + salaryIncome;
        var overtimeMonth = input.Prior.Overtime + overtime;
        var nonSalaryIncomeMonth = input.Prior.NonSalaryIncome + nonSalaryIncome;

        // SalaryAndPaidAbsences counts only the salary (D-17): the whole monthly salary already includes the absence days, and adding
        // them would take the allowance away from someone only for getting sick.
        var transportCapIncome = input.Settings.TransportCapBase == TransportCapBase.SalaryAndSalaryIncome
            ? salaryInForce + salaryIncomeMonth
            : salaryInForce;

        return new MonthIncome(
            salaryIncomeMonth,
            overtimeMonth,
            nonSalaryIncomeMonth,
            input.Prior.OccasionalIncome + occasionalIncome,
            salaryInForce + salaryIncomeMonth + overtimeMonth,
            transportCapIncome);
    }
}
