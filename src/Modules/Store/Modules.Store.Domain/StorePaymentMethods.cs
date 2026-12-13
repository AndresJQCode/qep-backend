namespace Modules.Store.Domain;

/// <summary>Los métodos de pago que el tenant prende en su tienda.</summary>
public sealed record StorePaymentMethods(bool CashOnDelivery, bool Transfer)
{
    /// <summary>El valor inicial de una tienda: contra entrega prendida y transferencia apagada.</summary>
    public static StorePaymentMethods Default => new(true, false);

    /// <summary>Los prendidos, en el orden del enum.</summary>
    public IReadOnlyList<StorePaymentMethod> Enabled() =>
        Enum.GetValues<StorePaymentMethod>().Where(Accepts).ToList();

    public bool Accepts(StorePaymentMethod method) => method switch
    {
        StorePaymentMethod.CashOnDelivery => CashOnDelivery,
        StorePaymentMethod.Transfer => Transfer,
        _ => false,
    };
}
