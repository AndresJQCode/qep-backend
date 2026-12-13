# Messaging: FK del horario traducida, aviso a la bandeja con guarda, backoff del listener y limitador de webhooks por proveedor

Tarjeta: Trello `uRx3IXEd`, «[backend] Messaging: 500 por FK de horario, notificación sin guarda y listener que pierde eventos».
Rama: `fix/messaging-fk-notify-listener`. **Sin migraciones. Sin código de error nuevo.** Cambian status que hoy salen 500
(ver «Contrato HTTP» al final de la sección 1).

Pedido literal de la tarjeta:

> Casos:
> 1. `FK_connection_business_hours_schedule` (Restrict) no se traduce en `MessagingSaveChanges`. Borrar un horario mientras se
>    asigna a una conexión sale 500 en vez de 409/412. Recordar que la FK Restrict responde `23001`, no `23503`.
> 2. `ConversationAssignment.cs:68` y `ConversationLifecycle.cs:66/88/115/186/229` llaman `notifier.ConversationChangedAsync` sin
>    try/catch después del commit. Un fallo de `pg_notify` devuelve 500 con el cambio ya guardado. Las rutas de mensajes
>    programados sí lo envuelven.
> 3. `MessagingEventsListener` sólo reinicia `attempt` al apagar. Tras 5 desconexiones queda fijo en 30 s y pierde los eventos de
>    ese hueco.
> 4. (Plausible) Los webhooks de Meta, Instagram y Shopify comparten una sola partición de concurrencia (64 + cola de 256). El
>    tráfico anónimo la llena, porque la firma se verifica después de leer el cuerpo.
>
> Arreglo propuesto: 1. Traducir la FK por nombre de índice. 2. Envolver la notificación igual que en los programados. 3. Reiniciar
> el backoff tras una conexión estable. 4. Particionar el limitador por proveedor.

## 1. Qué y por qué

Verificación de cada caso contra el código de `develop` (`f5eb428d1`), que manda sobre la tarjeta:

- **Caso 1 — confirmado, con un matiz.** `MessagingSaveChanges.SaveAsync`
  (`src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingSaveChanges.cs`) no tiene ningún `catch` para
  `FK_connection_business_hours_schedule` (declarada en `MessagingDbContext.cs:836-837` con `OnDelete(Restrict)`). La FK salta por
  dos lados distintos, con dos significados distintos:
  - **Borrar el horario** cuando todavía tiene una fila en `connection_business_hours` → `23001 restrict_violation` (precedente
    `WmsUnitOfWork.cs:793`). Hoy `DeleteBusinessHoursHandler` (`BusinessHours.cs:416-456`) lo frena antes con
    `messaging.business_hours.in_use`, y el token `version` del horario convierte en 412 casi toda carrera con un `PUT` del mismo
    horario; la FK es la red de esa comprobación (así lo dice el comentario de `MessagingDbContext.cs:835`) y, cuando se dispara,
    sale 500.
  - **Asignar una conexión a un horario que ya no existe** → `23503 foreign_key_violation` sobre el `INSERT` (o el `UPDATE` de
    `MoveTo`) de `connection_business_hours`. Pasa cuando un `PUT /business-hours/{id}` con `connectionIds` llega a guardar
    después de que un `DELETE` del mismo horario ya hizo commit: dentro del `SaveChanges` del `PUT`, si el `INSERT` de la
    asignación corre antes que el `UPDATE … WHERE version` del horario, sale 500 en vez del 412 que tocaba. Éste es el 500
    realista de «borrar un horario mientras se asigna».
- **Caso 2 — confirmado.** Las seis llamadas están tal cual y sin guarda: `ConversationAssignment.cs:68`
  (`ConversationAssignmentSteps.CommitAsync`, que usan tomar, transferir, liberar, cambiar cliente y bloquear) y
  `ConversationLifecycle.cs:66` (marcar leída), `:88` (no leída), `:115` (no leída desde un mensaje), `:186` (resolver) y `:229`
  (reabrir). Todas van **después** del commit. `PgMessagingNotifier` hace un `pg_notify` por el `DbContext` del scope y su propio
  resumen dice «un fallo acá se registra arriba»: el contrato del puerto es que quien llama lo atrapa. Los programados lo hacen
  (`ScheduledMessageManager.NotifyAsync`), igual que `OutboundSettlement`, `ScheduledMessageDispatcher` y los adaptadores de
  Bootstrapper (`AutomationConversations`, `AiConversations`, `ConversationCustomerResolver`, `SupportConversationEvents`). En
  marcar leída el fallo además se come el acuse a Meta (`readReceipts.SendAsync` va después del aviso).
- **Caso 3 — confirmado.** En `MessagingEventsListener.ExecuteAsync` (`Realtime/MessagingEventsListener.cs:44-71`) `attempt = 0`
  sólo corre cuando `ListenAsync` vuelve sin excepción, y `ListenAsync` sólo vuelve al cancelar el host. Cada caída suma uno para
  siempre: desde la quinta caída de la vida del pod cada reconexión espera 30 s aunque la conexión anterior llevara días arriba.
  Matiz: `pg_notify` no se reenvía, así que el hueco de una caída **siempre** pierde eventos (el polling relajado del frontend lo
  cubre); el defecto es que el hueco crece de 1 s a 30 s. El hermano `RealtimeEventsListener` (Bootstrapper) ya lo resolvió
  reiniciando al entrar en `LISTEN` (`RealtimeEventsListener.cs:73-75`, `onListening`).
- **Caso 4 — confirmado que la partición es una sola; se arregla aquí, con alcance acotado.** `Program.cs:173-186` registra
  `RateLimiterPolicies.Webhook` con `partitionKey: "webhook"` fijo, y las tres rutas lo usan (`Program.cs:403-407`:
  `/api/webhooks/whatsapp`, `/api/webhooks/instagram`, `/api/webhooks/shopify`). El rechazo es 429 (`Program.cs:117`). Que la
  firma se verifica después de leer el cuerpo es cierto e inevitable (el HMAC es sobre el cuerpo: `WebhookBodyReader.ReadAsync`
  antes de `ReceiveWebhookCommand`). Particionar por proveedor **no** impide que tráfico anónimo llene la partición de un
  proveedor; sí impide que una ráfaga o un abuso en una ruta (por ejemplo Shopify, o el historial de coexistencia de WhatsApp)
  deje en 429 a las otras. No es una decisión de producto: es aislamiento técnico dentro del mismo patrón que ya usa
  `Credentials` (partición por patrón de ruta, `Program.cs:137-151`). Ver la decisión registrada en la sección 2.

Criterios de aceptación:

- **CA-1a.** Un guardado de Messaging que borra un horario con una asignación en `connection_business_hours` responde
  `MessagingDomainException` con `messaging.business_hours.in_use` (422, el mismo código y status que ya da
  `DeleteBusinessHoursHandler`), no 500.
- **CA-1b.** Un guardado de Messaging que inserta o mueve una asignación hacia un horario que ya no existe responde
  `RequestConcurrencyException` `concurrency.conflict` (412), no 500. Mismo criterio que `TeamMembersTeamForeignKey`
  (`MessagingSaveChanges.cs:246-254`): el recurso cambió (lo borraron) mientras se guardaba.
- **CA-1c.** La traducción discrimina por el nombre de la restricción (`FK_connection_business_hours_schedule`), no sólo por
  `SqlState`: un `23503`/`23001` de otra FK del módulo sigue saliendo como hoy.
- **CA-2.** Si el aviso a la bandeja (`IMessagingNotifier.ConversationChangedAsync`) falla después del commit, tomar, transferir,
  liberar (y todo lo que pasa por `ConversationAssignmentSteps.CommitAsync`), marcar leída, marcar no leída, no leída desde un
  mensaje, resolver y reabrir responden igual que sin el fallo (200/204 con su cuerpo), el cambio queda guardado, y el fallo
  queda en el log como warning con el id de la conversación. En marcar leída, el acuse a Meta se sigue enviando.
- **CA-3.** Después de una caída de la conexión que ya había llegado a `LISTEN`, el listener reconecta con el primer escalón (1 s),
  sin importar cuántas caídas hubo antes. Las fallas seguidas **sin** llegar a `LISTEN` (base caída, cadena mala) siguen escalando
  1 s, 2 s, 5 s, 10 s, 30 s.
- **CA-4.** Con la partición de un proveedor llena (permisos y cola), una petición a otra ruta de webhook no recibe 429. Cada ruta
  conserva el mismo `ConcurrencyLimit` y `QueueLimit` de `Messaging:Webhook` que hoy, ahora por proveedor.

Prototipo: no aplica (backend).

Necesidad: no aplica.

Evidencia: API

Contrato HTTP: **sin código de error nuevo ni campo nuevo.** Cambian status de casos que hoy son 500:
`DELETE /api/v1/tenants/{tenantId}/messaging/business-hours/{id}` puede responder 422 `messaging.business_hours.in_use` por la
red de la FK (ya documentado para ese endpoint); `POST`/`PUT` de `business-hours` con `connectionIds` pueden responder 412
`concurrency.conflict` (ya documentado para el `PUT`); las rutas del caso 2 dejan de responder 500 por un `pg_notify` caído. Los
webhooks siguen respondiendo 429 al saturarse, ahora por proveedor. El frontend ya maneja `in_use` y `concurrency.conflict` en la
pantalla de horarios: no hace falta tarjeta `[frontend]`.

Migración: **ninguna.** El nombre de la FK no cambia; sólo se le da una constante en `MessagingDbContext`.

## 2. Diseño

**Pieza 1 — traducción de la FK del horario (Infrastructure, `Modules.Messaging.Infrastructure.Persistence`).**
Patrón: traducción por nombre de restricción en el punto central de guardado del módulo, `MessagingSaveChanges.SaveAsync`, que ya
usan `MessagingUnitOfWork`, `BusinessHoursRepository.SwapDefaultAsync` y los demás `SaveChanges` del módulo.

- `MessagingDbContext` gana `public const string ConnectionBusinessHoursScheduleForeignKey = "FK_connection_business_hours_schedule";`,
  junto a `ConnectionBusinessHoursPrimaryKey`, y `ConfigureBusinessHours` lo usa en `HasConstraintName(...)` (mismo valor: el
  snapshot y la migración no cambian, `dotnet ef migrations has-pending-model-changes` debe seguir limpio).
- Dos `catch (DbUpdateException) when (...)` nuevos en `MessagingSaveChanges.SaveAsync`, al lado del de
  `TeamMembersTeamForeignKey`, con comentario que cite este spec:
  - `SqlState == PostgresErrorCodes.RestrictViolation` (23001) y `ConstraintName == ConnectionBusinessHoursScheduleForeignKey` →
    `throw new MessagingDomainException(MessagingErrorCodes.BusinessHoursInUse, "The business hours schedule is assigned to connections: unassign them first.", exception)`.
  - `SqlState == PostgresErrorCodes.ForeignKeyViolation` (23503) y el mismo nombre →
    `throw new RequestConcurrencyException("concurrency.conflict", "Another request deleted the business hours schedule first.", exception)`.
  - Aquí **no** se aplica «acepta `ForeignKeyViolation or RestrictViolation`» en un solo `catch`: cada `SqlState` tiene un
    significado distinto en esta FK (borrar el padre contra insertar el hijo), y el repo ya verificó que borrar el padre de una
    `RESTRICT` da 23001 (`WmsUnitOfWork.cs:793`). Si la prueba de CA-1a mostrara un 23503 al borrar el padre, el `catch` de borrado
    pasa a aceptar los dos `SqlState` **y** a distinguir por `PostgresException.TableName` (`business_hours_schedules` contra
    `connection_business_hours`); eso se anota en el comentario de cierre.
- El status lo pone `src/Api/ApiExceptionHandler.cs` (`MessagingDomainException` → 422, `RequestConcurrencyException` → 412). Ningún
  handler cambia.

**Pieza 2 — aviso a la bandeja con guarda (Application, `Modules.Messaging.Application`).**
Patrón: helper inyectable de Application que corre después del commit, atrapa y registra con `ILogger` (como `ReadReceipts`,
`ReadReceipts.cs:12-46`, que ya hace eso mismo con el acuse a Meta).

- Clase nueva `ConversationChangeNotice` (`internal sealed partial`, o `public` si DI/pruebas lo piden, como `ReadReceipts`), con
  `IMessagingNotifier` e `ILogger<ConversationChangeNotice>`, y un método `Task NotifyAsync(Guid tenantId, Guid conversationId)`:
  llama `notifier.ConversationChangedAsync(tenantId, conversationId, CancellationToken.None)` (el cambio ya está commiteado; el
  aviso no depende de que el cliente siga esperando, igual que `ScheduledMessageManager.NotifyAsync`), y
  `catch (Exception exception) when (exception is not OperationCanceledException)` → `LogNotifyFailed` (warning, `[LoggerMessage]`,
  con `ConversationId`, sin payload), y sigue.
- `ConversationAssignmentSteps` y los cinco handlers de `ConversationLifecycle.cs` (`MarkConversationReadHandler`,
  `MarkConversationUnreadHandler`, `MarkUnreadFromMessageHandler`, `ResolveConversationHandler`, `ReopenConversationHandler`)
  reciben `ConversationChangeNotice` en lugar de `IMessagingNotifier` y llaman `notice.NotifyAsync(...)` en las seis líneas.
- Registro: `services.AddScoped<ConversationChangeNotice>();` en `QepServiceCollectionExtensions.cs`, junto a
  `AddScoped<ReadReceipts>()` (línea ~2509).
- El puerto `IMessagingNotifier` y `PgMessagingNotifier` no cambian.

**Pieza 3 — backoff del listener (Infrastructure, `Modules.Messaging.Infrastructure.Realtime`).**
Patrón: el de `RealtimeEventsListener` (Bootstrapper), del que este listener es el original declarado: `ListenAsync` recibe un
`Action onListening` que se invoca justo después de que `LISTEN messaging_events` responde, y `ExecuteAsync` le pasa
`() => attempt = 0`. El `attempt = 0` de la línea 51 queda sin propósito y se quita (o se deja con comentario si el implementador
lo prefiere, ver sección 8). El comentario de la clase dice que el backoff se reinicia al volver a `LISTEN`.

**Pieza 4 — limitador de webhooks por proveedor (Api, `src/Api/Program.cs`).**
Patrón: la partición por patrón de ruta de `RateLimiterPolicies.Credentials` (`Program.cs:137-151`). La política `Webhook` sigue
siendo una sola, de concurrencia y por pod, pero su `partitionKey` pasa de `"webhook"` a
`(httpContext.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "webhook"`. Las tres rutas son constantes
(`WhatsAppWebhookEndpoints.Route`, `InstagramWebhookEndpoints.Route`, `ShopifyWebhookEndpoints.Route`) y el `GET` de verificación
comparte patrón con su `POST`, así que hay a lo sumo tres particiones. Se usa el patrón y no `Request.Path` porque el path admite
variantes de mayúsculas que abrirían particiones nuevas. Los valores siguen saliendo de `MessagingWebhookOptions`
(`ConcurrencyLimit`, `QueueLimit`), sin configuración nueva. Se actualizan los comentarios de `Program.cs` (169-172, 404, 406),
el resumen de `RateLimiterPolicies.Webhook` y la regla de `.claude/rules/messaging.md` que dice «concurrencia global con cola».

**Decisión registrada (no bloquea, se nombra en el cierre):** con tres particiones, el techo de trabajo simultáneo de webhooks en
un pod sube de 64 a 3 × 64 en el peor caso (los tres proveedores saturados a la vez). Se acepta porque Shopify no tiene clientes
conectados (`messaging.md`, «Shopify todavía no cuenta») e Instagram es de bajo volumen, y porque el permiso se ocupa sobre todo
leyendo el cuerpo, antes de pedir conexión de base. El riesgo residual que la tarjeta describe —tráfico anónimo que llena la
partición de **un** proveedor— no se resuelve en este repo: su mitigación es de borde (permitir sólo las IP de Meta y Shopify en
el ingress o en Cloudflare, repo `migracion-k8s`) y queda anotada como sugerencia en el comentario de cierre, no como trabajo de
esta tarjeta.

**Alternativas descartadas.**

- Caso 1, camino corto: un `catch` genérico de `23503`/`23001` sin mirar el nombre. Descartado: el módulo tiene otras FK
  (`FK_team_members_team`) y la regla del repo obliga a discriminar por nombre.
- Caso 1: cambiar la FK a `Cascade` o quitarla. Descartado: es la red de `in_use`, cambiarla es una migración y borraría
  asignaciones vivas en un `Up` (regla dura del `CLAUDE.md`).
- Caso 1: un 409 nuevo para el borrado. Descartado: inventa un código; `in_use` ya es el que el frontend sabe leer en esa pantalla.
- Caso 2, camino corto: copiar el `try/catch` vacío de `ScheduledMessageManager.NotifyAsync` en las seis líneas. Descartado:
  duplica seis veces y traga el error sin log, cuando Application sí puede registrar (`ReadReceipts`).
- Caso 2: volver «best effort» a `PgMessagingNotifier`. Descartado: cambia el contrato del puerto que otros llamadores
  (Bootstrapper, webhook) ya manejan arriba, y esconde el fallo a quien quiera reaccionar.
- Caso 3: reiniciar sólo tras N segundos de conexión estable, con reloj inyectado. Descartado: inventa un umbral y se aparta del
  hermano `RealtimeEventsListener`; reiniciar al entrar en `LISTEN` es lo que el repo ya hace.
- Caso 3: extraer un helper de backoff común a los dos listeners. Descartado aquí: están en assemblies distintos
  (Bootstrapper no abre internos de Messaging, `RealtimeEventsListener.cs:14-15`); sería un cambio de arquitectura aparte.
- Caso 4: tres políticas nuevas (`WebhookWhatsApp`, …). Descartado: obliga a tocar `RateLimiterPolicyTests` (lista
  `NotFixedWindow`) y los `Map…Webhook` sin ganar nada sobre la partición por patrón, que ya es el patrón del repo.
- Caso 4: partición por IP. Descartado por el spec 2026-10-09 §8.2: Meta manda desde pocas IP compartidas.
- Caso 4: dejarlo fuera como «plausible». Descartado: la partición única está verificada en el código y el arreglo es chico y
  con precedente.

## 3. Código a imitar

- Pieza 1, traducción por nombre: `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingSaveChanges.cs`
  (el `catch` de `TeamMembersTeamForeignKey`, líneas 246-254) y, para `23001`,
  `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WmsUnitOfWork.cs` (líneas 783-805).
- Pieza 1, pruebas: `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/BusinessHoursPersistenceTests.cs`
  (`DeletingAnAssignedScheduleIsRestricted` para sembrar la asignación por SQL, `TwoAssignmentsOfTheSameConnectionAreAConcurrencyConflict`
  y `TwoDefaultsAreADefaultConflict` para afirmar la excepción traducida por la unidad de trabajo).
- Pieza 2, helper con log después del commit: `src/Modules/Messaging/Modules.Messaging.Application/ReadReceipts.cs`.
- Pieza 2, pruebas: `tests/Modules/Messaging/Modules.Messaging.UnitTests/ScheduledMessageManagementTests.cs`
  (`AFailingNotifierDoesNotUndoTheEdit`, con `FakeMessagingNotifier.Fail` de `MessagingTestBed.cs:1036-1059`) y el armado de
  `ConversationAssignmentSteps` en `tests/Modules/Messaging/Modules.Messaging.UnitTests/OpenCustomerConversationHandlerTests.cs`
  (líneas 257-271).
- Pieza 3: `src/Bootstrapper/Realtime/RealtimeEventsListener.cs` (`ListenWithBackoffAsync` y `ListenAsync(..., Action onListening, ...)`);
  pruebas: `tests/Bootstrapper/Bootstrapper.UnitTests/Realtime/RealtimeEventsListenerTests.cs` (logger que captura warnings) y
  `tests/Bootstrapper/Bootstrapper.UnitTests/StartupLockTests.cs` (líneas ~150-181, `pg_terminate_backend` por `application_name`).
- Pieza 4: `src/Api/Program.cs` (política `Credentials`, líneas 137-151); pruebas:
  `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/WebhookLoadTests.cs` (POST al webhook con el cliente del host).

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: «Traducir errores de base va en Infrastructure, no en Application», «Discriminar por
  nombre de índice, no sólo por `SqlState 23505`», «Una FK `OnDelete(Restrict)` responde `23001 restrict_violation`, no `23503`»,
  y «Ningún status HTTP se arma a mano en un handler: el mapeo es central en `src/Api/ApiExceptionHandler.cs`».
- `CLAUDE.md` § Convenciones del backend, BFF: el 412 y el 422 que se devuelven son los que la pantalla de horarios ya sabe leer.
- `CLAUDE.md` § Reglas duras: TDD obligatorio con RED y GREEN literales; no inventar (sin códigos ni configuración nuevos); el `Up`
  de una migración nunca borra datos (por eso no se toca la FK).
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición, nunca con `Set-Content` de PowerShell 5.1; un
  subagente en un worktree usa rutas absolutas del worktree.
- `CLAUDE.md` § Verificación: el implementador corre build, unitarias e integración **filtrada por el nombre de sus pruebas**; el
  gate (`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama.
- `.claude/rules/messaging.md`: «cualquier `SaveChanges` fuera de `MessagingUnitOfWork` pasa por `MessagingSaveChanges.SaveAsync`,
  que es donde viven las traducciones por nombre de índice»; y la entrada del webhook de Meta («su limitador `webhook` no es el
  `Public`: es concurrencia global con cola, porque un 429 hace que Meta reintente hasta 7 días»), que se actualiza a «por
  proveedor».
- `.claude/rules/infra-valkey-sesiones.md`: el listener de tiempo real lee `ConnectionStrings:QepDatabaseListener` y cae a
  `QepDatabase` (`ListenerConnectionString`); la prueba del caso 3 le pasa la cadena por configuración, sin tocar esa resolución.
- `.claude/rules/pruebas-y-entorno-local.md`: lógica nueva con pruebas unitarias cuando no toca base ni HTTP; las de integración
  piden `RentAsync()` y, si cambian configuración o servicios del host, levantan host propio con un comentario de una línea del
  motivo; `Seed__Enabled=false` en esta máquina; no poner `QepDatabaseListener` en user-secrets.

## 5. Archivos

Producción:

- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingDbContext.cs` — constante
  `ConnectionBusinessHoursScheduleForeignKey` y su uso en `HasConstraintName`.
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingSaveChanges.cs` — los dos `catch` de la FK del
  horario (23001 → `in_use`, 23503 → `concurrency.conflict`).
- `src/Modules/Messaging/Modules.Messaging.Application/ConversationChangeNotice.cs` (nuevo) — aviso a la bandeja después del
  commit, con `CancellationToken.None`, que atrapa y registra el fallo.
- `src/Modules/Messaging/Modules.Messaging.Application/ConversationAssignment.cs` — `ConversationAssignmentSteps` usa
  `ConversationChangeNotice`.
- `src/Modules/Messaging/Modules.Messaging.Application/ConversationLifecycle.cs` — los cinco handlers usan `ConversationChangeNotice`.
- `src/Bootstrapper/QepServiceCollectionExtensions.cs` — `AddScoped<ConversationChangeNotice>()`.
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Realtime/MessagingEventsListener.cs` — reinicio del backoff al entrar en
  `LISTEN` y su comentario.
- `src/Api/Program.cs` — partición de la política `Webhook` por patrón de ruta y comentarios.
- `src/Api/RateLimiterPolicies.cs` — resumen de `Webhook`: concurrencia por proveedor.
- `.claude/rules/messaging.md` — la entrada del webhook dice «por proveedor (patrón de ruta)».
- `README.md` — sólo si § Mensajería describe el limitador como una sola partición global (el implementador lo verifica y lo
  corrige; si no lo dice, no se toca).

Pruebas:

- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/BusinessHoursPersistenceTests.cs` — dos pruebas nuevas del caso 1.
- `tests/Modules/Messaging/Modules.Messaging.UnitTests/ConversationChangeNoticeTests.cs` (nuevo) — el helper registra el fallo y no
  lanza.
- `tests/Modules/Messaging/Modules.Messaging.UnitTests/ConversationNotifyFailureTests.cs` (nuevo) — los seis caminos del caso 2 con
  el notificador caído.
- `tests/Modules/Messaging/Modules.Messaging.UnitTests/OpenCustomerConversationHandlerTests.cs` — sólo el armado de
  `ConversationAssignmentSteps` (constructor nuevo), para que siga compilando.
- `tests/Modules/Messaging/Modules.Messaging.UnitTests/MessagingEventsListenerTests.cs` (nuevo) — sin base alcanzable el backoff
  escala (control del caso 3).
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/MessagingEventsListenerReconnectTests.cs` (nuevo) — con Postgres,
  caídas repetidas después de `LISTEN` reconectan siempre en 1 s.
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/WebhookLimiterPartitionTests.cs` (nuevo) — una ruta saturada no deja
  en 429 a otra.

## 6. Pasos

Bloques sugeridos (CLAUDE.md § Ejecución de planes por bloques): A = pasos 1-2, B = pasos 3-4, C = pasos 5-7. Cada paso es un
commit. RED antes que GREEN, con la salida literal de los dos; mientras se itera, integración filtrada por nombre
(`--filter "FullyQualifiedName~<Prueba>"`), con `$env:Seed__Enabled = "false"`.

1. **CA-1a, borrar un horario con asignación.** Prueba primero, en `BusinessHoursPersistenceTests`:
   `DeletingAnAssignedScheduleThroughTheUnitOfWorkIsInUse`. Siembra un horario con `SaveAsync`, inserta por SQL una fila de
   `connection_business_hours` que lo apunta (como `DeletingAnAssignedScheduleIsRestricted`), carga el horario con
   `IBusinessHoursRepository.FindAsync`, lo quita con `Remove` y guarda con `IMessagingUnitOfWork.SaveChangesAsync`. Afirma
   `MessagingDomainException` con `Code == MessagingErrorCodes.BusinessHoursInUse` (literal esperado:
   `"messaging.business_hours.in_use"`) y que el horario sigue en la tabla. RED: hoy sale `DbUpdateException` (500). Cambio:
   constante `ConnectionBusinessHoursScheduleForeignKey` en `MessagingDbContext` y el `catch` de 23001 en `MessagingSaveChanges`.
2. **CA-1b y CA-1c, asignar a un horario que ya no existe.** Prueba primero:
   `AssigningAConnectionToADeletedScheduleIsAConcurrencyConflict`. Siembra un horario, lo borra por SQL, y por el repositorio
   agrega `ConnectionBusinessHours.Create(connectionId, tenantId, <id borrado>, Now)` y guarda por la unidad de trabajo. Afirma
   `RequestConcurrencyException` con `Code == "concurrency.conflict"` y que `connection_business_hours` quedó vacía. Para CA-1c,
   en la misma prueba o en una hermana (`AnotherForeignKeyIsNotTranslatedAsTheSchedule`), un `23503` de otra FK
   (por ejemplo `team_members` hacia un equipo inexistente, que ya traduce su propio `catch` a 412 con otro mensaje) no sale con el
   mensaje del horario: se afirma el `Message` de la excepción. RED: hoy sale `DbUpdateException`. Cambio: el `catch` de 23503.
   Correr las dos pruebas del paso 1 y 2 filtradas, y después la clase `BusinessHoursPersistenceTests` completa una vez.
3. **CA-2, helper.** Prueba primero, en `ConversationChangeNoticeTests` (unitaria):
   `AFailingNotifierIsLoggedAndDoesNotThrow` — con `FakeMessagingNotifier { Fail = new InvalidOperationException("pg_notify caído") }`
   y un logger de prueba que captura, `NotifyAsync` termina sin lanzar y hay un warning con la excepción y el id de la
   conversación; y `ANotifierThatWorksPublishesTheChange` — sin `Fail`, `Events` tiene un `ConversationChanged` con ese tenant y
   esa conversación. RED: no compila (la clase no existe; la evidencia es la salida del build). Cambio: `ConversationChangeNotice`
   y su registro en `QepServiceCollectionExtensions`.
4. **CA-2, los seis caminos.** Pruebas primero, en `ConversationNotifyFailureTests` (unitarias, con `MessagingTestBed`,
   `AggregateConversationRepository` y el armado de `OpenCustomerConversationHandlerTests`), todas con
   `bed.Notifier.Fail = new InvalidOperationException("pg_notify caído")`:
   `TakingAConversationSucceedsWhenTheNotifierFails` (devuelve el resumen con el asesor asignado y el cambio quedó en el repositorio),
   `MarkingReadSucceedsAndStillSendsTheReceiptWhenTheNotifierFails` (devuelve `true` y el acuse a Meta salió),
   `MarkingUnreadSucceedsWhenTheNotifierFails`, `MarkingUnreadFromAMessageSucceedsWhenTheNotifierFails`,
   `ResolvingSucceedsWhenTheNotifierFails` (estado `Resolved` en el resumen) y `ReopeningSucceedsWhenTheNotifierFails` (estado
   `Open`). RED: lanzan `InvalidOperationException`. Cambio: `ConversationAssignmentSteps` y los cinco handlers reciben
   `ConversationChangeNotice` y lo llaman en las seis líneas; se ajusta el armado en `OpenCustomerConversationHandlerTests`. Si el
   banco unitario no alcanza para armar algún handler sin inventar dobles de piezas propias, esa prueba va como integración con
   host propio que reemplaza `IMessagingNotifier` por uno que lanza (`ConfigureTestServices`, como
   `ConversationTicketEventsTests.cs:46`), afirmando el status 200/204 y el cambio leído por la API.
5. **CA-3, reconexión tras `LISTEN`.** Pruebas primero:
   - Integración, `MessagingEventsListenerReconnectTests.AConnectionDropAfterListeningReconnectsFromTheFirstDelay`: base del pool
     (`RentAsync`, sin host: el listener se arma a mano con `ConfigurationBuilder` en memoria cuyo `ConnectionStrings:QepDatabase`
     es la cadena de la base con `Application Name=<único de la prueba>`, sin sinks y con un logger que captura). Espera el log
     de «listening», mata la conexión con `pg_terminate_backend` filtrando por `application_name` y `datname`, y repite tres veces
     esperando cada vez el siguiente «listening». Afirma que los tres warnings de desconexión llevan `Delay == 00:00:01`. RED: hoy
     el segundo dice `00:00:02` y el tercero `00:00:05`.
   - Unitaria de control, `MessagingEventsListenerTests.FailuresBeforeListeningKeepEscalating`: con una cadena a un puerto cerrado
     de `127.0.0.1`, los dos primeros warnings llevan `00:00:01` y `00:00:02`. Ésta pasa antes y después: protege que el arreglo no
     apague el backoff.
   Cambio: `ListenAsync(..., Action onListening, ...)` invocado después del `LISTEN`, `ExecuteAsync` le pasa `() => attempt = 0`, y
   el comentario de la clase.
6. **CA-4, partición por proveedor.** Prueba primero, `WebhookLimiterPartitionTests.ASaturatedWebhookRouteDoesNotThrottleTheOthers`
   (integración, host propio porque cambia configuración: `Messaging:Webhook:ConcurrencyLimit = 1` y `QueueLimit = 1`). Abre dos
   `POST /api/webhooks/shopify` cuyo cuerpo no termina (un `HttpContent` que espera un `TaskCompletionSource`), comprueba que un
   tercero a Shopify recibe 429 (la partición está llena), y entonces manda `POST /api/webhooks/whatsapp` sin firma: afirma `401`
   (pasó el limitador y llegó a la verificación de firma), no `429`. Al final suelta los cuerpos colgados. RED: hoy el de WhatsApp
   recibe 429. Cambio: `partitionKey` por `RoutePattern.RawText` en `Program.cs`, comentarios, `RateLimiterPolicies.Webhook` y la
   regla de `messaging.md` (y `README.md` si aplica). Correr también `RateLimiterPolicyTests` (ArchitectureTests, sin
   contenedores) para confirmar que la política `Webhook` sigue fuera de la lista de ventanas fijas sin tocar esa prueba.
7. **Cierre del bloque.** Build de `src/Api` en verde; unitarias de `Modules.Messaging.UnitTests` completas; las pruebas de
   integración nuevas filtradas por nombre; `BusinessHoursPersistenceTests` una vez completa. Sin gate (lo corre la sesión que
   cierra la rama). `git status --short` en el worktree y en el checkout principal antes de cada commit.

Cobertura: CA-1a → paso 1; CA-1b y CA-1c → paso 2; CA-2 → pasos 3 y 4; CA-3 → paso 5; CA-4 → paso 6.

## 7. Atajos prohibidos

- Traducir la FK por `SqlState` sin el nombre de la restricción, o en Application, o armando el status en un handler.
- Un solo `catch` que trate 23001 y 23503 igual en esta FK: son dos significados (CA-1a contra CA-1b).
- Cambiar la FK (`Cascade`, `SetNull`) o quitarla, o cualquier migración.
- Inventar un código de error o un status nuevo para el horario.
- Copiar el `try/catch` en las seis líneas, o dejar el `catch` vacío sin log; envolver `SaveChangesAsync` junto con el aviso en el
  mismo `try` (un fallo del guardado tiene que seguir subiendo).
- Volver «best effort» a `PgMessagingNotifier` o cambiar la firma de `IMessagingNotifier`.
- Reiniciar el backoff en cada vuelta del bucle (aunque no haya llegado a `LISTEN`), bajar los escalones de `ReconnectDelays` o
  inventar un umbral de «conexión estable».
- Partición del webhook por `Request.Path`, por IP o por header; subir `ConcurrencyLimit`/`QueueLimit`; quitar el limitador; agregar
  configuración nueva por proveedor.
- Pruebas que esperan con `Task.Delay` fijo en vez de esperar el log o la respuesta; leer `attempt` por reflexión; simular piezas
  propias (`ConversationChangeNotice`, repositorios del módulo) en vez del notificador o la base; afirmar sólo el status HTTP sin el
  efecto guardado.
- Correr el gate o la integración completa del módulo; dos corridas de integración a la vez.

## 8. Lo que queda al criterio del implementador

- Los nombres exactos de las pruebas y de los mensajes en inglés de las excepciones y del log, mientras digan lo mismo.
- La visibilidad de `ConversationChangeNotice` (`internal` con `InternalsVisibleTo` existente, o `public` como `ReadReceipts`).
- Si `ScheduledMessageManager.NotifyAsync` pasa a usar `ConversationChangeNotice` (quita su copia del `try/catch` y gana el log). Si
  se hace, va en su propio commit y con su prueba existente (`AFailingNotifierDoesNotUndoTheEdit`) en verde; si no, se anota como
  pendiente en el comentario de cierre.
- Si el `attempt = 0` de la línea 51 del listener se quita o se queda con comentario.
- Cómo se retienen los permisos en la prueba del caso 4 (cuerpo que no termina u otra forma equivalente que no dependa de tiempos),
  y si la prueba del caso 3 identifica la conexión por `application_name` o por la consulta `LISTEN messaging_events` de
  `pg_stat_activity` filtrada por `datname`.
- Si alguna prueba del paso 4 va como integración en vez de unitaria, con el motivo en una línea.
