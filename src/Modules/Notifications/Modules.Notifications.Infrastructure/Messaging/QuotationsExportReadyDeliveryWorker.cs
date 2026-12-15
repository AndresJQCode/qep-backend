using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;
using Modules.Notifications.Infrastructure.Persistence;

namespace Modules.Notifications.Infrastructure.Messaging;

// Consume `quotations.export-ready.v1` y le manda a quien pidió la exportación el correo con el enlace a la pantalla de la SPA que pide
// download-url con la sesión (ExportReadyLink): este módulo no conoce Storage ni firma nada. Los mensajes encolados antes del cambio
// traen la URL prefirmada y ningún fileId, y se entregan como antes. Un worker por evento, igual que clientes y productos. No es subclase
// de ExportReadyDeliveryWorker porque su plantilla necesita el tipo de export y el idioma, que la base no tiene. El reclamo, el lote y
// la cancelación son de OutboxDeliveryWorker.
internal sealed class QuotationsExportReadyDeliveryWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<NotificationsOptions> options,
    ILogger<QuotationsExportReadyDeliveryWorker> logger)
    : OutboxDeliveryWorker(scopeFactory, logger)
{
    protected override string Consumer => "notifications.quotations-export-ready-email";

    protected override string EventName => "quotations.export-ready.v1";

    protected override string TemplateRef => QuotationsExportReadyEmailTemplate.TemplateRef;

    protected override async Task<Notification> DeliverAsync(
        OutboxRecord record, DeliveryContext context, CancellationToken stoppingToken)
    {
        var export = ParsePayload(record.PayloadJson);
        var (notification, email) = await ResolveRecipientAsync(
            context, export.TenantId, export.SubjectId, TemplateRef, stoppingToken);
        if (email is null)
        {
            return notification;
        }

        // El vencimiento se muestra en la hora del tenant del export (spec 2026-09-17, punto 8b).
        var format = await ResolveEmailFormatAsync(context, export.TenantId, stoppingToken);
        var language = await ResolveLanguageAsync(context, export.TenantId, export.SubjectId, stoppingToken);
        string recipient = email;
        await SendAsync(
            context,
            notification,
            () => QuotationsExportReadyEmailTemplate.Render(
                recipient, export.Kind, export.DownloadUrl, export.FileName, export.RowCount, export.ExpiresAt,
                format, language),
            stoppingToken);
        return notification;
    }

    private ReadyPayload ParsePayload(string payloadJson)
    {
        using var document = JsonDocument.Parse(payloadJson);
        var root = document.RootElement;
        return new ReadyPayload(
            root.GetProperty("tenantId").GetGuid(),
            root.GetProperty("subjectId").GetGuid(),
            root.GetProperty("kind").GetString() ?? string.Empty,
            ExportReadyLink.Resolve(root, options.Value.AppBaseUrl),
            root.GetProperty("fileName").GetString() ?? string.Empty,
            root.GetProperty("rowCount").GetInt32(),
            root.GetProperty("expiresAt").GetDateTimeOffset());
    }

    private sealed record ReadyPayload(
        Guid TenantId,
        Guid SubjectId,
        string Kind,
        string DownloadUrl,
        string FileName,
        int RowCount,
        DateTimeOffset ExpiresAt);
}
