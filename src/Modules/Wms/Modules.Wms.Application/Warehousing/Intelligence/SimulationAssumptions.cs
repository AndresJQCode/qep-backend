namespace Modules.Wms.Application;

/// <summary>Las constantes del modelo de la simulación (spec 2026-12-07, M-5 y M-9), en un solo lugar.</summary>
internal static class SimulationAssumptions
{
    /// <summary>La versión del modelo del simulador, la que sale en el contrato y queda guardada con cada versión del perfil. Súbela al
    /// cambiar cómo se calcula (la prueba <c>TheEngineVersionPinsTheModel</c> la amarra a las cifras de un escenario fijo).</summary>
    public const string EngineVersion = "1.0.0";

    /// <summary>Con más paradas la ruta corta se queda en el vecino más cercano, sin 2-opt.</summary>
    public const int MaxTwoOptStops = 200;

    /// <summary>1,0 m/s.</summary>
    public const decimal WalkingMetersPerMinute = 60m;

    public const decimal MinutesPerTrip = 1.0m;
    public const decimal MinutesPerStop = 0.25m;
    public const decimal MinutesPerLine = 0.15m;

    /// <summary>Clasificar sobre el carro: lo hace quien recoge.</summary>
    public const decimal OnCartSortingMinutesPerLine = 0.10m;

    public const int MaxOrders = 5_000;
    public const int MaxLines = 50_000;
}
