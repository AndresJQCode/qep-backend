namespace Modules.Payroll.Application;

/// <summary>
/// <c>POST {p}/bank-file</c>: la cuenta pagadora, la fecha en que el banco aplica los pagos y la secuencia de lote. La cuenta puede
/// faltar aquí: la revisa el handler contra las de la compañía (<c>account_invalid</c>).
/// </summary>
public sealed record BankFileRequest(string? AccountNumber, DateOnly? ApplicationDate, string? Sequence);

/// <summary>El archivo plano listo para descargar: texto ASCII.</summary>
public sealed record PayrollBankFileDownload(byte[] Content, string FileName);

/// <summary>Una cuenta pagadora para elegir; <c>accountType</c> es el nombre del enum (<c>Savings</c>, <c>Checking</c>).</summary>
public sealed record PayingAccountDto(string AccountNumber, string BankName, string AccountType);

/// <summary>Un empleado que no va en el archivo, con su motivo por nombre.</summary>
public sealed record BankFileEmployeeDto(Guid EmployeeId, string FullName, string Reason);

/// <summary>
/// Lo que la pantalla dibuja antes de descargar el archivo plano, sin calcular nada (BFF): las cuentas pagadoras ya filtradas y con
/// el nombre del banco, el conteo y el total ya sumados, y quién queda por fuera. <c>excluded</c> y <c>missing</c> viajan siempre,
/// también vacíos: un elemento que desaparece obligaría a la pantalla a distinguir «no hay» de «no vino».
/// </summary>
public sealed record PayrollBankFilePreviewDto(
    IReadOnlyList<PayingAccountDto> Accounts,
    int PaidCount,
    decimal Total,
    IReadOnlyList<BankFileEmployeeDto> Excluded,
    IReadOnlyList<BankFileEmployeeDto> Missing);
