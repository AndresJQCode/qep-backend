using BuildingBlocks.Domain.Banking;

namespace Modules.Hr.Domain;

/// <param name="BankCode">Código de compensación del <see cref="BankCatalog"/>; nulo si el banco no está enlazado.</param>
public sealed record PaymentDetails(
    PaymentMethod Method,
    string? BankName,
    BankAccountType? BankAccountType,
    string? BankAccountNumber,
    string? BankCode = null)
{
    /// <summary>
    /// El pago por transferencia: con código, el nombre del banco lo pone el catálogo; sin código, un nombre que coincide
    /// exacto queda enlazado y cualquier otro se guarda tal cual, sin enlazar.
    /// </summary>
    /// <exception cref="ArgumentException">El código no está en el catálogo: quien llama lo valida antes.</exception>
    public static PaymentDetails BankTransfer(
        string? bankCode, string? bankName, BankAccountType? accountType, string? accountNumber)
    {
        Bank? bank;
        if (string.IsNullOrWhiteSpace(bankCode))
        {
            bank = BankCatalog.FindByName(bankName);
        }
        else
        {
            bank = BankCatalog.Find(bankCode)
                ?? throw new ArgumentException("The bank code is not in the catalog.", nameof(bankCode));
        }

        var name = bank?.Name ?? (string.IsNullOrWhiteSpace(bankName) ? null : bankName.Trim());
        return new PaymentDetails(PaymentMethod.BankTransfer, name, accountType, accountNumber, bank?.Code);
    }
}
