namespace BuildingBlocks.Domain.Pricing;

/// <summary>
/// El reparto en centavos por mayor residuo que comparten el precio y los hitos de un proyecto (Quotations) y el descuento de su anticipo
/// (Projects).
/// </summary>
public static class CentDistribution
{
    /// <summary>
    /// Reparte <paramref name="amount"/> entre las partes en proporción a su peso (spec 2026-12-15 de precio, D-5), en centavos: cada
    /// parte toma el piso de su cuota y los centavos que sobran van, de a uno, a las de mayor fracción (a igual fracción, a la última).
    /// Así ninguna parte es negativa, una de peso 0 no recibe nada y la suma es exactamente lo repartido. Con la suma de los pesos
    /// en cero, partes iguales con el mismo criterio.
    /// </summary>
    public static IReadOnlyList<decimal> Distribute(decimal amount, IReadOnlyList<decimal> weights)
    {
        ArgumentNullException.ThrowIfNull(weights);
        if (weights.Count == 0)
        {
            return [];
        }

        var cents = Math.Round(amount * 100m, 0, MidpointRounding.AwayFromZero);
        var total = weights.Sum();
        var shares = weights
            .Select(weight => total == 0m ? cents / weights.Count : cents * weight / total)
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
}
