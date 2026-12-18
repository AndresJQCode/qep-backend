namespace BuildingBlocks.Domain.Taxes;

/// <summary>Cómo actúa un tipo de impuesto sobre el total: suma al documento o se retiene de él.</summary>
public enum TaxBehavior
{
    Adds,
    Withholds,
}

/// <summary>Dónde se causa un tipo de impuesto. Viaja como texto (<c>"National"</c>, <c>"Municipal"</c>), como
/// <see cref="TaxBehavior"/>. Toda regla pregunta el alcance, nunca el nombre del tipo. Regional (comunidades autónomas,
/// Canarias) entra cuando un país lo necesite.</summary>
public enum TaxScope
{
    National,
    Municipal,
}

/// <summary>Un tipo de impuesto de un país. <c>Type</c> viaja como texto, nunca como enum de dominio.</summary>
public sealed record TaxTypeDefinition(
    string Type, TaxBehavior Behavior, bool AllowsFraction, bool AllowsMinimumBase, TaxScope Scope);

/// <summary>Una tasa que se precarga al tenant. El nombre no lleva el porcentaje: el porcentaje ya es su propio campo.</summary>
public sealed record TaxDefaultRate(string Name, decimal Percentage);

/// <summary>El IVA que se precarga al tenant cuando crea una empresa que lo cobra.</summary>
/// <param name="Rates">Las tasas a crear, en este orden.</param>
/// <param name="GeneralPercentage">La general del país, que es la del envío; está en <paramref name="Rates"/>.</param>
public sealed record TaxVatDefaults(IReadOnlyList<TaxDefaultRate> Rates, decimal GeneralPercentage);

/// <summary>Un país con sus tipos de impuesto.</summary>
/// <param name="Country">ISO 3166-1 alfa-2, el mismo formato que <c>Company.Country</c>.</param>
/// <param name="TaxUnitName">"UVT", o null si el país no tiene unidad tributaria.</param>
/// <param name="TaxCurrency">La moneda en la que el país discrimina impuestos: la usa
/// <see cref="TaxCountries.ItemizesTaxIn"/>.</param>
/// <param name="Types">Los tipos del país; el valor de <c>Type</c> es único dentro de la lista.</param>
public sealed record TaxCountryDefinition(
    string Country,
    string? TaxUnitName,
    string TaxCurrency,
    IReadOnlyList<TaxTypeDefinition> Types)
{
    /// <summary>El IVA precargado del país, o null si no tiene.</summary>
    public TaxVatDefaults? VatDefaults { get; init; }
}

/// <summary>La única definición de tipos de impuesto y unidades tributarias por país. Un país nuevo es
/// una entrada más de <see cref="All"/>; ni Catalog, ni Customers, ni Quotations guardan su propia copia.</summary>
public static class TaxCountries
{
    /// <summary>Decimales máximos de un porcentaje que admite fracción.</summary>
    public const int MaxFractionDigits = 3;

    public const string IvaType = "IVA";
    public const string RetefuenteType = "Retefuente";
    public const string ReteIcaType = "ReteICA";
    public const string RetencionType = "Retencion";

    public static readonly TaxCountryDefinition Colombia = new("CO", "UVT", "COP",
    [
        new(IvaType, TaxBehavior.Adds, AllowsFraction: false, AllowsMinimumBase: false, TaxScope.National),
        new(RetefuenteType, TaxBehavior.Withholds, AllowsFraction: true, AllowsMinimumBase: true, TaxScope.National),
        new(ReteIcaType, TaxBehavior.Withholds, AllowsFraction: true, AllowsMinimumBase: true, TaxScope.Municipal),
    ])
    {
        VatDefaults = new([new("IVA general", 19m), new("IVA reducido", 5m), new("Exento", 0m)], GeneralPercentage: 19m),
    };

    public static readonly TaxCountryDefinition Spain = new("ES", null, "EUR",
    [
        new(IvaType, TaxBehavior.Adds, AllowsFraction: false, AllowsMinimumBase: false, TaxScope.National),
        new(RetencionType, TaxBehavior.Withholds, AllowsFraction: true, AllowsMinimumBase: false, TaxScope.National),
    ])
    {
        VatDefaults = new(
            [new("IVA general", 21m), new("IVA reducido", 10m), new("IVA superreducido", 4m), new("Exento", 0m)],
            GeneralPercentage: 21m),
    };

    /// <summary>El orden es el que ve la pantalla de tasas.</summary>
    public static IReadOnlyList<TaxCountryDefinition> All { get; } = [Colombia, Spain];

    /// <summary>Busca el país recortando espacios y sin distinguir mayúsculas.</summary>
    public static TaxCountryDefinition? Find(string? country)
    {
        var code = country?.Trim().ToUpperInvariant();
        return string.IsNullOrEmpty(code) ? null : All.FirstOrDefault(c => c.Country == code);
    }

    /// <summary>Busca el tipo dentro del país; el tipo se compara exacto (<c>Ordinal</c>).</summary>
    public static TaxTypeDefinition? FindType(string? country, string? type) =>
        Find(country)?.Types.FirstOrDefault(t => string.Equals(t.Type, type, StringComparison.Ordinal));

    /// <summary>Si un documento en <paramref name="currency"/> de una empresa de <paramref name="billingCountry"/>
    /// discrimina el IVA: sólo en la moneda en que su país lo discrimina (<see cref="TaxCountryDefinition.TaxCurrency"/>).
    /// Sin país, o con un país fuera de la tabla, vale la regla de Colombia (sólo COP): un documento sin empresa, una cuenta
    /// guardada sin país y una empresa de un país sin definición calculan igual que antes.</summary>
    public static bool ItemizesTaxIn(string currency, string? billingCountry) =>
        string.Equals(currency, (Find(billingCountry) ?? Colombia).TaxCurrency, StringComparison.OrdinalIgnoreCase);

    /// <summary>Los tipos municipales de un país (vacío si el país no está en la tabla).</summary>
    public static IReadOnlyList<TaxTypeDefinition> MunicipalTypes(string? country) =>
        Find(country)?.Types.Where(t => t.Scope == TaxScope.Municipal).ToList() ?? [];

    /// <summary>Si el tipo existe en el país y se causa por municipio.</summary>
    public static bool IsMunicipal(string? country, string? type) =>
        FindType(country, type)?.Scope == TaxScope.Municipal;
}
