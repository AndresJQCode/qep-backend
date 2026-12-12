using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;
using Modules.Notifications.Infrastructure.Persistence;

namespace Modules.Notifications.Infrastructure.Messaging;

// La base de los workers que consumen del outbox de plataforma el evento de una exportación a Excel lista (clientes, productos,
// proveedores y saldos de bodega) y entregan el correo con el enlace de descarga. Cada subclase aporta su evento, su plantilla y el
// nombre de la propiedad con el conteo. El enlace es el de la pantalla de la SPA que pide download-url con la sesión (ExportReadyLink;
// los mensajes viejos traen la URL prefirmada): este módulo no conoce Storage ni sabe firmar nada. El reclamo, el lote y la
// cancelación son de OutboxDeliveryWorker.
internal abstract class ExportReadyDeliveryWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<NotificationsOptions> options,
    ILogger logger)
    : OutboxDeliveryWorker(scopeFactory, logger)
{
    // La propiedad del payload con lo exportado: customerCount, productCount, supplierCount o rowCount.
    protected abstract string CountProperty { get; }

    protected abstract EmailMessage Render(
        string recipient, string downloadUrl, string fileName, int count, DateTimeOffset expiresAt, EmailRegionalFormat format);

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

        // El vencimiento se muestra en la hora del tenant del export (spec 2026-09-17, punto 8b). Un
        // tenant que no resuelve falla acá, fuera del envío: el reclamo queda vivo y se reintenta, en
        // vez de mandar una hora en UTC.
        var format = await ResolveEmailFormatAsync(context, export.TenantId, stoppingToken);
        string recipient = email;
        await SendAsync(
            context,
            notification,
            () => Render(recipient, export.DownloadUrl, export.FileName, export.Count, export.ExpiresAt, format),
            stoppingToken);
        return notification;
    }

    private ExportPayload ParsePayload(string payloadJson)
    {
        using var document = JsonDocument.Parse(payloadJson);
        var root = document.RootElement;
        return new ExportPayload(
            root.GetProperty("tenantId").GetGuid(),
            root.GetProperty("subjectId").GetGuid(),
            ExportReadyLink.Resolve(root, options.Value.AppBaseUrl),
            root.GetProperty("fileName").GetString() ?? string.Empty,
            root.GetProperty(CountProperty).GetInt32(),
            root.GetProperty("expiresAt").GetDateTimeOffset());
    }

    private sealed record ExportPayload(
        Guid TenantId,
        Guid SubjectId,
        string DownloadUrl,
        string FileName,
        int Count,
        DateTimeOffset ExpiresAt);
}
