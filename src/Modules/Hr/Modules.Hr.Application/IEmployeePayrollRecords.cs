namespace Modules.Hr.Application;

/// <summary>
/// Si Payroll guarda algo de un empleado (ausencias, vacaciones, conceptos recurrentes, novedades, notas o resultados de un período):
/// con alguna fila no se borra, porque quedaría huérfana con datos personales o de salud (A-5, spec 2026-12-03 de ausencias, y spec
/// 2026-12-11). Hr no referencia a Payroll: lo implementa un adaptador del Bootstrapper sobre el puerto de lectura de Payroll, como
/// <see cref="IFrozenPayrollPeriods"/>.
/// </summary>
public interface IEmployeePayrollRecords
{
    /// <summary>Si el empleado tiene alguna fila en Payroll, en cualquier empresa del tenant y con el período en cualquier estado.</summary>
    Task<bool> AnyAsync(Guid tenantId, Guid employeeId, CancellationToken cancellationToken);
}
