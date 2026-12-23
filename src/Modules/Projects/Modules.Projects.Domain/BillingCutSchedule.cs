namespace Modules.Projects.Domain;

/// <summary>
/// El corte vigente de un proyecto (spec 2026-12-23, tarjeta 650): el día, desde cuándo rige y el último corte que de verdad pasó antes de
/// cambiarlo. Envuelve a <see cref="BillingCut"/> y es el único camino al corte: el plan de cobro, las horas sin cobrar y el borrador lo usan para
/// no dar fechas distintas. <c>ChangedOn</c> distingue «nadie lo cambió» (rige el de la cotización) de «lo dejaron en el último día del mes»
/// (<c>CutDay</c> nulo). Sólo se guarda el último cambio, no toda la historia.
/// </summary>
public sealed record BillingCutSchedule(int? CutDay, DateOnly? ChangedOn, DateOnly? CutBeforeChange)
{
    public static BillingCutSchedule Of(int? quotedCutDay, ProjectBillingSettings? settings) =>
        settings?.CutDayChangedOn is { } changedOn
            ? new BillingCutSchedule(settings.CutDay, changedOn, settings.CutBeforeChange)
            : new BillingCutSchedule(quotedCutDay, null, null);

    public DateOnly NextOn(DateOnly today) => BillingCut.NextOn(today, CutDay);

    /// <summary>El corte que falta atender hoy, o <c>null</c> (tarjeta 653): el último que terminó, si es posterior a
    /// <paramref name="handledThrough"/>. Con varios cortes perdidos sólo sale el último.</summary>
    public DateOnly? DueOn(DateOnly today, DateOnly handledThrough)
    {
        var last = LastBefore(today);
        return last > handledThrough ? last : null;
    }

    /// <summary>El último corte estrictamente anterior a <paramref name="date"/>. El corte con el día vigente vale si cayó en la fecha del cambio
    /// o después; si no, el último que hubo antes del cambio, mientras sea anterior a <paramref name="date"/>.</summary>
    public DateOnly LastBefore(DateOnly date)
    {
        var current = BillingCut.LastBefore(date, CutDay);
        if (ChangedOn is not { } changedOn || current >= changedOn)
        {
            return current;
        }

        return CutBeforeChange is { } before && before < date ? before : current;
    }
}
