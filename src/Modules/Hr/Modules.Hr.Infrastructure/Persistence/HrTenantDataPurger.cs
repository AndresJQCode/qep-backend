using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Hr.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-10 §2.3 (rebanada 4): todo lo que RRHH guarda de la empresa. Los empleados van primero: se llevan en cascada sus
/// contratos (y con ellos los registros salariales, las renovaciones, los registros de cargo y lugar y los requisitos de examen de
/// egreso), sus exámenes médicos y su actividad. Los registros de cargo apuntan con RESTRICT a áreas, cargos, sedes y lugares de
/// trabajo, y los lugares a las sedes: por eso esos catálogos van después. Las sedes y los contratos apuntan a
/// <c>companies.companies</c> con RESTRICT: este purgador corre en <see cref="TenantDataPurgeStage.Default"/>, antes del de Companies
/// (§2.4). <c>hr.legal_parameters*</c> son globales y se quedan.
///
/// <para>No publica <c>hr.employee.documents-released.v1</c> ni toca R2 (§2.8): ese aviso es para quien suelta un PDF que otro podría
/// seguir usando, y en la eliminación no queda nadie que lo use. Los PDF son filas de <c>storage.file_resources</c> que borra el
/// purgador de Storage, sin preguntar a <c>IHrDocumentReferences</c>; un evento publicado aquí se consumiría sobre filas ya
/// borradas.</para>
/// </summary>
internal sealed class HrTenantDataPurger(HrDbContext dbContext) : ITenantDataPurger
{
    public string Source => "hr";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("hr", "areas"),
        new("hr", "birthday_notice_digests"),
        new("hr", "birthday_notice_runs"),
        new("hr", "birthday_notice_settings"),
        new("hr", "daily_digests"),
        new("hr", "employee_activity"),
        new("hr", "employees"),
        new("hr", "exit_exam_requirements"),
        new("hr", "medical_exams"),
        new("hr", "positions"),
        new("hr", "sites"),
        new("hr", "tenant_runs"),
        new("hr", "workplaces"),
    ];

    /// <summary>Nada de lo que la vista previa cuenta es de RRHH.</summary>
    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        // Cascada a employment_contracts (→ salary_records, contract_renewals, assignment_records, exit_exam_requirements),
        // medical_exams, exit_exam_requirements y employee_activity.
        var rows = await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM hr.employees WHERE tenant_id = {tenantId}", cancellationToken);

        // RESTRICT de assignment_records (ya borrados) a los cuatro catálogos, y de workplaces a sites.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM hr.workplaces WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM hr.sites WHERE tenant_id = {tenantId}", cancellationToken);
        // Los cargos se apuntan entre sí con RESTRICT: se suelta el jefe antes de borrarlos. No cuenta como fila purgada.
        await dbContext.Database.ExecuteSqlAsync(
            $"UPDATE hr.positions SET reports_to_id = NULL WHERE tenant_id = {tenantId} AND reports_to_id IS NOT NULL",
            cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM hr.positions WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM hr.areas WHERE tenant_id = {tenantId}", cancellationToken);

        // Sin FK: ajustes y corridas de los avisos de cumpleaños y de exámenes.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM hr.birthday_notice_settings WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM hr.birthday_notice_digests WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM hr.birthday_notice_runs WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM hr.daily_digests WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM hr.tenant_runs WHERE tenant_id = {tenantId}", cancellationToken);

        return rows;
    }
}
