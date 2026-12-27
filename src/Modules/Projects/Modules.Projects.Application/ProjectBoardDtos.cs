namespace Modules.Projects.Application;

// Las APIs de este módulo son backend for frontend: la forma de cada respuesta es la que la pantalla dibuja, y el motivo de cada decisión
// discutible va en el DTO, porque desde acá no se ve la pantalla que la obligó. Ningún DTO de este archivo trae un campo de precio, valor
// o tarifa: el proyecto copia el alcance aprobado sin precios, y quien lee el tablero no tiene por qué verlos. Una sola excepción
// (tarjeta 638): ProjectAdvanceHoldDto lleva el porcentaje, el monto y la moneda del anticipo pendiente, y sólo con projects.billing.manage.

/// <summary>
/// El cuerpo de <c>POST /from-quotation</c> tal como llega por el cable: todo anulable para que un campo ausente responda 422
/// <c>validation.failed</c> con su clave en <c>errors</c> (<c>name</c>, <c>quotationId</c>, <c>responsibleMemberId</c>), el único 422 que
/// el formulario sabe leer para marcar el input, y no un 400 del binding.
/// </summary>
public sealed record CreateProjectFromQuotationRequest(Guid? QuotationId, string? Name, Guid? ResponsibleMemberId);

/// <summary>
/// La pantalla de proyectos: la lista y, en la misma respuesta, las cotizaciones aprobadas que esperan su proyecto.
/// <c>QuotationsWithoutProject</c> viaja <c>null</c> (no se omite ni va vacío) sin <c>projects.manage</c>: así la pantalla esconde el
/// bloque sin conocer el permiso. Es la misma respuesta porque la pantalla los pinta juntos y un segundo viaje sólo la haría parpadear.
/// </summary>
public sealed record ProjectListDto(
    IReadOnlyList<ProjectListItemDto> Items,
    IReadOnlyList<QuotationWithoutProjectDto>? QuotationsWithoutProject);

/// <summary>
/// Una fila de la lista. <c>Status</c> viaja por nombre (<c>Active</c>, <c>Paused</c>, <c>Closed</c>, <c>Cancelled</c>): el diccionario lo tiene el frontend.
/// La lista se filtra por <c>?status=Active|Paused|Closed|Cancelled|Finished</c> (<c>Finished</c> junta los dos terminados); sin filtro, sólo los
/// vivos. <c>ClosedOn</c>, <c>ClosingNote</c>, <c>CancelledAt</c> y <c>CancelReason</c> (tarjeta 804) viajan siempre, <c>null</c> en uno vivo: la
/// pantalla dibuja cuándo y por qué terminó sin abrir cada proyecto (BFF). Los conteos
/// <c>StoriesDone</c>, <c>StoriesTotal</c> y <c>EpicsTotal</c> los calcula el servidor porque la lista no trae las historias, y la barra
/// de avance no se puede armar sin ellas. <c>ResponsibleName</c> viene resuelto para que la pantalla no cruce ids. <c>WaitingAdvance</c>
/// (tarjeta 638) es si el proyecto espera el anticipo (ninguna historia entra a «En progreso» hasta que se pague o se quite la exigencia): un sí
/// o no, sin dinero y para cualquiera con <c>projects.read</c>; en un proyecto cerrado o cancelado es <c>false</c> (tarjeta 835). Lo calcula el servidor para toda la lista en un
/// solo lote, porque la pantalla no tiene los cobros ni el plan para decidirlo, y la lista lo filtra por <c>?waitingAdvance=true|false</c>.
/// <c>LoggedMinutes</c>, <c>EstimatedMinutes</c> y <c>HoursStatus</c> (consumo de horas, tarjeta 790) son los del proyecto, como en el tablero:
/// la pantalla no tiene la foto del alcance ni debe repetir los umbrales (BFF). Sin cotización, <c>EstimatedMinutes</c> y <c>HoursStatus</c> son
/// <c>null</c>. También lo son en un proyecto cuyo alcance guardado no se puede leer o cuyo estimado no se puede calcular (tarjeta 812): sale en
/// la lista, para que un dato roto no la tumbe, y el error queda registrado. La lista se filtra por <c>?hoursStatus=OnTrack|AtRisk|Over</c>. No es
/// dinero.
/// <c>Support</c> (tarjeta 806, <see cref="ProjectSupportTermDto"/>) es el plazo de soporte, como en el tablero; <c>null</c> sin soporte
/// cotizado, cancelado o con el plan ilegible.
/// </summary>
public sealed record ProjectListItemDto(
    Guid Id,
    string Name,
    string CustomerName,
    Guid? QuotationId,
    string? QuotationNumber,
    string ResponsibleName,
    string Status,
    int StoriesDone,
    int StoriesTotal,
    int EpicsTotal,
    bool WaitingAdvance,
    int LoggedMinutes,
    int? EstimatedMinutes,
    string? HoursStatus,
    DateOnly? ClosedOn,
    string? ClosingNote,
    DateTimeOffset? CancelledAt,
    string? CancelReason,
    ProjectSupportTermDto? Support);

/// <summary>Una cotización de proyecto aprobada que todavía no tiene proyecto. El nombre del cliente viene resuelto (no se cruza en la pantalla).</summary>
/// <param name="Name">El nombre del plan de la cotización, obligatorio en Quotations. Si faltara, el adaptador
/// (<c>ProjectsQuotationSource.ListApprovedAsync</c>) manda el número de la cotización: es una red defensiva y no un caso de la pantalla,
/// porque el filtro de cotizaciones con plan ya excluye las que no lo tienen.</param>
public sealed record QuotationWithoutProjectDto(Guid Id, string Number, string Name, string CustomerName);

/// <summary>
/// Lo que la pantalla de crear muestra antes de confirmar: las épicas y las historias que nacerán y las fases opcionales que el cliente no
/// aceptó (no son épica). <c>LeadMemberId</c> es el líder de la cotización sólo si puede ser responsable (<c>projects.work</c> o
/// <c>projects.manage</c>), para preseleccionarlo; <c>null</c> si no, y la pantalla deja el selector vacío. Los ítems sueltos (fuera de
/// toda fase) viajan aparte, en <c>LooseStories</c>, porque nacen como historias sin épica; la pantalla los necesita para no mostrar menos
/// historias de las que se crean (BFF). Viaja siempre, vacía sin ninguno (tarjeta 872).
/// </summary>
/// <param name="Name">El nombre del plan de la cotización, que Quotations exige. Sin nombre de plan la vista previa usa el número de la
/// cotización (<c>facts.Name ?? facts.Number</c>): es una red defensiva y no un caso de la pantalla, porque la compuerta
/// (<c>ProjectQuotationGate</c>, 422 sin plan) y el filtro de cotizaciones con plan ya excluyen una cotización sin plan.</param>
public sealed record ProjectPreviewDto(
    string QuotationNumber,
    string Name,
    string CustomerName,
    Guid? LeadMemberId,
    IReadOnlyList<ProjectPreviewEpicDto> Epics,
    IReadOnlyList<ProjectPreviewPhaseDto> ExcludedOptionalPhases,
    IReadOnlyList<ProjectPreviewStoryDto> LooseStories);

public sealed record ProjectPreviewEpicDto(Guid PhaseId, string Name, IReadOnlyList<ProjectPreviewStoryDto> Stories);

public sealed record ProjectPreviewStoryDto(Guid ItemId, string Title);

public sealed record ProjectPreviewPhaseDto(Guid PhaseId, string Name);

/// <summary>
/// El tablero de un proyecto, entero: las épicas por <c>Position</c> y las historias por <c>Number</c>, que es el orden en que la pantalla
/// las dibuja. <c>Status</c> y <c>Column</c> viajan por nombre. <c>ResponsibleName</c> y <c>AssigneeName</c> vienen resueltos para que la
/// pantalla no cruce ids; <c>AssigneeName</c> es <c>null</c> sin asignado. <c>LoggedMinutes</c> son los minutos registrados en la historia, sumados por el servidor en
/// una sola consulta agrupada: el tablero no trae los registros, y pedirlos por historia sería una lectura por cada una (N+1). <c>MyRunningTimer</c> es el cronómetro de quien lee el
/// tablero y viaja siempre (<c>null</c> sin cronómetro, nunca se omite): sólo si corre en una historia de <b>este</b> proyecto, para que la
/// tarjeta lo pinte corriendo; uno que corre en otro proyecto no tiene sentido sobre este tablero y lo da <c>GET /projects/timer</c>.
/// <c>AllowedActions</c> dice qué puede hacer quien lo pide, para que la pantalla no replique la regla de permisos: <c>MoveStory</c>,
/// <c>EditStory</c> y <c>LogTime</c> (arrancar el cronómetro o registrar a mano) con <c>projects.work</c>, más <c>CreateStory</c>, <c>CreateEpic</c>, <c>RenameEpic</c> y <c>AddOptionalPhase</c> con
/// <c>projects.manage</c>, en ese orden; después <c>Update</c> (cambiar el nombre y el responsable), con <c>projects.manage</c>; vacía sin ninguno. Borrar una historia (<c>DeleteStory</c>) se decide por historia y viaja en su detalle. Borrar una historia y
/// crear o renombrar una épica devuelven este mismo tablero entero: la pantalla que escribe es el tablero, y con él recibe la versión nueva
/// (<c>Version</c>, que la SPA lee del cuerpo porque CORS no expone el <c>ETag</c>), el <c>OutOfScopeCount</c> recalculado y las épicas en
/// orden, que es lo que repinta, sin un segundo viaje. <c>StoriesDone</c> y <c>StoriesTotal</c> los cuenta el servidor para la línea «N de M
/// historias hechas», con la misma regla que la lista (columna Hecha), para que la pantalla no repita cuál columna cuenta como hecha; los dos
/// viajan siempre, en cero si el proyecto no tiene historias. En un proyecto en blanco (sin cotización detrás) <c>QuotationId</c> y
/// <c>QuotationNumber</c> viajan <c>null</c>: la pantalla decide si muestra «Ver alcance cotizado» por <c>QuotationId</c>, porque no hay una
/// acción en <c>AllowedActions</c> para eso y así no replica la regla de cómo nació el proyecto. <c>AvailableOptionalPhases</c> son las fases
/// opcionales de la cotización que todavía no están en el proyecto, para el bloque «agregar una fase»: viaja siempre, vacía (<c>[]</c>, nunca
/// <c>null</c> ni omitida) en un proyecto en blanco o cuando no queda ninguna, para que la pantalla esconda el bloque por la lista sin conocer
/// cómo nació el proyecto; viaja también a quien sólo lee (<c>quoted-scope</c> ya muestra esas fases a <c>projects.read</c>) y qué puede hacer
/// cada quien lo dice <c>AllowedActions</c>. Agregar una fase opcional, editar el proyecto, pausar y reanudar devuelven este mismo tablero entero.
/// <c>PausedAt</c> y <c>PausedByName</c> viajan siempre (nunca se omiten): <c>null</c> con el proyecto <c>Active</c>; con <c>Paused</c>, la fecha de
/// la pausa y el nombre visible de quien pausó, para que la pantalla dibuje «Pausado por X el …» sin cruzar ids (BFF). <c>PausedByName</c> es
/// <c>null</c> si se pausó sin membresía y «Sin nombre» si la membresía ya no tiene nombre, como el
/// responsable: así la pantalla distingue «sin quién» de «ya no está». <c>PausedActions</c> viaja siempre, vacía (<c>[]</c>, nunca <c>null</c> ni
/// omitida) con el proyecto <c>Active</c>; con <c>Paused</c> trae lo que <c>AllowedActions</c> ofrecería con el proyecto activo, sin <c>Pause</c> ni
/// <c>Update</c> (esa ya está permitida), con los mismos nombres y según los permisos de quien lo pide. La pantalla dibuja esos controles apagados con su motivo en vez de esconderlos, y
/// sin esta lista tendría que copiar la regla de permisos en el cliente (BFF); <c>AllowedActions</c> sigue diciendo qué se puede hacer ahora.
/// <c>BillingMode</c> (<c>Fixed</c> o <c>Executed</c>, por nombre; un proyecto en blanco es <c>Executed</c>) y <c>AdvanceHold</c> (tarjeta 638,
/// <see cref="ProjectAdvanceHoldDto"/>) viajan siempre y los ve cualquiera con <c>projects.read</c>: la pantalla escribe «Por lo ejecutado» o
/// «Precio fijo» y dibuja el aviso del anticipo sin pedir Cobros. Esperar el anticipo no pausa el proyecto ni cambia <c>AllowedActions</c>: mover
/// a «En progreso» responde 422 <c>advance_unpaid</c> y el aviso explica por qué.
/// <c>LoggedMinutes</c>, <c>EstimatedMinutes</c> y <c>HoursStatus</c> (consumo de horas, tarjeta 790) viajan siempre, en el tablero y en cada
/// épica: la pantalla no tiene la foto del alcance ni debe repetir los umbrales (BFF). Sólo cuentan las historias dentro del alcance; la raíz
/// incluye las que no tienen épica y los ítems sueltos, así que las épicas no suman la raíz. <c>HoursStatus</c> viaja por nombre
/// (<c>OnTrack</c>, <c>AtRisk</c>, <c>Over</c>) y es <c>null</c>, como <c>EstimatedMinutes</c>, sin estimado. No es dinero.
/// <c>ClosedOn</c>, <c>ClosingNote</c>, <c>CancelledAt</c> y <c>CancelReason</c> (tarjeta 804) viajan siempre, <c>null</c> en un proyecto vivo: la
/// pantalla muestra la fecha y el motivo del estado sin otra lectura. <c>ClosingMilestones</c> son los nombres de los hitos que cerrar dejaría
/// cobrables ahora, para que el diálogo de cerrar avise sin conocer el plan ni los cobros (BFF); sin montos, porque el tablero no muestra dinero.
/// Viaja siempre: <c>[]</c> sin <c>projects.manage</c>, con el proyecto terminado o si no hay ninguno. Cuántas historias faltan ya lo dicen
/// <c>StoriesDone</c> y <c>StoriesTotal</c>.
/// <c>Support</c> (tarjeta 806, <see cref="ProjectSupportTermDto"/>) viaja siempre: <c>null</c> sin soporte cotizado o en un proyecto cancelado.
/// </summary>
/// <param name="AllowedActions">El estado manda sobre el permiso: con el proyecto pausado sólo trae <c>Update</c>, <c>Resume</c>, <c>Close</c> y
/// <c>Cancel</c> (con <c>projects.manage</c>), sin ninguna escritura de historias, épicas ni fases (lo que se podría hacer al reanudar viaja en
/// <c>PausedActions</c>). Activo: vacía sin <c>projects.work</c> ni <c>projects.manage</c>; <c>Update</c>, <c>Pause</c>, <c>Close</c> y
/// <c>Cancel</c> van al final, con <c>projects.manage</c>. Nació en el contrato que el owner aprobó el
/// 2026-12-18 en la necesidad https://trello.com/c/Xz3nDjlk: <c>MoveStory</c> y <c>EditStory</c> con <c>projects.work</c>; <c>CreateStory</c>,
/// <c>CreateEpic</c> y <c>RenameEpic</c> con <c>projects.manage</c> (nombres que el contrato no fija y la pantalla necesita); <c>LogTime</c>
/// (después de <c>EditStory</c>, con <c>projects.work</c>) no está en el contrato: la pantalla pinta el botón del cronómetro y el de registrar
/// por esta acción, sin replicar el permiso ni la pausa; <c>AddOptionalPhase</c>
/// con <c>projects.manage</c> sale siempre con el permiso, haya o no fases por agregar (la lista de arriba dice si las hay), con el mismo motivo.
/// <c>Update</c> (tarjeta 800), con <c>projects.manage</c>, sale también con el proyecto pausado.
/// <c>Close</c> y <c>Cancel</c> (tarjeta 804), con <c>projects.manage</c>, van al final con el proyecto activo o pausado; <c>Close</c> se ofrece
/// aunque falten historias o corran relojes (la pantalla dice cuántas faltan). Terminado sólo trae <c>Reopen</c>.</param>
public sealed record ProjectBoardDto(
    Guid Id,
    string Name,
    string Status,
    long Version,
    Guid CustomerId,
    string CustomerName,
    Guid? QuotationId,
    string? QuotationNumber,
    Guid ResponsibleMemberId,
    string ResponsibleName,
    IReadOnlyList<ProjectEpicDto> Epics,
    IReadOnlyList<ProjectStoryDto> Stories,
    int OutOfScopeCount,
    int StoriesDone,
    int StoriesTotal,
    DateTimeOffset? PausedAt,
    string? PausedByName,
    MyRunningTimerDto? MyRunningTimer,
    IReadOnlyList<AvailableOptionalPhaseDto> AvailableOptionalPhases,
    IReadOnlyList<string> AllowedActions,
    IReadOnlyList<string> PausedActions,
    string BillingMode,
    ProjectAdvanceHoldDto? AdvanceHold,
    int LoggedMinutes,
    int? EstimatedMinutes,
    string? HoursStatus,
    DateOnly? ClosedOn,
    string? ClosingNote,
    DateTimeOffset? CancelledAt,
    string? CancelReason,
    IReadOnlyList<string> ClosingMilestones,
    ProjectSupportTermDto? Support);

/// <summary>
/// Que el proyecto espera el anticipo (tarjeta 638): mientras viaje, ninguna historia pasa a «En progreso». <c>ProjectBoardDto.AdvanceHold</c> es
/// <c>null</c> (viaja siempre, nunca se omite) cuando nada bloquea: la cotización no exige el anticipo, ya está pagado, se quitó la exigencia, el
/// proyecto es en blanco o está cerrado o cancelado (tarjeta 835; reabrirlo lo devuelve, y hasta entonces la exigencia sólo se quita por la API). Así la pantalla dibuja el aviso, el botón de mover y el de quitar la exigencia sin replicar la regla ni cruzar con
/// Cobros (BFF); registrar tiempo y mover entre las demás columnas no se ven afectados. <c>Percent</c> y <c>Amount</c> (la suma de los hitos
/// del anticipo antes de IVA, también los ya pagados) son dinero y sólo viajan con <c>projects.billing.manage</c>: sin él, <c>null</c>, y la
/// pantalla dibuja el aviso sin cifras. <c>Currency</c> (tarjeta 702) es la moneda de <c>Amount</c>, la congelada en la cotización: el tablero no
/// trae la moneda en ningún otro sitio y la pantalla no puede suponerla; es <c>null</c> en los mismos casos que <c>Amount</c> (sin
/// <c>projects.billing.manage</c>) y con el permiso viaja siempre, también si <c>Percent</c> es <c>null</c>. <c>Percent</c> también es <c>null</c> con <c>Amount</c> lleno cuando el anticipo se acordó por monto: no se
/// deriva un porcentaje que nadie acordó. La excepción es una fase agregada después que pidió recalcular (tarjeta 670): el aviso sigue al plan y
/// muestra el porcentaje recalculado, también el de un anticipo por monto, con el mismo <c>Amount</c>. <c>Waivable</c> es si quien lo pide puede quitar la exigencia (con ese mismo permiso): el estado «está
/// pendiente» ya lo dice la presencia del objeto, así que el permiso es lo único que falta saber.
/// </summary>
public sealed record ProjectAdvanceHoldDto(decimal? Percent, decimal? Amount, string? Currency, bool Waivable);

/// <summary>Una fase opcional de la cotización que todavía no está en el proyecto: la pantalla la ofrece para agregarla. <c>ItemsCount</c>
/// lo cuenta el servidor para el texto «N historias» sin mandar los ítems (BFF).</summary>
public sealed record AvailableOptionalPhaseDto(Guid PhaseId, string Name, int ItemsCount);

/// <param name="LoggedMinutes">Consumo de horas (tarjeta 790): los minutos de las historias que hoy están en la épica y dentro del alcance; los
/// calcula el servidor para que la pantalla no repita cuáles cuentan.</param>
/// <param name="EstimatedMinutes">Las horas de la fase de la que nació, en minutos; <c>null</c> en una épica creada en el proyecto.</param>
/// <param name="HoursStatus">El estado del consumo por nombre, o <c>null</c> sin estimado: la pantalla no repite los umbrales.</param>
/// <param name="Delivery">La entrega de la fase (tarjeta 802), o <c>null</c> (viaja siempre): la pantalla dibuja «Entregada» con quién la aceptó
/// sin pedirla aparte (BFF).</param>
/// <param name="AllowedActions">Lo que quien lo pide puede hacer con esta épica (<c>RecordDelivery</c>, <c>RevertDelivery</c>); vacía sin
/// <c>projects.manage</c> o con el proyecto pausado. Van por épica porque dependen de sus historias y de sus cobros, que la pantalla no conoce:
/// <c>RevertDelivery</c> no se ofrece si respondería 409.</param>
/// <param name="DeliveryOpenStoryIds">Las historias sin hacer que detienen la entrega de la fase (tarjeta 832), por número. Vacía no significa
/// que se pueda entregar: también viene vacía si está entregada o si no cuenta ninguna historia (una épica sin historias, una fase de la foto sin
/// ítems), y ahí el <c>POST</c> da 422; si se puede entregar lo dice <c>AllowedActions</c>. La pantalla no sabe de qué fase nació cada historia, y una cotizada cuenta aunque esté en otra épica: sin esto,
/// una fase con todas sus tarjetas hechas se quedaría sin <c>RecordDelivery</c> sin decir por qué (BFF). Viaja siempre, con cualquier permiso y
/// estado del proyecto: no es dinero ni una acción.</param>
/// <param name="DeliveryMilestones">Los nombres, en el orden del plan, de los hitos que registrar ahora la entrega de la fase dejaría cobrables
/// (tarjeta 859). Los obliga el diálogo «Registrar entrega», que tiene que nombrar lo que va a quedar cobrable: el plan y los cobros están en
/// «Cobros», que pide <c>projects.billing.manage</c>, y quien entrega puede no tenerlo (BFF). Sólo nombres, porque el tablero no muestra dinero; es
/// una lista porque una fase puede tener varios hitos. Viaja siempre, nunca <c>null</c>. <c>[]</c> no significa que la fase no tenga hito: también
/// viene vacía si <c>AllowedActions</c> no ofrece <c>RecordDelivery</c> (fase entregada o con historias abiertas, proyecto pausado o terminado,
/// sin <c>projects.manage</c>) y si sus hitos ya están cobrados o anulados sin cobrarse.</param>
public sealed record ProjectEpicDto(
    Guid Id,
    string Name,
    int Position,
    Guid? SourcePhaseId,
    int LoggedMinutes,
    int? EstimatedMinutes,
    string? HoursStatus,
    ProjectEpicDeliveryDto? Delivery,
    IReadOnlyList<string> AllowedActions,
    IReadOnlyList<Guid> DeliveryOpenStoryIds,
    IReadOnlyList<string> DeliveryMilestones);

/// <summary>La entrega de una fase (tarjeta 802). No trae montos: el tablero no muestra dinero.</summary>
/// <param name="AcceptedOn">El día en que el cliente aceptó.</param>
/// <param name="AcceptedByName">Quién aceptó, del lado del cliente: texto libre, no es un usuario.</param>
/// <param name="RecordedByName">Quién la registró en QEP, ya resuelto para que la pantalla no cruce ids; <c>null</c> si registró alguien sin
/// membresía y «Sin nombre» si la membresía ya no tiene, como <c>PausedByName</c>.</param>
public sealed record ProjectEpicDeliveryDto(DateOnly AcceptedOn, string AcceptedByName, string? Note, string? RecordedByName);

/// <param name="LoggedMinutes">Los minutos registrados en la historia, de todas las personas, y 0 si no tiene registros. Lo suma el servidor
/// (contrato que el owner aprobó el 2026-12-18 en la necesidad https://trello.com/c/Xz3nDjlk): el tablero no trae los registros de tiempo y pedirlos por
/// historia sería una lectura por cada una (N+1), así que el servidor suma los minutos de todo el proyecto en una consulta agrupada. No incluye el cronómetro que sigue corriendo.</param>
/// <param name="DueDate">La fecha objetivo (tarjeta 779), para que la tarjeta del tablero la muestre sin abrir la historia; <c>null</c> si no
/// tiene.</param>
/// <param name="EstimatedMinutes">Las horas cotizadas de todos los roles del ítem del que nació, en minutos; <c>null</c> (no 0) si no nació de
/// un ítem. Lo calcula el servidor para que la pantalla no necesite la foto del alcance. Un ítem da una sola historia, así que no se reparte. Sumar
/// este campo no da el estimado del proyecto: cada historia ya viene redondeada. No trae roles, tarifas ni valores.</param>
/// <param name="OverEstimate">Si lo registrado pasa lo estimado; <c>false</c> sin estimado. Lo decide el servidor para que la pantalla no
/// repita la regla. No incluye el cronómetro que sigue corriendo.</param>
/// <param name="CriteriaDone">Los criterios de aceptación hechos, contados por el servidor: el tablero no trae los criterios.</param>
/// <param name="CriteriaTotal">Los criterios de la historia; 0 si no tiene.</param>
/// <param name="Overdue">Si la fecha objetivo ya pasó y la historia no está hecha. Lo decide el servidor para que la pantalla no repita la
/// zona de la empresa ni cuál columna cuenta como hecha. Se calcula al leer.</param>
public sealed record ProjectStoryDto(
    Guid Id,
    string Key,
    Guid? EpicId,
    string Title,
    string Column,
    Guid? AssigneeMemberId,
    string? AssigneeName,
    int LoggedMinutes,
    bool OutOfScope,
    DateOnly? DueDate,
    int? EstimatedMinutes,
    bool OverEstimate,
    int CriteriaDone,
    int CriteriaTotal,
    bool Overdue);

/// <summary>
/// El alcance tal como se aprobó, sin precios ni tarifas. Trae también las fases opcionales que todavía no están en el proyecto
/// (<c>Accepted = false</c>: el cliente no las aceptó al aprobar y nadie las agregó después) para que la pantalla las muestre tachadas sin
/// pedir la cotización; una vez agregada, la fase pasa a <c>Accepted = true</c>. <c>ServiceTypeName</c> y <c>RoleName</c>
/// vienen resueltos (archivados incluidos) para que la pantalla no cruce ids; son <c>null</c> si el tipo o el rol ya no existen. Las horas
/// no son precio: la tarifa del rol no viaja.
/// </summary>
public sealed record QuotedScopeDto(
    Guid QuotationId,
    string QuotationNumber,
    IReadOnlyList<QuotedPhaseDto> Phases,
    IReadOnlyList<QuotedItemDto> Items,
    string Assumptions,
    string Exclusions);

public sealed record QuotedPhaseDto(Guid PhaseId, string Name, bool Optional, bool Accepted, IReadOnlyList<QuotedItemDto> Items);

public sealed record QuotedItemDto(
    Guid ItemId,
    string Text,
    string? Detail,
    Guid? ServiceTypeId,
    string? ServiceTypeName,
    IReadOnlyList<QuotedEstimateDto> Estimates);

public sealed record QuotedEstimateDto(Guid RoleId, string? RoleName, decimal Hours);

/// <summary>Un miembro que puede ser responsable de un proyecto o trabajar su tablero: el selector de la pantalla. <c>Email</c> es
/// <c>null</c> si la cuenta no tiene correo; el nombre es el visible de la consola (nombre o correo).</summary>
public sealed record ProjectMemberDto(Guid MemberId, string Name, string? Email);

/// <summary>
/// El cuerpo de <c>POST /projects</c> (proyecto en blanco) tal como llega por el cable: todo anulable para que un campo ausente responda
/// 422 con su clave en <c>errors</c> (<c>name</c>, <c>customerId</c>, <c>responsibleMemberId</c>), el único 422 que el formulario sabe
/// leer para marcar el input, y no un 400 del binding. Sin cliente el 422 es <c>projects.project.customer_required</c>, no
/// <c>validation.failed</c>: la pantalla distingue «falta elegirlo» de «ese ya no existe».
/// </summary>
public sealed record CreateBlankProjectRequest(string? Name, Guid? CustomerId, Guid? ResponsibleMemberId);

/// <summary>
/// El cuerpo de <c>PUT /projects/{id}</c>: cambia el nombre y el responsable, los dos obligatorios. Anulables para que un campo ausente
/// responda 422 con su clave en <c>errors</c>, como <see cref="CreateBlankProjectRequest"/>, y no un 400 del binding.
/// </summary>
public sealed record UpdateProjectRequest(string? Name, Guid? ResponsibleMemberId);
