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
    bool LotUnknown,
    Guid? HandlingUnitId = null,
    string? Serial = null) : IIdempotentRequest;

/// <summary>Lo que la app del operario necesita tras contar: el total de la clave que acaba de tocar (para repintar sin releer la
/// recepción) y los ids de lo que el conteo disparó. <c>CountId</c> es nulo cuando el conteo llegó tarde y quedó en una novedad
/// <c>LateCount</c> (200, no 409: el celular sin señal no debe reintentar para siempre).</summary>
public sealed record ReceiptCountResultDto(Guid? CountId, Guid? LateCountIncidentId, Guid? UnreadableLabelIncidentId, decimal KeyTotal);

/// <summary>Lo contado de una clave (variante, línea, lote, vencimiento, condición y placa). <c>Mine</c> son sólo los deltas de quien
/// pregunta: la app del operario muestra lo suyo junto al total de todos (spec T3a §12 I11). <c>HandlingUnitCode</c> viaja con el id (T3b
/// §7, BFF) para que la app dibuje «Palet HU:…» sin cruzarlo con <see cref="ReceiptDto.HandlingUnits"/>; ambos nulos es suelto.
/// <c>Serials</c> (spec serie §7, T3b §7) son las series netas de la clave en el orden en que se contaron, vacío si la variante no es por serie:
/// agrupadas por clave y no una clave por serie, para no mandarle 500 filas a la app en una recepción de 500 celulares.</summary>
public sealed record ReceiptKeyDto(
    Guid VariantId,
    Guid? SourceLineId,
    string? LotCode,
    DateOnly? ExpiresOn,
    string Condition,
    bool LotUnknown,
    decimal Total,
    decimal Mine,
    Guid? HandlingUnitId,
    string? HandlingUnitCode,
    IReadOnlyList<string> Serials);

/// <summary>Una placa de la recepción (T3b §6.3 y §7): lo justo para que la app sepa qué cajas y palets hay y cuáles siguen vigentes.</summary>
public sealed record ReceiptHandlingUnitDto(Guid Id, string Code, string Kind, string Status);

/// <summary>La recepción con las líneas del documento (completas, aun en cero) y los conteos sumados por clave. <c>Version</c> es la que
/// <c>confirm</c> y <c>discard</c> mandan; contar no la sube. <c>HandlingUnits</c> (T3b) son todas las placas que se abrieron en ella, en
/// cualquier estado, en el orden en que se abrieron.</summary>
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
    IReadOnlyList<ReceiptKeyDto> Keys,
    IReadOnlyList<ReceiptHandlingUnitDto> HandlingUnits);
