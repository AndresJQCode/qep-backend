# Plan WMS T8: cross-docking contra faltantes

Fecha: 2026-12-02. Repo: `qep-backend`. Rama: `feature/wms-t8-crossdock`. Spec:
[`2026-12-02-wms-t8-crossdock-design.md`](../specs/2026-12-02-wms-t8-crossdock-design.md), **aprobado por el owner el 2026-12-02**
(«APROBADO»: D-1..D-15 con las recomendaciones, incluidas D-10, D-12 y D-13, el contrato de §6 y los cambios de arquitectura de §9).
Tarjeta: <https://trello.com/c/D1YPHeFW>.

Este plan no cambia el contrato del spec. Lo que el código obliga a decidir por dentro va numerado como V-n al final; una desviación de ruta,
campo, código, permiso o arquitectura se detiene y se reporta.

## Reglas de ejecución

- Dos bloques (§10 del spec), un implementador por bloque, un commit por tarea, TDD con RED y GREEN literales.
- RED de compilación: basta la salida del build. GREEN: build, unitarias de Wms e integración **filtrada por nombre** de las pruebas de la
  tarea. La clase completa de integración corre una vez al final del bloque, la corre quien cierra el bloque.
- Nunca el gate (`scripts/test-feature.ps1`) ni el proyecto de integración completo desde el implementador.
- Antes de cada corrida de integración: `Get-Process testhost -ErrorAction SilentlyContinue`; si hay, se espera.
- Los `.cs` se editan con la herramienta de edición; antes de cada commit, `git diff --cached` sin mojibake.
- Migración: `dotnet ef migrations add AddCrossDock --project src/Modules/Wms/Modules.Wms.Infrastructure --context WmsDbContext -o Persistence/Migrations`
  (factory de diseño, `.claude/rules/build-y-despliegue.md`). No hay paquetes nuevos: los lock files no cambian.

## Bloque 1 · T8a · Tipo, interruptor y cruce en la recepción

### Tarea 1 · Tipo `CrossDock` en todas las políticas

- `WarehouseTaskType.CrossDock` (al final del enum), `MovementReason.CrossDock` (al final, por nombre, sin `CHECK`).
- `TaskTypePolicy`: prioridad 6, lease 15 min, sin override de destino, motivo `CrossDock`, `ConfirmsByCount = false`, destino
  `Available`, sin dependientes, un paso.
- `TaskTypePermissions.For` → `wms.putaway.perform` (D-15); `AssignmentModePolicy.Default` → `Free`; `AssignmentRules.For` → `Default`.
- `IncidentCatalog.DeclarableOnShort("CrossDock")` → `OnAMove` (`ShortMove`, `LocationMismatch`).
- Pruebas unitarias: `CrossDockPolicyCoversEveryMethod`, `IncidentCatalogTests` (declara como movimiento), y las listas por tipo que ya
  existen (`AssignmentModeTests`, `AssignmentSettingsHandlerTests`, `SupervisorTaskActionsTests`).
- RED: build de `Modules.Wms.UnitTests` (`CrossDock` no existe). Commit `feat(wms): CrossDock task type in every policy`.

### Tarea 2 · Interruptor por bodega en el dominio y la base (`AddCrossDock`)

- `Warehouse.CrossDockEnabled` (false), `Warehouse.CrossDockMaxWaitHours` (24), `Warehouse.SetCrossDock(enabled, maxWaitHours, now)`:
  sube `Version` y `UpdatedAt` sólo si algo cambió; fuera de 1..168 lanza `ArgumentOutOfRangeException` (el validador da el 422).
- Modelo EF: columnas `cross_dock_enabled boolean NOT NULL DEFAULT false`, `cross_dock_max_wait_hours smallint NOT NULL DEFAULT 24`,
  `CK_warehouses_cross_dock_max_wait_hours` (1..168); `CK_tasks_type` y `CK_task_assignment_modes_type` += `'CrossDock'`.
- Migración aditiva `AddCrossDock`; su `Down` quita las columnas y **no** estrecha los `CHECK` (§8).
- `WarehouseDto` += `CrossDockEnabled`, `CrossDockMaxWaitHours` al final (comentario BFF), mapeados en `WarehouseDtoMapper`.
- Pruebas: unitaria `SetCrossDockBumpsTheVersionOnlyOnChange`; mapeo (`AssignmentSettingsMappingTests`); integración
  `CrossDockMigrationAddsTheSwitchAndTheType` (columnas, default, `CHECK`) y las listas por tipo de `AssignmentSettingsApiTests`.
- Commit `feat(wms): cross-dock switch per warehouse (AddCrossDock)`.

### Tarea 3 · Ruta `PUT /warehouses/{warehouseId:guid}/cross-dock`

- `SetWarehouseCrossDockRequest(bool Enabled, int MaxWaitHours, long Version)`, comando aplanado, validador (`Version > 0`,
  `MaxWaitHours` 1..168 → 422 `validation.failed` con `errors`), handler como `SetPrincipalWarehouseHandler`: `wms.warehouse.manage`,
  transacción, `GetAsync`, `WmsVersions.Ensure` (412), `SetCrossDock`, auditoría `wms.warehouse.updated` con los dos campos si cambió,
  responde `WarehouseDto`. Sin cambio no escribe.
- Pruebas de integración: `TheSwitchRouteIs403ForAnotherTenantAnd412OnAStaleVersion`, `TheSwitchRouteTurnsOnAndValidatesTheHours`.
- Commit `feat(wms): PUT warehouses/{id}/cross-dock`.

### Tarea 4 · `OutboundOrder.ApplyCrossDock`

- Recibe `OutboundLineReplenishment` (lo confirmado y lo cubierto por línea): `allocated += confirmed`, `awaiting −= covered`,
  `picked += confirmed` con las guardas de `ApplyPicked`; recalcula con `anyTaken` si algo llegó; cancelado no cambia; `Packed`, `Staged` o
  `Shipped` lanza `InvalidOperationException`. Lo usa el gancho de T8b; nace aquí porque el spec lo pone en T8a.
- Unitarias: `ApplyCrossDockMovesAwaitingToAllocatedAndPicked`, `ApplyCrossDockOnAPackedOrderIsADefect`.
- Commit `feat(wms): outbound orders apply a closed cross-dock`.

### Tarea 5 · Planificador puro del cruce

- `CrossDockPlanner.Plan(parts, orders, rules, today)` en `Domain/Outbound`: recorre las partes recibidas en orden y, por cada una, los
  pedidos en orden `due_at` (nulos al final), `released_at`, `id` (D-5) y sus líneas `Short` de la variante por posición; corta
  `min(resto de la parte, faltante de la línea)`. Salta la parte si el lote no es apartable (D-9): serie nunca; con lotes sólo con lote; sin
  lotes sólo sin lote; lote vencido antes de `today` no. Devuelve las porciones y lo que sobra de cada parte.
- Unitarias: `CrossDockPlanSplitsAPartAcrossOrdersByDueAt`, `CrossDockPlanSkipsSerialExpiredAndWrongLotPolicy`,
  `CrossDockPlanNeverTakesMoreThanTheLineIsShort`.
- Commit `feat(wms): pure cross-dock plan`.

### Tarea 6 · El muelle nunca es candidato de asignación (D-3)

- `PickCandidateReader.ReadAsync` += `AND l.role <> 'Receiving'`.
- Integración `TheDockIsNeverAnAllocationCandidate` (stock `Available` sembrado en el muelle: asignar deja la línea `Short`).
- Commit `feat(wms): the receiving dock is never an allocation candidate`.

### Tarea 7 · Cruce en `ReceivingStockPoster` (los tres caminos)

- `IOutboundOrderRepository.ListCrossDockCandidatesAsync(tenant, warehouse, owner, variantIds)`: sin rastreo, pedidos `Short` con alguna
  línea `Short` de esas variantes, con `OrderId`, `DueAt`, `ReleasedAt`.
- `WarehouseTask.CreateCrossDock` (publicada, del sistema, origen `OutboundOrder`, vencimiento del pedido; cada línea `Available`, desde el
  muelle, sin destino y con su asignación) y `WarehouseTaskLine.CreateCrossDock`.
- `CrossDockReceiving` (Application), llamado por el poster después del reparto y de los lotes, **antes** de numerar novedades:
  interruptor de la bodega, estación `Packing` activa (`OutboundPackingStations.HasActive`), partes `Received`; candidatos sin bloquear,
  candados `inventory-document:Order:{orderId:N}` por `OrderId` ascendente, relectura rastreada y descarte de lo que ya no está `Short`;
  plan puro; por cada pedido tocado: asignación (`Reservation.OpenLocated` en el muelle), `ShrinkAsync` de la demanda,
  `ApplyAllocationPass` (suma `awaiting`), auditoría `wms.outbound.cross_dock_planned`. Las tareas `CrossDock` se numeran con `task-seq`
  junto con los `Putaway` (después de `incident-seq`), antes del ledger.
- El poster: `PutawayLines` recibe las partes ya descontadas; el lote del ledger lleva, por parte, la entrada `Received` del resto y la
  `Available` de lo cruzado, más un `ReservationShift(+q)` por clave del muelle; después del ledger, `EnqueueChangesAsync` y
  `OutboundPickPlanner.SyncAsync` de cada pedido tocado. `AddReceived` sigue con la cantidad completa.
- Integración (clase `ReceivingCrossDockTests`): `ConfirmingWithTheSwitchOffCreatesOnlyPutaway`,
  `ConfirmingCrossDocksTheShortQuantityAndPutsAwayTheRest`, `TheCrossDockedQuantityIsReservedAtTheDockInTheSameBatch`,
  `ALineCoveredByCrossDockIsNoLongerShort`, `CrossDockPicksOrdersByDueAtNullsLast`, `OnlyShortOrdersOfTheSameWarehouseAndOwnerAreCandidates`,
  `WithoutAnActivePackingStationNothingIsCrossDocked`, `CompleteLotAndLateCountAlsoCrossDock`,
  `ReceiptAndManualAllocateOfTheSameOrderSerialize`.
- Antes de escribir: barrido de `LockAsync("inventory-document:` para confirmar que ningún camino toma `Order` antes que `PurchaseOrder`
  (§7); el resultado va a `.claude/rules/wms.md` en el merge del bloque.
- Commit `feat(wms): cross-dock short orders when a receipt is confirmed`.

## Bloque 2 · T8b · Ejecución, cierre, cancelaciones y alerta

### Tarea 8 · `confirm` y `short` de un `CrossDock`

- `ConfirmTaskLine`: en un `CrossDock` el destino es una ubicación física, activa, de rol `Packing` de la bodega (si no, 422
  `wms.task.location_invalid`), sin `overrideReason`, lote igual; `carriesReservation = line.ReservationId`; parcial con
  `ReplenishReservations.FollowTheRest`. `OperatorLineRunner.LockNumberingBeforeLedgerAsync` += `CrossDock` (el cierre puede crear un
  `Putaway` o re-asignar).
- `ShortTaskLine`: `ShortMove`/`LocationMismatch` con su `Count` del muelle, sin movimiento.
- `take`, `deliver`, `pack`, `count` sobre `CrossDock`: 422 `wms.task.invalid_transition` (verificar que ya sale así).
- Integración: `ConfirmingACrossDockMovesToAPackingStationWithTheAllocation`, `ConfirmingToANonPackingLocationIs422`,
  `APartialConfirmFollowsTheRestAtTheDock`, `CrossDockWithoutPutawayPerformIs403`, `CrossDockActionsAreIdempotentByKey`.

### Tarea 9 · Gancho de cierre `OutboundCrossDockClosedHook`

- Primer gancho para `CrossDock` de origen `OutboundOrder` (registro en el notificador, antes de `UnblockDependentsHook`): §5.5 pasos 1-7
  (`ApplyCrossDock`, soltar lo que quedó en el muelle con `ReservationShift` negativo y `RestoreAsync`, `Putaway` de devolución desde el
  muelle por lo de una línea cancelada, re-asignación con `releases`, `OutboundPackPlanner.SyncAsync` siempre al final).
- Integración: `ClosingTheCrossDockCountsItAsPickedAndCreatesThePack`, `ACrossDockAddsLinesToAnOpenPack`,
  `AShortCrossDockReleasesCountsTheDockAndReallocates`, `CancellingTheCrossDockReturnsTheDockStockWithAPutaway`,
  `TheOrderInvariantHoldsThroughCrossDock`. Arquitectura: `CompositionRootTests` (gancho).

### Tarea 10 · Cancelación, `accept-short` y `Adjust`

- `OutboundReturns` suma las filas del pedido en ubicaciones de rol `Receiving`; `AcceptShortOutboundOrder` rechaza con un `CrossDock`
  abierto (como con un `Replenish`); `OutboundOrderAdjuster` trata la fila del muelle como una de reserva (suelta, cancela la línea del
  `CrossDock`, `Putaway` desde el muelle).
- Integración: `CancellingTheOrderReturnsWhatWasAtTheDock`, `AcceptShortWithAnOpenCrossDockIs422`, `AdjustReleasesWhatWasAtTheDock`.

### Tarea 11 · Ficha y alerta de espera

- `OutboundAllocationDto.Kind = "CrossDock"` para una asignación abierta en una ubicación de rol `Receiving`.
- `TaskBoardDto.CrossDockWaiting` (lista completa, en orden de `since`) y `CrossDockWaitingDto`; `crossDockWaitingSince` en
  `OutboundOrderSummaryDto` y `OutboundOrderDto`, calculados al leer contra `completed_at` y `cross_dock_max_wait_hours` (D-11, D-12).
- Integración: `TheBoardListsCrossDockWaitingAfterTheThreshold`, `TheOrderAllocationShowsKindCrossDock`. Arquitectura:
  `TaskForwardCompatibilityTests` y el `CHECK` de tipos.

## Riesgo de despliegue

Bajo con el interruptor apagado (§8 del spec, D-14): migrar, desplegar todos los pods y recién entonces encender `cross-dock` en las
bodegas que el owner pida. **Entre T8a y T8b el interruptor no se enciende**: T8a crea `CrossDock` pero confirmarlos (destino de empaque,
llevar la asignación) y su cierre llegan con T8b; un `confirm` en T8a lo frena el ledger (`wms.stock.reserved`) sin mover nada.

## Desviaciones internas (V-n)

Ninguna cambia una ruta, un campo, un código, un permiso ni la arquitectura aprobada.

- **V-1 (T8a). El cruce se parte en tres momentos del poster** (`CrossDockReceiving.PlanAsync`, `CreateAsync`, `FinishAsync`). §5.2 lo pone
  entero antes de numerar novedades, pero `ShrinkAsync` envía lo pendiente y mandaría a la base un lote recién creado antes de `incident-seq`,
  al revés del orden de §7. Antes de numerar sólo se toman los candados de los pedidos y se reparte; las escrituras van después de
  `incident-seq` y `task-seq` y antes del ledger.
- **V-2 (T8a). Una asignación (y una línea de tarea) por línea del pedido y lote**, aunque la cantidad venga de varias líneas de la orden de
  compra. El documento de entrada conserva su `sourceLineId` por movimiento.
- **V-3 (T8a). Más de `WarehouseTask.MaxLines` (100) asignaciones de un pedido en una confirmación siguen en otro `CrossDock`.** D-7 pide uno
  por pedido; sin esto, la recepción fallaría con `wms.task.line_invalid`.
- **V-4 (T8a). Una variante sin perfil guardado se trata como sin seguimiento** en el reparto. El alocador crea el perfil por defecto; acá
  guardarlo adelantaría un envío a las numeraciones. Abrir el documento ya crea el perfil de sus variantes.
- **V-5 (T8a). `ApplyCrossDock` recibe `OutboundLineReplenishment`**, el registro del `Replenish`, en vez de uno nuevo igual.
- **V-6 (T8a). Se bloquean todos los candidatos**, no sólo los que el reparto toca: es lo que dice §5.2. Con muchos pedidos cortos de una
  variante es un candado y una lectura por pedido dentro de la confirmación.
- **V-7 (T8b). El `short` de un `CrossDock` sólo admite `quantityFound = 0`.** §5.4 dice «sin movimiento» y la línea no tiene destino: con algo
  encontrado responde el 422 `wms.task.location_invalid` que ya existía, con su propio texto (se confirma antes lo llevado).
- **V-8 (T8b). Al cerrar, la línea cancelada se reconoce por su motivo y no por su estado**, porque cancelar una con algo movido la deja `Short`
  (DA-35) y su mercancía sigue en el muelle. Y lo cubierto es lo confirmado más lo que sigue en el muelle (§5.5 decía lo planeado): es lo mismo
  salvo tras un `Adjust`, que ya descontó lo suyo.
- **V-9 (T8b). `OutboundPackPlanner` no agrega ni crea nada mientras el pedido tenga un `CrossDock` abierto con algo confirmado.** Eso todavía
  no cuenta como entregado (§5.4) y un faltante de empaque soltaría más de lo entregado. El cierre del `CrossDock` siempre vuelve a sincronizar.
- **V-10 (T8b). Orden de `Adjust` con mercancía en el muelle:** primero las filas del muelle que caben enteras en lo que sobra, después las
  estaciones y carriles (a lo sumo lo entregado), y al final una fila del muelle más grande, que se suelta entera; su resto vuelve a ser demanda.
  Sólo mira las filas que lleva un `CrossDock` abierto, no el rol de la ubicación.
- **V-11 (T8b). La espera sólo cuenta los `CrossDock` que llevaron algo**, y `quantity` es, por variante y lote, el menor entre lo cruzado y lo
  suelto en estaciones: ninguna fila dice si llegó cruzada o recogida.
- **V-12 (revisión de T8a). «El muelle» es la ubicación `receiving_dock_id` de la bodega o una de rol `Receiving`** (`Warehouse.IsReceiving` y el SQL de
  `PickCandidateReader`, también para el destino de un `Replenish`): el rol se puede editar y la recepción usa la ubicación.
- **V-13 (revisión de T8a). `OutboundPickPlanner` salta las asignaciones de toda línea de un `CrossDock` abierto**, no sólo de las abiertas: la de
  una línea cancelada la suelta el cierre.

**Barrido de candados de §7 (2026-12-02, `df73bff73`):** `inventory-document:PurchaseOrder` lo toman sólo `ReceivingStockPoster` e
`InventoryEventApplier` (un documento por mensaje). Ningún camino que tenga `inventory-document:Order` lo pide después: no hay ciclo.
