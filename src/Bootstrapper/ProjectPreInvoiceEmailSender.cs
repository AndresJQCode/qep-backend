using System.Globalization;
using Microsoft.Extensions.Logging;
using Modules.Notifications.Application;
using Modules.Projects.Application;
using Modules.Tenancy.Application;

namespace Bootstrapper;

/// <summary>
/// Proyectos: la prefactura al cliente por correo, sobre <see cref="IEmailChannel"/> y <see cref="ProjectPreInvoiceEmailTemplate"/> de
/// Notifications, que Proyectos no ve. El total se escribe exacto, con sus centavos si los trae, como en el PDF. Cualquier excepción del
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
                Total(email),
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

    /// <summary>No sirve el formateador de las plantillas de WhatsApp: redondea a los decimales de la moneda.</summary>
    private static string Total(ProjectPreInvoiceEmail email)
    {
        var currency = Currencies.Get(email.Currency);
        var numbers = RegionalNumberFormat.ToNumberFormatInfo(email.NumberFormat);
        return $"{currency.Symbol} {email.Total.ToString($"N{currency.DecimalsFor(email.Total)}", numbers)}";
    }
}
