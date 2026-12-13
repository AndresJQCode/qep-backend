using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Notifications.Application;

namespace Modules.Notifications.Infrastructure.Messaging;

// Entrega el correo de la exportación del catálogo lista. Todo lo que no es propio de esta exportación vive en ExportReadyDeliveryWorker.
internal sealed class ProductExportDeliveryWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<NotificationsOptions> options,
    ILogger<ProductExportDeliveryWorker> logger)
    : ExportReadyDeliveryWorker(scopeFactory, options, logger)
{
    protected override string Consumer => "notifications.product-export-email";

    protected override string EventName => "catalog.product-export-ready.v1";

    protected override string TemplateRef => ProductExportEmailTemplate.TemplateRef;

    protected override string CountProperty => "productCount";

    protected override EmailMessage Render(
        string recipient, string downloadUrl, string fileName, int count, DateTimeOffset expiresAt, EmailRegionalFormat format) =>
        ProductExportEmailTemplate.Render(recipient, downloadUrl, fileName, count, expiresAt, format);
}
