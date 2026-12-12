using System.Text.Json;

namespace Modules.Notifications.Application;

/// <summary>
/// El enlace que lleva el correo (y la entrada de la campana) de una exportación a Excel lista. Con <c>fileId</c> en el payload es el de
/// la pantalla de la SPA (<see cref="AccountLinks.ExportDownload"/>), que pide <c>download-url</c> a Storage con la sesión de quien lo
/// abre: nadie descarga sin sesión ni sin el permiso del módulo dueño. Los mensajes encolados antes de ese cambio (los de clientes,
/// productos, proveedores, saldos de WMS, cotizaciones y pedidos) traen <c>downloadUrl</c> (una URL prefirmada) y ningún <c>fileId</c>:
/// se entregan como antes, por eso el payload se lee por nombre y nunca se exige <c>fileId</c>.
/// </summary>
public static class ExportReadyLink
{
    public static string Resolve(JsonElement payload, string appBaseUrl)
    {
        if (payload.TryGetProperty("fileId", out var fileId)
            && fileId.ValueKind is JsonValueKind.String
            && fileId.TryGetGuid(out var id)
            && payload.TryGetProperty("tenantId", out var tenant)
            && tenant.TryGetGuid(out var tenantId))
        {
            return AccountLinks.ExportDownload(appBaseUrl, tenantId, id);
        }

        return payload.TryGetProperty("downloadUrl", out var url) && url.ValueKind is JsonValueKind.String
            ? url.GetString() ?? string.Empty
            : string.Empty;
    }
}
