using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>
/// El plan de cobro de un proyecto, leído en un solo sitio para que leer el plan (<see cref="GetProjectBillingHandler"/>) y marcar un cobro
/// (<see cref="ChargeProjectMilestoneHandler"/>) vean lo mismo (spec 2026-12-22, tarjeta 633). Un proyecto en blanco no tiene plan acordado:
/// se cobra por lo ejecutado, en la moneda de la empresa, sin hitos ni soporte. Uno nacido de una cotización lee sus hitos y su soporte
/// congelados por <see cref="IProjectsBillingPlanSource"/> y nunca los recalcula.
/// </summary>
public sealed class ProjectBillingPlanReader(IProjectsBillingPlanSource plans, ITenantDefaultCurrency defaultCurrency)
{
    public async Task<ProjectsBillingPlan> ReadAsync(Guid tenantId, Project project, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.QuotationId is null)
        {
            // Sin cotización no hay plan acordado: se cobra lo ejecutado, en la moneda de la empresa, y nunca se exige el anticipo. Tampoco hay
            // tarifas congeladas: todo rol usa la de la configuración.
            return new ProjectsBillingPlan(
                ProjectBillingMode.Executed, await defaultCurrency.GetAsync(tenantId, cancellationToken), false, [], null, [], null);
        }

        // Un proyecto sólo nace de una cotización aprobada, y ésta no se puede anular (EnsureEditable) ni eliminar (CanBeDeleted): que el
        // plan falte es un dato roto, y no se disfraza de proyecto en blanco.
        return await plans.FindAsync(tenantId, project.QuotationId.Value, cancellationToken)
            ?? throw new InvalidOperationException(
                $"The quotation '{project.QuotationId}' of project '{project.Id}' has no frozen billing plan.");
    }
}
