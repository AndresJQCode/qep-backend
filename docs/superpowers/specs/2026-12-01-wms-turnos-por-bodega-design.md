# WMS: horarios de turno por bodega y cierre automático del turno — diseño (backend)

Fecha: 2026-12-01. Estado: **borrador, espera aprobación del owner** (cambia contrato HTTP, agrega tablas, extiende un worker y su
entrada de `MultiReplicaInventory`; §9 y §10).
Repo: `qep-backend`, rama del spec `docs/spec-wms-turnos` (desde `develop` `0751f0e49`). Tarjeta: <https://trello.com/c/lnJPO3e6> (`[backend]`).
Clientes que esperan este contrato: Android 5/5 <https://trello.com/c/J43wnuqz> (cierre automático), frontend
<https://trello.com/c/SdxObgwA> (consola de turnos y tablero). Vecinos: [`2026-11-30-wms-disponibilidad-del-operario-design.md`](2026-11-30-wms-disponibilidad-del-operario-design.md)
(disponibilidad R1–R5, ya en `develop`; este spec cuelga de su §4.6) y la tarjeta de productividad «Mi día» <https://trello.com/c/ub6gvlJB>
(Android <https://trello.com/c/JznrJK9Q>), que **no** entra aquí.
Mockups Android leídos (artifact privado `RWEnbY9y7UjqasJY2L7XCF`): `InicioTurno` («Iniciar turno», «Tienes N tareas asignadas», «Cambiar
bodega») y `FueraTurno` («Terminaste tu turno», tareas, tiempo trabajado, tiempo en pausa). Ninguno dibuja todavía el aviso de fin de turno ni
el de fuera de horario: los textos vienen de las decisiones del owner.

## 1. Pedido del owner y decisiones ya tomadas

### 1.1 Pedido literal (descripción de la tarjeta, 2026-11-30)

> **Qué y por qué.** Decisión del owner (2026-11-30): el cierre automático del turno del operario se rige por **horarios de turno por
> bodega**, definidos por cada tenant (no una regla de plataforma). Evita que alguien que olvidó marcar «Fuera de turno» siga «Disponible»:
> la asignación automática no le manda tareas y la productividad no cuenta horas no trabajadas.
>
> **Propuesta.**
> - Cada tenant define, por bodega, sus turnos: nombre (Mañana, Tarde, Noche), hora de inicio, hora de fin y días de la semana. Zona horaria
>   de la bodega.
> - Al terminar el turno (más una tolerancia), el operario que siga `Disponible` o `EnPausa` pasa a `FueraDeTurno`, con motivo «Fin de
>   turno», y se publica por el hub.
> - Una tarea en curso al cierre: sigue siendo suya mientras dure su reclamo (misma regla que pausar).
> - Sin turnos definidos en una bodega: no hay cierre automático (o el default que decida el owner).

### 1.2 Decisiones del owner ya tomadas (no se reabren)

| # | Fecha | Decisión | Fuente |
|---|---|---|---|
| 1 | 2026-11-30 | Sin turno fijo por operario: vale el turno **vigente en la bodega** cuando pulsa «Iniciar turno». | Comentario «Decisión 1» |
| 2 | 2026-11-30 | Tolerancia tras el fin del turno: **30 min por defecto, configurable por tenant**. | Comentario «Decisión 2» |
| 3 | 2026-11-30 | Se permiten turnos que **cruzan la medianoche** (Noche 22:00–06:00); el turno **pertenece al día en que empieza** («Mi día» y reportes). | Comentario «Decisión 3» |
| 4 | 2026-11-30 | Horas extra: las extiende **el operario desde la app**. Antes del cierre la app avisa «Tu turno termina en 15 min» con «Seguir trabajando». Cada extensión queda registrada (quién, cuándo, cuánto) y **visible para el supervisor**. | Comentario «Decisión 4» |
| 5 | 2026-11-30 | Se puede **iniciar fuera del horario** de cualquier turno, con el aviso «Estás fuera del horario de turnos»; el inicio queda **marcado para el supervisor** y el cierre sigue la decisión 6. | Comentario «Decisión 5» |
| 6 | 2026-11-30 | **Duración máxima del turno, configurable por tenant** (propuesta 10 h). Aplica a bodegas sin turnos y a turnos iniciados fuera de horario. Al cumplirse pasa a `FueraDeTurno`, con el mismo aviso previo para extender. | Comentario «Decisión 6» |
| — | 2026-11-30 | El cierre de turno es otra tarjeta y engancha en `OperatorAvailability.Change(..., source: System)`. | Spec de disponibilidad §1.2 y §4.6 |

Lo demás de este documento lo decido yo y va marcado como **propuesta**; lo que es de producto y no está decidido va en §10.

## 2. Alcance y no-alcance

**Entra**
1. Horario de turnos por bodega (nombre, inicio, fin, días, cruza medianoche) y la zona horaria de la bodega; leerlo y reemplazarlo desde la consola.
2. Tolerancia y duración máxima por tenant en `wms.settings`.
3. El turno del operario como registro propio: qué turno abrió al pulsar «Iniciar turno», si fue fuera de horario, a qué día pertenece,
   cuándo termina, cuándo cierra, cómo terminó.
4. El cierre automático por el servidor (sin polling de clientes) con motivo de fin.
5. La extensión del turno desde la app («Seguir trabajando») y su registro.
6. Lo que la app necesita para los dos avisos («Tu turno termina en 15 min» y «Estás fuera del horario de turnos») y lo que el supervisor ve
   (extensiones e inicios fuera de horario).

**No entra**
- Productividad y «Mi día» (tarjeta `ub6gvlJB`). Este spec sólo deja `business_day` en el turno para que esa tarjeta lo use.
- Turnos fijos por operario (descartado por la decisión 1).
- Que el supervisor extienda o cierre el turno de otro (la decisión 4 lo pone en el operario).
- Feriados o excepciones por fecha («el 24 no hay turno Noche»): el horario es semanal.
- Push FCM del aviso de fin de turno (§6.4 explica por qué no hace falta en v1).
- Asignación de operarios a bodegas (`wms.member_scopes` sigue vacía).

## 3. Lo que ya existe (verificado en el código de `develop`, `0751f0e49`)

| Qué | Dónde | Hecho |
|---|---|---|
| Estado del operario | `src/Modules/Wms/Modules.Wms.Domain/Availability/OperatorAvailability.cs:9-159` | Una fila por membresía. `Change(state, reason, warehouseId, deviceId, source, now)` (`:68-117`) es la única puerta: `OffShift`→`Paused` lanza `wms.availability.invalid_transition` (`:88-93`); repetir lo mismo devuelve `null` (`:96-99`); `OffShift`→`Available` fija `ShiftStartedAt` (`:102-105`); todo cambio efectivo limpia `SignalLostAt`, sube `Version` (`:107-114`) y devuelve un `OperatorAvailabilityEvent` (`:116`). Con `AvailabilitySource.System` no guarda dispositivo (`:86`). |
| Enums | `Modules.Wms.Domain/Availability/OperatorAvailabilityState.cs:8-43` | `OperatorAvailabilityState` (`Available`, `Paused`, `OffShift`), `PauseReason` (`Meal`, `Meeting`, `Break`, `Other`, `Inactivity`), `AvailabilitySource` (`Operator`, `System`), `OperatorAvailabilityStatus` con `NoSignal` derivado. |
| Motivo de salida hoy | `Modules.Wms.Infrastructure/Persistence/OperatorAvailabilityModel.cs:37-41,67-71` | **No existe un motivo para `OffShift`.** `CK_operator_availability_pause` y `CK_operator_availability_events_pause` exigen `(state = 'Paused') = (pause_reason IS NOT NULL)`: un `PauseReason` con `OffShift` no pasa el `CHECK`. El historial sólo distingue `source` (`Operator`/`System`, `:71`). |
| Tablas | `OperatorAvailabilityModel.cs:15-16`; migración `20261201121908_AddOperatorAvailability` | `wms.operator_availability` (PK `tenant_id, member_id`) y `wms.operator_availability_events`. La FK a `wms.warehouses` está escrita a mano (`:6-11`). |
| `GET`/`PUT /me/availability` | `Modules.Wms.Api/AvailabilityEndpoints.cs:20-30`; `Modules.Wms.Application/Availability/MyAvailability.cs:68-231` | `wms.document.read`; el `PUT` exige además algún permiso de tipo (`:166-169`), comprueba la bodega con `WmsWarehouseFilter.EnsureOwnedAsync` (`:179`), toma `TaskMemberLocks.For(member)` y luego `LockForUpdateAsync` (`:184-187`) y suelta las ofertas automáticas (`ReleaseOffersAsync`, `:216-230`). |
| Resumen del turno | `MyAvailability.cs:9-10,33-62`; `Modules.Wms.Domain/Availability/ShiftSummary.cs:14` | `ShiftSummaryDto(StartedAt, EndedAt, TasksCompleted, WorkedSeconds, PausedSeconds)`, armado desde `ShiftStartedAt` y el historial. |
| Tablero | `Modules.Wms.Application/Availability/WarehouseOperators.cs:9-41` | `WarehouseOperatorDto(MemberId, Name, Status, State, PauseReason, ChangedAt, SignalLostAt, CurrentTask, PendingOffer)`. El comentario de `:40-41` deja el «hoy» para esta tarjeta: «necesita la zona de la bodega». |
| Barrido de señal | `Modules.Wms.Infrastructure/Workers/OperatorSignalSweeper.cs:10-77`; `OperatorSignalSweep.cs:13-71`; `OperatorAvailabilityRepository.cs:135-176` | Hosted service en `DoorbellQueues.WmsAssignment`, red de 15 s o el próximo vencimiento; lotes de 100 con `FOR UPDATE OF a SKIP LOCKED`, umbral por tenant leído de `wms.settings` por nombre de columna con `LEFT JOIN` y default. `RunOnceAsync(now)` se llama desde las pruebas. |
| Motor | `Modules.Wms.Infrastructure/Workers/WmsAssignmentWorker.cs:11-155` | Misma cola. Plan sin candados, aplicación bajo `task-member` → `FOR UPDATE` de la tarea con revalidación; despertador `wms.assignment_wakeups` con `SKIP LOCKED` y `claimed_until`. |
| Cola y red | `BuildingBlocks.Application/QueueDoorbell.cs:31,34,49`; `BuildingBlocks.Infrastructure/QueueDoorbellInterceptor.cs:38` | `WmsAssignment = "wms_assignment"`, red 15 s; `wms.assignment_wakeups` timbra al insertar. |
| Opciones del worker | `Modules.Wms.Application/Inventory/WmsWorkerOptions.cs:15,53,58` | `WorkerStartupSeconds` 30, `OperatorSignalSweepSeconds` 15, `AssignmentEngineSeconds` 15. |
| Réplicas | `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs:143-148` | `OperatorSignalSweeper` y `WmsAssignmentWorker` clasificados `Claimed`, con la explicación de su reparto. |
| Ajustes del tenant | `Modules.Wms.Domain/Inbound/WmsSettings.cs:40-58,100`; `Modules.Wms.Api/SettingsEndpoints.cs:22-45` | Fila única por empresa con `Version` y `MarkChanged`; `SignalLostMinutes` (10, 2–60) e `InactivityMinutes` (30, 5–240). Rutas: `GET /settings` (`wms.document.read`), `PUT /settings/receiving` (`wms.warehouse.manage`), `PUT /settings/task-push` y `PUT /settings/assignment` (`wms.task.manage`). Regla `wms.md`: el `GET /settings` y su DTO son los mismos para todo ajuste. |
| Bodega | `Modules.Wms.Domain/Warehousing/Warehouse.cs:18-51`; `Modules.Wms.Application/WmsDtos.cs:8-28`; `Modules.Wms.Api/WarehouseEndpoints.cs:16-39` | **Sin zona horaria.** Campos: código, nombre, ciudad, activa, principal, ubicaciones, `Version`. `UpdateWarehouseRequest(Name, CityId, IsActive, Version)` es posicional y obligatorio. |
| Zona del tenant | `Modules.Tenancy.Domain/Tenant.cs:66,528-556`; `Modules.Tenancy.Application/TenantCalendar.cs:8-58`; `Modules.Tenancy.Infrastructure/TenantClock.cs:13-31` | `Tenant.TimeZone` es un id **IANA** validado (`FindSystemTimeZoneById` + `HasIanaId`, código `tenancy.settings.time_zone.invalid`). `TenantCalendar` corta días con huecos y ambigüedades del horario de verano (`:34-53`). `ITenantClock` ya lo usa Wms (`Modules.Wms.Application/WmsNumberingDay.cs:8`, `Inventory/ExportStock.cs:72`). |
| Hub | `Modules.Wms.Application/Realtime/WmsRealtime.cs:10-57` | `wmsAvailabilityChanged` (al miembro), `wmsOperatorsChanged` (tópico `wms:operators:{id}`). Regla `wms.md`: los publica `WmsUnitOfWork` tras el commit, `wmsAvailabilityChanged` **sólo si la `version` se movió**. |
| Errores y permisos | `Modules.Wms.Domain/WmsErrorCodes.cs:201,205`; `Modules.Wms.Application/WmsPermissions.cs:13,22,61` | `wms.availability.invalid_transition`, `wms.availability.not_available`; `wms.warehouse.manage`, `wms.document.read`, `wms.task.manage`. |
| Auditoría | `Modules.Wms.Application/WmsPorts.cs:60-93` | `WmsAuditActions` con recursos (`wms.settings`, `wms.warehouse`…) y `wms.settings.updated`. |
| Huérfanos | `Modules.Wms.Infrastructure/Persistence/WmsUserReferenceProbe.cs:23`; regla `wms.md` | Toda columna nueva con id de membresía en `wms` entra en la sonda. |

## 4. Modelo de dominio

### 4.1 Nombres en el contrato (propuesta, siguiendo D-1 del spec de disponibilidad)

| Concepto | Contrato |
|---|---|
| Cómo se fijó el fin del turno | `ShiftEndKind`: `Schedule` (un turno del horario), `MaxDuration` (fuera de horario o bodega sin turnos) |
| Cómo terminó | `ShiftEndReason`: `Operator` (marcó «Fuera de turno» o cerró sesión), `ShiftEnd` (cierre automático por horario, el «Fin de turno» del owner), `MaxDuration` (cierre automático por duración máxima) |
| Días | `DayOfWeek` de .NET por nombre: `Monday` … `Sunday` |

### 4.2 Zona horaria de la bodega

**No existe en el módulo** (`Warehouse.cs:18-51` no la tiene; `WarehouseOperators.cs:40-41` lo confirma). Lo único que hay es la zona del
tenant (`Tenant.TimeZone`, IANA).

**Propuesta:** la zona vive en el **horario de la bodega** (§4.3), no en `wms.warehouses`:
- `time_zone varchar(64) null`; **nulo = la del tenant** (`ITenantDirectory.GetTimeZoneAsync`), que es el caso de casi todos (una empresa
  colombiana con bodegas en Colombia). La zona efectiva es `schedule.time_zone ?? tenant.TimeZone`.
- Se valida igual que `Tenant.ValidateTimeZone` (`Tenant.cs:528-556`): `TimeZoneInfo.FindSystemTimeZoneById` y `HasIanaId`; si no, 422
  `validation.failed` con `errors["timeZone"]`. Se guarda el `Id` que devuelve `TimeZoneInfo` (normalizado).
- Por qué no en `wms.warehouses`: `UpdateWarehouseRequest` es posicional y obligatorio (`WmsDtos.cs:28`); sumarle un campo nulo haría que una
  consola vieja que no lo manda **borre** la zona en cada edición de la bodega. En el horario la zona viaja con los turnos, que es la única
  pantalla que la necesita hoy. Si otra feature necesita la zona de la bodega, lee la efectiva por el mismo puerto (§4.5).

### 4.3 Horario de turnos por bodega

**Agregado `WarehouseShiftSchedule`** (`Modules.Wms.Domain/Shifts/`, área nueva que depende de nada más de Wms), una fila por bodega, con su
colección de turnos. Se lee y se reemplaza **entero** (regla BFF del repo: una colección que se edita vuelve entera y en orden).

| Campo | Tipo | Nota |
|---|---|---|
| `TenantId`, `WarehouseId` | `Guid` | PK. |
| `TimeZone` | `string?` | §4.2. |
| `Shifts` | lista de `WarehouseShift` | Hasta **10** por bodega (propuesta; cubre tres turnos por día con variantes de fin de semana). |
| `Version` | `long` | 412 en el `PUT`; `0` crea la fila. |
| `UpdatedAt` | `DateTimeOffset` | |

**`WarehouseShift`**

| Campo | Tipo | Regla (propuesta) |
|---|---|---|
| `Id` | `Guid` (v7) | Estable entre ediciones: el turno del operario lo guarda (sin FK). |
| `Name` | `string` | 1–60 caracteres, recortado; único en la bodega sin distinguir mayúsculas. |
| `StartsAt`, `EndsAt` | `TimeOnly` (minutos; sin segundos) | `StartsAt ≠ EndsAt`. |
| `CrossesMidnight` | derivado | `EndsAt < StartsAt`. No se guarda: no puede contradecir a las horas. |
| `Days` | conjunto de `DayOfWeek` | 1 a 7 días, **los del día en que empieza** (decisión 3): «Noche, lunes a viernes» corre de lunes 22:00 a sábado 06:00. |

**Ocurrencia.** Un turno `S` con `D ∈ S.Days` (fecha local de la bodega) ocurre en `[D + StartsAt, D' + EndsAt)`, con `D' = D + 1` si cruza la
medianoche y `D' = D` si no. Las horas locales se pasan a UTC con la zona efectiva; un hueco del horario de verano avanza al primer instante
válido y una hora ambigua toma la **primera** ocurrencia, igual que `TenantCalendar.StartOfDayUtc` (`TenantCalendar.cs:34-53`). La duración
real sale de restar instantes, así que una noche con cambio de hora dura 7 u 9 h de reloj y el fin respeta la hora de pared.

**Solapes.** Dos ocurrencias del mismo horario no pueden solaparse en ningún día de la semana (propuesta v1, **D-2** en §10): así «el turno
vigente» es uno solo. El validador lo comprueba con el mismo cálculo puro sobre una semana más el día siguiente (para los que cruzan).

### 4.4 Tolerancia y duración máxima por tenant

Columnas nuevas de `wms.settings` (fila única, regla `wms.md`), con default en la base para que un pod viejo que inserta la fila sin ellas quede
con los del owner, como `signal_lost_minutes`:

| Ajuste | Default | Rango (propuesta) | Lo usa |
|---|---|---|---|
| `shift_grace_minutes` | **30** (owner, decisión 2) | 0–120 | Cierre por horario (`closesAt = endsAt + tolerancia`) y la ventana de inicio anticipado (**D-3**). |
| `max_shift_minutes` | **600** = 10 h (owner, decisión 6) | 60–960 (1 a 16 h) | Fin de un turno `MaxDuration`. Sin tolerancia encima: la decisión 6 dice «al cumplirse». |

La tolerancia se lee **al barrer** (join por nombre de columna, como el umbral de señal), así que cambiarla mueve el cierre de los turnos ya
abiertos. La duración máxima se aplica **al abrir** el turno (queda en su `ends_at`), así que cambiarla rige desde el siguiente.

### 4.5 Turno vigente y día al que pertenece (puro, `ShiftScheduleCalculator` en Domain)

`Resolve(schedule, zone, startedAt, graceMinutes, maxShiftMinutes) → OpenedShift { ScheduleShiftId?, Name?, BusinessDay, EndsAt, EndKind, OutOfSchedule }`:

1. Toma las ocurrencias de los días locales `L − 1`, `L` y `L + 1` (`L` = fecha local de `startedAt`).
2. **Vigente** = la ocurrencia con `start ≤ startedAt < end`. Si no hay, y existe una que empieza dentro de la ventana de inicio anticipado
   (`start − tolerancia ≤ startedAt < start`, **D-3**), vale esa. Con solapes prohibidos hay a lo sumo una de cada clase; si hubiera las dos,
   gana la que ya empezó.
3. Con turno: `EndKind = Schedule`, `EndsAt = end` de la ocurrencia, `BusinessDay = D` de la ocurrencia (el día en que **empieza**, decisión 3),
   `OutOfSchedule = false`.
4. Sin turno (bodega sin horario o fuera de horario): `EndKind = MaxDuration`, `EndsAt = startedAt + maxShiftMinutes`, `BusinessDay = L`,
   `OutOfSchedule = true` **sólo si la bodega tiene turnos** (en una bodega sin turnos no hay horario del que estar fuera: no se marca ni se
   avisa; propuesta).

**Cierre:** `closesAt = EndsAt + tolerancia` si `Schedule`, `EndsAt` si `MaxDuration`. **Aviso:** `warnAt = closesAt − 15 min` (el texto del
owner, «antes del cierre»; constante `ShiftClosePolicy.Warning`).

**Ejemplos** (zona `America/Bogota` salvo que se diga; tolerancia 30, máximo 600):

| Horario | Pulsa «Iniciar turno» | Resultado |
|---|---|---|
| Mañana L–V 06:00–14:00 | mar 06:10 | `Mañana`, día mar, `endsAt` mar 14:00, `closesAt` 14:30, `warnAt` 14:15. |
| Mañana L–V 06:00–14:00 | mar 05:45 | Inicio anticipado (D-3): `Mañana` del mar. Sin D-3: fuera de horario, cierra mar 15:45. |
| Noche L–V 22:00–06:00 | sáb 01:30 | Ocurrencia del **viernes** (`L − 1`): `Noche`, día **vie**, `endsAt` sáb 06:00, `closesAt` 06:30. |
| Noche L–V 22:00–06:00 | lun 01:30 | El domingo no tiene Noche: fuera de horario, `MaxDuration`, día **lun**, cierra lun 11:30. |
| Noche todos los días 22:00–06:00 en `America/Santiago` | la noche en que el reloj se atrasa una hora (fecha ilustrativa; la prueba toma la que dé la base de zonas), 22:05 | `endsAt` = 06:00 de pared del día siguiente; el turno dura 9 h reales. El día es el del inicio. |
| Mañana editado a 07:00–15:00 a las 10:00 | (ya inició a las 06:05) | El turno abierto conserva `endsAt` 14:00 (se calculó al abrir, **D-5**). Los que inicien desde ahora usan 07:00–15:00. |
| Bodega sin turnos | mié 08:00 | `MaxDuration` sin marca de fuera de horario; cierra mié 18:00; `warnAt` 17:45. |

### 4.6 El turno del operario

**Agregado `OperatorShift`** (`Modules.Wms.Domain/Shifts/`), una fila por turno iniciado, inmutable salvo extensión y cierre. Es el registro que
la decisión 4 y la 5 piden («visible para el supervisor») y el que «Mi día» podrá cortar por `business_day`.

| Campo | Tipo | Nota |
|---|---|---|
| `Id` | `Guid` (v7) | |
| `TenantId`, `MemberId`, `WarehouseId` | `Guid` | La bodega donde inició. |
| `ScheduleShiftId` | `Guid?` | Sin FK: el turno del horario puede borrarse después. |
| `ShiftName` | `string?` | Copia del nombre al abrir (la pantalla no depende de que siga existiendo). |
| `BusinessDay` | `DateOnly` | §4.5. |
| `StartedAt` | `DateTimeOffset` | El mismo instante que `OperatorAvailability.ShiftStartedAt`. |
| `ScheduledEndsAt` | `DateTimeOffset` | El fin al abrir, sin extensiones. |
| `EndsAt` | `DateTimeOffset` | Sube con cada extensión. |
| `EndKind` | `ShiftEndKind` | |
| `OutOfSchedule` | `bool` | La marca de la decisión 5. |
| `ExtendedMinutes` | `int` | Suma de las extensiones (lectura barata para el tablero). |
| `EndedAt`, `EndReason` | `DateTimeOffset?`, `ShiftEndReason?` | Nulos mientras está abierto. |

Invariante: **a lo sumo un turno abierto por membresía** (índice único parcial). Ciclo:
- **Abrir:** el `PUT /me/availability` que pasa de `OffShift` a `Available` (o de sin fila a `Available`), en la misma transacción, después de
  `Change`. Usa `Resolve` (§4.5) con el horario de la bodega pedida.
- **Cambiar de bodega en turno** (`Available` → `Available` con otra bodega, que `Change` ya permite, `OperatorAvailability.cs:95-96`): el
  turno **no** se recalcula (propuesta): conserva su bodega de inicio y su fin. Evita que alguien «renueve» el turno cambiando de bodega.
- **Cerrar a mano:** el `PUT` con `OffShift` cierra el abierto con `EndReason = Operator`.
- **Cerrar solo:** §5.
- Un `Available` o `Paused` sin turno abierto (filas creadas antes de esta tarjeta, o un despliegue a medias) **no** se cierra solo; al
  desplegar, una migración de datos abre su turno como `MaxDuration` desde `shift_started_at` (§4.8).

**Extensión `OperatorShiftExtension`** (inmutable): `Id`, `TenantId`, `MemberId`, `OperatorShiftId`, `OccurredAt`, `Minutes`,
`PreviousEndsAt`, `NewEndsAt`, `DeviceId`. Quién = la membresía; cuándo = `OccurredAt` (servidor); cuánto = `Minutes`.
- `OperatorShift.Extend(expectedEndsAt, minutes, deviceId, now)`: sólo abierto y con `warnAt ≤ now < closesAt` (antes de la ventana es 422
  `wms.shift.extension_not_due`: un toque accidental a las 08:00 no regala horas). Si `expectedEndsAt ≠ EndsAt` **no hace nada** (otro celular
  o un doble toque ya extendió): idempotente por valor, sin 412.
- `Minutes`: un paso fijo por toque (**D-1**, recomiendo 60 min), sin tope de extensiones. El nuevo `closesAt` vuelve a sumar la tolerancia si
  el turno es `Schedule`.
- Extender sube la `Version` de la fila de disponibilidad (método nuevo `OperatorAvailability.TouchShift(now)`, sin evento de historial):
  así `WmsUnitOfWork` manda `wmsAvailabilityChanged` a los otros dispositivos del operario, que es la única regla con que hoy publica
  (`version` movida).

### 4.7 El motivo «Fin de turno»

Hoy no hay motivo para `OffShift` y los `CHECK` de §3 prohíben un `PauseReason` fuera de `Paused`. **Propuesta: no se agrega a `PauseReason`**
(rompería `CK_operator_availability_pause` y mezclaría pausa con salida). El motivo vive en el turno (`operator_shifts.end_reason`), y el
historial de disponibilidad queda como está: el cierre automático es un `OffShift` con `source = System` y dispositivo nulo, que es lo que el
spec de disponibilidad §4.6 dejó previsto. La app lee el motivo de `shift.endReason` (§7.2). Esto corrige el §4.6 de ese spec, que suponía «un
valor nuevo»: lo anoto en su registro al mergear.

### 4.8 Tablas y migraciones (todas aditivas: expand sin contract)

Esquema `wms`. Una migración por rebanada, `Down` que borra sólo lo que creó.

| Migración (rebanada) | Cambio |
|---|---|
| `AddWarehouseShiftSchedules` (S1) | `wms.warehouse_shift_schedules` (PK `tenant_id, warehouse_id`; `time_zone varchar(64) null`; `version bigint`; `updated_at timestamptz`; FK `FK_warehouse_shift_schedules_warehouse` a `wms.warehouses` `RESTRICT`, escrita a mano como `FK_operator_availability_warehouse`). `wms.warehouse_shifts` (PK `id`; `tenant_id`, `warehouse_id` con FK a la anterior `CASCADE`; `name varchar(60)`; `starts_at time`, `ends_at time` con `CK_warehouse_shifts_hours` (`starts_at <> ends_at`, sin segundos); `days smallint` con `CK_warehouse_shifts_days` (`days BETWEEN 1 AND 127`, bit `1 << DayOfWeek`); `position smallint`; índice único `IX_warehouse_shifts_name (tenant_id, warehouse_id, lower(name))`). `wms.settings`: `shift_grace_minutes smallint not null default 30` (`CHECK 0–120`), `max_shift_minutes smallint not null default 600` (`CHECK 60–960`). |
| `AddOperatorShifts` (S2) | `wms.operator_shifts` (PK `id`; `tenant_id`, `member_id`, `warehouse_id`; `schedule_shift_id uuid null`; `shift_name varchar(60) null`; `business_day date`; `started_at`, `scheduled_ends_at`, `ends_at timestamptz`; `end_kind varchar(16)` con `CK_operator_shifts_end_kind` en `Schedule|MaxDuration`; `out_of_schedule boolean`; `extended_minutes integer not null default 0`; `ended_at timestamptz null`; `end_reason varchar(16) null` con `CK_operator_shifts_end` (`(ended_at IS NULL) = (end_reason IS NULL)`, valores `Operator|ShiftEnd|MaxDuration`)). Índices: único parcial `IX_operator_shifts_open (tenant_id, member_id) WHERE ended_at IS NULL`; parcial `IX_operator_shifts_due (ends_at) WHERE ended_at IS NULL`; `IX_operator_shifts_day (tenant_id, warehouse_id, business_day)`. Datos: abre un turno `MaxDuration` (`ends_at = shift_started_at + max`) para cada fila en turno sin turno abierto. |
| `AddOperatorShiftExtensions` (S3) | `wms.operator_shift_extensions` (PK `id`; `tenant_id`, `member_id`; `operator_shift_id` con FK `CASCADE`; `occurred_at`, `previous_ends_at`, `new_ends_at timestamptz`; `minutes smallint`; `device_id varchar(64)`). Índice `(operator_shift_id, occurred_at)`. |

- `member_id` de `operator_shifts` y `operator_shift_extensions` **entra en `WmsUserReferenceProbe`** (regla `wms.md`), o el worker de huérfanos
  purga al usuario y deja turnos sin dueño.
- Lecturas por valores conocidos (`KnownShiftValues`, como `KnownAvailabilityValues`): un pod viejo que lee un `end_kind` o `end_reason` nuevo
  lo salta en vez de lanzar.

## 5. Cierre automático

### 5.1 Dónde corre: extensión del barrido existente (decisión mía)

**Se extiende `OperatorSignalSweeper`**, no se crea un hosted service nuevo. Cada pasada corre dos pasos con clases propias, sin hosting, como
`OperatorSignalSweep`: `OperatorSignalSweep` (igual que hoy) y **`ShiftCloseSweep`** (nuevo), y devuelve el **menor** de sus dos próximos
vencimientos.

Por qué:
- Es el mismo trabajo del mismo agregado (la fila de disponibilidad), con la misma cola (`DoorbellQueues.WmsAssignment`), la misma red (15 s) y
  la misma forma de «dormir hasta el próximo vencimiento» (`OperatorSignalSweeper.cs:37-60`). Un tercer `BackgroundService` en esa cola sería
  otro oyente que despierta en cada timbre para lo mismo.
- No cambia la clasificación en `MultiReplicaInventory` (sigue `Claimed`); sólo se actualiza el texto de su entrada (`:143-144`) para nombrar el
  segundo paso. Es una edición de ese archivo: va en §9 como cambio de arquitectura.
- Contra: el nombre `OperatorSignalSweeper` queda corto. Renombrarlo tocaría la entrada de inventario y las pruebas sin ganar nada; se documenta
  en su resumen.

No va en `WmsAssignmentWorker`: ese worker es del motor y corre sólo con trabajo de asignación; el cierre tiene que correr aunque el tenant
no tenga ningún tipo `Automatic`.

### 5.2 Por evento y sin polling de clientes

- **Ningún cliente consulta:** la app y la consola se enteran por `wmsAvailabilityChanged` y `wmsOperatorsChanged` (§7.5), o al volver a primer
  plano con un `GET /me/availability` (lo que ya hace la tarjeta Android 5/5).
- **El servidor no barre bodegas ni horarios:** el fin de cada turno queda calculado **al abrirlo** (`operator_shifts.ends_at`), así que el
  paso sólo mira turnos abiertos que vencieron, servido por `IX_operator_shifts_due`. Una empresa con 500 bodegas y 20 operarios en turno
  cuesta lo mismo que una con 2 bodegas y 20 operarios.
- **Próximo vencimiento:** `min(ends_at + tolerancia si Schedule, ends_at si MaxDuration)` de los abiertos; el worker duerme hasta ahí o hasta la
  red de 15 s. Un turno que se abre o se extiende no necesita timbre propio: el retraso máximo del cierre es la red (15 s).

### 5.3 Qué hace cada pasada

1. **Lista sin candados** hasta 100 turnos abiertos vencidos, cruzando tenants, con la tolerancia leída de `wms.settings` por nombre de columna
   (`LEFT JOIN`, default 30), ordenados por vencimiento. Sólo valores conocidos.
2. **Por cada uno, en su propia transacción** (`ShiftCloser.CloseAsync`), en el orden de `wms.md`: `TaskMemberLocks.For(member)` →
   `LockForUpdateAsync` de la fila de disponibilidad → `FOR UPDATE` del turno → **revalida** (sigue abierto, es el mismo id y `now ≥ closesAt` con
   el `ends_at` y la tolerancia de ahora: una extensión que llegó entre la lista y el candado lo saca).
3. Aplica `row.Change(OffShift, null, null, null, AvailabilitySource.System, now)` y `shift.Close(now, ShiftEnd | MaxDuration)` según `EndKind`.
   Guarda el evento de historial.
4. **Suelta las ofertas automáticas en el acto** con la misma lógica de `ChangeMyAvailabilityHandler.ReleaseOffersAsync`
   (`MyAvailability.cs:216-230`), extraída a un servicio compartido (`OperatorOfferRelease`): ya tiene el candado del operario, así que puede
   bloquear la tarea sin invertir el orden.
5. Guarda por `IWmsUnitOfWork`: `wmsAvailabilityChanged` al operario y `wmsOperatorsChanged` a su bodega salen solos tras el commit; el
   despertador del motor se planea solo (el operario dejó de ser elegible).

Por qué lista sin candado y no `FOR UPDATE SKIP LOCKED` como el barrido de señal: el cierre necesita el candado del operario **antes** que la fila
(para soltar ofertas y para no cruzarse con su `PUT`), y tomar la fila primero invertiría el orden. Es el mismo patrón del motor
(`WmsAssignmentWorker.cs:11-17`, regla `wms.md` de R4): plan sin candados, aplicación bajo candados con revalidación.

### 5.4 Tarea en curso, idempotencia, réplicas y casos borde

- **Tarea en curso:** no se toca (regla `wms.md`: «Pausar o salir no toca la tarea en curso: no agregues ahí un `Unclaim`»). Sigue siendo suya
  hasta que venza su reclamo (`TaskTypePolicy.LeaseDuration`); si el operario sigue latiendo desde la app, el reclamo sigue vivo. Igual que
  pausar, como pidió el owner.
- **Idempotencia:** la revalidación bajo candado hace que repetir el paso, o correrlo en dos pods, cierre una sola vez; el segundo encuentra el
  turno cerrado y no escribe.
- **Varias réplicas:** dos pods pueden listar el mismo turno; el segundo espera el candado del operario y no hace nada. La lista es por
  vencimiento, así que se reparten por orden de llegada. No depende de la presencia (a diferencia de «Sin señal»), así que **no** exige
  `Valkey:Areas:Presence`.
- **Ya `OffShift`:** no hay turno abierto que listar (el `PUT` con `OffShift` lo cerró con `Operator`). Si una carrera dejara la fila `OffShift` con
  el turno abierto, el paso cierra el turno y `Change` devuelve `null` (sin historial ni versión nueva).
- **En pausa:** `Paused` → `OffShift` es una transición válida (`OperatorAvailability.cs`, tabla de §4.3 del spec de disponibilidad). El motivo de
  la pausa sale del estado; el historial muestra el paso a `OffShift`.
- **Sin señal:** se cierra igual; es justo el caso del celular olvidado.
- **El operario extiende mientras corre el cierre:** gana quien toma primero el candado del operario; si gana el cierre, la extensión responde
  422 `wms.shift.not_open` y la app muestra «Fuera de turno».
- **Interruptor de despliegue `Wms:Shifts:AutoCloseEnabled`** (apagado por defecto, como `NextRequiresAvailable`): con la app vieja, que no sabe
  de turnos, un cierre automático dejaría al operario «Disponible» en pantalla y `OffShift` en el servidor. Se prende cuando Android 5/5 esté en
  todos los celulares. Apagado, los turnos se abren, se extienden y se ven; sólo no se cierran solos.

## 6. Los avisos de la app

### 6.1 «Tu turno termina en 15 min» → «Seguir trabajando»

La app recibe `shift.warnAt` y `shift.closesAt` en `GET /me/availability` (§7.2) y **programa una alarma local** a `warnAt`. Al sonar, antes de
mostrar el aviso, relee `GET /me/availability` una vez (otro celular pudo haber extendido; es un request por aviso, no un sondeo). «Seguir
trabajando» llama `POST /me/shift/extensions` con el `endsAt` que mostró.

### 6.2 «Estás fuera del horario de turnos»

Antes de pulsar «Iniciar turno», la pantalla de inicio pide `GET /warehouses/{warehouseId}/shifts/current` (§7.3) al mostrarse y al cambiar de
bodega: si `outOfSchedule` es `true`, muestra el aviso. La respuesta del `PUT /me/availability` es la autoridad (si entre la lectura y el toque
empezó o terminó un turno, `shift.outOfSchedule` de la respuesta manda).

### 6.3 «Terminaste tu turno»

La pantalla existente (`FueraTurno`) ya lee `shift` (`ShiftSummaryDto`); suma `endReason` para decir por qué terminó, si el diseño lo pide.

### 6.4 Por qué no hay push del aviso en v1

La alarma local cubre la app en segundo plano sin servidor. Un push a `warnAt` exigiría un worker que dispare a una hora exacta por operario y
una entrada de campana; si la alarma local resulta poco confiable en algunos equipos (ahorro de batería), se agrega después usando el mismo
`warnAt`.

## 7. Contrato para los clientes

Todas las rutas cuelgan de `/api/v1/tenants/{tenantId:guid}/wms`. Comunes: tenant ajeno, módulo apagado o sin permiso → **403**
`authorization.denied` (nunca 404); bodega ajena o inexistente → 403 (`WmsWarehouseFilter.EnsureOwnedAsync`); validación → **422**
`validation.failed` con el mapa `errors`; código de dominio → **422** con su código. **Ningún permiso nuevo**: la consola usa
`wms.task.manage` (como `/settings/assignment` y el tablero) y el operario `wms.document.read` (**D-6**). Horas locales como `"HH:mm"`, instantes
en UTC ISO 8601, días por nombre de `DayOfWeek`, enums por nombre.

### 7.1 Horario de la bodega (frontend)

**`GET /warehouses/{warehouseId:guid}/shifts`** — `wms.task.manage`.

```json
{
  "warehouseId": "…",
  "timeZone": null,
  "effectiveTimeZone": "America/Bogota",
  "shifts": [
    { "id": "…", "name": "Mañana", "startsAt": "06:00", "endsAt": "14:00", "crossesMidnight": false,
      "days": ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday"] },
    { "id": "…", "name": "Noche", "startsAt": "22:00", "endsAt": "06:00", "crossesMidnight": true,
      "days": ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday"] }
  ],
  "version": 3
}
```

- Sin fila: `timeZone: null`, la zona del tenant en `effectiveTimeZone`, `shifts: []`, `version: 0`.
- `shifts` en el orden en que se guardaron. `days` de lunes a domingo. `crossesMidnight` y `effectiveTimeZone` van calculados (motivo en el DTO:
  la pantalla no debe repetir la regla ni saber la zona del tenant).

**`PUT /warehouses/{warehouseId:guid}/shifts`** — `wms.task.manage`. Reemplaza el horario entero (alta, edición y borrado en una sola llamada).

```json
{
  "timeZone": null,
  "shifts": [
    { "id": "…", "name": "Mañana", "startsAt": "06:00", "endsAt": "14:00", "days": ["Monday", "Tuesday"] },
    { "name": "Tarde", "startsAt": "14:00", "endsAt": "22:00", "days": ["Monday", "Tuesday"] }
  ],
  "version": 3
}
```

- **200** con el mismo DTO del `GET`. Un turno sin `id` es nuevo; uno que ya no viene se borra (los turnos abiertos que lo usaban no cambian,
  §4.6). Repetir lo mismo es 200 sin subir la versión.
- `version` vieja → **412** `concurrency.conflict`; `version = 0` crea la fila (choque de PK → el mismo 412, como `PK_settings`).
- 422 `validation.failed`, claves de `errors`: `timeZone` (no IANA), `shifts` (más de 10), `shifts[i].id` (no es de esta bodega o repetido),
  `shifts[i].name` (vacío, más de 60, repetido), `shifts[i].startsAt` / `shifts[i].endsAt` (no `HH:mm`, iguales), `shifts[i].days` (vacío,
  desconocido o repetido), `shifts[i].startsAt` también con el solape (el mensaje nombra el otro turno y el día; D-2).
- Auditoría atómica (`IAuditRecorder`) con acción nueva `wms.shift_schedule.updated` y recurso `wms.shift_schedule` en `WmsAuditActions`, con los
  campos cambiados.

### 7.2 Tolerancia y duración máxima (frontend; la app no los necesita)

**`GET /settings`** (existente) suma, aditivo: `"shiftGraceMinutes": 30, "maxShiftMinutes": 600`. Sin fila: los defaults y `version: 0`.

**`PUT /settings/shifts`** (nuevo) — `wms.task.manage`. `{ "shiftGraceMinutes": 30, "maxShiftMinutes": 600, "version": 3 }`, todo opcional (ausente
conserva). **200** con `WmsSettingsDto`; 412 `concurrency.conflict` con versión vieja; 422 `validation.failed` con `errors["shiftGraceMinutes"]`
(fuera de 0–120) o `errors["maxShiftMinutes"]` (fuera de 60–960). Auditoría `wms.settings.updated` (existente). Ruta propia y no campos de
`/settings/assignment` porque la consola los muestra en otra sección; la `version` es la misma de la fila.

### 7.3 Turno que abriría ahora (Android, pantalla de inicio)

**`GET /warehouses/{warehouseId:guid}/shifts/current`** — `wms.document.read` (lo pide el operario; no expone a nadie).

```json
{
  "warehouseId": "…",
  "hasSchedule": true,
  "outOfSchedule": false,
  "shift": { "id": "…", "name": "Mañana", "startsAt": "06:00", "endsAt": "14:00" },
  "businessDay": "2026-12-01",
  "endsAt": "2026-12-01T19:00:00Z",
  "closesAt": "2026-12-01T19:30:00Z",
  "endKind": "Schedule"
}
```

- Es `Resolve` (§4.5) con la hora del servidor. Fuera de horario: `outOfSchedule: true`, `shift: null`, `endKind: "MaxDuration"`. Sin turnos en la
  bodega: `hasSchedule: false`, `outOfSchedule: false`, `shift: null`.
- Sin efectos: no abre nada.

### 7.4 Mi turno, extensión y cierre (Android 5/5)

**`GET` / `PUT /me/availability`** (existentes, mismo cuerpo de entrada): el `shift` de la respuesta suma campos, aditivo.

```json
"shift": {
  "startedAt": "2026-12-01T11:05:00Z", "endedAt": null,
  "tasksCompleted": 7, "workedSeconds": 22800, "pausedSeconds": 3900,
  "id": "…", "name": "Mañana", "businessDay": "2026-12-01", "outOfSchedule": false,
  "endKind": "Schedule", "endsAt": "2026-12-01T19:00:00Z", "closesAt": "2026-12-01T19:30:00Z",
  "warnAt": "2026-12-01T19:15:00Z", "extendedMinutes": 0, "endReason": null
}
```

- `name` es nulo fuera de horario. `endReason` ∈ `Operator | ShiftEnd | MaxDuration`, nulo con el turno abierto. Con un turno de antes de esta
  tarjeta que no tenga registro, los campos nuevos van nulos y `extendedMinutes` 0.
- El `PUT` que inicia turno es el que lo abre; su respuesta trae ya el `shift` con `outOfSchedule`.

**`POST /me/shift/extensions`** (nuevo) — `wms.document.read` y algún permiso de tipo (como el `PUT`).

```json
{ "endsAt": "2026-12-01T19:00:00Z", "deviceId": "…" }
```

- **200** con `MyAvailabilityDto`. Si `endsAt` no es el actual, 200 sin cambiar nada (otro celular ya extendió): la app pinta lo que vuelve.
- 422 `wms.shift.not_open` (código nuevo): fuera de turno o el turno ya cerró.
- 422 `wms.shift.extension_not_due` (código nuevo): antes de `warnAt`.
- 422 `validation.failed`: `errors["endsAt"]` (falta), `errors["deviceId"]` (`MustBeADeviceId`).
- Efectos en la transacción: fila en `operator_shift_extensions`, `ends_at` y `extended_minutes` del turno, `version` de la disponibilidad. Sin
  auditoría aparte: el registro de la extensión es la traza.

### 7.5 Lo que ve el supervisor (frontend)

**`GET /warehouses/{warehouseId}/operators`** (existente): cada operario suma `shift`, aditivo, nulo si está `OffShift`:

```json
"shift": { "name": "Mañana", "businessDay": "2026-12-01", "startedAt": "…", "endsAt": "…", "closesAt": "…",
           "outOfSchedule": false, "extensions": 1, "extendedMinutes": 60 }
```

**`GET /warehouses/{warehouseId:guid}/operator-shifts?day=2026-12-01`** (nuevo) — `wms.task.manage`. Los turnos que **pertenecen** a ese día
(`business_day`, decisión 3), de la bodega donde iniciaron; sin `day`, el hoy de la zona efectiva.

```json
{
  "warehouseId": "…", "day": "2026-12-01", "timeZone": "America/Bogota",
  "items": [
    { "id": "…", "memberId": "…", "name": "Pedro Pérez", "shiftName": "Noche", "outOfSchedule": false,
      "startedAt": "…", "scheduledEndsAt": "…", "endsAt": "…", "endedAt": "…", "endReason": "ShiftEnd",
      "extensions": [ { "occurredAt": "…", "minutes": 60, "previousEndsAt": "…", "newEndsAt": "…" } ] }
  ]
}
```

- Orden por `startedAt`. `day` que no es fecha → 422 `errors["day"]`. Incluye a quien ya no tiene membresía activa (el nombre sale del directorio;
  si no está, `name` nulo). Es lectura del supervisor: no entra la productividad.

### 7.6 Eventos del hub

Sin eventos nuevos. `WmsUnitOfWork` ya publica tras el commit:

| Evento | Cuándo, con esta tarjeta | Qué hace el cliente |
|---|---|---|
| `wmsAvailabilityChanged { version }` al miembro | Abrir turno, extender (sube la versión, §4.6) y cierre automático. | Relee `GET /me/availability`; reprograma la alarma de `warnAt`. |
| `wmsOperatorsChanged { warehouseId }` en `wms:operators:{id}` | Los mismos, y el cierre automático. Para la extensión, la instantánea de disponibilidad del `WmsTaskNoticeBuffer` tiene que mirar también la versión (hoy mira estado, bodega y señal; verificarlo al implementar). | Relee el tablero. |

### 7.7 Códigos nuevos

| Código | Status | Cuándo |
|---|---|---|
| `wms.shift.not_open` | 422 | Extender sin turno abierto. |
| `wms.shift.extension_not_due` | 422 | Extender antes de `warnAt`. |

El solape de turnos va por `validation.failed` (con el campo), no con código propio.

## 8. Pruebas y rebanadas

### 8.1 Pruebas por capa

- **Unitarias de dominio** (`Modules.Wms.UnitTests`, reloj fijo y zonas reales `America/Bogota` y `America/Santiago`):
  `ShiftThatEndsBeforeItStartsCrossesMidnight`, `NightShiftAtOneBelongsToTheDayItStarted`, `SundayWithoutNightIsOutOfSchedule`,
  `EarlyStartWithinTheGraceTakesTheShift`, `WarehouseWithoutShiftsUsesTheMaxDurationWithoutTheMark`, `DaylightSavingNightEndsAtWallClock`,
  `GapStartMovesToTheFirstValidInstant`, `OverlappingShiftsAreRejected` (incluido el que cruza contra el lunes siguiente),
  `ClosesAtAddsTheGraceOnlyForSchedule`, `WarnAtIsFifteenMinutesBeforeTheClose`, `ExtensionBeforeWarnAtIsRejected`,
  `ExtensionWithAStaleEndsAtDoesNothing`, `ExtensionAddsTheGraceAgain`, `ClosingRecordsTheReason`, `OnlyOneOpenShiftPerMember`.
- **Integración** (`Modules.Wms.IntegrationTests`, `WmsApiHarness` + `MigratedPostgres`; hub con `WmsRealtimeHarness`; filtradas por nombre al
  iterar): horario (`PutShiftsReplacesTheWholeList`, `StaleVersionIs412`, `OverlapIs422WithTheField`, `UnknownTimeZoneIs422`,
  `ForeignWarehouseIs403Never404`, `ShiftsNeedTaskManage`, `ScheduleChangeIsAudited`); ajustes (`PutShiftSettingsOutOfRangeIs422`,
  `GetSettingsCarriesTheShiftDefaultsWithoutARow`); apertura (`StartingInsideAShiftOpensIt`, `StartingOutsideIsMarked`,
  `ChangingWarehouseKeepsTheShift`, `GoingOffShiftClosesItAsOperator`); cierre (`SweepClosesAfterTheGrace`, `SweepClosesMaxDurationWithoutGrace`,
  `PausedOperatorIsClosedToo`, `TaskInProgressKeepsItsClaimAfterTheClose`, `CloseReleasesThePendingOffer`, `ExtensionBetweenListAndLockWins`,
  `TwoSweepsCloseOnce`, `SwitchOffLeavesShiftsOpen`, `CloseReachesTheMemberAndTheBoard`); extensión (`ExtendMovesTheCloseAndRecordsWhoWhenHowMuch`,
  `DoubleTapExtendsOnce`, `ExtendAfterTheCloseIs422`); supervisor (`BoardShowsTheShiftFlags`, `DayListGroupsByTheDayTheShiftStarted`). El barrido se
  llama con `RunOnceAsync(now)` y reloj falso, nunca esperando la red.
- **Arquitectura:** `WmsLayerTests` sin referencias nuevas (`Shifts` es un área del dominio que no depende de `Tasks`; si `DomainAreasOnlyDependDownwards`
  pide declararla, se declara). `MultiReplicaInventory` cambia sólo el texto de `OperatorSignalSweeper`. `WmsUserReferenceProbe` suma las dos
  columnas `member_id`.

### 8.2 Rebanadas verticales (cada una desplegable sola, en orden)

| # | Rebanada | Tamaño | Destraba |
|---|---|---|---|
| S1 | Horario: `AddWarehouseShiftSchedules`, `ShiftScheduleCalculator`, `GET`/`PUT /warehouses/{id}/shifts`, `PUT /settings/shifts` y los dos campos de `GET /settings`, `GET /warehouses/{id}/shifts/current`. Sin efecto en el operario. | M (~2 días) | Frontend: configuración de turnos, tolerancia y duración máxima. Android 5/5: el aviso «Estás fuera del horario de turnos». |
| S2 | Turno del operario y cierre: `AddOperatorShifts` (con la migración de datos), abrir y cerrar en el `PUT`, `ShiftCloseSweep` en el barrido, `OperatorOfferRelease` compartido, `shift` extendido en `/me/availability` (sin extensión todavía), `shift` en el tablero, interruptor `Wms:Shifts:AutoCloseEnabled` apagado. | L (~3 días) | Android 5/5: llevar a «Fuera de turno» al cierre y la alarma de `warnAt`. Frontend: marca de fuera de horario en el tablero. |
| S3 | Extensiones: `AddOperatorShiftExtensions`, `POST /me/shift/extensions`, `extensions` en el tablero y `GET /warehouses/{id}/operator-shifts`. | M (~1,5 días) | Android 5/5: «Seguir trabajando». Frontend: extensiones visibles. Después: prender el interruptor. |

Cada rebanada: RED con evidencia → GREEN, commit propio, y en el mismo merge sus reglas a `.claude/rules/wms.md` (el turno abierto único, el
cierre bajo `task-member`, la tolerancia leída por nombre de columna, el motivo en `end_reason` y no en `PauseReason`).

## 9. Riesgos y cambios de arquitectura

**Riesgos**
- **Zona y horario de verano:** Colombia no tiene, pero una bodega en `America/Santiago` o en EE. UU. sí. Todo pasa por `TimeZoneInfo` con las
  reglas de `TenantCalendar` (hueco → primer instante válido; ambigua → primera); las pruebas usan zonas reales con fechas de cambio. El contenedor
  necesita la base de zonas del sistema: la misma de la que ya depende `Tenant.TimeZone`.
- **Relojes en pruebas:** el cálculo es puro (recibe `now`), el barrido recibe `now` en `RunOnceAsync` y los handlers leen `IClock`. Ninguna prueba
  espera la red de 15 s.
- **Cambiar el horario o la zona con turnos abiertos:** no los mueve (D-5); sólo la tolerancia afecta a los abiertos, a propósito.
- **Varias réplicas:** el cierre se serializa por el candado del operario y revalida; no usa presencia. Lo que sí sigue exigiendo
  `Valkey:Areas:Presence` es «Sin señal», que no cambia.
- **Muchas bodegas:** el barrido no recorre horarios ni bodegas; mira turnos abiertos vencidos por índice parcial. El costo crece con los turnos
  que vencen, no con las bodegas.
- **App vieja:** sin el interruptor, un cierre automático la dejaría mostrando «Disponible». Por eso nace apagado.
- **Retraso del cierre:** hasta la red de 15 s después de `closesAt`; aceptable frente a una tolerancia de 30 min.
- **Datos viejos:** operarios en turno al desplegar S2 reciben un turno `MaxDuration` desde su `shift_started_at`; si ya pasó el máximo, el primer
  barrido con el interruptor prendido los cierra (con `MaxDuration`), que es lo correcto.

**Cambios de arquitectura que piden autorización del owner** (`CLAUDE.md`): (1) edición del texto de `OperatorSignalSweeper` en
`MultiReplicaInventory.cs` por el segundo paso; (2) el contrato HTTP de §7 (rutas nuevas, campos nuevos y dos códigos); (3) tablas nuevas y dos
columnas de `wms.settings`; (4) la corrección del §4.6 del spec de disponibilidad (motivo en el turno, no en `PauseReason`). Ninguna referencia de
proyecto nueva entre módulos: la zona del tenant se lee por `Modules.Tenancy.Application`, que Wms ya referencia.

## 10. Decisiones pendientes del owner (con recomendación)

Las seis de la tarjeta están decididas. Quedan detalles que esas decisiones no cubren:

1. **D-1 Cuánto extiende «Seguir trabajando».** *Recomiendo 60 min fijos por toque, sin tope:* un toque = una hora es fácil de leer para el
   supervisor y de explicar al operario; quien sigue, vuelve a ver el aviso. Alternativas: 30 min, o que la app ofrezca 30/60/120 (el cuerpo
   llevaría `minutes`).
2. **D-2 Turnos que se solapan en una bodega.** *Recomiendo prohibirlos en v1* (422 con el campo): con solapes, «el turno vigente» al pulsar
   tendría dos respuestas y la decisión 1 no dice cuál gana. Si la operación los necesita (un turno intermedio 10:00–18:00), la regla sería «el
   que empezó más tarde».
3. **D-3 Inicio anticipado.** Alguien que pulsa a las 05:45 para el turno de las 06:00 está, al pie de la letra, fuera de horario y cerraría por
   duración máxima (15:45). *Recomiendo* que dentro de la tolerancia antes del inicio (30 min por defecto) cuente como ese turno, sin marca.
4. **D-4 Aviso a los 15 min antes del cierre real** (`closesAt − 15`, es decir 15 min después del fin nominal con tolerancia de 30). Lo leo así
   por «antes del cierre» de la decisión 4. *Recomiendo esto;* la alternativa es avisar 15 min antes del fin nominal, con un aviso que diría
   «termina en 15 min» cuando en realidad cierra en 45.
5. **D-5 Editar el horario con gente en turno.** *Recomiendo* que el turno abierto conserve el fin con que se abrió y el cambio rija desde el
   siguiente inicio: mover el cierre de quien ya está trabajando por una edición de la consola sorprende y no se puede avisar con 15 min.
6. **D-6 Permisos sin cambios:** consola de turnos y lista de turnos del día con `wms.task.manage`; el operario con `wms.document.read`. *Recomiendo
   reutilizar* (mismo criterio que D-2 del spec de disponibilidad); la alternativa es `wms.warehouse.manage` para el horario, como
   `/settings/receiving`, si quien arma los turnos no es quien supervisa.
7. **D-7 Aprobar los cambios de arquitectura de §9** e interruptor `Wms:Shifts:AutoCloseEnabled` apagado hasta desplegar Android 5/5.
   *Recomiendo aprobarlos.*

## 11. Entregables fuera de este repo

Al mergear cada rebanada se comenta el contrato final en Android 5/5 (`J43wnuqz`) y en el frontend (`SdxObgwA`); no se escribe en esos repos. Para
Android: leer `shift.warnAt`/`closesAt`/`endReason` de `GET /me/availability`, alarma local a `warnAt` con una relectura antes de avisar,
`POST /me/shift/extensions` con el `endsAt` mostrado, y `GET /warehouses/{id}/shifts/current` en la pantalla de inicio. Para el frontend:
`GET`/`PUT /warehouses/{id}/shifts`, `PUT /settings/shifts`, `shift` en el tablero y `GET /warehouses/{id}/operator-shifts`. La tarjeta de «Mi
día» (`ub6gvlJB`) puede cortar por `operator_shifts.business_day`.
