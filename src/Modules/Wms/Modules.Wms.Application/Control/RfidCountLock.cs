namespace Modules.Wms.Application;

/// <summary>
/// La clave del candado de los conteos por RFID de una estantería, con <c>IWmsUnitOfWork.LockAsync</c>. Pone en fila dos envíos de la
/// misma: el segundo lee después de que el primero confirmó y reutiliza su ajuste. Va antes de <c>adj-seq</c> e <c>incident-seq</c>.
/// </summary>
public static class RfidCountLock
{
    public static string KeyFor(Guid tenantId, Guid rackId) => $"rfid-count:{tenantId:N}:{rackId:N}";
}
