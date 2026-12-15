namespace Modules.Quotations.Domain;

/// <summary>Las cuentas del precio del líder que no dependen del agregado.</summary>
public static class ProjectPricingMath
{
    /// <summary>
    /// Reparte <paramref name="price"/> entre las partes en proporción a su sugerido (spec 2026-12-15 de precio, D-5), en centavos: cada
    /// parte toma el piso de su cuota y los centavos que sobran van, de a uno, a las de mayor fracción (a igual fracción, a la última).
    /// Así ninguna parte es negativa, una de sugerido 0 no recibe nada y la suma es exactamente el precio. Con la suma de los sugeridos
    /// en cero, partes iguales con el mismo criterio.
    /// </summary>
    public static IReadOnlyList<decimal> Distribute(decimal price, IReadOnlyList<decimal> suggested)
    {
        ArgumentNullException.ThrowIfNull(suggested);
        if (suggested.Count == 0)
        {
            return [];
        }

        var cents = Math.Round(price * 100m, 0, MidpointRounding.AwayFromZero);
        var total = suggested.Sum();
        var shares = suggested
            .Select(value => total == 0m ? cents / suggested.Count : cents * value / total)
            .ToArray();
        var floors = shares.Select(Math.Floor).ToArray();
        var leftover = (int)(cents - floors.Sum());
        var byFraction = Enumerable.Range(0, shares.Length)
            .OrderByDescending(index => shares[index] - floors[index])
            .ThenByDescending(index => index)
            .Take(leftover);
        foreach (var index in byFraction)
        {
            floors[index]++;
        }

        return [.. floors.Select(value => value / 100m)];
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
