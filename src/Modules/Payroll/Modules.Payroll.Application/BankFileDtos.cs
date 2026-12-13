namespace Modules.Payroll.Application;

/// <summary>
/// <c>POST {p}/bank-file</c>: la cuenta pagadora, la fecha en que el banco aplica los pagos y la secuencia de lote. La cuenta puede
/// faltar aquí: la revisa el handler contra las de la compañía (<c>account_invalid</c>).
/// </summary>
public sealed record BankFileRequest(string? AccountNumber, DateOnly? ApplicationDate, string? Sequence);
