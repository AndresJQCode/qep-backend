# WMS: tiempo real, avisos de tareas y push (FCM) — diseño (backend)

Fecha: 2026-11-28. Estado: **aprobado por el owner el 2026-11-28** («el resto de decisiones apruebo tus recomendaciones»; el
proyecto de Firebase ya existe): las doce decisiones de §9 quedan como se recomendaron, incluidos los cambios de arquitectura de §7. Repo: `qep-backend`, rama `feature/wms-realtime-fcm`.
Tarjeta de Trello: <https://trello.com/c/B2w1bi9b> (`[backend]`). Cierra además la brecha **G-10** (tablero en vivo) de
[`2026-11-27-wms-brechas-consola-bloque-1-design.md`](2026-11-27-wms-brechas-consola-bloque-1-design.md), que esa tarjeta pidió construir aquí.
Hermano del spec de la app: `qep-android/docs/superpowers/specs/2026-11-27-wms-tiempo-real-y-push-design.md` (rama `feature/wms-realtime`,
§6, §7 y §8b), que fija lo que el celular necesita; este documento fija lo que el backend ofrece.

## 1. Intención

Hoy el WMS no publica nada por el hub: el operario se entera de que le asignaron, le quitaron, retuvieron o cancelaron una tarea
cuando la app vuelve a consultar, y el supervisor ve un tablero (`GET /tasks/summary`) que sólo se refresca recargando. Esta tarjeta
agrega cuatro cosas, en este orden:

1. **En vivo por el `AppHub`:** `wmsTaskChanged` al miembro afectado y `wmsWarehouseTasksChanged` al tópico de la bodega (la app del
   operario y el tablero de la consola, G-10).
2. **Campana:** tres `kind` nuevos (`WmsTaskAssigned`, `WmsTaskUnassigned`, `WmsTaskUrgent`).
3. **Registro de dispositivos** por membresía.
4. **Push FCM** sólo de datos, cuando el miembro no está conectado, más el ajuste por tenant para una tarea urgente **sin asignar**.

## 2. Metas, no metas y antimetas

**Metas**
- Todo cambio de una tarea que el operario o el supervisor deban ver sale del **mismo punto**, no de cada handler.
- Un aviso se emite **después del commit** y nunca rompe la escritura que lo originó.
- La campana y el push de un mismo hecho comparten `notificationId`: la app deduplica por él (spec Android §9).
- Un dispositivo se registra por `installationId`; nunca se envía a un dispositivo registrado a otra membresía.

**No metas (v1)**
- `LocationUnavailable` (ubicación bloqueada o en conteo): ver D-7, propongo dejarlo a una segunda etapa.
- iOS, preferencias por tipo de aviso, horario de silencio, Web Push.
- Eventos en vivo de novedades (`incidents`) y de ajustes: el tablero trae `openIncidents`, pero esta tarjeta sólo cubre tareas (D-6).
- Otro tipo de aviso con push (Soporte, HR): el registro de dispositivos queda genérico, pero sólo WMS lo usa.

**Antimetas**
- Que un evento en vivo o un push lleve datos de negocio (cantidades, productos, ubicaciones, nombres): sólo ids y tipo. El
  `taskNumber` viaja en la campana (inmutable, ya autorizada por HTTP), nunca en el push ni en el hub.
- Que el backend decida por el cliente: el evento sólo dice «cambió», la app vuelve a consultar con su propia autorización.
- Que un fallo de FCM, del hub o de Valkey haga fallar una acción del operario.

## 3. Lo que ya existe (verificado en el código de esta rama)

| Qué | Dónde | Hecho |
|---|---|---|
| Hub global | `src/Bootstrapper/Realtime/AppHub.cs`, ruta `/api/v1/hubs/app` (`AppRealtimeExtensions.HubPath`) | Cada conexión entra sola al grupo `RealtimeTopics.MemberGroupOf` = `{tenant:D}:@member:{miembro:D}`; los demás tópicos se piden con `Subscribe(topic)`. `Subscribe` lanza `HubException(authorizer.ForbiddenCode)`; tope `RealtimeTopics.MaxPerConnection` = 50 y `MaxLength` = 200. |
| Publicadores | `BuildingBlocks.Application/Realtime/IRealtimePublisher.cs` y `IRealtimeMemberPublisher.cs`; `Bootstrapper/Realtime/PgRealtimePublisher.cs` | Los dos son el mismo `pg_notify('qep_realtime')`, cruzan pods, «se llaman después del commit, nunca lanzan, el payload lleva ids». El hub envía `envelope.Kind` como nombre del método y el payload en camelCase (`JsonSerializerDefaults.Web`): coincide con `target.on("wmsTaskChanged")` de la app. |
| Patrón de notificador después del commit | `Support.Infrastructure/SupportRealtimeNotifier.cs` (`ISupportRealtime`, que llaman los handlers tras guardar) | Un `try` por publicación, log sólo con ids. |
| Autorizadores de tópico | `IRealtimeTopicAuthorizer` (`Prefix`, `ForbiddenCode`, `CanSubscribeAsync`, `CanSetPresenceAsync`); `Support.Api/SupportRealtimeAuthorizer.cs`, registrado en `QepServiceCollectionExtensions.cs:2844`; `CompositionRootTests.NoAuthorizerPrefixStartsWithAt` | El prefijo de un tópico es lo anterior al primer `:` (`RealtimeTopics.PrefixOf`): `wms:warehouse:{id}` da `wms`. No hay autorizador de `wms` hoy. |
| Historia de tareas | `Modules.Wms.Domain/Tasks/WarehouseTask.cs` (`Record(...)` agrega un `WarehouseTaskEvent`), `TaskEventKind` (`Created, Published, Held, Assigned, Unassigned, Claimed, Unclaimed, LeaseExpired, LeaseResumed, PriorityChanged, LineConfirmed, LineShort, LineCancelled, Completed, Cancelled`) | **No hay eventos de dominio ni outbox de tareas**: `task_events` es historia, no un bus. El evento no lleva a quién se asignó (`MemberId` es quien actuó; `Detail` es el motivo) ni la bandera `urgent` (está en la tarea). |
| Quién cambia tareas | `SupervisorTaskRunner.RunAsync`, `OperatorLineRunner`, `ClaimTask`/`UnclaimTask`/`NextTask`, `TaskLeaseSweeper` (worker), `CreateMoveTask` y `ReportIncident` (llaman `FlushAsync`) | Todos guardan por `IWmsUnitOfWork` (`WmsUnitOfWork.SaveChangesAsync`, que commitea la transacción). |
| Outbox de Wms hacia Notifications | `WmsEventPublisher` (`Add` → `WmsOutboxMessage`, tabla `platform.outbox_messages`), `WmsInAppConsumer` (`wms.inventory.event-stopped.v1`) | Precedente: el productor resuelve los destinatarios y escribe **un mensaje por miembro**; Notifications no mira roles. La clave de deduplicación es del hecho, no del mensaje. `InAppOutboxConsumer.MaxEventAge` = 24 h. |
| Campana | `InAppNotificationKind` (guardado por nombre, `varchar(64)`, sin `CHECK`), `InAppNotificationMapper.KeysOf` (claves por `kind`, siempre presentes y `null` explícito), `InAppNotificationWriter` (publica `notificationsChanged { notificationId }` tras el commit), rutas `GET/POST /api/v1/tenants/{tenantId}/notifications/...` sólo con sesión | `MarkResourceNotificationsRead` valida `kind` con `Enum.GetNames<InAppNotificationKind>()`: un `kind` nuevo ya es válido ahí. |
| Presencia | `ITaskNoticePresence` (Notifications.Application) ← `Bootstrapper/TaskNoticePresence.cs` ← `IAppMemberPresence` (`LocalAppMemberPresence` por pod, o `ValkeyAppMemberPresence` con `Valkey:Areas:Presence`) | Una falla al preguntar cuenta como «no conectado» (precedente de `TaskNoticeEscalationProcessor`). |
| Escalado de avisos | `TaskNoticeEscalationProcessor`, `TaskNoticeEscalationWorker` | Fila en la misma transacción que la entrada de la campana (`OnInsertedAsync`, `ON CONFLICT DO NOTHING`), reclamo con `FOR UPDATE SKIP LOCKED` y `claimed_until`, re-chequeo justo antes de enviar, un intento contado al reclamar. Es el molde del push. |
| Proveedor externo | `IEmailChannel` + `InfobipEmailChannel` (`HttpClient`), `NotificationsOptions` + `NotificationsOptionsValidator` (en `Production` rechaza `log`), `ConfigurationExampleTests` | Los secretos van por user-secrets / secreto del despliegue; ver README § «Secretos de usuario». |
| Permisos de operario | `TaskEndpoints`: `/tasks/mine`, `/tasks/next` y todas las acciones del operario piden `WmsPermissions.DocumentRead`; el tablero `GET /tasks/summary` también. `TaskTypePermissions.For(type)` (`PutawayPerform` para `Move`, `CountPerform` para `Count`) | `WmsAuthorization.EnsureAsync` recibe `ownerId` y `warehouseId` pero **no los usa** (sólo tenant, permiso y módulo); `wms.member_scopes` existe vacía y «nadie la lee». **No hay permiso por bodega.** |
| «Mis tareas» | `WarehouseTaskRepository.ListAssignedToAsync` | Sólo `Status == Assigned`: una tarea asignada pero `Planned` no la ve el operario hasta publicarla. |
| Ajustes por tenant | Ninguno en Wms. Precedentes en otros módulos: `SchedulingSettings : VersionedEntity`, `ServiceContractsSettings`, `SiigoSettings`, `Support` (`ISupportSettingsRepository`) | Una fila por tenant con `version`. |

## 4. Diseño

### 4.1 Un solo punto de emisión: `WmsUnitOfWork`

Como las tareas no tienen bus, hay dos formas de saber «la tarea cambió»:

| | Cómo | Riesgo |
|---|---|---|
| **A (propuesta)** | `WmsUnitOfWork` mira, antes de cada guardado, los `WarehouseTaskEvent` agregados y los cambios de la `WarehouseTask` en el `ChangeTracker`; escribe los mensajes de outbox **en la misma transacción** y publica en vivo **sólo después del commit**. | Es lógica de infraestructura que lee el estado anterior de la tarea (`OriginalValue`); hay que probarla camino por camino. |
| B | Cada handler llama a un puerto `IWmsTaskNotices` tras guardar. | Hay al menos seis caminos (supervisor, operario, reclamo, barrido, `CreateMoveTask`, `ReportIncident`); uno que se olvide queda mudo **sin error**, como pasa con `TaskClosedNotifier`. |

Se propone **A**. Reglas de diseño:
- **Estado anterior por UoW, no por guardado.** `FlushAsync` guarda sin commitear (lo usan `CreateMoveTask` y `ReportIncident`), y tras un
  guardado EF reinicia los valores originales. La primera vez que el UoW ve una tarea guarda una instantánea (`Status`,
  `AssignedMemberId`, `ClaimedByMemberId`, `Urgent`, `WarehouseId`) y la compara con el estado final **al commit**.
- **Lo en vivo sólo tras el commit.** `SaveChangesAsync` publica después de `CommitAsync`; si la transacción se deshace (o se dispone sin
  guardar), los avisos pendientes se descartan. Sin transacción explícita, publica tras el `SaveChanges`.
- **Fallar callando, con log de ids.** Un `try` por publicación, como `SupportRealtimeNotifier`. El outbox, en cambio, sí es parte de la
  transacción: si no se puede escribir, la acción falla (es atómico con el cambio, como el resto del outbox de Wms).
- **Sin referencia nueva entre módulos.** `Wms.Infrastructure` ya referencia `BuildingBlocks.Application`, donde viven
  `IRealtimePublisher` e `IRealtimeMemberPublisher`; no hace falta un puerto nuevo hacia Bootstrapper.

### 4.2 Qué se avisa y a quién (por transición de estado, no por tipo de evento)

El criterio es la **transición** entre la instantánea y el estado final, porque `Assigned` sobre una tarea `Planned` no la deja visible y
`Unassigned` no cubre la reasignación. «Mine» lista sólo `Status = Assigned` (§3), así que el aviso de «te asignaron» se emite cuando la
tarea **queda** `Assigned` para ese miembro.

| Transición (antes → después) | En vivo `wmsTaskChanged { taskId, kind }` | Campana + push | Tópico de bodega |
|---|---|---|---|
| Queda `Assigned` a X (venía de otro estado u otro asignado) | a X, `Assigned` | **sí** (`WmsTaskAssigned`) | sí |
| Deja de estar `Assigned` a X **sin haber empezado** (`Unassign`, o reasignada a Y) | a X, `Unassigned` | **sí** (`WmsTaskUnassigned`) | sí |
| Reasignada estando `InProgress` (el operario que la tenía pierde el lease) | al que la reclamó, `Unassigned` | no (spec Android §6: lo en curso no va a la campana) | sí |
| `Held` o `Cancelled` | al asignado y al que la reclamó (antes de que `ClearClaim` los borre: de ahí la instantánea), `Held` / `Cancelled` | no | sí |
| `LineCancelled` | al asignado y al que la reclamó, `LineCancelled` | no | sí |
| `PriorityChanged` con `Urgent` de `false` a `true` y la tarea `Assigned` | al asignado, `PriorityChanged` | **sí** (`WmsTaskUrgent`) | sí |
| Igual, con la tarea libre (`Ready`, sin asignado) | no | **sólo push**, según el ajuste (§4.7) | sí |
| `Created`, `Published`, `Claimed`, `Unclaimed`, `LeaseExpired`, `Completed` | no (la app consulta en el latido) | no | sí (D-6) |
| `LineConfirmed`, `LineShort`, `LeaseResumed` | no | no | **no** (ruido de avance; el tablero sondea el avance, D-6) |

Notas:
- Un `Urgent` que no cambia (prioridad sube pero ya era urgente) no avisa. Una urgente `Planned` o `InProgress` no avisa a nadie por la
  campana (no está disponible, o ya la está trabajando alguien).
- Un `Assigned` que se repite al mismo miembro sobre una tarea ya `Assigned` a él no avisa (no hay transición).
- `kind` en vivo usa los nombres de `TaskEventKind` que la app ya espera (`Assigned|Unassigned|Held|Cancelled|LineCancelled|PriorityChanged`).
  El `kind` de la campana y del push usa los de la campana (`WmsTask*`). Es lo que la app ya implementa (`NotificationText.kt`, `PushMessage.kt`).

### 4.3 En vivo: eventos, tópico y autorizador

- **`wmsTaskChanged { taskId, kind }`** por `IRealtimeMemberPublisher.PublishToMemberAsync(tenantId, memberId, "wmsTaskChanged", …)`: llega a
  todas las pestañas y celulares del miembro, en todos los pods.
- **Tópico `wms:warehouse:{warehouseId}`** y **`wmsWarehouseTasksChanged { warehouseId }`** por `IRealtimePublisher.PublishAsync`.
  - **Autorizador `WmsRealtimeAuthorizer`**, prefijo `wms`, `ForbiddenCode = "wms.realtime.topic_forbidden"`, **scoped** (lee por llamada), en `Modules.Wms.Api` como el de Soporte.
    `CanSubscribeAsync` exige: el tópico bien formado (`wms:warehouse:{guid}`), módulo `wms` prendido (misma regla que `TenantModuleGuard`:
    un tenant sin fila, el stub de desarrollo, no se niega), `WmsPermissions.DocumentRead` del miembro **ahora** (se resuelve de la base,
    no de claims, porque el `Subscribe` llega mucho después del apretón) y que la bodega sea **del tenant de la conexión** (si no, es lo
    mismo que no existir: se rechaza con el mismo código, nunca un 404 que confirme que existe en otro tenant).
  - `CanSetPresenceAsync` devuelve siempre `false`: no hay presencia en este tópico (el hub ya lo rechaza si `RealtimePresence.Applies` es falso).
  - **Para no romper `ApplicationOnlyReferencesTenancyAmongTheModules` ni agregar una referencia de proyecto nueva a `Wms.Api`**, la
    decisión vive en un servicio de `Wms.Application` (`WmsRealtimeAccess`: `ITenantModules` + `IWmsMemberDirectory.CanPerformAsync` + una
    consulta liviana `IWarehouseRepository.ExistsAsync(tenantId, warehouseId)`, nueva, porque `GetAsync` carga el árbol entero de
    ubicaciones) y el autorizador de `Wms.Api` sólo la llama. Se registra con `AddWmsRealtimeAuthorizer`, como `AddSupportRealtimeAuthorizer`.
- **Agrupación en ráfaga.** (1) Una vez por bodega y por commit (varias tareas de un barrido de 100 vencimientos mandan **un** evento).
  (2) Entre commits, un `WmsWarehouseNoticeCoalescer` singleton **por pod**: la primera señal de una bodega sale de inmediato y las
  siguientes dentro de una ventana (propongo 1 s) se funden en una sola al cerrar la ventana. Es estado por pod por diseño (el peor caso
  con N pods son N eventos por ventana, y el evento es idempotente), así que entra a `MultiReplicaInventory` como `PerPodByDesign`.
- **Orden y consistencia.** El aviso sale tras el commit, así que quien relee por HTTP ya ve el cambio. Un evento perdido (pod reiniciado,
  `pg_notify` fallido) se cubre con lo que la app y la consola ya hacen: releer al reconectar (`Resynced`).
- **Presencia no interviene** en lo en vivo: se publica siempre; el que no esté conectado no lo recibe y no pasa nada.

### 4.4 Campana: de Wms a Notifications por el outbox

- **Productor (Wms):** `IWmsEventPublisher.PublishTaskNotice(...)` y su implementación en `WmsEventPublisher` agregan un `WmsOutboxMessage`
  `wms.task.notice.v1` **por miembro**, con `{ tenantId, memberId, taskId, taskNumber, warehouseId, kind, eventId }` (nombres en minúscula
  como el resto, `kind` ∈ `Assigned`, `Unassigned`, `Urgent`). Lo escribe el UoW en la transacción del cambio (§4.1).
- **Consumidor (Notifications):** `WmsInAppConsumer` suma `wms.task.notice.v1` a `EventNames` y crea la `InAppNotification` con
  `resourceId = taskId`, `dedupeKey = "wms-task-notice:" + eventId` (el id del `WarehouseTaskEvent`, UUID v7: un segundo asignado
  posterior sí es otro aviso; un mensaje reentregado no duplica) y `dataJson { taskId, taskNumber, warehouseId }`.
- **Enum:** `InAppNotificationKind` suma `WmsTaskAssigned`, `WmsTaskUnassigned`, `WmsTaskUrgent` (guardado por nombre, `varchar(64)`, sin
  migración de `kind`). `InAppNotificationMapper.KeysOf` suma `["taskId", "taskNumber", "warehouseId"]` para los tres (el mapa siempre
  trae las tres claves, con `null` explícito si falta alguna). La pantalla pone el texto; un `kind` desconocido se dibuja genérico.
- **Hechos que no se re-notifican:** el aviso queda con `resolved_at` nulo; no se «resuelve» al cancelarse la tarea (la app ya decide por el
  estado actual de la tarea, spec Android §8b.1). Propuesta: no usar `InAppResolution` en v1.
- **Retraso máximo:** el timbre del outbox despierta a `NotificationsDeliveryWorker` en segundos; `MaxEventAge` (24 h) descarta lo muy viejo.

### 4.5 Registro de dispositivos

**Módulo dueño: `Notifications`** (propuesta). Razones: (1) es el módulo de la campana y de la presencia de avisos, y el **único consumidor**
de la tabla es el remitente de push, que vive ahí; (2) `Identity` es por usuario y por sesión, y el dispositivo se asocia a una
**membresía** (Tenancy), no a un usuario; (3) `Tenancy` no debería conocer FCM; (4) Notifications ya tiene `InAppAuthorization.EnsureMemberAsync`
(sesión + tenant de la ruta + membresía activa, 403 y nunca 404) que sirve tal cual; (5) el registro queda genérico para Soporte y HR
sin tocar WMS. Alternativa: Tenancy, con la ventaja de poder borrar el dispositivo al quitar o suspender la membresía en la misma
transacción, y el costo de acoplar Tenancy a un canal de entrega (D-3).

**Tabla `notifications.push_devices`** (migración nueva, aditiva): `id` (UUID v7), `tenant_id`, `member_id`, `installation_id` (`uuid`),
`platform` (`varchar(16)`, `CHECK` en `android`), `token` (`varchar(4096)`, tope por confirmar), `registered_at`, `renewed_at`.
- `UNIQUE (installation_id)`: **una instalación pertenece a una membresía a la vez**. `PUT` bajo otra membresía **mueve** la fila
  (equipo compartido, spec Android §8b.6): `UPDATE` o `INSERT … ON CONFLICT (installation_id) DO UPDATE`, nunca dos filas.
- `UNIQUE (token)`: un token FCM nunca está en dos instalaciones; un `PUT` con un token ya presente en otra instalación borra esa fila.
- Índice `(tenant_id, member_id)` para armar el envío.
- Tope por membresía (propuesta: 10; el más viejo se descarta) para acotar el abuso.
- Limpieza: borrar filas sin `renewed_at` en N días (FCM considera inactivo un token tras unos 270 días; **verificar contra su documentación al
  implementar**) con la misma mecánica que `InAppNotificationRetentionWorker`.

**Rutas** (sólo sesión, sin permiso, como `/memberships/me/phone` y la campana; `{installationId:guid}`, porque la app usa un UUID por
instalación, D-9):
- `PUT /api/v1/tenants/{tenantId}/me/devices/{installationId}` con `{ "platform": "android", "token": "…" }` → **204**, idempotente (renueva
  `renewed_at`). Valida con FluentValidation (`platform` ∈ {`android`}, `token` no vacío y ≤ tope) → 422 `validation.failed` con el mapa
  `errors`. Tenant que no es el del llamador o sin membresía activa → 403 `authorization.denied`.
- `DELETE …/me/devices/{installationId}` → **204 siempre** que el llamador tenga membresía en el tenant: borra la fila **sólo si es de su
  membresía**; si no existe o es de otra, no hace nada y responde igual (no confirma qué instalaciones existen). La app trata cualquier 4xx
  como «no es mío, no reintentar»: coincide.
- Sin `If-Match` ni `Idempotency-Key` (no hay carrera que perder: la última escritura gana). Sin auditoría atómica (no es un cambio de
  negocio); sí log de ids.

**Seguridad:** no se envía nunca a una fila cuyo `member_id` no sea el destinatario (la consulta de envío filtra por `tenant_id` y `member_id`);
robar un `installationId` sólo permite mover un registro **hacia** el propio (el atacante recibe sus propios avisos y le quita el
dispositivo a otro: negación leve, sin exposición). El token no se loguea.

### 4.6 Push FCM sólo de datos

**Cuándo.** Sólo para los hechos con push de §4.2. Se escribe una fila de entrega en la **misma transacción** que la entrada de la campana
(patrón de `TaskNoticeEscalation`), para que el push lleve el `notificationId` de la campana:
- **Con campana** (`wms.task.notice.v1`): `WmsInAppConsumer.OnInsertedAsync` inserta `notifications.push_deliveries` por cada entrada nueva.
- **Sólo push** (urgente de tarea libre): el productor escribe `wms.task.urgent-free.v1` por operario; un consumidor de Notifications con el
  mismo reclamo de inbox inserta la fila de entrega **sin** `notificationId` (la app usa entonces `taskId:kind` como `tag`, spec Android §8b.8).

**Tabla `notifications.push_deliveries`** (migración, aditiva): `id`, `tenant_id`, `member_id`, `kind`, `task_id`, `warehouse_id`,
`in_app_notification_id` (nulo si es sólo push, `ON DELETE CASCADE` como la escalada), `dedupe_key`, `status`
(`Pending`/`Sent`/`Skipped`/`Failed`), `skip_reason`, `attempts`, `claimed_until`, `created_at`, `completed_at`;
`UNIQUE (tenant_id, member_id, dedupe_key)`. Se purga con el worker de retención.

**Envío.** Un `PushDeliveryProcessor` que **no es un hosted service nuevo**: lo drena `NotificationsDeliveryWorker` en su misma vuelta,
**después** de los consumidores de la campana (así una fila escrita en esta vuelta se envía en la misma, sin segundo timbre ni cola nueva
en `DoorbellQueues`). Por fila: reclamo `FOR UPDATE SKIP LOCKED` + `claimed_until` de 2 min, un intento contado al reclamar y tope de
intentos como la escalada; y **re-chequeo justo antes de enviar**:
1. La membresía sigue activa y el tenant tiene `wms` prendido (puerto angosto nuevo `IPushRecipientGate`, adaptador en Bootstrapper: Notifications
   no referencia Tenancy-Infrastructure ni Wms). Si no → `Skipped(member_inactive | module_off)`.
2. Si el aviso tiene campana y ya está leído → `Skipped(read)`. Va antes de la presencia: un aviso leído durante la espera del punto 3 termina
   como «leído», no como «conectado».
3. `ITaskNoticePresence.IsConnectedAsync` (sólo avisos con campana): conectado → la **primera** vez la fila sigue `Pending` y se vuelve a mirar
   a `created_at + 45 s` (`PresenceRecheck`); pasado ese momento, conectado → `Skipped(connected)`, **definitivo** (la campana y el hub ya lo
   avisaron). Motivo (decisión del owner 2026-11-28, tarjeta `6WesunL9`): con ahorro de batería, Android le corta la red a la app al salir y el
   hub la sigue viendo conectada hasta su timeout de inactividad (30 s; medido entre 21 y 29 s), así que un aviso creado en esos segundos se
   perdía. La espera se ancla en `created_at`, así que ocurre una sola vez, y devuelve el intento que contó el reclamo: esperar no gasta los
   reintentos de FCM. El bucle de `NotificationsDeliveryWorker` despierta al menos cada 30 s (red de seguridad del timbre `outbox`), así que
   la segunda revisión cae entre los 45 y unos 75 s. Una fila que se mira por primera vez después de los 45 s (cola atrasada) se salta sin
   esperar. Una falla al preguntar cuenta como «no conectado»: un push repetido es una molestia; uno que no sale derrota la función.
4. Dispositivos: `SELECT … FROM push_devices WHERE tenant_id = @t AND member_id = @m`. Sin ninguno → `Skipped(no_device)`.

**Mensaje** (HTTP v1 de FCM, **sin** bloque `notification`): `data` = `{ kind, tenantId, taskId, warehouseId, notificationId }` (todo texto; se
omite `notificationId` si no hay), `kind` = el de la campana (`WmsTaskAssigned`, …). `android.priority = HIGH` (un mensaje de sólo datos con
prioridad normal puede no despertar la app en Doze), `android.ttl` corto (propuesta 30 min: un «te asignaron» de hace horas ya es ruido y la
campana lo conserva) y `collapse_key = taskId` (propuesta). Son decisiones del agente, por confirmar al implementar.

**Resultado por token.** `UNREGISTERED` (404), `INVALID_ARGUMENT` por token mal formado (400) o `SENDER_ID_MISMATCH` (403) → **se borra la fila**.
`UNAVAILABLE`, `INTERNAL`, `QUOTA_EXCEEDED` y errores de red → se reintenta por el reclamo (la fila queda `Pending`, con espera). `THIRD_PARTY_AUTH_ERROR`
o credencial inválida → log `Error` (configuración), la fila queda `Failed`. Al menos un token aceptado → `Sent`.

**Puerto y adaptador.** `IPushSender` en `Notifications.Application` (envía un mensaje a un token, devuelve el resultado tipado) y
`FcmPushSender` en `Notifications.Infrastructure`, igual que `IEmailChannel`/`InfobipEmailChannel`. Opciones `Notifications:Push`:
`Provider` (`off` por defecto, `log`, `fcm`), `Fcm:ProjectId`, `Fcm:ServiceAccountJson` (el JSON de la cuenta de servicio, **secreto**).
`NotificationsOptionsValidator`: `fcm` exige las dos claves; `log` se rechaza en `Production` (el mismo criterio que el correo: un push que se
da por enviado sin salir es una trampa silenciosa); `off` es válido en `Production` (el despliegue no depende de que Firebase exista). Con `off`
no se crea fila de entrega (el consumidor no inserta) y con `log` sólo se registra el envío, con ids.
Credenciales **sólo** en user-secrets en local y en el secreto del despliegue en producción (repo `migracion-k8s`, no este); nunca en el repo.
Las claves nuevas entran a `src/Api/appsettings.example.json` (`ConfigurationExampleTests`) y al README § «Secretos de usuario» (con el
conteo enmascarado, nunca el valor).

**Inicialización de Firebase.** `FirebaseApp.Create` es estado de proceso, en memoria, no toca la base: se hace al construir el singleton
`FcmPushSender`, **no** dentro de `RunUnderStartupLockAsync` (esa regla es para inicializaciones que escriben en la base). Es estado por pod
por diseño (`MultiReplicaInventory`, `PerPodByDesign`).

### 4.7 Ajuste por tenant: «urgente libre → push a operarios»

> **Cambio aprobado por el owner el 2026-11-28 (punto 12 de la tarjeta ceXljePH): reemplaza lo que este documento decía de la tabla y de las
> rutas de los ajustes.** Al salir esta rama, `develop` ya tenía la tabla `wms.settings (tenant_id, receiving_enabled, …)` de T3a y la entidad
> `WmsSettings`; crear `wms.tenant_settings` y la misma ruta `GET/PUT /wms/settings` habría chocado con T4.

- **Dónde:** la columna `urgent_free_task_push` (`varchar(24)`, `CHECK` en `Off`/`WarehouseOperators`, default `Off`) se **agrega a la tabla
  existente `wms.settings`** (migración aditiva `AddUrgentFreeTaskPushToSettings`); no hay `wms.tenant_settings`. Sin fila = `Off` (**no hace falta
  aprovisionar**; el `GET` devuelve los valores por defecto con `version = 0` y el primer `PUT` crea la fila). Por qué en Wms y no en
  Notifications: la política es del proceso de bodega y la decide el supervisor del WMS; Notifications no debe saber de tareas. La entidad es la
  `WmsSettings` de T3a (no es `VersionedEntity`: su `Version` es un `long` con `IsConcurrencyToken`, como `Owner`), extendida con
  `UrgentFreeTaskPush` y `SetUrgentFreeTaskPush`.
- **Rutas:** `GET /api/v1/tenants/{tenantId}/wms/settings` (permiso `wms.document.read`) devuelve `{ receivingEnabled, urgentFreeTaskPush, version }`,
  con los valores por defecto si no hay fila. `PUT /api/v1/tenants/{tenantId}/wms/settings/task-push` con `{ "urgentFreeTaskPush": "Off" |
  "WarehouseOperators", "version": n }` (permiso `WmsPermissions.TaskManage`, D-4) responde **200 con el mismo DTO**. La concurrencia **no va por
  `If-Match`** sino con `version` en el cuerpo y `WmsVersions.Ensure` (412 `concurrency.conflict`; `version = 0` crea la fila; una carrera por
  crearla se traduce en Infrastructure, por el nombre de la llave `PK_settings`, al mismo 412); no hay 428. 422 `validation.failed` con el mapa
  `errors` (`urgentFreeTaskPush`) para un valor desconocido. Auditoría atómica `wms.settings.updated` (recurso `wms.settings`, id = el tenant) por el
  `IWmsAuditRecorder`. `PUT /wms/settings/receiving` **no** es de esta tarjeta: es de T4.
- **Quiénes son «los operarios de esa bodega».** No existe asignación de miembros a bodegas (`member_scopes` está vacía y nadie la lee,
  `WmsAuthorization` ignora la bodega). Propuesta: **las membresías activas que tienen el permiso del tipo de la tarea** (`TaskTypePermissions.For`)
  **y** `wms.document.read`, resueltas con `IWmsMemberDirectory.ListWithPermissionAsync` (ya existe y el tablero ya la usa), excluyendo a quien
  hizo el cambio (D-5). Se resuelven **en el UoW, antes de guardar** y sólo cuando el ajuste es `WarehouseOperators`: con el valor por
  defecto el costo es cero. Tope de destinatarios por aviso (propuesta 200, con `Warning` si se corta).
- **Quién no recibe:** quien tiene otra tarea `InProgress` ya está ocupado y recibiría un aviso inútil: se deja pasar (no se filtra en v1) y se
  anota como mejora.

### 4.8 G-10: tablero en vivo (consola)

La parte del backend es el **tópico `wms:warehouse:{id}`** y su evento (§4.3): el tablero se suscribe al entrar a una bodega y, al llegar
`wmsWarehouseTasksChanged`, vuelve a pedir `GET /tasks/summary` (con espera de unos cientos de milisegundos para agrupar). Los permisos
coinciden con los del tablero (`DocumentRead`). Falta del tablero que **no** cubre este spec: el avance de líneas
(`LineConfirmed`/`LineShort`, que alimentan `lastProgressAt` y `stalled`) y las novedades abiertas: siguen por sondeo (D-6). La pantalla
es del repo `qep-frontend` (tarjeta `[frontend]` aparte, `jhyqfSSe`): el backend le entrega un prompt, no la implementa.

### 4.9 Varias réplicas, Valkey y despliegue

Reglas de `infra-valkey-sesiones` y `build-y-despliegue` que aplican:
- **Fan-out:** `pg_notify('qep_realtime')` cruza pods sin Valkey (el payload son ids, muy por debajo de 8000 bytes). No hay `LISTEN` nuevo.
- **Presencia:** `ITaskNoticePresence` es compartida sólo con `Valkey:Areas:Presence`. Con más de una réplica y el área apagada, cada pod ve a
  **sus** conectados: el miembro conectado en otro pod se juzga «no conectado» y recibe un push de más (sin error). Es la misma condición
  que ya exige `MultiReplicaInventory.SharedStateSwitches` para subir `replicas`: aquí **se vuelve visible al usuario**, y va a la lista
  de pendientes del despliegue.
- **El envío es reclamado** (`SKIP LOCKED` + `claimed_until`): dos pods no toman la misma fila. Un choque entre `Sent` y un crash antes del
  `UPDATE` puede duplicar un push; la app lo absorbe (mismo `tag`, §9 del spec Android). FCM no deduplica por `message_id`.
- **Coalescedor** y **`FcmPushSender`/`FirebaseApp`:** estado por pod por diseño, con su entrada en `MultiReplicaInventory`.
- **Cambios de `Directory.Packages.props`** exigen regenerar los `packages.lock.json` de los proyectos afectados (`dotnet restore --force-evaluate`),
  o el `docker build --locked-mode` falla (§8).
- **Despliegue:** migraciones aditivas (tablas nuevas: expand sin contract). Con `Notifications:Push:Provider=off` el despliegue no depende de
  Firebase. El pod viejo ignora `wms.task.notice.v1` (ningún consumidor lo reclama) y un `kind` de campana que no conoce lo dibuja genérico.

### 4.10 Errores, permisos y migraciones

| Caso | Respuesta |
|---|---|
| `Subscribe("wms:warehouse:{id}")` sin módulo, sin `wms.document.read`, bodega ajena o mal formada | `HubException("wms.realtime.topic_forbidden")` (código nuevo, propio de WMS; la app sólo sigue sin el tópico) |
| `PUT …/me/devices/{id}` con cuerpo inválido | 422 `validation.failed` + mapa `errors` |
| `PUT`/`DELETE …/me/devices/{id}` con tenant ajeno o sin membresía activa | 403 `authorization.denied` |
| `{installationId}` que no es un UUID | 404 (la ruta no casa) |
| `PUT …/wms/settings/task-push` con `version` vieja / valor desconocido (cambio aprobado el 2026-11-28, ver §4.7: la versión va en el cuerpo, sin `If-Match` ni 428) | 412 `concurrency.conflict` / 422 `validation.failed` + mapa `errors` |
| `GET …/wms/settings` sin `wms.document.read`, o `PUT …/wms/settings/task-push` sin `wms.task.manage`, o tenant ajeno | 403 `authorization.denied` |

Permisos: **ninguno nuevo** (los dispositivos son del propio miembro, sólo sesión; el ajuste reutiliza `wms.task.manage`; el tópico, `wms.document.read`).
Por eso `CompositionRootTests` no necesita definición ni política nuevas (D-4 es la alternativa).

Migraciones (todas aditivas, `Down` que borra lo que `Up` creó): `Notifications`: `AddPushDevices` (+ `push_deliveries`); `Wms`: `AddUrgentFreeTaskPushToSettings` (una columna con default y su `CHECK` sobre la tabla `wms.settings` de T3a; cambio aprobado el 2026-11-28,
reemplaza a `AddWmsTenantSettings`) y la tabla `notifications.push_deliveries` de §4.6 (`AddPushDeliveries`).
Ninguna toca tablas con datos ni la partición del ledger.

## 5. Contrato con la app Android: coincidencias y desajustes

Leído en `qep-android` (rama `feature/wms-realtime`): `core/realtime/RealtimeConnection.kt`, `RealtimeEvent.kt`, `push/DeviceRegistry.kt`,
`push/PushMessage.kt`, `notifications/domain/NotificationText.kt`, `core/device/DeviceIdStore.kt`.

**Coincide**
- Nombres de eventos (`wmsTaskChanged { taskId, kind }`, `wmsWarehouseTasksChanged { warehouseId }`, `notificationsChanged`) y camelCase.
- Tópico `wms:warehouse:{id}` y rechazo por `HubException` (la app sigue sin tópico).
- `PUT`/`DELETE /api/v1/tenants/{tenantId}/me/devices/{installationId}` con `{ platform: "android", token }`; `installationId` es un UUID por instalación
  (`DataStoreDeviceIdStore`: `UUID.randomUUID()`); trata 4xx del `DELETE` como «no reintentar».
- Push: `kind`, `tenantId`, `taskId`, `warehouseId`, `notificationId?` (la app descarta si falta cualquiera de los cuatro primeros); `kind` con los nombres
  de la campana; sin `taskNumber` en el push (la app dibuja «Te asignaron una tarea»).
- §8b.1: el estado se decide con `GET /wms/tasks/{id}` (`DocumentRead`, trae `Status`, `AssignedMemberId`, `ClaimedByMemberId` y `Lines`): **no hace falta**
  agregar `status` a `mine` ni una ruta nueva de operario.

**Desajustes y precisiones que el backend fija (la app ya los tolera, pero hay que decirlos)**
1. **Permiso del tópico.** El spec Android (§7) pide «el permiso de operario en esa bodega»; el backend **no tiene permiso por bodega**. Se usa `wms.document.read` y la bodega del tenant.
2. **«Operarios de esa bodega»** (urgente libre) no existe como dato; se propone la definición de §4.7 (D-5).
3. **Eventos del tópico de bodega.** El spec Android lista sólo `Published`, `Held`, `Cancelled`, `PriorityChanged`; el tablero necesita además `Created`, `Assigned`,
   `Unassigned`, `Claimed`, `Unclaimed`, `LeaseExpired`, `Completed`, `LineCancelled`. La app recargará «Mis tareas» más veces de lo mínimo (ya agrupa 500 ms) (D-6).
4. **Reasignación.** El que pierde la tarea porque se la pasaron a otro recibe `Unassigned` aunque el dominio no llamó a `Unassign`; si la tenía `InProgress`, sólo en vivo (sin campana ni push).
5. **Asignada y `Planned`.** No hay aviso hasta que la tarea queda `Assigned` (publicarla), porque la app sólo ve `Assigned`.
6. **`kind` distinto en vivo y en campana/push** (§4.2): `Assigned` vs `WmsTaskAssigned`. Ya es así en la app.
7. **`DELETE` idempotente:** 204 también cuando la instalación es de otra membresía (no se borra la ajena). La app sólo mira 4xx/5xx.
8. **`LocationUnavailable`:** no se emite en esta tarjeta (D-7); la app ya ignora el `kind` ausente.
9. **Presencia multi-réplica** (§4.9): sin `Valkey:Areas:Presence` habrá pushes de más a un miembro conectado en otro pod.
10. **Tope de dispositivos por membresía** y **TTL/`collapse_key`** del push son decisiones nuevas que la app no pidió; no cambian su contrato.

## 6. Entrega en cortes, con pruebas (TDD)

Cada corte: RED (evidencia de compilación o de la prueba) → GREEN, commit propio, tarjeta y `docs/estado.md` en `develop` al mergear. Pruebas
de integración filtradas por nombre mientras se itera; el gate de merge es `.\scripts\test-feature.ps1` (lo corre el owner). Nombres propuestos:

**S1 — En vivo, tópico y G-10 backend** (sin migración, sin dependencia nueva)
- Unitarias (`Modules.Wms.UnitTests`): `AssignedFromPlannedNoticesOnlyWhenPublished`, `ReassignNoticesThePreviousAssignee`, `InProgressReassignNotifiesTheClaimantLiveOnly`,
  `UrgentOnlyNoticesOnTheFalseToTrueTransition`, `HeldAndCancelledNoticeAssigneeAndClaimantBeforeTheClaimIsCleared`, `ProgressEventsDoNotNoticeTheWarehouse`,
  `SnapshotSurvivesAFlushBeforeTheCommit`, `RolledBackTransactionPublishesNothing`.
- Integración (`Modules.Wms.IntegrationTests`, con su propio `AppHubHarness` como el de Soporte; el harness no se comparte entre proyectos de prueba):
  `AssigningATaskPushesWmsTaskChangedToTheAssigneeOnly`, `OperatorOfAnotherTenantNeverReceivesWmsTaskChanged`, `SubscribeWithoutWmsModuleIsForbidden`,
  `SubscribeWithoutDocumentReadIsForbidden`, `SubscribeToAWarehouseOfAnotherTenantIsForbidden`, `WarehouseBurstIsCoalescedIntoOneEvent`,
  `SweeperExpiringManyLeasesPublishesOneEventPerWarehouse`, `FailingPublisherNeverFailsTheAction` y los de cada camino (`ClaimTask`, `CreateMoveTask`, `ReportIncident`, `OperatorLineRunner`).
- Arquitectura: ver §7.

**S2 — Campana** (sin migración; el enum se guarda por nombre)
- Unitarias (`Modules.Notifications.UnitTests`): `WmsTaskKindsServeOnlyTaskIdTaskNumberAndWarehouseId` (calco de `InAppWmsKindsTests`), `MapperKeysAreAlwaysPresentNullWhenMissing`.
- Integración (`InAppWmsTests` ampliado o `InAppWmsTaskTests`): `WmsTaskNoticeCreatesOneEntryPerMember`, `ARepublishedNoticeWritesNoSecondEntry`,
  `TaskNoticeEntryAnnouncesNotificationsChanged`, `UrgentOnAFreeTaskCreatesNoEntry`, `NoticeOlderThan24HoursIsNotClaimed`.
- Productor (`Modules.Wms.IntegrationTests`): `AssignWritesOneTaskNoticeInTheSameTransaction`, `FailedSaveWritesNoNotice`.

**S3 — Registro de dispositivos** (migración `AddPushDevices`)
- Integración (`Modules.Notifications.IntegrationTests`): `PutRegistersAndRenewsTheDevice`, `PutUnderAnotherMemberMovesTheInstallation`, `PutWithATokenOfAnotherInstallationReplacesIt`,
  `DeleteRemovesOnlyTheCallersDevice`, `DeleteOfAnotherMembersDeviceIsANoOp204`, `PutWithForeignTenantIsForbidden`, `PutRejectsAnUnknownPlatformWithValidationFailed`,
  `NonGuidInstallationIdIs404`, `MemberOverTheDeviceCapDropsTheOldest`, `StaleDevicesArePurged`.
- Unitaria: `PushDeviceRejectsABlankToken`.

**S4 — Remitente FCM, entrega y ajuste** (migraciones `AddPushDeliveries` y `AddWmsTenantSettings`; dependencia nueva, D-2)
- Unitarias (`Notifications.UnitTests`): `OptionsValidatorRejectsFcmWithoutCredentials`, `OptionsValidatorRejectsLogProviderInProduction`, `OptionsValidatorAcceptsOffInProduction`,
  `FcmMessageIsDataOnlyWithHighPriority`, `FcmMessageOmitsNotificationIdWhenThereIsNone`, `FcmErrorMapperDeletesUnregisteredAndKeepsTransientOnes`.
- Integración con un `IPushSender` falso: `AssignedWhileDisconnectedSendsOnePushToEachDeviceOfTheMember`, `AMemberConnectedAtFirstIsLookedAtAgainAndPushedOnceGone`, `AMemberStillConnectedAtTheSecondLookIsSkippedForGood`, `AnEntryReadDuringTheWaitIsSkippedAsRead`, `AMemberDisconnectedAtFirstIsPushedWithoutWaiting`, `PresenceFailureCountsAsDisconnected`,
  `ReadEntryIsNotPushed`, `UnregisteredTokenIsDeleted`, `TransientFailureIsRetriedThroughTheClaim`, `TwoPodsNeverClaimTheSameDelivery`,
  `NeverSendsToADeviceOfAnotherMember`, `SuspendedMemberIsSkipped`, `WmsModuleOffIsSkipped`, `PushOnlyUrgentIsSentWhenTheSettingIsWarehouseOperators`,
  `PushOnlyUrgentIsNotSentWhenTheSettingIsOff` (por defecto, sin fila), `AssigneeOfAnUrgentTaskGetsPushRegardlessOfTheSetting`, `ActorOfTheChangeIsNotNotified`.
- Ajuste (`Wms.IntegrationTests`): `SettingsDefaultsToOffWithoutARow`, `PutSettingsRequiresIfMatch`, `PutSettingsRequiresTaskManage`, `PutSettingsAuditsTheChange`,
  `SettingsOfAnotherTenantAreForbidden`.
- Con un FCM real: no hay prueba automática; se verifica a mano con el proyecto de Firebase de desarrollo (D-1) y la app, y se registra qué se probó y qué no.

Cada corte entra a `.claude/rules/wms.md` (y a `infra-valkey-sesiones.md` el de presencia) con las reglas que no se deducen del código, **en el mismo merge**.

## 7. Cambios de arquitectura y pruebas de arquitectura (necesitan aprobación del owner antes del merge)

`CLAUDE.md` exige mostrar cada desviación con su archivo y esperar respuesta. Lista de lo que este diseño toca:

1. **`tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` (editar datos de prueba existentes):** entradas `PerPodByDesign` para
   `Modules.Wms.Infrastructure.Realtime.WmsWarehouseNoticeCoalescer` y `Modules.Notifications.Infrastructure.Push.FcmPushSender`; actualizar el texto de evidencia de
   `NotificationsDeliveryWorker` (ahora también drena entregas de push, reclamadas). Es la modificación de una prueba existente que el script marca.
2. **Pruebas nuevas (no modifican las existentes):** en `NotificationsLayerTests`, `OnlyInfrastructureMayReferenceTheFcmSdk` (calco de `AiLayerTests.OnlyInfrastructureMayReferenceAModelProviderSdk`,
   que ya vigila `Anthropic`); en `CompositionRootTests`, que `IRealtimeTopicAuthorizer` incluya el prefijo `wms` y que cada puerto nuevo (`IPushSender`, `IPushRecipientGate`) se resuelva.
   `NoAuthorizerPrefixStartsWithAt` sigue valiendo para `wms`.
3. **`ConfigurationExampleTests`:** no se edita; se **cumple** agregando `Notifications:Push:*` a `appsettings.example.json`.
4. **Referencias entre módulos:** ninguna nueva (`Wms.*` usa `BuildingBlocks.Application`; `Notifications.*` sólo `Tenancy.Application`, como hoy; `IPushRecipientGate` se resuelve por un adaptador de Bootstrapper). `WmsLayerTests` y `NotificationsLayerTests` existentes no cambian.
5. **Contrato HTTP nuevo** (rutas de dispositivos y de `wms/settings`, y los eventos del hub): sin spec aprobado cuenta como desviación; **este documento es ese spec** y su aprobación cubre la autorización.
6. **Nueva política de permiso:** ninguna (D-4).

## 8. Dependencia nueva

**Propuesta: `FirebaseAdmin` 3.7.1** (Apache-2.0; publicada el 2026-11-12, más de dos semanas al 2026-11-28, el criterio que ya siguió `Anthropic` 13.3.0). Dependencias directas del paquete
para `net6.0`: `Google.Api.Gax.Rest` 4.15.2, `Google.Apis.Auth` 1.77.0 y `System.Collections.Immutable` 10.0.14 (esta última entra por `CentralPackageTransitivePinningEnabled` y toca los
lock files de lo que referencie `Notifications.Infrastructure`). Sólo `Modules.Notifications.Infrastructure` la referencia, tras `IPushSender`. Pasos: agregar `PackageVersion` con comentario
(spec y motivo) en `Directory.Packages.props`, regenerar los `packages.lock.json` afectados con `dotnet restore --force-evaluate` y revisar el diff de los locks (único lugar donde se ve el
arrastre transitivo), build `Release` local.

| Opción | Pros | Contras |
|---|---|---|
| **A. `FirebaseAdmin` 3.7.1** (recomendada) | La autenticación con cuenta de servicio (JWT, OAuth2, renovación) y el mapeo de errores (`MessagingErrorCode`) los mantiene Google | Dependencia grande con arrastre transitivo; `FirebaseApp` es estado global de proceso; cadena de suministro mayor |
| B. `HttpClient` + `Google.Apis.Auth` 1.77.0 (la misma que ya trae A, sin `FirebaseAdmin`) contra `https://fcm.googleapis.com/v1/projects/{id}/messages:send` | Menos superficie; el `HttpClient` se prueba con un handler falso (patrón de Infobip y de `AiLayerTests`: OpenAI va por `HttpClient`) | Hay que escribir y mantener el mapeo de errores y el reintento; sigue habiendo una dependencia de Google |
| C. `HttpClient` + JWT firmado a mano (`RSA` de la BCL), **sin** paquetes | Cero dependencias nuevas | Código de seguridad propio (firma, caché y renovación del token de acceso); es lo que no se debe escribir a mano |

En cualquier caso `IPushSender` es el puerto y las pruebas usan un falso: la elección sólo cambia el adaptador.

## 9. Decisiones del owner (con recomendación)

1. **Proyecto de Firebase y credenciales.** ¿Quién crea el proyecto y administra la cuenta de servicio? *Recomiendo:* el owner (cuenta de QCode) lo crea; un proyecto **de desarrollo** y uno de producción; una cuenta de servicio por proyecto con el rol mínimo para enviar (Firebase Cloud Messaging API Admin); el JSON sólo en user-secrets y en el secreto del despliegue. Hasta que exista, `Notifications:Push:Provider=off` y S4 se prueba con el `IPushSender` falso.
2. **Dependencia de FCM** (§8): A, B o C. *Recomiendo A* (`FirebaseAdmin` 3.7.1), con el puerto `IPushSender` que deja cambiar a B sin tocar nada más.
3. **Módulo dueño del registro de dispositivos:** Notifications o Tenancy. *Recomiendo Notifications* (§4.5).
4. **Permiso del ajuste por tenant:** reutilizar `wms.task.manage` o crear `wms.settings.manage` (dos mitades: constante y política, más la asignación a roles). *Recomiendo reutilizar `wms.task.manage`:* es el supervisor quien lo cambia y evita un permiso para una sola opción.
5. **Quiénes son «los operarios de esa bodega» del ajuste:** todas las membresías activas con `wms.document.read` y el permiso del tipo de la tarea (no hay asignación a bodegas), excluyendo a quien hizo el cambio. *Recomiendo esto*, y que la asignación real de operarios a bodegas (`member_scopes`) sea una tarjeta aparte si la operación la pide.
6. **Alcance del tópico de bodega:** ¿incluye `Created`, `Claimed`, `Unclaimed`, `LeaseExpired`, `Completed` y los demás de la tabla de §4.2, y se deja el avance de líneas y las novedades al sondeo? *Recomiendo sí a la lista de §4.2 y no al avance*, porque el tablero ya sondea y cada confirmación de cada operario haría recargar a todos los demás.
7. **`LocationUnavailable`:** ¿primera etapa o segunda? *Recomiendo segunda:* exige cruzar las tareas abiertas que pasan por la ubicación y la app ya tolera su ausencia.
8. **Agrupación en ráfaga:** ventana por pod de 1 s. *Recomiendo 1 s*; es un valor de configuración y no cambia el contrato.
9. **`{installationId}` como `:guid` en la ruta, tope de 10 dispositivos por membresía y limpieza de tokens inactivos** (días por confirmar contra la documentación de FCM). *Recomiendo los tres.*
10. **Despliegue con más de una réplica:** el push de más a un miembro conectado en otro pod. ¿Se acepta hasta que `Valkey:Areas:Presence` esté prendido, o se condiciona el prender el push a eso? *Recomiendo condicionarlo:* `Provider=fcm` no se prende en producción con más de una réplica sin el área de presencia (lo valida la lista de despliegue, no el código).
11. **Cambios de arquitectura de §7** (edición de `MultiReplicaInventory`, dos pruebas nuevas y este spec como autorización del contrato HTTP). *Recomiendo aprobarlos.*
12. **Pantalla bloqueada:** del spec Android, ¿alcanza «Tienes un aviso de bodega» o se permite el número de tarea? Para el backend no cambia nada **hoy** (el push no lleva `taskNumber`); si se permite el número habría que agregarlo al payload de datos. *Recomiendo dejarlo sin número.*

## 10. Entregables fuera de este repo

Por la regla «cada agente trabaja en su repo», al cerrar el backend se le entrega al owner un prompt para cada sesión (no se escribe en esos repos):
- **`qep-frontend` (G-10 y ajuste):** suscripción al tópico `wms:warehouse:{id}`, recarga del tablero al llegar `wmsWarehouseTasksChanged`, y pantalla del ajuste `urgentFreeTaskPush` (`GET`/`PUT /wms/settings`, `If-Match`). Tarjeta `[frontend]` `jhyqfSSe` y una nueva para el ajuste.
- **`qep-android`:** el contrato final (rutas, cuerpos, códigos y las precisiones de §5) para cerrar `RealtimeEvents`, `DeviceRegistry` y `NotificationsApi`, y avisar que el spec Android §7 queda reemplazado por §4 de este documento donde difieran.
- **Plataforma (`migracion-k8s`):** el secreto de FCM y, con más de una réplica, `Valkey:Areas:Presence` (D-10).
