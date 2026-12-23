using Modules.Integrations.Domain;
using Modules.Invoicing.Application;
using Modules.Siigo.Application;

namespace Bootstrapper;

/// <summary>
/// Spec 2026-12-16: el adaptador de <see cref="ISiigoCallFailureLog"/>. El cliente de Siigo reporta su falla y Facturación electrónica la
/// guarda como de Siigo. Ya llega enmascarada (<c>SiigoCurl</c>): aquí sólo se traduce.
/// </summary>
internal sealed class SiigoInvoicingCallFailureLog(IInvoicingCallFailureLog log) : ISiigoCallFailureLog
{
    public Task RecordAsync(SiigoCallFailureReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        return log.RecordAsync(
            new InvoicingCallFailureReport(
                IntegrationProviders.Siigo.Key,
                report.ConnectionId,
                report.Operation.ToString(),
                report.Method,
                report.Path,
                report.Status,
                report.Reason,
                report.IdempotencyKey,
                report.SiigoInvoiceId,
                report.RequestCurl,
                report.ResponseBody),
            cancellationToken);
    }
}
