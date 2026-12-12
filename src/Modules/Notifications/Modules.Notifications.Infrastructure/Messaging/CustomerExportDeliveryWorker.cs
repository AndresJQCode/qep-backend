using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Notifications.Application;

namespace Modules.Notifications.Infrastructure.Messaging;

// Entrega el correo de la exportación de clientes lista. Todo lo que no es propio de esta exportación vive en ExportReadyDeliveryWorker.
internal sealed class CustomerExportDeliveryWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<NotificationsOptions> options,
    ILogger<CustomerExportDeliveryWorker> logger)
    : ExportReadyDeliveryWorker(scopeFactory, options, logger)
{
    protected override string Consumer => "notifications.customer-export-email";

    protected override string EventName => "customers.export-ready.v1";

    protected override string TemplateRef => CustomerExportEmailTemplate.TemplateRef;

    protected override string CountProperty => "customerCount";

    protected override EmailMessage Render(
        string recipient, string downloadUrl, string fileName, int count, DateTimeOffset expiresAt, EmailRegionalFormat format) =>
        CustomerExportEmailTemplate.Render(recipient, downloadUrl, fileName, count, expiresAt, format);
}
