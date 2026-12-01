# WMS: el reclamo de una tarea se mantiene vivo por la conexión al hub, sin latido HTTP — diseño (backend)

Fecha: 2026-12-01. Estado: **borrador, espera aprobación del owner** (cambia cuándo se suelta un reclamo, qué deja de hacer la app y un
texto de `MultiReplicaInventory`; §8 y §9).
Repo: `qep-backend`, rama del spec `docs/spec-wms-reclamo-signalr` (desde `develop`, `0751f0e49`). Tarjeta: <https://trello.com/c/mzyMC4M6>
(`[backend]`). Cliente que espera el contrato: <https://trello.com/c/fEMNy13m> (`[android]`). Vecinos:
[`2026-11-30-wms-disponibilidad-del-operario-design.md`](2026-11-30-wms-disponibilidad-del-operario-design.md) (presencia, señal y motor, en
`develop`), [`2026-11-28-wms-tiempo-real-y-push-design.md`](2026-11-28-wms-tiempo-real-y-push-design.md) (hub y avisos) y
[`2026-11-26-wms-tareas-y-operaciones-design.md`](2026-11-26-wms-tareas-y-operaciones-design.md) §6.7 (reclamo, lease, latido).

## 1. Pedido y decisiones ya tomadas

### 1.1 Pedido literal (descripción de la tarjeta)

> **Qué y por qué.** Decisión del owner (2026-11-30): **el reclamo de una tarea no se mantiene con requests periódicos.** Hoy la app hace
> `POST /tasks/{id}/heartbeat` cada 2 min mientras la tarea está en pantalla (`HeartbeatLoop.kt`, y `BellHeartbeat.kt` cuando la campana tapa
> la tarea); el servidor suelta el reclamo tras 15 min sin latido (30 en conteo, `TaskTypePolicy.LeaseDuration`). Se reemplaza por la
> conexión al hub SignalR existente.
>
> **Propuesta.** Mientras el miembro está conectado al hub (presencia existente: `ITaskNoticePresence`, `ValkeyAppMemberPresence`,
> `RealtimePresenceSweeper`), sus reclamos en curso **se consideran vivos**; no hace falta request. Al cerrarse la conexión (app cerrada, en
> segundo plano, sin red), corre el plazo del reclamo como hoy (15 / 30 min) desde la última vez que estuvo conectado o confirmó una línea.
> Si vuelve a conectarse antes, sigue siendo suyo. Confirmar una línea ya renueva el reclamo (se mantiene). El endpoint `heartbeat` queda
> por compatibilidad hasta que la app nueva esté desplegada; luego se retira. Mismo comportamiento ante el barrido (`LeaseExpiresAt`), el
> token del reclamo (`LeaseToken`) y la pérdida del reclamo (aviso al celular).
>
> **A verificar en el spec.** Cómo el barrido de reclamos consulta la presencia sin acoplar Wms a la infraestructura del hub (frontera de
> capas, `ArchitectureTests`). Qué pasa con varios dispositivos del mismo miembro conectados. Cuándo se considera «desconectado» para el
> plazo (cierre del socket vs. barrido de presencia).
>
> **Contrato para el cliente.** Qué deja de hacer la app y qué evento del hub avisa «reclamo perdido».

### 1.2 Decisiones del owner (no se reabren)

| Fecha | Decisión | Fuente |
|---|---|---|
| 2026-11-30 | No hay latido HTTP periódico para mantener el reclamo; se usa la conexión al hub SignalR. | Descripción de la tarjeta |
| 2026-11-30 | El plazo del reclamo tras desconectarse queda **fijo por tipo de tarea, como hoy** (`TaskTypePolicy.LeaseDuration`: 15 min `Move`/`Putaway`/`Replenish`, 30 min `Count`). **No se configura por tenant.** | Comentario del owner en la tarjeta |
| 2026-11-29 | Pausar o salir de turno con una tarea en curso se permite; la tarea sigue siendo suya mientras dure su reclamo. | Spec de disponibilidad §1.2 y §4.3 |

Lo demás lo decido yo y va marcado como **propuesta**; lo que queda para el owner está en §9.

## 2. Alcance y no-alcance

**Entra**
1. Un reclamo `InProgress` cuyo operario está conectado al hub (y no en pausa ni fuera de turno) no vence; el servidor lo renueva solo.
2. El plazo (15 / 30 min) corre desde que el hub ve cerrarse la última conexión del miembro, o desde que pausa o sale de turno.
3. Un aviso en vivo al operario cuando pierde el reclamo por vencimiento o porque otra persona tomó la tarea.
4. Mantener `POST /tasks/{id}/heartbeat` igual mientras haya celulares con la app vieja, y retirarlo después (§7, R2).

**No entra**
- Cambiar el plazo, configurarlo por tenant o por bodega (decisión del owner).
- Reanudar sola, al reconectar, una tarea que el barrido ya devolvió al pool: sigue el camino de hoy (409 `resumable` y `claim`, DA-34).
- La tarea con stock en mano (`NeedsRecovery`, T6): no existe todavía; cuando exista, el barrido la trata como hoy dice el §6.7 del spec de
  tareas.
- Distinguir el celular de la consola web en la presencia del hub (§5.3 y D-1).
- Escribir en `qep-android`: la tarjeta [android] recibe el contrato de §6 como comentario cuando R1 esté en `develop`.

## 3. Estado actual verificado (código de `develop`, `0751f0e49`)

| Qué | Dónde | Hecho |
|---|---|---|
| Plazo por tipo | `src/Modules/Wms/Modules.Wms.Domain/Tasks/TaskTypePolicy.cs:19-26` | 15 min `Move`/`Putaway`/`Replenish`, 30 min `Count`. |
| Reclamar | `WarehouseTask.cs:614-634` (`Claim`) | `InProgress`, `ClaimedByMemberId`, `ClaimedDeviceId`, `LeaseToken` nuevo (o el mismo si la misma persona retoma desde el mismo celular, DA-34) y `Renew`. Limpia `OfferExpiresAt`. |
| Renovar | `WarehouseTask.cs:1035-1040` (`Renew`) | `LeaseExpiresAt = now + LeaseDuration(Type)` y `LastActivityAt = now`. Lo llaman `Claim`, `RenewClaim`, `Heartbeat` y cada acción de línea (`FinishLineWrite`, `:981-991`). |
| Latido | `Modules.Wms.Api/TaskEndpoints.cs:97,145-148`; `Modules.Wms.Application/Tasks/HeartbeatTask.cs:9-40`; `WarehouseTask.cs:652-658` | Política `wms.document.read`; `LockAsync` → `GetAsync` → permiso del tipo → `EnsureActiveLease` → `Heartbeat` (sólo `Renew`: sin versión ni evento) → `TaskLeaseDto { leaseExpiresAt }`. |
| Volver a pedir la tarea en curso | `WarehouseTask.cs:660-684` (`RenewClaim`) | Mismo celular: `Renew` sin evento. Otro celular: token nuevo, versión y evento `Claimed`. Vale con el lease vencido mientras el barrido no haya pasado. |
| Fencing | `WarehouseTask.cs:636-650` (`CheckLease`); `Modules.Wms.Application/Tasks/OperatorTaskGuard.cs:31-41`; `TaskLeaseLostException.cs:7-21` | Token o miembro distinto → `Lost`; `InProgress` → `Valid`; `Ready` o `Assigned` a él → `Resumable`. Fuera de `Valid`, 409 `wms.task.lease_lost` con `resumable`. |
| Barrido | `Modules.Wms.Infrastructure/Workers/TaskLeaseSweeper.cs:10-79`; `WarehouseTaskRepository.cs:474-500` (`LockExpiredAsync`) | Cada `TaskLeaseSweepSeconds` = 60 (`WmsWorkerOptions.cs:48`, `appsettings.json:69`), lotes de 100, `status = 'InProgress' AND lease_expires_at < now`, filtro `KnownTaskValues`, `FOR UPDATE SKIP LOCKED`, sin candado del operario. Aplica `ExpireLease` y guarda por `IWmsUnitOfWork`. Repite mientras un lote venza algo. |
| Vencer | `WarehouseTask.cs:699-713` (`ExpireLease`) | `Ready` (o `Assigned` si tenía asignado), `LeaseExpiresAt = null`, `Version++`, evento `LeaseExpired` sin miembro. **Conserva** `ClaimedByMemberId` y `LeaseToken` (regla `wms.md`): por eso una confirmación tardía reanuda (`ApplyLease`, `:966-979`). |
| Índice | `Migrations/20261126051642_AddWarehouseTasks.cs:186-195` | Índice parcial de `lease_expires_at` con `status = 'InProgress'`; `IX_tasks_member_in_progress` es único por `(tenant_id, claimed_by_member_id)`: a lo sumo una tarea en curso por miembro. |
| «Reclamo perdido» en vivo | `Modules.Wms.Infrastructure/Realtime/WmsTaskNoticePlanner.cs:223-225,242-249`; spec 2026-11-28 §4.2 (tabla, fila `LeaseExpired`) | **No hay aviso al reclamante cuando vence su lease**: `LeaseExpired` sólo va al tópico de la bodega, porque «la app consulta en el latido». Sí hay `wmsTaskChanged { taskId, kind: "Unassigned" }` al reclamante cuando un supervisor la reasigna en curso, y `Held` / `Cancelled` / `LineCancelled` a asignado y reclamante. |
| Observador del hub | `BuildingBlocks.Application/Realtime/IAppMemberConnectionObserver.cs:3-15`; `Bootstrapper/Realtime/AppHub.cs:79-100,124-132,145-168` | `AppHub` llama a cada observador registrado al conectar y, al desconectar, **sólo si este pod ya no tiene otra conexión del miembro** (`!_connections.HasMember`), cada uno en su `try`, con `CancellationToken.None` y `at = IClock.UtcNow`. |
| Observador de Wms | `Modules.Wms.Infrastructure/Realtime/WmsConnectionObserver.cs:18-38`; registro `WmsInfrastructureExtensions.cs:67`; `CompositionRootTests.cs:168` | Estampa `signal_seen_at` en una transacción propia, sólo con fila de disponibilidad en turno. No toca tareas. |
| Presencia para Wms | `Modules.Wms.Application/Availability/IWmsOperatorReachability.cs:8-17`; `Bootstrapper/WmsOperatorReachability.cs:22-37`; `Bootstrapper/Valkey/Presence/ValkeyAppMemberPresence.cs:49-61` | `FindConnectedAsync(tenant, members)` pregunta `IAppMemberPresence.IsConnectedAsync` por miembro. Con `Valkey:Areas:Presence`, el sorted set `qep:rt:online:{tenant}` con ventana de 90 s; **si Valkey falla, responde el registro del pod**, sin lanzar. |
| Barrido de señal (molde) | `Workers/OperatorSignalSweep.cs:13-63`, `OperatorSignalSweeper.cs:10-78` | Lote con `SKIP LOCKED`, pregunta la presencia por tenant, una falla cuenta como «conectado». |
| Pausar o salir | `Modules.Wms.Application/Availability/MyAvailability.cs:149-211` | `task-member:{id}` → `LockForUpdateAsync` de la fila → `Change` → suelta ofertas (`ReleaseOffersAsync`, toma las tareas después). **No toca la tarea en curso** (regla `wms.md`). |
| Réplicas hoy | `k8s/prod-deployment.yaml:11`; `k8s/prod-configMap.yaml:68` | `replicas: 1` y `Valkey__Areas__Presence: "true"`. |
| `MultiReplicaInventory` | `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs:139-144` | `TaskLeaseSweeper` está `Claimed` por `SKIP LOCKED`; `OperatorSignalSweeper` ya declara el requisito de `Valkey:Areas:Presence`. |
| Tablero | `Modules.Wms.Application/Tasks/TaskDtos.cs:188-201` | `Stalled` sale de `LastProgressAt`, **no** de `LastActivityAt` («que el latido renueva aunque el operario no haga nada»). `LastActivityAt` se muestra tal cual. |
| App Android (`qep-android`, rama `develop`, `d9bbb27`, sólo lectura) | `feature-wms/.../tasks/domain/HeartbeatLoop.kt:19-24`; `.../notifications/BellHeartbeat.kt:13-25`; `.../tasks/data/TaskRepository.kt:266-292`; `.../tasks/data/TasksApi.kt:48,208-219`; `core/.../realtime/RealtimeConnection.kt:236-241`; `RealtimeLifecycle.kt:20,77`; `.../tasks/ui/TaskViewModel.kt:160-168`; `LineStepViewModel.kt:171-176` | Latido cada 2 min con la tarea en pantalla y con la campana encima. Ante 409 `resumable` reclama otra vez; con `false`, «perdida». Un error sin código conocido se lee como `Unexpected` y el latido sigue (`Alive`). El hub se cierra en segundo plano (`ProcessLifecycleOwner`, `STARTED`). Cualquier `wmsTaskChanged` con el `taskId` de la tarea abierta (salvo `LocationUnavailable`) hace que la pantalla relea la tarea; `kind` llega como texto libre. |

## 4. Diseño

### 4.1 Cuándo un reclamo está «vivo» (propuesta)

Un reclamo `InProgress` de la persona P está vivo si **P tiene QEP abierto (alguna conexión al hub) y P no está `Paused` ni `OffShift`**.
Sin fila de disponibilidad cuenta como «trabajando», no como `OffShift`: la app vieja (o un operario que no usa «Iniciar turno») no tiene
fila, y sin esta regla su reclamo vencería con la app abierta. El estado se lee de `wms.operator_availability`; la presencia, del puerto
`IWmsOperatorReachability.FindConnectedAsync` que ya existe. **No** se usa `signal_lost_at`: sólo existe para filas en turno y su umbral es
por tenant (2–60 min), mientras el plazo del reclamo es fijo por tipo.

### 4.2 Cuándo corre el plazo: los dos caminos (decisión)

El pedido deja abierto «cierre del socket vs. barrido de presencia». Se usan **los dos**, con papeles distintos:

1. **El cierre del socket fija el plazo exacto.** Un observador nuevo del hub, `WmsClaimConnectionObserver` (`Wms.Infrastructure`, implementa
   el `IAppMemberConnectionObserver` que ya existe, registrado junto a `WmsConnectionObserver`), al **desconectar** la última conexión del pod
   lleva el lease de la tarea en curso de P a `max(lease_expires_at, at + LeaseDuration(tipo))`. Al **conectar** hace lo mismo con su `at`.
   Así el plazo cuenta desde que el hub vio irse a P (app cerrada, segundo plano, o red caída cuando vence el timeout del hub), que es lo que
   pide la tarjeta.
2. **El barrido es la red y el renovador.** Una conexión larga no «late»: si sólo existiera el paso 1, el lease vencería 15 min después de
   conectar aunque P siga con la app abierta. `TaskLeaseSweeper` pasa a tomar las `InProgress` con `lease_expires_at < now + RenewalMargin`
   (5 min, constante, propuesta), pregunta la presencia por tenant y lee la disponibilidad de los reclamantes:
   - **vivo** (§4.1) → `lease_expires_at = now + LeaseDuration` (el lease nunca llega a vencer con P conectado);
   - **no vivo y ya vencido** (`lease_expires_at < now`) → `ExpireLease`, igual que hoy;
   - **no vivo y todavía no vencido** → nada: vence en su hora (la que fijó el paso 1, la última confirmación o la pausa).

Por qué no sólo uno:
- **Sólo el barrido** haría el plazo impreciso: un operario que se desconecta justo antes de una renovación perdería la tarea a los pocos
  minutos, no a los 15.
- **Sólo el socket** no cubre un pod que muere sin `OnDisconnectedAsync` ni la conexión larga. Con la renovación por margen, un pod caído deja
  el lease en `[última renovación + 15]`, es decir, entre ~8 y 15 min después de la caída (5 de margen, 60 s de pasada y 90 s de ventana de
  Valkey); es el peor caso y sólo con un pod que muere.

Costo: una escritura por tarea en curso cada ~10 min (`Move`) o ~25 min (`Count`) mientras P está conectado, más una por conexión y
desconexión. Hoy el latido escribe una cada 2 min por tarea en pantalla.

### 4.3 Dominio

Método nuevo en `WarehouseTask`, propuesta `ExtendLeaseTo(DateTimeOffset at)`:
- sólo con `Status == InProgress` (si no, devuelve `false`: el observador o el barrido llegan tarde y no es un error);
- `LeaseExpiresAt = max(LeaseExpiresAt, at + LeaseDuration(Type))`: **nunca acorta** (una confirmación posterior pudo dejarlo más lejos);
- **sin `Version++` y sin evento**, como el latido (regla `wms.md`: subir la versión dejaría en 412 la pantalla del supervisor);
- **no toca `LastActivityAt`**: estar conectado no es actividad del operario (D-5);
- vale también con el lease ya vencido mientras el barrido no haya pasado (mismo criterio que `RenewClaim`, `WarehouseTask.cs:660-663`):
  quien se reconecta antes del barrido sigue con su tarea.

No cambia `Claim`, `CheckLease`, `ExpireLease`, `ApplyLease` ni el token. El barrido sigue conservando `claimed_by_member_id` y `lease_token`
al vencer: la confirmación tardía y el reclamo con el mismo token (DA-34) funcionan igual.

### 4.4 Repositorio

- `LockRenewableAsync(now, margin, after, limit)` reemplaza a `LockExpiredAsync` en el barrido: `status = 'InProgress' AND lease_expires_at <
  now + margin`, mismo filtro `KnownTaskValues`, `FOR UPDATE SKIP LOCKED`, devuelve `(TenantId, TaskId, ClaimedByMemberId, LeaseExpiresAt)`,
  ordenado por `(lease_expires_at, id)` con keyset (`after`). La pasada recorre por keyset y termina cuando un lote no viene lleno: las filas
  que no cambian (no vivas y no vencidas) volverían en cada lote y un `while (expired > 0)` como el de hoy no termina. Lo sirve el índice
  parcial de `lease_expires_at` que ya existe.
- `LockInProgressOfMemberSkipLockedAsync(tenant, member)` para el observador: la única tarea en curso del miembro (`IX_tasks_member_in_progress`)
  con `FOR UPDATE SKIP LOCKED`. Si otra transacción la tiene (una confirmación, que ya renueva; el barrido, que la renovará o vencerá), se
  salta: el hub no espera.

### 4.5 Varios dispositivos del mismo miembro (decisión, con D-1)

La presencia del hub es **por miembro** (`AppHubConnections` registra conexión → miembro; `IAppMemberPresence` responde por miembro), no por
celular. Propuesta: **cualquier conexión del miembro mantiene vivo su reclamo**, sea el celular que la reclamó, otro celular o la consola web.
- Es coherente con el reclamo, que es de la persona: desde otro celular, `next`/`claim` ya mueven la tarea a ese celular (`RenewClaim`).
- El observador del hub sólo informa la última conexión **del pod**; con dos pods y conexiones en ambos, el cierre en uno estampa un plazo y el
  barrido, que pregunta la presencia compartida, lo sigue renovando mientras quede la otra. Correcto en los dos sentidos.
- Consecuencia que el owner decide (D-1): un supervisor-operario con la consola abierta en el PC mantiene vivo el reclamo de un celular que se
  apagó. Distinguir la consola exigiría que el cliente declare su tipo al conectarse; hoy Android manda `X-Qep-Client: web`
  (`RealtimeConnection.kt:231`), igual que la consola, así que no hay con qué distinguirlo sin cambiar a los dos clientes.

### 4.6 La conexión cae y vuelve antes del plazo

- Cae: el observador fija `lease = max(lease, at + plazo)`.
- Vuelve antes de `lease_expires_at`: el observador al conectar y el barrido renuevan; la tarea nunca dejó de ser suya, sin evento ni versión.
- Vuelve después del plazo pero antes de que pase el barrido (hasta 60 s): `ExtendLeaseTo` todavía ve `InProgress` y renueva. Sigue siendo
  suya.
- Vuelve después del barrido: la tarea está `Ready`/`Assigned` con su token conservado. La app la revalida al reconectar (`Resynced`) y ante su
  siguiente acción recibe 409 `resumable: true` y la reclama otra vez (camino de hoy). Además recibe el aviso de §6.2 si alguna conexión suya
  estaba viva cuando venció.

### 4.7 Pausar y salir de turno (decisión, sobre lo ya decidido)

La disponibilidad dice que pausar o salir no suelta la tarea: «sigue siendo suya mientras dure su reclamo». Con el latido, una pausa con la app
abierta en otra pantalla dejaba vencer el reclamo; con el hub, la app sigue conectada en la pausa y el reclamo no vencería nunca. Para conservar
lo decidido:
- `ChangeMyAvailabilityHandler`, cuando el cambio efectivo deja a P en `Paused` u `OffShift`, lleva el lease de su tarea en curso a
  `max(lease, changedAt + LeaseDuration)`: **el plazo cuenta desde la pausa**, exacto. Es `ExtendLeaseTo`, no un `Unclaim` (la regla de `wms.md`
  prohíbe soltarla, no renovarla). Orden de candados: `task-member` → fila de disponibilidad → tarea, el que ya fija `wms.md` para este
  handler.
- Mientras siga `Paused`/`OffShift`, el barrido no la renueva aunque esté conectado (§4.1) y vence en su hora.
- Si vuelve a `Available` antes de vencer, el barrido vuelve a renovarla en la siguiente pasada (está dentro del margen o lo estará). No hace
  falta tocar la tarea en ese `PUT`.
- El cierre de turno del sistema (tarjeta `lnJPO3e6`) pasa por la misma puerta (`OperatorAvailability.Change` con `Source = System`) y hereda
  lo mismo si lo hace por el handler; si lo hace por otro camino, tiene que llamar a `ExtendLeaseTo` igual (regla nueva para `wms.md`).

### 4.8 «Sin señal» y el motor

- `NoSignal` (10 min por defecto, por tenant) y el plazo del reclamo (15 / 30 min) son independientes: el primero saca al operario de la
  elegibilidad del motor, el segundo suelta su tarea. Un operario sin señal con una tarea en curso la pierde a los 15 (o 30) min de
  desconectarse, no a los 10.
- El motor (R4) no cambia: una tarea que vence y queda `Ready` despierta la bodega por `WmsAssignmentWakeupPlanner` (transición a libre), y
  un reclamante que pierde su tarea en curso despierta la suya (`workerBefore != workerNow`), igual que hoy.
- `ExtendLeaseTo` no cambia estado ni asignado: no despierta al motor ni avisa a nadie (la instantánea no cambia y no hay eventos).

### 4.9 Multi-réplica y Valkey

- Con más de una réplica, **«conectado» exige `Valkey:Areas:Presence`**, el mismo requisito que ya tienen la señal, el motor y el push. Sin
  el área, el barrido pregunta la presencia del pod que lo corre y **vencería el reclamo de un operario conectado a otro pod** mientras
  trabaja: es una regresión frente al latido. Hoy producción tiene `replicas: 1` y el área prendida (`k8s/prod-*.yaml`).
- `ValkeyAppMemberPresence` no lanza si Valkey falla: responde con el registro del pod. Con varias réplicas y Valkey caído, el riesgo anterior
  existe por la duración de la caída. Se acepta y se documenta, igual que la señal.
- Si `FindConnectedAsync` lanza (no debería), el barrido **ni vence ni renueva** los reclamos de ese tenant en esa pasada y lo registra con
  `Warning` (sólo ids): vencer el reclamo de alguien que quizá está trabajando es peor que vencerlo una pasada tarde. Es el criterio de
  `OperatorSignalSweep` (una falla cuenta como «conectado»), sin escribir.
- El texto de `TaskLeaseSweeper` en `MultiReplicaInventory` pasa a decir que depende de la presencia compartida (como `OperatorSignalSweeper`).
  La clasificación sigue `Claimed`.

### 4.10 Candados, idempotencia y orden

| Camino | Candados | Notas |
|---|---|---|
| Barrido | filas de tareas con `FOR UPDATE SKIP LOCKED` (sin `task-member`, como hoy); la disponibilidad se lee sin candado | Nunca espera: no forma ciclo con `next`, `claim`, el motor ni el `PUT`. Dos réplicas se reparten filas. |
| Observador del hub | sólo la tarea en curso, `SKIP LOCKED`, en transacción propia | No espera a nadie; su propio `try` en `AppHub`. Separado de `WmsConnectionObserver` para que una falla en uno no deshaga el otro. |
| `PUT /me/availability` | `task-member` → fila de disponibilidad → tarea (`LockAsync` antes de `GetAsync`) | El orden de `wms.md`. |
| Confirmar / `next` / `claim` / motor | sin cambio | `Renew` y `ExtendLeaseTo` sólo mueven `lease_expires_at` hacia adelante: el orden de dos escrituras no importa. |

`ExtendLeaseTo` es idempotente (máximo); `ExpireLease` ya lo era (`ExpiringTwiceChangesNothingTheSecondTime`). Todos guardan por
`IWmsUnitOfWork`, así que lo en vivo sale de la unidad de trabajo (regla `wms.md`) y ningún camino queda mudo.

### 4.11 Capas y `ArchitectureTests`

- Wms no conoce el hub: el observador implementa el puerto de `BuildingBlocks.Application.Realtime` que ya existe y el barrido usa
  `IWmsOperatorReachability`, cuyo adaptador ya vive en Bootstrapper. **Ninguna referencia de proyecto nueva**, ningún puerto nuevo.
- `WmsLayerTests` no cambia. Cambian dos archivos de `tests/ArchitectureTests/`: `CompositionRootTests` (registra el observador nuevo, como
  la línea 168 hace con `WmsConnectionObserver`) y el texto de `MultiReplicaInventory` (§4.9). Son pruebas de arquitectura modificadas: piden
  la autorización del owner (D-4).

## 5. Qué cambia para cada actor

| Situación | Hoy | Con este diseño |
|---|---|---|
| App abierta en la tarea | Latido cada 2 min | Nada; el barrido renueva |
| Campana encima de la tarea | `BellHeartbeat` | Nada |
| App abierta en otra pantalla (lista, campana, ajustes) | Sin latido: vence a los 15 min | Sigue viva (está conectada) |
| App en segundo plano o cerrada | Vence 13–15 min después del último latido | Vence 15 min después del cierre del socket |
| Sin red | Igual que arriba, con la cola offline | Vence 15 min después de que el hub detecte el corte (timeout del hub) |
| Pausa / fin de turno con tarea en curso | Vence si la tarea no está en pantalla | Vence 15 min después del cambio, conectado o no |
| Confirmar una línea | Renueva | Renueva (sin cambio) |
| App vieja que sigue latiendo | — | El latido renueva como hoy; no estorba |

## 6. Contrato para el cliente

### 6.1 Qué deja de hacer la app

- Quitar `HeartbeatLoop` y `BellHeartbeat` y la llamada `POST /tasks/{id}/heartbeat`. Mantener la conexión al hub mientras la app esté en
  primer plano (ya lo hace `RealtimeLifecycle`).
- Ninguna llamada nueva. No hay que mandar nada al pausar ni al reconectar (el `PUT /me/availability` de siempre basta).
- `leaseExpiresAt` del `TaskDto` sigue viniendo, pero deja de servir para programar nada en el cliente: el servidor lo corre solo.

### 6.2 Cómo se entera de que perdió el reclamo

- **En vivo (nuevo):** `wmsTaskChanged { taskId, kind }` al grupo del miembro (todas sus conexiones), en dos transiciones que hoy no avisan:
  - `kind: "LeaseExpired"` cuando el barrido vence su lease (`InProgress` → `Ready`/`Assigned`), al que la tenía reclamada;
  - `kind: "Claimed"` cuando otra persona reclama una tarea cuyo reclamo vencido conservaba él (ahí deja de ser reanudable).

  Los `kind` son nombres de `TaskEventKind` que ya existen; ningún evento nuevo del hub. Sólo en vivo, sin campana ni push (lo en curso no
  va a la campana, spec 2026-11-28 §4.2). Lo emite `WmsTaskNoticePlanner` por transición, como los demás.
- **Al reconectar:** la app ya relee la tarea abierta con `Resynced` (`TaskViewModel.kt:160-168`). Es el camino principal: el aviso en vivo
  sólo llega si alguna conexión del miembro estaba viva cuando venció (otra pestaña o celular, o un pod que no lo vio irse).
- **En la siguiente acción:** 409 `wms.task.lease_lost` con `resumable`, sin cambio. `ClaimLossStore` y el descarte de confirmaciones siguen
  igual.
- **Ya existentes, sin cambio:** `Unassigned` (reasignada en curso), `Held`, `Cancelled`, `LineCancelled`.

Compatibilidad: la app desplegada relee la tarea ante cualquier `wmsTaskChanged` con su `taskId` salvo `LocationUnavailable`
(`TaskViewModel.kt:163-167`, `LineStepViewModel.kt:173-175`), y `ShiftViewModel` sólo actúa con `Assigned`: los dos `kind` nuevos no rompen
nada.

### 6.3 La app vieja que sigue latiendo

- **R1:** `POST /tasks/{id}/heartbeat` queda **idéntico** (ruta, política, cuerpo, `200 { leaseExpiresAt }`, 404 `wms.task.not_found`, 409
  `wms.task.lease_lost` con `resumable`, 403). Se suma un log `Information` por llamada con tenant y tarea (sólo ids) para medir cuándo deja de
  usarse.
- **R2 (retiro):** se borran la ruta, `HeartbeatTaskCommand`/`Handler`, `HeartbeatTaskRequest`, `TaskLeaseDto` (sólo lo usa el latido,
  `TaskDtos.cs:235`), `WarehouseTask.Heartbeat`, su registro en `QepServiceCollectionExtensions.cs:1437-1438` y sus pruebas; la regla «`Heartbeat`
  no sube `version`» de `wms.md` se reescribe para `ExtendLeaseTo`. Una app vieja que llame después recibe el 404 de ruta: no trae el código
  `wms.task.not_found`, así que la app lo lee como `Unexpected` y su bucle sigue como `Alive` (`TasksApi.kt:208-219`,
  `TaskRepository.kt:280-290`): no reclama ni rompe nada, y su reclamo lo mantiene el hub si esa versión se conecta. Cuándo: D-3.

### 6.4 Códigos de error

Ninguno nuevo. `wms.task.lease_lost` (409, `resumable`) y `wms.task.not_found` (404) siguen como están. Tenant en doble capa sin cambio
(ruta + handler, 403 `authorization.denied`, nunca 404). No hay validación nueva (no hay cuerpo nuevo).

## 7. Pruebas y rebanadas

### 7.1 Pruebas por capa

- **Unitarias de dominio** (`Modules.Wms.UnitTests/Tasks`): `ExtendLeaseToNeverShortensTheLease`, `ExtendLeaseToUsesTheLeaseOfTheType`
  (30 min en `Count`), `ExtendLeaseToDoesNotBumpTheVersionNorRecord`, `ExtendLeaseToDoesNotTouchLastActivity`,
  `ExtendLeaseToOutsideInProgressChangesNothing`, `ExtendLeaseToAnExpiredButUnsweptLeaseKeepsTheTask`.
- **Unitarias del planificador** (`WmsTaskNoticePlannerTests`): `LeaseExpiredNotifiesTheClaimantLive`,
  `AClaimBySomeoneElseNotifiesTheFormerClaimant`, `ExtendingTheLeaseNotifiesNobody`, `LeaseExpiredStillTouchesTheWarehouseTopic`.
- **Unitarias del barrido** (con dobles, como `OperatorSignalSweep`): `AConnectedClaimerIsRenewedNotExpired`,
  `ADisconnectedClaimerExpiresOnlyPastItsLease`, `APausedConnectedClaimerIsNotRenewed`, `AnOffShiftConnectedClaimerIsNotRenewed`,
  `AClaimerWithoutAvailabilityRowCountsAsWorking`, `APresenceFailureNeitherExpiresNorRenews`, `APassOverAFullBatchOfUntouchedRowsEnds`.
- **Unitarias del observador**: `DisconnectStampsTheLeaseFromThatMoment`, `ConnectExtendsTheLease`, `ALockedTaskIsSkipped`,
  `APausedMemberDisconnectingDoesNotExtend`, `AMemberWithoutTaskCostsOneRead`.
- **Integración** (`Modules.Wms.IntegrationTests`, `WmsApiHarness` + `MigratedPostgres`, las de hub con `WmsRealtimeHarness`, filtradas por
  nombre mientras se itera): `AConnectedOperatorKeepsTheTaskPastTheLease` (reloj +16 min, barrido, sigue `InProgress`),
  `ClosingTheConnectionStartsTheLeaseFromThatMoment`, `ReconnectingBeforeTheLeaseKeepsTheTask`, `ReconnectingAfterTheSweepGets409Resumable`,
  `TheClaimantHearsLeaseExpiredOnAnotherConnection`, `PausingStartsTheLeaseEvenConnected`, `BackToAvailableBeforeTheLeaseKeepsTheTask`,
  `TheOldHeartbeatStillAnswers200`, `AConfirmationStillRenews`; y el adaptador real de presencia con el hub de la prueba conectado. Las
  clases que hoy barren (`TaskLeaseSweeperTests`, `TaskOperatorApiTests`, `TaskSyncConflictApiTests`, `TaskShortApiTests`, `PutawayClaimTests`,
  `WmsRealtimeTests`, `WmsUnitOfWorkRealtimeTests`, `TaskForwardCompatibilityTests`) siguen verdes sin cambio mientras el reclamante no esté
  conectado; las que conectan al reclamante al hub (`WmsRealtimeTests`) se revisan una por una.
- **Arquitectura**: `CompositionRootTests` registra `WmsClaimConnectionObserver`; texto de `MultiReplicaInventory` (D-4). `WmsLayerTests`
  sin cambio.

### 7.2 Rebanadas (cada una desplegable sola)

| # | Rebanada | Tamaño | Destraba |
|---|---|---|---|
| R1 | `ExtendLeaseTo`; barrido que renueva a los conectados y vence sólo a los demás (keyset); `WmsClaimConnectionObserver`; plazo desde la pausa en `PUT /me/availability`; avisos en vivo `LeaseExpired`/`Claimed`; log de uso del latido. El endpoint `heartbeat` no cambia. Reglas en `wms.md` y la línea del observador en `infra-valkey-sesiones.md`. | M (~2 días) | Android `fEMNy13m`: con R1 desplegado en producción, la app nueva puede quitar `HeartbeatLoop` y `BellHeartbeat`. |
| R2 | Retirar `POST /tasks/{id}/heartbeat` y todo lo que sólo él usa (§6.3). | XS (~2 h) | Nada; limpia. Va cuando D-3 lo diga. |

Orden de despliegue: R1 en producción → app Android nueva → (D-3) → R2. Desplegar la app nueva **antes** de R1 dejaría vencer los reclamos a
los 15 min con la app abierta.

## 8. Riesgos

- **Más de una réplica sin `Valkey:Areas:Presence`** vence reclamos de operarios conectados a otro pod (§4.9). Mitigación: el requisito ya
  existe para señal, motor y push; R1 lo suma a la regla y al texto de `MultiReplicaInventory`.
- **Pod que muere sin `OnDisconnectedAsync`**: el plazo efectivo baja a ~8–15 min (§4.2). Sólo ante la caída de un pod.
- **Timeout del hub**: con red caída (no cierre limpio), el servidor ve la desconexión al vencer el timeout de SignalR; no hay
  `ClientTimeoutInterval` en el código, así que rige el valor por defecto del framework (la regla de `wms.md` lo da como 30 s). El plazo cuenta
  desde ahí.
- **Consola web abierta**: mantiene vivo el reclamo del celular de la misma persona (D-1).
- **`LastActivityAt` del tablero** deja de moverse con el celular en pantalla; sólo con reclamar y confirmar (D-5). `Stalled` no cambia
  (sale de `LastProgressAt`).
- **Escrituras del observador**: cada conexión y desconexión de un operario con tarea en curso es una escritura más. Un celular que reconecta
  en bucle escribe en cada vuelta; el `SKIP LOCKED` evita que el hub espere. Si se mide alto, se pone un mínimo entre escrituras por pod.
- **Apps instaladas sin el cliente del hub**: si alguna versión en uso latía pero no se conectaba al hub, tras R2 (no tras R1) su reclamo
  vencería a los 15 min con la app abierta. Por eso R2 espera a D-3.

## 9. Decisiones pendientes del owner (con recomendación)

1. **D-1 Cualquier conexión del miembro mantiene vivo su reclamo**, incluida la consola web y otro celular. *Recomiendo sí*: el reclamo es de
   la persona (otro celular ya puede tomarle la tarea con `next`), y separar la consola exige cambiar los dos clientes porque Android se
   identifica como `web`. Alternativa: sólo cuenta la conexión del celular que reclamó, con un identificador de dispositivo al conectarse al
   hub (cambio en hub, Android y frontend).
2. **D-3 Cuándo se retira `heartbeat` (R2).** *Recomiendo* retirarlo cuando la versión de Android sin latido esté en todos los celulares de
   bodega **y** el log de R1 muestre cero llamadas durante 7 días seguidos. Tras el retiro, una app vieja recibe un 404 que ignora (§6.3).
3. **D-4 Cambios de arquitectura**: un segundo `IAppMemberConnectionObserver` de Wms (puerto existente, sin referencias nuevas), el texto de
   `TaskLeaseSweeper` en `MultiReplicaInventory`, la aserción en `CompositionRootTests` y el cambio de contrato de §6 (cuándo se suelta un
   reclamo y dos `kind` en vivo). *Recomiendo aprobarlos*: siguen el molde de R3 de la disponibilidad.
4. **D-5 Renovar por conexión no mueve `LastActivityAt`.** El tablero deja de ver «el celular tiene la tarea en pantalla» y ve sólo acciones.
   *Recomiendo no moverlo*: estar conectado no es trabajar, y moverlo cada renovación lo volvería «hace menos de 10 min» para todos los
   conectados. Alternativa: moverlo en cada renovación, como hacía el latido.

No hay D-2: el plazo fijo por tipo, que sería la segunda, ya lo decidió el owner el 2026-11-30.

## 10. Entregables fuera de este repo

Al mergear R1 a `develop` se comenta en la tarjeta [android] `fEMNy13m` el contrato final de §6 (qué deja de hacer, los dos `kind` de
`wmsTaskChanged`, que el latido sigue respondiendo hasta R2 y el orden de despliegue de §7.2). No se escribe en `qep-android`.
