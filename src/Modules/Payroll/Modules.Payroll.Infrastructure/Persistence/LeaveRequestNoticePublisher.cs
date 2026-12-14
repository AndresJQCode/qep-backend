using System.Globalization;
using System.Text.Json;
using Modules.Payroll.Application;

namespace Modules.Payroll.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-14: the two events of the leave requests, written to the platform outbox for the email and the bell of Notifications.
/// One message per recipient, which travels as a <b>user</b> (<c>subjectId</c>), like the export events. The payloads are camelCase
/// (the contract with the consumers, read by name) and carry only ids, a name, two dates and the outcome (plus the reason of a
/// rejection and, for a request to be paid in money, its compensated days, null otherwise): never the type, the notes or the attachment of a request, which can be health data. It does not save: the message
/// travels with the <c>SaveChangesAsync</c> of the use case, so a command that fails leaves no notice.
/// </summary>
internal sealed class LeaveRequestNoticePublisher(PayrollDbContext dbContext) : ILeaveRequestNoticePublisher
{
    public const string SubmittedEvent = "payroll.leave-request.submitted.v1";

    public const string ReviewedEvent = "payroll.leave-request.reviewed.v1";

    public void AddSubmitted(LeaveRequestSubmittedNotice notice) =>
        dbContext.Outbox.Add(new PayrollOutboxMessage
        {
            Id = Guid.CreateVersion7(),
            EventName = SubmittedEvent,
            PayloadJson = JsonSerializer.Serialize(new SubmittedPayload(
                notice.TenantId, notice.RecipientUserId, notice.RequestId, notice.EmployeeId, notice.EmployeeName,
                Format(notice.StartDate), Format(notice.EndDate), notice.CompensatedDays, notice.OccurredAt)),
            // Two guids in the compact form (32 hex) and a colon: 65 characters; correlation_id is varchar(100).
            CorrelationId = $"{notice.RequestId:N}:{notice.RecipientUserId:N}",
            OccurredAt = notice.OccurredAt,
            Attempts = 0,
        });

    public void AddReviewed(LeaveRequestReviewedNotice notice) =>
        dbContext.Outbox.Add(new PayrollOutboxMessage
        {
            Id = Guid.CreateVersion7(),
            EventName = ReviewedEvent,
            PayloadJson = JsonSerializer.Serialize(new ReviewedPayload(
                notice.TenantId, notice.RecipientUserId, notice.RequestId, notice.Outcome.ToString(),
                Format(notice.StartDate), Format(notice.EndDate), notice.RejectionReason, notice.CompensatedDays, notice.OccurredAt)),
            CorrelationId = $"{notice.RequestId:N}:{notice.Outcome}",
            OccurredAt = notice.OccurredAt,
            Attempts = 0,
        });

    private static string Format(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // camelCase names are the contract with Notifications; System.Text.Json writes a record's parameter names as they are.
    private sealed record SubmittedPayload(
        Guid tenantId, Guid subjectId, Guid requestId, Guid employeeId, string employeeName, string startDate, string endDate,
        decimal? compensatedDays, DateTimeOffset occurredAt);

    private sealed record ReviewedPayload(
        Guid tenantId, Guid subjectId, Guid requestId, string outcome, string startDate, string endDate, string? rejectionReason,
        decimal? compensatedDays, DateTimeOffset occurredAt);
}
