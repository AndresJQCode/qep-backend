using Modules.Payroll.Domain;
using Modules.Payroll.Domain.BankFile;

namespace Modules.Payroll.Application;

/// <summary>Lo que el preview y la descarga leen de una quincena aprobada: quién la paga, desde qué cuentas y a quién.</summary>
public sealed record BankFileContext(
    PayrollPeriod Period,
    PayrollCompanyBankingSource Company,
    BankFilePlan Plan,
    IReadOnlyList<PayingAccount> Accounts);

/// <summary>
/// La carga común del preview y del <c>POST</c>. El neto sale de lo guardado al liquidar; la identidad y los datos bancarios, de lo
/// que Hr tiene hoy: son lo que el banco compara, y una corrección posterior tiene que llegar al archivo.
/// </summary>
public sealed class BankFileSources(
    IPayrollPeriodRepository periods,
    IPayrollResultStore results,
    IPayrollHrDirectory hr,
    IPayrollCompanyBanking companies)
{
    public async Task<BankFileContext> LoadAsync(Guid tenantId, Guid periodId, CancellationToken cancellationToken)
    {
        var period = await periods.FindAsync(tenantId, new PayrollPeriodId(periodId), cancellationToken)
            ?? throw PayrollNotFound.Period(periodId);
        if (period.Status is not (PayrollPeriodStatus.Approved or PayrollPeriodStatus.Closed))
        {
            throw new PayrollDomainException(
                PayrollErrorCodes.BankFilePeriodNotApproved,
                "Aprueba la quincena antes de descargar el archivo plano del banco.");
        }

        var company = await companies.FindAsync(tenantId, period.CompanyId, cancellationToken)
            ?? throw PayrollNotFound.Company(period.CompanyId);

        // En el orden de los resultados guardados (por nombre), que es el del Excel.
        var stored = await results.ListAsync(tenantId, period.Id, cancellationToken);
        var payments = (await hr.ListPaymentsAsync(tenantId, stored.Select(result => result.EmployeeId).ToList(), cancellationToken))
            .ToDictionary(payment => payment.EmployeeId);
        var candidates = stored.Select(result => CandidateOf(result, payments)).ToList();

        var accounts = company.Accounts
            .Where(account => PayingAccount.IsPaying(account.BankCode, account.AccountType, account.Currency))
            .Select(account => new PayingAccount(account.AccountNumber, account.AccountType!.Value))
            .ToList();

        return new BankFileContext(period, company, BankFilePlanner.Plan(candidates), accounts);
    }

    private static PaymentCandidate CandidateOf(EmployeeResult result, Dictionary<Guid, HrPaymentSource> payments)
    {
        // Borrar un empleado con resultado está bloqueado: que falte en Hr es un error de programación.
        if (!payments.TryGetValue(result.EmployeeId, out var payment))
        {
            throw new InvalidOperationException($"El empleado {result.EmployeeId} del resultado no está en Hr.");
        }

        return new PaymentCandidate(
            result.EmployeeId,
            $"{payment.FirstName} {payment.LastName}".Trim(),
            result.Liquidation.Summary.Net,
            payment.DocumentNumber,
            payment.PaymentMethod,
            payment.BankCode,
            payment.BankAccountType,
            payment.BankAccountNumber);
    }
}
