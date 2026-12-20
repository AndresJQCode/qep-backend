using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>
/// Carga el proyecto y la historia de las rutas de una historia (calco de <c>ProjectQuotationLoader</c> de Quotations): proyecto que no
/// está en el tenant ⇒ 404 <c>projects.project.not_found</c>; historia que no es del proyecto ⇒ 404 <c>projects.story.not_found</c>. El
/// orden es el del contrato y no cambia: proyecto, historia y, en la escritura, versión 412. El permiso, el validador y la membresía de
/// quien llama van antes, en cada handler. La búsqueda va acotada al tenant; uno de otro tenant ya fue 403 por
/// <see cref="ProjectsAuthorization"/>.
/// </summary>
internal static class ProjectStoryLoader
{
    /// <summary>Para leer: no compara versión.</summary>
    public static async Task<(Project Project, ProjectStory Story)> LoadAsync(
        IProjectRepository projects, Guid tenantId, Guid projectId, Guid storyId, CancellationToken cancellationToken)
    {
        var project = await projects.FindAsync(tenantId, projectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(projectId);
        var story = project.Stories.FirstOrDefault(candidate => candidate.Id == storyId)
            ?? throw ProjectsNotFound.Story(storyId);
        return (project, story);
    }

    /// <summary>Para escribir el tablero: lo mismo y después la versión que el cliente leyó (412 <c>concurrency.conflict</c> si no es la del
    /// proyecto) y que el proyecto no esté pausado (422 <c>projects.project.paused</c>). El 404 va antes que el 412 y el 412 antes que el 422.</summary>
    public static async Task<(Project Project, ProjectStory Story)> LoadForWriteAsync(
        IProjectRepository projects,
        Guid tenantId,
        Guid projectId,
        Guid storyId,
        long expectedVersion,
        CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync(projects, tenantId, projectId, storyId, cancellationToken);
        ProjectBoardWriteGate.Ensure(loaded.Project, expectedVersion);
        return loaded;
    }
}
