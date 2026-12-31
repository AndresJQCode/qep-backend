namespace Modules.Wms.Application;

/// <summary>
/// La clave del candado de los conteos por RFID de una estantería, con <c>IWmsUnitOfWork.LockAsync</c>. Pone en fila dos envíos de la
/// misma: el segundo lee después de que el primero confirmó y reutiliza su ajuste y sus <c>Count</c>. El envío toma éste → el
/// <c>count-key</c> sólo de las claves a las que va a crear un <c>Count</c> (orden de <c>StockKeyComparer</c>) → las filas de los
/// <c>Count</c> abiertos que reutiliza o encuentra (por id) → <c>adj-seq</c> → <c>incident-seq</c> → <c>task-seq</c>; nunca saldos.
/// El orden completo de candados de Wms está en <see cref="StockVariantLock"/>.
/// </summary>
public static class RfidCountLock
{
    public static string KeyFor(Guid tenantId, Guid rackId) => $"rfid-count:{tenantId:N}:{rackId:N}";
}
