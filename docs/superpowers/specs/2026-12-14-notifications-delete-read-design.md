# Campana: eliminar las notificaciones leídas (backend)

Tarjeta: [backend] Campana: endpoint para eliminar las notificaciones leídas — <https://trello.com/c/0IyDwS9Q>.
Spec del frontend (sólo referencia): `qep-frontend/docs/superpowers/specs/2026-12-14-notifications-delete-read-design.md`
(commit `ad69880d`). La pantalla trata el `404` como «función todavía no disponible»: se despliega primero el backend.

## 1. Qué y por qué

En la campana se puede marcar como leído, pero las entradas siguen en la lista hasta que la retención las borra (90 días,
`InAppNotificationRetentionWorker`). El owner quiere un botón «Eliminar leídas» (decidido 2026-12-14: sólo en bloque, no
una por una). Hoy `NotificationEndpoints.cs` sólo tiene list, unread-count, `{id}/read`, read-all y read-by-resource.

Criterios de aceptación (copiados de la tarjeta):

- `POST /api/v1/tenants/{tenantId}/notifications/delete-read`.
- Sin cuerpo ni `If-Match`. Sólo sesión, como el resto del grupo.
- Borra las entradas del (tenantId, memberId) del que llama con `readAt` no nulo. Nunca las de otro miembro.
- `200 { "deleted": number, "unreadCount": number }`. Sin nada que borrar, `deleted: 0`.
- `403` igual que las demás rutas de la campana.

«Borra» se entiende desde la pantalla: la entrada deja de salir en la lista y no vuelve. Por qué no es un `DELETE` físico,
en § 2.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: API

## 2. Diseño

### La pregunta de la `dedupe_key`: sí hay productores que dependen de que la fila exista

La entrada es única por `(tenant_id, member_id, dedupe_key)` (`IX_in_app_notifications_member_dedupe`) y
`InAppNotificationWriter.InsertAsync` escribe con `ON CONFLICT (tenant_id, member_id, dedupe_key) DO NOTHING`. El inbox
(`notifications.inbox_messages`, por `consumer` + `message_id`) sólo frena el **mismo** mensaje; un mensaje **distinto**
con la misma clave sólo lo frena la existencia de la fila. Verificado en el código:

| Productor (consumidor) | `dedupe_key` | ¿Otro mensaje con la misma clave? |
|---|---|---|
| `HrInAppConsumer` (due-digest) | `hr-medical-exams:{runDate}` | **Sí.** Su comentario: Hr «may publish it twice for the same day (a claim retaken after its lease expired), so the key is the day and not the message». Lo prueba `InAppHrTests.ConsumerDedupesTheSameRunDate`. |
| `HrInAppConsumer` (birthdays) | `hr-birthdays:{runDate}` | **Sí.** «Hr may republish the same digest after a crash». Además, si la entrada vuelve a ser nueva, `OnInsertedAsync` intentaría otra vez las filas de `hr_birthday_deliveries` (las frena su propia clave única, pero la entrada reaparecería). |
| `HrInAppConsumer` (exit-required) | `hr-exit-exam:{employeeId}:{dueDate}` | Clave por empleado y plazo, no por mensaje: mismo riesgo. |
| `BillingInAppConsumer` | `{prefijo}{runDate}` | **Sí.** «may publish it twice for the same day»; `InAppBillingTests.ARetakenClaimDoesNotDuplicateTheEntry`. |
| `SupportInAppConsumer` (sin asignar) | `support-unassigned:{ticket}:{since}` | Clave por tramo, no por mensaje: mismo riesgo. |
| `WmsInAppConsumer` (parada de inventario) | `wms-inventory-event-stop:{stopId}` | Por parada: «a message Wms republishes finds the entry already written». |
| Conversations, Exports, Wholesale, Support (asignación), Payroll, WMS task-notice | id del mensaje o del evento | No: la clave es del mensaje. |

Filas atadas a la entrada: `push_deliveries.in_app_notification_id` (FK `OnDelete(Cascade)`, `NotificationsDbContext`
`ConfigurePushDeliveries`) y `task_notice_escalations.in_app_notification_id`. `PushDeliveryProcessor` y
`TaskNoticeEscalationProcessor` leen `read_at`/`resolved_at` de la entrada para decidir si envían; una entrada ya leída
se salta en los dos. `NotificationsTenantDataPurger` y la retención borran por tenant y por edad.

**Decisión (la recomendación de la tarjeta, porque el caso existe):** la entrada no se borra; se marca **descartada**
con una columna nueva `dismissed_at timestamptz NULL`, y se excluye de lo que lee la pantalla. La retención la borra a
los 90 días como a cualquier otra, sin cambios. Así un digest republicado choca con la fila y no reaparece, y las filas
atadas siguen su ciclo normal.

### Piezas

| Pieza | Capa / módulo | Patrón (nombre del repo) |
|---|---|---|
| `InAppNotification.DismissedAt` (`DateTimeOffset?`, setter privado) | `Modules.Notifications.Domain` | Propiedad del agregado, como `ReadAt`/`ResolvedAt`. Sin método de dominio: el descarte es masivo y va por `ExecuteUpdateAsync`, igual que `MarkAllReadAsync`. |
| Columna `dismissed_at` | `NotificationsDbContext.ConfigureInApp` | Nombre a mano, como las demás columnas de la tabla. Sin índice nuevo: la lista ya filtra por `IX_in_app_notifications_member_created`. |
| Migración `AddInAppNotificationDismissedAt` | `Modules.Notifications.Infrastructure/Persistence/Migrations` | `Up` sólo `AddColumn` nulable (aditiva, expand/contract: los pods viejos no la leen). `Down`: `DropColumn`. **El `Up` no borra datos.** |
| `IInAppNotificationRepository.DismissReadAsync(tenantId, memberId, now, ct)` → `Task<int>` | Application (puerto) / Infrastructure (`InAppNotificationRepository`) | `ExecuteUpdateAsync` por `tenant_id` **y** `member_id`, `ReadAt != null && DismissedAt == null`; devuelve cuántas marcó. |
| Filtro `DismissedAt == null` | `InAppNotificationRepository.ListAsync` y `MarkReadAsync` | Una descartada no sale en la lista y `{id}/read` responde `404 notifications.notification.not_found`, como una que no existe. |
| `DeleteReadNotificationsCommand(TenantId)` + `DeleteReadNotificationsHandler` | `Modules.Notifications.Application/InApp/DeleteReadNotifications.cs` | CQ propio, como `MarkAllNotificationsReadHandler`: `InAppAuthorization.EnsureMemberAsync` (403 `authorization.denied`), reloj en microsegundos (`InAppTime.ToMicroseconds`), y `notificationsChanged` con `notificationId = null` al miembro **sólo si `deleted > 0`** (el writer avisa sólo lo que cambió). Sin validador: no hay texto libre ni cuerpo. |
| `DeleteReadResultDto(int Deleted, int UnreadCount)` | `InAppNotificationDtos.cs` | BFF: `UnreadCount` viaja en la respuesta para que el badge no pida otra vez (mismo motivo que `MarkAllReadResultDto`, escrito en el DTO). |
| Ruta `POST /delete-read` | `NotificationEndpoints.MapNotificationEndpoints` | En el grupo existente (`RequireAuthorization`, sin permiso). `.Produces<DeleteReadResultDto>()` y `.ProducesProblem(403)`. |
| Registro del handler | `src/Bootstrapper/Registration/NotificationsRegistration.cs` | Una línea `ICommandHandler<…>` como la de `MarkAllNotificationsReadHandler`. |

Lo que no cambia, con su motivo:

- `CountUnreadAsync`, `MarkReadByResourceAsync`, `MarkAllReadAsync`: sólo tocan `read_at IS NULL`, y una descartada
  siempre tiene `read_at` (sólo se descartan leídas y `read_at` nunca vuelve a nulo).
- `InAppNotificationWriter.ResolveAsync`: puede resolver una descartada aún sin resolver y avisar `notificationsChanged`;
  la pantalla relee y no la ve. Inofensivo, y filtrarla ahí cambiaría el contrato de resolución de otros productores.
- `PushDeliveryProcessor`, `TaskNoticeEscalationProcessor`: una descartada está leída, así que ya se salta.
- `InAppNotificationRetentionWorker` y `NotificationsTenantDataPurger`: borran por edad y por tenant, descartadas incluidas.

### Alternativas descartadas

- **`DELETE` físico (el atajo corto):** un digest de Hr o Billing republicado el mismo día, una alerta de ticket sin
  asignar del mismo tramo o una parada de inventario repetida volvería a crear la entrada que la persona borró.
- **Borrar y guardar la clave en una tabla aparte de «claves descartadas»:** más tablas, y el `INSERT … ON CONFLICT` del
  writer tendría que consultarla; la columna logra lo mismo sin tocar a los productores.
- **Reusar `resolved_at` o un valor en `data`:** `resolved_at` ya significa «el asunto se decidió en otro lado» y la
  pantalla lo dibuja; mezclarlo rompería ese significado.

## 3. Código a imitar

| Pieza nueva | Archivo |
|---|---|
| Handler y comando | `src/Modules/Notifications/Modules.Notifications.Application/InApp/MarkAllNotificationsRead.cs` |
| Método del repositorio | `MarkAllReadAsync` en `src/Modules/Notifications/Modules.Notifications.Infrastructure/InApp/InAppNotificationRepository.cs` |
| DTO de resultado | `MarkAllReadResultDto` / `MarkResourceReadResultDto` en `src/Modules/Notifications/Modules.Notifications.Application/InApp/InAppNotificationDtos.cs` |
| Ruta | `read-all` en `src/Modules/Notifications/Modules.Notifications.Api/NotificationEndpoints.cs` |
| Columna y mapeo | `ReadAt`/`ResolvedAt` en `src/Modules/Notifications/Modules.Notifications.Infrastructure/Persistence/NotificationsDbContext.cs` |
| Migración aditiva | `src/Modules/Notifications/Modules.Notifications.Infrastructure/Persistence/Migrations/20261205040651_AddConversationPushDeliveries.cs` (su `AddColumn conversation_id`) |
| Pruebas de endpoint | `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/InAppNotificationEndpointsTests.cs` (`ReadAllWithoutABodyMarksEverything`, `AnotherTenantInTheRouteIs403`, `AnotherMembersEntryIs404OnRead`) |
| Prueba de republicación | `InAppHrTests.ConsumerDedupesTheSameRunDate` en `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/InAppHrTests.cs` |
| Evidencia | `tests/Shared/ApiEvidence.cs`, usado como en `tests/Modules/ApiAccess/Modules.ApiAccess.IntegrationTests/ApiKeyAdminApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: el `Up` nunca borra datos; BFF (motivo en el DTO); aislamiento de tenant en doble capa (403, nunca 404);
  TDD con RED y GREEN literales; edición de `.cs` sin PowerShell (`Set-Content` deja mojibake); `Api.exe` bloquea el build.
- `.claude/rules/build-y-despliegue.md`: migración expand/contract; se genera con
  `dotnet ef migrations add AddInAppNotificationDismissedAt --project src/Modules/Notifications/Modules.Notifications.Infrastructure --context NotificationsDbContext -o Persistence/Migrations`.
- `.claude/rules/pruebas-y-entorno-local.md`: harness de integración y motor de contenedores (Kiri en Windows).
- `.claude/rules/wms.md` (líneas de `push_deliveries`): la entrega de un push se decide con `read_at` de la entrada; no se toca.

## 5. Archivos

Crear:

- `src/Modules/Notifications/Modules.Notifications.Application/InApp/DeleteReadNotifications.cs` — comando y handler.
- `src/Modules/Notifications/Modules.Notifications.Infrastructure/Persistence/Migrations/<ts>_AddInAppNotificationDismissedAt.cs` y su `.Designer.cs` — columna `dismissed_at`.

Modificar:

- `src/Modules/Notifications/Modules.Notifications.Domain/InAppNotification.cs` — propiedad `DismissedAt`.
- `src/Modules/Notifications/Modules.Notifications.Infrastructure/Persistence/NotificationsDbContext.cs` — mapeo de `dismissed_at`.
- `src/Modules/Notifications/Modules.Notifications.Infrastructure/Persistence/Migrations/NotificationsDbContextModelSnapshot.cs` — lo regenera `ef`.
- `src/Modules/Notifications/Modules.Notifications.Application/InApp/IInAppNotificationRepository.cs` — `DismissReadAsync`.
- `src/Modules/Notifications/Modules.Notifications.Infrastructure/InApp/InAppNotificationRepository.cs` — `DismissReadAsync` y filtro en `ListAsync`/`MarkReadAsync`.
- `src/Modules/Notifications/Modules.Notifications.Application/InApp/InAppNotificationDtos.cs` — `DeleteReadResultDto`.
- `src/Modules/Notifications/Modules.Notifications.Api/NotificationEndpoints.cs` — ruta `delete-read`.
- `src/Bootstrapper/Registration/NotificationsRegistration.cs` — registro del handler.
- `tests/Modules/Notifications/Modules.Notifications.UnitTests/NotificationsDbContextMappingTests.cs` — columna nulable.
- `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/InAppTestSupport.cs` — `dismissed_at` en `EntriesAsync`/`InAppRow`.
- `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/InAppNotificationEndpointsTests.cs` — pruebas del endpoint.
- `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/InAppHrTests.cs` — prueba de republicación.

## 6. Pasos

Un solo bloque. Cada paso: RED (la prueba primero, con su salida literal), luego GREEN. Integración filtrada por nombre.

1. **Mapeo y migración.** Prueba primero: en `NotificationsDbContextMappingTests.InAppNotificationsMapToTheirTableAndIndexes`
   (o una nueva `InAppNotificationsHaveANullableDismissedAt`) afirmar que la propiedad `DismissedAt` existe, se llama
   `dismissed_at` y es nulable. RED: no compila (falta la propiedad). Cambio: propiedad en `InAppNotification`, mapeo en
   `ConfigureInApp`. Entonces `TheModelHasNoChangesPendingAMigration` queda en rojo; se genera la migración con el
   comando de § 4 y queda verde. Revisar el `Up`: sólo `AddColumn` nulable.
2. **El endpoint borra las leídas del que llama.** Prueba primero, `DeleteReadRemovesOnlyTheCallersReadEntries`: el dueño
   con dos entradas leídas y una sin leer, otro miembro con una leída (`InsertEntryAsync` + `read-all` o `{id}/read`);
   `POST …/notifications/delete-read` sin cuerpo → `200 { deleted: 2, unreadCount: 1 }`; `GET …/notifications` del
   dueño devuelve sólo la sin leer; la entrada del otro miembro sigue con `dismissed_at` nulo (`EntriesAsync`). Escribe
   la evidencia **`Campana_eliminar_leidas_200.json`** con `ApiEvidence.WriteAsync` (contrato `{ prueba, peticion,
   respuesta }` de `evidencia.md`, en `TestResults/evidencia`). RED: `404` (la ruta no existe). Cambio: DTO, puerto,
   repositorio (`DismissReadAsync` y filtro en `ListAsync`), handler, ruta y registro.
   Cubre: ruta y método, sin cuerpo ni `If-Match`, sólo las leídas del (tenant, member), nunca otro miembro, forma `200`.
3. **Nada que borrar.** Prueba primero, `DeleteReadWithNothingReadIsZero`: una entrada sin leer; la llamada →
   `200 { deleted: 0, unreadCount: 1 }`; una segunda llamada tras un borrado real también da `deleted: 0`; con
   `deleted: 0` el `RecordingMemberPublisher` no recibe aviso, con `deleted > 0` recibe un `notificationsChanged`. RED
   según lo que falte del paso 2 (al menos el aviso condicional). Cubre: `deleted: 0`.
4. **403 como el resto de la campana.** Prueba primero: agregar la ruta nueva a `AnotherTenantInTheRouteIs403` (o una
   `DeleteReadForAnotherTenantIs403`) → `403` con `code = authorization.denied`. Escribe la evidencia
   **`Campana_eliminar_leidas_otro_tenant_403.json`** con `ApiEvidence.WriteAsync`. Cubre: el `403`.
5. **Una descartada no se puede marcar.** Prueba primero, `ADeletedEntryIs404OnRead`: tras `delete-read`,
   `POST …/{id}/read` de esa entrada → `404 notifications.notification.not_found`. RED: `200`. Cambio: filtro
   `DismissedAt == null` en `MarkReadAsync`.
6. **No vuelve si el productor la republica.** Prueba primero, en `InAppHrTests`,
   `ADeletedDigestDoesNotComeBackWhenRepublished`: un due-digest de `2026-11-20`, drenar, marcar leída, `delete-read`;
   publicar otro mensaje con el mismo `runDate`, drenar; la lista del miembro queda vacía, `unread-count` en 0 y en la
   tabla sigue **una** fila (descartada). Debe pasar con lo de los pasos 1–2; si se hubiera hecho `DELETE` físico, falla
   (la entrada reaparece). Es la prueba que protege la decisión de § 2: no se borra aunque «ya esté verde».
7. Cierre del bloque: clase `InAppNotificationEndpointsTests` e `InAppHrTests` completas una vez, y las unitarias del módulo.

Archivos de evidencia esperados en `TestResults/evidencia/`: `Campana_eliminar_leidas_200.json` (paso 2) y
`Campana_eliminar_leidas_otro_tenant_403.json` (paso 4).

## 7. Atajos prohibidos

- `DELETE` físico de las entradas: reaparecen con la próxima republicación (§ 2).
- Un `Up` que borre, acorte o reescriba datos de `in_app_notifications` (por ejemplo, «limpiar» las leídas viejas al migrar).
- Filtrar por `member_id` sólo en la ruta o en el handler: el repositorio filtra por `tenant_id` **y** `member_id`.
- Armar el `403` o el `404` a mano en el handler en vez de `InAppAuthorization` / `ResourceNotFoundException`.
- Ocultar las descartadas en el mapper o en el endpoint en vez de en la consulta del repositorio.
- Tocar `InAppNotificationRetentionWorker` o los consumidores para «compensar» el descarte.
- Pruebas que miran sólo el status HTTP: cada una afirma lo que ve la pantalla (lista, conteo) o la fila del otro miembro.
- Evidencia tomada a mano (un `curl` o una captura del agente): sólo la escriben las pruebas con `ApiEvidence`.
- Datos reales en una captura o un `.json`: sólo datos de seed del harness.
- Editar `.cs` con `Set-Content`/`Out-File` de PowerShell 5.1.

## 8. Lo que queda al criterio del implementador

- Si el paso 1 extiende `InAppNotificationsMapToTheirTableAndIndexes` o agrega una prueba aparte.
- Si el paso 4 amplía `AnotherTenantInTheRouteIs403` o crea una prueba propia (la evidencia del `403` va igual).
- El texto de los comentarios XML (en inglés, como el resto del módulo) y del motivo BFF en `DeleteReadResultDto`.
- El orden interno de los pasos 2 y 3 si conviene escribir ambas pruebas antes del primer GREEN.
