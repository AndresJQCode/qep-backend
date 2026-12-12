namespace BuildingBlocks.Infrastructure.Messaging;

/// <summary>
/// Lo que distingue a un consumidor reclamado de otro: su nombre, los eventos que lee, la curva de reintento y el modo. Se valida al
/// construir: un consumidor sin nombre, sin eventos o con una curva vacía o con un valor que no es positivo se rechaza antes de
/// que corra una sola pasada.
/// </summary>
public sealed record ClaimedOutboxOptions
{
    /// <summary>Cuánto dura un reclamo en <see cref="ClaimMode.FixedLease"/> mientras el mensaje se procesa: 2 minutos, el valor de
    /// Purchases, Quotations y Wms. No cuenta en <see cref="ClaimMode.CurveLease"/>.</summary>
    public static readonly TimeSpan DefaultClaimLease = TimeSpan.FromMinutes(2);

    public ClaimedOutboxOptions(
        string consumer,
        IReadOnlyList<string> eventNames,
        IReadOnlyList<TimeSpan> retryCurve,
        ClaimMode mode,
        TimeSpan? claimLease = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumer);
        ArgumentNullException.ThrowIfNull(eventNames);
        ArgumentNullException.ThrowIfNull(retryCurve);
        if (eventNames.Count == 0)
        {
            throw new ArgumentException("A claimed outbox consumer needs at least one event name.", nameof(eventNames));
        }

        if (retryCurve.Count == 0)
        {
            throw new ArgumentException("The retry curve needs at least one lease.", nameof(retryCurve));
        }

        if (retryCurve.Any(lease => lease <= TimeSpan.Zero))
        {
            throw new ArgumentException("Every lease of the retry curve must be positive.", nameof(retryCurve));
        }

        var fixedLease = claimLease ?? DefaultClaimLease;
        if (fixedLease <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(claimLease), "The claim lease must be positive.");
        }

        Consumer = consumer;
        EventNames = eventNames;
        RetryCurve = retryCurve;
        Mode = mode;
        ClaimLease = fixedLease;
    }

    /// <summary>El nombre del consumidor: la mitad de la clave <c>(consumer, message_id)</c> del inbox.</summary>
    public string Consumer { get; }

    /// <summary>Los eventos del outbox que lee.</summary>
    public IReadOnlyList<string> EventNames { get; }

    /// <summary>El reclamo número n dura (o, en <see cref="ClaimMode.FixedLease"/>, espera tras una falla) <c>curva[min(n, largo) - 1]</c>.</summary>
    public IReadOnlyList<TimeSpan> RetryCurve { get; }

    public ClaimMode Mode { get; }

    /// <summary>Duración del reclamo mientras se procesa; sólo cuenta en <see cref="ClaimMode.FixedLease"/>.</summary>
    public TimeSpan ClaimLease { get; }
}
