using Modules.Wms.Domain.Inbound;

namespace Modules.Wms.Application;

/// <summary>Los ajustes del WMS por tenant (spec T3a §5.1, T4 §5.7 y spec WMS 2026-11-28 §4.7). Una fila por tenant: <c>FindAsync</c> la lee
/// (la compuerta de recepción, <c>GET /settings</c>) y <c>PUT /settings/receiving</c> y <c>PUT /settings/task-push</c> la crean o la
/// cambian (<see cref="FindForUpdateAsync"/> y <see cref="Add"/>).</summary>
public interface IWmsSettingsRepository
{
    /// <summary>Sin rastreo. <c>null</c> si el tenant no tiene fila: todo en su valor por defecto.</summary>
    Task<WmsSettings?> FindAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Con rastreo, para cambiarla: la guarda el <c>SaveChangesAsync</c> del handler. <c>null</c> si el tenant no tiene fila.</summary>
    Task<WmsSettings?> FindForUpdateAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>La primera escritura de un tenant crea su fila; la guarda el <c>SaveChangesAsync</c> del handler. Dos peticiones que
    /// crean a la vez chocan con la clave primaria, que <c>WmsUnitOfWork</c> traduce a 412 <c>concurrency.conflict</c>.</summary>
    void Add(WmsSettings settings);
}
