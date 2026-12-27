using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>Los hitos que un hecho del proyecto deja cobrables: la entrega de una fase (tarjeta 802) o el cierre (tarjeta 804). El único sitio
/// que lo decide.</summary>
internal static class ProjectPlanMilestones
{
    public static IReadOnlyList<ProjectsBillingMilestone> OfPhase(ProjectsBillingPlan plan, Guid phaseId) =>
        Distinct(plan)
            .Where(milestone => milestone.Trigger == ProjectMilestoneTrigger.PhaseDelivery && milestone.PhaseId == phaseId)
            .ToList();

    public static IReadOnlyList<ProjectsBillingMilestone> OfClosing(ProjectsBillingPlan plan) =>
        Distinct(plan)
            .Where(milestone => milestone.Trigger == ProjectMilestoneTrigger.Closing)
            .ToList();

    /// <summary>Lee el plan y deja listos para cobrar los hitos que <paramref name="select"/> escoge de él. Si el plan falta o no se puede leer,
    /// lanza.</summary>
    public static async Task<IReadOnlyList<ProjectChargeTarget>> ReadTargetsAsync(
        ProjectBillingPlanReader planReader,
        Guid tenantId,
        Project project,
        Func<ProjectsBillingPlan, IReadOnlyList<ProjectsBillingMilestone>> select,
        CancellationToken cancellationToken)
    {
        var plan = await planReader.ReadAsync(tenantId, project, cancellationToken);
        return TargetsOf(plan, select(plan));
    }

    /// <summary>Los hitos de un plan ya leído, listos para cobrar.</summary>
    public static IReadOnlyList<ProjectChargeTarget> TargetsOf(
        ProjectsBillingPlan plan, IReadOnlyList<ProjectsBillingMilestone> milestones) =>
        milestones.Select(milestone => ProjectChargeTarget.OfMilestone(plan, milestone)).ToList();

    /// <summary>Primero se quitan los ids repetidos dejando el primero <b>del plan entero</b>, como al marcar a mano (un hito del líder puede
    /// traer el id de una fase opcional aceptada), y sólo después se filtra. En el orden del plan.</summary>
    private static IEnumerable<ProjectsBillingMilestone> Distinct(ProjectsBillingPlan plan) =>
        plan.Milestones.DistinctBy(milestone => milestone.Id);
}
