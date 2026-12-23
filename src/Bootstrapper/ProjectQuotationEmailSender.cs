using Microsoft.Extensions.Logging;
using Modules.Notifications.Application;
using Modules.Quotations.Application;

namespace Bootstrapper;

/// <summary>
/// Cotizaciones: la cotización de proyecto al cliente por correo, sobre <see cref="IEmailChannel"/> y
/// <see cref="ProjectQuotationEmailTemplate"/> de Notifications, que Cotizaciones no ve. Calco de <see cref="PurchaseOrderEmailSender"/>:
/// cualquier excepción del canal es <see cref="ProjectQuotationEmailResult.Failed"/> (el handler deshace el envío). Qué se registra al
/// fallar lo dice <see cref="ClientEmailAttempt"/>.
/// </summary>
internal sealed class ProjectQuotationEmailSender(IEmailChannel channel, ILogger<ProjectQuotationEmailSender> logger)
    : IProjectQuotationEmail
{
    public async Task<ProjectQuotationEmailResult> SendAsync(ProjectQuotationEmail email, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(email);
        var sent = await ClientEmailAttempt.TrySendAsync(
            channel,
            () => ProjectQuotationEmailTemplate.Render(new ProjectQuotationEmailInput(
                email.ToAddress,
                email.TenantName,
                email.QuotationNumber,
                email.ProjectName,
                email.ValidUntil,
                email.ApprovalUrl,
                email.Language)),
            "Project quotation",
            logger,
            cancellationToken);
        return sent ? ProjectQuotationEmailResult.Sent : ProjectQuotationEmailResult.Failed;
    }
}
