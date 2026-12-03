# Plan — WMS: disponibilidad del operario y modo de asignación por proceso

Spec aprobado: [`2026-11-30-wms-disponibilidad-del-operario-design.md`](../specs/2026-11-30-wms-disponibilidad-del-operario-design.md)
(el owner aprobó D-1 a D-11 con las recomendaciones del spec el 2026-12-01). Tarjeta <https://trello.com/c/Sef5oi3J>.

Cinco rebanadas verticales (spec §8.2), cada una desplegable sola y en su propia rama (`feat/wms-disponibilidad-r<n>`). Según el
presupuesto de pruebas del workspace, cada rebanada es **un bloque** con un solo implementador; la revisión va por bloque y la fuerte
una vez al final. Cada tarea conserva su commit. El implementador hace TDD con el build, las unitarias y la integración **filtrada por
el nombre de sus pruebas** (`--filter "FullyQualifiedName~<Prueba>"`), y nunca corre el gate (`.\scripts\test-feature.ps1`).

Orden: R1 → R2 → R3 → R4 → R5. R2 no depende de R1 en código (puede ir en paralelo si hay cupo), pero R4 necesita R1, R2 y R3, y R5
necesita la app Android con 1/5 desplegada (D-8).

Reglas transversales de todas las rebanadas:

- Migraciones **expand-only** (`build-y-despliegue.md`), una por rebanada, generadas con
  `dotnet ef migrations add <Nombre> --project src/Modules/Wms/Modules.Wms.Infrastructure --context WmsDbContext -o Persistence/Migrations`.
  `Down` borra sólo lo que creó.
- Contrato del spec §7 tal cual: rutas bajo `/api/v1/tenants/{tenantId:guid}/wms`, 403 `authorization.denied` (nunca 404), 422
  `validation.failed` con el mapa `errors` (claves en camelCase con `OverridePropertyName`), códigos de dominio por `WmsDomainException`.
- Sin permisos nuevos (D-2): `wms.document.read` para el operario, `wms.task.manage` para el supervisor.
- Lo en vivo sale de `WmsUnitOfWork` después del commit, nunca de los handlers (regla `wms.md`).
- Cada rebanada agrega sus reglas a `.claude/rules/wms.md` en el mismo cambio.

## R1 — Estado del operario (este bloque)

Destraba Android 1/5 y 2/5 y el tablero del frontend. Rama `feat/wms-disponibilidad-r1`.

### Tarea 1.1 — Dominio: `OperatorAvailability` (commit `feat(wms): …`)

Archivos: `src/Modules/Wms/Modules.Wms.Domain/Availability/` (`OperatorAvailabilityState.cs`, `PauseReason.cs`,
`AvailabilitySource.cs`, `OperatorAvailabilityStatus.cs`, `OperatorAvailability.cs`, `OperatorAvailabilityEvent.cs`,
`ShiftSummary.cs`), `WmsErrorCodes.cs` (`wms.availability.invalid_transition`).
Pruebas: `tests/Modules/Wms/Modules.Wms.UnitTests/Availability/OperatorAvailabilityTests.cs` y `ShiftSummaryTests.cs`.

1. **RED:** escribir `OffShiftToPausedIsRejected`, `RepeatingTheSameStateDoesNotBumpTheVersion`, `StartingAShiftSetsShiftStartedAt`,
   `PausedRequiresAReasonAndOnlyPaused`, `InactivityIsAValidPauseReason`, `NoSignalIsDerivedNeverStored`,
   `PausingWithAShiftKeepsShiftStartedAt`, `LeavingKeepsTheWarehouse`, `ChangingTheWarehouseWhileAvailableIsAChange`, y las de
   `ShiftSummary` (pausas sumadas del historial, turno abierto contra `now`, turno cerrado contra su `endedAt`). Correr
   `dotnet build tests/Modules/Wms/Modules.Wms.UnitTests` → falla de compilación (`CS0246`): es la evidencia del RED.
2. **GREEN:** el agregado con `Change(state, reason, warehouseId, deviceId, source, now)` que devuelve el hecho del historial o
   `null` si nada cambia; `OperatorAvailabilityStatuses.Derive(state, signalLostAt)` para el estado visible; `ShiftSummary.Compute`.
   `dotnet test tests/Modules/Wms/Modules.Wms.UnitTests --filter "FullyQualifiedName~Availability"` en verde.
3. Commit.

### Tarea 1.2 — Persistencia y migración `AddOperatorAvailability` (commit `feat(wms): …`)

Archivos: `Modules.Wms.Infrastructure/Persistence/OperatorAvailabilityModel.cs`, `OperatorAvailabilityRepository.cs`,
`KnownAvailabilityValues.cs`, `WmsDbContext.cs` (llamada al modelo), `WmsInfrastructureExtensions.cs`, la migración y el snapshot.
Puerto `Modules.Wms.Application/Availability/IOperatorAvailabilityRepository.cs`; `IWarehouseTaskRepository` suma
`ListInProgressOfMembersAsync` y `CountCompletedByMemberAsync`.
Pruebas: `WmsDbContextMappingTests` (unitaria, si cubre tablas nuevas) y, en integración,
`tests/Modules/Wms/Modules.Wms.IntegrationTests/Availability/OperatorAvailabilityPersistenceTests.cs`
(`TheMigrationCreatesTheChecksOfTheSpec`, `AnUnknownStateIsSkippedOnRead`).

1. **RED:** la prueba de mapeo/persistencia no compila sin el repositorio → evidencia de build.
2. **GREEN:** tablas del spec §4.5 (`wms.operator_availability` con `CK_operator_availability_state`, `CK_operator_availability_pause`,
   FK `FK_operator_availability_warehouse` `Restrict`, `IX_operator_availability_warehouse`; `wms.operator_availability_events` con
   índice `(tenant_id, member_id, occurred_at)`), lectura filtrada por valores conocidos.
3. Commit.

### Tarea 1.3 — `GET`/`PUT /me/availability` (commit `feat(wms): …`)

Archivos: `Modules.Wms.Application/Availability/MyAvailability.cs` (DTO, query, comando, validador, handlers),
`Modules.Wms.Api/AvailabilityEndpoints.cs`, `WmsEndpoints.cs`, registro en `src/Bootstrapper/QepServiceCollectionExtensions.cs`.
Pruebas unitarias: `AvailabilityRoutesTests` (rutas y políticas), `ChangeAvailabilityValidatorTests`. Integración
(`Availability/MyAvailabilityApiTests.cs`): `GetMyAvailabilityWithoutARowIsOffShift`, `PutAvailabilityRecordsTheHistoryWithTheDevice`,
`PausingWithATaskInProgressKeepsTheClaim`, `ForeignWarehouseIs403`, `OtherTenantIs403Never404`, `OffShiftToPausedIs422`,
`RepeatingTheSameStateKeepsTheVersion`, `ShiftSummaryCountsCompletedTasksAndPauses`, `ValidationErrorsCarryTheFieldMap`.

1. **RED:** rutas y validador no compilan → build. Las de integración se escriben y compilan; su RED real exige Docker.
2. **GREEN:** el handler valida, autoriza (`wms.document.read` + algún permiso de tipo para `PUT`), comprueba la bodega
   (`WmsWarehouseFilter`, 403), toma `TaskMemberLocks.For(member)` en transacción, aplica `Change`, guarda el historial y devuelve el
   DTO con `status` derivado y `shift` (D-7).
3. Commit.

### Tarea 1.4 — Hub: `wmsAvailabilityChanged`, tópico `wms:operators:{id}` y `wmsOperatorsChanged` (commit `feat(wms): …`)

Archivos: `WmsRealtime.cs` (tópico, eventos, `WmsRealtimeAccess` con la segunda forma), `WmsUnitOfWork.cs` (observa
`OperatorAvailability` y publica tras el commit), `WmsTaskNoticePlanner.cs`/`WmsTaskNoticeBuffer.cs` (bodegas cuya «tarea en curso»
cambió), `WmsRealtimeLog.cs`.
Pruebas unitarias: `WmsRealtimeAccessTests` (`OperatorsTopicNeedsTaskManage`, forma canónica), `WmsTaskNoticePlannerTests`
(`ClaimingTouchesTheOperatorsBoard`, `LineProgressDoesNotTouchTheOperatorsBoard`). Integración (`Realtime/`):
`AvailabilityChangeReachesEveryDeviceOfTheMember`, `OperatorsTopicNeedsTaskManage`, `OperatorsTopicOfAnotherTenantIsForbidden`,
`AvailabilityChangePublishesToTheOperatorsTopic`.

### Tarea 1.5 — Tablero y selector (commit `feat(wms): …`)

Archivos: `Modules.Wms.Application/Availability/WarehouseOperators.cs`, `ListTaskAssignees.cs`, `TaskDtos.cs`
(`TaskAssigneeDto.Availability`), `AvailabilityEndpoints.cs`, registro en Bootstrapper.
Pruebas unitarias: `AvailabilityRoutesTests` (la ruta del tablero con `wms.task.manage`), `WarehouseOperatorsBoardTests` (conteos
de tamaño fijo y orden, con dobles). Integración: `BoardCountsAlwaysCarryTheFourStatuses`, `BoardShowsTheCurrentTask`,
`AssigneesCarryTheirAvailability`, `BoardOfAForeignWarehouseIs403`.

### Tarea 1.6 — Reglas (commit `docs(rules): …`)

`.claude/rules/wms.md`: lo que R1 deja y no se deduce del código (ver el cierre de R1 en el reporte).

### Ronda 1 de corrección (revisión final de R1)

- I-2: `WmsUserReferenceProbe` mira `operator_availability_events.member_id` (prueba `AMemberWhoOnlyMarkedTheShiftRetainsTheUser`).
- M-1: migración aparte `AddTaskEventsMemberCompletedIndex`, índice parcial `IX_task_events_member_completed`.
- M-2: `wmsOperatorsChanged` por cambio de tarea en curso llega también al tablero de la bodega del turno.
- M-3 y M-5: comentarios y reglas corregidos.
- **Desviación aprobada por el owner (2026-12-01):** el spec §8.1 decía «`WmsLayerTests` no cambia»; el área `Availability` entra en
  `DomainAreasOnlyDependDownwards`, sin áreas permitidas.

Filtro de integración de R1:
`dotnet test tests/Modules/Wms/Modules.Wms.IntegrationTests --filter "FullyQualifiedName~Modules.Wms.IntegrationTests.Availability|FullyQualifiedName~AvailabilityRealtimeTests|FullyQualifiedName~WmsUserReferenceProbeTests.AMemberWhoOnlyMarkedTheShiftRetainsTheUser"`.

## R2 — Modos y umbrales

Destraba Android 3/5 (Libre y Manual) y 4/5 (umbral), y la configuración del frontend.

- **Dominio:** `TaskAssignmentMode` (`Automatic`, `Manual`, `Free`), `AssignmentModePolicy.Default(type)` (hoy `Free`),
  `WmsSettings` suma `AssignmentModes` (colección hija), `SignalLostMinutes` (10, 2–60) e `InactivityMinutes` (30, 5–240);
  `SetAssignment(...)` sube la versión sólo si algo cambia. Pruebas unitarias: `EveryTaskTypeHasADefaultAssignmentMode` (calco de
  `EveryTaskTypeHasAPolicyEntry`), `AMissingTypeKeepsItsMode`, `ThresholdsOutOfRangeAreRejected`.
- **Migración `AddAssignmentSettings`:** columnas `signal_lost_minutes`/`inactivity_minutes` con default y `CHECK` de rango;
  `wms.task_assignment_modes` (PK `tenant_id, task_type`, `CK_task_assignment_modes_mode`, el mismo `CHECK` de tipo que
  `CK_tasks_type`, FK a `wms.settings(tenant_id)` `Cascade`).
- **Contrato:** `WmsSettingsDto` suma `assignmentModes` (todos los tipos, en el orden del enum), `signalLostMinutes`,
  `inactivityMinutes`. `PUT /settings/assignment` (`wms.task.manage`, `version` en el cuerpo, `0` crea, 412, auditoría
  `wms.settings.updated` con los campos cambiados). `SettingsRoutesTests` suma la ruta.
- **`next` por modo:** `LockNextCandidateAsync` recibe `poolTypes` y `assignedOnlyTypes`; la condición pasa a
  `(t.type = ANY(@pool) AND (libre o mío)) OR (t.type = ANY(@assignedOnly) AND t.assigned_member_id = @me)`. `TaskCandidateQueryTests`
  sigue amarrando el orden y los pesos.
- **Integración:** `PutAssignmentSettingsRequiresTaskManage`, `StaleVersionIs412`, `MissingTypeKeepsItsMode`,
  `ManualTypeIsNotOfferedFromThePool`, `AutomaticTypeReturnsOnlyTheOffer` (con una asignación manual hasta R4),
  `FreeTypeBehavesAsToday`.
- **Reglas:** un tipo nuevo decide su modo en `AssignmentModePolicy.Default`; la regla «un `GET /settings` y su DTO» sigue.
- **Como quedó (ronda 1 de la revisión):** los modos son `TaskAssignmentModeSetting` (área `Tasks`, misma tabla) y no colección de
  `WmsSettings` (`Inbound` no puede conocer los tipos de tarea); un tipo puesto en su default sin fila no escribe fila;
  `PK_task_assignment_modes` es 412. **D-12 (resuelta por el owner el 2026-12-01, «la mejor práctica»):** la urgente libre avisa a los
  operarios si el tipo está en `Free` y a los supervisores (`wms.task.manage`) si está en `Manual` o `Automatic` (`UrgentFreeAudience`).
  **Hecho en R4:** con el motor, un tipo `Automatic` no avisa a nadie (la oferta al operario ya es el aviso):
  `UrgentFreeAudience.PermissionFor` devuelve `null` y la prueba pasó a `AutomaticTypeUrgentFreeNoticesNobodyBecauseTheEngineOffersIt`.

## R3 — Señal («Sin señal»)

Destraba «Sin señal» en el frontend. Requiere autorización de arquitectura (aprobada en D-11).

- **Puerto genérico** `IAppMemberConnectionObserver` en `BuildingBlocks.Application.Realtime`; `AppHub` lo llama junto a
  `IAppMemberPresence` (`AppHub.cs:89` y `:118`), con `try` y log de ids; al desconectar, sólo si el miembro no tiene otra conexión
  (`IsConnectedAsync`). Regla nueva en `infra-valkey-sesiones.md`.
- **`WmsConnectionObserver`** (`Wms.Infrastructure`): `UPDATE` de `signal_seen_at`/`signal_lost_at = NULL` sólo con
  `state <> 'OffShift'`; si recupera señal, publica al tablero.
- **`IWmsOperatorReachability`** (`Wms.Application`) con adaptador `Bootstrapper/WmsOperatorReachability.cs` sobre
  `IAppMemberPresence` y `notifications.push_devices` por nombre de columna (regla `sql-entre-modulos`); prueba del adaptador contra
  el esquema migrado (patrón `WmsOrderReaderAdapterTests`).
- **Barrido de señal**: worker nuevo con timbre `DoorbellQueues.WmsAssignment` (red de 15 s) y `DoorbellPolling.RunAsync` con
  próximo vencimiento `min(signal_seen_at) + umbral`; una falla al preguntar la presencia cuenta como «conectado». Entrada nueva en
  `MultiReplicaInventory` (`SKIP LOCKED`). `CompositionRootTests` resuelve los dos puertos nuevos.
- **Contrato:** `NoSignal` empieza a aparecer en `status` de `GET /me/availability`, del tablero y de `assignees` (la derivación ya
  existe desde R1; R3 sólo escribe `signal_lost_at`).
- **Pruebas:** `DisconnectStampsSignalSeenAt`, `SweepMarksNoSignalAfterTheThreshold`, `ConnectedMemberIsNeverMarkedNoSignal`,
  `ReconnectClearsNoSignalAndWakesTheEngine` (sin motor: sólo publica), `ReachabilityAdapterReadsThePushDevicesSchema`.

## R4 — Motor de asignación automática

Destraba Android 3/5 (Automático).

- **Migración `AddAutoAssignment`:** `wms.tasks.offer_expires_at` + `IX_tasks_offer_expires` parcial; `wms.assignment_wakeups`
  (PK `tenant_id, warehouse_id`; `requested_at`, `claimed_until`).
- **Dominio:** `WarehouseTask.OfferTo(member, expiresAt, now)` (asignación del sistema), `ExpireOffer(now)` (vuelve a `Ready`, evento
  `Unassigned` con `detail = "OfferExpired"`, sin `TaskEventKind` nuevo), reclamar limpia la oferta, reasignar del supervisor la limpia;
  `AutoAssignmentEligibility`, `AssignmentRules.For(type)`, `AutoAssignmentPolicy.OfferTimeout` = 3 min (D-4). Unitarias:
  `RulesOrderTasksLikeNextTask`, `RulesPreferTheLeastLoadedThenTheLongestIdle`, `OfferToSetsTheExpiryAndClaimClearsIt`,
  `ExpireOfferReturnsToReadyAndRecordsTheMember`, `SupervisorReassignClearsTheOffer`.
- **Despertador:** `WmsUnitOfWork` hace upsert en `assignment_wakeups` en la misma transacción cuando una tarea `Automatic` queda
  `Ready` sin asignado, un operario queda elegible o un tipo pasa a `Automatic`; tras el commit timbra `wms_assignment`. Pausar o
  salir suelta las ofertas pendientes de esa persona (spec §4.3).
- **Worker `WmsAssignmentWorker`:** reclama despertadores con `SKIP LOCKED`, arma el plan sin bloquear, aplica con
  operario → tarea y revalidación, vence ofertas. Entrada en `MultiReplicaInventory`; `DoorbellQueues.All` si alguna prueba lo
  enumera.
- **Contrato:** `TaskDto.offerExpiresAt`; el tablero llena `pendingOffer`.
- **Integración:** `ReadyAutomaticTaskIsOfferedToTheBestEligible`, `OfferIsNotMadeToAPausedOrNoSignalOperator`,
  `ExpiredOfferGoesToTheNextOperator`, `TheOperatorWhoLetItExpireIsSkippedForTheCooldown`, `NextAndEngineNeverAssignTheSameTaskTwice`,
  `TwoWorkersNeverRunTheSameWarehouse`, `SupervisorAssignmentIsNeverTouchedByTheEngine`, `OfferTriggersTheExistingTaskNotice`,
  `PausingReleasesAPendingOffer`.
- **Como quedó (R4, 2026-12-01):** el dominio usa `OfferTo(member, now)` (el plazo sale de `AutoAssignmentPolicy.OfferTimeout`) y
  `WithdrawOffer(now, detail)` para las dos salidas (`OfferExpired` con enfriamiento, `OfferReleased` sin él); la elegibilidad no quedó
  como clase de dominio sino en el SQL de `AutoAssignmentStore` (es una consulta sobre filas de varias tablas) más el plan puro
  `AutoAssignmentPlanner` (unitarias `AutoAssignmentPlannerTests`). El despertador también se escribe cuando un operario **deja** de ser
  elegible (pausa, salida, pierde la señal): el barrido de señal no puede bloquear tareas (orden de candados), así que el motor suelta esa
  oferta; el `PUT /me/availability` la suelta además en el acto. La señal recuperada despierta al motor (quedó de R3). Integración en
  `Availability/AutoAssignmentEngineTests` (filtro `FullyQualifiedName~AutoAssignmentEngineTests`).

## R5 — `next` exige `Available` (D-8, después de desplegar Android 1/5)

- `NextTaskHandler` lee la disponibilidad del miembro bajo su candado y responde 422 `wms.availability.not_available` si no está
  `Available`. Integración: `NextWhilePausedIs422`, `NextWhileAvailableBehavesAsToday`. Sin migración.
- **Como quedó (2026-12-01):** detrás del ajuste de despliegue `Wms:Availability:NextRequiresAvailable` (`WmsAvailabilityOptions`),
  **apagado por defecto**. Motivo: R3, R4 y R5 se mergean juntos y D-8 pide exigirlo sólo después de desplegar Android 1/5; directo, un
  celular con la app vieja (sin «Iniciar turno») se quedaría sin trabajo el día del despliegue del backend. El owner lo prende cuando la app
  nueva esté en todos los celulares. La revisión va bajo el candado del operario, antes de retomar la tarea en curso (quien pausó vuelve con
  «Disponible»). Sin fila = `OffShift` = 422. Unitarias `NextRequiresAvailableTests`; integración `NextRequiresAvailableApiTests`.
