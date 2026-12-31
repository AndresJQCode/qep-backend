namespace Modules.Pos.Domain.Restaurant;

// Los estados se guardan por nombre: no se renombran y un valor nuevo va al final (y al CHECK de la tabla).
public enum RoundDraftRequestStatus
{
    Pending,
    Ok,
    InvalidAnswer,
    ProviderFailed,
    RateLimited,
    Unavailable,
}

/// <summary>Quién contestó un intento y cuánto consumió; nulo lo que el proveedor no dijo.</summary>
public sealed record RoundDraftUsage(string? Provider, string? Model, long? InputTokens, long? OutputTokens);

/// <summary>
/// Un intento de borrador de comanda que llegó al proveedor de IA (spec 980): quién, en qué cuenta, qué salió y cuánto consumió. Cuenta
/// para el tope del miembro y nunca guarda lo dictado, el menú ni la respuesta. Nace <c>Pending</c> antes de la llamada y se completa una
/// sola vez.
/// </summary>
public sealed class RoundDraftRequest
{
    private RoundDraftRequest()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public MemberId MemberId { get; private set; }

    /// <summary>Sin FK: el registro es historia.</summary>
    public Guid CheckId { get; private set; }

    public RoundDraftRequestStatus Status { get; private set; }

    /// <summary>El código de la API o el motivo del proveedor.</summary>
    public string? ErrorCode { get; private set; }

    public string? Provider { get; private set; }

    public string? Model { get; private set; }

    public long? InputTokens { get; private set; }

    public long? OutputTokens { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    public static RoundDraftRequest Start(Guid id, Guid tenantId, Guid checkId, MemberId member, DateTimeOffset now) =>
        new()
        {
            Id = id,
            TenantId = tenantId,
            CheckId = checkId,
            MemberId = member,
            Status = RoundDraftRequestStatus.Pending,
            CreatedAt = now,
        };

    public void Complete(RoundDraftRequestStatus status, string? errorCode, RoundDraftUsage usage, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(usage);
        if (Status != RoundDraftRequestStatus.Pending || status == RoundDraftRequestStatus.Pending)
        {
            throw new InvalidOperationException("A request is completed once, from Pending to a final status.");
        }

        if (status == RoundDraftRequestStatus.Ok && errorCode is not null)
        {
            throw new ArgumentException("An Ok request has no error code.", nameof(errorCode));
        }

        Status = status;
        ErrorCode = errorCode;
        Provider = usage.Provider;
        Model = usage.Model;
        InputTokens = usage.InputTokens;
        OutputTokens = usage.OutputTokens;
        CompletedAt = now;
    }
}
