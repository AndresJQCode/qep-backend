using System.Text.Json;
using System.Text.Json.Serialization;
using BuildingBlocks.Application;

namespace Modules.Projects.Application;

// Las APIs de este módulo son backend for frontend (ver ProjectBoardDtos.cs): la forma de cada respuesta es la que el panel de detalle
// dibuja y el motivo de cada decisión discutible va en el DTO. Ningún DTO de este archivo trae un campo de precio, valor o tarifa.

/// <summary>
/// El cuerpo del <c>PUT</c> de una historia tal como llega por el cable: todo lo obligatorio es anulable para que su ausencia sea un
/// <c>validation.failed</c> con el campo (<c>title</c>, <c>criteria</c>) y no un 400 del binding, que es el único 422 que el formulario
/// sabe leer para marcar el input. <c>Criteria</c> es la lista entera que el formulario repinta: el criterio sin <c>Id</c> es nuevo y el
/// guardado que no viene se quita. <c>ServiceTypeId</c> es opcional y sólo completa o cambia: ausente o <c>null</c> es «no cambia» (nunca
/// lo quita, a diferencia de <c>EpicId</c> y <c>DueDate</c>), porque el frontend anterior no lo envía y su guardado no puede borrar lo que no leyó
/// (tarjeta 643). Una historia del alcance cotizado que ya tiene tipo no lo cambia.
/// </summary>
public sealed record UpdateProjectStoryRequest(
    string? Title,
    string? Description,
    Guid? AssigneeMemberId,
    Guid? EpicId,
    DateOnly? DueDate,
    IReadOnlyList<AcceptanceCriterionRequest>? Criteria,
    Guid? ServiceTypeId = null)
{
    /// <summary>
    /// La fecha de inicio del cronograma (tarjeta 782), como <c>AAAA-MM-DD</c>. <b>Ausente conserva la guardada</b>, para que el frontend
    /// anterior, que no la manda, no la borre; <c>null</c> la borra (a diferencia de <c>DueDate</c>, que ausente también borra). Por eso es un
    /// <see cref="JsonElement"/> y propiedad, no un <c>DateOnly?</c> ni un parámetro del constructor: ausente y <c>null</c> llegarían iguales, y
    /// el exportador de OpenAPI responde 500 con un <see cref="JsonElement"/> por defecto en el constructor. Lo que no es una fecha, o un
    /// inicio posterior a la fecha objetivo, es 422 <c>validation.failed</c> en <c>startDate</c>. <see cref="JsonFieldTypeAttribute"/> es
    /// lo que hace que el OpenAPI lo publique como fecha.
    /// </summary>
    [JsonFieldType(typeof(DateOnly))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement StartDate { get; init; }
}

/// <summary>Un criterio del <c>PUT</c>. <c>Text</c> anulable por la misma razón que el resto: su ausencia marca <c>criteria[n].text</c>.</summary>
public sealed record AcceptanceCriterionRequest(Guid? Id, string? Text, bool Done);

/// <summary><c>Column</c> viaja por nombre (<c>ToDo</c>, <c>InProgress</c>, <c>InReview</c>, <c>Done</c>), como la devuelve el tablero; anulable
/// para que su ausencia sea <c>validation.failed</c> en <c>column</c>.</summary>
public sealed record MoveProjectStoryRequest(string? Column);

/// <summary>
/// El cuerpo del <c>POST</c> de una historia nueva. Todo anulable para que su ausencia sea un <c>validation.failed</c> con el campo
/// (<c>title</c>) y no un 400 del binding. <c>ServiceTypeId</c> es obligatorio en todo proyecto (el tipo define el IVA de las horas al cobrarlas). Si no se envía, un proyecto en
/// blanco toma el tipo por defecto de la configuración, y el frontend anterior, que no lo envía, sigue creando historias; uno con cotización no lo
/// toma y responde 422. La pantalla lo siembra con el tipo de servicio de la épica.
/// </summary>
public sealed record CreateProjectStoryRequest(string? Title, Guid? EpicId, Guid? ServiceTypeId);

/// <summary>El cuerpo de crear o renombrar una épica. <c>Name</c> anulable: su ausencia es un <c>validation.failed</c> con el campo
/// <c>name</c>, el único 422 que el formulario sabe leer para marcar el input.</summary>
public sealed record ProjectEpicWriteRequest(string? Name);

/// <summary>
/// El detalle de una historia tal como el panel lo dibuja. <c>Column</c> y <c>Kind</c> viajan por nombre (el diccionario lo tiene el
/// frontend). <c>AssigneeName</c>, <c>ActorName</c>, <c>PhaseName</c>, <c>ServiceTypeName</c> y los nombres de <c>From</c>/<c>To</c> de una
/// asignación vienen resueltos para que el panel no cruce ids. <c>QuotedItem</c> es <c>null</c> explícito (no se omite) en una historia
/// sin ítem cotizado: así el panel esconde «Ítem cotizado» sin saber de dónde nace la historia. Los criterios llegan en orden y la
/// colección que se edita vuelve entera, que es lo que el formulario repinta. La actividad llega de la más nueva a la más vieja, que es
/// como se dibuja. <c>AllowedActions</c> dice qué puede hacer quien lo pide, para que el panel no replique la regla de permisos ni la de estado: con el proyecto
/// pausado viaja vacía (mover, editar, registrar tiempo y borrar responderían 422 <c>paused</c>), aunque el usuario tenga el permiso; <c>LogTime</c>
/// (después de <c>EditStory</c>, con <c>projects.work</c>) es la acción que habilita el cronómetro y el registro a mano de la sección Tiempo.
/// <c>PausedActions</c> viaja siempre, vacía (<c>[]</c>, nunca <c>null</c> ni omitida) con el proyecto activo; con el proyecto pausado trae lo que
/// <c>AllowedActions</c> ofrecería con el proyecto activo (con <c>DeleteStory</c> sólo si se podría borrar), con los mismos nombres: la pantalla
/// dibuja esos controles apagados con su motivo y no replica la regla de permisos ni la de borrado.
/// <c>Version</c> es la versión del proyecto que protege las escrituras (la del <c>If-Match</c>): viaja también en el cuerpo, además del
/// <c>ETag</c>, porque la SPA vive en otro origen y la política CORS no expone el <c>ETag</c>; así el panel manda el siguiente
/// <c>If-Match</c> sin releer el tablero (mismo patrón que <c>ProjectBoardDto.Version</c> y <c>ProjectQuotationDto.Version</c>).
/// Desviación del contrato: campo <c>version</c> añadido al cuerpo de la historia. <c>ServiceTypeId</c> y <c>ServiceTypeName</c> son los de
/// la historia, salvo que ya vengan en el ítem cotizado (<c>null</c> explícito entonces: su tipo sigue en <c>QuotedItem.ServiceTypeName</c>); una cotizada
/// cuyo ítem no traía tipo lo muestra aquí una vez completado, y una historia vieja sin tipo lleva <c>null</c> en los dos; el nombre
/// viene resuelto, archivados incluidos, para que el panel no cruce ids.
/// </summary>
public sealed record ProjectStoryDetailDto(
    Guid Id,
    string Key,
    string Title,
    string? Description,
    string Column,
    Guid? EpicId,
    Guid? AssigneeMemberId,
    string? AssigneeName,
    DateOnly? StartDate,
    DateOnly? DueDate,
    bool OutOfScope,
    Guid? ServiceTypeId,
    string? ServiceTypeName,
    StoryQuotedItemDto? QuotedItem,
    IReadOnlyList<AcceptanceCriterionDto> Criteria,
    IReadOnlyList<StoryActivityDto> Activity,
    IReadOnlyList<string> AllowedActions,
    IReadOnlyList<string> PausedActions,
    long Version);

/// <summary>El ítem de la cotización del que nació la historia, tal como se aprobó (no cambia al editarla). <c>PhaseName</c> es <c>null</c>
/// en un ítem suelto, que no tiene fase; <c>ServiceTypeName</c> es <c>null</c> sin tipo de servicio o si ya no existe.</summary>
public sealed record StoryQuotedItemDto(string Text, string? Detail, string? PhaseName, string? ServiceTypeName);

public sealed record AcceptanceCriterionDto(Guid Id, string Text, bool Done);

/// <summary>Una fila de la actividad. <c>From</c>/<c>To</c> son los nombres de columna en un movimiento y el nombre del miembro en una
/// asignación (<c>null</c> es «sin asignar»); en una creación o una edición van <c>null</c>.</summary>
public sealed record StoryActivityDto(DateTimeOffset At, string ActorName, string Kind, string? From, string? To);
