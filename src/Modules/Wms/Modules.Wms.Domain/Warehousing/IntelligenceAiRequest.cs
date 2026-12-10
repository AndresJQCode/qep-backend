namespace Modules.Wms.Domain.Warehousing;

// Spec 2026-12-07 (reubicación asistida por IA) §7.1 y §7.3. Los enums se guardan por nombre: no se renombran y un valor nuevo va al
// final (y al CHECK de la tabla).

public enum IntelligenceAiKind
{
    Recommendation,
    Explanation,
    Question,
}

public enum IntelligenceAiStatus
{
    Pending,
    Ok,
    InvalidAnswer,
    ProviderFailed,
    RateLimited,
    Unavailable,
}

/// <summary>
/// Una llamada de IA de la bodega: el registro de qué se preguntó, quién, cuándo y qué salió. Nace <c>Pending</c> antes de llamar al
/// proveedor y se completa una sola vez; las invariantes son las de los <c>CHECK</c> de la tabla. Guarda <see cref="Guid"/> y no los ids
/// de <c>Warehousing</c>: la FK a bodega la crea la migración a mano.
/// </summary>
public sealed class IntelligenceAiRequest
{
    /// <summary>El largo de la columna <c>question</c>.</summary>
    public const int QuestionMaxLength = 500;

    private IntelligenceAiRequest()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid WarehouseId { get; private set; }

    public IntelligenceAiKind Kind { get; private set; }

    public IntelligenceAiStatus Status { get; private set; }

    /// <summary>Membresía de quien preguntó.</summary>
    public Guid MemberId { get; private set; }

    /// <summary>Sólo en <c>Explanation</c>; sin FK (el registro es historia).</summary>
    public Guid? ProposalId { get; private set; }

    /// <summary>Sólo en <c>Question</c>: la pregunta como viajó, ya redactada.</summary>
    public string? Question { get; private set; }

    /// <summary>Sólo en <c>Ok</c>: el JSON de lo que se le mostró a la persona.</summary>
    public string? Answer { get; private set; }

    public string? ErrorCode { get; private set; }

    public string? Provider { get; private set; }

    public string? Model { get; private set; }

    public long? InputTokens { get; private set; }

    public long? OutputTokens { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    public static IntelligenceAiRequest Start(
        Guid id,
        Guid tenantId,
        Guid warehouseId,
        IntelligenceAiKind kind,
        Guid memberId,
        string? question,
        Guid? proposalId,
        DateTimeOffset now)
    {
        if (kind == IntelligenceAiKind.Question != (question is not null))
        {
            throw new ArgumentException("A question carries its text, and only a question does.", nameof(question));
        }

        if (question is not null && (string.IsNullOrWhiteSpace(question) || question.Length > QuestionMaxLength))
        {
            throw new ArgumentException($"The question goes from 1 to {QuestionMaxLength} characters.", nameof(question));
        }

        if (kind == IntelligenceAiKind.Explanation != (proposalId is not null))
        {
            throw new ArgumentException("An explanation names its proposal, and only an explanation does.", nameof(proposalId));
        }

        return new IntelligenceAiRequest
        {
            Id = id,
            TenantId = tenantId,
            WarehouseId = warehouseId,
            Kind = kind,
            Status = IntelligenceAiStatus.Pending,
            MemberId = memberId,
            Question = question,
            ProposalId = proposalId,
            CreatedAt = now,
        };
    }

    public void Complete(
        IntelligenceAiStatus status,
        string? answerJson,
        string? errorCode,
        string? provider,
        string? model,
        long? inputTokens,
        long? outputTokens,
        DateTimeOffset now)
    {
        if (Status != IntelligenceAiStatus.Pending || status == IntelligenceAiStatus.Pending)
        {
            throw new InvalidOperationException("A request is completed once, from Pending to a final status.");
        }

        if (status == IntelligenceAiStatus.Ok != (answerJson is not null))
        {
            throw new ArgumentException("Only an Ok request keeps an answer, and it must have one.", nameof(answerJson));
        }

        if (status == IntelligenceAiStatus.Ok && errorCode is not null)
        {
            throw new ArgumentException("An Ok request has no error code.", nameof(errorCode));
        }

        Status = status;
        Answer = answerJson;
        ErrorCode = errorCode;
        Provider = provider;
        Model = model;
        InputTokens = inputTokens;
        OutputTokens = outputTokens;
        CompletedAt = now;
    }
}
