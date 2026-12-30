using BuildingBlocks.Domain;
using BuildingBlocks.Domain.Pricing;

namespace Modules.Pos.Domain.Restaurant;

/// <summary>
/// La propina (spec 911): valor voluntario que se cobra aparte de la venta. No suma a ventas, impuestos ni inventario, y por eso
/// no es una línea.
/// </summary>
public static class Tip
{
    public const string InvalidCode = "restaurant.tip.invalid";

    /// <summary>De 0 a <see cref="PosLimits.MaxCashAmount"/>, con máximo 2 decimales: topes contra errores de digitación.</summary>
    public static void EnsureValid(decimal amount)
    {
        if (amount < 0 || amount > PosLimits.MaxCashAmount || !PosLimits.HasValidScale(amount))
        {
            throw new TipException();
        }
    }

    /// <summary>Siempre hacia abajo: la sugerencia nunca pasa del porcentaje. Máximo 2 decimales, como se guarda.</summary>
    public static decimal Suggest(decimal netTotal, decimal percentage, PriceRounding rule) =>
        new PriceRounding(Math.Min(rule.Decimals, 2), PriceRoundingMode.Down).Apply(netTotal * percentage / 100m);
}

/// <summary>422 de una propina inválida, marcando el campo.</summary>
public sealed class TipException : DomainException, IHasFieldErrors
{
    public TipException()
        : base(Tip.InvalidCode, "The tip must be between 0 and 100000000 with at most 2 decimals.")
    {
    }

    public IReadOnlyDictionary<string, string[]> FieldErrors { get; } = new Dictionary<string, string[]>
    {
        ["tipAmount"] = ["Escribe una propina de 0 a 100.000.000 con máximo 2 decimales."],
    };
}
