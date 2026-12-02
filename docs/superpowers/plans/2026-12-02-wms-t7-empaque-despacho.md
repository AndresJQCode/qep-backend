# WMS T7 (empaque en placas, alistamiento y despacho) — plan de implementación

> **Para agentes:** sub-skill obligatoria: superpowers:subagent-driven-development (o superpowers:executing-plans), **por bloques** según
> `CLAUDE.md` § «Ejecución de planes: por bloques»: un implementador por bloque, una revisión por bloque, cada tarea con su commit. Los pasos
> usan casillas (`- [ ]`).

**Meta:** que un pedido de salida `Picked` se verifique y empaque en placas (`HandlingUnit`), quede `Packed` con el evento
`wms.outbound.packed.v1`, Quotations lo marque `Prepared` con `origin = WmsPacking`, se aliste en un carril y se despache con un escaneo por
placa, con la reserva viajando con la mercancía hasta que sale y la salida del inventario ocurriendo **una sola vez** (al despachar).

**Arquitectura:** la placa es un agregado nuevo del área `Inventory` (`wms.handling_units`); el ledger deja de rechazar unidades, bloquea las
placas antes que los saldos y verifica «una placa, una ubicación». La reserva entra a la placa dentro de la misma ubicación
(`reservations.handling_unit_id`). El `Pack` es un tipo de tarea de un paso con una única autoridad (`OutboundPackPlanner`) bajo el candado
`inventory-document:Order`, sin `task_dependencies`; se cierra con `finish`, que compara el pedido contra Quotations por líneas
(`ORDER_CHANGED`) y publica el evento por el outbox. Las acciones del operario siguen el molde de `OperatorLineRunner`.

**Stack:** .NET 10, EF Core + Npgsql, xUnit v3, Testcontainers (integración), FluentValidation.

**Spec:** [`docs/superpowers/specs/2026-12-02-wms-t7-empaque-despacho-design.md`](../specs/2026-12-02-wms-t7-empaque-despacho-design.md),
**aprobado por el owner el 2026-12-02** con D-1 a D-27 tal como recomienda, los cambios de arquitectura y contrato de §11 y despliegue con
corte. D-12 sigue con una pregunta abierta (interruptor apagado) que sólo toca T7b. Escrito contra `develop` `b8ac24693`; este plan se
contrastó con `develop` `a21ca6989` (mergeado en la rama).

Rama `feature/wms-t7-empaque`, worktree `qep-backend-worktrees/wms-t7-empaque`. Orden obligatorio: T7a → T7b → T7c.

---

## Desviaciones del spec frente al código actual

**Clase:** `CONTRATO` o `ARQUITECTURA` = cambia lo aprobado y lo aprueba el owner **antes** de implementar la tarea que lo toca; `interno` =
detalle que no cambia contrato ni arquitectura (se informa, no se pide aprobación). Lo que el spec §15 dejó «sin verificar» está acá.

| # | El spec dice | El código hoy | Propuesta | Clase | Bloque |
| --- | --- | --- | --- | --- | --- |
| V-1 | §5.4: la línea del `Pack` tiene `to_location_id` = la misma estación. | `WarehouseTaskLine.Create` rechaza `to == from` (`Domain/Tasks/WarehouseTaskLine.cs:75-78`); la base no tiene `CHECK` sobre eso (`WarehouseTaskModel.cs:139-151`). | Fábrica propia `WarehouseTaskLine.CreatePack` (sin esa guarda), `Available`, con lote y `reservation_id` de la fila. | interno | T7a |
| V-2 | §5.4: el `Pack` no cierra al empacar la última unidad; cierra con `finish`. | `WarehouseTask.CloseIfFinished` cierra toda tarea sin líneas abiertas (`WarehouseTask.cs:1354-1368`), y `ConfirmLine` lo llama. | `CloseIfFinished` no cierra un `Pack` (salvo por cancelación); `WarehouseTask.FinishPack` lo cierra `Done`. | interno (es el «`finish` sin línea» de §11.6) | T7a |
| V-3 | §5.4/§5.6: `MarkPacked` deja el pedido `Packed`; D-24 sólo dice que `Staged` es «estado guardado». | `OutboundOrder.Recompute` deriva el estado de las líneas en cada pasada (`Domain/Outbound/OutboundOrder.cs:203-220`): un recálculo posterior bajaría `Packed` a `Picked`. | `Packed` (y luego `Staged`, `Shipped`) son estados guardados: `Recompute` no los toca. | interno | T7a |
| V-4 | §5.4 paso 5 (D-20): el faltante del `Pack` suelta lo que falta con `OutboundOrder.ReleaseAllocated`. | `ReleaseAllocated` lanza si se suelta más de `allocated − picked` (`OutboundOrder.cs:386-403`): lo que falta en la estación **ya cuenta** en `quantity_picked`. | Método nuevo `OutboundOrder.ReleaseFromPacking(...)`: baja `picked` y `allocated`, deja la línea `Short` y recalcula (el pedido pasa por `Short`, que sí admite asignar: `EnsureCanAllocate`). | interno | T7a |
| V-5 | §5.4 paso 5: en un `Pack`, `quantityFound` es «lo que sí está (ya empacado o por empacar)». | `WarehouseTask.ShortLine` toma `quantityFound` **relativo a lo que falta** y lo **confirma** (`WarehouseTask.cs:922-998`); en un `Pack` confirmar = meter en placa, y lo encontrado sin empacar no está en ninguna. | `WarehouseTask.ShortPackLine(found)`: `found` es el total presente de la línea (`confirmado ≤ found < planeado`), no confirma nada; falta = `planeado − found`. Lo encontrado sin empacar sigue asignado suelto en la estación y `OutboundPackPlanner` le crea una línea nueva en el mismo `Pack`. Mismo cuerpo HTTP de `short`. | interno (implementa el texto del spec) | T7a |
| V-6 | §5.5/§5.4 paso 5: el alocador re-asigna tras un faltante del `Pack`. | `OutboundAllocator.ApplyAllocationPass` exige `Pending`/`Short` (`OutboundOrder.cs:151-157`). Con V-4 el pedido pasa por `Short` antes: funciona. Con el pedido `Packed` **no** (lo necesitará `Adjust`, T7c). | T7a: nada más. T7c: `Adjust` deshace `Packed` (vuelve a `Picking`/`Short` por cantidades) antes de re-asignar; se diseña en su tarea. | interno (T7a); a revisar en T7c | T7a/T7c |
| V-7 | §6.2: `confirm` en un `Stage` con `toLocationId` de rol `Shipping` y sin `overrideReason`. | `ConfirmTaskLineHandler.ResolveDestinationAsync` exige el destino planeado o un motivo con `AllowsDestinationOverride` (`Application/Tasks/ConfirmTaskLine.cs:150-180`): una línea sin destino planeado no se confirma sin motivo. **Lo que §15 no verificó.** | Rama propia para `Stage` antes de esa resolución (destino de la bodega, físico, `Active`, rol `Shipping`; si no, `wms.task.location_invalid`). | interno | T7b |
| V-8 | §6.2: `confirm` en un `Pack` es `wms.task.invalid_transition`. | Con V-1 la línea tiene `to == from`: `IsSuggested(from)` dejaría pasar un `confirm` estación → estación. | `ConfirmTaskLineHandler` rechaza `Pack` (y luego `Stage` sin la rama V-7, `Exchange`) antes de resolver destino. `take`/`deliver` ya lo rechazan (`IsTwoStep` falso); `count` también (`ConfirmsByCount` falso). | interno | T7a |
| V-9 | §7: `short` de un `Pack` toma `task-seq` antes de los saldos (re-asigna y puede crear un `Pick`). | `OperatorLineRunner.LockNumberingBeforeLedgerAsync` sólo lo toma para `Replenish` y `Pick` (`OperatorLineRunner.cs:89-92`). | Sumar `Pack` (y `Exchange` en T7c). | interno | T7a |
| V-10 | §5.4 paso 2: «`FollowReservationRest`, que ya no mira el tipo». | Ya no lo mira: `ReplenishReservations.FollowTheRest` vale para toda línea con asignación (`Application/Tasks/ReplenishReservations.cs:12-20`). | Sin cambio. | — | — |
| V-11 | §8: la migración T7a trae `task_lines.handling_unit_id`, `variant_id` nulo y `CK_task_lines_subject`. | Sólo la línea del `Stage` (T7b) no tiene variante; `WarehouseTaskLine.VariantId` es `Guid` y lo leen ~30 sitios (ledger, composer, recorder, planificadores). | Mover esas tres piezas a la migración de T7b (`AddStagingAndDispatch`), con el `Stage`. Las tres migraciones se despliegan juntas (una rama, un merge), como V-15 de T6. `TaskLineDto.handlingUnitId/handlingUnitCode` también llegan en T7b; T7a suma `quantityPacked`. | interno | T7a→T7b |
| V-12 | §5.4 paso 6 (D-21): `PackOver` por `POST /incidents` crea un `Count` ciego de la estación. | `IncidentCatalog.DeclarableStandalone` sólo admite `UnreadableLabel` y `LocationMismatch` (`Domain/Control/IncidentCatalog.cs:31-32`); `ReportIncidentHandler` no valida el rol de la ubicación. | `PackOver` entra en `DeclarableStandalone` y `RequestsVerification`; el handler exige ubicación de rol `Packing` y variante (si no, `wms.incident.type_not_allowed`). | interno | T7a |
| V-13 | §5.5: `Accept` de `OrderChanged` guarda la versión en `outbound_orders.source_version` y las líneas vistas en la novedad. | `ResolveIncidentHandler` sólo bloquea la novedad (`TryLockDocumentAsync`) y no conoce pedidos de salida; `Incident` ya guarda un JSON (`payload`, usado por `SyncConflict`). | La novedad `OrderChanged` guarda en `payload` `{ orderVersion, lines[] }`; `Accept` toma después el candado `inventory-document:Order`, pone `source_version` con `OutboundOrder.AcceptSourceVersion` y `finish` acepta el pedido si sus líneas físicas son las de la última `OrderChanged` aceptada de ese `Pack`. | interno | T7a |
| V-14 | §6.1: etiqueta de la placa por `POST /handling-units/labels`. | `IWmsLabelRenderer` sólo tiene etiquetas de ubicación, con plantilla Typst embebida (`Infrastructure/Pdf/LocationLabelRenderer.cs`). | Método nuevo `RenderHandlingUnitLabelsAsync` y plantilla `handling-unit-label.typ` embebida; mismo gateway (`IWmsPdfGateway`). | interno | T7a |
| V-15 | §6.3: `TaskDto.canFinish/finishBlockers`. | No hay precedente de bloqueos calculados en el `TaskDto`; el composer ya lee el pedido para `deliveryKind`. | El composer los calcula para el `Pack` con las mismas consultas que `finish` (sin la lectura de Quotations, que es de `finish`). | interno | T7a |
| V-16 | §9 bloque 1: «la clase completa, una vez al final del bloque». | El encargo prohíbe correr clases completas y el gate. | Toda corrida de integración del implementador se filtra por nombre de prueba; la clase completa y el gate los corre la sesión que cierra la rama. | interno | todos |
| V-17 | §6.3: `OutboundOrderSummaryDto.handlingUnitCount/partial/shippedAt` y `OutboundOrderDto.handlingUnits/shipped*/trackingNumber/partial`, `lines[].quantityWaived`. | T7a no los trajo (revisión del bloque T7a). | Llegan en T7b (`feat(wms): outbound orders show boxes, shipping and partial`). `handlingUnits` y `handlingUnitCount` cuentan las placas vivas (no `Closed`): tras el despacho van en cero. Si el owner quiere ver las placas despachadas, es una decisión aparte. | interno | T7b |
| V-18 | §10: `DispatchKeepsTheNegativeBrake` con un despacho que pasaría de lo que hay. | Con `CK reserved <= on_hand` y las reservas cuadradas, ese estado no se puede armar sin descuadrar la reserva (el ledger lanza `InvalidOperationException`, un defecto). | La prueba fija lo observable del freno: el documento de la salida es `OutboundOrder` (fuera de `IsSaleDebit`) y ningún saldo físico queda negativo. | interno | T7b |
| V-19 | Plan T7b: 2.2 y 2.3 con su commit cada una. | El procesador del inbox y el aplicador sólo compilan juntos. | Un commit (`feat(quotations): prepare orders packed by the warehouse`). | interno | T7b |
| V-20 | §5.9: `accept-short` exige «ningún `Replenish` abierto», sin código propio. | — | Responde la transición inválida (`wms.outbound.invalid_transition`, `AcceptShort`); no se inventó un código. | interno (decisión pendiente si el owner quiere otro) | T7b |
| V-21 | Revisión T7a #2: `finish` con el pedido fuera de `Picked`. | `MarkPacked` lanzaba la transición después de tocar placas y tarea. | `canFinish` falso con el bloqueador `wms.outbound.invalid_transition` (código existente) y `finish` lo responde antes de mutar. | interno | T7b |
| V-22 | Revisión T7a #6: filtrar por `DemandLineId` en `RowsAsync`, `unpack` y el faltante de empaque. | `OutboundPackPlanner` cubre por clave (estación, variante, lote) con una sola línea del `Pack`; filtrar por línea del pedido dejaría sin mover las filas de la otra. El faltante ya reparte por `DemandLineId` de cada fila. | Sin cambio de código; lo fija `TwoOrderLinesOfTheSameVariantArePackedAndCountedApart`. | interno | T7b |
| V-23 | §5.10: «→ QUAR, estado Quarantine» con `toControl`. | No hay una ubicación QUAR del sistema; existe el rol `Quarantine` (`LocationRole`). | Destino = la primera ubicación de rol `Quarantine`, física y `Active`, por `path`; sin ninguna, 422 `wms.task.location_invalid`. `TaskTypePolicy.DestinationStatus(tipo, estado, rol)` deja `Quarantine`. | interno (decisión pendiente si el owner quiere otra regla) | T7c |
| V-24 | §5.10 paso 1: «la línea del `Pick` cuya asignación es la de la línea del `Pack`». | Tras una toma parcial la línea del `Pick` sigue al resto del bin y ya no apunta a la fila entregada. | Primero la línea que apunta a una fila de A en la estación; si ninguna, la última que entregó esa variante y lote. Sin ninguna, 422 `wms.task.line_invalid`. El operario sale del último `LineTaken` y queda en `raw_payload` (`WrongItemFacts`), de donde lo lee `IncidentDto.pickedBy`. | interno | T7c |
| V-25 | §5.10 D-18: «origen desconocido» si el ledger no respalda B. | El ledger rechaza el lote entero. | Se decide antes, leyendo lo libre de B en el bin del pick (clave exacta, lote nulo = sin lote); si otro lo toma entre la lectura y el ledger, el ledger responde su 422. Conteos de B en el bin (enlazado a la novedad) y en la estación. | interno | T7c |
| V-26 | §5.11: la placa se rompe y la vacía se cierra. | El ledger sólo cierra una placa `Active` que deja vacía. | Al generar las devoluciones las placas `Building` se sellan (`Active`; vacías, `Closed`). | interno | T7c |
| V-27 | T7b dejó abierto: cancelar el `Pack` entero con algo empacado lo cerraba `Done` sin `finish`. | Placas con mercancía del pedido sin tarea que las termine. | Lo empacado se suelta del pedido (`ReleaseFromPacking`, demanda restaurada) y vuelve por un `Putaway` de devolución; sin re-asignar (como D-16); el pedido queda `Short`. La tarea sigue cerrando `Done` (DA-35). | interno | T7c |
| V-28 | §5.5 `Adjust`. | `OutboundOrder` no tenía cómo cambiar líneas. | `OutboundOrder.ApplySourceLines`; sólo con el pedido preparable en Quotations y lo que sobra en estaciones o carriles (si no, 422 `wms.incident.resolution_not_allowed`). Lo nuevo abre demanda y lo asigna el alocador en la misma llamada al ledger. | interno | T7c |
| V-29 | Plan T7c: orden 3.1 → 3.4. | `Adjust` (3.3) devuelve por `Putaway`, que trae 3.4. | Se commiteó 3.4 antes que 3.3. | interno | T7c |
**Ninguna desviación de T7a cambia contrato ni arquitectura más allá de lo aprobado:** T7a se implementa.

Sin cambios respecto al spec (verificado): los lectores de candidatos de la asignación ya filtran `handling_unit_id IS NULL`
(`OutboundRepositories.cs:202`, `StockReadQueries.cs:127, 151`), así que lo empacado nunca es candidato; `BalanceReconciliation` ya agrupa por
unidad (`BalanceReconciliation.cs:92-132`); `KnownTaskValues` sale del enum (`KnownTaskValues.cs:13-27`); la cancelación ya pasa por
`TaskClosedNotifier` (`OutboundCancellation.cs:63-95`); `IX_tasks_open_pick` se traduce en `WmsUnitOfWork.cs:629` (precedente para
`IX_tasks_open_pack`); el evento de integración se publica por `IWmsEventPublisher` (precedente `InboundClosedEvent`).

---

## Comandos

Siempre con `Set-Location "C:/Users/andre/OneDrive/Documentos2/repositories/QCode/templates/qep/qep-backend-worktrees/wms-t7-empaque"`.

- Build: `dotnet build src/Api/Api.csproj` (RED de compilación = esta salida).
- Unitarias: `dotnet test tests/Modules/Wms/Modules.Wms.UnitTests --filter "FullyQualifiedName~<Prueba>"`.
- Integración (antes, `Get-Process testhost -ErrorAction SilentlyContinue`; si hay una, esperar):
  `dotnet test tests/Modules/Wms/Modules.Wms.IntegrationTests --filter "FullyQualifiedName~<Prueba>"`.
- Arquitectura: `dotnet test tests/ArchitectureTests/ArchitectureTests --filter "FullyQualifiedName~<Prueba>"`.
- Migración: `dotnet ef migrations add <Nombre> --project src/Modules/Wms/Modules.Wms.Infrastructure --context WmsDbContext -o Persistence/Migrations`.

Commits: conventional, en inglés, con las líneas `Session:` y `Co-Authored-By:` del encargo.

---

## Bloque 1 · T7a · Placas y empaque

### Tarea 1.1 — Agregado `HandlingUnit`

Archivos: `Domain/Inventory/HandlingUnit.cs`, `HandlingUnitStatus.cs`, `HandlingUnitKind.cs`, `HandlingUnitCodes.cs`; códigos en
`Domain/WmsErrorCodes.cs`. Prueba: `tests/Modules/Wms/Modules.Wms.UnitTests/Inventory/HandlingUnitTests.cs`.

- [ ] RED: `HandlingUnitClosesWhenEmpty`, `AnActiveUnitDoesNotTakeMore`, `AClosedUnitNeverReopens`, `TheCodeIsHUPlusTheShortId` (build falla).
- [ ] GREEN: `OpenBox(tenant, warehouse, owner, location, sourceType, sourceId, by, now)` → `Building`; `EnsureCanTakeForPacking()`
  (`Closed` → `wms.handling_unit.closed`, `Active` → `wms.handling_unit.not_building`); `CloseBox(hasStock)` → `Active` o `Closed`;
  `CloseWhenEmpty(now)`; `MoveTo(location)` (`Closed` → `wms.handling_unit.closed`); código `HU:` + 12 hex del id (D-9).
- [ ] Commit `feat(wms): handling unit aggregate`.

### Tarea 1.2 — La reserva entra a la placa

Archivos: `Domain/Inventory/Reservation.cs`, `LedgerReservationRules.cs`. Prueba: `UnitTests/Inventory/LocatedReservationTests.cs`.

- [ ] RED: `AReservationTravelsIntoAUnitInTheSameLocation`, `ASplitKeepsTheUnit`, `CarryingChecksTheUnitOfTheOrigin`,
  `TravellingToTheSameKeyIsRejected`.
- [ ] GREEN: `HandlingUnitId`; `TravelTo(location, handlingUnit)` acepta otra ubicación **o** la misma con otra unidad; `Split` copia la
  unidad; `EnsureCanCarry` compara `reservation.HandlingUnitId` con `entry.From.HandlingUnitId`.
- [ ] Commit `feat(wms): reservations travel into a handling unit`.

### Tarea 1.3 — Esquema T7a (migración `AddHandlingUnitsAndPacking`)

Archivos: `Infrastructure/Persistence/HandlingUnitModel.cs` (nuevo), `InventoryLedgerModel.cs`, `WarehouseTaskModel.cs`, `OutboundModel.cs`,
`IncidentModel.cs`, `WmsDbContext.cs`, la migración. Prueba: `IntegrationTests/HandlingUnitMigrationTests.cs`.

- [ ] RED: `HandlingUnitsTableHasItsChecksAndIndexes`, `BalancesAndReservationsReferenceTheUnit` (falla: no hay tabla).
- [ ] GREEN: `wms.handling_units` (§5.3, `CK` de `kind` y `status`, `UNIQUE (tenant_id, code)`, índices); FK
  `stock_balances.handling_unit_id` y `reservations.handling_unit_id` (RESTRICT, a mano en la migración como las internas del ledger);
  `CK_tasks_type`/`CK_task_assignment_modes_type` += `Pack`; `IX_tasks_open_pack`; `CK_outbound_orders_status` += `Packed`;
  `quantity_packed`, `packed_at`, `packed_by`; `CK_incidents_type` += `PackShort`, `PackOver`, `OrderChanged`. **Sin** lo de V-11.
- [ ] Commit `feat(wms): schema for handling units and packing`.

### Tarea 1.4 — El ledger acepta placas

Archivos: `Infrastructure/Persistence/InventoryLedger.cs`, `IHandlingUnitRepository` (Application) y su repositorio. Pruebas:
`IntegrationTests/InventoryLedgerHandlingUnitTests.cs`.

- [ ] RED: `PackingMovesLooseStockIntoTheUnitWithItsReservation`, `AUnitCannotEndInTwoLocations`, `AClosedUnitReceivesNothing`,
  `AUnitOutsideItsLocationIs422`, `TheUnitRowIsLockedBeforeTheBalances` (se fija con dos transacciones cruzadas).
- [ ] GREEN: fuera `EnsureNoHandlingUnits`; `SELECT … FROM wms.handling_units … ORDER BY id FOR UPDATE` antes del primer saldo; al final del
  lote, ninguna unidad del lote con saldo `≠ 0` fuera de su `current_location_id` → 422 `wms.handling_unit.split_location`
  (`{ handlingUnitCode }`); una unidad `Closed` que recibe → `wms.handling_unit.closed`; `MoveCarriedReservations` pasa la unidad.
- [ ] Commit `feat(wms): ledger locks and checks handling units`.

### Tarea 1.5 — Tipo `Pack`, permiso y novedades de empaque

Archivos: `WarehouseTaskType.cs`, `TaskTypePolicy.cs`, `TaskAssignmentMode.cs`, `AssignmentRules.cs`, `TaskTypePermissions.cs`,
`TaskEventKind.cs` (`HandlingUnitOpened`, `HandlingUnitClosed`, `LineUnpacked` al final), `MovementReason.cs` (`Pack`), `IncidentType.cs`,
`IncidentCatalog.cs`, `WmsPermissions.cs`, `Bootstrapper/QepServiceCollectionExtensions.cs` (definición, política y plantilla «Operario de
bodega», D-10), `WmsTaskNoticePlanner.cs` (eventos nuevos = de avance). Arquitectura: `CompositionRootTests` y
`WarehouseRoleTemplatesTests` (autorizados en §11.2).

- [ ] RED: `PackPolicyCoversEveryMethod`, `IncidentCatalogHasThePackEntries`, `PackEventsAreProgressOnly`,
  `ThePackPermissionHasItsShapeAndPolicy` (arquitectura).
- [ ] GREEN según §5.4; `wms.pack.perform` riesgo `medium`, `Shape("wms.pack", "Empaque de pedidos", "perform")`.
- [ ] Commit `feat(wms): pack task type, permission and packing incidents`.

### Tarea 1.6 — Pedido de salida `Packed`

Archivos: `OutboundEnums.cs`, `OutboundOrder.cs`, `OutboundDtos.cs`, `OutboundOrderComposer.cs`. Prueba: `UnitTests/Outbound/OutboundOrderTests.cs`.

- [ ] RED: `OutboundOrderGoesPackedOnlyFromPicked`, `RecomputeKeepsPacked`, `ReleasingFromPackingLowersPickedAndLeavesTheOrderShort`,
  `AcceptingASourceVersionDoesNotFlagAChange`.
- [ ] GREEN: `MarkPacked(packedQuantities, by, now)`, `QuantityPacked`, `PackedAt`, `PackedBy`; `Recompute` no toca `Packed` (V-3);
  `ReleaseFromPacking` (V-4); `AcceptSourceVersion` (V-13); `AllowedActions(Packed) = [Cancel]`. DTO: `quantityPacked`, `packedAt`,
  `packedBy`, `packedByName`, `allocations[].kind = "Packed"`.
- [ ] Commit `feat(wms): outbound orders become packed`.

### Tarea 1.7 — `OutboundPackPlanner`

Archivos: `Application/Outbound/OutboundPackPlanner.cs`, `WarehouseTask.CreatePack/AddPackLines`, `WarehouseTaskLine.CreatePack`,
`DeliverTask.cs`, repositorio (`FindOpenPackIdAsync`), `WmsUnitOfWork` (23505 de `IX_tasks_open_pack`). Pruebas:
`IntegrationTests/Outbound/OutboundPackingApiTests.cs`.

- [ ] RED: `DeliveringTheLastPickCreatesOnePack`, `ARepickAddsLinesToTheOpenPack`, `APartialDeliveryCreatesNoPack`.
- [ ] GREEN: crea el `Pack` al llegar a `Picked`; agrega una línea por fila suelta del pedido en una estación `Packing` que ninguna línea
  abierta del `Pack` apunta; tope 100.
- [ ] Commit `feat(wms): one pack per outbound order`.

### Tarea 1.8 — Abrir, empacar, desempacar y cerrar placa

Archivos: `Application/Tasks/PackTask.cs` (comandos, validadores, handlers), `TaskDtos.cs`, `WarehouseTaskDtoComposer.cs`,
`Api/TaskEndpoints.cs`, `WarehouseTask` (`OpenBox`, `PackLine`, `UnpackLine`, `CloseBox` como hechos), `IHandlingUnitRepository`.

- [ ] RED: `PackingCarriesTheAllocationIntoTheBox`, `APartialPackLeavesTheRestAllocatedLoose`, `UnpackingFromABuildingBoxReturnsItLoose`,
  `ClosingAnEmptyBoxClosesTheUnit`, `NothingPackedCountsAsAvailable`, `PackActionsAreIdempotentByKey`, `PackWithoutThePermissionIs403`,
  `ForeignTenantIs403OnEveryPackRoute`, `ConfirmOnAPackIs422`.
- [ ] GREEN según §5.4 pasos 1-4 y §6.1.
- [ ] Commit `feat(wms): open, pack, unpack and close boxes`.

### Tarea 1.9 — `finish`, `ORDER_CHANGED` y `wms.outbound.packed.v1`

Archivos: `Application/Tasks/FinishPack.cs`, `Application/Outbound/OutboundPackedEvent.cs`, `IWmsEventPublisher`/`WmsEventPublisher`,
`ResolveIncident.cs` (Accept de `OrderChanged`), `TaskEndpoints.cs`.

- [ ] RED: `FinishWithLooseStockIs422`, `FinishWithAnOpenBoxIs422`, `FinishMarksTheOrderPackedAndPublishesTheEvent`,
  `APaymentMarkInQuotationsIsNotAnOrderChange`, `ALineEditInQuotationsBlocksFinishWithOrderChanged`,
  `OrderChangedIsSavedBeforeThe422AndNotDuplicated`, `AcceptingOrderChangedLetsFinishPass`, `ThePackedEventContractIsFixed` (unitaria).
- [ ] GREEN según §5.4 «Cierre del `Pack`», §5.5 y §5.6 (sin `Stage`: lo agrega T7b).
- [ ] Commit `feat(wms): finish packing with order change detection`.

### Tarea 1.10 — Faltante y sobrante en empaque

Archivos: `ShortTaskLine.cs`, `WarehouseTask.ShortPackLine`, `ReportIncident.cs`, `IncidentCatalog.cs`.

- [ ] RED: `APackShortReleasesCountsAndReallocates`, `APackOverCreatesACountOfTheStation`.
- [ ] GREEN según §5.4 pasos 5-6 y V-4, V-5, V-12.
- [ ] Commit `feat(wms): pack shortages and overages`.

### Tarea 1.11 — Cancelación con placas

Archivos: `OutboundCancellation.cs`.

- [ ] RED: `CancellingAnOrderWithBoxesReleasesWithTheUnit`.
- [ ] GREEN: el `ReservationShift` usa la unidad de la reserva; el `Pack` abierto se cancela por el sistema. (Los `Putaway` de devolución
  son de T7c.)
- [ ] Commit `fix(wms): cancelling an order releases allocations inside boxes`.

### Tarea 1.12 — Lectura y etiqueta de la placa

Archivos: `Application/Inventory/HandlingUnitQueries.cs`, `Api/HandlingUnitEndpoints.cs`, `Infrastructure/Pdf/handling-unit-label.typ`,
`LocationLabelRenderer.cs` (o `HandlingUnitLabelRenderer.cs`).

- [ ] RED: `ByCodeFindsTheUnitAnd404sAnother`, `GetUnitOfAnotherTenantIs403`, `LabelsNeedThePackPermission`.
- [ ] GREEN según §6.1 y §6.3 (`HandlingUnitDto`).
- [ ] Commit `feat(wms): read and label handling units`.

Al cerrar el bloque: `.claude/rules/wms.md` (placas en el ledger, `Pack`, `finish`) en el merge.

---

## Bloque 2 · T7b · Quotations, alistamiento, despacho y parcial

Pendiente de la respuesta del owner a la pregunta de D-12 (interruptor apagado) sólo para la tarea 2.6.

| Tarea | Archivos | Pruebas RED (por nombre) | Commit |
| --- | --- | --- | --- |
| 2.1 Esquema T7b (`AddStagingAndDispatch` + V-11) | modelos y migración | `StageLinesNeedAVariantOrAUnit`, `TheStatusChecksTakeStagedAndShipped` | `feat(wms): schema for staging and dispatch` |
| 2.2 Inbox de Quotations (`AddQuotationsInbox`), `ClaimedOutboxConsumer`, worker, `MultiReplicaInventory` | `Modules.Quotations.Infrastructure/Messaging/*`, migración de Quotations, `Bootstrapper` | `AMalformedPackedEventIsMarkedProcessedAndCounted` | `feat(quotations): consume wms events with an inbox` |
| 2.3 `WmsOrderPackedApplier` | `Modules.Quotations.Application/WmsOrderPackedApplier.cs` | `APackedEventPreparesTheOrderWithWmsPacking`, `AnAlreadyPreparedOrderIsLeftAlone`, `ACancelledOrArchivedOrderIsLeftAlone`, `PreparingFromThePackedEventAppliesAutoArchive`, `APackedOrderIsPreparedWithWmsPackingAndTheBasicInventoryDoesNotTakeItOut` | `feat(quotations): prepare orders packed by the warehouse` |
| 2.4 Tipo `Stage`, línea con placa, `confirm` a `Shipping` (V-7), `OutboundStageClosedHook`, `Staged`; `finish` crea el `Stage` | `TaskTypePolicy`, `ConfirmTaskLine.cs`, `OutboundStageClosedHook.cs`, `FinishPack.cs` | `StagingMovesTheWholeBoxToALane`, `StagingToANonShippingLocationIs422`, `TheOrderIsStagedWhenEveryBoxIsInALane` | `feat(wms): stage boxes in shipping lanes` |
| 2.5 Despacho SK, `wms.shipment.dispatch`, `Shipped`, `wms.shipment.dispatched.v1` | `Application/Outbound/DispatchOutboundOrder.cs`, `OutboundEndpoints.cs`, `Bootstrapper` | `DispatchIsTheOnlyLedgerExitOfAnOutboundOrder`, `DispatchConsumesTheReservationsAndClosesTheBoxes`, `DispatchWithMissingOrExtraBoxesIs422`, `DispatchFromPackingCancelsTheOpenStage`, `DispatchIsServerKeyedByVersion`, `DispatchKeepsTheNegativeBrake` | `feat(wms): dispatch outbound orders` |
| 2.6 Interruptor y `accept-short` | `WmsSettings`, `SettingsEndpoints.cs`, `AcceptShortOutboundOrder.cs` | `AcceptShortNeedsThePartialSetting`, `AcceptShortWaivesTheRestAndCreatesThePack`, `AcceptShortWithStockInHandIs422`, `TheSettingsCarryPartialDispatchEvenWithoutARow` | `feat(wms): partial dispatch by company` |

Arquitectura (autorizado en §11): `CompositionRootTests` (permiso de despacho, consumidor), `MultiReplicaInventory`, `KnownTaskValues`,
`TaskForwardCompatibilityTests`, `IncidentForwardCompatibilityTests`, plantilla «Operario de bodega» (D-10).

## Bloque 3 · T7c · Producto equivocado, `Adjust` y devoluciones

| Tarea | Archivos | Pruebas RED (por nombre) | Commit |
| --- | --- | --- | --- |
| 3.1 Esquema T7c (`AddWrongItemExchange`) | modelos y migración | `IncidentsTakeAFollowUpTask` | `feat(wms): schema for wrong item exchanges` |
| 3.2 `wrong-item`, `WrongItemPicked`, `Exchange`, `ExchangeClosedHook` | `Application/Tasks/WrongItem.cs`, `ExchangeClosedHook.cs` | `AWrongItemFixesTheLedgerAndCreatesOneExchange`, `TheWrongItemIncidentNamesThePickAndItsOperator`, `AWrongItemWithDoubtReturnsToQuarantine`, `AWrongItemWithoutLedgerOriginOnlyBringsTheRightOne`, `FinishingTheExchangeResolvesTheIncidentAndThePackGoesOn`, `AShortExchangeBringReleasesAndReallocates`, `FinishIsBlockedWhileAWrongItemIsOpen` | `feat(wms): wrong item from picking` |
| 3.3 `Adjust` de `OrderChanged` (V-6) | `ResolveIncident.cs`, `OutboundOrder` | `AdjustRebuildsTheSnapshotAndReturnsTheExcess` | `feat(wms): adjust a packed order to the changed source` |
| 3.4 Devoluciones por `Putaway` en la cancelación | `OutboundCancellation.cs` | `CancellingAPackedOrderCreatesPutawaysFromTheStationAndBreaksTheBoxes`, `CancellingAStagedOrderCreatesPutawaysFromTheLane`, `WrongItemAndOrderCancellationNeverDeadlock` | `feat(wms): return cancelled packed goods to storage` |
