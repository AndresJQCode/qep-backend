namespace Modules.Projects.Application;

/// <summary>Políticas que aceptan más de un permiso (calco de <c>SupportPolicies</c>). Viven fuera de <see cref="ProjectsPermissions"/> para
/// que el descubrimiento de permisos no las cuente como permisos: no se asignan a un rol, se satisfacen con uno de los que listan.</summary>
public static class ProjectsPolicies
{
    /// <summary>Editar o borrar un registro de tiempo: <see cref="ProjectsPermissions.Work"/> o <see cref="ProjectsPermissions.Manage"/>. Con una
    /// sola política de <c>work</c>, un gestor sin <c>work</c> no podría tocar el registro de otra persona, que el contrato le permite. La
    /// política sólo deja pasar a quien podría escribir tiempo; si el registro es suyo o ajeno lo decide el handler.</summary>
    public const string TimeEntryWrite = "projects.time_entry.write";
}
