using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Modules.Purchases.Application;

namespace Modules.Purchases.Infrastructure.Messaging;

/// <summary>
/// <c>wms.inbound.closed.v1</c> (spec T3a §5.5): el payload es el <c>InboundClosedEvent</c> del WMS, que Compras lee por nombre
/// (camelCase) sin referenciar su assembly. Sólo toma lo que necesita: el resto (<c>warehouseId</c>, <c>lines</c>…) se ignora. Un
/// payload roto es determinista: se lee como inválido y el procesador lo marca sin efecto.
/// </summary>
internal static class WmsInboundEventPayloads
{
    public static bool TryReadClosed(string json, [NotNullWhen(true)] out WmsInboundClosed? closed)
    {
        closed = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            closed = new WmsInboundClosed(
                root.GetProperty("tenantId").GetGuid(),
                root.GetProperty("inboundDocumentId").GetGuid(),
                root.GetProperty("purchaseOrderId").GetGuid(),
                root.GetProperty("closedBy").GetGuid(),
                root.GetProperty("closedAt").GetDateTimeOffset());
            return true;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }
}
