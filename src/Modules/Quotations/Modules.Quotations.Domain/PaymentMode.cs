namespace Modules.Quotations.Domain;

/// <summary>
/// Cómo se paga una cotización o un pedido (spec 2026-12-05, fase 1): la contraentrega es un medio de pago, no un dato
/// del envío. La columna <c>cash_on_delivery</c> sigue guardando el booleano (D-3), así que el orden de este enum no se
/// persiste: agregar un valor exige antes una migración.
/// </summary>
public enum PaymentMode
{
    /// <summary>Se paga antes de entregar, con comprobantes o por la plataforma.</summary>
    Prepaid,

    /// <summary>Se cobra en la puerta: el pedido nace y se queda pendiente de pago, sin comprobantes (spec 2026-10-17 §6).</summary>
    CashOnDelivery,
}

/// <summary>Los errores de la contraentrega con el campo que la trajo en <c>errors</c>, si el llamador lo sabe: así el
/// formulario marca el selector del medio de pago (spec 2026-12-05, «Errores»). Sin campo, el error es el de siempre.</summary>
internal static class PaymentModeErrors
{
    public static QuotationsDomainException With(string code, string message, string? fieldKey) =>
        fieldKey is null
            ? new QuotationsDomainException(code, message)
            : new QuotationsDomainException(
                code, message, new Dictionary<string, string[]>(StringComparer.Ordinal) { [fieldKey] = [message] });

    public static QuotationsDomainException NotOnPickup(string errorPrefix, string? fieldKey) =>
        With(
            $"{errorPrefix}.shipping_not_allowed_on_pickup",
            "A store pickup cannot be paid cash on delivery.",
            fieldKey);
}
