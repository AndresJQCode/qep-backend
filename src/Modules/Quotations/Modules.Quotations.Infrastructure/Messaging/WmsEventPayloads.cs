using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Modules.Quotations.Application;

namespace Modules.Quotations.Infrastructure.Messaging;

/// <summary>
/// <c>wms.outbound.packed.v1</c> (spec WMS T7 §5.6): el payload es el <c>OutboundPackedEvent</c> del WMS, que Quotations lee por nombre (camelCase)
/// sin referenciar su assembly. Sólo toma lo que necesita: el resto (<c>lines</c>, <c>handlingUnitCount</c>…) se ignora. Un payload roto es
/// determinista: se lee como inválido y el procesador lo marca sin efecto.
/// </summary>
internal static class WmsEventPayloads
{
    public static bool TryReadPacked(string json, [NotNullWhen(true)] out WmsOrderPacked? packed)
    {
        packed = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            packed = new WmsOrderPacked(
                root.GetProperty("tenantId").GetGuid(),
                root.GetProperty("orderId").GetGuid(),
                root.GetProperty("outboundOrderId").GetGuid(),
                root.GetProperty("packedBy").GetGuid(),
                root.GetProperty("packedAt").GetDateTimeOffset(),
                root.GetProperty("partial").GetBoolean());
            return true;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }
}
