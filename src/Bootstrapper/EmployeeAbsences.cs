using Modules.Hr.Application;
using Modules.Payroll.Application;

namespace Bootstrapper;

/// <summary>
/// Adapta las ausencias de Payroll al puerto de Hr (<c>PayrollLayerTests</c> y <c>HrLayerTests</c>: ninguno de los dos referencia al
/// otro). Sólo traduce: la regla de qué impide borrar a un empleado la aplica Hr (A-5, spec 2026-12-03 de ausencias, «R3»).
/// </summary>
internal sealed class EmployeeAbsences(IPayrollEmployeeAbsences absences) : IEmployeeAbsences
{
    public Task<bool> AnyAsync(Guid tenantId, Guid employeeId, CancellationToken cancellationToken) =>
        absences.AnyOfEmployeeAsync(tenantId, employeeId, cancellationToken);
}
