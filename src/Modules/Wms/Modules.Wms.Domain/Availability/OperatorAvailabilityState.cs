namespace Modules.Wms.Domain.Availability;

/// <summary>
/// Spec 2026-11-30 §4.2 (D-1): el estado <b>guardado</b> del operario en la empresa. Se persiste por nombre en un <c>varchar(16)</c>
/// (<c>CK_operator_availability_state</c>); un valor nuevo es una migración, no un texto nuevo. Sin fila es <see cref="OffShift"/>.
/// «Sin señal» no está aquí a propósito: es derivado (<see cref="OperatorAvailabilityStatus.NoSignal"/>) y nunca se escribe.
/// </summary>
public enum OperatorAvailabilityState
{
    Available,
    Paused,
    OffShift,
}

/// <summary>Spec §4.2: los motivos de pausa, fijos (decisión del owner). <see cref="Inactivity"/> lo manda el celular cuando nadie contesta
/// «¿Sigues ahí?»; el backend no lo distingue de los demás al escribir.</summary>
public enum PauseReason
{
    Meal,
    Meeting,
    Break,
    Other,
    Inactivity,
}

/// <summary>Quién hizo el cambio: el operario desde su celular o el sistema (la tarjeta de turnos, spec §4.6). Del sistema no hay dispositivo.</summary>
public enum AvailabilitySource
{
    Operator,
    System,
}

/// <summary>
/// Spec §6.3 y §7: lo que la pantalla dibuja. Es el estado guardado salvo <see cref="NoSignal"/>, que se deriva de
/// <c>signal_lost_at</c> y sólo existe en las lecturas. El orden del enum es el del tablero (§7.3).
/// </summary>
public enum OperatorAvailabilityStatus
{
    Available,
    Paused,
    NoSignal,
    OffShift,
}

public static class OperatorAvailabilityStatuses
{
    /// <summary>Los cuatro, en el orden del tablero: <c>counts</c> los trae siempre, aunque sean cero.</summary>
    public static IReadOnlyList<OperatorAvailabilityStatus> BoardOrder { get; } =
        [OperatorAvailabilityStatus.Available, OperatorAvailabilityStatus.Paused, OperatorAvailabilityStatus.NoSignal, OperatorAvailabilityStatus.OffShift];

    /// <summary><c>NoSignal</c> = en turno (no <c>OffShift</c>) y con la señal perdida. Fuera de turno no hay señal que perder.</summary>
    public static OperatorAvailabilityStatus Derive(OperatorAvailabilityState state, DateTimeOffset? signalLostAt) =>
        state switch
        {
            OperatorAvailabilityState.OffShift => OperatorAvailabilityStatus.OffShift,
            _ when signalLostAt is not null => OperatorAvailabilityStatus.NoSignal,
            OperatorAvailabilityState.Available => OperatorAvailabilityStatus.Available,
            OperatorAvailabilityState.Paused => OperatorAvailabilityStatus.Paused,
            _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown availability state."),
        };
}

public static class OperatorAvailabilityStates
{
    /// <summary>Nombres exactos (sin números ni mayúsculas distintas): la API recibe el nombre y la pantalla lo devuelve.</summary>
    public static bool TryParse(string? text, out OperatorAvailabilityState state)
    {
        state = OperatorAvailabilityState.OffShift;
        return text is not null
            && Enum.GetNames<OperatorAvailabilityState>().Contains(text, StringComparer.Ordinal)
            && Enum.TryParse(text, ignoreCase: false, out state);
    }
}

public static class PauseReasons
{
    /// <summary>Nombres exactos, como <see cref="OperatorAvailabilityStates.TryParse"/>.</summary>
    public static bool TryParse(string? text, out PauseReason reason)
    {
        reason = PauseReason.Other;
        return text is not null
            && Enum.GetNames<PauseReason>().Contains(text, StringComparer.Ordinal)
            && Enum.TryParse(text, ignoreCase: false, out reason);
    }
}
