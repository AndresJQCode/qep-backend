using Microsoft.Extensions.Logging;
using Modules.Notifications.Application;
using Modules.Quotations.Application;

namespace Bootstrapper;

/// <summary>
/// Cotizaciones: la cotización de proyecto al cliente por correo, sobre <see cref="IEmailChannel"/> y
/// <see cref="ProjectQuotationEmailTemplate"/> de Notifications, que Cotizaciones no ve. Calco de <see cref="PurchaseOrderEmailSender"/>:
/// cualquier excepción del canal es <see cref="ProjectQuotationEmailResult.Failed"/> (el handler deshace el envío). Nunca loguea la
/// dirección, el enlace ni el contenido: sólo el tipo de la excepción, porque el mensaje del proveedor puede traer la dirección y el
/// cuerpo del correo trae el token.
/// </summary>
internal sealed partial class ProjectQuotationEmailSender(IEmailChannel channel, ILogger<ProjectQuotationEmailSender> logger)
    : IProjectQuotationEmail
{
    // Sólo el tipo de la excepción.
    [LoggerMessage(Level = LogLevel.Warning, Message = "Project quotation email failed with {ExceptionType}; it is reported as failed.")]
    private static partial void LogSendFailed(ILogger logger, string exceptionType);

    public async Task<ProjectQuotationEmailResult> SendAsync(ProjectQuotationEmail email, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(email);
        try
        {
            await channel.SendAsync(
                ProjectQuotationEmailTemplate.Render(new ProjectQuotationEmailInput(
                    email.ToAddress,
                    email.TenantName,
                    email.QuotationNumber,
                    email.ProjectName,
                    email.ValidUntil,
                    email.ApprovalUrl,
                    email.Language)),
                cancellationToken);
            return ProjectQuotationEmailResult.Sent;
        }
        // El timeout del HttpClient del proveedor llega como TaskCanceledException: es un fallo del envío, no una cancelación del
        // cliente. Sólo ésta se propaga.
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            LogSendFailed(logger, exception.GetType().Name);
            return ProjectQuotationEmailResult.Failed;
        }
    }
}
