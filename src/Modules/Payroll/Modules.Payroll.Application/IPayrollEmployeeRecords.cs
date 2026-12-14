namespace Modules.Payroll.Application;

/// <summary>
/// El puerto de lectura con que Hr sabe si Payroll guarda algo de un empleado antes de borrarlo (A-5, spec 2026-12-03 de ausencias, y
/// spec 2026-12-11, y las solicitudes, spec 2026-12-14): borrarlo dejaría huérfanas sus ausencias (datos de salud), vacaciones,
/// saldos de vacaciones, solicitudes, conceptos recurrentes, novedades, notas y resultados, que guardan <c>employee_id</c> sin llave
/// foránea. Hr no puede referenciar a Payroll, así que el Bootstrapper lo traduce al puerto de Hr, como
/// <see cref="IPayrollFrozenPeriods"/>.
/// </summary>
public interface IPayrollEmployeeRecords
{
    /// <summary>
    /// Si el empleado tiene alguna fila en Payroll (ausencia, vacación, saldo de vacaciones, solicitud, concepto recurrente, novedad,
    /// nota o resultado de un período), en cualquier compañía del tenant, con cualquier fecha y con el período o la solicitud en
    /// cualquier estado.
    /// </summary>
    Task<bool> AnyOfEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken cancellationToken);
}
