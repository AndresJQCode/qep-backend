using Modules.Projects.Domain;

namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>La paginación por <c>Id</c> con la que los procesos programados recorren los proyectos de una empresa.</summary>
internal static class ProjectPaging
{
    /// <summary>Hasta <paramref name="take"/> proyectos ordenados por <c>Id</c>, después de <paramref name="afterProjectId"/> (<c>null</c> para
    /// la primera página). Filtrar por empresa es de quien llama.</summary>
    public static IQueryable<Project> PageAfter(this IQueryable<Project> projects, Guid? afterProjectId, int take)
    {
        if (afterProjectId is { } after)
        {
            // Se traduce a «id > @after» en la base: el mismo orden (uuid byte a byte) del OrderBy de abajo.
            projects = projects.Where(project => project.Id.CompareTo(after) > 0);
        }

        return projects.OrderBy(project => project.Id).Take(take);
    }
}
