using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Los siete estados del visor (D10). Los nombres viajan por la API: no se renombran.</summary>
public enum LayoutDisplayState
{
    Available,
    Occupied,
    Partial,
    Reserved,
    Blocked,
    Inactive,
    Quarantine,
}

/// <summary>Lo que «Requiere atención» del visor puede avisar. Los nombres viajan por la API: no se renombran.</summary>
public enum LayoutAttentionKind
{
    Blocked,
    Quarantine,
    MostOccupiedZone,
}

/// <summary>
/// El estado que la pantalla pinta (spec 2026-12-06 §4), calculado a partir del estado, el rol, las existencias y las reservas, sin
/// tocar el <see cref="LocationStatus"/> de la ubicación. La primera regla que aplica gana.
/// </summary>
internal static class LayoutDisplayStates
{
    public static LayoutDisplayState Decide(
        LocationStatus status,
        LocationRole role,
        bool allowsStorage,
        int? maxUnits,
        decimal units,
        decimal reserved)
    {
        if (status == LocationStatus.Blocked)
        {
            return LayoutDisplayState.Blocked;
        }

        if (role == LocationRole.Quarantine)
        {
            return LayoutDisplayState.Quarantine;
        }

        if (status == LocationStatus.Counting || !allowsStorage)
        {
            return LayoutDisplayState.Inactive;
        }

        if (units <= 0)
        {
            return LayoutDisplayState.Available;
        }

        // Nada libre: todo lo que hay está apartado. Una reserva parcial deja la ubicación con lugar y con producto que sacar.
        if (reserved > 0 && reserved >= units)
        {
            return LayoutDisplayState.Reserved;
        }

        return maxUnits is > 0 && units < maxUnits ? LayoutDisplayState.Partial : LayoutDisplayState.Occupied;
    }

    /// <summary>De 0 a 100, a un decimal. Con capacidad de unidades es lo ocupado sobre lo que cabe; sin ella, la ubicación está llena o vacía.</summary>
    public static decimal OccupancyPct(int? maxUnits, decimal units)
    {
        if (units <= 0)
        {
            return 0m;
        }

        if (maxUnits is not > 0)
        {
            return 100m;
        }

        return Math.Min(100m, Math.Round(units / maxUnits.Value * 100m, 1, MidpointRounding.AwayFromZero));
    }
}
