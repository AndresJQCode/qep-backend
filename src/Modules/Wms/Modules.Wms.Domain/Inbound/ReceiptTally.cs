namespace Modules.Wms.Domain.Inbound;

/// <summary>La suma de deltas por clave de un conteo (spec T3a §5.3): dos operarios que cuentan la misma clave suman.</summary>
public static class ReceiptTally
{
    public static IReadOnlyDictionary<ReceiptCountKey, decimal> Sum(IEnumerable<CountedQuantity> counts)
    {
        ArgumentNullException.ThrowIfNull(counts);
        var sums = new Dictionary<ReceiptCountKey, decimal>();
        foreach (var count in counts)
        {
            sums[count.Key] = sums.GetValueOrDefault(count.Key) + count.Delta;
        }

        return sums;
    }

    /// <summary>Una corrección que dejaría la suma de su clave bajo cero se rechaza. Se revisa bajo el candado de la recepción.</summary>
    public static void EnsureNotNegative(IEnumerable<CountedQuantity> existing, CountedQuantity next)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(next);
        var current = existing.Where(c => c.Key == next.Key).Sum(c => c.Delta);
        if (current + next.Delta < 0)
        {
            throw new WmsDomainException(
                WmsErrorCodes.ReceiptCountNegative, "La cantidad contada no puede quedar por debajo de cero.");
        }
    }
}
