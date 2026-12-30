using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.Infrastructure.Messaging;

/// <summary>
/// Mayorista fase 3: el payload es contrato de Quotations (<c>QuotationLifecycleEventPublisher</c>) y se lee por nombre
/// (camelCase), como <c>QuotationEventPayloads</c> de Pipeline. Un payload roto es determinista: reintentarlo no lo arregla, así
/// que se lee como inválido y el procesador lo marca sin efecto. <c>sourcePurchaseOrderLineId</c> nulo es una línea que el
/// mayorista agregó.
/// </summary>
internal static class WholesaleOrderEventPayloads
{
    public static bool TryReadApproved(string json, [NotNullWhen(true)] out WholesaleApproval? approval)
    {
        approval = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var currency = root.GetProperty("currency").GetString();
            var linesElement = root.GetProperty("lines");
            if (string.IsNullOrWhiteSpace(currency) || linesElement.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var lines = new List<WholesaleApprovedLine>();
            foreach (var line in linesElement.EnumerateArray())
            {
                lines.Add(new WholesaleApprovedLine(
                    OptionalGuid(line, "sourcePurchaseOrderLineId"),
                    line.GetProperty("variantId").GetGuid(),
                    line.GetProperty("code").GetString() ?? string.Empty,
                    line.GetProperty("name").GetString() ?? string.Empty,
                    line.GetProperty("quantity").GetDecimal(),
                    line.GetProperty("unitPrice").GetDecimal(),
                    line.GetProperty("taxPercentage").GetDecimal(),
                    OptionalString(line, "changeReason")));
            }

            approval = new WholesaleApproval(
                root.GetProperty("tenantId").GetGuid(),
                root.GetProperty("orderId").GetGuid(),
                root.GetProperty("buyerTenantId").GetGuid(),
                root.GetProperty("purchaseOrderId").GetGuid(),
                lines,
                currency,
                ReadTotalsPhoto(root),
                ReadRemovedReasons(root));
            return true;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    public static bool TryReadCancelled(string json, [NotNullWhen(true)] out WholesaleCancellation? cancellation)
    {
        cancellation = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            cancellation = new WholesaleCancellation(
                root.GetProperty("tenantId").GetGuid(),
                root.GetProperty("orderId").GetGuid(),
                root.GetProperty("buyerTenantId").GetGuid(),
                root.GetProperty("purchaseOrderId").GetGuid());
            return true;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    private static Guid? OptionalGuid(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetGuid() : null;

    private static string? OptionalString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // Tarjeta 941: los motivos de las quitadas. Un evento publicado antes del cambio no los trae, y lo de tipo equivocado se
    // lee como ausente: nunca deja la orden sin confirmar.
    private static Dictionary<Guid, string> ReadRemovedReasons(JsonElement root)
    {
        var reasons = new Dictionary<Guid, string>();
        if (!root.TryGetProperty("removedLines", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return reasons;
        }

        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object
                && item.TryGetProperty("sourcePurchaseOrderLineId", out var id)
                && id.ValueKind == JsonValueKind.String
                && id.TryGetGuid(out var lineId)
                && OptionalString(item, "changeReason") is { } reason)
            {
                reasons[lineId] = reason;
            }
        }

        return reasons;
    }

    // Spec 2026-12-17 rama 1 (R1/R6): la foto de los totales (envío, excedente de IVA, retenciones y desglose). Un evento
    // publicado antes del cambio no trae esos campos: la foto queda en cero. Un campo con tipo equivocado se lee como
    // ausente, como los opcionales.
    private static WholesalerApprovalHeader ReadTotalsPhoto(JsonElement root)
    {
        var withholdings = new List<WholesalerWithholding>();
        if (root.TryGetProperty("withholdings", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                withholdings.Add(new WholesalerWithholding(
                    item.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
                        ? name.GetString() ?? string.Empty
                        : string.Empty,
                    OptionalDecimal(item, "ratePercent"),
                    OptionalDecimal(item, "base"),
                    OptionalDecimal(item, "amount")));
            }
        }

        return new WholesalerApprovalHeader(
            OptionalDecimal(root, "freightSubtotal"),
            OptionalDecimal(root, "freightTaxAmount"),
            root.TryGetProperty("vatSurplus", out var surplus) && surplus.ValueKind == JsonValueKind.True,
            OptionalDecimal(root, "retentionAmount"),
            withholdings);
    }

    private static decimal OptionalDecimal(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDecimal() : 0m;
}
