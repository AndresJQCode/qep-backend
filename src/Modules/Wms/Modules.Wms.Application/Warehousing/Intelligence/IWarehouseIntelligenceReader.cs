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
