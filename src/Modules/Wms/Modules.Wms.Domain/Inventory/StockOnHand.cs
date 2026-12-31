namespace Modules.Wms.Domain.Inventory;

/// <summary>Una clave de saldo y lo que hay físicamente en ella (<c>on_hand</c>, con lo reservado).</summary>
public sealed record StockOnHand(StockKey Key, decimal OnHand);
