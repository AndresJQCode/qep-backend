# WMS T6 (picking de dos pasos, `HANDLING` y recuperación) — plan de implementación

> **Para agentes:** sub-skill obligatoria: superpowers:subagent-driven-development (o superpowers:executing-plans), **por bloques** según
> `CLAUDE.md` § «Ejecución de planes: por bloques»: un implementador por bloque, una revisión por bloque, cada tarea con su commit. Los pasos
> usan casillas (`- [ ]`).

**Meta:** que un pedido de salida asignado se recoja en dos pasos (tomar del bin a `HANDLING`, entregar en una estación `Packing`) con la
reserva viajando con la mercancía, sin que una tarea con mercancía en la mano vuelva sola al pool, y que el pedido quede `Picked` para T7.

**Arquitectura:** el núcleo de dos pasos vive en `WarehouseTask` (dominio puro, `IsTwoStep` en `TaskTypePolicy`); las acciones del operario
siguen el molde de `OperatorLineRunner`; el pedido de salida sincroniza su `Pick` con una sola autoridad (`OutboundPickPlanner`) bajo el
candado `inventory-document:Order`. El ledger no cambia: se usan `CarriesReservation`, `ReservationRests` y `ReservationShift` de T5.

**Stack:** .NET 10, EF Core + Npgsql, xUnit v3, Testcontainers (integración), FluentValidation.

**Spec:** [`docs/superpowers/specs/2026-11-29-wms-t6-picking-design.md`](../specs/2026-11-29-wms-t6-picking-design.md), aprobado por el owner el
2026-11-29 con D-1 a D-16 tal como recomienda. Escrito contra `develop` `9b9b36765`; este plan se contrastó con `develop` `abc3d5b5a`
(ya mergeado en la rama), que suma disponibilidad R1–R5, el reclamo por SignalR, FEFO sin vencidos y turnos por bodega.

Rama `feature/wms-t6-picking`, worktree `qep-backend-worktrees/wms-t6-picking`. Orden obligatorio: Bloque 1 → Bloque 2 → Bloque 3.

---

## Desviaciones del spec frente al código actual

Cada fila dice qué dice el spec, qué hay hoy en el código y qué propongo. **Clase:** `CONTRATO` o `ARQUITECTURA` = cambia lo aprobado y
**lo aprueba el owner antes de implementar la tarea que lo toca**; `interno` = detalle de implementación que no cambia contrato ni
arquitectura (se informa, no se pide aprobación).

| # | El spec dice | El código hoy | Propuesta | Clase |
| --- | --- | --- | --- | --- |
| V-1 | §5.3: el barrido (`ExpireLease`) manda a `NeedsRecovery` el `Pick` con stock en mano; supone que el lease vence por falta de latido. | El barrido es `TaskLeaseSweep.SweepBatchAsync` (`Infrastructure/Workers/TaskLeaseSweep.cs:36-95`): renueva al reclamante **vivo** (conectado y no `Paused`/`OffShift`) y vence sólo al que no lo está y ya pasó su plazo. `OperatorStopsWorking.StartTheLeaseAsync` (`Application/Availability/OperatorStopsWorking.cs:22-41`) fija `lease = cambio + 15 min` al pausar o salir de turno, también desde `ShiftCloser`. | Aceptar la consecuencia sin código nuevo: un operario que pausa, sale de turno (a mano o por el cierre automático) o se desconecta con mercancía en la mano deja su `Pick` en `NeedsRecovery` a los 15 min; al volver a `Available` lo retoma con `next` o `claim` (D-6). `PUT /me/availability` **no** se frena con stock en mano (`wms.md`: pausar nunca suelta). Pruebas que lo fijan en 2.3. | interno (comportamiento derivado; aviso al owner) |
| V-2 | §5.3 D-6: la persona retoma su `NeedsRecovery`; no dice qué pasa si pide **otra** tarea mientras tanto. | El motor R4 considera elegible a quien no tiene `InProgress` ni oferta (`Infrastructure/Persistence/AutoAssignmentStore.cs:152-175`); `ClaimTask` sólo mira `FindInProgressOfMemberAsync` (`Application/Tasks/ClaimTask.cs:59-75`); `next` en otra bodega no ve la `NeedsRecovery`. Resultado: al reconectarse, el motor le ofrece trabajo nuevo con la mercancía todavía en el carro, y si la deja vencer cobra 15 min de enfriamiento. | «Tiene mercancía en la mano» = es reclamante de una `NeedsRecovery`. Entonces: (a) el motor no le ofrece (cláusula `NOT EXISTS … status = 'NeedsRecovery' AND claimed_by_member_id = a.member_id` en la elegibilidad y en la revalidación de `WmsAssignmentWorker`); (b) `claim` de otra tarea responde 409 `wms.task.member_busy` con el id de la `NeedsRecovery`; (c) `next` en otra bodega, el mismo 409 (como hoy con la `InProgress`). | **CONTRATO** (comportamiento nuevo de `claim`/`next`) y regla del motor R4 |
| V-3 | §6.2: `GET /me/tasks` no cambia. | `GetMyTasksHandler` (`Application/Tasks/GetMyTasks.cs:32-39`) muestra sólo la `InProgress` (`current`) y las `Assigned` (`assigned`). Una `NeedsRecovery` no sale en «Mis tareas»: la app sólo la ve si pide `next`. | Incluir la `NeedsRecovery` del llamador (de esa bodega y de un tipo que puede hacer) en `assigned`, con su `status` y `quantityInHand`. | **CONTRATO** |
| V-4 | §5.13: «`NeedsRecovery` avisa en vivo a quien tenía el reclamo (`wmsTaskChanged`)», sin decir el `kind`; §5.3: el vencimiento con stock deja `NeedsRecovery` **sin** `LeaseExpired`. | El aviso al reclamante del spec 2026-12-01 §6.2 (`kind: "LeaseExpired"`) exige el hecho `LeaseExpired` (`Infrastructure/Realtime/WmsTaskNoticePlanner.cs:272-277`). Sin ese hecho, el reclamante no oiría nada. | `WmsTaskNoticePlanner`: `InProgress → NeedsRecovery` con el hecho `NeedsRecovery` manda `wmsTaskChanged { kind: "NeedsRecovery" }` al reclamante (sólo en vivo) y avisa al tópico de la bodega. | **CONTRATO** (valor nuevo de `kind` en el evento en vivo) |
| V-5 | §6.3: `recovery` del tablero lista «las `NeedsRecovery`». | Una `NeedsRecovery` reasignada queda `Assigned` con stock en mano (invariante de §5.3); si el nuevo operario no la reclama, no tiene lease ni sale en `recovery`. | `recovery` lista toda tarea abierta **no** `InProgress` con `quantityInHand > 0` (hoy: `NeedsRecovery` y `Assigned` tras reasignar), con `status` en cada fila. | **CONTRATO** (contenido de `recovery`) |
| V-6 | §5.4: `Cancel` de una tarea con algo hecho la deja `Done` «con el evento `Cancelled` en la historia del motivo». | `WmsTaskNoticePlanner` traduce cualquier hecho `Cancelled` a `kind: "Cancelled"` en vivo y lo manda a asignado y reclamante (`WmsTaskNoticePlanner.cs:~258-262`); `TaskEventKind.Cancelled` hoy siempre acompaña a `status = Cancelled`. | Al cancelar una tarea con algo hecho: un `LineCancelled` (con el motivo) por cada línea abierta y `Completed`; **sin** hecho `Cancelled`, `CancelledAt`/`CancelReason` nulos. El motivo queda en cada `LineCancelled` y en la auditoría `wms.task.cancelled`. Cambian dos pruebas de T1: `WarehouseTaskLeaseTests.CancellingAPartiallyConfirmedOnlyLineCancelsTheTaskAndKeepsWhatWasConfirmed` (`:787`) y `CancellingATaskKeepsItsConfirmedLinesAsDone` (`:800`). | **CONTRATO** menor (forma de `events` del `TaskDto`; el `status: Done` ya está aprobado) |
| V-7 | §5.3: un tipo nuevo entra en `TaskTypePolicy` y `TaskTypePermissions`; §8 no menciona más. | `wms.md` y el código exigen además `AssignmentModePolicy.Default` (`Domain/Tasks/TaskAssignmentMode.cs:40-44`), `AssignmentRules.For` (`Domain/Tasks/AssignmentRules.cs:40-44`) y `CK_task_assignment_modes_type` (snapshot `WmsDbContextModelSnapshot.cs:2217`). | `Pick` → modo `Free` y reglas `Default`; la migración amplía también `CK_task_assignment_modes_type`. `GET /settings` lista `Pick` en los modos (sale del enum) y `PUT /settings/assignment` lo acepta. | interno |
| V-8 | §6.5: `wms.pick.perform` con riesgo `low` «como los demás de proceso»; «el constructor copia los atributos de `wms.putaway.perform`». | `wms.putaway.perform` y `wms.receipt.perform` se registran con riesgo `"medium"` (`Bootstrapper/QepServiceCollectionExtensions.cs:5100-5118`). Las plantillas nunca pisan un rol ya sembrado (comentario `:3745-3747`). | Riesgo `"medium"` (copia de `putaway`), `Shape("wms.pick", "Picking de pedidos", "perform")`, nombre «Recoger pedidos (picking)». Los tenants que ya tienen `wms` no reciben el permiso en su «Operario de bodega»: se agrega a mano en la consola de roles (como `wms.receipt.perform` en T4). | interno (aviso operativo al owner) |
| V-9 | §5.11, §14: `Recompute` con `Picking`/`Picked`, «parámetro o método aparte». | `OutboundOrder.ApplyAllocationPass` llama `EnsureCanAllocate` (sólo `Pending`/`Short`, `Domain/Outbound/OutboundOrder.cs:148-170`) y `Recompute` (`:196-209`) no sabe si algo se tomó; la re-asignación del faltante (§5.8) correría con el pedido en `Picking` y lanzaría `OutboundTransitionException`. El spec no dice cómo baja `allocated` al soltar. | `OutboundOrder.ReleaseAllocated(IReadOnlyList<OutboundLineRelease>)` baja `allocated`, deja la línea `Short` y recalcula **antes** de re-asignar (el pedido pasa por `Short`, que sí admite asignar); `OutboundOrder.ObservePicking(bool anyTaken)` fija `Picking` y lo llama quien conoce las tomas (la toma y el planificador, siempre al final). | interno |
| V-10 | §5.6: lo descubierto se calcula contra los `reservation_id` de las líneas del `Pick`. | `OutboundReservationRepository.ListAwaitingReplenishmentAsync` (`Infrastructure/Persistence/OutboundRepositories.cs:144-162`) marca `Reserve` toda asignación apuntada por **cualquier** línea abierta de tarea abierta. Con `Pick` apuntando a las de picking, la ficha las mostraría como `Reserve`. | Filtrar `t.type = 'Replenish'` en esa consulta. | interno (corrige `kind`) |
| V-11 | §5.10: `IncidentResolutionRules.CanAcceptIntoStock` recibe el estado de la tarea para frenar `Pick` y el `Replenish` abierto. | Un `SyncConflict` de `Pick` ya no es aceptable: exige `LineDestination` (`Application/Incidents/IncidentDtoComposer.cs:29-43`) y la línea de `Pick` no tiene destino; el de `deliver` no tiene línea. | Sólo el caso `Replenish` necesita código: `TaskLineFacts` y `AcceptIntoStockFacts` suman el estado de la tarea. Para `Pick` basta la prueba que lo fija. | interno |
| V-12 | §5.2 backfill: columnas `allows_negative`, «capacidad nula», «clases vacías»; §11.6: «primera migración del módulo que inserta filas de negocio». | `wms.locations` no tiene `allows_negative` (se calcula: `Domain/Warehousing/Location.cs:55`); la capacidad son `max_units`, `max_volume_m3`, `max_weight_kg` (nulas) y las clases `storage_classes text[] DEFAULT '{}'` (snapshot `:2639-2760`). `AddOperatorShifts` ya inserta filas (`wms.operator_shifts`). | El `INSERT` nombra sólo las columnas reales (lista en la tarea 1.2). §11.6 deja de ser «la primera»: el precedente es `AddOperatorShifts`. | interno |
| V-13 | §5.2: `HANDLING` como origen **o destino** de un `Move` hoy pasa. | El destino ya se rechaza: `CreateMoveTaskHandler` exige `AllowsStorage` (`Application/Tasks/CreateMoveTask.cs:210`). | Sólo el **origen** necesita la regla nueva. | interno |
| V-14 | §5.2: proteger `HANDLING` en `UpdateLocation` y `RemoveLocation` «igual que la zona y el muelle de recepción». | La zona y el muelle sólo se protegen al borrar (`Domain/Warehousing/Warehouse.cs:208-223`); editarlos se permite (`:172-206`). | `HANDLING` se protege en los dos (más estricto que el precedente, como pide el spec). | interno |
| V-15 | §8: **una** migración `AddPicking`, completa en el Bloque 1. | Cada commit tiene que dejar el modelo de EF alineado con la base; los valores nuevos (`Pick`, `NeedsRecovery`, `Picking`…) no existen hasta los bloques 2 y 3, y meterlos en el 1 arrastra al 1 su política por tipo. | Una migración aditiva **por bloque**: `AddPickingLocations` (B1), `AddPickingTasks` (B2), `AddPickingOutbound` (B3). Se despliegan juntas (una rama, un merge), así que los `CHECK` no se parten en dos despliegues. | interno |
| V-16 | §5.9: el supervisor que cancela un `Pick` o una línea suelta lo no tomado. | `SupervisorTaskRunner.RunAsync` recibe un `mutate` **síncrono** (`Application/Tasks/SupervisorTaskActions.cs:35-79`) y sólo corre ganchos al **cerrar**; cancelar una línea que no cierra la tarea no pasa por ningún gancho. | Parámetro opcional `Func<WarehouseTask, Guid, DateTimeOffset, Task>? afterMutate` en `RunAsync`, que usan `CancelTaskHandler` y `CancelTaskLineHandler` para `PickCancellationReleaser` (toma `task-seq` antes de su única llamada al ledger). | interno |
| V-17 | §5.5.4: `confirm` sobre un `Pick` es `invalid_transition`. | `EnsureLineActionOfType` mira sólo `ConfirmsByCount` (`Domain/Tasks/WarehouseTask.cs:932-938`): `confirm` pasaría sobre un `Pick`. | `ConfirmLine` rechaza los tipos `IsTwoStep`. | interno |
| V-18 | §5.5: `deliver` usa el molde de `OperatorLineRunner`. | `OperatorLineRequest.LineId` es obligatorio y el camino del lease perdido usa `FindLine` (`Application/Tasks/OperatorLineRunner.cs:8-17, 96-117`); `TaskIncidentRecorder.RecordSyncConflictAsync` ya acepta línea nula (`Application/Incidents/TaskIncidentRecorder.cs:270-272`). | `OperatorLineRunner.RunTaskAsync(OperatorTaskRequest, …)`, que comparte con `RunAsync` un núcleo privado (locks, lease, DA-32, cierre, recibo). | interno |
| V-19 | §5.5.2: el `short` de un `Pick` lleva lo encontrado a `HANDLING`. | `ShortTaskLineHandler` responde 422 si `QuantityFound > 0` y la línea no tiene destino (`Application/Tasks/ShortTaskLine.cs:~128-134`); `carriesReservation` sólo para `Replenish` (`:~185`); `ReplenishReservations.FollowTheRest` y `WarehouseTask.FollowReservationRest` sólo para `Replenish` (`ReplenishReservations.cs:12`, `WarehouseTask.cs:265-273`). | Rama de dos pasos antes de esa guarda; `carriesReservation` y seguir el resto para **toda línea con `ReservationId`**. | interno |
| V-20 | §8 despliegue: el backfill cubre las bodegas existentes. | Durante el rollout un pod viejo puede crear una bodega **después** de la migración, sin `HANDLING` (`Warehouse.Create` viejo). | `HandlingLocations.RequireAsync` llama `Warehouse.EnsureHandlingLocation` si `HandlingLocationId` es nulo; lo usa el planificador antes de crear un `Pick` y la toma. | interno |
| V-21 | §5.7: `deliver` encuentra las filas en mano «por `IOutboundReservations` … con `location_id = HandlingLocationId`». | No hay método que filtre por ubicación; `ListOpenLocatedAsync` trae las abiertas del pedido, rastreadas (`Application/Outbound/OutboundPorts.cs:54-56`). | Usar `ListOpenLocatedAsync` y filtrar en memoria por `HandlingLocationId`. | interno |
| V-22 | §9: pruebas de integración con `TaskLeaseSweeper`. | Un reclamante conectado se renueva; el vencimiento sólo pasa con el reclamante no vivo (`TaskLeaseSweep.cs:64-84`). | Las pruebas del barrido arman al reclamante desconectado (o `Paused`) y llaman `RunOnceAsync`, como `TaskLeaseSweeperTests`. | interno |
| V-23 | §9: clase completa de integración «una vez al final del bloque». | El encargo de este plan prohíbe correr clases completas. | Toda corrida de integración se filtra por nombre de prueba; el gate lo corre la sesión que cierra la rama. | interno |

Sin cambios respecto al spec (verificado): `WmsClaimConnectionObserver` y `ExtendLeaseTo` sólo tocan `InProgress`, así que reconectarse no
retoma una `NeedsRecovery` (lo hace `claim`/`next`, D-6); `LockNextCandidateAsync` e `IX_tasks_pool` ya filtran `Ready`/`Assigned`;
`GetTaskBoard` arma `byStatus` y `byType` desde el enum (`GetTaskBoard.cs:73-77`); `CatalogVariantUsageChecker.cs:110` lista los estados por
nombre; `WarehouseTask.Assign` ya conserva el reclamo al asignar a la misma persona (`WarehouseTask.cs:447-452`); `WmsLayerTests` no cambia.

**Qué tiene que contestar el owner antes de implementar** (en la tarjeta, `APROBADO` / `CAMBIAR:` por número): V-2, V-3, V-4 y V-5 frenan
la tarea 2.3; V-6, la 2.2. El Bloque 1 no depende de ninguna.

---

## Restricciones globales

- TDD con RED y GREEN literales. Un RED que es fallo de compilación se evidencia con `dotnet build <proyecto de pruebas>` (`CS****`), sin
  contenedores. La integración corre **filtrada por nombre**: `dotnet test tests/Modules/Wms/Modules.Wms.IntegrationTests --filter
  "FullyQualifiedName~<Prueba>"`. Nunca una clase completa ni el gate. Antes de una corrida de integración:
  `Get-Process testhost, dotnet -ErrorAction SilentlyContinue`; si hay otra, se espera.
- Migraciones aditivas, generadas con
  `dotnet ef migrations add <Nombre> --project src/Modules/Wms/Modules.Wms.Infrastructure --context WmsDbContext -o Persistence/Migrations`
  (factory de diseño, sin `--startup-project`). `Down` quita columnas e índices nuevos, **no** estrecha `CHECK` ni borra filas de `HANDLING`.
- Valores de enum nuevos **al final** del enum (se persisten por nombre; `TaskEventKind` desempata la historia por ordinal).
- Campos nuevos de DTO al final del record y con valor por defecto; motivo BFF escrito en el comentario del DTO.
- 403 nunca 404 por tenant ajeno; FluentValidation en cada cuerpo (422 `validation.failed` con `errors`); códigos de dominio por excepción
  de dominio, mapeo central en `ApiExceptionHandler`.
- Orden de bloqueos de `wms.md`: `task-member` → `inventory-document:Order` → fila de la tarea (`LockAsync` antes de `GetAsync`, también
  para un `Pick` que no es la tarea del camino) → `count-key` → `Count` → numeraciones → saldos → cola. Quien pueda cerrar un `Pick` toma
  `task-seq` (`LockNumberingAsync`) antes de llamar al ledger.
- Una llamada al ledger por transacción, salvo cerrar un `Replenish` y el `short` de un `Pick` (D-4).
- Edición de `.cs` con la herramienta de edición, nunca `Set-Content`; `git diff --cached` sin mojibake antes de cada commit.
- Commits conventional; cada uno termina, tras una línea en blanco, con las líneas `Session:` y `Co-Authored-By:` que el coordinador pasa
  en el encargo. Antes de commitear, `git branch --show-current` = `feature/wms-t6-picking`. Tras cada tarea, `git status --short` también
  en el checkout principal (debe quedar limpio).
- Textos para personas en español colombiano, tuteando. Códigos, enums y rutas tal cual.

## Foco de revisión

Lo que el spec implica y ninguna prueba del spec ejercía; cada línea tiene su prueba en la tarea dueña.

1. **Pausa o fin de turno con mercancía en la mano** (V-1): el `Pick` pasa a `NeedsRecovery` a los 15 min y el mismo operario, de nuevo
   `Available`, lo retoma con `next` sin el supervisor → `APausedOperatorsPickGoesToNeedsRecoveryAndResumesWithNext` (2.3).
2. **Toma tardía de la cola offline después de anular el pedido** (`StopTaking` dejó la línea `Short`): debe ser 422
   `wms.task.invalid_transition`, sin mover nada → `ALateTakeAfterTheOrderWasCancelledMovesNothing` (3.5).
3. **Lote escaneado distinto del de la asignación** en una variante con lote → 422 `wms.task.lot_mismatch`, sin movimiento →
   `TakingAnotherLotIs422AndMovesNothing` (2.4).
4. **Estación de empaque bloqueada o en conteo** al entregar: el ledger responde `wms.location.blocked`/`wms.location.counting` y la tarea
   no cambia → `DeliveringToABlockedPackingStationIs422AndKeepsTheStockInHand` (2.4).
5. **`Pick` reasignado que nadie reclama** queda `Assigned` con stock en mano y sin lease (V-5) → aparece en `recovery` →
   `TheBoardRecoveryListsAnAssignedPickWithStockInHand` (2.4).

---

## Mapa de archivos

| Área | Archivos |
| --- | --- |
| Ubicaciones | `Domain/Warehousing/LocationRole.cs`, `LocationCodes.cs`, `Warehouse.cs`; `Infrastructure/Persistence/WmsDbContext.cs` (`warehouses`, `locations`) |
| Núcleo de tareas | `Domain/Tasks/WarehouseTaskType.cs`, `WarehouseTaskStatus.cs`, `TaskEventKind.cs`, `TaskTypePolicy.cs`, `TaskAssignmentMode.cs`, `AssignmentRules.cs`, `WarehouseTask.cs`, `WarehouseTaskLine.cs`; nuevo `Domain/Tasks/TaskStockInHandException.cs`; `Domain/WmsErrorCodes.cs` |
| Operario | `Application/Tasks/OperatorLineRunner.cs`, `ShortTaskLine.cs`, `ConfirmTaskLine.cs`, `NextTask.cs`, `ClaimTask.cs`, `GetMyTasks.cs`, `ReplenishReservations.cs`; nuevos `TakeTaskLine.cs`, `DeliverTask.cs`, `HandlingLocations.cs` |
| Supervisor y tablero | `Application/Tasks/SupervisorTaskActions.cs`, `GetTaskBoard.cs`, `TaskDtos.cs`, `WarehouseTaskDtoComposer.cs`, `IWarehouseTaskRepository.cs`; `Infrastructure/Persistence/WarehouseTaskRepository.cs`, `AutoAssignmentStore.cs`; `Infrastructure/Workers/WmsAssignmentWorker.cs`; `Infrastructure/Realtime/WmsTaskNoticePlanner.cs` |
| Pedido de salida | `Domain/Outbound/OutboundEnums.cs`, `OutboundOrder.cs`; `Application/Outbound/OutboundAllocator.cs`, `OutboundReplenishClosedHook.cs`, `OutboundCancellation.cs`, `ReleaseOutboundOrder.cs`, `OutboundOrderComposer.cs`, `OutboundDtos.cs`; nuevos `OutboundPickPlanner.cs`, `OutboundPickClosedHook.cs`, `PickCancellationReleaser.cs`, `PickReleases.cs`; `Infrastructure/Persistence/OutboundModel.cs`, `OutboundRepositories.cs` |
| Novedades | `Domain/Control/IncidentType.cs`, `IncidentCatalog.cs`; `Application/Incidents/IncidentDtoComposer.cs`, `ResolveIncident.cs` |
| Permiso y composición | `Application/WmsPermissions.cs`, `Application/Tasks/TaskTypePermissions.cs`; `Bootstrapper/QepServiceCollectionExtensions.cs`, `Bootstrapper/CatalogVariantUsageChecker.cs` |
| HTTP | `Api/TaskEndpoints.cs` |
| Reglas | `.claude/rules/wms.md`, `.claude/rules/sql-entre-modulos.md` |

Rutas de `src/` relativas a `src/Modules/Wms/Modules.Wms.*` salvo `Bootstrapper`. Pruebas en `tests/Modules/Wms/Modules.Wms.UnitTests` y
`…IntegrationTests`, `tests/ArchitectureTests/ArchitectureTests`, `tests/Bootstrapper/Bootstrapper.UnitTests` y
`tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests`.

---

## Bloque 1 — T6a: `HANDLING`, `Packing` y migración con backfill

Sin HTTP de picking. No depende de ninguna aprobación pendiente.

### Tarea 1.1 — Roles y `HANDLING` en el agregado `Warehouse`

**Archivos:** `Domain/Warehousing/LocationRole.cs`, `LocationCodes.cs`, `Warehouse.cs`; pruebas `UnitTests/WarehouseTests.cs`.

**Interfaces que produce:**
- `LocationRole.Handling`, `LocationRole.Packing` (al final).
- `LocationCodes.Handling = "HANDLING"`; `LocationCodes.IsSystemRole(LocationRole role) : bool` = `IsVirtualRole(role) || role == Handling`.
- `Warehouse.HandlingLocationId : LocationId?`; `Warehouse.EnsureHandlingLocation(DateTimeOffset now) : Location` (idempotente, primer código
  libre `HANDLING`, `HANDLING-1`…, `Bin` en la raíz por `Insert`, `isVirtual: false`, `allowsStorage: false`, `allowsPicking: false`,
  sube `Version` y `UpdatedAt` sólo si la crea). `Warehouse.Create` la llama.

- [ ] **RED** (compilación) en `WarehouseTests`: `CreateAddsOneHandlingLocation` (rol `Handling`, código `HANDLING`, físico, sin
  almacenamiento ni picking, `HandlingLocationId` igual a su id), `HandlingTakesTheFirstFreeCode` (con `HANDLING` y `HANDLING-1` ya usados
  → `HANDLING-2`), `EnsureHandlingLocationIsIdempotent` (dos llamadas, una ubicación, la versión sube una vez),
  `HandlingCannotBeEditedOrRemoved` (`UpdateLocation` y `RemoveLocation` → `wms.location.virtual_immutable`, comparando por id: una
  ubicación renombrada a `HANDLING` sí se edita), `HandlingRoleCannotBeSetThroughTheApi` (`AddLocation` y `UpdateLocation` con rol
  `Handling` → `wms.location.role_not_allowed`), `PackingNeverAllowsStorageOrPicking` (alta y edición con `Packing` y alguna bandera en
  `true` → `wms.location.role_not_allowed`; con ambas en `false` pasa). Ajusta `WarehouseTests.cs:19` (6 → 7 ubicaciones al nacer) y busca
  otras pruebas que cuenten las ubicaciones de una bodega nueva (`grep -rn "Locations.Count" tests/Modules/Wms`).
  Evidencia: `dotnet build tests/Modules/Wms/Modules.Wms.UnitTests` con `CS0117`/`CS1061`.
- [ ] **GREEN:** `ValidateLocation` recibe `allowsStorage` y `allowsPicking`; usa `IsSystemRole`; regla de `Packing`. `UpdateLocation` y
  `RemoveLocation` comparan con `HandlingLocationId`. `dotnet test tests/Modules/Wms/Modules.Wms.UnitTests --filter "FullyQualifiedName~WarehouseTests"`.
- [ ] **Commit:** `feat(wms): handling location per warehouse and packing role`.

### Tarea 1.2 — Persistencia, migración `AddPickingLocations` y backfill

**Archivos:** `Infrastructure/Persistence/WmsDbContext.cs` (columna `handling_location_id`, `CK_locations_role`, índice), migración nueva;
pruebas `IntegrationTests/PickingLocationsMigrationTests.cs` (nueva), `UnitTests/WmsDbContextMappingTests.cs`.

**Interfaces que produce:** `AddPickingLocations.HandlingBackfillSql` (`public const string`, el SQL del backfill, para que la prueba lo
corra dos veces).

Contenido de la migración: `CK_locations_role` += `'Handling','Packing'`; `warehouses.handling_location_id uuid NULL`; índice único parcial
`IX_locations_handling (warehouse_id) WHERE role = 'Handling'`; el backfill. El `INSERT` usa sólo columnas reales (V-12): `id`
(`gen_random_uuid()`), `tenant_id`, `warehouse_id`, `parent_id` nulo, `code`, `path` (`<código de la bodega>/<código>`), `kind = 'Bin'`,
`role = 'Handling'`, `is_virtual = false`, `allows_storage = false`, `allows_picking = false`, `status = 'Active'`, `max_units`,
`max_volume_m3`, `max_weight_kg` nulos, `putaway_priority = 0`, `storage_classes = '{}'`, `version = 1`, `created_at = updated_at = now()`.
El código es el primero libre entre `HANDLING`, `HANDLING-1`… contra `IX_locations_warehouse_code` (CTE con `generate_series`), sólo
para bodegas sin `handling_location_id` y sin ubicación `Handling` (incluidas las inactivas); luego el `UPDATE … SET handling_location_id`
sin tocar `version` ni `updated_at` (precedente `AddInboundReceiving`). `Down`: quita índice y columna; no borra ubicaciones ni estrecha el
`CHECK`.

- [ ] **RED:** `HandlingBackfillCreatesOneLocationPerWarehouseAndIsIdempotent` (dos bodegas sembradas por SQL sin `HANDLING`, una con un
  bin `HANDLING`; corre `HandlingBackfillSql` dos veces: una ubicación por bodega, códigos `HANDLING` y `HANDLING-1`, `path` correcto,
  `handling_location_id` apuntando a ella) y `ANewWarehouseIsSavedWithItsHandlingLocation` (crear por la API → la fila existe con el rol).
  Evidencia: compilación (`AddPickingLocations` no existe).
- [ ] **GREEN:** generar la migración, completar el SQL a mano. Correr las dos por nombre.
- [ ] **Commit:** `feat(wms): migrate handling locations with backfill`.

### Tarea 1.3 — `HANDLING` fuera de los caminos que no le tocan

**Archivos:** `Application/Tasks/CreateMoveTask.cs`; pruebas `IntegrationTests/Tasks/TaskOperatorApiTests.cs` (o la clase de creación de
movimientos que ya exista), `IntegrationTests/LocationApiTests.cs`, `IntegrationTests/Outbound/OutboundAllocationApiTests.cs`.

- [ ] **RED:** `CreatingAMoveFromHandlingIs422` (origen `HANDLING` → 422 `wms.task.location_invalid`; el destino ya lo frena
  `AllowsStorage`, V-13), `TheHandlingLocationIsReadOnlyThroughTheApi` (`PUT`/`DELETE` → 422 `wms.location.virtual_immutable`; `POST` con
  rol `Handling` → 422 `wms.location.role_not_allowed`), `HandlingIsNeverAnAllocationOrPutawayCandidate` (stock `Available` sembrado en
  `HANDLING` y en una `Packing`: ni la asignación ni la sugerencia de putaway lo toman).
- [ ] **GREEN:** en `CreateMoveTaskHandler`, origen con rol `Handling` → `wms.task.location_invalid`. Correr las tres por nombre.
- [ ] **Commit:** `feat(wms): keep handling out of moves and the location api`.

**Cierre del bloque:** agregar a `.claude/rules/wms.md` la regla de `HANDLING` por identidad (`handling_location_id`, `IX_locations_handling`,
backfill y `EnsureHandlingLocation`) y de `Packing` sin banderas, en el commit de la tarea 1.3 o en uno `docs(rules):` aparte.

---

## Bloque 2 — T6b: núcleo de dos pasos, `quantity_taken`, stock en mano y `NeedsRecovery`

Se prueba con un `Pick` sembrado por el repositorio (`WarehouseTask.CreatePick` + `tasks.Add`), sin pedido de salida: `ReservationId` nulo
o una asignación sembrada a mano.

### Tarea 2.1 — Vocabulario, permiso y migración `AddPickingTasks`

**Archivos:** `Domain/Tasks/WarehouseTaskType.cs`, `WarehouseTaskStatus.cs`, `TaskEventKind.cs`, `TaskTypePolicy.cs`,
`TaskAssignmentMode.cs`, `AssignmentRules.cs`, `WarehouseTaskLine.cs` (sólo la propiedad), `Domain/Control/IncidentType.cs`,
`IncidentCatalog.cs`; `Application/WmsPermissions.cs`, `Tasks/TaskTypePermissions.cs`; `Infrastructure/Persistence/WmsDbContext.cs`
(`CK_tasks_type`, `CK_tasks_status`, `CK_task_assignment_modes_type`, `CK_incidents_type`, `quantity_taken`, `CK_task_lines_taken`),
migración `AddPickingTasks`; `Bootstrapper/QepServiceCollectionExtensions.cs` (definición, política, `admin`, «Operario de bodega»),
`Bootstrapper/CatalogVariantUsageChecker.cs:110`. Pruebas: `UnitTests/Tasks/TaskTypePolicyTests.cs`, `UnitTests/Control/IncidentCatalogTests.cs`,
`ArchitectureTests/CompositionRootTests.cs`, `Tenancy.IntegrationTests/WarehouseRoleTemplatesTests.cs`,
`Bootstrapper.UnitTests/CatalogVariantUsageCheckerTests.cs`.

**Interfaces que produce:**
- `WarehouseTaskType.Pick`; `WarehouseTaskStatus.NeedsRecovery`; `TaskEventKind.LineTaken`, `TaskEventKind.NeedsRecovery` (en ese orden, al final).
- `TaskTypePolicy` para `Pick`: `DefaultPriority` 7, `LeaseDuration` 15 min, `AllowsDestinationOverride` `false`, `MovementReasonOf`
  `MovementReason.Pick`, `ConfirmsByCount` `false`, `DestinationStatus` `Available`, `CanHaveDependents` `false`; nuevo
  `TaskTypePolicy.IsTwoStep(WarehouseTaskType) : bool` (`true` sólo `Pick`).
- `AssignmentModePolicy.Default(Pick) = Free`; `AssignmentRules.For(Pick) = Default` (V-7).
- `IncidentType.ShortPick` con fila completa en `IncidentCatalog` (como `ShortMove`: verifica con `Count`, se rechaza, sin `AcceptIntoStock`);
  `DeclarableOnShort("Pick") = { ShortPick, LocationMismatch }`.
- `WmsPermissions.PickPerform = "wms.pick.perform"`; `TaskTypePermissions.For(Pick) = PickPerform`. Definición: «Recoger pedidos
  (picking)», descripción «Permite tomar del bin y entregar en empaque los pedidos de salida.», `Bodegas`, `"medium"` (V-8),
  `RequiredModules: [ModuleKeys.Wms]`, `Shape("wms.pick", "Picking de pedidos", "perform")`; política en `AddAuthorization`; en la lista de
  `admin` y en «Operario de bodega» (D-10 aprobado).
- `WarehouseTaskLine.QuantityTaken : decimal` mapeada a `task_lines.quantity_taken numeric(18,6) NOT NULL DEFAULT 0`;
  `CK_task_lines_taken`: `quantity_taken >= 0 AND quantity_taken <= quantity_planned AND (quantity_taken = 0 OR quantity_taken >= quantity_confirmed)`.

- [ ] **RED:** `PickPolicyCoversEveryMethod` (cada método con los valores de arriba e `IsTwoStep`), `OnlyPickIsTwoStep`,
  `IncidentCatalogShortPickHasAnEntry`, `ShortPickAndLocationMismatchAreDeclarableOnAPick`; ampliar
  `TheWmsPermissionsRequireTheWmsModuleAndGoToAdminAndOnlyTheWarehouseTemplates` (fila `PickPerform` y en `carriedByAWarehouseTemplate`),
  `TheWarehouseTemplatesCarryExactlyTheAgreedPermissionsAndRequireTheWmsModule` (operario + `wms.pick.perform`) y `OperatorPermissions`
  de `WarehouseRoleTemplatesTests.cs:43-44`; `CatalogVariantUsageCheckerTests` con una línea abierta de una tarea `NeedsRecovery`.
  Evidencia: build de `Modules.Wms.UnitTests` y de `ArchitectureTests` en `CS0117`.
- [ ] **GREEN:** implementar; generar `AddPickingTasks` (aditiva; `Down` quita `quantity_taken` y su `CHECK`). Correr:
  `dotnet test tests/Modules/Wms/Modules.Wms.UnitTests --filter "FullyQualifiedName~TaskTypePolicyTests|FullyQualifiedName~IncidentCatalogTests"`,
  `dotnet test tests/ArchitectureTests/ArchitectureTests --filter "FullyQualifiedName~TheWmsPermissionsRequire|FullyQualifiedName~TheWarehouseTemplatesCarryExactly"`,
  `dotnet test tests/Bootstrapper/Bootstrapper.UnitTests --filter "FullyQualifiedName~CatalogVariantUsageCheckerTests"`, y por nombre
  `TheRealCheckerSeesAnOpenTaskLineAgainstTheMigratedSchema`, `KnownTaskValues`/`TaskForwardCompatibilityTests` e
  `IncidentForwardCompatibilityTests` (deben seguir verdes sin cambiar aserciones).
- [ ] **Commit:** `feat(wms): pick task type, needs-recovery status and pick permission`. El cuerpo del commit nombra las pruebas de
  arquitectura tocadas (D-10 y §11.2 aprobados).

### Tarea 2.2 — Dominio de dos pasos, stock en mano y DA-35

> Requiere respuesta del owner a **V-6** para la forma de la historia al cancelar.

**Archivos:** `Domain/Tasks/WarehouseTask.cs`, `WarehouseTaskLine.cs`, nuevo `TaskStockInHandException.cs`, `Domain/WmsErrorCodes.cs`;
pruebas nuevas `UnitTests/Tasks/WarehouseTaskPickTests.cs`, ajustes en `WarehouseTaskLeaseTests.cs`.

**Interfaces que produce:**
- `WmsErrorCodes.TaskStockInHand = "wms.task.stock_in_hand"`, `WmsErrorCodes.TaskNothingInHand = "wms.task.nothing_in_hand"`.
- `TaskStockInHandException(decimal quantityInHand) : DomainException, IHasProblemExtensions` (código `TaskStockInHand`, extensión
  `quantityInHand`, mensaje «Tienes mercancía en la mano: entrégala antes de soltar, retener o cancelar la tarea.»).
- `WarehouseTaskLine.CreatePick(Guid variantId, LotId? lotId, LocationId from, decimal quantity, Guid reservationId?)` (sin destino,
  `Available`); `InHand => QuantityTaken − QuantityConfirmed`; `Remaining => QuantityPlanned − Math.Max(QuantityTaken, QuantityConfirmed)`
  (igual que hoy en un paso, «lo que falta tomar» en dos).
- `WarehouseTask.CreatePick(Guid tenantId, string number, WarehouseId warehouse, OwnerId owner, IReadOnlyList<WarehouseTaskLine> lines,
  Guid outboundOrderId, DateTimeOffset? dueAt, DateTimeOffset now)` (publicada, del sistema, `SourceType.OutboundOrder`).
- `WarehouseTask.AddPickLines(IReadOnlyList<WarehouseTaskLine> lines)` (posiciones a continuación, versión + 1, sin evento; tope `MaxLines`).
- `WarehouseTask.TakeLine(Guid memberId, Guid leaseToken, string deviceId, Guid lineId, decimal quantity, LotId? lotId, DateTimeOffset now,
  DateTimeOffset? occurredAt = null, bool memberIsBusy = false) : WarehouseTaskLine` (evento `LineTaken`; `Done` si `taken = planned`).
- `public sealed record DeliveredLine(Guid LineId, decimal Quantity)`; `WarehouseTask.Deliver(Guid memberId, Guid leaseToken, string deviceId,
  DateTimeOffset now, DateTimeOffset? occurredAt = null, bool memberIsBusy = false) : IReadOnlyList<DeliveredLine>` (por línea en mano un
  `LineConfirmed` con `detail = "deliver"`; luego cierre; sin nada en mano → `wms.task.nothing_in_hand`).
- `WarehouseTask.StopTaking(string reason, DateTimeOffset now)` (abiertas sin nada tomado → `Cancelled`, con algo tomado → `Short`; un
  `LineCancelled` por línea; la tarea sigue en su estado).
- `WarehouseTask.HasStockInHand`, `WarehouseTask.QuantityInHand`.
- `ShortLine` en dos pasos: `taken += quantityFound`, línea `Short`. `ConfirmLine` y `RecordCount` rechazan `IsTwoStep` (V-17).
- `FollowReservationRest` vale para toda línea con `ReservationId` (V-19).
- Guardas: `Unclaim`, `Hold`, `Unassign`, `Cancel` → `TaskStockInHandException` con stock en mano; `CancelLine` sólo si **esa** línea tiene
  `InHand > 0`. `CloseIfFinished`: sin líneas abiertas **y** sin stock en mano.
- DA-35 en todos los tipos (D-5): una línea abierta que se cancela con `QuantityConfirmed > 0` o `QuantityTaken > 0` cierra `Short`; `Cancel`
  de una tarea con algo hecho cierra `Done` con la historia de V-6.

- [ ] **RED** (compilación) en `WarehouseTaskPickTests`: `TakingMovesQuantityToInHand`, `TakingAllDoesNotCloseTheTask`,
  `TakingMoreThanRemainingIs422`, `TakingAnotherLotIs422InTheDomain`, `DeliveringEverythingClosesTheTaskDone`,
  `DeliveringWithNothingInHandIs422`, `UnclaimWithStockInHandIsRejected`, `HoldUnassignAndCancelWithStockInHandAreRejected`,
  `CancelLineWithStockInHandIsRejectedButOtherLinesCancel`, `StopTakingKeepsTheTaskOpenWhileSomethingIsInHand`,
  `ShortOnAPickTakesWhatWasFound`, `ConfirmAndCountOnAPickAreInvalidTransitions`, `AddingPickLinesAppendsAndBumpsTheVersion`,
  `AddingPickLinesBeyondOneHundredIs422`, `CancellingAPartlyConfirmedLineClosesItShort`,
  `CancellingTheOnlyPartlyConfirmedLineClosesTheTaskDone`, `CancellingATaskWithSomethingDoneClosesItDoneWithoutACancelledEvent`;
  reescribir `WarehouseTaskLeaseTests.cs:787` y `:800` a la regla nueva (V-6).
  Evidencia: build de `Modules.Wms.UnitTests` en `CS1061`.
- [ ] **GREEN:** implementar. `dotnet test tests/Modules/Wms/Modules.Wms.UnitTests --filter "FullyQualifiedName~WarehouseTaskPickTests|FullyQualifiedName~WarehouseTaskLeaseTests|FullyQualifiedName~WarehouseTaskShortTests|FullyQualifiedName~WarehouseTaskReplenishTests"`.
- [ ] **Commit:** `feat(wms): two-step pick core with stock in hand`.

### Tarea 2.3 — `NeedsRecovery`: barrido, retomar, «Mis tareas», motor y avisos

> Requiere respuesta del owner a **V-2, V-3 y V-4**. Si alguna vuelve `RECHAZADO`, se implementa el spec al pie de la letra en ese punto y
> se borra su prueba.

**Archivos:** `Domain/Tasks/WarehouseTask.cs`; `Application/Tasks/IWarehouseTaskRepository.cs`, `NextTask.cs`, `ClaimTask.cs`,
`GetMyTasks.cs`; `Infrastructure/Persistence/WarehouseTaskRepository.cs`, `AutoAssignmentStore.cs`; `Infrastructure/Workers/WmsAssignmentWorker.cs`;
`Infrastructure/Realtime/WmsTaskNoticePlanner.cs`. Pruebas nuevas `UnitTests/Tasks/WarehouseTaskRecoveryTests.cs`,
`IntegrationTests/Tasks/PickRecoveryApiTests.cs`; ampliar `UnitTests/Tasks/WarehouseTaskAllowedActionsTests.cs`,
`UnitTests/Tasks/TaskLeaseSweepTests.cs`, `UnitTests/Realtime/WmsTaskNoticePlannerClaimLossTests.cs`,
`IntegrationTests/Availability/AutoAssignmentEngineTests.cs`.

**Interfaces que produce:**
- `ExpireLease(now)`: con stock en mano → `NeedsRecovery`, conserva `ClaimedByMemberId` y `LeaseToken`, `LeaseExpiresAt = null`, versión + 1,
  evento `NeedsRecovery` (sin `LeaseExpired`); sin stock, igual que hoy.
- `CheckLease`: `NeedsRecovery` con el mismo miembro y token → `Resumable` (la toma o la entrega tardía la reanuda; DA-32 igual que hoy).
- `Claim`: admite `NeedsRecovery` sólo para su reclamante (conserva el token si es el mismo celular, DA-34); a otro → `TaskTransitionException`.
- `Assign` desde `NeedsRecovery`: motivo obligatorio (como desde `InProgress`); a otra persona borra el reclamo; a la misma lo conserva.
- `AllowedActions(NeedsRecovery)` = `Assign`, `ChangePriority`, y `CancelLine` si hay una línea abierta sin nada en mano. `EnsureOpen`
  incluye `NeedsRecovery`.
- `IWarehouseTaskRepository.FindNeedsRecoveryOfMemberAsync(Guid tenantId, Guid memberId, CancellationToken) : Task<WarehouseTask?>`
  (filtra `KnownTaskValues`).
- `NextTask`: tras la `InProgress` y antes de buscar candidata, retoma la `NeedsRecovery` del llamador (`LockAsync` → `GetAsync` → `Claim`);
  si es de otra bodega → 409 `wms.task.member_busy` con su id (V-2c).
- `ClaimTask`: `IsOfferedTo` deja reclamar la `NeedsRecovery` sólo al reclamante; reclamar otra tarea teniendo una `NeedsRecovery` → 409
  `wms.task.member_busy` (V-2b).
- `GetMyTasks`: suma la `NeedsRecovery` del llamador a `assigned` (V-3).
- Motor: `ListEligibleOperatorsAsync` y la revalidación excluyen al reclamante de una `NeedsRecovery` (V-2a).
- `WmsTaskNoticePlanner`: `InProgress → NeedsRecovery` → `wmsTaskChanged { kind: "NeedsRecovery" }` al reclamante (sólo en vivo) y señal al
  tópico de la bodega (V-4).

- [ ] **RED** unitarias: `ExpireLeaseWithStockInHandGoesToNeedsRecovery`, `ExpireLeaseWithoutStockInHandGoesBackToThePool`,
  `NeedsRecoveryLeavesOnlyByAssignOrByItsClaimant`, `ALateTakeWithTheSameTokenResumesNeedsRecovery`,
  `ALateTakeWhileBusyKeepsItNeedsRecovery`, `AssigningANeedsRecoveryNeedsAReason`, la fila `NeedsRecovery` en
  `WarehouseTaskAllowedActionsTests` (cada acción contra la transición real), `TheSweepSendsANotAliveClaimantsPickWithStockToNeedsRecovery`
  (en `TaskLeaseSweepTests`, con dobles), `NeedsRecoveryNoticesTheClaimantLiveAndTheWarehouse` (planner).
  Evidencia: build en `CS0117` o aserciones en rojo con `dotnet test … --filter`.
- [ ] **RED** integración (`PickRecoveryApiTests`): `TheSweeperSendsAPickWithStockInHandToNeedsRecovery` y
  `TheSweeperStillReturnsAPickWithNothingInHandToThePool` (reclamante desconectado, `RunOnceAsync`; V-22),
  `APausedOperatorsPickGoesToNeedsRecoveryAndResumesWithNext` (Foco 1: `PUT /me/availability` `Paused`, reloj + 16 min, barrido, vuelve a
  `Available`, `next` devuelve el mismo `Pick` con el mismo token desde el mismo celular), `TheClaimantResumesItsNeedsRecoveryWithClaim`,
  `AnotherOperatorCannotClaimANeedsRecovery`, `ClaimingAnotherTaskWhileHoldingANeedsRecoveryIs409`, `MyTasksListsTheNeedsRecoveryOfTheCaller`,
  `AssigningANeedsRecoveryTaskLetsTheNewOperatorDeliver` (con `deliver` de la tarea 2.4: si se implementa antes, esta prueba entra en 2.4),
  `CatalogRefusesToDeleteAVariantInANeedsRecoveryTask` (en `StockProbeTests`); en `AutoAssignmentEngineTests`:
  `TheEngineDoesNotOfferToAnOperatorHoldingANeedsRecovery`.
- [ ] **GREEN:** implementar; correr cada prueba por nombre.
- [ ] **Commit:** `feat(wms): needs-recovery for picks abandoned with stock in hand`.

### Tarea 2.4 — HTTP de `take`, `deliver` y `short` de un `Pick` (sin pedido), DTOs de tarea y tablero

> Requiere **V-5** para `recovery`.

**Archivos:** nuevos `Application/Tasks/TakeTaskLine.cs`, `DeliverTask.cs`, `HandlingLocations.cs`; `OperatorLineRunner.cs`,
`ShortTaskLine.cs`, `ReplenishReservations.cs`, `TaskDtos.cs`, `WarehouseTaskDtoComposer.cs`, `GetTaskBoard.cs`, `IWarehouseTaskRepository.cs`
(+ repositorio); `Api/TaskEndpoints.cs`; registros en `Bootstrapper/QepServiceCollectionExtensions.cs`. Pruebas nuevas
`IntegrationTests/Tasks/PickTaskApiTests.cs`; ampliar `UnitTests/Tasks/TaskRoutesTests.cs`, `UnitTests/Tasks/WarehouseTaskDtoComposerTests.cs`.

**Interfaces que produce:**
- `POST /tasks/{id:guid}/lines/{lineId:guid}/take` IK, cuerpo `TakeTaskLineRequest(Guid LeaseToken, Guid FromLocationId, Guid? LotId,
  decimal Quantity, DateTimeOffset? OccurredAt, string? DeviceId)` → 200 `TaskDto`.
- `POST /tasks/{id:guid}/deliver` IK, cuerpo `DeliverTaskRequest(Guid LeaseToken, Guid ToLocationId, DateTimeOffset? OccurredAt,
  string? DeviceId)` → 200 `TaskDto`. Ruta con `wms.document.read`; el handler exige `TaskTypePermissions.For(task.Type)`.
- Validadores: `DeviceId` `MustBeADeviceId`, `Quantity > 0` y `≤ 10^12`, `OccurredAt` obligatorio.
- `OperatorLineRunner.RunTaskAsync(OperatorTaskRequest request, Func<OperatorTaskContext, CancellationToken, Task> apply, CancellationToken)`
  con `OperatorTaskRequest(Guid TenantId, Guid TaskId, Guid LeaseToken, string DeviceId, DateTimeOffset OccurredAt, string Action,
  object RawCommand)` y `OperatorTaskContext(WarehouseTask Task, Guid MemberId, LeaseCheck Lease, bool MemberIsBusy, string OperationKey,
  DateTimeOffset Now)`; `RunAsync` y `RunTaskAsync` comparten el núcleo (V-18). `LockNumberingBeforeLedgerAsync` toma `task-seq` para
  `Replenish` **y** `Pick`.
- `HandlingLocations.RequireAsync(Guid tenantId, WarehouseId warehouse, CancellationToken) : Task<LocationId>` (lee la bodega; si
  `HandlingLocationId` es nulo, `EnsureHandlingLocation` y guarda con la unidad de trabajo; V-20).
- Ledger de `take`: una entrada `(owner, bin, variante, lote, Available) → (owner, HANDLING, …, Available)`, motivo `Pick`, documento
  `("Task", taskId, lineId)`, `carriesReservation = line.ReservationId`; seguir el resto. Ledger de `deliver` en este bloque: una entrada por
  línea en mano `HANDLING → toLocation` con `carriesReservation = line.ReservationId` (el Bloque 3 la pasa a una por fila). Destino de
  `deliver`: de la bodega, físico, `Active`, rol `Packing`; si no, 422 `wms.task.location_invalid`.
- `short` de un `Pick`: lo encontrado va a `HANDLING` (V-19), tipos `ShortPick`/`LocationMismatch`, novedad y `Count` del bin como hoy.
- DTOs: `TaskLineDto` += `QuantityTaken`, `QuantityInHand`; `TaskSummaryDto` += `QuantityInHand`; `TaskDto` += `QuantityInHand`,
  `string? DeliveryKind` (`"Packing"` en un `Pick`, `null` fuera; `"Storage"` llega en 3.5); `TaskBoardDto` += `IReadOnlyList<TaskRecoveryDto>
  Recovery` con `TaskRecoveryDto(Guid TaskId, string TaskNumber, string Type, string Status, Guid? MemberId, string? Name,
  decimal QuantityInHand, DateTimeOffset Since)`, completa y ordenada por `Since` (V-5). Repositorio: `ListWithStockInHandAsync(tenantId,
  warehouseId)`.

- [ ] **RED** (`PickTaskApiTests` + rutas): `TakingCarriesQuantityToHandling` (saldos de bin y `HANDLING` tras tomar),
  `APartialTakeFollowsTheReservationRest`, `TakingAnotherLotIs422AndMovesNothing` (Foco 3), `TakingFromAnotherLocationIs422`,
  `DeliveringToANonPackingLocationIs422`, `DeliveringToABlockedPackingStationIs422AndKeepsTheStockInHand` (Foco 4),
  `DeliveringClosesThePickDone`, `ConfirmOnAPickIs422`, `ShortOnAPickTakesWhatWasFoundAndOpensACount`, `ForeignTenantIs403OnTakeAndDeliver`,
  `TakeAndDeliverAreIdempotentByKey` (misma clave → 200 guardado, un solo movimiento; otro cuerpo → 409), `PickWithoutThePermissionIs403`,
  `ALostLeaseDeliverRecordsASyncConflictWithoutLine`, `TheBoardListsNeedsRecoveryEvenWhenEmpty` (`byStatus` y `byType` con cero),
  `TheBoardRecoveryListsAnAssignedPickWithStockInHand` (Foco 5), `TaskDtoShowsWhatIsInHandPerLineAndInTotal`; en `TaskRoutesTests` las
  dos rutas con IK.
- [ ] **GREEN:** implementar; correr cada prueba por nombre y `--filter "FullyQualifiedName~TaskRoutesTests|FullyQualifiedName~WarehouseTaskDtoComposerTests"`.
- [ ] **Commit:** `feat(wms): take and deliver routes for pick tasks`.

**Cierre del bloque:** en `.claude/rules/wms.md`: tipo de dos pasos y stock en mano (guardas, `CloseIfFinished`), `NeedsRecovery` (barrido,
salidas, «tiene mercancía en la mano» si V-2 se aprueba), DA-35 en todos los tipos, `LineTaken`/`NeedsRecovery` como riesgo de despliegue;
`.claude/rules/sql-entre-modulos.md`: `CatalogVariantUsageChecker` con `NeedsRecovery`.

---

## Bloque 3 — T6c: picking del pedido de salida

### Tarea 3.1 — Pedido de salida: `Picking`, `Picked`, `quantity_picked` y migración `AddPickingOutbound`

**Archivos:** `Domain/Outbound/OutboundEnums.cs`, `OutboundOrder.cs`; `Infrastructure/Persistence/OutboundModel.cs`, `WmsDbContext.cs`
(`IX_tasks_open_pick`), migración `AddPickingOutbound`; pruebas `UnitTests/Outbound/OutboundOrderTests.cs`.

**Interfaces que produce:**
- `OutboundOrderStatus.Picking`, `Picked` (al final); `OutboundOrderLine.QuantityPicked` (`outbound_order_lines.quantity_picked
  numeric(18,6) NOT NULL DEFAULT 0`); `CK_outbound_orders_status` += `'Picking','Picked'`; `IX_tasks_open_pick (tenant_id, source_id) WHERE
  type = 'Pick' AND status NOT IN ('Done','Cancelled')`.
- `OutboundOrder.ApplyPicked(Guid lineId, decimal quantity)`; `public sealed record OutboundLineRelease(Guid LineId, decimal Quantity)`;
  `OutboundOrder.ReleaseAllocated(IReadOnlyList<OutboundLineRelease>)` (baja `allocated`, línea `Short`, recalcula; V-9);
  `OutboundOrder.ObservePicking(bool anyTaken)`.
- `Recompute`: alguna activa `Short` → `Short`; todas las activas con `picked = requested` → `Picked`; alguna con `picked > 0` o
  `ObservePicking(true)` → `Picking`; si no, lo de T5. `AllowedActions`: `Picking` y `Picked` → `[Cancel]`.

- [ ] **RED:** `OutboundOrderGoesPickingThenPicked`, `ShortStillWinsOverPicking`, `ReleasingAllocatedLeavesTheLineShortAndAllowsAllocating`,
  `PickingAndPickedOnlyAllowCancel`. Evidencia: build en `CS0117`.
- [ ] **GREEN:** implementar y generar la migración. `dotnet test tests/Modules/Wms/Modules.Wms.UnitTests --filter "FullyQualifiedName~OutboundOrderTests"`.
- [ ] **Commit:** `feat(wms): picking and picked outbound order states`.

### Tarea 3.2 — `OutboundPickPlanner`, numeración y ganchos

**Archivos:** nuevos `Application/Outbound/OutboundPickPlanner.cs`, `OutboundPickClosedHook.cs`; `OutboundAllocator.cs`,
`OutboundReplenishClosedHook.cs`, `ReleaseOutboundOrder.cs`; `IWarehouseTaskRepository.cs` (+ repositorio); `OutboundRepositories.cs`
(V-10); registro del gancho entre `OutboundReplenishClosedHook` y `UnblockDependentsHook`. Pruebas nuevas
`IntegrationTests/Outbound/OutboundPickingApiTests.cs`.

**Interfaces que produce:**
- `IWarehouseTaskRepository.FindOpenPickIdAsync(Guid tenantId, Guid outboundOrderId, CancellationToken) : Task<Guid?>`.
- `OutboundPickPlanner.SyncAsync(OutboundOrder order, string? reservedNumber, DateTimeOffset now, CancellationToken) : Task` — los cuatro pasos
  de §5.6: descubierto (asignaciones `Open` del pedido en ubicaciones con `allows_picking`, sin `reservation_id` en una línea abierta del
  `Pick` abierto); agrega al `Pick` abierto (`LockAsync` → `GetAsync`) o crea uno (`HandlingLocations.RequireAsync` antes; número
  reservado o `NextNumberAsync` con el lock ya tomado por quien llama); tope 100 (lo que sobra espera al siguiente); `Block`/`Unblock`
  con `WaitingReplenishment` según haya `Replenish` abierto, sólo si está `Planned`/`Ready`/`Blocked`; al final `order.ObservePicking(…)`.
  Un 23505 por `IX_tasks_open_pick` es `InvalidOperationException`.
- `OutboundAllocator`: en la misma `NextNumbersAsync` pide un número más si el plan tiene `Pickable` y `FindOpenPickIdAsync` es nulo
  (consultado antes de bloquear saldos); al final de `ApplyAsync` llama `planner.SyncAsync`.
- `OutboundReplenishClosedHook`: tras la re-asignación (o sin ella), `planner.SyncAsync`.
- `OutboundPickClosedHook : ITaskClosedHook`: un `Pick` del pedido que cierra → `planner.SyncAsync` (crea el siguiente si quedó descubierto);
  pedido cancelado → nada.
- `ReleaseOutboundOrderHandler`: bodega sin ubicación `Packing` activa → 422 `wms.outbound.warehouse_invalid` (D-14); la liberación
  automática deja el pedido `Pending` con su aviso de log, como «sin picking».
- `ListAwaitingReplenishmentAsync` filtra `t.type = 'Replenish'`.

- [ ] **RED:** `AllocatingCreatesOnePickWithLinesInPathOrder`, `AllocatingTwiceAddsLinesToTheOpenPick`,
  `APickWaitsBlockedWhileTheOrderHasAnOpenReplenish`, `AClosedReplenishAddsItsStockAsPickLines`,
  `ACancelledReplenishUnblocksThePickWithWhatItHas`, `AnOrderAllInReserveGetsItsPickWhenTheFirstReplenishArrives`, `OnlyOneOpenPickPerOrder`,
  `APickBeyondOneHundredLinesContinuesInTheNextPick`, `ReleasingToAWarehouseWithoutPackingIs422`,
  `AutoReleaseToAWarehouseWithoutPackingStaysPending`, `AwaitingReplenishmentIgnoresPickLines`,
  `AnOldPodWarehouseWithoutHandlingGetsItWhenThePickIsCreated` (V-20: `handling_location_id` puesto en nulo y la ubicación borrada por SQL
  antes de asignar).
- [ ] **GREEN:** implementar; correr cada prueba por nombre.
- [ ] **Commit:** `feat(wms): outbound pick planner keeps one open pick per order`.

### Tarea 3.3 — `deliver` del pedido: una entrada por fila en mano y `quantity_picked`

**Archivos:** `Application/Tasks/DeliverTask.cs`, `TakeTaskLine.cs`; pruebas en `OutboundPickingApiTests.cs`.

**Interfaces:** `deliver` de un `Pick` con pedido busca las filas en mano con `ListOpenLocatedAsync` filtrado por `HandlingLocationId`
(V-21), arma **una entrada por fila** con su `carriesReservation`, comprueba que por línea del pedido `Σ fila = Σ InHand` (si no,
`InvalidOperationException`), toma `task-seq` antes del ledger y, tras la llamada, `order.ApplyPicked` por línea del pedido y
`ObservePicking`. `take` llama `order.ObservePicking(true)` bajo el candado del documento que ya tomó el molde.

- [ ] **RED:** `TakingCarriesTheAllocationToHandling`, `APartialTakeLeavesTheRestAllocatedInTheBin`, `InHandRowsMatchTheLinesAfterPartialTakes`,
  `DeliveringCarriesEveryInHandRowToPacking`, `DeliverWithManyPartialTakesFitsOneBatch`, `DeliveringMarksTheOrderPickingThenPicked`,
  `NothingTakenOrDeliveredCountsAsAvailable` (consulta a `wms.reservations` y saldos: `reservado = asignado + en mano + entregado + demanda`).
- [ ] **GREEN:** implementar; cada prueba por nombre.
- [ ] **Commit:** `feat(wms): deliver carries every reservation row to packing`.

### Tarea 3.4 — Faltante de picking y cancelación del supervisor

**Archivos:** nuevos `Application/Outbound/PickReleases.cs`, `PickCancellationReleaser.cs`; `ShortTaskLine.cs`, `SupervisorTaskActions.cs`
(V-16). Pruebas nuevas `IntegrationTests/Outbound/OutboundPickCancellationApiTests.cs` y en `OutboundPickingApiTests.cs`.

**Interfaces que produce:**
- `PickReleases.ReleaseUntakenAsync(OutboundOrder order, WarehouseTask pick, IReadOnlyCollection<Guid> lineIds, CancellationToken) :
  Task<IReadOnlyDictionary<StockKey, decimal>>` — por cada línea, la fila abierta que sigue en el bin (la de `ReservationId`): `Close`,
  `IDemandReservations.RestoreAsync`, y `order.ReleaseAllocated`; devuelve los `ReservationShift` negativos por clave.
- `short` de un `Pick`, en orden (§5.8): dominio → novedad y `Count` → `LockNumberingAsync` → primera llamada al ledger (sólo con
  `quantityFound > 0`) → `ReleaseUntakenAsync` → `OutboundAllocator.AllocateAsync(order, actor, ct, releases)` (segunda llamada, auditada
  `wms.outbound.allocated`) → el planificador agrega lo nuevo al mismo `Pick`.
- `SupervisorTaskRunner.RunAsync(…, Func<WarehouseTask, Guid, DateTimeOffset, Task>? afterMutate = null)`; `PickCancellationReleaser.ReleaseAsync(
  WarehouseTask task, IReadOnlyCollection<Guid> cancelledLineIds, Guid actor, DateTimeOffset now, CancellationToken)` — toma `task-seq`,
  suelta y postea su único lote de `ReservationShift`; **no** re-asigna (D-16).

- [ ] **RED:** `AShortPickCreatesAnIncidentAndACountOfTheBin`, `AShortPickReallocatesFromAnotherBinIntoTheSamePick`,
  `AShortPickWithoutStockLeavesTheOrderShort`, `CancellingAPickLineReleasesItsAllocationWithoutReallocating`,
  `CancellingAPickReleasesWhatWasNotTaken`.
- [ ] **GREEN:** implementar; cada prueba por nombre.
- [ ] **Commit:** `feat(wms): short pick reallocates and supervisor cancel releases`.

### Tarea 3.5 — Pedido cancelado con mercancía en la mano, `SyncConflict` y concurrencia

**Archivos:** `Application/Outbound/OutboundCancellation.cs`, `Application/Tasks/DeliverTask.cs`, `WarehouseTaskDtoComposer.cs`
(`DeliveryKind`); `Application/Incidents/IncidentDtoComposer.cs`, `ResolveIncident.cs`, `IWarehouseTaskRepository.cs` (`TaskLineFacts`
con estado); pruebas en `OutboundPickCancellationApiTests.cs`, `IntegrationTests/Incidents/AcceptIntoStockRulesApiTests.cs`,
`IntegrationTests/Tasks/TaskConcurrencyTests.cs`.

**Interfaces:**
- `OutboundCancellation.CancelOpenTasksAsync`: un `Pick` con stock en mano → `StopTaking("Pedido de salida cancelado", now)` (sigue
  abierto); sin stock → `Cancel` como hoy. La liberación de todas las asignaciones no cambia (incluye `HANDLING` y `PACK`).
- `DeliveryKind` = `"Storage"` cuando el pedido del `Pick` está `Cancelled`. `deliver` en `Storage`: destino físico, de la bodega,
  `Active`, `allows_storage`, distinto de `HANDLING`; entradas sin reserva; sin `ApplyPicked`.
- `TaskLineFacts` y `AcceptIntoStockFacts` += `WarehouseTaskStatus TaskStatus`; `CanAcceptIntoStock` de un `Replenish` sólo con la tarea
  `Done`/`Cancelled`; si no, 422 `wms.incident.resolution_not_allowed` con «La tarea sigue abierta: cancela la línea o espera a que cierre, y
  vuelve a resolver.» (V-11).

- [ ] **RED:** `CancellingTheOrderWithStockInHandLetsThePickDeliverToStorage`, `CancellingTheOrderWithNothingInHandCancelsThePick`,
  `ACancelledEventWithAPickInHandBehavesLikeTheSupervisorCancel`, `ALateTakeAfterTheOrderWasCancelledMovesNothing` (Foco 2),
  `ASyncConflictOnAnOpenReplenishCannotBeAccepted`, `ASyncConflictOnAClosedReplenishIsAcceptedWithoutReservedError`,
  `ASyncConflictOnAPickCanOnlyBeRejected`, `ShortPickAndDeliverNeverDeadlockWithTheOrderCancellation` (dos transacciones cruzadas, como
  `TwoDependenciesClosingAtOnce…`).
- [ ] **GREEN:** implementar; cada prueba por nombre.
- [ ] **Commit:** `feat(wms): cancelled orders deliver picked stock back to storage`.

### Tarea 3.6 — DTOs del pedido y reglas

**Archivos:** `Application/Outbound/OutboundDtos.cs`, `OutboundOrderComposer.cs`; `.claude/rules/wms.md`. Pruebas en
`OutboundPickingApiTests.cs`.

**Interfaces:** `OutboundOrderSummaryDto` += `QuantityPicked`, `QuantityInHand`; `OutboundOrderLineDto` += `QuantityTaken`, `QuantityInHand`,
`QuantityPicked` (calculadas con las líneas del `Pick` y la columna); `OutboundAllocationDto.Kind` suma `"InHand"` (fila en `HANDLING`) y
`"Picked"` (fila en una `Packing`).

- [ ] **RED:** `TheOrderShowsTakenInHandAndPickedPerLine`, `AllocationKindsFollowTheStockFromBinToPacking`.
- [ ] **GREEN:** implementar; cada prueba por nombre.
- [ ] **Docs:** `wms.md`: «una decisión sobre un pedido se toma por cantidades, nunca por el estado de su `Pick`»; la regla de la segunda
  llamada al ledger pasa a «cerrar un `Replenish` y el faltante de un `Pick`»; el primer dependiente real pasa a ser el `Pack` de T7
  (corrige la línea de `Blocked` y dependencias); un `Pick` abierto por pedido (`IX_tasks_open_pick`); `ListAwaitingReplenishmentAsync` sólo
  mira `Replenish`; `OutboundPickPlanner` como única autoridad.
- [ ] **Commit:** `feat(wms): outbound order shows picking quantities` (y `docs(rules): …` aparte si las reglas no caben en el mismo).

---

## Verificación y cierre de la rama (lo hace la sesión que cierra, no el implementador)

- Revisión de cada bloque por un subagente de solo lectura; la revisión fuerte de toda la rama, una vez al final.
- `.\scripts\test-feature.ps1` en verde leyendo sus avisos. Avisos esperados de «Requiere autorización del owner»: `CompositionRootTests`
  (permiso y plantillas, D-10 y §11.2 aprobados) y cualquier V-x de contrato que el owner haya aprobado; se le muestran con archivo y motivo.
- Merge `--no-ff` a `develop`, fila de `docs/estado.md` y registro en commit `docs:` aparte; tarjeta a «Code Review» con lo probado y lo no
  probado, y la tarjeta `[frontend]`/`[android]` con el contrato final (rutas, campos, códigos y los `kind` nuevos).
