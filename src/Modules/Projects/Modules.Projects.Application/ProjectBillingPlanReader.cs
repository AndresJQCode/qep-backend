using Microsoft.Extensions.Logging;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>
/// El plan de cobro de un proyecto, leído en un solo sitio para que leer el plan (<see cref="GetProjectBillingHandler"/>) y marcar un cobro
/// (<see cref="ChargeProjectMilestoneHandler"/>) vean lo mismo (spec 2026-12-22, tarjeta 633). Un proyecto en blanco no tiene plan acordado:
/// se cobra por lo ejecutado, en la moneda de la empresa, sin hitos ni soporte. Uno nacido de una cotización lee sus hitos y su soporte
/// congelados por <see cref="IProjectsBillingPlanSource"/> y nunca los recalcula. Es el <b>único</b> consumidor de ese puerto en Proyectos y el
/// único sitio donde los hitos de las fases opcionales agregadas después se unen al plan (tarjeta 670, <see cref="ProjectAddedMilestonePlan"/>).
/// </summary>
public sealed partial class ProjectBillingPlanReader(
    IProjectsBillingPlanSource plans,
    ITenantDefaultCurrency defaultCurrency,
    IProjectAddedMilestoneRepository addedMilestones,
    ILogger<ProjectBillingPlanReader>? logger = null)
{
    public async Task<ProjectsBillingPlan> ReadAsync(Guid tenantId, Project project, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.QuotationId is null)
        {
            return Blank(await defaultCurrency.GetAsync(tenantId, cancellationToken));
        }

        // Un proyecto sólo nace de una cotización aprobada, y ésta no se puede anular (EnsureEditable) ni eliminar (CanBeDeleted): que el
        // plan falte es un dato roto, y no se disfraza de proyecto en blanco.
        var plan = await plans.FindAsync(tenantId, project.QuotationId.Value, cancellationToken)
            ?? throw NoPlan(project.Id, project.QuotationId.Value);
        if (plan.BillingMode != ProjectBillingMode.Fixed)
        {
            return plan;
        }

        var added = await addedMilestones.ListByProjectsAsync(tenantId, [project.Id], cancellationToken);
        return ProjectAddedMilestonePlan.Merge(plan, added);
    }

    /// <summary>Lo que valdría el hito de una fase opcional que se agrega (tarjeta 670). <c>null</c> si el proyecto está en blanco o se cobra por lo
    /// ejecutado: no hay hito que crear. Uno de cobro fijo sin monto es un dato roto y lanza, como el que no tiene plan.</summary>
    public async Task<ProjectsBillingAmounts?> PriceOptionalPhaseAsync(
        Guid tenantId, Project project, Guid phaseId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.QuotationId is not { } quotationId)
        {
            return null;
        }

        var plan = await plans.FindAsync(tenantId, quotationId, cancellationToken) ?? throw NoPlan(project.Id, quotationId);
        if (plan.BillingMode != ProjectBillingMode.Fixed)
        {
            return null;
        }

        return await plans.FindOptionalPhaseAsync(tenantId, quotationId, phaseId, cancellationToken)
            ?? throw new InvalidOperationException(
                $"The quotation '{quotationId}' of project '{project.Id}' has no price for the optional phase '{phaseId}'.");
    }

    /// <summary>El valor cotizado de cada ítem (tarjeta 673), sólo de un proyecto con cotización. Un plan que falta es un dato roto y lanza, como
    /// en <see cref="ReadAsync"/>.</summary>
    public async Task<IReadOnlyList<ProjectsQuotedItemValue>> ListItemValuesAsync(
        Guid tenantId, Project project, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        var quotationId = project.QuotationId
            ?? throw new InvalidOperationException($"The project '{project.Id}' has no quotation to read item values from.");
        return await plans.ListItemValuesAsync(tenantId, quotationId, cancellationToken) ?? throw NoPlan(project.Id, quotationId);
    }

    /// <summary>Lo cotizado por fase y tipo de servicio (tarjeta 676), sólo de un proyecto con cotización. Como en <see cref="ListItemValuesAsync"/>,
    /// un plan que falta es un dato roto y lanza.</summary>
    public async Task<IReadOnlyList<ProjectsQuotedServiceValue>> ListServiceValuesAsync(
        Guid tenantId, Project project, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        var quotationId = project.QuotationId
            ?? throw new InvalidOperationException($"The project '{project.Id}' has no quotation to read service values from.");
        return await plans.ListServiceValuesAsync(tenantId, quotationId, cancellationToken) ?? throw NoPlan(project.Id, quotationId);
    }

    /// <summary>El plan de varios proyectos en una sola consulta de planes y una de moneda (tarjeta 648). Uno en blanco es por lo ejecutado en la
    /// moneda de la empresa. Uno cotizado sin plan, o con uno ilegible, es un dato roto, pero aquí NO lanza: una vista de toda la empresa no se cae por un proyecto.
    /// Queda fuera del resultado y se registra con su id y el de su cotización.
    /// <see cref="ReadAsync"/>, la del proyecto que se mira, sigue lanzando.</summary>
    public async Task<IReadOnlyDictionary<Guid, ProjectsBillingPlan>> ReadManyAsync(
        Guid tenantId, IReadOnlyCollection<ProjectBillingRef> projects, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(projects);
        var quotationIds = projects.Where(project => project.QuotationId is not null).Select(project => project.QuotationId!.Value).Distinct().ToList();
        var found = quotationIds.Count == 0
            ? new Dictionary<Guid, ProjectsBillingPlan>()
            : await plans.FindManyAsync(tenantId, quotationIds, cancellationToken);
        var result = new Dictionary<Guid, ProjectsBillingPlan>();
        ProjectsBillingPlan? blank = null;
        foreach (var project in projects)
        {
            if (project.QuotationId is not { } quotationId)
            {
                blank ??= Blank(await defaultCurrency.GetAsync(tenantId, cancellationToken));
                result[project.Id] = blank;
                continue;
            }

            if (found.TryGetValue(quotationId, out var plan))
            {
                result[project.Id] = plan;
            }
            else if (logger is not null)
            {
                LogNoPlan(logger, project.Id, quotationId);
            }
        }

        var fixedIds = result.Where(pair => pair.Value.BillingMode == ProjectBillingMode.Fixed).Select(pair => pair.Key).ToList();
        if (fixedIds.Count > 0)
        {
            var added = (await addedMilestones.ListByProjectsAsync(tenantId, fixedIds, cancellationToken))
                .ToLookup(milestone => milestone.ProjectId);
            foreach (var projectId in fixedIds)
            {
                result[projectId] = ProjectAddedMilestonePlan.Merge(result[projectId], [.. added[projectId]]);
            }
        }

        return result;
    }

    // Sin cotización no hay plan acordado: se cobra lo ejecutado, en la moneda de la empresa, sin hitos ni soporte y nunca se exige el anticipo. Tampoco
    // hay tarifas congeladas (todo rol usa la de la configuración) ni día de corte (el último día del mes).
    private static ProjectsBillingPlan Blank(string currency) =>
        new(ProjectBillingMode.Executed, currency, false, [], null, [], null, null, 0);

    [LoggerMessage(Level = LogLevel.Error, Message = "The quotation {QuotationId} of project {ProjectId} has no readable frozen billing plan; the project is left out of the view.")]
    private static partial void LogNoPlan(ILogger logger, Guid projectId, Guid quotationId);

    private static InvalidOperationException NoPlan(Guid projectId, Guid quotationId) =>
        new($"The quotation '{quotationId}' of project '{projectId}' has no frozen billing plan.");
}
