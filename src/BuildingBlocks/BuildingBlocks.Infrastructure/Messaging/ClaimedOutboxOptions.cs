namespace BuildingBlocks.Infrastructure.Messaging;

/// <summary>
/// Lo que distingue a un consumidor reclamado de otro: su nombre, los eventos que lee, la curva de reintento y cuánto dura el reclamo.
/// Se valida al construir: un consumidor sin nombre, sin eventos o con una curva vacía o con un valor que no es positivo se rechaza
/// antes de que corra una sola pasada.
/// </summary>
public sealed record ClaimedOutboxOptions
{
    /// <summary>Cuánto dura un reclamo mientras el mensaje se procesa: 2 minutos, más que cualquier transacción normal.</summary>
    public static readonly TimeSpan DefaultClaimLease = TimeSpan.FromMinutes(2);

    public ClaimedOutboxOptions(
        string consumer,
        IReadOnlyList<string> eventNames,
        IReadOnlyList<TimeSpan> retryCurve,
        TimeSpan? claimLease = null,
        bool fairByCorrelation = false)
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

        var lease = claimLease ?? DefaultClaimLease;
        if (lease <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(claimLease), "The claim lease must be positive.");
        }

        Consumer = consumer;
        EventNames = eventNames;
        RetryCurve = retryCurve;
        ClaimLease = lease;
        FairByCorrelation = fairByCorrelation;
    }

    /// <summary>El nombre del consumidor: la mitad de la clave <c>(consumer, message_id)</c> del inbox.</summary>
    public string Consumer { get; }

    /// <summary>Los eventos del outbox que lee.</summary>
    public IReadOnlyList<string> EventNames { get; }

    /// <summary>La espera tras la falla número n: <c>curva[min(n, largo) - 1]</c>.</summary>
    public IReadOnlyList<TimeSpan> RetryCurve { get; }

    /// <summary>Duración del reclamo mientras se procesa.</summary>
    public TimeSpan ClaimLease { get; }

    /// <summary>El lote empieza por el mensaje más viejo de cada <c>correlation_id</c>, después el segundo de cada uno, y así. Sólo
    /// sirve si el evento lleva en <c>correlation_id</c> a quien se reparte (un tenant, por ejemplo): con un valor distinto por
    /// mensaje el lote queda igual que sin la opción.</summary>
    public bool FairByCorrelation { get; }
}
