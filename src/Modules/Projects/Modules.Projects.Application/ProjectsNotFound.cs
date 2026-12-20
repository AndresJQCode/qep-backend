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

    public static ResourceNotFoundException Project(Guid id) =>
        new("projects.project.not_found", $"The project '{id}' does not exist.");

    public static ResourceNotFoundException Story(Guid id) =>
        new("projects.story.not_found", $"The story '{id}' does not exist in the project.");

    public static ResourceNotFoundException Epic(Guid id) =>
        new("projects.epic.not_found", $"The epic '{id}' does not exist in the project.");

    public static ResourceNotFoundException TimeEntry(Guid id) =>
        new("projects.time_entry.not_found", $"The time entry '{id}' does not exist in the story.");

    public static ResourceNotFoundException Quotation(Guid id) =>
        new("projects.quotation.not_found", $"The quotation '{id}' does not exist.");

    public static ResourceNotFoundException NoQuotedScope(Guid id) =>
        new("projects.project.no_quoted_scope", $"The project '{id}' has no quoted scope because it was not created from a quotation.");

    public static ResourceNotFoundException ScopeTemplate(Guid id) =>
        new("projects.scope_template.not_found", $"The scope template '{id}' does not exist.");
}
