using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Lo que el visor necesita saber de una ubicación para armar el árbol: nada de saldos ni de reglas de dominio.</summary>
public sealed record LayoutLocationFact(
    Guid Id,
    Guid? ParentId,
    string Code,
    string Path,
    LocationKind Kind,
    LocationRole Role,
    LocationStatus Status,
    bool IsVirtual,
    bool AllowsStorage,
    int? MaxUnits,
    decimal? MaxWeightKg,
    decimal? MaxVolumeM3);

/// <summary>Los saldos de una ubicación, sumados: <c>OnHand</c> de todos los estados, <c>Reserved</c> y las placas distintas.</summary>
public sealed record LayoutStockFact(
    Guid LocationId,
    decimal OnHand,
    decimal Reserved,
    int HandlingUnitCount,
    IReadOnlyList<Guid> VariantIds);

/// <summary>Una línea de saldo de la ficha, tal como está en <c>stock_balances</c>.</summary>
public sealed record LayoutBalanceFact(
    Guid VariantId,
    Guid? LotId,
    string? LotCode,
    string Status,
    decimal OnHand,
    decimal Reserved,
    Guid? HandlingUnitId);

public sealed record LayoutHandlingUnitFact(Guid Id, string Code, string Status);

/// <summary>
/// Lecturas del plano (spec 2026-12-06 §4): SQL sin rastreo, una consulta por conjunto y no una por ubicación. Todas van acotadas a
/// tenant y bodega.
/// </summary>
public interface IWarehouseLayoutReadStore
{
    /// <summary>El plano de la bodega; sin fila: versión 0, sin edificio y sin elementos.</summary>
    Task<LayoutDto> GetLayoutAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken);

    /// <summary>Cuándo cambió el plano por última vez; <c>null</c> sin plano.</summary>
    Task<DateTimeOffset?> GetLayoutUpdatedAtAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken);

    /// <summary>
    /// Los ids de <c>HANDLING</c> y <c>GENERAL</c> de la bodega (los no nulos). Se reconocen por identidad y no por código: no se pueden
    /// atar a un elemento del plano, así que el aviso «ubicaciones fuera del plano» no debe contarlas. Bodega ajena o inexistente: vacío.
    /// </summary>
    Task<IReadOnlyList<Guid>> ListSystemLocationIdsAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken);

    /// <summary>Todas las ubicaciones de la bodega, también las virtuales y los nodos intermedios (el árbol se recorre hacia arriba).</summary>
    Task<IReadOnlyList<LayoutLocationFact>> ListLocationsAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken);

    /// <summary>Los saldos con existencias de la bodega, agrupados por ubicación.</summary>
    Task<IReadOnlyList<LayoutStockFact>> ListStockByLocationAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken);

    /// <summary>Las líneas de saldo con existencias de una ubicación.</summary>
    Task<IReadOnlyList<LayoutBalanceFact>> ListBalancesAsync(Guid tenantId, Guid locationId, CancellationToken cancellationToken);

    /// <summary>Las placas no cerradas cuya ubicación actual es esa.</summary>
    Task<IReadOnlyList<LayoutHandlingUnitFact>> ListHandlingUnitsAsync(Guid tenantId, Guid locationId, CancellationToken cancellationToken);
}
