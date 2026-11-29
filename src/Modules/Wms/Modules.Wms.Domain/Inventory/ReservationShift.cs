namespace Modules.Wms.Domain.Inventory;

/// <summary>
/// Un cambio de lo apartado sin mover mercancía (T5 D-11): <c>reserved + Quantity</c> en esa clave. Positivo aparta (la asignación),
/// negativo libera. El ledger lo escribe con el freno <c>on_hand &gt;= reserved + Quantity</c> y <c>reserved + Quantity &gt;= 0</c>,
/// en la misma pasada ordenada por <see cref="StockKeyComparer"/> que los movimientos.
/// </summary>
public sealed record ReservationShift
{
    public ReservationShift(StockKey key, decimal quantity)
    {
        if (quantity == 0m)
        {
            throw new WmsDomainException(WmsErrorCodes.MovementQuantityInvalid, "El cambio de lo apartado no puede ser cero.");
        }

        // Lo apartado sólo vive sobre stock disponible: es el que las vistas y el pick leen.
        if (key.Status != StockStatus.Available)
        {
            throw new WmsDomainException(WmsErrorCodes.StockStatusInvalid, "Sólo se aparta stock en estado Available.");
        }

        Key = key;
        Quantity = quantity;
    }

    public StockKey Key { get; }

    /// <summary>Con signo: lo que se suma a <c>reserved</c>.</summary>
    public decimal Quantity { get; }
}
