namespace Modules.Projects.Application;

/// <summary>Las acciones y los recursos que Proyectos escribe en <c>audit.entries</c>.</summary>
internal static class ProjectsAuditActions
{
    public const string RolesReplaced = "projects.roles.replaced";

    public const string ServiceTypeCreated = "projects.service_type.created";

    public const string ServiceTypeUpdated = "projects.service_type.updated";

    public const string ServiceTypeArchived = "projects.service_type.archived";

    public const string ServiceTypeRestored = "projects.service_type.restored";

    public const string ScopeTemplateCreated = "projects.scope_template.created";

    public const string ScopeTemplateUpdated = "projects.scope_template.updated";

    public const string ScopeTemplateDeleted = "projects.scope_template.deleted";

    public const string ProjectCreated = "projects.project.created";

    public const string ProjectPaused = "projects.project.paused";

    public const string ProjectResumed = "projects.project.resumed";

    public const string OptionalPhaseAdded = "projects.project.optional_phase_added";

    public const string StoryUpdated = "projects.story.updated";

    public const string StoryMoved = "projects.story.moved";

    public const string StoryCreated = "projects.story.created";

    public const string StoryDeleted = "projects.story.deleted";

    public const string EpicCreated = "projects.epic.created";

    public const string EpicRenamed = "projects.epic.renamed";

    public static class Resources
    {
        // La lista de roles es un solo recurso por tenant: el resourceId es el tenant.
        public const string RoleList = "role_list";

        public const string ServiceType = "service_type";

        public const string ScopeTemplate = "scope_template";

        public const string Project = "project";

        public const string Story = "story";

        public const string Epic = "epic";
    }
}
