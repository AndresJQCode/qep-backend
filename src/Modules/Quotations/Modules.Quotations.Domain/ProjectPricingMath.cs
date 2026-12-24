namespace Modules.Quotations.Domain;

/// <summary>Las cuentas del precio del líder que no dependen del agregado.</summary>
public static class ProjectPricingMath
{
    /// <summary>El sugerido de un rol: horas por tarifa, a dos decimales y con el medio hacia arriba (D-19 de la rebanada 2). El total
    /// es la suma de lo que se ve, no de otro cálculo.</summary>
    public static decimal SuggestedOf(decimal hours, decimal hourlyRate) =>
        Math.Round(hours * hourlyRate, 2, MidpointRounding.AwayFromZero);

    /// <summary>El sugerido de un ítem: la suma del sugerido de cada rol con la tarifa de <paramref name="rates"/>; un rol sin tarifa
    /// ahí suma 0.</summary>
    public static decimal SuggestedOf(ProjectPlanItem item, IReadOnlyDictionary<Guid, decimal> rates)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(rates);
        return item.Estimates.Sum(estimate => SuggestedOf(estimate.Hours, rates.GetValueOrDefault(estimate.RoleId)));
    }
}
