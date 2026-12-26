namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>
/// Candados de fila sobre el estado de un proyecto (tarjeta 804): quien escribe tiempo no sube la versión, así que lo separa del cierre la
/// propia fila. <c>FOR SHARE</c> para quien escribe tiempo (dos que registran no se esperan entre sí) y <c>FOR NO KEY UPDATE</c> para quien
/// cambia el estado, que no choca con las llaves foráneas de los cobros. Exigen una transacción abierta. Sin LINQ encima: componerlo
/// envolvería el <c>SELECT … FOR</c> en una subconsulta.
/// </summary>
internal static class ProjectStatusLock
{
    public static FormattableString Shared(Guid tenantId, Guid projectId) =>
        $"SELECT status AS \"Value\" FROM projects.projects WHERE tenant_id = {tenantId} AND id = {projectId} FOR SHARE";

    public static FormattableString Exclusive(Guid tenantId, Guid projectId) =>
        $"SELECT status AS \"Value\" FROM projects.projects WHERE tenant_id = {tenantId} AND id = {projectId} FOR NO KEY UPDATE";
}
