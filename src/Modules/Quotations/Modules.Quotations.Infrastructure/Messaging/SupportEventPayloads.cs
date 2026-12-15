using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Modules.Quotations.Infrastructure.Messaging;

/// <summary>
/// <c>support.ticket.assignee-released.v1</c> (task-notices spec 2026-11-22 §5.2): Quotations lo lee por nombre (camelCase) sin referenciar
/// el assembly de Soporte. Sólo toma lo que necesita (<c>tenantId</c>, <c>ticketId</c>, <c>reason</c>, <c>isInternal</c>); el resto
/// (<c>ticketNumber</c>, <c>formerAssigneeMemberId</c>) se ignora, y el nuevo responsable no viaja: se relee en Soporte. Un payload roto
/// es determinista: se lee como inválido y el procesador lo marca sin efecto.
/// </summary>
internal static class SupportEventPayloads
{
    public static bool TryReadAssigneeReleased(string json, [NotNullWhen(true)] out SupportAssigneeReleased? released)
    {
        released = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var reason = root.GetProperty("reason").GetString();
            if (string.IsNullOrWhiteSpace(reason))
            {
                return false;
            }

            released = new SupportAssigneeReleased(
                root.GetProperty("tenantId").GetGuid(),
                root.GetProperty("ticketId").GetGuid(),
                reason,
                root.GetProperty("isInternal").GetBoolean());
            return true;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }
}

/// <summary>Lo que Quotations lee de <c>support.ticket.assignee-released.v1</c>.</summary>
internal sealed record SupportAssigneeReleased(Guid TenantId, Guid TicketId, string Reason, bool IsInternal);
