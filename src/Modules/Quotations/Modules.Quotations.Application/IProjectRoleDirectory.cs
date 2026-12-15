namespace Modules.Quotations.Application;

/// <summary>Un rol de la configuración de Proyectos tal como lo necesita una cotización: su nombre, su tarifa por hora, si está
/// archivado y su lugar en la lista del tenant.</summary>
public sealed record ProjectRoleFacts(Guid Id, string Name, decimal HourlyRate, bool Archived, int Position);

/// <summary>
/// Puerto hacia el módulo Projects (spec 2026-12-15 §2): los roles y las tarifas con que se estima y se sugiere un precio.
/// Declarado acá y no como referencia a <c>Modules.Projects.Application</c>: ningún módulo de negocio referencia a otro
/// (<c>QuotationsLayerTests</c>), y el adaptador vive en Bootstrapper, que sí ve los dos.
/// </summary>
public interface IProjectRoleDirectory
{
    /// <summary>Todos los roles del tenant, archivados incluidos, en el orden de la lista. Uno de otro tenant no aparece.</summary>
    Task<IReadOnlyList<ProjectRoleFacts>> ListAsync(Guid tenantId, CancellationToken cancellationToken);
}
