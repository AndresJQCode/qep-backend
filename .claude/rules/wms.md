---
paths:
  - "src/Modules/Wms/**"
  - "tests/Modules/Wms/**"
  - "src/Bootstrapper/Wms*"
  - "src/Modules/Notifications/**/Push/**"
  - "tests/Modules/Notifications/**/PushDevice*"
---

# WMS (bodegas, ledger de inventario y saldos)

Reglas de `qep-backend` que no se deducen leyendo el código. Se cargan solas al leer o editar un
archivo que coincide con `paths` (arriba). Las reglas generales están en [`CLAUDE.md`](../../CLAUDE.md).

- **«Limpiar» `wms.stock_movements` con SQL falla a propósito**: `trg_stock_movements_immutable` lanza `wms.ledger.immutable` ante `UPDATE`/`DELETE`, también en pruebas y en local; la corrección es un `Reversal` por la API. **El `Down` de `AddInventoryLedger` está vacío a propósito**: no quita tablas, vistas ni el trigger, y después de bajarlo el `Up` no se vuelve a aplicar solo (el `CreateTable` de EF no es idempotente): el rollback es revertir el código y dejar el esquema. Un `TRUNCATE` sí pasa (no es DML por fila), sobre la tabla padre y sobre cada partición mensual: **hoy nada en el repo lo impide en producción** (`k8s/` no declara el rol ni sus privilegios y las migraciones corren con la conexión de la aplicación). Quitarle `TRUNCATE` sobre `wms.stock_movements` y sus particiones —incluidas las que crea cada mes `PartitionMaintenanceWorker`— es una tarea **pendiente de la plataforma**, en el repo `migracion-k8s`. En local no lo uses fuera de una base desechable.
- **La clave de `stock_balances` es `UNIQUE … NULLS NOT DISTINCT`**: dos filas con `lot_id` nulo y el resto igual chocan; desde `AddHandlingUnitDimension` (D-12) la clave incluye `handling_unit_id` entre el lote y el estado, también `NULLS NOT DISTINCT` (`NULL` = suelto), y un `ON CONFLICT` a mano tiene que nombrar las siete columnas o responde `42P10`; el `Down` de esa migración está vacío y revertir sólo el código deja el upsert viejo de seis columnas en `42P10`: hay que recrear a mano el índice sin la unidad. Mientras no exista el agregado `HandlingUnit`, `InventoryLedger.PostAsync` rechaza con `InvalidOperationException` toda entrada con unidad que no sea un reverso, y `CatalogVariantUsageChecker` no cambia. Un `INSERT` a mano lleva `lot_id = NULL` para una variante sin lote, `handling_unit_id = NULL` y `allows_negative` y `warehouse_id` copiados de la ubicación; `on_hand < 0` sólo pasa el `CHECK` si `allows_negative`, que es `true` para `SUPPLIER`, `CUSTOMER` y `ADJUSTMENT` y **`false` para `TRANSIT`** aunque sea virtual. `stock_balances` no guarda si la ubicación es virtual: eso se lee de `locations.is_virtual` (las vistas y las sondas ya hacen el join).
- **El guard del upsert es `on_hand + delta >= reserved`, y sus `CHECK` no pasan por `SaveChanges`**: el ledger escribe con `ExecuteSqlAsync`, así que un `23514` llega como `PostgresException` suelto y lo traduce `InventoryLedger` por `ConstraintName`; una rama en `WmsUnitOfWork.SaveChangesAsync` nunca se ejecutaría. Sacar más de `on_hand − reserved` es `wms.stock.insufficient` si deja `on_hand` negativo y `wms.stock.reserved` si sólo invade lo reservado.
- **`stock_balances.reserved` lo escribe sólo el ledger, por dos caminos** (T5, D-11): `ReservationShift` (aparta o libera sin mover
  mercancía, en un lote que puede traer sólo eso) y `LedgerEntry.CarriesReservation` (la asignación viaja con el stock: origen baja
  `on_hand` y `reserved`, destino sube ambos, y la fila de `wms.reservations` conserva su id, o deja el resto como otra abierta si
  el viaje es parcial). El guard de ambos es `on_hand + delta >= reserved + reservedDelta` y `reserved + reservedDelta >= 0`. Apartar de
  más es `wms.stock.insufficient`; soltar más de lo apartado es un `InvalidOperationException` (descuadre del llamador, no un caso de
  usuario); un reverso **no** lleva la asignación. La reserva de demanda (`location_id` nulo) nunca pasa por acá y las vistas la suman
  aparte, así que **una asignación nueva tiene que cerrar o reducir la de demanda de esa línea** o el resumen cuenta dos veces.
- **`occurredAt` tiene ventana**: `[now − 30 días, now + 5 min]`; fuera, 422 `wms.movement.occurred_at_out_of_range`, también al postear un ajuste propuesto hace tiempo con fecha física. Por eso `operation_receipts` se purga a 45 días y ninguna partición de un mes dentro de la ventana se desprende.
- **`stock_movements` está particionada por mes de `occurred_at`, con límites en UTC**: la PK es `(id, occurred_at)`; una fila fuera de rango cae en `stock_movements_default` y se queda ahí (el trigger impide moverla); `PartitionMaintenanceWorker` asegura la del mes actual y la del siguiente y `qep_wms_partition_missing = 1` dice que no pudo; si `DEFAULT` ya tiene filas de ese mes, `CREATE TABLE … PARTITION OF` falla y se resuelve a mano en ventana. Un `SELECT` sin `occurred_at` en el `WHERE` recorre todas las particiones; `reverses_movement_id` por eso viaja con `reverses_occurred_at` y sin FK.
- **El ledger netea y ordena las claves por `StockKeyComparer`**: un camino nuevo que escriba `stock_balances` fuera de `InventoryLedger` (no hay `DbSet`; `WmsLayerTests` lo vigila) o que tome bloqueos en otro orden reabre los deadlocks que `TwoBatchesOverTheSameMixedLotKeysInOppositeOrderNeverDeadlock` cierra. `Inventory` referencia owner, bodega y ubicación por `Guid`: no «mejores» eso con `OwnerId`/`LocationId`, que viven en `Warehousing` y `DomainAreasOnlyDependDownwards` lo prohíbe.
- **Las rutas IK y SK devuelven la respuesta guardada con 200 aunque el original fue 201**: el recibo se escribe con `IOperationReceipts.Record` **antes** de `SaveChangesAsync`; un handler IK/SK que no lo llame pasa las pruebas de éxito y deja la operación sin idempotencia. `request_hash` sale del DTO enlazado, no del cuerpo crudo: el orden de las propiedades no importa, un campo nuevo en el DTO sí cambia el hash de un reintento viejo. `POST /adjustments/{id}/post` es **SK**: la clave es `"adjustment:{id}:post:{version}"` y el header se ignora; repetir el `post` con la versión vieja devuelve el 200 guardado, no 412. El filtro compara el tenant del contexto con el de la ruta **antes** de buscar el recibo: no lo «simplifiques» moviendo la búsqueda arriba, porque otro tenant podría sondear claves ajenas.
- **Orden de bloqueos de las tareas: operario (`task-member:{id}`) → fila de la tarea (`LockAsync`) → saldos (dentro del ledger).**
  `LockAsync` va siempre **antes** de `GetAsync`, también en las acciones del supervisor. Un camino nuevo que confirme sin bloquear la
  tarea, que la cargue antes de bloquearla o que la bloquee después de postear reabre las carreras de la cola offline y los deadlocks. Y
  quien pueda dejar una tarea en `InProgress` toma primero el lock del operario, o el choque llega al índice
  `IX_tasks_member_in_progress` como 409 sin `taskId`.
- **`Heartbeat` y `ExtendLeaseTo` no suben `version` a propósito**: si la subieran, cada latido (2 min) o cada renovación del barrido
  dejaría en 412 la pantalla del supervisor. `ExtendLeaseTo` tampoco mueve `LastActivityAt` (D-5 del spec 2026-12-01: estar conectado no
  es actividad) y nunca acorta el lease (`max`): no lo cambies por un `Renew`.
- **El reclamo de una tarea se mantiene vivo por la conexión al hub, no por el latido** (spec 2026-12-01, R1). Tres caminos, todos por
  `WarehouseTask.ExtendLeaseTo`: (1) `WmsClaimConnectionObserver` (segundo `IAppMemberConnectionObserver` de Wms, separado de
  `WmsConnectionObserver` para que una falla no deshaga al otro) fija `at + plazo` al conectar y al cerrar la última conexión del pod, con
  `LockInProgressOfMemberSkipLockedAsync` (nunca espera: el hub no se cuelga detrás de una confirmación); (2) `TaskLeaseSweeper` toma con
  `LockRenewableAsync` lo que vence dentro de `TaskLeaseSweep.RenewalMargin` (5 min), renueva al reclamante **vivo** (conectado y no
  `Paused`/`OffShift`; **sin fila de disponibilidad cuenta como trabajando**, porque la app vieja no la tiene) y vence sólo al que no lo
  está y ya pasó su plazo; (3) el `PUT /me/availability` que deja `Paused`/`OffShift` corre el plazo desde el cambio. **La pasada avanza
  por keyset `(lease_expires_at, id)` y termina con un lote que no viene lleno**: las filas no vivas y sin vencer vuelven en cada lote, y un
  «mientras venza algo» no termina. Si preguntar la presencia falla, ese tenant **ni vence ni renueva** en la pasada (al revés que la
  señal, que cuenta como conectado y escribe). `RunOnceAsync` sigue devolviendo cuántas venció. `POST /tasks/{id}/heartbeat` queda igual
  por la app vieja, con un log `Information` por llamada para medir cuándo retirarlo (R2, D-3).
- **Con más de una réplica, «conectado» del barrido de reclamos exige `Valkey:Areas:Presence`**: sin el área pregunta la presencia de su
  pod y **vencería el reclamo de un operario conectado a otro pod mientras trabaja** (regresión frente al latido). Valkey caído responde
  el registro del pod sin lanzar: el riesgo existe mientras dure la caída y se acepta, como en la señal.
- **El reclamante oye en vivo que perdió la tarea** (spec 2026-12-01 §6.2): `wmsTaskChanged` con `kind: "LeaseExpired"` cuando el
  barrido vence su lease, y `kind: "Claimed"` cuando otra persona reclama la que él conservaba vencida. Sólo en vivo, sin campana.
  `WmsTaskNoticePlanner` lo decide por transición (`InProgress` → no `InProgress` con el hecho `LeaseExpired`; reclamante anterior
  conservado y `Claimed` de otro); la reasignación en curso sigue avisando `Unassigned`.
- **El barrido conserva `claimed_by_member_id` y `lease_token` al vencer**: es lo que deja reanudar una confirmación tardía y conservar
  el token al retomar. No los «limpies»; por eso el composer sólo muestra el reclamo con la tarea `InProgress`, y `leaseToken` sólo a
  quien la tiene. **Retener (`hold`) sí los limpia** (revisión T1, B1): sin eso, retener y volver a publicar dejaba reanudable una confirmación de
  antes de la retención.
- **La historia de una tarea se ordena por `recorded_at` (servidor), luego por tipo e id; `occurred_at` es la hora del escaneo**
  (DA-36, revisión T1 B3). No ordenes por `occurred_at`: una confirmación tardía quedaría antes del vencimiento que la precedió. Y no
  quites el tipo del desempate: los hechos de una transacción comparten fecha y un UUID v7 no ordena dentro del mismo milisegundo.
- **Los números de `TaskPriority` están repetidos en el SQL de `LockNextCandidateAsync`**; `TaskCandidateQueryTests` los amarra. Cambiar
  uno sin el otro lo pone en rojo. El mismo SQL excluye lo saltado leyendo `task_events` por nombre (`kind = 'Unclaimed'`,
  `detail = 'Skipped'`): renombrar un valor de `TaskEventKind` o de `TaskUnclaimReason` compila y rompe el filtro sin error.
- **Un tipo de tarea nuevo necesita**: valor del enum, `CK_tasks_type` **y `CK_task_assignment_modes_type`** (migración),
  `TaskTypePermissions.For`, `AssignmentModePolicy.Default` (su modo por defecto), cada método de
  `TaskTypePolicy` **y `ConfirmsByCount`** (con cuál de las dos acciones, `confirm`/`short` o `count`, cierra sus líneas; la otra
  responde `wms.task.invalid_transition`). **Un estado nuevo** entra en `CK_tasks_status`; si todavía puede confirmar, también en la
  lista de `CatalogVariantUsageChecker`, y si es terminal, en la exclusión de `CountOpenByTypeAsync`.
- **Toda acción del operario sobre una línea pasa por `OperatorLineRunner`, y todo cierre de tarea por `TaskClosedNotifier`.** Un camino
  nuevo que cierre una tarea sin pasar por ahí deja un `Count` cancelado con novedades enlazadas, o un conteo sin evaluar.
- **Un `Count` es a ciegas**: lo esperado se calcula al contar (`FindOnHandAsync`) y no se guarda en la línea. Ningún campo de un DTO
  del operario puede llevarlo, ni siquiera «para depurar». El conteo no escribe al ledger: propone un ajuste `CountVariance` y lo
  contabiliza quien lo apruebe.
- **La novedad nace en la transacción del hecho, con su clave.** La única excepción es `SyncConflict`, que se confirma sola antes del
  409: no «arregles» el `SaveChangesAsync` antes del `throw` de `OperatorLineRunner`. Una novedad que cambia stock al resolverse
  (`AcceptIntoStock`) hace **una** llamada al ledger y todo se deshace junto si falla.
- **Orden de bloqueos con novedades: operario → su tarea → `count-key:` → el `Count` abierto → numeraciones (`incident-seq`,
  `task-seq`, `adj-seq`) → saldos.** `TaskIncidentRecorder.LockVerificationAsync` toma el `count-key` y la fila del `Count` **antes**
  de numerar la novedad: la acción `count` ya tiene la fila del `Count` y luego numera ajuste y novedad, así que enlazar después de
  `incident-seq` es un deadlock. La acción `count` y el gancho `CountVerificationHook` **no toman `count-key:`**.
- **Un tipo de novedad nuevo necesita**: valor del enum, fila en `IncidentCatalog` (`EveryTypeHasAnEntry` lo exige), `CK_incidents_type`
  (migración), que el filtro `KnownIncidentValues` lo cubra (lo hace solo: sale de `Enum.GetValues`) y, si mueve stock, su resolución en
  `ResolveIncidentHandler`. `CountVariance` nunca se resuelve ni se rechaza a mano:
  la cierra su ajuste (`post` la resuelve, `reject` la rechaza). Separación de funciones: quien contó o reportó el faltante no aprueba
  ese ajuste; se comparan **membresías** (`WmsCaller`), nunca `SubjectId`.
- **El barrido y el tablero filtran por los valores que el build conoce (`KnownTaskValues`)**: no quites ese filtro, es lo que deja
  desplegar el corte siguiente (una fila con un tipo, origen o estado de línea que este build no sabe leer lanzaría y el barrido
  deshace todo su lote en cada pasada). Sin migración que lo cubra: `TaskForwardCompatibilityTests` quita los `CHECK` para probarlo.
- **`GetValueOrDefault` sobre un diccionario de `Guid` devuelve `Guid.Empty`, no `null`**: una línea sin destino (la de un `Count`) se
  leía como destino `00000000-…` y `resolve` respondía 404 `wms.location.not_found`. Usa `TryGetValue`.
- **Nadie cuenta el `Count` de una novedad que reportó** (DA-45, decisión del owner 2026-11-27): `LockNextCandidateAsync` lee
  `wms.incidents` (`verification_task_id`, `reported_by`) por nombre de columna; renombrarlas compila y rompe el filtro. `claim`,
  `assign` del supervisor y la acción `count` también lo rechazan (`CountSelfVerificationRule`, 422 `wms.incident.self_resolution`);
  ya no hay forma de asignárselo. Los reportantes que no aprueban el ajuste salen de toda novedad con `verification_task_id` del
  `Count` de origen, en cualquier estado.
- **El ajuste `CountVariance` se rechaza solo si el saldo cambió desde el conteo** (`CountVarianceFreshness`, 422
  `wms.adjustment.count_stale`): `approve` y `post` lo comprueban; el rechazo, el `Count` nuevo y el re-enlace se **guardan antes del
  `throw`** (como `SyncConflict`), así que no muevas el `SaveChangesAsync` ni escribas recibo ahí. `post` toma los saldos
  (`LockBalancesAsync`, orden del ledger) **después** de la primera lectura: el `Count` nuevo toma `count-key` y numeraciones, que
  van antes que los saldos.
- **`AcceptIntoStock` de un `SyncConflict` es seguro sólo con destino igual, lote presente si la variante es de lotes y cantidad
  dentro de lo que falta**, restando lo que otras novedades ya aceptaron en la misma línea; las resoluciones de una línea se
  serializan con `task-line:{id}` (después del bloqueo del documento, antes de los saldos).
- **La FK de `task_lines.lot_id` no mira tenant, dueño ni variante**: `CreateMoveTaskHandler` lo comprueba antes de guardar, como el
  ledger al confirmar.
- **Un evento de inventario detenido es un mensaje con `claimed_until = 9999-12-31` y `processed_at` nulo** (spec 2026-11-28): el reclamo
  (`claimed_until < now`) y el lote (`claimed_until >= @now`) lo saltan, y la puerta por documento (sólo mira `processed_at`) lo sigue
  contando como pendiente, así que lo posterior de su documento espera. No pongas `processed_at` para «sacarlo del camino» ni borres la
  fila del inbox: descartar (`POST …/discard`) lo marca procesado sin efecto, auditado, y reintentar (`…/retry`) lo deja en cero intentos y
  reclamable. Un `UPDATE … SET claimed_until = now()` masivo (como el de las pruebas) lo revive: filtra por `claimed_until < '9000-01-01'`.
  El tope es el intento 10 (`InventoryRetryCurve`); `ClaimedOutboxConsumer` ya no reprograma pasado el último.
- **Almacenamiento dirigido (`Putaway`, T4): el `task-seq` va antes que los saldos y `DestinationStatus` en los tres sitios.** Lo que la recepción
  deja `Received` en el muelle lo recoge una tarea `Putaway` por línea suelta (variante + lote), generada en la **misma transacción** por
  `PutawayTaskGenerator` desde `ReceivingStockPoster` (confirmar, `CompleteLot`, `LateCount`) y `ReceivingIncidentResolver`
  (`AcceptIntoStock`). Orden de bloqueos: **documento → `inventory-document` → `incident-seq` → `task-seq` → saldos**; generar después del
  ledger toma `task-seq` con los saldos bloqueados y reabre los deadlocks. `TaskTypePolicy.DestinationStatus` (`Putaway` → `Available`, el
  resto conserva el estado de la línea) tiene que usarlo **cada sitio que arme un `LedgerEntry` desde una línea**: hoy `ConfirmTaskLineHandler`,
  `ShortTaskLineHandler` y `ResolveIncidentHandler.MoveIntoStockAsync` (el `SyncConflict` aceptado). Un cuarto sitio sin él deja el stock
  `Received` en el bin y nunca `pickable`, sin error.
- **La sugerencia vive en la línea, no se calcula al leer.** `to_location_id` (la primera) y `suggested_location_ids` (`uuid[]`, hasta 3, sin FK:
  un id viejo falla la validación del destino, no el guardado) los escribe `PutawaySuggester` al reclamar (`ITaskClaimedHook`; `RenewClaim` **no**
  recalcula), tras una confirmación parcial y en `location-full`. Confirmar, `short` y el `SyncConflict` leen `to_location_id` sin saber del tipo:
  no les enseñes `Putaway`. `PutawayCandidateReader` lee `wms.locations` y `wms.stock_balances` **por nombre de columna** (renombrar compila y
  rompe); `HoldsSameProduct` cuenta sólo stock `Available` (consolidar hacia un bin con lo mismo en cuarentena, dañado o bloqueado no sirve) y
  `putaway_priority` se prefiere **descendente**.
- **`location-full` no toca el ledger ni agrega un `TaskEventKind`** (un valor nuevo del enum es un riesgo de despliegue: los pods viejos leen la
  historia por nombre). Sube la `version` de la tarea y deja una novedad `LocationFull` cuyo sujeto es **el bin lleno** (`Available`), con su
  `Count` ciego (DA-44); el orden de bloqueos es operario → tarea → `count-key` → `Count` abierto → `incident-seq` → `task-seq`, sin saldos. Los
  bins que ya no se sugieren se leen de las novedades `LocationFull` con ese `source_task_line_id` (`ListFullLocationsOfLineAsync`, sin columna
  nueva ni índice: si el plan de ejecución lo pide, el índice va en una migración aparte). `QtyMismatch` se declara con `short` (no hay ruta
  propia): lo encontrado va al bin planeado y el `Count` del **muelle** (`Received`) verifica la diferencia; `DeclarableOnShort` recibe el tipo de
  tarea por nombre porque `Control` no ve `Tasks`.
- **El filtro de novedades por valores conocidos (`KnownIncidentValues`) no se quita.** La bandeja (`ListAsync`), el tablero (`CountOpenAsync`) y los
  conteos que verifican novedades (`ListOpenVerifiedByAsync`, `ListVerifiedByAsync`) filtran por los tipos y resoluciones que este build sabe
  leer: una fila con un tipo que sólo conoce un pod más nuevo lanzaría al materializarla y respondería 500 durante el despliegue.
  `IncidentForwardCompatibilityTests` quita los `CHECK` para probarlo. Un camino nuevo que lea novedades **materializadas** pasa por el mismo filtro.
- **`Putaway` no depende de `receiving_enabled`.** `ReceivingGate` es de las escrituras de recepción: reclamar, confirmar, cerrar un `Putaway`
  ya generado y el rescate `POST /tasks/putaway` (`wms.task.manage`, IK, una tarea `Manual` desde el muelle) funcionan con la recepción apagada.
  `PUT /settings/receiving` (`wms.warehouse.manage`, `{ receivingEnabled, version }`, `version = 0` crea) la enciende y la apaga; apagar con
  documentos `Open` es 422 `wms.settings.receiving_has_open_documents` y **encenderla bloquea de inmediato el «Recibir» manual de Compras** de
  toda la empresa (422 `purchases.order.receive_by_wms`). `wms.settings` es **una fila por empresa**, compartida con el aviso en vivo
  (`urgent_free_task_push`, rama FCM): el `GET /settings` y su DTO son los mismos, no crees otra ruta de lectura.
- **Los handlers que escriben al ledger abren la transacción con `await using var tx = await uow.BeginTransactionAsync(ct)`**: si `SaveChangesAsync` lanza `OperationReplayedException`, el `await using` deshace la transacción y el filtro relee el recibo; sin el `await using` la relectura corre sobre una transacción abortada y responde 500 donde tocaba 200. Y `Propose` la abre aunque no escriba movimientos: la numeración `ADJ-…` toma `pg_advisory_xact_lock` (bloqueante) y sin transacción no hay lock.
- **Todo cambio de una tarea que el operario o el supervisor deban ver sale de `WmsUnitOfWork`, no de los handlers** (spec 2026-11-28 §4.1): un camino nuevo que cambie tareas sólo tiene que guardar por `IWmsUnitOfWork` y avisa solo; uno que guarde por otro lado (SQL a mano, otro `DbContext`) queda mudo **sin error**. La decisión es pura y vive en `WmsTaskNoticePlanner` (transición entre la instantánea de antes y el estado final, no el tipo de evento): una tarea `Planned` asignada no avisa hasta publicarse, la reasignación avisa al que la pierde, `Held`/`Cancelled` avisan a asignado y reclamante, y el avance de líneas (`LineConfirmed`, `LineShort`, `LeaseResumed`) **no** toca el tópico de la bodega. Antes de cambiar una regla, corre `WmsTaskNoticePlannerTests`.
- **La instantánea es por unidad de trabajo, no por guardado**: `FlushAsync` guarda sin commitear (`CreateMoveTask`, `ReportIncident`) y EF reinicia los valores originales, así que un «antes» leído en cada guardado vería el estado intermedio. `WmsTaskNoticeBuffer` toma la instantánea la primera vez que ve la tarea (`OriginalValue`, o `null` si nace) y **no la pisa**; `BeginTransactionAsync` y el commit la vacían. Un `ObserveTasks` movido después del `SaveChanges` pierde los eventos `Added` y las instantáneas.
- **Lo en vivo sale después de `CommitAsync`; la campana, antes, en la misma transacción**: `wmsTaskChanged` y `wmsWarehouseTasksChanged` se publican tras el commit (quien relee por HTTP ya ve el cambio) y nunca rompen la escritura (un `try` por publicación, log sólo con ids); `wms.task.notice.v1` se escribe por `IWmsEventPublisher.PublishTaskNotice` **antes** del guardado, así que si el outbox falla la acción falla, y un guardado que lanza desrastrea los avisos para que un reintento en el mismo contexto no los duplique. Una transacción que se deshace o se dispone sin guardar no publica nada.
- **`WmsWarehouseNoticeCoalescer` es estado por pod por diseño** (`MultiReplicaInventory`, `PerPodByDesign`): la primera señal de una bodega sale ya y las de la ventana (1 s) se funden en una al cerrarla; con N pods el peor caso son N eventos por ventana y la pantalla vuelve a pedir el tablero. No lo vuelvas por-commit (una barrida de 100 vencimientos mandaría 100) ni lo muevas a Valkey sin motivo. Una prueba que cuenta eventos tiene que dejar cerrar la ventana antes de contar.
- **El tópico `wms:warehouse:{id}` sólo admite la forma canónica del Guid** (`WmsRealtimeTopics.TryParseWarehouse`): otra escritura cae en otro grupo del hub y nunca recibiría nada. El autorizador (`WmsRealtimeAuthorizer`, prefijo `wms`) lo registra `Program`, no Bootstrapper (que no referencia `Wms.Api`); una bodega ajena, un permiso faltante y un módulo apagado dan el mismo `wms.realtime.topic_forbidden`, nunca un 404. No hay permiso por bodega: se usa `wms.document.read`. El hub trata cualquier tópico con `:` como de presencia (`RealtimePresence.Applies`), así que un `Subscribe` a este tópico recibe un `presenceChanged` vacío y cada desconexión lo anuncia al grupo: es ruido que la pantalla ignora (igual que `support:tasks:{id}`).
- **La campana de una tarea sólo lleva ids y el número** (`taskId`, `taskNumber`, `warehouseId`): nunca cantidades, productos ni ubicaciones. La llave de deduplicación es `wms-task-notice:{eventId}` con el id del `WarehouseTaskEvent` que causó el aviso, por miembro: un segundo asignado posterior es otro aviso y un mensaje reentregado no escribe dos veces. `Held`, `Cancelled`, `LineCancelled` y la reasignación de una tarea en curso son **sólo en vivo**; una urgente de tarea libre no crea entrada de campana (la cubre el push de S4, según el ajuste del tenant).
- **Los dispositivos push los registra `Notifications`, no Tenancy ni Identity** (spec 2026-11-28 §4.5): `notifications.push_devices` se ata a la **membresía** (`tenant_id` + `member_id`), nunca al usuario. `PUT`/`DELETE …/me/devices/{installationId:guid}` son sólo sesión y usan `InAppAuthorization.EnsureMemberAsync` (403 `authorization.denied`, nunca 404); un `installationId` que no es Guid es 404 de ruta. El upsert (`PushDeviceRepository`) va en una transacción y en SQL a mano a propósito: `UNIQUE(installation_id)` hace que `PUT` bajo otra membresía **mueva** la fila (equipo compartido) y `UNIQUE(token)` obliga a borrar antes al anterior dueño del token, o el `INSERT` falla con 23505; el tope es 10 por membresía y se descarta el de `renewed_at` más viejo. Una carrera entre dos `PUT` con el mismo token en instalaciones distintas todavía puede dar 23505 (500); no hay reintento en el servidor. `DELETE` borra sólo si la fila es de la membresía del llamador y responde 204 igual si no existe o es ajena. **El token es una credencial: no va a logs ni a `ToString`** (sólo ids). La purga de filas sin renovar a **270 días** (`PushDevice.StaleAfterDays`; FCM da por vencido un registro de Android inactivo ese tiempo, documentación de «Manage FCM registration tokens», verificada el 2026-11-28) corre en `InAppNotificationRetentionWorker.PurgeStaleDevicesAsync`, el mismo hosted que ya está en `MultiReplicaInventory`, así que no hay clasificación nueva. Sacar a un miembro no borra sus dispositivos: el envío (S4) filtra por membresía activa, y la fila vence sola.
- **El push de una tarea sale de `notifications.push_deliveries`, escrita en la misma transacción que la entrada de la campana** (spec 2026-11-28 §4.6): `WmsInAppConsumer.OnInsertedAsync` inserta una fila por cada entrada **nueva** de `wms.task.notice.v1` (`ON CONFLICT (tenant_id, member_id, dedupe_key) DO NOTHING`, con la `dedupe_key` de la campana) y **con `Notifications:Push:Provider = off` (el default) no inserta nada**: sin fila el procesador no tiene qué enviar, y con `off` ni siquiera reclama. `PushDeliveryProcessor` **no es un hosted service**: lo drena `NotificationsDeliveryWorker` después de los consumidores de la campana (un `?? null` opcional en su constructor, para no tocar las pruebas existentes). Reclamo `FOR UPDATE SKIP LOCKED` + `claimed_until` de 2 min, intento contado al reclamar y tope de 3 (`attempts_exhausted`); un fallo transitorio de FCM deja la fila `Pending` con espera de 30 s por intento (`RetryAt`), no `Failed`. El orden del re-chequeo es membresía y módulo (`IPushRecipientGate`, adaptador `Bootstrapper/PushRecipientGate.cs`) → leída → presencia → dispositivos, y los dispositivos se leen por **tenant y miembro**: no inviertas el orden (la presencia es una llamada a Valkey, la compuerta y la lectura consultas baratas; leída antes de presencia hace que un aviso leído durante la espera termine `read`). Una falla al preguntar la presencia cuenta como «no conectado». **Conectado no es definitivo a la primera** (tarjeta `6WesunL9`): un celular que acaba de salir de la app sigue «conectado» hasta el timeout del hub (30 s), así que la fila se aplaza a `created_at + PresenceRecheck` (45 s) con `DeferForPresence`, que devuelve el intento del reclamo; pasado ese momento, conectado es `Skipped(connected)`. La espera se ancla en `created_at` para que sea una sola sin columna nueva: no la ancles en `now` (se diferiría en bucle) ni la hagas gastar `attempts`. Con al menos un token aceptado la fila es `Sent` (reintentar repetiría el push a los que ya lo recibieron); un `DeleteDevice` borra la fila de `push_devices` por `id` **y** `token`, para no borrar un dispositivo que se re-registró con otro token.
- **`FirebaseAdmin` 3.7.1 sólo vive en `Notifications.Infrastructure`** (`OnlyInfrastructureMayReferenceTheFcmSdk` vigila también `Google.Apis*` y `Google.Api.Gax*`, que arrastra). `Message.Token` está marcado obsoleto en 3.7.1 («Use Fid instead»): se usa con `#pragma warning disable CS0618` en `FcmMessages` porque lo que la app registra es el token de registro de FCM, no un Fid; si una versión futura lo quita, el cambio es ahí y en lo que la app registre. El mensaje es **sólo datos** (sin bloque `notification`), `android.priority = HIGH`, ttl de 30 min y `collapse_key = taskId`; `INVALID_ARGUMENT` borra el dispositivo porque el cuerpo es fijo y nuestro (si el cuerpo cambia, revisa `FcmErrorMapper`). `FcmPushSender` arma el `FirebaseApp` (nombre `qep-push`) en su constructor, **nunca bajo el candado de arranque** (no escribe en la base), y una credencial que no parsea no tumba el host: cada envío responde `Failed` con log `Error`. **No tiene entrada en `MultiReplicaInventory`**: el detector sólo ve campos de estado conocidos (diccionarios, colas, semáforos…) y `EveryClassificationStillMatchesARegistration` marcaría la entrada como obsoleta; su estado por pod (el `FirebaseApp`) es por diseño y el envío duplicado lo cubre el reclamo. `Provider=fcm` no se prende en producción con más de una réplica sin `Valkey:Areas:Presence` (sin ella un miembro conectado en otro pod recibe un push de más).
- **El interruptor del push de la tarea urgente libre es una columna de `wms.settings`, no una tabla aparte** (spec 2026-11-28 §4.7, cambio aprobado el 2026-11-28): `urgent_free_task_push` (`Off` por defecto, `CHECK` en `Off|WarehouseOperators`). Sin fila de `wms.settings` el valor es `Off` y el `GET /wms/settings` devuelve `version = 0`; el primer `PUT /wms/settings/task-push` con `version = 0` crea la fila (dos que crean a la vez chocan en `PK_settings`, que `WmsUnitOfWork` traduce al mismo 412, no 500). La concurrencia va con `version` en el cuerpo y `WmsVersions.Ensure`, **no** `If-Match`. Un valor nuevo del modo es una migración (el `CHECK` y el enum) y su entrada en `UrgentFreeTaskPushModes`: el parseo es por nombre exacto.
- **El push de la urgente libre se decide en `WmsUnitOfWork`, antes de guardar, y sólo con el ajuste en `WarehouseOperators`**: `WmsTaskNoticePlanner` sólo dice «una tarea `Ready` y sin asignado pasó de no urgente a urgente» (`FreeUrgentNotice`, con el actor del `PriorityChanged`); la unidad lee el ajuste (una consulta, sólo cuando eso ocurre: con `Off` el costo en régimen es cero) y resuelve «los operarios» como las membresías con el permiso del tipo de la tarea (`TaskTypePermissions.For`) **y** `wms.document.read`, menos el actor, con tope de 200 y `Warning`. Es Tenancy, otro contexto: si la consulta falla el push no sale y la acción del supervisor sigue; no la muevas a una consulta del contexto de Wms (una falla ahí aborta la transacción). Escribe `wms.task.urgent-free.v1` por operario (sólo ids, sin `taskNumber`); `DiscardUnsavedBellNotices` también los descarta si el guardado falla. Un aviso en la campana del asignado (`WmsTaskUrgent`) **no** depende del ajuste.
- **Un mensaje sin entrada de campana corre el gancho de `InAppOutboxConsumer` sólo si lo pide** (`RunsHookWithoutEntries`): `wms.task.urgent-free.v1` no construye entrada y su entrega de push (sin `in_app_notification_id`, `dedupe_key = wms-urgent-free:{eventId}`) se escribe en `OnInsertedAsync`; el gancho de los demás consumidores sigue corriendo sólo con entradas nuevas, y nunca para un reclamo agotado. Que «no hubo entrada nueva» ya no signifique «mensaje repetido» es lo que obliga a que ese gancho sea idempotente por su propia llave.
- **El pedido de salida (T5) es la foto del pedido de Quotations y la asignación es el segundo nivel de la misma tabla de reservas** (spec 2026-11-28 T5 §5.3): liberar convierte la fila `document_stock_states` de `Reserved` a `HandedToOutbound` (`DocumentStockState.HandToOutbound`, que no toca `LastVersion`) y asignar abre filas de `wms.reservations` **con ubicación** que suman en `stock_balances.reserved` por el ledger. **Cada asignación cierra o reduce la reserva de demanda de su línea** (`IDemandReservations.ShrinkAsync`: `Quantity` es inmutable, así que cierra la abierta y reabre el resto): sin eso el resumen cuenta lo apartado dos veces. Invariante: `reservado = asignado + demanda restante = pedido`. Una línea que el inventario básico apartó por lote o serie no tiene reserva de demanda y se asigna igual, desde la foto del pedido.
- **Todo lo que toca un pedido de salida toma `inventory-document:Order:{orderId:N}` primero, y el pedido se carga ya bajo ese candado** (liberar, asignar, cancelar, y T5c el consumidor): `allocate` y `cancel` leen el id del pedido de Quotations sin rastreo (`FindSourceOrderIdAsync`), toman el candado y recién ahí cargan el pedido de salida, o dos asignaciones leerían el mismo `quantity_allocated`. El orden de comprobaciones de liberar importa: **`already_released` (409) va antes que `stock_state_invalid` (422)**, porque un pedido ya liberado está en `HandedToOutbound` y el 422 taparía el 409 con su `outboundOrderId`.
- **`OutboundAllocator` es plan, bloqueo en orden, revalidación y aplicación, y nunca bloquea en el orden de preferencia** (T5 §5.4): la estrategia pura (`PickAllocationStrategy`) arma el plan sobre candidatos leídos sin bloquear (`IPickCandidateReader`, SQL), `IStockReadQueries.LockBalancesAsync` toma las claves en el orden de `StockKeyComparer`, se vuelve a leer y se verifica que cada clave siga cubriendo lo planeado; si no, se replanifica con lo releído (3 vueltas, después 409 `wms.outbound.allocation_contended`). Se aplica en **un solo** `LedgerBatch` de `ReservationShift`s (sin movimientos) y la cola de saldos se anota con `IDemandReservations.EnqueueChangesAsync` y la encola la unidad de trabajo al guardar (ver la regla de abajo). Un 500 por una asignación es un defecto del plan: lo que el ledger rechazaría con datos de usuario se filtra antes (variante por serie: nada por ubicación; por lote: sólo saldos con lote; sin seguimiento: sólo sin lote) y la línea queda `Short`.
- **La asignación aparta primero de picking y, si no alcanza, de la reserva (T5d), y sólo stock suelto**: el lector de candidatos filtra `handling_unit_id IS NULL`, ubicación física `Active`, `Available`, del dueño `Self` y de la bodega del pedido; `allows_picking` es `Pickable` y `allows_storage` sin picking es `Reserve`. Lo que falta en picking y hay en reserva genera un `Replenish` (una tarea por línea del pedido, `awaiting`); lo que ni ahí alcanza, o una variante sin ningún bin de picking al que reponer, queda `Short`. `OutboundAllocationDto.Kind` es `Reserve` mientras una línea abierta de un `Replenish` apunte a la asignación. Una asignación sobre stock dentro de una unidad logística no existe todavía.
- **Cancelar un pedido de salida tiene una sola ruta de dominio, `OutboundCancellation`**: libera todas las asignaciones (`ReservationShift` negativo por clave, un solo lote), cierra la demanda restante y deja la fila del inventario básico en `Released` con su `LastVersion` intacta. La cancelación del supervisor la usa hoy y la anulación por evento (T5c) debe usarla, no copiarla. Cancelar desde WMS **no** anula el pedido de Quotations: queda `Open` y el stock ya no está reservado por él; re-liberar responde 422 `stock_state_invalid` (la fila está `Released`).
- **La liberación automática (T5c, D-4) corre dentro de `InventoryEventApplier`, después de `state.Advance` y antes de la cola, y no puede lanzar por nada del pedido ni de la regla** (`IOutboundAutoRelease`, `OutboundAutoRelease`): un mensaje que falla se reintenta entero, reserva incluida, así que una regla mal puesta atascaría la reserva del inventario básico (anti-meta de T5 §2). Un pedido sin líneas físicas, sin bodega activa que lo reciba, que Quotations ya movió (no `Open`/`NotPrepared`) o con la asignación en disputa (`wms.outbound.allocation_contended`) queda `Reserved` o `Pending` con un aviso en el log (`IInventoryEventTelemetry.AutoReleaseSkipped`) y lo resuelve el supervisor. Sólo sube lo de infraestructura. **Las líneas del pedido de salida salen del evento y no de una lectura nueva de Quotations** (el evento es la versión que se reservó); `IWmsOrderReader` sólo aporta cliente y transportadora. `ParsedInventoryEvent` trae `Source` y `OrderNumber` (`created` y `cancelled` traen la fuente; `wholesale-approved` no y es `Wholesale`).
- **Una regla `Auto` sin bodega necesita una principal activa al guardarse, y la principal no existe hasta el primer evento del inventario básico**: en un tenant nuevo, `PUT /outbound-rules/{source}` con `Auto` y sin `warehouseId` responde 422 `wms.outbound.rule_invalid` hasta que alguien nombre una bodega o se provisione la principal. Las pruebas marcan la única bodega como principal (`is_principal = true`) antes de guardar la regla.
- **`HandedToOutbound` escucha dos eventos del documento**: `cancelled` → `StockAction.CancelOutbound` (`IOutboundCancellation.CancelBySourceAsync`, que usa `OutboundCancellation.CancelAsync` con el sistema de actor y audita `wms.outbound.cancelled` con `cancelledVia = SourceEvent`) y `edited` → `StockAction.MarkSourceChanged` (D-9: sólo `source_changed_at` y `source_version`, no toca lo apartado). Un `edited` con una versión que no supera la última vista no hace nada, y `prepared`, `archived` y los demás tampoco. Las **tareas** abiertas de un pedido cancelado (los `Replenish`; `Pick` con T6) las cancela `OutboundCancellation` por el sistema y **por `TaskClosedNotifier`** (T5d): una ruta nueva que las cancele sin pasar por ahí deja dependientes `Blocked` para siempre.
- **Las pruebas de integración de pedidos de salida reemplazan `IWmsOrderReader` por `FakeOrderReader`** (`Outbound/OutboundTestSupport.cs`, igual que Compras con `FakePurchaseOrderReader`) y simulan el inventario básico escribiendo la fila `Reserved` y las reservas de demanda por `IDocumentStockStates` e `IDemandReservations`; el adaptador real (`Bootstrapper/WmsOrderReader`) lo prueba `WmsOrderReaderAdapterTests.OrderReaderResolvesTheRealQuotationsSchema` contra el esquema migrado. La búsqueda de «Pedidos por preparar» es por número de pedido: Quotations no busca pedidos por nombre de cliente.
- **Orden de bloqueos con tareas que esperan a otras (T5d, spec §6.6): operario → candado del documento (sólo si la tarea nació de un pedido de salida) → fila de la tarea → sus dependientes (por id) → `count-key` → numeraciones (`incident-seq`, `task-seq`, `adj-seq`) → saldos → cola.** `TaskDocumentLock` toma `inventory-document:Order:{orderId:N}` antes de bloquear la fila en los dos caminos que cierran tareas (`OperatorLineRunner`, `SupervisorTaskRunner`): cerrar un `Replenish` toma la tarea y luego, por el gancho del pedido, el documento; sin el candado primero se cruza con la cancelación del pedido (documento → tareas) en un deadlock. `LockDependentsAsync` va justo tras cargar la tarea, y sólo si `TaskTypePolicy.CanHaveDependents(tipo)` (un tipo nuevo decide ahí). El `Replenish` toma además `LockNumberingAsync` (`task-seq`) **antes** de su única llamada al ledger: cerrarlo puede correr la estrategia otra vez y crear otro, que numera, y numerar con los saldos ya bloqueados reabre el deadlock.
- **Un cierre que re-planifica llama al ledger una segunda vez, y es el único caso**: confirmar o declarar faltante en un `Replenish` hace su llamada (la asignación viaja con la mercancía: `CarriesReservation`), y el gancho del pedido (`OutboundReplenishClosedHook`) puede correr `OutboundAllocator` otra vez, que numera, bloquea y postea el lote nuevo **con lo soltado como `ReservationShift` negativos en el mismo lote**. Las claves de lo soltado entran al bloqueo previo del plan para no bloquear fuera de orden. Cancelar una tarea o su línea (supervisor) hace sólo esa llamada; cancelar el pedido no re-planifica (el pedido ya está `Cancelled` y el gancho no hace nada). Es el riesgo conocido de las vueltas 2 y 3 del alocador, ya sin cambiar: ver el resumen de `OutboundAllocator`.
- **La cola de saldos (`balance_change_queue`) se encola una sola vez, al guardar la unidad de trabajo, y es el último bloqueo** (spec T5 §6.6): `InventoryLedger` y `DemandReservations` sólo **anotan** las claves (`IBalanceChangeQueue.Stage`) y `WmsUnitOfWork.SaveChangesAsync` las encola en un solo `INSERT … ON CONFLICT DO UPDATE` ordenado, después de guardar y antes del commit. Antes el ledger encolaba al final de cada llamada: una transacción que llamaba al ledger dos veces (cerrar un `Replenish` y re-asignar) retenía la fila de la cola entre las dos, y otra que ya tenía los saldos de la segunda y quería encolar formaba un ciclo 40P01 (`ATransactionThatPostsTwiceDoesNotHoldTheQueueRowBetweenItsPosts`). Un camino nuevo que escriba al ledger **tiene que terminar en `IWmsUnitOfWork.SaveChangesAsync`** (lo hace todo handler): sin guardar no se encola nada, y `BeginTransactionAsync`, un rollback o un guardado fallido descartan lo anotado. **No cubre** el riesgo de las vueltas 2 y 3 del alocador, que es de saldos: conservan los bloqueos de la vuelta anterior y toman otros en otro orden; sigue igual (40P01 y reintento del mensaje).
- **`wms.outbound.warehouse_invalid` también es «sin ubicaciones de picking activas»** (spec T5 §7), pero sólo al **liberar a mano** (`ReleaseOutboundOrderHandler`, que mira `warehouse.Locations`: activa, `AllowsPicking`, no virtual). La regla `Auto` (`PUT /outbound-rules`) sigue guardándose con una bodega activa aunque todavía no tenga ubicaciones —el spec no la frena ahí—, y la liberación automática no lanza: un pedido sin dónde asignar queda `Pending`. La re-asignación que dispara `OutboundReplenishClosedHook` se audita con `wms.outbound.allocated` (actor humano de la petición, o de sistema si el cierre no trae miembro), igual que `AllocateOutboundOrderHandler`.
- **Una confirmación parcial de un `Replenish` parte la asignación y la línea tiene que seguir al resto**: el ledger conserva el id de la fila que viaja (con lo confirmado) y deja lo que falta como **otra** fila abierta en la reserva; `LedgerPosting.ReservationRests` dice cuál, y `ReplenishReservations.FollowTheRest` repunta `task_lines.reservation_id`. Sin eso, la segunda confirmación intentaría llevar una fila que ya está en picking y el ledger la rechazaría. Quien lee las asignaciones de una tarea que se acaba de confirmar usa `IOutboundReservations.GetManyAsync` (mira el rastreador): la fila nueva todavía no está en la base.
- **`Blocked` y las dependencias (T5d, spec §5.7)**: `blocked_reason` (`WaitingReplenishment`, `WaitingPicks`) con `CK_tasks_blocked`; una bloqueada sale del pool (`IX_tasks_pool` sólo cubre `Ready` y `Assigned`) y no se publica, retiene, reclama ni asigna; sí se cancela y cambia de prioridad. `UnblockDependentsHook` es el **último** `ITaskClosedHook` (el del pedido, primero): el dependiente sale de `Blocked` sólo si **todas** las demás dependencias están `Done` (mira las otras rastreadas, con su estado en memoria, y excluye la que cierra); si alguna se canceló se queda `Blocked` con un evento «dependencia cancelada». El primer dependiente real es el `Pick` de T6; hoy lo prueba un movimiento que nace `Blocked` (`WarehouseTask.CreateBlocked`). `CatalogVariantUsageChecker` cuenta `Blocked` como abierta.
- **Un `Replenish` cierra con `confirm` y `short` (declara `ShortMove` o `LocationMismatch`, como un movimiento) y su destino lo fija la estrategia**: `AllowsDestinationOverride` es falso. Lo que no llegó se **suelta** y vuelve a contar como demanda (`IDemandReservations.RestoreAsync`; una línea sin reserva de demanda, la de lote o serie del inventario básico, no la recupera). Un `SyncConflict` aceptado sobre una línea de `Replenish` repite el movimiento **sin** llevar la asignación y el ledger lo frena con `wms.stock.reserved`: sin resolver, es del corte que lo necesite.
- **El estado del operario es una fila por membresía y `OperatorAvailability.Change` es la única puerta** (spec 2026-11-30 §4.3, R1):
  `wms.operator_availability` (PK `tenant_id, member_id`), sin fila = `OffShift` con `version = 0`. Repetir el mismo estado, motivo y
  bodega devuelve `null` y no sube la versión (el `PUT` responde 200 sin escribir); `OffShift` → `Paused` es 422
  `wms.availability.invalid_transition`; con `OffShift` la bodega que llega se ignora y se conserva la anterior (el tablero de esa bodega
  lo sigue mostrando). El historial (`wms.operator_availability_events`) recibe **una fila por cambio efectivo**, con dispositivo (nulo si
  `Source = System`); las transiciones de señal (R3) **no** van ahí. La tarjeta de turnos cierra turnos llamando `Change` con
  `AvailabilitySource.System`, nunca con un `UPDATE`. Pausar o salir **no suelta** la tarea en curso: no agregues ahí un `Unclaim`. Sí
  corre su plazo desde el cambio (`ExtendLeaseTo`, spec 2026-12-01 §4.7): con la app conectada en la pausa, el barrido la renovaría para
  siempre. Eso vive en `OperatorStopsWorking`, que también llama el cierre automático del turno (`ShiftCloser`): **un cierre del sistema no
  reimplementa ese paso**, lo llama, bajo el orden operario → fila → turno → tarea.
  El historial retiene al usuario: `WmsUserReferenceProbe` mira `operator_availability_events.member_id` (una membresía). **Toda columna
  nueva con id de membresía o de usuario en el esquema `wms` entra en esa sonda**, o el worker de huérfanos purga al usuario y deja
  historia sin dueño.
- **`PUT /me/availability` toma `task-member:{id}` antes de leer la fila**, la misma clave que las tareas: serializa dos celulares del
  mismo operario (la fila no se crea dos veces) y es el candado bajo el que el motor de R4 revalida la elegibilidad. Orden: operario →
  fila de disponibilidad → tarea. Sin `version` ni `Idempotency-Key` en el cuerpo: el estado es absoluto y gana el último.
- **Toda escritura de la fila de disponibilidad la lee con `LockForUpdateAsync` (`SELECT … FOR UPDATE`, en transacción)** (revisión I-2):
  el barrido de señal la toma igual y escribe `signal_lost_at` sin subir la `version`. Leída sin candado, el `PUT` o el observador del hub
  veían la fila de antes del barrido y EF **no reescribía** la columna que el dominio limpió (coincidía con lo leído): el operario conectado
  quedaba «Sin señal» para siempre. El observador toma sólo la fila (sin `task-member`), para no quedar detrás de un `next` largo; nadie
  espera otra cosa con esa fila tomada, así que no hay ciclo. Prueba de la carrera: `OperatorSignalApiTests.*WhileTheSweepHoldsTheRow*`.
- **Lo en vivo de la disponibilidad sale de `WmsUnitOfWork`, como el de las tareas**: observa las filas `OperatorAvailability` rastreadas
  (instantánea de la primera vez, en `WmsTaskNoticeBuffer`) y tras el commit manda `wmsAvailabilityChanged { version }` al miembro (todos
  sus dispositivos, `IRealtimeMemberPublisher`) **sólo si la versión se movió**, y `wmsOperatorsChanged { warehouseId }` al tópico
  `wms:operators:{id}` de la bodega de antes y la de ahora, uno por bodega y por commit, **sin** el coalescedor del tópico de la bodega.
  También avisa al tablero cuando la «tarea en curso» de alguien cambia (tomarla, cerrarla, soltarla o pasarla a otro; el avance de líneas
  no): al de la bodega de la tarea (`TaskNoticePlan.OperatorBoards`) **y** al de la bodega del turno de esos operarios
  (`TaskNoticePlan.OperatorWorkers`, leída tras el commit), sin repetir si coinciden: `next` acepta cualquier bodega y el tablero que muestra
  al operario es el de su turno. Un camino que cambie la fila por SQL o por otro contexto queda mudo **sin error**.
- **`wms:operators:{id}` pide `wms.task.manage`** (D-2), el módulo y una bodega del tenant; `WmsRealtimeAccess` lo distingue de
  `wms:warehouse:{id}` (que sigue con `wms.document.read`) por la forma canónica del Guid (`TryParseOperators`). Separados a propósito: el
  tópico de la bodega lo escuchan los operarios y el estado de sus compañeros no les toca. No los fusiones.
- **`FK_operator_availability_warehouse` (RESTRICT) está escrita a mano en `AddOperatorAvailability`**: el dominio guarda la bodega como
  `Guid` y la clave de `Warehouse` es un `WarehouseId`, así que EF no la declara y el snapshot no la conoce. Hoy las bodegas no se borran;
  si algún día se borran, el 23001 de esta FK se traduce por nombre en `WmsUnitOfWork` o sale 500.
- **La lectura de disponibilidad filtra por `KnownAvailabilityValues`** (estado, motivo y origen que este build conoce), como
  `KnownTaskValues`: `FindAsync`, `ListOfWarehouseAsync`, `FindManyAsync` y `ListChangesAsync` saltan una fila de un pod más nuevo.
  `LockForUpdateAsync` **no** filtra a propósito: una fila con un valor desconocido hace fallar el `PUT` (500 al materializar) en vez de
  crear otra; se acepta porque un valor nuevo llega con su migración y su build.
- **`NoSignal` es derivado (`OperatorAvailabilityStatuses.Derive`) y nunca se escribe**: en turno y con `signal_lost_at`. Cualquier cambio
  efectivo de estado limpia `signal_lost_at` y fija `signal_seen_at`.
- **La señal del operario no tiene polling ni latido HTTP** (spec 2026-11-30 §6, R3). Tres caminos y ninguno sube la `version` ni va al
  historial: (1) `WmsConnectionObserver` (el hub, por `IAppMemberConnectionObserver`) estampa `signal_seen_at` y limpia `signal_lost_at`
  al conectar y al cerrar la última conexión del pod, **sólo** en filas en turno; (2) el `PUT /me/availability` es señal; (3)
  `OperatorSignalSweeper` toma con `FOR UPDATE OF a SKIP LOCKED` las filas en turno con señal y sin una desde más que
  `wms.settings.signal_lost_minutes` (10 sin fila; lo lee por nombre de columna) y pregunta al hub por `IWmsOperatorReachability`: al
  conectado le corre la marca (una conexión larga no «late»: sin eso se miraría en cada pasada), al resto `LoseSignal`. **Una falla al
  preguntar la presencia cuenta como «conectado»**, al revés que el push: marcar sin señal a alguien conectado le quita trabajo. Los tres
  guardan por `WmsUnitOfWork`, que avisa al tablero cuando la señal se pierde o se recupera (`AvailabilitySnapshot.SignalLost`) sin avisar
  al miembro. El barrido espera en `DoorbellQueues.WmsAssignment` (red de 15 s; R4 la timbra) o el próximo vencimiento, y sin timbres cada
  `Wms:Workers:OperatorSignalSweepSeconds` (15); en las pruebas no corre solo (`WorkerStartupSeconds`): se llama `RunOnceAsync`.
- **«Sin señal» exige `Valkey:Areas:Presence` con más de una réplica**, el mismo requisito del push: sin el área, el barrido pregunta la
  presencia del pod que lo corre y marcaría sin señal a un operario conectado a otro pod. El observador del hub sólo informa la última
  conexión **de su pod**; si otro pod sigue con una, la marca la corrige el barrido.
- **`IWmsOperatorReachability.FindReachableAsync` cuenta un dispositivo push sólo con `Notifications:Push:Provider = fcm`** (con `off` o
  `log` no sale ningún push): lo usa el motor de R4. El adaptador (`Bootstrapper/WmsOperatorReachability.cs`) lee
  `notifications.push_devices (tenant_id, member_id)` por nombre de columna; su prueba corre contra el esquema migrado
  (`OperatorSignalApiTests.ReachabilityAdapterReadsThePushDevicesSchema`).
- **El motor de asignación automática despierta por `wms.assignment_wakeups`, nunca por un barrido de tareas** (spec 2026-11-30 §5.4, R4).
  `WmsUnitOfWork` planea con las mismas instantáneas de los avisos (`WmsAssignmentWakeupPlanner`) y hace el upsert **dentro** de la
  transacción, después de guardar: una tarea que **queda** `Ready` sin asignado (de un tipo `Automatic`), un operario que **queda** elegible
  (pasa a `Available`, recupera la señal, cierra o suelta su tarea en curso) **o que deja de serlo** (para soltar su oferta), y un tipo que
  pasa a `Automatic` (todas las bodegas activas del tenant). Sólo si el tenant tiene algún tipo `Automatic`. El `INSERT … ON CONFLICT` timbra
  `wms_assignment` tras el commit (`QueueDoorbellInterceptor`). Sin transacción explícita el cambio ya se confirmó: el despertador que falla
  se loguea y no lanza.
- **El despertador no es la única entrada: cada pasada del motor reconcilia** (revisión I-1). `AutoAssignmentStore.ReconcileAsync` pide (con
  `ON CONFLICT DO NOTHING`) las bodegas con tareas `Ready` libres de un tipo `Automatic` y alguien `Available` con señal, con la fila marcada
  por `Wms:Workers:AssignmentEngineSeconds` (sin la marca, una bodega sin a quién ofrecer se pediría en cada pasada y el `INSERT` timbraría
  en bucle). Así un despertador perdido, un operario inalcanzable que vuelve antes del umbral de señal o un cambio por SQL se recuperan en
  esa cadencia. Y **una bodega con trabajo pendiente no se borra**: el plan devuelve `RetryAt` (el fin del primer enfriamiento que dejó una
  tarea sin oferta, `AutoAssignmentPlanner.RetryAt`, o `RetryDelay` si falló la alcanzabilidad) y la fila se queda marcada hasta ese
  momento. No metas el horario de la reconciliación en un campo del worker: lo convierte en un singleton con estado (`MultiReplicaInventory`).
  Límite conocido: el plan mira las 200 tareas libres más antiguas (`TaskWindow`).
- **`WmsAssignmentWorker` aplica cada par bajo `task-member:{id}` → `FOR UPDATE` de la tarea, y revalida** (tarea `Ready`, sin asignado, de
  la bodega y de un tipo `Automatic`; operario disponible ahí, con señal, sin tarea en curso ni otra oferta). Lo que arma el plan
  (`AutoAssignmentStore`) **no bloquea nada**: tomar la tarea antes que el operario invierte el orden de `next`/`claim` y se traba. Por eso
  las ofertas vencidas también se leen sin candado y se retiran bajo los dos. Dos réplicas no corren la misma bodega (`FOR UPDATE SKIP LOCKED`
  + `claimed_until` de 60 s en el despertador); al terminar borra el pedido sólo si `requested_at` no cambió, y si un par no se pudo aplicar
  corre la marca 5 s. `TaskMemberLocks` es pública desde R4 por esto: no la dupliques con otra clave.
- **La oferta es una asignación del sistema con plazo** (`WarehouseTask.OfferTo`, `offer_expires_at = now + 3 min`, D-4): sale sola la
  campana, el `wmsTaskChanged` y el push de «te asignaron». Reclamarla (`next`/`claim`) la acepta; cualquier asignación, retención o cierre
  limpia el plazo (gana el supervisor) y el motor **nunca** toca una tarea `Assigned` sin `offer_expires_at`. Sale por `WithdrawOffer` con
  un `Unassigned` cuyo `member_id` es el operario y cuyo `detail` es `OfferExpired` (activa el enfriamiento de 15 min para él, que el
  motor lee por nombre junto con `Unclaimed`/`Skipped`) u `OfferReleased` (pausa, salida, sin señal: sin enfriamiento). **No agregues un
  `TaskEventKind`**: renombrar esos detalles compila y apaga el enfriamiento. El `PUT /me/availability` suelta la oferta en el acto; el
  barrido de señal **no** (no puede bloquear tareas): despierta la bodega y la suelta el motor.
- **Alcanzable = conectado al hub o con dispositivo push y `Provider = fcm`** (`FindReachableAsync`): sin eso el motor no ofrece (rotaría
  la tarea entre celulares mudos cada 3 min). Una falla al preguntar no ofrece nada en esa pasada. Con más de una réplica exige
  `Valkey:Areas:Presence`, como la señal.
- **`next` exige `Available` sólo con `Wms:Availability:NextRequiresAvailable = true`** (D-8, R5; `WmsAvailabilityOptions`, apagado por
  defecto). Es un ajuste de **despliegue**, no del tenant: se prende cuando la app con «Iniciar turno» (Android 1/5) está en todos los
  celulares; antes, la app vieja no tiene cómo ponerse disponible y `next` le respondería 422 siempre. Se mira bajo `task-member:{id}`,
  antes de retomar la tarea en curso; sin fila es `OffShift`. El handler recibe el objeto de opciones (Application no depende de
  `Microsoft.Extensions.Options`): las pruebas lo cambian registrando otro `WmsAvailabilityOptions`.
- **El resumen del turno (`shift`, D-7) lee `wms.task_events` por nombre** (`kind = 'Completed'`, `member_id`, `recorded_at`) en
  `OperatorAvailabilityRepository.CountCompletedTasksAsync`: renombrar `TaskEventKind.Completed` compila y deja `tasksCompleted` en 0. La
  sirve el índice parcial `IX_task_events_member_completed` (`WHERE kind = 'Completed'`, migración `AddTaskEventsMemberCompletedIndex`):
  el mismo renombre lo deja sin uso, también sin error.
- **La disponibilidad del selector de asignado es la de la persona en la empresa, no en la bodega del selector** (spec §7.3): alguien
  `Available` en otra bodega sale `Available`. Asignar a alguien en pausa se permite.
- **El modo de asignación por tipo vive en `wms.task_assignment_modes` y no como colección de `WmsSettings`** (spec 2026-11-30 §4.4, R2):
  `WmsSettings` es del área `Inbound` y no puede conocer `WarehouseTaskType` (`DomainAreasOnlyDependDownwards`), así que la fila
  (`TaskAssignmentModeSetting`) es del área `Tasks` y cuelga de `wms.settings` con FK `Cascade`. **Los protege la `version` de la fila de
  ajustes**: `PUT /settings/assignment` la sube una sola vez (`WmsSettings.MarkChanged`) si cambió un umbral o el modo **efectivo** de algún
  tipo; un camino que escriba modos sin subirla deja a la consola sin 412. Un tipo sin fila vale `AssignmentModePolicy.Default` (`Free`), y
  el `GET /settings` trae **todos** los tipos en el orden del enum. La lectura salta filas con un tipo o modo desconocido (como
  `KnownTaskValues`). Los umbrales (`signal_lost_minutes` 2–60, `inactivity_minutes` 5–240) son columnas de `wms.settings` con default en
  la base (10 y 30), así que un pod viejo que inserta la fila sin ellas queda con los del owner. Un tipo sin fila puesto en su valor por
  defecto **no** escribe fila (ese caso no sube la versión y dos `PUT` a la vez chocarían). Un choque con `PK_task_assignment_modes` es 412
  (`WmsUnitOfWork`): pasa cuando otra petición escribió el mismo tipo entre la lectura y el guardado, y durante un despliegue cuando un
  pod viejo intenta escribir un tipo cuya fila tiene un modo que no conoce (la salta al leer y la cree inexistente). En ese mismo
  despliegue, el pod viejo **lee ese tipo como `Free`** (salta la fila y aplica el default): abre su pool en `next` y deja salir la urgente
  libre hasta que termine el rollout. Se acepta porque dura sólo el despliegue; un modo nuevo llega con su migración y su build.
- **«Siguiente tarea» decide el pool por modo** (`AssignmentModePolicy.SplitForNext`, spec §5.1 y §7.6): `LockNextCandidateAsync` recibe
  los tipos `Free` (pool y lo asignado a quien pide) y los `Manual`/`Automatic` (sólo lo asignado a quien pide). Sin filas todo es `Free` y
  el comportamiento es el de antes. En `Automatic` lo asignado incluye la oferta del motor (R4): reclamarla con `next` o `claim` la
  acepta y limpia `offer_expires_at`. **El push de la urgente libre va a quien puede actuar**
  (`UrgentFreeAudience.PermissionFor` en `WmsUnitOfWork.WriteUrgentFreeNoticesAsync`; D-12 del spec, resuelta por el owner el 2026-12-01 y
  ajustada en R4): en `Free`, los operarios del tipo; en `Manual`, los supervisores (`wms.task.manage`), porque los operarios ya no pueden
  pedirla; en `Automatic`, **nadie** (`null`): la oferta del motor es una transición a `Assigned` con su campana y su push, y un segundo push
  mandaría a otros a un 204. Mismo evento y llave, sin campana, nunca el actor; con el ajuste en `Off`, nadie. El consumidor de
  Notifications no distingue a unos de otros (lee el `memberId` de cada mensaje): no le enseñes roles. Reanudar una tarea que el barrido devolvió
  a `Ready` con su token (DA-34) no pasa por el modo: sigue siendo suya aunque el tipo esté en `Manual`; no es una fuga del pool.
- **La zona horaria de los turnos vive en el horario de la bodega, no en `wms.warehouses`** (spec 2026-12-01 §4.2, S1):
  `warehouse_shift_schedules.time_zone` nula = la del tenant (`ITenantClock`), y la efectiva sale calculada en el DTO. No la pases a
  `UpdateWarehouseRequest`: es posicional y obligatorio, y una consola vieja que no la mande la borraría en cada edición de la bodega. Se
  valida como `Tenant.ValidateTimeZone` (IANA, `ShiftTimeZones`, repetido porque el dominio de Wms no ve el de Tenancy).
- **Las horas de los turnos son puras y no leen el reloj** (`ShiftScheduleCalculator`): reciben el instante y la zona. Local → UTC con las
  reglas de `TenantCalendar` (hueco → primer instante válido; ambigua → la primera). Los días de un turno son los días en que **empieza**
  (máscara `1 << DayOfWeek`), el turno pertenece al día en que empieza y la ventana de inicio anticipado es la tolerancia (D-3). Los solapes
  se comparan en minutos de pared sobre una semana circular (la noche del domingo choca con la mañana del lunes). Las pruebas usan zonas
  reales y buscan la fecha del cambio de hora en la base de zonas, nunca una fecha escrita a mano.
- **El índice único de nombres de turno es por `lower(name)` y lo escribe la migración a mano**, igual que
  `FK_warehouse_shift_schedules_warehouse`: el snapshot no conoce ninguno. Como EF no lo ve, no sabe ordenar un intercambio de nombres ni un
  borrado seguido de un alta con el mismo nombre: `PUT /warehouses/{id}/shifts` toma `shift-schedule:{id}` en una transacción, compara la
  `version` y, si hace falta, suelta antes los nombres (`WarehouseShiftSchedule.ReleaseNames`: borra lo que no viene y deja con nombre
  provisional `~{id}` lo que se renombra a un nombre ocupado) y manda ese paso con `FlushAsync` antes del reemplazo. No quites ese paso
  «porque no hace falta»: sin él un intercambio responde 500 por `IX_warehouse_shifts_name`. Un horario nuevo sin cambios no escribe fila.
- **La tolerancia y la duración máxima son columnas de `wms.settings` con default en la base** (`shift_grace_minutes` 30 en 0–120,
  `max_shift_minutes` 600 en 60–960), cambiadas por `PUT /settings/shifts` con la misma `version` de la fila (`MarkChanged` una vez). La
  tolerancia se lee al barrer (mueve el cierre de los turnos abiertos) y la duración máxima al abrir el turno (rige desde el siguiente).
- **El turno del operario es `wms.operator_shifts`, a lo sumo uno abierto por membresía, y su fin se fija al abrir** (spec 2026-12-01 §4.6,
  S2): lo abre `OperatorShiftLifecycle.OpenAsync` en el `PUT /me/availability` que pasa de fuera de turno a `Available` (después de `Change`,
  misma transacción) y lo cierra con `Operator` el que pasa a `OffShift`; pausar, volver o cambiar de bodega no lo tocan (no se «renueva»
  cambiando de bodega). Orden de candados: `task-member` → fila de disponibilidad → turno (`LockOpenAsync`, `FOR UPDATE`). El índice único
  parcial `IX_operator_shifts_open` no le dice a EF en qué orden escribir: si queda un abierto de antes, se cierra y se manda con `FlushAsync`
  antes del alta. `operator_shifts.member_id` está en `WmsUserReferenceProbe` y las lecturas filtran por `KnownShiftValues`.
- **El motivo «Fin de turno» vive en `operator_shifts.end_reason` (`ShiftEnd` o `MaxDuration`), no en `PauseReason`** (§4.7):
  `CK_operator_availability_pause` prohíbe un motivo fuera de `Paused`. El historial de disponibilidad sólo ve un `OffShift` con
  `source = System` y dispositivo nulo.
- **El cierre automático es el segundo paso de `OperatorSignalSweeper` y está apagado por defecto** (`Wms:Shifts:AutoCloseEnabled`,
  `WmsShiftOptions`, D-7): con la app vieja un cierre la dejaría mostrando «Disponible». `ShiftCloseSweep` lista sin candados los vencidos
  (tolerancia leída de `wms.settings.shift_grace_minutes` **por nombre de columna**, como el umbral de señal; `ends_at <= now` usa
  `IX_operator_shifts_due`) y `ShiftCloser` cierra cada uno en su transacción bajo `task-member` → fila → turno, **revalidando** (mismo id,
  abierto, vencido con la tolerancia de ahora). No tomes la fila con `SKIP LOCKED` antes del candado del operario: invierte el orden de bloqueos
  y se cruza con su `PUT`. El cierre no exige `Valkey:Areas:Presence`.
- **Lo que pase al «dejar de estar disponible» va en `OperatorStopsWorking`** (antes `OperatorOfferRelease`), que comparten el
  `PUT /me/availability` y `ShiftCloser`: un efecto nuevo agregado sólo al handler deja al cierre automático sin él, sin error. Hoy suelta la
  oferta automática y corre el plazo del reclamo de la tarea en curso desde el cambio (`ExtendLeaseTo`); la tarea sigue siendo suya en los
  dos caminos (`AutoCloseStartsTheClaimLeaseLikeAManualClose`).
- **La migración `AddOperatorShifts` abre un turno `MaxDuration` a quien está en turno al desplegar**, desde `shift_started_at` y con
  `max_shift_minutes` de su fila de ajustes. El `business_day` de esos turnos sale de la zona del horario de la bodega o, sin horario, de UTC:
  una migración de Wms no lee `tenancy.tenants`. Si ya pasó el máximo, el primer barrido con el interruptor prendido los cierra.
- **«Seguir trabajando» (`POST /me/shift/extensions`, S3) mira el `endsAt` viejo antes que la ventana** (`OperatorShift.Extend`): tras la
  primera extensión el aviso se mueve una hora y el segundo toque (otro celular, doble toque) caería antes de él y respondería
  `wms.shift.extension_not_due` en vez del 200 sin cambios del spec. Orden de las reglas: cerrado o `now >= closesAt` → `wms.shift.not_open`;
  `endsAt` distinto (menos de 1 ms, la base guarda microsegundos) → `null`, nada se escribe; `now < warnAt` → `extension_not_due`. Toma
  `task-member` → fila → turno, el mismo orden del cierre, así que el que gana el candado decide y el otro revalida. Sin auditoría aparte: la
  fila de `operator_shift_extensions` es la traza (su `member_id` está en `WmsUserReferenceProbe`; FK en cascada al turno y sin navegación).
- **Extender sólo sube la `version` de la disponibilidad** (`OperatorAvailability.TouchShift`, sin evento de historial ni `ChangedAt`): es lo
  que hace que `WmsUnitOfWork` mande `wmsAvailabilityChanged` a los otros dispositivos y `wmsOperatorsChanged` al tablero. La instantánea de
  `WmsTaskNoticeBuffer` ya compara la versión: no le agregues un caso para el turno. Si un día extender deja de subir la versión, la app no
  reprograma la alarma de `warnAt` y nada falla.
- **La lista del supervisor (`GET /warehouses/{id}/operator-shifts`) corta por `business_day` de la bodega donde se inició el turno**, no por
  `started_at`: la Noche que empieza el martes es del martes aunque termine el miércoles. Sin `day`, el hoy de la zona efectiva (la del
  horario o la del tenant). El tablero suma `extensions` (cuántas) además de `extendedMinutes`.
- **La asignación nunca aparta un lote vencido** (owner, 2026-11-29): `PickAllocationStrategy.Plan` recibe `today` —la fecha del huso de la empresa, que `OutboundAllocator` saca de `WmsNumberingDay`, no de `DateTime.UtcNow`— y descarta el candidato con `ExpirationDate < today` (el que vence hoy sí se aparta; sin vencimiento siempre sirve), vigile o no la variante el vencimiento. Si sólo queda stock vencido la línea queda `Short`. El filtro vive **sólo en la estrategia**, no en el SQL de `PickCandidateReader`: el lector no conoce el huso. No hay margen de días mínimos de vida útil.
- **`HANDLING` se reconoce por identidad, no por código ni por rol** (T6, spec 2026-11-29 §5.2): `warehouses.handling_location_id` apunta a la única ubicación `Handling` de la bodega (`IX_locations_handling`, único parcial `(warehouse_id) WHERE role = 'Handling'`). Nace con `Warehouse.Create` (un `Bin` en la raíz, físico, sin almacenamiento ni picking, código `HANDLING` o el primero libre `HANDLING-1`…) y la migración `AddPickingLocations` rellena las bodegas anteriores con `HandlingBackfillSql` (idempotente, inactivas incluidas, no sube la `version`). Un pod viejo puede crear una bodega sin ella después de la migración: el camino que la necesite llama `Warehouse.EnsureHandlingLocation`, que adopta una `Handling` sin id antes de crear otra (el índice no admite dos). `UpdateLocation` y `RemoveLocation` la rechazan con `wms.location.virtual_immutable` comparando con `HandlingLocationId` (más estricto que la zona y el muelle de recepción, que sí se editan); el rol `Handling` por la API es `wms.location.role_not_allowed` (`LocationCodes.IsSystemRole`), y un `Move` no la acepta como origen (`wms.task.location_invalid`; como destino la frena `AllowsStorage`). El `Down` no estrecha `CK_locations_role` ni borra las ubicaciones: pueden tener saldos. **`Packing` nunca lleva banderas**: alta o edición con `allowsStorage` o `allowsPicking` en `true` es `wms.location.role_not_allowed`, porque la asignación y el putaway filtran por banderas, no por rol.
