using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Modules.Quotations.Infrastructure.Messaging;

/// <summary>
/// <c>customers.customer.tax-data-changed.v1</c> (spec 901 §3.1): Quotations lo lee por nombre (camelCase) sin referenciar el assembly de
/// Customers. Sólo trae ids: los valores se releen del cliente. Un payload roto es determinista: se lee como inválido y el procesador lo
/// marca sin efecto.
/// </summary>
internal static class CustomerEventPayloads
{
    public static bool TryReadTaxDataChanged(string json, [NotNullWhen(true)] out CustomerTaxDataChanged? changed)
    {
        changed = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            changed = new CustomerTaxDataChanged(
                root.GetProperty("tenantId").GetGuid(), root.GetProperty("customerId").GetGuid());
            return true;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }
}

/// <summary>Lo que Quotations lee de <c>customers.customer.tax-data-changed.v1</c>.</summary>
internal sealed record CustomerTaxDataChanged(Guid TenantId, Guid CustomerId);
