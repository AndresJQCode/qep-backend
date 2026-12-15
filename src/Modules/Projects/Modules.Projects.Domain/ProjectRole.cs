namespace Modules.Projects.Domain;

/// <summary>Rol (<c>ProjectRole</c>): perfil que trabaja en un proyecto, con su tarifa por hora. Se completa en la tarea 1.2.</summary>
public sealed class ProjectRole
{
    public const int NameMaxLength = 80;

    private ProjectRole() => Name = string.Empty;

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public string Name { get; private set; }
}
