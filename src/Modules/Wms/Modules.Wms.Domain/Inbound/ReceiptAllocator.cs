using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Domain.Inbound;

/// <summary>Qué se hace con una parte de lo contado. Lo esperado entra <c>Received</c>; lo de más y lo que no venía, a cuarentena; lo
/// dañado, a <c>Damaged</c>; <c>LotMissing</c> no mueve stock (spec T3a §6.3 y §12 B3).</summary>
public enum ReceiptAllocationKind
{
    Received,
    OverReceipt,
    Unexpected,
    Damaged,
    LotMissing,
}

/// <summary>Lo que falta de una línea del documento al repartir. <c>Remaining</c> ya descuenta lo recibido, no la cuarentena.</summary>
public sealed record InboundLineState(Guid SourceLineId, Guid? VariantId, decimal Remaining);

/// <summary>Una parte del conteo con su destino. <c>LineRemainingBefore</c> es lo que le faltaba a la línea justo antes de esta parte
/// (nulo si no hay línea): la novedad lo guarda como «esperado». <c>HandlingUnitId</c> (T3b §5.2) es la placa de la clave: lo que en ella
/// entra, sobra o no venía queda en la misma placa.</summary>
public sealed record ReceiptAllocation(
    ReceiptAllocationKind Kind,
    Guid VariantId,
    Guid? SourceLineId,
    string? LotCode,
    DateOnly? ExpiresOn,
    ReceiptCondition Condition,
    decimal Quantity,
    decimal? LineRemainingBefore,
    Guid? CountId,
    Guid CountedBy,
    IReadOnlyList<Guid> PhotoFileIds,
    Guid? HandlingUnitId = null);

/// <summary>
/// El reparto de spec T3a §6.3, puro y determinista: el mismo conteo da siempre la misma salida, en cualquier orden de entrada. Lo
/// contado de una línea nunca llena otra, aunque sea de la misma variante.
/// </summary>
public static class ReceiptAllocator
{
    public static IReadOnlyList<ReceiptAllocation> Allocate(IReadOnlyList<InboundLineState> lines, IReadOnlyList<CountedQuantity> counts)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(counts);

        var positions = new Dictionary<Guid, int>();
        for (var index = 0; index < lines.Count; index++)
        {
            positions.TryAdd(lines[index].SourceLineId, index);
        }

        var nets = ReceiptTally.Sum(counts).Where(entry => entry.Value > 0).ToList();
        var keyOrder = Comparer<ReceiptCountKey>.Create((x, y) => CompareKeys(x, y, positions));

        var received = new List<ReceiptAllocation>();
        var over = new List<ReceiptAllocation>();
        var unexpected = new List<ReceiptAllocation>();

        var good = nets
            .Where(entry => entry.Key is { LotUnknown: false, Condition: ReceiptCondition.Good })
            .OrderBy(entry => entry.Key, keyOrder)
            .ToList();
        var remainingByLine = new Dictionary<Guid, decimal>();
        foreach (var line in lines)
        {
            remainingByLine.TryAdd(line.SourceLineId, Math.Max(0m, line.Remaining));
        }

        foreach (var (key, sum) in good)
        {
            var line = OwningLine(key, lines, positions);
            if (line is null)
            {
                unexpected.Add(Allocation(ReceiptAllocationKind.Unexpected, key, sum, null, null, Guid.Empty, []));
                continue;
            }

            var remaining = remainingByLine[line.SourceLineId];
            var fits = Math.Min(sum, remaining);
            if (fits > 0)
            {
                received.Add(Allocation(ReceiptAllocationKind.Received, key, fits, remaining, null, Guid.Empty, []));
                remaining -= fits;
                remainingByLine[line.SourceLineId] = remaining;
            }

            var rest = sum - fits;
            if (rest > 0)
            {
                over.Add(Allocation(ReceiptAllocationKind.OverReceipt, key, rest, remaining, null, Guid.Empty, []));
            }
        }

        var damaged = SplitPerCount(
            ReceiptAllocationKind.Damaged,
            nets.Where(entry => entry.Key is { LotUnknown: false, Condition: ReceiptCondition.Damaged }),
            counts,
            keyOrder);
        var lotMissing = SplitPerCount(
            ReceiptAllocationKind.LotMissing,
            nets.Where(entry => entry.Key.LotUnknown),
            counts,
            keyOrder);

        return [.. received, .. over, .. unexpected, .. damaged, .. lotMissing];
    }

    /// <summary>El estado de stock al que entra cada parte; <c>LotMissing</c> no mueve nada.</summary>
    public static StockStatus? StatusOf(ReceiptAllocationKind kind) => kind switch
    {
        ReceiptAllocationKind.Received => StockStatus.Received,
        ReceiptAllocationKind.OverReceipt or ReceiptAllocationKind.Unexpected => StockStatus.Quarantine,
        ReceiptAllocationKind.Damaged => StockStatus.Damaged,
        ReceiptAllocationKind.LotMissing => null,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown allocation kind."),
    };

    // Regla N: una asignación por conteo positivo, en el orden del servidor (UUID v7), hasta el neto de la clave. Un conteo que
    // recibe 0 no produce nada, así una corrección negativa encoge las novedades más recientes primero.
    private static List<ReceiptAllocation> SplitPerCount(
        ReceiptAllocationKind kind,
        IEnumerable<KeyValuePair<ReceiptCountKey, decimal>> nets,
        IReadOnlyList<CountedQuantity> counts,
        IComparer<ReceiptCountKey> keyOrder)
    {
        var result = new List<ReceiptAllocation>();
        foreach (var (key, net) in nets.OrderBy(entry => entry.Key, keyOrder))
        {
            var unassigned = net;
            var positives = counts
                .Where(count => count.Key == key && count.Delta > 0)
                .OrderBy(count => count.CountId ?? Guid.Empty)
                .ThenBy(count => count.CountedBy)
                .ThenBy(count => count.Delta);
            foreach (var count in positives)
            {
                var assigned = Math.Min(count.Delta, unassigned);
                if (assigned <= 0)
                {
                    continue;
                }

                unassigned -= assigned;
                result.Add(Allocation(kind, key, assigned, null, count.CountId, count.CountedBy, count.PhotoFileIds));
            }
        }

        return result;
    }

    private static ReceiptAllocation Allocation(
        ReceiptAllocationKind kind,
        ReceiptCountKey key,
        decimal quantity,
        decimal? lineRemainingBefore,
        Guid? countId,
        Guid countedBy,
        IReadOnlyList<Guid> photos) =>
        new(
            kind,
            key.VariantId,
            key.SourceLineId,
            key.LotCode,
            key.ExpiresOn,
            key.Condition,
            quantity,
            lineRemainingBefore,
            countId,
            countedBy,
            photos,
            key.HandlingUnitId);

    // Una clave cuenta contra una línea sólo si nombra una línea del documento y esa línea es de su misma variante.
    private static InboundLineState? OwningLine(ReceiptCountKey key, IReadOnlyList<InboundLineState> lines, Dictionary<Guid, int> positions) =>
        key.SourceLineId is { } lineId && positions.TryGetValue(lineId, out var position) && lines[position].VariantId == key.VariantId
            ? lines[position]
            : null;

    private static int CompareKeys(ReceiptCountKey x, ReceiptCountKey y, Dictionary<Guid, int> positions)
    {
        var byPosition = PositionOf(x, positions).CompareTo(PositionOf(y, positions));
        if (byPosition != 0)
        {
            return byPosition;
        }

        var byVariant = x.VariantId.CompareTo(y.VariantId);
        if (byVariant != 0)
        {
            return byVariant;
        }

        var byLine = (x.SourceLineId ?? Guid.Empty).CompareTo(y.SourceLineId ?? Guid.Empty);
        if (byLine != 0)
        {
            return byLine;
        }

        // Vence primero lo que vence antes; sin vencimiento, al final.
        var byExpiry = (x.ExpiresOn, y.ExpiresOn) switch
        {
            (null, null) => 0,
            (null, _) => 1,
            (_, null) => -1,
            var (a, b) => a!.Value.CompareTo(b!.Value),
        };
        if (byExpiry != 0)
        {
            return byExpiry;
        }

        // Sin lote primero, luego por código.
        var byLot = string.CompareOrdinal(x.LotCode, y.LotCode);
        if (byLot != 0)
        {
            return byLot;
        }

        var byCondition = x.Condition.CompareTo(y.Condition);
        if (byCondition != 0)
        {
            return byCondition;
        }

        var byLotUnknown = x.LotUnknown.CompareTo(y.LotUnknown);
        if (byLotUnknown != 0)
        {
            return byLotUnknown;
        }

        // T3b: lo suelto llena la línea antes que lo de una placa; entre placas, por id (UUID v7: la que se abrió antes).
        return (x.HandlingUnitId, y.HandlingUnitId) switch
        {
            (null, null) => 0,
            (null, _) => -1,
            (_, null) => 1,
            var (a, b) => a!.Value.CompareTo(b!.Value),
        };
    }

    private static int PositionOf(ReceiptCountKey key, Dictionary<Guid, int> positions) =>
        key.SourceLineId is { } id && positions.TryGetValue(id, out var position) ? position : int.MaxValue;
}
