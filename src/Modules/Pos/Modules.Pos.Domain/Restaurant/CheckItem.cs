using BuildingBlocks.Domain.Pricing;

namespace Modules.Pos.Domain.Restaurant;

/// <summary>
/// Plato de una cuenta de mesa (spec 907), también una bebida. Guarda la foto del producto al enviarlo: un cambio en el catálogo
/// no lo altera. Sin FK a catalog, como la línea de venta.
/// </summary>
public sealed class CheckItem
{
    private CheckItem()
    {
    }

    internal CheckItem(
        Guid tenantId, KitchenRoundId roundId, int position, CheckItemInput input, decimal unitPrice, string productName)
    {
        TenantId = tenantId;
        Id = CheckItemId.New();
        RoundId = roundId;
        Position = position;
        VariantId = input.VariantId;
        ProductId = input.ProductId;
        ProductCode = input.ProductCode;
        ProductName = productName;
        Quantity = input.Quantity;
        UnitPrice = unitPrice;
        TaxPercentage = input.TaxPercentage;
        Note = NormalizeNote(input.Note);
        SkipsKitchen = input.SkipsKitchen;
        Status = CheckItemStatus.Sent;
    }

    public Guid TenantId { get; private set; }

    public CheckItemId Id { get; private set; }

    public KitchenRoundId RoundId { get; private set; }

    public int Position { get; private set; }

    public Guid VariantId { get; private set; }

    public Guid ProductId { get; private set; }

    public string ProductCode { get; private set; } = string.Empty;

    public string ProductName { get; private set; } = string.Empty;

    public decimal Quantity { get; private set; }

    public decimal UnitPrice { get; private set; }

    public int TaxPercentage { get; private set; }

    public string? Note { get; private set; }

    public CheckItemStatus Status { get; private set; }

    public string? CancelReason { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    public MemberId? CancelledBy { get; private set; }

    /// <summary>
    /// Foto de la configuración al enviar la comanda (spec 909): un plato de una categoría excluida no pasa por cocina, y cambiar
    /// la configuración después no lo mueve.
    /// </summary>
    public bool SkipsKitchen { get; private set; }

    public DateTimeOffset? ReadyAt { get; private set; }

    public MemberId? ReadyBy { get; private set; }

    public DateTimeOffset? ServedAt { get; private set; }

    public MemberId? ServedBy { get; private set; }

    /// <summary>Derivado y no persistido. Un plato cancelado lo conserva para mostrarlo tachado.</summary>
    public decimal LineTotal => VatIncludedLine.Round(Quantity * UnitPrice);

    /// <summary>
    /// Lo que las ventas ya pagaron (spec 913). Sólo lo mira la cuenta abierta: las cobradas antes de dividir la cuenta quedan en
    /// 0 y se leen como pagadas por su estado (<see cref="TableCheck.RemainingQuantityOf"/>).
    /// </summary>
    public decimal PaidQuantity { get; private set; }

    public decimal PaidAmount { get; private set; }

    internal decimal UnpaidQuantity => Quantity - PaidQuantity;

    internal decimal UnpaidAmount => LineTotal - PaidAmount;

    /// <summary>
    /// Al pagar la cantidad que falta se cobra todo el importe que falta; al pagar menos, la cantidad por el precio redondeada, sin
    /// pasar de lo que falta. Así las partes de un plato suman exacto su importe.
    /// </summary>
    internal decimal AmountOf(decimal quantity) =>
        quantity == UnpaidQuantity ? UnpaidAmount : Math.Min(VatIncludedLine.Round(quantity * UnitPrice), UnpaidAmount);

    internal void Pay(decimal quantity, decimal amount)
    {
        PaidQuantity += quantity;
        PaidAmount += amount;
    }

    /// <summary>Lo que una venta anulada había pagado vuelve a faltar.</summary>
    internal void ReturnPayment(decimal quantity, decimal amount)
    {
        PaidQuantity -= quantity;
        PaidAmount -= amount;
    }

    /// <summary>Recorta; una nota vacía es «sin nota».</summary>
    public static string? NormalizeNote(string? note) => string.IsNullOrWhiteSpace(note) ? null : note.Trim();

    /// <returns>
    /// <c>false</c> si ya estaba listo, o si ya se entregó después de pasar por listo (el reintento de cocina no es un error);
    /// lanza si el plato no admite el cambio.
    /// </returns>
    internal bool CanMarkReady() => Status switch
    {
        CheckItemStatus.Ready => false,
        CheckItemStatus.Served when ReadyAt is not null => false,
        CheckItemStatus.Sent when !SkipsKitchen => true,
        _ => throw InvalidStatus(),
    };

    /// <returns><c>false</c> si ya estaba entregado; lanza si el plato está cancelado.</returns>
    internal bool CanMarkServed() => Status switch
    {
        CheckItemStatus.Served => false,
        CheckItemStatus.Sent or CheckItemStatus.Ready => true,
        _ => throw InvalidStatus(),
    };

    internal void MarkReady(MemberId member, DateTimeOffset now)
    {
        Status = CheckItemStatus.Ready;
        ReadyBy = member;
        ReadyAt = now;
    }

    internal void MarkServed(MemberId member, DateTimeOffset now)
    {
        Status = CheckItemStatus.Served;
        ServedBy = member;
        ServedAt = now;
    }

    private static PosDomainException InvalidStatus() =>
        new("restaurant.item.invalid_status", "The item does not accept that change in its current status.");

    internal void Cancel(string? reason, MemberId member, DateTimeOffset now)
    {
        if (Status == CheckItemStatus.Cancelled)
        {
            throw new PosDomainException("restaurant.item.already_cancelled", "The item is already cancelled.");
        }

        // Cancelar lo pagado, entero o a medias, dejaría una venta sin plato; anular la venta lo devuelve.
        if (PaidQuantity > 0)
        {
            throw SplitException.ItemAlreadyPaid();
        }

        var trimmed = reason?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw CheckItemException.ReasonRequired();
        }

        Status = CheckItemStatus.Cancelled;
        CancelReason = trimmed;
        CancelledBy = member;
        CancelledAt = now;
    }
}
