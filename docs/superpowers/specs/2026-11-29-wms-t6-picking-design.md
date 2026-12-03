# WMS T6: picking de dos pasos, ubicación `HANDLING` y recuperación

Fecha: 2026-11-29. Repo: `qep-backend`. Rama: `feature/wms-t6-picking` (desde `develop` `9b9b36765`). Estado: **borrador, pendiente de
aprobación del owner** (cambia contrato HTTP, el núcleo de `WarehouseTask` y reglas del motor; ver §11 y §13).

Fuentes: diseño del WMS `docs/superpowers/specs/2026-11-26-wms-tareas-y-operaciones-design.md` (§5, §6.1-§6.13, §7, §7.5, §8.2, §11, §13
DA-12, DA-13, DA-20 a DA-22, DA-32 a DA-36), T5 `docs/superpowers/specs/2026-11-28-wms-t5-pedidos-de-salida-design.md` (§5.3-§5.8, D-6, D-7,
D-10), las reglas `.claude/rules/wms.md` y el código de `develop` `9b9b36765`. Ante discrepancia gana el código.

## 1. Pedido literal

Descripción de la tarjeta, copiada tal cual:

> Corte T6: tipo `Pick` de dos pasos (tomar y dejar), ubicación `HANDLING` por bodega (rol nuevo + backfill), la reserva viaja con la
> mercancía, estado `NeedsRecovery` y faltantes.
> Fuentes: Spec `docs/superpowers/specs/2026-11-26-wms-tareas-y-operaciones-design.md` §7.5, DA-20 a DA-22.
> Riesgos de la revisión de T1 a resolver aquí:
> - Faltan `quantity_taken`, `NeedsRecovery`, que `Unclaim` y `Cancel` miren el stock en mano y que el barrido (`ExpireLease`) decida por
>   eso. Toca el núcleo de `WarehouseTask`.
> - DA-35: cancelar la única línea confirmada en parte deja la tarea `Cancelled` con stock ya movido. Para `Pick`, una línea con
>   `quantity_confirmed > 0` debería cerrar como faltante o `Done`, no `Cancelled`.
> - Ojo con el despacho parcial (T7): quien decida por el estado de la tarea ignoraría mercancía tomada.
> Caso de campo a cubrir (tablero «WMS Jarapets», tarjeta «Producto equivocado enviado desde picking»): empaque recibe un producto distinto
> al pedido; la línea se bloquea, nace una novedad ligada al pick y a su operario, y una sola tarea devuelve lo equivocado (pasando por
> control si hay duda) y trae lo correcto. Decidir en la spec si entra en T6 o T7.
> Desbloquea: T7 y A4 de la app.

Pendientes que T5 dejó para T6 (comentarios de la tarjeta T5): el `SyncConflict` aceptado a stock sobre una línea `Replenish` repite el
movimiento sin la reserva y el ledger lo rechaza con `wms.stock.reserved`; `HANDLING` es de T6 (D-6 de T5); la reserva viaja con la
mercancía (DA-21) y T5 ya hizo que el ledger escriba `stock_balances.reserved` con `CarriesReservation`/`ReservationShifts`.

## 2. Intención

Que un pedido de salida ya asignado (T5) se **recoja**: un operario toma del bin lo apartado y lo deja en la estación de empaque, con la
reserva viajando con la mercancía en cada paso, sin que la mercancía quede nunca «en ninguna parte» (principio 2 del diseño general) y sin
que una tarea abandonada con mercancía en la mano vuelva sola al pool. T6 deja los pedidos `Picked` en empaque para que T7 los empaque y
despache.

## 3. Metas, no-metas, anti-metas

**Metas**
- Tipo de tarea `Pick` de **dos pasos** (`take` y `deliver`), uno abierto por pedido de salida, generado por la asignación (§5.6).
- Ubicación física de sistema `HANDLING` por bodega (rol `Handling` nuevo), creada con la bodega y por backfill en las existentes (§5.2).
- `quantity_taken` en las líneas, «stock en mano» como dato del dominio, y `NeedsRecovery` en la máquina de estados (§5.3).
- Que `Unclaim`, `Hold`, `Unassign`, `Cancel`, `CancelLine` y el barrido (`ExpireLease`) decidan por el stock en mano (§5.3).
- DA-35 resuelto: una línea con algo confirmado nunca cierra `Cancelled` (§5.4, D-5).
- Faltante de picking (`ShortPick`) con `Count` del bin y reasignación automática de lo que falta (§5.8, D-4).
- Anulación del pedido con mercancía en la mano (§5.9) y los pendientes de T5 (`SyncConflict` sobre líneas con asignación, §5.10).
- Lo que T7 necesita para no decidir por el estado de la tarea: cantidades tomadas, en mano y entregadas por línea del pedido (§5.11).

**No-metas**
- `Pack`, `Stage`, despacho, cajas como `HandlingUnit`, `ORDER_CHANGED`, `PACK_SHORT`/`PACK_OVER`: T7.
- El caso de campo «producto equivocado enviado desde picking»: se recomienda T7 (D-12, §5.12).
- Novedades de picking distintas del faltante: `WrongItemInLocation`, `DamagedInHandling`, `ExpiredStock`, y la sustitución de lote
  («lote distinto al asignado» de §7.5): corte posterior (D-15).
- `Replenish` de dos pasos: sigue de un paso (D-13, confirma D-6 de T5).
- Olas, cluster y batch picking (DA-22 sigue: picking discreto).
- Devolver a almacenamiento lo que ya llegó a empaque de un pedido cancelado: T7 (§7.6 del diseño general, «el pedido se cancela en
  empaque»).

**Anti-metas**
- Stock en `HANDLING` sin una tarea abierta que responda por él.
- Una tarea con stock en mano que vuelve al pool, se retiene, se desasigna o se cancela.
- Que lo tomado o lo entregado cuente como disponible para otro pedido (DA-21).
- Una tarea `Cancelled` que movió stock (DA-35).
- Un pedido cuyo `Pick` queda `Blocked` para siempre porque una reposición se canceló.

## 4. Lo que existe hoy (verificado en `develop` `9b9b36765`)

| Qué | Dónde | Hecho |
| --- | --- | --- |
| Tipos de tarea | `Modules.Wms.Domain/Tasks/WarehouseTaskType.cs` | `Move`, `Count`, `Putaway`, `Replenish`. No hay `Pick`. |
| Estados de tarea | `WarehouseTaskStatus.cs`, `CK_tasks_status` en `WarehouseTaskModel.cs:34` | `Planned, Ready, Assigned, InProgress, Done, Cancelled, Blocked`. No hay `NeedsRecovery`. |
| Eventos | `TaskEventKind.cs` | Hasta `Blocked`/`Unblocked`. No hay `LineTaken` ni `NeedsRecovery`. La historia se ordena en memoria por `RecordedAt`, luego **ordinal** de `Kind`, luego id (`WarehouseTaskDtoComposer.cs:45`). |
| Línea | `WarehouseTaskLine.cs` | `QuantityPlanned`, `QuantityConfirmed`, `QuantityCounted`, `ReservationId`; `Remaining = Planned − Confirmed`. **No hay `quantity_taken`.** `FollowReservationRest` sólo para `Replenish`. |
| Lease y barrido | `WarehouseTask.ExpireLease`, `Workers/TaskLeaseSweeper.cs` | Vencido → `Ready` o `Assigned`, conserva reclamo y token, evento `LeaseExpired`. No mira líneas. |
| Soltar, retener, cancelar | `WarehouseTask.Unclaim`, `Hold`, `Unassign`, `Cancel`, `CancelLine` | Ninguno mira stock en mano. `CancelLine` de una línea confirmada en parte la deja `Cancelled`; si era la única, la tarea cierra `Cancelled` (DA-35 al pie de la letra, `CloseIfFinished`). |
| Política por tipo | `TaskTypePolicy.cs` | `DefaultPriority`, `LeaseDuration`, `AllowsDestinationOverride`, `MovementReasonOf`, `ConfirmsByCount`, `DestinationStatus`, `CanHaveDependents`. Ninguno sabe de dos pasos. `MovementReason.Pick` **ya existe**. |
| Permisos | `WmsPermissions.cs`, `TaskTypePermissions.cs` | Diecinueve constantes; no hay `wms.pick.perform` (lo nombra DA-15). La plantilla «Operario de bodega» lleva `document.read`, `receipt.perform`, `putaway.perform`, `count.perform` (`WarehouseRoleTemplatesTests.cs:43`). |
| Roles de ubicación | `LocationRole.cs`, `CK_locations_role` | Diez roles; no hay `Handling` ni `Packing`. `LocationCodes.IsVirtualRole` impide crear los virtuales por la API (`wms.location.role_not_allowed`). |
| Ubicaciones de sistema | `Warehouse.Create`, `EnsureGeneralLocation`, `RemoveLocation` | Nacen `SUPPLIER`, `CUSTOMER`, `ADJUSTMENT`, `TRANSIT` (virtuales) y `RECEIVING`/`REC-01`, cuyos ids viven en `warehouses.receiving_zone_id`/`receiving_dock_id` y se protegen **por identidad** (`wms.location.virtual_immutable`). `GENERAL` se crea por `EnsureGeneralLocation`, idempotente, con el primer código libre. |
| Asignación | `OutboundAllocator.cs` | Plan → numeración (`task-seq`) → bloqueo de saldos → revalidación → un `LedgerBatch` de `ReservationShift`. Crea `Replenish` (una tarea por línea del pedido). **No crea ningún `Pick`.** |
| Viaje de la reserva | `InventoryLedger.cs:444-541`, `LedgerReservationRules.cs` | Una entrada con `CarriesReservation` lleva la fila (sólo `Available → Available`, misma bodega, la fila abierta en el origen y con cantidad suficiente). Viaje parcial: la fila original viaja con lo movido y el resto queda como **otra** fila (`LedgerPosting.ReservationRests`). Una fila viaja una vez por lote; un lote admite varias entradas con filas distintas. |
| Cierre de reposición | `OutboundReplenishClosedHook.cs` | Primer gancho: suma lo confirmado a `allocated`, suelta lo que no llegó, restaura la demanda y re-asigna (segunda llamada al ledger en la transacción). |
| Dependencias | `UnblockDependentsHook.cs`, `TaskDependency`, `WarehouseTask.CreateBlocked` | Último gancho. Si la que cierra se canceló, el dependiente queda `Blocked` con «dependencia cancelada» y nadie lo saca. Hoy no hay dependiente real. |
| Cancelación del pedido | `OutboundCancellation.cs` | Cancela las tareas abiertas del pedido con `task.Cancel` (por el sistema y por `TaskClosedNotifier`), libera **todas** las asignaciones con ubicación (`ListOpenLocatedAsync`) y la demanda, y deja la fila del inventario básico `Released`. |
| `SyncConflict` aceptado | `ResolveIncident.cs:151` (`MoveIntoStockAsync`) | Repite el movimiento de la línea por `ActualQty`, sin `carriesReservation` y sin tocar la tarea. Sobre un `Replenish` choca con `wms.stock.reserved` (la asignación sigue en el bin de reserva). |
| Pedido de salida | `OutboundOrder.cs`, `OutboundEnums.cs` | Estados `Pending, Allocated, Short, Cancelled`; líneas con `requested`, `allocated`, `awaiting`. No hay `Picking`/`Picked` ni cantidad recogida. |
| Novedades | `IncidentType.cs`, `IncidentCatalog.cs` | No hay `ShortPick`. `DeclarableOnShort("Replenish")` = `ShortMove`, `LocationMismatch`. |
| Candidatos de asignación | `OutboundRepositories.cs:179-191` | Filtran por banderas (`allows_picking OR allows_storage`, físico, `Active`), **no por rol**. |

## 5. Diseño

### 5.1 Enfoques

| Enfoque | Qué cambia | Por qué sí o no |
| --- | --- | --- |
| **A (elegido): dos acciones nuevas (`take` por línea, `deliver` por tarea) sobre el mismo molde del operario** | Rutas nuevas; `confirm` sobre un `Pick` es `wms.task.invalid_transition`, igual que sobre un `Count` | `deliver` es «todo lo tomado» (§7.5 del diseño general), no una línea; el cuerpo de `confirm` exige destino por línea |
| B: reusar `confirm` para tomar (destino = `HANDLING`) y otra llamada a `confirm` para dejar | Sin rutas nuevas | Rechazado: `confirm` con destino `HANDLING` es una línea, la entrega es de la tarea; y el cliente tendría que conocer el id de `HANDLING` y su regla |
| C: consumir la reserva al tomar y marcar lo tomado con otro `StockStatus` | Sin viaje de reserva | Rechazado: contradice DA-21 y la capacidad que T5 ya construyó para esto (`CarriesReservation`) |

### 5.2 Ubicaciones `HANDLING` y `PACK`: roles nuevos y backfill

**Roles nuevos** (`LocationRole`, persistidos por nombre, `CK_locations_role` ampliado en la migración):

| Rol | Física | La crea | Banderas | Para qué |
| --- | --- | --- | --- | --- |
| `Handling` | Sí (`is_virtual = false`, cuenta en la existencia) | **Sólo el sistema**: con la bodega y por backfill. La API responde 422 `wms.location.role_not_allowed` al crearla o al poner ese rol en un `PUT` | `allows_storage = false`, `allows_picking = false`, `allows_negative = false` (no es `SUPPLIER`/`CUSTOMER`/`ADJUSTMENT`) | La mano o el carro del operario en tareas de dos pasos. Su contenido por tarea sale de las líneas (`taken − confirmed`) |
| `Packing` | Sí | El usuario (como cualquier bin). **D-1** decide si entra en T6 | El dominio **obliga** `allows_storage = false` y `allows_picking = false` (422 `wms.location.role_not_allowed` si vienen en `true`): lo entregado no debe ser candidato de asignación ni de putaway (los lectores filtran por banderas, no por rol) | Estación de empaque: destino de `deliver` |

**`HANDLING` por bodega, por identidad (precedente de `REC-01`, G-11).** Columna nueva `warehouses.handling_location_id uuid NULL` y
propiedad `Warehouse.HandlingLocationId`. `Warehouse.Create` crea la ubicación (kind `Bin` en la raíz, como `GENERAL`, por `Insert` y no
por `AddLocation`, para no pasar la validación del árbol) con el código `HANDLING`, o el primer libre `HANDLING-1`, `HANDLING-2`… si el
usuario ya usó ese código en la bodega. `Warehouse.EnsureHandlingLocation(now)` es idempotente (como `EnsureGeneralLocation`) y es lo que
usa la prueba de dominio del backfill. Protección: `UpdateLocation` y `RemoveLocation` responden 422 `wms.location.virtual_immutable` para
esa ubicación (comparando el id con `HandlingLocationId`, no el código), igual que la zona y el muelle de recepción. Índice único parcial
`IX_locations_handling` `(warehouse_id) WHERE role = 'Handling'`: una por bodega, también para el backfill concurrente.

**Backfill (migración `AddPicking`, SQL a mano en el `Up`):**

1. Por cada fila de `wms.warehouses` con `handling_location_id IS NULL` y sin ninguna ubicación `role = 'Handling'`, insertar en
   `wms.locations` una fila con `id = gen_random_uuid()`, `tenant_id` y `warehouse_id` de la bodega, `parent_id NULL`, `kind = 'Bin'`,
   `role = 'Handling'`, `is_virtual = false`, `allows_storage = false`, `allows_picking = false`, `status = 'Active'`, capacidad nula,
   `putaway_priority = 0`, clases de almacenamiento vacías, `version = 1`, `created_at = updated_at = now()`, el código `HANDLING` o el
   primero libre con sufijo (una CTE que prueba `HANDLING`, `HANDLING-1`… contra los códigos de esa bodega) y `path = <código de la
   bodega>/<código>`.
2. `UPDATE wms.warehouses SET handling_location_id = l.id FROM wms.locations l WHERE l.warehouse_id = warehouses.id AND l.role =
   'Handling' AND warehouses.handling_location_id IS NULL`.
3. **Idempotente:** volver a correr el `Up` (o un pod que la cree a la vez por `Warehouse.Create`) no duplica: el `NOT EXISTS` y el índice
   único lo impiden. Incluye bodegas inactivas (una bodega que se reactiva tiene que poder recoger).
4. Las columnas exactas de `wms.locations` (nombre de la de capacidad y la de clases) las toma el constructor del modelo EF: la regla
   `sql-entre-modulos` no aplica (es el mismo módulo), pero una columna mal nombrada compila y rompe la migración, así que la prueba
   `HandlingBackfillCreatesOneLocationPerWarehouseAndIsIdempotent` corre el SQL dos veces contra el esquema migrado.

**Dónde no puede aparecer `HANDLING`** (todo 422 `wms.task.location_invalid` salvo lo dicho): origen o destino de un `Move`
(`CreateMoveTaskHandler`; hoy pasaría porque es física), destino de `confirm` con motivo (ya lo frena `AllowsStorage = false`), origen de un
`Putaway` de rescate, destino de `deliver`. Sí aparece en la existencia (`stock_balances`, vistas) y en el árbol de ubicaciones de la
consola (rol `Handling`, sin acciones). Un ajuste propuesto sobre `HANDLING` queda como hoy (no lo frena T6; ver riesgos §14).

### 5.3 Núcleo de `WarehouseTask`: dos pasos, stock en mano y `NeedsRecovery`

**Política por tipo** (`TaskTypePolicy`, una prueba recorre todos los métodos con `Pick`):

| Método | `Pick` |
| --- | --- |
| `DefaultPriority` | 7 (DA-10) |
| `LeaseDuration` | 15 min |
| `AllowsDestinationOverride` | `false` (el destino se escoge al entregar, entre estaciones de empaque: no es un «override») |
| `MovementReasonOf` | `MovementReason.Pick` (ya existe; la columna guarda el nombre) |
| `ConfirmsByCount` | `false` |
| `DestinationStatus` | `Available` (la asignación sólo viaja `Available → Available`) |
| `CanHaveDependents` | `false` en T6 (su dependiente real, el `Pack`, llega en T7 y lo cambia ahí) |
| **`IsTwoStep` (nuevo)** | `true`; `false` para los demás. Es lo único que mira el dominio para las reglas de stock en mano |

`TaskTypePermissions.For(Pick) = wms.pick.perform` (permiso nuevo, D-10).

**Línea.** Columna `task_lines.quantity_taken numeric(18,6) NOT NULL DEFAULT 0` y `WarehouseTaskLine.QuantityTaken`. En un tipo de dos pasos:
`QuantityTaken` es lo que salió del bin hacia `HANDLING` y `QuantityConfirmed` lo que salió de `HANDLING` hacia el destino.
- `InHand = QuantityTaken − QuantityConfirmed` (sin columna).
- `Remaining` de un tipo de dos pasos es `QuantityPlanned − QuantityTaken` (lo que falta tomar); en uno de un paso no cambia. El DTO lo lleva
  en `quantityRemaining` como hoy.
- `CK_task_lines_taken`: `quantity_taken >= 0 AND quantity_taken <= quantity_planned AND (quantity_taken = 0 OR quantity_taken >=
  quantity_confirmed)`. Una línea de un paso tiene `taken = 0` siempre (el `DEFAULT` cubre a los pods viejos que no escriben la columna).
- `Status` de la línea describe **el paso de tomar**: `Done` cuando `taken = planned`, `Short` cuando se declaró faltante, `Cancelled` sin
  nada tomado. La entrega es de la tarea, no cambia el estado de la línea. No hay estado de línea nuevo (evita tocar `KnownTaskValues` de
  líneas y el `CHECK`).
- `FollowReservationRest` deja de ser exclusivo de `Replenish`: vale para cualquier línea con `ReservationId` (`Pick` incluido).

**Tarea.** `WarehouseTask.HasStockInHand => Lines.Any(l => l.InHand > 0)`. **Invariante: una tarea con stock en mano sólo está
`InProgress`, `NeedsRecovery` o `Assigned`** (esta última sólo tras una reasignación). Lo vigilan:

| Acción | Con stock en mano |
| --- | --- |
| `Unclaim` | 422 `wms.task.stock_in_hand` (nuevo), extensión `{ quantityInHand }`. «Con stock en mano no se puede soltar» (§6.7) |
| `Hold`, `Unassign` | 422 `wms.task.stock_in_hand` (dejarían una tarea con mercancía fuera de la mano de alguien) |
| `Cancel` (supervisor) | 422 `wms.task.stock_in_hand` (§6.3: «con stock en mano no se cancela: primero se recupera») |
| `CancelLine` | 422 `wms.task.stock_in_hand` si **esa línea** tiene `InHand > 0`; las demás se cancelan como siempre |
| `Assign` (reasignar) | Permitido: es la recuperación. Pide motivo (como desde `InProgress`) |
| `ExpireLease` (barrido) | → `NeedsRecovery` (abajo) |

**Cierre.** `CloseIfFinished` agrega una condición: sin líneas abiertas **y sin stock en mano**. Un `Pick` con todas sus líneas tomadas
queda `InProgress` hasta entregar; la entrega que deja `InHand = 0` en todas cierra la tarea (`Done` si alguna línea `Done` o `Short`, con
la regla de DA-35 de §5.4).

**`NeedsRecovery`.** Valor nuevo de `WarehouseTaskStatus` y de `CK_tasks_status`; evento nuevo `TaskEventKind.NeedsRecovery` (al final del
enum, después de `Unblocked`).
- `ExpireLease(now)`: si `HasStockInHand`, pasa a `NeedsRecovery` (también si tenía asignado), conserva `claimed_by_member_id` y
  `lease_token` (regla del barrido), anula `lease_expires_at`, sube versión y deja el evento `NeedsRecovery` (sin `LeaseExpired`). Sin stock
  en mano, igual que hoy. `released_at` se conserva (`CK_tasks_released` no lo exige, pero el envejecimiento sigue contando).
- **No está en el pool**: `IX_tasks_pool` y `LockNextCandidateAsync` ya filtran `Ready`/`Assigned`.
- **Salidas** (D-6): (a) `Assign` del supervisor → `Assigned` (con motivo; a otra persona borra el reclamo, a la misma lo conserva y con él
  el token, DA-34); (b) **la misma persona que la tenía** la retoma: `claim` por id, `next` (antes de buscar candidata, como hoy con la
  `InProgress`) o una confirmación tardía con su token (`CheckLease` devuelve `Resumable` para `NeedsRecovery` con el mismo miembro y token).
  Con DA-32 (la persona ya tiene otra en curso) la acción se aplica y la tarea se queda `NeedsRecovery`.
- `AllowedActions` de `NeedsRecovery`: `Assign`, `ChangePriority` y `CancelLine` (sólo si hay una línea abierta sin nada en mano).
  `EnsureOpen` la incluye (no es terminal).
- `WarehouseTaskAllowedActionsTests` amarra cada acción con la transición real, como hoy.

**Otras reglas que la nombran:** `CatalogVariantUsageChecker` cuenta `NeedsRecovery` como abierta (regla `sql-entre-modulos`, SQL por
nombre en `Bootstrapper/CatalogVariantUsageChecker.cs:110`); `CountOpenByTypeAsync` la cuenta (no es terminal); `WmsTaskNoticePlanner` decide
su aviso (§5.13); `TaskBoardDto` la lista (§6.4).

### 5.4 DA-35: una línea con algo hecho nunca cierra `Cancelled` (D-5)

Regla propuesta, en `WarehouseTaskLine.Cancel` y en `WarehouseTask.Cancel`/`CancelLine`: **una línea abierta que se cancela con
`QuantityConfirmed > 0` (un paso) o `QuantityTaken > 0` (dos pasos, sin nada en mano) cierra `Short`**, con `cancel_reason` y el evento
`LineCancelled` de hoy (sin novedad ni `Count`: el supervisor no declaró un faltante, decidió no seguir). `CloseIfFinished` ya cierra `Done`
si alguna línea es `Done` o `Short`, así que cancelar la única línea hecha en parte deja la tarea `Done`, y `Cancel` de una tarea con algo
hecho también la deja `Done` con el evento `Cancelled` en la historia del motivo. **Una tarea `Cancelled` nunca movió stock.**

D-5 decide el alcance: `Pick` sólo (lo que pide la tarjeta) o todos los tipos (recomendado: `Move`, `Putaway` y `Replenish` mienten igual;
`OutboundReplenishClosedHook` suma `QuantityConfirmed` sin mirar el estado de la línea, así que no cambia lo que hace).

### 5.5 Acciones del operario sobre un `Pick`

Todas pasan por `OperatorLineRunner` (o su variante de tarea para `deliver`, §5.5.3) y por `TaskClosedNotifier`: mismo molde (clave IK →
membresía → transacción → `task-member` → candado del documento → fila de la tarea → carga → permiso del tipo → lease → DA-32 → acción →
cierre → componer → recibo → guardar).

**5.5.1 Tomar (`take`, por línea).** Valida: tipo de dos pasos (si no, `wms.task.invalid_transition`); `fromLocationId` = el de la línea
(`wms.task.location_mismatch`); lote igual al de la línea si lo fija (`wms.task.lot_mismatch`; una línea de `Pick` lo fija cuando la
asignación lo tiene); `0 < quantity ≤ Remaining` (`wms.task.quantity_exceeds_remaining`); ventana y piso de `occurredAt` como `confirm`.
Dominio `WarehouseTask.TakeLine(...)`: `taken += q`, `Done` si `taken = planned`, evento `LineTaken` (nuevo) con miembro, celular,
cantidad y `occurredAt`. Ledger, **una** llamada: `(owner, bin, variante, lote, Available) → (owner, HANDLING, variante, lote,
Available)`, motivo `Pick`, documento `("Task", taskId, lineId)`, `carriesReservation = line.ReservationId`. Viaje parcial: la línea sigue
al resto (`FollowReservationRest`). Lo tomado no cierra la tarea (siempre queda en mano).

**5.5.2 Faltante (`short`, la ruta de T2).** Para un `Pick`: `quantityFound` va a `HANDLING` (se toma), no al destino; la línea queda
`Short`; tipos declarables `ShortPick` (nuevo) y `LocationMismatch` (`IncidentCatalog.DeclarableOnShort("Pick")`). La novedad y el `Count`
del bin nacen en la misma transacción, como hoy (`TaskIncidentRecorder.ReportFromLineAsync`). Lo que no se encontró se **suelta** y se
re-asigna (§5.8). `quantityFound = 0` no llama al ledger para tomar, pero sí para soltar y re-asignar.

**5.5.3 Entregar (`deliver`, por tarea).** Valida: tipo de dos pasos; `HasStockInHand` (si no, 422 `wms.task.nothing_in_hand`, nuevo);
`toLocationId` válido según `deliveryKind` (§5.9): `Packing` → ubicación de la bodega, física, `Active`, rol `Packing`; `Storage` → física,
de la bodega, `Active`, `allows_storage`, distinta de `HANDLING`; si no, 422 `wms.task.location_invalid`. Dominio
`WarehouseTask.Deliver(...)`: por cada línea con `InHand > 0`, `confirmed += InHand` y un evento `LineConfirmed` con la cantidad y
`detail = "deliver"`; después `CloseIfFinished`. Ledger, **una** llamada con **una entrada por fila de asignación en mano** (§5.7): `(owner,
HANDLING, variante, lote, Available) → (owner, PACK, variante, lote, Available)`, `carriesReservation` de cada fila (un lote admite varias
filas distintas: verificado en `LedgerBatch`). En `Storage` (pedido cancelado) las entradas no llevan reserva (ya se liberó). Tope: 500
entradas por lote (`LedgerBatch.MaxEntries`); un `Pick` tiene a lo sumo 100 líneas y cada una deja pocas filas en mano, así que no se
alcanza (la prueba `DeliverWithManyPartialTakesFitsOneBatch` lo fija).

Tras la llamada al ledger, el handler actualiza el pedido de salida (`OutboundOrder.ApplyPicked`, §5.11) bajo el candado del documento que
ya tomó el molde.

**5.5.4 `confirm` y `count` sobre un `Pick`:** `wms.task.invalid_transition`, como `confirm` sobre un `Count`.

**5.5.5 Recuperar.** Quien recibe una tarea con stock en mano (reasignada o retomada) la reclama como cualquier otra; el `TaskDto` le muestra
lo que hay en `HANDLING` a nombre de la tarea (`quantityInHand` por línea y en total) y la app empieza por entregarlo (regla de la app, no
del servidor: el servidor deja tomar y entregar en cualquier orden).

### 5.6 Generación del `Pick`: uno abierto por pedido, sincronizado con las asignaciones (D-2, D-3)

**Una sola autoridad: `OutboundPickPlanner`** (Application, nombre al criterio del constructor). Corre bajo el candado
`inventory-document:Order:{orderId:N}`, dentro de la transacción del hecho, en cuatro sitios: al final de una pasada de asignación
(`OutboundAllocator`, también la de la liberación automática), en `OutboundReplenishClosedHook`, en el faltante de un `Pick` (§5.8) y en el
gancho nuevo `OutboundPickClosedHook`. Hace siempre lo mismo:

1. **Lo descubierto** = las asignaciones `Open` del pedido (`IOutboundReservations`, rastreador incluido) en ubicaciones con `allows_picking`
   (ni `HANDLING`, ni `PACK`, ni reserva) cuyo id no figura como `reservation_id` de una línea abierta de un `Pick` abierto del pedido.
2. Si hay descubierto: con un `Pick` abierto (cualquier estado no terminal, también `InProgress` o `NeedsRecovery`: §7.5 del diseño general,
   «agrega la línea a la misma tarea»), le **agrega** una línea por asignación (`WarehouseTask.AddPickLines`, nuevo: posiciones a
   continuación, ordenadas por `path` de la ubicación, versión + 1, sin evento nuevo, como `location-full`). Sin `Pick` abierto, crea uno
   (`WarehouseTask.CreatePick`, nuevo): `source_type = OutboundOrder`, `source_id` = pedido de salida, `created_by = Guid.Empty`, `due_at` del
   pedido de salida (D-14 de T5), líneas por `path` (serpentina, DA-22), sin destino (`to_location_id` nulo), `stock_status = Available`, lote
   y `reservation_id` de la asignación.
3. **Tope de 100 líneas** (`WarehouseTask.MaxLines`): lo que no cabe se queda descubierto y lo toma el siguiente `Pick`, que crea el gancho
   de cierre cuando éste termina (D-3). Nunca hay dos `Pick` abiertos del mismo pedido: índice único parcial nuevo
   `IX_tasks_open_pick (tenant_id, source_id) WHERE type = 'Pick' AND status NOT IN ('Done','Cancelled')`.
4. **Espera de reposición sin filas de dependencia** (D-2): un `Pick` `Planned`/`Ready` del pedido pasa a `Blocked(WaitingReplenishment)`
   mientras el pedido tenga un `Replenish` abierto, y vuelve a `Ready` (`Unblock`) cuando ya no hay ninguno. Uno `Assigned`, `InProgress` o
   `NeedsRecovery` no se bloquea (el operario ya está en camino: lo que llegue después se agrega como línea o va al siguiente `Pick`). Un
   pedido cuyo stock entero espera reposición no tiene `Pick` todavía (no hay línea que darle; `EnsureLineCount` exige 1..100): nace cuando
   la primera reposición llega al picking.
5. **Numeración antes que los saldos** (§6.6 de T5). En la pasada de asignación, `OutboundAllocator` pide en el **mismo**
   `NextNumbersAsync` un número más si el plan tiene algo `Pickable` y el pedido no tiene `Pick` abierto (se consulta antes de bloquear
   saldos). En los ganchos y en el faltante, quien llama ya tomó `LockNumberingAsync` antes de su llamada al ledger: la regla de
   `OperatorLineRunner.LockNumberingBeforeLedgerAsync` pasa de «sólo `Replenish`» a «`Replenish` y `Pick`».

`UnblockDependentsHook` no cambia: un `Pick` no tiene filas en `task_dependencies`, así que nunca lo ve. El mecanismo de T5d queda para el
`Pack` de T7 (`WaitingPicks`).

### 5.7 Reservas y ledger: el viaje bin → mano → empaque

- **Sin cambios en el ledger.** `CarriesReservation`, `ReservationRests` y el guard `on_hand + delta >= reserved + reservedDelta` ya son los
  de T5 (D-11). T6 los usa en dos movimientos nuevos.
- **Qué filas hay en mano.** La fila viaja con su id; un viaje parcial deja el resto en el bin con otro id y la línea lo sigue. Por eso una
  línea tomada en varias veces deja **varias filas** en `HANDLING`. `deliver` las encuentra por `IOutboundReservations`: abiertas, del
  pedido (`demand_type = 'Order'`, `demand_id`), con `location_id = HandlingLocationId` de la bodega. Basta porque hay un solo `Pick`
  abierto por pedido (§5.6): todo lo del pedido en `HANDLING` es de ese `Pick`. Por línea del pedido, lo en mano de las filas tiene que
  cuadrar con `Σ InHand` de las líneas del `Pick` de esa línea del pedido; si no, es un defecto (`InvalidOperationException`) y la prueba
  `InHandRowsMatchTheLinesAfterPartialTakes` lo amarra.
- **Invariante del pedido** (extiende la de T5): `reservado = asignado (en bins de picking y de reserva) + en mano + entregado + demanda
  restante = pedido`. Nada de lo tomado ni de lo entregado vuelve a contar como disponible (DA-21).
- **Soltar** lo que una línea no tomó (faltante, línea o tarea cancelada): `ReservationShift` negativo sobre la clave del bin con la fila
  del resto, `Reservation.Close` y `IDemandReservations.RestoreAsync` de esa cantidad (como `OutboundReplenishClosedHook`), en el mismo lote
  del ledger que la acción cuando la acción tiene una llamada, o en la del alocador cuando re-asigna (§5.8).

### 5.8 Faltante en el bin: `ShortPick`, `Count` y reasignación (D-4)

Tabla de §7.5 del diseño general, fila «Faltante en la ubicación»: (1) el sistema busca otra clave asignable y agrega la línea a la misma
tarea; (2) si no hay, la línea del pedido queda `Short` y el pedido `Short`; siempre `Count` del bin; la diferencia no se ajusta en el piso
(DA-18).

Orden dentro del `short` de un `Pick` (todo en una transacción):
1. Lock del operario → documento → tarea (molde). `ShortLine` del dominio (dos pasos: `taken += quantityFound`, línea `Short`).
2. Novedad `ShortPick` y su `Count` del bin (`count-key` → `Count` abierto → `incident-seq` → `task-seq`), como hoy.
3. `LockNumberingAsync` (ya lo tiene si el paso 2 numeró).
4. **Primera llamada al ledger** (sólo con `quantityFound > 0`): tomar lo encontrado, `bin → HANDLING`, con la fila; el resto queda como
   otra fila en el bin.
5. `OutboundAllocator.AllocateAsync(order, actor, ct, releases)` con `releases` = el resto en el bin. Es exactamente lo que hace hoy
   `OutboundReplenishClosedHook`: **segunda llamada al ledger**, con lo soltado como `ReservationShift` negativo en el mismo lote que la
   asignación nueva; las claves soltadas entran al bloqueo previo del plan; el bin del faltante no se vuelve a pedir para esa variante
   (`skipped`). La re-asignación se audita `wms.outbound.allocated` (actor humano).
6. `OutboundPickPlanner` agrega al mismo `Pick` las asignaciones nuevas en picking. Lo que salga de reserva crea un `Replenish`; el `Pick` en
   curso no se bloquea y lo repuesto irá como línea nueva si el `Pick` sigue abierto, o al siguiente.

La regla de `.claude/rules/wms.md` «Un cierre que re-planifica llama al ledger una segunda vez, y es el único caso» pasa a «… cerrar un
`Replenish` y el faltante de un `Pick` son los dos casos». Cambio de regla del motor (§11).

### 5.9 Cancelaciones con mercancía en la mano (D-8, D-16)

- **El supervisor cancela un `Pick` o una línea:** sin stock en mano. Lo no tomado de cada línea cancelada se **suelta** (§5.7) y la línea
  del pedido baja `allocated` (vuelve a demanda y la línea queda `Short`). **No re-asigna** (D-16): el supervisor que cancela decidió no
  recoger eso; volver a asignarlo en la misma transacción haría imposible cancelar. «Asignar» (`allocate`) lo reintenta (D-10 de T5).
- **El pedido se cancela (supervisor o evento) con un `Pick` abierto** (`OutboundCancellation.CancelOpenTasksAsync`):
  - sin stock en mano: `task.Cancel` como hoy (con la regla de §5.4);
  - **con stock en mano** (D-8): `WarehouseTask.StopTaking(reason, now)` (nuevo): las líneas abiertas sin nada tomado → `Cancelled`, las que
    tomaron algo → `Short` (no admiten más tomas); la tarea **sigue abierta** y en su estado (`InProgress`, `NeedsRecovery`, `Assigned`),
    con un evento `LineCancelled` por línea. `OutboundCancellation` libera como hoy todas las asignaciones del pedido, también las que están
    en `HANDLING` y en `PACK`. Desde ahí el `Pick` se entrega a **almacenamiento**: `deliveryKind = Storage` (lo calcula Application leyendo
    el estado del pedido; sin columna), el operario escanea un bin con `allows_storage` y la entrega no lleva reserva. Al quedar sin nada en
    mano cierra `Done`.
  - Esto reemplaza el «`Move` de devolución que el mismo operario recibe al terminar» de §7.5: el mismo operario, la misma tarea y la misma
    recuperación si la abandona, sin una tarea de un paso que deje stock en `HANDLING` sin dueño.
  - Lo que ya estaba en `PACK` queda libre (no reservado) en la estación: devolverlo es de T7 (§7.6, «el pedido se cancela en empaque»).

### 5.10 `SyncConflict` sobre líneas con asignación (pendiente de T5) (D-9)

- **`Replenish`:** `AcceptIntoStock` sólo cuando la tarea ya es terminal (`Done` o `Cancelled`). Entonces lo que la línea no confirmó ya se
  soltó (el gancho del pedido), el movimiento sin reserva es correcto y el ledger sólo lo frena si invade la asignación de **otro** pedido
  (`wms.stock.reserved`, que es el freno funcionando). Con la tarea abierta, 422 `wms.incident.resolution_not_allowed` con el mensaje
  «La tarea sigue abierta: cancela la línea o espera a que cierre, y vuelve a resolver.» `IncidentResolutionRules.CanAcceptIntoStock` recibe
  el estado de la tarea en `AcceptIntoStockFacts`. Así se evita tocar la tarea desde la resolución (DA-48) y que el siguiente `confirm`
  intente llevar una fila que ya viajó.
- **`Pick`:** sólo `Reject`. Aceptar una toma o una entrega rechazada movería stock a `HANDLING` o a `PACK` sin línea que responda por él.
  La mercancía que el operario tiene físicamente la reporta el `Count` del bin (lo genera el faltante o el conteo cíclico) y la devuelve a
  mano el supervisor. `IncidentCatalog` no cambia (`SyncConflict` sigue con `AcceptIntoStock`); la regla vive en `CanAcceptIntoStock`.

### 5.11 El pedido de salida durante el picking (D-11)

- **Columna** `outbound_order_lines.quantity_picked numeric(18,6) NOT NULL DEFAULT 0`: lo entregado en empaque (sólo `deliver` a `Packing`
  la sube, por `OutboundOrder.ApplyPicked(lineId, qty)`).
- **Estados nuevos** `Picking` y `Picked` (`OutboundOrderStatus`, `CK_outbound_orders_status` ampliado). `Recompute`: alguna línea activa
  `Short` → `Short`; todas las activas con `picked = requested` → `Picked`; alguna con `picked > 0`, o algún `Pick` del pedido con algo tomado
  (Application lo informa al recalcular) → `Picking`; si no, lo de T5. `AllowedActions`: `Picking` → `Cancel`; `Picked` → `Cancel`.
- **Lo que T7 debe mirar** (riesgo de la tarjeta): el estado de la tarea no dice qué hay en la mano. T6 expone por línea del pedido
  `quantityTaken`, `quantityInHand` y `quantityPicked` (calculadas en el servidor con las líneas del `Pick` y la columna), y la regla nueva de
  `wms.md` dice: **una decisión sobre un pedido (despacho parcial, empaque, cancelación) se toma por cantidades, nunca por el estado de su
  `Pick`**. `OutboundAllocationDto.kind` suma `InHand` (fila en `HANDLING`) y `Picked` (fila en `PACK`).

### 5.12 Caso de campo «producto equivocado enviado desde picking» (D-12)

**Recomendación: T7, con su propio spec.** Se detecta en el empaque (la verificación por escaneo de §7.6 es de T7), bloquea una línea del
pedido en empaque (`PACK_OVER` + `PACK_SHORT`, «cuenta como error del pick original»), y pide una tarea nueva que en un recorrido devuelve lo
equivocado (a `Quarantine` si hay duda: «pasando por control») y trae lo correcto: es un tipo de tarea nuevo de dos destinos que no existe en
el diseño. Nada de eso se puede probar sin `Pack`.

Lo que T6 deja listo para que T7 lo ligue «al pick y a su operario»: cada toma deja `LineTaken` con miembro, celular, lote y hora del escaneo,
y el movimiento del ledger lleva el documento `("Task", pickId, lineId)` y el actor; la línea del `Pick` sabe de qué bin y lote salió. T7
encuentra el pick y el operario por el `PACK` y la variante sin columna nueva.

### 5.13 Tiempo real, auditoría y eventos

- **Avisos:** todo cambio de tarea guarda por `IWmsUnitOfWork`, así que avisa solo. `WmsTaskNoticePlanner` decide `NeedsRecovery`
  (propuesta): en vivo al tópico de la bodega (el tablero cambia) y a quien tenía el reclamo (`wmsTaskChanged`); sin campana. El `Pick`
  nuevo y su paso `Blocked ↔ Ready` siguen la tabla de hoy. Antes de tocar el planner, `WmsTaskNoticePlannerTests`.
- **Auditoría atómica (`IWmsAuditRecorder`):** sólo lo del supervisor, como hoy (asignar una `NeedsRecovery` es `wms.task.assigned`). La
  re-asignación del faltante es `wms.outbound.allocated` (actor de la petición). Lo del operario queda en `task_events` y en el ledger
  (DA-27).
- **Outbox/integración:** T6 no publica eventos de integración (`wms.outbound.packed.v1` es de T7).
- **Eventos de tarea nuevos:** `LineTaken`, `NeedsRecovery`, al final de `TaskEventKind` (el desempate de la historia es por ordinal, así que
  van detrás; en una misma transacción nunca conviven con `Completed`). Un pod viejo que lea la historia de una tarea con estos valores
  lanzaría al materializar: es el mismo riesgo de despliegue que T5 aceptó con `Blocked`/`Unblocked` (§12).

## 6. Contrato HTTP (todo bajo `/api/v1/tenants/{tenantId:guid}/wms`; **propuesta** hasta que el owner apruebe)

Convenciones: enums por nombre, cantidades en unidad base, 403 nunca 404 por tenant ajeno, `Idempotency-Key` en las acciones del operario
(IK), FluentValidation en cada cuerpo (422 `validation.failed` con `errors`), versión en el cuerpo en las del supervisor.

### 6.1 Rutas nuevas (operario; la ruta exige `wms.document.read` y el handler el permiso del tipo, `wms.pick.perform`)

```
POST /tasks/{id:guid}/lines/{lineId:guid}/take   IK
     { leaseToken, fromLocationId, lotId?, quantity, occurredAt, deviceId }            → 200 TaskDto
POST /tasks/{id:guid}/deliver                    IK
     { leaseToken, toLocationId, occurredAt, deviceId }                                  → 200 TaskDto
```

Validadores: `deviceId` (`MustBeADeviceId`), `quantity > 0` (y ≤ 10^12 como `short`), `occurredAt` obligatorio. La ventana y el piso de
`occurredAt` los aplican la tarea y el ledger, como en `confirm`.

### 6.2 Rutas existentes que cambian de comportamiento (sin cambiar la ruta)

| Ruta | Cambio |
| --- | --- |
| `POST /tasks/{id}/lines/{lineId}/short` | En un `Pick`, lo encontrado va a `HANDLING`; tipos `ShortPick`, `LocationMismatch`; suelta y re-asigna lo que falta (§5.8) |
| `POST /tasks/{id}/lines/{lineId}/confirm`, `…/count` | Sobre un `Pick`: 422 `wms.task.invalid_transition` |
| `POST /tasks/{id}/unclaim`, `hold`, `unassign`, `cancel`, `lines/{lineId}/cancel` | 422 `wms.task.stock_in_hand` con stock en mano (§5.3); `cancel`/`lines/…/cancel` con algo hecho cierran la línea `Short` (§5.4) |
| `POST /tasks/{id}/assign` | Admite `NeedsRecovery` (motivo obligatorio, como desde `InProgress`) |
| `POST /tasks/{id}/claim`, `POST /tasks/next` | Quien tenía el reclamo retoma su `NeedsRecovery` (D-6); `next` la devuelve antes de buscar candidata |
| `POST /locations` y `PUT /locations/{id}` | Rol `Handling`: 422 `wms.location.role_not_allowed`; rol `Packing` con `allowsStorage`/`allowsPicking` en `true`: 422 `wms.location.role_not_allowed` (D-1) |
| `PUT`/`DELETE` de la ubicación `HANDLING` | 422 `wms.location.virtual_immutable` |
| `POST /tasks` (crear `Move`) | `HANDLING` como origen o destino: 422 `wms.task.location_invalid` |
| `POST /incidents/{id}/resolve` | `AcceptIntoStock` de un `SyncConflict` de `Replenish` con la tarea abierta, o de un `Pick`: 422 `wms.incident.resolution_not_allowed` (§5.10) |
| `POST /outbound-orders`, `allocate`, el consumidor | Crean o completan el `Pick` (§5.6) |

### 6.3 DTOs (campos nuevos al final de los records, con valor por defecto)

```
TaskLineDto        { ...hoy, quantityTaken, quantityInHand }        // quantityRemaining en un Pick = planned − taken
TaskSummaryDto     { ...hoy, quantityInHand }                       // total de la tarea: la lista y el tablero marcan lo que está en la mano
TaskDto            { ...hoy, quantityInHand,
                     deliveryKind: "Packing" | "Storage" | null }   // null fuera de un Pick. Storage: el pedido se canceló y se entrega a un bin
TaskBoardDto       { ...hoy, recovery: [{ taskId, taskNumber, type, memberId, name, quantityInHand, since }] }
                                                                     // completa, sin paginar, en orden de since: las NeedsRecovery
OutboundOrderSummaryDto { ...hoy, quantityPicked, quantityInHand }
OutboundOrderDto.lines[] { ...hoy, quantityTaken, quantityInHand, quantityPicked,
                           allocations[].kind: "Pickable" | "Reserve" | "InHand" | "Picked" }
LocationDto.role         // admite "Handling" y "Packing"
```

- **BFF.** `quantityInHand`, `deliveryKind` y `recovery` los calcula el servidor: la pantalla no sabe qué es dos pasos, ni qué ubicación
  es `HANDLING`, ni el estado del pedido detrás de la tarea. `recovery` viaja completa porque una `NeedsRecovery` sin nadie que la atienda
  es el riesgo de §15 del diseño general; el DTO lo dice en su comentario. `byStatus` ya viaja completo: suma la fila `NeedsRecovery`.
- `byType` suma `Pick`, también en cero.

### 6.4 Códigos de error nuevos

| Código | HTTP | Cuándo |
| --- | --- | --- |
| `wms.task.stock_in_hand` | 422 | Soltar, retener, desasignar o cancelar una tarea (o la línea) con stock en `HANDLING`; extensión `{ quantityInHand }` |
| `wms.task.nothing_in_hand` | 422 | `deliver` sin nada tomado y sin entregar |

Reusados: `wms.task.invalid_transition`, `wms.task.location_invalid`, `wms.task.location_mismatch`, `wms.task.lot_mismatch`,
`wms.task.quantity_exceeds_remaining`, `wms.task.lease_lost`, `wms.location.role_not_allowed`, `wms.location.virtual_immutable`,
`wms.incident.resolution_not_allowed`, y los del ledger tal cual (`wms.stock.insufficient`, `wms.stock.reserved`,
`wms.reservation.changed`, `wms.movement.occurred_at_out_of_range`, `wms.location.blocked`, `wms.location.counting`).

### 6.5 Permiso nuevo

`wms.pick.perform` — «Recoger pedidos (picking)», categoría `Bodegas`, `Shape("wms.pick", …, "perform")`, riesgo `low` como los demás de
proceso (el constructor copia los atributos de `wms.putaway.perform`), con su política en `AddAuthorization`
(`QepServiceCollectionExtensions`): sin ella el síntoma es 500, no 403. Sólo en `admin` por defecto. D-10 decide si entra a la plantilla
«Operario de bodega».

## 7. Concurrencia y orden de bloqueos

Orden general (T5 §6.6, sin cambios de forma): `task-member` → `inventory-document:Order` → fila de la tarea → dependientes (no aplica a
`Pick` en T6) → `count-key` → `Count` abierto → numeraciones (`incident-seq`, `task-seq`, `adj-seq`) → saldos (orden del ledger) → filas de
reserva que viajan → cola de saldos.

| Camino | Bloqueos |
| --- | --- |
| `take` | operario → documento → tarea → saldos (bin, `HANDLING`) → fila de la reserva → cola |
| `deliver` | operario → documento → tarea → `task-seq` (por si cierra y el gancho crea el siguiente `Pick`) → saldos (`HANDLING`, `PACK`) → filas → cola |
| `short` de un `Pick` | operario → documento → tarea → `count-key` → `Count` → `incident-seq` → `task-seq` → saldos (toma) → saldos (plan del alocador, con lo soltado dentro del bloqueo previo) → cola |
| Barrido | filas `FOR UPDATE SKIP LOCKED` (sin saldos ni numeración: `NeedsRecovery` no crea novedad, D-7) |
| Asignación (`allocate`, liberación, consumidor) | documento → `task-seq` (Replenish **y** `Pick` en el mismo `NextNumbersAsync`) → saldos → cola |
| Cancelación del pedido | documento → tareas por id → saldos → cola (sin cambios) |

- `LockAsync` de la tarea va siempre antes de `GetAsync`, también en `OutboundPickPlanner` cuando agrega líneas a un `Pick` que no es la
  tarea del camino (ej.: el `Pick` en la cancelación o en el cierre de un `Replenish`). Como el candado del documento ya está tomado, nadie
  más puede estar tocando el `Pick` de ese pedido salvo su operario, que entra por el mismo candado antes de la fila.
- **Dos operarios no pueden tener el mismo `Pick`** (un reclamo por tarea), y el índice `IX_tasks_open_pick` es la última red contra dos
  `Pick` abiertos del mismo pedido (23505 por nombre de índice → `InvalidOperationException`: es un defecto, no un caso de usuario).
- Concurrencia optimista del supervisor como hoy (`version` en el cuerpo, 412). `AddPickLines` sube la versión: el supervisor con la ficha
  abierta recibe 412 si el pedido le agregó líneas mientras miraba, que es lo correcto.

## 8. Migración `AddPicking` (aditiva; un solo archivo)

1. `CK_locations_role` += `'Handling','Packing'`; `warehouses.handling_location_id uuid NULL`; `IX_locations_handling`; backfill de §5.2.
2. `task_lines.quantity_taken numeric(18,6) NOT NULL DEFAULT 0` y `CK_task_lines_taken`.
3. `CK_tasks_type` += `'Pick'`; `CK_tasks_status` += `'NeedsRecovery'`; `IX_tasks_open_pick`.
4. `outbound_order_lines.quantity_picked numeric(18,6) NOT NULL DEFAULT 0`; `CK_outbound_orders_status` += `'Picking','Picked'`.
5. `CK_incidents_type` += `'ShortPick'`.

**`Down`:** quita las columnas e índices nuevos y **no** estrecha los `CHECK` ni borra las ubicaciones `HANDLING` (pueden tener saldos y
movimientos inmutables; precedente: el `Down` vacío de `AddInventoryLedger`). Revertir el código con un `Pick` o una `NeedsRecovery` abiertos
deja filas que el build viejo salta (`KnownTaskValues`) y stock en `HANDLING` reservado sin quien lo entregue: **antes de revertir, se
entrega o se cancela todo `Pick` abierto**.

**Despliegue:** migrar, desplegar todos los pods y recién entonces liberar pedidos con regla de asignación `Rules` (el `Pick` nace ahí). Un
pod viejo ve `Pick`/`NeedsRecovery` y los salta en el barrido y el tablero (`KnownTaskValues`); la ficha de una tarea con `LineTaken` en la
historia responde 500 en un pod viejo durante la ventana del despliegue (riesgo aceptado en T5 con `Blocked`).

## 9. Cortes de implementación (tres bloques de un implementador; cada tarea con su commit, TDD con RED y GREEN literales)

El RED que es un fallo de compilación se evidencia con el build, sin contenedores. La integración corre filtrada por nombre de prueba; la
clase completa, una vez al final del bloque. El gate (`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama.

**Bloque 1 · T6a · `HANDLING`, `Packing` y migración** (sin HTTP de picking)
- Dominio: roles, `Warehouse.Create` con `HANDLING`, `EnsureHandlingLocation`, `HandlingLocationId`, protección por identidad, reglas de
  `Packing`, `IsSystemRole`.
- Migración `AddPicking` completa (para no partir los `CHECK` en dos despliegues).
- Unitarias (`WarehouseTests`): `CreateAddsOneHandlingLocation`, `HandlingTakesTheFirstFreeCode`, `EnsureHandlingLocationIsIdempotent`,
  `HandlingCannotBeEditedOrRemoved`, `HandlingRoleCannotBeSetThroughTheApi`, `PackingNeverAllowsStorageOrPicking`.
- Integración: `HandlingBackfillCreatesOneLocationPerWarehouseAndIsIdempotent` (corre el SQL dos veces sobre bodegas sembradas, una con un
  bin llamado `HANDLING`), `CreatingAMoveFromOrToHandlingIs422`, `HandlingIsNeverAnAllocationOrPutawayCandidate`.

**Bloque 2 · T6b · Núcleo de dos pasos y recuperación** (dominio y motor; prueba con un `Pick` sembrado por el repositorio)
- `WarehouseTaskType.Pick`, `NeedsRecovery`, `LineTaken`, `quantity_taken`, `TaskTypePolicy` (todos los métodos + `IsTwoStep`),
  `TaskTypePermissions`, permiso `wms.pick.perform` y su política, `TakeLine`, `Deliver`, `ShortLine` de dos pasos, `StopTaking`,
  `AddPickLines`, `CreatePick`, guardas de stock en mano, `ExpireLease`, `CheckLease`, `AllowedActions`, DA-35 (§5.4).
- Unitarias (`WarehouseTaskTests`, `TaskTypePolicyTests`, `WarehouseTaskAllowedActionsTests`): `PickPolicyCoversEveryMethod`,
  `TakingMovesQuantityToInHand`, `TakingAllDoesNotCloseTheTask`, `DeliveringEverythingClosesTheTaskDone`, `UnclaimWithStockInHandIsRejected`,
  `HoldUnassignAndCancelWithStockInHandAreRejected`, `CancelLineWithStockInHandIsRejectedButOtherLinesCancel`,
  `ExpireLeaseWithStockInHandGoesToNeedsRecovery`, `ExpireLeaseWithoutStockInHandGoesBackToThePool`, `NeedsRecoveryLeavesOnlyByAssignOrByItsClaimant`,
  `ALateTakeWithTheSameTokenResumesNeedsRecovery`, `CancellingAPartlyConfirmedLineClosesItShort`, `CancellingTheOnlyPartlyConfirmedLineClosesTheTaskDone`,
  `StopTakingKeepsTheTaskOpenWhileSomethingIsInHand`, `ConfirmAndCountOnAPickAreInvalidTransitions`.
- Integración (`Tasks/…`): `TheSweeperSendsAPickWithStockInHandToNeedsRecovery`, `TheSweeperStillReturnsAPickWithNothingInHandToThePool`,
  `AssigningANeedsRecoveryTaskLetsTheNewOperatorDeliver`, `TheClaimantResumesItsNeedsRecoveryWithNext`, `ForeignTenantIs403OnTakeAndDeliver`,
  `TakeAndDeliverAreIdempotentByKey`, `TheBoardListsNeedsRecoveryEvenWhenEmpty`, `PickWithoutThePermissionIs403`,
  `CatalogRefusesToDeleteAVariantInANeedsRecoveryTask` (amplía `StockProbeTests`), `NeedsRecoveryNoticesTheWarehouseAndTheClaimant`.

**Bloque 3 · T6c · Picking del pedido de salida** (HTTP de §6, `OutboundPickPlanner`, ganchos, faltante, cancelaciones, `SyncConflict`, DTOs)
- Integración (`Outbound/…` y `Tasks/…`): `AllocatingCreatesOnePickWithLinesInPathOrder`, `AllocatingTwiceAddsLinesToTheOpenPick`,
  `APickWaitsBlockedWhileTheOrderHasAnOpenReplenish`, `AClosedReplenishAddsItsStockAsPickLines`, `ACancelledReplenishUnblocksThePickWithWhatItHas`,
  `AnOrderAllInReserveGetsItsPickWhenTheFirstReplenishArrives`, `TakingCarriesTheAllocationToHandling`, `APartialTakeLeavesTheRestAllocatedInTheBin`,
  `InHandRowsMatchTheLinesAfterPartialTakes`, `DeliveringCarriesEveryInHandRowToPacking`, `DeliverWithManyPartialTakesFitsOneBatch`,
  `DeliveringToANonPackingLocationIs422`, `DeliveringMarksTheOrderPickingThenPicked`, `NothingTakenOrDeliveredCountsAsAvailable`,
  `AShortPickCreatesAnIncidentAndACountOfTheBin`, `AShortPickReallocatesFromAnotherBinIntoTheSamePick`, `AShortPickWithoutStockLeavesTheOrderShort`,
  `CancellingAPickLineReleasesItsAllocationWithoutReallocating`, `CancellingTheOrderWithStockInHandLetsThePickDeliverToStorage`,
  `CancellingTheOrderWithNothingInHandCancelsThePick`, `ACancelledEventWithAPickInHandBehavesLikeTheSupervisorCancel`,
  `OnlyOneOpenPickPerOrder`, `APickBeyondOneHundredLinesContinuesInTheNextPick`, `ASyncConflictOnAnOpenReplenishCannotBeAccepted`,
  `ASyncConflictOnAClosedReplenishIsAcceptedWithoutReservedError` (cierra el pendiente de T5), `ASyncConflictOnAPickCanOnlyBeRejected`,
  `ShortPickAndDeliverNeverDeadlockWithTheOrderCancellation` (dos transacciones cruzadas, como `TwoDependenciesClosingAtOnce…`).
- Unitarias: `OutboundOrderGoesPickingThenPicked`, `ShortStillWinsOverPicking`, `IncidentCatalogShortPickHasAnEntry`.
- Arquitectura (se amplían sin cambiar aserciones): `CompositionRootTests` (handlers, permiso con forma y política, gancho registrado),
  `TaskTypePolicyTests`, `KnownTaskValues`, `TaskForwardCompatibilityTests`, `IncidentForwardCompatibilityTests`.

Cada bloque actualiza `.claude/rules/wms.md` (y `sql-entre-modulos.md` el de `CatalogVariantUsageChecker`) en su mismo merge.

## 10. Plan de pruebas (resumen)

- **Dominio:** cada transición nueva permitida y prohibida, con y sin stock en mano; `NeedsRecovery` de punta a punta en memoria; la regla
  de §5.4 en todos los tipos que D-5 cubra.
- **Ledger:** sin pruebas nuevas del ledger mismo (no cambia); las de §9 verifican `reserved` en bin, `HANDLING` y `PACK` tras cada paso, y
  la invariante del pedido de §5.7 con una consulta a `wms.reservations`.
- **Concurrencia:** el cruce faltante/entrega contra la cancelación del pedido; dos asignaciones del mismo pedido a la vez no crean dos
  `Pick` (candado del documento + `IX_tasks_open_pick`).
- **Idempotencia:** misma clave → 200 guardado sin segundo movimiento; otro cuerpo → 409 (molde IK).
- **Tenancy:** 403 en cada ruta nueva con otro tenant; nunca 404.
- **Para mergear:** `.\scripts\test-feature.ps1` en verde leyendo sus avisos.

## 11. Cambios de arquitectura y de contrato que piden autorización del owner (cada uno por separado)

1. **Contrato HTTP sin spec aprobado:** las rutas `take` y `deliver`, los cambios de comportamiento de §6.2, los campos y valores nuevos de
   §6.3 (`Pick`, `NeedsRecovery`, `Picking`, `Picked`, `Handling`, `Packing`, `ShortPick`, `InHand`, `Picked`, `deliveryKind`, `recovery`) y
   los códigos `wms.task.stock_in_hand` y `wms.task.nothing_in_hand`.
2. **Permiso nuevo `wms.pick.perform`:** `CompositionRootTests` (definición y política). Si D-10 se acepta, además cambia el conjunto exacto
   de `TheWarehouseTemplatesCarryExactlyTheAgreedPermissionsAndRequireTheWmsModule` (la «autorización nueva» que exige O-7).
3. **Núcleo de `WarehouseTask`:** `NeedsRecovery`, stock en mano en `Unclaim`/`Hold`/`Unassign`/`Cancel`/`CancelLine`/`ExpireLease`, y
   **DA-35 revertida** (D-5): cambia lo que T1 entregó al supervisor (cancelar algo hecho en parte responde `Done`, no `Cancelled`).
4. **Regla del motor «una llamada al ledger por transacción»:** el faltante de un `Pick` se suma al cierre de un `Replenish` como segunda
   excepción (§5.8).
5. **El `Pick` no usa `task_dependencies`** (D-2): T5 lo dejó escrito como «el primer dependiente real»; el `Pack` de T7 pasa a serlo.
6. **Backfill de datos en una migración** (`wms.locations`, `wms.warehouses`): primera migración del módulo que inserta filas de negocio.
7. **`CatalogVariantUsageChecker`** (regla `sql-entre-modulos`): suma `NeedsRecovery` a la lista de estados por nombre.
8. **Referencia nueva entre módulos:** ninguna. `WmsLayerTests` no cambia: el planificador vive en Application, que ya ve `Tasks` y
   `Outbound`.

## 12. Riesgos

| Riesgo | Mitigación |
| --- | --- |
| Pods viejos leyendo la historia con `LineTaken`/`NeedsRecovery` (500 en la ficha durante el despliegue) | Ventana corta; mismo riesgo aceptado en T5; el barrido y el tablero ya filtran por `KnownTaskValues` |
| Stock en `HANDLING` sin `Pick` abierto (un defecto o un rechazo de `SyncConflict`) | Invariante de §5.7 probada; el tablero (`recovery`) y el `Count` del bin; un ajuste sobre `HANDLING` sigue posible como salida manual |
| `NeedsRecovery` sin nadie que la atienda | `recovery` arriba del tablero, aviso en vivo, y el reclamante la retoma solo (D-6) |
| Lo entregado en `PACK` de un pedido cancelado queda libre en la estación | T7 lo devuelve (§7.6 del diseño general); hasta entonces el supervisor crea un `Move` desde `PACK` (es una ubicación física de la bodega) |
| El alocador re-planifica dentro del faltante con bloqueos de la vuelta anterior | Es el riesgo conocido de las vueltas 2 y 3 de T5, sin cambios: 40P01 y reintento de la app (IK) |
| Una bodega sin estación de empaque | D-14 |
| El `Pick` de un pedido grande se parte en varios (más de 100 líneas) y T7 espera a todos | Uno abierto a la vez; T7 decide por `quantityPicked` del pedido, no por un `Pick` |

## 13. Decisiones del owner (con recomendación)

Hasta que conteste, el bloque que dependa de la decisión no se implementa.

1. **D-1. Rol `Packing` en T6.** Recomiendo **sí**: sin destino, `deliver` no existe y el `Pick` nunca cierra. DA-20 ya lo nombra; T7 trae
   la tarea `Pack`, no el rol. Alternativa: entregar en una ubicación `Shipping` hasta T7, que mezclaría empaque y alistamiento.
2. **D-2. El `Pick` espera reposición por el pedido (`OutboundPickPlanner`), sin filas de `task_dependencies`.** Recomiendo **sí**: con
   filas habría dos autoridades sobre el mismo bloqueo y una reposición cancelada deja hoy al dependiente `Blocked` para siempre; el pedido
   ya tiene que decidir en los casos cortos y cancelados. Alternativa: usar dependencias y que el pedido quite la fila de la cancelada.
3. **D-3. Un `Pick` abierto por pedido, que recibe líneas aunque esté en curso, con tope de 100 y el resto en el siguiente.** Recomiendo
   **sí**, como dice §7.5 («agrega la línea a la misma tarea»). Alternativa: varios `Pick` abiertos, que rompen la forma de encontrar lo que
   hay en la mano (§5.7) sin una columna nueva.
4. **D-4. El faltante re-asigna solo, en la misma transacción.** Recomiendo **sí** (§7.5 lo pide y el operario recibe la línea nueva sin
   volver al supervisor). Cuesta la segunda llamada al ledger (§11.4). Alternativa: dejar la línea `Short` y que el supervisor pulse
   «Asignar» (D-10 de T5).
5. **D-5. DA-35: una línea con algo hecho cierra `Short`, en todos los tipos.** Recomiendo **todos los tipos**: una tarea `Cancelled` que
   movió stock miente igual en un `Move` que en un `Pick`. Alternativa: sólo `Pick`, como pide la tarjeta, y los demás como hoy.
6. **D-6. La misma persona retoma su `NeedsRecovery` sin el supervisor** (por `claim`, `next` o confirmación tardía con su token).
   Recomiendo **sí**: la mercancía está en su carro; obligar al supervisor por un descanso largo es trabajo sin valor. Alternativa: sólo
   `assign`, al pie de §6.3.
7. **D-7. Sin novedad `TaskAbandoned` en T6.** Recomiendo **no crearla**: el tablero (`recovery`) y el aviso en vivo la cubren, y una
   novedad por cada abandono pediría un `Accept` manual por tarea; además el barrido tendría que tomar `incident-seq`. Alternativa: crearla
   al pasar a `NeedsRecovery` y resolverla sola al cerrar la tarea.
8. **D-8. Pedido cancelado con mercancía en la mano: el mismo `Pick` la entrega a un bin.** Recomiendo **sí** (§5.9): misma tarea, mismo
   operario y misma recuperación. Alternativa: el `Move` de devolución de §7.5, que es de un paso y deja stock en `HANDLING` sin tarea que lo
   recupere si se abandona.
9. **D-9. `SyncConflict` sobre líneas con asignación:** `Replenish` sólo con la tarea terminal; `Pick` sólo `Reject`. Recomiendo **sí**: no
   toca la tarea desde la resolución (DA-48) y cierra el pendiente de T5 sin un 500 ni un `wms.stock.reserved` falso. Alternativa: aplicar la
   confirmación sobre la línea (reabrir o mutar la tarea desde la novedad).
10. **D-10. Permiso `wms.pick.perform` y su entrada en «Operario de bodega».** Recomiendo **permiso nuevo y sí a la plantilla**: DA-15 lo
    nombra, y sin la plantilla los tenants nuevos no tendrían quién recoja. Cuesta la autorización de la prueba de plantillas (O-7).
    Alternativa: reutilizar `wms.putaway.perform`.
11. **D-11. Estados `Picking`/`Picked` y `quantity_picked` en T6.** Recomiendo **sí**: T7 necesita saber qué llegó a empaque y el diseño los
    pone «con su corte». Alternativa: dejarlos a T7 y que T7 sume desde el ledger.
12. **D-12. El caso «producto equivocado enviado desde picking» va en T7**, con spec propio y la trazabilidad que T6 deja (§5.12).
    Recomiendo **T7**: se detecta al empacar y necesita `Pack` y un tipo de tarea nuevo. Alternativa: T6 con un `Move` de devolución manual
    y una novedad sin empaque que la dispare.
13. **D-13. `Replenish` sigue de un paso.** Recomiendo **sí** (confirma D-6 de T5): reserva → picking en un paso nunca deja stock en mano.
    Alternativa: subirlo a dos pasos ahora que `HANDLING` existe.
14. **D-14. Bodega sin estación de empaque.** Recomiendo que **liberar a mano** responda 422 `wms.outbound.warehouse_invalid` (como «sin
    ubicaciones de picking», `ReleaseOutboundOrderHandler`) y que la liberación automática deje el pedido `Pending` con aviso en el log
    (como hoy). Alternativa: no frenar y que `deliver` responda `wms.task.location_invalid` con la mercancía ya en la mano.
15. **D-15. Fuera de T6:** `WrongItemInLocation`, `DamagedInHandling`, `ExpiredStock` y la sustitución de lote. Recomiendo **un corte
    posterior** de novedades de picking: la tarjeta pide «faltantes» y cada una mueve stock a otro estado. Hasta entonces el operario declara
    el faltante y el `Count` lo verifica.
16. **D-16. Cancelar un `Pick` o una línea suelta lo apartado y no re-asigna.** Recomiendo **sí**: si re-asignara en la misma transacción,
    el supervisor no podría dejar de recoger algo. Alternativa: re-asignar como el faltante.

## 14. Al criterio del constructor

Nombres de clases y métodos nuevos (`OutboundPickPlanner`, `TakeLine`, `Deliver`, `StopTaking`, `AddPickLines`, `IsTwoStep`), si `deliver`
usa una variante de `OperatorLineRunner` o el mismo con línea opcional (debe compartir locks, lease, DA-32, cierre y recibo), la forma exacta
del SQL del backfill y de la CTE de códigos, el orden de las líneas agregadas (por `path`, a continuación), la forma de los records nuevos,
y si `Picking` se informa al `Recompute` por un parámetro o por un método aparte.

## 15. Lo que no pude verificar

- No corrí build ni pruebas (es un spec): lo que digo del código lo leí. No usé CodeGraph: el worktree no tiene índice `.codegraph/` y no lo
  inicialicé; leí los archivos directamente.
- No leí `TaskIncidentRecorder`, `NextTask`, `ClaimTask`, `WarehouseTaskRepository` (SQL de `LockNextCandidateAsync`, `ListBlockedDependentsAsync`),
  `WarehouseTaskDtoComposer` completo, `WmsTaskNoticePlanner`, `IOutboundReservations`, `DemandReservations` ni `AddOutboundOrders`: que un
  `Count` del bin salga igual para un `Pick`, que `next` pueda devolver una `NeedsRecovery` antes de la consulta de candidatas y que
  `IOutboundReservations` filtre por ubicación son expectativas.
- `CK_outbound_orders_status` existe (`OutboundModel.cs:28`). No verifiqué las columnas exactas de capacidad y clases de `wms.locations`
  para el `INSERT` del backfill, ni los atributos (riesgo, forma) con que se registra `wms.putaway.perform` en
  `QepServiceCollectionExtensions`, que el permiso nuevo copia.
- No leí `CreateMoveTaskHandler`: que hoy admite `HANDLING` como origen lo deduzco de que la ubicación es física.
- No leí la tarjeta de campo «Producto equivocado enviado desde picking» del tablero «WMS Jarapets» ni la tarjeta T6: el caso sale del
  encargo.
- No leí `qep-android` ni `qep-frontend`: lo que la app y la consola dibujan sale de los DTO.
- Es propuesta mía, y no está en el código: las rutas `take`/`deliver`, `wms.task.stock_in_hand`, `wms.task.nothing_in_hand`,
  `quantity_taken` como columna con su `CHECK`, `handling_location_id`, `IX_locations_handling`, `IX_tasks_open_pick`, `quantity_picked`, los
  estados `Picking`/`Picked` con sus reglas, `deliveryKind`, `recovery`, los `kind` `InHand`/`Picked`, `ShortPick`, `IsTwoStep`, los
  eventos `LineTaken`/`NeedsRecovery`, la regla de §5.4 y la entrega a almacenamiento de un pedido cancelado.
