using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Companies.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 §2.3: las empresas facturadoras del tenant. Es el único purgador de la etapa
/// <see cref="TenantDataPurgeStage.AfterReferrers"/>: <c>pos.cash_sessions.company_id</c> y
/// <c>support.form_versions.organization_company_id</c> la referencian por FK RESTRICT, así que corre cuando Pos ya borró sus cajas y
/// Soporte sus versiones del formulario (spec §2.4; la de Soporte, spec 2026-12-09 de mensajería §2.4).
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
