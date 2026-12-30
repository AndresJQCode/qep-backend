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

    /// <summary>Derivado y no persistido. Un plato cancelado lo conserva para mostrarlo tachado.</summary>
    public decimal LineTotal => VatIncludedLine.Round(Quantity * UnitPrice);

    /// <summary>Recorta; una nota vacía es «sin nota».</summary>
    public static string? NormalizeNote(string? note) => string.IsNullOrWhiteSpace(note) ? null : note.Trim();

    internal void Cancel(string? reason, MemberId member, DateTimeOffset now)
    {
        if (Status == CheckItemStatus.Cancelled)
        {
            throw new PosDomainException("restaurant.item.already_cancelled", "The item is already cancelled.");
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
