namespace Modules.Wms.Application;

/// <summary>Las constantes del modelo de la simulación (spec 2026-12-07, M-5 y M-9), en un solo lugar.</summary>
internal static class SimulationAssumptions
{
    /// <summary>Con más paradas la ruta corta se queda en el vecino más cercano, sin 2-opt.</summary>
    public const int MaxTwoOptStops = 200;
}
