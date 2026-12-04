using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

/// <summary>
/// El saldo que ve un conteo ciego de <c>key</c>: el de cada estado que <see cref="BlindCount.StatusesCountedWith"/> cuenta junto con el suyo, en la
/// misma ubicación, variante, lote y dueño. Lo leen el conteo al cerrarse (<see cref="CountVerificationHook"/>) y la frescura del ajuste
/// (<see cref="CountVarianceFreshness"/>): si una sumara estados distintos de la otra, todo ajuste del muelle saldría viejo.
/// </summary>
public static class BlindCountOnHand
{
    /// <summary>Las claves que cuenta un conteo de <paramref name="key"/>, empezando por la suya.</summary>
    public static IReadOnlyList<StockKey> KeysOf(StockKey key) =>
        [.. BlindCount.StatusesCountedWith(key.Status).Select(status => key with { Status = status })];

    public static async Task<IReadOnlyDictionary<StockStatus, decimal>> ReadAsync(
        IStockReadQueries stock, Guid tenantId, StockKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stock);
        var onHand = new Dictionary<StockStatus, decimal>();
        foreach (var counted in KeysOf(key))
        {
            onHand[counted.Status] = await stock.FindOnHandAsync(tenantId, counted, cancellationToken);
        }

        return onHand;
    }
}
