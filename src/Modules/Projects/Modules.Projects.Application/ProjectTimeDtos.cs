namespace Modules.Projects.Application;

// Las APIs de este módulo son backend for frontend (ver ProjectBoardDtos.cs): la forma de cada respuesta es la que la sección Tiempo y la
// tarjeta del cronómetro dibujan, y el motivo de cada decisión discutible va en el DTO. Tarjeta 647: sólo <c>ProjectTimeEntryItemDto</c> y
// <c>ProjectTimeEntryPageDto</c> traen un valor en pesos (<c>Value</c>, <c>Currency</c>), y siempre <c>null</c> sin <c>projects.billing.manage</c>;
// el resto del tiempo (los registros de una historia, el cronómetro) no tiene valor.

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
/// o quien gestiona, y con el proyecto activo y el registro sin cobrar—, para que la pantalla no replique la regla del autor ni la del
/// estado. Tarjeta 647: <c>Billable</c> dice si entra al cobro («Hora no facturable» es <c>false</c>) y <c>Billed</c> si un cobro confirmado,
/// facturado o pagado ya lo reclama; con <c>Billed</c> el registro no se edita ni se borra, y <c>CanEdit</c> ya viene en <c>false</c>. Ninguno de los
/// dos lleva dinero ni el id del cobro: el valor vive sólo en la tabla «Horas».
/// </summary>
public sealed record TimeEntryDto(
    Guid Id,
    Guid MemberId,
    string MemberName,
    DateOnly Date,
    int Minutes,
    string? Note,
    string Source,
    bool CanEdit,
    bool Billable,
    bool Billed);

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

/// <summary>
/// Una hora del proyecto tal como la tabla «Horas» la dibuja (tarjeta 647). La historia viene resuelta (<c>StoryKey</c> HU-n y su título) y también la
/// persona (o «Sin nombre»), para que la pantalla no cruce ids ni pida el tablero. <c>State</c> viaja por nombre (<c>Unbilled</c>, <c>InDraft</c>,
/// <c>Billed</c>, <c>NonBillable</c>): lo deriva el servidor y la pantalla no replica la regla del cobro. <c>ChargeId</c> sólo viaja con
/// <c>InDraft</c> y <c>Billed</c>. <c>Value</c> es <c>null</c> sin <c>projects.billing.manage</c>, y también con él si la persona no tiene rol en el
/// proyecto o su tarifa no es comparable con la moneda del proyecto (<c>ProjectMemberRates</c>): la pantalla dibuja un guion y no un cero.
/// </summary>
public sealed record ProjectTimeEntryItemDto(
    Guid Id,
    Guid StoryId,
    string StoryKey,
    string StoryTitle,
    Guid MemberId,
    string MemberName,
    DateOnly Date,
    int Minutes,
    string? Note,
    bool OutOfScope,
    string State,
    Guid? ChargeId,
    decimal? Value);

/// <summary>
/// Una página de las horas de un proyecto. <c>Total</c> es el de todo el filtro, no el de la página, para que la pantalla pagine sin sumar.
/// <c>Currency</c> (la del proyecto) y los <c>Value</c> de los ítems viajan sólo con <c>projects.billing.manage</c>; sin él, ambos son <c>null</c>.
/// </summary>
public sealed record ProjectTimeEntryPageDto(
    IReadOnlyList<ProjectTimeEntryItemDto> Items, int Total, int Page, int PageSize, string? Currency);
