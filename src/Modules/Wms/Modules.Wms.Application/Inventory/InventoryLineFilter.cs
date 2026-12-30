using BuildingBlocks.Domain.Catalog;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Por qué una línea no se mueve (spec §5.6). Se loguea y se cuenta; el resto del documento sigue.</summary>
public enum SkipReason
{
    /// <summary>La línea de compra no tiene variante (vinculada al mayorista sin enlazar): <c>Received</c> es final, esperar no la resuelve.</summary>
    NoVariant,

    /// <summary>Catalog no encuentra la variante y no tiene perfil: el ledger lanzaría <c>ProfileVariantUnknown</c> para siempre.</summary>
    UnknownVariant,

    /// <summary>Una línea de servicio no produce nada.</summary>
    Service,

    /// <summary>El producto no maneja inventario (<c>Product.TracksInventory</c>): se lee del catálogo al aplicar el evento, no
    /// viaja congelado.</summary>
    UntrackedProduct,

    /// <summary>El inventario básico no conoce lotes ni series: el ledger no puede moverla, pero sí reserva demanda
    /// (<see cref="InventoryLineFilter.ReservesDemand"/>).</summary>
    LotOrSerial,

    /// <summary>La cantidad trae más decimales de los que admite el perfil de la variante: el ledger no puede moverla, pero sí reserva
    /// demanda (<see cref="InventoryLineFilter.ReservesDemand"/>).</summary>
    Precision,
}

public sealed record SkippedLine(InventoryEventLine Line, SkipReason Reason);

/// <summary>
/// Aparta, antes del ledger, las líneas que no se pueden mover: el ledger tumba el lote entero con la primera entrada mala, así que
/// una línea imposible dejaría todo el documento trabado (spec §5.2, hallazgo 2).
/// </summary>
public static class InventoryLineFilter
{
    public static (IReadOnlyList<InventoryEventLine> Movable, IReadOnlyList<SkippedLine> Skipped) Split(
        IReadOnlyList<InventoryEventLine> lines,
        IReadOnlyDictionary<Guid, WmsVariantSnapshot> snapshots,
        IReadOnlyDictionary<Guid, VariantLogisticsProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(profiles);

        var movable = new List<InventoryEventLine>();
        var skipped = new List<SkippedLine>();
        foreach (var line in lines)
        {
            if (Reason(line, snapshots, profiles) is { } reason)
            {
                skipped.Add(new SkippedLine(line, reason));
            }
            else
            {
                movable.Add(line);
            }
        }

        return (movable, skipped);
    }

    /// <summary>Lote, serie y decimales de más: el ledger no puede moverla, pero el pedido sí la pide, y la demanda es sólo cantidad.</summary>
    public static bool ReservesDemand(SkipReason reason) => reason is SkipReason.LotOrSerial or SkipReason.Precision;

    // Los decimales de reservations.quantity, numeric(18,6).
    private const int DemandDecimals = 6;

    /// <summary>Las apartadas que abren demanda, con la cantidad como la guarda la reserva. Quotations no limita los decimales: lo que
    /// ahí queda en 0 no abre nada (rompería <c>CK_reservations_quantity</c> y trabaría el evento).</summary>
    public static IReadOnlyList<InventoryEventLine> ReservingLines(IReadOnlyList<SkippedLine> skipped)
    {
        ArgumentNullException.ThrowIfNull(skipped);

        return
        [
            .. skipped
                .Where(line => ReservesDemand(line.Reason))
                .Select(line => line.Line with { Quantity = Math.Round(line.Line.Quantity, DemandDecimals, MidpointRounding.AwayFromZero) })
                .Where(line => line.Quantity > 0m),
        ];
    }

    private static SkipReason? Reason(
        InventoryEventLine line,
        IReadOnlyDictionary<Guid, WmsVariantSnapshot> snapshots,
        IReadOnlyDictionary<Guid, VariantLogisticsProfile> profiles)
    {
        if (line.VariantId is not { } variantId)
        {
            return SkipReason.NoVariant;
        }

        snapshots.TryGetValue(variantId, out var snapshot);
        profiles.TryGetValue(variantId, out var profile);

        // El tipo de un pedido viaja en el evento (congelado); el de POS y compras lo da el catálogo.
        var kind = line.Kind ?? snapshot?.Kind;
        if (kind == ProductKind.Service)
        {
            return SkipReason.Service;
        }

        if (snapshot is { TracksInventory: false })
        {
            return SkipReason.UntrackedProduct;
        }

        if (snapshot is null && profile is null)
        {
            return SkipReason.UnknownVariant;
        }

        if (profile is not null && profile.Tracking != TrackingPolicy.None)
        {
            return SkipReason.LotOrSerial;
        }

        var precision = profile?.BaseUomPrecision ?? VariantLogisticsProfile.DefaultPrecisionFor(snapshot!.SalesUnit);
        return Math.Round(line.Quantity, precision) != line.Quantity ? SkipReason.Precision : null;
    }
}
