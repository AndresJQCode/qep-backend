using BuildingBlocks.Domain.Pricing;
using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>Los hitos de las fases opcionales agregadas después (spec 2026-12-23, tarjeta 670).</summary>
public interface IProjectAddedMilestoneRepository
{
    void Add(ProjectAddedMilestone milestone);

    /// <summary>Sin seguimiento, en una sola consulta, por <c>CreatedAt</c> e <c>Id</c>.</summary>
    Task<IReadOnlyList<ProjectAddedMilestone>> ListByProjectsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken);
}

/// <summary>
/// La unión del plan congelado con los hitos agregados (spec 2026-12-23, tarjeta 670). Función pura: los aprobados primero, en su orden, y los
/// agregados después. Ningún monto cambia. Con al menos un agregado <see cref="OptionalPhasePaymentPlan.RecalculatePercentages"/>, los aprobados
/// (también los acordados por monto) y los agregados así muestran su parte de la suma de sus bases, a dos decimales y sumando 100; uno
/// <see cref="OptionalPhasePaymentPlan.FixedAmount"/> nunca lleva porcentaje ni entra en esa suma. El soporte no es un hito.
/// </summary>
public static class ProjectAddedMilestonePlan
{
    public static ProjectsBillingPlan Merge(ProjectsBillingPlan plan, IReadOnlyList<ProjectAddedMilestone> added)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(added);
        if (added.Count == 0)
        {
            return plan;
        }

        var milestones = plan.Milestones
            .Concat(added.Select(AsMilestone))
            .ToList();
        if (added.Any(milestone => milestone.PaymentPlan == OptionalPhasePaymentPlan.RecalculatePercentages))
        {
            var fixedIds = added
                .Where(milestone => milestone.PaymentPlan == OptionalPhasePaymentPlan.FixedAmount)
                .Select(milestone => milestone.Id)
                .ToHashSet();
            var shared = milestones.Where(milestone => !fixedIds.Contains(milestone.Id)).ToList();
            var percents = CentDistribution.Distribute(100m, [.. shared.Select(milestone => milestone.Amounts.Base)]);
            var percentOf = shared.Zip(percents).ToDictionary(pair => pair.First.Id, pair => pair.Second);
            milestones = milestones
                .Select(milestone => fixedIds.Contains(milestone.Id) ? milestone : milestone with { Percent = percentOf[milestone.Id] })
                .ToList();
        }

        return plan with { Milestones = milestones };
    }

    private static ProjectsBillingMilestone AsMilestone(ProjectAddedMilestone added) =>
        new(
            added.Id,
            added.Name,
            ProjectMilestoneTrigger.PhaseDelivery,
            added.PhaseId,
            null,
            null,
            new ProjectsBillingAmounts(added.Base, added.TaxableBase, added.ExemptBase, added.TaxAmount));
}
