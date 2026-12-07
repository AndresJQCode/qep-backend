namespace Modules.Wms.Domain.Warehousing;

// Spec 2026-12-07 (diagnóstico y simulación) §4.1: los parámetros de una simulación. Viajan por nombre; el modo es PickingMode.

/// <summary>Qué días del historial de salidas se reproducen.</summary>
public enum SimulationDataset
{
    Yesterday,
    PeakDayOfMonth,
    Last7DaysAverage,
}

/// <summary>Con qué criterio se arman los grupos de pedidos.</summary>
public enum SimulationGrouping
{
    Proximity,
    Cutoff,
    SharedProducts,
}

/// <summary>En qué orden recorre un viaje sus paradas.</summary>
public enum SimulationRoute
{
    SShape,
    Shortest,
}

/// <summary>Cómo se reparte un grupo entre viajes: uno por zona o uno por grupo.</summary>
public enum SimulationAssignment
{
    ByZone,
    Balanced,
}
