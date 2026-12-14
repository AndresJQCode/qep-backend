namespace Modules.Payroll.Application;

/// <summary>
/// La ficha de quien llama: su membresía en el tenant y, con ella, sus contratos en Hr. Las rutas <c>/my/*</c> no reciben
/// <c>employeeId</c>, así que no hay forma de pedir lo de otro. Sin membresía o sin ficha vinculada es el mismo 404.
/// </summary>
public sealed class PayrollLinkedEmployees(IPayrollMemberDirectory members, IPayrollHrDirectory hr)
{
    public async Task<HrEmployeeContracts> RequireAsync(Guid tenantId, Guid subjectId, CancellationToken cancellationToken)
    {
        var membershipId = await members.FindMembershipIdAsync(tenantId, subjectId, cancellationToken)
            ?? throw PayrollNotFound.EmployeeNotLinked();
        return await hr.FindEmployeeContractsByMemberAsync(tenantId, membershipId, cancellationToken)
            ?? throw PayrollNotFound.EmployeeNotLinked();
    }
}
