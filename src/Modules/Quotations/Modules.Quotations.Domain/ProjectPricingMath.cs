namespace Modules.Quotations.Domain;

/// <summary>Las cuentas del precio del líder que no dependen del agregado.</summary>
public static class ProjectPricingMath
{
    /// <summary>
    /// Reparte <paramref name="price"/> entre las partes en proporción a su sugerido (spec 2026-12-15 de precio, D-5): cada parte a dos
    /// decimales con el medio hacia arriba y el residuo en la última, para que la suma sea el precio. Con la suma de los sugeridos
    /// en cero, partes iguales con el mismo residuo.
    /// </summary>
    public static IReadOnlyList<decimal> Distribute(decimal price, IReadOnlyList<decimal> suggested)
    {
        ArgumentNullException.ThrowIfNull(suggested);
        if (suggested.Count == 0)
        {
            return [];
        }

        var total = suggested.Sum();
        var parts = new decimal[suggested.Count];
        var assigned = 0m;
        for (var index = 0; index < parts.Length - 1; index++)
        {
            var share = total == 0m ? price / parts.Length : price * suggested[index] / total;
            parts[index] = Math.Round(share, 2, MidpointRounding.AwayFromZero);
            assigned += parts[index];
        }

        parts[^1] = price - assigned;
        return parts;
    }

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
