using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Companies.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 §2.3: las empresas facturadoras del tenant. Es el único purgador de la etapa
/// <see cref="TenantDataPurgeStage.AfterReferrers"/>: <c>pos.cash_sessions.company_id</c>,
/// <c>support.form_versions.organization_company_id</c>, <c>hr.sites.company_id</c>, <c>hr.employment_contracts.company_id</c>,
/// <c>payroll.company_settings.company_id</c>, <c>payroll.periods.company_id</c>, <c>payroll.vacations.company_id</c> y
/// <c>payroll.absences.company_id</c> la referencian por FK RESTRICT, así que corre cuando Pos, Soporte, RRHH y Nómina ya borraron lo
/// suyo (spec §2.4; la de Soporte, spec 2026-12-09 de mensajería §2.4; las de RRHH y Nómina, spec 2026-12-10 §2.4).
/// </summary>
internal sealed class CompaniesTenantDataPurger(CompaniesDbContext dbContext) : ITenantDataPurger
{
    public string Source => "companies";

    public int Stage => TenantDataPurgeStage.AfterReferrers;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("companies", "companies"),
        new("companies", "company_withholding_tax_rates"),
    ];

    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    // Cascada a las tasas de retención y las cuentas bancarias.
    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM companies.companies WHERE tenant_id = {tenantId}", cancellationToken);
}
