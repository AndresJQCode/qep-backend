namespace Modules.Payroll.Application;

/// <summary>
/// La ficha de quien llama: su membresía en el tenant y, con ella, sus contratos en Hr. Las rutas <c>/my/*</c> no reciben
/// <c>employeeId</c>, así que no hay forma de pedir lo de otro. Sin membresía o sin ficha vinculada es el mismo 404.
/// </summary>
public sealed class PayrollLinkedEmployees(IPayrollMemberDirectory members, IPayrollHrDirectory hr)
{
    /// <summary>Nulo sin membresía o sin ficha vinculada.</summary>
    public async Task<HrEmployeeContracts?> FindAsync(Guid tenantId, Guid subjectId, CancellationToken cancellationToken) =>
        await members.FindMembershipIdAsync(tenantId, subjectId, cancellationToken) is { } membershipId
            ? await hr.FindEmployeeContractsByMemberAsync(tenantId, membershipId, cancellationToken)
            : null;

    public async Task<HrEmployeeContracts> RequireAsync(Guid tenantId, Guid subjectId, CancellationToken cancellationToken) =>
        await FindAsync(tenantId, subjectId, cancellationToken) ?? throw PayrollNotFound.EmployeeNotLinked();
}
