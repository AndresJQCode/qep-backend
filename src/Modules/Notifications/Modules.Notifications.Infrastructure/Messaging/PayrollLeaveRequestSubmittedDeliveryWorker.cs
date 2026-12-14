using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;
using Modules.Notifications.Infrastructure.Persistence;

namespace Modules.Notifications.Infrastructure.Messaging;

// Consume `payroll.leave-request.submitted.v1` (spec Payroll 2026-12-14): a quien aprueba solicitudes (el productor ya eligió al
// destinatario y escribe un mensaje por aprobador) le avisa que llegó una, con el nombre del empleado, las fechas y el enlace a la
// solicitud. El nombre del evento va literal: Notifications no referencia Payroll (precedente WholesaleEmailChangedDeliveryWorker). El
// reclamo, el lote y la cancelación son de OutboxDeliveryWorker.
internal sealed class PayrollLeaveRequestSubmittedDeliveryWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<NotificationsOptions> options,
    ILogger<PayrollLeaveRequestSubmittedDeliveryWorker> logger)
    : OutboxDeliveryWorker(scopeFactory, logger)
{
    protected override string Consumer => "notifications.payroll-leave-request-submitted-email";

    protected override string EventName => "payroll.leave-request.submitted.v1";

    protected override string TemplateRef => PayrollLeaveRequestSubmittedEmailTemplate.TemplateRef;

    protected override async Task<Notification> DeliverAsync(
        OutboxRecord record, DeliveryContext context, CancellationToken stoppingToken)
    {
        var request = ParsePayload(record.PayloadJson);
        var (notification, email) = await ResolveRecipientAsync(
            context, request.TenantId, request.SubjectId, TemplateRef, stoppingToken);
        if (email is null)
        {
            return notification;
        }

        // Las fechas salen con el patrón del tenant. Un tenant que no resuelve falla acá, fuera del envío: el reclamo queda vivo y se
        // reintenta, en vez de mandar un formato que el tenant no configuró.
        var format = await ResolveEmailFormatAsync(context, request.TenantId, stoppingToken);
        var link = AccountLinks.PayrollLeaveRequest(options.Value.AppBaseUrl, request.RequestId);
        string recipient = email;
        await SendAsync(
            context,
            notification,
            () => PayrollLeaveRequestSubmittedEmailTemplate.Render(
                recipient, request.EmployeeName, request.StartDate, request.EndDate, link, format, request.CompensatedDays),
            stoppingToken);
        return notification;
    }

    private static SubmittedPayload ParsePayload(string payloadJson)
    {
        using var document = JsonDocument.Parse(payloadJson);
        var root = document.RootElement;
        return new SubmittedPayload(
            root.GetProperty("tenantId").GetGuid(),
            root.GetProperty("subjectId").GetGuid(),
            root.GetProperty("requestId").GetGuid(),
            root.GetProperty("employeeName").GetString() ?? string.Empty,
            DateOnly.ParseExact(root.GetProperty("startDate").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateOnly.ParseExact(root.GetProperty("endDate").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture),
            // A message written before the key existed has none: it is a request with dates.
            root.TryGetProperty("compensatedDays", out var days) && days.ValueKind == JsonValueKind.Number ? days.GetDecimal() : null);
    }

    private sealed record SubmittedPayload(
        Guid TenantId, Guid SubjectId, Guid RequestId, string EmployeeName, DateOnly StartDate, DateOnly EndDate, decimal? CompensatedDays);
}
