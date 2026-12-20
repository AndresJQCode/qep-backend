using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Payroll.Domain;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

/// <param name="IfMatch">La versión que la pantalla cargó; crudo: el caso de uso lo lee ya autorizado. <c>"0"</c> en la primera escritura.</param>
public sealed record UpdateVacationBalanceCommand(Guid TenantId, Guid EmployeeId, VacationBalanceRequest Request, string? IfMatch)
    : ICommand<EmployeeVacationBalanceDto>;

/// <summary>
/// Guarda el saldo inicial de una compañía. Dos primeros guardados a la vez los separa el índice único, que la unidad de trabajo
/// traduce a 412. Responde la colección entera del empleado, que es lo que la pantalla repinta.
/// </summary>
public sealed class UpdateVacationBalanceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    PayrollCompanies companies,
    IPayrollHrDirectory hr,
    IVacationBalanceRepository balances,
    IPayrollUnitOfWork unitOfWork,
    IPayrollAuditPublisher auditPublisher,
    VacationBalanceComposer composer,
    IValidator<VacationBalanceRequest> validator)
    : ICommandHandler<UpdateVacationBalanceCommand, EmployeeVacationBalanceDto>
{
    public async Task<EmployeeVacationBalanceDto> HandleAsync(
        UpdateVacationBalanceCommand command, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken, PayrollPermissions.RequestManage);
        var expectedVersion = IfMatchPrecondition.RequireVersion(command.IfMatch, IfMatchZero.Accepted, PayrollSupport.IfMatchRequired);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var employee = await hr.FindEmployeeContractsAsync(command.TenantId, command.EmployeeId, cancellationToken)
            ?? throw PayrollNotFound.Employee(command.EmployeeId);
        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);
        var companyId = command.Request.CompanyId!.Value;
        var initialDays = command.Request.InitialDays!.Value;
        var asOfDate = command.Request.AsOfDate!.Value;
        EnsureFitsTheContracts(employee, companyId, asOfDate, calendar.Today);
        PayrollCompanies.EnsureActive(
            await companies.RequireAsync(command.TenantId, companyId, cancellationToken),
            "An inactive company cannot change its vacation balances.");

        var saved = await balances.FindAsync(command.TenantId, companyId, employee.EmployeeId, cancellationToken);
        var changed = new List<string>(2);
        if (saved is null)
        {
            PayrollSupport.EnsureVersion(0, expectedVersion);
            saved = VacationBalance.Create(
                VacationBalanceId.New(), command.TenantId, companyId, employee.EmployeeId, initialDays, asOfDate, calendar.UtcNow);
            balances.Add(saved);
            changed.AddRange(["initialDays", "asOfDate"]);
        }
        else
        {
            PayrollSupport.EnsureVersion(saved.Version, expectedVersion);
            PayrollSupport.Diff(changed, "initialDays", saved.InitialDays, initialDays);
            PayrollSupport.Diff(changed, "asOfDate", saved.AsOfDate, asOfDate);
            saved.Update(initialDays, asOfDate, calendar.UtcNow);
        }

        PayrollSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, PayrollAuditActions.VacationBalanceUpdated,
            PayrollAuditActions.Resources.VacationBalance, saved.Id.Value.ToString(), changed, calendar.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return new EmployeeVacationBalanceDto(
            employee.EmployeeId,
            await composer.ComposeAsync(command.TenantId, employee, calendar.Today, cancellationToken));
    }

    // Lo que el validador no puede ver sin datos: la compañía del saldo y su fecha contra los contratos.
    private static void EnsureFitsTheContracts(HrEmployeeContracts employee, Guid companyId, DateOnly asOfDate, DateOnly today)
    {
        var starts = employee.Contracts
            .Where(contract => contract.CompanyId == companyId && contract.ContractType == "Employee")
            .Select(contract => contract.StartDate)
            .ToList();
        if (starts.Count == 0)
        {
            throw Invalid("companyId", "El empleado no tiene contrato con esa empresa.");
        }

        if (asOfDate > today)
        {
            throw Invalid("asOfDate", "La fecha del saldo no puede ser futura.");
        }

        if (asOfDate < starts.Min())
        {
            throw Invalid("asOfDate", "La fecha del saldo es anterior al contrato.");
        }
    }

    private static ValidationException Invalid(string field, string message) => new([new ValidationFailure(field, message)]);
}
