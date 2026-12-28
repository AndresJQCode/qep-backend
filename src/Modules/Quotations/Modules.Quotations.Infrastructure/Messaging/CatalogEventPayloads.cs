using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Modules.Quotations.Infrastructure.Messaging;

/// <summary>
/// <c>catalog.pricing.changed.v1</c> (spec 903 §3.1): Quotations lo lee por nombre (camelCase) sin referenciar el assembly de Catalog.
/// Sólo trae ids: precios y tasas se releen del catálogo. Un payload roto es determinista: se lee como inválido y el procesador lo marca
/// sin efecto.
/// </summary>
internal static class CatalogEventPayloads
{
    public static bool TryReadPricingChanged(string json, [NotNullWhen(true)] out CatalogPricingChanged? changed)
    {
        changed = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var variants = root.GetProperty("variantIds");
            changed = new CatalogPricingChanged(
                root.GetProperty("tenantId").GetGuid(),
                variants.ValueKind == JsonValueKind.Null
                    ? null
                    : variants.EnumerateArray().Select(id => id.GetGuid()).ToArray());
            return true;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }
}

/// <summary>Lo que Quotations lee de <c>catalog.pricing.changed.v1</c>.</summary>
/// <param name="VariantIds"><c>null</c>: cualquier línea del tenant.</param>
internal sealed record CatalogPricingChanged(Guid TenantId, IReadOnlyList<Guid>? VariantIds);
