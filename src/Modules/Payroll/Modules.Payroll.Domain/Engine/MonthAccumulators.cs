namespace Modules.Payroll.Domain.Engine;

/// <summary>Lo que una ausencia pagó en el mes hasta una quincena y lo que aportó a su IBC.</summary>
/// <param name="TopUp">
/// El complemento de la empresa pagado en el mes (spec 2026-12-13): la segunda quincena lo lee de lo guardado, como <c>Paid</c>. Va al
/// final y en 0 por defecto: un mes guardado antes de que existiera se lee como 0.
/// </param>
public sealed record MonthAbsence(Guid AbsenceId, decimal Paid, decimal IbcPart, decimal TopUp = 0m);

/// <summary>
/// Lo acumulado del mes hasta una quincena (R-5). <c>SalaryRaw</c> y <c>TransportRaw</c> van sin redondear; <c>TransportRaw</c> es lo
/// causado por días, se pague o no (decisión del owner 2). No guarda el IBC: la
/// segunda quincena lo recalcula del mes (M-7).
/// </summary>
/// <param name="NonSalaryIncome">
/// Lo que se mide contra el 40 %: lo no constitutivo <b>sin</b> lo ocasional. No es <see cref="PayrollSummary.NonSalaryIncome"/>, que
/// es de una quincena y sí lo suma.
/// </param>
/// <param name="OccasionalIncome">
/// Lo ocasional del mes, fuera de toda base. Va al final y con valor por defecto: un mes guardado antes de que existiera se lee como 0.
/// </param>
/// <param name="Absences">
/// Lo pagado por cada ausencia del mes (R-2 del spec de ausencias): si la base cambia entre las dos quincenas, la segunda ajusta la
/// diferencia contra esto. Nulo si el mes no tiene ausencias, igual que en un mes guardado antes de que existiera.
/// </param>
/// <param name="CompensatedVacationPay">
/// Lo pagado en el mes por vacaciones compensadas (spec 2026-12-03): la segunda quincena lo suma a la base de parafiscales. Va al final
/// y en 0 por defecto: un mes guardado antes de que existiera se lee como 0.
/// </param>
public sealed record MonthAccumulators(
    int WorkedDays,
    decimal SalaryRaw,
    decimal Salary,
    decimal TransportRaw,
    decimal Transport,
    decimal Overtime,
    decimal SalaryIncome,
    decimal NonSalaryIncome,
    decimal HealthEmployee,
    decimal PensionEmployee,
    decimal SolidarityFund,
    decimal HealthEmployer,
    decimal PensionEmployer,
    decimal Arl,
    decimal CompensationFund,
    decimal Icbf,
    decimal Sena,
    decimal OccasionalIncome = 0m,
    IReadOnlyList<MonthAbsence>? Absences = null,
    decimal CompensatedVacationPay = 0m)
{
    public static MonthAccumulators Empty { get; } = new(0, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m);
}
