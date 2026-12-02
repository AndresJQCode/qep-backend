# WMS: productividad propia del operario («Mi día») — diseño (backend)

Fecha: 2026-12-02. Estado: **borrador, espera aprobación del owner** (agrega un contrato HTTP y un índice; §6, §7 y §11).
Repo: `qep-backend`, rama `feature/wms-mi-dia` (desde `develop` `a21ca6989`). Tarjeta: <https://trello.com/c/ub6gvlJB> (`[backend]`).
Cliente que espera el contrato: Android <https://trello.com/c/JznrJK9Q> («[android] WMS: pantalla «Mi día»»), que ya tiene la pantalla con
datos falsos en `develop` (`16bb4da`) y su modelo provisional en `qep-android/docs/superpowers/specs/2026-11-30-wms-disponibilidad-ui-design.md`
§4.4 y §9 (leído en `develop` `d9bbb27`).
Vecinos: [`2026-11-30-wms-disponibilidad-del-operario-design.md`](2026-11-30-wms-disponibilidad-del-operario-design.md) (historial de
disponibilidad, D-7 y D-10) y [`2026-12-01-wms-turnos-por-bodega-design.md`](2026-12-01-wms-turnos-por-bodega-design.md) (turno del
operario y `business_day`, decisión 3).

**Mockup:** el artifact privado `RWEnbY9y7UjqasJY2L7XCF` **no se pudo leer** desde esta sesión (la lectura responde «artifact not found»
para esta cuenta). Ningún campo de este spec sale del mockup: salen de la tarjeta, del código y de lo que el spec de Android ya transcribió
de él (§4.4 y §6.9 de ese spec: tres cifras con su promedio, lista «Terminadas hoy» con «8 líneas · terminó 10:32» y la duración, nota fija).

## 1. Pedido del owner

### 1.1 Pedido literal (descripción de la tarjeta)

> ## Qué y por qué
> La app Android tendrá la pantalla «Mi día», donde el operario ve su propia productividad. Hoy no existe ningún endpoint de productividad: no aparece `productivity` en `src/`.
> Mockup (privado): https://claude.ai/artifact/RWEnbY9y7UjqasJY2L7XCF. Tablero «Bodega: Mi día».
> ## Datos que ya hay
> - `WarehouseTask`: `CreatedAt`, `CompletedAt`, `LastActivityAt`.
> - `WarehouseTaskEvent`: `OccurredAt`.
> ## Contrato propuesto (el backend lo confirma o lo ajusta)
> `GET /api/v1/tenants/{tenantId}/wms/warehouses/{warehouseId}/me/productivity?period=today|week`
> Responde, sólo del miembro autenticado:
> - `tasksCompleted`;
> - `linesPerHour`;
> - `avgTaskMinutes`;
> - `warehouseAverage`, con los mismos tres campos para la bodega;
> - `completed[]`, con id, tipo, código, hora de cierre y duración.
> ## Reglas
> - Las esperas entre tareas no cuentan. Cuando exista la disponibilidad (https://trello.com/c/Sef5oi3J), el tiempo en pausa y fuera de turno se descuenta.
> - Sólo la persona ve sus números. El promedio de la bodega no expone a nadie en particular; considerar la Ley 1581.
> - «Hoy» y «Semana» se calculan en la zona horaria de la empresa.
> ## Decisiones pendientes del owner
> Ninguna nueva: la pantalla se aprobó con el mockup. Si mostrar el promedio de la bodega genera dudas legales, va a «Bloqueadas».
> ## Para el cliente
> Comentar el contrato final en la tarjeta [android] Mi día.
> TDD. Spec y plan antes de implementar.

### 1.2 Lo que ya pidió el cliente

Comentario del owner en la tarjeta Android (2026-12-01): «Al contrato propuesto ahí le faltan tres campos que la pantalla usa: `lineCount` por
tarea, y `from`/`to` para el subtítulo de la fecha (spec §9)». El spec de Android §9.5 pide además confirmar las unidades (`linesPerHour`
entero o decimal, `avgTaskMinutes`, duración en segundos).

### 1.3 Decisiones del owner que ya rigen (no se reabren)

| Fecha | Decisión | Fuente |
|---|---|---|
| 2026-11-30 | El turno **pertenece al día en que empieza** («Mi día» y reportes). | Spec de turnos §1.2, decisión 3 |
| 2026-11-30 | El tiempo en pausa y fuera de turno queda registrado para descontarlo de la productividad; el endpoint es otra tarjeta (ésta). | Spec de disponibilidad §1.1 punto 6 |
| 2026-11-30 | La pantalla se aprobó con el mockup. | Tarjeta, «Decisiones pendientes» |

## 2. Alcance y no-alcance

**Entra:** una lectura del operario sobre sí mismo en una bodega, para «Hoy» y «Semana», con el promedio de la bodega y la lista de lo
terminado; un índice para que esa lectura no recorra todas las tareas cerradas.

**No entra:** la productividad de otro operario para el supervisor (tablero o reporte), metas u objetivos, exportes, avisos en vivo (la
pantalla lee al abrirse y al cambiar de pestaña), materializar la productividad al cerrar la tarea (ver §5.7), la purga del historial de
disponibilidad (§11, D-9).

## 3. Estado actual (verificado en el código, `develop` `a21ca6989`)

### 3.1 Lo que no existe
- Ningún endpoint, DTO ni consulta de productividad: `productivity` no aparece en `src/` (sólo en comentarios que remiten a esta tarjeta:
  `src/Modules/Wms/Modules.Wms.Application/Shifts/OperatorShiftsOfDay.cs:60`, `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/ShiftModel.cs:107`).

### 3.2 Tareas y su historia
- `WarehouseTask` (`src/Modules/Wms/Modules.Wms.Domain/Tasks/WarehouseTask.cs`): `WarehouseId` (:28), `Number` (:33), `Type` (:35),
  `Status` (:37), `ClaimedByMemberId` (:58), `LastActivityAt` (:71), `CreatedAt` (:75), `CompletedAt` (:77).
- **El cierre borra al reclamante:** `MarkDone` (:1370-1378) fija `CompletedAt = now` y llama `ClearClaim()` (:1407-1413). En la tarea
  cerrada no queda quién la tenía: **quién la cerró sólo está en el hecho `Completed`** (`member_id`).
- `CloseIfFinished(by, now, recordedAt)` (:1354-1367) cierra `Done` si no quedan líneas abiertas ni mercancía en la mano y alguna línea es
  `Done` o `Short`. Lo llaman:
  - las acciones del operario con `by = memberId` y `now = scannedAt` (la hora del escaneo, del celular): confirmar (:914), faltante (:996),
    entregar (:1100), contar (:1253);
  - el supervisor con `by` = su membresía: `CancelLine` (:722) y `Cancel` de una tarea con algo hecho, que cierra `Done` con `Completed`
    firmado por el supervisor (:668-701, V-6);
  - el sistema con `Guid.Empty` (que `Record` guarda como `null`, :1488): `StopTaking` (:1147).
- `CompletedAt` de una tarea cerrada por el operario es **`scannedAt`** (la hora del escaneo, validada contra la ventana del ledger,
  :1297-1314), no la hora del servidor; el hecho `Completed` lleva `occurred_at = scannedAt` y `recorded_at = now` (:1377).
- `WarehouseTaskEvent` (`src/Modules/Wms/Modules.Wms.Domain/Tasks/WarehouseTaskEvent.cs`): `Kind`, `MemberId` (`null` = sistema, :19),
  `LineId`, `Quantity`, `Detail`, `OccurredAt` (hora del hecho, :29), `RecordedAt` (hora del servidor, :33). La historia se ordena por
  `recorded_at`, luego tipo e id (`.claude/rules/wms.md`, «La historia de una tarea se ordena por `recorded_at`»).
- `TaskEventKind` (`src/Modules/Wms/Modules.Wms.Domain/Tasks/TaskEventKind.cs:4-33`): `Created, Published, Held, Assigned, Unassigned,
  Claimed, Unclaimed, LeaseExpired, LeaseResumed, PriorityChanged, LineConfirmed, LineShort, LineCancelled, Completed, Cancelled, Blocked,
  Unblocked, LineTaken, NeedsRecovery`. **No hay** `LineCounted`: contar y entregar graban `LineConfirmed` con `detail = "count"`
  (:1244-1252) y `detail = "deliver"` (:1088-1097).
- Qué abre y qué cierra el reclamo de una persona:
  - abre: `Claim` → `Claimed(member)` (:728-754); `RenewClaim` también graba `Claimed` (:823); la acción tardía reanudable graba
    `LeaseResumed(member)` (`ApplyLease`, :1317-1328);
  - cierra: `Unclaim` → `Unclaimed(member)` (:827-839); `ExpireLease` → `LeaseExpired` o `NeedsRecovery` del sistema (:844-858);
    `Assign` sobre una tarea en curso borra el reclamo (:518-550); `Hold` (:500-514); el cierre `Completed`/`Cancelled`.
- Columnas de líneas: `quantity_planned`, `quantity_confirmed`, `quantity_taken`, `quantity_counted`, `line_status`
  (`src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WarehouseTaskModel.cs:168-175`). `TaskLineStatus`: `Open, Done, Short, Cancelled`.
- Índices de `wms.tasks` (`WarehouseTaskModel.cs:82-104`): ninguno sirve para «las tareas cerradas de una bodega entre dos fechas»
  (`IX_tasks_board` es `(tenant_id, warehouse_id, status, type)` y `Done` crece sin tope). `wms.task_events` tiene `IX_task_events_task
  (task_id, occurred_at)` y el parcial `IX_task_events_member_completed (tenant_id, member_id, recorded_at) WHERE kind = 'Completed'`
  (:255-259).
- Precedente que cuenta cierres: `OperatorAvailabilityRepository.CountCompletedTasksAsync`
  (`src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/OperatorAvailabilityRepository.cs:123-130`) cuenta `Completed` por `member_id` y
  `recorded_at`, **sin mirar bodega ni si la persona trabajó la tarea**: un supervisor que cancela la última línea se la cuenta. Es el
  resumen del turno (D-7), no la productividad (`ShiftSummary.cs:10`, «No es la productividad (otra tarjeta)»).

### 3.3 Disponibilidad del operario (la tarjeta `Sef5oi3J` ya existe)
- Estados guardados `Available, Paused, OffShift` (`src/Modules/Wms/Modules.Wms.Domain/Availability/OperatorAvailabilityState.cs:8-13`).
  `NoSignal` es derivado y **nunca se escribe** (:33-37; `.claude/rules/wms.md`, «`NoSignal` es derivado»).
- **Hay historial con hora:** `wms.operator_availability_events`, una fila por cambio efectivo (`OperatorAvailability.cs:180-220`:
  `MemberId`, `State`, `PauseReason`, `WarehouseId`, `Source`, `OccurredAt` del servidor), con índice
  `IX_operator_availability_events_member (tenant_id, member_id, occurred_at)` (migración `20261201121908_AddOperatorAvailability.cs:68`).
  El spec de disponibilidad lo dejó para esto (§4.3, «Es lo que la productividad leerá para descontar pausas y fuera de turno»).
- **Las transiciones de señal no van al historial** (`.claude/rules/wms.md`: «las transiciones de señal (R3) **no** van ahí»): no se puede
  saber después cuánto tiempo estuvo alguien sin señal.
- Precedente de descuento: `ShiftSummary.Compute` (`Availability/ShiftSummary.cs:14-45`) suma los tramos que empiezan en un cambio a
  `Paused` y terminan en el siguiente cambio.
- Sin fila de disponibilidad (app vieja) se trata como trabajando (`.claude/rules/wms.md`, barrido de reclamos: «sin fila de disponibilidad
  cuenta como trabajando»).

### 3.4 Turnos y zona horaria
- `OperatorShift` (`src/Modules/Wms/Modules.Wms.Domain/Shifts/OperatorShift.cs:32-70`): `MemberId`, `WarehouseId` (donde inició),
  `BusinessDay` (:49, «el día local en que empieza la ocurrencia»), `StartedAt`, `EndsAt`, `EndedAt`. A lo sumo uno abierto por membresía
  (`IX_operator_shifts_open`, `ShiftModel.cs:104`); índice `IX_operator_shifts_day (tenant_id, warehouse_id, business_day)` (:108).
- Zona efectiva de una bodega: `ShiftZones.EffectiveAsync` (`src/Modules/Wms/Modules.Wms.Application/Shifts/WarehouseShiftSchedules.cs:63-70`):
  la del horario de la bodega o, si es nula, la del tenant (`ITenantClock`). `ListOperatorShiftsHandler` corta el «hoy» con ella
  (`OperatorShiftsOfDay.cs:82-86`).
- `TenantCalendar.StartOfDayUtc` (`src/Modules/Tenancy/Modules.Tenancy.Application/TenantCalendar.cs:34`) resuelve el hueco y la hora
  ambigua del cambio de hora; `EndOfDayExclusiveUtc` (:57).
- Duración máxima del turno: `WmsSettings.MaxMaxShiftMinutes = 960` (`Domain/Inbound/WmsSettings.cs:65`), más extensiones sin tope.

### 3.5 Permisos y forma de las rutas del operario
- Rutas del operario con la política `wms.document.read` y, en el handler, al menos un permiso de tipo de tarea: `GET /tasks/mine`
  (`src/Modules/Wms/Modules.Wms.Application/Tasks/GetMyTasks.cs:22-29`), `PUT /me/availability` (`Availability/MyAvailability.cs:223-228`).
- `WmsAuthorization.EnsureAsync` (`Modules.Wms.Application/WmsSupport.cs:17-33`): tenant del contexto y permiso; si no,
  `authorization.denied` (403). Después, módulo encendido (`TenantModuleGuard.EnsureEnabledAsync`); si no, `tenancy.module_not_enabled`
  (403). `WmsWarehouseFilter.EnsureOwnedAsync` (:64-73): bodega ajena o inexistente = 403. `WmsCaller.RequireAsync`
  (:57-58): sin membresía activa = 403.
- Permisos de tipo: `TaskTypePermissions.For` (`Tasks/TaskTypePermissions.cs:10-16`): `Move/Putaway/Replenish` → `wms.putaway.perform`,
  `Count` → `wms.count.perform`, `Pick` → `wms.pick.perform`.
- Prefijo del grupo: `/api/v1/tenants/{tenantId:guid}/wms` (`Modules.Wms.Api/WmsEndpoints.cs:16`).

## 4. Definiciones

Cada definición dice de dónde sale y qué pasa en los bordes. Las que son de producto y no están decididas van con su número de §11.

### 4.1 Tarea terminada **por el operario** (D-1, D-2)

Una tarea cuenta para la persona `M` si:
1. está `Done`, es de la bodega pedida y de un tipo que este build conoce (`KnownTaskValues.Types`, mismo filtro que el barrido);
2. su hecho `Completed` lo firmó `M` (`member_id = M`);
3. y `M` tiene **al menos un hecho de trabajo de línea** en esa tarea: `LineConfirmed`, `LineTaken` o `LineShort` con `member_id = M`.

La regla 3 es la que separa «la terminé» de «la cerré»: el `Completed` que firma el supervisor al cancelar la última línea o la tarea con
algo hecho (§3.2) no se lo acredita a él, y tampoco al operario que la trabajó (no la terminó: se la cancelaron). Uno del sistema
(`StopTaking`) no tiene firma y no cuenta para nadie. **Propuesta, D-1.**

Una tarea `Done` con líneas `Short` **sí cuenta** (el operario terminó lo que había; el faltante es una novedad, no un trabajo sin hacer).
**Propuesta, D-2.**

### 4.2 Líneas de una tarea (`lineCount`) y `linesPerHour`

`lineCount` = líneas de la tarea en `Done` o `Short` (las `Cancelled` no se trabajaron). Una línea de `Pick` cuenta **una vez** aunque tenga
toma y entrega; una línea de `Count` contada cuenta una vez; una línea `Short` con cero encontrado cuenta (el operario fue al bin).

`linesPerHour` de un conjunto de tareas = `Σ lineCount / (Σ duración en horas)`, redondeado a entero (§4.7). Con duración total cero, `0`.

Límite conocido, aceptado: si a mitad de la tarea el supervisor la reasignó, `lineCount` incluye las líneas que hizo el anterior y la
duración (§4.3) sólo los tramos del que la terminó, así que su `linesPerHour` sube un poco. Contar por hecho de línea propio lo evitaría a
costa de que «8 líneas» de la lista no coincida con la tarea; no vale la complejidad para un caso de recuperación.

### 4.3 Duración de una tarea

La duración de una tarea acreditada a `M` es **la suma de los tramos en que `M` la tuvo reclamada, menos lo que de esos tramos cayó en pausa
o fuera de turno de `M`**.

**Tramos.** Se recorre la historia de la tarea en el orden del repo (`recorded_at`, tipo, id):
- un tramo **empieza** en `Claimed` o `LeaseResumed` con `member_id = M` (si ya había uno abierto, un `Claimed` de `RenewClaim` no lo
  reinicia);
- un tramo **termina** en el primer hecho que le quita la tarea: `Unclaimed`, `LeaseExpired`, `NeedsRecovery`, `Assigned` (reasignar en
  curso borra el reclamo, :518-550), `Unassigned`, `Held`, `Claimed` de otra persona, `Completed` o `Cancelled`.
- Las horas son `occurred_at` (para las acciones del operario, la del escaneo; para las del servidor, la del servidor). Un tramo con fin
  anterior a su inicio (reloj del celular atrasado dentro de la tolerancia del ledger) vale cero, nunca negativo.
- Como el orden es el de `recorded_at` y las horas las de `occurred_at`, dos tramos pueden **solaparse** (un `LeaseResumed` con la hora
  del celular anterior al `LeaseExpired` del servidor: `[10:00, 10:15]` y `[10:05, 10:08]`). Los tramos se **unen** antes de sumar y de
  descontar pausas, así que ese caso vale 15 min y no 18, y una pausa que cae en los dos se resta una vez.

Así **las esperas entre tareas no cuentan** por construcción: sólo se mide mientras la tarea estaba reclamada. El tiempo entre un
`LeaseExpired` y el `LeaseResumed` tardío tampoco cuenta.

**Descuento de pausas y fuera de turno.** Del historial de disponibilidad de `M` se arman los intervalos en `Paused` u `OffShift` (cada
cambio a uno de esos estados hasta el cambio siguiente); el estado al inicio de la ventana es el del último cambio anterior a ella. A cada
tramo se le resta su intersección con esos intervalos. Pausar o salir de turno no suelta la tarea (`.claude/rules/wms.md`, «Pausar o
salir **no suelta**»), así que el caso es real: alguien pausa con la tarea en la mano y la retoma después del almuerzo.

Sin historial (app vieja, sin fila): no se descuenta nada, como el barrido trata a quien no tiene fila.

**Sin señal no se descuenta** (§3.3: no hay historial de señal). En la práctica lo acota el reclamo: sin conexión al hub el plazo corre y el
barrido graba `LeaseExpired`, que cierra el tramo. **Propuesta, D-5.**

### 4.4 «Hoy» (D-3)

«Hoy» es **un día de negocio** `D`, y una tarea pertenece a `D` según cuándo se completó (`tasks.completed_at`):
- si `completed_at` cae dentro de un turno de `M` (`started_at <= completed_at <= coalesce(ended_at, now)`), pertenece al `business_day`
  de ese turno (decisión 3: la Noche 22:00–06:00 del martes es del martes, también lo hecho el miércoles a la 01:30);
- si no cae en ningún turno (app vieja, turnos sin abrir), pertenece a la fecha local de `completed_at` en la zona efectiva de la bodega
  pedida (§4.6).

Qué día es «Hoy» al pedirlo:
- si `M` tiene un turno abierto, su `business_day`;
- si no, y su último turno **terminó hoy** (fecha local de `ended_at` = hoy local), el `business_day` de ese turno: «Ver mi día» desde
  «Fuera de turno», a las 06:10 después de la Noche, muestra la Noche que acaba de terminar y no un miércoles vacío;
- si no, la fecha local de ahora en la zona efectiva de la bodega.

**Propuesta, D-3.** La regla del segundo punto no depende de un número de horas inventado.

### 4.5 «Semana» (D-4)

De **lunes a «Hoy»**, ambos incluidos: `from` = el lunes de la semana de «Hoy», `to` = «Hoy». El lunes se ve sólo «Hoy» como Semana.
**Propuesta, D-4** (la alternativa son los últimos 7 días; el subtítulo de Android funciona con las dos porque `from` y `to` los manda el
backend).

### 4.6 Zona horaria (D-8)

La **zona efectiva de la bodega pedida** (`ShiftZones.EffectiveAsync`): la del tenant salvo que el horario de la bodega fije otra. Es la
misma con la que se calculó el `business_day` de los turnos y con la que el supervisor ve su lista del día; usar la del tenant a secas
haría que una bodega en otra zona tuviera «Mi día» y turnos cortados distinto. La tarjeta dice «la zona horaria de la empresa»: coincide
mientras la bodega no tenga zona propia. **Propuesta, D-8.**

### 4.7 Cifras y unidades (D-7)

| Cifra | Cálculo | Tipo |
|---|---|---|
| `tasksCompleted` | tareas acreditadas a `M` (§4.1) en `[from, to]` | `int` |
| `linesPerHour` | `Σ lineCount / Σ duración(h)`, `0` si la duración es cero | `int`, redondeo `MidpointRounding.AwayFromZero` |
| `avgTaskMinutes` | `Σ duración(min) / tasksCompleted`, `0` sin tareas | `int`, mismo redondeo |
| `durationSeconds` (por tarea) | §4.3 | `long` |

Enteros porque la pantalla dibuja enteros («42», «11 min») y el celular no calcula (spec de Android §4.4: «el backend redondea»). La
duración por tarea va en segundos para que la app la formatee («9 min», «1 h 5 min») sin perder precisión. **Propuesta, D-7.**

### 4.8 Promedio de la bodega (D-6, Ley 1581)

- **Población:** las membresías con al menos una tarea acreditada (§4.1, misma regla) en esa bodega y en `[from, to]`, **incluido `M`**.
  Cada una con su propio «día de negocio» por sus turnos (§4.4). Quien no terminó nada en el período no entra (no baja el promedio por
  estar de vacaciones).
- **Cifras:** `tasksCompleted` = total de tareas / número de personas; `linesPerHour` = total de líneas / total de horas; `avgTaskMinutes` =
  total de minutos / total de tareas. Las tasas son agregadas (no el promedio de los promedios), así que una persona con una sola tarea
  rarísima no mueve la cifra.
- **Mínimo de 3 personas además de `M`** (4 con `M`). Con menos, `warehouseAverage` es `null`. Con 2 (`M` y otra), `M` despejaría las
  cifras exactas de la otra restando las suyas: eso sí individualiza a alguien (dato personal según la Ley 1581 de 2012, art. 3). Se cuentan
  las personas distintas de `M` con tareas acreditadas; si `M` no terminó nada, la población son esas otras y el mínimo sigue siendo 3.
- **Cifras gruesas.** Las tres cifras del promedio se redondean al múltiplo de 5 más cercano (`MidpointRounding.AwayFromZero`, sobre el valor
  sin redondear: 12,5 → 15), para que comparar dos consultas seguidas (antes y después de que alguien cierre una tarea) no aísle a nadie.
  Las cifras propias (`mine`) no se redondean a 5.
- **Decisión del owner, D-6 (2026-12-02, Ley 1581).**
- Ninguna parte de la respuesta lleva ids, nombres ni cifras de otra persona; tampoco el tamaño de la población.

Lectura legal (no es asesoría jurídica): el promedio agregado, con al menos 3 personas además de quien consulta y en cifras gruesas, no
permite asociar las cifras a una persona determinada. Que la empresa trate la productividad de sus empleados (finalidad, aviso de
privacidad) es responsabilidad del tenant como responsable del tratamiento, y no cambia con esta pantalla, que sólo le muestra a cada uno
lo suyo.

### 4.9 Otra bodega

Las cifras propias y el promedio miran **sólo las tareas de la bodega de la ruta** (`tasks.warehouse_id`). Lo que `M` terminó en otra
bodega no aparece aquí; aparece si pide «Mi día» con esa bodega. Los turnos y las pausas son de la persona en la empresa (§3.3, §3.4), así
que se usan igual aunque el turno haya empezado en otra bodega: deciden el día y el descuento, no la bodega.

### 4.10 Lista `completed`

Las tareas acreditadas a `M` en el período, **la más reciente primero** (`completed_at` descendente, luego `id`), **hasta 100**.
`tasksCompleted` siempre es el total, y `completedTruncated = true` dice que la lista se cortó (un total que no cierra se explica con un
campo, `CLAUDE.md`). 100 cubre de sobra un día; en una semana muy cargada la pantalla muestra las 100 últimas.

## 5. Diseño

### 5.1 Capas
- **Api** (`Modules.Wms.Api/ProductivityEndpoints.cs`, nuevo, mapeado desde `WmsEndpoints`): la ruta, la política `wms.document.read`.
- **Application** (`Modules.Wms.Application/Productivity/`, nuevo):
  - `GetMyProductivityQuery(Guid TenantId, Guid WarehouseId, string? Period)`, su validador y su handler;
  - `ProductivityCalculator`, **puro** (sin reloj ni base): recibe los hechos de las tareas, los cambios de disponibilidad y los turnos ya
    leídos, y devuelve las cifras, la lista y el promedio. Va en Application y no en Domain para no tocar `DomainAreasOnlyDependDownwards`
    (necesita a la vez `TaskEventKind`, de `Tasks`, y `OperatorAvailabilityState`, de `Availability`, y `Availability` no puede conocer
    ninguna otra área: `tests/ArchitectureTests/ArchitectureTests/WmsLayerTests.cs:118-142`);
  - `IProductivityReadQueries`, el puerto de lectura.
- **Infrastructure** (`Persistence/ProductivityReadQueries.cs`, nuevo): las consultas, sin rastreo, sobre `WmsDbContext`. Todo dentro del
  esquema `wms`: no lee tablas de otro módulo ni pasa por Bootstrapper.

### 5.2 Handler, en orden
1. `WmsAuthorization.EnsureAsync(..., WmsPermissions.DocumentRead, warehouseId)` → 403 `authorization.denied` si el tenant no es el del
   contexto o falta el permiso; 403 `tenancy.module_not_enabled` si el módulo está apagado.
2. `WmsWarehouseFilter.EnsureOwnedAsync` → 403 si la bodega no es del tenant (nunca 404).
3. Validador de `period` → 422 `validation.failed` con `errors["period"]`.
4. `TaskTypePermissions.AllowedFor(ctx).Count == 0` → 403 (como `GET /tasks/mine`: quien no ejecuta tareas no tiene «Mi día»).
5. `WmsCaller.RequireAsync` → 403 sin membresía activa.
6. Zona efectiva (`ShiftZones.EffectiveAsync`), «Hoy» (§4.4, con `IOperatorShiftRepository.FindLatestAsync`), `from`/`to` (§4.5).
7. Lecturas (§5.3) y `ProductivityCalculator`.

El handler **no filtra por los permisos de tipo actuales**: lo que la persona terminó es suyo aunque hoy ya no tenga el permiso de ese tipo.

### 5.3 Lecturas

La ventana de completados: `[StartOfDayUtc(from), EndOfDayExclusiveUtc(to) + 24 h)`. El límite de abajo es exacto (un turno que empieza
antes de `from` es de un día anterior); el de arriba cubre los turnos de `to` que terminan al día siguiente (máximo 960 min más
extensiones). Un turno de `to` extendido más de 24 h pierde lo terminado después: es un caso absurdo y queda escrito como límite.

1. **Tareas cerradas de la bodega en la ventana:** `wms.tasks` con `status = 'Done'`, `warehouse_id`, `completed_at` en la ventana, tipo
   conocido; con su `Completed` (firma), sus hechos de reclamo y de línea (por `task_id`, `IX_task_events_task`) y sus líneas `Done`/`Short`
   contadas. Sirve el índice nuevo `IX_tasks_completed` (§7).
2. **Turnos** de las membresías firmantes con `business_day` en `[from − 1, to]` (los que pueden contener un completado de la ventana; el
   de `from − 1` hace falta para **excluir** lo que le pertenece).
3. **Disponibilidad** de esas membresías: los cambios con `occurred_at` entre el primer inicio de tramo y el último fin, más el último cambio
   anterior a ese inicio por membresía (`IX_operator_availability_events_member`). Filtra por `KnownAvailabilityValues`, como
   `ListChangesAsync`.

El volumen es el de una bodega en una semana (las tareas cerradas y sus hechos); no hay escritura ni candados. Si el plan de ejecución de
la consulta 2 lo pide, su índice va en una migración aparte.

### 5.4 Cálculo
`ProductivityCalculator.Compute(memberId, from, to, zone, now, tasks, shifts, availability)`:
1. Por tarea: firma y trabajo de línea propio (§4.1) → a quién se acredita (o a nadie).
2. Por tarea acreditada: día de negocio (§4.4) → fuera de `[from, to]`, se descarta.
3. Por tarea acreditada en el período: tramos del acreditado (§4.3), descuento, `lineCount`.
4. Cifras de `M`, lista de `M` (§4.10) y promedio (§4.8, con el mínimo).

### 5.5 Concurrencia y despliegue
- Sólo lectura, `AsNoTracking`, sin transacción explícita. No sale nada en vivo ni hay outbox.
- `KnownTaskValues` y `KnownAvailabilityValues` saltan filas de un pod más nuevo (tipo de tarea o estado nuevo), igual que el tablero.
- Los hechos se leen por la entidad mapeada (no por nombre de columna en SQL a mano), así que renombrar un `TaskEventKind` rompe la
  compilación de la lista de tipos de §4.3 y no la deja muda. Si la implementación usa SQL a mano para la consulta 1, la regla de
  `.claude/rules/wms.md` (nombres de `TaskEventKind` repetidos en SQL) entra con una prueba que lo amarre.

### 5.6 Lo que no cambia
`GET /me/availability` y su resumen del turno (D-7) siguen contando como hoy (`CountCompletedTasksAsync`). «Terminaste tu turno: 7 tareas»
y «Mi día: 6 tareas» pueden diferir (el primero cuenta cualquier cierre firmado en el turno, de cualquier bodega). Unificarlos es otra
tarjeta si el owner lo pide; no lo cambio aquí para no tocar un contrato ya consumido.

### 5.7 Alternativa descartada: materializar al cerrar
Guardar `(miembro, bodega, completado, día, líneas, segundos)` en la transacción del cierre haría la lectura trivial, pero mete una escritura
en el camino caliente de `OperatorLineRunner`/`TaskClosedNotifier` (orden de candados ya largo), no tiene datos para lo cerrado antes del
despliegue y congela el descuento de pausas al momento del cierre. Se reconsidera si la lectura de la semana se vuelve lenta.

## 6. Contrato

### 6.1 Ruta

`GET /api/v1/tenants/{tenantId:guid}/wms/warehouses/{warehouseId:guid}/me/productivity?period=today|week`

- Política: **`wms.document.read`** (la de las rutas del operario). El handler exige además al menos un permiso de tipo de tarea. **Sin
  permiso nuevo**, así que no hay constante ni política que registrar.
- `period`: `today` o `week`, sin distinguir mayúsculas. **Ausente = `today`.** Cualquier otro valor: 422.

### 6.2 Respuesta 200

```jsonc
{
  "period": "Today",                 // "Today" | "Week", por nombre
  "from": "2026-12-01",              // día de negocio; en Today, from = to
  "to": "2026-12-01",
  "timeZone": "America/Bogota",      // zona con la que se cortaron los días y para mostrar las horas
  "mine": { "tasksCompleted": 7, "linesPerHour": 42, "avgTaskMinutes": 11 },
  "warehouseAverage": { "tasksCompleted": 5, "linesPerHour": 40, "avgTaskMinutes": 10 },  // múltiplos de 5; null sin 3 personas además de quien consulta
  "completed": [
    {
      "taskId": "0193…",
      "number": "T-0041",
      "type": "Putaway",             // WarehouseTaskType por nombre
      "lineCount": 8,
      "completedAt": "2026-12-01T15:32:10Z",
      "durationSeconds": 540
    }
  ],
  "completedTruncated": false
}
```

```csharp
/// Motivos en el DTO (BFF): las cifras van redondeadas porque la pantalla dibuja enteros y no calcula; from/to/timeZone porque el
/// subtítulo muestra el día del negocio (que con turnos de noche no es la fecha del celular); warehouseAverage es null, y no ceros, cuando
/// no hay al menos 3 personas además de quien consulta, y va en múltiplos de 5, para no individualizar a nadie (Ley 1581, D-6);
/// completedTruncated explica por qué la lista puede ser más corta que tasksCompleted.
public sealed record MyProductivityDto(
    string Period,
    DateOnly From,
    DateOnly To,
    string TimeZone,
    ProductivityFiguresDto Mine,
    ProductivityFiguresDto? WarehouseAverage,
    IReadOnlyList<ProductivityTaskDto> Completed,
    bool CompletedTruncated);

public sealed record ProductivityFiguresDto(int TasksCompleted, int LinesPerHour, int AvgTaskMinutes);

public sealed record ProductivityTaskDto(
    Guid TaskId, string Number, string Type, int LineCount, DateTimeOffset CompletedAt, long DurationSeconds);
```

- Ningún campo es nulo salvo `warehouseAverage`. Sin tareas: `mine` en ceros, `completed` vacío, `completedTruncated = false`.
- `completedAt` es `tasks.completed_at` (la hora del cierre; para un cierre del operario, la del escaneo).

### 6.3 Errores

| Status | Código | Cuándo |
|---|---|---|
| 403 | `authorization.denied` | tenant ajeno; sin `wms.document.read`; bodega de otro tenant o inexistente; sin ningún permiso de tipo de tarea; sin membresía activa |
| 403 | `tenancy.module_not_enabled` | módulo WMS apagado para el tenant (`TenantModuleGuard.EnsureEnabledAsync`, desde `WmsAuthorization.EnsureAsync`) |
| 422 | `validation.failed` | `period` distinto de `today`/`week`, con `errors["period"]` = «El período debe ser today o week.» |

Nunca 404 (una bodega ajena respondería «existe en otro tenant»). Un `warehouseId` que no es Guid es 404 de ruta, como en el resto del
módulo.

### 6.4 Desviaciones respecto al contrato propuesto en la tarjeta

| # | Propuesto | Final | Por qué |
|---|---|---|---|
| 1 | `tasksCompleted`, `linesPerHour`, `avgTaskMinutes` en la raíz | dentro de **`mine`** | simetría con `warehouseAverage` (mismo tipo); es el modelo que Android ya escribió (`Productivity.mine`) |
| 2 | — | **`period`, `from`, `to`, `timeZone`** | `from`/`to` los pidió Android; `timeZone` para formatear «terminó 10:32» con la zona del negocio; `period` devuelve lo que se calculó |
| 3 | `completed[]`: id, tipo, código, hora de cierre, duración | `taskId`, `type`, **`number`**, `completedAt`, **`durationSeconds`**, más **`lineCount`** | `number` es el nombre del código en todo el módulo (`TaskSummaryDto.Number`); `lineCount` lo pidió Android; la unidad de la duración queda explícita |
| 4 | `warehouseAverage` siempre | **nullable** (`null` sin 3 personas además de quien consulta) y en múltiplos de 5 | Ley 1581 (§4.8, D-6) |
| 5 | — | **`completedTruncated`** y tope de 100, la más reciente primero | la lista no crece sin tope en la semana |
| 6 | `period=today\|week` obligatorio | sin distinguir mayúsculas; **ausente = `today`**; inválido = 422 | la tarjeta no decía qué hacer sin él |
| 7 | — | 403 también **sin permiso de tipo de tarea** | como las demás rutas del operario |

La ruta y el permiso (`wms.document.read`, ninguno nuevo) quedan como los propuso la tarjeta.

## 7. Migración

**Una, sólo de índice:** `AddTasksCompletedIndex`, con

```sql
CREATE INDEX "IX_tasks_completed" ON wms.tasks (tenant_id, warehouse_id, completed_at) WHERE status = 'Done';
```

declarado en `WarehouseTaskModel` con `HasIndex(..., "IX_tasks_completed").HasFilter("status = 'Done'")` para que el snapshot lo conozca.
Es expand puro: ningún pod viejo se entera, no cambia datos ni restricciones y el `Down` lo quita. Hace falta porque ningún índice actual
acota «las cerradas de una bodega entre dos fechas» (§3.2) y `Done` crece para siempre. Renombrar el estado `Done` compila y deja el índice
sin uso, sin error: el comentario del `HasIndex` lo dice, como el de `IX_task_events_member_completed`.

No hay tablas ni columnas nuevas: el historial de disponibilidad, los turnos y la historia de las tareas ya tienen lo necesario (§3).
Ninguna columna nueva con id de membresía, así que `WmsUserReferenceProbe` no cambia.

## 8. Cambios de arquitectura

**Ninguno.** No se modifica `tests/ArchitectureTests/`, no hay referencias nuevas entre módulos ni adaptadores en Bootstrapper. El
contrato HTTP es **nuevo** y por eso este spec pide aprobación (§11, D-10). `MultiReplicaInventory` no cambia (no hay estado por pod ni
worker).

## 9. Pruebas

TDD: RED antes que GREEN. El RED de compilación no levanta contenedores; la integración corre en GREEN filtrada por nombre.

### 9.1 Unitarias (`tests/Modules/Wms/Modules.Wms.UnitTests/Productivity/ProductivityCalculatorTests.cs`)
- `ATaskClosedByItsOperatorCounts`: `Claimed(M)` 10:00, `LineConfirmed(M)` 10:09, `Completed(M)` 10:09 → 1 tarea, 540 s.
- `TheSupervisorClosingTheLastLineCreditsNobody`: líneas de `M`, `LineCancelled` y `Completed` del supervisor → ni `M` ni el supervisor.
- `ASystemCloseCreditsNobody`: `Completed` sin firma.
- `ADoneTaskWithShortLinesCounts` y `LineCountIsDoneAndShortLines` (una `Cancelled` no suma).
- `APickLineCountsOnce`: `LineTaken` y `LineConfirmed(deliver)` de la misma línea → `lineCount = 1`.
- `WaitsBetweenTasksDoNotCount`: dos tareas con 20 min entre el cierre de una y el reclamo de la otra.
- `ALeaseExpiryEndsTheSegmentAndALateResumeStartsAnother`.
- `NeedsRecoveryEndsTheSegment`, `ReassigningEndsTheSegment`, `AClaimByAnotherEndsTheSegment`, `RenewClaimDoesNotRestartTheSegment`.
- `APauseWithTheTaskInHandIsDiscounted` y `OffShiftWithTheTaskInHandIsDiscounted`; `ThePauseBeforeTheWindowCountsFromItsStart` (estado
  heredado del cambio anterior).
- `WithoutAvailabilityHistoryNothingIsDiscounted`.
- `AScanBeforeTheClaimNeverGivesANegativeSegment`.
- `TheAvailabilityWindowGoesFromTheFirstSegmentStartToTheLastSegmentEnd` y `WithoutSegmentsThereIsNoAvailabilityWindow` (§5.3).
- `OverlappingSegmentsAreCountedOnce`, `APauseOverTwoOverlappingSegmentsIsDiscountedOnce` y
  `APauseSpanningTwoSeparateSegmentsIsDiscountedFromEach`.
- `ANightShiftTaskBelongsToTheShiftDay` y `ATaskOutsideAnyShiftBelongsToItsLocalDate`.
- `TheWarehouseAverageNeedsThreePeopleBesidesMe`: con 3 personas en total, `null`; con 4, el promedio.
  `WithoutTasksOfMyOwnTheAverageStillNeedsThreeOthers`.
- `TheAverageRatesArePooled`, `TheAverageIsRoundedToFivesAwayFromZero` y `RoundingIsAwayFromZero`.
- `TheListIsNewestFirstAndCutAtOneHundred` (`completedTruncated`).
- `WeekRunsFromMonday` y «Hoy» (§4.4): turno abierto, último turno cerrado hoy, sin turno.

### 9.2 Integración (`tests/Modules/Wms/Modules.Wms.IntegrationTests/Productivity/MyProductivityApiTests.cs`)
Contra Postgres con Testcontainers, `MovableClock` registrado como `IClock` (como `OperatorShiftsOfDayApiTests`), zona `America/Bogota`,
tareas reales por la API (reclamar, confirmar, faltante, entregar, contar) y disponibilidad por `PUT /me/availability`.

| Prueba | Qué amarra |
|---|---|
| `TodayCountsTheOperatorsOwnTasks` | flujo completo: dos tareas, cifras, lista, `lineCount`, `durationSeconds`, `from = to`, `timeZone` |
| `ANightShiftCrossingMidnightIsOneDay` | Noche 22:00–06:00: tareas el martes 23:30 y el miércoles 01:30 (hora Bogotá) salen en «Hoy» = martes; a las 06:10, cerrado el turno, «Hoy» sigue siendo martes |
| `WithoutAShiftTheDayIsTheLocalDate` | sin turno, una tarea a las 23:50 y otra a las 00:10 hora Bogotá caen en días distintos |
| `ThePauseIsDiscountedFromTheTaskInHand` | reclama, `Paused` 15 min, vuelve a `Available`, confirma: la duración excluye la pausa |
| `ATaskInAnotherWarehouseDoesNotCount` | la tarea de la bodega B no sale pidiendo la A, y sí pidiendo la B |
| `AnotherOperatorsTasksAreNotMine` | lo de otro operario no sale en `mine` ni en `completed`, y sí en el promedio |
| `TheAverageNeedsThreePeopleBesidesMe` | con 3 personas en total `warehouseAverage` es `null`; con 4, las cifras agregadas en múltiplos de 5 |
| `ASupervisorCloseIsNotCredited` | el supervisor cancela la última línea de la tarea de `M`: no cuenta para ninguno |
| `WeekRunsFromMondayToToday` | `from` = lunes, `to` = hoy; lo del domingo anterior no entra |
| `AForeignTenantIsForbidden` | tenant ajeno → 403 `authorization.denied` |
| `AForeignWarehouseIsForbidden` | bodega de otro tenant y bodega inexistente → 403, nunca 404 |
| `WithoutATaskTypePermissionIsForbidden` | sólo `wms.document.read` → 403 |
| `AnUnknownPeriodIs422` | `period=month` → 422 `validation.failed` con `errors["period"]`; sin `period` → `Today` |
| `TheCompletedIndexExists` | `IX_tasks_completed` en el esquema migrado, con su filtro |
| `TheInheritedAvailabilityIsOneQueryForEveryone` | el último cambio anterior a la ventana de todas las personas sale en una sola consulta (no una por persona) y es el último de cada una |

## 10. Para el cliente (Android)

Al aprobar y mergear, se comenta en <https://trello.com/c/JznrJK9Q> el contrato de §6 (ruta, cuerpo, tipos, nulos y errores), con estas
notas: `warehouseAverage` puede ser `null` y la pantalla necesita un texto para eso (sugerido: «Todavía no hay suficientes compañeros para
el promedio.»); `durationSeconds` en segundos; las cifras ya vienen redondeadas; «Hoy» puede ser el día del turno de noche y no la fecha del
celular, por eso el subtítulo sale de `from`.

## 11. Decisiones pendientes del owner

1. **D-1 Quién se acredita una tarea.** *Recomiendo:* quien firmó el `Completed` **y** trabajó al menos una línea de esa tarea (§4.1). Un
   cierre del supervisor (cancelar la última línea o la tarea con algo hecho) o del sistema no cuenta para nadie. Alternativa: contar
   cualquier `Completed` firmado (como el resumen del turno), que le acredita tareas al supervisor que no las trabajó.
2. **D-2 Tarea `Done` con líneas `Short`.** *Recomiendo:* cuenta como terminada, y `lineCount` suma las `Done` y las `Short` (§4.1, §4.2).
3. **D-3 Qué día es «Hoy».** *Recomiendo:* el `business_day` del turno abierto; si no hay, el del último turno si terminó hoy; si no, la
   fecha local (§4.4). Así la Noche se ve entera y «Ver mi día» al salir muestra el turno recién cerrado. Alternativa: la fecha local a
   secas, que parte la Noche en dos días y contradice la decisión 3.
4. **D-4 «Semana».** *Recomiendo:* de lunes a «Hoy» (§4.5). Alternativa: los últimos 7 días.
5. **D-5 Tiempo sin señal.** *Recomiendo:* no se descuenta (no hay historial de señal y el vencimiento del reclamo ya corta el tramo, §4.3).
   Alternativa: historiar la señal (migración y cambio de la regla R3 que la deja fuera del historial), que no vale para esta pantalla.
6. **D-6 Promedio de la bodega y Ley 1581. Decidida por el owner (2026-12-02):** población = quienes terminaron al menos una tarea en esa
   bodega y período, incluida la persona; tasas agregadas; **al menos 3 personas además de quien consulta** (4 con ella), si no `null`; las
   tres cifras en **múltiplos de 5** (`AwayFromZero`) para que consultas repetidas no aíslen a nadie; `mine` no se redondea a 5; sin ids,
   nombres ni tamaño de la población (§4.8). La propuesta original (mínimo 3 personas en total, cifras exactas) queda reemplazada.
7. **D-7 Unidades.** *Recomiendo:* cifras enteras redondeadas en el servidor y la duración por tarea en segundos (§4.7).
8. **D-8 Zona horaria.** *Recomiendo:* la zona efectiva de la bodega (la del tenant salvo que el horario de la bodega fije otra), la misma
   de los turnos (§4.6).
9. **D-9 Retención del historial de disponibilidad** (la D-10 del spec de disponibilidad esperaba esta tarjeta). «Mi día» necesita como
   máximo 8 días hacia atrás (la semana más el turno del día anterior). *Recomiendo:* seguir sin purga en esta tarjeta; si algún día se
   purga, no menos de 35 días.
10. **D-10 Aprobar el contrato de §6** (ruta nueva, con las desviaciones de §6.4) y la migración de índice de §7.

Risk: bajo. Lectura nueva sin escrituras ni candados; una migración sólo de índice parcial.
