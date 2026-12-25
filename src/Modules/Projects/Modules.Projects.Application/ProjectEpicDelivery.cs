using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>Los hitos que la entrega de una fase deja cobrables (tarjeta 802). El único sitio que lo decide.</summary>
internal static class ProjectPhaseMilestones
{
    /// <summary>Primero se quitan los ids repetidos dejando el primero <b>del plan entero</b>, como al marcar a mano (un hito del líder puede
    /// traer el id de una fase opcional aceptada), y sólo después se filtra por disparador y fase. En el orden del plan.</summary>
    public static IReadOnlyList<ProjectsBillingMilestone> Of(ProjectsBillingPlan plan, Guid phaseId) =>
        plan.Milestones
            .DistinctBy(milestone => milestone.Id)
            .Where(milestone => milestone.Trigger == ProjectMilestoneTrigger.PhaseDelivery && milestone.PhaseId == phaseId)
            .ToList();
}
