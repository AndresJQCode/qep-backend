namespace Modules.Purchases.Domain;

/// <summary>
/// El costo sin IVA de un Producto del proveedor y su moneda (tarjeta 680). Van los dos juntos; «sin costo» es <c>null</c>, no un
/// valor de este tipo (mismo patrón que <c>CustomColors</c> de Identity). Lo comprueba <c>CK_supplier_products_cost</c>.
/// </summary>
public sealed record SupplierCost(decimal UnitCost, string Currency)
{
    /// <summary>Normaliza la moneda (recortada y en mayúsculas). Todo el código construye el costo por acá.</summary>
    public static SupplierCost From(decimal unitCost, string currency)
    {
        ArgumentNullException.ThrowIfNull(currency);
        return new SupplierCost(unitCost, currency.Trim().ToUpperInvariant());
    }
}
