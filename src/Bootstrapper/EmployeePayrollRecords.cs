using Modules.Hr.Application;
using Modules.Payroll.Application;

namespace Bootstrapper;

/// <summary>
/// Adapta lo que Payroll guarda de un empleado al puerto de Hr (<c>PayrollLayerTests</c> y <c>HrLayerTests</c>: ninguno de los dos
/// referencia al otro). Sólo traduce: la regla de qué impide borrar a un empleado la aplica Hr (A-5, spec 2026-12-03 de ausencias, y
/// spec 2026-12-11).
/// </summary>
internal sealed class EmployeePayrollRecords(IPayrollEmployeeRecords records) : IEmployeePayrollRecords
{
    public Task<bool> AnyAsync(Guid tenantId, Guid employeeId, CancellationToken cancellationToken) =>
        records.AnyOfEmployeeAsync(tenantId, employeeId, cancellationToken);
}
