namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>Una fila por proyecto con el último corte atendido (tarjeta 653). Sólo la escribe <see cref="ProjectBillingCutMarks"/> por SQL (y la
/// migración que la siembra); la clase existe para que la migración cree la tabla y para unirla a la lista de proyectos.</summary>
internal sealed class ProjectBillingCutMark
{
    public Guid ProjectId { get; set; }

    public Guid TenantId { get; set; }

    public DateOnly HandledThrough { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
