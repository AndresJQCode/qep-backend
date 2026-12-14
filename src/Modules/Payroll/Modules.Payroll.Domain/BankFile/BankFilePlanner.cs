using BuildingBlocks.Domain.Banking;
using Modules.Payroll.Domain.Engine;

namespace Modules.Payroll.Domain.BankFile;

/// <summary>Un empleado con lo que se necesita para decidir si se le paga. El neto sale del resultado guardado; los datos de pago son
/// los actuales de Hr, con los enums por su nombre.</summary>
public sealed record PaymentCandidate(
    Guid EmployeeId,
    string FullName,
    decimal Net,
    string DocumentNumber,
    string? PaymentMethod,
    string? BankCode,
    BankAccountType? AccountType,
    string? AccountNumber)
{
    public const string BankTransfer = "BankTransfer";
    public const string Other = "Other";
}

/// <summary>Un pago que va en el archivo, con los números ya en sólo cifras.</summary>
public sealed record BankFilePayment(
    Guid EmployeeId,
    string FullName,
    string DocumentDigits,
    string BankCode,
    string AccountDigits,
    BankAccountType AccountType,
    decimal Amount);

/// <summary>Por qué a un empleado no se le paga por el banco; no hay nada que corregir.</summary>
public enum BankFileExclusionReason
{
    PaymentOther,
    ZeroNet,
}

/// <summary>El dato que falta para pagarle a un empleado; hay que corregirlo en Hr.</summary>
public enum BankFileMissingReason
{
    PaymentMethodMissing,
    BankCodeMissing,
    AccountDataMissing,
    DocumentNotNumeric,
}

public sealed record BankFileExcluded(Guid EmployeeId, string FullName, BankFileExclusionReason Reason);

public sealed record BankFileMissing(Guid EmployeeId, string FullName, BankFileMissingReason Reason);

/// <summary>A quién se le paga, a quién no y a quién le faltan datos, en el orden de los candidatos.</summary>
public sealed record BankFilePlan(
    IReadOnlyList<BankFilePayment> Payments,
    IReadOnlyList<BankFileExcluded> Excluded,
    IReadOnlyList<BankFileMissing> Missing)
{
    public int PaidCount => Payments.Count;

    public decimal Total => Payments.Sum(payment => payment.Amount);
}

public static class BankFilePlanner
{
    private const int DocumentMaxDigits = 15;
    private const int AccountMaxDigits = 17;

    /// <summary>
    /// Un solo motivo por empleado, en este orden: neto 0 (no se le paga, falte o no el dato), sin método, «Otro», sin código de banco,
    /// sin tipo o número de cuenta válido y documento que no es un número.
    /// </summary>
    public static BankFilePlan Plan(IReadOnlyList<PaymentCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var payments = new List<BankFilePayment>();
        var excluded = new List<BankFileExcluded>();
        var missing = new List<BankFileMissing>();

        foreach (var candidate in candidates)
        {
            var amount = PayrollRounding.ToPeso(candidate.Net);
            if (amount < 0)
            {
                // Aprobar una quincena con un neto negativo lo frena `payroll.period.negative_net`: aquí ya no puede llegar.
                throw new InvalidOperationException($"El empleado {candidate.EmployeeId} tiene un neto negativo.");
            }

            if (amount == 0)
            {
                excluded.Add(Exclude(candidate, BankFileExclusionReason.ZeroNet));
            }
            else if (candidate.PaymentMethod is null)
            {
                missing.Add(Miss(candidate, BankFileMissingReason.PaymentMethodMissing));
            }
            else if (candidate.PaymentMethod == PaymentCandidate.Other)
            {
                excluded.Add(Exclude(candidate, BankFileExclusionReason.PaymentOther));
            }
            else if (candidate.PaymentMethod != PaymentCandidate.BankTransfer)
            {
                throw new InvalidOperationException($"Método de pago desconocido: {candidate.PaymentMethod}.");
            }
            else if (string.IsNullOrWhiteSpace(candidate.BankCode))
            {
                missing.Add(Miss(candidate, BankFileMissingReason.BankCodeMissing));
            }
            else if (candidate.AccountType is not { } accountType
                || BankFileText.Digits(candidate.AccountNumber, AccountMaxDigits) is not { } account)
            {
                missing.Add(Miss(candidate, BankFileMissingReason.AccountDataMissing));
            }
            else if (BankFileText.Digits(candidate.DocumentNumber, DocumentMaxDigits) is not { } document)
            {
                missing.Add(Miss(candidate, BankFileMissingReason.DocumentNotNumeric));
            }
            else
            {
                payments.Add(new BankFilePayment(
                    candidate.EmployeeId, candidate.FullName, document, candidate.BankCode, account, accountType, amount));
            }
        }

        return new BankFilePlan(payments, excluded, missing);
    }

    private static BankFileExcluded Exclude(PaymentCandidate candidate, BankFileExclusionReason reason) =>
        new(candidate.EmployeeId, candidate.FullName, reason);

    private static BankFileMissing Miss(PaymentCandidate candidate, BankFileMissingReason reason) =>
        new(candidate.EmployeeId, candidate.FullName, reason);
}
