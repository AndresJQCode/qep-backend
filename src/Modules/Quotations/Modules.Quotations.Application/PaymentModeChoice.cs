using FluentValidation;
using FluentValidation.Results;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// El medio de pago efectivo de un request de cotización o pedido (spec 2026-12-05, fase 1), decidido en un solo lugar
/// para crear, guardar y previsualizar. <see cref="Mode"/> en <c>null</c> es «consérvalo»; <see cref="FromPaymentMode"/>
/// dice si llegó por el campo <c>paymentMode</c> y no por <c>shipping.cashOnDelivery</c>, que es lo único que decide si
/// los errores de la contraentrega llevan <c>errors.PaymentMode</c>.
/// </summary>
public readonly record struct PaymentModeChoice(PaymentMode? Mode, bool FromPaymentMode)
{
    /// <summary>La clave de <c>errors</c> del campo, en PascalCase como todas las del repo y como la que arma FluentValidation.</summary>
    public const string FieldKey = "PaymentMode";

    private static readonly string[] Names = Enum.GetNames<PaymentMode>();

    /// <summary>No toca el medio: un documento de proyecto ignora el envío del cuerpo, y con él la contraentrega.</summary>
    public static PaymentModeChoice Keep => default;

    /// <summary>El campo de <c>errors</c> para los errores de la contraentrega: sólo si llegó por <c>paymentMode</c>.</summary>
    public string? ErrorFieldKey => FromPaymentMode ? FieldKey : null;

    /// <summary>
    /// La tabla del contrato: <paramref name="paymentMode"/> presente manda y <c>shipping.cashOnDelivery</c> se ignora;
    /// ausente, manda <paramref name="shipping"/> como hoy; sin ninguno, al crear (<paramref name="current"/> nulo) es
    /// <c>Prepaid</c> (D-4) y al editar se conserva. Con recogida es <c>Prepaid</c> venga lo que venga, como el envío
    /// (<c>ShippingResolver</c>, paso 1).
    /// </summary>
    public static PaymentModeChoice Resolve(
        string? paymentMode, ShippingRequest? shipping, PaymentMode? current, bool isStorePickup)
    {
        if (isStorePickup)
        {
            return new(PaymentMode.Prepaid, FromPaymentMode: false);
        }

        if (paymentMode is not null)
        {
            return new(Parse(paymentMode), FromPaymentMode: true);
        }

        if (shipping is not null)
        {
            return new(shipping.CashOnDelivery ? PaymentMode.CashOnDelivery : PaymentMode.Prepaid, FromPaymentMode: false);
        }

        return new(current is null ? PaymentMode.Prepaid : null, FromPaymentMode: false);
    }

    /// <summary>Si el valor es uno de los nombres del enum, con mayúsculas exactas: el que validan los validadores.</summary>
    public static bool IsValid(string? paymentMode) =>
        paymentMode is null || Names.Contains(paymentMode, StringComparer.Ordinal);

    /// <summary>El mensaje del 422 de un valor fuera de la lista, el mismo en todos los validadores.</summary>
    public static string InvalidMessage => $"The payment mode must be one of: {string.Join(", ", Names)}.";

    // Los validadores ya lo frenan; esto es el respaldo para quien llegue sin pasar por ellos, con el mismo 422.
    private static PaymentMode Parse(string paymentMode) =>
        IsValid(paymentMode)
            ? Enum.Parse<PaymentMode>(paymentMode)
            : throw new ValidationException([new ValidationFailure(FieldKey, InvalidMessage)]);
}
