namespace BuildingBlocks.Infrastructure.Messaging;

/// <summary>
/// Las sentencias del inbox que antes copiaba cada módulo (spec 2026-12-12): el reclamo de un mensaje del outbox por un consumidor, la
/// espera de reintento y la marca condicional de terminado.
/// </summary>
public static class InboxClaims
{
    /// <summary>
    /// Cuánto dura el reclamo número <paramref name="attempt"/> en la curva: <c>curve[min(attempt, largo) - 1]</c>. Del último en adelante,
    /// el último. Una curva de un solo elemento es un lease fijo.
    /// </summary>
    public static TimeSpan LeaseFor(IReadOnlyList<TimeSpan> curve, int attempt)
    {
        ArgumentNullException.ThrowIfNull(curve);
        if (curve.Count == 0)
        {
            throw new ArgumentException("The retry curve needs at least one lease.", nameof(curve));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(attempt, 1);
        return curve[Math.Min(attempt, curve.Count) - 1];
    }
}
