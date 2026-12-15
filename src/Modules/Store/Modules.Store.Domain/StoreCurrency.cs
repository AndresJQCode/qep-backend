namespace Modules.Store.Domain;

/// <summary>Una moneda en la que vende la tienda y la cuenta que la cobra. Nunca se convierte entre monedas.</summary>
/// <param name="ShippingPrice">El precio fijo del envío a domicilio en esta moneda, IVA incluido; 0 es envío gratis.</param>
public sealed record StoreCurrency(string Currency, StoreBillingAccount BillingAccount, decimal ShippingPrice = 0m)
{
    // EF Core materializa por acá: no puede enlazar la cuenta (una navegación owned) a un parámetro del constructor primario.
    private StoreCurrency()
        : this(string.Empty, null!, 0m)
    {
    }
}
