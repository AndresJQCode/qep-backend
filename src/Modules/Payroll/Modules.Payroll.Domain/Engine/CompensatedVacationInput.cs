namespace Modules.Payroll.Domain.Engine;

/// <summary>
/// Unas vacaciones compensadas en dinero, como las lee el motor (spec 2026-12-03): sólo en la quincena que contiene el pago, con el
/// salario vigente ese día (CST art. 189). No tienen días: no tocan los días trabajados ni el IBC de seguridad social.
/// </summary>
public sealed record CompensatedVacationInput(
    Guid VacationId, DateOnly PaymentDate, decimal Days, decimal SalaryAtPayment, DateOnly SalaryRecordDate);
