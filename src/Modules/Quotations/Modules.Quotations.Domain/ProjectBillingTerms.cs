namespace Modules.Quotations.Domain;

/// <summary>
/// Cuándo valen el día de corte y exigir el anticipo (tarjeta 637), y qué se conserva cuando un guardado no los manda. Son funciones
/// puras, como <see cref="ProjectPlanPricer"/>: el 422 de cada campo lo da antes la aplicación y esto es la red del dominio, por eso
/// <see cref="Ensure"/> lanza <see cref="ArgumentException"/>.
/// </summary>
public static class ProjectBillingTerms
{
    /// <summary>El corte sólo existe cuando se cobra por lo ejecutado: con un plan de pagos fijo no hay horas que cortar.</summary>
    public static bool AdmitsCutDay(ProjectBillingMode mode) => mode == ProjectBillingMode.Executed;

    /// <summary>Hay anticipo cuando algún hito se cobra al aprobar la cotización.</summary>
    public static bool HasAdvance(IReadOnlyList<ProjectMilestone> milestones)
    {
        ArgumentNullException.ThrowIfNull(milestones);
        return milestones.Any(milestone => milestone.Trigger == ProjectMilestoneTrigger.Approval);
    }

    /// <summary>El corte guardado, si todavía aplica a la forma de cobro que queda; si no, nulo (el último día del mes).</summary>
    public static int? KeptCutDay(ProjectPricing? saved, ProjectBillingMode mode) =>
        AdmitsCutDay(mode) ? saved?.CutDay : null;

    /// <summary>Si el anticipo seguía exigido y el plan de pagos que queda aún tiene un hito que se cobra al aprobar.</summary>
    public static bool KeptAdvanceRequired(ProjectPricing? saved, IReadOnlyList<ProjectMilestone> milestones) =>
        saved is { AdvanceRequired: true } && HasAdvance(milestones);

    /// <summary>La red del dominio: un corte fuera de 1 a 28 o con un cobro fijo, o un anticipo sin hito de aprobación, no se guardan.</summary>
    public static void Ensure(ProjectPricingEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        if (edit.CutDay is { } day
            && (!AdmitsCutDay(edit.BillingMode) || day < ProjectPricingLimits.MinCutDay || day > ProjectPricingLimits.MaxCutDay))
        {
            throw new ArgumentException(
                $"The cut day goes from {ProjectPricingLimits.MinCutDay} to {ProjectPricingLimits.MaxCutDay} and only with executed billing.",
                nameof(edit));
        }

        if (edit.AdvanceRequired && !HasAdvance(edit.Milestones))
        {
            throw new ArgumentException("Requiring the advance needs a milestone charged at approval.", nameof(edit));
        }
    }
}
