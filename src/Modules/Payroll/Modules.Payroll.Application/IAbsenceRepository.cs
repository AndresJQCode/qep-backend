using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

/// <summary>Las ausencias. Todo método lleva el tenant: una lectura nunca cruza de tenant.</summary>
public interface IAbsenceRepository
{
    /// <summary>Rastreado. Nulo si no existe en el tenant.</summary>
    Task<Absence?> FindAsync(Guid tenantId, AbsenceId id, CancellationToken cancellationToken);

    /// <summary>Las del empleado en esa empresa, sin seguimiento: del inicio más reciente al más viejo, con desempate por id.</summary>
    Task<IReadOnlyList<Absence>> ListByEmployeeAsync(
        Guid tenantId, Guid companyId, Guid employeeId, CancellationToken cancellationToken);

    /// <summary>Company-wide, no tracking: start ≤ <paramref name="lastDay"/> and end ≥ <paramref name="firstDay"/>.</summary>
    Task<IReadOnlyList<Absence>> ListOverlappingAsync(
        Guid tenantId, Guid companyId, DateOnly firstDay, DateOnly lastDay, CancellationToken cancellationToken);

    /// <summary>
    /// Every absence, whatever its dates, of the employees of the company that have one in that range; no tracking. The day number and
    /// the base of an absence come from its whole chain, which can start months before.
    /// </summary>
    Task<IReadOnlyList<Absence>> ListOfEmployeesOverlappingAsync(
        Guid tenantId, Guid companyId, DateOnly firstDay, DateOnly lastDay, CancellationToken cancellationToken);

    void Add(Absence absence);

    void Remove(Absence absence);
}
