# WMS: disponibilidad del operario y modo de asignación por proceso — diseño (backend)

Fecha: 2026-11-30. Estado: **borrador, espera aprobación del owner** (cambia contrato HTTP, agrega eventos del hub y un worker; §9 y §10).
Repo: `qep-backend`, rama del spec `docs/spec-wms-disponibilidad`. Tarjeta: <https://trello.com/c/Sef5oi3J> (`[backend]`).
Clientes que esperan este contrato: Android 1/5 <https://trello.com/c/GEsorwLa>, 2/5 <https://trello.com/c/yV1ULZTG>,
3/5 <https://trello.com/c/BsrpygH2>, 4/5 <https://trello.com/c/eTBZAA2P>, 5/5 <https://trello.com/c/J43wnuqz> (esta última es de la
tarjeta de turnos), y frontend <https://trello.com/c/SdxObgwA>. Vecinos: [`2026-11-28-wms-tiempo-real-y-push-design.md`](2026-11-28-wms-tiempo-real-y-push-design.md)
(hub, campana y FCM, aprobado) y [`2026-11-26-wms-tareas-y-operaciones-design.md`](2026-11-26-wms-tareas-y-operaciones-design.md) (motor de tareas).
Mockups Android leídos (artifact privado `RWEnbY9y7UjqasJY2L7XCF`): `InicioTurno`, `FueraTurno`, `Estado`, `Pausar`, `EnPausa`, `Esperando`, `Bodega`.

## 1. Pedido del owner y decisiones ya tomadas

### 1.1 Pedido literal (descripción de la tarjeta, 2026-11-30)

> **Qué y por qué.** Hoy el operario pide su tarea («Siguiente tarea», `POST /tasks/next`) y el backend no sabe si está disponible: la
> «presencia» es sólo el latido del reclamo de cada tarea (15 min; 30 en conteo, `TaskTypePolicy.LeaseDuration`). Se necesita que cada tenant
> elija, **por proceso**, cómo se reparten las tareas, y que la asignación automática sepa quién puede trabajar (no está comiendo ni en reunión).
>
> **1. Modo de asignación por proceso y tenant.** Configurable por tenant y por proceso/tipo de tarea (hoy en código: Move, Count, Putaway,
> Replenish; recepción, picking y packing aún no son tipos: alinear cuando existan). Tres modos: **Automático** (el sistema asigna a un operario
> elegible), **Manual** (un supervisor asigna, como hoy con `assignees`), **Libre** (cada operario toma con «Siguiente tarea», comportamiento
> actual, default).
>
> **2. Estado del operario (vive en el backend, por evento).** Estados: `Disponible`, `EnPausa` (con motivo), `FueraDeTurno`. **El cliente lo
> manda sólo cuando cambia** (un request por cambio). Cada cambio guarda hora, motivo y dispositivo, y se publica por el hub SignalR existente
> (hoy el módulo WMS no publica nada por él) para el tablero del supervisor. Motivos de pausa **fijos**: Comida, Reunión, Descanso, Otro (más
> `Inactividad`, que pone el sistema). **Cerrar sesión deja al operario `FueraDeTurno`.** Expirar la sesión no cambia el estado; lo cubre «Sin
> señal». Una tarea en curso **no impide** pausar ni salir de turno: sigue siendo suya mientras dure su reclamo; pasado ese tiempo sin latido
> vuelve al pool.
>
> **3. Conexión: sin consultas periódicas (decisión del owner, 2026-11-30).** **Prohibido el polling o un heartbeat HTTP para
> disponibilidad.** Modelo tipo WhatsApp: app abierta conectada al hub SignalR existente (el keep-alive es un frame sobre el WebSocket, no un
> request; al cerrarse la conexión el servidor lo sabe sin consultar; reusar `ITaskNoticePresence`, `ValkeyAppMemberPresence`,
> `RealtimePresenceSweeper`). App en segundo plano: sin conexión; la tarea asignada automáticamente llega por **FCM**; si no se entrega o no se
> acepta en un tiempo, se reasigna a otro elegible. **Elegible** = `Disponible` y alcanzable (conectado al hub o con token FCM válido).
>
> **4. Elegibilidad y motor de asignación automática.** Operario elegible, sin tarea en curso, con permiso para el tipo de tarea, en esa bodega.
> Orden de candidatas: **motor de reglas ordenadas por proceso**, empezando por prioridad, vencimiento (`DueAt`) y carga; la cercanía después.
> Ya existen prioridad por tipo y el enfriamiento de 15 min de la tarea saltada (`TaskTypePolicy`).
>
> **5. Parámetros por tenant (defaults aceptados por el owner, 2026-11-30).** Sin señal: 10 min sin hub ni entrega FCM → «Sin señal» (no
> elegible). Inactividad: 30 min `Disponible` sin ninguna acción; **lo cuenta el celular**, sin requests: la app pregunta «¿Sigues ahí?» y, sin
> respuesta, manda un solo cambio a `EnPausa` con motivo `Inactividad`.
>
> **6. Métricas.** El tiempo en pausa y fuera de turno queda registrado para descontarlo de la productividad. Endpoint de productividad: tarjeta aparte.

### 1.2 Decisiones del owner ya tomadas (no se reabren)

| Fecha | Decisión | Fuente |
|---|---|---|
| 2026-11-29 | Se puede pausar o salir de turno con una tarea en curso; motivos de pausa fijos; cerrar sesión deja `FueraDeTurno`; hace falta un motor de reglas. | Descripción de la tarjeta |
| 2026-11-30 | Sin polling ni heartbeat HTTP para disponibilidad: estado por evento, conexión por SignalR, segundo plano por FCM. Defaults: 10 min sin señal, 30 min de inactividad. | Descripción |
| 2026-11-30 | El cierre automático del turno lo rigen los horarios de turno por bodega: **otra tarjeta** (<https://trello.com/c/lnJPO3e6>). | Comentario del owner |
| 2026-11-30 | El reclamo de la tarea tampoco usa latido HTTP; se mantiene por SignalR: **otra tarjeta** (<https://trello.com/c/mzyMC4M6>). El plazo del reclamo queda fijo por tipo (15 / 30 min), no por tenant. | Comentarios del owner |
| 2026-11-30 | El owner delega el spec: «Sef5oi3J que opus defina el spec yo lo apruebo». | Comentario de toma |

Todo lo demás de este documento lo decido yo y va marcado como **propuesta**; lo que es de producto está en §10.

## 2. Alcance y no-alcance

**Entra**
1. Estado del operario por miembro (`Available`, `Paused` con motivo, `OffShift`) y su historial; leerlo y cambiarlo.
2. «Sin señal» derivado de la conexión al hub, sin polling.
3. Modo de asignación por tipo de tarea y por tenant, y los dos umbrales por tenant (sin señal, inactividad).
4. Que `POST /tasks/next` respete el modo (Libre ofrece el pool; Manual y Automático sólo lo asignado).
5. El tablero del supervisor (estado de los operarios por bodega) y el estado de cada candidato en `GET /tasks/assignees`.
6. El motor de asignación automática por evento, con reasignación cuando la oferta vence.
7. Eventos del hub para el tablero y para el propio operario. El push de «te asignaron» **ya existe** (spec 2026-11-28 §4.6) y se reusa.

**No entra**
- Productividad por operario y «Mi día» (tarjeta <https://trello.com/c/ub6gvlJB>).
- Cierre automático del turno, extensiones y avisos de fin de turno (tarjeta `lnJPO3e6`). Este spec deja el punto de enganche (§4.6).
- Mantener vivo el reclamo por SignalR (tarjeta `mzyMC4M6`): `POST /tasks/{id}/heartbeat` y `HeartbeatLoop` quedan como están aquí.
- Tipos de tarea que no existen (recepción, picking, packing): entran solos al config cuando su corte agregue el valor a `WarehouseTaskType`.
- Cercanía como regla del motor: no hay dato de posición del operario (§5.3).
- Asignación de operarios a bodegas (`wms.member_scopes` existe vacía y nadie la lee, regla `wms.md`).

## 3. Lo que ya existe (verificado en el código de `develop`, commit `cb50ce71c`)

| Qué | Dónde | Hecho |
|---|---|---|
| Tipos de tarea | `src/Modules/Wms/Modules.Wms.Domain/Tasks/WarehouseTaskType.cs:5-18` | `Move`, `Count`, `Putaway`, `Replenish`; se persisten por nombre. |
| Política por tipo | `Modules.Wms.Domain/Tasks/TaskTypePolicy.cs` | `SkipCooldown` = 15 min (`:9`); prioridad por tipo (`:11-17`: Move/Count 3, Putaway 5, Replenish 8); `LeaseDuration` 15 min y 30 en Count (`:21-26`). |
| Permiso por tipo | `Modules.Wms.Application/Tasks/TaskTypePermissions.cs:10-22` | Move/Putaway/Replenish → `wms.putaway.perform`; Count → `wms.count.perform`. `AllowedFor(executionContext)` filtra por los permisos de quien llama. |
| «Siguiente tarea» | `Modules.Wms.Api/TaskEndpoints.cs:87-94`; `Modules.Wms.Application/Tasks/NextTask.cs:38-112` | Ruta con `wms.document.read`; el handler toma `TaskMemberLocks.For(member)` (`:56`), devuelve la tarea en curso si la hay y si no llama a `LockNextCandidateAsync` (`:97`). 204 si no hay. |
| Candidata | `Modules.Wms.Infrastructure/Persistence/WarehouseTaskRepository.cs:414-462` | `Ready`/`Assigned` de la bodega, libre o asignada a quien pide, de sus tipos; excluye lo saltado en los últimos 15 min (`task_events` `Unclaimed`/`Skipped`) y el `Count` de su propia novedad; ordena asignadas primero y luego por prioridad + 10 si urgente + antigüedad + tramos de `due_at`; `FOR UPDATE SKIP LOCKED`. |
| Reclamar por id | `Modules.Wms.Application/Tasks/ClaimTask.cs:75-78` | Sólo lo ofrecido a quien llama; si no, 422 `wms.task.not_offered`. |
| Asignar (supervisor) | `Modules.Wms.Application/Tasks/SupervisorTaskActions.cs:161-195`; `WarehouseTask.Assign` (`WarehouseTask.cs:434-457`) | `wms.task.manage`; valida `CanPerformAsync` del permiso del tipo (422 `wms.task.assignee_not_eligible`) y la regla del `Count` propio. Reasignar en curso exige motivo y revoca el lease. |
| Selector de asignado | `Modules.Wms.Application/Tasks/ListTaskAssignees.cs:20-47`; `TaskDtos.cs:216-218` | `GET /tasks/assignees?type=` (`wms.task.manage`) → `{ items: [{ memberId, name }] }` por nombre. **No sabe nada de disponibilidad.** |
| Quitar asignación / vencer lease | `WarehouseTask.Unassign` (`:459-477`), `ExpireLease` (`:645-657`), `Unclaim` (`:631-641`) | `Unassign` deja `Ready`; `ExpireLease` vuelve a `Ready` o `Assigned`; `Unclaim` deja `Ready` y sin asignado. |
| Cierre de tarea | `WarehouseTask.CloseIfFinished` (`:949-966`) | `Done` + evento `Completed` con `by` = quien cierra; `ClearClaim()` borra el reclamo. |
| Barrido de leases | `Modules.Wms.Infrastructure/Workers/TaskLeaseSweeper.cs` | Cada `TaskLeaseSweepSeconds` = 60 (`WmsWorkerOptions.cs:48`), lotes de 100 con `SKIP LOCKED`, guarda por `IWmsUnitOfWork`. |
| Ajustes por tenant | `Modules.Wms.Domain/Inbound/WmsSettings.cs:32-96`; `Modules.Wms.Api/SettingsEndpoints.cs:22-41`; `WmsSettingsHandlers.cs:19-29` | Una fila por empresa en `wms.settings`, `version` en el cuerpo, `0` crea, 412 `concurrency.conflict`. `GET /settings` (`wms.document.read`), `PUT /settings/receiving` (`wms.warehouse.manage`), `PUT /settings/task-push` (`wms.task.manage`). Regla `wms.md`: **el `GET /settings` y su DTO son los mismos, no se crea otra ruta de lectura.** |
| Permisos | `Modules.Wms.Application/WmsPermissions.cs:10-70` | Dieciocho; un permiso nuevo exige constante **y** política en `AddAuthorization` (`CompositionRootTests`). |
| Hub global | `src/Bootstrapper/Realtime/AppHub.cs` | Al conectar resuelve la membresía y llama `IAppMemberPresence.Connected` (`:89`); al desconectar, `Disconnected` (`:118`), tras quitar la conexión del registro. Nada más se entera. |
| Presencia del miembro | `Bootstrapper/Realtime/AppMemberPresence.cs:9-34`; `Bootstrapper/Valkey/Presence/ValkeyAppMemberPresence.cs:13-62` | `IAppMemberPresence` es `internal` de Bootstrapper. Local: por pod. Valkey: `qep:rt:online:{tenant}` con ventana de lectura 90 s (`ValkeyPresence.cs:13`). `ITaskNoticePresence` (`Notifications.Application/TaskNotices/TaskNoticePorts.cs:57-60`) es el puerto angosto, con adaptador `Bootstrapper/TaskNoticePresence.cs`. |
| Barrido de presencia | `Bootstrapper/Realtime/RealtimePresenceSweeper.cs` | Es de la presencia **por tópico** («escribiendo…»), no del miembro. No sirve para «Sin señal». |
| Eventos WMS del hub | `Modules.Wms.Application/Realtime/WmsRealtime.cs:8-64` | Tópico `wms:warehouse:{id}`, eventos `wmsTaskChanged`, `wmsWarehouseTasksChanged`; `WmsRealtimeAccess` autoriza (`wms.document.read`, módulo y bodega del tenant). Salen de `WmsUnitOfWork` tras el commit (regla `wms.md`). |
| Aviso y push de «te asignaron» | Spec 2026-11-28 §4.2 y §4.6; regla `wms.md` | Cuando una tarea **queda** `Assigned` a X: `wmsTaskChanged { taskId, kind: "Assigned" }` a X, campana `WmsTaskAssigned` y push FCM `{ kind, tenantId, taskId, warehouseId, notificationId }` si X no está conectado (re-chequeo a 45 s). Lo dispara la transición, sin importar quién asignó. |
| Timbres de cola | `BuildingBlocks.Application/QueueDoorbell.cs:9-147` | `DoorbellQueues` con red de seguridad por cola y `DoorbellPolling.RunAsync` con «próximo vencimiento». |
| Cierre de sesión | `src/Api/AuthSessionEndpoints.cs:109-126` | Revoca la sesión por usuario (no por membresía) y no avisa a ningún módulo. |
| App Android (`qep-android`, rama `develop`, `a59466c`, sólo lectura) | `core/.../auth/AuthRepository.kt:23-27,170-179,320-326,352`; `feature-wms/.../tasks/domain/HeartbeatLoop.kt:19`; `feature-wms/.../push/PushMessage.kt:7-28` | Hay un `LogoutHook.beforeLogout(tenantId)` que corre **antes** de `api.logout()` con tope de 8 s. El latido del reclamo es cada 2 min. El push se lee con `kind`, `tenantId`, `taskId`, `warehouseId`, `notificationId?`. |

## 4. Modelo de dominio

### 4.1 Por qué «proceso» = tipo de tarea

Hoy el único eje que separa procesos en el código es `WarehouseTaskType`: tiene permiso propio (`TaskTypePermissions`), prioridad, lease y
reglas propias (`TaskTypePolicy`). Recepción, picking y packing no son tipos todavía. Atar el modo al tipo hace que un tipo nuevo aparezca solo
en la configuración (con su default) en cuanto su corte lo agregue al enum. **Regla nueva para `wms.md`:** un tipo nuevo también decide su modo por
defecto en `AssignmentModePolicy.Default(type)` (hoy `Free` para todos).

### 4.2 Nombres en el contrato (propuesta, D-1)

Los enums de WMS viajan por nombre en inglés (`WarehouseTaskStatus`, `TaskUnclaimReason`, `UrgentFreeTaskPushMode`) y el diccionario de textos
lo tiene la pantalla. Se propone lo mismo:

| Owner | Contrato |
|---|---|
| Disponible / EnPausa / FueraDeTurno | `OperatorAvailabilityState`: `Available`, `Paused`, `OffShift` |
| Comida / Reunión / Descanso / Otro / Inactividad | `PauseReason`: `Meal`, `Meeting`, `Break`, `Other`, `Inactivity` |
| Automático / Manual / Libre | `TaskAssignmentMode`: `Automatic`, `Manual`, `Free` |
| Sin señal (derivado) | estado visible `NoSignal` (sólo en lecturas, nunca se escribe) |

### 4.3 Estado del operario

**Agregado `OperatorAvailability`** (`Modules.Wms.Domain/Availability/`), una fila por **membresía** (`tenant_id`, `member_id`): el estado es de la
persona en la empresa, no del celular (dos celulares del mismo operario ven el mismo estado).

| Campo | Tipo | Nota |
|---|---|---|
| `State` | `OperatorAvailabilityState` | Sin fila = `OffShift`. |
| `PauseReason` | `PauseReason?` | Obligatorio si y sólo si `Paused`. |
| `WarehouseId` | `Guid?` | La bodega donde inició o cambió el turno; se conserva al salir (el tablero de esa bodega lo sigue mostrando como «Fuera de turno»). |
| `DeviceId` | `string` | El del último cambio (mismo formato que `MustBeADeviceId`). |
| `ChangedAt` | `DateTimeOffset` | Hora del servidor del último cambio: el contador «En pausa desde» de 2/5 la usa, no la del celular. |
| `ShiftStartedAt` | `DateTimeOffset?` | Se fija al pasar de `OffShift` a `Available`; lo usa el resumen de turno (D-7) y la tarjeta de turnos. |
| `SignalSeenAt` | `DateTimeOffset` | Última señal (§6). |
| `SignalLostAt` | `DateTimeOffset?` | Lo pone el barrido de señal (§6.3); se limpia con cualquier señal. |
| `Version` | `long` | Sube en cada cambio de estado; ordena los eventos del hub. |

**Transiciones** (método `Change(state, reason, warehouseId, deviceId, source, now)`, devuelve `false` si no cambia nada):

| De \ A | `Available` | `Paused` | `OffShift` |
|---|---|---|---|
| `OffShift` | sí (inicia turno, fija `ShiftStartedAt`) | **no**: 422 `wms.availability.invalid_transition` (propuesta: primero se inicia turno) | no-op 200 |
| `Available` | no-op, o cambia de bodega | sí, con motivo | sí |
| `Paused` | sí | sí si cambia el motivo; mismo motivo = no-op | sí |

- Pausar o salir **no toca** tareas en curso: el reclamo sigue hasta su `LeaseDuration`, como pidió el owner. Sí suelta las **ofertas
  automáticas** pendientes de esa persona (§5.4): una tarea que el motor le acababa de asignar y que aún no reclamó vuelve al pool y el motor
  la reasigna. Una tarea asignada a mano por un supervisor **no** se suelta.
- `Inactivity` sólo es válido con `Paused`. El backend no lo distingue de los otros motivos al escribir (lo manda el celular, decisión del owner);
  el historial guarda `Source = Operator`.
- **Cerrar sesión** (`OffShift`): el backend no se entera del logout por membresía (`AuthSessionEndpoints.cs:109-126` revoca por usuario y no
  avisa). Propuesta: la app manda `PUT …/me/availability` con `OffShift` en su `LogoutHook.beforeLogout` (que ya existe y corre antes del logout).
  Si falla o no llega en 8 s, el operario queda `Available` sin señal y deja de ser elegible a los 10 min (§6); lo cierra del todo la tarjeta
  de turnos. Alternativa en D-5.
- **Expirar la sesión** no cambia nada (el hub se cae, corre «Sin señal»).

**Historial `OperatorAvailabilityEvent`** (`wms.operator_availability_events`, inmutable, una fila por cambio efectivo): `id` (UUID v7),
`tenant_id`, `member_id`, `state`, `pause_reason`, `warehouse_id`, `device_id` (nulo si lo hizo el sistema), `source`
(`Operator` | `System`), `occurred_at`. Es lo que la productividad leerá para descontar pausas y fuera de turno (§1.1 punto 6). Las
transiciones de señal **no** van al historial (son ruido y cambian cada vez que se apaga la pantalla); quedan en la fila.

### 4.4 Modo de asignación y umbrales por tenant

Se extiende el agregado `WmsSettings` (la fila única de `wms.settings`), porque la regla de `wms.md` prohíbe otra ruta de lectura de ajustes:
- `AssignmentModes`: colección hija en `wms.task_assignment_modes`, **una fila por tipo que alguna vez se configuró**; un tipo sin fila vale
  `AssignmentModePolicy.Default(type)` (`Free`). La lectura siempre devuelve **todos** los tipos (colección de tamaño fijo, regla BFF del repo).
- `SignalLostMinutes` (default 10, rango 2–60) e `InactivityMinutes` (default 30, rango 5–240): columnas de `wms.settings`. Rangos: propuesta mía.
- Cambiar modos o umbrales sube la `Version` de la fila, como los demás interruptores.

### 4.5 Tablas y migraciones (todas aditivas: expand sin contract)

Esquema `wms` (el del `WmsDbContext`). Una migración por rebanada, `Down` que borra sólo lo que creó.

| Migración (rebanada) | Cambio |
|---|---|
| `AddOperatorAvailability` (R1) | `wms.operator_availability` (PK `tenant_id, member_id`; `state varchar(16)` con `CK_operator_availability_state` en `Available|Paused|OffShift`; `pause_reason varchar(16)` con `CK_operator_availability_pause` (`Paused` ⇔ motivo no nulo, motivo en `Meal|Meeting|Break|Other|Inactivity`); `warehouse_id uuid` con FK a `wms.warehouses` `Restrict`; `device_id varchar(64)`; `changed_at`, `shift_started_at`, `signal_seen_at`, `signal_lost_at timestamptz`; `version bigint`). Índice `IX_operator_availability_warehouse (tenant_id, warehouse_id)`. `wms.operator_availability_events` con índice `(tenant_id, member_id, occurred_at)`. |
| `AddAssignmentSettings` (R2) | `wms.settings`: `signal_lost_minutes smallint not null default 10`, `inactivity_minutes smallint not null default 30` con `CHECK` de rango. `wms.task_assignment_modes` (PK `tenant_id, task_type`; `mode varchar(16)` con `CK_task_assignment_modes_mode` en `Automatic|Manual|Free`; `task_type` con el mismo `CHECK` que `CK_tasks_type`; FK a `wms.settings(tenant_id)` `Cascade`). |
| `AddAutoAssignment` (R4) | `wms.tasks.offer_expires_at timestamptz null` + índice parcial `IX_tasks_offer_expires (offer_expires_at) WHERE offer_expires_at IS NOT NULL`. `wms.assignment_wakeups` (PK `tenant_id, warehouse_id`; `requested_at`, `claimed_until`). |

Valores nuevos en un `CHECK` = migración, y la lectura filtra por valores conocidos (como `KnownTaskValues`): un pod viejo que lee un estado nuevo
lo salta en vez de lanzar.

### 4.6 Enganche para la tarjeta de turnos

`OperatorAvailability.Change(..., source: System)` es la única puerta. La tarjeta `lnJPO3e6` cierra turnos llamándola con `OffShift` y su motivo
(«Fin de turno»: valor nuevo que define esa tarjeta). Este spec no agrega ese motivo.

## 5. Elegibilidad y motor de asignación automática

### 5.1 Qué hace cada modo (efecto en el backend)

| Modo | `POST /tasks/next` | `POST /tasks/{id}/claim` | Supervisor (`assign`) | Motor |
|---|---|---|---|---|
| `Free` (default, hoy) | Ofrece pool + lo asignado (igual que hoy) | Igual que hoy | Igual que hoy | No actúa |
| `Manual` | Sólo lo **asignado** a quien pide (el pool de ese tipo queda fuera) | Igual (ya sólo reclama lo ofrecido, `ClaimTask.cs:75-78`) | Igual | No actúa |
| `Automatic` | Sólo lo asignado (incluida la oferta del motor) | Igual | Sigue pudiendo asignar a mano (prevalece; el motor no la toca) | Asigna lo `Ready` sin asignado |

El cambio en `next` es de SQL: `LockNextCandidateAsync` recibe dos listas de tipos, los del pool (`Free`) y los «sólo asignados» (`Manual`,
`Automatic`), y la condición pasa a `(t.type = ANY(@pool) AND (libre o mío)) OR (t.type = ANY(@assignedOnly) AND t.assigned_member_id = @me)`. El
orden, los pesos y las exclusiones no cambian (`TaskCandidateQueryTests` sigue amarrándolos).

### 5.2 Elegibilidad (pura, `AutoAssignmentEligibility` en Domain)

Un operario es candidato para una tarea de tipo T en la bodega W si, **en este orden** (el más barato primero):
1. `operator_availability.state = Available`, `warehouse_id = W` y `signal_lost_at IS NULL`.
2. No tiene tarea `InProgress` (índice `IX_tasks_member_in_progress`) **ni** una oferta automática pendiente (tarea `Assigned` a él con
   `offer_expires_at` no nulo): una oferta a la vez por persona.
3. Tiene el permiso del tipo (`TaskTypePermissions.For(T)`) y `wms.document.read`, resuelto con `IWmsMemberDirectory.ListWithPermissionAsync`
   (membresías activas; ya lo usan el selector y el push de la urgente libre).
4. Es **alcanzable**: conectado al hub ahora, o con un dispositivo push registrado y `Notifications:Push:Provider = fcm`. Puerto nuevo
   `IWmsOperatorReachability.FindReachableAsync(tenantId, memberIds)` en `Wms.Application`, adaptador en Bootstrapper
   (`Bootstrapper/WmsOperatorReachability.cs`) sobre `IAppMemberPresence` y una lectura de `notifications.push_devices` por nombre de columna
   (regla `sql-entre-modulos`). Sin referencia de proyecto nueva: Bootstrapper ya referencia `Wms.Application` y `Notifications.Infrastructure`.
5. No saltó esa tarea en los últimos `SkipCooldown` (15 min), ni dejó vencer su oferta en ese tiempo (§5.4), ni es el `Count` de su propia
   novedad (misma regla que `LockNextCandidateAsync` y `CountSelfVerificationRule`).

### 5.3 Reglas ordenadas por proceso (`AssignmentRules.For(type)`)

El «motor de reglas» es una lista ordenada de comparadores por tipo, en código (propuesta; D-3 si el tenant debe poder reordenarlas):

1. **Tareas**, mejor primero: el mismo puntaje de `LockNextCandidateAsync` (prioridad, +10 urgente, antigüedad en el pool, tramos de `DueAt`),
   desempate `due_at NULLS LAST`, `released_at`, `id`. Es decir, prioridad y vencimiento salen de lo que ya existe y el operario ve el mismo
   orden que con «Siguiente tarea».
2. **Operarios**, para cada tarea en ese orden: menor **carga** (tareas `Assigned` a él en esa bodega), luego más tiempo libre (más antiguo
   `max(changed_at a Available, último Completed suyo)`), luego `member_id`.
3. **Cercanía**: reservada, no implementada. No hay posición del operario; la más cercana a un dato sería la ubicación de su última línea confirmada.
   Va en una rebanada aparte cuando el owner la pida.

Hoy las cuatro listas son iguales; existe por tipo para que Picking (T6) pueda poner otra regla (p. ej. ola o zona) sin tocar a los demás.

### 5.4 Cuándo corre y cómo reasigna (por evento, sin polling de clientes)

**Despertador por bodega.** `WmsUnitOfWork`, en la misma transacción del cambio, hace upsert en `wms.assignment_wakeups (tenant, warehouse)`
cuando ocurre algo que puede crear un par tarea–operario en una bodega con algún tipo `Automatic`:
- una tarea de tipo `Automatic` **queda** `Ready` sin asignado (publicar, desbloquear, `unassign`, `unclaim`, lease vencido, oferta vencida);
- un operario **queda** elegible en esa bodega (pasa a `Available`, recupera señal, cierra o suelta su tarea en curso);
- un tipo pasa a `Automatic` (se despiertan todas las bodegas activas del tenant).

Tras el commit timbra la cola nueva `DoorbellQueues.WmsAssignment = "wms_assignment"` (red de seguridad propuesta: 15 s).

**Worker `WmsAssignmentWorker`** (hosted service de `Wms.Infrastructure`, `DoorbellPolling.RunAsync` con próximo vencimiento):
1. Reclama filas de `assignment_wakeups` con `FOR UPDATE SKIP LOCKED` y `claimed_until` (dos pods no corren la misma bodega).
2. Por bodega: lee candidatas y operarios **sin bloquear**, arma el plan con `AssignmentRules`, y por cada par: `TaskMemberLocks.For(member)` →
   `LockAsync(tarea)` → **revalida** (tarea `Ready` sin asignado y de tipo `Automatic`; operario elegible otra vez bajo su candado) →
   `task.OfferTo(member, offerExpiresAt, now)` (método nuevo: `Assign` del sistema con `by = Guid.Empty` y `offer_expires_at`). Si la revalidación
   falla, pasa al siguiente operario o tarea. Orden de bloqueos: operario → tarea, el de `wms.md`.
3. Guarda por `IWmsUnitOfWork`: la transición a `Assigned` dispara sola `wmsTaskChanged`, la campana y el push (§3).
4. Borra la fila del despertador y devuelve como próximo vencimiento el menor `offer_expires_at` y el menor «perderá señal en» (§6.3).

**Oferta que vence** (no se entregó o no se aceptó): el mismo worker toma las tareas con `offer_expires_at < now` (`SKIP LOCKED`), y aplica
`task.ExpireOffer(now)`: vuelve a `Ready` sin asignado, limpia `offer_expires_at` y registra `Unassigned` con `member_id` = el operario que no la
tomó y `detail = "OfferExpired"` (sin `TaskEventKind` nuevo: la regla de `wms.md` lo desaconseja). Eso despierta la bodega y la exclusión del
§5.2.5 evita ofrecérsela otra vez a la misma persona por 15 min. Aceptar = reclamarla (`claim` o `next`), que limpia `offer_expires_at`.
Plazo de la oferta: propuesta **3 min**, constante `AutoAssignmentPolicy.OfferTimeout` (D-4).

**Interacción con lo que existe**
- **Enfriamiento de 15 min:** el motor lo respeta igual que `next`, y suma el de la oferta vencida.
- **`assignees` y asignación manual:** una asignación del supervisor no lleva `offer_expires_at`; nunca vence ni la toca el motor. Si un
  supervisor reasigna una oferta automática, se limpia `offer_expires_at` (gana el supervisor).
- **Barrido de leases:** una tarea en curso que vence vuelve a `Ready`/`Assigned` como hoy; si queda `Ready` y es `Automatic`, despierta al motor.
- **`TaskTypePermissions` y `Count` propio:** los mismos filtros de §5.2.

## 6. Conexión sin polling ni heartbeat HTTP

### 6.1 Señal

- **App abierta:** conectada al `AppHub`. Se agrega a `BuildingBlocks.Application.Realtime` el puerto genérico
  `IAppMemberConnectionObserver { Task OnConnectedAsync(tenantId, memberId, at, ct); Task OnDisconnectedAsync(tenantId, memberId, at, ct); }`
  que `AppHub` llama justo donde hoy llama a `IAppMemberPresence` (`AppHub.cs:89` y `:118`), cada uno con su `try` y log de ids: nunca rechaza
  ni demora una conexión más allá de una escritura. Al desconectar llama sólo si el miembro no tiene otra conexión (en ese pod, y con
  `Valkey:Areas:Presence` en ninguno: `IsConnectedAsync`). WMS lo implementa (`WmsConnectionObserver`, `Wms.Infrastructure`) con un `UPDATE`
  de `signal_seen_at` (y `signal_lost_at = NULL`) **sólo** para filas con `state <> 'OffShift'`: un usuario de la consola sin fila no cuesta
  más que una consulta que no toca filas. Si recupera señal, despierta al motor y publica al tablero.
- **App en segundo plano:** sin conexión (descartado en el spec de tiempo real). La tarea llega por el push existente; abrir la app
  reconecta y es señal.
- **«Entrega FCM»:** el servidor no puede saber si un push llegó al celular (FCM HTTP v1 sólo dice que lo aceptó). Propuesta v1: **la entrega
  sólo cuenta cuando el operario reacciona** (abre la app → hub; reclama → acepta). Una confirmación de entrega desde la app sería un request por
  push; va como D-6.

### 6.2 Inactividad (la cuenta el celular)

El backend sólo entrega el umbral (`inactivityMinutes` en `GET /wms/settings`) y acepta el cambio `Paused`/`Inactivity` como cualquier otro. El
plazo de respuesta de «¿Sigues ahí?» es del cliente (tarjeta 4/5), no del backend.

### 6.3 «Sin señal» (derivado, por servidor)

`NoSignal` = `state <> OffShift`, no conectado ahora y `now - signal_seen_at > signalLostMinutes`. Lo marca el mismo `WmsAssignmentWorker` (es
trabajo interno del servidor, no consulta de un cliente): toma filas con `signal_lost_at IS NULL AND state <> 'OffShift' AND signal_seen_at <
now - umbral`, pregunta la presencia por el puerto de §5.2.4 y:
- conectado → `signal_seen_at = now` (no se vuelve a mirar en otro umbral; una conexión larga no deja de «latir» porque no hay latido);
- no conectado → `signal_lost_at = now`, suelta su oferta pendiente (§4.3) y publica al tablero.

El vencimiento siguiente es `min(signal_seen_at) + umbral`, así que el worker duerme hasta entonces. Una falla al preguntar la presencia cuenta
como «no conectado» en el push (spec 2026-11-28), pero **aquí** cuenta como «conectado» (se reintenta en el siguiente umbral): marcar sin señal a
alguien conectado le quita trabajo, que es peor que tardar en marcarlo.

### 6.4 Parámetros por tenant

| Parámetro | Default | Dónde | Lo usa |
|---|---|---|---|
| `signalLostMinutes` | 10 (owner) | `wms.settings.signal_lost_minutes` | Worker (§6.3) |
| `inactivityMinutes` | 30 (owner) | `wms.settings.inactivity_minutes` | Celular (4/5) |
| Modo por tipo | `Free` | `wms.task_assignment_modes` | `next`, motor |
| Plazo de la oferta | 3 min (propuesta) | constante, no por tenant (D-4) | Motor |

## 7. Contrato para los clientes

Todas las rutas cuelgan de `/api/v1/tenants/{tenantId:guid}/wms` (`WmsEndpoints.cs:16`). Comunes: tenant ajeno, módulo apagado o sin permiso
→ **403** `authorization.denied` (nunca 404); validación → **422** `validation.failed` con el mapa `errors`; código de dominio → **422** con su
código. Ningún permiso nuevo (D-2).

### 7.1 Mi estado (Android 1/5, 2/5, 4/5)

**`GET /me/availability`** — política `wms.document.read` (la de las rutas del operario).

```json
{
  "state": "Paused",
  "status": "Paused",
  "pauseReason": "Meal",
  "warehouseId": "…",
  "changedAt": "2026-11-30T17:30:00Z",
  "shiftStartedAt": "2026-11-30T13:02:11Z",
  "version": 7,
  "shift": { "startedAt": "…", "endedAt": null, "tasksCompleted": 7, "workedSeconds": 22800, "pausedSeconds": 3900 }
}
```

- Sin fila: `{ "state": "OffShift", "status": "OffShift", "pauseReason": null, "warehouseId": null, "changedAt": null, "shiftStartedAt": null, "version": 0, "shift": null }`.
- `status` es lo que se dibuja (`NoSignal` si aplica, §6.3); `state` es lo guardado. Motivo en el DTO: la app no conoce el umbral de señal.
- `shift` es el último turno (el abierto o el que acaba de cerrar) para la pantalla «Terminaste tu turno»: `tasksCompleted` = eventos
  `Completed` con `member_id` = la persona en `[startedAt, endedAt ?? now]`; `pausedSeconds` sale del historial; `workedSeconds` = duración − pausas.
  **Es D-7** (el owner mandó la productividad a otra tarjeta).
- «Tienes N tareas asignadas» (pantalla de iniciar turno) sale de `GET /tasks/mine` (`MyTasksDto.Assigned`), que ya existe.

**`PUT /me/availability`** — política `wms.document.read`; además el handler exige al menos un permiso de tipo (`TaskTypePermissions.AllowedFor`
no vacío), como `next`.

```json
{ "state": "Paused", "pauseReason": "Meal", "warehouseId": "…", "deviceId": "…" }
```

- **200** con el mismo DTO del `GET`. Repetir lo mismo es 200 sin subir `version` (idempotente por valor; sin `Idempotency-Key` ni `version` en el
  cuerpo: el estado es absoluto y gana el último, propuesta mía; dos celulares del mismo operario no necesitan 412 para esto).
- `warehouseId` obligatorio salvo con `OffShift` (si viene, se ignora); bodega de otro tenant o inexistente → 403 (`WmsWarehouseFilter.EnsureOwnedAsync`).
- 422 `validation.failed`: `errors` con `state` (nombre desconocido), `pauseReason` (falta con `Paused`, sobra sin él, desconocido), `warehouseId`,
  `deviceId` (`MustBeADeviceId`).
- 422 `wms.availability.invalid_transition` (código nuevo): `OffShift` → `Paused`.
- Efectos en la transacción: historial, suelta ofertas pendientes si deja `Available` (§4.3), despierta al motor si queda `Available`. Tras el
  commit: hub (§7.4).
- Cerrar sesión: la app lo llama con `OffShift` en `LogoutHook.beforeLogout`.

### 7.2 Configuración de modos y umbrales (frontend; Android 3/5 y 4/5 la leen)

**`GET /settings`** (existente, `wms.document.read`). `WmsSettingsDto` suma tres campos (aditivo):

```json
{
  "receivingEnabled": false,
  "urgentFreeTaskPush": "Off",
  "assignmentModes": [
    { "type": "Move", "mode": "Free" }, { "type": "Count", "mode": "Manual" },
    { "type": "Putaway", "mode": "Automatic" }, { "type": "Replenish", "mode": "Free" }
  ],
  "signalLostMinutes": 10,
  "inactivityMinutes": 30,
  "version": 3
}
```

`assignmentModes` trae **todos** los tipos, en el orden del enum, incluso sin fila (default `Free`). Android pinta «Otros procesos» desde esta
lista, nunca desde una fija.

**`PUT /settings/assignment`** (nuevo) — política `wms.task.manage` (como `/settings/task-push`).

```json
{ "assignmentModes": [{ "type": "Putaway", "mode": "Automatic" }], "signalLostMinutes": 10, "inactivityMinutes": 30, "version": 3 }
```

- **200** con `WmsSettingsDto`. `version` vieja → **412** `concurrency.conflict`; `version = 0` crea la fila (choque en `PK_settings` → el mismo 412).
- Un tipo ausente conserva su modo (un tipo nuevo no rompe a una consola vieja). Tipo desconocido, repetido o modo desconocido → 422
  `validation.failed` con `errors["assignmentModes[i].type"]` / `["assignmentModes[i].mode"]`; umbral fuera de rango → `errors["signalLostMinutes"]` /
  `["inactivityMinutes"]`.
- Auditoría atómica `wms.settings.updated` (acción existente, `WmsPorts.cs:90`) con los campos cambiados.
- Pasar un tipo a `Automatic` despierta al motor en las bodegas del tenant; sacarlo de `Automatic` deja vencer las ofertas pendientes sin
  reasignarlas.

### 7.3 Tablero del supervisor y selector de asignado (frontend)

**`GET /warehouses/{warehouseId:guid}/operators`** (nuevo) — política `wms.task.manage` (D-2).

```json
{
  "warehouseId": "…",
  "counts": [
    { "status": "Available", "count": 4 }, { "status": "Paused", "count": 1 },
    { "status": "NoSignal", "count": 0 }, { "status": "OffShift", "count": 6 }
  ],
  "operators": [
    {
      "memberId": "…", "name": "Pedro Pérez", "status": "Paused", "state": "Paused", "pauseReason": "Meal",
      "changedAt": "…", "signalLostAt": null,
      "currentTask": { "taskId": "…", "number": "T-0042", "type": "Putaway" },
      "pendingOffer": null
    }
  ]
}
```

- Operarios = filas de `operator_availability` con `warehouse_id` = la bodega y membresía activa con `wms.document.read`. `counts` siempre trae
  los cuatro estados, en ese orden, aunque sean cero. `operators` ordenado por estado (ese orden) y nombre. `currentTask` = su tarea `InProgress`;
  `pendingOffer` = `{ taskId, number, type, expiresAt }` de su oferta automática. Tiempo en el estado = `now - changedAt` (lo calcula la pantalla con
  la hora del servidor del DTO; motivo en el DTO).
- Lo que pide la tarjeta frontend sobre **turnos** (extensiones, inicios fuera de horario) es de `lnJPO3e6` y se suma a este DTO allá.

**`GET /tasks/assignees?type=`** (existente): cada `TaskAssigneeDto` suma `availability: { status, pauseReason, changedAt }` (aditivo; sin fila =
`OffShift`). El orden sigue por nombre; la pantalla filtra y avisa (tarjeta frontend). Asignar a alguien en pausa **se permite** (el supervisor
manda; el modo `Manual` no consulta disponibilidad).

### 7.4 Eventos del hub

| Evento | A quién | Payload | Cuándo |
|---|---|---|---|
| `wmsAvailabilityChanged` | Grupo del miembro (todos sus dispositivos), `IRealtimeMemberPublisher` | `{ version }` | Tras el commit de un cambio de **su** estado (suyo, del sistema o de la tarjeta de turnos). La app relee `GET /me/availability` si `version` es mayor que la que tiene. |
| `wmsOperatorsChanged` | Tópico **nuevo** `wms:operators:{warehouseId}` | `{ warehouseId }` | Cambio de estado, de señal, de oferta o de tarea en curso de un operario de esa bodega. Agrupado por bodega y por commit; el barrido de señal manda uno por bodega. La consola relee el tablero. |
| `wmsTaskChanged` (existente) | Miembro | `{ taskId, kind: "Assigned" }` | La oferta automática es una asignación: llega igual que hoy. La app, si el tipo es `Automatic`, abre la tarea (3/5). |

- `Subscribe("wms:operators:{warehouseId}")` lo autoriza `WmsRealtimeAccess` con una segunda forma de tópico: módulo, **`wms.task.manage`**
  ahora y bodega del tenant; si no, `HubException("wms.realtime.topic_forbidden")` (código existente). Sólo la forma canónica del Guid, como el de bodega.
- Separado de `wms:warehouse:{id}` a propósito: ese tópico lo escuchan los operarios con `wms.document.read`, y el estado de sus compañeros no les toca.

### 7.5 Push FCM de «tarea asignada»

**Sin cambio.** La oferta automática es una transición a `Assigned`, así que sale el push del spec 2026-11-28 §4.6:
`data = { kind: "WmsTaskAssigned", tenantId, taskId, warehouseId, notificationId }`, sólo datos, `priority HIGH`, ttl 30 min, `collapse_key = taskId`,
y sólo si el miembro no está conectado (re-chequeo a 45 s). `TaskDto` suma `offerExpiresAt` (nulo salvo oferta automática) para que la app
muestre cuánto le queda; la app sigue sin distinguir oferta de asignación manual en el push.

### 7.6 `POST /tasks/next` (cambio de comportamiento, mismo contrato)

Con el tipo en `Manual` o `Automatic` deja de ofrecer el pool de ese tipo; devuelve lo asignado o 204. Sin cambio de cuerpo ni de códigos. **No**
exige `Available` en v1 (compatibilidad con la app desplegada); exigirlo es R5 (D-8).

### 7.7 Códigos nuevos

| Código | Status | Cuándo |
|---|---|---|
| `wms.availability.invalid_transition` | 422 | `OffShift` → `Paused`. |
| `wms.availability.not_available` | 422 | R5: `next` con estado distinto de `Available` (o sin fila), sólo con `Wms:Availability:NextRequiresAvailable = true` (apagado por defecto hasta desplegar Android 1/5). |

## 8. Pruebas y rebanadas

### 8.1 Pruebas por capa

- **Unitarias de dominio** (`Modules.Wms.UnitTests`): `OffShiftToPausedIsRejected`, `RepeatingTheSameStateDoesNotBumpTheVersion`,
  `StartingAShiftSetsShiftStartedAt`, `PausedRequiresAReasonAndOnlyPaused`, `InactivityIsAValidPauseReason`, `NoSignalIsDerivedNeverStored`,
  `EveryTaskTypeHasADefaultAssignmentMode` (calco de `EveryTaskTypeHasAPolicyEntry`), `RulesOrderTasksLikeNextTask`,
  `RulesPreferTheLeastLoadedThenTheLongestIdle`, `OfferToSetsTheExpiryAndClaimClearsIt`, `ExpireOfferReturnsToReadyAndRecordsTheMember`,
  `SupervisorReassignClearsTheOffer`.
- **Integración** (`Modules.Wms.IntegrationTests`, `WmsApiHarness` + `MigratedPostgres`, host propio por clase como hoy; las de hub con
  `WmsRealtimeHarness`; filtradas por nombre mientras se itera): por ruta (`GetMyAvailabilityWithoutARowIsOffShift`,
  `PutAvailabilityRecordsTheHistoryWithTheDevice`, `PausingWithATaskInProgressKeepsTheClaim`, `PausingReleasesAPendingOffer`,
  `ForeignWarehouseIs403`, `OtherTenantIs403Never404`, `PutAssignmentSettingsRequiresTaskManage`, `StaleVersionIs412`,
  `MissingTypeKeepsItsMode`, `BoardCountsAlwaysCarryTheFourStatuses`, `AssigneesCarryTheirAvailability`); `next` (`ManualTypeIsNotOfferedFromThePool`,
  `AutomaticTypeReturnsOnlyTheOffer`, `FreeTypeBehavesAsToday`); hub (`AvailabilityChangeReachesEveryDeviceOfTheMember`,
  `OperatorsTopicNeedsTaskManage`, `OperatorsTopicOfAnotherTenantIsForbidden`); señal (`DisconnectStampsSignalSeenAt`,
  `SweepMarksNoSignalAfterTheThreshold`, `ConnectedMemberIsNeverMarkedNoSignal`, `ReconnectClearsNoSignalAndWakesTheEngine`); motor
  (`ReadyAutomaticTaskIsOfferedToTheBestEligible`, `OfferIsNotMadeToAPausedOrNoSignalOperator`, `ExpiredOfferGoesToTheNextOperator`,
  `TheOperatorWhoLetItExpireIsSkippedForTheCooldown`, `NextAndEngineNeverAssignTheSameTaskTwice`, `TwoWorkersNeverRunTheSameWarehouse`,
  `SupervisorAssignmentIsNeverTouchedByTheEngine`, `OfferTriggersTheExistingTaskNotice`). Con `IWmsOperatorReachability` falso donde no se prueba el adaptador;
  el adaptador real con su prueba contra el esquema migrado (patrón `WmsOrderReaderAdapterTests`).
- **Arquitectura**: `WmsLayerTests` no cambia (sin referencias nuevas). Cambia: `MultiReplicaInventory` (entrada nueva para `WmsAssignmentWorker`,
  estado compartido por base con `SKIP LOCKED`); `CompositionRootTests` resuelve `IWmsOperatorReachability` e `IAppMemberConnectionObserver`. Si alguna
  prueba enumera `DoorbellQueues.All`, se actualiza con la cola nueva.

### 8.2 Rebanadas verticales (cada una desplegable sola)

| # | Rebanada | Tamaño | Destraba |
|---|---|---|---|
| R1 | Estado del operario: migración `AddOperatorAvailability`, `GET`/`PUT /me/availability` (sin `shift` si D-7 dice no), historial, `wmsAvailabilityChanged`, tópico `wms:operators:{id}` + `wmsOperatorsChanged`, `GET /warehouses/{id}/operators` (sin `NoSignal` todavía) y `availability` en `assignees`. | M (~2 días) | Android 1/5 y 2/5; frontend tablero y aviso al asignar. |
| R2 | Modos y umbrales: `AddAssignmentSettings`, `WmsSettingsDto` extendido, `PUT /settings/assignment`, `next` por modo. | S (~1 día) | Android 3/5 (Libre y Manual) y 4/5 (umbral); frontend configuración. |
| R3 | Señal: `IAppMemberConnectionObserver` en el hub, `WmsConnectionObserver`, `IWmsOperatorReachability` + adaptador, barrido de señal (worker nuevo con timbre, sin motor todavía), `NoSignal` en tablero y DTO. | M (~2 días) | Frontend «Sin señal». |
| R4 | Motor: `AddAutoAssignment`, despertador en `WmsUnitOfWork`, reglas, ofertas y su vencimiento, `offerExpiresAt` en `TaskDto`. El push ya existe. | L (~3–4 días) | Android 3/5 (Automático). |
| R5 | (si D-8 dice sí) `next` exige `Available`. | XS | Nada; endurece. |

Cada rebanada: RED con evidencia → GREEN, commit propio, y en el mismo merge sus reglas a `.claude/rules/wms.md` (y a `infra-valkey-sesiones.md` la del
observador del hub).

## 9. Riesgos y cambios de arquitectura

**Riesgos**
- **«Siguiente tarea» contra el motor:** en tipos `Automatic`/`Manual` `next` ya no toca el pool, así que no compiten por la misma fila `Ready`; el
  motor toma el candado del operario antes que la tarea y revalida «sin tarea en curso» bajo él, igual que `next`. Un tipo que pasa de `Free` a
  `Automatic` en medio de un `next` puede dejar a alguien con una tarea reclamada del pool: es correcto (ya la tomó).
- **Doble asignación:** el motor revalida bajo `LockAsync` que la tarea siga `Ready` y sin asignado; el supervisor trabaja con `version` (412). Dos
  pods no corren la misma bodega (`SKIP LOCKED` en el despertador) y, aunque lo hicieran, la revalidación bajo candado lo impide.
- **Reconexión del hub:** un celular que reconecta cada pocos segundos escribe `signal_seen_at` en cada conexión; sólo para operarios en turno.
  Si mide mal, se agrega un mínimo entre escrituras (estado por pod).
- **FCM sin token o `Provider=off`:** el operario sin hub no es alcanzable (§5.2.4) y no recibe ofertas; con `off` sólo los conectados reciben.
  Sin esa regla, el motor rotaría la tarea entre celulares mudos cada 3 min.
- **Varias réplicas:** sin `Valkey:Areas:Presence`, cada pod ve sólo a sus conectados: un operario conectado a otro pod podría marcarse
  «sin señal» o no alcanzable. Mismo requisito que ya tiene el push (regla `wms.md`): no subir réplicas sin el área de presencia.
- **El observador en el hub** agrega una escritura en base a cada conexión de un operario en turno; si la base tarda, demora el `OnConnected`. Va
  con `try` y log; si se mide lento, pasa a una cola por pod.
- **Logout que no llega:** ver §4.3 y D-5.

**Cambios de arquitectura que piden autorización del owner** (`CLAUDE.md`): (1) edición de `MultiReplicaInventory.cs` por el worker nuevo;
(2) puerto nuevo en `BuildingBlocks.Application.Realtime` llamado desde `AppHub` (Bootstrapper); (3) adaptador de Bootstrapper que lee
`notifications.push_devices` por SQL para un puerto de Wms; (4) el contrato HTTP y de hub de §7. Ninguna referencia de proyecto nueva entre módulos.

## 10. Decisiones pendientes del owner (con recomendación)

1. **D-1 Nombres del contrato en inglés** (`Available`/`Paused`/`OffShift`, `Meal`/`Meeting`/`Break`/`Other`/`Inactivity`, `Automatic`/`Manual`/`Free`,
   `NoSignal`). *Recomiendo sí:* todos los enums de WMS viajan en inglés y la pantalla traduce; mezclar idiomas en el contrato obliga a recordar cuál es cuál.
2. **D-2 Permisos.** El operario usa `wms.document.read` para su estado; el tablero, el tópico `wms:operators` y la configuración usan
   `wms.task.manage`. *Recomiendo reutilizar*, sin permiso nuevo: el estado de los compañeros es dato del supervisor, y un permiso nuevo exige
   constante, política y plantillas de rol. Alternativa: `wms.operator.read` si se quiere separar quién ve el tablero de quién mueve tareas.
3. **D-3 Reglas del motor fijas en código por tipo** (prioridad/vencimiento como `next`, luego carga y tiempo libre; cercanía después). *Recomiendo
   fijas en v1*: el owner pidió el orden, no que el tenant lo edite; hacerlas configurables es una pantalla y un contrato más.
4. **D-4 Plazo de aceptación de una oferta automática: 3 min, fijo.** *Recomiendo 3 min fijo*: cubre sacar el celular del bolsillo al llegar el
   push; 2 min es corto para segundo plano y 5 deja la tarea quieta. Hacerlo por tenant es una columna más si la operación lo pide.
5. **D-5 Cerrar sesión → `OffShift` lo manda la app** en su `LogoutHook` (existe), y si no llega lo cubre «Sin señal». *Recomiendo esto.* La
   alternativa (que el logout del servidor avise a WMS) obliga a que `AuthSessionEndpoints` conozca las membresías del usuario y publique un evento
   que hoy no existe.
6. **D-6 «Entrega FCM» como señal.** El servidor no ve la entrega. *Recomiendo no agregar confirmación de entrega en v1*: la señal es el hub, y la
   reacción del operario (abrir la app o reclamar) cuenta. Consecuencia: un celular en segundo plano más de 10 min sin abrirse queda «Sin señal» y deja
   de recibir ofertas hasta que se abra. Si eso no sirve, la alternativa es un `POST …/me/availability/push-receipt` por push recibido (un request por push, no periódico).
7. **D-7 Resumen del turno en `GET /me/availability` (`shift`)**, que pide Android 1/5 y que el owner no listó (mandó productividad a otra tarjeta).
   *Recomiendo incluirlo* en R1: sale de este mismo historial y de `task_events`, y sin él la pantalla «Terminaste tu turno» no tiene datos.
8. **D-8 Que `next` exija `Available`** (código `wms.availability.not_available`). *Recomiendo sí, como R5, después de desplegar la app con 1/5*:
   antes rompería a quien tenga la versión vieja.
9. **D-9 Quién sale en el tablero:** operarios cuya última bodega es esa, con membresía activa, incluidos los `OffShift`. *Recomiendo esto*; la
   alternativa (sólo los de hoy) necesita «hoy» en la zona de la bodega, que trae la tarjeta de turnos.
10. **D-10 Retención del historial de disponibilidad.** *Recomiendo conservarlo sin purga hasta que la tarjeta de productividad defina la ventana*:
    son pocas filas por operario y día. Si se define plazo, se purga con `WmsHousekeepingWorker`.
11. **D-11 Cambios de arquitectura de §9** (inventario de réplicas, puerto del hub, adaptador SQL de Bootstrapper y el contrato de §7).
    *Recomiendo aprobarlos*: ninguno agrega referencias entre módulos y siguen el molde de `TaskNoticePresence` y `WmsOrderReader`.
12. **D-12 (abierta en R2; resuelta por el owner el 2026-12-01: «lo que sea mejor práctica sin importar el costo») El push de la urgente
    libre va a quien puede actuar.** Con `urgent_free_task_push = WarehouseOperators` (con `Off` no se avisa a nadie, como antes): tipo en
    `Free` → los operarios del tipo (como antes); tipo en `Manual` → los supervisores (`wms.task.manage`); tipo en `Automatic` → igual que
    `Manual` mientras no exista el motor. **Aplicado en R4 (2026-12-01):** con el motor, tipo en `Automatic` → nadie: la oferta al operario
    (transición a `Assigned`, con su campana y su push) ya es el aviso, y un segundo push mandaría a otros a un 204
    (`UrgentFreeAudience.PermissionFor` devuelve `null`). Siempre con `wms.document.read`, nunca el
    actor, mismo evento `wms.task.urgent-free.v1`, misma llave y ningún contrato nuevo; sigue sin campana. Razón: en `Manual` «Siguiente
    tarea» ya no ofrece la tarea (§5.1), así que avisar a los operarios los mandaba a un 204, y no avisar a nadie dejaba una urgente sin
    asignar y sin ningún aviso (una urgente libre no crea campana). No hay alcance por bodega (`member_scopes` vacía): «supervisores de la
    bodega» son hoy los del tenant.

## 11. Entregables fuera de este repo

Por «cada agente trabaja en su repo», al mergear cada rebanada se comenta el contrato final en las tarjetas Android (1/5–4/5) y frontend
(`SdxObgwA`); no se escribe en esos repos. Para Android: llamar `PUT /me/availability` con `OffShift` en `LogoutHook.beforeLogout`, escuchar
`wmsAvailabilityChanged`, leer modos y umbral de `GET /wms/settings`. Para el frontend: suscribirse a `wms:operators:{id}` y releer el tablero.
