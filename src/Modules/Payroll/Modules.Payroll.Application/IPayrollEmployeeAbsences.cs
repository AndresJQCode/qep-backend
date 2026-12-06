namespace Modules.Payroll.Application;

/// <summary>
/// El puerto de lectura con que Hr sabe si un empleado tiene ausencias antes de borrarlo (A-5, spec 2026-12-03, «R3»): borrarlo dejaría
/// la ausencia huérfana con su tipo y su nota, que son datos de salud. Hr no puede referenciar a Payroll, así que el Bootstrapper lo
/// traduce al puerto de Hr, como <see cref="IPayrollFrozenPeriods"/>.
/// </summary>
public interface IPayrollEmployeeAbsences
{
    /// <summary>Si el empleado tiene alguna ausencia en cualquier empresa del tenant, con cualquier fecha.</summary>
    Task<bool> AnyOfEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken cancellationToken);
}
