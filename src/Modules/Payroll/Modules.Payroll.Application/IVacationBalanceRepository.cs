using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

/// <summary>El saldo inicial de vacaciones por compañía y empleado. Todo método lleva el tenant: una lectura nunca cruza de tenant.</summary>
public interface IVacationBalanceRepository
{
    /// <summary>Rastreado: lo que se le haga se guarda con el unit of work. Nulo si nunca se guardó.</summary>
    Task<VacationBalance?> FindAsync(Guid tenantId, Guid companyId, Guid employeeId, CancellationToken cancellationToken);

    /// <summary>Los saldos guardados del empleado en todas sus compañías, sin seguimiento.</summary>
    Task<IReadOnlyList<VacationBalance>> ListByEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken cancellationToken);

    void Add(VacationBalance balance);
}
