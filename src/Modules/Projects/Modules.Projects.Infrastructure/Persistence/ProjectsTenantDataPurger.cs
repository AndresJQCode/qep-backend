using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>
/// Todo lo que Proyectos guarda de la empresa que se elimina. Etapa <c>Default</c>: ninguna otra tabla referencia las de este módulo
/// por FK. Proyectos no guarda objetos en R2 por su cuenta: el archivo de una orden de compra del cliente es
/// de Storage (dueño de sistema) y se lo lleva el purgador de Storage. Cada tabla nueva con <c>tenant_id</c> se suma acá, o <c>TenantDeletionCoverageTests</c>
/// falla.
/// </summary>
internal sealed class ProjectsTenantDataPurger(ProjectsDbContext dbContext) : ITenantDataPurger
{
    public string Source => "projects";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("projects", "role_costs"),
        new("projects", "roles"),
        new("projects", "service_types"),
        new("projects", "scope_templates"),
        new("projects", "project_added_milestones"),
        new("projects", "project_advance_waivers"),
        new("projects", "project_hours_notices"),
        new("projects", "project_billing_cuts"),
        new("projects", "project_team_members"),
        new("projects", "project_billing_settings"),
        new("projects", "project_charge_lines"),
        new("projects", "project_pre_invoice_links"),
        new("projects", "project_pre_invoices"),
        new("projects", "project_pre_invoice_number_counters"),
        new("projects", "project_charges"),
        new("projects", "client_purchase_orders"),
        new("projects", "project_charge_number_counters"),
        new("projects", "project_time_entries"),
        new("projects", "project_story_timers"),
        new("projects", "project_story_activities"),
        new("projects", "project_story_criteria"),
        new("projects", "project_story_dependencies"),
        new("projects", "project_stories"),
        new("projects", "project_epics"),
        new("projects", "project_status_changes"),
        new("projects", "project_support_notices"),
        new("projects", "project_support_notice_windows"),
        new("projects", "projects"),
    ];

    /// <summary>Nada de lo que la vista previa cuenta es de Proyectos.</summary>
    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        // Los costos antes que los roles (su FK al rol).
        var rows = await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.role_costs WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.roles WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.service_types WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.scope_templates WHERE tenant_id = {tenantId}", cancellationToken);
        // Los hitos agregados antes que los proyectos (su FK al proyecto).
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.project_added_milestones WHERE tenant_id = {tenantId}", cancellationToken);
        // Las exigencias del anticipo quitadas antes que los proyectos (su FK al proyecto).
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.project_advance_waivers WHERE tenant_id = {tenantId}", cancellationToken);
        // Los pasos de estado antes que los proyectos (su FK al proyecto).
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.project_status_changes WHERE tenant_id = {tenantId}", cancellationToken);
        // Los cierres ya avisados del plazo de soporte antes que los proyectos (su FK al proyecto).
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.project_support_notices WHERE tenant_id = {tenantId}", cancellationToken);
        // Las ventanas del aviso antes que los proyectos (su FK al proyecto).
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.project_support_notice_windows WHERE tenant_id = {tenantId}", cancellationToken);
        // El nivel avisado de las horas antes que los proyectos (su FK al proyecto).
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.project_hours_notices WHERE tenant_id = {tenantId}", cancellationToken);
        // Las marcas del corte antes que los proyectos (su FK al proyecto).
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.project_billing_cuts WHERE tenant_id = {tenantId}", cancellationToken);
        // El equipo antes que los ajustes de cobro (su FK a los ajustes) y éstos antes que los proyectos (su FK al proyecto).
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.project_team_members WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.project_billing_settings WHERE tenant_id = {tenantId}", cancellationToken);
        // Las líneas antes que los cobros: la FK en cascada las borraría igual, pero así quedan contadas.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.project_charge_lines WHERE tenant_id = {tenantId}", cancellationToken);
        // Los enlaces antes que las prefacturas, igual que las líneas antes que los cobros.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.project_pre_invoice_links WHERE tenant_id = {tenantId}", cancellationToken);
        // Las prefacturas antes que los cobros, igual que las líneas; su contador no tiene llaves.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.project_pre_invoices WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.project_pre_invoice_number_counters WHERE tenant_id = {tenantId}", cancellationToken);
        // Los cobros antes que los proyectos (su FK al proyecto); el contador no tiene llaves.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.project_charges WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.project_charge_number_counters WHERE tenant_id = {tenantId}", cancellationToken);
        // Las órdenes de compra del cliente después de los cobros que las nombran y antes que los proyectos (su FK al proyecto).
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.client_purchase_orders WHERE tenant_id = {tenantId}", cancellationToken);
        // Tiempo, cronómetros, actividad y criterios antes que historias (su FK a la historia).
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.project_time_entries WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.project_story_timers WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.project_story_activities WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.project_story_criteria WHERE tenant_id = {tenantId}", cancellationToken);
        // Las dependencias antes que las historias: la FK en cascada las borraría igual, pero así quedan contadas.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.project_story_dependencies WHERE tenant_id = {tenantId}", cancellationToken);
        // Historias antes que épicas (la FK de la historia a su épica) y épicas antes que proyectos.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.project_stories WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.project_epics WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.projects WHERE tenant_id = {tenantId}", cancellationToken);
        return rows;
    }
}
