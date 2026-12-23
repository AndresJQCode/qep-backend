namespace Modules.Purchases.Domain;

/// <summary>
/// El costo sin IVA de un Producto del proveedor y su moneda (tarjeta 680). Van los dos juntos; «sin costo» es <c>null</c>, no un
/// valor de este tipo (mismo patrón que <c>CustomColors</c> de Identity). Lo comprueba <c>CK_supplier_products_cost</c>. El constructor es
/// privado y las propiedades son de sólo lectura: la moneda siempre llega normalizada por <see cref="From"/> y el compilador lo garantiza
/// (tampoco se salta con <c>with</c>). EF materializa por el constructor privado, porque sus parámetros se llaman como las propiedades.
/// </summary>
public sealed record SupplierCost
{
    private SupplierCost(decimal unitCost, string currency)
    {
        UnitCost = unitCost;
        Currency = currency;
    }

    /// <summary>El costo unitario sin IVA.</summary>
    public decimal UnitCost { get; }

    /// <summary>La moneda, recortada y en mayúsculas.</summary>
    public string Currency { get; }

    /// <summary>Normaliza la moneda (recortada y en mayúsculas). Todo el código construye el costo por acá.</summary>
    public static SupplierCost From(decimal unitCost, string currency)
    {
        ArgumentNullException.ThrowIfNull(currency);
        return new SupplierCost(unitCost, currency.Trim().ToUpperInvariant());
    }
}
