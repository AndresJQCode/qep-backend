namespace Modules.Payroll.Application;

/// <summary>
/// El cuerpo del <c>PUT</c> del saldo inicial. <see cref="CompanyId"/> va en el cuerpo (no en la ruta) porque el saldo es por
/// compañía y la ruta es del empleado. Todo es nullable para que el validador responda 422 por campo.
/// </summary>
public sealed record VacationBalanceRequest(Guid? CompanyId, decimal? InitialDays, DateOnly? AsOfDate);
