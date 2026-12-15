using BuildingBlocks.Domain.Banking;

namespace Modules.Payroll.Domain.BankFile;

/// <summary>Cuenta pagadora: la cuenta de la compañía de la que sale el dinero de la quincena.</summary>
public sealed record PayingAccount(string AccountNumber, BankAccountType AccountType)
{
    public const string BancolombiaCode = "1007";
    public const string Currency = "COP";
    public const int MaxDigits = 11;

    /// <summary>Paga una cuenta de Bancolombia, con tipo definido y en pesos.</summary>
    public static bool IsPaying(string? bankCode, BankAccountType? accountType, string currency) =>
        bankCode == BancolombiaCode && accountType is not null && currency == Currency;

    /// <summary>Las cifras que van en el archivo; <c>null</c> si el número no cabe o no es un número.</summary>
    public string? FileDigits => BankFileText.Digits(AccountNumber, MaxDigits);
}
