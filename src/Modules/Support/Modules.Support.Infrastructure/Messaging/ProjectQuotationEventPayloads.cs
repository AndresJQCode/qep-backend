using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Modules.Support.Infrastructure.Messaging;

/// <summary>Lo que Soporte toma del payload de un evento de la cotización de proyecto. <paramref name="EstimationTaskId"/> es null cuando la
/// cotización no tiene tarea de estimación (el campo viene nulo o ausente).</summary>
internal sealed record ProjectQuotationEvent(Guid TenantId, Guid QuotationId, Guid? EstimationTaskId, long Version);

/// <summary>
/// Los eventos <c>quotations.project-quotation.estimation-started.v1</c>, <c>scope-submitted.v1</c> y <c>returned-to-estimation.v1</c> (spec
/// 2026-12-15): Soporte los lee por nombre (camelCase) sin referenciar el assembly de Quotations, y sólo toma lo que necesita
/// (<c>tenantId</c>, <c>quotationId</c>, <c>estimationTaskId</c>, <c>version</c>, con la que ordena los eventos de una tarea, D-17); el
/// resto (<c>occurredAt</c>, los datos que lee Notifications) se ignora. Un payload roto es determinista: se lee como inválido y el procesador lo marca sin efecto.
/// </summary>
internal static class ProjectQuotationEventPayloads
{
    public static bool TryRead(string json, [NotNullWhen(true)] out ProjectQuotationEvent? payload)
    {
        payload = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            Guid? task = root.TryGetProperty("estimationTaskId", out var value) && value.ValueKind is not JsonValueKind.Null
                ? value.GetGuid()
                : null;
            payload = new ProjectQuotationEvent(
                root.GetProperty("tenantId").GetGuid(), root.GetProperty("quotationId").GetGuid(), task, root.GetProperty("version").GetInt64());
            return true;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }
}
