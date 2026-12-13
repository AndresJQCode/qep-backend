using FluentValidation;
using FluentValidation.Results;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// El medio de pago efectivo de un request de cotización o pedido (spec 2026-12-05), decidido en un solo lugar para crear,
/// guardar y previsualizar. <see cref="Mode"/> en <c>null</c> es «consérvalo»; <see cref="NamesTheField"/> dice si los
/// errores de la contraentrega llevan <c>errors.PaymentMode</c>, que es siempre salvo en <see cref="Keep"/>.
/// </summary>
public readonly record struct PaymentModeChoice(PaymentMode? Mode, bool NamesTheField)
{
    /// <summary>La clave de <c>errors</c> del campo, como la arma FluentValidation; <c>ApiExceptionHandler</c> la publica en camelCase (<c>paymentMode</c>).</summary>
    public const string FieldKey = "PaymentMode";

    private static readonly string[] Names = Enum.GetNames<PaymentMode>();

    /// <summary>No toca el medio: un documento de proyecto ignora el envío del cuerpo, y con él la contraentrega.</summary>
    public static PaymentModeChoice Keep => default;

    /// <summary>El campo de <c>errors</c> para los errores de la contraentrega: el selector «Cobro» es el único control que
    /// la deshace, así que lo marca siempre (fase 2), salvo en <see cref="Keep"/> y con recogida.</summary>
    public string? ErrorFieldKey => NamesTheField ? FieldKey : null;

    /// <summary>
    /// La tabla del contrato: <paramref name="paymentMode"/> presente manda; ausente, al crear
    /// (<paramref name="current"/> nulo) es <c>Prepaid</c> (D-4) y al editar se conserva. Con recogida es <c>Prepaid</c>
    /// venga lo que venga, como el envío (<c>ShippingResolver</c>, paso 1).
    /// </summary>
    public static PaymentModeChoice Resolve(string? paymentMode, PaymentMode? current, bool isStorePickup)
    {
        if (isStorePickup)
        {
            return new(PaymentMode.Prepaid, NamesTheField: false);
        }

        if (paymentMode is not null)
        {
            return new(Parse(paymentMode), NamesTheField: true);
        }

        return new(current is null ? PaymentMode.Prepaid : null, NamesTheField: true);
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
