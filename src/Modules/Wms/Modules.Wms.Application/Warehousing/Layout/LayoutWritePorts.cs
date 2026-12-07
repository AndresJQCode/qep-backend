using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// El plano de una bodega para escribirlo (spec 2026-12-06 §2.3). Todo acotado a tenant y bodega, como el resto de los repositorios de
/// WMS: una bodega ajena no encuentra nada.
/// </summary>
public interface IWarehouseLayoutRepository
{
    /// <summary>Sin rastreo, con los elementos. <c>null</c> si la bodega no tiene plano: la vista previa sólo lo lee.</summary>
    Task<WarehouseLayout?> FindAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken);

    /// <summary>Rastreado y con los elementos, para reemplazarlo, agregarle estanterías o quitarle un elemento. <c>null</c> si no tiene plano.</summary>
    Task<WarehouseLayout?> FindForUpdateAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken);

    /// <summary>El primer <c>PUT</c> con <c>version = 0</c> crea la fila. Dos que la crean a la vez chocan con la clave primaria, que
    /// <c>WmsUnitOfWork</c> traduce a 412 <c>concurrency.conflict</c>.</summary>
    void Add(WarehouseLayout layout);
}

/// <summary>
/// Si borrar las ubicaciones de un elemento dejaría algo huérfano (spec 2026-12-06 §2.5). Una consulta por conjunto de ubicaciones, no una
/// por ubicación: un elemento puede colgar de miles de bins.
/// </summary>
public interface ILayoutElementUsageProbe
{
    /// <summary>
    /// <c>true</c> si alguna de las ubicaciones tiene existencias, una placa que no está cerrada, una línea de tarea abierta o cualquier historia
    /// (movimientos, ajustes, reservas, series, líneas de tarea, novedades: las FKs <c>RESTRICT</c> de <c>LocationReferenceForeignKeys</c>).
    /// </summary>
    Task<bool> IsInUseAsync(Guid tenantId, IReadOnlyCollection<Guid> locationIds, CancellationToken cancellationToken);
}
