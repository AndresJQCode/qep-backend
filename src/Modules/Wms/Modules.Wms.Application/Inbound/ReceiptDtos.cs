namespace Modules.Wms.Application;

/// <summary>Cuerpo de <c>POST /receipts/{id}/counts</c>: un escaneo o una cantidad tecleada. Ruta IK. <c>Delta</c> es positivo o negativo
/// (una corrección). <c>CountedAt</c> es la hora del celular, tal cual. <c>LotUnknown</c> es el «No sé el lote» del operario.</summary>
public sealed record RecordReceiptCountRequest(
    Guid VariantId,
    Guid? SourceLineId,
    decimal Delta,
    string? LotCode,
    DateOnly? ExpiresOn,
    string? Condition,
    IReadOnlyList<Guid>? PhotoFileIds,
    string? RawCode,
    string? DeviceId,
    DateTimeOffset CountedAt,
    bool UnreadableLabel,
    bool LotUnknown) : IIdempotentRequest;

/// <summary>Lo que la app del operario necesita tras contar: el total de la clave que acaba de tocar (para repintar sin releer la
/// recepción) y los ids de lo que el conteo disparó. <c>CountId</c> es nulo cuando el conteo llegó tarde y quedó en una novedad
/// <c>LateCount</c> (200, no 409: el celular sin señal no debe reintentar para siempre).</summary>
public sealed record ReceiptCountResultDto(Guid? CountId, Guid? LateCountIncidentId, Guid? UnreadableLabelIncidentId, decimal KeyTotal);

/// <summary>Lo contado de una clave (variante, línea, lote, vencimiento, condición). <c>Mine</c> son sólo los deltas de quien pregunta: la
/// app del operario muestra lo suyo junto al total de todos (spec T3a §12 I11).</summary>
public sealed record ReceiptKeyDto(
    Guid VariantId, Guid? SourceLineId, string? LotCode, DateOnly? ExpiresOn, string Condition, bool LotUnknown, decimal Total, decimal Mine);

/// <summary>La recepción con las líneas del documento (completas, aun en cero) y los conteos sumados por clave. <c>Version</c> es la que
/// <c>confirm</c> y <c>discard</c> mandan; contar no la sube.</summary>
public sealed record ReceiptDto(
    Guid Id,
    Guid InboundDocumentId,
    string Status,
    long Version,
    Guid StartedBy,
    DateTimeOffset StartedAt,
    Guid? ConfirmedBy,
    DateTimeOffset? ConfirmedAt,
    IReadOnlyList<InboundLineDto> Lines,
    IReadOnlyList<ReceiptKeyDto> Keys);
