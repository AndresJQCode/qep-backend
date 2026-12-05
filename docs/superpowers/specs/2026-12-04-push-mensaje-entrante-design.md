# Push FCM de mensaje entrante (mensajería)

- **Fecha:** 2026-12-04
- **Tarjeta:** <https://trello.com/c/M7vlb20g> (viene de <https://trello.com/c/rt0odq4M>, D-1..D-5 aprobadas el 2026-12-04)
- **Rama:** `feature/push-mensaje-entrante` (desde `develop` `47c0bd505`)
- **Contrato HTTP:** no cambia (ninguna ruta, campo, permiso ni código de error). Cambia el contrato **FCM** que consume la app Android:
  un `kind` nuevo, aditivo (§ Contrato FCM final).
- **Arquitectura:** no cambia. Ninguna referencia nueva entre módulos y ninguna prueba de `tests/ArchitectureTests/` tocada (§ 2.7).
- **Migración:** sí, en Notifications. El `Up` sólo **afloja** dos `NOT NULL`, **agrega** una columna nullable y **agrega** un `CHECK` que
  todas las filas actuales cumplen. No borra ni pisa datos (§ 2.6).
- **Decisiones del owner:** P-1 y P-2 aprobadas con la recomendación el 2026-12-04 (comentario «Aprobado» en la tarjeta). Spec
  aprobado.

## Pedido (literal)

> Qué y por qué. Cuando entra un mensaje de un cliente (por ejemplo, por WhatsApp), la app Android no muestra ninguna notificación push con
> la app en segundo plano o cerrada. No es un fallo: hoy el backend sólo envía push de tareas WMS. Se pide encolar y enviar un push FCM por
> cada mensaje entrante. Viene de https://trello.com/c/rt0odq4M (decisiones D-1..D-5 aprobadas por el owner el 2026-12-04).
>
> Verificado en el código: `Modules.Notifications.Application/Push/IPushSender.cs:8` `PushMessage(string Kind, Guid TenantId, Guid TaskId,
> Guid WarehouseId, Guid? NotificationId)` sólo para tareas; `Modules.Notifications.Domain/PushDelivery.cs` TaskId y WarehouseId
> obligatorios, sólo `WmsInAppConsumer` escribe en `push_deliveries`; `Modules.Notifications.Infrastructure/Push/FcmMessages.cs` data-only
> (kind, tenantId, taskId, warehouseId, notificationId opcional), prioridad alta, ttl 30 min, collapseKey = taskId;
> `Modules.Messaging.Infrastructure/Webhook/InboundIngestion.cs:476` `IngestedInbound(MessageId, ConversationId, AssignedMemberId,
> AutomationStatus, Opened)`; permiso `messaging.conversation.read` (`MessagingPermissions.cs:12`).
>
> Contrato propuesto (lo consume la app Android): sin rutas nuevas, usa el registro de dispositivos existente. FCM data-only, prioridad
> alta: `kind` nuevo de mensajería distinto de `WmsTaskAssigned` (el spec fija el nombre); `tenantId` (uuid); `conversationId` (uuid) en
> lugar de taskId/warehouseId; `contactName` (string nullable; título del aviso, D-3); `notificationId` sólo si hay entrada en la campana;
> nunca el texto del mensaje (D-3); collapseKey = conversationId (D-5). Errores: ninguno hacia la app; fallos de FCM siguen la política de
> `PushDeliveryProcessor`.
>
> Requisitos aprobados: D-2 destinatarios = miembro asignado (`AssignedMemberId`); sin asignado, miembros del tenant con
> `messaging.conversation.read` sobre esa conexión. D-4 no se envía si el miembro está conectado: misma presencia del hub con segunda
> mirada a los 45 s que usan las tareas. D-5 una notificación por conversación (collapseKey y tag = conversationId). Sólo mensajes
> entrantes del cliente, no salientes ni del bot. No cambia: push de tareas WMS (kind, campos, ttl, collapse key) ni la API de registro de
> dispositivos.
>
> Decisiones pendientes: ninguna de alcance.

## 1. Lo verificado en el código

Todo en el worktree, rama `feature/push-mensaje-entrante` sobre `47c0bd505`.

### 1.1 Lo que dice la tarjeta: vigente

| Afirmación | Dónde | Estado |
| --- | --- | --- |
| `PushMessage(string Kind, Guid TenantId, Guid TaskId, Guid WarehouseId, Guid? NotificationId)` | `Modules.Notifications.Application/Push/IPushSender.cs:8` | Vigente. |
| `PushDelivery` con `TaskId` y `WarehouseId` obligatorios | `Modules.Notifications.Domain/PushDelivery.cs:49`, `:51`; `Create` en `:70-95` | Vigente. En base, `task_id` y `warehouse_id` son `uuid NOT NULL` (`20261128185008_AddPushDeliveries.cs:23-24`). |
| Sólo `WmsInAppConsumer` escribe en `push_deliveries` | `WmsInAppConsumer.cs:86-94` (aviso de tarea) y `:114-123` (urgente libre), SQL crudo con `ON CONFLICT (tenant_id, member_id, dedupe_key) DO NOTHING` | Vigente. Además `InAppNotificationRetentionWorker.cs:112` **borra** filas viejas (retención), no escribe. |
| FCM data-only, prioridad alta, ttl 30 min, `collapseKey = taskId`, `notificationId` opcional | `FcmMessages.cs:15` (ttl), `:22-32` (datos), `:41-46` (Android) | Vigente. |
| `IngestedInbound(MessageId, ConversationId, AssignedMemberId, AutomationStatus, Opened)` | `InboundIngestion.cs:476` | Vigente. |
| `messaging.conversation.read` | `MessagingPermissions.cs:12` | Vigente. |

### 1.2 Lo que la tarjeta no dice y el diseño necesita

- **La ingesta no escribe hoy ningún evento de integración por un entrante.** `InboundIngestion.IngestOnceAsync` (`:100-239`) inserta el
  mensaje, actualiza la conversación, encola en `messaging.automation_inbox` si el bot la toma (`:185-200`) y escribe eventos de la
  conversación; el aviso en vivo sale **después** del commit por `pg_notify` (`WebhookDeliveryProcessor.cs:206-211`,
  `PgMessagingNotifier.cs:19`), que no es durable ni lo ve Notifications.
- **Ya hay un precedente Messaging → Notifications por el outbox de plataforma, sin referencia entre módulos:**
  `ConversationAssignmentOutbox.InsertAsync` (`Messaging.Infrastructure/Persistence/ConversationAssignmentOutbox.cs:35-53`) escribe
  `messaging.conversation.assigned.v1` en `platform.outbox_messages` con SQL crudo dentro de la transacción de la ingesta (el `INSERT`
  crudo también toca el timbre del outbox), y `ConversationsInAppConsumer` (`Notifications.Infrastructure/InApp/ConversationsInAppConsumer.cs`)
  lo lee **por nombre** desde su vista de sólo lectura (`NotificationsDbContext.cs:221-223`).
- **`InAppOutboxConsumer` ya soporta mensajes sólo-push:** `RunsHookWithoutEntries` (`InAppOutboxConsumer.cs:71`) corre
  `OnInsertedAsync` sin entradas de campana, como hace `WmsInAppConsumer` con `wms.task.urgent-free.v1` (`WmsInAppConsumer.cs:37`).
  Claim por consumidor y mensaje (`InboxClaims`), lease de 2 min, tope de 3, y sólo eventos de menos de 24 h (`MaxEventAge`, `:29`).
- **Un entrante no crea entrada en la campana.** `InAppNotificationKind` (`Notifications.Domain/InAppNotificationKind.cs`) no tiene un
  kind de mensaje entrante; `ConversationAssigned` es el de asignación. Por eso **`notificationId` nunca viaja en este push** (§ 3).
- **La compuerta de push mira el módulo `wms` siempre:** `Bootstrapper/PushRecipientGate.cs:29` devuelve `module_off` si el tenant no
  tiene `wms`. Para un push de mensajería hay que mirar `messaging` y el permiso `messaging.conversation.read`, o un tenant sin WMS nunca
  recibiría el push del chat.
- **La presencia en el procesador sólo aplica a filas con entrada de campana:** `PushDeliveryProcessor.cs:165-175`
  (`delivery.InAppNotificationId is not null && …`). Sin cambio, un push de mensaje (sin campana) se mandaría **aunque el miembro esté
  conectado**, contra D-4. La segunda mirada a los 45 s es `PresenceRecheck` (`:39`) + `DeferForPresence` (`PushDelivery.cs:115-120`),
  anclada en `created_at`.
- **No existen permisos por conexión.** No hay tabla, puerto ni regla que limite a un miembro a ciertas conexiones de mensajería
  (búsqueda de `connection_members`, `AllowedConnections`, `ConnectionAccess` en `Messaging` y `Tenancy`: sin resultados). Hoy el aviso en
  vivo de un entrante **sin asignado** suena a **todo el tenant** que puede leer conversaciones (D-M5, `AutomationConversations.cs:122`;
  `AppHubMessagingAlertSink.cs:31-35` lo manda al tópico `messaging`, cuyo autorizador exige `messaging.conversation.read`). → P-2.
- **Ya existe cómo listar miembros con un permiso:** `Bootstrapper/WmsMemberDirectory.ListWithPermissionAsync` (`:46-71`): membresías
  activas + `IRolePermissionChecker.AnyGrantsAsync`, una consulta por combinación de roles. Y cómo verificar uno:
  `Bootstrapper/MessagingMemberPermissions.HasAnyAsync`.
- **Ya existe cómo nombrar al contacto de una conversación desde Notifications:** `IInAppNotificationNames.ConversationContactNamesAsync`
  (`Notifications.Application/InApp/IInAppNotificationNames.cs`), implementado en `Bootstrapper/InAppNotificationNames.cs` sobre
  `IMessagingConversationLabels` (`MessagingConversationLabels.cs`: el nombre del cliente vinculado o, si no, el `profile_name`; un
  contacto sin nombre no está en el resultado). Es lo que la campana usa para «un contacto».
- **El bot:** el entrante se encola para la automatización sólo si queda sin asesor y el bot puede tomarlo (`ShouldEnqueue`, `:248-255`,
  más `BotKindForAsync`). El traspaso del bot a una persona vuelve a avisar en vivo el último entrante (`AiConversations.cs:98-105`,
  `AutomationConversations.cs:120-128`) pero eso no pasa por la ingesta. → P-1.
- **Caminos que llaman a la ingesta:** WhatsApp (`WebhookDeliveryProcessor.cs:193`) e Instagram (`WebhookDeliveryProcessor.Instagram.cs:193`)
  pasan por `IngestAsync`. Los ecos (`IngestEchoAsync`, salientes del negocio desde la app) y el historial de coexistencia
  (`CoexistenceIngestion`, que **no** llama a `IngestAsync`) no.
- **Referencias:** `Modules.Notifications.*` no referencia `Modules.Messaging.*` (csproj de Notifications: sólo Tenancy, Identity, Buyers
  Application y BuildingBlocks). `MessagingLayerTests.ApplicationOnlyReferencesTenancyAndAuditAmongTheModules` y `NotificationsLayerTests`
  no cambian con este diseño. `CompositionRootTests.ThePushPortsResolve` (`:136-148`) resuelve `IPushSender` e `IPushRecipientGate`.

## 2. Diseño

```
Meta → WebhookDeliveryProcessor → InboundIngestion.IngestOnceAsync ──(misma transacción)──► platform.outbox_messages
                                                                                             messaging.message.received.v1
NotificationsDeliveryWorker
  ├─ ConversationsPushConsumer (InAppOutboxConsumer, sólo-push) ──► notifications.push_deliveries (1 fila por destinatario)
  └─ PushDeliveryProcessor ── compuerta (por kind) → presencia (45 s) → dispositivos → nombre del contacto → FCM
```

### 2.1 Messaging avisa: evento `messaging.message.received.v1`

- **Constante:** `MessagingIntegrationEvents.InboundMessageReceived = "messaging.message.received.v1"`
  (`Modules.Messaging.Application/MessagingIntegrationEvents.cs`), con su payload documentado como `TemplateHeaderImageReleased`.
- **Dónde se escribe:** en `InboundIngestion.IngestOnceAsync`, **dentro de la transacción**, después del encolado al bot y antes del
  `CommitAsync` (`:237`). Sólo se llega ahí si el `INSERT` del mensaje insertó: un reenvío de Meta sale antes (`:122-126`) y no escribe
  evento. Un `INSERT` crudo en `platform.outbox_messages`, igual que `ConversationAssignmentOutbox.InsertAsync` (mismo estilo, mismas
  columnas, `occurred_at = now` y no el `OccurredAt` de Meta, por la ventana de 24 h de `MaxEventAge`). Un helper nuevo
  `InboundMessageOutbox.InsertAsync` en `Messaging.Infrastructure/Persistence/`, junto al de asignación.
- **No se escribe** en `IngestEchoAsync` (saliente), en el historial de coexistencia ni en los salientes del bot o de un asesor: sólo la
  ingesta en vivo de un entrante del cliente. Instagram queda cubierto porque pasa por `IngestAsync`.
- **Payload** (camelCase, `JsonSerializerOptions.Web`, sólo ids y banderas; **nunca** texto ni nombre):

  ```json
  {
    "tenantId": "uuid",
    "conversationId": "uuid",
    "messageId": "uuid",
    "connectionId": "uuid",
    "assignedMemberId": "uuid | null",
    "automationQueued": true,
    "occurredAt": "2026-12-04T15:00:00Z"
  }
  ```

  - `assignedMemberId` es el asesor **después** de la sentencia 3 (`before.AssignedMemberId`, el mismo que va en `IngestedInbound`): si el
    entrante reabrió una resuelta, el asesor ya fue soltado y aquí viaja `null`.
  - `automationQueued` es `true` si esta misma transacción insertó la fila en `messaging.automation_inbox` (el bot la va a atender). Es un
    hecho de Messaging; qué hacer con él lo decide Notifications (P-1). `connectionId` viaja para que un filtro por conexión futuro (P-2)
    no obligue a cambiar el productor.
  - `CorrelationId = conversationId`, como el de asignación.
- **Costo:** una fila más en el outbox por entrante, en una transacción que ya escribe 3-6 filas. No hay `SELECT` nuevo.

### 2.2 Notifications encola: `ConversationsPushConsumer`

Clase nueva en `Notifications.Infrastructure/InApp/` (junto a `ConversationsInAppConsumer`), registrada como
`services.AddSingleton<InAppOutboxConsumer, ConversationsPushConsumer>()` en `NotificationsInfrastructureExtensions.cs`, al lado de la de
`:84`. Consumidor propio (`Consumer => "notifications.push.conversations"`), **no** se agrega el evento a `ConversationsInAppConsumer`: así
su reclamo, sus intentos y su inbox van aparte y un fallo del push no frena la campana de asignaciones.

- `EventNames => ["messaging.message.received.v1"]` (literal, como hace `ConversationsInAppConsumer`: Notifications no referencia Messaging).
- `BuildAsync` devuelve `[]` (no hay campana para un entrante) y `RunsHookWithoutEntries` devuelve `true`.
- `OnInsertedAsync` (dentro de la transacción de escritura de Notifications, antes de la marca de procesado):
  1. `Push:Provider = off` → no escribe nada (mismo criterio que `WmsInAppConsumer.cs:74-78`).
  2. Si `automationQueued` es `true` → no escribe nada (**recomendación de P-1**; si el owner decide lo contrario, se borra esta línea y su
     prueba cambia de signo).
  3. Destinatarios (D-2): `assignedMemberId` si viene; si no, `IPushRecipientGate.ListConversationReadersAsync(tenantId)` (§ 2.3), con
     tope de **200** y `Warning` si se corta, como la urgente libre de WMS (`.claude/rules/wms.md`, punto de `WmsUnitOfWork`). Sin
     destinatarios, nada.
  4. Una fila por destinatario, SQL crudo con `ON CONFLICT (tenant_id, member_id, dedupe_key) DO NOTHING`:
     `kind = 'ConversationMessageReceived'`, `conversation_id`, `task_id = NULL`, `warehouse_id = NULL`,
     `in_app_notification_id = NULL`, `dedupe_key = 'messaging-inbound:' || messageId`, `status = 'Pending'`, `attempts = 0`,
     `created_at = now`.
- El puerto se resuelve de un scope propio: el consumidor recibe su `IServiceScopeFactory` (como hace hoy con `IOptions` el de WMS). La
  lectura de Tenancy es otra conexión; si falla, el gancho lanza, la transacción de Notifications se deshace y el mensaje se reintenta al
  vencer el lease (comportamiento normal de `InAppOutboxConsumer`).

### 2.3 Destinatarios sin asignado y «sobre esa conexión»

`IPushRecipientGate` (Notifications.Application) gana un método, implementado en `Bootstrapper/PushRecipientGate.cs`:

```csharp
/// <summary>Las membresías activas del tenant que pueden leer conversaciones (messaging.conversation.read).</summary>
Task<IReadOnlyList<Guid>> ListConversationReadersAsync(Guid tenantId, CancellationToken cancellationToken);
```

Mismo algoritmo que `WmsMemberDirectory.ListWithPermissionAsync` (membresías `Active` + `IRolePermissionChecker.AnyGrantsAsync`, una
consulta por combinación de roles). Va en el puerto que ya existe, y no en uno nuevo, para que `CompositionRootTests.ThePushPortsResolve`
lo siga cubriendo sin tocar `ArchitectureTests`.

**«Sobre esa conexión» no se puede cumplir literal:** no existen permisos por conexión (§ 1.2). El diseño usa a **todos** los lectores del
tenant, que es exactamente el público del aviso en vivo de hoy (D-M5). → P-2.

### 2.4 Compuerta por kind (antes de enviar)

`IPushRecipientGate.SkipReasonAsync` recibe el kind: `SkipReasonAsync(Guid tenantId, Guid memberId, string kind, CancellationToken)`. El
procesador pasa `delivery.Kind`. En Bootstrapper:

| Kind | Membresía | Módulo | Permiso |
| --- | --- | --- | --- |
| `WmsTask*` (los de hoy) | activa → si no, `member_inactive` | `wms` → si no, `module_off` | sin cambio (no se mira) |
| `ConversationMessageReceived` | activa → si no, `member_inactive` | `messaging` → si no, `module_off` | `messaging.conversation.read` → si no, `forbidden` (nuevo) |

`PushSkipReasons.Forbidden = "forbidden"` (cabe en `skip_reason varchar(32)`). El permiso se revisa al enviar porque entre el encolado y
el envío pueden pasar 45 s o más: un rol quitado no recibe el push. Un kind desconocido para la compuerta se trata como WMS (lo de hoy).

No se revisa si el destinatario sigue siendo el asignado: si la conversación cambia de manos en esos segundos, el anterior recibe un aviso
de una conversación que puede leer igual. Se acepta.

### 2.5 Procesador, mensaje y FCM sin romper el push de tareas

**`PushDelivery` (Domain):**

- `TaskId` y `WarehouseId` pasan a `Guid?`; se agrega `ConversationId` (`Guid?`).
- `Create(...)` de tareas conserva su firma (no se toca ni una prueba de WMS) y sigue exigiendo ambos.
- Fábrica nueva `CreateForConversation(tenantId, memberId, conversationId, dedupeKey, createdAt)` con `Kind = PushKinds.ConversationMessageReceived`
  y `InAppNotificationId = null`.
- Constante del kind en Domain: `public static class PushKinds { public const string ConversationMessageReceived = "ConversationMessageReceived"; }`
  (es un string de `push_deliveries.kind`, no un valor de `InAppNotificationKind`: no hay campana).

**`PushMessage` (Application):** se mantiene el record y se extiende con opcionales al final, para que los `new PushMessage(...)` de hoy
compilen igual salvo por el tipo de los dos campos de tarea:

```csharp
public sealed record PushMessage(
    string Kind, Guid TenantId, Guid? TaskId, Guid? WarehouseId, Guid? NotificationId,
    Guid? ConversationId = null, string? ContactName = null);
```

Invariante: o vienen `TaskId` y `WarehouseId`, o viene `ConversationId`. `FcmMessages.Build` lanza `ArgumentException` en otro caso.

**`PushDeliveryProcessor`:**

1. Compuerta con kind (§ 2.4).
2. «Leída» sin cambio (sólo filas con `InAppNotificationId`).
3. **Presencia:** la condición pasa de `delivery.InAppNotificationId is not null` a
   `delivery.InAppNotificationId is not null || delivery.ConversationId is not null`. La urgente libre de WMS (sin campana y sin
   conversación) sigue sin mirar la presencia. Misma espera: `created_at + PresenceRecheck` (45 s), `DeferForPresence`, y conectado en la
   segunda mirada es `Skipped(connected)` (D-4). Una falla al preguntar sigue contando como «no conectado».
4. Dispositivos por tenant y miembro, sin cambio.
5. **Nombre del contacto** (D-3): sólo para filas de conversación y después de `RenewOwnershipAsync`, con
   `IInAppNotificationNames.ConversationContactNamesAsync(tenantId, [conversationId])`. Se resuelve **al enviar** y no se guarda en
   `push_deliveries` (la tabla sólo guarda ids, `PushDelivery.cs:28`; la campana ya resuelve nombres al leer). Sin nombre → `null`. Si la
   lectura lanza, se registra `Warning` y se envía **sin** nombre: un push sin título vale más que ninguno (mismo criterio que la presencia).
6. Envío y política de resultados sin cambio (`Accepted` / `DeleteDevice` / `Retry` / `Failed`, tope de 3, `RetryStep`).

**`FcmMessages.Build`:**

- Rama de tarea: **byte a byte lo de hoy** (`kind`, `tenantId`, `taskId`, `warehouseId`, `notificationId` opcional; ttl 30 min;
  `collapseKey = taskId`). Las pruebas actuales de `FcmPushSenderTests` no se tocan.
- Rama de conversación: `kind`, `tenantId`, `conversationId`, `contactName` sólo si hay; **nunca** `taskId`, `warehouseId`,
  `notificationId` ni texto del mensaje. `Priority = High`, `CollapseKey = conversationId`, `TimeToLive = ConversationTimeToLive`.
- `contactName` se recorta a **100** caracteres y se pasa por el mismo «una línea» que usan las plantillas (`OneLine` de
  `TaskNoticeWhatsAppSender`: saltos de línea → espacio). Es el único texto libre del cuerpo, y `FcmErrorMapper` borra el dispositivo ante
  `INVALID_ARGUMENT` porque asume un cuerpo «fijo y nuestro» (`.claude/rules/wms.md`): acotarlo mantiene esa suposición.

**TTL del kind nuevo: 1 hora** (`FcmMessages.ConversationTimeToLive`). Más largo que el de tareas (30 min) porque un cliente sin respuesta
sigue esperando, y con `collapseKey` por conversación un celular que vuelve a tener red recibe un solo aviso por chat, el último. Más de
una hora ya no es «te acaban de escribir»: la bandeja muestra los no leídos. Es una constante; cambiarla no toca el contrato.

**Tag (D-5):** el mensaje es data-only, así que el `tag` de la notificación de Android lo pone **la app** (`conversationId`). El backend
sólo fija `collapseKey`. Queda dicho en la tarjeta `[android]`.

### 2.6 Migración (Notifications): `AddConversationPushDeliveries`

`Up`:

```sql
ALTER TABLE notifications.push_deliveries ALTER COLUMN task_id DROP NOT NULL;
ALTER TABLE notifications.push_deliveries ALTER COLUMN warehouse_id DROP NOT NULL;
ALTER TABLE notifications.push_deliveries ADD conversation_id uuid NULL;
ALTER TABLE notifications.push_deliveries ADD CONSTRAINT "CK_push_deliveries_target"
    CHECK ((task_id IS NOT NULL AND warehouse_id IS NOT NULL) OR conversation_id IS NOT NULL);
```

**Revisión del `Up` (regla «el Up nunca borra datos»):** no hay `DELETE`, `TRUNCATE`, `DROP` de tabla ni columna, conversión con pérdida
ni `UPDATE`. Quitar un `NOT NULL` no toca filas. La columna nueva nace `NULL` en las filas existentes. El `CHECK` se valida contra las
filas actuales, que tienen `task_id` y `warehouse_id` no nulos por construcción (eran `NOT NULL`): pasa sin cambiar nada. Es una migración
**expand** pura; el código viejo sigue escribiendo filas válidas.

`Down` (sólo rollback manual): quita el `CHECK` y la columna, **borra** las filas sin tarea (`DELETE … WHERE task_id IS NULL`, permitido
en un `Down`) y restituye los dos `NOT NULL`. Sin ese `DELETE` el `SET NOT NULL` fallaría.

Sin índice nuevo: el procesador lee por `id` y reclama por `IX_push_deliveries_pending`. La retención de 90 días
(`InAppNotificationRetentionWorker.cs:112`) ya cubre estas filas por `created_at`.

### 2.7 Idempotencia, aislamiento y arquitectura

- **Idempotencia:** tres redes. (1) Un reenvío de Meta no inserta el mensaje y no escribe evento (dedupe por `wamid`). (2) El inbox de
  `notifications.push.conversations` procesa cada evento una vez por consumidor. (3) `UX_push_deliveries_dedupe` (`tenant_id, member_id,
  dedupe_key`) con `messaging-inbound:{messageId}` absorbe un gancho repetido (obligatorio porque `RunsHookWithoutEntries` hace que «sin
  entrada nueva» ya no signifique «repetido»).
- **Aislamiento de tenant:** el `tenantId` sale del payload que escribió la ingesta para la conexión ruteada; los lectores se listan **por
  ese tenant**; los dispositivos se leen por tenant **y** miembro (sin cambio); el nombre del contacto lo busca `IMessagingConversationLabels`
  por tenant (una conversación de otro tenant no aparece). La compuerta vuelve a verificar membresía activa, módulo y permiso al enviar.
- **Arquitectura:** Messaging escribe en el outbox de plataforma (ya lo hace); Notifications lee por nombre (ya lo hace); el adaptador vive
  en Bootstrapper (ya referencia Tenancy.Infrastructure y Notifications). **No hay referencia nueva entre módulos y no se toca ninguna
  prueba de `tests/ArchitectureTests/`.** Si el implementador prefiere un puerto aparte para los lectores en vez de extender
  `IPushRecipientGate`, tendría que agregarlo a `CompositionRootTests` y eso sí dispara «Requiere autorización del owner»: no lo hagas.

## 3. Contrato FCM final

Mensaje FCM HTTP v1, **sin bloque `notification`**, `android.priority = HIGH`, `android.ttl = 3600s`, `android.collapse_key = <conversationId>`.

| Clave de `data` | Valor | Siempre |
| --- | --- | --- |
| `kind` | `ConversationMessageReceived` | sí |
| `tenantId` | uuid (formato `D`) | sí |
| `conversationId` | uuid (formato `D`) | sí |
| `contactName` | nombre del cliente vinculado o, si no, el nombre de perfil; una línea, ≤ 100 caracteres | **no**: la clave falta si no hay nombre (la app dice «un contacto») |

- Nunca viajan `taskId`, `warehouseId`, `notificationId` (un entrante no tiene campana) ni el texto, la leyenda o el tipo del mensaje.
- La app usa `conversationId` como `tag` de la notificación (D-5) y abre la conversación pidiéndola a la API con su propia autorización.
- Errores: ninguno hacia la app. Los de FCM siguen `PushDeliveryProcessor` y `FcmErrorMapper` sin cambios.
- El push de tareas WMS no cambia (`kind`, campos, ttl 30 min, `collapseKey = taskId`), ni la API de registro de dispositivos.

## 4. Pruebas (TDD)

RED antes que GREEN, con evidencia literal. Donde el RED es de compilación (firma nueva), basta la salida del build. La integración se
itera con `--filter "FullyQualifiedName~<NombreDeLaPrueba>"`.

### 4.1 Unitarias (`tests/Modules/Notifications/Modules.Notifications.UnitTests/`)

`FcmPushSenderTests` (las cuatro actuales quedan **intactas**, son la prueba de no-regresión de tareas):

- `FcmConversationMessageIsDataOnlyWithConversationFields`: claves exactas `kind`, `tenantId`, `conversationId`, `contactName`; sin
  `notification`; sin `taskId`/`warehouseId`/`notificationId`; prioridad alta.
- `FcmConversationMessageCollapsesByConversationForOneHour`: `CollapseKey = conversationId`, `TimeToLive = 1 h`.
- `FcmConversationMessageOmitsContactNameWhenThereIsNone`.
- `FcmConversationMessageKeepsTheContactNameOnOneLineAndShort`: saltos de línea fuera, recorte a 100.
- `FcmMessageWithoutTaskOrConversationIsRejected`.

`PushDeliveryTests` de dominio (archivo nuevo `PushDeliveryDomainTests.cs`): `ACreatedConversationDeliveryHasNoTaskAndNoEntry`.

### 4.2 Integración de Messaging (`tests/Modules/Messaging/Modules.Messaging.IntegrationTests/`)

Clase nueva `InboundMessageOutboxTests` (modelo: `ConversationAssignedOutboxTests`):

- `ANewInboundWritesOneReceivedEvent`: una fila `messaging.message.received.v1` con el payload exacto.
- `ARedeliveredInboundWritesNoSecondEvent` (mismo `wamid` dos veces).
- `AnEchoWritesNoEvent` (`IngestEchoAsync`).
- `HistoryImportWritesNoEvent` (coexistencia).
- `AnInstagramInboundWritesTheEvent`.
- `TheEventCarriesTheAssigneeAfterAReopenReleasedIt` (resuelta con asesor → entrante → `assignedMemberId = null`).
- `TheEventSaysWhetherTheBotTookIt` (`automationQueued` `true` con bot ocupante y sin asesor; `false` con asesor).
- `TheEventNeverCarriesTheText` (el JSON no contiene el texto ni la leyenda del mensaje).
- `ARolledBackIngestionWritesNoEvent` (`CustomerVanishedException`: el evento se va con la transacción).

### 4.3 Integración de Notifications (`tests/Modules/Notifications/Modules.Notifications.IntegrationTests/`)

Clase nueva `ConversationPushTests`, con un `Rig` como el de `PushDeliveryTests` (mismo `FakePushSender`, `FakePresence`, módulo
`messaging` prendido; el evento se siembra con un `INSERT` en `platform.outbox_messages`):

- `AnAssignedConversationPushesOnlyItsAssignee`.
- `AnUnassignedConversationPushesEveryReaderOfTheTenant`.
- `AMemberWithoutConversationReadIsNotARecipient`.
- `NeverPushesAMemberOfAnotherTenant`.
- `AnInboundTheBotTookIsNotPushed` (depende de P-1).
- `ARepublishedEventWritesNoSecondDelivery`.
- `OffProviderWritesNoConversationDelivery`.
- `AConnectedMemberIsLookedAtAgainAndPushedOnceGone` y `AMemberStillConnectedAtTheSecondLookIsSkippedForGood` (D-4).
- `MessagingModuleOffIsSkipped`.
- `APermissionRemovedBeforeSendingIsSkippedAsForbidden`.
- `TheContactNameTravelsAsTheTitle` y `AConversationWithoutNameIsPushedWithoutContactName`.
- `ANameLookupFailureStillPushesWithoutName`.
- `ATenantWithoutWmsStillGetsConversationPushes` (la compuerta ya no mira `wms` para este kind).

`PushDeliveryTests` (existente) corre completa al final del bloque como no-regresión de WMS; en especial `WmsModuleOffIsSkipped` y
`APushOnlyUrgentMessageIsPushedEvenToAConnectedMember` (la urgente libre sigue sin mirar la presencia).

### 4.4 Migración

`NotificationsMigrationTests` o la prueba que ya aplica las migraciones del módulo: una fila de tarea creada **antes** de aplicar la
migración sigue igual después, y una fila sin tarea ni conversación choca con `CK_push_deliveries_target`.

## 5. Riesgos

- **Ruido en tenants grandes:** sin asignado, cada entrante avisa a todos los lectores (hasta 200). El `collapseKey` deja un aviso por
  conversación en cada celular, la presencia saca a quien tenga QEP abierto, y P-1 saca lo que atiende el bot; aun así, un tenant con
  muchos asesores y mucho tráfico sin asignar va a sonar. Es el mismo público del aviso en vivo de hoy (D-M5).
- **Despliegue con dos pods (rolling):** un pod viejo cuyo procesador reclame una fila de conversación (`task_id NULL`) falla al
  materializarla (`Guid` no nullable), la registra y la suelta al vencer el lease de 2 min: ese push sale tarde, no se pierde ni duplica.
  Sólo pasa durante el rollout; hoy producción corre con `replicas: 1`.
- **Más de una réplica sin `Valkey:Areas:Presence`:** igual que con tareas, un miembro conectado a otro pod recibe un push de más
  (`.claude/rules/wms.md`). No cambia con esto.
- **Outbox de plataforma:** una fila más por entrante. No hay purga de filas procesadas de `platform.outbox_messages` salvo la de Buyers
  para las suyas; el volumen crece al ritmo de `messaging.messages`. No es nuevo (cualquier evento lo tiene), pero este es el primero de alto
  volumen. Se anota; no se resuelve en esta tarjeta.
- **Nombre del contacto:** es el único dato personal del push. Sale de lo que la bandeja ya muestra a quien tiene
  `messaging.conversation.read`, va sólo al dispositivo del miembro y no se guarda en `push_deliveries` ni en logs.
- **Latencia:** entrante → outbox → consumidor → fila → procesador corre en el mismo ciclo de `NotificationsDeliveryWorker` (consumidores
  antes que el procesador, `NotificationsDeliveryWorker.cs:73` y `:91`), despertado por el timbre del outbox. Conectado al primer vistazo,
  el push sale entre 45 y ~75 s, como en tareas.

## 6. Rebanado para el implementador

Tres bloques, un implementador por bloque, un commit por tarea. El gate (`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama.

**Bloque 1 — Notifications: el push sabe de conversaciones (sin productor todavía).**
1. Migración `AddConversationPushDeliveries` + mapeo EF (`ConversationId`, `TaskId`/`WarehouseId` nullable, `CHECK`) + `PushDelivery`
   (`CreateForConversation`, `PushKinds`). Pruebas: dominio y migración.
2. `PushMessage` extendido + `FcmMessages` con la rama de conversación y `ConversationTimeToLive`. Pruebas: `FcmPushSenderTests` nuevas;
   las viejas sin tocar.
3. `IPushRecipientGate.SkipReasonAsync` con kind + `PushSkipReasons.Forbidden` + `Bootstrapper/PushRecipientGate.cs` por kind; procesador
   con presencia para conversación y nombre del contacto al enviar. Pruebas: las de `ConversationPushTests` que siembran la fila de
   `push_deliveries` a mano (presencia, compuerta, nombre) + `PushDeliveryTests` completa al final del bloque.

**Bloque 2 — Messaging: la ingesta escribe el evento.**
4. `MessagingIntegrationEvents.InboundMessageReceived` + `InboundMessageOutbox.InsertAsync` + llamada en `IngestOnceAsync`. Pruebas:
   `InboundMessageOutboxTests` completa.

**Bloque 3 — Notifications: el consumidor une las dos puntas.**
5. `IPushRecipientGate.ListConversationReadersAsync` (Bootstrapper) + `ConversationsPushConsumer` + registro. Pruebas: el resto de
   `ConversationPushTests` (destinatarios, bot, idempotencia, `off`).
6. Documentación: un punto en `.claude/rules/messaging.md` (la ingesta escribe `messaging.message.received.v1` en la transacción; un
   camino nuevo de entrante debe escribirlo también) y otro en `.claude/rules/wms.md`, en el de push (la presencia aplica a filas con
   campana **o** conversación; la compuerta es por kind). `docs/estado.md` se actualiza en `develop`, al mergear, no en la rama.

Al terminar: tarjeta `[android]` con el contrato de § 3 (skill `qcode-dev-ai:entregar-al-otro-repo`).

## 7. Decisiones del owner

**Aprobadas el 2026-12-04** con la recomendación de cada una (respuesta «Aprobado» en la tarjeta): P-1, sin push si el entrante quedó
encolado para el bot; P-2, sin asignado, a todos los miembros activos del tenant con `messaging.conversation.read`.

- **P-1. ¿Push mientras el bot atiende la conversación?** El pedido dice «no salientes ni del bot», pero no dice qué pasa con el entrante
  del cliente que el bot va a contestar. Hoy, con bot, casi todas las conversaciones están sin asesor, así que cada mensaje sonaría en el
  celular de todos los lectores mientras el bot ya responde.
  **Recomendación:** no mandar push si el entrante quedó encolado para el bot (`automationQueued = true`). El traspaso del bot a una
  persona (hoy sólo re-avisa en vivo, `AiConversations.cs`/`AutomationConversations.cs`) queda **fuera** de esta tarjeta, en una aparte:
  pasa por otro camino (unidad de trabajo de Bootstrapper) y el asignado ya recibe la campana `ConversationAssigned`. Por qué: evita el
  ruido sin tocar el productor (el evento lleva el hecho; la regla vive en una línea del consumidor).
- **P-2. «Sobre esa conexión» no existe.** No hay permisos por conexión en QEP. **Recomendación:** sin asignado, avisar a todos los
  miembros activos con `messaging.conversation.read` del tenant, el mismo público del aviso en vivo de hoy (D-M5). El evento lleva
  `connectionId` para que, si algún día hay acceso por conexión, el filtro sea sólo del consumidor. Por qué: inventar un permiso por
  conexión cambia el modelo de permisos de Tenancy y el frontend, fuera del alcance de un push.
