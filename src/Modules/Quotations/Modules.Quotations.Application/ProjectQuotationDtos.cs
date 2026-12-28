using System.Text.Json;
using System.Text.Json.Serialization;
using BuildingBlocks.Application;

namespace Modules.Quotations.Application;

// Spec 2026-12-15 §2. Las APIs de este repo se construyen como backend for frontend: cada forma se decide por lo que la pantalla
// necesita dibujar, y el motivo se escribe en el DTO, porque desde el backend no se ve la pantalla que lo obligó.

/// <summary>Lo que escribe el líder al crear: el cliente, el nombre del proyecto, lo que pidió el cliente, el líder, el estimador
/// y la fecha prometida. Los campos son nulos para que un cuerpo incompleto sea un 422 de campo y no un error de lectura del JSON.</summary>
public sealed record CreateProjectQuotationRequest(
    Guid? ClientId,
    string? Name,
    string? ClientRequest,
    Guid? LeadMemberId,
    Guid? EstimatorMemberId,
    DateOnly? PromisedOn) : IProjectQuotationHeaderRequest;

/// <summary>Lo mismo sin el cliente: el cliente de una cotización de proyecto no cambia.</summary>
public sealed record UpdateProjectQuotationRequest(
    string? Name,
    string? ClientRequest,
    Guid? LeadMemberId,
    Guid? EstimatorMemberId,
    DateOnly? PromisedOn) : IProjectQuotationHeaderRequest;

/// <summary>Duplicar una cotización (spec 794). Notas BFF: la pantalla sólo pregunta el nombre y el cliente, ya llenos con los del
/// original, así que los dos son opcionales y sin ellos quedan los del original; todo lo demás lo copia el servidor. El
/// <c>clientRequestId</c> lo genera la pantalla al abrir el diálogo, para que un doble clic no cree dos copias.</summary>
public sealed record DuplicateProjectQuotationRequest(Guid? ClientRequestId, string? Name, Guid? CustomerId);

/// <summary>La cabecera que comparten crear y editar, para que las dos validen lo mismo.</summary>
public interface IProjectQuotationHeaderRequest
{
    string? Name { get; }

    string? ClientRequest { get; }

    Guid? LeadMemberId { get; }

    Guid? EstimatorMemberId { get; }
}

/// <summary>
/// El alcance que arma el estimador (mesa 3): fases, ítems sueltos, supuestos y exclusiones, completo, porque la pantalla guarda
/// mientras se escribe y el servidor lo reemplaza entero. Notas BFF: no tiene ningún campo de precio, valor ni tipo de servicio, a
/// propósito: el estimador no los ve ni los manda, y lo que el cuerpo traiga de más lo descarta el deserializador. El precio de una
/// fase y el valor y el tipo de servicio de un ítem se conservan por id de lo ya guardado (CA-3). Los campos son nulos para que un
/// cuerpo incompleto sea un 422 de campo y no un error de lectura del JSON; un nombre o un texto vacíos sí se guardan (D-7), y
/// <c>missing[]</c> del detalle los reporta.
/// </summary>
public sealed record SaveProjectScopeRequest(
    IReadOnlyList<ProjectPlanPhaseRequest?>? Phases,
    IReadOnlyList<ProjectPlanItemRequest?>? Items,
    string? Assumptions,
    string? Exclusions);

/// <summary>Una fase del alcance. El <c>Id</c> lo pone quien arma la pantalla (el mismo en cada guardado): por él se conserva el
/// precio que le puso el líder.</summary>
public sealed record ProjectPlanPhaseRequest(
    Guid? Id, string? Name, bool? Optional, IReadOnlyList<ProjectPlanItemRequest?>? Items)
{
    /// <summary>
    /// Los días hábiles que dura la fase (tarjeta 798): de 1 a 1000; <c>null</c> la deja sin duración y <b>ausente conserva la
    /// guardada</b> de la fase con ese mismo id, que es lo que evita que el frontend anterior, que no la manda, la borre. Por eso es
    /// un <see cref="JsonElement"/> y propiedad, no un <c>int?</c> ni un parámetro del constructor (mismo motivo que
    /// <c>SaveProjectPricingRequest.CutDay</c>): ausente y <c>null</c> llegarían iguales, y el exportador de OpenAPI responde 500 con
    /// un <see cref="JsonElement"/> por defecto en el constructor. <see cref="JsonFieldTypeAttribute"/> es lo que hace que el OpenAPI
    /// lo publique como entero.
    /// </summary>
    [JsonFieldType(typeof(int))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement DurationBusinessDays { get; init; }
}

/// <summary>Un ítem del alcance, con sus horas por rol. Su <c>Id</c> sigue al ítem aunque cambie de fase.</summary>
public sealed record ProjectPlanItemRequest(
    Guid? Id, string? Text, string? Detail, IReadOnlyList<ProjectPlanEstimateRequest?>? Estimates);

public sealed record ProjectPlanEstimateRequest(Guid? RoleId, decimal? Hours);

/// <summary>La nota con la que el líder devuelve la cotización al estimador (mesa 4): qué falta o qué revisar. Es opcional y queda
/// en el historial; nulo es «sin nota».</summary>
public sealed record ReturnToEstimationRequest(string? Note);

/// <summary>
/// El cliente dijo que sí y el líder lo registra (spec 2026-12-15 de aprobación, mesa 5): qué día, por dónde y qué fases opcionales
/// aceptó. Los campos son nulos para que un cuerpo incompleto sea un 422 de campo y no un error de lectura del JSON.
/// <c>Channel</c> viaja por nombre (<c>Phone</c>, <c>Meeting</c>, <c>WhatsApp</c>, <c>Email</c>, <c>Other</c>): <c>Link</c> es de la
/// aprobación del cliente por enlace y aquí no vale. <c>AcceptedOptionalPhaseIds</c> viaja siempre, vacía si no aceptó ninguna: una
/// lista que falta no se confunde con «ninguna».
/// </summary>
public sealed record ApproveProjectQuotationRequest(DateOnly? ApprovedOn, string? Channel, IReadOnlyList<Guid>? AcceptedOptionalPhaseIds);

/// <summary>
/// El cuerpo de la vista previa de la aprobación (tarjeta 526): sólo las fases opcionales que aceptó el cliente, que viajan siempre,
/// vacías si no aceptó ninguna. Admite nulo para que una lista que falta sea un 422 de campo y no un 400 del enlace del cuerpo.
/// </summary>
public sealed record PreviewProjectApprovalRequest(IReadOnlyList<Guid>? AcceptedOptionalPhaseIds);

/// <summary>
/// La cotización de proyecto con plan, completa, tal como la pinta la pantalla (mesas 1 y 3 del prototipo). Notas BFF:
/// <list type="bullet">
/// <item><c>Pricing</c> es <c>null</c> sin <c>projects.manage</c>, nunca omitido ni en cero: el estimador y los demás lectores no ven
/// tarifa, sugerido ni precio por ninguna ruta (CA-2), y la pantalla decide qué dibujar por el <c>null</c>.</item>
/// <item><c>Scope</c> no lleva dinero: sus fases e ítems traen sólo texto y horas. El precio de cada fase y el tipo de servicio y el
/// valor de cada ítem viajan en <c>Pricing</c>, por id.</item>
/// <item><c>Progress</c>, <c>Missing</c> y <c>AllowedActions</c> los calcula el backend: la pantalla no repite la regla de qué
/// falta para pasar a precio ni de qué botón ofrecer. Un total que no cierra se explica con un campo y no con una omisión.</item>
/// <item><c>Stage</c> y <c>Status</c> viajan por nombre (<c>Estimating</c>, <c>Draft</c>): el diccionario lo tiene el frontend.</item>
/// <item><c>TasksAvailable</c> dice si el módulo de soporte está prendido: sin él, la pantalla no ofrece las tareas.</item>
/// <item><c>EstimationTaskId</c> es la tarea de estimación, o <c>null</c> si no hay: con ella el estimador es el responsable de la tarea y
/// el formulario de cabecera lo muestra sin editar, para que el cambio se haga reasignando la tarea en «Tareas». Viaja aquí y no se
/// deduce de la lista de tareas porque la cabecera se pinta antes de pedirla. Viaja <c>null</c> también con el módulo de soporte
/// apagado, aunque la tarea siga guardada: nadie puede reasignarla, así que la cabecera deja cambiar el estimador y guardarlo desenlaza
/// la tarea; la pantalla no necesita conocer la regla del módulo para dejar de bloquear el campo.</item>
/// <item><c>Approval</c> es la aprobación a mano (spec 2026-12-15 de aprobación), o <c>null</c> si no está aprobada; nunca omitido.
/// Viaja a todo lector (<c>projects.read</c>) y no trae montos: lo que se cobra va en <c>Pricing.Milestones</c>, sólo para quien gestiona.
/// <c>RecordedBy</c> es el miembro que la registró y es <c>null</c> sólo en la aprobación por enlace. <c>RecordedByName</c> viaja ya
/// resuelto como <c>LeadName</c> (nombre, o correo si la membresía no tiene nombre) para que la pantalla no cruce ids; es <c>null</c> en
/// la aprobación por enlace y si la membresía ya no está en la empresa. En una aprobada,
/// <c>Pricing.Milestones</c> y <c>Pricing.Support.Milestone</c> son los montos <b>congelados</b> al aprobar (el hito de cada fase
/// opcional aceptada va al final) y <c>Pricing.Totals</c> es el del documento aprobado: la pantalla no recalcula nada.</item>
/// <item><c>CustomerEmail</c> es el correo de la ficha del cliente, el mismo al que saldrá el envío, o <c>null</c> si no tiene (también si
/// es sólo espacios, la regla con la que enviar responde <c>quotation.project.customer_email_required</c>); nunca omitido ni vacío. La
/// consola lo muestra antes de «Enviar» y avisa si falta, en vez de enterarse por el 422. Viaja a todo lector del detalle, como
/// <c>ClientName</c>.</item>
/// <item><c>ProjectId</c> es el proyecto que nació de la cotización, o <c>null</c> si todavía no tiene; nunca omitido. Viaja a todo
/// lector del detalle para que la pantalla elija entre «Crear proyecto» y «Ver proyecto» sin pedir la lista de proyectos.</item>
/// <item><c>ClientResponse</c> es lo que contestó el cliente desde el enlace sin aprobar (spec 792), o <c>null</c> si no hay una
/// respuesta vigente (nunca respondió, ya aprobó, o la cotización se editó o se reenvió); nunca omitido. Viaja a todo lector, como
/// <c>Approval</c>: la pantalla avisa que pidió cambios o rechazó sin leer el historial. <c>AllowedActions</c> no cambia con ella.</item>
/// <item><c>FirstViewedAt</c> y <c>LastViewedAt</c> (spec 796) son cuándo abrió el cliente la página del último envío, o <c>null</c> si
/// nadie la abrió o no hay envío; nunca omitidos. Vuelven a <c>null</c> al reenviar, se conservan al editar, aprobar, anular o vencer
/// (como <c>ClientResponse</c>) y <c>LastViewedAt</c> tiene precisión de un minuto. Viajan a todo lector. Son una señal, no una prueba:
/// un correo que precarga enlaces puede marcarlos. Si al reenviar el proveedor rechaza el correo, la cotización sigue <c>Sent</c> con su
/// <c>SentAt</c> anterior pero sin ningún enlace abierto: las dos viajan <c>null</c> y no salen avisos de seguimiento hasta que se
/// reenvíe.</item>
/// <item><c>Expired</c> (spec 847) dice si la vigencia ya pasó, con la misma regla y el mismo «hoy» de la fila de la lista; nunca omitido
/// ni <c>null</c>. Viaja resuelto porque la pantalla no conoce la zona horaria de la empresa ni sabe si el barrido ya corrió: una enviada
/// puede seguir con <c>Status</c> en <c>Sent</c> y el cliente ya no poder aprobarla desde el enlace. No quita acciones: quien gestiona
/// todavía la puede aprobar a mano o reenviar (<c>AllowedActions</c>). Viaja a todo lector.</item>
/// </list>
/// </summary>
public sealed record ProjectQuotationDto(
    Guid Id,
    string QuotationNumber,
    string Name,
    Guid ClientId,
    string? ClientName,
    string ClientRequest,
    Guid LeadMemberId,
    string? LeadName,
    Guid EstimatorMemberId,
    string? EstimatorName,
    DateOnly? PromisedOn,
    string Stage,
    string Status,
    ProjectPlanScopeDto Scope,
    ProjectPlanPricingDto? Pricing,
    ProjectPlanProgressDto Progress,
    IReadOnlyList<ProjectPlanGapDto> Missing,
    IReadOnlyList<string> AllowedActions,
    bool TasksAvailable,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    long Version,
    bool Expired,
    Guid? EstimationTaskId = null,
    ProjectQuotationApprovalDto? Approval = null,
    DateTimeOffset? SentAt = null,
    string? CustomerEmail = null,
    Guid? ProjectId = null,
    ProjectClientResponseDto? ClientResponse = null,
    DateTimeOffset? FirstViewedAt = null,
    DateTimeOffset? LastViewedAt = null);

/// <summary>La aprobación a mano: qué día dijo que sí el cliente, por dónde (<c>Channel</c> por nombre), quién la registró (id y nombre)
/// y las fases opcionales que aceptó, en el orden del alcance. Sin montos: los lectores sin <c>projects.manage</c> no los ven.</summary>
public sealed record ProjectQuotationApprovalDto(
    DateOnly ApprovedOn, string Channel, Guid? RecordedBy, string? RecordedByName, IReadOnlyList<Guid> AcceptedOptionalPhaseIds);

/// <summary>Fases, ítems sueltos, supuestos y exclusiones. Las listas viajan siempre, vacías si no hay nada: una lista que
/// desaparece obliga a la pantalla a distinguir «sin dato» de «cero».</summary>
public sealed record ProjectPlanScopeDto(
    IReadOnlyList<ProjectPlanPhaseDto> Phases,
    IReadOnlyList<ProjectPlanItemDto> Items,
    string Assumptions,
    string Exclusions);

/// <summary>Una fase como la pinta la pantalla. <c>DurationBusinessDays</c> la ve también quien sólo lee (no es un precio) y es
/// <c>null</c> si no se sabe; es opcional y no sale en <c>missing[]</c>.</summary>
public sealed record ProjectPlanPhaseDto(
    Guid Id, string Name, bool Optional, IReadOnlyList<ProjectPlanItemDto> Items, int? DurationBusinessDays);

public sealed record ProjectPlanItemDto(
    Guid Id, string Text, string? Detail, IReadOnlyList<ProjectPlanEstimateDto> Estimates);

public sealed record ProjectPlanEstimateDto(Guid RoleId, decimal Hours);

/// <summary>El avance en horas, calculado acá para que el total no dependa de lo que la pantalla alcance a sumar. Las horas
/// incluyen las fases opcionales. <c>HoursByRole</c> sale en el orden de los roles de la configuración, con su nombre, para que la
/// pantalla no cruce con otra consulta.</summary>
public sealed record ProjectPlanProgressDto(
    int Phases,
    int Items,
    decimal Hours,
    IReadOnlyList<ProjectPlanRoleHoursDto> HoursByRole,
    int ItemsWithoutEstimate);

public sealed record ProjectPlanRoleHoursDto(Guid RoleId, string RoleName, decimal Hours);

/// <summary>Un hueco de «Para pasarla a precio» o «Para dejarla lista»: el código por nombre, la fase (o <c>null</c> en los ítems sueltos
/// y en los huecos de todo el documento) y cuántos. Nota BFF: <c>MilestonesInvalid</c> existe aparte de <c>MilestonesMissing</c> porque
/// el alcance puede cambiar tras devolver a estimación y el plan de pagos, que sí tiene hitos, ya no cuadra con él (no suma el total, un
/// hito de entrega apunta a una fase que no existe): la pantalla tiene que decir que el plan ya no cuadra, no que falta.</summary>
public sealed record ProjectPlanGapDto(string Code, Guid? PhaseId, int Count);

/// <summary>
/// Lo que sólo ve quien gestiona (spec 2026-12-15 de precio). Notas BFF:
/// <list type="bullet">
/// <item><c>Rates</c> son las tarifas **congeladas** al primer guardado de precio, y las de la configuración mientras no haya precio
/// guardado: cambiar la tarifa de un rol no mueve una cotización con precio guardado (CA-4). El sugerido de un rol, de un ítem y de una
/// fase sale de esas tarifas; incluye las fases opcionales y cada parte es horas por tarifa a dos decimales, así el total es la suma
/// de lo que se ve.</item>
/// <item><c>Totals</c>, <c>Support</c> y <c>Milestones</c> viajan siempre (en cero o vacíos): una colección o un total que desaparece
/// obliga a la pantalla a distinguir «sin dato» de «cero». Todo lo calcula el backend para que la vista previa y el guardado den lo
/// mismo: el IVA de cada hito sale de lo que falta por asignar y la suma cierra con el IVA del documento.</item>
/// <item><c>Totals.TotalWithOptional</c> es **antes de IVA** con las fases opcionales (el 77.500.000 del prototipo), mientras
/// <c>Totals.Total</c> es con IVA y sin opcionales (69.330.000): la pantalla muestra los dos y no suma IVA a lo opcional.</item>
/// <item><c>PricesCurrency</c> es la moneda del documento: la pantalla la manda de vuelta al guardar, y si no coincide con la que queda
/// el guardado es <c>validation.failed</c> en ese campo (los precios nunca se convierten). <c>BillingAccount</c> y <c>ValidUntil</c> son
/// de la cotización y viajan aquí porque el formulario de precio los edita.</item>
/// <item><c>PricingMode</c> y <c>BillingMode</c> son <c>null</c> mientras la cotización no tenga <c>ProjectPricing</c>; pero ese objeto nace también al guardar sólo la vista del cliente (<c>PUT /client-view</c>) antes de cualquier precio, con <c>PerPhase</c> y <c>Fixed</c> por defecto: la vista del cliente vive en él y no se pierde. Entonces salen esos dos valores sin que el líder haya elegido nada; lo que dice si hay precio es <c>missing[]</c> (<c>PriceMissing</c>) y los totales en cero. <c>Items[].Hours</c> y
/// <c>Items[].Suggested</c> le ahorran a la pantalla cruzar el alcance con las tarifas.</item>
/// <item><c>CutDay</c> y <c>AdvanceRequired</c> (tarjeta 637) son las dos condiciones que se acuerdan en el precio: el día del mes
/// (1 a 28) en que se corta el cobro por horas, que sólo existe con <c>BillingMode</c> <c>Executed</c> y es <c>null</c> para «el último
/// día del mes» (no hay otro valor para distinguirlo: la pantalla lo dibuja como «último día»), y si el trabajo espera el anticipo, el
/// hito que se cobra al aprobar. Viajan siempre, aunque no haya precio guardado o la cotización sea anterior (<c>null</c> y
/// <c>false</c>): un booleano que desaparece obligaría a la pantalla a distinguir «sin dato» de «no exige».</item>
/// </list>
/// </summary>
public sealed record ProjectPlanPricingDto(
    IReadOnlyList<ProjectRoleRateDto> Rates,
    decimal SuggestedTotal,
    IReadOnlyList<ProjectPhasePricingDto> Phases,
    IReadOnlyList<ProjectItemPricingDto> Items,
    string? PricingMode,
    decimal? GlobalPrice,
    Guid? DefaultServiceTypeId,
    string? BillingMode,
    int? CutDay,
    bool AdvanceRequired,
    ProjectSupportPricingDto Support,
    IReadOnlyList<ProjectMilestonePricingDto> Milestones,
    QuotationBillingResponse? BillingAccount,
    DateOnly? ValidUntil,
    string PricesCurrency,
    ProjectPricingTotalsDto Totals);

/// <summary>La tarifa de un rol en la moneda de la cotización. <c>RateMissing</c> es <c>true</c> cuando el rol no tiene tarifa en esa moneda ni
/// una congelada: <c>HourlyRate</c> sale en 0 y la pantalla marca el rol en vez de sugerir un precio con una cifra de otra moneda.</summary>
public sealed record ProjectRoleRateDto(
    Guid RoleId, string RoleName, decimal HourlyRate, decimal Hours, decimal Suggested, bool RateMissing);

public sealed record ProjectPhasePricingDto(Guid PhaseId, bool Optional, decimal Hours, decimal Suggested, decimal? Price);

public sealed record ProjectItemPricingDto(
    Guid ItemId, Guid? ServiceTypeId, decimal? Value, decimal Hours, decimal Suggested);

/// <summary>Un hito con lo que cobra: la base antes de IVA partida en gravada y exenta, y el IVA, todo calculado por el backend.
/// <c>Trigger</c> y <c>Unit</c> viajan por nombre.</summary>
public sealed record ProjectMilestonePricingDto(
    Guid Id,
    string Name,
    string Trigger,
    Guid? PhaseId,
    DateOnly? Date,
    string Unit,
    decimal Amount,
    decimal Base,
    decimal TaxableBase,
    decimal ExemptBase,
    decimal TaxAmount);

public sealed record ProjectMilestoneAmountDto(decimal Base, decimal TaxableBase, decimal ExemptBase, decimal TaxAmount);

/// <summary>El soporte posterior del proyecto. <c>Milestone</c> es lo que cobra, con el IVA de su tipo de servicio, y viaja aquí y no en
/// <c>milestones[]</c>: no tiene id ni se edita (siempre se cobra al cierre), y mezclarlo en la lista obligaría a la pantalla a
/// distinguirlo por otro campo. <c>null</c> sin precio.</summary>
public sealed record ProjectSupportPricingDto(
    int Days, decimal? Price, Guid? ServiceTypeId, ProjectMilestoneAmountDto? Milestone);

/// <summary>Los totales del precio, antes de IVA salvo <c>Tax</c> y <c>Total</c>: <c>Base</c> es lo de las fases no opcionales más el
/// soporte, <c>TaxableBase</c> y <c>ExemptBase</c> la parten por si el IVA se cobra, <c>Tax</c> es el IVA del documento y
/// <c>Total</c> la base más el IVA. Las retenciones no entran.</summary>
public sealed record ProjectPricingTotalsDto(
    decimal Base,
    decimal TaxableBase,
    decimal ExemptBase,
    decimal Tax,
    decimal Total,
    decimal TotalWithOptional,
    decimal Suggested);

/// <summary>
/// Una fila de la lista de cotizaciones de proyecto (mesa 1 del prototipo): lo que la tabla dibuja, con los nombres ya resueltos y
/// el avance de cada fila calculado acá, para que la pantalla no pida un detalle por fila. <c>Pricing</c> es <c>null</c> sin
/// <c>projects.manage</c> (CA-2) y con él trae sólo el sugerido total: el detalle tiene el resto.
/// Notas BFF (spec 777): <c>Total</c> es el total del detalle y es <c>null</c> sin <c>projects.manage</c> o sin un precio guardado.
/// <c>SentAt</c> es el último envío. <c>Overdue</c> y <c>Expired</c> viajan resueltos porque la pantalla no conoce la zona horaria de la
/// empresa ni sabe si el barrido de vencimiento ya corrió. <c>ClientResponse</c> (spec 792) es la respuesta vigente del cliente, o
/// <c>null</c>: la tabla marca la fila que espera al líder sin pedir un detalle por fila. <c>FirstViewedAt</c> y <c>LastViewedAt</c>
/// (spec 796) son los del detalle, para que la tabla diga quién abrió sin abrir cada una.
/// </summary>
public sealed record ProjectQuotationListItemDto(
    Guid Id,
    string QuotationNumber,
    string Name,
    Guid ClientId,
    string? ClientName,
    Guid LeadMemberId,
    string? LeadName,
    string Stage,
    string Status,
    DateOnly? PromisedOn,
    DateTimeOffset CreatedAt,
    ProjectPlanProgressDto Progress,
    ProjectQuotationListPricingDto? Pricing,
    long Version,
    ProjectQuotationAmountDto? Total,
    DateTimeOffset? SentAt,
    DateOnly? ValidUntil,
    bool Overdue,
    bool Expired,
    ProjectClientResponseDto? ClientResponse,
    DateTimeOffset? FirstViewedAt = null,
    DateTimeOffset? LastViewedAt = null);

/// <summary>Un monto con su moneda (la de la cotización).</summary>
public sealed record ProjectQuotationAmountDto(decimal Amount, string Currency);

/// <summary><c>RateMissing</c> es <c>true</c> si algún rol con horas no tiene tarifa en la moneda de la cotización: <c>SuggestedTotal</c> es entonces
/// parcial (ese rol suma 0) y la lista tiene que decirlo sin abrir la cotización.</summary>
public sealed record ProjectQuotationListPricingDto(decimal SuggestedTotal, bool RateMissing);

/// <summary>Una página de la lista y el total que la pantalla necesita para paginar: un conteo de cotizaciones, no de dinero.</summary>
public sealed record ProjectQuotationPage(
    IReadOnlyList<ProjectQuotationListItemDto> Items, int Total, int Page, int PageSize);

/// <summary>
/// Un comentario del hilo de la cotización (mesas 3 y 4), con el autor ya nombrado y sus archivos en el orden en que se mandaron.
/// Notas BFF: <c>Files</c> viaja siempre, vacía si no hay adjuntos, con el nombre, el tipo y el tamaño ya guardados, para que la pantalla
/// pinte el chip sin pedir cada archivo a Storage; <c>AuthorName</c> es nulo sólo si la membresía ya no existe. La lista va del más
/// nuevo al más viejo y completa (sin paginar): es el orden en que el hilo se lee.
/// </summary>
public sealed record ProjectQuotationCommentDto(
    Guid Id,
    Guid AuthorMemberId,
    string? AuthorName,
    string Text,
    DateTimeOffset CreatedAt,
    IReadOnlyList<ProjectQuotationCommentFileDto> Files);

public sealed record ProjectQuotationCommentFileDto(Guid FileId, string Name, string MimeType, long SizeBytes);

/// <summary>Lo que se manda para comentar. <c>FileIds</c> son subidas que se abrieron y se completaron para esta misma cotización, en
/// el orden en que el comentario las muestra. Los campos son nulos para que un cuerpo incompleto sea un 422 de campo y no un error de
/// lectura del JSON.</summary>
public sealed record AddProjectCommentRequest(string? Text, IReadOnlyList<Guid>? FileIds);

/// <summary>Lo que el navegador está por subir, para abrir la sesión antes del PUT.</summary>
public sealed record ProjectCommentAttachmentRequest(string? Name, string? MimeType, long? SizeBytes);

/// <summary>La sesión de subida: la URL firmada (absoluta) y las cabeceras, que el navegador manda tal cual en el PUT porque van
/// firmadas. No hay clave de subida: el dueño del archivo es la cotización y el servidor lo deriva.</summary>
public sealed record ProjectCommentAttachmentSessionDto(
    Guid FileId, string UploadUrl, IReadOnlyDictionary<string, string> Headers);

/// <summary><c>available</c> o <c>rejected</c>: un archivo rechazado no es un error, la pantalla lo dice antes de enviar el comentario.</summary>
public sealed record ProjectCommentAttachmentStatusDto(string Status);

/// <summary>La URL firmada de 5 minutos para bajar un archivo de un comentario.</summary>
public sealed record ProjectCommentDownloadDto(string Url);

/// <summary>La respuesta del cliente desde el enlace de aprobación (spec 792). Nota BFF: <c>Answer</c> viaja por nombre
/// (<c>ChangesRequested</c> o <c>Rejected</c>), el texto es plano y completo (quien lo dibuja lo escapa) y el enlace por el que
/// llegó no sale.</summary>
public sealed record ProjectClientResponseDto(string Answer, string? Comment, DateTimeOffset At)
{
    public static ProjectClientResponseDto? From(Domain.ProjectClientResponse? response) =>
        response is null ? null : new ProjectClientResponseDto(response.Answer.ToString(), response.Comment, response.At);
}
