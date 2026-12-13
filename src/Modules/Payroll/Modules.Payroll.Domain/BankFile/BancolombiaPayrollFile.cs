using System.Globalization;
using BuildingBlocks.Domain.Banking;

namespace Modules.Payroll.Domain.BankFile;

/// <summary>
/// El archivo plano de pago de nómina de Bancolombia: un registro de control y uno de detalle por pago, cada línea de 95 caracteres,
/// CRLF entre líneas y la última sin salto.
/// </summary>
public static class BancolombiaPayrollFile
{
    public const int LineLength = 95;

    private const string PayrollClass = "225";
    private const string PayrollDescription = "NOMINA";
    private const string DetailDescription = "Nomina";
    private const string ReferencePrefix = "Nom";

    public static string Write(PayrollBankFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var reference = $"{ReferencePrefix} {file.PeriodEnd.Day.ToString("00", CultureInfo.InvariantCulture)}";
        var lines = new List<string> { Checked(Control(file)) };
        lines.AddRange(file.Payments.Select(payment => Checked(Detail(payment, reference))));
        return string.Join("\r\n", lines);
    }

    private static string Control(PayrollBankFile file) => string.Concat(
        "1",
        BankFileText.Number(file.CompanyTaxIdDigits, 10),
        BankFileText.Name(file.CompanyName, 16),
        PayrollClass,
        PayrollDescription.PadRight(10),
        Date(file.TransmissionDate),
        file.Sequence.Value.ToString(),
        Date(file.ApplicationDate),
        BankFileText.Number(file.Payments.Count.ToString(CultureInfo.InvariantCulture), 6),
        new string('0', 12),
        Amount(file.Payments.Sum(payment => payment.Amount), 12),
        BankFileText.Number(file.PayingAccountDigits, 11),
        file.PayingAccountType == BankAccountType.Savings ? "S" : "D");

    private static string Detail(BankFilePayment payment, string reference) => string.Concat(
        "6",
        BankFileText.Number(payment.DocumentDigits, 15),
        BankFileText.Name(payment.FullName, 18),
        BankFileText.Number(payment.BankCode, 9),
        BankFileText.Number(payment.AccountDigits, 17),
        // El PDF del banco pide un espacio aquí, pero el archivo que aceptan trae «S».
        "S",
        payment.AccountType == BankAccountType.Savings ? "37" : "27",
        Amount(payment.Amount, 10),
        DetailDescription.PadRight(9),
        reference.PadRight(12),
        " ");

    private static string Date(DateOnly date) => date.ToString("yyMMdd", CultureInfo.InvariantCulture);

    private static string Amount(decimal amount, int width) =>
        BankFileText.Number(amount.ToString("0", CultureInfo.InvariantCulture), width);

    private static string Checked(string line) =>
        line.Length == LineLength && line.All(character => character is >= ' ' and <= '~')
            ? line
            : throw new InvalidOperationException($"Línea del archivo plano inválida: {line.Length} caracteres.");
}
