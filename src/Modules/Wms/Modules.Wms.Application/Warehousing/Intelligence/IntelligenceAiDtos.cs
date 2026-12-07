namespace Modules.Wms.Application;

// Spec 2026-12-07 (reubicación asistida por IA) §4.1. Contrato backend for frontend: la pantalla pinta cada campo tal cual. Los
// párrafos son texto plano (nunca HTML ni Markdown) y los enums viajan con su nombre.

/// <summary>La pantalla decide con esto si ofrece «Asistida por IA» y el analista, sin cruzar con Integraciones ni con los módulos del
/// tenant. <c>Reason</c>: <c>module_off</c>, <c>no_provider_key</c> o <c>null</c>.</summary>
public sealed record IntelligenceAiStatusDto(bool Available, string? Reason);

/// <summary>
/// Lo que la IA recomienda. No es una propuesta: la pantalla prellena el formulario del motor de reglas y, al confirmar, manda
/// <c>origin: AiAssisted</c> con <c>AiRequestId</c> (DV-6: la fila del registro, de la que el servidor copia la explicación).
/// <c>Evidence</c> y <c>Sources</c> salen del servidor, nunca del texto del modelo (DV-8). <c>Rules</c> trae siempre las dos.
/// </summary>
public sealed record RelocationRecommendationDto(
    Guid AiRequestId,
    RelocationParamsDto Params,
    RelocationRulesDto Rules,
    IReadOnlyList<string> Explanation,
    IReadOnlyList<IntelligenceEvidenceDto> Evidence,
    IReadOnlyList<IntelligenceSourceDto> Sources);

/// <summary>La explicación de una propuesta; no la cambia (DV-14).</summary>
public sealed record RelocationExplanationDto(
    Guid AiRequestId,
    IReadOnlyList<string> Paragraphs,
    IReadOnlyList<IntelligenceSourceDto> Sources);

/// <summary>El cuerpo de <c>POST …/intelligence/questions</c>; nulable para que un campo ausente salga como 422 con su campo.</summary>
public sealed record AskIntelligenceQuestionRequest(string? Question);

/// <summary>La respuesta del analista. <c>SuggestedAction</c> es <c>null</c> o parámetros de una reubicación que la pantalla puede
/// prellenar; nunca una acción ejecutada.</summary>
public sealed record IntelligenceAnswerDto(
    Guid AiRequestId,
    IReadOnlyList<string> Answer,
    IReadOnlyList<IntelligenceEvidenceDto> Evidence,
    IReadOnlyList<IntelligenceSourceDto> Sources,
    RelocationSuggestionDto? SuggestedAction);

public sealed record RelocationSuggestionDto(RelocationParamsDto Params, RelocationRulesDto Rules);

/// <summary>Un dato de la bodega en el que la IA se apoyó. <c>Fact</c> es un código (el texto lo pone el frontend, como los enums);
/// <c>Value</c> y <c>Unit</c> salen de la foto del servidor, nunca del modelo.</summary>
public sealed record IntelligenceEvidenceDto(string Fact, string? Subject, decimal Value, string Unit);

/// <summary>De dónde salió el resumen que vio la IA. <c>Kind</c>: <c>Layout</c>, <c>OperatingProfile</c>, <c>PickHistory</c>,
/// <c>Stock</c> o <c>RelocationProposal</c>.</summary>
public sealed record IntelligenceSourceDto(string Kind, long? Version, Guid? Id, DateTimeOffset? From, DateTimeOffset? To);

/// <summary>El registro: qué se preguntó, quién, cuándo y qué salió. 50 por página, del más reciente al más viejo.</summary>
public sealed record IntelligenceAiLogPage(IReadOnlyList<IntelligenceAiLogEntryDto> Items, string? NextCursor);

/// <summary>
/// Una fila del registro. <c>Question</c> es la pregunta como viajó (ya redactada) y sólo en <c>Question</c>; <c>ProposalId</c>, sólo en
/// <c>Explanation</c>. <c>Lines</c> es lo que salió (vacío si no fue <c>Ok</c>) para que la pantalla no distinga por tipo;
/// <c>MemberName</c> es <c>null</c> si la membresía ya no tiene nombre.
/// </summary>
public sealed record IntelligenceAiLogEntryDto(
    Guid Id,
    string Kind,
    string Status,
    Guid MemberId,
    string? MemberName,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    string? Question,
    Guid? ProposalId,
    IReadOnlyList<string> Lines,
    RelocationSuggestionDto? Suggestion,
    string? ErrorCode,
    string? Provider,
    string? Model);
