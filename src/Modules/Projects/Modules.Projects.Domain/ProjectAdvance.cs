namespace Modules.Projects.Domain;

/// <summary>Cuánto del anticipo de un proyecto por lo ejecutado se ha recibido y descontado (tarjeta 655). No se guarda: se deriva de los cobros
/// del proyecto (<see cref="ProjectAdvance.FundsOf"/>). <paramref name="ChargeId"/> y <paramref name="ChargeVersion"/> son los del cobro del
/// anticipo pagado en esa foto; <c>null</c> y 0 sin pago. <paramref name="Received"/> es antes de IVA.</summary>
public sealed record ProjectAdvanceFunds(Guid? ChargeId, long ChargeVersion, decimal Received, DateOnly? ReceivedOn, decimal Applied)
{
    public decimal Available => Math.Max(0m, Received - Applied);
}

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

    /// <summary>
    /// Recibido, aplicado y saldo del anticipo (tarjeta 655). Sólo cuenta como recibido el cobro <c>Paid</c> del hito del anticipo; lo aplicado
    /// suma <see cref="ProjectCharge.AdvanceApplied"/> de los cobros vigentes (<see cref="TimeEntryBilling.BilledStatuses"/>) menos
    /// <paramref name="exceptChargeId"/>, así que un cobro anulado devuelve su parte al saldo sin otro paso. <c>null</c> cuando no hay anticipo que
    /// descontar: el proyecto no es por lo ejecutado o su plan no tiene hito de anticipo. <paramref name="charges"/> son todos los del proyecto,
    /// leídos de una vez: el pago y lo aplicado salen de la misma foto.
    /// </summary>
    public static ProjectAdvanceFunds? FundsOf(
        ProjectBillingMode mode,
        IReadOnlyCollection<Guid> advanceMilestoneIds,
        IReadOnlyCollection<ProjectCharge> charges,
        Guid? exceptChargeId)
    {
        ArgumentNullException.ThrowIfNull(advanceMilestoneIds);
        ArgumentNullException.ThrowIfNull(charges);
        if (mode != ProjectBillingMode.Executed || advanceMilestoneIds.Count == 0)
        {
            return null;
        }

        // El plan por lo ejecutado admite un solo hito y la base deja un solo cobro vivo por hito: hay a lo sumo un anticipo pagado.
        var advance = charges.FirstOrDefault(charge =>
            charge.Status == ProjectChargeStatus.Paid && charge.MilestoneId is { } id && advanceMilestoneIds.Contains(id));
        var applied = charges
            .Where(charge => charge.Id != exceptChargeId && TimeEntryBilling.BilledStatuses.Contains(charge.Status))
            .Sum(charge => charge.AdvanceApplied);
        return new ProjectAdvanceFunds(advance?.Id, advance?.Version ?? 0, advance?.Base ?? 0m, advance?.PaidOn, applied);
    }

    /// <summary>Si algún cobro vigente descontó de <paramref name="advanceChargeId"/>: entonces su pago no se puede quitar.</summary>
    public static bool IsInUse(Guid advanceChargeId, IEnumerable<ProjectCharge> charges)
    {
        ArgumentNullException.ThrowIfNull(charges);
        return charges.Any(charge =>
            charge.AdvanceChargeId == advanceChargeId && TimeEntryBilling.BilledStatuses.Contains(charge.Status));
    }
}
