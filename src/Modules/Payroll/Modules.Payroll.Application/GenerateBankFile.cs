using System.Text;
using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Payroll.Domain;
using Modules.Payroll.Domain.BankFile;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

public sealed record GenerateBankFileCommand(Guid TenantId, Guid PeriodId, BankFileRequest Request) : ICommand<PayrollBankFileDownload>;

/// <summary>
/// Genera el archivo plano de Bancolombia de una quincena aprobada o cerrada. Cada descarga queda en auditoría; un intento
/// rechazado, no. Orden de los errores: permiso, forma del cuerpo y fecha, período y estado, compañía, cuenta, datos y «nadie a
/// quién pagar».
/// </summary>
public sealed class GenerateBankFileHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    BankFileSources sources,
    IValidator<BankFileRequest> validator,
    IPayrollAuditPublisher auditPublisher,
    IPayrollUnitOfWork unitOfWork)
    : ICommandHandler<GenerateBankFileCommand, PayrollBankFileDownload>
{
    // Lo que admite el banco: desde hoy y hasta 90 días después.
    private const int MaxDaysAhead = 90;

    public async Task<PayrollBankFileDownload> HandleAsync(GenerateBankFileCommand command, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken,
            PayrollPermissions.PeriodRead, PayrollPermissions.PeriodApprove);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);
        var applicationDate = command.Request.ApplicationDate!.Value;
        if (applicationDate < calendar.Today || applicationDate > calendar.Today.AddDays(MaxDaysAhead))
        {
            throw new ValidationException(
            [
                new ValidationFailure("applicationDate", $"Elige una fecha entre hoy y los próximos {MaxDaysAhead} días."),
            ]);
        }

        var context = await sources.LoadAsync(command.TenantId, command.PeriodId, cancellationToken);
        var taxId = BankFileCompany.TaxIdDigits(context.Company.DocumentType, context.Company.TaxId);
        if (taxId is null || string.IsNullOrWhiteSpace(BankFileText.Name(context.Company.Name, 16)))
        {
            throw new PayrollDomainException(
                PayrollErrorCodes.BankFileCompanyDataInvalid,
                "Revisa el número de identificación y el nombre de la compañía antes de descargar el archivo.");
        }

        var requested = command.Request.AccountNumber?.Trim();
        var account = context.Accounts.FirstOrDefault(candidate => candidate.AccountNumber == requested);
        if (account?.FileDigits is not { } accountDigits)
        {
            const string message = "Elige una cuenta pagadora de Bancolombia de la compañía, de máximo 11 dígitos.";
            throw new PayrollDomainException(
                PayrollErrorCodes.BankFileAccountInvalid,
                message,
                new Dictionary<string, string[]>(StringComparer.Ordinal) { ["accountNumber"] = [message] });
        }

        if (context.Plan.Missing.Count > 0)
        {
            throw new PayrollDomainException(
                PayrollErrorCodes.BankFileMissingData,
                "Faltan datos de pago de algunos empleados. Complétalos en Recursos humanos e intenta de nuevo.");
        }

        if (context.Plan.PaidCount == 0)
        {
            throw new PayrollDomainException(
                PayrollErrorCodes.BankFileNobodyToPay, "No hay empleados a quienes pagar con el archivo plano.");
        }

        // El validador ya la aceptó: que no se pueda leer sería un error de programación.
        if (!BatchSequence.TryParse(command.Request.Sequence, out var sequence))
        {
            throw new InvalidOperationException("La secuencia de lote no pasó por el validador.");
        }

        var content = BancolombiaPayrollFile.Write(new PayrollBankFile(
            taxId,
            context.Company.Name,
            calendar.Today,
            sequence,
            applicationDate,
            account.AccountType,
            accountDigits,
            context.Period.EndDate,
            context.Plan.Payments));

        PayrollSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, PayrollAuditActions.BankFileDownloaded,
            PayrollAuditActions.Resources.Period, context.Period.Id.ToString(), [], calendar.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return new PayrollBankFileDownload(
            Encoding.ASCII.GetBytes(content),
            $"bancolombia-nomina-{context.Period.StartDate:yyyy-MM-dd}-a-{context.Period.EndDate:yyyy-MM-dd}.txt");
    }
}
