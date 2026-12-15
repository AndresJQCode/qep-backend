using BuildingBlocks.Application;

namespace Modules.Projects.Application;

/// <summary>
/// Los 404 dentro del tenant: la búsqueda va acotada al tenant de la ruta, y uno de otro tenant ya fue 403 por
/// <see cref="ProjectsAuthorization"/> antes de llegar acá.
/// </summary>
internal static class ProjectsNotFound
{
    public static ResourceNotFoundException ServiceType(Guid id) =>
        new("projects.service_type.not_found", $"The service type '{id}' does not exist.");
}
