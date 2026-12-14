using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;
using Modules.Notifications.Infrastructure.Persistence;

namespace Modules.Notifications.Infrastructure.Messaging;

// Consume `payroll.leave-request.reviewed.v1` (spec Payroll 2026-12-14): al empleado le avisa que su solicitud fue aprobada, rechazada
// (con el motivo del revisor) o anulada, con las fechas y el enlace a «Mis solicitudes». El nombre del evento va literal: Notifications no
// referencia Payroll. El reclamo, el lote y la cancelación son de OutboxDeliveryWorker.
internal sealed class PayrollLeaveRequestReviewedDeliveryWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<NotificationsOptions> options,
    ILogger<PayrollLeaveRequestReviewedDeliveryWorker> logger)
    : OutboxDeliveryWorker(scopeFactory, logger)
{
    protected override string Consumer => "notifications.payroll-leave-request-reviewed-email";

    protected override string EventName => "payroll.leave-request.reviewed.v1";

    protected override string TemplateRef => PayrollLeaveRequestReviewedEmailTemplate.TemplateRef;

    protected override async Task<Notification> DeliverAsync(
        OutboxRecord record, DeliveryContext context, CancellationToken stoppingToken)
    {
        var review = ParsePayload(record.PayloadJson);
        var (notification, email) = await ResolveRecipientAsync(
            context, review.TenantId, review.SubjectId, TemplateRef, stoppingToken);
        if (email is null)
        {
            return notification;
        }

        var format = await ResolveEmailFormatAsync(context, review.TenantId, stoppingToken);
        var link = AccountLinks.PayrollMyRequests(options.Value.AppBaseUrl);
        string recipient = email;
        await SendAsync(
            context,
            notification,
            () => PayrollLeaveRequestReviewedEmailTemplate.Render(
                recipient, review.Outcome, review.StartDate, review.EndDate, review.RejectionReason, link, format,
                review.CompensatedDays),
            stoppingToken);
        return notification;
    }

    private static ReviewedPayload ParsePayload(string payloadJson)
    {
        using var document = JsonDocument.Parse(payloadJson);
        var root = document.RootElement;
        var outcome = root.GetProperty("outcome").GetString();
        return new ReviewedPayload(
            root.GetProperty("tenantId").GetGuid(),
            root.GetProperty("subjectId").GetGuid(),
            Enum.TryParse<PayrollLeaveRequestOutcome>(outcome, ignoreCase: false, out var parsed)
                ? parsed
                : throw new InvalidOperationException($"Unknown leave request outcome '{outcome}'."),
            DateOnly.ParseExact(root.GetProperty("startDate").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateOnly.ParseExact(root.GetProperty("endDate").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture),
            root.TryGetProperty("rejectionReason", out var reason) && reason.ValueKind == JsonValueKind.String ? reason.GetString() : null,
            // A message written before the key existed has none: it is a request with dates.
            root.TryGetProperty("compensatedDays", out var days) && days.ValueKind == JsonValueKind.Number ? days.GetDecimal() : null);
    }

    private sealed record ReviewedPayload(
        Guid TenantId, Guid SubjectId, PayrollLeaveRequestOutcome Outcome, DateOnly StartDate, DateOnly EndDate, string? RejectionReason,
        decimal? CompensatedDays);
}
