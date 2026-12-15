using BuildingBlocks.Domain.Banking;
using BuildingBlocks.Domain.Identification;

namespace Modules.Payroll.Domain.BankFile;

/// <summary>Archivo plano: lo que el banco necesita para dispersar los pagos de una quincena, con los números ya en sólo cifras.</summary>
public sealed record PayrollBankFile(
    string CompanyTaxIdDigits,
    string CompanyName,
    DateOnly TransmissionDate,
    BatchSequence Sequence,
    DateOnly ApplicationDate,
    BankAccountType PayingAccountType,
    string PayingAccountDigits,
    DateOnly PeriodEnd,
    IReadOnlyList<BankFilePayment> Payments);

/// <summary>Los datos de la compañía que van en el control del archivo.</summary>
public static class BankFileCompany
{
    private const int TaxIdMaxDigits = 10;

    /// <summary>El número de identificación en sólo cifras (el NIT sin dígito de verificación); <c>null</c> si no es un número, no quedan
    /// cifras o pasan de 10.</summary>
    public static string? TaxIdDigits(string documentType, string taxId)
    {
        if (!DocumentNumberFormat.IsNumeric(taxId))
        {
            return null;
        }

        var digits = string.Equals(documentType, "NIT", StringComparison.OrdinalIgnoreCase)
            ? ColombianNit.WithoutCheckDigit(taxId.Trim())
            : BankFileText.Digits(taxId, TaxIdMaxDigits);
        return digits is { Length: > 0 and <= TaxIdMaxDigits } ? digits : null;
    }
}
