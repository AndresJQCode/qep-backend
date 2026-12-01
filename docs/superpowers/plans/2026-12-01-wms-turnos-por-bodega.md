# Plan — WMS: horarios de turno por bodega y cierre automático del turno

Spec aprobado: [`2026-12-01-wms-turnos-por-bodega-design.md`](../specs/2026-12-01-wms-turnos-por-bodega-design.md) (el owner aprobó D-1 a
D-7 con las recomendaciones del spec). Tarjeta <https://trello.com/c/lnJPO3e6>. Se apoya en la disponibilidad R1–R5
([`2026-11-30-wms-disponibilidad-del-operario-design.md`](../specs/2026-11-30-wms-disponibilidad-del-operario-design.md), ya en `develop`).

Decisiones aprobadas que fijan el código: **D-1** 60 min por toque, sin tope; **D-2** sin solapes (422 con el campo); **D-3** inicio
anticipado dentro de la tolerancia; **D-4** aviso a `closesAt − 15 min`; **D-5** el turno abierto conserva su fin; **D-6** sin permisos
nuevos (`wms.task.manage` consola, `wms.document.read` operario); **D-7** cambios de arquitectura de §9 aprobados e interruptor
`Wms:Shifts:AutoCloseEnabled` apagado.

Tres bloques, uno por rebanada del spec (§8.2), en la rama `feature/wms-turnos`. Según el presupuesto de pruebas del workspace, cada bloque
tiene **un** implementador, **una** revisión y su gate (o el de un lote); cada corte conserva su commit. El implementador hace TDD con el
build, las unitarias y la integración **filtrada por el nombre de sus pruebas** (`--filter "FullyQualifiedName~<Prueba>"`) y nunca corre
`.\scripts\test-feature.ps1`. Orden obligatorio: B1 → B2 → B3 (B2 necesita el calculador y la tabla de horarios; B3 necesita el turno).

Reglas transversales:

- Migraciones **aditivas**, una por bloque, con
  `dotnet ef migrations add <Nombre> --project src/Modules/Wms/Modules.Wms.Infrastructure --startup-project src/Api --context WmsDbContext -o Persistence/Migrations`.
  `Down` borra sólo lo que creó. FKs hacia `wms.warehouses` y el índice por `lower(name)` van a mano (el dominio guarda la bodega como `Guid`).
- Contrato del spec §7 tal cual: 403 `authorization.denied` (nunca 404, también con bodega ajena: `WmsWarehouseFilter.EnsureOwnedAsync`),
  422 `validation.failed` con `errors` (claves camelCase), códigos de dominio por `WmsDomainException`.
- La lógica de horas es **pura** y se prueba con unitarias y zonas reales (`America/Bogota`, `America/Santiago`); la integración cubre sólo
  base, HTTP y hub.
- Toda columna nueva con id de membresía entra en `WmsUserReferenceProbe`. Las lecturas de enums nuevos filtran por valores conocidos.
- Cada bloque agrega sus reglas a `.claude/rules/wms.md` en el mismo cambio.

## Bloque 1 — S1: horario de la bodega, ajustes y «turno que abriría ahora»

Sin efecto en el operario. Destraba la consola de turnos (frontend) y el aviso «Estás fuera del horario de turnos» (Android 5/5).

### Corte 1.1 — Dominio puro (commit `feat(wms): …`)

Archivos: `src/Modules/Wms/Modules.Wms.Domain/Shifts/` (`WarehouseShiftSchedule.cs`, `WarehouseShift.cs`, `ShiftDays.cs`,
`ShiftEndKind.cs` con `ShiftClosePolicy`, `ShiftScheduleCalculator.cs`, `ShiftTimeZones.cs`). `WmsSettings` pasa al corte 1.2: sus
propiedades nuevas sin mapeo ni migración dejarían el commit con el modelo de EF desalineado de la base.
Pruebas: `tests/Modules/Wms/Modules.Wms.UnitTests/Shifts/ShiftScheduleCalculatorTests.cs`, `WarehouseShiftScheduleTests.cs`.

1. **RED** (compilación): `ShiftThatEndsBeforeItStartsCrossesMidnight`, `NightShiftAtOneBelongsToTheDayItStarted`,
   `SundayWithoutNightIsOutOfSchedule`, `EarlyStartWithinTheGraceTakesTheShift`, `WarehouseWithoutShiftsUsesTheMaxDurationWithoutTheMark`,
   `DaylightSavingNightEndsAtWallClock`, `GapStartMovesToTheFirstValidInstant`, `OverlappingShiftsAreRejected` (con el que cruza contra el
   lunes siguiente), `ClosesAtAddsTheGraceOnlyForSchedule`, `WarnAtIsFifteenMinutesBeforeTheClose`, más las del agregado (reemplazo que
   conserva ids, repetir lo mismo no sube la versión, zona normalizada). Evidencia: `dotnet build` de `Modules.Wms.UnitTests` con `CS0246`.
2. **GREEN:** implementar; `dotnet test tests/Modules/Wms/Modules.Wms.UnitTests --filter "FullyQualifiedName~Shifts"`.

### Corte 1.2 — Ajustes del tenant y tablas del horario (commit `feat(wms): …`)

Incluye la migración única del bloque (`AddWarehouseShiftSchedules`), `ShiftModel`, `WarehouseShiftScheduleRepository` y la traducción de
`PK_warehouse_shift_schedules` a 412, para que cada commit tenga el modelo y la base alineados.

Archivos: `Domain/Inbound/WmsSettings.cs` (`ShiftGraceMinutes`, `MaxShiftMinutes`, `SetShiftLimits`), `Application/Shifts/ShiftSettings.cs`,
`Application/Inbound/WmsSettingsHandlers.cs` (`WmsSettingsDto` suma `ShiftGraceMinutes`, `MaxShiftMinutes`;
`UpdateShiftSettings{Request,Command,Validator,Handler}`), `Api/SettingsEndpoints.cs` (`PUT /settings/shifts`, `wms.task.manage`),
`Infrastructure/Persistence/InboundModel.cs` (columnas y `CHECK`), registro del handler en `Bootstrapper/QepServiceCollectionExtensions.cs`.
Pruebas unitarias: `UpdateShiftSettingsValidatorTests`, `ShiftSettingsHandlerTests` (crea con `version = 0`, ausente conserva, repetir no
sube la versión ni audita, versión vieja 412).

### Corte 1.3 — Persistencia, horario y turno vigente por HTTP (commit `feat(wms): …`)

Archivos: `Application/Shifts/WarehouseShiftSchedules.cs`
(`GET`/`PUT /warehouses/{id}/shifts`, validador con solapes, auditoría `wms.shift_schedule.updated`),
`Application/Shifts/CurrentShift.cs` (`GET /warehouses/{id}/shifts/current`), `Api/ShiftEndpoints.cs`, `WmsPorts.cs` (acción y recurso de
auditoría), registros en Bootstrapper e Infrastructure.
- El `PUT` toma el candado `shift-schedule:{warehouseId}` en una transacción, compara la versión y, si borra o renombra turnos, manda
  primero esos cambios (`FlushAsync`) y después las altas y los nombres finales: el índice único por `lower(name)` no lo conoce EF, que no
  sabría ordenar un intercambio de nombres.
- Integración (`Modules.Wms.IntegrationTests/Shifts/ShiftScheduleApiTests.cs`): `PutShiftsReplacesTheWholeList`, `StaleVersionIs412`,
  `OverlapIs422WithTheField`, `UnknownTimeZoneIs422`, `ForeignWarehouseIs403Never404`, `ShiftsNeedTaskManage`, `ScheduleChangeIsAudited`,
  `SwappingNamesSaves`, `PutShiftSettingsOutOfRangeIs422`, `GetSettingsCarriesTheShiftDefaultsWithoutARow`, `CurrentShiftWithoutScheduleIsMaxDuration`,
  `CurrentShiftInsideAShift` (reloj fijo por `IClock`).
- Reglas a `wms.md`: zona en el horario (nula = la del tenant), reemplazo en dos pasos por el índice de nombres, tolerancia y máximo en
  `wms.settings` con default en la base.

## Bloque 2 — S2: el turno del operario y el cierre automático

Archivos principales: `Domain/Shifts/OperatorShift.cs` (+ `ShiftEndReason`), migración `AddOperatorShifts` (con la migración de datos que
abre `MaxDuration` a quien está en turno sin turno abierto), `OperatorShiftRepository`, apertura y cierre en `ChangeMyAvailabilityHandler`
(después de `Change`, misma transacción; cambiar de bodega no recalcula), `OperatorOfferRelease` extraído de `ReleaseOffersAsync` y usado por
el `PUT` y por el cierre, `Infrastructure/Workers/ShiftCloseSweep.cs` + `ShiftCloser.CloseAsync` (lista sin candado, aplica bajo
`task-member` → fila de disponibilidad → turno, revalida), `OperatorSignalSweeper` corre los dos pasos y duerme hasta el menor vencimiento,
`WmsShiftOptions.AutoCloseEnabled` (`Wms:Shifts:AutoCloseEnabled`, apagado), `shift` extendido en `MyAvailabilityDto` y en
`WarehouseOperatorDto`, `KnownShiftValues`, `WmsUserReferenceProbe` (`operator_shifts.member_id`) y el texto de `OperatorSignalSweeper` en
`MultiReplicaInventory.cs` (aviso «Requiere autorización del owner», aprobado por D-7).
Pruebas: unitarias del agregado (`ClosingRecordsTheReason`, `OnlyOneOpenShiftPerMember` en el repositorio en memoria) e integración
`StartingInsideAShiftOpensIt`, `StartingOutsideIsMarked`, `ChangingWarehouseKeepsTheShift`, `GoingOffShiftClosesItAsOperator`,
`SweepClosesAfterTheGrace`, `SweepClosesMaxDurationWithoutGrace`, `PausedOperatorIsClosedToo`, `TaskInProgressKeepsItsClaimAfterTheClose`,
`CloseReleasesThePendingOffer`, `TwoSweepsCloseOnce`, `SwitchOffLeavesShiftsOpen`, `CloseReachesTheMemberAndTheBoard`, `BoardShowsTheShiftFlags`.

## Bloque 3 — S3: extensiones y lectura del supervisor

Archivos principales: `Domain/Shifts/OperatorShiftExtension.cs`, `OperatorShift.Extend` (60 min, ventana `warnAt ≤ now < closesAt`,
idempotente por `endsAt`), `OperatorAvailability.TouchShift`, migración `AddOperatorShiftExtensions`, `POST /me/shift/extensions`
(códigos `wms.shift.not_open` y `wms.shift.extension_not_due`), `extensions` en el tablero, `GET /warehouses/{id}/operator-shifts?day=`,
`WmsUserReferenceProbe` (`operator_shift_extensions.member_id`), y que la instantánea de disponibilidad de `WmsTaskNoticeBuffer` mire la
versión para avisar al tablero en una extensión.
Pruebas: unitarias `ExtensionBeforeWarnAtIsRejected`, `ExtensionWithAStaleEndsAtDoesNothing`, `ExtensionAddsTheGraceAgain`; integración
`ExtendMovesTheCloseAndRecordsWhoWhenHowMuch`, `DoubleTapExtendsOnce`, `ExtendAfterTheCloseIs422`, `ExtensionBetweenListAndLockWins`,
`DayListGroupsByTheDayTheShiftStarted`. Al terminar B3 se puede prender el interruptor cuando Android 5/5 esté desplegado.
