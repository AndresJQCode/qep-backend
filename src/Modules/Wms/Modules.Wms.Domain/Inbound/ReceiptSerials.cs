namespace Modules.Wms.Domain.Inbound;

/// <summary>
/// Spec serie §6.1 (T3b §6.4): las series de una recepción. Cada conteo de una variante por serie trae una serie con delta <c>+1</c> o
/// <c>-1</c>, así que las netas de una clave son las que suman 1, en el orden en que se contaron. Al repartir, las primeras llenan lo
/// <c>Received</c> y las siguientes la cuarentena (el reparto ya devuelve las partes de cada clave en ese orden).
/// </summary>
public static class ReceiptSerials
{
    /// <summary>Por clave, las series netas en el orden del conteo que las dejó contadas (el id del servidor, UUID v7). Una clave sin series
    /// no aparece.</summary>
    public static IReadOnlyDictionary<ReceiptCountKey, IReadOnlyList<string>> Net(IEnumerable<CountedQuantity> counts)
    {
        ArgumentNullException.ThrowIfNull(counts);
        return counts
            .Where(count => count.Serial is not null)
            .GroupBy(count => count.Key)
            .Select(group => (group.Key, Serials: (IReadOnlyList<string>)[.. group
                .GroupBy(count => count.Serial!, StringComparer.Ordinal)
                .Where(serial => serial.Sum(count => count.Delta) > 0m)
                .OrderBy(serial => serial.Where(count => count.Delta > 0m).Max(count => count.CountId ?? Guid.Empty))
                .Select(serial => serial.Key)]))
            .Where(item => item.Serials.Count > 0)
            .ToDictionary(item => item.Key, item => item.Serials);
    }

    /// <summary>Las series de cada parte del reparto, en su orden. Una parte de una clave sin series recibe una lista vacía; una clave con
    /// series que no alcanzan para sus partes es un descuadre del llamador (cada conteo con serie mueve exactamente una unidad).</summary>
    public static IReadOnlyList<IReadOnlyList<string>> Assign(
        IReadOnlyList<ReceiptAllocation> allocations, IReadOnlyDictionary<ReceiptCountKey, IReadOnlyList<string>> net)
    {
        ArgumentNullException.ThrowIfNull(allocations);
        ArgumentNullException.ThrowIfNull(net);
        var taken = new Dictionary<ReceiptCountKey, int>();
        var result = new IReadOnlyList<string>[allocations.Count];
        for (var index = 0; index < allocations.Count; index++)
        {
            var allocation = allocations[index];
            var key = KeyOf(allocation);
            if (!net.TryGetValue(key, out var serials))
            {
                result[index] = [];
                continue;
            }

            var from = taken.GetValueOrDefault(key);
            var count = (int)allocation.Quantity;
            if (count != allocation.Quantity || from + count > serials.Count)
            {
                throw new InvalidOperationException($"The serials of variant '{allocation.VariantId}' do not cover the allocated quantity.");
            }

            result[index] = [.. serials.Skip(from).Take(count)];
            taken[key] = from + count;
        }

        return result;
    }

    private static ReceiptCountKey KeyOf(ReceiptAllocation allocation) =>
        new(
            allocation.VariantId,
            allocation.SourceLineId,
            allocation.LotCode,
            allocation.ExpiresOn,
            allocation.Condition,
            allocation.Kind == ReceiptAllocationKind.LotMissing,
            allocation.HandlingUnitId);
}
