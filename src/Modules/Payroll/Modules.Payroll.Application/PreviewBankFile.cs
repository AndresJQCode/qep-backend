using BuildingBlocks.Application;
using BuildingBlocks.Domain.Banking;
using Modules.Payroll.Domain.BankFile;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

public sealed record PreviewBankFileQuery(Guid TenantId, Guid PeriodId) : IQuery<PayrollBankFilePreviewDto>;

/// <summary>
/// Lo que se va a pagar con el archivo plano, sin generarlo. No valida la compañía (<c>company_data_invalid</c> sale al descargar):
/// un 422 aquí escondería las listas que la pantalla necesita para corregir empleados.
/// </summary>
public sealed class PreviewBankFileHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    BankFileSources sources)
    : IQueryHandler<PreviewBankFileQuery, PayrollBankFilePreviewDto>
{
    public async Task<PayrollBankFilePreviewDto> HandleAsync(PreviewBankFileQuery query, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken,
            PayrollPermissions.PeriodRead, PayrollPermissions.PeriodApprove);

        var context = await sources.LoadAsync(query.TenantId, query.PeriodId, cancellationToken);
        var bankName = BankCatalog.Find(PayingAccount.BancolombiaCode)!.Name;

        return new PayrollBankFilePreviewDto(
            context.Accounts
                .Select(account => new PayingAccountDto(account.AccountNumber, bankName, account.AccountType.ToString()))
                .ToList(),
            context.Plan.PaidCount,
            context.Plan.Total,
            context.Plan.Excluded
                .Select(entry => new BankFileEmployeeDto(entry.EmployeeId, entry.FullName, entry.Reason.ToString()))
                .ToList(),
            context.Plan.Missing
                .Select(entry => new BankFileEmployeeDto(entry.EmployeeId, entry.FullName, entry.Reason.ToString()))
                .ToList());
    }
}
