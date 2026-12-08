namespace Modules.Wms.Application;

// Spec 2026-12-07 (diagnóstico y simulación) §7: lo que se lee del historial de salidas. Aquí viven los hechos que el cálculo puro
// consume.

/// <summary>Los 90 días de historial que mira el diagnóstico.</summary>
public sealed record DiagnosisHistory(int Orders, int OrdersWithCarrier, int VariantsPicked, int VariantsWithoutMeasures);

/// <summary>Un pedido de salida del conjunto; <c>Urgent</c> si alguno de sus <c>Pick</c> lo fue.</summary>
public sealed record SimulationOrderFact(Guid Id, DateTimeOffset ReleasedAt, bool Urgent);

/// <summary>Una línea de <c>Pick</c>: de dónde se recogió de verdad, cuánto y las medidas del perfil de la variante.</summary>
public sealed record SimulationLineFact(
    Guid LineId,
    Guid OrderId,
    Guid VariantId,
    Guid LocationId,
    decimal Quantity,
    decimal? WeightKg,
    decimal? VolumeM3,
    bool IsFragile);

/// <summary>Cuántos pedidos se liberaron un día local.</summary>
public sealed record DayOrderCount(DateOnly Day, int Orders);

/// <summary>
/// El historial de salidas de una bodega, de sólo lectura. El universo es el de <c>facts</c>: pedidos de salida no cancelados liberados
/// en <c>[from, until)</c>. Las líneas son las de sus <c>Pick</c> no cancelados (spec M-7): lo que la bodega de verdad asignó.
/// </summary>
public interface IWarehouseIntelligenceReader
{
    Task<DiagnosisHistory> ReadDiagnosisHistoryAsync(
        Guid tenantId, Guid warehouseId, DateTimeOffset from, DateTimeOffset until, CancellationToken ct);

    /// <summary>El día local (zona IANA) con más pedidos de la ventana; en empate, el más reciente. <c>null</c> sin pedidos.</summary>
    Task<DateOnly?> FindPeakDayAsync(
        Guid tenantId, Guid warehouseId, DateTimeOffset from, DateTimeOffset until, string timeZoneId, CancellationToken ct);

    Task<int> CountOrdersAsync(Guid tenantId, Guid warehouseId, DateTimeOffset from, DateTimeOffset until, CancellationToken ct);

    /// <summary>Los pedidos de la ventana (el universo de <see cref="CountOrdersAsync"/>) por día local (zona IANA), de menor a mayor.
    /// Los días sin pedidos no vienen.</summary>
    Task<IReadOnlyList<DayOrderCount>> CountOrdersByDayAsync(
        Guid tenantId, Guid warehouseId, DateTimeOffset from, DateTimeOffset until, string timeZoneId, CancellationToken ct);

    /// <summary>Por liberación y id.</summary>
    Task<IReadOnlyList<SimulationOrderFact>> ListOrdersAsync(
        Guid tenantId, Guid warehouseId, DateTimeOffset from, DateTimeOffset until, CancellationToken ct);

    /// <summary>Por pedido y línea.</summary>
    Task<IReadOnlyList<SimulationLineFact>> ListPickLinesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken ct);
}
