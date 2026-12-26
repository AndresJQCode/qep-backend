namespace Modules.Projects.Domain;

/// <summary>Dependencia (<c>StoryDependency</c>): una historia que no empieza hasta que otra termina. Hija de <see cref="ProjectStory"/>, la
/// que depende; su llave es el par, sin id propio. Sólo el agregado <see cref="Project"/> la crea, que es quien ve que no cierre un ciclo.</summary>
public sealed class StoryDependency
{
    private StoryDependency()
    {
    }

    public Guid TenantId { get; private set; }

    public Guid StoryId { get; private set; }

    public Guid DependsOnStoryId { get; private set; }

    internal static StoryDependency Create(Guid tenantId, Guid storyId, Guid dependsOnStoryId) =>
        new()
        {
            TenantId = tenantId,
            StoryId = storyId,
            DependsOnStoryId = dependsOnStoryId,
        };
}
