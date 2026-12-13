namespace Modules.Store.Domain;

/// <summary>Los métodos de envío que el tenant prende en su tienda.</summary>
public sealed record StoreDeliveryMethods(bool HomeDelivery, bool StorePickup)
{
    /// <summary>El valor inicial de una tienda: envío a domicilio prendido y recoger en tienda apagado.</summary>
    public static StoreDeliveryMethods Default => new(true, false);

    /// <summary>Los prendidos, en el orden del enum.</summary>
    public IReadOnlyList<StoreDeliveryMethod> Enabled() =>
        Enum.GetValues<StoreDeliveryMethod>().Where(Accepts).ToList();

    public bool Accepts(StoreDeliveryMethod method) => method switch
    {
        StoreDeliveryMethod.HomeDelivery => HomeDelivery,
        StoreDeliveryMethod.StorePickup => StorePickup,
        _ => false,
    };
}
