namespace Modules.Hr.Application;

/// <summary>
/// Si un empleado tiene ausencias de nómina (incapacidades y licencias): con alguna no se borra, porque quedaría huérfana con su tipo y
/// su nota, que son datos de salud (A-5, spec 2026-12-03 de ausencias, «R3»). Hr no referencia a Payroll: lo implementa un adaptador
/// del Bootstrapper sobre el puerto de lectura de Payroll, como <see cref="IFrozenPayrollPeriods"/>.
/// </summary>
public interface IEmployeeAbsences
{
    /// <summary>Si el empleado tiene alguna ausencia en cualquier empresa del tenant.</summary>
    Task<bool> AnyAsync(Guid tenantId, Guid employeeId, CancellationToken cancellationToken);
}
