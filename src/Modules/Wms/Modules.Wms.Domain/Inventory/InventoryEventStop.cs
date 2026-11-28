namespace Modules.Wms.Domain.Inventory;

/// <summary>Cómo va una detención. Se guarda como texto y viaja con su nombre: no se renombra.</summary>
public enum InventoryEventStopStatus
{
    /// <summary>El mensaje se detuvo y espera a un administrador: sigue frenando a su documento.</summary>
    Stopped,

    /// <summary>Un administrador lo mandó a reintentar (con cero intentos). Si vuelve a fallar, nace otra detención.</summary>
    Retried,

    /// <summary>Un administrador lo descartó: el mensaje se marcó procesado sin efecto y el inventario de ese evento no se aplicó.</summary>
    Discarded,
}

/// <summary>
/// Spec 2026-11-28 §1 y §3: el rastro de un evento de inventario que falló diez veces. El consumidor deja de reclamar el mensaje y
/// esta fila dice qué documento y qué evento quedaron frenados, por qué, y qué hizo después un administrador. El mensaje detenido
/// sigue sin procesar, así que la puerta por documento sigue frenando los eventos posteriores. Cada detención es una fila: un mensaje
/// reintentado que vuelve a fallar diez veces deja otra, y la historia de un mensaje son todas las que comparten su id.
/// </summary>
public sealed class InventoryEventStop
{
    public const int ErrorTypeMaxLength = 300;

    public const int ErrorMessageMaxLength = 1000;

    public const int ReasonMaxLength = 500;

    private InventoryEventStop()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    /// <summary>Uno de <see cref="InventoryDocumentTypes"/>.</summary>
    public string DocumentType { get; private set; } = string.Empty;

    public Guid DocumentId { get; private set; }

    /// <summary>El mensaje del outbox de plataforma que no se pudo aplicar.</summary>
    public Guid MessageId { get; private set; }

    public string EventName { get; private set; } = string.Empty;

    public int Attempts { get; private set; }

    public string ErrorType { get; private set; } = string.Empty;

    /// <summary>El mensaje de la excepción, cortado a <see cref="ErrorMessageMaxLength"/>: es un error interno y sólo lo ve quien puede
    /// arreglarlo.</summary>
    public string ErrorMessage { get; private set; } = string.Empty;

    public DateTimeOffset StoppedAt { get; private set; }

    public InventoryEventStopStatus Status { get; private set; }

    public DateTimeOffset? ResolvedAt { get; private set; }

    public Guid? ResolvedByMemberId { get; private set; }

    /// <summary>Sólo al descartar: es obligatorio.</summary>
    public string? ResolutionReason { get; private set; }

    public static InventoryEventStop Stop(
        Guid id,
        Guid tenantId,
        string documentType,
        Guid documentId,
        Guid messageId,
        string eventName,
        int attempts,
        string errorType,
        string? errorMessage,
        DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentType);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);

        return new InventoryEventStop
        {
            Id = id,
            TenantId = tenantId,
            DocumentType = documentType,
            DocumentId = documentId,
            MessageId = messageId,
            EventName = eventName,
            Attempts = attempts,
            ErrorType = Cut(errorType, ErrorTypeMaxLength),
            ErrorMessage = Cut(errorMessage, ErrorMessageMaxLength),
            StoppedAt = now,
            Status = InventoryEventStopStatus.Stopped,
        };
    }

    /// <summary>Sólo una detención que sigue <c>Stopped</c> se reintenta.</summary>
    public void MarkRetried(Guid memberId, DateTimeOffset now)
    {
        EnsureStopped();
        Status = InventoryEventStopStatus.Retried;
        ResolvedByMemberId = memberId;
        ResolvedAt = now;
    }

    /// <summary>Sólo una detención que sigue <c>Stopped</c> se descarta, y con un motivo de hasta <see cref="ReasonMaxLength"/>.</summary>
    public void MarkDiscarded(Guid memberId, string reason, DateTimeOffset now)
    {
        EnsureStopped();
        var trimmed = reason?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > ReasonMaxLength)
        {
            throw new WmsDomainException(
                WmsErrorCodes.InventoryEventStopReasonInvalid,
                $"The reason is required and has at most {ReasonMaxLength} characters.");
        }

        Status = InventoryEventStopStatus.Discarded;
        ResolvedByMemberId = memberId;
        ResolvedAt = now;
        ResolutionReason = trimmed;
    }

    private void EnsureStopped()
    {
        if (Status != InventoryEventStopStatus.Stopped)
        {
            throw new WmsDomainException(
                WmsErrorCodes.InventoryEventStopNotStopped,
                $"The stop was already {Status.ToString().ToLowerInvariant()}.");
        }
    }

    private static string Cut(string? value, int max) =>
        string.IsNullOrEmpty(value) ? string.Empty : value.Length <= max ? value : value[..max];
}
