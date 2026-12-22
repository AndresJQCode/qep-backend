using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>Lo que el anticipo pendiente de un proyecto suma, para el tablero y para quitar la exigencia: el porcentaje y el monto
/// <b>antes de IVA</b> de los hitos del anticipo, también los ya pagados. <c>Percent</c> es <c>null</c> si algún hito se acordó por monto: no
/// se deriva un porcentaje que nadie acordó (como <c>GET …/billing</c>).</summary>
public sealed record ProjectPendingAdvance(decimal? Percent, decimal Amount);

/// <summary>
/// La lectura del anticipo, en un solo sitio para que mover una historia, el tablero, la lista y quitar la exigencia vean lo mismo (spec
/// 2026-12-22, tarjeta 638). La regla vive en <see cref="ProjectAdvance.IsPending"/>; acá sólo se juntan sus tres datos: la exigencia en el plan
/// congelado de la cotización, la exigencia quitada y los hitos pagados. Nada se guarda como estado. Sin la exigencia no hay consultas de más:
/// no se leen cobros ni exigencias quitadas.
/// </summary>
public sealed class ProjectAdvanceReader(
    ProjectBillingPlanReader planReader,
    IProjectsBillingPlanSource plans,
    IProjectChargeRepository charges,
    IProjectAdvanceWaiverRepository waivers)
{
    /// <summary>Lee el plan del proyecto (<see cref="ProjectBillingPlanReader"/>: uno en blanco no exige nada) y responde si espera el anticipo.</summary>
    public async Task<ProjectPendingAdvance?> FindPendingAsync(Guid tenantId, Project project, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        var plan = await planReader.ReadAsync(tenantId, project, cancellationToken);
        return await FindPendingAsync(tenantId, project.Id, plan, cancellationToken);
    }

    /// <summary><c>null</c> si nada bloquea: la cotización no la exige, no tiene hito de anticipo, se quitó la exigencia o todos están pagados.</summary>
    public async Task<ProjectPendingAdvance?> FindPendingAsync(
        Guid tenantId, Guid projectId, ProjectsBillingPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var milestones = plan.AdvanceMilestones;
        if (!plan.AdvanceRequired || milestones.Count == 0)
        {
            return null;
        }

        var waived = (await waivers.ListProjectIdsAsync(tenantId, [projectId], cancellationToken)).Contains(projectId);
        var paid = (await charges.ListPaidMilestonesAsync(tenantId, [projectId], cancellationToken))
            .Where(row => row.ProjectId == projectId)
            .Select(row => row.MilestoneId)
            .ToHashSet();
        if (!ProjectAdvance.IsPending(plan.AdvanceRequired, waived, milestones.Select(milestone => milestone.Id).ToList(), paid))
        {
            return null;
        }

        return new ProjectPendingAdvance(
            milestones.Any(milestone => milestone.Percent is null) ? null : milestones.Sum(milestone => milestone.Percent!.Value),
            milestones.Sum(milestone => milestone.Amounts.Base));
    }

    /// <summary>Los proyectos de la lista que esperan el anticipo, con una consulta de planes, una de exigencias quitadas y una de pagos para
    /// toda la lista, nunca una por fila. Una cotización sin plan congelado no tumba la lista: esa fila no espera nada (un proyecto en blanco
    /// tampoco).</summary>
    public async Task<IReadOnlySet<Guid>> ListWaitingAsync(
        Guid tenantId, IReadOnlyList<ProjectListRow> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var quotationIds = rows.Where(row => row.QuotationId is not null).Select(row => row.QuotationId!.Value).Distinct().ToList();
        if (quotationIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var found = await plans.FindManyAsync(tenantId, quotationIds, cancellationToken);
        var candidates = rows
            .Where(row => row.QuotationId is { } quotationId
                && found.TryGetValue(quotationId, out var plan)
                && plan.AdvanceRequired
                && plan.AdvanceMilestones.Count > 0)
            .ToList();
        if (candidates.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var projectIds = candidates.Select(row => row.Id).ToList();
        var waived = await waivers.ListProjectIdsAsync(tenantId, projectIds, cancellationToken);
        var paid = (await charges.ListPaidMilestonesAsync(tenantId, projectIds, cancellationToken))
            .GroupBy(row => row.ProjectId)
            .ToDictionary(group => group.Key, group => group.Select(row => row.MilestoneId).ToHashSet());
        return candidates
            .Where(row =>
            {
                var plan = found[row.QuotationId!.Value];
                return ProjectAdvance.IsPending(
                    plan.AdvanceRequired,
                    waived.Contains(row.Id),
                    plan.AdvanceMilestones.Select(milestone => milestone.Id).ToList(),
                    paid.GetValueOrDefault(row.Id) ?? []);
            })
            .Select(row => row.Id)
            .ToHashSet();
    }
}
