namespace Modules.Tenancy.Application;

/// <summary>
/// Tarjeta 720: borra de <c>platform.outbox_messages</c> las filas de una empresa eliminada, que llevan nombres dentro. El adaptador
/// vive en el composition root porque mira los inbox de otros módulos por nombre.
/// </summary>
public interface ITenantOutboxPurge
{
    /// <summary>Borra lo que ya no espera a nadie; devuelve cuántas filas de la empresa encontró, retenidas incluidas. Las auditorías
    /// apartadas por ilegibles se conservan y no cuentan: con sólo ellas devuelve 0 y la purga termina.</summary>
    Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken);
}
