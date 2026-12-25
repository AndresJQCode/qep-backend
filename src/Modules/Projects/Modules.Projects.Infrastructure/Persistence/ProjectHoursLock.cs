namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>
/// Candado de Postgres (advisory, de transacción) sobre las horas de un proyecto (tarjeta 790): serializa a quienes suman sus minutos para
/// decidir el aviso. Calco de <c>ProjectChargeInvoiceLock</c>; éste vive acá porque sólo lo toma Proyectos. Exige una transacción abierta: sin
/// ella se suelta al terminar su propia sentencia y no protege nada.
/// </summary>
internal static class ProjectHoursLock
{
    /// <summary>Prefijo de la clave. Cambiarlo deja de excluir a las réplicas con la versión anterior.</summary>
    private const string KeyPrefix = "projects.hours";

    public static FormattableString Exclusive(Guid tenantId, Guid projectId)
    {
        var key = $"{KeyPrefix}:{tenantId:N}:{projectId:N}";
        return $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))";
    }
}
