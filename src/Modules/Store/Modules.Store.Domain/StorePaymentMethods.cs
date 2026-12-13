namespace Modules.Store.Domain;

/// <summary>Los métodos de pago que el tenant prende en su tienda.</summary>
public sealed record StorePaymentMethods(bool CashOnDelivery, bool Transfer, bool PayInStore = false)
{
    /// <summary>El valor inicial de una tienda: contra entrega prendida; transferencia y pago en tienda apagados.</summary>
    public static StorePaymentMethods Default => new(true, false, false);

    /// <summary>Los prendidos, en el orden del enum.</summary>
    public IReadOnlyList<StorePaymentMethod> Enabled() =>
        Enum.GetValues<StorePaymentMethod>().Where(Accepts).ToList();

    public bool Accepts(StorePaymentMethod method) => method switch
    {
        StorePaymentMethod.CashOnDelivery => CashOnDelivery,
        StorePaymentMethod.Transfer => Transfer,
        StorePaymentMethod.PayInStore => PayInStore,
        _ => false,
    };
}
