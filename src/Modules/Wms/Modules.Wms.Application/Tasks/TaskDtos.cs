using System.Text.Json.Serialization;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>El cuerpo de <c>POST /tasks</c>: un movimiento interno. Sin dueño es el Self del tenant; sin <c>Publish</c> se publica.
/// </summary>
public sealed record CreateMoveTaskRequest(
    Guid WarehouseId,
    Guid? OwnerId,
    int? Priority,
    DateTimeOffset? DueAt,
    string? Note,
    bool? Publish,
    Guid? AssignToMemberId,
    IReadOnlyList<MoveTaskLineRequest>? Lines) : IIdempotentRequest;

/// <summary><c>StockStatus</c> es el nombre del estado de saldo; sin él, <c>Available</c>. La cantidad va en unidad base.</summary>
public sealed record MoveTaskLineRequest(
    Guid VariantId,
    Guid? LotId,
    string? StockStatus,
    Guid FromLocationId,
    Guid ToLocationId,
    decimal Quantity);

/// <summary>El cuerpo de <c>POST /tasks/putaway</c> (rescate del supervisor, spec T4 D-8): una tarea <c>Putaway</c> con las líneas de lo
/// que quedó <c>Received</c> en el muelle de la bodega. Sin dueño es el Self del tenant. Ruta IK.
/// <para>T4b §5.7 (D-6): con <see cref="HandlingUnitId"/> (y sin líneas) crea el <c>Putaway</c> de esa placa entera; el dueño es el de la placa.
/// Exactamente uno de los dos.</para></summary>
public sealed record CreatePutawayTaskRequest(
    Guid WarehouseId,
    Guid? OwnerId,
    string? Note,
    IReadOnlyList<PutawayTaskLineRequest>? Lines,
    Guid? HandlingUnitId = null) : IIdempotentRequest;

/// <summary>La cantidad va en unidad base; el lote es obligatorio sólo si la variante se controla por lote (lo valida el ledger al
/// confirmar).</summary>
public sealed record PutawayTaskLineRequest(Guid VariantId, Guid? LotId, decimal Quantity);

/// <summary>Una tarea en un listado. <c>ClaimedBy*</c> sólo viene mientras está <c>InProgress</c>: el reclamo vencido que la base
/// conserva para la confirmación tardía no es de nadie en pantalla. <c>AllowedActions</c> (G-7) cruza lo que el estado deja hacer al
/// supervisor con <c>wms.task.manage</c> de quien llama (vacía sin él), en camelCase y en el orden de los botones: <c>publish</c>,
/// <c>hold</c>, <c>assign</c>, <c>unassign</c>, <c>changePriority</c>, <c>cancel</c>, <c>cancelLine</c>; la pantalla no deriva nada
/// del estado.
/// <para>T6 §6.3: <c>QuantityInHand</c> es lo que la tarea tiene en <c>HANDLING</c> (tomado y no entregado), sumado de sus líneas; cero
/// fuera de un tipo de dos pasos. Lo calcula el servidor: la pantalla no sabe qué tipo es de dos pasos, y la lista y el tablero marcan
/// con esto lo que está en la mano de alguien.</para>
/// <para>BFF: <c>SourceNumber</c> es el número legible del documento de origen: el del pedido de salida (<c>OutboundOrder</c>) o el del
/// documento de entrada de la recepción (<c>Receipt</c>), para dibujar «Pedido 10233» sin que la app pida la ficha del documento por cada
/// fila (con permisos que el operario no tiene). <c>null</c> si la tarea no viene de un documento (<c>Manual</c>, <c>Incident</c>,
/// <c>RfidCount</c>) o si el documento no existe.</para></summary>
public sealed record TaskSummaryDto(
    Guid Id,
    string Number,
    string Type,
    string Status,
    Guid WarehouseId,
    Guid OwnerId,
    int Priority,
    bool Urgent,
    int EffectivePriority,
    DateTimeOffset? DueAt,
    DateTimeOffset? ReleasedAt,
    Guid? AssignedMemberId,
    string? AssignedMemberName,
    Guid? ClaimedByMemberId,
    string? ClaimedByMemberName,
    int LineCount,
    int OpenLineCount,
    string FirstFromLocationCode,
    DateTimeOffset? LastActivityAt,
    long Version,
    IReadOnlyList<string> AllowedActions,
    string? BlockedReason = null,
    decimal QuantityInHand = 0,
    string? SourceNumber = null);

/// <summary>Una ubicación que el servidor sugiere para un <c>Putaway</c>. <c>Reason</c> viaja por nombre
/// (<c>HoldsSameProduct</c>, <c>MatchesStorageClass</c>, <c>Default</c>): dice por qué se sugirió, para que la pantalla no derive nada.</summary>
public sealed record SuggestedLocationDto(Guid LocationId, string Code, string Path, string Reason);

/// <summary>
/// Una línea de tarea. <c>SuggestedLocations</c> existe porque la app no puede calcular ocupación ni clase de almacenamiento y porque
/// escanear una alternativa no pide motivo: va siempre presente, vacía fuera de <c>Putaway</c> y cuando no hay candidatas. La primera es
/// también <c>ToLocationId</c>/<c>ToLocationCode</c>.
/// <para>T6 §6.3: en un tipo de dos pasos <c>QuantityTaken</c> es lo que salió del bin hacia <c>HANDLING</c>, <c>QuantityConfirmed</c> lo
/// entregado y <c>QuantityInHand</c> la diferencia (lo calcula el servidor para que la app no reconstruya la regla);
/// <c>QuantityRemaining</c> es lo que falta tomar. Fuera de dos pasos, <c>QuantityTaken</c> y <c>QuantityInHand</c> van en cero.</para>
/// <para>T7 §6.3: en un <c>Stage</c> la línea mueve una placa entera: <c>VariantId</c> va nulo (y código y nombre vacíos) y <c>HandlingUnitId</c> y
/// <c>HandlingUnitCode</c> la nombran, para que la app sepa qué línea confirma al escanear la placa sin pedirla aparte.</para>
/// <para>Spec serie §7: <c>Tracking</c> (<c>None</c>, <c>Lot</c> o <c>Serial</c>, el nombre de <c>TrackingPolicy</c>) dice si la app tiene que
/// pedir las series al confirmar, tomar o empacar, sin conocer el perfil de la variante; <c>None</c> en una línea sin variante.</para>
/// <para>Spec serie §6.4 y §7: <c>SerialsInHand</c> son las series que esa línea de un <c>Pick</c> tomó y siguen en <c>HANDLING</c>, en orden de
/// texto: la app dibuja qué lleva el operario y lo muestra al entregar sin reconstruirlo de los movimientos. Vacía fuera de un <c>Pick</c>.</para>
/// </summary>
public sealed record TaskLineDto(
    Guid Id,
    int Position,
    Guid? VariantId,
    string VariantCode,
    string ProductName,
    Guid? LotId,
    string? LotCode,
    string StockStatus,
    Guid FromLocationId,
    string FromLocationCode,
    Guid? ToLocationId,
    string? ToLocationCode,
    decimal QuantityPlanned,
    decimal QuantityConfirmed,
    decimal QuantityRemaining,
    string LineStatus,
    string BaseUom,
    decimal? QuantityCounted,
    IReadOnlyList<SuggestedLocationDto> SuggestedLocations,
    decimal QuantityTaken = 0,
    decimal QuantityInHand = 0,
    decimal QuantityPacked = 0,
    Guid? HandlingUnitId = null,
    string? HandlingUnitCode = null,
    string Tracking = "None",
    IReadOnlyList<string>? SerialsInHand = null)
{
    /// <summary>Siempre presente: vacía, nunca nula (spec serie §7).</summary>
    public IReadOnlyList<string> SerialsInHand { get; init; } = SerialsInHand ?? [];
}

public sealed record TaskEventDto(
    string Kind,
    Guid? MemberId,
    string? MemberName,
    string? DeviceId,
    Guid? LineId,
    decimal? Quantity,
    string? Detail,
    DateTimeOffset OccurredAt);

/// <summary>
/// Una tarea con sus líneas (BFF, spec 2026-11-26 §6.11). <c>LeaseToken</c> sólo viaja a quien la tiene reclamada: nadie más puede
/// firmar sus confirmaciones. <c>Events</c> sólo viene en <c>GET /tasks/{id}</c>, la ficha del supervisor; en las demás respuestas va
/// vacío porque la app del operario no lo dibuja y cada byte cuenta con mala señal.
/// <para>Spec 2026-11-30 §7.5 (R4): <c>OfferExpiresAt</c> es hasta cuándo vale la oferta automática del motor; nulo en cualquier otra tarea
/// (la asignación de un supervisor no vence). Viaja la hora del servidor para que la app dibuje cuánto le queda sin calcular el plazo (que es
/// del backend, D-4) ni conocer el modo del tipo.</para>
/// <para>T6 §6.3: <c>QuantityInHand</c> es lo que la tarea tiene en <c>HANDLING</c>, sumado de sus líneas (cero fuera de dos pasos), y
/// <c>DeliveryKind</c> dice a qué clase de ubicación se entrega: <c>Packing</c> en un <c>Pick</c> (la estación de empaque), <c>null</c>
/// fuera de un <c>Pick</c>. Los calcula el servidor: la app no sabe qué tipo es de dos pasos ni el estado del pedido detrás de la tarea
/// (<c>Storage</c>, el pedido cancelado, llega con el Bloque 3).</para>
/// <para>T7 §6.3 (BFF): en un <c>Pack</c>, <c>HandlingUnits</c> son las placas vivas del pedido (vacío en los demás tipos), <c>OrderChanged</c>
/// es el aviso temprano de que Quotations cambió el pedido (no decide: lo decide <c>finish</c>), y <c>CanFinish</c>/<c>FinishBlockers</c> dicen
/// qué falta para terminar con los códigos de error de <c>finish</c>, para que la app no tenga que saber qué es «suelto en la estación» ni contar
/// placas abiertas. <c>TaskLineDto.QuantityPacked</c> es lo que la línea metió en placas.</para>
/// <para>BFF: <c>SourceNumber</c> es el número legible del documento de origen (pedido de salida o documento de entrada de la recepción), el
/// mismo del resumen: la app dibuja «Pedido 10233» sin pedir la ficha del documento. <c>null</c> si la tarea no viene de un documento.</para>
/// </summary>
public sealed record TaskDto(
    Guid Id,
    string Number,
    string Type,
    string Status,
    Guid WarehouseId,
    Guid OwnerId,
    int Priority,
    bool Urgent,
    int EffectivePriority,
    DateTimeOffset? DueAt,
    DateTimeOffset? ReleasedAt,
    Guid? AssignedMemberId,
    string? AssignedMemberName,
    Guid? ClaimedByMemberId,
    string? ClaimedByMemberName,
    int LineCount,
    int OpenLineCount,
    string FirstFromLocationCode,
    DateTimeOffset? LastActivityAt,
    long Version,
    string SourceType,
    Guid? SourceId,
    string? Note,
    Guid? LeaseToken,
    DateTimeOffset? LeaseExpiresAt,
    IReadOnlyList<TaskLineDto> Lines,
    IReadOnlyList<TaskEventDto> Events,
    IReadOnlyList<string> AllowedActions,
    string? BlockedReason = null,
    DateTimeOffset? OfferExpiresAt = null,
    decimal QuantityInHand = 0,
    string? DeliveryKind = null,
    IReadOnlyList<HandlingUnitDto>? HandlingUnits = null,
    bool OrderChanged = false,
    bool CanFinish = false,
    IReadOnlyList<string>? FinishBlockers = null,
    string? SourceNumber = null);

/// <summary>
/// Cuántas tareas hay en cada estado con los filtros de la lista salvo <c>status</c>, para las pestañas (G-9). Mismo estilo que
/// <see cref="AdjustmentStatusCountsDto"/>: la clave es el nombre del estado y <c>all</c> la suma; siempre vienen las nueve (con <c>Blocked</c>,
/// T5d, y <c>NeedsRecovery</c>, T6), también en cero.
/// </summary>
public sealed record TaskStatusCountsDto(
    [property: JsonPropertyName("Planned")] int Planned,
    [property: JsonPropertyName("Ready")] int Ready,
    [property: JsonPropertyName("Assigned")] int Assigned,
    [property: JsonPropertyName("InProgress")] int InProgress,
    [property: JsonPropertyName("Done")] int Done,
    [property: JsonPropertyName("Cancelled")] int Cancelled,
    [property: JsonPropertyName("Blocked")] int Blocked,
    [property: JsonPropertyName("NeedsRecovery")] int NeedsRecovery,
    [property: JsonPropertyName("all")] int All)
{
    public static TaskStatusCountsDto From(IReadOnlyList<TaskStatusCount> counts)
    {
        ArgumentNullException.ThrowIfNull(counts);

        int Of(WarehouseTaskStatus status) => counts.Where(value => value.Status == status).Sum(value => value.Count);

        var planned = Of(WarehouseTaskStatus.Planned);
        var ready = Of(WarehouseTaskStatus.Ready);
        var assigned = Of(WarehouseTaskStatus.Assigned);
        var inProgress = Of(WarehouseTaskStatus.InProgress);
        var done = Of(WarehouseTaskStatus.Done);
        var cancelled = Of(WarehouseTaskStatus.Cancelled);
        var blocked = Of(WarehouseTaskStatus.Blocked);
        var needsRecovery = Of(WarehouseTaskStatus.NeedsRecovery);
        return new(
            planned,
            ready,
            assigned,
            inProgress,
            done,
            cancelled,
            blocked,
            needsRecovery,
            planned + ready + assigned + inProgress + done + cancelled + blocked + needsRecovery);
    }
}

/// <summary><c>Counts</c> lo calcula el servidor: la pantalla nunca suma páginas (G-9).</summary>
public sealed record TaskPageDto(
    IReadOnlyList<TaskSummaryDto> Items, int Page, int PageSize, int TotalCount, TaskStatusCountsDto Counts);

public sealed record TaskStatusSliceDto(string Status, int Count);

public sealed record TaskTypeSliceDto(string Type, int Open);

/// <summary>Quién tiene una tarea en curso. <c>Since</c> es cuándo la reclamó. <c>LastProgressAt</c> es el último avance real
/// (reclamo, reanudación, línea confirmada, con faltante o cancelada) y <c>Stalled</c> lo calcula el servidor: la pantalla no puede
/// deducirlo de <c>LastActivityAt</c>, que el latido renueva aunque el operario no haga nada, ni conoce el umbral (B4, owner,
/// 2026-11-27: sin tope automático; el supervisor decide si la suelta o la reasigna).</summary>
public sealed record TaskOperatorDto(
    Guid MemberId,
    string Name,
    Guid TaskId,
    string TaskNumber,
    string Type,
    DateTimeOffset? Since,
    DateTimeOffset? LastActivityAt,
    DateTimeOffset? LastProgressAt,
    bool Stalled);

/// <summary>Una tarea abierta asignada a alguien que ya no está activo o perdió el permiso del tipo (BFF, revisión T1 M1). La
/// pantalla no puede saberlo: no conoce Tenancy ni los permisos de nadie, y sin esta lista la tarea espera para siempre a una persona
/// que no puede reclamarla. Viene completa, sin paginar, en orden de número, para que el supervisor la reasigne.</summary>
public sealed record TaskStaleAssignmentDto(Guid TaskId, string TaskNumber, Guid MemberId, string Name);

/// <summary>El tablero de una bodega (BFF, spec 2026-11-26 §6.10). <c>ByStatus</c> y <c>ByType</c> vienen completos, también en cero:
/// la pantalla no conoce los enums. <c>StaleAssignments</c> viene completa: ver <see cref="TaskStaleAssignmentDto"/>.
/// <c>OpenIncidents</c> cuenta las novedades <c>Open</c> e <c>InReview</c> de la bodega (spec 2026-11-26 §8.5): la pantalla pinta el
/// aviso sin pedir la bandeja.
/// <para>T6 §6.3 y V-5 (aprobada por el owner, 2026-12-01): <c>Recovery</c> lista toda tarea abierta que no está en curso y tiene
/// mercancía en la mano (<c>NeedsRecovery</c>, o <c>Assigned</c> tras reasignarla sin que nadie la reclame), completa, sin paginar y en
/// orden de <c>Since</c>. Viaja completa porque una tarea con mercancía en la mano sin nadie que la atienda es el riesgo de §15 del diseño
/// general, y la pantalla no puede encontrarla sin saber qué es dos pasos ni qué es <c>HANDLING</c>. Siempre presente, vacía si no hay.</para>
/// <para>T8 §5.7: <c>CrossDockWaiting</c> lista los pedidos con mercancía cruzada que espera en empaque más que el umbral de la bodega, completa, sin
/// paginar y en orden de <c>Since</c>. Viaja completa por lo mismo que <c>Recovery</c>: la pantalla no sabe qué es cruzado ni el umbral. Siempre
/// presente, vacía si no hay.</para>
/// </summary>
public sealed record TaskBoardDto(
    Guid WarehouseId,
    IReadOnlyList<TaskStatusSliceDto> ByStatus,
    IReadOnlyList<TaskTypeSliceDto> ByType,
    IReadOnlyList<TaskOperatorDto> Operators,
    IReadOnlyList<TaskStaleAssignmentDto> StaleAssignments,
    int OpenIncidents,
    IReadOnlyList<TaskRecoveryDto> Recovery,
    IReadOnlyList<CrossDockWaitingDto> CrossDockWaiting);

/// <summary>Un pedido de salida sin empacar con mercancía cruzada que lleva demasiado en la estación (T8 §5.7). <c>Status</c> es el del pedido, por
/// nombre; <c>Quantity</c>, lo cruzado que sigue suelto en estaciones (cero si ya está en placas sin terminar el empaque); <c>Since</c>, cuándo cerró
/// el más antiguo de sus <c>CrossDock</c> pasados del umbral.</summary>
public sealed record CrossDockWaitingDto(Guid OutboundOrderId, string OrderNumber, string Status, decimal Quantity, DateTimeOffset Since);

/// <summary>Una tarea con mercancía en la mano que nadie tiene en curso (T6, V-5). <c>Status</c> viaja por nombre
/// (<c>NeedsRecovery</c> o <c>Assigned</c>); <c>MemberId</c> es quien la tenía reclamada (en <c>NeedsRecovery</c>) o a quien se reasignó (en
/// <c>Assigned</c>), con su nombre. <c>Since</c> es desde cuándo espera así: su último hecho <c>NeedsRecovery</c> o <c>Assigned</c>.</summary>
public sealed record TaskRecoveryDto(
    Guid TaskId,
    string TaskNumber,
    string Type,
    string Status,
    Guid? MemberId,
    string? Name,
    decimal QuantityInHand,
    DateTimeOffset Since);

/// <summary>Spec 2026-11-30 §7.3: la disponibilidad del candidato, para que la pantalla filtre y avise antes de asignar a alguien en pausa
/// (asignarlo se permite: el supervisor manda). Sin fila es <c>OffShift</c> con <see cref="ChangedAt"/> nulo. Es el estado de la persona en
/// la empresa, no en la bodega del selector.</summary>
public sealed record AssigneeAvailabilityDto(string Status, string? PauseReason, DateTimeOffset? ChangedAt);

public sealed record TaskAssigneeDto(Guid MemberId, string Name, AssigneeAvailabilityDto Availability);

public sealed record TaskAssigneesDto(IReadOnlyList<TaskAssigneeDto> Items);

/// <summary>La tarea en curso (con su token) y las asignadas que esperan. El operario no ve el pool (DA-09).</summary>
public sealed record MyTasksDto(TaskDto? Current, IReadOnlyList<TaskSummaryDto> Assigned);

/// <summary><c>Task</c> nulo: no hay nada para hacer, y la ruta responde 204.</summary>
public sealed record NextTaskResultDto(TaskDto? Task);

public sealed record NextTaskRequest(Guid WarehouseId, string? DeviceId);

public sealed record ClaimTaskRequest(string? DeviceId);

/// <summary><c>Reason</c> es el nombre del motivo: <c>ShiftEnd</c>, <c>CannotReach</c>, <c>Skipped</c> u <c>Other</c>.</summary>
public sealed record UnclaimTaskRequest(Guid LeaseToken, string? Reason);

/// <summary>Lo que la app escaneó. <c>OccurredAt</c> es la hora del escaneo, no la del envío; <c>OverrideReason</c> sólo hace falta
/// si el destino no es el planeado.</summary>
public sealed record ConfirmTaskLineRequest(
    Guid LeaseToken,
    Guid FromLocationId,
    Guid ToLocationId,
    Guid? LotId,
    decimal Quantity,
    string? OverrideReason,
    DateTimeOffset? OccurredAt,
    string? DeviceId,
    IReadOnlyList<string>? Serials = null) : IIdempotentRequest;

/// <summary>T6 §6.1: lo que el operario tomó del bin de una línea de un <c>Pick</c> hacia <c>HANDLING</c>. <c>FromLocationId</c> tiene que ser
/// el de la línea y <c>LotId</c>, el de la línea si ella lo fija. <c>OccurredAt</c> es la hora del escaneo. Ruta IK.</summary>
public sealed record TakeTaskLineRequest(
    Guid LeaseToken,
    Guid FromLocationId,
    Guid? LotId,
    decimal Quantity,
    DateTimeOffset? OccurredAt,
    string? DeviceId,
    IReadOnlyList<string>? Serials = null) : IIdempotentRequest;

/// <summary>T6 §6.1: el operario entrega todo lo que tiene en la mano en <c>ToLocationId</c>, una estación de empaque de la bodega
/// (<c>DeliveryKind = Packing</c>). Ruta IK.</summary>
public sealed record DeliverTaskRequest(
    Guid LeaseToken,
    Guid ToLocationId,
    DateTimeOffset? OccurredAt,
    string? DeviceId) : IIdempotentRequest;

/// <summary>Lo que el operario escaneó al no encontrar todo. <c>QuantityFound</c> va al destino planeado; para otro destino se
/// confirma antes con motivo y se declara el faltante con 0 (DA-41). <c>IncidentType</c> es el nombre del tipo: <c>ShortMove</c> o
/// <c>LocationMismatch</c> en un <c>Move</c>; <c>QtyMismatch</c> en un almacenamiento dirigido (<c>Putaway</c>, D-3: lo encontrado va al bin
/// planeado y el <c>Count</c> del muelle verifica la diferencia). <c>PhotoFileIds</c> son archivos <c>WmsEvidence</c> del tenant, en cualquier estado (una foto sin conexión
/// puede estar subiendo todavía, DA-49): a lo sumo 5 distintos, o 422 <c>wms.incident.evidence_invalid</c>.</summary>
public sealed record ShortTaskLineRequest(
    Guid LeaseToken,
    decimal QuantityFound,
    Guid? LotId,
    string? IncidentType,
    string? Note,
    DateTimeOffset? OccurredAt,
    string? DeviceId,
    IReadOnlyList<Guid>? PhotoFileIds = null,
    IReadOnlyList<string>? Serials = null) : IIdempotentRequest;

/// <summary>«Ubicación llena» de un almacenamiento dirigido (spec T4 §5.5): <c>LocationId</c> es el bin escaneado que no tiene espacio.
/// La respuesta es la tarea con las sugerencias nuevas de la línea (sin ningún bin reportado lleno para ella); si ya no quedan
/// candidatas, vacías. <c>PhotoFileIds</c> como en <c>short</c>. Ruta IK.</summary>
public sealed record LocationFullRequest(
    Guid LeaseToken,
    Guid LocationId,
    string? Note,
    IReadOnlyList<Guid>? PhotoFileIds,
    DateTimeOffset? OccurredAt,
    string? DeviceId) : IIdempotentRequest;

/// <summary>Lo que el operario contó en la ubicación de la línea de un <c>Count</c>, a ciegas (DA-40): no recibe lo esperado y contar
/// cero es válido. <c>LocationId</c> es la ubicación escaneada (tiene que ser la de la línea); <c>LotId</c> es el lote escaneado,
/// obligatorio si la variante se controla por lote y la línea no lo fija. <c>LotCode</c> es la alternativa a <c>LotId</c> para quien
/// sólo tiene la etiqueta: el código del lote escaneado (nunca los dos). Ruta IK.</summary>
public sealed record CountTaskLineRequest(
    Guid LeaseToken,
    Guid LocationId,
    Guid? LotId,
    decimal QuantityCounted,
    DateTimeOffset? OccurredAt,
    string? DeviceId,
    // Ausente cuando no viene, para que el hash de un conteo sin «lotCode» sea el de antes del campo.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? LotCode = null) : IIdempotentRequest;

/// <summary>Cuerpo de <c>publish</c> y <c>unassign</c>. Las acciones del supervisor llevan la versión que leyó (412 si cambió).
/// </summary>
public sealed record TaskVersionRequest(long Version);

public sealed record HoldTaskRequest(long Version, string? Reason);

/// <summary>El motivo es obligatorio si la tarea estaba en curso.</summary>
public sealed record AssignTaskRequest(Guid MemberId, long Version, string? Reason);

public sealed record ChangeTaskPriorityRequest(int Priority, bool Urgent, long Version);

/// <summary>Cuerpo de <c>cancel</c> y de <c>lines/{lineId}/cancel</c>.</summary>
public sealed record CancelTaskRequest(string? Reason, long Version);
