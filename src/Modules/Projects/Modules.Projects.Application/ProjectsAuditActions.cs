namespace Modules.Projects.Application;

/// <summary>Las acciones y los recursos que Proyectos escribe en <c>audit.entries</c>.</summary>
internal static class ProjectsAuditActions
{
    public const string RolesReplaced = "projects.roles.replaced";

    public static class Resources
    {
        // La lista de roles es un solo recurso por tenant: el resourceId es el tenant.
        public const string RoleList = "role_list";
    }
}
