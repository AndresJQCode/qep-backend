namespace Modules.Projects.Domain;

/// <summary>
/// El anticipo de un proyecto (spec 2026-12-22, tarjeta 638): los hitos congelados con disparador <c>Approval</c>. Nada de esto se guarda como
/// estado: <see cref="IsPending"/> se calcula al leer, así que pagar el hito desbloquea y quitar el pago vuelve a bloquear sin otro paso.
/// Lo único que se guarda es que se quitó la exigencia (<see cref="ProjectAdvanceWaiver"/>).
/// </summary>
public static class ProjectAdvance
{
    /// <summary>
    /// El proyecto espera el anticipo cuando la cotización lo exige, nadie quitó la exigencia en este proyecto y algún hito del anticipo no
    /// tiene un cobro pagado. Sin hitos es <c>false</c>: no se bloquea por algo que no se puede pagar.
    /// </summary>
    public static bool IsPending(
        bool required,
        bool waived,
        IReadOnlyCollection<Guid> milestoneIds,
        IReadOnlySet<Guid> paidMilestoneIds)
    {
        ArgumentNullException.ThrowIfNull(milestoneIds);
        ArgumentNullException.ThrowIfNull(paidMilestoneIds);
        return required && !waived && milestoneIds.Any(id => !paidMilestoneIds.Contains(id));
    }
}
