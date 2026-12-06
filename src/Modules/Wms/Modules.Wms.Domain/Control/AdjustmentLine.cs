using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Domain.Control;

/// <summary>Una línea de ajuste: cuánto sube o baja el saldo de una clave.</summary>
public sealed class AdjustmentLine
{
    private AdjustmentLine()
    {
    }

    public const int CapturedUomMaxLength = 32;

    public Guid Id { get; private set; }

    public LocationId LocationId { get; private set; }

    public Guid VariantId { get; private set; }

    public LotId? LotId { get; private set; }

    public StockStatus Status { get; private set; }

    public decimal QuantityDelta { get; private set; }

    public string? CapturedUom { get; private set; }

    public decimal? CapturedQty { get; private set; }

    public int Position { get; private set; }

    // Nula en las filas de antes de la serie y en las líneas sin series (columna `serials`, nullable a propósito: la migración no rellena).
    private List<string>? _serials;

    /// <summary>Spec serie §6.7: los textos de las series que la línea da de baja o de alta, una por unidad. Se guardan como texto, no como
    /// id: una serie desconocida de un alta no existe hasta contabilizar (se registra en <c>ADJUSTMENT</c>). Vacía si la variante no es por
    /// serie; que la variante lo sea, y dónde está cada serie, lo deciden la aplicación al proponer y el ledger al contabilizar.</summary>
    public IReadOnlyList<string> Serials => _serials is null ? [] : [.. _serials];

    /// <summary>Un delta cero no mueve nada, y una captura va completa (presentación y cantidad) o no va: el factor que el ledger
    /// valida se deduce de las dos. Las series, si vienen, se recortan y son exactamente una por unidad, sin repetidas.</summary>
    public static AdjustmentLine Create(
        LocationId locationId,
        Guid variantId,
        LotId? lotId,
        StockStatus status,
        decimal quantityDelta,
        string? capturedUom,
        decimal? capturedQty,
        IReadOnlyList<string>? serials = null)
    {
        if (quantityDelta == 0)
        {
            throw new WmsDomainException(WmsErrorCodes.AdjustmentLineInvalid, "La cantidad de una línea de ajuste no puede ser cero.");
        }

        var captured = !string.IsNullOrWhiteSpace(capturedUom);
        if (captured != capturedQty.HasValue || (capturedQty is { } qty && qty <= 0))
        {
            throw new WmsDomainException(
                WmsErrorCodes.AdjustmentLineInvalid,
                "La captura de una línea lleva la presentación y una cantidad mayor que cero, o ninguna de las dos.");
        }

        return new AdjustmentLine
        {
            Id = Guid.CreateVersion7(),
            LocationId = locationId,
            VariantId = variantId,
            LotId = lotId,
            Status = status,
            QuantityDelta = quantityDelta,
            CapturedUom = captured ? capturedUom!.Trim() : null,
            CapturedQty = captured ? capturedQty : null,
            _serials = SerialsOf(serials, Math.Abs(quantityDelta)),
        };
    }

    private static List<string>? SerialsOf(IReadOnlyList<string>? serials, decimal quantity)
    {
        if (serials is not { Count: > 0 })
        {
            return null;
        }

        var trimmed = serials.Select(serial => serial.Trim()).ToList();
        var repeated = trimmed.GroupBy(serial => serial, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key).ToArray();
        if (repeated.Length > 0)
        {
            throw new SerialException(WmsErrorCodes.SerialDuplicate, "La misma serie va dos veces en la línea.", repeated);
        }

        if (trimmed.Count != quantity)
        {
            throw new SerialException(
                WmsErrorCodes.SerialCountMismatch, $"La línea trae {trimmed.Count} series para {quantity:0.######} unidades.", [.. trimmed]);
        }

        return trimmed;
    }

    internal void Place(int position) => Position = position;
}
