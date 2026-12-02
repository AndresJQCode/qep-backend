namespace Modules.Wms.Domain.Availability;

/// <summary>Un cambio del historial, sólo con lo que el resumen necesita.</summary>
public readonly record struct ShiftChange(DateTimeOffset OccurredAt, OperatorAvailabilityState State);

/// <summary>
/// Spec 2026-11-30 §7.1 (D-7, aprobado): el último turno para la pantalla «Terminaste tu turno». Va de <see cref="StartedAt"/> a
/// <see cref="EndedAt"/> (o a ahora, si sigue abierto). <see cref="PausedSeconds"/> suma, dentro de esa ventana, cada tramo que empieza en
/// un cambio a <c>Paused</c> y termina en el cambio siguiente (o en el fin de la ventana); <see cref="WorkedSeconds"/> es la duración menos
/// las pausas. No es la productividad (otra tarjeta): es lo que este historial ya sabe.
/// </summary>
public sealed record ShiftSummary(DateTimeOffset StartedAt, DateTimeOffset? EndedAt, int TasksCompleted, long WorkedSeconds, long PausedSeconds)
{
    public static ShiftSummary Compute(
        DateTimeOffset startedAt, DateTimeOffset? endedAt, DateTimeOffset now, IReadOnlyCollection<ShiftChange> history, int tasksCompleted)
    {
        ArgumentNullException.ThrowIfNull(history);

        var end = endedAt ?? now;
        if (end <= startedAt)
        {
            return new ShiftSummary(startedAt, endedAt, tasksCompleted, 0, 0);
        }

        var ordered = history
            .Where(change => change.OccurredAt >= startedAt && change.OccurredAt <= end)
            .OrderBy(change => change.OccurredAt)
            .ToList();

        var paused = TimeSpan.Zero;
        for (var index = 0; index < ordered.Count; index++)
        {
            if (ordered[index].State != OperatorAvailabilityState.Paused)
            {
                continue;
            }

            var until = index + 1 < ordered.Count ? ordered[index + 1].OccurredAt : end;
            paused += until - ordered[index].OccurredAt;
        }

        var total = end - startedAt;
        var pausedSeconds = (long)paused.TotalSeconds;
        return new ShiftSummary(startedAt, endedAt, tasksCompleted, (long)total.TotalSeconds - pausedSeconds, pausedSeconds);
    }
}
