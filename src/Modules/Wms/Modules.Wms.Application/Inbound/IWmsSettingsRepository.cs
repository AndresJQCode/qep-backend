using Modules.Wms.Domain.Inbound;

namespace Modules.Wms.Application;

/// <summary>Los ajustes del WMS por tenant (spec T3a §5.1). T3a sólo los lee: ninguna ruta enciende la recepción. El spec WMS 2026-11-28
/// §4.7 suma el interruptor del push de la tarea urgente libre, que sí se escribe (<see cref="FindForUpdateAsync"/> y <see cref="Add"/>).</summary>
public interface IWmsSettingsRepository
{
    /// <summary>Sin rastreo. <c>null</c> si el tenant no tiene fila: todo en su valor por defecto.</summary>
    Task<WmsSettings?> FindAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Con rastreo, para cambiarla: la guarda el <c>SaveChangesAsync</c> del handler. <c>null</c> si el tenant no tiene fila.</summary>
    Task<WmsSettings?> FindForUpdateAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>La primera escritura de un tenant crea su fila; la guarda el <c>SaveChangesAsync</c> del handler.</summary>
    void Add(WmsSettings settings);
}
