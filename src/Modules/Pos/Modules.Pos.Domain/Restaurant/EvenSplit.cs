using BuildingBlocks.Domain.Pricing;

namespace Modules.Pos.Domain.Restaurant;

/// <summary>Las partes iguales de una cuenta (spec 913): el servidor divide, la pantalla no.</summary>
public static class EvenSplit
{
    /// <summary>
    /// Suma exacta y siempre igual: se reparte en la unidad de la moneda y lo que sobra va de a una unidad a las primeras partes.
    /// Con un total que trae más decimales que la moneda se reparte a 2, o las partes no lo sumarían.
    /// </summary>
    public static IReadOnlyList<decimal> Of(decimal total, int parts, PriceRounding rule)
    {
        var decimals = Math.Min(rule.Decimals, 2);
        if (decimal.Round(total, decimals) != total)
        {
            decimals = 2;
        }

        var unit = decimals switch { 0 => 1m, 1 => 0.1m, _ => 0.01m };
        var share = Math.Floor(total / parts / unit) * unit;
        var leftover = (int)((total - (share * parts)) / unit);
        return [.. Enumerable.Range(0, parts).Select(index => share + (index < leftover ? unit : 0m))];
    }
}
