using BuildingBlocks.Domain.Taxes;

namespace Modules.Quotations.Domain;

/// <summary>
/// La entrega por envío de una cotización o un pedido (spec 2026-10-17 flete §5.1): transportadora, cómo se
/// cobra el envío, su valor con IVA incluido y la tasa con la que se descompone. Transportadora y modo son
/// independientes y opcionales (decisión 11). La contraentrega ya no vive acá: es un medio de pago
/// (<see cref="PaymentMode"/>, spec 2026-12-05) y entra al agregado por su propio camino; sigue sin exigir
/// transportadora (decisión 12).
///
/// Que la transportadora exista, esté activa y haga recaudo, y cuál es la tasa del tenant, lo resuelve
/// Application (<c>ShippingResolver</c>): el dominio sólo valida la coherencia (<see cref="Validated"/>).
/// </summary>
public sealed record ShippingDetails(
    Guid? CarrierId,
    string? CarrierName,
    FreightChargeMode? ChargeMode,
    decimal FreightAmount,
    int FreightTaxPercentage)
{
    /// <summary>Sin envío registrado: lo que tiene un documento con recogida en tienda o al que nadie le
    /// cargó envío.</summary>
    public static ShippingDetails None { get; } = new(null, null, null, 0m, 0);

    // Los pesos enteros son una regla de la moneda, no del IVA: un envío en euros de una empresa española discrimina IVA
    // y admite céntimos (spec 2026-12-07 §2.4).
    private const string WholeAmountCurrency = "COP";

    /// <summary>El tope del valor del envío: la columna es numeric(14,2).</summary>
    public const decimal MaxFreightAmount = DocumentAmountLimits.MaxAmount;

    /// <summary>
    /// Las reglas de coherencia de spec §5.2, las mismas en los dos agregados; <paramref name="errorPrefix"/>
    /// es <c>quotation.quotation</c> o <c>order.order</c>. Devuelve el envío como se guarda: si el documento no
    /// discrimina el IVA (<see cref="TaxCountries.ItemizesTaxIn"/>) la tasa queda en 0, sea cual sea la que llegó.
    /// </summary>
    internal ShippingDetails Validated(bool isStorePickup, string currency, string? billingCountry, string errorPrefix)
    {
        if (isStorePickup && this != None)
        {
            throw new QuotationsDomainException(
                $"{errorPrefix}.shipping_not_allowed_on_pickup",
                "A store pickup cannot carry a carrier or a freight.");
        }

        if (FreightAmount < 0 || FreightAmount > MaxFreightAmount
            || (currency == WholeAmountCurrency && FreightAmount != decimal.Truncate(FreightAmount)))
        {
            throw new QuotationsDomainException(
                $"{errorPrefix}.freight_amount_invalid",
                "The freight amount cannot be negative nor larger than 999,999,999,999.99, and in COP it must be whole pesos.");
        }

        if (ChargeMode == FreightChargeMode.Charged && FreightAmount == 0)
        {
            throw new QuotationsDomainException(
                $"{errorPrefix}.freight_amount_required",
                "A charged freight needs an amount; a freight of zero is free.");
        }

        if ((ChargeMode is FreightChargeMode.Free or null) && FreightAmount != 0)
        {
            throw new QuotationsDomainException(
                $"{errorPrefix}.freight_amount_not_allowed",
                "A free freight, or no freight at all, cannot carry an amount.");
        }

        return TaxCountries.ItemizesTaxIn(currency, billingCountry) ? this : this with { FreightTaxPercentage = 0 };
    }
}
