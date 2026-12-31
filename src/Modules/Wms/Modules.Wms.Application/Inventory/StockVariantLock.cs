namespace Modules.Wms.Application;

/// <summary>
/// El candado de un <b>producto de la empresa</b> (tarjeta 991). La entrada de un no esperado de un conteo por RFID vale mientras el
/// producto siga ausente de la estantería, y una fila que no existe no se puede bloquear.
/// <para><b>Compartido</b> lo toma todo el que mueve o bloquea saldos, en los dos únicos sitios por donde pasan:
/// <c>InventoryLedger.PostAsync</c> y <c>IStockReadQueries.LockBalancesAsync</c>. <b>Exclusivo</b> sólo quien contabiliza esa entrada
/// (<c>CountVarianceFreshness.LockBalancesAsync</c>), a lo sumo uno por transacción. Dos compartidos no se esperan.</para>
/// <para>Excepción: <c>WmsEmptyBalancePruner</c> borra filas de saldo en cero sin este candado. Es seguro porque las toma con
/// <c>SKIP LOCKED</c>: no espera ningún candado, así que no puede cerrar un ciclo, y no mueve mercancía.</para>
/// <para>Orden completo de candados (cada camino toma un subconjunto, siempre en este orden): operario (<c>task-member</c>) → documento
/// (<c>inventory-document</c>, o el del ajuste, que no espera) → <c>rfid-count</c> de la estantería → fila de la tarea y sus
/// dependientes por id → <c>count-key</c> en orden de <c>StockKeyComparer</c> y las filas de los <c>Count</c> abiertos por id →
/// numeraciones → placas por id y series por id → <b><c>stock-variant</c></b> en orden ordinal → saldos en orden de
/// <c>StockKeyComparer</c> y las reservas llevadas → cola de cambios de saldo, al guardar.</para>
/// </summary>
public static class StockVariantLock
{
    public static string KeyFor(Guid tenantId, Guid variantId) => $"stock-variant:{tenantId:N}:{variantId:N}";

    /// <summary>Las claves de esas variantes, sin repetir y en orden ordinal: el orden en que se toman.</summary>
    public static IReadOnlyList<string> KeysFor(Guid tenantId, IEnumerable<Guid> variantIds) =>
        [.. variantIds.Distinct().Select(variantId => KeyFor(tenantId, variantId)).Order(StringComparer.Ordinal)];
}
