namespace Modules.Wms.Application;

/// <summary>
/// La clave del candado del origen de un documento de entrada (<c>inbound-source:{tipo}:{id}</c>), con <c>IWmsUnitOfWork.LockAsync</c>
/// y el espacio de nombres <c>AdvisoryLockNamespaces.Wms</c>. La toma quien abre el documento (<c>OpenInboundDocumentHandler</c>) y,
/// desde la tarjeta 619, Compras al separar productos (<c>PurchasesStartedReceptions</c> de Bootstrapper): sin el mismo texto en los
/// dos lados, el WMS podría copiar la variante vieja de la orden mientras Compras la cambia. Un solo lugar para que no se desvíen.
/// </summary>
public static class InboundSourceLock
{
    public static string KeyFor(string sourceType, Guid sourceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceType);
        return $"inbound-source:{sourceType}:{sourceId:N}";
    }
}
