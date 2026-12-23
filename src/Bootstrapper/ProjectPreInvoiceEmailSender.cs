using System.Globalization;
using Microsoft.Extensions.Logging;
using Modules.Notifications.Application;
using Modules.Projects.Application;
using Modules.Quotations.Application;

namespace Bootstrapper;

/// <summary>
/// Proyectos: la prefactura al cliente por correo, sobre <see cref="IEmailChannel"/> y <see cref="ProjectPreInvoiceEmailTemplate"/> de
/// Notifications, que Proyectos no ve. El total se escribe con el mismo formateador que los demás correos de cobro. Cualquier excepción del
/// canal es <see cref="ProjectPreInvoiceEmailResult.Failed"/>; qué se registra lo dice <see cref="ClientEmailAttempt"/>.
/// </summary>
internal sealed class ProjectPreInvoiceEmailSender(IEmailChannel channel, ILogger<ProjectPreInvoiceEmailSender> logger)
    : IProjectPreInvoiceEmail
{
    public async Task<ProjectPreInvoiceEmailResult> SendAsync(ProjectPreInvoiceEmail email, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(email);
        var sent = await ClientEmailAttempt.TrySendAsync(
            channel,
            () => ProjectPreInvoiceEmailTemplate.Render(new ProjectPreInvoiceEmailInput(
                email.ToAddress,
                email.TenantName,
                email.Number.ToString(CultureInfo.InvariantCulture),
                email.ProjectName,
                email.Concept,
                WhatsAppTemplateValues.Total(email.Total, email.Currency, email.NumberFormat),
                email.Account.BankName,
                email.Account.AccountNumber,
                email.Account.Currency,
                email.Note,
                email.Url)),
            "Project pre-invoice",
            logger,
            cancellationToken);
        return sent ? ProjectPreInvoiceEmailResult.Sent : ProjectPreInvoiceEmailResult.Failed;
    }
}
