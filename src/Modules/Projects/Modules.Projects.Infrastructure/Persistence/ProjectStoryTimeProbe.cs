using Modules.Projects.Application;

namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>
/// El adaptador del puerto de tiempo de las historias. El registro de tiempo (<c>TimeEntry</c>) no existe todavía: su modelo lo fija la
/// rebanada de la tarjeta https://trello.com/c/44jhFnso, así que acá no hay tabla que leer y ninguna historia tiene tiempo. Esa rebanada
/// reemplaza este cuerpo por la consulta a su tabla; hasta entonces borrar una historia agregada no se detiene por tiempo.
/// </summary>
internal sealed class ProjectStoryTimeProbe : IProjectStoryTimeProbe
{
    public Task<bool> HasTimeAsync(Guid tenantId, Guid storyId, CancellationToken cancellationToken) => Task.FromResult(false);
}
