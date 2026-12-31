using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

public sealed record WarehouseTaskPage(IReadOnlyList<WarehouseTask> Items, int TotalCount);

public sealed record TaskStatusCount(WarehouseTaskStatus Status, int Count);

public sealed record TaskTypeCount(WarehouseTaskType Type, int Count);

/// <summary>Spec 2026-12-01 §4.4: una tarea en curso cuyo lease vence pronto (o ya venció), con su tenant para cargarla y su reclamante
/// para preguntar si sigue conectado. <see cref="LeaseExpiresAt"/> y <see cref="TaskId"/> son también el cursor de la pasada.</summary>
public sealed record RenewableTaskLease(Guid TenantId, Guid TaskId, Guid ClaimedByMemberId, DateTimeOffset LeaseExpiresAt);

/// <summary>Lo que <c>AcceptIntoStock</c> necesita de la línea de origen de una novedad: su destino (nulo si no tiene) y lo que todavía
/// le falta por confirmar, más el tipo de su tarea (el estado de destino de un <c>Putaway</c> no es el de la línea) y su estado (T6, V-11: un
/// <c>Replenish</c> abierto todavía puede llevar la asignación de esa línea).</summary>
public sealed record TaskLineFacts(
    Guid? ToLocationId,
    decimal Remaining,
    WarehouseTaskType TaskType = WarehouseTaskType.Move,
    WarehouseTaskStatus TaskStatus = WarehouseTaskStatus.Done);

/// <summary>De dónde viene una tarea, sin cargarla: lo que quien la va a cerrar necesita saber antes de bloquearla (spec T5 §6.6: si
/// nació de un pedido de salida, el candado del documento va antes que la fila de la tarea).</summary>
public sealed record TaskOrigin(WarehouseTaskType Type, TaskSourceType SourceType, Guid? SourceId);

/// <summary>Spec T7 §5.10 (D-17): quién tomó una línea de picking por última vez (<c>MemberId</c> nulo es el sistema), con qué celular y cuándo
/// escaneó.</summary>
public sealed record TaskLineTake(Guid? MemberId, string? DeviceId, DateTimeOffset OccurredAt);

/// <summary>Una tarea abierta con asignado, lo justo para el tablero.</summary>
public sealed record AssignedTaskRef(Guid TaskId, string Number, WarehouseTaskType Type, Guid AssignedMemberId);

/// <summary>T6 V-5: una tarea abierta que no está en curso y tiene mercancía en la mano, para la lista <c>recovery</c> del tablero.
/// <see cref="MemberId"/> es el reclamante (en <c>NeedsRecovery</c>) o el asignado (en <c>Assigned</c>); <see cref="Since"/> es su último
/// hecho <c>NeedsRecovery</c> o <c>Assigned</c>.</summary>
public sealed record TaskInHandRef(
    Guid TaskId,
    string Number,
    WarehouseTaskType Type,
    WarehouseTaskStatus Status,
    Guid? MemberId,
    decimal QuantityInHand,
    DateTimeOffset Since);

/// <summary>T8 §5.7: un pedido de salida con mercancía cruzada que espera en empaque. <see cref="Quantity"/> es lo cruzado que sigue suelto en
/// estaciones y <see cref="Since"/>, cuándo cerró el más antiguo de sus <c>CrossDock</c> pasados del umbral.</summary>
public sealed record CrossDockWaitingRef(Guid OutboundOrderId, string OrderNumber, string Status, decimal Quantity, DateTimeOffset Since);

/// <summary>Spec T4b §6.3: el <c>Putaway</c> de placa abierto de una placa (<c>putawayTaskId</c>, <c>putawayTaskNumber</c>).</summary>
public sealed record HandlingUnitPutawayRef(Guid TaskId, string Number);

/// <summary>Un <c>Count</c> abierto y la clave de saldo que cuenta.</summary>
public sealed record OpenCountRef(Guid TaskId, StockKey Key);

/// <summary>Las tareas de bodega (spec 2026-11-26 §6). Todo se pide por tenant, salvo <see cref="LockRenewableAsync"/>, que es del
/// barrido. Todas las lecturas traen las líneas en orden de recorrido. Las que sólo alimentan una pantalla vienen sin rastreo: así
/// no se cuelan en un <c>SaveChangesAsync</c> ni se quedan viejas en el contexto si después se bloquea y se recarga la misma
/// tarea.</summary>
public interface IWarehouseTaskRepository
{
    void Add(WarehouseTask task);

    /// <summary>Con líneas, sin eventos (se agregan sin cargarlos), rastreada.</summary>
    Task<WarehouseTask?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    /// <summary><c>SELECT … FOR UPDATE</c> de la fila, bloqueante; exige la transacción abierta. Devuelve <c>false</c> si no existe en
    /// el tenant. Se llama antes de <see cref="GetAsync"/> y antes de tocar saldos.</summary>
    Task<bool> LockAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    /// <summary><see cref="LockAsync"/> de varias tareas en una sentencia, en orden de id. Devuelve las que existen en el tenant.</summary>
    Task<IReadOnlyList<Guid>> LockManyAsync(Guid tenantId, IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken);

    /// <summary>El tipo y el origen de la tarea, sin rastreo ni bloqueo; <c>null</c> si no existe en el tenant.</summary>
    Task<TaskOrigin?> FindOriginAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken);

    /// <summary>Registra que <c>TaskId</c> espera a <c>DependsOnTaskId</c> (spec T5 §5.7). Quien crea la tarea dependiente la llama junto con
    /// <see cref="Add"/>; el primer dependiente real llega con el <c>Pick</c> de T6.</summary>
    void AddDependency(TaskDependency dependency);

    /// <summary>Bloquea, <c>FOR UPDATE</c> y en orden de id, las filas de las tareas que esperan a <paramref name="taskId"/> (spec T5 §5.7:
    /// la tarea, luego sus dependientes por id, luego los saldos). Exige la transacción abierta. Sólo la llama quien cierra una tarea cuyo
    /// tipo puede tener dependientes (<see cref="TaskTypePolicy.CanHaveDependents"/>).</summary>
    Task LockDependentsAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken);

    /// <summary>Las tareas <c>Blocked</c> que esperan a <paramref name="taskId"/>, rastreadas y con líneas, en orden de id.</summary>
    Task<IReadOnlyList<WarehouseTask>> ListBlockedDependentsAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken);

    /// <summary>Las tareas a las que espera <paramref name="taskId"/>, <b>rastreadas</b> y sin líneas: una que cerró en esta misma transacción
    /// y todavía no se guardó se ve con su estado nuevo, no con el de la base.</summary>
    Task<IReadOnlyList<WarehouseTask>> ListDependenciesAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken);

    /// <summary>Los ids de las tareas abiertas (ni <c>Done</c> ni <c>Cancelled</c>) de un origen, en orden de id: quien las va a cancelar las
    /// bloquea una por una en ese orden.</summary>
    Task<IReadOnlyList<Guid>> ListOpenIdsBySourceAsync(
        Guid tenantId, TaskSourceType sourceType, Guid sourceId, CancellationToken cancellationToken);

    /// <summary>Spec T6 §5.6: el id del <c>Pick</c> abierto (ni <c>Done</c> ni <c>Cancelled</c>) de un pedido de salida, leído de la base (lo
    /// que esta transacción no envió no se ve). A lo sumo uno: <c>IX_tasks_open_pick</c>.</summary>
    Task<Guid?> FindOpenPickIdAsync(Guid tenantId, Guid outboundOrderId, CancellationToken cancellationToken);

    /// <summary>Spec T7 §5.4: el id del <c>Pack</c> abierto de un pedido de salida, leído de la base. A lo sumo uno: <c>IX_tasks_open_pack</c>.</summary>
    Task<Guid?> FindOpenPackIdAsync(Guid tenantId, Guid outboundOrderId, CancellationToken cancellationToken);

    /// <summary>Spec T7 §5.10: las asignaciones que apuntan las líneas abiertas de las tareas abiertas de ese tipo del pedido de salida, leídas de la
    /// base. El planificador del <c>Pick</c> no le crea línea a una asignación que una <c>Exchange</c> ya va a traer.</summary>
    Task<IReadOnlyCollection<Guid>> ListOpenLineReservationsAsync(
        Guid tenantId, Guid outboundOrderId, WarehouseTaskType type, CancellationToken cancellationToken);

    /// <summary>Spec T7 §5.10: las tareas de ese tipo del pedido de salida, en cualquier estado, con líneas y sin rastreo, en orden de creación; sólo
    /// de los valores que este build conoce.</summary>
    Task<IReadOnlyList<WarehouseTask>> ListOfOrderAsync(
        Guid tenantId, Guid outboundOrderId, WarehouseTaskType type, CancellationToken cancellationToken);

    /// <summary>Spec T7 §5.10 (D-17): el último <c>LineTaken</c> de una línea (quién, con qué celular y cuándo escaneó); <c>null</c> si nunca se tomó.</summary>
    Task<TaskLineTake?> FindLastTakeAsync(Guid tenantId, Guid taskId, Guid lineId, CancellationToken cancellationToken);

    /// <summary>Spec T4b §5.2 punto 5 y §6.3: el <c>Putaway</c> de placa abierto (ni <c>Done</c> ni <c>Cancelled</c>, con su línea de placa
    /// <c>Open</c>) de cada una de esas placas, leído de la base y sin rastreo. La placa sin ninguno no viene.</summary>
    Task<IReadOnlyDictionary<Guid, HandlingUnitPutawayRef>> FindOpenHandlingUnitPutawaysAsync(
        Guid tenantId, IReadOnlyCollection<Guid> handlingUnitIds, CancellationToken cancellationToken);

    /// <summary>Spec T6 §5.6 (D-2): si el pedido de salida tiene algún <c>Replenish</c> abierto, leído de la base.</summary>
    Task<bool> HasOpenReplenishAsync(Guid tenantId, Guid outboundOrderId, CancellationToken cancellationToken);

    /// <summary>T8 (plan V-9): si el pedido de salida tiene un <c>CrossDock</c> abierto con algo ya confirmado, leído de la base.</summary>
    Task<bool> HasCrossDockUnderwayAsync(Guid tenantId, Guid outboundOrderId, CancellationToken cancellationToken);

    /// <summary>T8 §5.7: los pedidos de salida de la bodega sin empacar (<see cref="CrossDockWaiting.Statuses"/>) con un <c>CrossDock</c> <c>Done</c> que
    /// llevó algo y cerró antes de <paramref name="completedBefore"/>, en orden de <see cref="CrossDockWaitingRef.Since"/>. Todos, sin paginar. Riesgo
    /// T8 #6: sólo los que todavía tienen algo cruzado en una estación, suelto o en cajas (el empaque en curso sigue esperando); lo soltado o devuelto
    /// ya no. <c>Quantity</c> cuenta sólo lo suelto, así que puede ser 0 con todo en cajas.</summary>
    Task<IReadOnlyList<CrossDockWaitingRef>> ListCrossDockWaitingAsync(
        Guid tenantId, Guid warehouseId, DateTimeOffset completedBefore, CancellationToken cancellationToken);

    /// <summary>T8 §5.7: de esos pedidos de salida, cuándo cerró el más antiguo de sus <c>CrossDock</c> <c>Done</c> que llevó algo; el que no tiene
    /// ninguno, o ya no tiene nada cruzado en una estación, suelto o en cajas (la misma regla que <see cref="ListCrossDockWaitingAsync"/>), no viene. El umbral y
    /// el estado del pedido los mira quien llama.</summary>
    Task<IReadOnlyDictionary<Guid, DateTimeOffset>> FindCrossDockedAtAsync(
        Guid tenantId, IReadOnlyCollection<Guid> outboundOrderIds, CancellationToken cancellationToken);

    /// <summary>Con líneas y eventos, sin rastreo: la ficha del supervisor. Los eventos vienen sin orden: los de una misma transacción
    /// comparten fecha, así que quien los muestra ordena por <c>recorded_at</c>, tipo (orden del enum) e id.</summary>
    Task<WarehouseTask?> GetWithEventsAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    /// <summary>Sin rastreo, las más recientes primero.</summary>
    Task<WarehouseTaskPage> ListAsync(
        Guid tenantId,
        Guid? warehouseId,
        WarehouseTaskStatus? status,
        WarehouseTaskType? type,
        Guid? assignedMemberId,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    /// <summary>Sólo los estados con tareas: quien arma el tablero completa los ceros.</summary>
    Task<IReadOnlyList<TaskStatusCount>> CountByStatusAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken);

    /// <summary>Lo mismo con los filtros de <see cref="ListAsync"/> salvo el estado, para las pestañas de la lista (G-9): bodega, tipo y
    /// asignado, todos opcionales. Sólo los estados con tareas.</summary>
    Task<IReadOnlyList<TaskStatusCount>> CountListByStatusAsync(
        Guid tenantId,
        Guid? warehouseId,
        WarehouseTaskType? type,
        Guid? assignedMemberId,
        CancellationToken cancellationToken);

    /// <summary>Las abiertas (ni <c>Done</c> ni <c>Cancelled</c>) por tipo. Sólo los tipos que tienen: quien arma el tablero completa
    /// los ceros.</summary>
    Task<IReadOnlyList<TaskTypeCount>> CountOpenByTypeAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken);

    /// <summary>Las <c>Planned</c> y <c>Assigned</c> de la bodega que tienen asignado, sin rastreo y en orden de número. Todas: el
    /// tablero decide cuáles quedaron huérfanas.</summary>
    Task<IReadOnlyList<AssignedTaskRef>> ListAssignedOpenAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken);

    /// <summary>La fecha del último reclamo (evento <c>Claimed</c>) de cada tarea; la que nunca se reclamó no viene.</summary>
    Task<IReadOnlyDictionary<Guid, DateTimeOffset>> FindClaimedAtAsync(
        Guid tenantId, IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken);

    /// <summary>La hora de guardado del último avance real de cada tarea (eventos <c>Claimed</c>, <c>LeaseResumed</c>,
    /// <c>LineConfirmed</c>, <c>LineShort</c> y <c>LineCancelled</c>), en una sola consulta; la que no tiene ninguno no viene. El latido
    /// no deja evento, y por eso no cuenta.</summary>
    Task<IReadOnlyDictionary<Guid, DateTimeOffset>> FindLastProgressAtAsync(
        Guid tenantId, IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken);

    /// <summary>El número de cada tarea del tenant que esté entre <paramref name="taskIds"/>; la que no existe no viene.</summary>
    Task<IReadOnlyDictionary<Guid, string>> FindNumbersAsync(
        Guid tenantId, IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken);

    /// <summary>El número y el estado de cada tarea del tenant que esté entre <paramref name="taskIds"/>; la que no existe no viene.
    /// Para nombrar un conteo en la ficha de una novedad.</summary>
    Task<IReadOnlyDictionary<Guid, TaskRef>> FindRefsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken);

    /// <summary>La bodega de esa tarea, sin cargarla ni rastrearla; <c>null</c> si no existe en el tenant. Para validar una tarea de origen
    /// sin que el bloqueo que sigue reciba una copia vieja del contexto.</summary>
    Task<Guid?> FindWarehouseOfAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken);

    /// <summary>El destino (<c>ToLocationId</c>, nulo si la línea no tiene) y lo que falta por confirmar de cada línea, sin cargar la
    /// tarea ni rastrearla: lo que la resolución <c>AcceptIntoStock</c> de una novedad necesita de la línea de origen. La línea que no
    /// existe no viene.</summary>
    Task<IReadOnlyDictionary<Guid, TaskLineFacts>> FindLineFactsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> lineIds, CancellationToken cancellationToken);

    /// <summary>Los <c>Count</c> abiertos (ni <c>Done</c> ni <c>Cancelled</c>) que tienen una línea abierta sobre alguna de esas claves de
    /// saldo suelto, en orden de creación e id (DA-44): uno por cada par de tarea y clave. En el muelle quien llama pasa las claves de
    /// <c>Available</c> y <c>Received</c> (riesgo T8 #3, <c>BlindCount</c>): un solo conteo por bin. Sin bloqueo: quien los va a enlazar
    /// los bloquea después con <see cref="LockAsync"/> y vuelve a mirar su estado.</summary>
    Task<IReadOnlyList<OpenCountRef>> FindOpenCountsAsync(
        Guid tenantId, Guid warehouseId, IReadOnlyCollection<StockKey> keys, CancellationToken cancellationToken);

    /// <summary>Cuándo se creó el último <c>Count</c> de cada dueño, ubicación, variante, lote y estado, en cualquier estado de la
    /// tarea (también <c>Cancelled</c>: se pidió) y de cualquier origen. Mira las ubicaciones y variantes de
    /// <paramref name="keys"/>, no la clave exacta: el lote y el muelle los resuelve <c>RfidCountRules.NextToCount</c>.</summary>
    Task<IReadOnlyList<AskedCount>> FindLastCountsAsync(
        Guid tenantId, Guid warehouseId, IReadOnlyCollection<StockKey> keys, CancellationToken cancellationToken);

    /// <summary>Sin rastreo.</summary>
    Task<IReadOnlyList<WarehouseTask>> ListInProgressAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken);

    /// <summary>T6 V-5: las tareas abiertas de la bodega que no están en curso y tienen mercancía en la mano (alguna línea con
    /// <c>quantity_taken &gt; quantity_confirmed</c>), en orden de <see cref="TaskInHandRef.Since"/>; sólo de los valores que este build
    /// conoce (<c>KnownTaskValues</c>). Todas: el tablero las lista completas.</summary>
    Task<IReadOnlyList<TaskInHandRef>> ListWithStockInHandAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken);

    /// <summary>Las publicadas que esperan a esa membresía (<c>Assigned</c>), sin rastreo; la que ya tiene en curso no viene.</summary>
    Task<IReadOnlyList<WarehouseTask>> ListAssignedToAsync(
        Guid tenantId, Guid warehouseId, Guid memberId, CancellationToken cancellationToken);

    /// <summary>Spec 2026-11-30 §5.4 (R4): los ids de las tareas con una oferta automática pendiente para esa membresía (<c>Assigned</c> a ella
    /// con <c>offer_expires_at</c>), en orden de id, sin bloquear: quien las suelta toma después el candado de cada una y vuelve a mirar.</summary>
    Task<IReadOnlyList<Guid>> ListOffersToMemberAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);

    /// <summary>La tarea en curso de la membresía, en cualquier bodega, sin rastreo: para cambiarla se bloquea y se carga con
    /// <see cref="GetAsync"/>.</summary>
    Task<WarehouseTask?> FindInProgressOfMemberAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);

    /// <summary>Spec T6 §5.3 (V-2): la <c>NeedsRecovery</c> que la membresía tiene reclamada (tiene mercancía en la mano), en cualquier
    /// bodega, sin rastreo y sólo de los valores que este build conoce (<c>KnownTaskValues</c>); la más antigua si hubiera más de una.
    /// Para retomarla se bloquea y se carga con <see cref="GetAsync"/>.</summary>
    Task<WarehouseTask?> FindNeedsRecoveryOfMemberAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);

    /// <summary>Si la membresía reclamó alguna vez esa tarea (un hecho <c>Claimed</c> suyo en la historia), sin cargarla. Decide si una
    /// acción con el lease perdido deja novedad.</summary>
    Task<bool> HasMemberClaimedAsync(Guid tenantId, Guid taskId, Guid memberId, CancellationToken cancellationToken);

    /// <summary>La mejor tarea elegible que nadie tenga bloqueada, y la deja bloqueada por esta transacción (exige la de
    /// <see cref="IWmsUnitOfWork.BeginTransactionAsync"/>); <c>null</c> si no hay ninguna. El orden es el de
    /// <see cref="TaskPriority"/> (spec §6.6) calculado en la base con <paramref name="now"/>: primero lo asignado a la membresía,
    /// luego el puntaje, el corte más próximo, la antigüedad en el pool y el id. No ofrece la que la membresía saltó hace menos de
    /// <see cref="TaskTypePolicy.SkipCooldown"/>, salvo que la tenga asignada. Spec 2026-11-30 §5.1: de <paramref name="poolTypes"/> ofrece
    /// lo libre y lo asignado a la membresía; de <paramref name="assignedOnlyTypes"/> (modos <c>Manual</c> y <c>Automatic</c>), sólo lo
    /// asignado a ella.</summary>
    Task<Guid?> LockNextCandidateAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid memberId,
        IReadOnlyCollection<WarehouseTaskType> poolTypes,
        IReadOnlyCollection<WarehouseTaskType> assignedOnlyTypes,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    /// <summary>Spec 2026-12-01 §4.4: hasta <paramref name="limit"/> tareas en curso, de cualquier tenant, cuyo lease vence antes de
    /// <paramref name="now"/> + <paramref name="margin"/>, en orden de <c>(lease_expires_at, id)</c> y después de <paramref name="after"/>
    /// (keyset: las filas que el barrido no cambia volverían en cada lote). Quedan bloqueadas por esta transacción (exige la de
    /// <see cref="IWmsUnitOfWork.BeginTransactionAsync"/>) y las que otra tiene bloqueadas se saltan.</summary>
    Task<IReadOnlyList<RenewableTaskLease>> LockRenewableAsync(
        DateTimeOffset now, TimeSpan margin, RenewableTaskLease? after, int limit, CancellationToken cancellationToken);

    /// <summary>Spec 2026-12-01 §4.4: el id de la tarea en curso de la membresía (a lo sumo una, <c>IX_tasks_member_in_progress</c>), bloqueada
    /// por esta transacción con <c>SKIP LOCKED</c>: si otra la tiene (una confirmación, que ya renueva; el barrido, que la renovará o vencerá)
    /// devuelve <c>null</c> y el hub no espera. Exige la transacción de <see cref="IWmsUnitOfWork.BeginTransactionAsync"/>.</summary>
    Task<Guid?> LockInProgressOfMemberSkipLockedAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);

    /// <summary><c>TSK-{yyyyMMdd}-{NNNN}</c>, consecutivo por tenant y día. Toma un lock bloqueante de transacción antes de contar;
    /// exige la transacción de <see cref="IWmsUnitOfWork.BeginTransactionAsync"/> y el lock vive hasta que ella confirme o se
    /// deshaga.</summary>
    Task<string> NextNumberAsync(Guid tenantId, DateOnly today, CancellationToken cancellationToken);

    /// <summary>Toma sólo el lock de la numeración (<c>task-seq</c>), vivo hasta que la transacción termine, sin numerar nada. Lo toma, antes de
    /// tocar saldos, quien cierra un <c>Replenish</c> y puede acabar creando otro: spec T5 §6.6, numeraciones antes que saldos. Exige la
    /// transacción abierta.</summary>
    Task LockNumberingAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary><paramref name="count"/> números consecutivos (<c>TSK-{yyyyMMdd}-{NNNN}</c>) con un solo lock de <c>task-seq</c>: nadie más numera
    /// hasta que la transacción termine, así que las tareas se pueden crear después sin enviar cada una antes de numerar la siguiente. Es lo que
    /// permite numerar antes de bloquear los saldos (§6.6). Exige la transacción abierta.</summary>
    Task<IReadOnlyList<string>> NextNumbersAsync(Guid tenantId, DateOnly today, int count, CancellationToken cancellationToken);
}
