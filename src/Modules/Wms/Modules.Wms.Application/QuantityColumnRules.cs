using FluentValidation;

namespace Modules.Wms.Application;

/// <summary>El tope de las columnas <c>numeric(18,6)</c>: una cantidad que no cabe desborda en la base y sale como 500. Se mide después
/// de redondear a 6 decimales, que es lo que hace PostgreSQL: 999999999999.9999999 se vuelve el billón. El mínimo lo pone cada
/// validador.</summary>
internal static class QuantityColumnRules
{
    private const decimal Limit = 1_000_000_000_000m;
    private const string Message = "The quantity is too large.";

    public static IRuleBuilderOptions<T, decimal> FitsQuantityColumn<T>(this IRuleBuilder<T, decimal> rule) =>
        rule.Must(value => Fits(value)).WithMessage(Message);

    /// <summary>Un nulo pasa: que sea obligatorio es otra regla.</summary>
    public static IRuleBuilderOptions<T, decimal?> FitsQuantityColumn<T>(this IRuleBuilder<T, decimal?> rule) =>
        rule.Must(value => value is not { } quantity || Fits(quantity)).WithMessage(Message);

    private static bool Fits(decimal value) => Math.Abs(decimal.Round(value, 6, MidpointRounding.AwayFromZero)) < Limit;
}
