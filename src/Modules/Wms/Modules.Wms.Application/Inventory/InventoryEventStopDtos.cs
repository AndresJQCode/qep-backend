namespace Modules.Wms.Application;

/// <summary>Una línea de lo que el evento llevaba: lo que la persona tiene que ajustar a mano si lo descarta. <c>ProductName</c>,
/// <c>VariantCode</c> y <c>BaseUom</c> viajan resueltos (mismo origen y mismos defaults que <c>MovementDto</c>) porque la pantalla no
/// cruza con el catálogo: una variante borrada viaja con el nombre y el código vacíos, y sin perfil la unidad base es la por defecto.</summary>
public sealed record InventoryEventStopLineDto(
    Guid LineId, Guid? VariantId, decimal Quantity, string ProductName, string VariantCode, string BaseUom);

/// <summary>
/// Una fila de la bandeja de eventos de inventario detenidos. Los estados viajan con su nombre (<c>Stopped</c>, <c>Retried</c>,
/// <c>Discarded</c>) porque el diccionario lo tiene el frontend; <c>ErrorMessage</c> es un error interno, por eso todo esto exige
/// <c>wms.inventory_event.manage</c>.
/// <c>ResolvedByName</c> (también en el detalle y en la historia) sale del padrón de miembros y es <c>null</c> mientras nadie la
/// resolvió o si la membresía ya no tiene nombre: la pantalla no cruza con el padrón, y mostrar el <c>ResolvedByMemberId</c> crudo no sirve.
/// </summary>
public sealed record InventoryEventStopSummaryDto(
    Guid Id,
    string DocumentType,
    Guid DocumentId,
    string EventName,
    int Attempts,
    string ErrorType,
    string ErrorMessage,
    DateTimeOffset StoppedAt,
    string Status,
    DateTimeOffset? ResolvedAt,
    Guid? ResolvedByMemberId,
    string? ResolvedByName,
    string? ResolutionReason);

/// <summary>Cuántas detenciones hay en cada estado. Un objeto de tres campos y no una lista: el que no tiene filas viaja en cero y la
/// pantalla no necesita conocer el enum del backend para dibujar su pestaña.</summary>
public sealed record InventoryEventStopCountsDto(int Stopped, int Retried, int Discarded);

/// <summary><c>Counts</c> cuenta todo el tenant, no sólo lo que deja pasar el filtro: las pestañas se dibujan con ellos.</summary>
public sealed record InventoryEventStopPageDto(
    IReadOnlyList<InventoryEventStopSummaryDto> Items, int Page, int PageSize, int TotalCount, InventoryEventStopCountsDto Counts);

/// <summary>Una detención del mismo mensaje (la más vieja primero): un reintento que volvió a fallar deja otra.</summary>
public sealed record InventoryEventStopHistoryDto(
    Guid Id,
    DateTimeOffset StoppedAt,
    int Attempts,
    string Status,
    DateTimeOffset? ResolvedAt,
    Guid? ResolvedByMemberId,
    string? ResolvedByName,
    string? ResolutionReason);

/// <summary>El detalle: la fila, las líneas que llevaba el evento (vacías si el outbox ya no conserva el mensaje) y la historia de
/// acciones sobre el mensaje, para decidir entre reintentar y descartar sin ir a la base.</summary>
public sealed record InventoryEventStopDto(
    Guid Id,
    string DocumentType,
    Guid DocumentId,
    string EventName,
    int Attempts,
    string ErrorType,
    string ErrorMessage,
    DateTimeOffset StoppedAt,
    string Status,
    DateTimeOffset? ResolvedAt,
    Guid? ResolvedByMemberId,
    string? ResolvedByName,
    string? ResolutionReason,
    IReadOnlyList<InventoryEventStopLineDto> Lines,
    IReadOnlyList<InventoryEventStopHistoryDto> History);

/// <summary>Lo que quedó sin aplicar al descartar: el documento, el evento y sus líneas. Va aparte del detalle para que la pantalla
/// pueda mostrarlo tal cual («ajusta esto a mano») sin saber qué campos del detalle sirven para eso.</summary>
public sealed record InventoryEventNotAppliedDto(
    string DocumentType, Guid DocumentId, string EventName, IReadOnlyList<InventoryEventStopLineDto> Lines);

/// <summary>La respuesta de descartar: la detención ya <c>Discarded</c> y lo que el inventario no recibió.</summary>
public sealed record InventoryEventStopDiscardedDto(InventoryEventStopDto Stop, InventoryEventNotAppliedDto NotApplied);

/// <summary>El motivo es obligatorio (hasta 500 caracteres): ausente llega <c>null</c> y lo atrapa el validador.</summary>
public sealed record DiscardInventoryEventStopRequest(string? Reason);
