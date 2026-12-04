# WMS T4b: almacenamiento dirigido de la placa entera (`Putaway` por `HandlingUnit`)

Fecha: 2026-12-04. Repo: `qep-backend`. Tarjeta: <https://trello.com/c/WIx94cLf> («[backend] WMS T4b: almacenamiento dirigido de la
unidad logística entera»). Rama: `feature/wms-t4b-putaway-placa` (desde `develop` `bc75a8972`). Estado: **aprobado por el owner** (2026-12-04, D-1 a D-8
con las recomendaciones; ajustes del segundo «aprobado» en la tarjeta).

Fuentes: T4 `docs/superpowers/specs/2026-11-28-wms-t4-almacenamiento-dirigido-design.md` (§5, D-1 que sacó las placas a T4b), T3b
`2026-12-04-wms-t3b-recepcion-unidades-design.md` (§5.1, §5.2, §5.5, §6.6, D-3, D-4, §10), T7 `2026-12-02-wms-t7-empaque-despacho-design.md`
(§5.3, §5.7 `Stage`, §5.11 `Putaway` de devolución), arquitectura `2026-10-31-wms-arquitectura-design.md` (§16.2 D-12, tabla de movimientos de
unidad, RF-050), `.claude/rules/wms.md` y el código de `develop` `bc75a8972`. Ante discrepancia gana el código.

Vocabulario (decisión del owner, 2026-11-26): la `HandlingUnit` es **Placa** en todo texto que vea una persona; el código y el contrato dicen
`HandlingUnit` / `handlingUnitId`.

## 1. Pedido literal

> Alcance pedido por la tarjeta: una tarea `Putaway` por placa entera (no por línea), sugerencia de bin para la placa, override con motivo, y
> novedades (`LocationFull`, `QtyMismatch`) sobre la placa. También: qué pasa con el rescate del supervisor (`POST /tasks/putaway`),
> cancelación, cuándo la placa pasa a disponible (`Available`) y qué estado queda, y cómo se comporta con placas mixtas (varias
> variantes/lotes) y con lo dañado (se cuenta suelto en T3b).

Risk: medio. No agrega valores de enum ni tipos de novedad, y la migración es a lo sumo un índice; el riesgo está en el núcleo de tareas
(primera línea `Putaway` sin variante: un pod viejo que la reclame o la confirme responde 500, §10) y en la decisión D-1, que cambia qué queda
en el bin (placa intacta o mercancía suelta) y con eso si el stock se puede vender.

## 2. Intención

Que la placa que el operario armó en el muelle al recibir (T3b) llegue a un bin **con un solo escaneo**: el servidor genera una tarea
`Putaway` por placa, le sugiere hasta tres bins para la placa entera, el operario escanea la etiqueta `HU:` y el bin, y todo el contenido de la
placa pasa de `(muelle, Received)` a `(bin, Available)` en un solo lote del ledger. Así lo recibido en placas deja de quedarse atascado en el
muelle (riesgo 1 de T3b) y se vuelve disponible.

## 3. Metas, no-metas, anti-metas

**Metas**
- Línea de `Putaway` **de placa**: `handling_unit_id` = la placa, `variant_id` nulo, `Received`, desde el muelle, planeado 1 (como la línea de
  `Stage`, T7 §5.7). Una tarea por placa, de una sola línea (§5.1).
- Generarla en la misma transacción que deja la placa **lista** en el muelle: confirmar la recepción, `CompleteLot`, aceptar un `LateCount` y
  resolver o rechazar la última novedad abierta de la placa (§5.2, D-2).
- Sugerencia de bin para la placa entera, también mixta (§5.3, D-3); override con motivo como en T4 (§5.4).
- `location-full` y `QtyMismatch` sobre la línea de placa (§5.6, D-4, D-5).
- Rescate del supervisor por placa (`POST /tasks/putaway` con `handlingUnitId`, §5.7, D-6) y cancelación (§5.8).
- Lo que la app y la consola necesitan dibujar: la placa con su contenido dentro de la tarea y, desde la placa, su tarea abierta (§7).

**No-metas**
- Placas en almacenamiento como unidad viva (asignar, pickear, reponer, contar o trasladar una placa que ya está en un bin): sólo si el owner
  elige mantener la placa intacta (D-1, opción A), y entonces va en otra tarjeta antes de encender las placas en la app.
- Placas anidadas, SSCC, series (T3b D-5, D-6, D-1).
- `wms.putaway.completed.v1` (T4 D-9, sigue diferido).
- Lo dañado: **nunca está en una placa** (T3b D-3: `wms.receipt.handling_unit_damaged` al contar y al aceptar un tardío,
  `ReceivingIncidentResolver.LiveHandlingUnitAsync`). Sigue el camino suelto de T3a/T4 (`DamagedOnReceipt`, decisión del supervisor). T4b no
  lo toca.

**Anti-metas**
- Que el contenido de una placa quede repartido entre dos ubicaciones (`wms.handling_unit.split_location`).
- Que una placa se mueva al bin con mercancía cuya decisión está pendiente (cuarentena por sobrante, lote desconocido): esa mercancía
  terminaría en el bin sin la decisión del supervisor (D-2).
- Dos tareas `Putaway` abiertas para la misma placa.
- Stock recibido que no se puede vender por ningún camino sin que el owner lo haya decidido (D-1).

## 4. Lo que existe hoy (verificado en `develop` `bc75a8972`)

| Qué | Dónde | Hecho |
| --- | --- | --- |
| Tipo `Putaway` | `Domain/Tasks/TaskTypePolicy.cs` | Prioridad 5, lease 15 min, `AllowsDestinationOverride = true`, motivo `Putaway`, `DestinationStatus` → `Available`. Permiso `wms.putaway.perform`. |
| Fábricas de `Putaway` | `Domain/Tasks/WarehouseTask.cs:167-224` | `CreatePutaway` exige líneas sin destino y `Received` (no mira la variante); `CreateReturnPutaway` (T7 §5.11) exige variante. |
| Línea de placa | `Domain/Tasks/WarehouseTaskLine.cs:16-21, 165-188` | `VariantId` nulo sólo en la línea de `Stage`; `CreateStage(handlingUnitId, station)` = `Available`, planeado 1. `RequireVariant()` lanza `InvalidOperationException` en una línea sin variante. `CreateReturn` lleva variante **y** placa de origen (rompe la placa). `CK_task_lines_subject`: `variant_id IS NOT NULL OR handling_unit_id IS NOT NULL` (`WarehouseTaskModel.cs:155`). FK `FK_task_lines_handling_unit` RESTRICT. |
| Confirmar | `Application/Tasks/ConfirmTaskLine.cs:98-247` | `Stage` va por `StageAsync`: placa `LockAsync` → `GetAsync` → `ConfirmLine` → `MoveTo(carril)` → una entrada por saldo de la placa `(estación, placa) → (carril, placa)`, siempre `Available` y sin estado por fila. El resto arma una sola entrada con `line.RequireVariant()`; tras una confirmación parcial de un `Putaway` recalcula la sugerencia. `ResolveDestinationAsync`: sugerida sin motivo; otra con motivo, física, `AllowsStorage`, distinta del origen. |
| Sugerencia | `Application/Tasks/PutawaySuggester.cs`, `Domain/Tasks/PutawayRanker.cs`, `TaskClaimedHooks.cs:33-43` | `PutawaySuggestionHook` llama `SuggestAsync` en todo `Putaway` reclamado; `SuggestLineAsync` usa `line.RequireVariant()` (lanza en una línea de placa). Ranker: consolidar → clase → cabe (`MaxUnits`) → `putaway_priority` desc → `path` → `id`. `IPutawayCandidateReader.FindForLinesAsync` ya lee varias claves en una consulta. |
| Faltante | `Application/Tasks/ShortTaskLine.cs:126, 137-145, 417-418` | `Stage` → 422 `wms.task.invalid_transition`. En `Putaway` sólo `QtyMismatch` (`IncidentCatalog.OnAPutaway`); lo encontrado va al destino planeado, con `RequireVariant()`. |
| `location-full` | `Application/Tasks/LocationFullTaskLine.cs:90-155` | Sólo `Putaway` y línea abierta; sujeto `(bin, line.VariantId, line.LotId, Available)`. `TaskIncidentRecorder.LockVerificationAsync` (`:49`) **no genera `Count` si el sujeto no tiene variante**. Bin `Blocked`/`Counting`: se ignora en silencio (owner, 2026-12-04). |
| Rescate | `Application/Tasks/CreatePutawayTask.cs` | `POST /tasks/putaway` (`wms.task.manage`, IK): `{ warehouseId, ownerId?, note?, lines[] }`, una tarea `Manual` desde `ReceivingDockId`, auditoría `TaskCreated`. Sólo variantes sueltas. |
| Generación | `Application/Tasks/PutawayTaskGenerator.cs`, `Inbound/PutawayLines.cs:24-31`, `Inbound/ReceivingStockPoster.cs:107-118`, `Inbound/ReceivingIncidentResolver.cs:70-76` | Una tarea por `(variante, lote)` suelto; **filtran `HandlingUnitId is null`** (T3b D-4). Numeración `task-seq` antes del ledger. |
| Placa de recepción | `Domain/Inventory/HandlingUnit.cs`, `Inbound/ReceiptHandlingUnitSeal.cs` | `Box`/`Pallet`; `OpenForReceipt` en el muelle, `Building`; `SealAfterReceipt` tras el ledger: `Active` con saldo, `Closed` vacía. `MoveTo`, `CloseWhenEmpty`. Sin estado «disponible»: los estados son `Building`, `Active`, `Closed`. |
| Contenido de la placa | `Application/Inventory/IHandlingUnitRepository.cs` | `ListContentsAsync` (sin estado) y `ListContentsByStatusAsync` (por estado: una placa de recepción puede tener `Received` y `Quarantine`). |
| Novedades con placa | `Domain/Control/IncidentSubject.cs:20`, `incidents.handling_unit_id` (FK RESTRICT) | `OverReceipt`, `UnexpectedItem`, `LotMissing` y `LateCount` nacidos en una placa la guardan; el resolver mueve desde `(muelle, placa)`. `LiveHandlingUnitAsync` (`:297-316`): placa `Building`/`Active` → entra en ella; `Closed` → suelto. |
| Ledger | `Infrastructure/Persistence/InventoryLedger.cs` | Bloquea las placas del lote por id antes de los saldos; rechaza placa inexistente (`wms.handling_unit.invalid`) o `Closed` como destino (`wms.handling_unit.closed`); verifica «una placa, una ubicación» al final (`wms.handling_unit.split_location`); **cierra la `Active` que queda sin saldo**. `LedgerBatch.MaxEntries = 500`. |
| Lo que ignora la placa | `OutboundRepositories.cs:241`, `StockReadQueries.cs:127, 151` | La asignación sólo toma `handling_unit_id IS NULL`; `FindOnHandAsync` y `LockBalancesAsync` (lo que usa el conteo y el ajuste) **sólo ven lo suelto**. |
| DTO de la tarea | `Application/Tasks/TaskDtos.cs:86-174` | `TaskLineDto.HandlingUnitId?`, `HandlingUnitCode?` ya existen. `TaskDto.HandlingUnits` existe, hoy sólo para `Pack` y `Stage` (`WarehouseTaskDtoComposer.cs:153-163`). |
| DTO de la placa | `Application/Inventory/HandlingUnitDtos.cs` | `HandlingUnitDto { …, contents[{ …, status }], version, sourceType, receiptId?, inboundDocumentId?, purchaseOrderNumber? }`. |
| Enums que tocaría T4b | `TaskEventKind`, `WarehouseTaskType`, `TaskSourceType`, `IncidentType` | Todos ya tienen lo necesario (`Putaway`, `Receipt`, `LocationFull`, `QtyMismatch`): **T4b no agrega ningún valor**. |

## 5. Diseño

### 5.1 La línea y la tarea de placa

- `WarehouseTaskLine.CreateHandlingUnitPutaway(Guid handlingUnitId, LocationId dock)` (**nueva**): `VariantId = null`, `HandlingUnitId` = la
  placa, `LotId = null`, `StockStatus = Received`, `FromLocationId` = el muelle, `ToLocationId = null`, `QuantityPlanned = 1`. Se distingue de la
  línea de devolución de T7 (variante **y** placa) por no tener variante: `IsHandlingUnitLine => VariantId is null && HandlingUnitId is not null`
  (**nuevo**, en la línea).
- `WarehouseTask.CreatePutaway` admite esa línea, con una regla más: **una línea de placa va sola** en su tarea (una placa, una tarea; 422
  `wms.task.line_invalid` si se mezcla con otras líneas). No se agrega otra fábrica: el resto de la regla (sin destino, `Received`) ya vale.
- Política: la misma de `Putaway` (no hay tipo nuevo). `DestinationStatus(Putaway) = Available`.

### 5.2 Generación: sólo la placa **lista** (D-2)

Una placa está **lista** para almacenarse cuando, después del hecho que se está asentando:
1. está en el muelle de la bodega (`CurrentLocationId = ReceivingDockId`) y no está `Closed`;
2. tiene saldo `Received` distinto de cero;
3. **todo** su saldo es `Received` (nada en `Quarantine`; `Damaged` no puede estar, T3b D-3);
4. no tiene novedades **de recepción** abiertas (`Open` o `InReview`) con `handling_unit_id` = la placa: las de
   `IncidentCatalog.IsReceiving` (`OverReceipt`, `UnexpectedItem`, `DamagedOnReceipt`, `ShortReceipt`, `LotMissing`, `LateCount`); la que se
   está resolviendo o rechazando no cuenta. Es la misma lista que cuenta `openIncidentCount` (§7);
5. no tiene un `Putaway` abierto con una línea de placa sobre ella.

Una placa `Building` sólo cuenta como lista **al confirmar la recepción**, que la sella `Active` en la misma transacción. En `CompleteLot`, al
aceptar un `LateCount`, al resolver o rechazar una novedad y en el rescate (§5.7) tiene que estar `Active`: una `Building` sigue en una recepción
que cuenta, y almacenarla antes haría chocar el confirmar con la placa cerrada en el bin. El rescate de una `Building` es 422
`wms.task.handling_unit_not_ready`.

Un servicio de Application `HandlingUnitPutawayPlanner` (**nuevo**) decide qué placas están listas con lo que ve **antes** del ledger
(contenido por estado leído bajo el candado del documento, más el delta que el hecho va a asentar) y `PutawayTaskGenerator` gana
`CreateForHandlingUnitsAsync`, que numera y crea una tarea por placa lista. Quién lo llama:

| Camino | Placas que evalúa | `source_type`, `source_id` |
| --- | --- | --- |
| Confirmar la recepción (`ReceivingStockPoster`, desde `ConfirmReceiptHandler`) | Las de las partes `Received` del reparto (todavía `Building`: se sellan `Active` justo después del ledger; la línea guarda sólo el id) | `Receipt`, la recepción |
| `CompleteLot`, aceptar un `LateCount` (también el poster) | La placa viva del payload (`LiveHandlingUnitAsync`) | `Incident`, la novedad |
| `AcceptIntoStock` o `ReturnToSupplier` de un `OverReceipt`/`UnexpectedItem` con placa (`ReceivingIncidentResolver`) | La placa de la novedad, que al cerrarse puede quedar lista | `Incident`, la novedad |
| Rechazar una novedad de recepción con placa (`RejectIncidentHandler`, hoy `LotMissing` y `LateCount`: no movieron nada) | La placa de la novedad, sin delta, bajo el candado del documento | `Incident`, la novedad |

- **Orden de bloqueos sin cambio:** `documento → fila de la recepción (sólo confirmar) → inventory-document → incident-seq → task-seq → placas
  (ledger) → saldos`. La comprobación 5 corre **después** de tomar `task-seq` (el candado de numeración serializa a todo el que genera un
  `Putaway`, también al rescate, §5.7).
- Una placa que no queda lista no genera nada y espera en el muelle; cuando su última novedad se resuelve o se rechaza, se evalúa otra vez. Si
  queda sin saldo (todo devuelto), el ledger la cierra y no hay tarea.
- Lo suelto sigue igual que en T4: `PutawayLines.FromAllocations` conserva su filtro `HandlingUnitId is null`.
- Idempotencia: la clave SK de confirmar y de resolver, como en T4. Atomicidad: si guardar una tarea falla, no queda nada.

### 5.3 Sugerencia para la placa (D-3)

`PutawaySuggester.SuggestLineAsync` gana una rama para la línea de placa (hoy lanzaría en `RequireVariant()`). Lee el contenido de la placa
(`ListContentsByStatusAsync`, sólo `Received`) y los perfiles de sus variantes, y pide las candidatas para **todas** sus claves con
`IPutawayCandidateReader.FindForLinesAsync` (ya existe) sin acotar a ids, o con un método hermano sin `onlyLocationIds` (al criterio del
constructor). `PutawayRanker` gana `RankForHandlingUnit(candidatesByKey, classes, units, origin, excluded)` (**nuevo**, función pura):

1. **Candidatas:** las mismas de T4 (física, activa, `AllowsStorage`, rol `Storage` o `Picking`, distinta del muelle, no reportada llena).
2. **Clase de almacenamiento:** el conjunto de clases de las variantes de la placa. Una ubicación que lista clases tiene que listarlas
   **todas**; si no, se excluye. Si ninguna variante tiene clase, primero las de lista vacía (como T4).
3. **Consolidar:** primero las que ya tienen **más claves** `(variante, lote)` de la placa con saldo `Available` (para una placa de una sola clave
   es exactamente el «misma variante y mismo lote» de T4).
4. **Capacidad:** cabe si `MaxUnits` es nulo o `unitsInLocation + suma del contenido ≤ MaxUnits`; las que no caben van al final, nunca se
   excluyen.
5. `putaway_priority` descendente, `path`, `id`.

`reason` (`PutawayReason`) se reusa: `HoldsSameProduct` si consolida al menos una clave, `MatchesStorageClass` si lista todas las clases,
`Default` en otro caso. Sin candidatas, lista vacía y el reclamo no falla (T4 D-5). Se calcula y se guarda igual que en T4: al reclamar
(`PutawaySuggestionHook`), no en `RenewClaim`, y tras `location-full`. No hay confirmación parcial de una placa (planeado 1).

### 5.4 Confirmar: la placa entera al bin

`POST /tasks/{id}/lines/{lineId}/confirm` (IK, sin campos nuevos). `ConfirmTaskLineHandler` gana `PutawayHandlingUnitAsync`, hermano de
`StageAsync`, para la línea de placa:

1. `fromLocationId` = el muelle de la línea (`wms.task.location_mismatch` si no); `quantity = 1` (otra cantidad es 422
   `wms.task.line_invalid`); `lotId` nulo (uno no nulo es 422 `wms.task.lot_mismatch`).
2. Destino con `ResolveDestinationAsync` **tal cual** (T4 §5.4): una sugerida sin motivo; otra con `overrideReason` (sin él, 422
   `wms.task.location_mismatch`), física, de la bodega, `AllowsStorage` y distinta del muelle (`wms.task.location_invalid`). El motivo queda en
   `override_reason` de cada movimiento del lote.
3. Placa `LockAsync` (`FOR UPDATE`) y `GetAsync`, **antes** de los saldos. Comprobación de lista (§5.2, puntos 1 y 3) con el contenido leído
   bajo el candado: si ya no lo está (un conteo tardío aceptado le puso cuarentena), 422 `wms.task.handling_unit_not_ready` (**nuevo**) sin
   mover nada; la tarea sigue abierta hasta que el supervisor resuelva.
4. `ConfirmLine` → `MoveTo(bin)` → **una** llamada al ledger con una entrada por clave `Received` del contenido, motivo `Putaway`, documento
   `("Task", task.Id, line.Id)`. Destino según D-1:
   - **Opción C (recomendada): la placa se desarma al llegar.** `(muelle, Received, placa) → (bin, Available, suelto)`. La placa queda sin
     saldo y el ledger la cierra (`Closed`) en la misma transacción; su `current_location_id` queda en el bin (por eso `MoveTo` antes), que es
     dónde terminó.
   - **Opción A: la placa queda intacta.** `(muelle, Received, placa) → (bin, Available, placa)`; la placa sigue `Active` en el bin.
5. Bin `Blocked` o `Counting`: lo rechaza el ledger (`wms.location.blocked`, `wms.location.counting`), como hoy. Más de 500 claves en una placa:
   `LedgerBatch` lo rechaza; la recepción no deja armar algo así en la práctica, y el plan fija la prueba del borde.

**Cuándo «pasa a disponible» y qué estado queda** (pregunta de la tarjeta): el **contenido** pasa a `Available` en el mismo lote que lo lleva al
bin (no antes: en el muelle es `Received`). La **placa** no tiene estado «disponible»: con C queda `Closed` (vacía, su código no se reutiliza) y
la mercancía queda suelta y asignable; con A queda `Active` en el bin y su contenido `Available` **pero no asignable** (la asignación filtra
`handling_unit_id IS NULL`).

### 5.5 Placas mixtas

Una placa con varias variantes o lotes (regla 1 de §16.2) se mueve igual: una entrada por clave en el mismo lote, todo o nada. La sugerencia
usa todas sus claves (§5.3). Con lotes distintos de la misma variante, cada lote es una entrada. Con C, cada clave llega suelta al bin y se
consolida con lo que ya hubiera de esa clave.

### 5.6 Novedades sobre la placa

| Novedad | Ruta | Qué hace en una línea de placa |
| --- | --- | --- |
| `LocationFull` | `POST …/location-full` (sin cambio de contrato) | Igual que T4, con sujeto `(bin lleno, variante nula, lote nulo, Available, handlingUnitId = la placa)`. **Sin `Count`** (D-5): `LockVerificationAsync` ya no lo genera sin variante. Recalcula la sugerencia de la placa excluyendo los bins reportados llenos. Bin `Blocked`/`Counting`: se ignora en silencio (owner, 2026-12-04). |
| `QtyMismatch` | `POST …/short` con `incidentType = "QtyMismatch"` y `quantityFound = 0` (D-4) | «La placa no coincide con lo que muestra la app, o no aparece»: **se desarma en el muelle**. Una llamada al ledger `(muelle, Received, placa) → (muelle, Received, suelto)` por clave, motivo `Putaway`, documento de la tarea; la placa se cierra. La línea queda `Short` y la tarea cierra. Nace la novedad `QtyMismatch` con sujeto `(muelle, Received, handlingUnitId)` y sin variante (sin `Count`), y en la misma transacción **un `Putaway` suelto por clave** (`PutawayTaskGenerator.CreateAsync`, `source_type = Incident`, `source_id` = la novedad). Cada uno es un `Putaway` de T4: si al llevarlo falta mercancía, el operario declara su `QtyMismatch` de línea y el `Count` del muelle verifica la diferencia (DA-18), que es el mecanismo que ya existe y sí cuenta stock suelto. |

- En una línea de placa, `short` con otro `incidentType` o con `quantityFound ≠ 0` es 422 `wms.task.invalid_transition` (la placa se
  mueve entera o se desarma; no hay «lo encontrado»). Sin `incidentType` es 422 `validation.failed`, como en cualquier `short` (lo atrapa el
  validador antes de mirar la línea). Si la placa tiene contenido no `Received`, el desarme también es 422
  `wms.task.handling_unit_not_ready`.
- Orden de bloqueos del desarme: operario → tarea → `incident-seq` → `task-seq` (los `Putaway` sueltos) → placa → saldos. Es el mismo orden
  relativo del resolver y de confirmar la recepción.
- `SyncConflict` por lease perdido: aplica igual a las tres acciones sobre la línea de placa. Aceptarlo (`ResolveIncidentHandler.MoveIntoStockAsync`)
  hoy repite el movimiento con `RequireVariant()`: para una línea de placa **repite la confirmación de placa** (mismo destino, misma comprobación
  de lista); si ya no está lista, 422 `wms.task.handling_unit_not_ready` al supervisor.

### 5.7 Rescate del supervisor por placa (D-6)

`POST /tasks/putaway` gana `handlingUnitId?` (al final del cuerpo). Exactamente uno de los dos: `lines` (no vacía) **o** `handlingUnitId`;
ambos o ninguno es 422 `validation.failed` con el mapa `errors` (llaves en PascalCase: `Lines` y `HandlingUnitId`).

Con `handlingUnitId`: tras la transacción y la bodega (403 si ajena, como hoy), numera (`task-seq`) y **luego** bloquea la placa
(`FOR UPDATE`), en el orden de §5.2. Valida:
- placa inexistente o de otro tenant → **403** (nunca 404, no confirma que existe en otro tenant);
- de otra bodega, o `ownerId` pedido distinto del de la placa → 422 `wms.handling_unit.invalid` (existe);
- no lista por los puntos 1 a 4 de §5.2, o no `Active` (una `Building` incluida) → 422 `wms.task.handling_unit_not_ready` (**nuevo**);
- con un `Putaway` de placa abierto → 422 `wms.task.handling_unit_has_open_task` (**nuevo**, con extensión `taskId`).

Crea **una** tarea `Putaway` `Manual` con la línea de placa, dueño = el de la placa, autor = el supervisor, nota. Auditoría `TaskCreated` en la
misma transacción, con `handlingUnitId` en los datos. 201 `TaskDto`. No depende de `receiving_enabled` (como T4).

### 5.8 Cancelación

- Cancelar la tarea o su línea (`wms.task.manage`, rutas de hoy): no mueve nada (un paso, sin mercancía en la mano); la placa sigue `Active` en el
  muelle con su `Received`. Para retomarla, el rescate por placa (§5.7). No se regenera sola: el supervisor canceló a propósito.
- Descartar la recepción no ve tareas de placa: las placas siguen `Building` hasta ahí y se cierran vacías (T3b §6.5).
- Una placa con su `Putaway` abierto que recibe un conteo tardío con sobrante: la tarea sigue abierta y `confirm` responde
  `wms.task.handling_unit_not_ready` hasta que se resuelva el sobrante (§5.4, paso 3).

### 5.9 Conteo tardío y lote completado después del almacenamiento

Con C, la placa almacenada queda `Closed`, y `LiveHandlingUnitAsync` ya manda lo tardío **suelto** al muelle, con su `Putaway` suelto de T4: no
hay cambio. Con A, la placa sigue `Active` pero en el bin, y `LiveHandlingUnitAsync` tiene que tratar una placa fuera del muelle como cerrada
(suelto al muelle); sin eso, el ledger respondería `wms.handling_unit.split_location` al aceptar el tardío.

### 5.10 Placas `Active` que ya están en el muelle (de antes de T4b)

T3b pidió (§10) recoger las placas `Active` de recepción que ya estén en el muelle sin tarea. No se hace un relleno automático (D-7): se cuentan
antes de desplegar con una consulta de sólo lectura (placas `source_type = 'Receipt'`, `status = 'Active'`, en un muelle, sin línea de tarea
abierta) y, si hay, el supervisor las recoge con el rescate por placa.

## 6. Permisos y aislamiento

- **Sin permisos nuevos.** Operario: `wms.document.read` en la ruta y `wms.putaway.perform` (permiso del tipo) revalidado en el handler, como hoy.
  Supervisor: `wms.task.manage` (rescate, cancelar). Novedades: `wms.discrepancy.resolve`. Todos tienen política en `AddAuthorization`.
- **Tenant, doble capa y 403 nunca 404:** la ruta lleva `{tenantId:guid}`; el handler revalida tenant, permiso y bodega; la placa del rescate se
  busca con `tenantId` y una ajena es 403. Todo método de repositorio nuevo recibe `tenantId`.
- **IK** en todas las rutas del operario (`confirm`, `short`, `location-full`) y en el rescate, como hoy.
- **Auditoría:** el rescate audita `TaskCreated` en su transacción. Las tareas generadas por el sistema no se auditan (igual que T4). No hay eventos
  de outbox nuevos.

## 7. Contrato HTTP (todo bajo `/api/v1/tenants/{tenantId}/wms`)

| Ruta | Permiso | Cambio |
| --- | --- | --- |
| `POST /tasks/putaway` | `wms.task.manage` | `CreatePutawayTaskRequest` gana `handlingUnitId?: guid` **al final**: `{ warehouseId, ownerId?, note?, lines?, handlingUnitId? }`; uno de `lines` o `handlingUnitId`. 201 `TaskDto` |
| `POST /tasks/{id}/lines/{lineId}/confirm` | `wms.document.read` + `wms.putaway.perform` | Sin cambio de cuerpo. En una línea de placa: `quantity = 1`, `lotId` nulo, `toLocationId` una sugerida o con `overrideReason`; mueve la placa entera |
| `POST /tasks/{id}/lines/{lineId}/short` | igual | Sin cambio de cuerpo. En una línea de placa sólo `incidentType = "QtyMismatch"` con `quantityFound = 0` (desarma en el muelle) |
| `POST /tasks/{id}/lines/{lineId}/location-full` | igual | Sin cambio de cuerpo. En una línea de placa, la novedad lleva la placa y no genera `Count` |
| `GET /tasks/{id}`, `POST /tasks/next`, `GET /tasks/mine`, `POST /tasks/{id}/claim` | los de hoy | `TaskDto.handlingUnits` también trae la placa de un `Putaway` de placa (hoy sólo `Pack` y `Stage`), con su contenido por estado |
| `GET /handling-units/{id}`, `GET /handling-units/by-code` | `wms.document.read` | `HandlingUnitDto` gana **al final** `putawayTaskId?: guid`, `putawayTaskNumber?: string` (su `Putaway` de placa abierto) y `openIncidentCount: int` (novedades **de recepción** abiertas con esa placa, la lista del punto 4 de §5.2) |

**DTOs que cambian (campos nuevos al final):**

```
CreatePutawayTaskRequest { warehouseId, ownerId?, note?, lines?, handlingUnitId? }   // nuevo: handlingUnitId
HandlingUnitDto          { ...hoy, putawayTaskId?, putawayTaskNumber?, openIncidentCount }   // nuevos, al final
TaskDto                  { ...hoy }   // sin campos nuevos; handlingUnits se llena también para el Putaway de placa
TaskLineDto              { ...hoy }   // sin campos nuevos; en la línea de placa: variantId null, variantCode "", productName "",
                                      // lotId null, stockStatus "Received", quantityPlanned 1, handlingUnitId y handlingUnitCode,
                                      // suggestedLocations con el motivo de §5.3
```

**Por qué (BFF, el motivo va en el DTO):** la app escanea la etiqueta `HU:` en el muelle y con `by-code` sabe si la placa ya tiene tarea
(`putawayTaskId` → `claim` directo) o por qué no (`openIncidentCount > 0`: espera al supervisor), sin listar tareas. En la tarea, la placa viaja
con su contenido porque la pantalla muestra qué lleva antes de pedir el bin y no puede calcular ocupación ni clases (`suggestedLocations`).

**Códigos de error.** Nuevos (todos `WmsDomainException` → 422 en `ApiExceptionHandler`, sin status a mano):

| Código | HTTP | Cuándo |
| --- | --- | --- |
| `wms.task.handling_unit_not_ready` | 422 | La placa no está lista (fuera del muelle, `Closed`, con saldo no `Received` o con novedades abiertas): al confirmar, al desarmar, al aceptar un `SyncConflict` y en el rescate |
| `wms.task.handling_unit_has_open_task` | 422 | Rescate de una placa que ya tiene un `Putaway` de placa abierto; extensión `taskId` |

Reusados: `wms.task.location_mismatch`, `wms.task.location_invalid`, `wms.task.invalid_transition`, `wms.task.line_invalid`,
`wms.task.lease_lost` (409), `wms.handling_unit.invalid`, `wms.handling_unit.closed`, `wms.handling_unit.split_location`,
`wms.incident.type_not_allowed`, `wms.location.blocked`, `wms.location.counting`, `wms.inbound.warehouse_without_dock`, `concurrency.conflict`
(412), `validation.failed` (422 con `errors`). Los enums viajan por nombre (`Putaway`, `Receipt`, `Incident`, `Manual`, `Received`, `Box`,
`Pallet`).

## 8. Migración (sólo aditiva: el `Up` no borra datos)

No hace falta ampliar ningún `CHECK` ni agregar columnas: `CK_tasks_type` ya tiene `Putaway`, `CK_task_lines_subject` ya admite línea sin
variante, `task_lines.handling_unit_id` e `incidents.handling_unit_id` ya existen. Lo único posible es un índice para «el `Putaway` abierto de
una placa» y `openIncidentCount`:

- Si el plan verifica que EF no creó por convención un índice sobre `task_lines.handling_unit_id` (FK `FK_task_lines_handling_unit`) o sobre
  `incidents.handling_unit_id`, una migración `AddHandlingUnitPutawayIndexes` con `CREATE INDEX` parciales (`WHERE handling_unit_id IS NOT
  NULL`). Sin `UPDATE`, `DELETE`, `TRUNCATE` ni columnas quitadas. El `Down` quita los índices.
- Sin relleno de datos (§5.10, D-7).

## 9. Arquitectura y pruebas de arquitectura

- Capas: `HandlingUnitPutawayPlanner` y la rama del sugeridor en Application; `RankForHandlingUnit` y `CreateHandlingUnitPutaway` en el área
  `Tasks` del dominio (ya ve `Inventory` y `Warehousing`); consultas en Infrastructure, sólo tablas del módulo (sin SQL entre módulos).
- No cambia ninguna prueba de `tests/ArchitectureTests/` ni hay referencias nuevas entre módulos. `CompositionRootTests` se amplía sin cambiar
  aserciones si hace falta registrar el planner.
- **Requiere aprobación del owner antes del merge:** el contrato de §7 (este spec), y la regla del ledger de tareas que cambia según D-1 (qué queda
  en el bin: suelto o en placa).

## 10. Despliegue y marcha atrás

- **Sin enums nuevos ni `TaskEventKind` nuevo:** ningún pod viejo falla al convertir un nombre. Las acciones sobre la placa no agregan eventos
  (`LineConfirmed`, `LineShort` y la versión de `location-full`, como T4).
- **Pods viejos y la línea sin variante:** un `Putaway` de placa creado por un pod nuevo y reclamado en uno viejo hace que `PutawaySuggester`
  llame `RequireVariant()` → 500; confirmarlo en uno viejo, igual (rama suelta con `RequireVariant()`). Leerlo no falla (el compositor ya trata
  la línea sin variante del `Stage`). Mitigación: las placas de recepción sólo existen si la app ofrece «Abrir caja / palet», que T3b dejó
  apagado hasta T4b en producción (riesgo 1 de T3b). Si al desplegar hay tenants con placas de recepción vivas, despliegue **con corte**
  (`Recreate` o cero réplicas), como T6 y T7 (`build-y-despliegue.md`); si no, el despliegue normal sirve (D-8).
- **Pods viejos confirmando recepciones durante el despliegue:** no generan tareas de placa (filtran placas, T3b D-4); las placas quedan en el muelle
  sin tarea y se recogen con el rescate (§5.10).
- **Marcha atrás:** con `Putaway` de placa abiertos, revertir deja filas que el código anterior no sabe confirmar (500). Antes de revertir, cancelar
  los `Putaway` de placa abiertos; la placa queda en el muelle con su saldo y nada se pierde. Lo ya almacenado con C es saldo suelto normal.

## 11. Rebanadas (TDD: RED antes que GREEN, con salida literal)

El RED de un fallo de compilación no levanta contenedores. Integración filtrada por nombre mientras se itera; la clase completa una vez por
bloque; el gate (`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama. Dos bloques.

**Bloque 1 — R1: la placa al bin (dominio, sugerencia, confirmar).**
- Dominio: `CreateHandlingUnitPutaway`, `IsHandlingUnitLine`, la regla «línea de placa va sola», `RankForHandlingUnit`.
- Application: rama de placa en `PutawaySuggester` y en `ConfirmTaskLineHandler` (`PutawayHandlingUnitAsync`), comprobación de lista,
  `wms.task.handling_unit_not_ready`, `TaskDto.handlingUnits` para el `Putaway` de placa, `SyncConflict` aceptado sobre la línea de placa.
- Unitarias: `WarehouseTaskHandlingUnitPutawayTests.LineHasNoVariantAndPlansOne`, `AHandlingUnitLineGoesAlone`;
  `PutawayRankerHandlingUnitTests.ConsolidatesByMostSharedKeys`, `ExcludesLocationsThatDoNotListEveryClass`, `FitsBySumOfContents`,
  `SingleKeyPlacaRanksLikeT4`, `NoCandidatesIsEmpty`.
- Integración: `HandlingUnitPutawayConfirmTests.ClaimSuggestsBinsForTheWholePlaca`, `ConfirmMovesEveryKeyInOneBatch`,
  `ContentLandsAvailable`, `PlacaEndsClosedAtTheBin` (o `PlacaStaysActiveAtTheBin` según D-1), `MixedPlacaMovesAllVariantsAndLots`,
  `AnotherBinNeedsTheReason`, `ABlockedBinIsRejectedByTheLedger`, `QuarantineInsideIs422NotReady`, `ForeignTenantIs403`, `IsIdempotentByKey`,
  `AcceptingASyncConflictRepeatsThePlacaMove`.

**Bloque 2 — R2 y R3: generación, rescate, novedades y cancelación.**
- R2: `HandlingUnitPutawayPlanner`, `PutawayTaskGenerator.CreateForHandlingUnitsAsync`, llamadas desde el poster y el resolver, rescate con
  `handlingUnitId`, `wms.task.handling_unit_has_open_task`, campos nuevos de `HandlingUnitDto`, índices si el plan los pide.
  - Unitarias: `HandlingUnitPutawayPlannerTests.OnlyReceivedAtTheDockIsReady`, `OpenIncidentMakesItNotReady`, `TheIncidentBeingResolvedDoesNotCount`,
    `EmptyAfterReturnIsNotReady`.
  - Integración: `ReceiptConfirmHandlingUnitPutawayTests.ConfirmGeneratesOneTaskPerReadyPlaca`, `APlacaWithOverReceiptWaits`,
    `ResolvingTheLastIncidentGeneratesTheTask`, `ReturningEverythingClosesThePlacaWithoutTask`, `CompleteLotInAPlacaGeneratesItsTask`,
    `RepeatingTheConfirmKeyDoesNotGenerateAgain`, `TasksAreNumberedBeforeThePlacaIsLocked`; `HandlingUnitPutawayRescueTests.CreatesOneTaskForThePlaca`,
    `ForeignPlacaIs403`, `OtherWarehouseIs422Invalid`, `NotReadyIs422`, `OpenTaskIs422`, `LinesAndPlacaTogetherIs422ValidationFailed`,
    `NeedsTaskManage`, `WritesAuditInTheSameTransaction`; `HandlingUnitDtoTests.ShowsTheOpenPutawayAndOpenIncidents`.
- R3: `location-full` y `short` sobre la línea de placa, cancelación, documentos.
  - Integración: `HandlingUnitLocationFullTests.ReportsWithThePlacaAndNoCount`, `ReSuggestsExcludingTheFullBin`;
    `HandlingUnitQtyMismatchTests.BreaksThePlacaAtTheDockAndClosesIt`, `CreatesOneLoosePutawayPerKey`, `FoundOtherThanZeroIs422`,
    `OtherIncidentTypeIs422`, `LooseQtyMismatchThenCountsTheDock`; `HandlingUnitPutawayCancelTests.CancelLeavesThePlacaAtTheDock`,
    `RescueAfterCancelWorks`; `EndToEndHandlingUnitPutawayTests.ReceiveInAPalletConfirmPutawayAndTheStockIsAvailable` (la clase completa una vez,
    al final del bloque).
  - Documentos: `.claude/rules/wms.md` (la placa lista, el orden de bloqueos con la placa después de `task-seq`, la línea de placa sin variante en
    sugeridor/confirmar/`SyncConflict`, el desarme en el muelle), README del módulo. `docs/estado.md` lo actualiza quien mergea, en `develop`.

## 12. Decisiones pendientes del owner

Cada una dice qué recomiendo y por qué. Hasta que conteste, lo que dependa de ella no se implementa.

1. **D-1. ¿La placa queda intacta en el bin o se desarma al llegar?** Recomiendo **desarmarla al llegar (opción C)**: un escaneo mueve la placa
   entera, el contenido queda suelto y `Available` en el bin y la placa se cierra. Por qué: hoy la asignación, la reposición, el conteo y el
   ajuste sólo ven stock suelto (`OutboundRepositories.cs:241`, `StockReadQueries.cs:127, 151`). Con la placa intacta (opción A, la que
   describe RF-050 de la arquitectura) el stock queda `Available` pero **no se puede vender**, y un `Count` de ese bin calcularía lo esperado sin
   la placa y propondría un ajuste falso. A exige antes otra tarjeta («placas en almacenamiento»: asignar, pickear rompiendo la placa, contar y
   trasladar placas). Lo que se pierde con C: después de almacenar no se sabe qué palet está en qué bin.
2. **D-2. Sólo se genera la tarea de una placa lista** (en el muelle, todo `Received`, sin novedades abiertas con esa placa); la genera el resolver
   cuando se resuelve la última. Recomiendo **sí**: un palet con sobrante en cuarentena o con lote desconocido llevaría al bin mercancía sin
   decidir, y una tarea que nadie puede completar ensucia el pool. Alternativa: generarla siempre y responder 422 al confirmar, más simple pero el
   operario va al muelle para nada.
3. **D-3. Regla de sugerencia para una placa mixta:** consolidar por **número de claves compartidas**, la ubicación tiene que listar **todas** las
   clases de la placa, capacidad por la suma del contenido, y el resto como T4. Recomiendo **sí**: para una placa de una sola clave da lo mismo
   que T4, y para una mixta no inventa una clave «principal». Alternativa: tomar la clave con más unidades como si fuera la línea de T4.
4. **D-4. `QtyMismatch` sobre una placa = desarmarla en el muelle** y generar un `Putaway` suelto por clave (`short` con `quantityFound = 0`).
   Recomiendo **sí**: el conteo y el ajuste sólo cuentan stock suelto, así que la única forma de verificar una placa que no cuadra (o que no
   aparece) con lo que ya existe es convertirla en suelto; el `QtyMismatch` de línea de T4 y el `Count` del muelle hacen el resto. Alternativa:
   mover la placa igual y abrir `Count` de cada clave en el bin destino (sólo posible con C), o no admitir `QtyMismatch` en placas.
5. **D-5. `location-full` sobre una placa no genera `Count`.** Recomiendo **sí**: el `Count` es por variante y el sujeto no tiene una; un bin
   lleno se ve, y la novedad queda para el supervisor. Alternativa: un `Count` por cada clave que ya hay en el bin (más tareas, poco valor).
6. **D-6. El rescate por placa va en la misma ruta (`POST /tasks/putaway` con `handlingUnitId`)** y crea una tarea por placa. Recomiendo **sí**:
   misma política, mismo permiso, un campo opcional al final. Alternativa: una ruta propia `POST /handling-units/{id}/putaway`.
7. **D-7. Sin relleno automático de las placas que ya estén en el muelle antes de T4b**: consulta de conteo antes de desplegar y rescate manual.
   Recomiendo **sí**: T3b dejó «Abrir caja / palet» apagado en la app hasta T4b, así que se esperan cero. Alternativa: un trabajo único al
   arrancar que genere sus tareas (código que sólo corre una vez y hay que probar).
8. **D-8. Despliegue:** normal si ningún tenant tiene placas de recepción vivas; con corte si las hay (§10). Recomiendo **verificarlo con la
   consulta de D-7 el día del despliegue** y decidir ahí.

## 13. Al criterio del constructor

Nombres (`HandlingUnitPutawayPlanner`, `CreateHandlingUnitPutaway`, `RankForHandlingUnit`, `PutawayHandlingUnitAsync`), si el sugeridor usa
`FindForLinesAsync` o un método hermano del lector, la forma exacta de la consulta de «`Putaway` abierto de la placa», el texto de los mensajes,
y si la comprobación de lista se comparte entre el planner y el handler como función pura.

## 14. Lo que no pude verificar

- No corrí build ni pruebas (es un spec): lo dicho del código se leyó, no se ejecutó. El índice de `codegraph` no existe en este worktree; la
  lectura fue con búsqueda de texto.
- No verifiqué si EF creó por convención los índices de `task_lines.handling_unit_id` e `incidents.handling_unit_id` (§8).
- No leí `ResolveIncidentHandler.MoveIntoStockAsync` entero ni `CountTaskLine`; lo dicho del conteo sale de `FindOnHandAsync` y `LockBalancesAsync`.
- No verifiqué cómo cuentan «Mi día» y la productividad del supervisor una línea de planeado 1 (una placa cuenta como una unidad si suman
  `quantity_confirmed`).
- No leí el contenido de la tarjeta de Trello: el alcance salió del encargo (§1) y de T3b §10.
