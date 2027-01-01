using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Domain.Control;

/// <summary>Una clave de saldo y cuándo se creó su último <c>Count</c>, en cualquier estado: con eso un conteo por RFID decide a cuáles
/// pedirles conteo primero (<see cref="RfidCountRules.NextToCount"/>).</summary>
public sealed record AskedCount(StockKey Key, DateTimeOffset LastAskedAt);
