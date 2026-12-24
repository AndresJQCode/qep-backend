namespace Modules.Quotations.Application;

// Spec 2026-12-15 §2. Las APIs de este repo se construyen como backend for frontend: cada forma se decide por lo que la pantalla
// necesita dibujar, y el motivo se escribe en el DTO, porque desde el backend no se ve la pantalla que lo obligó.

/// <summary>
/// Lo que escribe el líder al generar una tarea desde la cotización. Notas BFF: <c>ClientRequestId</c> es obligatorio y lo genera la
/// pantalla una vez por formulario abierto, para que reintentar un envío fallido (la respuesta se perdió) devuelva la misma tarea y no
/// una segunda; sin él, dos clics serían dos tareas. <c>IsEstimation</c> es obligatorio y explícito: marca la tarea cuyo responsable
/// pasa a ser el estimador, y la pantalla la ofrece una sola vez. Los campos son nulos para que un cuerpo incompleto sea un 422 de
/// campo y no un error de lectura del JSON.
/// </summary>
public sealed record CreateProjectTaskRequest(
    Guid? ClientRequestId,
    string? Title,
    string? Detail,
    Guid? AssigneeMemberId,
    DateOnly? DueOn,
    bool? IsEstimation);

/// <summary>
/// La tarea de la cotización tal como la pantalla la pinta en la lista de «Tareas». Notas BFF: <c>State</c> viaja por nombre
/// (<c>Pending</c>, <c>InProgress</c>, <c>Done</c>) y ya traducido desde el estado de Soporte, para que el frontend no conozca los
/// seis de un ticket; <c>DoneAt</c> sólo viene con <c>Done</c>; <c>IsEstimation</c> lo calcula el backend (es la tarea de estimación
/// de esta cotización) para que la pantalla no compare ids. El enlace a la tarea en «Tareas» se arma con <c>Id</c>.
/// </summary>
public sealed record ProjectQuotationTaskDto(
    Guid Id,
    string Number,
    string Title,
    Guid? AssigneeMemberId,
    string? AssigneeName,
    DateOnly? DueOn,
    string State,
    DateTimeOffset? DoneAt,
    bool IsEstimation);

/// <summary>Quien se ofrece como responsable: puede recibir tareas y tiene <c>projects.read</c>.</summary>
public sealed record ProjectTaskAssigneeDto(Guid MemberId, string Name);

/// <summary>
/// La lista de tareas de una cotización con los responsables que se pueden elegir, en una sola respuesta. Notas BFF: <c>Tasks</c> y
/// <c>Assignees</c> viajan siempre, vacías si no hay nada, para que la pantalla no distinga «sin dato» de «cero»; las tareas por número
/// y los responsables por nombre, que es el orden en que se dibujan. Lleva los responsables aquí y no en una ruta aparte porque el
/// formulario de «Generar tarea» los necesita al abrirse, junto con la lista.
/// </summary>
public sealed record ProjectQuotationTasksDto(
    IReadOnlyList<ProjectQuotationTaskDto> Tasks,
    IReadOnlyList<ProjectTaskAssigneeDto> Assignees);
