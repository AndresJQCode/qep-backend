using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Notifications.Application;

namespace Modules.Notifications.Infrastructure.Messaging;

// Entrega el correo de la exportación de saldos de bodega lista. Todo lo que no es propio de esta exportación vive en ExportReadyDeliveryWorker.
internal sealed class WmsExportDeliveryWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<NotificationsOptions> options,
    ILogger<WmsExportDeliveryWorker> logger)
    : ExportReadyDeliveryWorker(scopeFactory, options, logger)
{
    protected override string Consumer => "notifications.wms-export-email";

    protected override string EventName => "wms.export-ready.v1";

    protected override string TemplateRef => WmsExportEmailTemplate.TemplateRef;

    protected override string CountProperty => "rowCount";

    protected override EmailMessage Render(
        string recipient, string downloadUrl, string fileName, int count, DateTimeOffset expiresAt, EmailRegionalFormat format) =>
        WmsExportEmailTemplate.Render(recipient, downloadUrl, fileName, count, expiresAt, format);
}
