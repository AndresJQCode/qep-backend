using System.Globalization;
using System.Text.Json;
using Modules.Notifications.Domain;

namespace Modules.Notifications.Application;

/// <summary>
/// Spec 2026-11-22 §8.5: stored entry to DTO. The stored <c>data</c> holds ids and immutable values; the names are looked up here, so a
/// renamed member shows updated, and every key of the kind is always present with <c>null</c> explicit (the screen never tests for a
/// missing key). An export link past its <c>expiresAt</c> is not served (D-12).
/// </summary>
internal static class InAppNotificationMapper
{
    private static readonly JsonElement Null = JsonSerializer.SerializeToElement<string?>(null);

    public static async Task<IReadOnlyList<InAppNotificationDto>> ToDtosAsync(
        IReadOnlyList<InAppNotification> entries,
        Guid tenantId,
        IInAppNotificationNames names,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var stored = entries.Select(entry => ParseObject(entry.DataJson)).ToList();

        var actorIds = new HashSet<Guid>();
        var conversationIds = new HashSet<Guid>();
        var supplierIds = new HashSet<Guid>();
        for (var index = 0; index < entries.Count; index++)
        {
            if (IsTaskAssigned(entries[index].Kind))
            {
                if (GuidOf(stored[index], "actorMemberId") is { } assigner)
                {
                    actorIds.Add(assigner);
                }

                continue;
            }

            if (entries[index].Kind == InAppNotificationKind.WholesaleOrderApproved)
            {
                if (GuidOf(stored[index], "supplierId") is { } supplier)
                {
                    supplierIds.Add(supplier);
                }

                continue;
            }

            if (entries[index].Kind != InAppNotificationKind.ConversationAssigned)
            {
                continue;
            }

            if (IsTransferred(stored[index]) && GuidOf(stored[index], "actorMemberId") is { } actor)
            {
                actorIds.Add(actor);
            }

            if (GuidOf(stored[index], "conversationId") is { } conversation)
            {
                conversationIds.Add(conversation);
            }
        }

        var actorNames = actorIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await names.MemberNamesAsync(tenantId, actorIds, cancellationToken);
        var contactNames = conversationIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await names.ConversationContactNamesAsync(tenantId, conversationIds, cancellationToken);
        var supplierNames = supplierIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await names.SupplierNamesAsync(tenantId, supplierIds, cancellationToken);

        var dtos = new List<InAppNotificationDto>(entries.Count);
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            dtos.Add(new InAppNotificationDto(
                entry.Id,
                entry.Kind.ToString(),
                entry.CreatedAt,
                entry.ReadAt,
                entry.ResolvedAt,
                DataOf(entry.Kind, stored[index], actorNames, contactNames, supplierNames, now)));
        }

        return dtos;
    }

    private static JsonElement DataOf(
        InAppNotificationKind kind,
        JsonElement stored,
        IReadOnlyDictionary<Guid, string> actorNames,
        IReadOnlyDictionary<Guid, string> contactNames,
        IReadOnlyDictionary<Guid, string> supplierNames,
        DateTimeOffset now)
    {
        var data = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var key in KeysOf(kind))
        {
            data[key] = stored.TryGetProperty(key, out var value) ? value : Null;
        }

        switch (kind)
        {
            case InAppNotificationKind.ConversationAssigned:
                // The actor is named only for a transfer; a heritage or a handoff was done by the system or an assistant.
                data["actorName"] = IsTransferred(stored) && GuidOf(stored, "actorMemberId") is { } actor && actorNames.TryGetValue(actor, out var actorName)
                    ? JsonSerializer.SerializeToElement(actorName)
                    : Null;
                data["contactName"] = GuidOf(stored, "conversationId") is { } conversation && contactNames.TryGetValue(conversation, out var contact)
                    ? JsonSerializer.SerializeToElement(contact)
                    : Null;
                break;
            case InAppNotificationKind.SupportTaskAssigned or InAppNotificationKind.SupportTicketAssigned:
                // Names are never stored; a member who is gone simply has no name.
                data["actorName"] = GuidOf(stored, "actorMemberId") is { } assigner && actorNames.TryGetValue(assigner, out var assignerName)
                    ? JsonSerializer.SerializeToElement(assignerName)
                    : Null;
                break;
            case InAppNotificationKind.WholesaleOrderApproved:
                data["supplierName"] = GuidOf(stored, "supplierId") is { } supplier && supplierNames.TryGetValue(supplier, out var supplierName)
                    ? JsonSerializer.SerializeToElement(supplierName)
                    : Null;
                break;
            case InAppNotificationKind.ExportReady when !IsStillValid(stored, now):
                data["downloadUrl"] = Null;
                break;
        }

        return JsonSerializer.SerializeToElement(data);
    }

    // The keys of each kind, by name: they are the contract with the screen (spec §8.5).
    private static string[] KeysOf(InAppNotificationKind kind) => kind switch
    {
        InAppNotificationKind.ConversationAssigned => ["conversationId", "reason"],
        InAppNotificationKind.ExportReady => ["exportKind", "fileName", "rowCount", "expiresAt", "downloadUrl", "fileId"],
        InAppNotificationKind.ExportFailed => ["exportKind"],
        InAppNotificationKind.SupportCustomerReplied => ["ticketId", "ticketNumber"],
        InAppNotificationKind.SupportTicketUnassigned => ["ticketId", "ticketNumber", "thresholdHours"],
        InAppNotificationKind.WholesaleOrderPendingApproval => ["orderId", "orderNumber", "resolution"],
        // supplierName lo pone DataOf; el supplierId guardado no se sirve.
        InAppNotificationKind.WholesaleOrderApproved => ["purchaseOrderId", "purchaseOrderNumber", "withChanges"],
        InAppNotificationKind.ServiceChargesOverdue => ["overdueCount", "runDate"],
        InAppNotificationKind.ServicePriceReviewsDue => ["dueCount", "heldCount", "runDate"],
        InAppNotificationKind.SupportTaskAssigned or InAppNotificationKind.SupportTicketAssigned => ["ticketId", "ticketNumber", "resolution"],
        InAppNotificationKind.HrMedicalExamsDue => ["pendingCount", "runDate"],
        InAppNotificationKind.HrExitExamRequired => ["employeeId", "employeeName", "dueDate"],
        InAppNotificationKind.HrBirthdays => ["runDate", "today", "todayTotal", "upcoming", "upcomingTotal", "upcomingDate"],
        InAppNotificationKind.WmsInventoryEventStopped => ["stopId", "documentType", "documentId"],
        // El número es inmutable y quien ve la campana ya puede leer la tarea por HTTP; cantidades, productos y ubicaciones no viajan.
        InAppNotificationKind.WmsTaskAssigned or InAppNotificationKind.WmsTaskUnassigned or InAppNotificationKind.WmsTaskUrgent =>
            ["taskId", "taskNumber", "warehouseId"],
        // Nunca el tipo de la solicitud, sus notas ni su archivo: la campana sólo dice qué pasó y cuándo es.
        // compensatedDays sólo viaja en una compensada en dinero (no tiene fechas propias: la campana nombra sus días); nulo en el resto.
        InAppNotificationKind.PayrollLeaveRequestSubmitted =>
            ["requestId", "employeeId", "employeeName", "startDate", "endDate", "compensatedDays"],
        InAppNotificationKind.PayrollLeaveRequestApproved or InAppNotificationKind.PayrollLeaveRequestAnnulled =>
            ["requestId", "startDate", "endDate", "compensatedDays"],
        InAppNotificationKind.PayrollLeaveRequestRejected =>
            ["requestId", "startDate", "endDate", "rejectionReason", "compensatedDays"],
        // Sólo el nombre del proyecto y quién pasó el alcance a precio: nunca costos ni líneas del alcance.
        InAppNotificationKind.ProjectQuotationScopeSubmitted =>
            ["name", "quotationId", "quotationNumber", "submittedByMemberId"],
        // Sin el texto del cliente: la pantalla lo lee en la cotización, donde además sabe si sigue vigente.
        InAppNotificationKind.ProjectQuotationClientResponded => ["answer", "name", "quotationId", "quotationNumber"],
        // Sin montos ni el enlace: la pantalla lee la cotización para saber cómo va.
        InAppNotificationKind.ProjectQuotationAwaitingReply => ["name", "quotationId", "quotationNumber", "sentAt"],
        InAppNotificationKind.ProjectQuotationExpiring => ["name", "quotationId", "quotationNumber", "validUntil"],
        // Sin título de la historia ni nombre del proyecto: la campana no guarda nombres (contrato).
        InAppNotificationKind.ProjectTimerRunningLong => ["projectId", "storyId", "storyKey", "startedAt"],
        // Los nombres se guardan (el proyecto no se renombra y el hito sale de lo congelado al aprobar) y no hay montos: el permiso
        // se revisa al crear el aviso y no al leerlo, así que una cifra seguiría visible para quien pierda el permiso.
        InAppNotificationKind.ProjectMilestoneDue =>
            ["projectId", "projectName", "milestoneId", "milestoneName", "chargeId", "dueOn"],
        // Tampoco hay montos: el borrador se recalcula en cada lectura y el permiso se revisa al crear el aviso.
        InAppNotificationKind.ProjectCutReady => ["projectId", "projectName", "chargeId", "cutOn"],
        // Las cifras son las del momento del aviso, en minutos; nunca dinero.
        InAppNotificationKind.ProjectHoursAtRisk or InAppNotificationKind.ProjectHoursOver =>
            ["projectId", "projectName", "loggedMinutes", "estimatedMinutes"],
        // Sin dinero: sólo de qué proyecto es y el último día del plazo. El nombre se guarda porque un proyecto cerrado no se renombra.
        InAppNotificationKind.ProjectSupportEnding => ["projectId", "projectName", "endsOn"],
        _ => [],
    };

    // A link whose expiry is missing or unreadable is not served either: better a «venció» than a dead link.
    private static bool IsStillValid(JsonElement stored, DateTimeOffset now) =>
        stored.TryGetProperty("expiresAt", out var expiresAt)
        && expiresAt.ValueKind == JsonValueKind.String
        && DateTimeOffset.TryParse(expiresAt.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
        && at > now;

    private static bool IsTaskAssigned(InAppNotificationKind kind) =>
        kind is InAppNotificationKind.SupportTaskAssigned or InAppNotificationKind.SupportTicketAssigned;

    private static bool IsTransferred(JsonElement stored) =>
        stored.TryGetProperty("reason", out var reason) && reason.ValueKind == JsonValueKind.String && reason.GetString() == "Transferred";

    private static Guid? GuidOf(JsonElement stored, string key) =>
        stored.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id) ? id : null;

    private static JsonElement ParseObject(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : JsonSerializer.SerializeToElement(new { });
    }
}
