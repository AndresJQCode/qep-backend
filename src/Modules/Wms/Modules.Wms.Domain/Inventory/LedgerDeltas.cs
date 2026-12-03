namespace Modules.Wms.Domain.Inventory;

/// <summary>Lo que un lote le hace a una clave: cuánto cambia <c>on_hand</c> y cuánto <c>reserved</c>.</summary>
public readonly record struct LedgerKeyDelta(StockKey Key, decimal OnHand, decimal Reserved);

public static class LedgerDeltas
{
    /// <summary>
    /// El neto por clave con lo apartado (T5 D-11): además del neto de <c>on_hand</c>, una entrada que lleva una asignación baja
    /// <c>reserved</c> en el origen y lo sube en el destino, y un <see cref="ReservationShift"/> lo cambia sin mover nada. Una clave
    /// sólo queda fuera si ni <c>on_hand</c> ni <c>reserved</c> cambian. Mismo orden de bloqueo que <see cref="Net"/>.
    /// </summary>
    public static IReadOnlyList<LedgerKeyDelta> NetWithReservations(
        IReadOnlyList<LedgerEntry> entries, IReadOnlyList<ReservationShift> shifts)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(shifts);

        var totals = new Dictionary<StockKey, (decimal OnHand, decimal Reserved)>();

        void Add(StockKey key, decimal onHand, decimal reserved)
        {
            var current = totals.GetValueOrDefault(key);
            totals[key] = (current.OnHand + onHand, current.Reserved + reserved);
        }

        foreach (var entry in entries)
        {
            var carried = entry.CarriesReservation is null ? 0m : entry.Quantity;
            Add(entry.From, -entry.Quantity, -carried);
            Add(entry.To, entry.Quantity, carried);
        }

        foreach (var shift in shifts)
        {
            Add(shift.Key, 0m, shift.Quantity);
        }

        return totals
            .Where(pair => pair.Value.OnHand != 0m || pair.Value.Reserved != 0m)
            .OrderBy(pair => pair.Key, StockKeyComparer.Instance)
            .Select(pair => new LedgerKeyDelta(pair.Key, pair.Value.OnHand, pair.Value.Reserved))
            .ToArray();
    }

    /// <summary>
    /// El neto por clave de un lote: <c>-cantidad</c> al origen y <c>+cantidad</c> al destino. Una clave que es destino de una
    /// entrada y origen de otra se escribe una sola vez; las de neto cero se omiten (no hay nada que bloquear ni escribir). Sale en
    /// el orden de <see cref="StockKeyComparer"/>, que es el orden de bloqueo.
    /// </summary>
    public static IReadOnlyList<(StockKey Key, decimal Delta)> Net(IReadOnlyList<LedgerEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var totals = new Dictionary<StockKey, decimal>();
        foreach (var entry in entries)
        {
            totals[entry.From] = totals.GetValueOrDefault(entry.From) - entry.Quantity;
            totals[entry.To] = totals.GetValueOrDefault(entry.To) + entry.Quantity;
        }

        return totals
            .Where(pair => pair.Value != 0m)
            .OrderBy(pair => pair.Key, StockKeyComparer.Instance)
            .Select(pair => (pair.Key, pair.Value))
            .ToArray();
    }
}
