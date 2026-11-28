# WMS T5: pedidos de salida, reglas de liberación y asignación

Fecha: 2026-11-28. Repo: `qep-backend`. Rama: `feature/wms-t5-outbound`. Tarjeta: https://trello.com/c/hHxFmVuE. Estado: **aprobado por el owner el 2026-11-28** («APROBADO»: D-1 a D-15 como se recomendaron, incluidos los cambios de
arquitectura). El ajuste por empresa de §5.9 quedó resuelto aparte (punto 12 de la tarjeta ceXljePH: una sola fila en `wms.settings`).

Fuentes: diseño del WMS `docs/superpowers/specs/2026-11-26-wms-tareas-y-operaciones-design.md` (§6.2, §6.6, §6.13, §7.4, §7.5, §9.2, §11,
§13 DA-05/DA-20..DA-24, §13.1 O-2), inventario básico `docs/superpowers/specs/2026-11-27-inventario-basico-design.md` (§5.2, §5.4, §5.5,
§5.7), recepción T3a `docs/superpowers/specs/2026-11-28-wms-t3a-recepcion-design.md` (§5.1), y, **sin tocarlos**, los specs de las ramas
hermanas: T4 (`feature/wms-t4-putaway`, `2026-11-28-wms-t4-almacenamiento-dirigido-design.md`) y tiempo real
(`feature/wms-realtime-fcm`, `2026-11-28-wms-tiempo-real-y-push-design.md`). Ante discrepancia gana el código (`develop`, `70612be3f`).

## 1. Intención

Que un pedido de Quotations llegue a la bodega como un **pedido de salida**, con el stock de cada línea **apartado por ubicación y lote**
(FEFO o FIFO), con el reabastecimiento desde reserva a picking cuando el picking no alcanza, y que **cada empresa decida, por fuente del
pedido, si la liberación y la asignación ocurren solas por reglas o las hace el supervisor** (decisión del owner O-2, 2026-11-26, que
revierte DA-05). T5 no deja a nadie recogiendo (el `Pick` es T6); deja los pedidos listos para que T6 los recoja y el supervisor viendo
qué hay apartado, qué espera reposición y qué no tiene stock.

Decisión del owner, literal: «Eso lo debe decidir el motor de tareas y es parametrizable que pueda parametrizar fuente del pedido, si se
asigna automáticamente (reglas) o manualmente».

## 2. Metas, no-metas, anti-metas

**Metas**
- Puerto `IWmsOrderReader` sobre Quotations (lista de «pedidos por preparar» y lectura de un pedido) y el agregado `OutboundOrder`.
- Reglas por empresa y por fuente (`Manual`, `Shopify`, `Store`, `Quotation`, `Wholesale`): liberar solo o a mano; asignar por reglas o por
  el supervisor. Por defecto, todo a mano (el comportamiento de DA-05: nada cambia hasta que el owner enciende una regla).
- Reserva **por ubicación** (asignación) con FEFO/FIFO, sobre el mismo modelo del inventario básico (un solo modelo, §5.3).
- `Replenish` por demanda (reserva a picking), dependencias entre tareas, estado `Blocked` y un único punto de cierre que libera dependientes.
- La anulación del pedido (`quotations.order.cancelled.v1`) cancela el pedido de salida, libera lo apartado y cancela sus tareas.
- Cerrar el hambre de prioridades que el diseño de T1 deja a `Move` y `Count` frente a picks continuos (§5.6).

**No-metas**
- `Pick`, `HANDLING`, reserva que viaja de bin a mano a empaque, `NeedsRecovery` y faltantes de picking: T6. Empaque, alistamiento y despacho: T7.
- Cross-docking y reintento automático de lo que quedó sin stock: T8 y decisión D-10.
- Asignación manual fina (escoger bin y lote por línea): D-2. Reglas por bodega con criterio de enrutamiento: D-3.
- Eventos de integración nuevos (`wms.outbound.packed.v1` y `wms.shipment.dispatched.v1` son de T7). T5 no publica ninguno.
- Despacho parcial, devoluciones, olas, zonas por turno: fuera (diseño general §7.10).

**Anti-metas**
- Que un pedido se libere dos veces, o se libere uno que el inventario básico ya descontó, anuló o no ha reservado.
- Que el stock quede apartado dos veces (una vez por demanda y otra por ubicación) o que un movimiento o venta se coma lo apartado.
- Que una falla de la asignación frene o deje atascada la reserva del inventario básico (una línea sin stock es un resultado, no un error).
- Que una tarea cerrada deje a sus dependientes dormidos para siempre (§5.7).

## 3. Lo que existe hoy (verificado en `develop`, `70612be3f`)

| Qué | Dónde | Hecho |
| --- | --- | --- |
| Reserva de demanda | `Modules.Wms.Domain/Inventory/Reservation.cs`, `Modules.Wms.Application/Inventory/IDemandReservations.cs`, `Modules.Wms.Infrastructure/Persistence/DemandReservations.cs` | Por bodega, variante y dueño, **sin ubicación** (`location_id` nulo), no toca `stock_balances.reserved`. `demand_type = 'Order'`, `demand_id` = id del pedido, `demand_line_id` = id de la línea. Índice único parcial `IX_reservations_open_demand` (`WHERE status = 'Open' AND location_id IS NULL`): una abierta por línea. `Reservation.Quantity` es inmutable y no hay método para mover la ubicación. |
| `stock_balances.reserved` | `InventoryLedgerModel.cs:78,91`, `InventoryLedger.cs:255-380` | La columna y sus `CHECK` existen y las vistas la leen, pero **nadie la escribe**: el ledger sólo mueve `on_hand`. El freno `on_hand + delta >= reserved` ya vive en `DebitAsync`. |
| Máquina del inventario básico | `Modules.Wms.Domain/Inventory/DocumentStockMachine.cs`, `DocumentStockStatus.cs`, `Modules.Wms.Application/Inventory/InventoryEventApplier.cs` | `HandedToOutbound` existe y **nadie lo escribe**. Su única fila: `(HandedToOutbound, OrderCancelled) → Release` (sólo cierra la reserva de demanda). `prepared`, `edited`, `archived` no hacen nada en ese estado (`HandedToOutboundOnlyListensToCancel`). El aplicador toma el lock `inventory-document:Order:{id:N}` antes de leer el estado. |
| Consumidor con inbox | `WmsInventoryEventsProcessor`, `WmsInbox`, `ClaimedOutboxConsumer`, worker `WmsInventoryEventsWorker` | Ya consume `quotations.order.created/edited/prepared/cancelled/…v1` con inbox propio (`wms.inbox_messages`), orden por documento y reintento. **T5 no necesita otro inbox ni otro worker.** |
| Payloads de Quotations | `QuotationLifecycleEventPublisher.cs:47-62`, `InventoryEventPayloads.cs` | `created` y `cancelled` ya llevan `source` (`OrderSource.ToString()`); `created` lleva `orderNumber` y las líneas con `lineId`, `variantId`, `quantity`, `productKind`. `ParsedInventoryEvent` **no parsea** `source` ni `orderNumber` hoy. `wholesale-approved` no lleva `source` (es `Wholesale`). |
| `OrderSource` | `Modules.Quotations.Domain/OrderSource.cs` | `Quotation, Manual, Shopify, Store, Wholesale`: son las cinco fuentes del owner. `OrderStatus { Open, Archived, Cancelled }`, `OrderFulfillmentStatus { NotPrepared, Prepared }`; `Order.Version` sube en cada mutación. |
| Lectura de pedidos | `Modules.Quotations.Application/IOrderRepository.cs` (`FindUntrackedByIdAsync`, `SearchAsync` con `status` y `fulfillmentStatus`) | Sirve para el adaptador del puerto sin SQL crudo. No existe `IWmsOrderReader` ni `OutboundOrder`: sólo los nombra el diseño general. |
| Molde del adaptador | `src/Bootstrapper/WmsPurchaseOrderReader.cs` | Lee Compras por su repositorio, no por columnas. T5 lo copia para Quotations. |
| Área `Outbound` | `tests/ArchitectureTests/ArchitectureTests/WmsLayerTests.cs:125` | `DomainAreasOnlyDependDownwards` ya declara `Outbound` con permiso sobre `Inventory` y `Warehousing` **y no sobre `Tasks`**: el agregado no puede nombrar una tarea; lo orquesta Application. |
| Motor de tareas | `WarehouseTask.cs`, `TaskTypePolicy.cs` (switch por tipo), `TaskTypePermissions.cs`, `TaskClosedHooks.cs`, `OperatorLineRunner.cs`, `SupervisorTaskActions.cs` | Tipos `Move`, `Count`. `TaskSourceType { Manual, Incident }`. Estados sin `Blocked`. Líneas sin `reservation_id`. El cierre de una tarea pasa por `TaskClosedNotifier` y sus `ITaskClosedHook` (hoy uno: `CountVerificationHook`), llamado por dos caminos: `OperatorLineRunner` y `SupervisorTaskActions`. |
| Actor de sistema | `WarehouseTask.CreateCount` (`created_by = Guid.Empty`), `WmsActorType.System`, `LedgerActorType.System`, `PrincipalWarehouseProvisioner`, `CountVarianceFreshness` | **Sí hay convención**: `Guid.Empty` es el sistema, en tareas, auditoría y ledger. Lo que falta es una fábrica de tarea para el reabastecimiento: `CreateMove` sí exige `createdBy`, `CreateCount` no. |
| Prioridad | `TaskPriority.cs`, `WarehouseTaskRepository.LockNextCandidateAsync` | `score = base + (urgente ? 10 : 0) + min(3, minutos/20) + tramo(due_at)`. Base de `Move` y `Count` = 3. Los pesos están repetidos en el SQL y `TaskCandidateQueryTests` los amarra. |
| Rutas de ajustes por tenant | T3a: tabla `wms.settings` con `receiving_enabled` (`WmsSettings`). T4 (otra rama): `GET`/`PUT /wms/settings` con `wms.warehouse.manage`. Tiempo real (otra rama): `GET`/`PUT /wms/settings` con `wms.task.manage` y una tabla nueva `wms.tenant_settings` | **Choque entre esas dos ramas** (misma ruta, cuerpo y permiso distintos; dos tablas por tenant). T5 no usa `/wms/settings` (§5.9). |
| Permisos | `WmsPermissions.cs` | Dieciocho constantes; ninguna de salidas. DA-15 (aprobada, O-7) nombra `wms.outbound.manage`, `wms.pick.perform`, `wms.pack.perform`, `wms.shipment.dispatch` para T5-T7. |
| Lote y perfil | `Lot.ExpirationDate`, `Lot.ManufacturedAt`, `VariantLogisticsProfile.TracksExpiry`, `Tracking` | Dato suficiente para FEFO y FIFO por lote. El saldo no guarda «primer movimiento» (§5.4, D-12). |
| Estado de inventario básico por pedido | `wms.document_stock_states` | Las líneas con lote o serie las **aparta** el inventario básico y no tienen reserva de demanda (`SkippedLineIds`): T5 no puede asignar sólo desde las reservas de demanda. |

## 4. Enfoques

| Enfoque | Qué cambia | Por qué sí o no |
| --- | --- | --- |
| **A (elegido): el pedido de salida es la foto del pedido y la asignación es un segundo nivel de la misma tabla de reservas** | `OutboundOrder` guarda las líneas; la reserva de demanda del inventario básico se convierte, línea por línea, en asignaciones por ubicación | Un solo modelo (la tabla `reservations` ya existe), sin migrar lo que el inventario básico mergeó, y el estado `HandedToOutbound` ya está previsto para esto |
| B: reservar por ubicación al crear el pedido (adelantar la asignación al inventario básico) | El consumidor de `created` asigna por ubicación | Rechazado: el freno `on_hand + delta >= reserved` es el que el inventario básico evitó a propósito (§5.4): un `Move` o una venta sacando de la ubicación general fallaría con `wms.stock.reserved` aunque nadie hubiera decidido liberar |
| C: asignar al hacer picking (la línea de la tarea es la reserva) | Sin `reserved` por ubicación; T6 calcula disponible restando líneas abiertas | Rechazado: dos pedidos planearían las mismas unidades y la verificación sería una resta que cada camino tiene que repetir; la columna y el freno ya existen |
| D: liberación automática en un worker aparte que barre pedidos `Reserved` | Un worker nuevo con reclamo | Rechazado frente a hacerlo en el consumidor (§5.1): otro worker que clasificar en `MultiReplicaInventory`, y su orden respecto de la reserva no está garantizado |

## 5. Diseño

### 5.1 Reglas por fuente (la decisión O-2)

Tabla `wms.outbound_rules`, **una fila por (tenant, fuente)**:

| Columna | Nota |
| --- | --- |
| `tenant_id`, `source` | `source` ∈ `Manual`, `Shopify`, `Store`, `Quotation`, `Wholesale` (nombre de `OrderSource`). Clave primaria `(tenant_id, source)` |
| `release_mode` | `Manual` (el supervisor libera desde «Pedidos por preparar») o `Auto` (el pedido se libera solo al quedar reservado) |
| `allocation_mode` | `Rules` (al liberar, la estrategia asigna sola) o `Supervisor` (el pedido de salida queda `Pending` hasta que el supervisor pulse «Asignar», que corre la **misma** estrategia) |
| `warehouse_id` null | La bodega que recibe lo que se libera solo. Nula = la bodega principal en el momento de liberar. Obligatoria de hecho cuando `release_mode = Auto` (si es nula y no hay principal activa, el pedido queda sin liberar y se registra) |
| `version`, `updated_at` | Concurrencia optimista, versión en el cuerpo (como el resto de la API de Wms) |

- **Sin fila = `Manual` / `Supervisor`**: el comportamiento de DA-05, sin migrar nada ni sembrar filas. Las cuatro combinaciones valen;
  `Auto` + `Supervisor` es «libéralo solo, asígnalo yo».
- **Dónde corre la liberación automática:** dentro del consumidor del inventario básico, en la **misma transacción** que reserva. Tras la
  acción `Reserve` de `created` (sin `awaitingWholesaleApproval`) y de `wholesale-approved`, el aplicador pregunta a
  `IOutboundAutoRelease` si la regla de esa fuente es `Auto`. Ventajas: el estado `Reserved` ya está escrito, el lock del documento ya
  está tomado, el orden por documento está garantizado y no hay worker nuevo. Costo: el mensaje dura más y una falla de infraestructura en
  la liberación reintenta el mensaje entero, incluida la reserva. Mitigación: **una línea sin stock no es una excepción** (queda `Short`,
  §5.4); sólo la infraestructura reintenta, con la curva ya aprobada (5 s, 30 s, 5 min) y la detención a los 10 intentos.
- **Fuente de un pedido:** `created` y `cancelled` traen `source`; `wholesale-approved` implica `Wholesale`. `ParsedInventoryEvent` gana
  `Source` y `OrderNumber` (campos nuevos al final del record; los `TryParse` viejos no los exigen).
- **Actor de la liberación automática:** el sistema (`Guid.Empty`, `WmsActorType.System`), igual que `CreateCount`. La auditoría
  (`wms.outbound.released`) dice `releasedVia = Rule` y la fuente. La tarea que genera nace con `created_by = Guid.Empty`.
- **Quién configura:** `wms.outbound.manage` (permiso nuevo, D-8). `GET` devuelve **las cinco fuentes siempre** (con `isDefault`), porque la
  pantalla no conoce el enum.
- **Qué NO es por bodega (D-3):** el owner dijo «quizá por bodega». Una regla por bodega necesita un criterio que decida qué pedido va a
  qué bodega (ciudad, canal, stock) y ese criterio no existe en el código. T5 deja la bodega como destino de la regla, no como llave.

### 5.2 `OutboundOrder` (área `Outbound`)

La foto del pedido en una bodega, creada al liberar.

**`wms.outbound_orders`:** `id` (UUID v7), `tenant_id`, `warehouse_id` (FK `warehouses` RESTRICT), `owner_id` (FK `owners` RESTRICT; hoy el
dueño `Self`), `order_id` (id del pedido en Quotations, **sin FK entre módulos**), `order_number` (`varchar(32)`, copiado: la pantalla no
cruza módulos), `customer_name` y `carrier_name` (`varchar(200)`, copiados, nulos permitidos), `source` (`varchar(16)`), `source_version`
(la `Order.Version` de la foto), `source_changed_at` (nulo; §5.8), `status`, `due_at` (nulo; la pone el supervisor al liberar a mano, D-14),
`released_via` (`Supervisor` o `Rule`), `released_by` (membresía; `Guid.Empty` = sistema), `released_at`, `cancelled_at`, `cancel_reason`,
`version`. `UNIQUE (tenant_id, order_id) WHERE status <> 'Cancelled'` (§9.2 del diseño). Sin numeración propia: la pantalla muestra el
número del pedido (D-13).

**`wms.outbound_order_lines`:** `id`, `outbound_order_id` (FK cascade), `position`, `order_line_id` (la línea de `OrderItem`, único por
pedido), `variant_id`, `quantity_requested numeric(18,6) > 0`, `quantity_allocated`, `quantity_awaiting` (cubierta por un `Replenish` abierto),
`line_status` (`Pending`, `Allocated`, `Awaiting`, `Short`, `Cancelled`). Nada derivable (`quantity_short = requested − allocated −
awaiting`) se guarda: el DTO lo calcula.

**Estados del pedido** (los del diseño general, §7.5; T5 usa cuatro): `Pending` → `Allocated` | `Short`, y `Cancelled` desde cualquiera. Los
demás (`Picking`, `Picked`, `Packed`, `Shipped`) entran con su corte; el `CHECK` se amplía entonces (aditivo).

| Estado | Significa |
| --- | --- |
| `Pending` | Sin asignar todavía (regla `Supervisor`) **o** asignándose: alguna línea espera un `Replenish` |
| `Allocated` | Todas las líneas tienen todo su stock apartado **en ubicaciones de picking** |
| `Short` | Tras asignar, alguna línea tiene cantidad que ni hay apartada ni viene en un reabastecimiento |
| `Cancelled` | Terminal; lo apartado se liberó y sus tareas abiertas se cancelaron |

Dominio (`Outbound`): `OutboundOrder.Release(...)`, `Recompute(lines)` (el estado sale de las líneas, no se asigna a mano) y `Cancel(reason, ...)`.
Es puro: no conoce tareas ni ubicaciones (`Tasks` no está en su lista de permitidos).

### 5.3 Reservas: un solo modelo, en dos niveles

Esta es la respuesta al riesgo «el inventario básico reserva al crear el pedido, T5 asumía reservar al liberar». **No son dos modelos:**
son los dos niveles de la misma tabla `wms.reservations` que el inventario básico ya definió (§5.4 de su spec), y T5 sólo agrega el paso
que los une.

| Nivel | Cuándo nace | `location_id` | Pesa en `stock_balances.reserved` | Frena un movimiento |
| --- | --- | --- | --- | --- |
| **Demanda** (ya existe) | Al crear el pedido, por el consumidor | nulo | No (se suma en las vistas) | Nunca |
| **Asignación** (T5) | Al asignar el pedido de salida | la ubicación | **Sí** | Sí: `on_hand + delta >= reserved` (`wms.stock.reserved`) |

**La conversión, por línea del pedido de salida** (siempre bajo el lock `inventory-document:Order:{id}`):

1. Liberar exige que la fila de `document_stock_states` esté `Reserved` y la pasa a `HandedToOutbound` (método de dominio nuevo
   `DocumentStockState.HandToOutbound`, que sólo parte de `Reserved`, como `MarkReceivedByWms`). Desde ahí, el consumidor sólo atiende
   `cancelled` (y, nuevo, marca `edited`, §5.8).
2. Asignar cantidad `a ≤ q` de una línea cierra la reserva de demanda de esa línea y **reabre una de demanda por el resto `q − a`**
   (si hay resto). Así lo que no se pudo apartar por ubicación **sigue visible como demanda** y el resumen de stock no se «desreserva»:
   `reservado = asignado + demanda restante = q`, siempre. Las líneas que el inventario básico apartó (lote o serie, sin reserva de
   demanda) se asignan igual: la fuente de lo que se asigna es la **foto del pedido**, no las reservas de demanda.
3. La asignación es una fila `Open` con `location_id`, `lot_id` y la cantidad. Escribir en `stock_balances.reserved` pasa **por el
   ledger** (D-11): una sola mano sobre los saldos, con el mismo orden de bloqueos.

**El ledger gana dos capacidades (cambio de arquitectura, §9):**
- Una entrada de movimiento puede declarar que **lleva una reserva** (`LedgerEntry.CarriesReservation`): en la misma sentencia por clave,
  el origen baja `on_hand` y `reserved`, el destino sube ambos, y el guard pasa de `on_hand + delta >= reserved` a
  `on_hand + delta >= reserved − carried`. Es lo que necesita el `Replenish` (§5.5) y, sin cambios, el `Pick` de T6: la reserva viaja con
  la mercancía (DA-21) sin dejar ni un instante `on_hand < reserved`.
- Un lote sin movimientos que sólo **aparta o libera** (`ReservationShifts`): `reserved + s`, con `on_hand >= reserved + s` y `reserved + s >= 0`.
  Es la asignación y la liberación.
- Las dos van en la misma pasada ordenada por `StockKeyComparer` (no hay otro orden de bloqueo) y con la cola de cambios de saldo como
  último bloqueo, como hoy. La forma exacta del SQL (extender `DebitAsync` y el crédito) queda al constructor y se prueba con
  `TwoBatchesOverTheSameMixedLotKeysInOppositeOrderNeverDeadlock` ampliada con reservas.
- `Reservation` gana operaciones de dominio para la asignación: `OpenLocated`, `TravelTo(locationId)` (la fila conserva su id al viajar),
  `Split(quantity)` (una confirmación parcial deja un resto en origen) y las `Close`/`Consume` que ya tiene.

**Lo que T5 decide sobre T6 y no más:** el viaje de la reserva queda como capacidad del ledger y la prueban los `Replenish`; si T6 prefiere
consumir la reserva al tomar y marcar lo que está en la mano con otro estado de stock en vez de viajar, el ledger sigue sirviendo y no se
rehace nada.

### 5.4 Asignación (`IPickAllocationStrategy`)

SQL determinístico, sin lógica en el handler. **Plan, bloqueo en orden, revalidación, aplicación:** (1) la estrategia lee candidatos sin
bloquear y arma un plan por línea; (2) los saldos del plan se bloquean **en el orden del ledger** y se vuelve a verificar
`on_hand − reserved ≥ cantidad`; (3) si algo cambió, se replanifica (máximo 3 vueltas, después `wms.outbound.allocation_contended`, 409,
reintentable); (4) se aplica con el ledger (§5.3). Nunca se bloquea en el orden de preferencia: reabriría los deadlocks.

**Candidatas a picking:** saldo `Available` del **dueño del pedido**, ubicación física (no virtual), `allows_picking`, `status = Active`
(ni `Blocked` ni `Counting`), bodega del pedido, `on_hand − reserved > 0`.

**Orden:**
- Variante con `TracksExpiry`: **FEFO**, `lot.expiration_date` ascendente (nulos al final), luego `lot.manufactured_at`, luego `location.path`.
- Si no: **FIFO**, `lot.manufactured_at` ascendente (nulos al final), luego `lot.created_at`, luego `location.path`. La spec general dice «luego
  primer movimiento»: el saldo no guarda esa fecha y reconstruirla recorre las particiones del ledger, así que T5 no la calcula (D-12).
- Sin lote (todo el stock del inventario básico) el orden cae a `path`, que es la serpentina que T6 necesita.
- Una variante con lote que no cabe en una sola clave se reparte en varias asignaciones de la misma línea. Una línea nunca mezcla dueños.

**Lo que falta en picking pero hay en reserva:** si la suma asignable en picking no cubre la línea, la estrategia busca el resto en
**ubicaciones de reserva** (físicas, `Active`, `allows_storage`, sin `allows_picking`, `Available`, mismas reglas de lote y orden) y
genera un `Replenish` (§5.5). Lo que ni ahí alcanza queda `Short`. **Una línea de servicio (`ProductKind` distinto de `Physical`) o sin variante no entra al
pedido de salida.**

**Resultado de una línea:** `Allocated` (todo en picking), `Awaiting` (parte llega por reabastecimiento), `Short`. Una `WmsDomainException`
determinista (ubicación bloqueada, perfil) **no se lanza**: la línea queda `Short` con el motivo en el log y la métrica, igual que el
filtro de líneas del consumidor (inventario básico §5.2).

**Reintentos:** `POST /outbound-orders/{id}/allocate` es idempotente: vuelve a correr la estrategia sólo sobre lo que falta (`requested −
allocated − awaiting`). Cuando llega stock después, **nadie reintenta solo** en T5 (D-10).

### 5.5 `Replenish` por demanda

- Una tarea **por línea del pedido de salida** que necesita reposición, con una línea de tarea por cada clave de reserva de donde se saca.
  Tipo `Replenish`, `source_type = OutboundOrder`, `source_id` = id del pedido de salida, `created_by = Guid.Empty`, nace `Ready` (el supervisor puede retenerla
  como cualquier tarea). Fábrica `WarehouseTask.CreateReplenish`, copia de `CreateCount`.
- Política de tipo (`TaskTypePolicy`, una prueba recorre todos los métodos): prioridad base **8** (la de la reposición de emergencia, §6.2), lease 15 min,
  destino fijo (`AllowsDestinationOverride = false`), `ConfirmsByCount = false` (cierra con `confirm` y `short`), permiso `wms.putaway.perform`
  (`TaskTypePermissions.For`, como dice el diseño §6.2). Motivo de movimiento: `MovementReason.Replenish` (valor nuevo; la columna guarda el
  nombre y no tiene `CHECK`; si el constructor prefiere no tocar el enum, `InternalMove`).
- **Un paso, no dos (D-6).** La tabla de §6.2 dice dos pasos, pero `HANDLING`, `quantity_taken` y `NeedsRecovery` son de T6. Una reposición es una
  línea reserva a picking: en un paso, si la tarea se abandona lo confirmado ya está en picking y lo pendiente sigue en reserva, sin
  stock en mano. T6 puede subirla a dos pasos sin tocar el contrato.
- **La asignación en reserva y su viaje.** Al planear, lo que sale de reserva queda **asignado en el bin de reserva** (así otro pedido no lo
  toma) y el `task_lines.reservation_id` apunta a esa asignación. Al confirmar la línea, **una sola llamada al ledger** mueve
  `(reserva) → (picking elegido)` con `CarriesReservation`: la asignación viaja al bin de picking y desde ahí cuenta como asignada en
  picking. El bin de picking destino lo escoge la estrategia al planear (el primero con `allows_picking` y capacidad que ya guarde la
  variante, si no el de mejor `putaway_priority`); el operario no lo cambia.
- **Cierre.** Un `OutboundReplenishClosedHook` (`ITaskClosedHook`, registrado primero) recalcula las líneas del pedido afectadas:
  `quantity_awaiting` baja lo confirmado y `quantity_allocated` sube lo que llegó. Si la reposición quedó corta o se canceló, vuelve a correr
  la estrategia sobre lo que falta (otro `Replenish` desde otra reserva, o `Short`). El estado del pedido sale de `Recompute`.
- **El pedido se cancela antes de reponer:** el `Replenish` se cancela con el pedido (§5.8). Una línea ya confirmada queda en picking
  (el stock llegó donde se pidió), y su asignación se libera.

### 5.6 Prioridades y hambre (riesgo del diseño de T1)

**El defecto, verificado.** `TaskPriority.Score` suma como mucho `+3` de envejecimiento (`AgingCap`) y `Move`/`Count` parten de 3: **6 como
techo**, siempre por debajo de un `Pick` nuevo (7) y de un `Replenish` (8). Sólo un corte vencido (`due_at`, hasta +4) o la bandera urgente
(+10) los sube, y T1 no da `due_at` a esos tipos. Con picks continuos, un `Move` o un `Count` **nunca se atiende**. T5 lo agrava: el
reabastecimiento y el pick suben el tráfico de prioridad alta.

| Opción | Garantía | Costo |
| --- | --- | --- |
| **A. Envejecimiento sin tope (recomendada)** | Una espera acotada para todo: un `Move` (3) iguala a un pick nuevo (7) a los 80 min, a un `Replenish` nuevo (8) a los 100 min y a un pick urgente (17) a los 280 min | Cambia el orden que T1 y T2 ya entregaron; el «no le gana a un corte» del tope deja de valer: un `Count` de 3 h (3 + 9 = 12) iguala a un pick vencido de 20 min (7 + 1 + 4 = 12) |
| B. Cupo por tipo: de cada N reclamos de una persona, uno va al tipo más rezagado | Reparte por tipo, no por antigüedad | Estado por operario (cuenta de reclamos), el SQL deja de ser una sola ordenación y no hay una fórmula que el tablero muestre en `effectivePriority` |
| C. `due_at` obligatorio con SLA por tipo | Los cortes mandan y el tramo (+4) sube lo atrasado | Un SLA por tipo (¿4 h? ¿8 h?) que nadie ha decidido, configuración nueva, y tareas viejas sin `due_at` |

**Propuesta:** quitar el tope (`AgingCap`) y dejar el paso de 20 min. `TaskPriority.Score` y el `LEAST(3, …)` del SQL de `LockNextCandidateAsync`
cambian juntos (`TaskCandidateQueryTests` los amarra) y `effectivePriority` sigue saliendo de la misma función. Es el primer corte de
T5 y no depende de nada (T5.0). Se prueba con un `Move` viejo contra picks nuevos en la consulta de candidatas.

### 5.7 Dependencias, `Blocked` y el punto único de cierre

- **Tabla `wms.task_dependencies (tenant_id, task_id, depends_on_task_id)`**, plana: una tarea espera a N. Clave primaria `(task_id,
  depends_on_task_id)`, ambos FK con cascade, `CHECK (task_id <> depends_on_task_id)`, índice por `depends_on_task_id`.
- **Estado `Blocked`** (nace en el `CHECK` de `status`) y columna `blocked_reason` (`WaitingReplenishment`, `WaitingPicks`) con
  `CK_tasks_blocked (status <> 'Blocked' OR blocked_reason IS NOT NULL)`. Una tarea puede **nacer** `Blocked` (`WarehouseTask.CreateBlocked(...)`) o pasar de
  `Planned`/`Ready` a `Blocked`. Sale del pool (`IX_tasks_pool` ya filtra `Ready`/`Assigned`) y no se puede reclamar, retener, publicar ni
  asignar; sí se cancela, se cambia su prioridad o se cancela una línea. Eventos nuevos `Blocked` y `Unblocked`. `AllowedActions` de
  `Blocked`: `ChangePriority`, `Cancel`, `CancelLine`.
- **Punto único de cierre: `TaskClosedNotifier`.** Hoy lo llaman dos caminos; T5 agrega un **tercero**, la cancelación del pedido (§5.8), y **debe
  pasar por él**. Un gancho nuevo `UnblockDependentsHook` (el **último** registrado, después de los de proceso) corre en la misma transacción:
  1. Para cada dependiente `Blocked` de la tarea que cierra, mira sus otras dependencias **excluyendo la tarea que cierra** (su nuevo estado
     todavía no está guardado) y cuenta las que no son terminales.
  2. Si todas son `Done`, `Unblock` (`Blocked → Ready`, `released_at = ahora`, evento `Unblocked`).
  3. Si alguna fue `Cancelled`, el dependiente **se queda `Blocked`** y deja un evento `Blocked` con el detalle «dependencia cancelada»: no se libera lo
     que esperaba algo que no va a llegar. El proceso dueño (el pedido, §5.5; T6 para `Pick`) decide qué hace con ella.
- **Sin carrera entre dos cierres.** Dos dependencias de la misma tarea que cierran a la vez, cada una creyendo que la otra sigue abierta,
  dejarían al dependiente `Blocked` para siempre. Regla nueva de bloqueos: **la tarea, luego sus dependientes (por id), luego los saldos.**
  `OperatorLineRunner` y `SupervisorTaskActions` toman, justo tras bloquear la tarea y **antes** del ledger, `IWarehouseTaskRepository.LockDependentsAsync`
  (nuevo), sólo si el tipo puede tener dependientes (`TaskTypePolicy.CanHaveDependents`: `Replenish` hoy, `Pick` con T6). Los demás tipos no pagan
  la consulta extra. Entra a `.claude/rules/wms.md` con el orden de bloqueos.
- **Qué prueba T5 sin `Pick`:** el primer dependiente real llega en T6. T5 construye el mecanismo y lo prueba con un dependiente de
  prueba creado por el repositorio (§10, T5d); T6 sólo suma el tipo (D-7).

### 5.8 Anulación del pedido y cambios en Quotations (inbox)

- **No hay inbox nuevo.** `quotations.order.cancelled.v1` ya llega por `wms.inbox_messages` al `WmsInventoryEventsProcessor`. La fila de la
  máquina cambia: `(HandedToOutbound, OrderCancelled) → CancelOutbound` (hoy `Release`). El aplicador llama `IOutboundCancellation.CancelBySourceAsync`
  en la misma transacción y bajo el mismo lock `inventory-document:Order:{id}`.
- **Qué hace `CancelBySourceAsync`:** pasa el pedido de salida a `Cancelled`, libera **todas** sus asignaciones y su demanda restante
  (`reserved` baja por el ledger), cancela sus tareas abiertas (`Replenish` hoy; `Pick` con T6) **por el sistema y por el
  `TaskClosedNotifier`**, y deja `document_stock_states` en `Released`. Lo que T6 ya hubiera tomado vuelve con `Move` de devolución: T6 lo
  suma, T5 no tiene nada en la mano.
- **La cancelación del supervisor** (`POST …/cancel`) hace lo mismo con el actor humano. Si el pedido ya está `Cancelled`, es idempotente.
  Una anulación que **gana la carrera** (el evento llega antes de que el supervisor libere): la fila queda `Released` y liberar responde 422
  `wms.outbound.stock_state_invalid`.
- **`edited` sobre un pedido liberado (D-9).** La máquina agrega `(HandedToOutbound, OrderEdited) → MarkSourceChanged` y el aplicador pone
  `outbound_orders.source_changed_at` y sube `source_version`. **No cambia lo asignado** (la comparación al empacar sigue siendo de T7, DA-07):
  sólo avisa al supervisor con una bandera (`sourceChanged`) horas antes de que el empaque lo descubra. Cuesta una sentencia en un consumidor
  que ya existe. `HandedToOutboundOnlyListensToCancel` cambia por esto.
- **`prepared` manual desde la consola de un pedido ya liberado:** el consumidor no hace nada (el stock sale al despachar, T7), pero Quotations
  congelará el pedido y T7 no podrá prepararlo con `WmsPacking`. **Riesgo abierto para T7**, no se resuelve acá (§12, riesgos).

### 5.9 Convivencia con tiempo real, con T4 y con los ajustes por tenant

- **Avisos en vivo (`WmsUnitOfWork`, rama `feature/wms-realtime-fcm`).** T5 **no toca `WmsUnitOfWork`**: crea y cambia tareas por
  `IWarehouseTaskRepository.Add` y por los métodos del agregado dentro de la transacción del hecho, que es lo que el `ChangeTracker` de ese
  diseño observa. Un `Replenish` nace `Ready`, sin asignado y no urgente: por la tabla §4.2 de ese spec sólo dispara `wmsWarehouseTasksChanged`
  al tópico de la bodega, **una vez por commit** aunque el consumidor cree varias. El paso `Blocked → Ready` es un cambio de estado de
  `Status`: su tabla no lo nombra, y **conviene que sume `Blocked ↔ Ready` a la lista del tópico de bodega** (propuesta para quien
  integre esa rama; no la edito). El consumidor corre en un worker sin petición: la prueba `CreatingAReplenishInTheConsumerPublishesOneWarehouseNotice`
  la ejecuta cuando esa rama esté en `develop`.
- **Ajustes por tenant.** T5 **no usa ni agrega nada a `/wms/settings` ni a `wms.tenant_settings`**: sus reglas son filas por fuente
  (`wms.outbound_rules`), no una columna de ajuste. Pero el choque que encontré entre T4 y la rama de tiempo real sí hay que resolverlo antes de
  mergear las dos (§14): dos `GET`/`PUT /wms/settings` con permisos y cuerpos distintos y dos tablas por tenant (`wms.settings`, `wms.tenant_settings`).
  **Recomiendo una sola tabla (`wms.settings`, la de T3a, con la columna `urgent_free_task_push` agregada por esa rama) y un solo recurso**,
  con un permiso (el de T4, `wms.warehouse.manage`, o `wms.task.manage` para esa columna, decisión de quien integre). Las reglas de salida
  quedan aparte porque su cardinalidad es otra (varias filas por tenant).
- **T4.** No hay dependencia dura. T5 usa el estado `Available` en ubicaciones de picking y reserva; si T4 está apagado (la recepción lo
  está por defecto), todo el stock sigue en la ubicación general del inventario básico, que es de picking: la asignación funciona igual.
  Un efecto a conocer: mientras T4 lo encienda sin T5 y las ventas descuenten de la general con saldo negativo, esa ubicación puede quedar sin
  stock asignable aunque el total de la bodega alcance; es el D-6 de T4, no de T5.

## 6. Flujos

### 6.1 Liberar a mano
`POST /outbound-orders` (IK) → permiso y módulo → transacción → lock `inventory-document:Order:{orderId:N}` → leer la fila de estado
(`Reserved`, si no 422 `wms.outbound.stock_state_invalid` con `{ state }`) → `IWmsOrderReader.GetAsync` (pedido `Open` y `NotPrepared`, si no
422 `wms.outbound.order_not_releasable`; no existe en el tenant: 404 `wms.outbound.source_order_not_found`) → **comparar versión**: si `Order.Version`
del pedido es mayor que `state.LastVersion`, el consumidor todavía no aplicó un cambio del pedido: 409 `wms.outbound.order_event_pending`,
reintentable (liberar con una foto vieja apartaría de menos o de más) → bodega del tenant, activa (403 si es ajena, 422
`wms.outbound.warehouse_invalid` si está inactiva) → crear `OutboundOrder` con las líneas físicas con variante → `HandToOutbound` → si la
regla de la fuente es `Rules`, asignar (§5.4) en la misma transacción → recibo IK → auditoría `wms.outbound.released` → guardar.
Un pedido ya liberado y no cancelado: 409 `wms.outbound.already_released` con `{ outboundOrderId }`.

### 6.2 Liberar solo
Dentro del aplicador, tras `Reserve` (§5.1): regla de la fuente `Auto` → mismo cuerpo que 6.1 sin el permiso, la comparación de versión
(el evento es la versión) ni el recibo IK; actor sistema; la clave de idempotencia es la del mensaje del inbox más la versión.

### 6.3 Asignar
`POST /outbound-orders/{id}/allocate` `{ version }`: lock del documento → cargar el pedido de salida (`Pending` o `Short`; otro estado, 422
`wms.outbound.invalid_transition` con `{ from, action }`) → estrategia sólo sobre lo que falta → `Recompute` → crear los `Replenish` y sus
asignaciones en reserva (numerar con `task-seq` **antes** del ledger) → ledger → auditoría `wms.outbound.allocated` → guardar.

### 6.4 Confirmar un `Replenish`
Por el molde de `OperatorLineRunner`, con una adición: tras bloquear la tarea, bloquea sus dependientes (§5.7); la acción hace **una** llamada
al ledger con `CarriesReservation`; el cierre pasa por `TaskClosedNotifier` (el gancho del pedido recalcula, el de dependientes libera).

### 6.5 Cancelar
Supervisor (`POST …/cancel`) o evento (§5.8): una sola ruta de dominio, `OutboundCancellation`, con orden **documento → tareas (por id) → saldos
(ledger) → cola**.

### 6.6 Orden de bloqueos (resumen)
`task-member` (operario) → `inventory-document:Order` → fila de la tarea → sus dependientes (por id) → `count-key` → numeraciones
(`incident-seq`, `task-seq`, `adj-seq`) → saldos (orden del ledger) → cola de cambios de saldo.

## 7. Contrato HTTP nuevo (todo bajo `/api/v1/tenants/{tenantId:guid}/wms`)

Convenciones: enums por nombre, cantidades en unidad base, 403 nunca 404 por tenant ajeno, versión en el cuerpo, FluentValidation en cada
cuerpo (422 `validation.failed` con el mapa `errors`), `IK` = `Idempotency-Key`. Todos los códigos y rutas de esta sección son **propuesta** hasta que
el owner apruebe el spec.

```
GET  /outbound-rules                   [wms.outbound.manage]  → { items: OutboundRuleDto[5] }   // siempre las cinco fuentes
PUT  /outbound-rules/{source}          [wms.outbound.manage]  { releaseMode, allocationMode, warehouseId?, version } → 200 OutboundRuleDto
GET  /outbound-orders/releasable?search&page&pageSize   [wms.outbound.manage] → { items: ReleasableOrderDto[], page, pageSize, totalCount }
POST /outbound-orders                  IK [wms.outbound.manage]  { orderId, warehouseId, dueAt? } → 201 OutboundOrderDto
GET  /outbound-orders?warehouseId&status&source&search&page&pageSize   [wms.document.read] → { items: OutboundOrderSummaryDto[], page, pageSize, totalCount }
GET  /outbound-orders/{id}             [wms.document.read]    → OutboundOrderDto
POST /outbound-orders/{id}/allocate    [wms.outbound.manage]  { version } → 200 OutboundOrderDto
POST /outbound-orders/{id}/cancel      [wms.outbound.manage]  { reason, version } → 200 OutboundOrderDto
```

```
OutboundRuleDto        { source, releaseMode: "Manual"|"Auto", allocationMode: "Rules"|"Supervisor", warehouseId, warehouseName,
                         isDefault, version }                      // isDefault y version 0 cuando no hay fila: el PUT con version 0 la crea
ReleasableOrderDto     { orderId, orderNumber, source, customerName, carrierName, orderDate, lineCount, version,
                         stockState }                              // stockState = el de document_stock_states ("Reserved", "None", ...): la pantalla
                                                                    // sabe por qué un pedido no se puede liberar y no recorre el enum del servidor
OutboundOrderSummaryDto{ id, orderId, orderNumber, source, status, warehouseId, warehouseName, customerName, carrierName,
                         lineCount, quantityRequested, quantityAllocated, quantityAwaiting, quantityShort, dueAt,
                         releasedVia, releasedAt, sourceChanged, version }
OutboundOrderDto       { ...summary, cancelReason, allowedActions: ["Allocate","Cancel"],
                         lines: [{ id, orderLineId, position, variantId, variantCode, productName, baseUom,
                                   quantityRequested, quantityAllocated, quantityAwaiting, quantityShort, lineStatus,
                                   allocations: [{ locationId, locationCode, lotId, lotCode, expiresOn, quantity,
                                                   kind: "Pickable"|"Reserve" }] }] }
```

- **BFF.** `quantityShort`, `lineStatus`, `allowedActions` y los totales los calcula el servidor: la pantalla no puede saber qué falta sin
  conocer reservas, reposiciones y el enum. Las colecciones de tamaño fijo viajan completas (`OutboundRuleDto[5]`). `allocations[].kind` dice
  si lo apartado está en picking o en reserva esperando reposición; el DTO lo explica en su comentario.
- `GET /tasks` y `GET /tasks/summary` ganan, sin cambiar rutas: el tipo `Replenish`, el estado `Blocked` (`byStatus` ya viaja completo, también en cero:
  suma la fila) y `blockedReason` en `TaskDto`/`TaskSummaryDto`. Es contrato HTTP que cambia (campo y valores nuevos): lo cubre este spec.
- **Permiso nuevo `wms.outbound.manage`** («Gestionar pedidos de salida y sus reglas»), categoría `Bodegas`, riesgo `medium`, con política en
  `AddAuthorization` (sin ella el síntoma es 500, no 403) y sólo en `admin`; D-8 decide si entra a la plantilla «Supervisor de bodega».
- **Auditoría atómica** (`IWmsAuditRecorder`, misma transacción): `wms.outbound.released` (con `releasedVia` y la fuente), `wms.outbound.allocated`,
  `wms.outbound.cancelled`, `wms.outbound_rule.updated` (valor anterior y nuevo). Lo automático audita con actor `System`.

**Códigos de error nuevos** (todos `wms.outbound.*`; los de tareas, reservas y ledger llegan tal cual)

| Código | HTTP | Cuándo |
| --- | --- | --- |
| `wms.outbound.not_found` | 404 | Pedido de salida inexistente en el tenant |
| `wms.outbound.source_order_not_found` | 404 | El pedido de Quotations no existe en el tenant |
| `wms.outbound.order_not_releasable` | 422 | El pedido no está `Open` y `NotPrepared`; extensiones `{ status, fulfillmentStatus }` |
| `wms.outbound.stock_state_invalid` | 422 | La fila de inventario básico no está `Reserved`; extensión `{ state }` |
| `wms.outbound.already_released` | 409 | Ya hay un pedido de salida no cancelado de ese pedido; extensión `{ outboundOrderId }` |
| `wms.outbound.order_event_pending` | 409 | El pedido cambió en Quotations y el inventario aún no aplicó el cambio; reintentable |
| `wms.outbound.allocation_contended` | 409 | Tres vueltas de la estrategia sin lograr un plan estable; reintentable |
| `wms.outbound.invalid_transition` | 422 | Acción que el estado no admite; `{ from, action }` |
| `wms.outbound.warehouse_invalid` | 422 | Bodega inactiva o sin ubicaciones de picking que asignar |
| `wms.outbound.rule_invalid` | 422 | Regla `Auto` sin bodega resoluble (ni indicada ni principal activa) |

## 8. Migraciones (todas aditivas; los `Down` borran lo que el `Up` crea)

**`AddOutboundOrders`:** `outbound_orders`, `outbound_order_lines`, `outbound_rules` (§5.1-§5.2), `IX_outbound_orders_warehouse_status`
`(tenant_id, warehouse_id, status)` y el índice único parcial por `order_id`; ampliar `CK_document_stock_states_*` no hace falta (`HandedToOutbound` ya está).
**`AddOutboundTasks`:** `tasks.blocked_reason` y `CK_tasks_blocked`; ampliar `CK_tasks_type` (`Replenish`) y `CK_tasks_status` (`Blocked`);
`task_lines.reservation_id` (FK a `reservations`, `RESTRICT`); `task_dependencies`; índice de `reservations` por `(demand_type, demand_id)` ya existe
(`IX_reservations_demand`). Sin tocar el ledger partido ni `stock_movements`.
**Despliegue.** Sólo expande: ninguna fila vieja deja de valer. Un pod anterior ve filas `Replenish` o `Blocked` que no conoce y las salta
(`KnownTaskValues` filtra el barrido y el tablero, y `CK_tasks_*` se ampliaron antes). Orden: migrar, desplegar pods, y recién entonces encender
una regla en una empresa. Marcha atrás: dejar las tablas, apagar las reglas (una fila `Manual`/`Supervisor` o borrarla) y cancelar a mano los
pedidos de salida abiertos; sus asignaciones se liberan con la cancelación. La asignación de `reserved` sólo la escribe el ledger nuevo: revertir el
código con asignaciones abiertas deja `reserved > 0` sin quien lo libere, así que **antes de revertir se cancelan todos los pedidos de salida**.

## 9. Cambios de arquitectura y pruebas de arquitectura

Lo que **no** cambia (verificado): `WmsLayerTests.DomainAreasOnlyDependDownwards` (`Outbound` ya existe y sólo ve `Inventory` y `Warehousing`;
`Replenish` vive en `Tasks`), `ApplicationOnlyReferencesTenancyAmongTheModules` y `NoLayerReferencesTheModulesBehindThePorts` (el adaptador de
Quotations va en Bootstrapper, como `WmsPurchaseOrderReader`), `MultiReplicaInventory` (sin worker ni estado nuevo: el consumidor ya está clasificado),
`TheDbContextExposesNoSetForLedgerTables` (no se agrega `DbSet` de saldos) y `OnlyTheLedgerConstructsMovements`.

Lo que **requiere autorización del owner** antes del merge (cada una, por separado):

1. **El ledger escribe `stock_balances.reserved`** (`LedgerEntry.CarriesReservation` y `ReservationShifts`, §5.3). Sigue habiendo un único escritor de
   saldos (RNF-12, ADR-03) pero su contrato crece, y con él el guard de `DebitAsync`. Ninguna prueba de arquitectura lo marca; **lo declaro yo.**
   Alternativa: un segundo escritor (`IStockAllocator`), que rompe la regla y que desaconsejo (D-11).
2. **Permiso nuevo `wms.outbound.manage`:** `CompositionRootTests` (definición y política por cada constante). Si el owner acepta D-8, además se modifica el
   conjunto exacto de `TheWarehouseTemplatesCarryExactlyTheAgreedPermissionsAndRequireTheWmsModule` (la «autorización nueva» que O-7 exige para que una plantilla
   traiga un permiso más).
3. **`TaskPriority` y el SQL de `LockNextCandidateAsync`** (§5.6): cambia el orden de lo que T1 y T2 entregaron; modifica `TaskPriorityTests` y
   `TaskCandidateQueryTests`. No es una prueba de arquitectura, pero es una regla del motor y se muestra al aprobar el spec.
4. **`DocumentStockMachine`** (§5.8): dos filas nuevas en `HandedToOutbound` (`CancelOutbound`, `MarkSourceChanged`); cambia
   `DocumentStockMachineTests.HandedToOutboundOnlyListensToCancel`.
5. **Contrato HTTP sin spec aprobado:** todo §7 y los campos nuevos de tareas; este documento es ese spec.
6. **Referencia nueva entre módulos:** ninguna de proyecto; el puerto `IWmsOrderReader` lo implementa Bootstrapper sobre `IOrderRepository`.
7. **`CatalogVariantUsageChecker`** (regla `sql-entre-modulos`): lee además `wms.outbound_order_lines` por nombre de columna (una variante con una línea de pedido
   de salida no terminal no se borra, DA-37). Se amplía `StockProbeTests` con su hermana y la regla se actualiza.

Pruebas de arquitectura que **se amplían sin cambiar sus aserciones:** `CompositionRootTests` (handlers y puertos nuevos registrados, rutas con permiso con forma y
política, `IOutboundAutoRelease` e `IOutboundCancellation` resolubles), `TaskTypePolicyTests` (todos los métodos con `Replenish`) y `KnownTaskValues`.

## 10. Entrega en cortes (TDD: RED antes que GREEN, con salida literal)

T5 es grande: lo parto en **cinco cortes**, cada uno una rama, un merge a `develop` con `.\scripts\test-feature.ps1` en verde y su fila en
`docs/estado.md`. Orden por dependencias: T5.0 y T5a no dependen de nada; T5b necesita T5a; T5c, T5b; T5d, T5a (y T5b para el origen). El RED de un fallo de compilación no
levanta contenedores; la integración corre filtrada por nombre.

**T5.0 · Hambre de prioridades** (sin migración)
- Unitarias (`TaskPriorityTests`): `AgingHasNoCap`, `AnOldMoveEqualsAFreshPickAfterEightyMinutes`, `AnOldCountOutranksAFreshReplenishAfterOneHundredMinutes`, `UrgentStillOutranksAging`, `AgingNeverSubtracts`.
- Integración (`TaskCandidateQueryTests`): `AnOldMoveIsOfferedBeforeAFreshPick`, `TheSqlWeightsMatchTheDomainWeights`.

**T5a · Reserva por ubicación en el ledger** (sin HTTP; migración `AddOutboundTasks` parcial: `task_lines.reservation_id`)
- Unitarias: `ReservationOpenLocatedKeepsLocationAndLot`, `ReservationTravelKeepsItsId`, `ReservationSplitLeavesTheRestAtOrigin`, `LedgerEntryCarryingAReservationNeedsAnOpenOne`.
- Integración (`InventoryLedgerPostingTests` o clase nueva `InventoryLedgerReservationTests`): `ReservingRaisesReservedAndNeverAboveOnHand`, `ReleasingLowersReserved`,
  `AMoveCannotTakeWhatIsReserved` (`wms.stock.reserved`), `ACarriedReservationMovesWithTheStockInOneStatement`, `AReservationNeverLeavesOnHandBelowReserved`,
  `TwoBatchesWithReservationsInOppositeOrderNeverDeadlock`, `ASaleDebitCannotEatAnAllocation` (el de `SaleDebitTests` con asignación).
- Unitarias de la estrategia pura: `FefoPicksTheEarliestExpiryFirst`, `FifoPicksTheOldestManufacturedFirst`, `NoLotFallsBackToLocationPath`, `SkipsBlockedAndCountingLocations`,
  `NeverMixesOwners`, `SplitsALineAcrossLotsAndLocations`, `ReserveStockComesAfterPickingStock`.

**T5b · Pedido de salida y asignación a mano** (migración `AddOutboundOrders`, permiso `wms.outbound.manage`, HTTP de §7 menos reglas)
- Unitarias: `OutboundOrderStatusIsDerivedFromLines`, `ReleaseNeedsPhysicalLinesWithVariant`, `HandToOutboundOnlyFromReserved`.
- Integración (`Outbound/…`): `ReleasingAnOrderCreatesTheOutboundOrderAndHandsTheDocument`, `ReleasingTwiceIs409AndTheSameKeyReplays`, `ReleasingAnOrderTheInventoryAlreadyTookOutIs422`,
  `ReleasingWithAPendingOrderChangeIs409`, `ReleasingAPreparedOrderIs422`, `ConvertingKeepsTheDemandRemainderAsDemand`, `LinesTheBasicInventorySkippedAreAllocatedFromTheSnapshot`,
  `AllocateIsIdempotentAndOnlyFillsWhatIsMissing`, `ShortLineStaysVisibleInTheSummary`, `CancelReleasesEveryAllocation`, `ForeignTenantIs403InEveryOutboundRoute`,
  `OutboundActionsAreAuditedAtomically`, `ServiceLinesNeverEnterTheOutboundOrder`, `ForeignWarehouseIs403`.
- Adaptador: `OrderReaderResolvesTheRealQuotationsSchema` (contra el esquema migrado, como `ReceivingModeReaderTests`).

**T5c · Reglas por fuente, liberación automática y anulación por evento** (sin migración nueva; `outbound_rules` va en `AddOutboundOrders`)
- Unitarias: `NoRuleMeansManualAndSupervisor`, `AutoReleaseNeedsAResolvableWarehouse`, `MachineHandedToOutboundCancelsTheOutbound`, `MachineHandedToOutboundMarksSourceChangedOnEdit`.
- Integración: `GetRulesReturnsAllFiveSourcesWithDefaults`, `PutRuleWithVersionZeroCreatesIt`, `PutRuleWithAStaleVersionIs412`, `AnAutoRuleReleasesInTheSameTransactionAsTheReservation`,
  `AnAutoRuleOfAnotherSourceDoesNotRelease`, `AutoReleaseWithRulesAllocatesAndWithSupervisorLeavesItPending`, `AutoReleaseOfAWholesaleApprovedOrder`,
  `AnAllocationFailureNeverParksTheReservation`, `ACancelledEventReleasesAllocationsAndCancelsTheTasks`, `ACancelledEventBeforeTheReleaseWinsTheRace`, `AnEditedEventFlagsSourceChanged`,
  `AutoReleaseIsAuditedWithTheSystemActor`.

**T5d · Reabastecimiento, dependencias y `Blocked`** (migración `AddOutboundTasks` restante)
- Unitarias: `ReplenishPolicyCoversEveryMethod`, `BlockedTaskCannotBeClaimedHeldOrAssigned`, `UnblockNeedsEveryDependencyDone`, `ACancelledDependencyKeepsTheTaskBlocked`, `CreateBlockedRequiresAReason`.
- Integración: `AnAllocationShortInPickingCreatesAReplenishAndKeepsTheReserveAssigned`, `ConfirmingAReplenishMovesTheAllocationToPicking`, `AShortReplenishReallocatesTheRest`,
  `CancellingTheOrderCancelsItsReplenish`, `EveryClosingPathReleasesDependents` (confirmar la última línea, faltante, cancelar la tarea, cancelar la última línea, cancelación del pedido),
  `TwoDependenciesClosingAtOnceNeverLeaveTheDependentBlocked`, `AClosingTaskLocksItsDependentsBeforeTheLedger`, `BlockedTasksAreNotInThePoolOrTheOldPodsBoard`,
  `TheBoardCountsBlockedEvenAtZero`, `CreatingAReplenishInTheConsumerPublishesOneWarehouseNotice` (cuando `feature/wms-realtime-fcm` esté en `develop`).

Cada corte actualiza `.claude/rules/wms.md` (y `sql-entre-modulos.md` el de `CatalogVariantUsageChecker`) **en el mismo merge**.

## 11. Contrato para la consola (W3, `qep-frontend`)

El backend entrega una tarjeta `[frontend]` por corte mergeado (`qcode-dev-ai:entregar-al-otro-repo`); este documento fija lo que la pantalla puede asumir.
- **Pantallas:** (1) «Pedidos por preparar» (`/outbound-orders/releasable`) con «Liberar a bodega» y la bodega a elegir; (2) lista y ficha de pedidos de salida
  con totales, líneas, asignaciones por ubicación y lote, y las acciones que traiga `allowedActions` (la pantalla no deduce el estado: pinta lo que el
  servidor dice); (3) «Reglas de salida» con las cinco fuentes siempre presentes.
- **Qué dibuja cada estado:** `Pending` con regla `Supervisor` muestra «Asignar»; con reposición en curso, la línea dice «Esperando reposición»
  (`lineStatus = Awaiting`); `Short` muestra la cantidad que falta (`quantityShort`) y el reintento por `allocate`.
- **Bandera `sourceChanged`:** el pedido cambió en Quotations después de liberarlo; no cambia lo apartado.
- **Tablero de tareas:** `Replenish` es un tipo nuevo, `Blocked` un estado nuevo y `blockedReason` llega en cada tarea; ninguno cambia las rutas.
- **Errores que la pantalla debe saber leer:** `wms.outbound.order_event_pending` y `wms.outbound.allocation_contended` (reintentar), `wms.outbound.already_released`
  (ofrecer abrir el existente con `outboundOrderId`) y el 422 de `validation.failed` con `errors` para el formulario de reglas.
- **Lectura tolerante:** un valor de `status`, `type` o `lineStatus` desconocido se pinta genérico (T6 y T7 amplían los enums).

## 12. Decisiones del owner (con recomendación)

Cada una dice qué se recomienda y por qué. Hasta que conteste, el corte que dependa de la decisión no se implementa.

1. **D-1. Un solo modelo de reservas: demanda y asignación, convertidas al liberar (§5.3).** Recomiendo **sí**. Es lo que el inventario básico ya construyó y mergeó, el
   estado `HandedToOutbound` está esperando esto, y lo que no se pueda apartar por ubicación sigue visible como demanda. La alternativa es reservar por ubicación
   desde que nace el pedido (enfoque B): cada venta y cada `Move` desde la ubicación general fallaría con `wms.stock.reserved` aunque nadie decidiera liberar.
2. **D-2. Qué significa «asignar» en O-2.** Lo leo como **asignar stock** (la estrategia FEFO/FIFO, automática o a pedido del supervisor). Asignar la **tarea a una persona** ya
   lo cubren el pull con prioridad («Siguiente tarea», que es el reparto por reglas) y el `assign` manual del supervisor. Recomiendo dejarlo así en T5 y, si el owner quiere
   un tercer interruptor («las tareas de este pedido nacen en el pool o retenidas para que el supervisor las reparta»), sumarlo después como columna aditiva `task_mode` con
   default `Pool`. Tampoco hay asignación manual fina (escoger bin y lote por línea): recomiendo no incluirla.
3. **D-3. Forma de las reglas: una fila por (empresa, fuente), con bodega como destino, no como llave.** Recomiendo **sí**, con default `Manual`/`Supervisor` y sin sembrar filas. Por
   bodega exige un criterio de enrutamiento que no existe (qué pedido va a qué bodega); sin él, dos reglas por bodega no sabrían cuál aplicar.
4. **D-4. La liberación automática corre en el consumidor del inventario básico, en la misma transacción.** Recomiendo **sí**: orden garantizado, lock ya tomado, ningún worker
   nuevo. La alternativa (un worker que barre pedidos `Reserved`) agrega un worker por clasificar y no ordena contra la reserva. El costo es un mensaje más largo y que una falla de
   infraestructura reintente la reserva también; por eso una línea sin stock nunca lanza.
5. **D-5. Hambre de prioridades: envejecimiento sin tope (§5.6).** Recomiendo **A**, con los números de la tabla, porque es la única opción sin estado nuevo ni configuración
   que nadie ha decidido. Cambia el orden que T1 y T2 ya entregaron y el «no le gana a un corte» desaparece: un `Count` de 3 h iguala a un pick vencido de 20 min. Las alternativas son
   un cupo por tipo (B) o `due_at` obligatorio con SLA por tipo (C).
6. **D-6. `Replenish` de un paso en T5.** Recomiendo **sí**: es lo que permite construir T5 sin `HANDLING` ni `NeedsRecovery` (T6), y es más seguro (nunca hay stock en mano). Se aparta de
   la tabla de §6.2, que dice dos pasos. La alternativa es subir `HANDLING` y la recuperación a T5, que lo convierte en T6.
7. **D-7. Construir dependencias y `Blocked` ahora, con el primer dependiente real en T6.** Recomiendo **sí**, como corte propio (T5d): toca el núcleo del motor (estado, `CHECK`,
   gancho de cierre, orden de bloqueos) y conviene revisarlo sin la lógica del `Pick` encima. La alternativa es moverlo a T6 y dejar T5 sin esa parte de la tarjeta.
8. **D-8. Permiso nuevo `wms.outbound.manage` y su entrada a la plantilla «Supervisor de bodega».** Recomiendo **permiso nuevo**: liberar y cancelar pedidos de clientes no es lo
   mismo que mover tareas, y DA-15 ya lo nombró. Cuesta una autorización para modificar la prueba de plantillas, y la plantilla sólo llega a tenants nuevos (a los demás se
   les agrega en la consola de roles). La alternativa es reutilizar `wms.task.manage`: sin cambios en plantillas, a costa de mezclar permisos.
9. **D-9. Marcar `sourceChanged` cuando `edited` llega a un pedido liberado.** Recomiendo **sí**: una sentencia en un consumidor existente, y el supervisor lo ve horas antes de
   que el empaque (T7) lo descubra por versión (DA-07). La alternativa es no hacer nada hasta T7.
10. **D-10. Reintento de lo que quedó sin stock: manual en T5.** Recomiendo **sí**: el supervisor pulsa «Asignar» cuando llega mercancía. Un reintento automático es un worker (o un
    efecto del putaway y de la recepción) que no pide la tarjeta; el cross-docking de T8 ya cubre «lo recibido va al pedido que lo espera».
11. **D-11. El ledger escribe `reserved` (§9, punto 1).** Recomiendo **extender el ledger**, para que siga habiendo un solo escritor de saldos y un solo orden de bloqueo. La alternativa,
    un `IStockAllocator` aparte, funciona pero crea dos escritores y obliga a repetir `StockKeyComparer` y la cola.
12. **D-12. FEFO/FIFO por datos del lote, sin «primer movimiento».** Recomiendo aceptarlo: el saldo no guarda esa fecha y calcularla recorre el ledger partido. Con lote, FEFO por
    vencimiento y FIFO por `manufactured_at`; sin lote, por `path` de ubicación.
13. **D-13. Sin numeración propia del pedido de salida.** Recomiendo **sí**: la pantalla muestra el número del pedido de Quotations y no hay otro lock de numeración. La
    alternativa es un `OUT-yyyyMMdd-NNNN` por tenant, con el costo de `task-seq` otra vez.
14. **D-14. `due_at` del pedido de salida.** El código no tiene una fecha de entrega confiable por pedido. Recomiendo que la ponga, opcional, el supervisor al liberar a mano, y que la
    liberación automática no la ponga (el tramo de urgencia de las tareas nace sin corte). La alternativa es leerla de la transportadora, que hoy no la trae.
15. **D-15. Anular desde la consola un pedido ya liberado.** Hoy Quotations anula sólo pedidos sin preparar, y el evento llega (§5.8). Recomiendo que T5 lo **admita** y cancele
    todo. Lo que sigue sin respuesta: el «Preparar» manual de la consola sobre un pedido liberado congela el pedido y T7 no podrá prepararlo con `WmsPacking`. Recomiendo resolverlo en T7
    (ahí está `Order.Prepare`), no acá.

## 13. Al criterio del constructor

La forma exacta del SQL de `CarriesReservation` y de `ReservationShifts`; los nombres de índices y tablas; la forma de los records de DTO; cómo se arma el plan de
la estrategia (una sola consulta por variante o una por línea); la métrica y el log de líneas `Short`; el bin de picking destino de un `Replenish` cuando la variante no tiene
ninguno; el nombre de `IOutboundAutoRelease`/`IOutboundCancellation`; si `MovementReason.Replenish` es valor nuevo o se reutiliza `InternalMove`.

## 14. Lo que no pude verificar

- No corrí build ni pruebas (es un spec): todo lo que digo del código lo leí, no lo ejecuté.
- No leí entero `InventoryLedger.cs` (sólo el guard de `DebitAsync` y el upsert de venta) ni `StockKeyComparer`: que el delta de `reserved` entre limpio en las dos sentencias
  es una expectativa, no un hecho.
- No leí `WmsUnitOfWork`, `NextTask`, `TaskEndpoints` ni `WarehouseTaskDtoComposer` completos; asumo que `blockedReason` entra a los DTO sin cambiar las rutas.
- No verifiqué si algún informe o vista lee `reservations` o `stock_balances.reserved` y sufriría al escribirse por primera vez (la reconciliación de saldos, `BalanceReconciliation`,
  no menciona `reserved`).
- De los specs hermanos leí T4 (§5.1, §5.6-§5.9, §8, §11) y el de tiempo real (§1-§4.10); no leí lo demás ni sus implementaciones. El **choque de `/wms/settings` entre T4 y tiempo
  real** lo vi en los textos, no en código mergeado: hay que confirmarlo con quien los integre.
- No leí el frontend, `qep-android` ni la tarjeta de Trello `hHxFmVuE`: el alcance salió del encargo, del diseño general y de `docs/estado.md`.
- Es propuesta mía, y no está en el código: todos los códigos `wms.outbound.*`, las rutas de §7, el valor `MovementReason.Replenish`, `blocked_reason` y sus valores,
  `TaskTypePolicy.CanHaveDependents`, las columnas de `outbound_orders` que no están en el diseño general (`customer_name`, `carrier_name`, `source_changed_at`, `released_via`),
  el tope de tres vueltas de la estrategia y la regla de que una dependencia cancelada deja `Blocked` a su dependiente.
- Riesgos que quedan abiertos y no resuelvo acá: un ajuste de conteo que baje un saldo con asignación abierta falla con `wms.stock.reserved` (es el freno funcionando, pero el supervisor
  necesitará soltar la asignación; `cancel` + `allocate` lo cubre, y una acción de «reasignar» es candidata para T6); una anulación que llega con `Pick` en la mano es de T6.
