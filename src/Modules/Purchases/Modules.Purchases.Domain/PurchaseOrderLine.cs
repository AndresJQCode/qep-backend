namespace Modules.Purchases.Domain;

/// <summary>
/// Una línea por guardar: la variante y lo que de ella se copia del catálogo (código, nombre y tasa de IVA, como foto),
/// más la cantidad y el costo sin IVA pedidos. Application la arma; el dominio no mira el catálogo. Una orden externa trae
/// <see cref="VariantId"/> y no <see cref="Listing"/>; una vinculada al revés: la variante es del mayorista y la del
/// catálogo propio se resuelve al confirmar.
/// </summary>
public sealed record PurchaseOrderLineDraft(
    Guid? VariantId,
    string Code,
    string Name,
    decimal Quantity,
    decimal UnitCost,
    decimal TaxRatePercent,
    LinkedLinePrice? Listing = null);

/// <summary>Lo que el proveedor confirmó para una línea. Cantidad 0 la rechaza.</summary>
public sealed record PurchaseOrderLineConfirmation(Guid LineId, decimal ConfirmedQuantity, decimal ConfirmedUnitCost);

/// <summary>
/// Una línea de la orden. Guarda código, nombre y tasa de la variante como foto: si el producto cambia o se borra después,
/// la orden sigue mostrando lo que se pidió. Los valores confirmados quedan nulos hasta que el proveedor confirma.
/// </summary>
public sealed class PurchaseOrderLine
{
    // EF Core materializa por acá; el agregado crea las líneas con From.
    private PurchaseOrderLine()
    {
        Code = string.Empty;
        Name = string.Empty;
    }

    public Guid Id { get; private set; }

    /// <summary>
    /// FK blanda a la variante del catálogo propio: Guid y no un id tipado, como en el resto de módulos. Nula en una línea
    /// vinculada: la confirmación la llena sólo con el vínculo vigente del producto del mayorista y nunca la busca por código, así que
    /// puede quedar nula tras confirmar hasta que una persona vincula la línea (<see cref="PurchaseOrder.LinkLineToCatalog"/>).
    /// </summary>
    public Guid? VariantId { get; private set; }

    /// <summary>Variante del catálogo del mayorista; sólo en órdenes vinculadas.</summary>
    public Guid? SupplierVariantId { get; private set; }

    public string Code { get; private set; }

    public string Name { get; private set; }

    /// <summary>Cantidad pedida. Nula sólo en una línea que agregó el mayorista al aprobar (<c>Added</c>).</summary>
    public decimal? Quantity { get; private set; }

    /// <summary>
    /// Costo unitario sin IVA. Nulo en una línea vinculada que nació sin precio (lista oculta, spec 2026-11-19): el
    /// distribuidor nunca pidió a un precio, y los costos llegan con la aprobación (<see cref="ConfirmedUnitCost"/>).
    /// </summary>
    public decimal? UnitCost { get; private set; }

    public decimal? ConfirmedQuantity { get; private set; }

    public decimal? ConfirmedUnitCost { get; private set; }

    /// <summary>
    /// Precio unitario con IVA que confirmó el mayorista (spec 2026-12-17); sólo en una línea vinculada aprobada después de
    /// ese spec. Es el que calcula la línea confirmada con la cuenta del pedido.
    /// </summary>
    public decimal? ConfirmedListUnitPrice { get; private set; }

    /// <summary>El tope de <see cref="ChangeReason"/>: el mismo de <c>OrderRequestedLine.ChangeReasonMaxLength</c> en
    /// Quotations, que Compras no referencia.</summary>
    public const int ChangeReasonMaxLength = 200;

    /// <summary>Por qué el mayorista cambió o quitó la línea (tarjeta 941); llega con la aprobación.</summary>
    public string? ChangeReason { get; private set; }

    public decimal TaxRatePercent { get; private set; }

    /// <summary>Precio base de la lista del mayorista, IVA incluido (D-9); sólo en órdenes vinculadas.</summary>
    public decimal? ListBasePrice { get; private set; }

    /// <summary>Descuento del distribuidor sobre <see cref="ListBasePrice"/>, en porcentaje.</summary>
    public decimal? ListDiscountPercent { get; private set; }

    /// <summary>Precio de lista con el descuento, IVA incluido: de él sale <see cref="UnitCost"/>.</summary>
    public decimal? ListUnitPrice { get; private set; }

    /// <summary>True si el producto de la línea lo creó en el catálogo propio la confirmación (con un vínculo pendiente) o el vínculo manual de la línea (<c>link</c>), y no uno que ya existía.</summary>
    public bool CreatedInCatalog { get; private set; }

    // D-12: sin precio pedido sólo se compara la cantidad; no hay un precio que haya «cambiado».
    public PurchaseOrderLineStatus Status => (Quantity, ConfirmedQuantity) switch
    {
        (null, _) => PurchaseOrderLineStatus.Added,
        (_, null) => PurchaseOrderLineStatus.Pending,
        (_, 0m) => PurchaseOrderLineStatus.Rejected,
        var (requested, confirmed) when confirmed == requested && KeepsRequestedPrice => PurchaseOrderLineStatus.Unchanged,
        _ => PurchaseOrderLineStatus.Changed,
    };

    // Tarjeta 954: el costo sin IVA va redondeado, así que dos precios con IVA distintos pueden dar el mismo (con 19 %, 100,00 y
    // 99,99 dan 84,03). Donde se conocen los dos precios con IVA, también tienen que ser iguales.
    private bool KeepsRequestedPrice =>
        UnitCost is null
        || (ConfirmedUnitCost == UnitCost
            && (ListUnitPrice is null || ConfirmedListUnitPrice is null || ConfirmedListUnitPrice == ListUnitPrice));

    /// <summary>
    /// Subtotal sin IVA e IVA efectivos (D-5): con los valores confirmados si la línea ya se confirmó, aunque la orden se haya
    /// cancelado después; si no, con los pedidos. Nulos mientras no haya un precio con qué calcularlos (línea sin precio que
    /// el mayorista todavía no aprobó); una línea rechazada (cantidad confirmada 0) vale 0. Con precio con IVA (línea
    /// vinculada) la cuenta es la del pedido del mayorista (<see cref="PurchaseOrderMath.VatIncluded"/>, spec 2026-12-17).
    /// </summary>
    public PurchaseOrderLineAmounts? Amounts => ConfirmedQuantity switch
    {
        0m => new PurchaseOrderLineAmounts(0m, 0m),
        { } quantity => PurchaseOrderMath.Line(quantity, ConfirmedUnitCost ?? UnitCost, ConfirmedGrossUnitPrice, TaxRatePercent),
        null => RequestedAmounts,
    };

    /// <summary>Lo mismo con lo pedido, sin importar lo confirmado. Una línea <c>Added</c> no se pidió: suma 0.</summary>
    public PurchaseOrderLineAmounts? RequestedAmounts =>
        PurchaseOrderMath.Line(Quantity ?? 0m, UnitCost, ListUnitPrice, TaxRatePercent);

    /// <summary>Subtotal efectivo sin IVA (ver <see cref="Amounts"/>).</summary>
    public decimal? Subtotal => Amounts?.Subtotal;

    /// <summary>Subtotal sin IVA con lo pedido.</summary>
    public decimal? RequestedSubtotal => RequestedAmounts?.Subtotal;

    public decimal? Tax => Amounts?.Tax;

    public decimal? RequestedTax => RequestedAmounts?.Tax;

    /// <summary>
    /// El precio unitario con IVA con que se calculan los importes efectivos (<see cref="Amounts"/>): el confirmado si la línea
    /// ya se confirmó, si no el de la lista. Nulo si la línea calcula con el costo sin IVA (orden externa) o no tiene precio.
    /// </summary>
    public decimal? GrossUnitPrice => ConfirmedQuantity is null ? ListUnitPrice : ConfirmedGrossUnitPrice;

    // DECISIÓN: sin ConfirmedListUnitPrice (líneas confirmadas antes del spec 2026-12-17, que no se migran), "mismo costo
    // confirmado que pedido" reutiliza ListUnitPrice en vez de caer a la cuenta del neto: así una línea Unchanged no cambia de
    // total entre lo pedido y lo confirmado. Con otro costo y sin precio con IVA confirmado, queda la cuenta del neto.
    /// <summary>
    /// El precio unitario con IVA con que se calcula la línea confirmada, o nulo si se calcula con el costo sin IVA (orden
    /// externa). Sin costo confirmado, o con el mismo costo que se pidió, es el de la lista que se pidió.
    /// </summary>
    public decimal? ConfirmedGrossUnitPrice =>
        ConfirmedListUnitPrice
        ?? (ConfirmedUnitCost is null || ConfirmedUnitCost == UnitCost ? ListUnitPrice : null);

    /// <summary>
    /// <paramref name="withPrices"/> en <c>false</c> arma la línea sin ningún monto (costo ni lista del mayorista): es el
    /// único punto donde se descartan, para que ni el adaptador ni el DTO tengan que enmascarar nada.
    /// </summary>
    internal static PurchaseOrderLine From(PurchaseOrderLineDraft draft, bool withPrices) => new()
    {
        Id = Guid.CreateVersion7(),
        VariantId = draft.VariantId,
        SupplierVariantId = draft.Listing?.SupplierVariantId,
        Code = draft.Code,
        Name = draft.Name,
        Quantity = draft.Quantity,
        UnitCost = withPrices ? draft.UnitCost : null,
        TaxRatePercent = draft.TaxRatePercent,
        ListBasePrice = withPrices ? draft.Listing?.BasePrice : null,
        ListDiscountPercent = withPrices ? draft.Listing?.DiscountPercent : null,
        ListUnitPrice = withPrices ? draft.Listing?.UnitPrice : null,
    };

    internal static PurchaseOrderLine From(LinkedLineSnapshot snapshot, bool withPrices) => new()
    {
        Id = snapshot.LineId,
        SupplierVariantId = snapshot.SupplierVariantId,
        Code = snapshot.Code,
        Name = snapshot.Name,
        Quantity = snapshot.Quantity,
        UnitCost = withPrices ? snapshot.UnitCost : null,
        TaxRatePercent = snapshot.TaxRatePercent,
        ListBasePrice = withPrices ? snapshot.BasePrice : null,
        ListDiscountPercent = withPrices ? snapshot.DiscountPercent : null,
        ListUnitPrice = withPrices ? snapshot.UnitPrice : null,
    };

    /// <summary>Una línea que el mayorista agregó al editar el pedido: no se pidió, así que llega ya confirmada.</summary>
    internal static PurchaseOrderLine Added(WholesalerFinalLine line) => new()
    {
        Id = Guid.CreateVersion7(),
        SupplierVariantId = line.SupplierVariantId,
        Code = line.Code,
        Name = line.Name,
        Quantity = null,
        UnitCost = line.UnitCost,
        TaxRatePercent = line.TaxRatePercent,
        ConfirmedQuantity = line.Quantity,
        ConfirmedUnitCost = line.UnitCost,
        ConfirmedListUnitPrice = line.UnitPrice,
    };

    internal void Confirm(decimal quantity, decimal? unitCost, decimal? listUnitPrice = null, string? changeReason = null)
    {
        ConfirmedQuantity = quantity;
        ConfirmedUnitCost = unitCost;
        ConfirmedListUnitPrice = listUnitPrice;
        ChangeReason = string.IsNullOrWhiteSpace(changeReason) ? null : changeReason;
    }

    /// <summary>Tarjeta 617: suma cantidad pedida a la línea de un borrador; el costo y la foto de la lista no cambian.</summary>
    internal void AddQuantity(decimal quantity) => Quantity = (Quantity ?? 0m) + quantity;

    internal void LinkToCatalog(Guid variantId, bool created)
    {
        VariantId = variantId;
        CreatedInCatalog = created;
    }
}
