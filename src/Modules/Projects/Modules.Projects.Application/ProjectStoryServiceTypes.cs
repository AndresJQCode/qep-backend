using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>
/// El tipo de servicio que una historia recibe al crearse o al completarse (tarjeta 643). Un solo sitio para el 422
/// <c>projects.story.service_type_not_found</c>: lo usan el alta y la edición de una historia. La búsqueda va acotada al tenant, así que un
/// tipo de otra empresa es igual que uno inventado y no confirma que exista; uno archivado cuenta como no encontrado.
/// </summary>
internal static class ProjectStoryServiceTypes
{
    public static async Task EnsureUsableAsync(
        IServiceTypeRepository serviceTypes, Guid tenantId, Guid serviceTypeId, CancellationToken cancellationToken)
    {
        var type = await serviceTypes.FindAsync(tenantId, serviceTypeId, cancellationToken);
        if (type is null || type.IsArchived)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.StoryServiceTypeNotFound,
                "The service type does not exist or is archived.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["ServiceTypeId"] = ["Ese tipo de servicio ya no está disponible; elige otro."],
                });
        }
    }
}
