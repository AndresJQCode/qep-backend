---
paths:
  - "src/Modules/Wms/**"
  - "tests/Modules/Wms/**"
  - "src/Bootstrapper/Wms*"
---

# WMS (bodegas, ledger de inventario y saldos)

Reglas de `qep-backend` que no se deducen leyendo el código. Se cargan solas al leer o editar un
archivo que coincide con `paths` (arriba). Las reglas generales están en [`CLAUDE.md`](../../CLAUDE.md).

- **«Limpiar» `wms.stock_movements` con SQL falla a propósito**: `trg_stock_movements_immutable` lanza `wms.ledger.immutable` ante `UPDATE`/`DELETE`, también en pruebas y en local; la corrección es un `Reversal` por la API. **El `Down` de `AddInventoryLedger` está vacío a propósito**: no quita tablas, vistas ni el trigger, y después de bajarlo el `Up` no se vuelve a aplicar solo (el `CreateTable` de EF no es idempotente): el rollback es revertir el código y dejar el esquema. Un `TRUNCATE` sí pasa (no es DML por fila), sobre la tabla padre y sobre cada partición mensual: **hoy nada en el repo lo impide en producción** (`k8s/` no declara el rol ni sus privilegios y las migraciones corren con la conexión de la aplicación). Quitarle `TRUNCATE` sobre `wms.stock_movements` y sus particiones —incluidas las que crea cada mes `PartitionMaintenanceWorker`— es una tarea **pendiente de la plataforma**, en el repo `migracion-k8s`. En local no lo uses fuera de una base desechable.
- **La clave de `stock_balances` es `UNIQUE … NULLS NOT DISTINCT`**: dos filas con `lot_id` nulo y el resto igual chocan; desde `AddHandlingUnitDimension` (D-12) la clave incluye `handling_unit_id` entre el lote y el estado, también `NULLS NOT DISTINCT` (`NULL` = suelto), y un `ON CONFLICT` a mano tiene que nombrar las siete columnas o responde `42P10`; el `Down` de esa migración está vacío y revertir sólo el código deja el upsert viejo de seis columnas en `42P10`: hay que recrear a mano el índice sin la unidad. Mientras no exista el agregado `HandlingUnit`, `InventoryLedger.PostAsync` rechaza con `InvalidOperationException` toda entrada con unidad que no sea un reverso, y `CatalogVariantUsageChecker` no cambia. Un `INSERT` a mano lleva `lot_id = NULL` para una variante sin lote, `handling_unit_id = NULL` y `allows_negative` y `warehouse_id` copiados de la ubicación; `on_hand < 0` sólo pasa el `CHECK` si `allows_negative`, que es `true` para `SUPPLIER`, `CUSTOMER` y `ADJUSTMENT` y **`false` para `TRANSIT`** aunque sea virtual. `stock_balances` no guarda si la ubicación es virtual: eso se lee de `locations.is_virtual` (las vistas y las sondas ya hacen el join).
- **El guard del upsert es `on_hand + delta >= reserved`, y sus `CHECK` no pasan por `SaveChanges`**: el ledger escribe con `ExecuteSqlAsync`, así que un `23514` llega como `PostgresException` suelto y lo traduce `InventoryLedger` por `ConstraintName`; una rama en `WmsUnitOfWork.SaveChangesAsync` nunca se ejecutaría. Sacar más de `on_hand − reserved` es `wms.stock.insufficient` si deja `on_hand` negativo y `wms.stock.reserved` si sólo invade lo reservado.
- **`occurredAt` tiene ventana**: `[now − 30 días, now + 5 min]`; fuera, 422 `wms.movement.occurred_at_out_of_range`, también al postear un ajuste propuesto hace tiempo con fecha física. Por eso `operation_receipts` se purga a 45 días y ninguna partición de un mes dentro de la ventana se desprende.
- **`stock_movements` está particionada por mes de `occurred_at`, con límites en UTC**: la PK es `(id, occurred_at)`; una fila fuera de rango cae en `stock_movements_default` y se queda ahí (el trigger impide moverla); `PartitionMaintenanceWorker` asegura la del mes actual y la del siguiente y `qep_wms_partition_missing = 1` dice que no pudo; si `DEFAULT` ya tiene filas de ese mes, `CREATE TABLE … PARTITION OF` falla y se resuelve a mano en ventana. Un `SELECT` sin `occurred_at` en el `WHERE` recorre todas las particiones; `reverses_movement_id` por eso viaja con `reverses_occurred_at` y sin FK.
- **El ledger netea y ordena las claves por `StockKeyComparer`**: un camino nuevo que escriba `stock_balances` fuera de `InventoryLedger` (no hay `DbSet`; `WmsLayerTests` lo vigila) o que tome bloqueos en otro orden reabre los deadlocks que `TwoBatchesOverTheSameMixedLotKeysInOppositeOrderNeverDeadlock` cierra. `Inventory` referencia owner, bodega y ubicación por `Guid`: no «mejores» eso con `OwnerId`/`LocationId`, que viven en `Warehousing` y `DomainAreasOnlyDependDownwards` lo prohíbe.
- **Las rutas IK y SK devuelven la respuesta guardada con 200 aunque el original fue 201**: el recibo se escribe con `IOperationReceipts.Record` **antes** de `SaveChangesAsync`; un handler IK/SK que no lo llame pasa las pruebas de éxito y deja la operación sin idempotencia. `request_hash` sale del DTO enlazado, no del cuerpo crudo: el orden de las propiedades no importa, un campo nuevo en el DTO sí cambia el hash de un reintento viejo. `POST /adjustments/{id}/post` es **SK**: la clave es `"adjustment:{id}:post:{version}"` y el header se ignora; repetir el `post` con la versión vieja devuelve el 200 guardado, no 412. El filtro compara el tenant del contexto con el de la ruta **antes** de buscar el recibo: no lo «simplifiques» moviendo la búsqueda arriba, porque otro tenant podría sondear claves ajenas.
- **Orden de bloqueos de las tareas: operario (`task-member:{id}`) → fila de la tarea (`LockAsync`) → saldos (dentro del ledger).**
  `LockAsync` va siempre **antes** de `GetAsync`, también en las acciones del supervisor. Un camino nuevo que confirme sin bloquear la
  tarea, que la cargue antes de bloquearla o que la bloquee después de postear reabre las carreras de la cola offline y los deadlocks. Y
  quien pueda dejar una tarea en `InProgress` toma primero el lock del operario, o el choque llega al índice
  `IX_tasks_member_in_progress` como 409 sin `taskId`.
- **`Heartbeat` no sube `version` a propósito**: si la subiera, cada latido (2 min) dejaría en 412 la pantalla del supervisor.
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
- **Un tipo de tarea nuevo necesita**: valor del enum, `CK_tasks_type` (migración), `TaskTypePermissions.For`, cada método de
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
