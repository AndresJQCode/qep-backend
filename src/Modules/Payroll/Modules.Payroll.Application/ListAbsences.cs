using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

public sealed record ListAbsencesQuery(Guid TenantId, Guid CompanyId, Guid EmployeeId) : IQuery<IReadOnlyList<AbsenceDto>>;

/// <summary>The absences of an employee in the company, most recent first. Whoever can read periods reads them.</summary>
public sealed class ListAbsencesHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    PayrollCompanies companies,
    PayrollEmployees employees,
    AbsenceComposer composer)
    : IQueryHandler<ListAbsencesQuery, IReadOnlyList<AbsenceDto>>
{
    public async Task<IReadOnlyList<AbsenceDto>> HandleAsync(ListAbsencesQuery query, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken, PayrollPermissions.PeriodRead);
        await companies.RequireAsync(query.TenantId, query.CompanyId, cancellationToken);
        await employees.RequireInCompanyAsync(query.TenantId, query.CompanyId, query.EmployeeId, cancellationToken);

        return await composer.ListAsync(query.TenantId, query.CompanyId, query.EmployeeId, cancellationToken);
    }
}
