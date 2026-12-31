namespace Modules.Wms.Application;

/// <summary>
/// La clave del candado de las etiquetas RFID de una empresa, con <c>IWmsUnitOfWork.LockAsync</c>. Uno por tenant y no por EPC: cada
/// petición toma un solo candado antes de leer, así que dos lotes solapados no se traban entre sí y el segundo ve lo que guardó el
/// primero en vez de chocar con el índice único.
/// </summary>
public static class RfidTagLock
{
    public static string KeyFor(Guid tenantId) => $"rfid-tags:{tenantId:N}";
}
