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

- **«Limpiar» `wms.stock_movements` con SQL falla a propósito**: `trg_stock_movements_immutable` lanza `wms.ledger.immutable` ante `UPDATE`/`DELETE`, también en pruebas y en local; la corrección es un `Reversal` por la API. **El único `DELETE` admitido es el de `WmsTenantDataPurger`** (spec 2026-12-10 §2.5, aprobado por el owner): desde `AllowLedgerPurgeOnTenantDeletion`, `wms.reject_ledger_mutation()` deja pasar un `DELETE` cuya fila tenga el `tenant_id` que nombra el ajuste local `wms.tenant_deletion_purge` (`set_config(…, true)`, muere con la transacción), y el purgador sólo lo pone para una empresa con su eliminación pedida (`ITenantDeletionState`), por lotes sobre la tabla madre. `UPDATE` nunca pasa, ni con el ajuste. No reutilices el ajuste para otra limpieza, no lo pongas con `is_local = false` y no edites `InventoryLedgerSql` para tocar la función: va en una migración nueva con su `Down`. **El `Down` de `AddInventoryLedger` está vacío a propósito**: no quita tablas, vistas ni el trigger, y después de bajarlo el `Up` no se vuelve a aplicar solo (el `CreateTable` de EF no es idempotente): el rollback es revertir el código y dejar el esquema. Un `TRUNCATE` sí pasa (no es DML por fila), sobre la tabla padre y sobre cada partición mensual: **hoy nada en el repo lo impide en producción** (`k8s/` no declara el rol ni sus privilegios y las migraciones corren con la conexión de la aplicación). Quitarle `TRUNCATE` sobre `wms.stock_movements` y sus particiones —incluidas las que crea cada mes `PartitionMaintenanceWorker`— es una tarea **pendiente de la plataforma**, en el repo `migracion-k8s`. En local no lo uses fuera de una base desechable.
- **La clave de `stock_balances` es `UNIQUE … NULLS NOT DISTINCT`**: dos filas con `lot_id` nulo y el resto igual chocan; desde `AddHandlingUnitDimension` (D-12) la clave incluye `handling_unit_id` entre el lote y el estado, también `NULLS NOT DISTINCT` (`NULL` = suelto), y un `ON CONFLICT` a mano tiene que nombrar las siete columnas o responde `42P10`; el `Down` de esa migración está vacío y revertir sólo el código deja el upsert viejo de seis columnas en `42P10`: hay que recrear a mano el índice sin la unidad. La guarda que rechazaba toda entrada con unidad (`EnsureNoHandlingUnits`) la retiró T7: hoy `InventoryLedger.PostAsync` acepta claves con placa, bloquea las placas del lote por id antes que los saldos y la valida (inexistente → `wms.handling_unit.invalid`, `Closed` como destino → `wms.handling_unit.closed`, una placa en dos ubicaciones → `wms.handling_unit.split_location`) y cierra la `Active` que queda sin saldo; `CatalogVariantUsageChecker` no mira placas. Un `INSERT` a mano lleva `lot_id = NULL` para una variante sin lote, `handling_unit_id = NULL` y `allows_negative` y `warehouse_id` copiados de la ubicación; `on_hand < 0` sólo pasa el `CHECK` si `allows_negative`, que es `true` para las virtuales de rol `Supplier`, `Customer` y `Adjustment` y **`false` para `Transit`** aunque sea virtual (códigos `PROVEEDOR`, `CLIENTE`, `AJUSTE` y `TRANSITO` desde la semilla inicial). `stock_balances` no guarda si la ubicación es virtual: eso se lee de `locations.is_virtual` (las vistas y las sondas ya hacen el join).
- **La placa de recepción (T3b) nace `Building` sin saldo y se sella con la recepción**: lo contado vive en `receipt_counts` (la placa
  está en la clave de suma) y entra al saldo de la placa al confirmar. Orden de bloqueos al confirmar: documento → fila de la recepción →
  `inventory-document:PurchaseOrder` → `incident-seq` → `task-seq` → placas (ledger) → saldos. Después del ledger, confirmar y descartar
  llaman a `ReceiptHandlingUnitSeal` (`SealAfterReceipt`), que **lee el saldo**: `Active` si tiene, `Closed` si está vacía. No la selles
  con `hasStock: false` a ciegas: un conteo tardío aceptado con la recepción todavía contando (la orden se des-confirmó y volvió) ya puso
  saldo en una placa `Building`, y una placa `Closed` con stock es la anti-meta del spec. Lo de una placa **no se cruza ni genera `Putaway`
  suelto** (`PutawayLines`, `CrossDockReceiving`, `ReceivingIncidentResolver` lo filtran): la placa entera recibe un `Putaway` de placa (T4b, abajo).
- **El `Putaway` de placa (T4b) nace sólo para la placa lista, y la línea de placa no tiene variante.** Lista = en el muelle y no `Closed`, con
  saldo y **todo** `Received`, sin novedad de recepción abierta (`IncidentCatalog.IsReceiving`) salvo la que se resuelve, y sin otro `Putaway` de
  placa abierto (éste se mira con `task-seq` tomado). `HandlingUnitPutawayPlanner` lo decide **antes** del ledger con el contenido más el delta del
  hecho; lo llaman `ReceivingStockPoster` (confirmar, `CompleteLot`, `LateCount`) y `ReceivingIncidentResolver` (`AcceptIntoStock`/`ReturnToSupplier`
  de un sobrante con placa). Una placa `Building` sólo cuenta al confirmar su recepción (la sella en la misma transacción): almacenarla antes haría
  chocar el confirmar con la placa cerrada en el bin. Orden de bloqueos: documento → `inventory-document` → `incident-seq` → `task-seq` → **placa**
  → saldos, también en el rescate (`POST /tasks/putaway` con `handlingUnitId`: numera y después bloquea la placa; el alcance de la placa se
  autoriza **antes** de compararla con la bodega y el dueño pedidos, o el 422 delata que existe). La línea de placa
  (`WarehouseTaskLine.IsHandlingUnitLine`: variante nula, cantidad 1, `Received`) la entienden por rama propia el sugeridor
  (`RankForHandlingUnit`: claves compartidas, todas las clases, que quepa la suma), confirmar (`HandlingUnitPutawayMover`: la placa se mueve al bin y
  se **desarma** ahí, D-1 opción C: cada clave suelta y `Available`, el ledger la cierra), el `SyncConflict` aceptado (repite el movimiento de
  placa), `location-full` (la placa en el sujeto, **sin `Count`**) y `short` (sólo `QtyMismatch` con 0: desarma en el muelle y deja un `Putaway`
  suelto por clave). Un sitio nuevo que lea `line.RequireVariant()` en un `Putaway` revienta con la línea de placa.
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
- **`ExtendLeaseTo` no sube `version` a propósito** (el latido HTTP y su `Heartbeat` de dominio se retiraron en R2, 2026-12-03): si la
  subiera, cada renovación del barrido o del hub dejaría en 412 la pantalla del supervisor. `ExtendLeaseTo` tampoco mueve `LastActivityAt` (D-5 del spec 2026-12-01: estar conectado no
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
  señal, que cuenta como conectado y escribe). `RunOnceAsync` sigue devolviendo cuántas venció. `POST /tasks/{id}/heartbeat` se retiró en
  R2 (2026-12-03, D-3): ya no existe la ruta y responde 404.
- **Con más de una réplica, «conectado» del barrido de reclamos exige `Valkey:Areas:Presence`**: sin el área pregunta la presencia de su
  pod y **vencería el reclamo de un operario conectado a otro pod mientras trabaja** (regresión frente al latido). Valkey caído responde
  el registro del pod sin lanzar: el riesgo existe mientras dure la caída y se acepta, como en la señal.
- **Los dos observadores del hub comparten el `DbContext` del scope: el que falla descarta lo suyo antes de relanzar** (tarjeta
  `mY3zIw5J`, punto 1). `WmsConnectionObserver` y `WmsClaimConnectionObserver` envuelven su trabajo en try/catch y llaman
  `IWmsUnitOfWork.DiscardPendingChanges()` antes del `throw`; sin eso, los cambios a medias del que falló viajan en el `SaveChanges` del
  otro, o deshacen la extensión del lease. Un observador nuevo en ese scope hace lo mismo.
- **Riesgos aceptados del reclamo por el hub** (decisión del owner, 2026-12-03, tarjeta `mY3zIw5J`, puntos 2 a 4; sólo se documentan):
  (2) dos carreras de ventana estrecha entre `TaskLeaseSweeper` y el observador al desconectar o reconectar, que no le quitan la tarea a
  quien sigue conectado; (3) varias réplicas sin `Valkey:Areas:Presence`, el punto de arriba; (4) durante un rolling deploy, un estado de
  disponibilidad desconocido cuenta como trabajando. Si alguno se vuelve real, se abre tarjeta con la prueba que lo reproduce.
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
- **Después de contado sigue a ciegas (988):** un DTO nuevo con saldos o diferencias pide `wms.stock.read` u oculta la cantidad, como
  `AdjustmentDto.WithoutCountedQuantities` (una línea por clave y sin estado: en el muelle el estado dice el signo),
  `IncidentDtoComposer`, `StockQuantityVisibilityFilter` (`available`) y `AdjustmentReplayFilter` (los recibos guardan lo que vio quien actuó).
  El visor de la bodega (`layout/bins`) es la excepción aprobada: muestra cantidades con `wms.document.read`.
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
  `throw`** (como `SyncConflict`), así que no muevas el `SaveChangesAsync` ni escribas recibo ahí. El recuento se enlaza en
  `incidents.recount_task_id` (`LinkRecount`, y lo heredan las que rehacía el conteo viejo), **no** en `verification_task_id`: ese enlace
  decide también quién puede contar (DA-45) y dejaría sin recuento a quien contó. `post` toma los saldos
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
- **El consumidor de inventario no escribe nada de una empresa en eliminación** (spec 2026-12-10 §2.6): `WmsInventoryEventsProcessor`
  pregunta `ITenantDeletionState` por el `tenantId` del payload antes de `IInventoryEventApplier` y, con la eliminación pedida, marca el
  mensaje procesado sin efecto (`LogTenantDeleted`), sin reserva, asiento, estado ni detención. Un asiento escrito después del purgador
  dejaría filas inmutables que ninguna eliminación posterior borra (una `Completed` no se reintenta). Un worker nuevo de Wms que escriba
  filas de una empresa lleva la misma guarda.
- **`BalanceChangePublisher` no publica los saldos de una empresa en eliminación** (tarjeta 623): pregunta una vez por empresa del lote,
  las claves salen de la cola igual (lo mismo haría el purgador) y **devuelve las claves sacadas, no los eventos publicados**, porque el
  ciclo compara ese número con `BatchSize` para saber si queda más (`ATenantBeingDeletedPublishesNoBalanceAndTheOthersDo`).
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
  `Count` ciego (DA-44); **un bin `Blocked` o `Counting` reportado lleno se ignora en silencio** (decisión del owner, 2026-12-04: sin novedad ni `Count`, mismo 200 y versión +1, sugerencia recalculada); el orden de bloqueos es operario → tarea → `count-key` → `Count` abierto → `incident-seq` → `task-seq`, sin saldos. Los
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
- **`wmsStockMoved` sale del ledger y de `WmsUnitOfWork`, no de los handlers, y es un aviso por ruta**: `InventoryLedger.PostAsync` anota cada movimiento en `WmsStockMovedBuffer` (scoped, con lo que ya tiene en memoria: bodega y `IsVirtual` de cada ubicación y el código de las placas bloqueadas; ninguna consulta nueva) y `WmsUnitOfWork.SaveChangesAsync` lo planea con `WmsStockMovedPlanner` y lo publica **tras `CommitAsync`**, directo por `IRealtimePublisher` al tópico `WmsRealtimeTopics.WarehouseOf` (sin el coalescedor), con el mismo permiso del tópico. El buffer se vacía al empezar la transacción, al disponerla, al fallar el guardado y en `DiscardPendingChanges`. Reglas: `InitialLoad` se omite por **motivo**, no por tamaño; una ubicación virtual viaja como `null` y con las dos virtuales no hay aviso; los movimientos de la misma ruta y placa en un commit se funden en uno (la serie expande uno por unidad); tope de `MaxStockMovedPerCommit` = 100 por bodega y commit, con `Warning`. `reason` va por nombre y la carga sin producto ni cantidad. **Un escritor de movimientos fuera del ledger queda mudo sin error**: el ledger es el único escritor de `wms.stock_movements`, y quien lo cambie tiene que anotar también.
- **`WmsWarehouseNoticeCoalescer` es estado por pod por diseño** (`MultiReplicaInventory`, `PerPodByDesign`): la primera señal de una bodega sale ya y las de la ventana (1 s) se funden en una al cerrarla; con N pods el peor caso son N eventos por ventana y la pantalla vuelve a pedir el tablero. No lo vuelvas por-commit (una barrida de 100 vencimientos mandaría 100) ni lo muevas a Valkey sin motivo. Una prueba que cuenta eventos tiene que dejar cerrar la ventana antes de contar.
- **El tópico `wms:warehouse:{id}` sólo admite la forma canónica del Guid** (`WmsRealtimeTopics.TryParseWarehouse`): otra escritura cae en otro grupo del hub y nunca recibiría nada. El autorizador (`WmsRealtimeAuthorizer`, prefijo `wms`) lo registra `Program`, no Bootstrapper (que no referencia `Wms.Api`); una bodega ajena, un permiso faltante y un módulo apagado dan el mismo `wms.realtime.topic_forbidden`, nunca un 404. No hay permiso por bodega: se usa `wms.document.read`. El hub trata cualquier tópico con `:` como de presencia (`RealtimePresence.Applies`), así que un `Subscribe` a este tópico recibe un `presenceChanged` vacío y cada desconexión lo anuncia al grupo: es ruido que la pantalla ignora (igual que `support:tasks:{id}`).
- **La campana de una tarea sólo lleva ids y el número** (`taskId`, `taskNumber`, `warehouseId`): nunca cantidades, productos ni ubicaciones. La llave de deduplicación es `wms-task-notice:{eventId}` con el id del `WarehouseTaskEvent` que causó el aviso, por miembro: un segundo asignado posterior es otro aviso y un mensaje reentregado no escribe dos veces. `Held`, `Cancelled`, `LineCancelled` y la reasignación de una tarea en curso son **sólo en vivo**; una urgente de tarea libre no crea entrada de campana (la cubre el push de S4, según el ajuste del tenant).
- **Los dispositivos push los registra `Notifications`, no Tenancy ni Identity** (spec 2026-11-28 §4.5): `notifications.push_devices` se ata a la **membresía** (`tenant_id` + `member_id`), nunca al usuario. `PUT`/`DELETE …/me/devices/{installationId:guid}` son sólo sesión y usan `InAppAuthorization.EnsureMemberAsync` (403 `authorization.denied`, nunca 404); un `installationId` que no es Guid es 404 de ruta. El upsert (`PushDeviceRepository`) va en una transacción y en SQL a mano a propósito: `UNIQUE(installation_id)` hace que `PUT` bajo otra membresía **mueva** la fila (equipo compartido) y `UNIQUE(token)` obliga a borrar antes al anterior dueño del token, o el `INSERT` falla con 23505; el tope es 10 por membresía y se descarta el de `renewed_at` más viejo. Una carrera entre dos `PUT` con el mismo token en instalaciones distintas todavía puede dar 23505 (500); no hay reintento en el servidor. `DELETE` borra sólo si la fila es de la membresía del llamador y responde 204 igual si no existe o es ajena. **El token es una credencial: no va a logs ni a `ToString`** (sólo ids). La purga de filas sin renovar a **270 días** (`PushDevice.StaleAfterDays`; FCM da por vencido un registro de Android inactivo ese tiempo, documentación de «Manage FCM registration tokens», verificada el 2026-11-28) corre en `InAppNotificationRetentionWorker.PurgeStaleDevicesAsync`, el mismo hosted que ya está en `MultiReplicaInventory`, así que no hay clasificación nueva. Sacar a un miembro no borra sus dispositivos: el envío (S4) filtra por membresía activa, y la fila vence sola. **Cada fila guarda además el id de la sesión que la registró** (spec 989: `session_id`, del claim `qep_sid` vía `IPushRegistrationSession`; nulo en filas anteriores y con el stub): gana el último `PUT`, y revocar una sesión corta el push de sus dispositivos sin borrar la fila.
- **El push de una tarea sale de `notifications.push_deliveries`, escrita en la misma transacción que la entrada de la campana** (spec 2026-11-28 §4.6): `WmsInAppConsumer.OnInsertedAsync` inserta una fila por cada entrada **nueva** de `wms.task.notice.v1` (`ON CONFLICT (tenant_id, member_id, dedupe_key) DO NOTHING`, con la `dedupe_key` de la campana) y **con `Notifications:Push:Provider = off` (el default) no inserta nada**: sin fila el procesador no tiene qué enviar, y con `off` ni siquiera reclama. `PushDeliveryProcessor` **no es un hosted service**: lo drena `NotificationsDeliveryWorker` después de los consumidores de la campana (un `?? null` opcional en su constructor, para no tocar las pruebas existentes). Reclamo `FOR UPDATE SKIP LOCKED` + `claimed_until` de 2 min, intento contado al reclamar y tope de 3 (`attempts_exhausted`); un fallo transitorio de FCM deja la fila `Pending` con espera de 30 s por intento (`RetryAt`), no `Failed`. El orden del re-chequeo es membresía y módulo (`IPushRecipientGate`, adaptador `Bootstrapper/PushRecipientGate.cs`) → leída → presencia → dispositivos → sesiones revocadas (`IPushDeviceSessions`, adaptador `Bootstrapper/PushDeviceSessions.cs`, spec 989: se pregunta en cada intento, sin `try`; los de sesión revocada se saltan y, si no queda ninguno, `Skipped(session_revoked)`; los de sesión nula reciben), y los dispositivos se leen por **tenant y miembro**: no inviertas el orden (la presencia es una llamada a Valkey, la compuerta y la lectura consultas baratas; leída antes de presencia hace que un aviso leído durante la espera termine `read`). Una falla al preguntar la presencia cuenta como «no conectado». **Conectado no es definitivo a la primera** (tarjeta `6WesunL9`): un celular que acaba de salir de la app sigue «conectado» hasta el timeout del hub (30 s), así que la fila se aplaza a `created_at + PresenceRecheck` (45 s) con `DeferForPresence`, que devuelve el intento del reclamo; pasado ese momento, conectado es `Skipped(connected)`. La espera se ancla en `created_at` para que sea una sola sin columna nueva: no la ancles en `now` (se diferiría en bucle) ni la hagas gastar `attempts`. Con al menos un token aceptado la fila es `Sent` (reintentar repetiría el push a los que ya lo recibieron); un `DeleteDevice` borra la fila de `push_devices` por `id` **y** `token`, para no borrar un dispositivo que se re-registró con otro token.
- **`push_deliveries` también lleva el push de un mensaje entrante, y la compuerta y la presencia ya no son sólo de tareas** (spec
  2026-12-04, push de mensaje entrante). Una fila de conversación (`kind = ConversationMessageReceived`, `conversation_id`, sin tarea ni
  campana, `dedupe_key = messaging-inbound:{messageId}`) la escribe `ConversationsPushConsumer`; `CK_push_deliveries_target` exige tarea y
  bodega **o** conversación. La compuerta (`IPushRecipientGate.SkipReasonAsync`) es **por kind**: tarea → membresía y `wms`; conversación →
  membresía, `messaging` y `messaging.conversation.read` (`forbidden`). Un kind que la compuerta no conoce se revisa como de tarea: si agregas
  uno, agrégalo a la compuerta. La presencia (con la segunda mirada a los 45 s) aplica a las filas con campana **o** con conversación; la
  urgente libre (sin las dos) sigue sin mirarla. Sin asignado, los destinatarios son `IPushRecipientGate.ListConversationReadersAsync` (el
  algoritmo compartido `ActiveMembersWithPermission` que usa también `WmsMemberDirectory.ListWithPermissionAsync`, tope de 200 con `Warning`), en el puerto que ya existe: un puerto nuevo
  obliga a tocar `CompositionRootTests`.
- **El tercer destino de `push_deliveries` es la cuenta de mesa** (spec 982, «platos listos»). Fila con `kind = RestaurantItemsReady`,
  `restaurant_check_id`, sin tarea, conversación ni campana, `dedupe_key = restaurant-item-ready:{itemId}`, escrita por
  `RestaurantPushConsumer`; `CK_push_deliveries_target` exige tarea y bodega, conversación **o** cuenta. La compuerta pide
  `restaurant` y `restaurant.table.serve`, y en cada intento, después de ella, `FindReadyTableAsync`: sin nada listo de ese mesero es
  `Skipped(nothing_ready)`; si la lectura falla **no se atrapa** (la fila conserva su reclamo y se reintenta). **No mira la
  presencia.** El nombre de la mesa sólo pasa por memoria hacia FCM: ni fila, ni evento, ni log (`PushMessage.ToString` lo trae, no
  registres el mensaje entero).
- **`FirebaseAdmin` 3.7.1 sólo vive en `Notifications.Infrastructure`** (`OnlyInfrastructureMayReferenceTheFcmSdk` vigila también `Google.Apis*` y `Google.Api.Gax*`, que arrastra). `Message.Token` está marcado obsoleto en 3.7.1 («Use Fid instead»): se usa con `#pragma warning disable CS0618` en `FcmMessages` porque lo que la app registra es el token de registro de FCM, no un Fid; si una versión futura lo quita, el cambio es ahí y en lo que la app registre. El mensaje es **sólo datos** (sin bloque `notification`), `android.priority = HIGH`, ttl de 30 min y `collapse_key = taskId`; `INVALID_ARGUMENT` borra el dispositivo porque el cuerpo es fijo y nuestro (si el cuerpo cambia, revisa `FcmErrorMapper`). `FcmPushSender` arma el `FirebaseApp` (nombre `qep-push`) en su constructor, **nunca bajo el candado de arranque** (no escribe en la base), y una credencial que no parsea no tumba el host: cada envío responde `Failed` con log `Error`. **No tiene entrada en `MultiReplicaInventory`**: el detector sólo ve campos de estado conocidos (diccionarios, colas, semáforos…) y `EveryClassificationStillMatchesARegistration` marcaría la entrada como obsoleta; su estado por pod (el `FirebaseApp`) es por diseño y el envío duplicado lo cubre el reclamo. `Provider=fcm` no se prende en producción con más de una réplica sin `Valkey:Areas:Presence` (sin ella un miembro conectado en otro pod recibe un push de más).
- **El interruptor del push de la tarea urgente libre es una columna de `wms.settings`, no una tabla aparte** (spec 2026-11-28 §4.7, cambio aprobado el 2026-11-28): `urgent_free_task_push` (`Off` por defecto, `CHECK` en `Off|WarehouseOperators`). Sin fila de `wms.settings` el valor es `Off` y el `GET /wms/settings` devuelve `version = 0`; el primer `PUT /wms/settings/task-push` con `version = 0` crea la fila (dos que crean a la vez chocan en `PK_settings`, que `WmsUnitOfWork` traduce al mismo 412, no 500). La concurrencia va con `version` en el cuerpo y `WmsVersions.Ensure`, **no** `If-Match`. Un valor nuevo del modo es una migración (el `CHECK` y el enum) y su entrada en `UrgentFreeTaskPushModes`: el parseo es por nombre exacto.
- **El push de la urgente libre se decide en `WmsUnitOfWork`, antes de guardar, y sólo con el ajuste en `WarehouseOperators`**: `WmsTaskNoticePlanner` sólo dice «una tarea `Ready` y sin asignado pasó de no urgente a urgente» (`FreeUrgentNotice`, con el actor del `PriorityChanged`); la unidad lee el ajuste (una consulta, sólo cuando eso ocurre: con `Off` el costo en régimen es cero) y resuelve «los operarios» como las membresías con el permiso del tipo de la tarea (`TaskTypePermissions.For`) **y** `wms.document.read`, menos el actor, con tope de 200 y `Warning`. Es Tenancy, otro contexto: si la consulta falla el push no sale y la acción del supervisor sigue; no la muevas a una consulta del contexto de Wms (una falla ahí aborta la transacción). Escribe `wms.task.urgent-free.v1` por operario (sólo ids, sin `taskNumber`); `DiscardUnsavedBellNotices` también los descarta si el guardado falla. Un aviso en la campana del asignado (`WmsTaskUrgent`) **no** depende del ajuste.
- **Un mensaje sin entrada de campana corre el gancho de `InAppOutboxConsumer` sólo si lo pide** (`RunsHookWithoutEntries`): `wms.task.urgent-free.v1` no construye entrada y su entrega de push (sin `in_app_notification_id`, `dedupe_key = wms-urgent-free:{eventId}`) se escribe en `OnInsertedAsync`; el gancho de los demás consumidores sigue corriendo sólo con entradas nuevas, y nunca para un reclamo agotado. Que «no hubo entrada nueva» ya no signifique «mensaje repetido» es lo que obliga a que ese gancho sea idempotente por su propia llave.
- **El pedido de salida (T5) es la foto del pedido de Quotations y la asignación es el segundo nivel de la misma tabla de reservas** (spec 2026-11-28 T5 §5.3): liberar convierte la fila `document_stock_states` de `Reserved` a `HandedToOutbound` (`DocumentStockState.HandToOutbound`, que no toca `LastVersion`) y asignar abre filas de `wms.reservations` **con ubicación** que suman en `stock_balances.reserved` por el ledger. **Cada asignación cierra o reduce la reserva de demanda de su línea** (`IDemandReservations.ShrinkAsync`: `Quantity` es inmutable, así que cierra la abierta y reabre el resto): sin eso el resumen cuenta lo apartado dos veces. Invariante: `reservado = asignado + demanda restante = pedido`. La línea que el inventario básico apartó por lote, serie o decimales de más también tiene reserva de demanda (tarjeta 945); la de un pedido reservado antes de esa tarjeta no la tiene y se asigna igual, desde la foto del pedido.
- **`wms.v_stock_summary` se lee en una pasada: `UNION ALL` de saldos y demanda y un solo `GROUP BY`** (tarjeta 945). No la vuelvas a los CTE `physical`/`demand`: `physical` se usaba dos veces, Postgres lo materializaba y agrupaba los saldos de todos los tenants antes de filtrar. Medido con 50 tenants, 400 000 saldos y 200 000 reservas, pidiendo 20 variantes de un tenant: antes 400 000 saldos y 40 000 reservas leídos en ~1 300 ms (`Seq Scan` de `stock_balances`); después 80 saldos y 8 reservas en ~1 ms (`Index Scan` por `IX_stock_balances_tenant_variant_status` e `IX_reservations_open_key`). `NOT MATERIALIZED` seguía leyendo todos los saldos del tenant. Lo amarra `StockSummaryPlanTests` (filas leídas, no tiempos); un cambio de la vista pasa por ahí y no toca las siete columnas, que `OwnStockReader` lee por nombre.
- **La línea apartada por lote, serie o decimales de más reserva demanda aunque el ledger no la mueva** (tarjeta 945): «apartada» (`skipped_line_ids`) sigue queriendo decir «el ledger del inventario básico no la mueve», y por eso `TakeOutAsync` la excluye del asiento; lo único nuevo es que además tiene reserva (`InventoryLineFilter.ReservingLines`: `LotOrSerial` y `Precision`, con la cantidad a los 6 decimales de `numeric(18,6)`, y lo que queda en 0 no abre nada porque rompería `CK_reservations_quantity`). Ciclo: se abre al reservar o reemplazar; la anulación, la eliminación y la cancelación la cierran; entregar (preparar o archivar) la **consume**; desmarcar o desarchivar la reabre desde su última reserva `Consumed` (`ReopenConsumedAsync`; esos eventos no traen líneas); asignarla la reduce (`ShrinkAsync`). `Adjust` suma a la abierta (`RaiseAsync`), nunca abre una segunda (`IX_reservations_open_demand`). **Entregar sin salida de bodega consume la reserva y no mueve el ledger**, así que el disponible vuelve a subir: la salida de un lote o una serie se registra con un ajuste. Compras y POS pasan por el filtro pero nunca reservan. No la «arregles» sacando el motivo del filtro ni quitando la línea de `skipped_line_ids`: el ledger rechazaría el documento entero.
- **Todo lo que toca un pedido de salida toma `inventory-document:Order:{orderId:N}` primero, y el pedido se carga ya bajo ese candado** (liberar, asignar, cancelar, y T5c el consumidor): `allocate` y `cancel` leen el id del pedido de Quotations sin rastreo (`FindSourceOrderIdAsync`), toman el candado y recién ahí cargan el pedido de salida, o dos asignaciones leerían el mismo `quantity_allocated`. El orden de comprobaciones de liberar importa: **`already_released` (409) va antes que `stock_state_invalid` (422)**, porque un pedido ya liberado está en `HandedToOutbound` y el 422 taparía el 409 con su `outboundOrderId`.
- **`OutboundAllocator` es plan, bloqueo en orden, revalidación y aplicación, y nunca bloquea en el orden de preferencia** (T5 §5.4): la estrategia pura (`PickAllocationStrategy`) arma el plan sobre candidatos leídos sin bloquear (`IPickCandidateReader`, SQL), `IStockReadQueries.LockBalancesAsync` toma las claves en el orden de `StockKeyComparer`, se vuelve a leer y se verifica que cada clave siga cubriendo lo planeado; si no, se replanifica con lo releído (3 vueltas, después 409 `wms.outbound.allocation_contended`). Se aplica en **un solo** `LedgerBatch` de `ReservationShift`s (sin movimientos) y la cola de saldos se anota con `IDemandReservations.EnqueueChangesAsync` y la encola la unidad de trabajo al guardar (ver la regla de abajo). Un 500 por una asignación es un defecto del plan: lo que el ledger rechazaría con datos de usuario se filtra antes (por lote: sólo saldos con lote; sin seguimiento y **por serie**: sólo sin lote, desde el spec serie §6.3 la serie se aparta por cantidad sobre la clave del bin y se escanea al tomar) y la línea queda `Short`.
- **Serie (spec serie 2026-12-04): una entrada del ledger por fila de reserva con N series, y el ledger escribe un movimiento de cantidad 1 por serie.** Orden de bloqueos del ledger: placas (id) → series (id, `FOR UPDATE` sólo si el lote trae series o saca de una placa una variante por serie) → reservas llevadas → saldos → cola. La **placa entera viaja con sus series sin escanear** (el ledger las expande: `Stage`, despacho, devolución); lo suelto nunca se expande, así que la serie se escanea en `take` (bin → `HANDLING`) y otra vez en `pack` (la estación es compartida), y `deliver` mueve las que están en la mano. Una serie en una ubicación física no se ajusta (`wms.serial.already_in_stock`): se mueve; el alta de una desconocida la registra en `ADJUSTMENT` al contabilizar, no al proponer.
- **La asignación aparta primero de picking y, si no alcanza, de la reserva (T5d), y sólo stock suelto**: el lector de candidatos filtra `handling_unit_id IS NULL`, ubicación física `Active`, `Available`, del dueño `Self` y de la bodega del pedido; `allows_picking` es `Pickable` y `allows_storage` sin picking es `Reserve`. Lo que falta en picking y hay en reserva genera un `Replenish` (una tarea por línea del pedido, `awaiting`); lo que ni ahí alcanza, o una variante sin ningún bin de picking al que reponer, queda `Short`. `OutboundAllocationDto.Kind` es `Reserve` mientras una línea abierta de un `Replenish` apunte a la asignación (`ListAwaitingReplenishmentAsync` mira sólo `t.type = 'Replenish'`, V-10: las líneas de un `Pick` también apuntan a asignaciones, pero en picking); `InHand` si la fila está en `HANDLING` y `Picked` si está en una estación de empaque (T6). Una asignación sobre stock dentro de una unidad logística no existe todavía.
- **Cancelar un pedido de salida tiene una sola ruta de dominio, `OutboundCancellation`**: libera todas las asignaciones (`ReservationShift` negativo por clave, un solo lote), cierra la demanda restante y deja la fila del inventario básico en `Released` con su `LastVersion` intacta. La cancelación del supervisor la usa hoy y la anulación por evento (T5c) debe usarla, no copiarla. Cancelar desde WMS **no** anula el pedido de Quotations: queda `Open` y el stock ya no está reservado por él; re-liberar responde 422 `stock_state_invalid` (la fila está `Released`).
- **«Maneja inventario» actúa al entrar las líneas del inventario básico** (spec 2026-12-15): `SkipReason.UntrackedProduct` sale de `WmsVariantSnapshot.TracksInventory`, que se lee del catálogo al aplicar el evento (no viaja en la línea como `productKind`); como toda razón del filtro, actúa al entrar las líneas (reservar, reemplazar la reserva, recibir, vender) y no en el descuento ni en la reversa: apagarlo no borra saldos y lo ya reservado o descontado se deshace igual. Recepción WMS y pedido de salida no lo miran.
- **La liberación automática (T5c, D-4) corre dentro de `InventoryEventApplier`, después de `state.Advance` y antes de la cola, y no puede lanzar por nada del pedido ni de la regla** (`IOutboundAutoRelease`, `OutboundAutoRelease`): un mensaje que falla se reintenta entero, reserva incluida, así que una regla mal puesta atascaría la reserva del inventario básico (anti-meta de T5 §2). Un pedido sin líneas físicas, sin bodega activa que lo reciba, que Quotations ya movió (no `Open`/`NotPrepared`), que ya no existe en Quotations o con la asignación en disputa (`wms.outbound.allocation_contended`) queda `Reserved` o `Pending` con un aviso en el log (`IInventoryEventTelemetry.AutoReleaseSkipped`) y lo resuelve el supervisor, salvo el que ya no existe en Quotations: queda `Reserved` y lo suelta el `deleted`, que llega detrás (tarjeta 719). Sólo sube lo de infraestructura. **Las líneas del pedido de salida salen del evento y no de una lectura nueva de Quotations** (el evento es la versión que se reservó); `IWmsOrderReader` sólo aporta cliente y transportadora, y un `null` suyo (pedido eliminado o de otro tenant) impide liberar. `ParsedInventoryEvent` trae `Source` y `OrderNumber` (`created` y `cancelled` traen la fuente; `wholesale-approved` no y es `Wholesale`).
- **Una regla `Auto` sin bodega necesita una principal activa al guardarse**: `PUT /outbound-rules/{source}` con `Auto` y sin `warehouseId` responde 422 `wms.outbound.rule_invalid` si no hay principal. Desde la semilla inicial (spec 2026-12-04) la principal nace al prender `wms` (`WmsModuleActivation`, gancho `ITenantModulesActivated`); si el gancho falla, o el tenant recibió `wms` por la semilla de desarrollo, sigue faltando hasta el primer evento del inventario básico (`PrincipalWarehouseProvisioner`, la reparación perezosa). Las pruebas marcan la única bodega como principal (`is_principal = true`) antes de guardar la regla.
- **`HandedToOutbound` escucha dos eventos del documento**: `cancelled` → `StockAction.CancelOutbound` (`IOutboundCancellation.CancelBySourceAsync`, que usa `OutboundCancellation.CancelAsync` con el sistema de actor y audita `wms.outbound.cancelled` con `cancelledVia = SourceEvent`) y `edited` → `StockAction.MarkSourceChanged` (D-9: sólo `source_changed_at` y `source_version`, no toca lo apartado). Un `edited` con una versión que no supera la última vista no hace nada, y `prepared`, `archived` y los demás tampoco. Las **tareas** abiertas de un pedido cancelado (los `Replenish`; `Pick` con T6) las cancela `OutboundCancellation` por el sistema y **por `TaskClosedNotifier`** (T5d): una ruta nueva que las cancele sin pasar por ahí deja dependientes `Blocked` para siempre.
- **`quotations.order.deleted.v1` entra como anulación** (`InventoryEventKind.OrderCancelled`, sin líneas; tarjeta 606): las transiciones son las mismas, así que no hay un kind propio. Libera la reserva abierta, cancela la salida si el pedido ya está `HandedToOutbound` y, si llega antes que el `created`, su versión mayor deja sin efecto al que llega tarde. Existe porque el WMS reserva por evento, segundos después de crear el pedido, y eliminarlo antes dejaría inventario apartado sin dueño.
- **Las pruebas de integración de pedidos de salida reemplazan `IWmsOrderReader` por `FakeOrderReader`** (`Outbound/OutboundTestSupport.cs`, igual que Compras con `FakePurchaseOrderReader`) y simulan el inventario básico escribiendo la fila `Reserved` y las reservas de demanda por `IDocumentStockStates` e `IDemandReservations`; el adaptador real (`Bootstrapper/WmsOrderReader`) lo prueba `WmsOrderReaderAdapterTests.OrderReaderResolvesTheRealQuotationsSchema` contra el esquema migrado. La búsqueda de «Pedidos por preparar» es por número de pedido: Quotations no busca pedidos por nombre de cliente.
- **Orden de bloqueos con tareas que esperan a otras (T5d, spec §6.6): operario → candado del documento (sólo si la tarea nació de un pedido de salida) → fila de la tarea → sus dependientes (por id) → `count-key` → numeraciones (`incident-seq`, `task-seq`, `adj-seq`) → saldos → cola.** `TaskDocumentLock` toma `inventory-document:Order:{orderId:N}` antes de bloquear la fila en los dos caminos que cierran tareas (`OperatorLineRunner`, `SupervisorTaskRunner`): cerrar un `Replenish` toma la tarea y luego, por el gancho del pedido, el documento; sin el candado primero se cruza con la cancelación del pedido (documento → tareas) en un deadlock. `LockDependentsAsync` va justo tras cargar la tarea, y sólo si `TaskTypePolicy.CanHaveDependents(tipo)` (un tipo nuevo decide ahí). El `Replenish` toma además `LockNumberingAsync` (`task-seq`) **antes** de su única llamada al ledger: cerrarlo puede correr la estrategia otra vez y crear otro, que numera, y numerar con los saldos ya bloqueados reabre el deadlock.
- **Una acción que re-planifica llama al ledger una segunda vez; cerrar un `Replenish` y el faltante de un `Pick` son los dos casos** (T6 §5.8): el `short` de un `Pick` toma lo encontrado (primera llamada), suelta el resto del bin con `PickReleases` y re-asigna con `OutboundAllocator` (segunda, con lo soltado en el mismo lote y auditada `wms.outbound.allocated`). Para el `Replenish`: confirmar o declarar faltante en un `Replenish` hace su llamada (la asignación viaja con la mercancía: `CarriesReservation`), y el gancho del pedido (`OutboundReplenishClosedHook`) puede correr `OutboundAllocator` otra vez, que numera, bloquea y postea el lote nuevo **con lo soltado como `ReservationShift` negativos en el mismo lote**. Las claves de lo soltado entran al bloqueo previo del plan para no bloquear fuera de orden. Cancelar una tarea o su línea (supervisor) hace sólo esa llamada; cancelar el pedido no re-planifica (el pedido ya está `Cancelled` y el gancho no hace nada). Es el riesgo conocido de las vueltas 2 y 3 del alocador, ya sin cambiar: ver el resumen de `OutboundAllocator`.
- **La cola de saldos (`balance_change_queue`) se encola una sola vez, al guardar la unidad de trabajo, y es el último bloqueo** (spec T5 §6.6): `InventoryLedger` y `DemandReservations` sólo **anotan** las claves (`IBalanceChangeQueue.Stage`) y `WmsUnitOfWork.SaveChangesAsync` las encola en un solo `INSERT … ON CONFLICT DO UPDATE` ordenado, después de guardar y antes del commit. Antes el ledger encolaba al final de cada llamada: una transacción que llamaba al ledger dos veces (cerrar un `Replenish` y re-asignar) retenía la fila de la cola entre las dos, y otra que ya tenía los saldos de la segunda y quería encolar formaba un ciclo 40P01 (`ATransactionThatPostsTwiceDoesNotHoldTheQueueRowBetweenItsPosts`). Un camino nuevo que escriba al ledger **tiene que terminar en `IWmsUnitOfWork.SaveChangesAsync`** (lo hace todo handler): sin guardar no se encola nada, y `BeginTransactionAsync`, un rollback o un guardado fallido descartan lo anotado. **No cubre** el riesgo de las vueltas 2 y 3 del alocador, que es de saldos: conservan los bloqueos de la vuelta anterior y toman otros en otro orden; sigue igual (40P01 y reintento del mensaje).
- **`wms.outbound.warehouse_invalid` también es «sin ubicaciones de picking activas»** (spec T5 §7), pero sólo al **liberar a mano** (`ReleaseOutboundOrderHandler`, que mira `warehouse.Locations`: activa, `AllowsPicking`, no virtual). Desde T6 (D-14) también lo es «sin estación de empaque activa» (`OutboundPackingStations`, rol `Packing`); ahí la liberación automática **sí libera** pero no asigna: el pedido queda `Pending` con su aviso en el log, como una asignación en disputa. La regla `Auto` (`PUT /outbound-rules`) sigue guardándose con una bodega activa aunque todavía no tenga ubicaciones —el spec no la frena ahí—, y la liberación automática no lanza: un pedido sin dónde asignar queda `Pending`. La re-asignación que dispara `OutboundReplenishClosedHook` se audita con `wms.outbound.allocated` (actor humano de la petición, o de sistema si el cierre no trae miembro), igual que `AllocateOutboundOrderHandler`.
- **Una confirmación parcial de un `Replenish` parte la asignación y la línea tiene que seguir al resto**: el ledger conserva el id de la fila que viaja (con lo confirmado) y deja lo que falta como **otra** fila abierta en la reserva; `LedgerPosting.ReservationRests` dice cuál, y `ReplenishReservations.FollowTheRest` repunta `task_lines.reservation_id`. Sin eso, la segunda confirmación intentaría llevar una fila que ya está en picking y el ledger la rechazaría. Quien lee las asignaciones de una tarea que se acaba de confirmar usa `IOutboundReservations.GetManyAsync` (mira el rastreador): la fila nueva todavía no está en la base.
- **`Blocked` y las dependencias (T5d, spec §5.7)**: `blocked_reason` (`WaitingReplenishment`, `WaitingPicks`) con `CK_tasks_blocked`; una bloqueada sale del pool (`IX_tasks_pool` sólo cubre `Ready` y `Assigned`) y no se publica, retiene, reclama ni asigna; sí se cancela y cambia de prioridad. `UnblockDependentsHook` es el **último** `ITaskClosedHook` (el del pedido, primero): el dependiente sale de `Blocked` sólo si **todas** las demás dependencias están `Done` (mira las otras rastreadas, con su estado en memoria, y excluye la que cierra); si alguna se canceló se queda `Blocked` con un evento «dependencia cancelada». El `Pick` de T6 **no** usa `task_dependencies` (D-2: espera la reposición por `OutboundPickPlanner`), así que el primer dependiente real será el `Pack` de T7 (`WaitingPicks`); hoy lo prueba un movimiento que nace `Blocked` (`WarehouseTask.CreateBlocked`). `CatalogVariantUsageChecker` cuenta `Blocked` como abierta.
- **Un `Replenish` cierra con `confirm` y `short` (declara `ShortMove` o `LocationMismatch`, como un movimiento) y su destino lo fija la estrategia**: `AllowsDestinationOverride` es falso. Lo que no llegó se **suelta** y vuelve a contar como demanda (`IDemandReservations.RestoreAsync`; una línea sin reserva de demanda, la de lote o serie de un pedido reservado antes de la tarjeta 945, no la recupera). Un `SyncConflict` aceptado sobre una línea de `Replenish` repite el movimiento **sin** llevar la asignación y el ledger lo frena con `wms.stock.reserved`: sin resolver, es del corte que lo necesite.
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
- **`adjustments.proposed_by/approved_by/rejected_by` guardan la membresía, y las filas anteriores a G-5 el usuario:** la sonda compara las
  tres columnas con los dos ids. No dejes sólo uno.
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
  `NotificationsDbContext.PushDevices` con EF (tenant y miembros) y descarta los dispositivos de sesiones revocadas
  (`IPushDeviceSessions`, spec 989): a ellos no les llega ningún push. Sus pruebas corren contra el esquema migrado
  (`OperatorSignalApiTests.ReachabilityAdapterReadsThePushDevicesSchema` y `APhoneOfARevokedSessionDoesNotMakeTheOperatorReachable`).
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
- **Alcanzable = conectado al hub o con dispositivo push de una sesión sin revocar y `Provider = fcm`** (`FindReachableAsync`): sin eso el motor no ofrece (rotaría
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
  valida como `Tenant.ValidateTimeZone` (IANA: `ShiftTimeZones` suma el tope de 64 de la columna y delega en `IanaTimeZone`, de BuildingBlocks.Domain, igual que Tenancy).
- **El país de la bodega se lee del tenant sólo al sembrar la principal** (spec 2026-12-05, D-4): `PrincipalWarehouseProvisioner`
  consulta `ITenantDirectory` en la rama que crea, y `CO` si no hay ajustes regionales; el alta y la edición nunca lo leen. A
  diferencia de la zona horaria, `Country` sí va en `UpdateWarehouseRequest`, y por la regla 1 aprobada **un `PUT` sin `country` se lee
  `CO`**: un cliente viejo que edite una bodega de afuera la vuelve colombiana y le quita `city_name` y `region_id` (spec §9). Fuera de
  `CO` el DTO nunca muestra la ciudad DIVIPOLA aunque un pod viejo la haya escrito, y `region_id` es referencia blanda a Geography,
  como `city_id`: si la región desaparece, `Region` sale nula.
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
- **La productividad del supervisor audita en un `GET`, y es la segunda y última excepción a «un GET no escribe»** (la primera es
  `IWmsProvisioner`; spec 2026-12-02 de productividad del supervisor §8.2): `TeamProductivityAudit` guarda `wms.productivity.viewed` **antes** de
  responder y, si falla, no salen datos: no lo muevas a un outbox ni lo envuelvas en un `try`. Escribe una vez por día local de la bodega y por
  (actor, recurso, bodega, `from`, `to`); `period` va en `changed_fields` pero no en la clave. Una ruta nueva con cifras de una persona pasa por ahí.
- **«Mi día» y el equipo comparten `ProductivityCalculator.Credit`**: un cambio en la acreditación o la duración mueve las dos vistas, y
  `TheTeamAndMyDayAgree` lo vigila. Lo único distinto es el fin del turno: «Mi día» usa `ended_at ?? ahora` y el equipo
  `TeamProductivityShift.EffectiveEnd` (tope: fin vigente más tolerancia), que también decide el día de una tarea. No agregues `Month` a
  `ProductivityPeriod`: `ProductivityPeriods.Resolve` lo trataría como `Today` sin error.
  **El día de una tarea sigue al turno, también en su ventana de inicio anticipado** (owner, 2026-12-03, tarjeta YH7rd6K2): `Credit` recibe la
  tolerancia y una tarea cerrada hasta esos minutos antes de que abra un turno es de su `business_day`. Por eso las dos lecturas empiezan la
  ventana de tareas `2 × tolerancia` antes de `from` (el turno abre hasta una tolerancia antes de su hora y el cierre cuenta hasta otra antes de abrir; el turno no guarda su hora programada de inicio) y piden los turnos hasta `to + 1`: sin lo uno la tarea ni se lee, sin lo otro se cuenta en
  dos períodos.
- **La asignación nunca aparta un lote vencido** (owner, 2026-11-29): `PickAllocationStrategy.Plan` recibe `today` —la fecha del huso de la empresa, que `OutboundAllocator` saca de `WmsNumberingDay`, no de `DateTime.UtcNow`— y descarta el candidato con `ExpirationDate < today` (el que vence hoy sí se aparta; sin vencimiento siempre sirve), vigile o no la variante el vencimiento. Si sólo queda stock vencido la línea queda `Short`. El filtro vive **sólo en la estrategia**, no en el SQL de `PickCandidateReader`: el lector no conoce el huso. No hay margen de días mínimos de vida útil.
- **`HANDLING` se reconoce por identidad, no por código ni por rol** (T6, spec 2026-11-29 §5.2): `warehouses.handling_location_id` apunta a la única ubicación `Handling` de la bodega (`IX_locations_handling`, único parcial `(warehouse_id) WHERE role = 'Handling'`). Nace con `Warehouse.Create` (un `Bin` en la raíz, físico, sin almacenamiento ni picking, código `LocationCodes.Handling` —`EN-MANO` desde la semilla inicial, `HANDLING` en bodegas anteriores— o el primero libre con sufijo `-1`…) y la migración `AddPickingLocations` rellena las bodegas anteriores con `HandlingBackfillSql` (idempotente, inactivas incluidas, no sube la `version`). Un pod viejo puede crear una bodega sin ella después de la migración: el camino que la necesite llama `Warehouse.EnsureHandlingLocation`, que adopta una `Handling` sin id antes de crear otra (el índice no admite dos). `UpdateLocation` y `RemoveLocation` la rechazan con `wms.location.virtual_immutable` comparando con `HandlingLocationId` (más estricto que la zona y el muelle de recepción, que sí se editan); el rol `Handling` por la API es `wms.location.role_not_allowed` (`LocationCodes.IsSystemRole`), y un `Move` no la acepta como origen (`wms.task.location_invalid`; como destino la frena `AllowsStorage`). El `Down` no estrecha `CK_locations_role` ni borra las ubicaciones: pueden tener saldos. **`Packing` nunca lleva banderas**: alta o edición con `allowsStorage` o `allowsPicking` en `true` es `wms.location.role_not_allowed`, porque la asignación y el putaway filtran por banderas, no por rol. `HANDLING` tampoco sale en `GET …/locations/scannable` ni cuenta en `locationCount` (V-24, V-25: nadie la escanea ni la configuró); el árbol de ubicaciones sí la muestra. Quien la usa (tomar, faltante y entrega de un `Pick`) pasa por `HandlingLocations.RequireAsync`, que la asegura y la manda con `FlushAsync` antes del ledger (que escribe con SQL a mano).
- **Un tipo de dos pasos (`TaskTypePolicy.IsTwoStep`, hoy sólo `Pick`) tiene mercancía en la mano** (T6 §5.3): `quantity_taken` es lo que salió del bin a `HANDLING` y `quantity_confirmed` lo entregado; `InHand` y `Remaining` (lo que falta tomar) se calculan, no son columnas. Con stock en mano `unclaim`, `hold`, `unassign` y `cancel` responden 422 `wms.task.stock_in_hand` (`TaskStockInHandException`, extensión `quantityInHand`), y `cancel-line` sólo si **esa** línea tiene algo en la mano; reasignar sí se permite (es la recuperación, con motivo). `CloseIfFinished` exige sin líneas abiertas **y** sin stock en mano: tomar todo deja la línea `Done` y la tarea en curso hasta entregar. `AllowedActions` ya quita esos botones; `WarehouseTaskAllowedActionsTests` trata como «no permitida» tanto `TaskTransitionException` como `TaskStockInHandException`. El orden: una acción que el estado no admite lanza `TaskTransitionException` antes que el 422 de stock, salvo `hold` y `unassign` sobre una `NeedsRecovery` (siempre con mercancía en la mano), que responden `stock_in_hand` como pide el spec; `AllowedActions` no se las ofrece. `confirm` y `count` sobre un `Pick` son `wms.task.invalid_transition`; el `short` lleva lo encontrado a `HANDLING` y la asignación viaja en toda línea con `reservation_id` (`ReplenishReservations.FollowTheRest` ya no mira el tipo). `deliver` es la única acción del operario sin línea: va por `OperatorLineRunner.RunTaskAsync`, y su `SyncConflict` nace sin línea. Tomar y entregar toman `task-seq` antes del ledger (como `Replenish`).
- **`NeedsRecovery`: el reclamo venció con mercancía en la mano** (T6 §5.3). `ExpireLease` la deja ahí (con o sin asignado) con el hecho `NeedsRecovery` y **sin** `LeaseExpired`, conservando reclamo y token; no está en el pool ni vuelve a vencer. Sale sólo por `assign` del supervisor (motivo obligatorio; a la misma persona conserva el token) o porque su reclamante la retoma: `claim`, `next` (antes de buscar candidata) o una acción tardía con su token (`CheckLease` = `Resumable`; con DA-32 se queda `NeedsRecovery`). Otra persona recibe 422 `wms.task.not_offered` al reclamarla por id. **Tener una `NeedsRecovery` es «tener mercancía en la mano»** (V-2, owner 2026-12-01): el motor no le ofrece (`AutoAssignmentStore.ListEligibleOperatorsAsync`, la misma consulta revalida bajo el candado), `claim` de otra tarea y `next` en otra bodega responden 409 `wms.task.member_busy` con el `taskId` de la `NeedsRecovery`, y `GET /tasks/mine` la lista primero en `assigned` (V-3). El reclamante oye `wmsTaskChanged { kind: "NeedsRecovery" }` sólo en vivo (V-4). El tablero lista en `recovery` toda tarea no `InProgress` con stock en mano (V-5: también la `Assigned` tras reasignar, que no tiene lease). Pausar o salir de turno con mercancía en la mano la deja en `NeedsRecovery` a los 15 min (V-1): pausar sigue sin soltar nada.
- **DA-35 en todos los tipos: una línea con algo hecho nunca cierra `Cancelled`** (T6 §5.4, D-5): cancelarla con `quantity_confirmed > 0` o `quantity_taken > 0` la cierra `Short` con su motivo, y `cancel` de una tarea con algo hecho la deja `Done` con un `LineCancelled` (motivo) por línea abierta y `Completed`, **sin** el hecho `Cancelled` (V-6, owner 2026-12-01; el motivo queda en cada línea y en la auditoría `wms.task.cancelled`). Una tarea `Cancelled` nunca movió stock. Ojo: un `Replenish` cancelado a medias ahora cierra `Done`, así que `UnblockDependentsHook` libera a sus dependientes; es lo aprobado (D-5, todos los tipos), no un defecto.
- **`LineTaken` y `NeedsRecovery` son valores nuevos de `TaskEventKind`** (al final del enum, desempate por ordinal): un pod viejo que lea la historia de una tarea con ellos lanza al materializar, el mismo riesgo de despliegue que T5 aceptó con `Blocked`/`Unblocked`. `LineTaken` es avance de línea (`ProgressOnly`: no relee el tablero de la bodega). `TaskStatusCountsDto` suma la clave `NeedsRecovery` y `byStatus`/`byType` del tablero suman `NeedsRecovery` y `Pick` solos (salen del enum).
- **`OutboundPickPlanner` es la única autoridad sobre el `Pick` de un pedido de salida, y hay uno abierto por pedido** (T6 §5.6): `IX_tasks_open_pick` (único parcial `(tenant_id, source_id) WHERE type = 'Pick' AND status NOT IN ('Done','Cancelled')`; chocar es `InvalidOperationException` en `WmsUnitOfWork`, un defecto). Lo corren, bajo el candado del documento, el final de `OutboundAllocator.ApplyAsync`, `OutboundReplenishClosedHook` (cuando no re-asigna), el faltante de un `Pick` (por el alocador) y `OutboundPickClosedHook` (entre el del `Replenish` y `UnblockDependentsHook`). Envía lo pendiente (`FlushAsync`) antes de leer: las asignaciones nuevas, las filas que el ledger partió y la tarea que acaba de cerrar no se verían. Lo descubierto son las asignaciones abiertas en ubicaciones `allows_picking` que ninguna línea **abierta** del `Pick` apunta; se agrega por `path`, con tope 100 (lo demás lo crea el cierre del `Pick`). Un `Pick` `Planned`/`Ready` espera `Blocked(WaitingReplenishment)` mientras haya un `Replenish` abierto del pedido; uno asignado, en curso o `NeedsRecovery` no se bloquea. El número del `Pick` nuevo lo reserva el alocador en su misma `NextNumbersAsync` (numerar cuenta filas: un número que no se usa no se pierde) o lo pide el planificador con `task-seq` ya tomado por quien llama. No crees ni cambies líneas de un `Pick` fuera de ahí.
- **Una decisión sobre un pedido se toma por cantidades, nunca por el estado de su `Pick`** (T6 §5.11): el estado de la tarea no dice qué hay en la mano. La ficha expone por línea `quantityTaken` (= en la mano + entregado), `quantityInHand` (filas abiertas del pedido en `HANDLING`) y `quantityPicked` (columna `outbound_order_lines.quantity_picked`, que sólo sube `deliver` a una estación `Packing`), y el resumen suma `quantityPicked` y `quantityInHand`. `Picking` y `Picked` salen de `Recompute`; lo tomado sin entregar no se ve desde el pedido, así que quien lo sabe llama `OutboundOrder.ObservePicking` al final de su camino (la toma y el planificador): un recálculo sin ese dato lo bajaría de `Picking`.
- **`deliver` de un `Pick` con pedido lleva una entrada por fila de asignación en la mano, no por línea** (T6 §5.7, V-21): una toma parcial parte la fila (la que viaja conserva su id) y la línea sigue al resto del bin, así que `line.ReservationId` ya no es lo que está en `HANDLING`. Las filas son las abiertas del pedido en `HANDLING` (`ListOpenLocatedAsync` filtrado en memoria); por línea del pedido tienen que sumar lo que el `Pick` tiene en la mano, o es un defecto. Cada entrada mueve la clave de su fila (su lote). Por eso `take` y el `short` de dos pasos mueven siempre el lote de la línea, y un lote escaneado sobre una línea sin lote es 422 `wms.task.lot_mismatch`.
- **Soltar lo que un `Pick` no tomó es `PickReleases`** (T6 §5.7): la fila del resto (abierta y en el bin de la línea) se cierra, `IDemandReservations.RestoreAsync` la devuelve a la demanda y `OutboundOrder.ReleaseAllocated` baja `allocated` (V-9). El faltante re-asigna; la cancelación del supervisor (`PickCancellationReleaser`, por `afterMutate` de `SupervisorTaskRunner`, V-16) **no** (D-16) y toma `task-seq` antes de su única llamada al ledger. `RestoreAsync` envía la demanda reabierta (`FlushAsync`): `ShrinkAsync` la busca con una consulta, y sin eso la re-asignación en la misma transacción la dejaba abierta y la demanda contaba dos veces.
- **Cancelar un pedido con un `Pick` que tiene mercancía en la mano no cancela el `Pick`** (T6 §5.9, D-8): `OutboundCancellation` le llama `StopTaking` (líneas abiertas `Short` o `Cancelled`, la tarea sigue en su estado) y suelta todas las filas del pedido, también las de `HANDLING` y empaque. `TaskDto.DeliveryKind` pasa a `Storage` (lo calcula el composer con `IOutboundOrderRepository.FindStatusAsync`) y `deliver` exige un bin físico, activo, `allows_storage` y distinto de `HANDLING`, sin asignación ni `ApplyPicked`. Una toma tardía sobre la línea cortada es 422 `wms.task.invalid_transition` sin mover nada. Lo que ya estaba en empaque queda libre allá (T7).
- **En `deliver` a una estación, la fila del `Pack` se bloquea después del ledger** (T7 §5.4, revisión del bloque T7a): `OutboundPackPlanner` corre al final de `deliver`, ya con los saldos tomados, y hace `LockAsync` del `Pack` abierto del pedido. Rompe el orden «fila de la tarea → saldos», pero no abre un ciclo: todo camino que toca ese `Pack` (empacar, `finish`, el faltante de empaque, la cancelación del pedido o de la tarea) toma antes `inventory-document:Order:{id}`, que `deliver` ya tiene (`TaskDocumentLock`). Si algún día un camino bloquea el `Pack` sin el candado del documento, hay que mover el bloqueo antes del ledger.
- **El cruce de una recepción (`CrossDock`, T8) toma los candados de los pedidos entre el de la orden de compra y las numeraciones** (spec
  2026-12-02 T8 §7): documento → recepción → `inventory-document:PurchaseOrder` → `inventory-document:Order` de cada candidato por `OrderId`
  ascendente → `incident-seq` → `task-seq` → saldos → cola. Un camino que tenga `Order` y pida después `PurchaseOrder` abre un ciclo: hoy no hay
  ninguno. `CrossDockReceiving.PlanAsync` corre antes de numerar y **no puede enviar nada** (`ShrinkAsync`, `GetOrCreateDefaultAsync`): mandaría
  un lote recién creado antes de `incident-seq`. Las escrituras van en `CreateAsync`, ya numerado.
- **Lo cruzado entra al muelle `Available`, no `Received`** (T8 D-2, la única excepción a D-04): una asignación sólo viaja `Available`. Entra
  apartado en el mismo lote del ledger y suma en `quantity_awaiting` de la línea (D-4). `PickCandidateReader` excluye el muelle **por
  nombre de columna** (D-3), como origen y como destino de un `Replenish`: sin ese filtro, lo que se suelte en el muelle lo tomaría la asignación y
  chocaría con su `Putaway`. «El muelle» es `receiving_dock_id` **o** rol `Receiving` (`Warehouse.IsReceiving`): el rol se puede editar y la
  recepción usa la ubicación. La cantidad cruzada se trunca a `BaseUomPrecision`: una fracción de más tumbaría la recepción en cada reintento.
- **`OutboundCrossDockClosedHook` distingue una línea cancelada por `CancelReason`, no por su estado** (T8 §5.5): cancelar una con algo movido la
  deja `Short` (DA-35) y su mercancía sigue en el muelle (`Putaway`); la que el operario declaró corta no estaba (la ve el `Count`). Lo cubierto es
  confirmado + lo que sigue en el muelle, no lo planeado: `Adjust` ya descontó lo suyo y lo planeado lo restaría dos veces.
- **El `Count` del muelle de recepción cuenta el bin entero** (riesgo T8 #3, opción A del owner, 2026-12-04; `BlindCount`): en el muelle
  (`Warehouse.IsReceiving`) lo `Available` (lo cruzado) y lo `Received` (el sobrante) de la misma variante y lote se cuentan juntos, porque el conteo
  es ciego. Lo esperado es la suma; el faltante sale primero de la clave que verifica el conteo y luego de la otra; el sobrante va a `Received`. El
  ajuste `CountVariance` lleva una línea por estado y `CountVarianceFreshness` mira la clave del **sujeto de la novedad** (no la primera línea) con
  la misma suma (`BlindCountOnHand`). Fuera del muelle nada cambia: sólo su clave y el sobrante a la clave verificada (un `Received +2` en un bin de
  almacenamiento nunca se pickea). En el muelle hay **un solo `Count` abierto por bin**: el `count-key` usa `BlindCount.CountKeyStatus` y
  `FindOpenCountsAsync` recibe las claves ya expandidas por quien llama (`BlindCountOnHand.KeysOf`); si separas las claves, dos conteos del mismo bin ven cada uno la diferencia del otro. Un pod viejo
  durante el despliegue arma su `count-key` con el estado y su frescura mira la primera línea: enciende el cambio con todos los pods en el build.
- **Lo que una línea corta de un `CrossDock` declaró y su `Count` encontró sin diferencia vuelve con un `Putaway` de devolución** (riesgo T8 #3, M1):
  si la tarea ya cerró lo crea `CountVerificationHook` con `CrossDockShortReturns` (tope: `on_hand − reserved`, `FindUnreservedAsync`); si sigue
  abierta, lo crea quien suelta la fila (el cierre, `Adjust`, la cancelación del pedido) con `CrossDockShorts.FoundByCountAsync` (novedad resuelta por
  el sistema, sin `CountVariance` madre). Los tres bloquean antes la fila del `Count` pendiente de sus líneas cortas
  (`CrossDockShorts.LockPendingCountsAsync`, tarea → `Count`, antes de `task-seq`; `Adjust` y la cancelación desde el riesgo T8 R-b): así, o el
  conteo ve la tarea cerrada, o quien la cierra ve la novedad resuelta, y nunca los dos. **Excepción de candados:** el gancho del conteo lee la
  bodega, el `CrossDock` de origen y su pedido (`tasks.GetAsync`, `outboundOrders.GetAsync`) **sin** `inventory-document:Order`: ya tiene la fila
  del `Count`, y pedir ese candado después invertiría el orden. Lo que decide son campos que no cambian (tipo, origen, pedido, muelle) más el estado
  de la tarea, que protege el bloqueo del `Count`.
- **Con diferencia, la devolución la hace el ajuste al contabilizarse** (riesgo T8 R-a, owner 2026-12-04): `PostAdjustmentHandler` pasa por
  `CrossDockShortReturns` las novedades que el conteo resolvió con esa `CountVariance` como madre, con lo que el ajuste mueve en la clave `Available`
  sumado al saldo libre (todavía no lo tiene). Numera después de la frescura y **antes** de bloquear los saldos; si el `CrossDock` sigue abierto al
  contabilizar, nadie lo devuelve (su cierre no cuenta una novedad con madre).
  **Pendiente (revisión de R-a):** si ese ajuste se rechaza (`count_stale` o el supervisor), `RelinkVerification` re-enlaza al conteo nuevo las novedades ya resueltas y lo cruzado no se devuelve.
- **Riesgo T8 R-c, aceptado por el owner (2026-12-04):** un faltante en un `CrossDock` de varias variantes mientras se termina un conteo con diferencia puede dar un deadlock que PostgreSQL aborta y el cliente reintenta; no deja datos malos.
- **Lo que un `CrossDock` abierto ya dejó en la estación no cuenta como entregado hasta que cierra** (T8 §5.4). Por eso `OutboundPackPlanner` no hace
  nada mientras haya uno a medias (su cierre vuelve a sincronizar) y `Adjust` saca de empaque a lo sumo `quantity_picked`: soltar más lanza y es
  un 500. Un camino nuevo que suelte filas de una estación tiene que respetar ese tope.
- **`OutboundPickPlanner` salta las asignaciones de todas las líneas de un `CrossDock` abierto** (no sólo las abiertas): un muelle con
  `allows_picking` les creaba un `Pick`, y la de una línea cancelada la suelta el cierre.
- **`cross-dock` se enciende sólo con todos los pods en el build de T8** (D-14): el `accept-short`, la cancelación y la ficha de uno viejo no conocen
  lo que hay en el muelle. La espera (`crossDockWaiting`) se calcula al leer con SQL por nombre de columna; no hay worker ni aviso al cruzar el
  umbral (D-12).
- **`AcceptIntoStock` de un `SyncConflict` sobre un `Replenish` abierto es 422 `wms.incident.resolution_not_allowed`** con «La tarea sigue abierta: cancela la línea o espera a que cierre, y vuelve a resolver.» (T6 §5.10, V-11: `TaskLineFacts.TaskStatus`); con la tarea cerrada se acepta (lo no confirmado ya se soltó). El de un `Pick` sólo se rechaza: su línea no tiene destino.
- **Con mercancía en la mano una tarea sólo está `InProgress`, `NeedsRecovery` o `Assigned` (tras reasignarla), también tras una acción tardía** (revisión del Bloque 2 de T6): una toma, o un faltante con algo encontrado, que llega con el token viejo a un `Pick` que volvió al pool mientras su reclamante tiene otra en curso (DA-32) no lo deja `Ready`/`Assigned` con stock: pasa a `NeedsRecovery` a nombre del mismo reclamante (`KeepStockInHandWithItsClaimant`). Y quien tiene una `NeedsRecovery` no reanuda **otra** tarea por una acción tardía: `OperatorLineRunner` responde 409 `wms.task.member_busy` con el id de la `NeedsRecovery`, como `claim` y `next` (V-2b). Dos tomas que aseguran a la vez la `HANDLING` de una bodega de un pod viejo: la segunda es 409 `concurrency.conflict` (`WmsUnitOfWork`, por `IX_locations_handling` o por el código de una `Location` `Handling` agregada), no `wms.location.code_taken`.
- **Equipos de picking y tipos de equipo (spec 2026-12-07): los seis tipos de nacimiento se siembran una sola vez por tenant, con marca.** `EquipmentTypeSeeds` escribe en una sola sentencia la marca (`wms.equipment_type_seeds`, PK `tenant_id`) y los seis tipos; quien la llama es `WmsModuleActivation` al prender `wms` y, como reparación (P-8, un GET que escribe), los cuatro handlers de tipos tras autorizar. No la cambies a `ON CONFLICT` sobre el nombre ni la quites: las semillas se renombran y se borran (S-7), y sin la marca reaparecerían en la siguiente lectura. La siembra no se audita (S-3). **Un tipo de otro tenant lo filtra el handler, no la FK:** `FK_equipment_type` sólo mira el id, así que `CreateEquipment`/`UpdateEquipment` buscan el tipo con `tenantId` antes de guardar (422 `errors.typeId`, S-18). **`IX_equipment_types_name` (`(tenant_id, lower(name))`) y `FK_equipment_warehouse` están escritos a mano en la migración `AddPickingEquipment` y el snapshot no los conoce:** si regeneras la migración, reescríbelos, y si `develop` trae otra migración de Wms antes del merge se borra ésta y se genera encima (no se fusiona el snapshot a mano). Los dos `code_taken`/`name_taken` salen **409** por `ResourceConflictException` (el contrato lo pide así; los demás `code_taken` de WMS son 422) y se discriminan en `WmsUnitOfWork` por nombre de índice, sin comprobación previa: el índice es la única autoridad. Borrar un tipo con equipos es 422 `wms.equipment_type.in_use` por la consulta previa y, si dos peticiones se cruzan, por `FK_equipment_type` (23001, que `ForeignKeyViolation` acepta); la prueba de la FK salta la consulta previa. En una lista de tipos, `ToLower()` va con `#pragma warning disable CA1304, CA1311` porque `ToLowerInvariant()` no se traduce a SQL. DP-1: `wms.equipment_type.not_found` y `wms.equipment.not_found` (404) están fuera del contrato aprobado.
- **Perfil operativo de la bodega (spec 2026-12-07): una versión es una foto inmutable en `jsonb`, sin FK a lo que nombra, y se valida
  al guardar.** `OperatingProfileVersion` no tiene método que cambie `Profile`: un cambio es otra versión. Equipos, turnos, zonas, tipos
  de equipo y membresías viajan como `Guid` dentro de `wms.operating_profile_versions.profile` para que una versión vieja siga legible
  cuando algo se borra; quien lea el perfil activo (diagnóstico, reubicación) **tiene que tolerar un id que ya no existe**. La existencia
  la comprueba `OperatingProfileReferences` sólo al guardar, así que **un campo nuevo con un id se agrega ahí**, o entra cualquier valor.
  Guardar y activar toman el candado `operating-profile:{warehouseId:N}` y hacen `FlushAsync` del `Supersede` **antes** de activar la
  nueva: el índice parcial `IX_operating_profile_versions_active` (una activa por bodega) no le dice a EF en qué orden escribir; sin el
  flush puede salir 412. Activar la que ya está activa no escribe ni audita (por eso no pide `Idempotency-Key`). **Activar no crea ni cambia
  tareas** ni toca la estrategia de asignación (`allocation` es sólo configuración, como el picking agrupado, D4).
  **`FK_operating_profile_versions_warehouse` está escrita a mano en `AddOperatingProfile` y el snapshot no la conoce:** si regeneras la
  migración, reescríbela. `created_by`, `activated_by` y `superseded_by` están en `WmsUserReferenceProbe`; los `memberId` del `jsonb` no
  retienen. `OperatingProfileFactsReader` lee `outbound_orders`, `outbound_order_lines` y `tasks` **con SQL por nombre de columna**:
  renombrar una compila y rompe (lo amarra `TheReaderReadsTheMigratedSchema`). El 422 del perfil no es `validation.failed`: el handler
  llama `ValidateAsync` y lanza `WmsDomainException` con `errors` (rutas `profile.…`). Los textos de los catálogos viven en
  `OperatingProfileCatalogTexts`; las claves quedan guardadas en cada versión, así que se conservan o se retiran, nunca se renombran ni
  se reusan, y la lectura las lleva al catálogo vigente (`OperatingProfileMapper.ToDto`). Capacidad y restricciones del equipo y las
  zonas y tipos de equipo del operario son restricciones **fijas**, sin regla: el simulador las aplica siempre (salvo en la línea base)
  y una zona de picking sin operario habilitado bloquea la activación.
- **`isFragile`, `isBulky` y `specialHandling` del perfil de variante son `bool?` en `UpdateVariantProfileRequest` a propósito:** el
  record es posicional y con `bool` a secas una consola que no los manda los apagaría en cada edición. `null` conserva el valor; al
  crear, `false`. En la respuesta son `bool`.
- **Reubicación (spec 2026-12-07): lo que se mueve es el contenido de una variante de un dueño en una ubicación, no una placa.** La placa
  se desarma al almacenarse (T4b D-1), así que la unidad es el saldo `Available` y suelto con todos sus lotes, y `handlingUnitId`/`Code`
  salen siempre `null` (DV-1). La `Move` que crea una propuesta es una `Move` normal (`TaskSourceType.Manual`): el vínculo vive sólo en
  `relocation_moves.task_id` y en la auditoría. `RelocationChecks` es la única definición de «válido» y corre al calcular y al aprobar
  (`RelocationRevalidation`): una regla nueva va ahí, no en el handler. `RelocationReadStore` lee `stock_balances`, `stock_movements`,
  `tasks`, `task_lines`, `locations`, `handling_units` y `variant_profiles` **con SQL por nombre de columna**: renombrar una compila y
  rompe (lo amarra `TheReadStoreReadsTheMigratedSchema`). **`FK_relocation_proposals_warehouse` está escrita a mano en
  `AddRelocationProposals` y el snapshot no la conoce:** si regeneras la migración, reescríbela. Aprobar y descartar toman
  `relocation-proposal:{id:N}` **antes** de `task-seq`, y aprobar relee las líneas abiertas ya con `task-seq` tomado; pide todos los
  números de una vez (`NextNumbersAsync`), porque `NextNumberAsync` cuenta las tareas guardadas y repetido sin guardar daría el mismo.
  El 409 `proposal_stale` guarda la marca `Stale` antes de lanzar; el de esa segunda lectura no guarda nada. `created_by` y
  `resolved_by` están en `WmsUserReferenceProbe`.
- **Diagnóstico y simulación del perfil operativo (spec 2026-12-07, rebanada 6) son `IQuery` aunque la ruta sea `POST`, y nunca escriben ni
  auditan:** el cuerpo lleva el borrador. No les agregues `SaveChangesAsync`, auditoría, recibo ni los handlers de tipos de equipo (su
  siembra P-8 escribe); las pruebas `*WritesNothing` cuentan filas. `operatorLoad` es una carga hipotética, así que no pasa por
  `TeamProductivityAudit`. Los dos validan el borrador por `OperatingProfileDraftValidator`, el mismo de guardar: una validación nueva del
  perfil va ahí o en lo que él llama, no en el handler de guardar. **El simulador es puro y determinista** (`WarehouseSimulator`,
  `PickRoutes`, `LayoutRouteIndex`): sin azar ni reloj dentro del cálculo (el reloj sólo resuelve el conjunto) y todo orden lleva desempate
  total (`Path` ordinal, liberación, id); un `OrderBy` sin desempate hace que la misma petición responda distinto. **La compuerta de activar**
  (`OperatingProfileDiagnostician.EnsureActivatableAsync`, 422 `wms.operating_profile.has_blocking_findings`) la llaman los dos caminos que
  activan, guardar con `activate` (antes de la transacción) y activar una versión (bajo `operating-profile:`, antes del `Supersede`; la que
  ya está activa no se diagnostica): un tercer camino que active sin llamarla la salta sin error. Corre sobre el perfil guardado, así que
  **tolera ids borrados**, y una versión que antes se activaba puede responder 422 porque se borró su equipo. Una regla `Blocking` nueva
  cambia qué se puede activar: las otras severidades no frenan. `WarehouseIntelligenceReader` lee `outbound_orders`, `tasks`, `task_lines` y
  `variant_profiles` **con SQL por nombre de columna** (renombrar compila y rompe; lo amarra `TheReaderReadsTheMigratedSchema`).
  **`aisle_direction_undefined` está declarado y no se emite** hasta que algo guarde el sentido de un pasillo (las rutas suponen doble
  sentido). **`x, z` de un elemento del plano son la esquina mínima de su huella ya girada**: si el editor del plano usa otra convención,
  se cambia `LayoutRouteIndex`.
- **Estrategia elegida y paso 9 (spec 2026-12-07 `wms-profile-simulation-contract`): la huella del perfil se guarda en columna, no se
  recalcula al leer.** `OperatingProfileFingerprint` (SHA-256 del JSON canónico sin `strategy`) se calcula al guardar y queda en
  `profile_fingerprint`/`engine_version`; recalcularla dejaría `strategy_stale` toda estrategia elegida antes de un cambio de la forma
  canónica. Las versiones anteriores quedan en `null` y reactivarlas da `strategy_required`. **La compuerta de activar es una sola**:
  `EnsureActivatableAsync` corre el diagnóstico y después la estrategia; no pongas la segunda en un handler. **Los límites de capacidad
  acortan el grupo, no descartan la corrida** (`sorting_capacity`, `equipment_compartments`, peso y volumen del equipo tope) y salen en
  `limitedBy`; sólo descarta el equipo elegido por restricciones con menos compartimientos que los pedidos del viaje. **La hora pico se
  mide con la demanda** (`ReadyAt` + minutos ocupados), no con el inicio en cola, o `needed` nunca pasaría de los operarios que hay.
  Cambiar el modelo sube `SimulationAssumptions.EngineVersion` (`TheEngineVersionPinsTheModel`).
- **El `layout` del perfil operativo lo arma sólo `OperatingProfileLayoutSummarizer`, desde `LayoutBinProjector`** (spec 2026-12-07
  `wms-perfil-operativo-resumen-plano`): un conteo o un aviso nuevo va ahí, no en un handler, porque leer, guardar y activar lo componen por
  `OperatingProfileComposer`. «Estar en el plano» es `IsDrawableLeaf` más un elemento propio o de un ancestro. `changedSinceActive` compara
  `warehouse_layouts.updated_at` con el `created_at` de la versión activa: **un camino que cambie el plano sin `Bump` lo deja mintiendo**, y
  una prueba que siembre `updated_at` con `now()` de SQL mezcla dos relojes. Conexiones entre pasillos y sentido de circulación no viajan
  hasta que algo los guarde. `LocationsOutsideLayout` excluye `HandlingLocationId` y `GeneralLocationId` **por identidad**, con los ids de
  `ListSystemLocationIdsAsync` (no se atan al plano): nunca por código ni por rol, ni en el projector (cambiaría `/layout/bins` y `BinsOffLayout`).
- **`layout/products` y `layout/bins?variantId=` comparten la regla de «qué hay en el plano» por `LayoutBinProjector`** (`VariantsOf` y
  `Filter` sobre las mismas hojas, spec 2026-12-07 `wms-studio-filtro-productos`): no se calcula con SQL aparte, o la lista ofrece una
  variante que no resalta nada. Catalog sólo busca, ordena y pagina dentro de esos ids (`onlyVariantIds`).
- **IA de la reubicación (spec 2026-12-07 `wms-reubicacion-ia`): la IA sólo propone parámetros; el motor de la rebanada 7 calcula y una
  persona aprueba.** Ni las rutas de IA ni `IntelligenceAiRunner` reciben tareas, ledger ni recibos, y sólo la explicación lee propuestas
  (`IntelligenceAiHandlerDependenciesTests`). Lo que sale hacia el proveedor es `IntelligenceBrief`: ningún `Guid`, nombre, documento ni
  texto libre guardado, y los códigos de pasillo y ubicación pasan por `IntelligenceBriefText.Code` (si no son «planos», alias por
  posición). Un campo nuevo ahí se decide contra `IntelligenceAiApiTests.NothingPersonalTravelsToTheAi`. La evidencia de una respuesta
  sale de los hechos del servidor: el modelo sólo cita sus ids. La pregunta libre viaja y se guarda redactada.
- **Una llamada de IA son dos transacciones con la llamada en medio, fuera de ambas:** la primera deja la fila `Pending` bajo el candado
  del miembro; la segunda la completa y audita. La llamada y el cierre van con `CancellationToken.None` (lo pagado queda registrado
  aunque el cliente corte). El 422 de IA no disponible y el 429 del tope del miembro **no** escriben fila ni auditoría; el tope cuenta las
  filas de `wms.intelligence_ai_requests`, así que borrar filas lo reinicia. Una fila `Pending` vieja es un proceso que murió o una
  falla inesperada a mitad de la llamada.
- **`answer` (jsonb) es el DTO mostrado sin `aiRequestId`** y lo leen el registro y la confirmación de una propuesta `AiAssisted`
  (`IntelligenceAiStoredAnswer`): renombrar un campo de esos DTO deja sin párrafos las filas ya guardadas. Postgres reescribe el jsonb,
  así que no se compara el string. `FK_intelligence_ai_requests_warehouse` va a mano en la migración (el snapshot no la conoce),
  `member_id` está en `WmsUserReferenceProbe` y `CK_relocation_proposals_ai` exige explicación e id juntos en `AiAssisted` y ninguno en
  `Rules`.
- **Las etiquetas RFID son `wms.rfid_tags`, no `Identifier`** (spec 2026-12-31, 967): sólo dicen qué variante lleva cada EPC y no mueven
  stock. `AssignRfidTagsHandler` toma `RfidTagLock.KeyFor(tenantId)` **antes** de leer: sin él, dos teléfonos chocan en
  `IX_rfid_tags_tenant_epc` y dos lotes solapados en orden distinto responden 500. Con el candado puesto no se abre otra conexión:
  Catalog se consulta antes, con una lectura sin candado, y bajo el candado sólo por las variantes que aparecieron entretanto (con muchas
  peticiones esperando, pedirla ahí agota el pool del pod; lo cuida `RfidTagPoolTests.RequestsWaitingForTheLockDoNotStarveItsHolder`).
  La etiqueta RFID de una variante que ya no está en Catalog cuenta como libre
  (`lookup` no la devuelve y asociarla la reasigna sin `reassign`), no hay ruta para desasociar y por eso tener etiquetas RFID **no**
  impide borrar el producto (no van en `WmsUsageSql`). La auditoría va por lote: una fila por petición y por variante anterior.
- **El conteo por RFID (`RfidCount`, spec 2026-12-31, 974) es a ciegas:** lo esperado se guarda en `rfid_count_lines.expected_qty` y nunca
  sale en un DTO, un mensaje ni un log; los DTO se arman campo a campo desde `RfidCountResult`. La regla de estados vive sólo en
  `RfidCountRules`. Propone **un ajuste y una `CountVariance` por producto** (`CountVarianceProposer`, el mismo del `Count`), y sólo si todo
  está en una fila de saldo suelta: **placa, varios dueños y saldo negativo no proponen** (`Incident.Report` rechaza cantidades negativas y
  un solo producto tumbaría el conteo de la estantería). Un ajuste abierto se reutiliza sólo si su `OccurredAt` sigue en la ventana de
  `LedgerEntryRules`: fuera de ella nadie lo puede contabilizar. Sus novedades llevan `OperationKey` nulo (es única por tenant y un
  conteo deja varias; la repetición la cubre el recibo). Para varias a la vez usa `NextNumbersAsync`: `NextNumberAsync` en un ciclo repite
  el número. **Un candado por estantería** (`RfidCountLock`, antes de `adj-seq` e `incident-seq`) y nada de otra conexión con él puesto
  (huso, Catalog: se piden antes); lo cuida `RfidCountPoolTests`. La excepción es Catalog cuando entre la lectura sin candado y la de
  adentro aparece una variante que no se había pedido: se pide con el candado puesto.
- **Quien contó por RFID no aprueba:** quién no aprueba sale de `CountVarianceInvolvement` (lo usa `ApproveAdjustmentHandler`): los
  reportantes de lo que verificaba el `Count` de origen; quienes reportaron los conteos que rehace (`recount_task_id`), incluidos los de la
  misma clave cuyo recuento se **canceló** (el conteo que se abre después no los enlaza: no los filtres sólo por el `Count` de origen); las membresías de todo
  `RfidCount` con una línea en cualquiera de esos ajustes o que dejó o reutilizó su `Count` (un conteo repetido reutiliza el ajuste de otro);
  y, si hubo RFID, quienes reportaron cualquier novedad de la misma clave, en cualquier estado, más quienes contaron por RFID las de esa
  clave que quedaron viejas: un ajuste por RFID no sale de un `Count` que las enlace. Sí puede contar ese `Count`: DA-45 es de quien reportó
  una novedad, y la respuesta del RFID no le dice qué falta.
- **Límites conocidos de «quién no aprueba»:** (1) los recuentos abiertos, o con el ajuste propuesto, al desplegar la 988 conservan la regla
  vieja: `recount_task_id` no se rellena; (2) anterior a la 988: si se cancela el `Count` de quien reportó un faltante y otra novedad de la misma
  clave abre otro, quien reportó primero puede aprobar ese ajuste; (3) anterior a la 988: quien tiene a la vez `wms.adjustment.propose` y
  `wms.adjustment.approve` puede proponer a mano la misma diferencia con `autoApprove`.
- **El conteo por RFID resuelve por slot (976):** lo que difiere y no cabe en una clave deja un `Count` por clave
  (`RfidCountRules.SlotsToCount`: sin ubicaciones con placa, sin claves negativas, `Available`+`Received` juntos en el muelle), con origen
  `RfidCount`; un no esperado con slot propone la entrada (por lote, un `Count`). **Topes y prioridad (991):** a lo sumo 1.000 tareas por
  envío y 200 nuevas (`MaxCounts`, `MaxNewCounts`); primero las abiertas y, para las nuevas, las claves que hace más tiempo no se piden
  (`RfidCountRules.NextToCount` sobre `created_at` de las tareas `Count`, en cualquier estado; una clave sin lote cuenta como pedida con
  cualquier lote). Candados: `rfid-count` → `count-key` **sólo de las que se van a crear** (una sentencia, orden de `StockKeyComparer`) →
  las filas de los `Count` reutilizados, por id (`rfid_count_tasks` tiene FK a `tasks`: pedirlas al guardar, con `adj-seq` tomado, se traba
  con quien cierra el `Count`) → `adj-seq` → `incident-seq` → `task-seq`, nunca saldos. Una reutilizada que se cierra durante la espera
  entra en el siguiente envío. Para varias claves usa `LockCountTargetsAsync` y `OpenCountsAsync`, no el singular en un ciclo. `rfid_count_tasks` cae en `CASCADE` con la
  tarea porque la purga borra `tasks` antes que `rfid_counts`. `SubmitRfidCountRequest.Placements` lleva `JsonIgnore` si es nulo: sin eso
  cambiaría el hash de un envío sin él y un reintento que cruce el despliegue recibiría 409. Durante el rollout un pod viejo puede dar 500
  al listar tareas de origen `RfidCount`, también las de envíos sin `placements`: no conoce el valor.
- **La entrada de un no esperado por RFID mira toda la estantería** (`CountVarianceFreshness`, por la línea `Unexpected` de
  `rfid_count_lines` que apunta al ajuste): `approve` y `post` la rechazan como vieja si la variante ya tiene existencias bajo la estantería.
  `post` toma antes `LockRackAsync` (`RfidCountLock`, el mismo del envío): documento del ajuste (`try`, no espera) → `rfid-count` →
  `count-key` → `Count` → numeraciones → saldos. `approve` no toma el candado: aprobar no mueve stock. Dos entradas en slots distintos
  bloquean saldos distintos y sin él se contabilizan las dos. Un movimiento común no toma ese candado: lo ve el candado del producto.
- **Candado por producto (`StockVariantLock`, 991), `stock-variant:{tenant}:{variante}`:** compartido todo el que mueve o bloquea saldos, y
  sólo en sus dos únicos pasos, `InventoryLedger.PostAsync` (después de placas y series) y `IStockReadQueries.LockBalancesAsync`; exclusivo
  sólo quien contabiliza la entrada de un no esperado (`CountVarianceFreshness.LockBalancesAsync`), a lo sumo uno por transacción. No lo
  tomes en un handler ni después de los saldos. Un camino que bloquee filas de `stock_balances` por fuera de esos dos se salta el candado y
  puede trabarse con la entrada. La única excepción es `WmsEmptyBalancePruner`, que borra filas en cero sin este candado: es seguro porque
  usa `SKIP LOCKED` y no espera (y no mueve mercancía). Orden completo: operario → documento (`inventory-document`, o el del ajuste, que es `try`) → `rfid-count`
  → fila de la tarea y dependientes → `count-key` y los `Count` abiertos → numeraciones → placas y series → `stock-variant` → saldos y
  reservas llevadas → cola de saldos.
- **`post` de un ajuste pide todo lo de otra conexión antes de la transacción** (991): autorización, membresía, huso, perfil por defecto
  (`IDefaultVariantProfiles`) y `AdjustmentDtoComposer.LoadContextAsync`. La lectura sin rastreo (`IAdjustmentRepository.FindAsync`) no decide
  nada: dentro se vuelve a leer y a mirar versión y estado. Con `rfid-count` tomado sólo se usa la conexión propia
  (`RfidCountPoolTests.PostingTheEntriesOfARackDoesNotExhaustThePool`). `approve` sigue componiendo dentro, pero no toma la estantería.
- **Contar en 0 sin lote** (991): un `Count` sin lote de un producto por lote se cierra con 0 sólo si el slot no tiene existencias de ese
  dueño y producto (`BlindCountOnHand.HasNoneAsync`); con existencias, 422 `wms.lot.required` sin decir cuánto ni de qué lote. **Esa
  respuesta revela si hay o no existencias de ese producto en el slot** (nunca la cantidad, el lote ni el estado) y se acepta porque
  exige tener tomada esa tarea: no la muevas a una ruta que responda sin ella.
- **`count` por código de lote** (997): `lotCode` se resuelve a un id con `ILotRepository.FindAsync` y sigue el camino del `lotId`; no
  copies las comprobaciones de lote en otra rama. Un código que no existe es **422** `wms.lot.not_found` (no el 404 de un `lotId` ajeno: la
  app de bodega reintenta ese 404 y frena la cola), nunca «sin lote» (con 0 cerraría la tarea y escondería lo escaneado), y el detalle no
  repite el código ni dice lotes o cantidades. `CountTaskLineRequest.LotCode` lleva `JsonIgnore(WhenWritingNull)` porque el hash de
  idempotencia sale del DTO: sin él, un conteo encolado que reintente tras el despliegue recibe 409 `wms.idempotency_key_reused`. El comando
  no lo lleva: la novedad `SyncConflict` guarda el código escaneado. El código se recorta en `CountTaskLineCommand.From`, no en el handler,
  para que `raw_payload` no guarde más de lo que midió el validador. **Límite aceptado:** quien tiene tomada la tarea puede distinguir si un
  código de lote existe para ese dueño y producto en la empresa (también sin cerrar la línea, con un `occurredAt` fuera de la ventana), nunca
  si está en el slot, cuánto hay ni nada de otra empresa.
- **Los textos de una acción del operario** (998): `OperatorLineRunner` guarda el comando entero en `raw_payload` cuando el reclamo se
  perdió, así que una acción nueva recorta en su `From` todo texto que el validador mida recortado (`scannedCode` de `wrong-item` no se
  recorta: su tope mide el crudo). Los DTO no se recortan: de ahí sale el hash de idempotencia.
- **El carácter nulo en un texto libre de WMS** (998): PostgreSQL no lo admite y sale como 500, y `Trim()` no lo quita. Un campo de texto
  nuevo que se guarde lleva `.MustNotHaveNullCharacter("<el campo>")` en su regla (`TextRules`).
