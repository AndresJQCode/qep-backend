# WMS T8: cross-docking contra faltantes

Fecha: 2026-12-02. Repo: `qep-backend`. Rama: `feature/wms-t8-crossdock` (desde `develop` `5d2e850ec`, que ya trae T7). Estado:
**borrador, pendiente de aprobación del owner** (cambia contrato HTTP, la recepción, el núcleo de tareas y se desvía de §7.3 del diseño
general en el destino y en cómo viaja la reserva; ver §9 y §11).

Fuentes: diseño del WMS `docs/superpowers/specs/2026-11-26-wms-tareas-y-operaciones-design.md` (§6.2, §6.4, §7.1-§7.5, §13 DA-10, DA-21,
DA-23, §13.1 O-4), T3a `2026-11-28-wms-t3a-recepcion-design.md`, T4 `2026-11-28-wms-t4-almacenamiento-dirigido-design.md`, T5
`2026-11-28-wms-t5-pedidos-de-salida-design.md` (D-10), T6 `2026-11-29-wms-t6-picking-design.md`, T7
`2026-12-02-wms-t7-empaque-despacho-design.md` (D-11, D-12, D-22), las reglas `.claude/rules/wms.md`, `CLAUDE.md`, `README.md` y el código
de `develop` `5d2e850ec`. Ante discrepancia gana el código.

## 1. Pedido literal

Descripción de la tarjeta (<https://trello.com/c/D1YPHeFW>), copiada tal cual:

> Corte T8: al confirmar una recepción, la mercancía que un pedido está esperando pasa directo a despacho sin almacenarse (tarea
> `CrossDock`), con alerta de espera en el carril.
>
> **Bloqueada por:** https://trello.com/c/3Ft6shos (T3) y https://trello.com/c/UxXTIbwK (T7).
>
> ## Decisión del owner (2026-11-26, O-4)
> Sólo contra pedidos que quedaron con faltante, activable por bodega y apagado por defecto (confirma DA-23).
>
> ## Notas de la revisión de T1
> - Hace falta configuración por bodega (hoy no existe ninguna en el motor); conviene reutilizar la que nazca en T5 para las reglas de
>   liberación.
> - `TaskTypePolicy` ya modela reglas por tipo; `CrossDock` no admite destino libre.
>
> ## Fuentes
> Spec `docs/superpowers/specs/2026-11-26-wms-tareas-y-operaciones-design.md` §7.3, DA-23.
>
> TDD. Spec + plan antes de implementar.

Texto de §7.3 del diseño general (lo que este spec ajusta): «al confirmar una recepción, si la bodega tiene `cross_dock_enabled` (apagado
por defecto) y hay pedidos de salida de la misma bodega y dueño en `Short` por esa variante (y lote compatible), la confirmación genera
`CrossDock` por `min(recibido, faltante)` en orden de `due_at`, en vez de `Putaway` por esa cantidad, y asigna la reserva al pedido en la
misma transacción … Movimiento `(REC, Received) → (carril del pedido, Available)`, motivo `CrossDock` … con la reserva del pedido viajando
con la mercancía».

## 2. Intención

Que lo que llega a la bodega y un pedido de salida corto está esperando **no se almacene para luego volver a sacarse**: la confirmación de
la recepción lo aparta para ese pedido y una tarea lo lleva del muelle directo a donde el flujo de salida de T7 lo recoge, sin abrir otro
camino de salida. Apagado por defecto y por bodega (O-4). Que el supervisor vea lo cruzado que lleva demasiado tiempo esperando.

## 3. Metas, no-metas, anti-metas

**Metas**
- Interruptor y umbral de espera **por bodega**, apagados por defecto (§5.8).
- Tipo de tarea `CrossDock` con su política (§5.4).
- En la confirmación de la recepción (y en los otros dos caminos de `ReceivingStockPoster`): apartar lo recibido para pedidos `Short`,
  generar `CrossDock` por esa cantidad y `Putaway` sólo por el resto (§5.2, §5.3).
- Que lo cruzado entre al flujo de T7 como si lo hubiera entregado un `Pick` (cuenta como `picked`, lo toma el `Pack`) (§5.5).
- Faltante, cancelación de la tarea y cancelación del pedido sin dejar mercancía huérfana en el muelle (§5.6).
- Alerta de espera en el tablero y en el pedido de salida (§5.7).

**No-metas**
- Cross-docking oportunista (sin pedido `Short` que lo espere): DA-23 lo descarta.
- Reasignar automáticamente pedidos `Short` cuando entra stock por `Putaway` (T5 D-10 sigue manual).
- Cruzar desde cuarentena, dañado o un `OverReceipt` aceptado (sólo lo `Received` esperado).
- Cruzar a otra bodega (traslados) o a otro dueño.
- Una acción nueva para «soltar la asignación y devolver al almacén» sin cancelar el pedido (§5.7, D-13).

**Anti-metas**
- Una cantidad cruzada que además genere `Putaway` (duplicar) o que quede sin tarea en el muelle.
- Mercancía cruzada que cuente como disponible para otro pedido mientras viaja (DA-21).
- Lo cruzado esperando en un carril suelto, fuera de una placa: el despacho de T7 no lo vería (§4, H-2).
- Cruzar lo que el alocador no habría apartado (serie, lote vencido, lote en una variante sin lotes).

## 4. Hallazgos del código que cambian el encargo (verificado en `develop` `5d2e850ec`)

| # | Hallazgo | Dónde | Qué cambia |
| --- | --- | --- | --- |
| H-1 | **Nadie reasigna un faltante cuando entra stock.** Un pedido `Short` espera a que el supervisor pulse «Asignar»; los únicos que llaman a `OutboundAllocator.AllocateAsync` son liberar, asignar a mano, la liberación por regla, el cierre de un `Replenish`, el faltante de una tarea, el `Adjust` de `OrderChanged` y el cierre de una `Exchange`. Ningún camino de la recepción ni del `Putaway`. | `Application/Outbound/OutboundAllocator.cs:50`; llamadores en `AllocateOutboundOrder.cs:56`, `ReleaseOutboundOrder.cs:144`, `OutboundAutoRelease.cs:120`, `OutboundReplenishClosedHook.cs:91`, `Tasks/ShortTaskLine.cs:218,277,364`, `OutboundOrderAdjuster.cs:98`, `ExchangeCancellationReleaser.cs:83`; T5 D-10 | `CrossDock` no compite con un reintento automático (no existe). Sólo compite con el «Asignar» manual, y la reserva que nace en la confirmación lo resuelve: la línea deja de estar `Short` en la misma transacción (§5.3). |
| H-2 | **El carril no recibe mercancía suelta en el flujo de T7.** A `Shipping` sólo llega una placa por `Stage`; el despacho exige exactamente las placas `Active` del pedido y saca a `CUSTOMER` sólo lo que está en placas; `MarkPacked` exige `Picked`, y el `Pack` sólo mira asignaciones sueltas en estaciones `Packing`. | `Tasks/ConfirmTaskLine.cs:167-244` (`StageAsync`), `Domain/Outbound/OutboundOrder.cs:331-348` (`MarkPacked`), `Outbound/OutboundPackPlanner.cs:59-73`, T7 §5.8 | Cruzar «al carril» (como decía §7.3) dejaría la mercancía fuera del despacho y su reserva sin consumir. **El destino es una estación de empaque** (D-1): lo cruzado cuenta como entregado por un picking y el `Pack` de T7 lo recoge. La «alerta en el carril» pasa a ser alerta de espera en empaque (§5.7). |
| H-3 | **Una asignación sólo viaja de `Available` a `Available`.** `EnsureCanCarry` lanza `wms.stock.status_invalid` si el origen o el destino no son `Available`; y todo el código que arma una `StockKey` desde una reserva (cancelación, cierre de `Replenish`, faltantes) supone `Available`, porque `Reservation` no guarda estado. | `Domain/Inventory/LedgerReservationRules.cs:18-22`; `OutboundReplenishClosedHook.cs:72-73`; `Domain/Inventory/Reservation.cs` (sin estado de stock) | La reserva no puede quedar sobre `(REC, Received)` y viajar, como decía §7.3. Propuesta (D-2): la parte cruzada **entra al muelle `Available`** con su asignación en el mismo lote del ledger; desde ahí viaja como la de un `Replenish`. |
| H-4 | **El muelle por defecto admite almacenamiento** (`allowsStorage: true`), y el lector de candidatos de la asignación toma `allows_picking OR allows_storage`: un saldo `Available` sin reservar en el muelle sería candidato `Reserve`. Hoy no existe ese saldo (la recepción asienta `Received`). | `Domain/Warehousing/Warehouse.cs:83-85`; `Infrastructure/Persistence/OutboundRepositories.cs:193-205` (`PickCandidateReader`) | Con D-2, lo que se suelte en el muelle (tarea cancelada, faltante) sería asignable desde el muelle y chocaría con su `Putaway` de devolución. Propuesta (D-3): el lector excluye ubicaciones de rol `Receiving`. |
| H-5 | **Los ajustes del WMS son por empresa, no por bodega.** `wms.settings` es una fila por tenant (`PUT /settings/dispatch` de T7, `/settings/receiving`, `/shifts`…), y las reglas de T5 son por fuente (`OutboundRule`, una por tenant y fuente). Lo único configurable por bodega es su horario (`PUT /warehouses/{id}/shifts`) y la bodega misma. | `Domain/Inbound/WmsSettings.cs:28-38`; `Api/SettingsEndpoints.cs:22-62`; `Domain/Outbound/OutboundRule.cs`; `Api/ShiftEndpoints.cs:24`; `Api/WarehouseEndpoints.cs:28-45` | La nota de la tarjeta («reutilizar la de T5») no sirve: no hay configuración por bodega reutilizable. Propuesta (D-6): dos columnas en `wms.warehouses` y una ruta propia bajo la bodega. |
| H-6 | **Hay tres caminos que asientan recepción y todos pasan por `ReceivingStockPoster`**: confirmar, `CompleteLot` de `LotMissing` y aceptar un `LateCount`. El `Accept` de un `OverReceipt` crea su `Putaway` por otro lado. | `Inbound/ReceivingStockPoster.cs:37-123`; `Inbound/ReceivingIncidentResolver.cs:131-147, 190-271`; `ConfirmReceipt.cs:99` | El cruce va en el poster (un solo punto) y cubre los tres (D-8). El sobrante aceptado no se cruza. |
| H-7 | **El poster ya genera `Putaway` por `(variante, lote)` de lo `Received`, numerado antes del ledger, y hace una sola llamada al ledger.** Orden: documento → `inventory-document:PurchaseOrder` → `incident-seq` → `task-seq` → saldos. | `ReceivingStockPoster.cs:53, 77-98`; `PutawayLines.cs:17-31`; `Tasks/PutawayTaskGenerator.cs` | El cruce resta su cantidad de `PutawayLines` (no hay duplicado) y suma sus entradas y `ReservationShift` al **mismo** lote del ledger. Los candados de los pedidos van entre `PurchaseOrder` e `incident-seq` (§7). |
| H-8 | **El `Replenish` ya es el molde de «una línea de un paso que lleva una asignación».** `confirm` pasa `carriesReservation` para `Replenish` y `Exchange`; la confirmación parcial sigue al resto (`ReplenishReservations.FollowTheRest`); el gancho de cierre pasa lo confirmado a asignado, suelta lo que no llegó, restaura la demanda y vuelve a correr el alocador con lo soltado excluido. Lo que espera reposición se cuenta en `quantity_awaiting` y la línea queda `Awaiting`. | `ConfirmTaskLine.cs:139-151`; `OutboundReplenishClosedHook.cs:31-117`; `OutboundOrder.cs:194-228, 542, 666-669`; `OutboundAllocator.cs:244-299` | `CrossDock` reusa ese molde casi entero (§5.4-§5.6). |
| H-9 | **Un `Pick` recoge toda asignación del pedido en ubicaciones con `allows_picking`** que ninguna línea abierta apunta; el muelle no tiene `allows_picking`. La ficha del pedido clasifica una asignación que no reconoce como `Pickable`. | `OutboundPickPlanner.cs:61-67`; `OutboundOrderComposer.cs:207-214` | La asignación en el muelle no la toma un `Pick` (bien), pero la ficha la mostraría como `Pickable` (mal): hace falta un `kind` nuevo (§6.3). |
| H-10 | **`accept-short` rechaza el pedido si tiene un `Replenish` abierto** («lo que viene en camino todavía puede llegar»). | `Outbound/AcceptShortOutboundOrder.cs:143-146` | Lo mismo con un `CrossDock` abierto (§5.6). |
| H-11 | **La cancelación del pedido cancela todas sus tareas abiertas de origen `OutboundOrder` (salvo `Putaway`) y suelta todas sus asignaciones; los `Putaway` de devolución sólo salen de `Packing` y `Shipping`.** | `Outbound/OutboundCancellation.cs:81-139`; `Outbound/OutboundReturns.cs:62` | Con D-2 hay que sumar el muelle a `OutboundReturns`, o lo soltado allá queda `Available` sin tarea (§5.6). |
| H-12 | **No hay ningún mecanismo de «alerta»** en el WMS: el tablero (`TaskBoardDto`) trae listas completas calculadas al leer (`StaleAssignments`, `Recovery`) y la tarea guarda `CompletedAt`. | `Tasks/TaskDtos.cs:247-263`; `Tasks/GetTaskBoard.cs`; `Domain/Tasks/WarehouseTask.cs:77` | La alerta es una lista más del tablero, calculada al leer, sin worker ni push (D-11). |
| H-13 | **La línea del pedido de salida no fija lote**; la compatibilidad de lote es la regla del alocador: serie no se aparta, variante de lotes sólo saldos con lote, sin lotes sólo sin lote, y un lote vencido (con el «hoy» de la empresa) no se aparta. | `OutboundAllocator.cs:168-183`; `Domain/Outbound/PickAllocationStrategy.cs`; `OutboundOrder.cs:502-542` | «Lote que el pedido no acepta» (§7.3) = lo que el alocador rechazaría (D-9). |
| H-14 | **`CrossDock` todavía no existe** en `WarehouseTaskType`, `TaskTypePolicy`, `MovementReason` ni en los `CHECK`. La prioridad base que fija DA-10 es 6. | `Domain/Tasks/WarehouseTaskType.cs`; `TaskTypePolicy.cs:12-21`; diseño general §6.2 | Tipo nuevo con todo lo que pide `wms.md` («Un tipo de tarea nuevo necesita»). |

## 5. Diseño

### 5.1 Enfoques para «cómo se aparta y viaja lo cruzado» (D-2)

| Enfoque | En la confirmación | En el `CrossDock` | Por qué sí o no |
| --- | --- | --- | --- |
| **A (recomendado): entra `Available` con su asignación** | Lo cruzado se asienta `SUPPLIER(Available) → (REC, Available)` y, en el mismo lote, `ReservationShift(+q)` sobre esa clave; nace la asignación (`Reservation.OpenLocated`, demanda `Order`) y la línea del pedido suma `awaiting` | Confirmar mueve `(REC, Available) → (estación, Available)` **llevando la asignación** (H-8) | Reusa el molde del `Replenish` (viaje, parcial, cierre, suelta, re-asignación). Lo apartado está protegido por el ledger desde el primer instante (`on_hand − reserved = 0`), así que ni un `Move` ni otro `Putaway` lo toman. Se desvía de D-04 sólo para lo ya apartado. |
| B: queda `Received` y la reserva nace al llegar | Lo cruzado queda `(REC, Received)`; la línea del pedido cuenta la cantidad «en cruce» en una columna nueva; la línea de la tarea guarda la línea del pedido en otra columna nueva | Confirmar mueve `(REC, Received) → (estación, Available)` y abre la asignación en destino con `ReservationShift(+q)` | Respeta D-04 al pie de la letra, pero no protege lo cruzado en el muelle (un `Move` o un `Putaway` con override lo toman), pide dos columnas y un camino de cierre propio. |
| C: reserva sobre `(REC, Received)` y que viaje | — | — | Rechazado: el ledger no deja viajar una asignación desde `Received` (H-3) y todo lector de reservas supone `Available`; abrirlo es un cambio del núcleo del inventario. |

### 5.2 Cuándo nace un `CrossDock`

Dentro de `ReceivingStockPoster.PostAsync`, después del reparto (`ReceiptAllocator.Allocate`) y **antes** de numerar novedades (§7),
si y sólo si:

1. la bodega del documento tiene `cross_dock_enabled = true` (§5.8);
2. la bodega tiene al menos una estación `Packing` activa (`OutboundPackingStations.HasActive`; sin ella no hay dónde dejar lo cruzado,
   como D-14 de T6);
3. hay partes del reparto de tipo `Received` con cantidad > 0.

**Candidatos.** Pedidos de salida de la **misma bodega y el mismo dueño** del documento, en estado `Short`, con alguna línea
`line_status = 'Short'` de una de las variantes recibidas. Orden: `due_at` ascendente con nulos al final, luego `released_at`, luego `id`
(D-5). Se leen sin bloquear; se toman los candados `inventory-document:Order:{orderId:N}` **por `orderId` ascendente**; se releen
rastreados bajo el candado y se descarta el que ya no esté `Short`.

**Reparto.** Por cada parte `(variante, lote, cantidad)` recibida, en el orden de los pedidos y, dentro de cada pedido, por posición de
línea: `q = min(lo que queda de la parte, line.QuantityShort)`, siempre que el lote sea **apartable** para esa variante (D-9: no serie;
con lotes sólo con lote; sin lotes sólo sin lote; lote no vencido según `WmsNumberingDay` de la empresa). Lo que sobra de la parte va a
`Putaway` como hoy (`PutawayLines` recibe las partes ya descontadas).

**Una tarea por pedido y confirmación** (D-7): un `CrossDock` por pedido de salida tocado en esta llamada al poster, con una línea por
asignación creada. Sin índice único: dos recepciones seguidas pueden dejar dos `CrossDock` abiertos del mismo pedido (son mercancía distinta).

### 5.3 Qué escribe la confirmación (una transacción, una llamada al ledger)

Por cada `q` cruzado a la línea `L` del pedido `P`:
- **Ledger** (en el mismo `LedgerBatch` que el resto de la recepción): entrada `SUPPLIER(Available) → (REC, Available)` por `q`, motivo
  `Receipt`, documento `("InboundDocument", receiptId, sourceLineId)` como las demás; y `ReservationShift((REC, Available), +q)`. Lo
  `Received` restante de la parte sigue su entrada `Received` de hoy.
- **Asignación:** `Reservation.OpenLocated(tenant, owner, warehouse, variante, REC, lote, q, "Order", P.OrderId, L.OrderLineId)`.
- **Demanda:** `IDemandReservations.ShrinkAsync(..., L.OrderLineId, q)` y `EnqueueChangesAsync` (como el alocador: sin eso el resumen
  contaría `q` dos veces).
- **Pedido:** `P.ApplyAllocationPass([new OutboundLineAllocation(L.Id, 0, q)])`: suma `awaiting` (lo cubierto que viene en camino), la línea
  queda `Awaiting` o `Allocated`, el pedido recalcula (deja de ser `Short` si nada más falta). `ApplyAllocationPass` ya exige
  `Pending`/`Short`. Luego `OutboundPickPlanner.SyncAsync` para `ObservePicking` (no agrega líneas: el muelle no tiene `allows_picking`, H-9).
- **Tarea:** `CrossDock` (§5.4) numerada con `task-seq` antes del ledger, junto con los `Putaway`.
- **Documento de entrada:** `AddReceived` por la cantidad completa, como hoy (lo cruzado también se recibió).
- **Auditoría:** `wms.outbound.cross_dock_planned` (atómica, `IWmsAuditRecorder`, actor de la recepción) por pedido, con la recepción, el
  número de la tarea y las cantidades. Es el único rastro, en el pedido, de por qué dejó de estar corto sin que nadie pulsara «Asignar».

Si algo de esto falla (un pedido que el ledger rechaza, por ejemplo una ubicación bloqueada), **falla la confirmación entera**, como hoy
falla si no se puede guardar un `Putaway` (§6.4 del diseño general: «si la tarea no se puede guardar, el hecho tampoco»). Ver D-10 sobre si
el cruce debería degradar a `Putaway` en vez de fallar.

### 5.4 Tarea `CrossDock`

**Política** (`TaskTypePolicy`; una prueba recorre todos los métodos):

| Método | `CrossDock` | Por qué |
| --- | --- | --- |
| `DefaultPriority` | 6 | DA-10 (`Stage` 6 → `CrossDock` 6 → `Putaway` 5) |
| `LeaseDuration` | 15 min | §6.2 |
| `AllowsDestinationOverride` | `false` | La tarjeta: «no admite destino libre». El destino se escoge al confirmar entre estaciones, como el `Pick`, y no es un override |
| `MovementReasonOf` | `CrossDock` (**nuevo** en `MovementReason`, por nombre y sin `CHECK`) | §7.3 |
| `ConfirmsByCount` | `false` | Cierra con `confirm`/`short` |
| `DestinationStatus` | `Available` | Viaja una asignación |
| `CanHaveDependents` | `false` | Nadie la espera con `task_dependencies` |
| `IsTwoStep` | `false` | Un paso: abandonada, lo pendiente sigue en el muelle |
| Permiso (`TaskTypePermissions`) | `wms.putaway.perform` | §6.2 (el operario del muelle) |
| Modo (`AssignmentModePolicy`) | `Free`, `Default` | Como `Putaway` |
| `IncidentCatalog.DeclarableOnShort` | `ShortMove`, `LocationMismatch` (`OnAMove`) | Como `Replenish`, que también lleva una asignación desde `Available` |

**Creación:** `source_type = OutboundOrder`, `source_id` = el pedido de salida (así `TaskDocumentLock` toma el candado del pedido en cada
acción, como `Replenish` y `Exchange`), `created_by = Guid.Empty`, `due_at` del pedido, publicada (`Ready`). Líneas: `variant_id`,
`lot_id`, `stock_status = Available`, `from_location_id` = el muelle, `to_location_id = NULL`, `quantity_planned = q`,
`reservation_id` = la asignación.

**Confirmar** (`POST /tasks/{id}/lines/{lineId}/confirm`, contrato de hoy): origen = el muelle de la línea; destino = una ubicación de la
bodega, física, `Active`, de rol `Packing` (si no, 422 `wms.task.location_invalid`); sin `overrideReason`; lote igual al de la línea.
Ledger, una llamada: `(REC, Available) → (estación, Available)`, motivo `CrossDock`, documento `("Task", id, lineId)`,
`carriesReservation = line.ReservationId`; confirmación parcial: `ReplenishReservations.FollowTheRest` (la línea sigue al resto que quedó en
el muelle). El pedido **no** cambia al confirmar cada línea: cambia al cerrar (§5.5), como el `Replenish`.

**Faltante** (`short`): `ShortMove` (o `LocationMismatch`) con su `Count` ciego del muelle; la línea queda `Short`. Sin movimiento.

### 5.5 Cierre: lo cruzado entra al flujo de T7 (gancho `OutboundCrossDockClosedHook`)

Primer gancho del `TaskClosedNotifier` para `CrossDock` de origen `OutboundOrder`, bajo el candado del pedido, copia de
`OutboundReplenishClosedHook` con una diferencia: lo confirmado **llegó a empaque**, así que además de pasar a `allocated` cuenta como
`picked`.

1. Pedido cancelado → nada (la cancelación ya soltó todo y canceló la tarea).
2. Por línea de la tarea: `confirmed` y `covered = planned` agrupados por línea del pedido (la asignación dice la línea por `DemandLineId`).
3. `OutboundOrder.ApplyCrossDock(results)` (**nuevo**): por línea, `allocated += confirmed`, `awaiting −= covered`, `picked += confirmed`
   (con las guardas de `ApplyPicked`), recalcula con `anyTaken` si algo llegó. Un pedido `Packed`/`Staged`/`Shipped` no puede tener un
   `CrossDock` abierto (no admite estar `Short`), así que la regla es lanzar `InvalidOperationException` si pasa.
4. Lo que no viajó (la fila que quedó en el muelle) se suelta: `ReservationShift` negativo sobre `(REC, Available)`, `Reservation.Close`,
   `IDemandReservations.RestoreAsync`.
5. Si se soltó algo:
   - de una línea **cancelada** (la mercancía sigue en el muelle): un `Putaway` de devolución por esa cantidad desde el muelle
     (`WarehouseTaskLine.CreateReturn(..., from: REC, handlingUnitId: null)`, `Available`), con la misma numeración (`task-seq` antes del
     ledger);
   - de una línea **`Short`** (no estaba): nada más; el `Count` del muelle propone el ajuste (DA-18).
6. Con algo soltado o alguna línea `Short`: `OutboundAllocator.AllocateAsync(order, actor, ct, releases)` (lo soltado viaja en su lote y su
   ubicación queda excluida, como en el cierre de un `Replenish`). Si no: `OutboundPickPlanner.SyncAsync`.
7. **Siempre al final:** `OutboundPackPlanner.SyncAsync(order, now)`. Si el pedido llegó a `Picked`, nace su `Pack`; si ya había uno abierto,
   recibe líneas por lo nuevo en la estación (el planificador mira asignaciones sueltas en `Packing`, que es justo lo cruzado).

Invariante (extiende la de T7): `reservado = asignado + en mano + entregado suelto + empacado + en carril + en cruce + demanda restante =
pedido − renunciado`, donde «en cruce» son las asignaciones abiertas en el muelle.

### 5.6 Cancelaciones, `accept-short` y `Adjust`

| Caso | Resolución | Movimiento |
| --- | --- | --- |
| El supervisor cancela el `CrossDock` (o una línea) antes de mover | Cierre de §5.5: se suelta la asignación del muelle, nace un `Putaway` de devolución desde el muelle y el alocador corre otra vez (puede tomar stock de los bins; el muelle queda excluido, D-3) | `REC(Available) → bin` al confirmar el `Putaway` |
| Se cancela el pedido con el `CrossDock` abierto | `OutboundCancellation` ya cancela la tarea y suelta todas las asignaciones (H-11); **`OutboundReturns` suma las filas del pedido en ubicaciones de rol `Receiving`** a sus `Putaway` de devolución | `REC(Available) → bin` |
| Se cancela el pedido con lo cruzado ya en la estación | Lo de T7 (D-22): `Putaway` de devolución desde la estación | `estación → bin` |
| Llega menos de lo que falta | Se cruza lo que llegó; la línea sigue `Short` por el resto | `REC → estación` por lo recibido |
| Llega más | El excedente va a `Putaway` | `REC(Received) → bin` |
| Lote o vencimiento no apartable (D-9) | No se cruza; `Putaway` normal | `REC(Received) → bin` |
| El lote está en el muelle pero no aparece (faltante del `CrossDock`) | `ShortMove` + `Count` del muelle; al cerrar se suelta y se re-asigna | Ninguno |
| `accept-short` con un `CrossDock` abierto | 422 `wms.outbound.invalid_transition` (como con un `Replenish` abierto, H-10): lo que viene en camino todavía puede llegar | — |
| `Adjust` de `OrderChanged` baja una línea con lo cruzado en el muelle | `OutboundOrderAdjuster` trata la fila del muelle como una de reserva: la suelta, cancela la línea del `CrossDock` que la apunta y la devuelve con un `Putaway` desde el muelle | `REC → bin` |

### 5.7 Alerta de espera (D-11, D-12, D-13)

Con el destino en empaque (H-2), lo que espera es **lo cruzado en una estación mientras el pedido no termina el empaque** (otras líneas
siguen cortas o en picking). Calculado al leer, sin worker:

- **Tablero de la bodega** (`GET /tasks/summary?warehouseId=`, `TaskBoardDto`; `Api/TaskEndpoints.cs:63`): lista nueva `CrossDockWaiting`, completa, sin paginar, en
  orden de `since`: un elemento por pedido de salida de la bodega que tenga un `CrossDock` `Done` con `completed_at < now − cross_dock_max_hours`
  y esté en `Pending`, `Allocated`, `Short`, `Picking` o `Picked` (aún no `Packed`). Campos: `outboundOrderId`, `orderNumber`, `status`,
  `quantity` (lo cruzado del pedido que sigue suelto en estaciones), `since` (el `completed_at` más antiguo de esos `CrossDock`).
- **Pedido de salida**: `OutboundOrderSummaryDto` y `OutboundOrderDto` suman `crossDockWaitingSince` (nulo si no espera o no supera el
  umbral).
- Sin evento nuevo del hub: el tablero se relee con `wmsWarehouseTasksChanged` como hoy. Cruzar el umbral sin otro cambio no avisa solo
  (D-12).
- Qué puede hacer el supervisor hoy: esperar, asignar a mano lo que falte, `accept-short` si el despacho parcial está encendido, o cancelar
  el pedido (devuelve todo con `Putaway`). No hay en T8 una acción «soltar lo cruzado sin cancelar el pedido» (§7.3 decía «crear un `Move` de
  vuelta y liberar la reserva»): ver D-13.

### 5.8 Interruptor por bodega (D-6)

- Columnas `wms.warehouses.cross_dock_enabled boolean NOT NULL DEFAULT false` y `cross_dock_max_wait_hours smallint NOT NULL DEFAULT 24`
  con `CK_warehouses_cross_dock_max_wait_hours` (1..168).
- `Warehouse.SetCrossDock(enabled, maxWaitHours, now)`: sube la versión de la bodega sólo si algo cambió (como `SetPartialDispatch`).
- Ruta `PUT /warehouses/{warehouseId:guid}/cross-dock` con `wms.warehouse.manage`, `{ enabled, maxWaitHours, version }` (la versión de la
  bodega), 412 si cambió; responde `WarehouseDto` con los dos campos nuevos. Validador: `maxWaitHours` 1..168.
- Apagar no toca lo que ya está en curso: los `CrossDock` abiertos siguen; sólo deja de nacer cruce en las siguientes confirmaciones.
- Encenderlo no reprocesa recepciones ya confirmadas ni stock ya almacenado (DA-23: nada oportunista).

## 6. Contrato HTTP (todo bajo `/api/v1/tenants/{tenantId:guid}/wms`; **propuesta** hasta que el owner apruebe)

### 6.1 Rutas nuevas

```
PUT /warehouses/{warehouseId:guid}/cross-dock     [wms.warehouse.manage]
    { enabled, maxWaitHours, version }                                → 200 WarehouseDto | 412 concurrency.conflict | 422 validation.failed
```

### 6.2 Rutas existentes que cambian de comportamiento

| Ruta | Cambio |
| --- | --- |
| `POST /receipts/{id}/confirm` (y `POST /incidents/{id}/resolve` con `CompleteLot` de `LotMissing` o `AcceptIntoStock` de `LateCount`) | Con el interruptor de la bodega encendido, crea `CrossDock` y asignaciones para pedidos `Short` y `Putaway` sólo por el resto (§5.2-§5.3). El cuerpo y la respuesta no cambian |
| `POST /tasks/{id}/lines/{lineId}/confirm` | En un `CrossDock`: destino de rol `Packing`, sin override; lleva la asignación |
| `POST /tasks/{id}/lines/{lineId}/short` | En un `CrossDock`: `ShortMove`, `LocationMismatch` |
| `…/count`, `…/take`, `…/deliver`, `…/pack` y demás acciones de T7 | Sobre `CrossDock`: 422 `wms.task.invalid_transition` |
| `POST /tasks/{id}/cancel` | En un `CrossDock`: el cierre suelta y devuelve con `Putaway` (§5.5) |
| `POST /outbound-orders/{id}/accept-short` | 422 `wms.outbound.invalid_transition` con un `CrossDock` abierto |
| `POST /outbound-orders/{id}/cancel` y la anulación por evento | Devuelven también lo que el pedido tiene apartado en el muelle |
| `GET /warehouses`, `PUT /warehouses/{id}` y `…/principal` | `WarehouseDto` trae `crossDockEnabled` y `crossDockMaxWaitHours` |

### 6.3 DTOs (campos nuevos al final, con valor por defecto; el motivo BFF va en el comentario del DTO)

```
WarehouseDto            { ...hoy, crossDockEnabled = false, crossDockMaxWaitHours = 24 }
TaskBoardDto            { ...hoy, crossDockWaiting: CrossDockWaitingDto[] }      // byType suma CrossDock (sale del enum, también en cero)
CrossDockWaitingDto     { outboundOrderId, orderNumber, status, quantity, since }
OutboundOrderSummaryDto { ...hoy, crossDockWaitingSince? }
OutboundOrderDto        { ...hoy, crossDockWaitingSince? }
OutboundAllocationDto.kind  += "CrossDock"     // asignación abierta en una ubicación de rol Receiving (en el muelle, esperando el CrossDock)
TaskType (por nombre)   += CrossDock
```

- **BFF.** `kind = "CrossDock"` existe porque la pantalla no conoce roles de ubicación y hoy la mostraría como `Pickable` (H-9).
  `crossDockWaiting` viaja completa por la misma razón que `Recovery`: la pantalla no sabe qué es cruzado ni el umbral de la bodega.
  `crossDockWaitingSince` en el pedido evita que la ficha tenga que pedir el tablero.
- `quantityAwaiting` de la línea incluye lo que viene por `CrossDock` (D-4); el desglose lo da `kind`.

### 6.4 Códigos de error

**No hay códigos nuevos.** Reusados: `wms.task.location_invalid` (destino que no es una estación `Packing` activa),
`wms.task.location_mismatch`, `wms.task.lot_mismatch`, `wms.task.quantity_exceeds_remaining`, `wms.task.invalid_transition`,
`wms.task.lease_lost`, `wms.outbound.invalid_transition`, `concurrency.conflict` (412), `validation.failed` (422 con `errors`) y los del
ledger (`wms.stock.insufficient`, `wms.stock.reserved`, `wms.location.blocked`, `wms.location.counting`).

### 6.5 Permisos

Ninguno nuevo: `CrossDock` se ejecuta con `wms.putaway.perform` (§6.2 del diseño general) y la ruta del interruptor usa
`wms.warehouse.manage`.

## 7. Concurrencia y orden de bloqueos

Orden de la recepción con cruce: documento de entrada (`TryLockDocumentAsync`) → fila de la recepción → `inventory-document:PurchaseOrder`
→ **`inventory-document:Order:{id}` de cada pedido candidato, por id ascendente** → `incident-seq` → `task-seq` → saldos (orden del
ledger) → filas de reserva → cola de saldos.

- Ningún camino de salida toma `inventory-document:PurchaseOrder`, así que tomarlo antes que los de pedido no abre ciclo (el plan lo
  verifica con un `grep` de los candados y lo deja escrito en `wms.md`).
- Dos recepciones que cruzan al mismo pedido: se serializan en su candado; la segunda relee el pedido y ve que ya no está `Short` (o lo que
  queda).
- Recepción contra «Asignar» manual del mismo pedido: el candado del pedido los serializa; quien llega segundo ve la línea ya cubierta.
- Recepción contra cancelación del pedido: igual; si gana la cancelación, el pedido ya no es candidato.
- `confirm` de un `CrossDock`: operario → pedido (`TaskDocumentLock`) → tarea → `task-seq` (si el cierre crea un `Putaway`) → saldos → filas
  → cola. Es el molde del `Replenish`.
- **Una llamada al ledger por transacción:** la confirmación de la recepción sigue con una sola. El cierre de un `CrossDock` con suelta y
  re-asignación usa la de `AllocateAsync` con `releases` (como el `Replenish`); el `Putaway` de devolución no llama al ledger al nacer.

## 8. Migraciones y despliegue

**`Wms` — una migración aditiva `AddCrossDock`:** `CK_tasks_type` y `CK_task_assignment_modes_type` += `'CrossDock'`;
`wms.warehouses.cross_dock_enabled boolean NOT NULL DEFAULT false`; `wms.warehouses.cross_dock_max_wait_hours smallint NOT NULL DEFAULT
24` con su `CHECK`. `MovementReason.CrossDock` no toca la base (se guarda por nombre, sin `CHECK`). `Down`: quita las columnas; no estrecha
los `CHECK`.

**Despliegue: sin corte** (D-14). Lo que hace seguro un rollout normal es que **nada nace mientras el interruptor esté apagado**, y nace
apagado en todas las bodegas:
- Un pod viejo no crea `CrossDock` (no conoce el interruptor) y lee las columnas nuevas como no mapeadas (EF las ignora; el `INSERT` de una
  bodega usa el default).
- Un pod viejo que lee una tarea `CrossDock` la salta (`KnownTaskValues`).
- Los riesgos de un pod viejo con cruce encendido (su `accept-short` no ve el `CrossDock`, su cancelación no devuelve lo del muelle, su
  ficha muestra `Pickable`) desaparecen si se enciende después de terminar el rollout.

Orden: migrar → desplegar todos los pods → encender `cross-dock` sólo en las bodegas que el owner pida.

## 9. Cambios de arquitectura y de contrato que piden autorización del owner (cada uno por separado)

1. **Contrato HTTP sin spec aprobado:** la ruta de §6.1, los cambios de §6.2 y los campos y valores de §6.3 (`CrossDock` como tipo y como
   `kind`, `crossDockWaiting`, `crossDockWaitingSince`, `crossDockEnabled`, `crossDockMaxWaitHours`).
2. **Recepción:** la parte cruzada entra al muelle `Available` (no `Received`) con su asignación en el mismo lote (D-2). Es una
   desviación de D-04 del diseño general acotada a lo ya apartado.
3. **Asignación:** `PickCandidateReader` excluye ubicaciones de rol `Receiving` (D-3). Primer filtro por rol en un lector que hoy filtra por
   banderas.
4. **Núcleo de tareas:** tipo nuevo `CrossDock`, `MovementReason.CrossDock`, gancho `OutboundCrossDockClosedHook`; `confirm` lleva la
   asignación también para `CrossDock`.
5. **Pedido de salida:** `ApplyCrossDock` (asignado, en espera y entregado en un solo paso); `quantity_awaiting` pasa a contar también lo
   que viene por `CrossDock` (D-4).
6. **Desviación del diseño general aprobado (§7.3):** destino estación de empaque y no carril (D-1); la reserva nace `Available` en el
   muelle y no viaja desde `Received` (D-2); la alerta es de espera en empaque (D-11); el «`Move` de vuelta» no existe en T8 (D-13).
7. **Configuración por bodega en la tabla de bodegas** (D-6): primera configuración de proceso por bodega fuera del horario.

## 10. Rebanadas de implementación (dos bloques de un implementador; cada tarea con su commit, TDD con RED y GREEN literales)

El RED que es fallo de compilación se evidencia con el build, sin contenedores. La integración corre filtrada por nombre de prueba; la clase
completa, una vez al final del bloque. El gate (`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama. Cada bloque actualiza
`.claude/rules/wms.md` en su merge (orden de candados de la recepción, la nueva excepción de estado en el muelle, el filtro por rol).

**Bloque 1 · T8a · Tipo, interruptor y cruce en la recepción**
- Dominio: `WarehouseTaskType.CrossDock` y cada método de `TaskTypePolicy`; `TaskTypePermissions`, `AssignmentModePolicy`,
  `KnownTaskValues`, `IncidentCatalog`; `MovementReason.CrossDock`; `Warehouse.SetCrossDock`; `OutboundOrder.ApplyCrossDock`.
- Migración `AddCrossDock`; ruta `PUT /warehouses/{id}/cross-dock` y `WarehouseDto`.
- Application: planificador del cruce dentro de `ReceivingStockPoster` (candidatos, candados, reparto, asignación, demanda, tarea, partes
  restadas de `PutawayLines`, entradas `Available` y `ReservationShift` en el mismo lote); `PickCandidateReader` sin `Receiving`.
- Unitarias: `CrossDockPolicyCoversEveryMethod`, `ApplyCrossDockMovesAwaitingToAllocatedAndPicked`, `SetCrossDockBumpsTheVersionOnlyOnChange`,
  `CrossDockPlanSplitsAPartAcrossOrdersByDueAt`, `CrossDockPlanSkipsSerialExpiredAndWrongLotPolicy`.
- Integración: `ConfirmingWithTheSwitchOffCreatesOnlyPutaway`, `ConfirmingCrossDocksTheShortQuantityAndPutsAwayTheRest`,
  `TheCrossDockedQuantityIsReservedAtTheDockInTheSameBatch`, `ALineCoveredByCrossDockIsNoLongerShort`, `CrossDockPicksOrdersByDueAtNullsLast`,
  `OnlyShortOrdersOfTheSameWarehouseAndOwnerAreCandidates`, `WithoutAnActivePackingStationNothingIsCrossDocked`,
  `CompleteLotAndLateCountAlsoCrossDock`, `TheDockIsNeverAnAllocationCandidate`, `ReceiptAndManualAllocateOfTheSameOrderSerialize`,
  `TheSwitchRouteIs403ForAnotherTenantAnd412OnAStaleVersion`.

**Bloque 2 · T8b · Ejecución, cierre, cancelaciones y alerta**
- `confirm` de `CrossDock` (destino `Packing`, lleva la asignación, parcial), `short`, `OutboundCrossDockClosedHook` (con `Putaway` de
  devolución y re-asignación), `OutboundReturns` con el muelle, `accept-short` con `CrossDock` abierto, `OutboundOrderAdjuster` con filas
  del muelle, `kind = "CrossDock"`, `crossDockWaiting` y `crossDockWaitingSince`.
- Integración: `ConfirmingACrossDockMovesToAPackingStationWithTheAllocation`, `ConfirmingToANonPackingLocationIs422`,
  `APartialConfirmFollowsTheRestAtTheDock`, `ClosingTheCrossDockCountsItAsPickedAndCreatesThePack`,
  `ACrossDockAddsLinesToAnOpenPack`, `AShortCrossDockReleasesCountsTheDockAndReallocates`,
  `CancellingTheCrossDockReturnsTheDockStockWithAPutaway`, `CancellingTheOrderReturnsWhatWasAtTheDock`,
  `AcceptShortWithAnOpenCrossDockIs422`, `TheBoardListsCrossDockWaitingAfterTheThreshold`, `TheOrderAllocationShowsKindCrossDock`,
  `CrossDockActionsAreIdempotentByKey`, `CrossDockWithoutPutawayPerformIs403`, `TheOrderInvariantHoldsThroughCrossDock`.
- Arquitectura (se amplían): `CompositionRootTests` (gancho), `TaskForwardCompatibilityTests`, el `CHECK` de tipos y el filtro
  `KnownTaskValues`.

**Riesgo de despliegue:** bajo con el interruptor apagado (§8). El riesgo real es encenderlo con pods viejos vivos; por eso el orden de §8.

## 11. Decisiones del owner (con recomendación)

Hasta que conteste, el bloque que dependa de la decisión no se implementa. Responde en la tarjeta `APROBADO` / `CAMBIAR:` por número. Las
marcadas **[pregunta abierta]** no tienen una respuesta que se deduzca del código.

1. **D-1. Destino del `CrossDock`: una estación de empaque, no el carril.** Recomiendo **sí**: el carril sólo recibe placas y el despacho de
   T7 sólo saca placas; lo cruzado en una estación entra al `Pack` sin tocar T7 (H-2). Alternativa: carril, que obliga a cambiar el
   despacho y el empaque para mercancía suelta en `Shipping`.
2. **D-2. Lo cruzado entra al muelle `Available` con su asignación en el mismo lote del ledger** (enfoque A, §5.1). Recomiendo **sí**: el
   ledger no deja viajar una asignación desde `Received` (H-3) y A reusa el `Replenish`. Alternativa: B (queda `Received`, reserva al
   llegar, dos columnas nuevas, sin protección en el muelle).
3. **D-3. El lector de candidatos de la asignación excluye ubicaciones de rol `Receiving`.** Recomiendo **sí**: el muelle por defecto
   admite almacenamiento (H-4) y lo soltado ahí chocaría con su `Putaway` de devolución. Hoy no cambia nada (no existe saldo `Available` en
   el muelle). Alternativa: crear el muelle sin `allows_storage` (no arregla los muelles ya creados).
4. **D-4. Lo que viene por `CrossDock` se cuenta en `quantity_awaiting`** (la línea queda `Awaiting`, el pedido `Pending`), con
   `kind = "CrossDock"` para distinguirlo en la ficha. Recomiendo **sí**: es el mismo significado («cubierto, viene en camino») y no pide
   columna. Alternativa: columna `quantity_cross_docking` y estado de línea propio.
5. **D-5. Orden de los pedidos candidatos: `due_at` ascendente con nulos al final, luego `released_at` e `id`.** Recomiendo **sí**: §7.3 dice
   `due_at` y los pedidos liberados por regla no lo tienen. Alternativa: nulos primero o sólo por `released_at`.
6. **D-6. Interruptor y umbral por bodega en `wms.warehouses`**, con `PUT /warehouses/{id}/cross-dock` y la versión de la bodega.
   Recomiendo **sí**: no hay configuración por bodega que reutilizar (H-5); la bodega ya tiene versión y la ruta sigue el patrón de
   `…/principal`. Alternativa: tabla `wms.warehouse_settings` con su propia versión (no 412 cruzado con la edición de la bodega).
7. **D-7. Un `CrossDock` por pedido y por confirmación, sin índice único.** Recomiendo **sí**: dos recepciones son mercancía distinta y
   juntarlas en una tarea en curso pediría agregar líneas a una tarea reclamada. Alternativa: uno abierto por pedido que recibe líneas, como
   el `Pick`.
8. **D-8. El cruce corre en los tres caminos de `ReceivingStockPoster`** (confirmar, `CompleteLot`, `LateCount` aceptado), no en el `Accept`
   de un `OverReceipt`. Recomiendo **sí**: un solo punto y la misma regla; el sobrante es lo que el pedido no esperaba. Alternativa: sólo en
   confirmar.
9. **D-9. «Lote compatible» = lo que el alocador apartaría** (sin serie, regla de lote del perfil, lote no vencido con el «hoy» de la
   empresa). Recomiendo **sí**: la línea del pedido no fija lote (H-13). Alternativa: además FEFO contra el stock ya almacenado (cruzar sólo
   si lo recibido vence antes), que pide leer candidatos dentro de la recepción.
10. **D-10. Si el cruce falla (el ledger rechaza la asignación), falla la confirmación entera.** **[pregunta abierta]** Recomiendo **sí**,
    por la regla general de §6.4 («si la tarea no se puede guardar, el hecho tampoco») y porque casi todo lo que falla ahí (muelle
    bloqueado, en conteo) también hace fallar la recepción sin cruce. Alternativa: degradar en silencio a `Putaway` y registrar el aviso,
    que deja el pedido corto sin explicación.
11. **D-11. La alerta es una lista del tablero y un campo del pedido, calculados al leer, contra `completed_at` del `CrossDock`.**
    Recomiendo **sí** (H-12, mismo molde que `Recovery`). Alternativa: estado o marca guardada por un worker.
12. **D-12. Sin push ni evento del hub al cruzar el umbral.** **[pregunta abierta]** Recomiendo **sí en T8**: el tablero ya se relee con los
    avisos de tareas, y un aviso por tiempo pide un barrido nuevo. Alternativa: sumarlo al barrido de urgencia y su push (`task-push`).
13. **D-13. Sin acción nueva para soltar lo cruzado y devolverlo sin cancelar el pedido.** **[pregunta abierta]** §7.3 decía «el supervisor
    puede crear un `Move` de vuelta y liberar la reserva», pero hoy no existe soltar una asignación de un pedido vivo (D-12 de T7: tampoco
    cancelar una línea). Recomiendo **no en T8**: las salidas son esperar, `accept-short` o cancelar. Alternativa: `POST
    /outbound-orders/{id}/lines/{lineId}/release` (contrato nuevo, otra tarjeta).
14. **D-14. Despliegue sin corte**, con el interruptor apagado hasta terminar el rollout (§8). Recomiendo **sí**: nada nace apagado y la
    migración es aditiva. Alternativa: corte como T6 y T7.
15. **D-15. `CrossDock` lo ejecuta `wms.putaway.perform`**, no un permiso propio. Recomiendo **sí** (§6.2 del diseño general; el operario
    del muelle). Alternativa: `wms.pick.perform`, porque termina en empaque.

## 12. Riesgos

| Riesgo | Mitigación |
| --- | --- |
| Encender el cruce con pods viejos vivos | Orden de §8 |
| Lo cruzado espera en la estación porque el pedido sigue corto en otras líneas | Alerta (§5.7); `accept-short` si está encendido |
| Un ciclo de candados entre `PurchaseOrder` y `Order` que no vi | El plan lo verifica con un barrido de `LockAsync("inventory-document:…")` y una prueba cruzada (recepción contra asignación del mismo pedido) |
| Saldo `Available` en el muelle tras un faltante no ajustado | `Count` del muelle (DA-18) y el filtro de D-3 |
| Pedido corto cubierto sin que nadie pulse «Asignar», sorpresa para el supervisor | Auditoría `wms.outbound.cross_dock_planned` y `kind = "CrossDock"` en la ficha |

## 13. Al criterio del constructor

Nombres (`CrossDockPlanner`, `ApplyCrossDock`, `OutboundCrossDockClosedHook`, `CrossDockWaitingDto`), si el planificador del cruce vive en
el poster o en una clase que el poster llama, la forma exacta de la auditoría y el orden de las líneas dentro de un `CrossDock` (por
posición de la línea del pedido).

## 14. Lo que no pude verificar

- No corrí build ni pruebas (es un spec). Consulté el índice de CodeGraph del checkout principal (mismo `develop` `5d2e850ec`) y leí archivos.
- No leí completos `OutboundCancellation`, `OutboundReturns`, `OutboundOrderAdjuster`, `ReplenishReservations`, `ShortTaskLine` ni
  `GetTaskBoard`: que `FollowTheRest` no mire el tipo, que el `Adjuster` suelte filas fuera de picking y que el tablero pueda leer
  `completed_at` sin otra consulta pesada son expectativas que el plan tiene que contrastar.
- No verifiqué que ningún camino tome `inventory-document:Order` antes que `inventory-document:PurchaseOrder` (§7).
- Es propuesta mía y no está en el código: el tipo `CrossDock`, `MovementReason.CrossDock`, las columnas y la ruta del interruptor,
  `ApplyCrossDock`, el gancho, `kind = "CrossDock"`, `crossDockWaiting`, `crossDockWaitingSince`, la auditoría
  `wms.outbound.cross_dock_planned` y el filtro por rol de D-3.
