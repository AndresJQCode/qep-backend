using System.Text.RegularExpressions;

namespace Modules.Projects.Domain;

/// <summary>Una tarifa por hora en una moneda.</summary>
public sealed record RoleRate(string Currency, decimal HourlyRate);

/// <summary>
/// Las tarifas de un rol (spec 2026-12-22, tarjeta 713): un valor por moneda, al menos uno, cada uno de 0 a <see cref="ProjectRole.MaxHourlyRate"/>.
/// El orden es el que se recibió y <see cref="ProjectRole.Place"/> lo usa para elegir la base. Domain sólo valida la <b>forma</b> del código
/// (tres letras mayúsculas): que la moneda esté en el catálogo lo valida Application (<c>Currencies</c>), porque Domain no la ve; el tope
/// de monedas es entonces el del catálogo, ya que una moneda no se repite. No convierte entre monedas ni usa la de otra como respaldo.
/// </summary>
public sealed partial class RoleRates
{
    private readonly List<RoleRate> _entries;

    private RoleRates(List<RoleRate> entries) => _entries = entries;

    public IReadOnlyList<RoleRate> Entries => _entries;

    /// <summary>Las tarifas en el orden dado. Lanza <see cref="ArgumentException"/> si no hay ninguna, una moneda se repite o su código no son tres
    /// letras mayúsculas, y <see cref="ArgumentOutOfRangeException"/> si una tarifa está fuera de rango: la red del dominio, el 422 con campo lo da
    /// antes el validador de Application.</summary>
    public static RoleRates Of(params (string Currency, decimal HourlyRate)[] rates) =>
        Of(rates.AsEnumerable());

    public static RoleRates Of(IEnumerable<(string Currency, decimal HourlyRate)> rates)
    {
        ArgumentNullException.ThrowIfNull(rates);
        var entries = new List<RoleRate>();
        foreach (var (currency, hourlyRate) in rates)
        {
            if (currency is null || !CurrencyShape().IsMatch(currency))
            {
                throw new ArgumentException("A currency code is three capital letters.", nameof(rates));
            }

            if (entries.Any(entry => entry.Currency == currency))
            {
                throw new ArgumentException($"The currency {currency} appears more than once.", nameof(rates));
            }

            if (hourlyRate is < 0m or > ProjectRole.MaxHourlyRate)
            {
                throw new ArgumentOutOfRangeException(nameof(rates), hourlyRate, "The hourly rate is out of range.");
            }

            entries.Add(new RoleRate(currency, hourlyRate));
        }

        return entries.Count == 0
            ? throw new ArgumentException("A role has at least one rate.", nameof(rates))
            : new RoleRates(entries);
    }

    /// <summary>La tarifa en esa moneda, o <c>null</c> si no hay. Nunca la de otra moneda.</summary>
    public decimal? RateIn(string currency) =>
        _entries.FirstOrDefault(entry => string.Equals(entry.Currency, currency, StringComparison.OrdinalIgnoreCase))?.HourlyRate;

    /// <summary>Las mismas tarifas con la de <paramref name="currency"/> cambiada en su lugar, o agregada al final si no estaba. No cambia el original.</summary>
    public RoleRates With(string currency, decimal hourlyRate)
    {
        var replaced = false;
        var entries = _entries
            .Select(entry =>
            {
                if (entry.Currency != currency)
                {
                    return (entry.Currency, entry.HourlyRate);
                }

                replaced = true;
                return (currency, hourlyRate);
            })
            .ToList();
        if (!replaced)
        {
            entries.Add((currency, hourlyRate));
        }

        return Of(entries);
    }

    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex CurrencyShape();
}
