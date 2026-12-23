using Microsoft.Extensions.Logging;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>Un proyecto nacido de una cotización, lo único que el proceso de los hitos por fecha necesita de él: con la cotización se lee su plan
/// congelado, y el nombre viaja en el aviso.</summary>
public sealed record ProjectDueMilestoneProject(Guid Id, Guid QuotationId, string Name);

/// <summary>
/// Lo que el proceso de los hitos por fecha lee de los proyectos (spec 2026-12-22, tarjeta 640). Calco de <c>ISupportAutoCloseFeed</c>: sin
/// <c>tenantId</c> sólo en <see cref="ListTenantIdsAsync"/>, que devuelve ids de empresa y nada más; el resto filtra por empresa. Un proyecto en
/// blanco no sale: no tiene plan de cobro, así que no tiene hitos.
/// </summary>
public interface IProjectDueMilestoneFeed
{
    /// <summary>Las empresas con al menos un proyecto nacido de una cotización, en el orden de la base.</summary>
    Task<IReadOnlyList<Guid>> ListTenantIdsAsync(CancellationToken cancellationToken);

    /// <summary>Los proyectos de la empresa nacidos de una cotización, de cualquier estado (uno pausado también se cobra), ordenados por
    /// <c>Id</c>. <paramref name="afterProjectId"/> es el último <c>Id</c> de la página anterior (<c>null</c> para la primera): así se recorren
    /// todas las páginas sin repetir ni saltar un proyecto.</summary>
    Task<IReadOnlyList<ProjectDueMilestoneProject>> ListProjectsAsync(
        Guid tenantId, Guid? afterProjectId, int take, CancellationToken cancellationToken);
}

/// <summary>Un hito por fecha que ya venció y nadie ha tocado. <paramref name="Target"/> trae lo que se cobra, tal como la cotización lo congeló;
/// <paramref name="DueOn"/> es la fecha del hito, no el día en que corrió el proceso.</summary>
internal sealed record ProjectDueMilestone(Guid ProjectId, string ProjectName, ProjectChargeTarget Target, DateOnly DueOn);

/// <summary>
/// De una página de proyectos, los hitos por fecha vencidos que nadie ha tocado (spec 2026-12-22, tarjeta 640). Una consulta de planes
/// (<see cref="IProjectsBillingPlanSource.FindManyAsync"/>) y una de hitos tocados para toda la página, nunca una por proyecto. «Hoy» es el de la
/// zona de la empresa (<see cref="ITenantClock"/>) evaluado en el instante que pasa quien llama, así la fecha y el resto de lo que se escribe
/// salen del mismo instante. Un hito con <b>cualquier</b> cobro, también anulado, no sale: lo que una persona marcó o anuló no se deshace solo.
/// Es sólo lectura: no decide ni escribe nada.
/// </summary>
public sealed partial class ProjectDueMilestoneReader(
    IProjectsBillingPlanSource plans,
    IProjectChargeRepository charges,
    ITenantClock tenantClock,
    ILogger<ProjectDueMilestoneReader>? logger = null)
{
    internal async Task<IReadOnlyList<ProjectDueMilestone>> ListDueAsync(
        Guid tenantId,
        DateTimeOffset now,
        IReadOnlyList<ProjectDueMilestoneProject> page,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.Count == 0)
        {
            return [];
        }

        var calendar = await tenantClock.GetAsync(tenantId, cancellationToken);
        var today = new TenantCalendar(now, calendar.TimeZone).Today;

        // Un proyecto cuya cotización no tiene plan, o tiene uno ilegible, queda fuera del diccionario: se salta y se registra con su id.
        var found = await plans.FindManyAsync(tenantId, page.Select(project => project.QuotationId).Distinct().ToList(), cancellationToken);
        if (logger is not null)
        {
            foreach (var project in page.Where(project => !found.ContainsKey(project.QuotationId)))
            {
                LogNoPlan(logger, project.Id, project.QuotationId);
            }
        }

        var candidates = page
            .Where(project => found.TryGetValue(project.QuotationId, out var plan)
                && plan.Milestones.Any(milestone => ProjectDateMilestone.IsDue(milestone.Trigger, milestone.Date, today)))
            .ToList();
        if (candidates.Count == 0)
        {
            return [];
        }

        // Los ids de hito salen de la foto de cada cotización y se pueden repetir entre proyectos: lo tocado se identifica por proyecto e hito.
        var touched = (await charges.ListTouchedMilestonesAsync(tenantId, candidates.Select(project => project.Id).ToList(), cancellationToken))
            .Select(row => (row.ProjectId, row.MilestoneId))
            .ToHashSet();
        return candidates
            .SelectMany(project =>
            {
                var plan = found[project.QuotationId];
                return plan.Milestones
                    .Where(milestone => ProjectDateMilestone.IsDue(milestone.Trigger, milestone.Date, today)
                        && !touched.Contains((project.Id, milestone.Id)))
                    .Select(milestone => new ProjectDueMilestone(
                        project.Id, project.Name, ProjectChargeTarget.OfMilestone(plan, milestone), milestone.Date!.Value));
            })
            .OrderBy(due => due.DueOn)
            .ThenBy(due => due.ProjectId)
            .ToList();
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The quotation {QuotationId} of project {ProjectId} has no readable frozen billing plan; its milestones are not charged.")]
    private static partial void LogNoPlan(ILogger logger, Guid projectId, Guid quotationId);
}
