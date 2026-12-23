using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>
/// Lo que sale hacia el cliente al enviarle una prefactura (spec 2026-12-23, tarjeta 659): su correo, la empresa, el número, el proyecto, el
/// concepto, el total del cobro con su moneda y el formato numérico de la empresa, la cuenta a la que se transfiere, la nota y la dirección de
/// la página, o <c>null</c> mientras no exista. La dirección lleva el token: nadie la guarda ni la registra.
/// </summary>
public sealed record ProjectPreInvoiceEmail(
    string ToAddress,
    string TenantName,
    long Number,
    string ProjectName,
    string Concept,
    decimal Total,
    string Currency,
    string? NumberFormat,
    ProjectBillingAccount Account,
    string? Note,
    Uri? Url);

/// <summary>Cómo terminó el envío. Un fallo del canal es dato, no excepción: quien envía decide qué deshacer.</summary>
public enum ProjectPreInvoiceEmailResult
{
    Sent,
    Failed,
}

/// <summary>El correo de la prefactura; adaptador en Bootstrapper sobre Notifications (Proyectos no la ve).</summary>
public interface IProjectPreInvoiceEmail
{
    Task<ProjectPreInvoiceEmailResult> SendAsync(ProjectPreInvoiceEmail email, CancellationToken cancellationToken);
}

/// <summary>La dirección de la página donde el cliente responde la prefactura; adaptador en Bootstrapper.</summary>
public interface IProjectPreInvoiceUrls
{
    /// <summary><c>null</c> mientras la página no exista: el correo sale sin enlace.</summary>
    Uri? Compose(string tenantSlug, string token);
}
