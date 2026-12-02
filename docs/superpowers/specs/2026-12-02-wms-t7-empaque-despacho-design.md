# WMS T7: empaque en placas, alistamiento y despacho

Fecha: 2026-12-02. Repo: `qep-backend`. Rama: `feature/wms-t7-empaque` (desde `develop` `b8ac24693`, que ya trae T6). Estado: **borrador,
pendiente de aprobación del owner** (cambia contrato HTTP, el ledger, el núcleo de tareas y suma un consumidor en Quotations; ver §11 y §13).

Fuentes: diseño del WMS `docs/superpowers/specs/2026-11-26-wms-tareas-y-operaciones-design.md` (§6.1, §6.2, §7.6-§7.8, §8.2, §9.2, §13 DA-06,
DA-07, DA-15, DA-21, DA-24, §13.1 O-3, O-4), arquitectura `2026-10-31-wms-arquitectura-design.md` §16.2 (D-12, unidad logística), inventario
básico `2026-11-27-inventario-basico-design.md` §5.1 y §5.7, T5 `2026-11-28-wms-t5-pedidos-de-salida-design.md` §5.8 y D-15, T6
`2026-11-29-wms-t6-picking-design.md` y su plan `docs/superpowers/plans/2026-12-01-wms-t6-picking.md` (V-1 a V-25), las reglas
`.claude/rules/wms.md`, `sql-entre-modulos.md`, `build-y-despliegue.md` y el código de `develop` `b8ac24693`. Ante discrepancia gana el código.

Vocabulario (decisión del owner, 2026-11-26): la `HandlingUnit` se llama **Placa** en todo texto que vea una persona. El código y el contrato
siguen diciendo `HandlingUnit` / `handlingUnitId`. Acá «caja» y «placa» son lo mismo: una `HandlingUnit` de tipo `Box`.

## 1. Pedido literal

Descripción de la tarjeta (<https://trello.com/c/UxXTIbwK>), copiada tal cual:

> Corte T7: rol de ubicación `Packing`, tarea `Pack` con cajas como `HandlingUnit`, `Stage`, despacho (SK), detección de `ORDER_CHANGED` por
> `version` del pedido, y eventos hacia Quotations con su consumidor.
> Decisiones del owner (2026-11-26): O-3: el pedido queda «Preparado» al cerrar el empaque, y ahí sale el stock una sola vez (confirma DA-06).
> El despacho registra la salida física sin volver a descontar. O-4: despacho parcial configurable por empresa, apagado por defecto (DA-24).
> Choque con inventario básico (resolver en la spec): Inventario básico descuenta cuando Quotations publica `order.prepared`
> (https://trello.com/c/CW22v9pI). Si el WMS marca `Prepared` al empacar y además mueve el stock en su ledger, se descuenta dos veces. Hace
> falta marca de origen o modo por bodega.
> Fuentes: Spec docs/superpowers/specs/2026-11-26-wms-tareas-y-operaciones-design.md §7.6–§7.8, DA-06, DA-07, DA-24. Desbloquea: T8, A4 de la
> app y W3 del frontend.

Caso de campo que T6 dejó para T7 (D-12 de T6, aprobada el 2026-11-29), del encargo: «Producto equivocado enviado desde picking»: empaque
recibe un producto distinto al pedido; la línea se bloquea, nace una novedad ligada al pick y a su operario, y una sola tarea devuelve lo
equivocado —pasando por control si hay duda— y trae lo correcto. T6 dejó la trazabilidad (evento `LineTaken` con operario y lote).

Nota sobre «rol de ubicación `Packing`»: **ya existe** (T6, D-1). T7 no lo crea; lo usa (§4).

## 2. Intención

Que un pedido de salida `Picked` (T6) se **verifique y empaque en placas** en la estación, quede **Preparado** en Quotations sin que el
inventario básico lo descuente otra vez, se **aliste** en un carril y se **despache** con un escaneo por placa, con la reserva viajando con la
mercancía hasta que sale (DA-21) y con la salida del inventario ocurriendo **una sola vez**. Que el empaque detecte el cambio del pedido en
Quotations, el faltante, el sobrante y el producto equivocado, y que el owner pueda despachar parcial por empresa (O-4).

## 3. Metas, no-metas, anti-metas

**Metas**
- Agregado `HandlingUnit` (placa) y su tabla, con lo que la arquitectura dejó pendiente en el ledger (§5.3): quitar la guarda temporal,
  bloquear la placa antes que los saldos y verificar «una placa, una ubicación».
- Tipo de tarea `Pack` (verificar y empacar en placas), uno abierto por pedido, que nace cuando el pedido llega a `Picked` (§5.4).
- Cierre del empaque con la comprobación de `ORDER_CHANGED` (§5.5), el estado `Packed` y el evento `wms.outbound.packed.v1` (§5.6).
- Consumidor en Quotations que marca el pedido `Prepared` con `origin = WmsPacking` (§5.6).
- Tipo `Stage` (placa → carril), estado `Staged` (§5.7).
- Despacho SK con permiso `wms.shipment.dispatch`, salida del ledger a `CUSTOMER`, reservas consumidas, placas cerradas, estado `Shipped`
  y `wms.shipment.dispatched.v1` (§5.8).
- Despacho parcial por empresa, apagado por defecto (§5.9, O-4).
- Faltante y sobrante en empaque, producto equivocado con su tarea de cambio, y cancelación con mercancía en empaque o en el carril (§5.10-§5.12).
- Resolver el «choque» con el inventario básico con evidencia del código (§5.2).

**No-metas**
- Placas anidadas (palet de cajas), SSCC y registro en `wms.identifiers` (§16.2 regla 2 y 4 de la arquitectura; D-9).
- Partir la carga de un pedido en dos despachos (vehículo sin espacio, `LOAD_SHORT` por placas) (D-12).
- `DamagedInHandling` en empaque y `LOST_HANDLING_UNIT` en el carril (D-23).
- Devoluciones de cliente después del despacho (§7.10 del diseño general).
- Cross-docking (T8).
- Que Quotations haga algo con el despacho (D-14).

**Anti-metas**
- Un pedido que se descuenta dos veces (inventario básico y ledger del WMS) o ninguna.
- Mercancía empacada o en el carril que cuenta como disponible para otro pedido (DA-21).
- Una placa con saldo en dos ubicaciones, o una placa `Closed` con saldo.
- Una decisión sobre el pedido tomada por el estado de una tarea y no por cantidades (regla de T6 en `wms.md`).
- Un pedido `Prepared` en Quotations con líneas distintas de lo empacado sin que nadie lo haya decidido.

## 4. Lo que existe hoy (verificado en `develop` `b8ac24693`)

| Qué | Dónde | Hecho |
| --- | --- | --- |
| Tipos de tarea | `Modules.Wms.Domain/Tasks/WarehouseTaskType.cs`; `CK_tasks_type` en `Infrastructure/Persistence/WarehouseTaskModel.cs:32` | `Move`, `Count`, `Putaway`, `Replenish`, `Pick`. No hay `Pack`, `Stage` ni otro. |
| Política por tipo | `Domain/Tasks/TaskTypePolicy.cs:11-88` | `DefaultPriority`, `LeaseDuration`, `AllowsDestinationOverride`, `MovementReasonOf`, `ConfirmsByCount`, `DestinationStatus`, `CanHaveDependents` (sólo `Replenish`, `:74-79`; el comentario dice que `Pick` cambiaría «cuando llegue el `Pack`»), `IsTwoStep` (sólo `Pick`). |
| Tipo nuevo exige además | `Domain/Tasks/TaskAssignmentMode.cs:40-44`, `Domain/Tasks/AssignmentRules.cs:40-44`, `Application/Tasks/TaskTypePermissions.cs:10-16`, `KnownTaskValues.cs:12` | Modo por defecto, reglas, permiso del tipo, `CK_task_assignment_modes_type` y el filtro de valores conocidos (`wms.md`, «Un tipo de tarea nuevo necesita»). |
| Línea de tarea | `Domain/Tasks/WarehouseTaskLine.cs:16`; `WarehouseTaskModel.cs:141-157` | `variant_id` obligatoria; **no hay `handling_unit_id`** (el diseño general §6.1 lo dejó previsto con `CK (variant_id IS NOT NULL OR handling_unit_id IS NOT NULL)`). |
| Tope de líneas | `Domain/Tasks/WarehouseTask.cs:10` | `MaxLines = 100`. `CreatePick` en `:266`, `CreateBlocked` en `:233`, `HasStockInHand` en `:327`, `CloseIfFinished` en `:1354`. |
| Un `Pick` abierto por pedido | `Infrastructure/Persistence/WmsDbContext.cs:52` | `IX_tasks_open_pick`; `OutboundPickPlanner` es la única autoridad sobre él (`wms.md`). |
| Pedido de salida | `Domain/Outbound/OutboundOrder.cs`, `OutboundEnums.cs:7-34`, `OutboundModel.cs:28,74-75` | Estados `Pending, Allocated, Short, Cancelled, Picking, Picked`; líneas con `requested`, `allocated`, `awaiting`, `picked`. No hay `Packed`, `Staged`, `Shipped` ni cantidad empacada. `Recompute` (`:203-220`) deriva el estado de las líneas; `ApplyPicked` (`:237-252`); `MarkSourceChanged` (`:294-304`) sube `SourceVersion` y fija `SourceChangedAt`. `AllowedActions` (`:144-149`): `Picked` sólo admite `Cancel`. |
| Rol `Packing` | `Domain/Warehousing/LocationRole.cs:20`; `Application/Outbound/OutboundPackingStations.cs:6-13` | Existe desde T6 (D-1). Una bodega sin estación activa no recibe pedidos a mano (D-14 de T6). `Shipping` existe (`LocationRole.cs:8`). |
| Unidad logística en el ledger | `Domain/Inventory/StockKey.cs:9-15`, `StockMovement.cs:30-36`, `Infrastructure/Persistence/HandlingUnitDimensionSql.cs` | `handling_unit_id` ya es dimensión de la clave del saldo y del movimiento (D-12), siempre `NULL`. **No existe el agregado ni la tabla `wms.handling_units`**, ni FK. |
| Guarda temporal | `Infrastructure/Persistence/InventoryLedger.cs:40, 124-136` | `EnsureNoHandlingUnits` rechaza con `InvalidOperationException` toda entrada o `ReservationShift` con unidad que no sea un reverso: «Lo retira el corte que crea las unidades». |
| Reserva | `Domain/Inventory/Reservation.cs:78-178`; `InventoryLedgerModel.cs:155-183` | `location_id`, `lot_id`; **sin `handling_unit_id`**. `TravelTo(locationId)` exige **otra** ubicación (`:120-134`). `Consume()` (`:182`) existe. `LedgerReservationRules.EnsureCanCarry` compara ubicación, dueño, variante y lote del origen, no la unidad (`LedgerReservationRules.cs:29-36`). |
| Cancelación del pedido | `Application/Outbound/OutboundCancellation.cs:106-130` | Suelta cada asignación con una `StockKey` **sin unidad** (`:110-111`). Con reservas dentro de placas, el `ReservationShift` caería en la clave suelta y el ledger lanzaría (descuadre). Un `Pick` con mercancía en la mano hace `StopTaking` (`:86-90`); lo que estaba en empaque queda libre allá (T6 §5.9). |
| Freno de saldo negativo | `InventoryLedger.cs:73, 108-121` | Sólo una salida `Ship` con documento `Order` o `PosSale` puede dejar el origen bajo cero (`IsSaleDebit`). |
| Inventario básico: máquina | `Domain/Inventory/DocumentStockMachine.cs:9-10, 33-34, 50-55` | `OrderPrepared` descuenta **sólo** con `origin = Manual` («`WmsReceipt` y `WmsPacking` los lleva el WMS por su cuenta»). Con el documento en `HandedToOutbound` sólo atiende `cancelled` y `edited`; `prepared` no hace nada. Lo amarra `DocumentStockMachineTests.HandedToOutboundOnlyListensToCancelAndEdit` (`:154`) y `WmsPackingOriginIsIgnored` (`:147`). |
| Inventario básico: aplicador | `Application/Inventory/InventoryEventApplier.cs:80, 92, 95-97` | `TakeOut` descuenta de la principal a `CUSTOMER`; `CancelOutbound` cancela el pedido de salida; `MarkSourceChanged` (comentario: «la comparación contra lo empacado es de T7»). |
| Origen del `prepared` en Quotations | `Modules.Quotations.Application/IQuotationLifecycleEventPublisher.cs:46-48, 62-68` | `OrderEventOrigins.WmsPacking` **ya existe** («`WmsPacking` (T7) ya descontó por su lado»); `OrderEventContractTests.cs:260-264` fija el payload. |
| `Order.Prepare` | `Modules.Quotations.Domain/Order.cs:1579-1588` | Exige `Open` y no preparado (`order.order.already_prepared`, `OrderStateErrors.cs:16`); sube `Version`. `PrepareOrderHandler` (`Application/PrepareOrder.cs:23-41`) publica `prepared` con `Manual`, registra historia y auditoría, y aplica el archivado automático. |
| `Order.Version` | `Order.cs:476`, `:1553`, `:1574`, `:1587` | Sube en **toda** mutación: pagos, preparación, notas. `SaveOrderEdits.cs:176-182` publica `edited` sólo si cambiaron líneas. |
| Lector del pedido | `Application/Outbound/IWmsOrderReader.cs:17-31, 49-56` | `GetAsync` devuelve `Version` y las líneas (`LineId`, `VariantId`, `Quantity`, `IsPhysical`). |
| Quotations como consumidor | — | **No consume ningún evento** del outbox: no tiene `ClaimedOutboxConsumer` ni inbox (lo tienen Pipeline, Purchases, Shopify, Storage, Wholesale, Messaging, Identity). |
| Precedente WMS → otro módulo | `Application/Inbound/InboundClosedEvent.cs`, `Purchases.Infrastructure/Messaging/WmsInboundEventsProcessor.cs`, `Purchases.Application/WmsInboundClosedApplier.cs` | `wms.inbound.closed.v1` y su consumidor en Compras: copia de `ClaimedOutboxConsumer`, efecto e inbox en la misma transacción, `origin = WmsReceipt`, ignora lo que no está `Confirmed`. |
| Permisos | `Application/WmsPermissions.cs:13-72` | No hay `wms.pack.perform` ni `wms.shipment.dispatch`; DA-15 (aprobada, O-7) los nombra para T7. `wms.pick.perform` existe (`:72`). |
| Novedades | `Domain/Control/IncidentType.cs`, `IncidentResolution.cs` | Hasta `ShortPick`. No hay `PackShort`, `PackOver`, `OrderChanged` ni `WrongItemPicked`. Resoluciones: `Accept`, `AcceptIntoStock`, `ReturnToSupplier`, `WriteOff`, `CompleteLot` (no hay `Adjust`). |
| Motivos de movimiento | `Domain/Inventory/MovementReason.cs` | `Pick`, `Ship`, `Replenish`… **No hay `Pack` ni `Stage`** (se guarda por nombre, sin `CHECK`). |
| Etiquetas | `Application/Warehousing/RenderLocationLabels.cs`, `WmsPorts.cs:302-310`, `Bootstrapper/WmsPdfGateway.cs` | Etiquetas de ubicación por `IWmsLabelRenderer` → `qcode-pdf`. Precedente para la etiqueta de la placa. |
| Ajustes por empresa | `Domain/Inbound/WmsSettings.cs:32-76`, `Api/SettingsEndpoints.cs:27-53` | Una fila por empresa con `PUT /settings/<área>` y `version` en el cuerpo. Sitio natural del interruptor de O-4. |
| Tiempo real | `Infrastructure/Realtime/WmsTaskNoticePlanner.cs` | Eventos `wmsTaskChanged`, `wmsWarehouseTasksChanged`, `wmsAvailabilityChanged`, `wmsOperatorsChanged`. **Ninguno de pedidos de salida.** Toda tarea que guarda por `IWmsUnitOfWork` avisa sola. |
| SQL entre módulos | `Bootstrapper/CatalogVariantUsageChecker.cs` | Cuenta líneas `Open` de tareas en estados por nombre y líneas de pedido de salida con `status <> 'Cancelled'`. |
| Despliegue de T6 | `docs/estado.md` fila «WMS T6» | Con corte (`Recreate` o cero réplicas), decisión del owner del 2026-12-01. |

## 5. Diseño

### 5.1 Enfoques para «dónde sale el stock»

O-3 dice «el pedido queda Preparado al cerrar el empaque, y ahí sale el stock una sola vez … El despacho registra la salida física sin
volver a descontar». En el WMS hay dos números distintos detrás de «salir»: lo **disponible** (lo que se puede vender o asignar) y lo
**físico** (`on_hand`, lo que está en la bodega).

| Enfoque | Qué pasa al cerrar el empaque | Qué pasa al despachar | Por qué sí o no |
| --- | --- | --- | --- |
| **A (recomendado, D-1): `Prepared` al empacar; el ledger saca la mercancía al despachar** | Quotations marca `Prepared` (`WmsPacking`); el inventario básico no hace nada (`HandedToOutbound`); el ledger mueve la mercancía suelta a la placa, con la reserva | `(carril, placa) → CUSTOMER`, motivo `Ship`, reservas `Consumed`: **la única salida del ledger** | Lo disponible ya bajó al liberar (la reserva de demanda, T5) y no vuelve a subir: para vender, el stock «salió» antes del empaque y no sale dos veces. Lo físico baja cuando la placa se va del muelle, que es la verdad del conteo del carril. Es lo que ya dicen §7.8 del diseño general («La salida del inventario ocurre aquí») y T5 §5.8 («el stock sale al despachar, T7») |
| B: el ledger saca a `CUSTOMER` al empacar | Salida del ledger | Ninguna salida; el carril y el despacho sólo mueven la placa en `handling_units` | Rechazado: la placa seguiría en la bodega sin saldo en el ledger; un conteo del carril daría diferencias, el alistamiento no tendría movimiento y la reserva no podría «viajar hasta el despacho» (DA-21) |

### 5.2 El «choque» con el inventario básico: ya está cerrado por dos guardas del código (D-2)

La tarjeta pide «marca de origen o modo por bodega». **La marca de origen ya existe y además hay una segunda guarda:**

1. **Estado del documento.** Liberar el pedido a la bodega pasa su fila de `document_stock_states` a `HandedToOutbound`
   (`DocumentStockState.HandToOutbound`). Con ese estado la máquina sólo atiende `cancelled` y `edited` (`DocumentStockMachine.cs:50-55`):
   un `prepared` —de cualquier origen— no descuenta. Lo fija `HandedToOutboundOnlyListensToCancelAndEdit`.
2. **Origen del evento.** Aunque el documento estuviera `Reserved`, `prepared` sólo descuenta con `origin = Manual`
   (`DocumentStockMachine.cs:33-34`); `WmsPacking` está declarado en Quotations (`IQuotationLifecycleEventPublisher.cs:67`) y lo fija
   `WmsPackingOriginIsIgnored`.

Por eso **no hace falta un modo por bodega**: el árbitro es la fila del documento, que es por pedido, y un pedido sólo llega al empaque si
se liberó (`HandedToOutbound`). Lo que T7 agrega para que no se reabra:

- El consumidor de Quotations publica `prepared` **siempre** con `WmsPacking` (§5.6).
- La única salida del ledger para un pedido de salida es la del despacho (§5.8), con documento `("OutboundOrder", id, línea)` y **no**
  `Order` (D-3): así no entra en `IsSaleDebit` (`InventoryLedger.cs:120-121`), conserva el freno de saldo negativo (una salida del WMS
  nunca deja un saldo bajo cero) y no se confunde en los reportes con el descuento del inventario básico, cuyo documento es `Order`.
- Pruebas que amarran la regla de punta a punta: `APackedOrderIsPreparedWithWmsPackingAndTheBasicInventoryDoesNotTakeItOut` y
  `DispatchIsTheOnlyLedgerExitOfAnOutboundOrder` (§10).

Riesgo heredado de T5 (D-15 de T5, abierto «para T7»): el «Marcar como preparado» manual de la consola sobre un pedido ya liberado. Con el
código de hoy **no descuenta** (`HandedToOutbound`), pero congela el pedido en Quotations antes de tiempo, y el consumidor de T7 lo encontraría
ya `Prepared`. T7 lo tolera (§5.6: un pedido ya preparado se ignora y se registra); bloquear el botón es D-15. Otro hueco heredado, que no
abre T7: un pedido de salida cancelado **en el WMS** deja la fila `Released` y el pedido `Open` en Quotations; si luego alguien lo prepara a
mano, nadie descuenta (`Released` + `prepared` no hace nada). Va en riesgos (§12).

### 5.3 La placa: agregado `HandlingUnit` y lo que el ledger necesita (D-8, D-9)

**Agregado** (área `Inventory`, junto a `StockBalance`; tabla `wms.handling_units`), según la arquitectura §16.2 recortada a lo que T7 usa:

| Columna | Nota |
| --- | --- |
| `id` uuid PK (v7), `tenant_id`, `warehouse_id` FK RESTRICT, `owner_id` FK RESTRICT | Un dueño por placa (regla 1 de §16.2) |
| `code` varchar(32) | `HU:` + id corto (§16.2 regla 4, D-9). `UNIQUE (tenant_id, code)` |
| `kind` varchar(16) | `Box` en T7 (`CHECK`; `Pallet` llega con T3b) |
| `status` varchar(16) | `Building → Active → Closed`. `Closed` es terminal y su código no se reutiliza |
| `current_location_id` uuid FK RESTRICT | Una placa, una ubicación |
| `source_type`, `source_id` | `OutboundOrder` y el id del pedido de salida (para recepción, T3b, será `Receipt`) |
| `created_by`, `created_at`, `closed_at`, `version` | |

Índices: `(tenant_id, current_location_id) WHERE status <> 'Closed'`; `(tenant_id, source_type, source_id)`.

**Estados en T7.** `Building`: la abrió el empacador en la estación; se le pueden meter y sacar unidades. `Active`: «Cerrar caja» con saldo;
ya no recibe ni suelta unidades en el empaque (sí se mueve entera). `Closed`: sin saldo (una `Building` cerrada vacía, o tras el despacho o
la devolución, que la vacían). Una placa que queda sin saldo se cierra **en la misma transacción** (regla 3 de §16.2).

**Lo que cambia en el ledger** (todo en `InventoryLedger`, cambio de arquitectura §11.3):
1. Se retira `EnsureNoHandlingUnits` (`InventoryLedger.cs:124-136`): lo dice su propio comentario.
2. **Bloqueo de la placa antes que los saldos:** toda entrada o `ReservationShift` con unidad toma `SELECT … FOR UPDATE` de sus filas de
   `wms.handling_units` **por id ascendente**, antes del primer saldo (arquitectura §6.3 y §843). Quien llama puede haberlas tomado antes
   (es idempotente dentro de la transacción).
3. **«Una placa, una ubicación»** al final del lote: ninguna placa del lote puede quedar con saldo `≠ 0` en dos ubicaciones, ni en una
   distinta de su `current_location_id` → 422 `wms.handling_unit.split_location` (código ya propuesto en la arquitectura §1526). Quien
   mueve la placa entera actualiza `current_location_id` antes de llamar al ledger.
4. **Una placa `Closed` no recibe** (`wms.handling_unit.closed`, 422) ni una `Active` recibe por empaque (`wms.handling_unit.not_building`;
   el ledger no lo sabe: lo valida el handler).
5. **La reserva viaja a la placa dentro de la misma ubicación.** Columna `reservations.handling_unit_id uuid NULL`; `Reservation.TravelTo`
   acepta otra ubicación **o** la misma con otra unidad (`TravelTo(locationId, handlingUnitId)`); `Split` copia la unidad;
   `LedgerReservationRules.EnsureCanCarry` compara también la unidad del origen; el `ReservationShift` con unidad deja de rechazarse. Sin
   esto, empacar sería mover `(PACK, suelto) → (PACK, placa)` y la asignación se quedaría en la clave suelta: `on_hand` bajaría por debajo
   de `reserved` y el ledger lanzaría.
6. `OutboundCancellation` (`:110-111`) y todo lector de asignaciones que arme una `StockKey` desde una reserva usan la unidad de la reserva.

`CatalogVariantUsageChecker` no cambia por la placa (lee `stock_balances` por `variant_id`).

### 5.4 Tarea `Pack`: generación y acciones del empacador (D-6, D-7, D-20)

**Política por tipo** (`TaskTypePolicy`; una prueba recorre todos los métodos con `Pack`):

| Método | `Pack` | `Stage` (§5.7) | `Exchange` (§5.10) |
| --- | --- | --- | --- |
| `DefaultPriority` | 5 (DA-10) | 6 (DA-10) | 7 (como `Pick`: corrige un pick) |
| `LeaseDuration` | 30 min (§6.2) | 15 min | 15 min |
| `AllowsDestinationOverride` | `false` | `false` (el carril se escoge al confirmar; no es un «override») | `false` |
| `MovementReasonOf` | `Pack` (**nuevo**) | `Stage` (**nuevo**) | `InternalMove` |
| `ConfirmsByCount` | `false` | `false` | `false` |
| `DestinationStatus` | `Available` | `Available` | el de la línea, salvo destino de rol `Quarantine` → `Quarantine` |
| `CanHaveDependents` | `false` | `false` | `false` |
| `IsTwoStep` | `false` | `false` | `false` |
| Permiso (`TaskTypePermissions`) | `wms.pack.perform` (**nuevo**) | `wms.pack.perform` (§6.2 del diseño general) | `wms.pick.perform` |
| Modo (`AssignmentModePolicy`), reglas | `Free`, `Default` | `Free`, `Default` | `Free`, `Default` |

**Generación: un `Pack` abierto por pedido, por cantidades y sin `task_dependencies` (D-6, D-7).** El diseño general (§7.6) decía que el
`Pack` nace `Blocked(WaitingPicks)` y se libera al entregar el último pick. El código de T6 cambió el supuesto: un pedido puede tener varios
`Pick` en serie (más de 100 líneas, faltantes que re-asignan) y ninguno usa dependencias (D-2 de T6). Propuesta: **`OutboundPackPlanner`**
(Application), única autoridad sobre el `Pack` de un pedido, bajo el candado `inventory-document:Order:{orderId:N}`:
- Corre al final de `deliver` a `Packing` (después de `ApplyPicked`), en el cierre de una `Exchange` (§5.10) y tras `accept-short` (§5.9).
- **Crea** el `Pack` cuando el pedido llega a `Picked` (todas las líneas activas con `picked ≥ requested − waived`, §5.9): `source_type =
  OutboundOrder`, `created_by = Guid.Empty`, `due_at` del pedido, `Ready`.
- **Agrega líneas** a un `Pack` abierto (cualquier estado no terminal) cuando llega mercancía nueva del pedido a empaque (repick tras un
  faltante, una `Exchange`): una línea por **fila de asignación suelta** del pedido en una estación `Packing` que ninguna línea abierta del
  `Pack` apunta (mismo criterio que `OutboundPickPlanner`). `from_location_id` = la estación de la fila, `to_location_id` = la misma, lote y
  `reservation_id` de la fila, `quantity_planned` = la fila. Tope 100 líneas; con un pedido de más de 100 filas sueltas en empaque, el resto
  lo crea el siguiente `Pack` al cerrar el primero (como D-3 de T6).
- Índice único parcial `IX_tasks_open_pack (tenant_id, source_id) WHERE type = 'Pack' AND status NOT IN ('Done','Cancelled')`.
- Quien llama ya tomó `task-seq` antes del ledger (`deliver` lo toma desde T6), así que numerar acá no rompe el orden de bloqueos.

**Acciones del empacador** (todas por `OperatorLineRunner` / `RunTaskAsync` y `TaskClosedNotifier`, mismo molde que T6: clave IK →
membresía → transacción → `task-member` → documento → fila de la tarea → carga → permiso del tipo → lease → DA-32 → acción → cierre →
componer → recibo → guardar):

1. **Abrir placa** (`POST /tasks/{id}/boxes`, por tarea): crea una `HandlingUnit` `Box` `Building` en la estación indicada (debe ser la
   `from_location_id` de alguna línea abierta del `Pack`, si no `wms.task.location_invalid`). Sin ledger. Evento de tarea
   `HandlingUnitOpened` (**nuevo**, con el id en `detail`).
2. **Empacar** (`POST /tasks/{id}/lines/{lineId}/pack`, por línea): `0 < quantity ≤ Remaining`, placa `Building` del mismo `Pack` y en la
   misma estación de la línea, lote igual al de la línea si lo fija. Dominio: `confirmed += q` (es un tipo de un paso), `Done` si llega a lo
   planeado, evento `LineConfirmed` con `detail = "pack:{handlingUnitId}"`. Ledger, **una** llamada: `(owner, estación, variante, lote,
   Available, suelto) → (owner, estación, variante, lote, Available, placa)`, motivo `Pack`, documento `("Task", packId, lineId)`,
   `carriesReservation = line.ReservationId`; viaje parcial: la línea sigue al resto (`FollowReservationRest`, que ya no mira el tipo).
   La app puede mandar una unidad por escaneo o la cantidad junta: el servidor no distingue.
3. **Desempacar** (`POST /tasks/{id}/lines/{lineId}/unpack`): el error de dedo antes de cerrar la placa. Sólo de una placa `Building`;
   `0 < quantity ≤` lo que esa línea metió en esa placa. Ledger inverso, con la reserva; `confirmed −= q`; la línea vuelve a `Open` si
   estaba `Done`. Evento `LineConfirmed` con cantidad negativa no existe: se usa `LineUnpacked` (**nuevo**).
4. **Cerrar placa** (`POST /tasks/{id}/boxes/{handlingUnitId}/close`): `Building` con saldo → `Active`; vacía → `Closed`. La respuesta trae
   el código para imprimir; la etiqueta sale por `POST /handling-units/labels` (§6.1), que también reimprime («falla la etiqueta: la caja se
   cierra; la reimpresión es aparte», §7.6). Evento `HandlingUnitClosed` (**nuevo**).
5. **Faltante** (`short`, la ruta de T2; D-20): en un `Pack`, `quantityFound` es lo que sí está (ya empacado o por empacar) y la línea queda
   `Short`; tipo declarable `PackShort` (**nuevo**; `IncidentCatalog.DeclarableOnShort("Pack")`). Lo que falta **se suelta** en la estación
   (`ReservationShift` negativo sobre la clave suelta de la estación con la fila del resto, `Reservation.Close`, `IDemandReservations.
   RestoreAsync`, `OutboundOrder.ReleaseAllocated`), nace un `Count` ciego de la estación (la diferencia la ajusta el conteo, DA-18) y se
   **re-asigna** con `OutboundAllocator` (segunda llamada al ledger, como el faltante de un `Pick`): el repick llega como líneas de un `Pick`
   y, al entregarse, como líneas del mismo `Pack`. Es el «repick (nueva línea en un `Pick`)» de §7.6.
6. **Sobrante** (`POST /incidents` con `type = PackOver`, la ruta de T2; D-21): sólo novedad y `Count` ciego de la estación. Sin `Move` de
   devolución: el ledger no tiene ese sobrante en ninguna clave (§7.6 lo pedía `PACK → bin`, pero no hay de dónde sacarlo); el conteo
   propone el ajuste y, aprobado, el supervisor lo mueve.
7. **Producto equivocado** (`POST /tasks/{id}/lines/{lineId}/wrong-item`): §5.10.
8. **Terminar el empaque** (`POST /tasks/{id}/finish`, por tarea): §5.5.

**Cierre del `Pack`.** No cierra solo al empacar la última unidad: cierra con `finish`, porque ahí se compara el pedido con Quotations y se
publica el evento. `finish` exige:
- todas las líneas cerradas (`Done` o `Short`);
- ninguna asignación **suelta** del pedido en estaciones `Packing` (todo lo del pedido en empaque está en placas) → si no,
  `wms.pack.loose_stock_left` (422, extensión `{ quantity }`);
- ninguna placa `Building` con saldo (las vacías se cierran solas) → `wms.pack.box_open` (422, `{ handlingUnitIds }`);
- ninguna novedad abierta que bloquee (`PackShort` resuelta por su `Count` no bloquea: la línea ya está `Short`; `WrongItemPicked` abierta
  sí, §5.10) → `wms.task.blocked_by_incident` (422, `{ incidentIds }`);
- y la comparación de §5.5.

Con todo eso, en una transacción: la tarea `Done`; `OutboundOrder.MarkPacked(by, now)` (estado `Packed`, `quantity_packed` por línea =
lo que el pedido tiene en placas, `packed_at`, `packed_by`); evento de integración `wms.outbound.packed.v1` (§5.6) por `IWmsEventPublisher`
en la misma transacción; y el `Stage` del pedido (§5.7), que numera (`task-seq`). `finish` **no** llama al ledger.

Un `Pack` abandonado (lease vencido) vuelve al pool como cualquier tarea de un paso: no hay stock en la mano (lo empacado está en la
placa, en la estación, en el ledger) y quien lo retome ve las placas abiertas en el `TaskDto`. No necesita `NeedsRecovery`.

### 5.5 `ORDER_CHANGED`: por las líneas del pedido, no por su `version` cruda (D-4, D-5)

DA-07 y la tarjeta dicen «por `version` del pedido». El código lo desaconseja: `Order.Version` sube en **toda** mutación —marcar el pago,
desmarcarlo, preparar, notas (`Order.cs:1553, 1574, 1587`)—, así que comparar la versión cruda bloquearía el empaque de cualquier pedido al
que le registraron el pago después de liberarlo. Propuesta (D-4):

1. En `finish`, `IWmsOrderReader.GetAsync` (ya trae líneas y `Version`) y se comparan **las líneas físicas** con la foto del pedido de
   salida: mismas líneas (`OrderLineId`), misma variante, misma cantidad. Una línea no física (servicio) no cuenta, como al liberar.
2. Si difieren, o el pedido ya no está `Open`/`NotPrepared` (lo anularon, lo archivaron, lo prepararon a mano), novedad `OrderChanged`
   (**nueva**; severidad alta, bloquea la tarea) con la versión vista y un resumen por línea en `note`, **guardada antes del `throw`**
   (precedente de `SyncConflict` y `CountVarianceFreshness`), y 422 `wms.outbound.order_changed` con `{ incidentId, orderVersion }`. El
   `Pack` queda en curso; un segundo `finish` con la novedad abierta responde lo mismo sin crear otra (la busca por tarea y tipo).
3. La bandera que ya existe (`source_changed_at`, puesta por `edited`, D-9 de T5) se muestra en el `Pack` como aviso temprano
   (`TaskDto.orderChanged`), pero **no decide**: el evento puede llegar tarde (outbox) y la lectura en `finish` es la verdad.
4. `version` se guarda en la novedad y en `outbound_orders.source_version` al resolver (trazabilidad, no criterio).

Resoluciones (`POST /incidents/{id}/resolve`, `wms.discrepancy.resolve`):
- **`Accept`** («seguir»): la foto se queda como está, `source_version` toma la versión vista y el siguiente `finish` pasa si Quotations no
  cambió **otra vez** (compara contra la versión aceptada **y** las líneas de ese momento, que se guardan en la novedad). Si el pedido ya no
  está `Open`/`NotPrepared`, `Accept` sólo cierra la novedad y el consumidor de Quotations ignorará el `packed` (§5.6).
- **`Adjust`** (**nueva resolución**, T7c; D-5): rehace la foto con las líneas de Quotations. Por línea: baja → lo que sobra de lo
  empacado o suelto se devuelve con un `Putaway` desde la estación (la placa se rompe, §5.11) y la asignación sobrante se libera; sube o es
  nueva → demanda nueva y `OutboundAllocator` (repick); quitada → línea `Cancelled` y devolución. El pedido vuelve a `Picking`/`Short`
  según cantidades y el `Pack` recibe o pierde líneas por `OutboundPackPlanner`.

### 5.6 `wms.outbound.packed.v1` y el consumidor en Quotations (D-13, D-15, D-16, D-25)

**Evento** (record en camelCase, como `InboundClosedEvent`; una prueba fija el contrato):

```
wms.outbound.packed.v1 {
  tenantId, outboundOrderId, orderId, orderNumber, warehouseId,
  packedAt, packedBy,                      // membresía que hizo finish
  orderVersion,                            // la versión de Quotations que vio finish (o la aceptada)
  partial,                                 // true si alguna línea se despacha con menos de lo pedido (§5.9)
  handlingUnitCount,
  lines: [{ orderLineId, variantId, requestedQty, packedQty }]
}
```

**Consumidor** (módulo Quotations; cada agente trabaja su repo, y Quotations es de este repo): `QuotationsWmsEventsProcessor` +
`WmsOrderPackedApplier`, copia de `WmsInboundEventsProcessor` / `WmsInboundClosedApplier` (Compras):
- Pedido `Open` y `NotPrepared` → `order.Prepare(new MemberId(packedBy), now)`, `PublishOrderPrepared(order, OrderEventOrigins.WmsPacking,
  now)` justo después de la mutación, historia `Prepared` y auditoría `quotation.order.prepared` firmadas por `packedBy`, y el archivado
  automático igual que `PrepareOrderHandler` (`OrderAutoArchive.Apply`; D-16). Todo y el inbox en la misma transacción.
- Pedido inexistente, no `Open` o ya `Prepared` (D-15) → se ignora y se registra (`Information`); nunca deshace nada.
- Un `partial = true` se prepara igual (D-13): Quotations no tiene preparación parcial (`OrderFulfillmentStatus` es `NotPrepared |
  Prepared`) y las cantidades viajan en el evento por si el owner pide mostrarlas.
- **Infraestructura nueva en Quotations** (D-25): no consume nada hoy, así que trae su `ClaimedOutboxConsumer` (sexta copia, como aceptó el
  pre-flight de mayorista fase 3), una tabla `quotations.inbox_messages` (migración del contexto de Quotations), un worker con timbre y su
  clasificación en `MultiReplicaInventory` (el reclamo con `claimed_until` es el mecanismo, como en Compras). Métrica de fallas y logs como
  `WmsInboundEventsProcessor`.

El evento `prepared` que publica Quotations vuelve al inventario básico del WMS y no hace nada (§5.2). Esa vuelta es la prueba de punta a
punta del «una sola vez».

### 5.7 Alistamiento: tarea `Stage` y estado `Staged` (D-24)

- `finish` crea **un `Stage` por pedido** con **una línea por placa `Active`**: `handling_unit_id` = la placa, `variant_id` **nulo**,
  `from_location_id` = la estación, `to_location_id` nulo (el carril se escoge al confirmar), `quantity_planned = 1` (una placa).
  Columna nueva `task_lines.handling_unit_id` y `CK_task_lines_subject`: `variant_id IS NOT NULL OR handling_unit_id IS NOT NULL` (lo que
  el diseño general §6.1 dejó previsto).
- **Confirmar** una línea (`confirm`, la ruta de hoy: `ConfirmTaskLineRequest` ya trae `ToLocationId` obligatorio y `OverrideReason`
  opcional, `TaskDtos.cs:293-301`): `fromLocationId` = la estación de la línea; `quantity = 1`; sin `overrideReason` (la línea no tiene
  destino planeado, así que escoger el carril no es un «override»); el destino, una ubicación de la bodega, física, `Active`, de rol
  `Shipping` (`wms.task.location_invalid`). La app escanea la placa para saber qué línea confirma; el cuerpo no cambia. Ledger, una llamada: una entrada por saldo de la placa `(estación, placa) → (carril, placa)`, motivo
  `Stage`, con la reserva de cada fila; antes, `HandlingUnit.MoveTo(carril)`. Carril lleno: se escanea otro (§7.7); los carriles no son por
  pedido (el despacho verifica por placa).
- `short` en un `Stage` (placa que no aparece): 422 `wms.task.invalid_transition` en T7 (`LOST_HANDLING_UNIT` queda fuera, D-23); el
  supervisor cancela la línea y despacha parcial si está habilitado, o busca la placa.
- Cuando el `Stage` cierra `Done`, el gancho `OutboundStageClosedHook` pasa el pedido a **`Staged`** (estado guardado, no derivado: las
  placas en el carril no se ven desde las líneas del pedido). Con algo cancelado, el pedido sigue `Packed`.

### 5.8 Despacho (SK) y salida del ledger (D-3, D-11, D-14)

`POST /outbound-orders/{id}/dispatch` con `wms.shipment.dispatch` (**nuevo**, DA-15), **SK**: la clave es
`outbound-order:{id}:dispatch:{version}` y el header se ignora (precedente `adjustment:{id}:post:{version}`); exige conexión.

Valida, en este orden: pedido `Packed` o `Staged` (D-11: se permite despachar desde la estación sin pasar por el carril, para bodegas
pequeñas; un `Stage` abierto se cancela en la misma transacción y sus líneas sin confirmar quedan `Cancelled`, sin stock movido); `version`;
`handlingUnitIds` es **exactamente** el conjunto de placas `Active` del pedido → si no, 422 `wms.outbound.dispatch_mismatch` con `{ missing,
extra }` (una placa de otro pedido es `extra`; la app ya la rechaza al escanear con `GET /handling-units/by-code`). No hay despacho de un
subconjunto de placas (D-12).

En una transacción, bajo el candado del documento: placas `FOR UPDATE` por id → **una** llamada al ledger con, por cada saldo de cada placa,
la entrada `(ubicación, Available, placa) → (CUSTOMER, Available, suelto)`, motivo `Ship`, documento `("OutboundOrder", id, líneaDelPedido)`,
y el `ReservationShift` negativo de su asignación sobre la misma clave de origen (`on_hand` y `reserved` bajan juntos); `Reservation.Consume`
(no `Close`); cada placa `Closed`; pedido **`Shipped`** con `shipped_at`, `shipped_by`, `carrier_name` (pisa el de la liberación si viene) y
`tracking_number`; evento `wms.shipment.dispatched.v1`; auditoría `wms.outbound.dispatched` (actor de la petición); recibo SK; guardar.

```
wms.shipment.dispatched.v1 {
  tenantId, outboundOrderId, orderId, warehouseId, dispatchedAt, dispatchedBy,
  handlingUnitCount, carrierName, trackingNumber, partial
}
```

Sin consumidor en T7 (D-14): queda el contrato para lo que el owner decida (guía en el pedido, aviso al cliente). La fila del inventario
básico se queda `HandedToOutbound` (no hay estado nuevo: nada más la toca).

### 5.9 Despacho parcial por empresa (O-4, D-12, D-13)

- **Interruptor:** columna `wms.settings.partial_dispatch_enabled boolean NOT NULL DEFAULT false`, ruta `PUT /settings/dispatch`
  (`wms.warehouse.manage`, `{ partialDispatchEnabled, version }`, `version = 0` crea la fila, como `/settings/receiving`). Sin fila: apagado.
- **Qué es «parcial» en T7:** despachar el pedido con **menos de lo pedido** porque una línea quedó corta (sin stock, o un faltante que no
  se pudo re-asignar). El supervisor lo decide sobre el pedido con `POST /outbound-orders/{id}/accept-short` (`wms.outbound.manage`,
  `{ version, note }`): exige el interruptor encendido (si no, 422 `wms.outbound.partial_dispatch_disabled`), el pedido en `Short` (o con
  alguna línea `Short`), **nada en la mano** del pedido (`quantityInHand = 0`; si no, 422 `wms.task.stock_in_hand`) y ningún `Replenish`
  abierto. Efecto: por línea, `quantity_waived = requested − (picked + asignado en bins de picking)`; lo que espera reposición se suelta;
  la demanda restante de lo renunciado **se cierra** (no se restaura: no se va a despachar); el pedido queda `partial = true` y recalcula
  (`Picked` si todo lo que queda ya llegó a empaque; si no, sigue `Picking` con su `Pick`). `OutboundPackPlanner` crea el `Pack` al llegar a
  `Picked`. Auditoría `wms.outbound.short_accepted`.
- **Qué no es parcial en T7:** partir la carga de placas en dos despachos (D-12). El despacho exige todas las placas.
- Con el interruptor apagado, un pedido `Short` sólo sale cancelando sus líneas cortas… que hoy no existe como acción: el supervisor espera
  stock (`allocate` de T5) o cancela el pedido entero. Va como pregunta en D-12.

### 5.10 Producto equivocado enviado desde picking (D-17, D-18, D-19)

**Detección** (`POST /tasks/{packId}/lines/{lineId}/wrong-item`, IK, `wms.pack.perform`): el empacador escanea un producto B donde la línea
espera A. Cuerpo: `scannedCode`, `variantId` (B, resuelto por la app con `scannable`/variantes), `lotId?`, `quantity`, `toControl` (la
«duda»: B va a cuarentena), `note?`, `photoFileIds?`. Si B es A, 422 `wms.task.not_a_wrong_item`.

**Por qué pasa** (verificado): `take` de T6 valida ubicación y lote, **no la variante** (`TakeTaskLineRequest`,
`Application/Tasks/TaskDtos.cs:305-311`: `LeaseToken, FromLocationId, LotId?, Quantity, OccurredAt, DeviceId`). El ledger cree que A llegó a la estación; físicamente llegó B, y A sigue en el bin del pick.

**En la misma transacción** (D-17):
1. Se encuentra el `Pick` y su operario sin columna nueva (como dejó T6 §5.12): la línea del `Pick` cuya asignación es la de la línea del
   `Pack` (la fila conserva su id al viajar), y su último `LineTaken` (miembro, celular, lote, hora del escaneo).
2. Novedad `WrongItemPicked` (**nueva**, bloquea la tarea): `source_task_id` = el `Pick`, `source_task_line_id` = su línea, `variant_id` =
   B, `expected` A en `note` estructurada, `location_id` = el bin del pick, `reported_by` = el empacador. El `IncidentDto` expone
   `pickedBy`/`pickedByName` (del `LineTaken`) para el tablero: «ligada al pick y a su operario».
3. **El ledger se corrige a lo que pasó**, una llamada: A `(estación, Available) → (bin del pick, Available)` con su reserva (vuelve a donde
   físicamente está), y B `(bin del pick, Available) → (estación, Available)` **sin** reserva (es lo que físicamente está en la estación).
   La línea del `Pack` no cambia de planeado: lo que tenía de A en la estación ahora está en el bin.
4. **Una sola tarea `Exchange`** (D-19; `source_type = OutboundOrder` para que tome el candado del documento, enlazada a la novedad por la
   columna nueva `incidents.follow_up_task_id`) con dos líneas, en este orden:
   - **Devolver B:** `estación → bin del pick` (o `→ QUAR`, estado `Quarantine`, si `toControl`: «pasando por control»), sin reserva;
   - **Traer A:** `bin del pick → estación`, con la reserva de A (como un `Replenish`, la asignación viaja).
   Un paso por línea (cada una con su destino; `deliver` de dos pasos no sirve porque tiene un solo destino).
5. Cuando la `Exchange` cierra `Done`, el gancho `ExchangeClosedHook` resuelve la novedad con `Accept` (sistema) y `OutboundPackPlanner`
   ve otra vez A suelto en la estación: la línea del `Pack` sigue. Si la línea «traer A» queda corta (A tampoco estaba), es un `ShortMove`
   con su `Count` y la asignación se suelta y re-asigna como el faltante de un `Pick` (repick); la novedad queda abierta para el supervisor.

**Cuando el ledger no respalda a B en el bin del pick** (D-18): si el paso 3 no puede mover B (`wms.stock.insufficient` o
`wms.stock.reserved`: B vino de otro bin), se mueve sólo A (vuelve al bin), la novedad nace igual con «origen de lo equivocado
desconocido», nace un `Count` ciego del bin del pick, y la `Exchange` lleva sólo la línea «traer A». B queda físicamente en la estación sin
saldo en el ledger hasta que el supervisor lo resuelva (lo encontrará el conteo de la estación, que se crea también). Es la única forma de no
inventar un origen.

### 5.11 Cancelación con mercancía en empaque o en el carril (D-22)

`OutboundCancellation` (la ruta única) gana dos cosas:
- suelta las asignaciones **con la unidad** de cada reserva (§5.3.6);
- si el pedido está en `Picked`, `Packed` o `Staged` (o tiene algo en estaciones o carriles), genera la devolución: **un `Putaway` por
  saldo** del pedido en estaciones `Packing` y en carriles `Shipping` (suelto o dentro de placas), con `source_type = OutboundOrder`, desde
  esa ubicación y, si estaba en una placa, con `task_lines.handling_unit_id` = la placa de origen. Confirmar mueve `(origen, placa) →
  (bin, suelto)` y la placa que queda vacía se cierra (regla 3 de §16.2). Reutiliza el sugeridor de T4 (`PutawaySuggester` al reclamar).
  Cubre también lo que T6 dejaba «libre en la estación» (T6 §5.9).
- Un `Pack` o un `Stage` abiertos se cancelan por el sistema (no tienen stock en la mano). Un pedido `Shipped` no se cancela (`AllowedActions`).

### 5.12 Fuera de T7 y por qué (D-23)

`DamagedInHandling` en el empaque y `LOST_HANDLING_UNIT` en el carril (cada uno mueve stock a otro estado o lo da de baja: corte de
novedades de salida, como D-15 de T6), placas anidadas, SSCC y `wms.identifiers` (D-9), partir un despacho (D-12), devoluciones de cliente.

### 5.13 Tiempo real, auditoría y eventos (D-26)

- **Avisos:** `Pack`, `Stage` y `Exchange` guardan por `IWmsUnitOfWork` y avisan solos. `WmsTaskNoticePlanner` decide por transición, no por
  tipo: nada nuevo, salvo que los eventos de tarea nuevos (`HandlingUnitOpened`, `HandlingUnitClosed`, `LineUnpacked`) son de avance
  (`ProgressOnly`, como `LineTaken`: no releen el tablero de la bodega). Antes de tocarlo, `WmsTaskNoticePlannerTests`.
- **Sin evento nuevo del hub para pedidos de salida** (D-26): la consola relee el pedido cuando llega `wmsWarehouseTasksChanged` (el `Pack`
  o el `Stage` cambiaron) y el despacho lo hace quien lo ve.
- **Auditoría atómica (`IWmsAuditRecorder`)**: `wms.outbound.dispatched`, `wms.outbound.short_accepted` y la resolución de `OrderChanged`
  (supervisor). El empaque y el alistamiento quedan en `task_events` y el ledger (DA-27).
- **Integración (outbox):** `wms.outbound.packed.v1` (§5.6) y `wms.shipment.dispatched.v1` (§5.8), en la misma transacción que su efecto.
- **Eventos de tarea nuevos** al final de `TaskEventKind` (desempate por ordinal): mismo riesgo de pods viejos que T5 y T6 (§8).

## 6. Contrato HTTP (todo bajo `/api/v1/tenants/{tenantId:guid}/wms`; **propuesta** hasta que el owner apruebe)

Convenciones: enums por nombre, cantidades en unidad base, 403 nunca 404 por tenant ajeno, `Idempotency-Key` en las acciones del operario
(IK), SK donde se dice, FluentValidation en cada cuerpo (422 `validation.failed` con `errors`), `version` en el cuerpo en las del supervisor,
textos en español colombiano tuteando.

### 6.1 Rutas nuevas

Operario (la ruta exige `wms.document.read`; el handler, el permiso del tipo de la tarea):

```
POST /tasks/{id:guid}/boxes                                  IK  [Pack]
     { leaseToken, locationId, occurredAt, deviceId }                                   → 201 TaskDto
POST /tasks/{id:guid}/lines/{lineId:guid}/pack               IK  [Pack]
     { leaseToken, handlingUnitId, lotId?, quantity, occurredAt, deviceId }             → 200 TaskDto
POST /tasks/{id:guid}/lines/{lineId:guid}/unpack             IK  [Pack]
     { leaseToken, handlingUnitId, quantity, occurredAt, deviceId }                     → 200 TaskDto
POST /tasks/{id:guid}/boxes/{handlingUnitId:guid}/close      IK  [Pack]
     { leaseToken, occurredAt, deviceId }                                               → 200 TaskDto
POST /tasks/{id:guid}/finish                                 IK  [Pack]
     { leaseToken, occurredAt, deviceId }                                               → 200 TaskDto | 422 wms.outbound.order_changed
POST /tasks/{id:guid}/lines/{lineId:guid}/wrong-item         IK  [Pack]   (T7c)
     { leaseToken, scannedCode, variantId, lotId?, quantity, toControl, note?, photoFileIds?, occurredAt, deviceId }
                                                                                        → 200 TaskDto
```

Placas:

```
GET  /handling-units/{id:guid}              [wms.document.read]   → HandlingUnitDto
GET  /handling-units/by-code?code=          [wms.document.read]   → HandlingUnitDto | 404 wms.handling_unit.not_found
POST /handling-units/labels                 [wms.pack.perform]    { handlingUnitIds: [1..100] } → 200 application/pdf
```

Supervisor y despacho:

```
POST /outbound-orders/{id:guid}/dispatch    SK  [wms.shipment.dispatch]
     { version, handlingUnitIds, carrierName?, trackingNumber?, occurredAt, deviceId? }  → 200 OutboundOrderDto
POST /outbound-orders/{id:guid}/accept-short    [wms.outbound.manage]
     { version, note }                                                                   → 200 OutboundOrderDto
PUT  /settings/dispatch                         [wms.warehouse.manage]
     { partialDispatchEnabled, version }                                                 → 200 WmsSettingsDto
```

Validadores: `deviceId` (`MustBeADeviceId`), `quantity > 0` y `≤ 10^12`, `occurredAt` obligatorio, `note` ≤ 500 y obligatoria en
`accept-short`, `carrierName` ≤ 120, `trackingNumber` ≤ 64, `handlingUnitIds` 1..100 sin repetidos, `scannedCode` ≤ 128. La ventana y el piso
de `occurredAt` los aplican la tarea y el ledger, como en `confirm`.

### 6.2 Rutas existentes que cambian de comportamiento

| Ruta | Cambio |
| --- | --- |
| `POST /tasks/{id}/lines/{lineId}/confirm` | En un `Stage`: `toLocationId` obligatorio, rol `Shipping`; mueve la placa entera. En una `Exchange`: confirma la línea como un `Move` sin override. En un `Pack`: 422 `wms.task.invalid_transition` (se empaca con `pack`) |
| `POST /tasks/{id}/lines/{lineId}/short` | En un `Pack`: tipos `PackShort`, suelta lo que falta, `Count` de la estación y re-asigna (§5.4). En un `Stage`: 422 `wms.task.invalid_transition`. En una `Exchange`: `ShortMove`/`LocationMismatch` como un `Move`; en la línea «traer», suelta y re-asigna |
| `…/count`, `…/take`, `…/deliver` | Sobre `Pack`, `Stage`, `Exchange`: 422 `wms.task.invalid_transition` |
| `POST /incidents` | Admite `PackOver` desde una estación `Packing` (§5.4) |
| `POST /incidents/{id}/resolve` | `OrderChanged`: `Accept` y `Adjust` (T7c); `PackShort`, `PackOver`: `Accept`; `WrongItemPicked`: `Accept` manual (cierra sin `Exchange` terminada) |
| `POST /outbound-orders/{id}/cancel` y la anulación por evento | Sueltan con la unidad y generan los `Putaway` de devolución (§5.11); `Shipped` no se cancela |
| `POST /tasks/{id}/lines/{lineId}/take` | Sin cambio de contrato (no valida variante: D-17 corrige en el empaque). Ver D-23 sobre agregarla |
| `GET /settings` | `WmsSettingsDto.partialDispatchEnabled` |

### 6.3 DTOs (campos nuevos al final de los records, con valor por defecto; el motivo BFF va en el comentario del DTO)

```
HandlingUnitDto      { id, code, kind, status, warehouseId, locationId, locationCode, ownerId,
                       outboundOrderId?, orderNumber?, contents: [{ variantId, code, name, lotId?, lotCode?, quantity }], version }
TaskDto              { ...hoy, handlingUnits: HandlingUnitDto[] (Pack y Stage; [] en los demás),
                       orderChanged: bool (Pack: aviso temprano de source_changed_at),
                       canFinish: bool, finishBlockers: string[] }   // Pack: lo que falta para terminar, con los códigos de §6.4
TaskLineDto          { ...hoy, handlingUnitId?, handlingUnitCode?, quantityPacked }  // Stage nombra la placa; Pack, lo metido en placas
OutboundOrderSummaryDto { ...hoy, quantityPacked, handlingUnitCount, partial, packedAt?, shippedAt? }
OutboundOrderDto     { ...hoy, packedAt?, packedBy?, packedByName?, shippedAt?, shippedBy?, shippedByName?, trackingNumber?, partial,
                       handlingUnits: HandlingUnitDto[],
                       lines[]: { ...hoy, quantityPacked, quantityWaived,
                                  allocations[].kind: "Pickable" | "Reserve" | "InHand" | "Picked" | "Packed" | "Staged" } }
WmsSettingsDto       { ...hoy, partialDispatchEnabled }
IncidentDto          { ...hoy, pickedBy?, pickedByName?, followUpTaskId? }        // WrongItemPicked
TaskBoardDto         byType suma Pack, Stage, Exchange (salen del enum, también en cero)
OutboundOrderStatus  += Packed, Staged, Shipped
OutboundAction       += Dispatch, AcceptShort   (AllowedActions: Packed → Cancel, Dispatch; Staged → Cancel, Dispatch;
                                                 Short → Allocate, Cancel, AcceptShort si el interruptor está encendido; Shipped → [])
```

- **BFF.** `canFinish`/`finishBlockers` existen para que la app no tenga que saber qué es «suelto en la estación» ni contar placas abiertas;
  `contents` de la placa viaja completo porque la etiqueta y la pantalla de despacho lo muestran; `allocations[].kind` suma `Packed`
  (fila en una placa en estación) y `Staged` (fila en una placa en carril) para que la ficha no tenga que conocer roles de ubicación;
  `AllowedActions` dice si `AcceptShort` se puede (la pantalla no conoce el interruptor).

### 6.4 Códigos de error nuevos

| Código | HTTP | Cuándo |
| --- | --- | --- |
| `wms.handling_unit.not_found` | 404 | `GET /handling-units/{id}` o `by-code` sin placa en el tenant (ruta de lectura; en un cuerpo es 422 `wms.handling_unit.invalid`) |
| `wms.handling_unit.invalid` | 422 | La placa del cuerpo no existe, es de otro pedido, otra estación u otro dueño |
| `wms.handling_unit.closed` | 422 | Meter o mover una placa `Closed` |
| `wms.handling_unit.not_building` | 422 | Empacar o desempacar en una placa `Active` |
| `wms.handling_unit.split_location` | 422 | El lote dejaría una placa en dos ubicaciones (ledger, §5.3); extensión `{ handlingUnitCode }` |
| `wms.pack.loose_stock_left` | 422 | `finish` con mercancía suelta del pedido en la estación; `{ quantity }` |
| `wms.pack.box_open` | 422 | `finish` con una placa `Building` con saldo; `{ handlingUnitIds }` |
| `wms.task.blocked_by_incident` | 422 | `finish` con una novedad que bloquea abierta; `{ incidentIds }` |
| `wms.task.not_a_wrong_item` | 422 | `wrong-item` con la misma variante de la línea |
| `wms.outbound.order_changed` | 422 | `finish` con el pedido distinto en Quotations; `{ incidentId, orderVersion }` (la novedad se guarda antes) |
| `wms.outbound.dispatch_mismatch` | 422 | Las placas del despacho no son exactamente las del pedido; `{ missing, extra }` |
| `wms.outbound.partial_dispatch_disabled` | 422 | `accept-short` con el interruptor apagado |

Reusados: `wms.task.invalid_transition`, `wms.task.location_invalid`, `wms.task.location_mismatch`, `wms.task.lot_mismatch`,
`wms.task.quantity_exceeds_remaining`, `wms.task.lease_lost`, `wms.task.stock_in_hand`, `wms.outbound.invalid_transition`, los del ledger
(`wms.stock.insufficient`, `wms.stock.reserved`, `wms.movement.occurred_at_out_of_range`, `wms.location.blocked`, `wms.location.counting`),
`concurrency.conflict` (412 por `version`). Los nuevos se mapean en `ApiExceptionHandler` por la excepción de dominio, como los de T6.

### 6.5 Permisos nuevos (constante en `WmsPermissions` **y** política en `AddAuthorization`; sin la política el síntoma es 500)

- `wms.pack.perform` — «Empacar y alistar pedidos», `Shape("wms.pack", "Empaque de pedidos", "perform")`, riesgo `medium` (copia de
  `wms.pick.perform`, V-8 de T6).
- `wms.shipment.dispatch` — «Despachar pedidos», `Shape("wms.shipment", "Despacho de pedidos", "dispatch")`, riesgo `medium`.
- Sólo en `admin` por defecto; D-10 decide si entran a «Operario de bodega». Los tenants que ya tienen `wms` no los reciben solos (las
  plantillas no pisan un rol sembrado, V-8 de T6): se agregan a mano.

## 7. Concurrencia y orden de bloqueos

Orden general (T5 §6.6 + T6, más la placa): `task-member` → `inventory-document:Order` → fila de la tarea → `count-key` → `Count` abierto →
numeraciones (`incident-seq`, `task-seq`, `adj-seq`) → **placas (`FOR UPDATE` por id)** → saldos (orden del ledger) → filas de reserva que
viajan → cola de saldos.

| Camino | Bloqueos |
| --- | --- |
| Abrir placa | operario → documento → tarea (sin saldos) |
| `pack` / `unpack` | operario → documento → tarea → placa → saldos (estación suelto, estación placa) → fila → cola |
| Cerrar placa | operario → documento → tarea → placa |
| `short` de un `Pack` | operario → documento → tarea → `count-key` → `Count` → `incident-seq` → `task-seq` → saldos (soltar) → saldos (plan del alocador, con lo soltado en el bloqueo previo) → cola |
| `finish` | operario → documento → tarea → `incident-seq` (si nace `OrderChanged`) → `task-seq` (el `Stage`) → placas. **Sin ledger.** La lectura de Quotations (`IWmsOrderReader`) va antes de numerar |
| `confirm` de un `Stage` | operario → documento → tarea → placa → saldos → filas → cola |
| `wrong-item` | operario → documento → tarea → `count-key` (si nace `Count`) → `Count` → `incident-seq` → `task-seq` (la `Exchange`) → saldos (A y B) → filas → cola |
| Despacho | documento → `Stage` abierto (fila) → placas → saldos → filas → cola |
| `accept-short` | documento → tareas abiertas del pedido (por id) → saldos (soltar) → cola |
| Cancelación del pedido | documento → tareas (por id) → `task-seq` (los `Putaway` de devolución) → placas → saldos → cola |

- Un `finish` que se cruza con un `edited` del inventario básico: el consumidor toma `inventory-document:Order` antes que nada
  (`InventoryEventApplier`), así que uno espera al otro; si `edited` gana, `finish` igual lee Quotations y detecta el cambio.
- Dos despachos del mismo pedido: el candado del documento y la `version` (412); el segundo con la misma versión devuelve el 200 guardado (SK).
- `IX_tasks_open_pack` es la última red contra dos `Pack` abiertos (23505 por nombre de índice → `InvalidOperationException`, un defecto).

## 8. Migraciones y despliegue

**`Wms` — una migración aditiva por bloque** (V-15 de T6; se despliegan juntas porque van en una rama y un merge):

- **T7a `AddHandlingUnitsAndPacking`:** tabla `wms.handling_units` (§5.3) con sus `CHECK` e índices; `reservations.handling_unit_id uuid
  NULL` con FK a `handling_units` (RESTRICT); FK `stock_balances.handling_unit_id → handling_units` (las filas son todas `NULL`: valida al
  instante). **Sin FK en `stock_movements`** (particionada e inmutable; la referencia blanda basta, como `reverses_movement_id`).
  `task_lines.handling_unit_id uuid NULL` (FK RESTRICT), `variant_id` pasa a `NULL` y `CK_task_lines_subject`. `CK_tasks_type` += `'Pack'`;
  `CK_task_assignment_modes_type` += `'Pack'`; `IX_tasks_open_pack`. `CK_outbound_orders_status` += `'Packed'`; `outbound_order_lines.
  quantity_packed numeric(18,6) NOT NULL DEFAULT 0`; `outbound_orders.packed_at`, `packed_by`. `CK_incidents_type` += `'PackShort','PackOver',
  'OrderChanged'`.
- **T7b `AddStagingAndDispatch`:** `CK_tasks_type` y `CK_task_assignment_modes_type` += `'Stage'`; `IX_tasks_open_stage`;
  `CK_outbound_orders_status` += `'Staged','Shipped'`; `outbound_orders.shipped_at`, `shipped_by`, `tracking_number varchar(64)`, `partial
  boolean NOT NULL DEFAULT false`; `outbound_order_lines.quantity_waived numeric(18,6) NOT NULL DEFAULT 0`; `wms.settings.
  partial_dispatch_enabled boolean NOT NULL DEFAULT false`.
- **T7c `AddWrongItemExchange`:** `CK_tasks_type` y `CK_task_assignment_modes_type` += `'Exchange'`; `CK_incidents_type` +=
  `'WrongItemPicked'`; `CK_incidents_resolution` (`IncidentModel.cs:39`) += `'Adjust'`; `incidents.follow_up_task_id uuid NULL`.

**`Quotations` — `AddQuotationsInbox` (T7b):** `quotations.inbox_messages` con la forma de la de Compras (consumidor, mensaje, intentos,
`claimed_until`, `processed_at`).

**`Down`:** quita columnas, índices y tablas nuevas que no tengan datos inmutables detrás; **no** estrecha `CHECK`. `handling_units` no se
borra si alguna fila de `stock_movements` la nombra (precedente: el `Down` vacío de `AddInventoryLedger`); `variant_id` no vuelve a `NOT
NULL` si hay líneas de `Stage`. Revertir con placas vivas deja saldos con unidad que el código viejo rechaza al moverlos
(`EnsureNoHandlingUnits` vuelve): **antes de revertir, se despacha o se devuelve todo lo que esté en placas.**

**Despliegue: con corte** (`Recreate` o el backend a cero réplicas mientras migra), como T6 (D-27). Motivos concretos, no de estilo: un pod
viejo que materializa un pedido de salida `Packed`/`Staged`/`Shipped` lanza (los pedidos de salida no tienen filtro de valores conocidos como
`KnownTaskValues`); un pod viejo con el ledger de antes rechaza cualquier movimiento de una placa que un pod nuevo creó
(`EnsureNoHandlingUnits`), y lo haría en medio de un despacho; y el consumidor nuevo de Quotations no debe correr en paralelo a pods sin la
tabla de inbox. Orden: migrar Wms y Quotations → desplegar todos los pods → agregar `wms.pack.perform` y `wms.shipment.dispatch` a los roles
de los tenants con `wms` → encender `partial_dispatch_enabled` sólo donde el owner lo pida.

## 9. Cortes de implementación (tres bloques de un implementador; cada tarea con su commit, TDD con RED y GREEN literales)

El RED que es fallo de compilación se evidencia con el build, sin contenedores. La integración corre filtrada por nombre de prueba; la clase
completa, una vez al final del bloque. El gate (`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama. Orden obligatorio
T7a → T7b → T7c. Cada bloque actualiza `.claude/rules/wms.md` (y `sql-entre-modulos.md` si toca `CatalogVariantUsageChecker`) en su merge.

**Bloque 1 · T7a · Placas y empaque** (sin Quotations ni despacho)
- Dominio: `HandlingUnit` (estados, `MoveTo`, cierre al vaciarse); `Reservation` con unidad (`TravelTo` dentro de la misma ubicación,
  `Split`); `LedgerReservationRules` con unidad; `WarehouseTaskType.Pack`, política, permiso `wms.pack.perform` y su política,
  `TaskEventKind` nuevos, `OutboundOrder.MarkPacked`, `Packed`, `quantity_packed`.
- Ledger: fuera `EnsureNoHandlingUnits`, bloqueo de placas, «una placa, una ubicación».
- Application: `OutboundPackPlanner`, acciones abrir/empacar/desempacar/cerrar/`short`/`finish` (con `OrderChanged` y su `Accept`),
  `PackOver`, etiquetas, `GET /handling-units…`, `OutboundCancellation` con unidad. `finish` publica `wms.outbound.packed.v1` y **no** crea
  `Stage` todavía (lo agrega T7b).
- Unitarias: `HandlingUnitClosesWhenEmpty`, `AnActiveUnitDoesNotTakeMore`, `AReservationTravelsIntoAUnitInTheSameLocation`,
  `PackPolicyCoversEveryMethod`, `OutboundOrderGoesPackedOnlyFromPicked`, `IncidentCatalogHasThePackEntries`.
- Integración: `DeliveringTheLastPickCreatesOnePack`, `ARepickAddsLinesToTheOpenPack`, `PackingCarriesTheAllocationIntoTheBox`,
  `APartialPackLeavesTheRestAllocatedLoose`, `UnpackingFromABuildingBoxReturnsItLoose`, `ClosingAnEmptyBoxClosesTheUnit`,
  `AUnitCannotEndInTwoLocations`, `FinishWithLooseStockIs422`, `FinishWithAnOpenBoxIs422`, `FinishMarksTheOrderPackedAndPublishesTheEvent`,
  `APaymentMarkInQuotationsIsNotAnOrderChange`, `ALineEditInQuotationsBlocksFinishWithOrderChanged`, `OrderChangedIsSavedBeforeThe422AndNotDuplicated`,
  `AcceptingOrderChangedLetsFinishPass`, `APackShortReleasesCountsAndReallocates`, `APackOverCreatesACountOfTheStation`,
  `CancellingAnOrderWithBoxesReleasesWithTheUnit`, `NothingPackedCountsAsAvailable`, `ForeignTenantIs403OnEveryPackRoute`,
  `PackActionsAreIdempotentByKey`, `PackWithoutThePermissionIs403`, `ByCodeFindsTheUnitAnd404sAnother`.

**Bloque 2 · T7b · Quotations, alistamiento, despacho y parcial**
- Quotations: inbox, `ClaimedOutboxConsumer`, `QuotationsWmsEventsProcessor`, `WmsOrderPackedApplier`, worker y clasificación en
  `MultiReplicaInventory`.
- Wms: `Stage` (tipo, línea con placa, `confirm` a `Shipping`, `OutboundStageClosedHook`, `Staged`), despacho SK con `wms.shipment.dispatch`,
  `Shipped`, `wms.shipment.dispatched.v1`, interruptor y `accept-short`, `finish` crea el `Stage`.
- Integración (Quotations): `APackedEventPreparesTheOrderWithWmsPacking`, `AnAlreadyPreparedOrderIsLeftAlone`,
  `ACancelledOrArchivedOrderIsLeftAlone`, `AMalformedPackedEventIsMarkedProcessedAndCounted`, `PreparingFromThePackedEventAppliesAutoArchive`.
- Integración (Wms): `APackedOrderIsPreparedWithWmsPackingAndTheBasicInventoryDoesNotTakeItOut` (de punta a punta por el outbox),
  `StagingMovesTheWholeBoxToALane`, `StagingToANonShippingLocationIs422`, `TheOrderIsStagedWhenEveryBoxIsInALane`,
  `DispatchIsTheOnlyLedgerExitOfAnOutboundOrder`, `DispatchConsumesTheReservationsAndClosesTheBoxes`, `DispatchWithMissingOrExtraBoxesIs422`,
  `DispatchFromPackingCancelsTheOpenStage`, `DispatchIsServerKeyedByVersion`, `DispatchKeepsTheNegativeBrake`,
  `AcceptShortNeedsThePartialSetting`, `AcceptShortWaivesTheRestAndCreatesThePack`, `AcceptShortWithStockInHandIs422`,
  `TheSettingsCarryPartialDispatchEvenWithoutARow`.
- Arquitectura (se amplían): `CompositionRootTests` (permisos con forma y política, handlers, ganchos, consumidor),
  `MultiReplicaInventory`, `KnownTaskValues`, `TaskForwardCompatibilityTests`, `IncidentForwardCompatibilityTests`, la prueba de contrato de
  los dos eventos y, si D-10 se acepta, el conjunto exacto de la plantilla «Operario de bodega».

**Bloque 3 · T7c · Producto equivocado, `Adjust` y devoluciones**
- `wrong-item`, `WrongItemPicked`, `Exchange` (tipo, política, `ExchangeClosedHook`), `follow_up_task_id`, `Adjust` de `OrderChanged`,
  devoluciones por `Putaway` en la cancelación (§5.11).
- Integración: `AWrongItemFixesTheLedgerAndCreatesOneExchange`, `TheWrongItemIncidentNamesThePickAndItsOperator`,
  `AWrongItemWithDoubtReturnsToQuarantine`, `AWrongItemWithoutLedgerOriginOnlyBringsTheRightOne`, `FinishingTheExchangeResolvesTheIncidentAndThePackGoesOn`,
  `AShortExchangeBringReleasesAndReallocates`, `FinishIsBlockedWhileAWrongItemIsOpen`, `AdjustRebuildsTheSnapshotAndReturnsTheExcess`,
  `CancellingAPackedOrderCreatesPutawaysFromTheStationAndBreaksTheBoxes`, `CancellingAStagedOrderCreatesPutawaysFromTheLane`,
  `WrongItemAndOrderCancellationNeverDeadlock` (dos transacciones cruzadas).

## 10. Plan de pruebas (resumen)

- **El «una sola vez» de punta a punta:** el empaque publica `packed`, Quotations prepara con `WmsPacking`, su `prepared` vuelve al
  inventario básico y no mueve nada; el despacho es el único movimiento del pedido hacia `CUSTOMER`, con documento `OutboundOrder` (consulta
  a `wms.stock_movements` por documento).
- **Ledger:** placa en una ubicación al final de cada lote; la reserva dentro de la placa (`reserved` de la clave con unidad); `Consumed` al
  despachar; ninguna placa `Closed` con saldo; sin saldo negativo por un despacho.
- **Invariante del pedido** (extiende la de T6): `reservado = asignado + en mano + entregado suelto + empacado + en carril + demanda restante
  = pedido − renunciado`, hasta el despacho.
- **Concurrencia:** `finish` contra `edited`; despacho contra cancelación; `wrong-item` contra cancelación; dos `finish` del mismo `Pack`.
- **Idempotencia:** misma clave → 200 guardado sin segundo movimiento; despacho SK por versión.
- **Tenancy:** 403 en cada ruta nueva con otro tenant; nunca 404 salvo `GET /handling-units…` del propio tenant.
- **Para mergear:** `.\scripts\test-feature.ps1` en verde leyendo sus avisos.

## 11. Cambios de arquitectura y de contrato que piden autorización del owner (cada uno por separado)

1. **Contrato HTTP sin spec aprobado:** las rutas de §6.1, los cambios de §6.2, los campos y valores de §6.3 (`Pack`, `Stage`, `Exchange`,
   `Packed`, `Staged`, `Shipped`, `PackShort`, `PackOver`, `OrderChanged`, `WrongItemPicked`, `Adjust`, `Packed`/`Staged` en `kind`,
   `partialDispatchEnabled`…) y los códigos de §6.4.
2. **Permisos nuevos** `wms.pack.perform` y `wms.shipment.dispatch` (`CompositionRootTests`); si D-10 se acepta, cambia el conjunto exacto
   de `TheWarehouseTemplatesCarryExactlyTheAgreedPermissionsAndRequireTheWmsModule`.
3. **Ledger (`InventoryLedger`):** se retira `EnsureNoHandlingUnits`, el ledger bloquea placas antes que los saldos y verifica «una placa,
   una ubicación» (§5.3). Es lo que la arquitectura previó (D-12, §16.2), pero es el núcleo del inventario.
4. **Reservas con unidad:** `reservations.handling_unit_id`, `Reservation.TravelTo` dentro de la misma ubicación y `EnsureCanCarry` con
   unidad (D-8).
5. **Agregado nuevo `HandlingUnit`** y su tabla, primero del módulo con FK desde `stock_balances` y `reservations`.
6. **Núcleo de tareas:** `task_lines.variant_id` pasa a nulo con `handling_unit_id` (primera línea de tarea sin variante), tres tipos
   nuevos, `finish` como acción del operario sin línea que no toca el ledger y lee otro módulo (Quotations, por el puerto).
7. **Regla del motor «una llamada al ledger por transacción»:** el faltante de un `Pack` y la línea «traer» corta de una `Exchange` se suman a
   las excepciones (cierre de `Replenish`, faltante de `Pick`).
8. **Integración nueva entre módulos:** `wms.outbound.packed.v1` consumido por Quotations, con **infraestructura de consumidor nueva en
   Quotations** (inbox, `ClaimedOutboxConsumer`, worker, `MultiReplicaInventory`). No agrega referencia entre proyectos (lee el JSON por
   nombre), así que `WmsLayerTests` y las pruebas de capas de Quotations no cambian; sí cambian la composición y la clasificación de réplicas.
9. **Desviación del diseño general aprobado:** `ORDER_CHANGED` por líneas y no por `version` (D-4); `Pack` sin `Blocked(WaitingPicks)` ni
   `task_dependencies` (D-6; T5 y T6 lo dejaron escrito como «el primer dependiente real»); `PACK_OVER` sin `Move` de devolución (D-21);
   despacho desde la estación (D-11).
10. **`CatalogVariantUsageChecker`** (regla `sql-entre-modulos`): sin cambio de lista de estados (los tipos nuevos usan los estados de hoy),
    pero la línea de `Stage` tiene `variant_id` nulo; la prueba de réplica mínima de esa tabla tiene que admitirlo.

## 12. Riesgos

| Riesgo | Mitigación |
| --- | --- |
| Despliegue sin corte con pods viejos (pedidos `Packed` que no saben leer, ledger viejo que rechaza placas) | Corte (D-27), como T6 |
| El evento `packed` llega tarde o falla en Quotations: el pedido sigue `NotPrepared` con todo empacado | El consumidor reintenta siempre (curva de Compras) y cuenta fallas; la ficha del pedido de salida dice `Packed` |
| «Preparar» manual en la consola de un pedido liberado (D-15 de T5) | El consumidor lo ignora; D-15 decide si se bloquea el botón |
| Pedido de salida cancelado en el WMS y luego preparado a mano en Quotations: nadie descuenta (`Released` + `prepared`) | Heredado de T5, no lo abre T7; se informa al owner (fuera de alcance, otra tarjeta) |
| Producto equivocado cuyo origen el ledger no respalda | D-18: sin inventar origen; `Count` del bin y de la estación |
| Placas `Building` olvidadas en la estación (un `Pack` cancelado) | La cancelación las vacía con `Putaway` y las cierra; el tablero las ve en el `TaskDto` |
| Quotations sin preparación parcial | El evento lleva cantidades; D-13 |
| Pods con reloj distinto y `occurredAt` del despacho fuera de ventana | La ventana del ledger ya lo frena (422) |

## 13. Decisiones del owner (con recomendación)

Hasta que conteste, el bloque que dependa de la decisión no se implementa. Responde en la tarjeta `APROBADO` / `CAMBIAR:` por número.

1. **D-1. Dónde sale el stock.** Recomiendo **`Prepared` en Quotations al cerrar el empaque y salida del ledger del WMS sólo al despachar**
   (§5.1 A). Lo disponible ya bajó al liberar y no sube; lo físico baja cuando la placa se va. Es lo que dicen §7.8 y T5 §5.8. Alternativa:
   sacar a `CUSTOMER` al empacar, que deja placas en la bodega sin saldo y sin rastro en el carril.
2. **D-2. El doble descuento se resuelve con lo que ya existe** (documento `HandedToOutbound` + origen `WmsPacking`), sin modo por bodega.
   Recomiendo **sí**: las dos guardas están en el código y probadas (§5.2); un modo por bodega sería una tercera autoridad. Alternativa: un
   modo por bodega «el WMS manda», redundante.
3. **D-3. Documento del despacho en el ledger: `OutboundOrder`, no `Order`.** Recomiendo **sí**: conserva el freno de saldo negativo (una
   salida del WMS mueve sólo lo que está) y separa en reportes el despacho del WMS del descuento del inventario básico. Alternativa: `Order`,
   que dejaría pasar saldos negativos.
4. **D-4. `ORDER_CHANGED` por las líneas físicas del pedido, no por su `version` cruda.** Recomiendo **sí**: `Order.Version` sube al marcar
   el pago o preparar, y bloquearía empaques sin cambio real. La versión se guarda como trazabilidad. Alternativa: versión cruda (falsos
   positivos) o sólo la bandera del evento `edited` (puede llegar tarde).
5. **D-5. `Adjust` de `OrderChanged` en T7 (T7c).** Recomiendo **sí**: sin él, la única salida a un pedido cambiado es aceptar lo empacado o
   cancelar todo (y re-liberar no se puede: la fila queda `Released`). Alternativa: sólo `Accept` en T7 y `Adjust` en otro corte.
6. **D-6. El `Pack` nace cuando el pedido llega a `Picked`, por cantidades, sin `task_dependencies`.** Recomiendo **sí**: hay varios `Pick`
   en serie y faltantes que re-asignan; una dependencia por `Pick` sería otra autoridad sobre el mismo bloqueo (mismo motivo que D-2 de T6).
   Alternativa: `Pack` `Blocked(WaitingPicks)` con dependencias.
7. **D-7. Un `Pack` abierto por pedido, que recibe líneas aunque esté en curso** (repick, cambio), con tope de 100. Recomiendo **sí**, igual
   que el `Pick` (D-3 de T6). Alternativa: un `Pack` por entrega.
8. **D-8. La reserva entra a la placa** (`reservations.handling_unit_id`, viaje dentro de la misma ubicación). Recomiendo **sí**: es lo que
   mantiene lo empacado fuera de lo disponible hasta el despacho (DA-21). Toca el ledger (§11.3-§11.4). Alternativa: consumir la reserva al
   empacar y marcar lo empacado con otro estado, que contradice DA-21.
9. **D-9. Placa con código `HU:` + id corto (arquitectura §16.2 regla 4), sin SSCC ni `wms.identifiers` en T7**; `by-code` busca en
   `handling_units.code`. Recomiendo **sí**: SSCC pide `gs1_company_prefix` y el registro en identificadores llega con T3b. Alternativa: un
   correlativo por tenant (`PLC-…`), que pide otro candado de numeración.
10. **D-10. `wms.pack.perform` y `wms.shipment.dispatch` en la plantilla «Operario de bodega».** Recomiendo **sí a los dos**: el despacho lo
    hace el operario escaneando placas en la app (§7.8). Cuesta la autorización de la prueba de plantillas. Alternativa: el despacho sólo
    para `admin`/supervisor.
11. **D-11. Despachar desde la estación sin pasar por el carril** (el `Stage` abierto se cancela). Recomiendo **sí**: bodegas pequeñas sin
    carriles. Alternativa: exigir `Staged`.
12. **D-12. «Despacho parcial» (O-4) = despachar el pedido con lo que hay tras `accept-short`; no se parte una carga en dos despachos.**
    Recomiendo **sí**. Y pregunta: con el interruptor **apagado**, ¿un pedido corto sólo puede esperar stock o cancelarse entero? (hoy no
    existe cancelar una línea del pedido de salida). Alternativa: además, despacho de un subconjunto de placas con un segundo despacho.
13. **D-13. Un pedido empacado parcial se marca `Prepared` igual en Quotations**, con las cantidades en el evento. Recomiendo **sí**:
    Quotations no tiene preparación parcial. Alternativa: no prepararlo y dejarlo al usuario.
14. **D-14. `wms.shipment.dispatched.v1` sin consumidor en T7.** Recomiendo **sí**: O-3 no pidió nada en Quotations al despachar; el contrato
    queda listo. Alternativa: que Quotations guarde transportadora y guía en el pedido.
15. **D-15. «Marcar como preparado» manual de un pedido liberado: se tolera** (el consumidor ignora el pedido ya preparado; no hay doble
    descuento). Recomiendo **sí en T7** y, si lo quieres bloquear, una tarjeta aparte: Quotations necesitaría saber que el pedido está en el
    WMS (un lector en Bootstrapper o un evento de liberación). Alternativa: bloquearlo en T7.
16. **D-16. El consumidor aplica el archivado automático** como el «Preparar» manual. Recomiendo **sí**: el mismo pedido no puede archivarse o
    no según quién lo preparó. Alternativa: no archivar desde el empaque.
17. **D-17. Producto equivocado: el ledger se corrige al detectarlo** (A vuelve al bin del pick con su reserva; B del bin a la estación) y
    **una sola tarea `Exchange`** devuelve B (al bin, o a cuarentena si hay duda) y trae A. Recomiendo **sí**: el ledger dice la verdad desde
    el primer momento y la tarea mueve stock real. Alternativa: líneas «físicas» sin ledger, que dejan el ledger mintiendo hasta el final.
18. **D-18. Si el ledger no respalda a B en el bin del pick:** sólo vuelve A, nace la novedad con «origen desconocido» y `Count` del bin y de
    la estación; la `Exchange` sólo trae A. Recomiendo **sí**: no inventa un origen. Alternativa: pedir al empacador el bin de B.
19. **D-19. Tipo de tarea nuevo `Exchange`** (un paso por línea, prioridad 7, `wms.pick.perform`). Recomiendo **sí**: el caso pide «una sola
    tarea» con dos destinos. Alternativa: un `Move` de devolución más un `Pick` de reposición (dos tareas, dos operarios posibles).
20. **D-20. Faltante en empaque (`PackShort`):** suelta lo que falta en la estación, `Count` de la estación y re-asigna (repick), como
    `ShortPick`. Recomiendo **sí**. Alternativa: dejar la línea corta y que el supervisor pulse «Asignar».
21. **D-21. Sobrante en empaque (`PackOver`):** sólo novedad y `Count` de la estación, sin `Move` de devolución hasta el conteo. Recomiendo
    **sí**: el ledger no tiene ese sobrante. Alternativa: el `Move` de §7.6, que no tiene clave de origen.
22. **D-22. Cancelación con mercancía en empaque o en el carril: `Putaway` desde la estación o el carril**, rompiendo la placa. Recomiendo
    **sí**: reutiliza el sugeridor de T4 y cubre lo que T6 dejaba libre en la estación. Alternativa: `Move` manual del supervisor.
23. **D-23. Fuera de T7:** `DamagedInHandling` en empaque, `LOST_HANDLING_UNIT`, placas anidadas y validar la variante en el `take` del
    picking (que evitaría el producto equivocado en origen; es contrato de T6 y de la app A4). Recomiendo **un corte posterior** para las
    novedades y **una tarjeta aparte** para el `take` con variante. Alternativa: meterlas en T7.
24. **D-24. Estado `Staged` guardado en el pedido de salida.** Recomiendo **sí**: las placas en el carril no se ven desde las líneas.
    Alternativa: derivarlo en cada lectura.
25. **D-25. Quotations consume con su propio inbox y una copia de `ClaimedOutboxConsumer`.** Recomiendo **sí** (precedente de Compras y
    las otras cinco copias). Alternativa: el consumidor en Bootstrapper, que mezcla dos `DbContext` en una transacción.
26. **D-26. Sin evento nuevo del hub para pedidos de salida.** Recomiendo **sí**: las tareas avisan solas y la consola relee. Alternativa:
    `wmsOutboundChanged` al tópico de la bodega.
27. **D-27. Despliegue con corte.** Recomiendo **sí** (§8): pods viejos no leen los estados nuevos del pedido y su ledger rechaza placas.
    Alternativa: expand/contract en dos despliegues, con un filtro de valores conocidos para pedidos de salida primero.

## 14. Al criterio del constructor

Nombres de clases y métodos (`OutboundPackPlanner`, `MarkPacked`, `ExchangeClosedHook`, `OutboundStageClosedHook`, `WmsOrderPackedApplier`),
la forma exacta de los records y de la nota estructurada de `OrderChanged`/`WrongItemPicked`, el id corto del código de la placa (dentro de
D-9), si `finish` y las acciones de placa usan `RunTaskAsync` o una variante (deben compartir locks, lease, DA-32, cierre y recibo), y el
orden de las líneas agregadas al `Pack` (por estación y `path`).

## 15. Lo que no pude verificar

- No corrí build ni pruebas (es un spec). El worktree no tiene índice de CodeGraph; consulté el índice del checkout principal, que está en
  el mismo `develop` `b8ac24693`, y leí archivos directamente.
- No leí `OperatorLineRunner`, `ConfirmTaskLineHandler`, `ShortTaskLineHandler`, `OutboundPickPlanner`, `OutboundAllocator`,
  `PickReleases`, `PutawaySuggester` ni `WarehouseTaskDtoComposer` completos: que el `confirm` de hoy admita un `toLocationId` sin destino
  planeado para el `Stage`, que `PutawaySuggester` sugiera desde una estación y que el alocador re-asigne con el pedido en `Picked`/`Packed`
  (V-9 de T6 lo hace pasar por `Short`) son expectativas que el plan tiene que contrastar.
- No verifiqué que `ConfirmTaskLineHandler` admita hoy una línea sin destino planeado y sin `overrideReason` (lo exige el `Stage`).
- No leí la tarjeta de campo «Producto equivocado enviado desde picking» del tablero «WMS Jarapets» ni `qep-android`/`qep-frontend`: el caso
  sale del encargo y de T6 §5.12, y lo que dibujan la app y la consola sale de los DTO.
- Es propuesta mía, y no está en el código: todo lo de §6, la tabla y los estados de `handling_units` (salvo lo que dicta la arquitectura
  §16.2), `reservations.handling_unit_id`, `task_lines.handling_unit_id`, los tipos `Pack`/`Stage`/`Exchange`, los motivos `Pack`/`Stage`, los
  estados `Packed`/`Staged`/`Shipped`, `quantity_packed`, `quantity_waived`, `partial`, `partial_dispatch_enabled`, las novedades
  `PackShort`/`PackOver`/`OrderChanged`/`WrongItemPicked`, la resolución `Adjust`, `follow_up_task_id`, los eventos de tarea nuevos, el
  documento de ledger `OutboundOrder`, los dos eventos de integración con sus payloads y el inbox de Quotations.
