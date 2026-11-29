# WMS T4: almacenamiento dirigido (putaway)

Fecha: 2026-11-28. Repo: `qep-backend`. Rama: `feature/wms-t4-putaway`. Tarjeta: https://trello.com/c/ceXljePH. Estado: **aprobado por el owner el 2026-11-28** («APROBADO»: las 12 recomendaciones de §11, incluido el ajuste único de §5.7).

Fuentes: diseño del WMS `docs/superpowers/specs/2026-11-26-wms-tareas-y-operaciones-design.md` (§6.2, §6.4, §7.2, §8.2, §11), recepción T3a
`docs/superpowers/specs/2026-11-28-wms-t3a-recepcion-design.md` (§1, §2 no-metas, §5.1, §6.6, §12 «Menores»), inventario básico
`docs/superpowers/specs/2026-11-27-inventario-basico-design.md` (§5.4, §5.5), plantillas de rol
`docs/superpowers/specs/2026-11-28-wms-plantillas-de-rol-design.md` (§6.1, §6.3) y, en la rama `feature/wms-realtime-fcm`,
`docs/superpowers/specs/2026-11-28-wms-tiempo-real-y-push-design.md` (§4.1, §4.2). Ante discrepancia gana el código (el `develop` de
`70612be3f`).

## 1. Intención

Que lo recibido en el muelle llegue a una ubicación de almacenamiento y recién ahí sea disponible, guiado por el servidor: cada
línea recibida genera una tarea `Putaway`, el operario la pide con «Siguiente tarea», el servidor le sugiere hasta tres ubicaciones
al reclamarla, él escanea el bin y el stock pasa de `(muelle, Received)` a `(bin, Available)`. Con esto T3a deja de ser un corte
apagado: T4 agrega la ruta que enciende la recepción por tenant (`receiving_enabled`) y, con ella, habilita el corte A2 (recepción
en la app) y A3 (putaway y novedades en la app).

## 2. Metas, no-metas, anti-metas

**Metas**
- Tipo de tarea `Putaway` (un paso, lease 15 min, prioridad base 5, destino libre con motivo, permiso `wms.putaway.perform`).
- Generarlas en la misma transacción que deja stock `Received` en el muelle: confirmar una recepción, `CompleteLot`, aceptar un
  `LateCount` y aceptar un `OverReceipt`/`UnexpectedItem` (§5.2).
- Sugerencia determinística, calculada al reclamar y guardada en la línea; escanear una sugerida no pide motivo, otro bin sí (§5.3, §5.4).
- Novedades `LocationFull` y `QtyMismatch` desde la tarea, con su `Count` de verificación (§5.5).
- `GET` y `PUT /wms/settings` para encender la recepción (§5.7).
- Que la recepción se pueda encender sin dejar stock atascado en el muelle, y sin que el putaway tropiece con `wms.stock.reserved` (§5.6).

**No-metas**
- **Unidad logística entera (`HandlingUnit`, D-12).** La tarjeta la nombra, pero el agregado no existe: el ledger rechaza con
  `InvalidOperationException` toda entrada con unidad que no sea un reverso (`InventoryLedger.EnsureNoHandlingUnits`) y T3a dejó cajas
  y palets en T3b (T3a §2). Pasa a un corte «T4b» que depende de T3b. Decisión del owner D-1.
- Dañado al manipular (`DamagedInHandling`) y la resolución `Relocate`: no están en el alcance de la tarjeta (D-11).
- Cross-docking (T8), reabastecimiento (T5), picking (T6), capacidad por peso o volumen (§5.3, D-4).
- `wms.putaway.completed.v1`: sin consumidor hoy (D-9).
- Un permiso o un rol nuevo por bodega: no hay permiso por bodega y `WmsAuthorization` ignora `warehouseId` (spec de tiempo real §3).

**Anti-metas**
- Que una línea quede `Available` sin que alguien la haya llevado a un bin, o sumada dos veces (un reintento de la confirmación
  de recepción no genera tareas otra vez: la clave SK devuelve el 200 guardado).
- Que la sugerencia bloquee: capacidad y clase de almacenamiento son entradas, no frenos (arquitectura §8); el operario fuerza con motivo.
- Que T4 rompa el aviso en vivo por transición de `WmsUnitOfWork` o el despliegue encima de T3a (§5.9, §5.10).

## 3. Lo que existe hoy (verificado en `develop`, `70612be3f`)

| Qué | Dónde | Hecho |
| --- | --- | --- |
| Tipos de tarea | `Domain/Tasks/WarehouseTaskType.cs` | `{ Move, Count }`. `CK_tasks_type` = `type IN ('Move','Count')` (`WarehouseTaskModel.cs`). |
| Política por tipo | `Domain/Tasks/TaskTypePolicy.cs` | `DefaultPriority`, `LeaseDuration`, `AllowsDestinationOverride`, `MovementReasonOf` y `ConfirmsByCount` hacen `switch` sin `Putaway` y lanzan `ArgumentOutOfRangeException`. |
| Permiso del tipo | `Application/Tasks/TaskTypePermissions.cs` | `Move` → `PutawayPerform`, `Count` → `CountPerform`. |
| Origen de la tarea | `Domain/Tasks/TaskSourceType.cs` | `{ Manual, Incident }`. `source_type` no tiene `CHECK`; el barrido y el tablero filtran por `KnownTaskValues`. |
| Fábricas de tarea | `Domain/Tasks/WarehouseTask.cs` | `CreateMove` exige destino en cada línea; `CreateCount` nace publicada, del sistema (`CreatedBy = Guid.Empty`). `NewTask` es privada. |
| Línea de tarea | `Domain/Tasks/WarehouseTaskLine.cs`, `WarehouseTaskModel.cs` | `to_location_id` ya admite nulo (lo usa `Count`). No hay columna de sugerencias. |
| Confirmar | `Application/Tasks/ConfirmTaskLine.cs` | Origen = el de la línea. Destino = el de la línea o, con motivo y si `AllowsDestinationOverride`, otra ubicación física de la bodega que admita almacenamiento. Mueve con **el mismo estado en los dos extremos** (`line.StockStatus`), motivo `TaskTypePolicy.MovementReasonOf`, `overrideReason` en el movimiento, documento `("Task", task.Id, line.Id)`. |
| Faltante | `Application/Tasks/ShortTaskLine.cs` | Mueve lo encontrado al destino **planeado** (`line.ToLocationId ?? throw InvalidOperationException`, un 500 si la línea no tiene destino), mismo estado en los dos extremos. `IncidentCatalog.DeclarableOnShort(taskType)` sólo admite `ShortMove`/`LocationMismatch` y sólo para `"Move"`. |
| Aceptar un `SyncConflict` | `Application/Incidents/ResolveIncident.cs` (`MoveIntoStockAsync`) | Repite el movimiento de la línea con el supervisor como actor (tercer sitio que arma un `LedgerEntry` desde una línea). |
| Novedades | `Domain/Control/IncidentType.cs`, `IncidentCatalog.cs`, `IncidentModel.cs` | 11 tipos (T2 más recepción). `CK_incidents_type` y `CK_incidents_resolution` cerrados. `RequestsVerification` pide el `Count` de la clave `(ubicación, variante, lote, estado)` (DA-38). `TaskIncidentRecorder.ReportFromLineAsync` arma el sujeto con `line.FromLocationId` y `line.StockStatus`. |
| Lo que deja la recepción | `Application/Inbound/ReceivingStockPoster.cs` | Asienta `SUPPLIER → (muelle, Received \| Quarantine \| Damaged)` en **un** lote del ledger; es el único camino de confirmar, `CompleteLot` y aceptar `LateCount`. El muelle sale de `Warehouse.ReceivingDockId`. |
| Aceptar sobrante o no esperado | `Application/Inbound/ReceivingIncidentResolver.cs` | `OverReceipt`/`UnexpectedItem` + `AcceptIntoStock`: `(muelle, Quarantine) → (muelle, Received)`, motivo `StatusChange`. También deja stock `Received` en el muelle. `DamagedOnReceipt` + `Accept` «queda dañado en el muelle hasta T4: nada se mueve». |
| Ajuste por tenant | `Domain/Inbound/WmsSettings.cs`, `Application/Inbound/IWmsSettingsRepository.cs`, `ReceivingGate` | Sólo lectura (`FindAsync`). Sin método de dominio ni ruta que cambie `ReceivingEnabled`. Toda escritura de recepción da 422 `wms.inbound.receiving_disabled` si está apagado. |
| Ledger | `Domain/Inventory/LedgerEntry.cs` | Cada extremo lleva su propio estado y unidad; `MovementReason.Putaway` ya existe. Una ubicación `Blocked` o `Counting` rechaza (`wms.location.blocked`, `wms.location.counting`). |
| Reservas | `Domain/Inventory/Reservation.cs`; inventario básico §5.4 | La reserva de demanda es por bodega, variante y dueño, **sin ubicación**: no toca `StockBalance.Reserved`. Sólo la asignación de T5 (con `location_id`) lo suma. |
| Ubicaciones | `Domain/Warehousing/Location.cs`, `LocationCapacity.cs` | `Role`, `Kind`, `IsVirtual`, `AllowsStorage`, `AllowsPicking`, `Capacity(MaxWeightKg, MaxVolumeM3, MaxUnits)`, `PutawayPriority` (≥ 0, sin dirección documentada), `StorageClasses`, `Status`. `Warehouse.Create` sólo crea las virtuales, la zona y el muelle de recepción; **no hay ubicación `Quarantine`**. La «general» (`Storage`, físico, almacena y pickea, prioridad 0) la crea `EnsureGeneralLocation`. |
| Perfil | `Domain/Warehousing/VariantLogisticsProfile.cs` | `StorageClass` (texto opcional), `WeightKg`, `VolumeM3`, `Tracking`. |
| Unidad logística | `Domain/Inventory/StockKey.cs`, `InventoryLedger.cs` | `handling_unit_id` es dimensión de la clave, pero no existe el agregado. |
| Plantillas de rol | `CompositionRootTests.cs` (`TheWarehouseTemplatesCarryExactlyTheAgreedPermissionsAndRequireTheWmsModule`, línea ~1027) | `warehouse_operator` lleva `document.read`, `putaway.perform`, `count.perform`. **Ninguna plantilla lleva `wms.receipt.perform`** y la prueba lo fija. |
| Tablero y listas | `GetTaskBoard.cs`, `ListTasks.cs` | `byType` trae una porción por cada valor del enum, también en cero; `type` se valida contra `Enum.GetNames`. |
| Aviso en vivo (rama `feature/wms-realtime-fcm`, sin mergear) | spec §4.1 y §4.2 | El aviso sale de `WmsUnitOfWork` comparando una instantánea de cada tarea que el `ChangeTracker` ve; `Created`/`Published` sólo avisan al tópico de la bodega. |

## 4. Enfoques

- **A (elegido): el servidor decide, la línea lo guarda.** La sugerencia se calcula al reclamar y se guarda en la línea
  (`to_location_id` = la primera, `suggested_location_ids` = hasta tres). Confirmar, `short`, el DTO y el `SyncConflict` siguen leyendo
  `to_location_id` sin saber que la tarea es de putaway.
- **B: calcular la sugerencia en cada lectura y revalidarla al confirmar.** Descartado: la ocupación cambia entre la lectura y el
  escaneo, y el operario vería un destino y el servidor exigiría otro.
- **C: generar el destino al crear la tarea.** Descartado por la regla del spec (§7.2: «al reclamar, no al crear»).

## 5. Diseño

### 5.1 El tipo `Putaway` y su política

`WarehouseTaskType.Putaway` (al final del enum), y en cada método de `TaskTypePolicy` (una prueba los recorre todos):

| Método | Valor para `Putaway` |
| --- | --- |
| `DefaultPriority` | 5 (spec §6.2) |
| `LeaseDuration` | 15 min |
| `AllowsDestinationOverride` | `true` |
| `MovementReasonOf` | `MovementReason.Putaway` |
| `ConfirmsByCount` | `false` (cierra con `confirm` y `short`) |
| `TaskTypePermissions.For` | `WmsPermissions.PutawayPerform` |

Además, y es lo que `Move` no necesitaba, `TaskTypePolicy.DestinationStatus(type, lineStatus)`: `Putaway` → `StockStatus.Available`
(el putaway es lo que vuelve disponible lo recibido, D-04 del diseño general); los demás tipos conservan el estado de la línea. Los
tres sitios que arman un `LedgerEntry` desde una línea lo usan para la clave de destino: `ConfirmTaskLineHandler`,
`ShortTaskLineHandler` y `ResolveIncidentHandler.MoveIntoStockAsync` (el `SyncConflict` aceptado). Sin esto, el stock llegaría al bin
todavía `Received` y nunca sería `pickable`. `TaskSourceType` suma `Receipt`.

`WarehouseTask.CreatePutaway(...)`: nace publicada (`Ready`), sin asignado, del sistema (`CreatedBy = Guid.Empty`), con
`source_type`/`source_id` y líneas **sin destino** (`to_location_id` nulo) y con `stock_status = Received`, `from_location_id` = el
muelle. Una línea de putaway lleva siempre variante, lote (si la variante lo exige) y cantidad > 0.

### 5.2 Generación

Un servicio de Application `PutawayTaskGenerator.CreateAsync(tenantId, warehouseId, ownerId, dockId, lines, source, now)` crea **una
tarea por línea suelta** (variante + lote) y la agrega con `IWarehouseTaskRepository.Add` en la transacción en curso. Lo llaman:

| Camino | Qué genera | `source_type`, `source_id` |
| --- | --- | --- |
| `ConfirmReceiptHandler` (por `ReceivingStockPoster`) | Una tarea por cada `(variante, lote)` con cantidad `Received` en el reparto | `Receipt`, el id de la recepción |
| `CompleteLot`, aceptar `LateCount` (también por `ReceivingStockPoster`) | Lo mismo, sólo con lo `Received` de ese reparto | `Incident`, la novedad que se resuelve |
| `AcceptIntoStock` de `OverReceipt`/`UnexpectedItem` (`ReceivingIncidentResolver`, `MoveAsync`) | Una tarea con la cantidad aceptada | `Incident`, la novedad |

Lo que **no** genera: `Quarantine` y `Damaged` (esperan la decisión del supervisor), `LotMissing` sin resolver, `ReturnToSupplier`,
`WriteOff`. `DamagedOnReceipt` + `Accept` deja el dañado en el muelle: ver D-11.

**Orden de bloqueos** (`.claude/rules/wms.md`): el poster ya toma `inventory-document` y `incident-seq`; el generador numera las
tareas (`task-seq`, con `NextNumberAsync`) **después** de numerar las novedades y **antes** de la llamada al ledger, así que el
orden queda `documento → inventory-document → incident-seq → task-seq → saldos`. Generar después del ledger tomaría `task-seq`
con los saldos ya bloqueados y reabriría los deadlocks. Idempotencia: la clave SK de `confirm` y de `resolve` (el filtro devuelve el
200 guardado sin volver a ejecutar); no hay índice único por origen porque una recepción genera varias tareas. Atomicidad: si guardar
una tarea falla, no queda stock ni recepción confirmada (regla general de §6.4 del diseño).

Quién la tiene que ver: la tarea nace `Ready` y sin asignado, así que el aviso en vivo sólo llega al tópico de la bodega (§5.9).

### 5.3 Sugerencia (`IPutawayStrategy.DirectedByRules`)

Puerto de Application `IPutawayCandidateReader.FindAsync(tenantId, warehouseId, ownerId, variantId, lotId, excludedLocationIds)`,
adaptador en Infrastructure (una consulta sobre `wms.locations` unida con un agregado de `wms.stock_balances`; sólo tablas del módulo,
sin SQL entre módulos). Devuelve, por cada candidata: `id`, `code`, `path`, `role`, `storageClasses`, `maxUnits`, `putawayPriority`,
`holdsSameProduct` (hay `on_hand > 0` de la misma variante **y** el mismo lote, nulo contra nulo) y `unitsInLocation` (suma de
`on_hand` de todo lo que hay en la ubicación, sólo se calcula si `maxUnits` no es nulo).

Una función pura de dominio `PutawayRanker.Rank(candidates, profile, quantity, take: 3)` (en el área `Tasks`, que ya ve
`Warehousing` e `Inventory`) decide:

1. **Candidatas:** ubicación de la bodega, física (`!IsVirtual`), activa (`Status = Active`: una bloqueada o en conteo no se sugiere),
   `AllowsStorage`, `Role` `Storage` o `Picking`, distinta del origen de la línea y no excluida (§5.5).
2. **Orden** (cada criterio desempata el anterior):
   1. consolidar: `holdsSameProduct` primero;
   2. clase de almacenamiento: si el perfil tiene clase, primero las ubicaciones que la listan, luego las de lista vacía (admiten
      cualquiera) y se **excluyen** las que listan otras; si el perfil no tiene clase, primero las de lista vacía y luego las que
      listan alguna (no se excluyen);
   3. capacidad: primero las que caben (`maxUnits` nulo, o `unitsInLocation + cantidad ≤ maxUnits`); las que no caben van al final,
      nunca se excluyen (capacidad es entrada, no bloqueo);
   4. `putaway_priority` **descendente** (D-4);
   5. `path` ascendente, y `id` para que el orden sea total.
3. Hasta 3. Sin candidatas: la lista sale vacía y el claim no falla (D-5).

**Cuándo se calcula:** al reclamar (`ClaimTask`, `NextTask` cuando la tarea se reclama de cero), con un nuevo punto de extensión
`ITaskClaimedHook.OnClaimedAsync(task, ...)` análogo a `ITaskClosedHook`. Reclamar la que ya tienes en curso (`RenewClaim`) **no**
recalcula: lo guardado sigue valiendo. Cada vez que la tarea vuelve al pool y alguien la reclama, se recalcula («la ocupación
cambia»). Se guarda en cada línea abierta: `to_location_id` = la primera y `suggested_location_ids` (`uuid[]`, sin FK) con las
(hasta) tres. Invariante de dominio: con sugerencias, `to_location_id` es la primera. Tras una confirmación **parcial** de una línea
de putaway que la deja abierta, se recalcula con la ocupación nueva (después de la llamada al ledger, que es lo último; leer no
bloquea) para cumplir «el resto sigue con nueva sugerencia» (§7.2).

### 5.4 Confirmar, dividir y forzar

La ruta es la de siempre, `POST /tasks/{id}/lines/{lineId}/confirm` (IK). Lo que cambia para `Putaway` en `ResolveDestinationAsync`:

- Origen: el de la línea (el muelle), como hoy.
- Destino **sin motivo** si es `to_location_id` **o** uno de `suggested_location_ids` (escanear la segunda o la tercera es una
  sugerencia, no un forzado). Cualquier otro necesita `overrideReason` (422 `wms.task.location_mismatch` sin él, que es el
  «rechazo inmediato» del §7.2) y cumplir las reglas que ya existen: ubicación física de la bodega que admita almacenamiento y
  distinta del origen (422 `wms.task.location_invalid`). El motivo queda en `override_reason` del movimiento (ya lo escribe
  `ConfirmTaskLineHandler`).
- Bin `Blocked` o en `Counting`: lo rechaza el ledger (`wms.location.blocked`, `wms.location.counting`), como hoy.
- Estado: `(muelle, Received) → (bin, Available)` (§5.1). Motivo `Putaway`.
- Dividir en varios bins: confirmaciones parciales de la misma línea (`quantity` ≤ lo que falta), igual que en `Move`.
- `short` sobre una línea de putaway sin destino (sin sugerencias) con `quantityFound > 0` responde 422 `wms.task.location_invalid`
  con «Confirma primero lo que dejaste en el bin con motivo y declara el faltante con 0» (la regla DA-41 existente; hoy sería un 500
  por el `?? throw InvalidOperationException`: se cierra con prueba).

### 5.5 Novedades

Dos tipos nuevos en `IncidentType` (al final), cada uno con su fila en `IncidentCatalog` (`EveryTypeHasAnEntry` lo exige) y su valor
en `CK_incidents_type`:

| Tipo | Nace | Stock | Resoluciones | `RequestsVerification` | `CanBeRejected` |
| --- | --- | --- | --- | --- | --- |
| `LocationFull` | `POST /tasks/{id}/lines/{lineId}/location-full` | Ninguno | `Accept` | Sí: `Count` de `(bin lleno, variante, lote, Available)` | No |
| `QtyMismatch` | `POST …/short` con `incidentType = "QtyMismatch"` en una tarea `Putaway` | Lo encontrado va al bin planeado (misma regla que `ShortMove`, DA-41) | `Accept` | Sí: `Count` de `(muelle, variante, lote, Received)` | No |

- **`LocationFull`.** Nueva acción de operario `location-full` (IK) por `OperatorLineRunner` (clave → membresía → transacción →
  lock del operario → lock de la tarea → lease → línea → acción). La acción: valida que la tarea sea `Putaway` y la línea esté
  abierta (si no, 422 `wms.task.invalid_transition`); valida que `locationId` sea una ubicación física de la bodega que admita
  almacenamiento (`wms.task.location_invalid`); crea la novedad con `TaskIncidentRecorder` (sujeto: **el bin lleno**, la variante, el
  lote y estado `Available`; hoy `ReportFromLineAsync` arma el sujeto con el origen y el estado de la línea, así que gana un
  parámetro de ubicación y estado); enlaza o genera el `Count` del bin (DA-44, mismo orden de locks: `count-key` y `Count` abierto
  antes de `incident-seq`); recalcula las sugerencias de la línea excluyendo **todos** los bins que se reportaron llenos para esa
  línea (se leen de las novedades `LocationFull` con ese `source_task_line_id`, no hay columna nueva); sube la `version` de la tarea.
  No toca el ledger. Responde 200 con el `TaskDto`, y si ya no hay candidatas las sugerencias salen vacías.
- **`QtyMismatch`.** Reutiliza `short` para no abrir otra ruta ni otro movimiento: `IncidentCatalog.DeclarableOnShort("Putaway")` =
  `{ QtyMismatch }` (por nombre, `Control` no ve `Tasks`). `quantityFound` va de 0 a menos de lo que falta; lo encontrado se
  confirma al destino planeado y la línea queda `Short`. La diferencia que el sistema cree que está en el muelle la verifica el
  `Count` de la clave del muelle y, si cambia, el ajuste `CountVariance` de T2 (DA-18), no el piso. **Esto cambia lo que dice el
  §7.2 del diseño general** («lo que hay va a `(QUAR, Quarantine)`»): en el código no hay ubicación `QUAR` y `short` ya tiene su
  semántica; la alternativa literal va en D-3.
- `LocationMismatch` en un putaway («bin vacío pero el sistema dice que tiene otra cosa») ya se cubre con `POST /incidents`
  (`DeclarableStandalone`), que genera el `Count` si trae variante; T4 no lo cambia.

Reglas heredadas que siguen valiendo: nadie cuenta el `Count` de una novedad que reportó (DA-45), el `SyncConflict` por lease
perdido aplica a la acción nueva (`action = "location-full"`, sin `leaseToken` en el payload), la novedad nace en la transacción del
hecho con su clave IK y un tipo de novedad nuevo ya sabe a quién le toca resolver (`wms.discrepancy.resolve`).

### 5.6 Reservas: cómo convive

El choque que el encargo señala (un `Putaway` que saque stock reservado falla con `wms.stock.reserved`) **ya está resuelto por el
inventario básico §5.4**: la reserva de demanda de un pedido es por bodega, variante y dueño, sin ubicación, y no suma en
`StockBalance.Reserved`. El putaway nunca la ve. Lo que sí frena el ledger, `on_hand + delta ≥ reserved`, es la **asignación** de
T5, por ubicación; T5 asigna desde ubicaciones de picking `Available`, no desde el muelle (`allows_picking = false`), así que un
putaway desde `(muelle, Received)` no puede chocar con ella. Lo que T4 fija:

- El origen del putaway es siempre `(muelle, Received)`; el destino, `(bin, Available)`.
- Si alguna vez una tarea de T5 asignara desde un bin al que un putaway aún no llegó, el ledger respondería `wms.stock.reserved` y
  el operario vería ese 422: es el comportamiento correcto, no un caso a evitar acá.
- **Efecto a conocer antes de encender (D-6):** hasta T5, las ventas descuentan de la ubicación general (saldo negativo permitido
  por motivo, inventario básico §5.5). Si el putaway deja el stock en otros bins, la general queda en negativo y esos bins con
  positivo; el total por variante y bodega sigue siendo correcto.

### 5.7 Encender la recepción: `GET` y `PUT /wms/settings`

`WmsSettings` gana `Enable`/`Disable(now)` (suben `Version` y `UpdatedAt`) y `IWmsSettingsRepository` gana `Add`/`GetForUpdateAsync`.

> **Cambio aprobado por el owner el 2026-11-28 (punto 12):** un solo ajuste por empresa en `wms.settings`, compartido con la tarjeta de FCM
> (B2w1bi9b), que suma la columna `urgent_free_task_push`. `GET /settings` lo construye FCM y devuelve todos los campos; aquí sólo se
> construye `PUT /settings/receiving`. Si T4 llega a `develop` antes que FCM, T4 construye también el `GET` con `receivingEnabled` y FCM le
> suma su campo.

- `GET /settings` (`wms.document.read`) → `WmsSettingsDto { receivingEnabled, urgentFreeTaskPush, version }`. Sin fila: valores por defecto y `version = 0`.
- `PUT /settings/receiving` (`wms.warehouse.manage`, decisión del owner de T3a §5.1) `{ receivingEnabled, version }` → 200 con el DTO completo.
  `version = 0` crea la fila; otra versión distinta de la guardada es 412 `concurrency.conflict` (`WmsVersions.Ensure`); una carrera por
  crear (clave primaria por `tenant_id`) se traduce en Infrastructure a ese mismo 412.
- **Apagar** con documentos de entrada abiertos (`inbound_documents.status = 'Open'`) es 422 `wms.settings.receiving_has_open_documents`
  (decisión del owner, T3a §5.1). **Encender** no pide más: la compuerta de T3a exige el módulo `wms` y cada bodega que no tenga muelle
  responde `wms.inbound.warehouse_without_dock` al abrir. Repetir el `PUT` con el mismo valor es 200 sin subir la versión.
- Auditoría en la misma transacción: `wms.settings.updated`, con el valor anterior y el nuevo.
- **El putaway no depende del ajuste.** Las tareas `Putaway` ya creadas se siguen reclamando, confirmando y cerrando con la recepción
  apagada: la compuerta `ReceivingGate` es de las escrituras de recepción, no de las tareas.
- Efecto en Compras (T3a §5.6): al encender, el «Recibir» manual da 422 `purchases.order.receive_by_wms` y `allowedActions` deja de
  ofrecerlo; el supervisor tiene que abrir los documentos de las órdenes `Confirmed` que ya estaban en curso. Es lo que el owner va a
  ver el día que encienda.

### 5.8 Permisos y roles

- No hay permisos nuevos: `wms.putaway.perform` (ejecutar), `wms.task.manage` (supervisor), `wms.warehouse.manage` (`PUT /settings/receiving`),
  `wms.document.read` (lecturas y toda acción del operario), `wms.discrepancy.resolve` (resolver novedades). Todos tienen política en
  `AddAuthorization`.
- **Hueco que T3a dejó y T4 tiene que cerrar (D-7):** ninguna plantilla lleva `wms.receipt.perform`, y `CompositionRootTests`
  (`TheWarehouseTemplatesCarryExactlyTheAgreedPermissionsAndRequireTheWmsModule`, y la lista de permisos «sin plantilla» de la
  prueba de `admin`) lo fija. Sin él, sólo `admin` puede contar y confirmar una recepción. Propuesta: sumarlo a `warehouse_operator`
  (el que cuenta en el muelle). Las plantillas **nunca pisan un rol existente** (plantillas de rol §6.2): sólo llegan a tenants que
  prenden `wms` después; a los demás se les agrega a mano en la consola de roles.
- Además la descripción de `wms.putaway.perform` en la plantilla pasa de «Tareas `Move`» a «Tareas `Move` y `Putaway`».

### 5.9 Aviso en vivo (`feature/wms-realtime-fcm`)

T4 no debe tocar `WmsUnitOfWork`: todas las tareas nuevas entran por `IWarehouseTaskRepository.Add` en la transacción del hecho, que es
lo que el `ChangeTracker` ve. Las generadas nacen `Ready`, sin asignado y no urgentes, así que por la tabla del §4.2 de ese spec
sólo disparan `wmsWarehouseTasksChanged` al tópico de la bodega y **una sola vez por commit** aunque la recepción genere veinte. El
reclamo con sugerencias, `location-full` y las confirmaciones no son transiciones que avisen (`Claimed`, `LineConfirmed`,
`LineShort` no avisan; `location-full` sube la versión sin evento nuevo). T4 **no agrega ningún `TaskEventKind`** (un valor nuevo
sería un riesgo de despliegue para los pods que leen la historia, §5.10). La prueba de «una sola notificación por commit» sólo
puede correr cuando esa rama esté en `develop`; hasta entonces se deja `Skip` con el motivo, o se escribe en el corte que llegue
después (el que mergee de segundo la escribe).

### 5.10 Despliegue y marcha atrás

- **Expand:** `CK_tasks_type` y `CK_incidents_type` se amplían, columna nueva nula. Ningún pod anterior escribe `Putaway`,
  `LocationFull` ni `QtyMismatch`.
- **Lo que T3a pidió (§12 «Menores»):** «T4 debe filtrar los tipos [de novedad] que el build no conoce, como hace T2 con las
  tareas». T4 agrega `KnownIncidentValues` (tipos y resoluciones por nombre) y lo aplica en las consultas de lista, tablero
  (`openIncidents`) y las que leen novedades abiertas por tipo; el repositorio las enumera el plan. Sin él, el corte que añada el
  siguiente tipo rompe la lista en los pods viejos durante el despliegue.
- `KnownTaskValues` ya filtra por `Enum.GetNames`: un `Putaway` en un pod anterior no entra al barrido ni al tablero. Una lectura
  directa por id de una tarea `Putaway` en un pod anterior lanzaría; no existe ninguna hasta que alguien encienda la recepción con
  `PUT /settings/receiving`, que sólo existe en este build, **después** de que todos los pods lo sean.
- **Marcha atrás:** apagar la recepción no basta; con tareas `Putaway` ya guardadas, revertir el código deja filas que el build
  anterior no lee. Antes de revertir hay que cerrar o cancelar las `Putaway` abiertas y no hay `Down` que borre datos. El `Down` de
  la migración sólo restaura los `CHECK` cuando no hay filas con los valores nuevos (misma política que T2 y T3a).

## 6. Contrato HTTP (todo bajo `/api/v1/tenants/{tenantId}/wms`)

| Ruta | Permiso | Notas |
| --- | --- | --- |
| `GET /settings` (lo construye FCM; ver §5.7) | `wms.document.read` | `{ receivingEnabled, urgentFreeTaskPush, version }`; sin fila, valores por defecto y `0` |
| `PUT /settings/receiving` | `wms.warehouse.manage` | `{ receivingEnabled, version }` → 200 con el DTO completo |
| `POST /tasks/{id}/lines/{lineId}/location-full` | `wms.document.read` + permiso del tipo en el handler | **IK**, `{ leaseToken, locationId, note?, photoFileIds?, occurredAt, deviceId }` → 200 `TaskDto` |
| `POST /tasks/putaway` | `wms.task.manage` | **IK**, rescate manual (D-8): `{ warehouseId, ownerId?, note?, lines: [{ variantId, lotId?, quantity }] }` → 201 `TaskDto` |

Cambian, sin ruta nueva:
- `TaskDto.type` y `TaskSummaryDto.type` pueden ser `"Putaway"`; `GET /tasks?type=Putaway` se valida contra el enum; `GET /tasks/summary`
  trae una porción más en `byType` (`Putaway`, también en cero); `sourceType` puede ser `"Receipt"`.
- `TaskLineDto` gana `suggestedLocations: [{ locationId, code, path, reason }]`, siempre presente (vacía fuera de `Putaway` y cuando no
  hay candidatas). `reason` (propuesta) ∈ `HoldsSameProduct`, `MatchesStorageClass`, `Default`: dice por qué se sugirió, para que la
  pantalla no derive nada. `toLocationId`/`toLocationCode` siguen siendo la primera sugerencia. Los enums viajan por nombre.
- `POST …/confirm`: sin campos nuevos; `toLocationId` puede ser cualquiera de las sugeridas sin `overrideReason`.
- `POST …/short`: `incidentType` admite `"QtyMismatch"` en una tarea `Putaway` (`ShortMove`/`LocationMismatch` ahí dan 422
  `wms.incident.type_not_allowed`).
- Novedades: `type` puede ser `LocationFull` o `QtyMismatch`; `resolution` sigue siendo `Accept` para ambas.

**Códigos de error.** Nuevos: `wms.settings.receiving_has_open_documents` (422, con `openDocumentCount` en el problema). Reusados:
`wms.task.location_mismatch` (destino que no es sugerido y sin motivo), `wms.task.location_invalid`, `wms.task.invalid_transition`
(`location-full` sobre un `Move`/`Count` o una línea cerrada, y `confirm` sobre un `Count`), `wms.task.lease_lost` (409, `resumable`),
`wms.task.lot_mismatch`, `wms.task.quantity_exceeds_remaining`, `wms.incident.type_not_allowed`, `wms.incident.evidence_invalid`,
`wms.incident.self_resolution`, `wms.location.blocked`, `wms.location.counting`, `wms.stock.insufficient`, `wms.stock.reserved`,
`concurrency.conflict` (412), `validation.failed` (422 con el mapa `errors`: `deviceId`, `occurredAt`, `note`, `lines`).

**Aislamiento de tenant.** Doble capa y 403, nunca 404 (CLAUDE.md): la ruta lleva `{tenantId}` y la política exige el permiso; el
handler de `location-full` y de `POST /tasks/putaway` revalida tenant, permiso del tipo (`PutawayPerform`) y que la bodega sea del
tenant (403 para una ajena o inexistente, como hacen el tablero y `next`). Un `PUT /settings/receiving` de otro tenant da 403. Todo método de
repositorio nuevo recibe `tenantId`.

**Respuestas BFF.** La línea trae lo que la pantalla A3 dibuja sin más llamadas: el código y la ruta del destino, las alternativas con
su motivo, el lote y la unidad base. El motivo de cada decisión de forma vive en los DTO (`TaskLineDto`: «`suggestedLocations` existe
porque la app no puede calcular ocupación ni clase de almacenamiento y porque escanear una alternativa no pide motivo»).

## 7. Migraciones (una, `AddPutawayTasks`, sólo aditiva)

- `CK_tasks_type`: `type IN ('Move','Count','Putaway')` (se recrea el `CHECK`; ningún pod anterior escribe el valor nuevo).
- `wms.task_lines.suggested_location_ids uuid[] NULL` (sin FK: un arreglo no la admite; un id viejo falla la validación de destino,
  no el guardado).
- `CK_incidents_type`: se agregan `'LocationFull'`, `'QtyMismatch'`. `CK_incidents_resolution` no cambia.
- Si el plan de ejecución de las consultas lo pide (no verificado, §13): índice de `stock_balances` por `(tenant_id, warehouse_id,
  variant_id)` para `holdsSameProduct`, y de `incidents` por `source_task_line_id` para las exclusiones de `location-full`.
- Sin migración de datos y sin relleno: no hay tareas `Putaway` hasta que alguien encienda la recepción. `wms.settings` ya existe.
- La prueba de compatibilidad hacia adelante (`TaskForwardCompatibilityTests`) quita los `CHECK` para probar el filtro: se amplía con
  un valor de tarea y uno de novedad que este build no conoce.

## 8. Cambios de arquitectura y pruebas de arquitectura

Lo que **no** cambia (verificado): `WmsLayerTests.DomainAreasOnlyDependDownwards` (`PutawayRanker` y `CreatePutaway` viven en `Tasks`, que
ya ve `Inventory` y `Warehousing`; `IncidentCatalog` nombra el tipo de tarea por texto), `ApplicationOnlyReferencesTenancyAmongTheModules`
(T4 no cruza módulos: el ajuste lo lee Compras por el puerto de T3a, que ya existe), `MultiReplicaInventory` (sin worker nuevo),
`OnlyTheLedgerConstructsMovements` (T4 llama al ledger, no escribe saldos).

Lo que **requiere autorización del owner** antes del merge:

1. **Plantillas de rol (sólo si el owner acepta D-7):** se modifican `TheWarehouseTemplatesCarryExactlyTheAgreedPermissionsAndRequireTheWmsModule`
   (el conjunto exacto de `warehouse_operator` gana `wms.receipt.perform`), la lista de permisos que ninguna plantilla lleva en la
   prueba de `admin` (`CompositionRootTests.cs`, líneas ~999-1056) y `WarehouseOperatorTemplateHasNoStockReadAndNoManagePermission`
   no cambia. Es la «autorización nueva» que O-7 pide para unas plantillas que traigan un permiso más.
2. **Contrato HTTP sin spec aprobado:** todo §6 (rutas nuevas, campos nuevos, un valor nuevo de `type`/`sourceType` y de novedad). Este
   documento es ese spec; sin su aprobación no se mergea.
3. **`TaskTypePolicy.DestinationStatus`** cambia el estado de destino de un movimiento de tarea: no es una prueba de arquitectura, pero es
   un cambio de regla del ledger de tareas y se muestra al owner al aprobar este spec (§5.1).

Pruebas de arquitectura que **se amplían sin cambiar sus aserciones:** `CompositionRootTests` (handlers nuevos registrados, `PUT
/settings` y las rutas IK nuevas con permiso con forma y política), `IncidentCatalogTests.EveryTypeHasAnEntry`, `TaskTypePolicyTests` (todos
los métodos con `Putaway`).

## 9. Entrega en cortes (TDD: RED antes que GREEN, con salida literal)

El RED de un fallo de compilación no levanta contenedores. Integración filtrada por nombre mientras se itera; el gate
(`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama.

**Corte 1: tipo, política, sugerencia, estado de destino (dominio y reclamo).**
- Unitarias: `TaskTypePolicyTests.EveryTaskTypeHasAPolicyEntry`, `PutawayDefaultsAreSpecified`;
  `WarehouseTaskPutawayTests.CreatePutawayIsReadySystemOwnedWithoutDestination`, `ALineWithSuggestionsHasTheFirstAsDestination`,
  `ZeroQuantityLineIsRejected`; `PutawayRankerTests.ConsolidatesSameProductAndLotFirst`, `ExcludesLocationsThatListOtherStorageClasses`,
  `PrefersEmptyClassListWhenTheProfileHasNoClass`, `LocationsThatDoNotFitGoLastButAreNotExcluded`, `HigherPriorityFirstThenPath`,
  `TakesAtMostThree`, `NoCandidatesIsEmptyNotAnError`, `BlockedOrCountingLocationsAreNeverSuggested`, `TheDockAndVirtualLocationsAreNeverSuggested`.
- Integración: `PutawayClaimTests.NextTaskSuggestsAtClaimTimeAndStoresIt`, `RenewingTheClaimKeepsTheSuggestion`, `ReclaimingAfterTheSweepRecalculates`,
  `SupervisorAssignedTaskIsSuggestedOnClaim`; `PutawayConfirmTests.ConfirmingASuggestedBinNeedsNoReason`, `ConfirmingTheSecondSuggestionNeedsNoReason`,
  `AnotherBinWithoutReasonIs422LocationMismatch`, `AnotherBinWithReasonRecordsTheOverrideReason`, `MovesReceivedAtTheDockToAvailableAtTheBin`,
  `ABlockedBinIsRejectedByTheLedger`, `PartialConfirmationRecalculatesTheSuggestion`, `ShortWithoutDestinationAndFoundQuantityIs422NotA500`,
  `AcceptingASyncConflictOnAPutawayLandsAvailable`.

**Corte 2: generación desde la recepción.**
- Unitarias: `PutawayLinesFromAllocationsTests.OnlyReceivedAllocationsGenerateLines`, `GroupsByVariantAndLot`, `QuarantineAndDamagedGenerateNothing`.
- Integración: `ReceiptConfirmPutawayTests.ConfirmGeneratesOneTaskPerVariantAndLotInTheSameTransaction`, `RepeatingTheConfirmKeyDoesNotGenerateAgain`,
  `AFailureSavingATaskRollsBackTheReceiptAndTheLedger`, `CompleteLotGeneratesTheTaskForTheCompletedQuantity`, `AcceptingALateCountGeneratesTheTask`,
  `AcceptingAnOverReceiptIntoStockGeneratesAnIncidentSourcedTask`, `ReturningToSupplierGeneratesNothing`, `TasksAreNumberedBeforeTheLedgerLocksBalances`
  (el orden de locks), `TheTaskIsOwnedByTheDocumentOwnerAndWarehouse`, `PutawayTasksSurviveTurningReceivingOff`.

**Corte 3: novedades `LocationFull` y `QtyMismatch`, y filtro de novedades desconocidas.**
- Unitarias: `IncidentCatalogTests.EveryTypeHasAnEntry` (ya existe, ahora con 13), `LocationFullAndQtyMismatchOnlyResolveWithAccept`,
  `DeclarableOnShortForPutawayIsQtyMismatch`, `KnownIncidentValuesCoverEveryType`.
- Integración: `LocationFullTests.ReportsTheFullBinCreatesTheIncidentAndTheCount`, `ReSuggestsExcludingEveryBinReportedFullForTheLine`,
  `LeavesNoSuggestionWhenNothingIsLeft`, `RejectsAMoveTask`, `RejectsAClosedLine`, `RejectsAVirtualOrForeignLocation`, `IsIdempotentByKey`,
  `LeaseLostSavesASyncConflictWithoutTheToken`, `ForeignTenantIs403`, `NoLedgerCallIsMade`; `QtyMismatchTests.ShortMovesWhatWasFoundToThePlannedBin`,
  `ShortWithZeroFoundOnlyReportsAndVerifiesTheDock`, `CountOfTheDockKeyProposesTheAdjustment`, `ShortMoveIsNotAllowedOnAPutawayTask`,
  `QtyMismatchIsNotAllowedOnAMoveTask`; `TaskForwardCompatibilityTests` y `IncidentForwardCompatibilityTests.AnUnknownTypeDoesNotBreakTheList`.

**Corte 4: encender la recepción, rescate, plantillas y documentos.**
- Unitarias: `WmsSettingsTests.EnableAndDisableBumpTheVersion`, `RepeatingTheSameValueDoesNotBumpTheVersion`.
- Integración: `WmsSettingsEndpointTests.GetWithoutRowIsOffAndVersionZero`, `PutZeroCreatesTheRow`, `PutWithAStaleVersionIs412`,
  `ConcurrentCreateResolvesTo412`, `TurningOffWithOpenDocumentsIs422`, `TurningOffWithOnlyClosedDocumentsWorks`,
  `NeedsWarehouseManage`, `ForeignTenantIs403`, `WritesAuditInTheSameTransaction`, `EnablingMakesPurchasesManualReceiveFail422`
  (`purchases.order.receive_by_wms`); `PutawayRescueTests.CreatesAPutawayTaskFromTheDockForTheLines`, `IsIdempotentByKey`,
  `NeedsTaskManage`, `ForeignWarehouseIs403`; `PutawayRealtimeTests.OneWarehouseNoticePerCommit` (sólo cuando `feature/wms-realtime-fcm`
  esté en `develop`); `EndToEndPutawayTests.ReceiveConfirmPutawayAndTheStockIsAvailable` (T3a más T4 de punta a punta: la clase
  completa corre una vez, al final del bloque).
- Documentos: `.claude/rules/wms.md` (orden de locks con `task-seq` en el poster, `DestinationStatus` en los tres sitios, la sugerencia
  vive en la línea, el filtro de novedades, que `Putaway` no depende de `receiving_enabled`), README del módulo. `docs/estado.md` lo
  actualiza quien mergea, en `develop`.

## 10. Contrato con la app (A3) y la consola

**App del operario (`qep-android`, tarjeta `[android]` que crea quien coordina al cerrar):**
- «Siguiente tarea» y `mine` devuelven tareas `Putaway` en el mismo `TaskDto`; la línea trae `stockStatus = Received`, el muelle como
  origen y `suggestedLocations` (1 a 3, o ninguna). Flujo T-3: escanear origen → producto (y lote) → cantidad → escanear destino.
- Escanear una sugerida: `confirm` sin motivo. Escanear otro bin: pedir el motivo de la lista corta (T-4) y mandarlo en `overrideReason`.
- «Ubicación llena»: `location-full` con el bin escaneado; la respuesta trae la tarea con las sugerencias nuevas. «La cantidad no
  coincide»: `short` con `incidentType = "QtyMismatch"` y lo encontrado.
- Sin sugerencias: avisar y dejar escanear cualquier bin con motivo.
- Un 409 `wms.task.lease_lost` o un 422 de negocio se tratan como en `Move` (spec del diseño general §10.3). La cola sin conexión conserva
  su clave IK por acción.
- Recepción (A2): sigue apagada por tenant hasta `PUT /settings/receiving`; la app lee `GET /settings` para mostrar u ocultar «Recibir».

**Consola web (`qep-frontend`, tarjeta `[frontend]` que crea quien coordina):** el filtro y la pestaña de tipo ganan `Putaway`; la ficha
de tarea muestra las sugerencias y `sourceType = Receipt` enlaza a la recepción; la bandeja de novedades muestra `LocationFull` y
`QtyMismatch`; una pantalla de ajustes del WMS con el interruptor de recepción (`GET`/`PUT /settings/receiving`, 412 y el 422 de documentos
abiertos con su conteo). Enums por nombre; un tipo desconocido se dibuja genérico.

## 11. Decisiones del owner

Cada una dice qué se recomienda y por qué. Hasta que conteste, el corte que dependa de la decisión no se implementa.

1. **D-1. Unidad logística entera: ¿se saca de T4?** Recomiendo **sí**, que pase a «T4b» detrás de T3b. El agregado `HandlingUnit` y las
   etiquetas no existen y el ledger rechaza hoy toda entrada con unidad; construir la unidad entera acá obligaría a hacer T3b dentro de
   T4. La alternativa es unir T3b y T4b en un solo corte más grande. Con la recomendación, T4 enciende la recepción para mercancía
   suelta, que es lo que T3a ya contaba.
2. **D-2. Una tarea por línea suelta (variante + lote), como dice el §6.4.** Recomiendo **sí**: varios operarios pueden vaciar el
   muelle en paralelo y cada tarea es «una cosa que cargar». La alternativa es una tarea por recepción confirmada (menos filas, una
   sola persona recorre todo).
3. **D-3. `QtyMismatch` con la semántica de `ShortMove`** (lo encontrado va al bin y el `Count` del muelle verifica la diferencia)
   en vez de la del §7.2 («lo que hay va a cuarentena»). Recomiendo **la mía**: no existe la ubicación `QUAR`, `short` ya tiene su
   regla y el conteo ciego es el mecanismo aprobado para ajustar (DA-18). La alternativa literal es mover lo encontrado a
   `(muelle, Quarantine)` (como hace T3a con lo de más), con una acción propia y un `Count` de la clave `Received`.
4. **D-4. Regla de sugerencia:** consolidar → clase de almacenamiento → que quepa → `putaway_priority` **descendente** → `path`, sólo
   `max_units` como capacidad (peso y volumen quedan para la fase 5 del diseño general, porque necesitan sumar el perfil de todo lo que
   hay en el bin), y la clase de almacenamiento **excluye** las ubicaciones que listan otras clases. Recomiendo **sí a todo**. Lo
   que el código no documenta es la dirección de `putaway_priority` (hoy sólo se valida `≥ 0`): propongo que el número más alto
   se prefiera.
5. **D-5. Sin candidatas, el reclamo no falla:** la línea queda sin sugerencias y el operario fuerza un bin con motivo. Recomiendo
   **sí**: bloquear la tarea dejaría stock atascado en el muelle por un error de configuración. La alternativa es un 422 al reclamar.
6. **D-6. Antes de encender, saber que la ubicación general queda negativa hasta T5.** Las ventas descuentan de ella (saldo negativo
   permitido por motivo) mientras el putaway deja el stock en otros bins. El total por variante y bodega no se descuadra. Recomiendo
   **aceptarlo y encender sabiéndolo**; si el owner lo prefiere, subir la `putaway_priority` de la general para que reciba primero
   (sin código nuevo). La alternativa es esperar a T5 para encender.
7. **D-7. Dar `wms.receipt.perform` a `warehouse_operator`.** Recomiendo **sí**: sin ello sólo `admin` recibe, y el que cuenta en el
   muelle es el operario. Implica modificar `CompositionRootTests` (el conjunto exacto de la plantilla y la lista de permisos sin
   plantilla) y, como las plantillas no pisan roles existentes, sólo llega a tenants nuevos. La alternativa es dejar el permiso sólo a
   `admin` y que cada tenant lo asigne.
8. **D-8. Ruta de rescate `POST /tasks/putaway`.** Recomiendo **sí**, es pequeña: si un supervisor cancela una tarea `Putaway`, el
   stock queda `Received` en el muelle sin tarea, y un `Move` manual conserva el estado (quedaría `Received` en el bin y nunca
   disponible). La alternativa es no ofrecerla y corregir con un ajuste de estado a mano.
9. **D-9. No publicar `wms.putaway.completed.v1` en T4.** Recomiendo **diferirlo**: no tiene consumidor, el outbox cuesta una escritura
   por cierre y se agrega con un `ITaskClosedHook` el día que alguien lo pida. La alternativa es publicarlo ya, cuando se cierre la
   última tarea de una recepción, como dice el §7.2.
10. **D-10. Cómo se enciende:** `PUT /settings/receiving` con `wms.warehouse.manage`, sin pedir más condiciones, y sin apagar con documentos
    abiertos (T3a §5.1); más `GET /settings` con `wms.document.read`. Recomiendo **sí**. Al encender, el «Recibir» manual de Compras
    se bloquea de inmediato para todo el tenant.
11. **D-11. `DamagedInHandling` y `Relocate` fuera de T4.** Recomiendo **sí**, no están en la tarjeta. Mientras tanto, un `Move` manual
    puede llevar lo dañado aceptado desde el muelle a otra ubicación conservando el estado `Damaged`. La alternativa es sumar esa
    novedad y la resolución en este mismo corte (más contrato).

## 12. Al criterio del constructor

Nombres de tablas e índices; forma exacta de los records y de `reason`; qué «hoja» exige `AllowsStorage` (no se agrega una regla de
tipo `Kind`: el campo ya decide); paginación de nada nuevo; métrica de generación; que `PutawayRanker` sea una clase estática y el
puerto del lector se llame distinto; el orden fino de `TaskTypePolicy.DestinationStatus` frente a un tipo futuro; el nombre del
hook (`ITaskClaimedHook`).

## 13. Lo que no pude verificar

- No corrí build ni pruebas (es un spec): todo lo dicho del código se leyó, no se ejecutó.
- No leí `IWarehouseTaskRepository` ni el SQL de `LockNextCandidateAsync` completos, ni `NextTask` entero; asumo, por el uso de
  `Claim`/`RenewClaim`, que las dos rutas que reclaman son `ClaimTaskHandler` y `NextTaskHandler`.
- No verifiqué los índices actuales de `stock_balances` ni de `incidents` para las dos consultas nuevas (§7).
- Del spec de tiempo real leí el §3, §4.1 y §4.2 (rama `feature/wms-realtime-fcm`); el resto no.
- No leí el frontend ni `qep-android`, ni el contenido de la tarjeta de Trello: el alcance salió del encargo y de `docs/estado.md`.
- La dirección de `putaway_priority` y la semántica de `reason` son propuestas mías.
