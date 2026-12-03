using Modules.Wms.Domain.Shifts;

namespace Modules.Wms.Application;

/// <summary>El horario de turnos de una bodega (spec 2026-12-01 §4.3), con sus turnos. Todo método recibe el tenant.</summary>
public interface IWarehouseShiftScheduleRepository
{
    /// <summary>Sin rastreo, con los turnos. <c>null</c> si la bodega no tiene horario.</summary>
    Task<WarehouseShiftSchedule?> FindAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken);

    /// <summary>Con rastreo y con los turnos, para reemplazarlo. <c>null</c> si la bodega no tiene horario.</summary>
    Task<WarehouseShiftSchedule?> FindForUpdateAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken);

    /// <summary>El primer reemplazo que cambia algo crea la fila. Dos que crean a la vez chocan con la clave primaria, que
    /// <c>WmsUnitOfWork</c> traduce a 412 <c>concurrency.conflict</c>.</summary>
    void Add(WarehouseShiftSchedule schedule);
}
