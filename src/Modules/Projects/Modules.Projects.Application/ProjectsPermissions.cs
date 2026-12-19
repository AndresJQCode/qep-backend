namespace Modules.Projects.Application;

// Dos segmentos, como los fija el contrato de la tarjeta 487 (precedente: advisorship.* en TenancyPermissions). Leer incluye las
// listas y el detalle de roles, tipos de servicio y plantillas, sin las tarifas; gestionar incluye escribirlos y ver la tarifa.
public static class ProjectsPermissions
{
    public const string Read = "projects.read";

    public const string Manage = "projects.manage";

    /// <summary>Trabajar las historias del tablero y ser responsable de un proyecto (spec 2026-12-19). Es una acción propia («Trabajar»): reusar
    /// <c>perform</c> pintaría «Registrar» en la matriz para un permiso que es «Trabajar el tablero».</summary>
    public const string Work = "projects.work";
}
