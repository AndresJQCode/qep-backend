using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Payroll.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-10 §2.3 (rebanada 4): todo lo que la nómina guarda de la empresa. Los periodos van primero y se llevan en cascada sus
/// novedades, notas, eventos y resultados por empleado, que no tienen <c>tenant_id</c>. Las ausencias van en una sola sentencia: la FK
/// de una prórroga a su ausencia (<c>extension_of</c>) es RESTRICT y se revisa al final de la sentencia. Los ajustes, los periodos, las
/// vacaciones, los saldos de vacaciones, las solicitudes y las ausencias apuntan a <c>companies.companies</c> con RESTRICT: este
/// purgador corre en <see cref="TenantDataPurgeStage.Default"/>, antes del de Companies (§2.4). La nómina no guarda objetos en R2.
/// </summary>
internal sealed class PayrollTenantDataPurger(PayrollDbContext dbContext) : ITenantDataPurger
{
    public string Source => "payroll";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("payroll", "absences"),
        new("payroll", "company_settings"),
        new("payroll", "concepts"),
        new("payroll", "leave_requests"),
        new("payroll", "periods"),
        new("payroll", "recurring_concepts"),
        new("payroll", "vacation_balances"),
        new("payroll", "vacations"),
    ];

    /// <summary>Los periodos de nómina de la empresa (la definición de la rebanada 1, spec 2026-12-08 §2.6).</summary>
    public async Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var payrollPeriods = await dbContext.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM payroll.periods WHERE tenant_id = {tenantId}
            """).SingleAsync(cancellationToken);
        return TenantDataCounts.Zero with { PayrollPeriods = payrollPeriods };
    }

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        // Cascada a period_events, period_inputs, period_notes y employee_results.
        var rows = await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM payroll.periods WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM payroll.absences WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM payroll.vacations WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM payroll.recurring_concepts WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM payroll.concepts WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM payroll.vacation_balances WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM payroll.leave_requests WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM payroll.company_settings WHERE tenant_id = {tenantId}", cancellationToken);

        return rows;
    }
}
