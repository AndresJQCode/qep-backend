using Modules.Wms.Domain.Inbound;

namespace Modules.Wms.Application;

/// <summary>Los ajustes del WMS por tenant (spec T3a §5.1). T3a sólo los lee: ninguna ruta enciende la recepción.</summary>
public interface IWmsSettingsRepository
{
    /// <summary>Sin rastreo. <c>null</c> si el tenant no tiene fila: todo apagado.</summary>
    Task<WmsSettings?> FindAsync(Guid tenantId, CancellationToken cancellationToken);
}
