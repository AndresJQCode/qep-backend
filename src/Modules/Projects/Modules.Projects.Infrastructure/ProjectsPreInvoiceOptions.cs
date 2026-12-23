namespace Modules.Projects.Infrastructure;

/// <summary>La sección <c>Projects:PreInvoices</c> (tarjeta 659).</summary>
public sealed class ProjectsPreInvoiceOptions
{
    public const string SectionName = "Projects:PreInvoices";

    /// <summary>La página pública donde el cliente responde la prefactura ya está desplegada: el correo lleva su enlace. Apagada por
    /// defecto.</summary>
    public bool PublicLinks { get; init; }
}
