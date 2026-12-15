using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Notifications.Application;

namespace Modules.Notifications.Infrastructure.Messaging;

// Entrega el correo de la exportación de proveedores lista. Todo lo que no es propio de esta exportación vive en ExportReadyDeliveryWorker.
internal sealed class SupplierExportDeliveryWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<NotificationsOptions> options,
    ILogger<SupplierExportDeliveryWorker> logger)
    : ExportReadyDeliveryWorker(scopeFactory, options, logger)
{
    protected override string Consumer => "notifications.supplier-export-email";

    protected override string EventName => "suppliers.export-ready.v1";

    protected override string TemplateRef => SupplierExportEmailTemplate.TemplateRef;

    protected override string CountProperty => "supplierCount";

    protected override EmailMessage Render(
        string recipient, string downloadUrl, string fileName, int count, DateTimeOffset expiresAt, EmailRegionalFormat format) =>
        SupplierExportEmailTemplate.Render(recipient, downloadUrl, fileName, count, expiresAt, format);
}
