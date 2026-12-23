namespace Modules.Quotations.Application;

/// <summary>
/// Lo que sale hacia el cliente al enviarle una cotización de proyecto (spec 2026-12-15 de envío, D-8): su correo, la empresa, el número,
/// el nombre del proyecto, la vigencia ya formateada con el formato regional de la empresa, el enlace de aprobación y el idioma. El
/// enlace lleva el token: el handler lo arma y nadie más lo guarda ni lo registra.
/// </summary>
public sealed record ProjectQuotationEmail(
    string ToAddress,
    string TenantName,
    string QuotationNumber,
    string ProjectName,
    string ValidUntil,
    Uri ApprovalUrl,
    string Language);

/// <summary>Cómo terminó el envío. Un fallo del canal es dato, no excepción: el handler decide qué deshacer.</summary>
public enum ProjectQuotationEmailResult
{
    Sent,
    Failed,
}

/// <summary>El correo de la cotización de proyecto; adaptador en Bootstrapper sobre Notifications (Cotizaciones no la ve).</summary>
public interface IProjectQuotationEmail
{
    Task<ProjectQuotationEmailResult> SendAsync(ProjectQuotationEmail email, CancellationToken cancellationToken);
}
