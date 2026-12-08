using BuildingBlocks.Domain.Taxes;
using FluentValidation;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// Resuelve contra el tenant lo que el dominio no puede saber del envío (spec 2026-10-17 §5.2, P3): que la
/// transportadora exista, esté activa y haga recaudo, que el modo de cobro esté activo en el tenant (§4.4), y
/// cuál es la tasa del IVA del envío. La coherencia
/// (recogida, montos, <c>Free</c>, <c>Charged</c>) la valida el agregado en <c>SetShipping</c>.
///
/// Lo comparten la cotización y el pedido; <c>errorPrefix</c> es <c>quotation.quotation</c> u
/// <c>order.order</c>. Los handlers lo llaman <b>después</b> de aplicar partes y cuenta de cobro, así que la
/// recogida y la moneda que recibe ya son las nuevas.
/// </summary>
public sealed class ShippingResolver(
    ICarrierRepository carriers,
    IQuotationTaxRateLookup taxRates,
    IQuotationSettingsStore settingsStore)
{
    /// <summary>
    /// El envío que hay que fijar, o <c>null</c> para no tocarlo. Reglas, en orden:
    /// recogida limpia todo; sin cuerpo no se toca (P4); la transportadora se lee sólo si cambió; la
    /// contraentrega se comprueba sólo si la transportadora es nueva o se prende ahora; el modo se compara con
    /// los activos del tenant sólo si cambió; y la tasa se lee sólo si un envío cobrado cuyo IVA se discrimina
    /// (<see cref="TaxCountries.ItemizesTaxIn"/>: la moneda es la del país de la empresa) cambió de modo o de valor.
    ///
    /// La contraentrega ya no viene en <paramref name="request"/> sino en <paramref name="payment"/>, el medio efectivo
    /// que eligió <see cref="PaymentModeChoice"/> (spec 2026-12-05), y <paramref name="currentPayment"/> es el que tiene
    /// el documento. El medio lo fija el handler después, con <c>SetPaymentMode</c>: acá sólo se comprueba que la
    /// transportadora recaude; el error marca siempre <c>errors.PaymentMode</c> (fase 2), también al elegir una transportadora
    /// que no recauda con la contraentrega ya guardada.
    /// </summary>
    public async Task<ShippingDetails?> ResolveAsync(
        Guid tenantId,
        ShippingRequest? request,
        ShippingDetails current,
        PaymentModeChoice payment,
        PaymentMode currentPayment,
        bool isStorePickup,
        string currency,
        string? billingCountry,
        bool chargesVat,
        string errorPrefix,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(current);

        // 1. Con recogida no hay envío, venga o no en el cuerpo: el dominio rechazaría cualquier otro.
        if (isStorePickup)
        {
            return current == ShippingDetails.None ? null : ShippingDetails.None;
        }

        var cashOnDelivery = (payment.Mode ?? currentPayment) == PaymentMode.CashOnDelivery;
        var turnedOnNow = cashOnDelivery && currentPayment != PaymentMode.CashOnDelivery;

        // 2. Un frontend que todavía no manda el envío no lo borra. Si prende la contraentrega por paymentMode, la
        // transportadora guardada tiene que recaudar: es «al prender la contraentrega», como en el paso 4.
        if (request is null)
        {
            if (turnedOnNow && current.CarrierId is { } storedId)
            {
                await EnsureCollectsAsync(tenantId, storedId, chosen: null, payment, errorPrefix, cancellationToken);
            }

            return null;
        }

        // 3. La transportadora: si no cambió se conserva la foto del nombre sin ir al repositorio, aunque se
        // haya desactivado después (un documento no pierde lo que ya eligió).
        var carrierId = request.CarrierId;
        string? carrierName = null;
        Carrier? chosen = null;
        if (carrierId is { } id)
        {
            if (id == current.CarrierId)
            {
                carrierName = current.CarrierName;
            }
            else
            {
                chosen = await carriers.FindAsync(tenantId, new CarrierId(id), cancellationToken);
                if (chosen is null || !chosen.IsActive)
                {
                    throw new QuotationsDomainException(
                        $"{errorPrefix}.carrier_not_available",
                        "The carrier does not exist or is no longer active.");
                }

                carrierName = chosen.Name;
            }
        }

        // 4. La contraentrega con una transportadora que no recauda es una contradicción que se puede
        // detectar. Sólo al elegirla o al prender la contraentrega: si la transportadora deja de recaudar
        // después, el documento conserva lo elegido.
        if (cashOnDelivery && carrierId is { } collectingId && (chosen is not null || turnedOnNow))
        {
            await EnsureCollectsAsync(tenantId, collectingId, chosen, payment, errorPrefix, cancellationToken);
        }

        // 5. El modo: uno que el tenant apagó no se puede elegir (spec §4.4). Como la transportadora, sólo al
        // elegirlo o cambiarlo: el documento que ya lo tenía lo conserva, y quitarlo (null) siempre se puede.
        var mode = QuotationMapping.ToFreightChargeMode(request.FreightChargeMode, errorPrefix);
        if (mode is { } chosenMode && chosenMode != current.ChargeMode)
        {
            var modes = await settingsStore.GetFreightChargeModesAsync(tenantId, cancellationToken);
            if (!modes.Enabled.Contains(chosenMode))
            {
                throw new QuotationsDomainException(
                    $"{errorPrefix}.freight_charge_mode_disabled",
                    $"The freight charge mode '{chosenMode}' is disabled for this tenant.");
            }
        }

        // 6. El valor y la tasa.
        var amount = mode == FreightChargeMode.Free ? 0m : request.FreightAmount;
        var taxPercentage = 0;
        // Con valor 0 el dominio responde freight_amount_required, que es la causa real: leer la tasa antes
        // podría tapar ese error con uno de configuración. Una empresa que no cobra IVA (spec 2026-11-17 §5.2) va al 0 %
        // sin leer la tasa del tenant: nunca le sale freight_tax_rate_missing.
        if (chargesVat && mode == FreightChargeMode.Charged && amount > 0
            && TaxCountries.ItemizesTaxIn(currency, billingCountry))
        {
            taxPercentage = mode == current.ChargeMode && amount == current.FreightAmount
                // Si el envío no cambió, acá no se lee la tasa: la vigente la baja después CurrentTaxRefresh (spec
                // 2026-12-08), que sin una tasa activa conserva la guardada en vez de rechazar el guardado.
                ? current.FreightTaxPercentage
                : await FreightTaxPercentageAsync(tenantId, errorPrefix, cancellationToken);
        }

        return new ShippingDetails(carrierId, carrierName, mode, amount, taxPercentage);
    }

    private async Task EnsureCollectsAsync(
        Guid tenantId,
        Guid carrierId,
        Carrier? chosen,
        PaymentModeChoice payment,
        string errorPrefix,
        CancellationToken cancellationToken)
    {
        var carrier = chosen
            ?? await carriers.FindAsync(tenantId, new CarrierId(carrierId), cancellationToken)
            // La guardada ya no se encuentra: no se puede afirmar que recaude.
            ?? throw new QuotationsDomainException(
                $"{errorPrefix}.carrier_not_available",
                "The carrier does not exist or is no longer active.");
        if (!carrier.SupportsCashOnDelivery)
        {
            const string message = "The carrier does not collect cash on delivery.";
            var code = $"{errorPrefix}.cash_on_delivery_not_supported";
            throw payment.ErrorFieldKey is { } fieldKey
                ? new QuotationsDomainException(
                    code, message, new Dictionary<string, string[]>(StringComparer.Ordinal) { [fieldKey] = [message] })
                : new QuotationsDomainException(code, message);
        }
    }

    /// <summary>
    /// La tasa del IVA del envío del tenant, o <c>{errorPrefix}.freight_tax_rate_missing</c> si no hay una activa. La pide
    /// también el handler que pasa un documento de una empresa sin IVA a una con IVA con el envío cobrado (spec 2026-11-17,
    /// R2), antes de tocar el agregado.
    /// </summary>
    public async Task<int> FreightTaxPercentageAsync(
        Guid tenantId, string errorPrefix, CancellationToken cancellationToken) =>
        await CurrentFreightTaxPercentageAsync(tenantId, cancellationToken)
            ?? throw new QuotationsDomainException(
                $"{errorPrefix}.freight_tax_rate_missing",
                "The tenant has no active freight tax rate configured.");

    /// <summary>La tasa del IVA del envío del tenant, o <c>null</c> si no hay una activa: la que baja
    /// <see cref="CurrentTaxRefresh"/> al editar, que sin tasa conserva la del documento en vez de bloquear el guardado
    /// (spec 2026-12-08).</summary>
    public async Task<int?> CurrentFreightTaxPercentageAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rateId = await settingsStore.GetFreightTaxRateIdAsync(tenantId, cancellationToken);
        var rate = rateId is { } value
            ? await taxRates.FindAsync(tenantId, value, cancellationToken)
            : null;
        return rate is { IsActive: true } ? rate.Percentage : null;
    }
}

/// <summary>
/// Las reglas de forma de <see cref="ShippingRequest"/>, compartidas por crear, guardar y previsualizar. El
/// dominio valida la coherencia con su código; esto existe para que el 422 traiga el campo en <c>errors</c>
/// (<c>Shipping.FreightAmount</c>, <c>Shipping.FreightChargeMode</c>), lo único con lo que el formulario
/// marca el input. Interno por el mismo motivo que <see cref="QuotationPartiesRequestValidator"/>.
/// </summary>
internal sealed class ShippingRequestValidator : AbstractValidator<ShippingRequest>
{
    private static readonly string[] ModeNames = Enum.GetNames<FreightChargeMode>();

    private static readonly ShippingRequestValidator Rules = new();

    /// <summary>Si el bloque, presente o no, pasa estas reglas. Lo preguntan los documentos de proyecto, que ignoran el
    /// envío del cuerpo (spec 2026-11-26 §6.5 y §12-C): sólo cuando no pasaría hace falta saber el tipo del documento
    /// antes de validar.</summary>
    public static bool Accepts(ShippingRequest? shipping) => shipping is null || Rules.Validate(shipping).IsValid;

    public ShippingRequestValidator()
    {
        RuleFor(shipping => shipping.FreightChargeMode)
            .Must(mode => mode is null || ModeNames.Contains(mode, StringComparer.Ordinal))
            .WithMessage($"The freight charge mode must be one of: {string.Join(", ", ModeNames)}.");

        // El dominio exige pesos enteros en COP pero no tiene tope de decimales fuera de COP: dos, como
        // la columna numeric(14,2), para que lo guardado sea lo que se escribió.
        RuleFor(shipping => shipping.FreightAmount)
            .GreaterThanOrEqualTo(0m)
            .Must(amount => decimal.Round(amount, 2) == amount)
            .WithMessage("The freight amount can have at most two decimals.");
    }
}
