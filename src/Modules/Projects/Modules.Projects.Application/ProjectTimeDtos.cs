namespace Modules.Projects.Application;

// Las APIs de este módulo son backend for frontend (ver ProjectBoardDtos.cs): la forma de cada respuesta es la que la sección Tiempo y la
// tarjeta del cronómetro dibujan, y el motivo de cada decisión discutible va en el DTO. Ningún DTO de este archivo trae un valor en pesos:
// el tiempo no lo tiene en esta entrega.

/// <summary>
/// El cuerpo de <c>POST</c> y <c>PUT</c> de un registro de tiempo, tal como llega por el cable. Todo es anulable para que la ausencia de
/// un campo sea 422 <c>validation.failed</c> con su clave en <c>errors</c> (<c>date</c>, <c>minutes</c>) y no un 400 del binding, que es el
/// único 422 que el formulario sabe leer para marcar el input. <c>Date</c> es la fecha local del tenant. El <c>PUT</c> manda el cuerpo entero
/// (la pantalla manda lo que tiene), y unos <c>Minutes</c> iguales a los guardados no se validan contra el tope de 1440: así la pantalla
/// corrige la nota de un registro del cronómetro de más de 1440 minutos sin inventar minutos. Los minutos que cambian sí quedan entre 1 y 1440.
/// </summary>
public sealed record TimeEntryWriteRequest(DateOnly? Date, int? Minutes, string? Note);

/// <summary>
/// Los registros de una historia y su total. La colección que se edita vuelve entera y en orden: <c>GET</c>, <c>POST</c>, <c>PUT</c> y
/// <c>DELETE</c> la devuelven, y la sección Tiempo repinta la lista y el total sin un segundo viaje. <c>TotalMinutes</c> lo suma el
/// servidor: la pantalla no suma.
/// </summary>
public sealed record TimeEntryListDto(IReadOnlyList<TimeEntryDto> Items, int TotalMinutes);

/// <summary>
/// Un registro de tiempo. <c>MemberName</c> viene resuelto (o «Sin nombre») para que la pantalla no cruce ids, y <c>Source</c> viaja por
/// nombre (<c>Timer</c>, <c>Manual</c>). <c>CanEdit</c> dice si quien lo pide puede editarlo o borrarlo —el autor con <c>projects.work</c>
/// o quien gestiona, y con el proyecto activo—, para que la pantalla no replique la regla del autor ni la del estado.
/// </summary>
public sealed record TimeEntryDto(
    Guid Id, Guid MemberId, string MemberName, DateOnly Date, int Minutes, string? Note, string Source, bool CanEdit);

/// <summary>
/// El cronómetro corriendo de quien llama: <c>GET /projects/timer</c> y arrancar. <c>StoryKey</c> (HU-n), los nombres del proyecto y de la
/// historia vienen resueltos para que el aviso global del cronómetro se dibuje sin abrir el tablero.
/// </summary>
public sealed record RunningTimerDto(
    Guid ProjectId, string ProjectName, Guid StoryId, string StoryKey, string StoryTitle, DateTimeOffset StartedAt);

/// <summary>
/// Detener: el registro creado y los minutos que la historia suma ahora (<c>StoryLoggedMinutes</c>), para que la tarjeta del tablero
/// repinte sus horas sin releer el tablero.
/// </summary>
public sealed record StoppedTimerDto(
    Guid ProjectId, Guid StoryId, Guid TimeEntryId, DateOnly Date, int Minutes, int StoryLoggedMinutes);

/// <summary>
/// El cronómetro de quien lee el tablero, sólo si corre en una historia de <b>este</b> proyecto: la tarjeta lo pinta corriendo. Uno que
/// corre en otro proyecto no tiene sentido sobre este tablero y lo da <c>GET /projects/timer</c>.
/// </summary>
public sealed record MyRunningTimerDto(Guid StoryId, DateTimeOffset StartedAt);
