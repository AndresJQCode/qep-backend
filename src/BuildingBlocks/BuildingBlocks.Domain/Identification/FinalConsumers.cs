namespace BuildingBlocks.Domain.Identification;

/// <summary>
/// Quién es el consumidor final de una factura y hasta cuánto se le puede facturar sin
/// identificarlo, según el país de la empresa facturadora. <see cref="Limit"/> y
/// <see cref="LimitCurrency"/> son null cuando el país no tiene tope.
/// </summary>
public sealed record FinalConsumerIdentity(
    string Name,
    string? IdentificationNumber,
    bool SimplifiedInvoice,
    decimal? Limit,
    string? LimitCurrency)
{
    /// <summary>Hay tope, el documento está en la moneda del tope y el total lo pasa. En otra moneda no se compara: el dominio no tiene
    /// tasa de cambio.</summary>
    public bool IsOverLimit(decimal total, string currency) =>
        Limit is { } limit
        && LimitCurrency is { } limitCurrency
        && string.Equals(currency, limitCurrency, StringComparison.OrdinalIgnoreCase)
        && total > limit;

    /// <summary>Lanza <see cref="FinalConsumerOverLimitException"/> con el <paramref name="code"/> del agregado que pregunta cuando
    /// <see cref="IsOverLimit"/>.</summary>
    public void EnsureWithinLimit(decimal total, string currency, string code)
    {
        if (IsOverLimit(total, currency))
        {
            throw new FinalConsumerOverLimitException(code, Limit!.Value, LimitCurrency!);
        }
    }
}

/// <summary>
/// Regla por país del consumidor final, en un solo lugar para Quotations y Pos (que no se ven
/// entre sí; mismo criterio que <see cref="DocumentTypesByCountry"/>). Colombia: la figura con el
/// NIT genérico. España: no hay NIF genérico, se factura simplificada sin identificar al comprador
/// hasta 400 EUR. Otro país: sin documento y sin tope. Sin país: la regla de Colombia.
/// </summary>
public static class FinalConsumers
{
    public const string Name = "Consumidor final";

    public const string ColombianIdentificationNumber = "222222222222";

    /// <summary>Tope de la factura simplificada en España, IVA incluido (RD 1619/2012, art. 4).</summary>
    public const decimal SpanishSimplifiedInvoiceLimit = 400m;

    public const string SpanishLimitCurrency = "EUR";

    public static FinalConsumerIdentity For(string? country)
    {
        var code = string.IsNullOrWhiteSpace(country) ? "CO" : country.Trim().ToUpperInvariant();

        return code switch
        {
            "CO" => new FinalConsumerIdentity(Name, ColombianIdentificationNumber, false, null, null),
            "ES" => new FinalConsumerIdentity(
                Name, null, true, SpanishSimplifiedInvoiceLimit, SpanishLimitCurrency),
            _ => new FinalConsumerIdentity(Name, null, false, null, null),
        };
    }
}
