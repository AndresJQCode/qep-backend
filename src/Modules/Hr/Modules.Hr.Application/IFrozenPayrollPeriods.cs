namespace Modules.Hr.Application;

/// <summary>Una nómina congelada (<c>Approved</c> o <c>Closed</c>): empresa, inicio y fin.</summary>
public sealed record FrozenPayrollPeriod(Guid CompanyId, DateOnly StartDate, DateOnly EndDate);

/// <summary>
/// Las nóminas congeladas: las que ya usaron los registros de un empleado (spec 2026-11-26, «Nómina») y las de una compañía, con o sin
/// resultado del empleado, para las fechas que agregan días de contrato (spec 2026-12-13). Hr no referencia
/// a Payroll: lo implementa un adaptador del Bootstrapper sobre el puerto de lectura de Payroll, como <see cref="ILegalParameterUsage"/>.
/// </summary>
public interface IFrozenPayrollPeriods
{
    Task<IReadOnlyList<FrozenPayrollPeriod>> ListForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken cancellationToken);

    Task<IReadOnlyList<FrozenPayrollPeriod>> ListForCompaniesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> companyIds, CancellationToken cancellationToken);
}
