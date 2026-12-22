namespace Modules.Purchases.Domain;

/// <summary>
/// Producto del proveedor (tarjetas 611 y 615): el vínculo entre un producto propio del tenant y el que le vende un Proveedor, con el
/// código que el proveedor le da y, en un proveedor externo, su costo. Tiene tres formas y nunca una mezcla:
/// <b>vinculado</b> (<see cref="VariantId"/> con valor y <see cref="SupplierVariantId"/> de un mayorista), <b>pendiente</b>
/// (<see cref="IsPending"/>: sin variante, con el nombre y el código propios que se eligieron para crear el producto cuando el
/// mayorista confirme) y <b>externo</b> (<see cref="SupplierVariantId"/> nulo: no hay catálogo del proveedor, el código y el costo
/// los escribe una persona o los deja una orden confirmada).
/// <para><b>Costo de lista o guardado:</b> con <see cref="SupplierVariantId"/> y un proveedor hoy vinculado, el costo sale de la lista
/// del mayorista y nunca de esta fila; en cualquier otro caso es <see cref="UnitCost"/> con su <see cref="Currency"/>. Esta clase no
/// decide cuál aplica: lo decide la lectura (<c>ProductSuppliersReader</c>).</para>
/// <para>Toda mutación con cambio sube <see cref="Version"/> y <see cref="UpdatedAt"/>; la que no cambia nada devuelve <c>false</c> y no
/// toca nada (precedente <c>PurchasesSettings.SetAutoConfirmOnSend</c>).</para>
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

    /// <summary>La variante que vende el proveedor (la del catálogo del mayorista); nula en un proveedor externo.</summary>
    public Guid? SupplierVariantId { get; private set; }

    /// <summary>El código del proveedor: foto al vincular con un mayorista, o el que se escribió en un externo. Puede ser nulo.</summary>
    public string? SupplierCode { get; private set; }

    /// <summary>La variante propia; nula mientras el vínculo está pendiente. Sin FK: vive en otro esquema.</summary>
    public Guid? VariantId { get; private set; }

    public string? NewProductName { get; private set; }

    public string? NewProductCode { get; private set; }

    /// <summary>El costo guardado, sin IVA. Nunca es el de la lista de un mayorista vinculado: ese se lee de su lista. Va junto con <see cref="Currency"/>.</summary>
    public decimal? UnitCost { get; private set; }

    public string? Currency { get; private set; }

    /// <summary>A lo sumo uno por variante propia (índice único parcial); sólo un vínculo con variante puede serlo.</summary>
    public bool IsPreferred { get; private set; }

    /// <summary>Nace en 1. La compara a mano quien edita, con la fila bloqueada: no es un token de concurrencia de EF.</summary>
    public long Version { get; private set; }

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

    /// <summary>Un proveedor externo: siempre con variante propia, sin variante del proveedor y con el costo guardado.</summary>
    public static SupplierProduct ForExternal(
        Guid tenantId,
        Guid supplierId,
        Guid variantId,
        string? supplierCode,
        decimal unitCost,
        string currency,
        DateTimeOffset now)
    {
        var link = Create(tenantId, supplierId, supplierVariantId: null, supplierCode, now);
        link.VariantId = variantId;
        link.UnitCost = unitCost;
        link.Currency = NormalizeCurrency(currency);
        return link;
    }

    /// <summary>
    /// Cambia el destino a una variante propia y suelta el nombre y el código elegidos. También apaga la preferencia: era de la
    /// otra variante, y quien llama decide después si ésta es la preferida.
    /// </summary>
    public void LinkTo(Guid variantId, DateTimeOffset now)
    {
        VariantId = variantId;
        NewProductName = null;
        NewProductCode = null;
        IsPreferred = false;
        Touch(now);
    }

    /// <summary>Cambia el destino a un producto por crear y suelta la variante y la preferencia.</summary>
    public void LinkToNewProduct(string name, string code, DateTimeOffset now)
    {
        VariantId = null;
        NewProductName = name.Trim();
        NewProductCode = code.Trim();
        IsPreferred = false;
        Touch(now);
    }

    /// <summary>
    /// El recurso editable completo (<c>PUT</c>): el código (vacío = nulo) y el costo con su moneda. Devuelve <c>false</c> y no toca
    /// nada si ninguno cambia. Con costo de lista quien llama pasa el costo guardado tal cual (no hay cuál reemplazar).
    /// </summary>
    public bool Edit(string? supplierCode, decimal? unitCost, string? currency, DateTimeOffset now)
    {
        var code = NormalizeCode(supplierCode);
        var normalizedCurrency = currency is null ? null : NormalizeCurrency(currency);
        if (string.Equals(SupplierCode, code, StringComparison.Ordinal)
            && UnitCost == unitCost
            && string.Equals(Currency, normalizedCurrency, StringComparison.Ordinal))
        {
            return false;
        }

        SupplierCode = code;
        UnitCost = unitCost;
        Currency = normalizedCurrency;
        Touch(now);
        return true;
    }

    /// <summary>El costo confirmado en una orden de un proveedor externo; el código del proveedor no cambia. <c>false</c> si es el mismo.</summary>
    public bool RecordCost(decimal unitCost, string currency, DateTimeOffset now)
    {
        var normalized = NormalizeCurrency(currency);
        if (UnitCost == unitCost && string.Equals(Currency, normalized, StringComparison.Ordinal))
        {
            return false;
        }

        UnitCost = unitCost;
        Currency = normalized;
        Touch(now);
        return true;
    }

    /// <summary>
    /// Marca o desmarca la preferencia. <c>false</c> sin tocar nada si ya estaba así. Marcar un vínculo pendiente lanza: no tiene variante
    /// y el handler ya respondió 404 antes de llegar acá.
    /// </summary>
    public bool SetPreferred(bool preferred, DateTimeOffset now)
    {
        if (IsPreferred == preferred)
        {
            return false;
        }

        if (preferred && IsPending)
        {
            throw new InvalidOperationException("A pending supplier product has no variant and cannot be preferred.");
        }

        IsPreferred = preferred;
        Touch(now);
        return true;
    }

    private void Touch(DateTimeOffset now)
    {
        Version++;
        UpdatedAt = now.ToUniversalTime();
    }

    private static string? NormalizeCode(string? code) => string.IsNullOrWhiteSpace(code) ? null : code.Trim();

    private static string NormalizeCurrency(string currency) => currency.Trim().ToUpperInvariant();

    private static SupplierProduct Create(
        Guid tenantId, Guid supplierId, Guid? supplierVariantId, string? supplierCode, DateTimeOffset now) =>
        new()
        {
            Id = SupplierProductId.New(),
            TenantId = tenantId,
            SupplierId = supplierId,
            SupplierVariantId = supplierVariantId,
            SupplierCode = NormalizeCode(supplierCode),
            Version = 1,
            CreatedAt = now.ToUniversalTime(),
            UpdatedAt = now.ToUniversalTime(),
        };
}
