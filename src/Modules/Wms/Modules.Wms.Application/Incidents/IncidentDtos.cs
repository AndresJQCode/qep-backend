namespace Modules.Wms.Application;

/// <summary>
/// La fila de la bandeja de novedades (BFF, spec 2026-11-26 §8.5). Los códigos de ubicación y de variante, el producto, el número
/// de la tarea y los nombres de las personas se resuelven en el servidor: la pantalla no hace un viaje por fila.
/// <c>ReportedByName</c> de una novedad del sistema (<c>ReportedBy = Guid.Empty</c>) es «Sistema». Los enums viajan con su nombre.
/// <c>InboundDocumentId</c> (nulo si la novedad no es de recepción) viaja en la fila para que la pantalla de recepción, que filtra la
/// bandeja por documento, enlace cada novedad con su documento sin pedir la ficha de cada una.
/// <c>ExpectedQty</c> de una <c>CountVariance</c> es nulo para quien no tiene <c>wms.stock.read</c>: el conteo es a ciegas y la pantalla
/// muestra «—». <c>ActualQty</c>, que es lo contado, se ve siempre.
/// </summary>
public sealed record IncidentSummaryDto(
    Guid Id,
    string Number,
    string Type,
    string Status,
    Guid WarehouseId,
    Guid OwnerId,
    Guid? LocationId,
    string? LocationCode,
    Guid? VariantId,
    string? VariantCode,
    string? ProductName,
    decimal? ExpectedQty,
    decimal? ActualQty,
    Guid ReportedBy,
    string ReportedByName,
    DateTimeOffset ReportedAt,
    Guid? SourceTaskId,
    string? SourceTaskNumber,
    Guid? VerificationTaskId,
    Guid? AdjustmentId,
    long Version,
    Guid? InboundDocumentId);

/// <summary>
/// Una foto de la novedad. <c>Url</c> es la URL firmada de lectura que la pantalla pone en el <c>img</c>: la firma el servidor (el
/// cliente no sabe de buckets) y vence a los pocos minutos, así que se pide la ficha de nuevo en vez de guardarla. Es <c>null</c> si
/// el archivo todavía no terminó de subir (una foto tomada sin conexión) o ya no existe: la pantalla la pinta sin imagen.
/// </summary>
public sealed record IncidentEvidenceDto(Guid FileId, string Kind, string? RawValue, string? Url);

public sealed record IncidentEventDto(string Kind, Guid? MemberId, string? MemberName, string? Detail, DateTimeOffset OccurredAt);

/// <summary>
/// La ficha de una novedad (BFF): la fila de la bandeja más lo que sólo la ficha necesita (<c>RawCode</c>, <c>RawPayload</c>, la
/// evidencia y la historia). <c>AllowedResolutions</c> y <c>CanBeRejected</c> salen del catálogo <b>y de la novedad</b>: la pantalla
/// no conoce el catálogo y, sin esto, pintaría botones que responden 422. <c>AdjustmentNumber</c>/<c>AdjustmentStatus</c> y
/// <c>VerificationTaskNumber</c>/<c>VerificationTaskStatus</c> (nombres de enum) nombran el ajuste y el conteo enlazados, planos como
/// <c>SourceTaskNumber</c>, para que el enlace diga «ADJ-… · Aprobado» sin un viaje por enlace; son nulos si no hay enlace o el id ya
/// no se encuentra. <c>AcceptIntoStock</c> sólo se ofrece si lo encontrado es
/// mayor que cero y la línea de origen tiene destino (un conflicto de un conteo o de un faltante con cero encontrado no tiene nada que
/// aplicar: sólo se rechaza). Una novedad ya cerrada no ofrece nada. La historia viene en el orden del servidor.
/// En una <c>CountVariance</c>, quien no tiene <c>wms.stock.read</c> recibe nulos <c>ExpectedQty</c>, <c>Note</c> y
/// <c>ResolutionNote</c>: las notas repiten lo esperado, las haya escrito el sistema o una persona.
/// </summary>
public sealed record IncidentDto(
    Guid Id,
    string Number,
    string Type,
    string Status,
    Guid WarehouseId,
    Guid OwnerId,
    Guid? LocationId,
    string? LocationCode,
    Guid? VariantId,
    string? VariantCode,
    string? ProductName,
    decimal? ExpectedQty,
    decimal? ActualQty,
    Guid ReportedBy,
    string ReportedByName,
    DateTimeOffset ReportedAt,
    Guid? SourceTaskId,
    string? SourceTaskNumber,
    Guid? VerificationTaskId,
    Guid? AdjustmentId,
    long Version,
    string? AdjustmentNumber,
    string? AdjustmentStatus,
    string? VerificationTaskNumber,
    string? VerificationTaskStatus,
    Guid? LotId,
    string? LotCode,
    string? StockStatus,
    string? RawCode,
    string? RawPayload,
    string? Note,
    string? DeviceId,
    string? Resolution,
    Guid? ResolvedBy,
    string? ResolvedByName,
    DateTimeOffset? ResolvedAt,
    string? ResolutionNote,
    Guid? BatchId,
    Guid? ParentIncidentId,
    IReadOnlyList<string> AllowedResolutions,
    bool CanBeRejected,
    IReadOnlyList<IncidentEvidenceDto> Evidence,
    IReadOnlyList<IncidentEventDto> Events,
    // Recepción (spec T3a §12 Q4): la pantalla del supervisor enlaza la novedad con su documento y su recepción sin otra llamada, y
    // pinta el ícono de fotos sin traer la evidencia de cada fila. Nulos / falso en una novedad que no es de recepción.
    Guid? InboundDocumentId,
    Guid? ReceiptId,
    bool HasEvidence,
    // T7 §5.10 (D-17): un producto equivocado queda «ligado al pick y a su operario» en el tablero sin que la consola lea la historia del Pick
    // (pickedBy es la membresía de su último LineTaken), y la ficha enlaza la Exchange que lo corrige. Nulos en las demás novedades.
    Guid? PickedBy = null,
    string? PickedByName = null,
    Guid? FollowUpTaskId = null);

public sealed record IncidentPageDto(IReadOnlyList<IncidentSummaryDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>
/// Lo que el operario declara sin una línea de tarea (spec §8.5, DA-49): sólo <c>UnreadableLabel</c> y <c>LocationMismatch</c>.
/// <c>PhotoFileIds</c> son archivos <c>WmsEvidence</c> del tenant, en cualquier estado, a lo sumo 5 distintos. <c>OccurredAt</c> es la
/// hora del escaneo (ventana del ledger). Ruta IK.
/// </summary>
public sealed record ReportIncidentRequest(
    Guid WarehouseId,
    string? Type,
    Guid? LocationId,
    Guid? VariantId,
    Guid? LotId,
    decimal? Quantity,
    string? RawCode,
    string? Note,
    IReadOnlyList<Guid>? PhotoFileIds,
    Guid? SourceTaskId,
    DateTimeOffset? OccurredAt,
    string? DeviceId) : IIdempotentRequest;

/// <summary>Cuerpo de <c>review</c>: la versión que el supervisor leyó (412 si cambió).</summary>
public sealed record IncidentVersionRequest(long Version) : IVersionedRequest;

/// <summary>Cuerpo de <c>resolve</c>. <c>LotCode</c> y <c>ExpiresOn</c> sólo los usa <c>CompleteLot</c> de una <c>LotMissing</c> (spec T3a §6.4);
/// las resoluciones de T2 no los usan.</summary>
public sealed record ResolveIncidentRequest(long Version, string? Resolution, string? Note, string? LotCode = null, DateOnly? ExpiresOn = null)
    : IVersionedRequest;

public sealed record RejectIncidentRequest(long Version, string? Note) : IVersionedRequest;

/// <summary><c>BatchId</c> es el lote del ledger si la resolución movió stock. <c>CreatedTaskIds</c> viene siempre, y vacía en T2.</summary>
public sealed record IncidentResolutionDto(Guid? BatchId, IReadOnlyList<Guid> CreatedTaskIds);
