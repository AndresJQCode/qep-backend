namespace Modules.Purchases.Domain;

/// <summary>
/// Producto del proveedor (tarjeta 611): el vínculo entre un producto propio del tenant y el que le vende un Proveedor, con el
/// código que el proveedor le da. Tiene dos estados y nunca una mezcla: <b>vinculado</b> (<see cref="VariantId"/> con valor, sin
/// nombre ni código nuevos) o <b>pendiente</b> (<see cref="IsPending"/>: sin variante, con el nombre y el código propios que se
/// eligieron para crear el producto cuando el mayorista confirme). El costo no se guarda: con un mayorista sale de su lista.
/// </summary>
public sealed class SupplierProduct
{
    /// <summary>El tope de <c>Product.NameMaxLength</c> de Catalog, que Compras no puede ver; lo amarra una prueba de Bootstrapper.</summary>
    public const int NewProductNameMaxLength = 200;

    /// <summary>El tope de <c>Product.CodeMaxLength</c> de Catalog, que Compras no puede ver; lo amarra una prueba de Bootstrapper.</summary>
    public const int NewProductCodeMaxLength = 60;

    /// <summary>Mismo largo que <c>purchase_order_lines.code</c>.</summary>
    public const int SupplierCodeMaxLength = 64;

    private SupplierProduct()
    {
    }

    public SupplierProductId Id { get; private set; }

    public Guid TenantId { get; private set; }

    /// <summary>Sin FK: el proveedor vive en otro esquema, como <c>purchase_orders.supplier_id</c>.</summary>
    public Guid SupplierId { get; private set; }

    /// <summary>La variante que vende el proveedor (la del catálogo del mayorista).</summary>
    public Guid SupplierVariantId { get; private set; }

    /// <summary>Foto del código del proveedor al vincular.</summary>
    public string SupplierCode { get; private set; } = string.Empty;

    /// <summary>La variante propia; nula mientras el vínculo está pendiente. Sin FK: vive en otro esquema.</summary>
    public Guid? VariantId { get; private set; }

    public string? NewProductName { get; private set; }

    public string? NewProductCode { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public bool IsPending => VariantId is null;

    public static SupplierProduct LinkedTo(
        Guid tenantId, Guid supplierId, Guid supplierVariantId, string supplierCode, Guid variantId, DateTimeOffset now)
    {
        var link = Create(tenantId, supplierId, supplierVariantId, supplierCode, now);
        link.VariantId = variantId;
        return link;
    }

    public static SupplierProduct ForNewProduct(
        Guid tenantId, Guid supplierId, Guid supplierVariantId, string supplierCode, string name, string code, DateTimeOffset now)
    {
        var link = Create(tenantId, supplierId, supplierVariantId, supplierCode, now);
        link.NewProductName = name.Trim();
        link.NewProductCode = code.Trim();
        return link;
    }

    /// <summary>Cambia el destino a una variante propia y suelta el nombre y el código elegidos.</summary>
    public void LinkTo(Guid variantId, DateTimeOffset now)
    {
        VariantId = variantId;
        NewProductName = null;
        NewProductCode = null;
        UpdatedAt = now.ToUniversalTime();
    }

    /// <summary>Cambia el destino a un producto por crear y suelta la variante.</summary>
    public void LinkToNewProduct(string name, string code, DateTimeOffset now)
    {
        VariantId = null;
        NewProductName = name.Trim();
        NewProductCode = code.Trim();
        UpdatedAt = now.ToUniversalTime();
    }

    private static SupplierProduct Create(
        Guid tenantId, Guid supplierId, Guid supplierVariantId, string supplierCode, DateTimeOffset now) =>
        new()
        {
            Id = SupplierProductId.New(),
            TenantId = tenantId,
            SupplierId = supplierId,
            SupplierVariantId = supplierVariantId,
            SupplierCode = supplierCode.Trim(),
            CreatedAt = now.ToUniversalTime(),
            UpdatedAt = now.ToUniversalTime(),
        };
}
