using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;
using Modules.Notifications.Infrastructure.Persistence;

namespace Modules.Notifications.Infrastructure.InApp;

/// <summary>
/// Spec Payroll 2026-12-14: the bell of a leave request, for the recipient the producer already chose (one message per user):
/// <list type="bullet">
/// <item><c>payroll.leave-request.submitted.v1</c> becomes <see cref="InAppNotificationKind.PayrollLeaveRequestSubmitted"/> for an approver.</item>
/// <item><c>payroll.leave-request.reviewed.v1</c> becomes the approved, rejected or annulled kind, by its <c>outcome</c>, for the employee.</item>
/// </list>
/// The events carry the <b>user</b> (<c>subjectId</c>); an entry belongs to a <b>membership</b> (D-5), so it is translated and, without an
/// active membership, the message is processed with no entry. The key of the entry is semantic (request and outcome), never the message: a
/// republished message finds the entry already there. Only the keys the screen draws are copied, so nothing else of the payload (a type, a
/// note, a file, the user) reaches a stored row.
/// </summary>
internal sealed partial class PayrollInAppConsumer(IServiceScopeFactory scopeFactory, ILogger<PayrollInAppConsumer> logger)
    : InAppOutboxConsumer(scopeFactory, logger)
{
    private readonly ILogger<PayrollInAppConsumer> _logger = logger;

    protected override string Consumer => "notifications.in-app.payroll";

    protected override IReadOnlyCollection<string> EventNames => [PayrollLeaveRequestEvents.Submitted, PayrollLeaveRequestEvents.Reviewed];

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Outbox message {MessageId} of {Consumer}: the recipient has no active membership in the tenant, so no entry is created.")]
    private static partial void LogNoMembership(ILogger logger, Guid messageId, string consumer);

    protected override async Task<IReadOnlyList<InAppNotification>> BuildAsync(
        OutboxRecord record, InAppContext context, CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(record.PayloadJson);
        var root = document.RootElement;
        var tenantId = root.GetProperty("tenantId").GetGuid();
        var subjectId = root.GetProperty("subjectId").GetGuid();
        var requestId = root.GetProperty("requestId").GetGuid();

        var memberId = await context.Memberships.FindActiveMembershipIdAsync(subjectId, tenantId, cancellationToken);
        if (memberId is null)
        {
            LogNoMembership(_logger, record.Id, Consumer);
            return [];
        }

        var (kind, suffix, data) = record.EventName == PayrollLeaveRequestEvents.Submitted ? Submitted(root, requestId) : Reviewed(root, requestId);
        return
        [
            InAppNotification.Create(
                tenantId,
                memberId.Value,
                kind,
                resourceId: requestId,
                data,
                dedupeKey: $"payroll-leave-request:{requestId:D}:{suffix}",
                sourceMessageId: record.Id,
                createdAt: context.Clock.UtcNow),
        ];
    }

    private static (InAppNotificationKind Kind, string Suffix, string Data) Submitted(JsonElement root, Guid requestId) =>
        (InAppNotificationKind.PayrollLeaveRequestSubmitted, "submitted", JsonSerializer.Serialize(new
        {
            requestId,
            employeeId = root.GetProperty("employeeId").GetGuid(),
            employeeName = root.GetProperty("employeeName").GetString(),
            startDate = root.GetProperty("startDate").GetString(),
            endDate = root.GetProperty("endDate").GetString(),
            compensatedDays = CompensatedDays(root),
        }));

    // Only a request to be paid in money carries it (it has no dates of its own); a message without the key is one with dates.
    private static decimal? CompensatedDays(JsonElement root) =>
        root.TryGetProperty("compensatedDays", out var days) && days.ValueKind == JsonValueKind.Number ? days.GetDecimal() : null;

    private static (InAppNotificationKind Kind, string Suffix, string Data) Reviewed(JsonElement root, Guid requestId)
    {
        var startDate = root.GetProperty("startDate").GetString();
        var endDate = root.GetProperty("endDate").GetString();
        var compensatedDays = CompensatedDays(root);
        var outcome = root.GetProperty("outcome").GetString();
        if (!Enum.TryParse<PayrollLeaveRequestOutcome>(outcome, ignoreCase: false, out var parsed))
        {
            throw new InvalidOperationException($"Unknown leave request outcome '{outcome}'.");
        }

        return parsed switch
        {
            PayrollLeaveRequestOutcome.Approved => (InAppNotificationKind.PayrollLeaveRequestApproved, "approved",
                JsonSerializer.Serialize(new { requestId, startDate, endDate, compensatedDays })),
            PayrollLeaveRequestOutcome.Rejected => (InAppNotificationKind.PayrollLeaveRequestRejected, "rejected",
                JsonSerializer.Serialize(new
                {
                    requestId,
                    startDate,
                    endDate,
                    compensatedDays,
                    rejectionReason = root.TryGetProperty("rejectionReason", out var reason) && reason.ValueKind == JsonValueKind.String
                        ? reason.GetString()
                        : null,
                })),
            PayrollLeaveRequestOutcome.Annulled => (InAppNotificationKind.PayrollLeaveRequestAnnulled, "annulled",
                JsonSerializer.Serialize(new { requestId, startDate, endDate, compensatedDays })),
            _ => throw new InvalidOperationException($"Unknown leave request outcome '{outcome}'."),
        };
    }
}
