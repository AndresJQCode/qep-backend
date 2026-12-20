# Proyectos: aviso del cronómetro que lleva 8 horas corriendo

Tarjeta 571, `[backend] Proyectos: aviso del cronómetro que lleva 8 horas corriendo` (https://trello.com/c/XGqkBI2u). Rama
`feature/timer-running-long-alert`, sale de `develop` `a702a6e76`. Es la rebanada 8 de 8 de la entrega 2 de Proyectos y se apoya en la
rebanada 7 (`docs/superpowers/specs/2026-12-20-projects-time-tracking-design.md`, merge `955e4ebef`: `StoryTimer`,
`projects.project_story_timers`, migración `20261220042407_AddTimeTracking`).

## 1. Qué y por qué

Pedido de la tarjeta, literal:

> **Qué y por qué.** Un cronómetro olvidado infla las horas. Un job avisa una sola vez en la campana a quien lo tiene corriendo cuando llega a 8 horas, sin detenerlo (P10). Necesidad: https://trello.com/c/Xz3nDjlk. Rebanada 8 de 8.
>
> **Prototipo:** sin mesa propia: es un aviso de la campana de notificaciones que ya existe.
>
> **Contrato aprobado por el owner (2026-12-18, https://trello.com/c/Xz3nDjlk):** todo propuesto.
> - Notificación nueva en la campana: `InAppNotificationKind.ProjectTimerRunningLong` (junto a `SupportTaskAssigned`, que ya existe), con `data {projectId, storyId, storyKey, startedAt}` y destino `/projects/$projectId`. Sin título de la historia ni de proyecto en `data` (como los avisos de Soporte).
> - Job periódico: busca cronómetros con 8 h o más desde `startedAt` sin aviso enviado, crea el aviso y marca el cronómetro como avisado (una sola vez por cronómetro, también con varias réplicas: marca en la misma transacción). No detiene el cronómetro.
> - Detener o cambiar de cronómetro no borra el aviso; uno nuevo puede volver a avisar.
> - Lo que no cambia: las rutas del cronómetro (rebanada 7); los demás `kind` de la campana.
>
> **Criterios de aceptación:**
> - Un cronómetro con 8 h corriendo produce un aviso `ProjectTimerRunningLong` para su dueño y sigue corriendo.
> - Una segunda pasada del job no repite el aviso del mismo cronómetro.
> - Un cronómetro de 7 h 59 min no avisa.
> - Prueba con reloj inyectado (sin esperas reales).
>
> **Fuera de esta rebanada:** avisos por WhatsApp o correo; detener automáticamente.
> **Habilita:** https://trello.com/c/HFORdSV5 (tarjeta frontend: aviso en la campana).
> **Decisiones pendientes del owner:** ninguna.

Criterios de aceptación, copiados de la tarjeta:

1. **CA-1.** Un cronómetro con 8 h corriendo produce un aviso `ProjectTimerRunningLong` para su dueño y sigue corriendo.
2. **CA-2.** Una segunda pasada del job no repite el aviso del mismo cronómetro.
3. **CA-3.** Un cronómetro de 7 h 59 min no avisa.
4. **CA-4.** Prueba con reloj inyectado (sin esperas reales).

Fuera de esta rebanada: avisos por WhatsApp o correo; detener automáticamente.

Prototipo: sin mesa propia: es un aviso de la campana de notificaciones que ya existe.
Necesidad: https://trello.com/c/Xz3nDjlk
Evidencia: ninguna — no se crea ni se cambia ningún endpoint: el `kind` nuevo sale por el `GET` de la campana que ya existe, cuya forma
(`kind` por nombre más el objeto `data`) no cambia. Lo que el frontend recibe lo prueban el mapper (unitaria) y el consumidor (integración).

## 2. Diseño

**Términos.** Términos de la tarjeta, ya escritos en `docs/glosario.md` por la rebanada 7: **Cronómetro** (`Timer`; en el código
`StoryTimer`), **Historia** (`ProjectStory`, clave `HU-n`), **Proyecto** (`Project`). La campana es la de `Modules.Notifications`
(`InAppNotification`); el glosario no le da nombre propio y este spec no lo inventa.

**Hechos verificados en el código** (rama en `a702a6e76`):

- La campana es de `Modules.Notifications`. Un módulo productor **no la llama**: escribe un evento en `platform.outbox_messages` (tabla de
  Tenancy, que cada productor mapea como proyección `ExcludeFromMigrations`) en la misma transacción que su cambio, y un consumidor de
  Notifications (`InAppOutboxConsumer`, con reclamo por `InboxClaims` y `dedupe_key`) crea la entrada. Así lo hace Soporte:
  `SupportUnassignedAlertWorker` escribe `support.ticket.unassigned-alert.v1` y `SupportInAppConsumer` crea `SupportTicketUnassigned`.
  `SupportTaskAssigned` nace igual (`support.ticket.task-assigned.v1` → `SupportInAppConsumer.AssignedEntries`). Ningún módulo referencia
  a otro: el nombre del evento vive en dos copias y una prueba de paridad de `tests/Bootstrapper/Bootstrapper.UnitTests` las ata
  (`ProjectQuotationEventParityTests`).
- Notifications ya tiene un consumidor de Proyectos: `ProjectsInAppConsumer` (consumidor `notifications.in-app.projects`), hoy con un solo
  evento (`quotations.project-quotation.scope-submitted.v1`).
- `InAppNotificationKind` se guarda por nombre en `varchar(64)` sin CHECK (`NotificationsDbContext`, línea 131): **Notifications no lleva
  migración**. El DTO de la campana (`InAppNotificationDto`) es `id, kind, createdAt, readAt, resolvedAt, data`: **no tiene campo de
  destino**. El destino `/projects/$projectId` lo arma la pantalla con `data.projectId`, como arma el de cada `kind`.
- `Modules.Projects` **no escribe todavía en el outbox**: `ProjectsDbContext` no tiene la proyección. Tampoco tiene ningún hosted service.
- `StoryTimer` (`src/Modules/Projects/Modules.Projects.Domain/StoryTimer.cs`) vive en `projects.project_story_timers`. La fila sólo existe
  mientras corre: detener la borra y crea el `TimeEntry`; arrancar otro la reemplaza por una fila nueva con otro `Id`. Nunca se actualiza:
  no tiene `Version` ni token de concurrencia. Pausar un proyecto no detiene sus cronómetros (`ProjectPause.cs` no los toca).
- El reloj es `IClock` (`BuildingBlocks.Application`), scoped. El patrón del repo para un job con reloj inyectado es el de
  `SupportUnassignedAlertWorker`: `ExecuteAsync` lee `IClock.UtcNow` de un scope del tick y llama `RunOnceAsync(now, ct)`, que es
  `internal` y es lo que llaman las pruebas con el instante que quieren. **No se usa `TimeProvider`**: ningún módulo lo inyecta.
- **No hace falta permiso nuevo ni política nueva:** no hay ruta nueva. Las rutas del cronómetro de la rebanada 7 no cambian.
- El timbre del outbox es automático: `QueueDoorbellInterceptor` (registrado para todo `DbContext` en
  `src/Bootstrapper/Valkey/QueueDoorbellRegistration.cs`) reconoce el `INSERT INTO platform.outbox_messages` y despierta al worker de
  Notifications tras el commit. No se registra nada a mano.

### Piezas, por capa

**`Modules.Projects.Domain`**

- `StoryTimer.cs` (modificar):
  - `public static readonly TimeSpan RunningLongAfter = TimeSpan.FromHours(8);` — la regla P10 de la tarjeta, en un solo lugar. Es una
    regla de producto fija, no configuración: el contrato aprobado dice «8 horas».
  - `public static DateTimeOffset RunningLongCutoff(DateTimeOffset now) => now - RunningLongAfter;` — un cronómetro avisa si
    `StartedAt <= RunningLongCutoff(now)` («8 h o más»; 7 h 59 min no).
  - `public DateTimeOffset? RunningLongNotifiedAt { get; private set; }` — cuándo se avisó. Nace `null` en `Start`. **El dominio no lo
    escribe**: lo marca sólo el job con un `UPDATE` condicional (ver Infraestructura), porque la marca es la red contra dos réplicas y EF
    sin token de concurrencia no la da. El `<summary>` de la clase suma esto.
  - `Stop` no cambia: un cronómetro avisado se detiene igual y crea su registro con los minutos reales.

**`Modules.Projects.Application`**

- `ProjectsEventNames.cs` (nuevo, `public static class`): `public const string TimerRunningLong = "projects.timer.running-long.v1";`.
  Público porque la prueba de paridad de Bootstrapper lo compara con la copia de Notifications (calco de `ProjectQuotationEventNames`).
  El `<summary>` describe el payload.

**`Modules.Projects.Infrastructure`**

- `Persistence/ProjectsOutboxMessage.cs` (nuevo, `internal sealed`): proyección de escritura de `platform.outbox_messages`. Calco
  literal de `ServiceContractsOutboxMessage`.
- `Persistence/ProjectsDbContext.cs` (modificar): `internal DbSet<ProjectsOutboxMessage> Outbox`, `ConfigureOutboxProjection` (calco de
  `ServiceContractsDbContext.ConfigureOutboxProjection`, con `ExcludeFromMigrations`), y en `ConfigureStoryTimer` la columna
  `running_long_notified_at` (`timestamptz`, nullable). **Sin índice nuevo:** la tabla guarda a lo sumo un cronómetro por persona (índice
  único `IX_project_story_timers_tenant_member`).
- **Migración `AddTimerRunningLongNotice`** (nueva, generada con el factory de diseño). **Su `Up` sólo agrega la columna nullable
  `running_long_notified_at` a `projects.project_story_timers`.** No borra, no trunca, no convierte ni pisa ningún valor: las filas que ya
  existen quedan con `NULL` («no avisado»), que es lo correcto (si alguna ya pasó las 8 h, el job la avisa una vez en su primera pasada). La
  proyección del outbox es `ExcludeFromMigrations`: si el `Up` generado trae un `CreateTable` de `outbox_messages`, está mal y se corrige el
  mapeo, no la migración a mano. Expand/contract: un pod viejo inserta cronómetros sin la columna (queda `NULL`) y los borra igual: es
  aditiva y no pide corte. El `Down` quita la columna.
- `Persistence/TimerRunningLongStore.cs` (nuevo, `internal sealed`, scoped). Calco de `SupportUnassignedAlertStore`. Todo método salvo el
  primero recibe `tenantId` y filtra por él:
  - `ListTenantIdsAsync(DateTimeOffset cutoff, ct)` — los tenants con al menos un cronómetro sin aviso y con `started_at <= cutoff`
    (`Distinct`, ordenados). Es la única lectura sin tenant, y sólo devuelve ids de tenant (como `ListEnabledAsync` de Soporte).
  - `ListCandidatesAsync(Guid tenantId, DateTimeOffset cutoff, int take, ct)` — LINQ sin seguimiento que cruza
    `StoryTimers` con `ProjectStories` (dentro del módulo, como `StoryTimerRepository.FindRunningRowAsync`):
    `tenant_id = tenantId`, `RunningLongNotifiedAt == null`, `StartedAt <= cutoff`, orden `StartedAt, Id`, `Take(take)`. Devuelve
    `RunningLongTimer(TimerId, ProjectId, StoryId, StoryNumber, MemberId, StartedAt)` (record `internal` del mismo archivo).
  - `TryMarkAsync(Guid tenantId, Guid timerId, DateTimeOffset cutoff, DateTimeOffset now, ct)` → `bool`. SQL crudo,
    `ExecuteSqlAsync`:

    ```sql
    UPDATE projects.project_story_timers
    SET running_long_notified_at = {now}
    WHERE tenant_id = {tenantId} AND id = {timerId}
      AND running_long_notified_at IS NULL
      AND started_at <= {cutoff}
    ```

    `== 1` es ganar. Una réplica que llega segunda, o una pasada que repite, actualiza cero filas y no publica. Un cronómetro detenido entre
    la lectura y la marca ya no tiene fila: cero filas, sin aviso. Los instantes van con `.ToUniversalTime()` (Npgsql sólo escribe UTC).
- `TimerRunningLongEventPublisher.cs` (nuevo, `internal sealed`, scoped, en `Modules.Projects.Infrastructure`): `Add(...)` agrega un
  `ProjectsOutboxMessage` al `DbContext` **sin guardar** (lo guarda la unidad de trabajo del worker, dentro de la transacción de la marca).
  `EventName = ProjectsEventNames.TimerRunningLong`, `CorrelationId = timerId:D`, `OccurredAt = now`, `Attempts = 0`. Payload (record
  privado con nombres camelCase, calco de `OverdueDigestEventPublisher.DigestPayload`):
  `{tenantId, timerId, memberId, projectId, storyId, storyKey, startedAt, occurredAt}`, con `storyKey = ProjectStory.KeyOf(storyNumber)`.
  Sin título de historia ni nombre de proyecto (contrato).
- `ProjectsWorkerOptions.cs` (nuevo): `SectionName = "Projects:Workers"`, `RunningLongTimerIntervalMinutes = 5`. Calco de
  `SupportWorkerOptions`. Con entrada en `src/Api/appsettings.example.json` (la exige `ConfigurationExampleTests`; ver «Desviaciones del plan»).
- `ProjectsTimerRunningLongWorker.cs` (nuevo, `internal sealed partial class : BackgroundService`). Calco de
  `SupportUnassignedAlertWorker`, sin horario laboral ni destinatarios:
  - `ExecuteAsync`: `PeriodicTimer` de `Math.Max(1, RunningLongTimerIntervalMinutes)` minutos, primer tick al arrancar (`do … while`), `now`
    de `IClock` en un scope del tick, `RunOnceAsync(now, ct)`; una falla del tick se registra con `LoggerMessage` y sigue.
  - `internal async Task<int> RunOnceAsync(DateTimeOffset now, CancellationToken ct)` — devuelve cuántos avisos marcó.
    `now = now.ToUniversalTime()`, `cutoff = StoryTimer.RunningLongCutoff(now)`, y por cada tenant de `ListTenantIdsAsync`:
    1. si `ITenantDeletionState.IsDeletionRequestedAsync(tenantId)` es verdadero, salta el tenant (spec 2026-12-09 §2.6, como Soporte);
    2. `ListCandidatesAsync(tenantId, cutoff, CandidatesPerTenant = 200)`; lo que sobre lo toma el siguiente tick;
    3. por candidato, **en su propio scope y su propia transacción** (`IProjectsUnitOfWork.BeginTransactionAsync`): `TryMarkAsync`; si
       gana, `TimerRunningLongEventPublisher.Add`, `IProjectsUnitOfWork.SaveChangesAsync` y `CommitAsync`. Si pierde, se suelta la
       transacción sin commit y no se publica nada. La marca y el evento commitean juntos o ninguno.
    4. Una falla de un tenant o de un cronómetro se registra (`LoggerMessage` con el tipo de la excepción, nunca el payload) y el resto sigue.
  - No audita: es una acción del sistema, no un cambio de una persona (Soporte tampoco audita su aviso).
- `ProjectsInfrastructureExtensions.cs` (modificar): registra `TimerRunningLongStore` y `TimerRunningLongEventPublisher` (scoped),
  `AddOptions<ProjectsWorkerOptions>().Bind(...)`, y `AddHostedService<ProjectsTimerRunningLongWorker>()` sólo si
  `configuration.GetValue("Projects:Workers:Enabled", true)` (calco de `SupportInfrastructureExtensions`, línea 90-96).

**`Modules.Notifications`**

- `Modules.Notifications.Domain/InAppNotificationKind.cs` (modificar): `ProjectTimerRunningLong` al final, con el comentario de los demás
  («Spec 2026-12-20 (Proyectos, rebanada 8) … Se guarda por nombre (varchar(64), sin CHECK): sin migración»).
- `Modules.Notifications.Application/ProjectTimerEvents.cs` (nuevo, `public static class`): `public const string RunningLong =
  "projects.timer.running-long.v1";` — la copia que lee la campana (calco de `ProjectQuotationEvents`).
- `Modules.Notifications.Application/InApp/InAppNotificationMapper.cs` (modificar): en `KeysOf`,
  `InAppNotificationKind.ProjectTimerRunningLong => ["projectId", "storyId", "storyKey", "startedAt"]`, con la nota «sin título de la
  historia ni nombre del proyecto: la campana no guarda nombres (contrato)». No necesita nombres resueltos.
- `Modules.Notifications.Infrastructure/InApp/ProjectsInAppConsumer.cs` (modificar): `EventNames` suma `ProjectTimerEvents.RunningLong`, y
  `BuildAsync` ramifica por `record.EventName`. Para el cronómetro crea **una** entrada:
  - `tenantId` y `memberId` del payload (el dueño del cronómetro; ya es una membresía, no hay que traducir usuario);
  - `kind = ProjectTimerRunningLong`, `resourceId = storyId`;
  - `data = {projectId, storyId, storyKey, startedAt}` y nada más (ni `timerId` ni `memberId`);
  - `dedupeKey = $"project-timer-running-long:{timerId:D}"` — semántica, por cronómetro y no por mensaje: un evento republicado encuentra la
    entrada; un cronómetro nuevo (otro `timerId`) avisa de nuevo;
  - `sourceMessageId = record.Id`, `createdAt = context.Clock.UtcNow`.
  El `<summary>` de la clase suma el segundo evento. **No hay resolución:** detener o cambiar de cronómetro no toca la entrada (contrato).

**`Modules.Notifications` no se toca en nada más** (sin push, sin correo, sin WhatsApp: fuera de la rebanada).

### Reglas de destinatario, decididas con el código de Soporte

- **El dueño recibe el aviso sin comprobar membresía activa ni permiso.** `SupportInAppConsumer.AssignedEntries` (el aviso a una persona
  sobre su propio trabajo) y `ProjectsInAppConsumer` no lo comprueban; sólo lo hacen los avisos a destinatarios elegidos por el tenant
  (`SupportUnassignedAlertWorker.ReceivingRecipientsAsync`). Una entrada para una membresía inactiva no se ve, porque esa persona no entra.
- **Un tenant con la eliminación pedida no recibe aviso:** lo salta el worker (paso 1) y, además, el `InAppOutboxConsumer` (ya lo hace por
  el `tenantId` del payload).
- **Un cronómetro en un proyecto pausado avisa igual:** pausar no lo detiene y sigue inflando horas, que es lo que el aviso cuida.
- **No se mira si el tenant tiene prendido el módulo Proyectos:** Soporte tampoco lo mira en su worker, y un cronómetro sólo nace con el
  módulo prendido.

### Lo que el contrato no fija y este spec decide

- El nombre del evento `projects.timer.running-long.v1` y su payload (interno entre módulos, no viaja al frontend).
- `resourceId = storyId`: la pantalla lo conoce (viene en `data`) y lo puede usar con `read-by-resource` si quiere; el `timerId` no lo
  conoce (no viaja en `GET /projects/timer`).
- `data.startedAt` viaja como instante ISO 8601 (el `DateTimeOffset` del payload, serializado por `System.Text.Json`).
- El intervalo del job: 5 minutos por defecto (`Projects:Workers:RunningLongTimerIntervalMinutes`). El aviso llega a más tardar 5 min
  después de cumplir las 8 h.

### Alternativas descartadas

- **Camino corto: que Projects inserte la fila en `notifications.in_app_notifications` con SQL crudo o un puerto en Bootstrapper.** Salta
  el outbox, el reclamo, la `dedupe_key`, el aviso por el hub y la guarda de tenant en eliminación que ya da `InAppOutboxConsumer`; ningún
  productor de la campana lo hace. Es el atajo «saltarse la abstracción que el repo usa».
- **Una tabla de reclamo aparte (`project_timer_alerts`, calco de `support.unassigned_alerts`).** Soporte la usa para no escribir la fila
  del ticket y no dar un 412 a quien lo edita. Un cronómetro no tiene versión ni se edita, así que la columna en la propia fila es la
  «marca el cronómetro como avisado» literal del contrato, con la misma garantía (`UPDATE … WHERE … IS NULL`) y una tabla menos.
- **Marcar por EF (cargar el cronómetro, poner la fecha, `SaveChanges`).** Sin token de concurrencia, dos réplicas ganarían las dos y
  publicarían dos eventos. El `UPDATE` condicional es la red.
- **Advisory lock alrededor de la pasada.** La marca condicional ya hace idempotente cada cronómetro; un candado sólo agregaría espera.
- **Umbral de 8 h configurable (opciones o por tenant).** El contrato fija 8 h y no pide configurarlo; hacerlo inventaría una decisión de
  producto. El intervalo del job sí va en opciones, como en Soporte.
- **Caso de uso en Application con puertos (`NotifyRunningLongTimersHandler`).** No hay ruta ni regla de negocio más allá del umbral, que
  vive en el dominio; el repo resuelve este tipo de job en Infrastructure (`SupportUnassignedAlertWorker` + `SupportUnassignedAlertStore`,
  `ServiceContractsReminderWorker`).
- **`TimeProvider` para el reloj.** Ningún módulo lo usa; el patrón es `IClock` + `RunOnceAsync(now)`.
- **Resolver (cerrar) la entrada al detener el cronómetro.** El contrato dice que detener no borra el aviso.

## 3. Código a imitar

| Pieza nueva | Archivo que hace lo mismo |
| --- | --- |
| `ProjectsTimerRunningLongWorker` (job, scope por tick, `RunOnceAsync(now)`, un scope y una transacción por unidad) | `src/Modules/Support/Modules.Support.Infrastructure/SupportUnassignedAlertWorker.cs` |
| `TimerRunningLongStore` (lista por tenant, marca condicional en SQL crudo) | `src/Modules/Support/Modules.Support.Infrastructure/Persistence/SupportUnassignedAlertStore.cs` |
| `TimerRunningLongEventPublisher` (evento al outbox con payload camelCase) | `src/Modules/ServiceContracts/Modules.ServiceContracts.Infrastructure/Reminders/OverdueDigestEventPublisher.cs` |
| `ProjectsOutboxMessage` y `ConfigureOutboxProjection` | `src/Modules/ServiceContracts/Modules.ServiceContracts.Infrastructure/Persistence/ServiceContractsOutboxMessage.cs` y `ServiceContractsDbContext.cs` (líneas 38-71) |
| `ProjectsWorkerOptions` y el registro condicionado por `Enabled` | `src/Modules/Support/Modules.Support.Infrastructure/SupportWorkerOptions.cs` y `SupportInfrastructureExtensions.cs` (líneas 90-97) |
| `ProjectsEventNames` | `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationEventNames.cs` |
| `ProjectTimerEvents` (copia del nombre en Notifications) | `src/Modules/Notifications/Modules.Notifications.Application/ProjectQuotationEvents.cs` |
| Rama nueva de `ProjectsInAppConsumer` (`dedupe_key` semántica, una entrada por persona) | `src/Modules/Notifications/Modules.Notifications.Infrastructure/InApp/ProjectsInAppConsumer.cs` y `BillingInAppConsumer.cs` (dos eventos en un consumidor) |
| Claves del `kind` en el mapper | `InAppNotificationMapper.KeysOf`, caso `ProjectQuotationScopeSubmitted` |
| Entrada de `MultiReplicaInventory` | la de `Modules.Support.Infrastructure.SupportUnassignedAlertWorker` (`Idempotent`) |
| Prueba del worker con instante inyectado | `tests/Modules/Support/Modules.Support.IntegrationTests/UnassignedAlertWorkerTests.cs` |
| Prueba del consumidor | `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/InAppProjectsTests.cs` |
| Prueba unitaria de las claves | `tests/Modules/Notifications/Modules.Notifications.UnitTests/InAppProjectsKindsTests.cs` |
| Prueba de paridad del nombre | `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectQuotationEventParityTests.cs` |
| Prueba del `Up` de la migración | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsMigrationTests.cs`, `TheTimeTrackingUpOnlyCreatesTheTwoTimeTables` |
| Sembrar un cronómetro con un `StartedAt` dado | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectTimePersistenceTests.cs`, `StartTimerAsync` |
| Pedir la eliminación del tenant en una prueba | `tests/Modules/Support/Modules.Support.IntegrationTests/SupportApiHarness.cs`, `RequestTenantDeletionAsync` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras, **el `Up` de una migración nunca borra datos**: el `Up` de `AddTimerRunningLongNotice` sólo agrega una
  columna nullable (revisado en § 2 y probado en el paso 3). Se le informa al owner antes del merge.
- `CLAUDE.md` § Reglas duras, **TDD obligatorio** con evidencia literal de RED y GREEN; **no inventar** (todo nombre de este spec existe en
  el código o se crea aquí); **commits** conventional con la línea `Session:`.
- `CLAUDE.md` § Convenciones, **aislamiento de tenant**: todo método del store que lee o escribe filas recibe `tenantId`; la única lectura
  sin tenant devuelve sólo ids de tenant.
- `CLAUDE.md` § Convenciones, **auditoría y outbox en la misma transacción**: la marca y el evento commitean juntos; una prueba que mira sólo
  el conteo deja pasar el efecto, así que las pruebas leen el payload.
- `CLAUDE.md` § Convenciones, **BFF**: la colección de claves de `data` es fija y viaja completa (el mapper pone `null` explícito si falta).
- `CLAUDE.md` § Gotchas, **edita los `.cs` con la herramienta de edición**, nunca con `Set-Content`; y **un subagente en un worktree arranca
  en el checkout principal**: rutas absolutas del worktree.
- `.claude/rules/build-y-despliegue.md`: **expand/contract** (la migración es aditiva, sin corte); **un hosted service nuevo se clasifica en
  `MultiReplicaInventory` en el mismo commit** que lo registra; **las migraciones se generan con el factory de diseño**
  (`dotnet ef migrations add AddTimerRunningLongNotice --project src/Modules/Projects/Modules.Projects.Infrastructure --context
  ProjectsDbContext -o Persistence/Migrations`).
- `.claude/rules/pruebas-y-entorno-local.md`: **la lógica nueva va en unitarias** y el host con Postgres sólo para lo que toca la base (el
  mapper y la paridad son unitarias; la marca, el outbox y el consumidor, de integración); **una prueba que toca workers o `IClock` levanta
  su propio host** (las de este spec no usan host compartido).
- `.claude/rules/sql-entre-modulos.md`: no aplica a SQL nuevo — el `UPDATE` del store lee y escribe sólo `projects.project_story_timers`,
  del propio módulo; el puente con Notifications es el payload, leído por nombre y atado por la prueba de paridad del nombre.
- `.claude/rules/infra-valkey-sesiones.md`: el timbre del outbox lo toca `QueueDoorbellInterceptor` solo; no se agrega timbre ni cola.

## 5. Archivos

**Crear**

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Projects/Modules.Projects.Application/ProjectsEventNames.cs` | El nombre público del evento `projects.timer.running-long.v1`, con su payload documentado. |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsOutboxMessage.cs` | Proyección de escritura de `platform.outbox_messages`. |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/TimerRunningLongStore.cs` | Tenants con candidatos, candidatos por tenant y la marca condicional en SQL. |
| `src/Modules/Projects/Modules.Projects.Infrastructure/TimerRunningLongEventPublisher.cs` | Agrega el evento del outbox sin guardar. |
| `src/Modules/Projects/Modules.Projects.Infrastructure/ProjectsWorkerOptions.cs` | Intervalo del job (`Projects:Workers`). |
| `src/Modules/Projects/Modules.Projects.Infrastructure/ProjectsTimerRunningLongWorker.cs` | El job periódico: `ExecuteAsync` y `RunOnceAsync(now)`. |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/Migrations/<timestamp>_AddTimerRunningLongNotice.cs` (y su `.Designer.cs`) | Agrega la columna `running_long_notified_at`. |
| `src/Modules/Notifications/Modules.Notifications.Application/ProjectTimerEvents.cs` | La copia del nombre del evento que lee la campana. |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/TimerRunningLongStoreTests.cs` | La marca y los candidatos contra Postgres. |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/TimerRunningLongWorkerTests.cs` | El job con instante inyectado: CA-1, CA-2, CA-3, CA-4. |
| `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectTimerEventParityTests.cs` | Productor y campana usan el mismo nombre de evento. |

**Modificar**

| Archivo | Responsabilidad del cambio |
| --- | --- |
| `src/Modules/Projects/Modules.Projects.Domain/StoryTimer.cs` | `RunningLongAfter`, `RunningLongCutoff` y `RunningLongNotifiedAt`. |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsDbContext.cs` | Proyección del outbox y columna `running_long_notified_at`. |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/Migrations/ProjectsDbContextModelSnapshot.cs` | Derivado de la migración. |
| `src/Modules/Projects/Modules.Projects.Infrastructure/ProjectsInfrastructureExtensions.cs` | Registro del store, el publicador, las opciones y el worker. |
| `src/Modules/Notifications/Modules.Notifications.Domain/InAppNotificationKind.cs` | `ProjectTimerRunningLong`. |
| `src/Modules/Notifications/Modules.Notifications.Application/InApp/InAppNotificationMapper.cs` | Las cuatro claves del `kind`. |
| `src/Modules/Notifications/Modules.Notifications.Infrastructure/InApp/ProjectsInAppConsumer.cs` | Segundo evento y su entrada. |
| `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` | Entrada `Idempotent` del worker nuevo. |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsApiHarness.cs` | `Projects:Workers:Enabled=false` en `QepApiFactory` y `RequestTenantDeletionAsync` (calco del de Soporte). |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsMigrationTests.cs` | Prueba del `Up` de `AddTimerRunningLongNotice`. |
| `tests/Modules/Notifications/Modules.Notifications.UnitTests/InAppProjectsKindsTests.cs` | Prueba de las claves del `kind` nuevo. |
| `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/InAppProjectsTests.cs` | Pruebas del consumidor para el evento nuevo. |

## 6. Pasos

Tres bloques, un solo implementador, un commit por tarea (conventional commit con la línea `Session:` que le pase quien lo lanza). El
implementador corre build, las unitarias tocadas y la integración **filtrada por el nombre de sus pruebas**; nunca el gate. Ninguna prueba
espera tiempo real: el instante es el argumento de `RunOnceAsync` o el `StartedAt` sembrado (CA-4).

### Bloque 1 — la campana (Notifications)

**Tarea 1. El `kind` y sus claves.**
- RED: `InAppProjectsKindsTests.TimerRunningLongServesOnlyItsFourKeys` — una entrada `ProjectTimerRunningLong` guardada con
  `projectId, storyId, storyKey, startedAt` más una clave de sobra (`storyTitle`) sale del mapper con exactamente
  `["projectId", "startedAt", "storyId", "storyKey"]` (orden alfabético, como la prueba vecina), `storyKey = "HU-7"` y sin `storyTitle`.
  Falla porque el `kind` no existe (no compila) y, al agregarlo, porque `KeysOf` devuelve `[]`.
- GREEN: `ProjectTimerRunningLong` en `InAppNotificationKind` y su caso en `InAppNotificationMapper.KeysOf`.

**Tarea 2. El consumidor crea la entrada del dueño, una por cronómetro.**
- RED, en `InAppProjectsTests` (payload armado como lo escribirá Projects: `tenantId, timerId, memberId, projectId, storyId, storyKey,
  startedAt, occurredAt`; evento literal `"projects.timer.running-long.v1"`):
  - `TimerRunningLongCreatesOneEntryForTheTimerOwner` — una entrada para `memberId`, `Kind = "ProjectTimerRunningLong"`,
    `ResourceId = storyId`, claves exactas `projectId, startedAt, storyId, storyKey` (sin `timerId` ni `memberId`), valores del payload,
    `DedupeKey = "project-timer-running-long:{timerId:D}"`, `SourceMessageId` del mensaje y un aviso `notificationsChanged` por el hub (CA-1,
    lado de la campana).
  - `ARepublishedTimerMessageDoesNotDuplicateTheEntry` — el mismo payload en otro mensaje deja una sola entrada y marca el segundo como
    procesado (CA-2, lado de la campana).
  - `ANewTimerOfTheSameStoryNotifiesAgain` — dos payloads de la misma historia con distinto `timerId` dejan dos entradas (contrato: «uno
    nuevo puede volver a avisar»).
  Fallan porque el consumidor no escucha el evento (cero entradas).
- GREEN: `ProjectTimerEvents.RunningLong` y la rama nueva de `ProjectsInAppConsumer`. Las pruebas del evento de cotización siguen en verde.

### Bloque 2 — el cronómetro guarda la marca (Projects, persistencia)

**Tarea 3. Columna, proyección del outbox y migración aditiva.**
- RED: `ProjectsMigrationTests.TheRunningLongNoticeUpOnlyAddsOneNullableColumn` — `new AddTimerRunningLongNotice().UpOperations` es
  exactamente un `AddColumnOperation` sobre `projects.project_story_timers`, columna `running_long_notified_at`, `IsNullable = true`, y
  ninguna `DropTable`, `DropColumn`, `AlterColumn`, `CreateTable` ni `SqlOperation`. No compila hasta que la migración existe.
- GREEN: `RunningLongAfter`, `RunningLongCutoff` y `RunningLongNotifiedAt` en `StoryTimer`; `ProjectsOutboxMessage`, `Outbox` y
  `ConfigureOutboxProjection` en `ProjectsDbContext`; la columna en `ConfigureStoryTimer`; `dotnet ef migrations add
  AddTimerRunningLongNotice` con el factory de diseño. Se lee el `Up` generado: si trae algo más que el `AddColumn` (p. ej. un
  `CreateTable` del outbox), se arregla el mapeo y se regenera.

**Tarea 4. La marca condicional y los candidatos.**
- RED, en `TimerRunningLongStoreTests` (host propio, cronómetros sembrados con `Project.StartTimer(storyId, memberId, T0)` como
  `ProjectTimePersistenceTests.StartTimerAsync`; `T0 = 2026-12-20T15:00Z`):
  - `TheMarkWinsOnceAndThenRefuses` — con `now = T0 + 8 h` y `cutoff = StoryTimer.RunningLongCutoff(now)`, el primer `TryMarkAsync` da
    `true`, el segundo `false`, y la columna queda en `now` (CA-2 a nivel de base: es la red de las réplicas).
  - `TheMarkRefusesATimerOfSevenHoursFiftyNineMinutes` — con `now = T0 + 7 h 59 min`, `false` y la columna sigue `NULL` (CA-3).
  - `TheMarkRefusesATimerStoppedAfterTheCandidateRead` — se lee el candidato, se detiene el cronómetro (`StoryTimer.Stop` + quitarlo por
    `IStoryTimerRepository`), y la marca da `false`.
  - `CandidatesAreScopedToTheTenantAndOldestFirst` — dos cronómetros pasados de 8 h en el tenant de pruebas y uno en `OtherTenantId`:
    `ListCandidatesAsync(Tenant, …)` devuelve sólo los dos del tenant, el más viejo primero, con `StoryNumber` y `MemberId` correctos; uno ya
    marcado no aparece; `ListTenantIdsAsync` devuelve los dos tenants.
  Fallan porque el store no existe.
- GREEN: `TimerRunningLongStore` y su registro scoped en `ProjectsInfrastructureExtensions`.

### Bloque 3 — el job (Projects, worker y contrato del evento)

**Tarea 5. El nombre del evento, atado a la copia de la campana.**
- RED: `ProjectTimerEventParityTests.TheProducerAndTheBellUseTheSameEventName` (`ProjectsEventNames.TimerRunningLong ==
  ProjectTimerEvents.RunningLong`) y `BothCopiesAreTheNameInTheEventContract` (las dos valen el literal
  `"projects.timer.running-long.v1"`). No compila: `ProjectsEventNames` no existe.
- GREEN: `ProjectsEventNames` en `Modules.Projects.Application`.

**Tarea 6. El job avisa una vez a cada cronómetro de 8 h, sin detenerlo.**
- RED, en `TimerRunningLongWorkerTests` (host propio con `Projects:Workers:Enabled=false`, así ningún worker del host le gana la carrera;
  la prueba construye el worker desde el contenedor —`ActivatorUtilities.CreateInstance<ProjectsTimerRunningLongWorker>`, como
  `UnassignedAlertWorkerTests`— y llama `RunOnceAsync` con el instante que quiere):
  - `ATimerOfEightHoursAlertsItsOwnerAndKeepsRunning` — `RunOnceAsync(T0 + 8 h)` devuelve 1; hay un evento
    `projects.timer.running-long.v1` cuyo payload trae `tenantId`, `timerId`, `memberId` (el dueño), `projectId`, `storyId`,
    `storyKey = "HU-n"` de la historia y `startedAt = T0`; y `IStoryTimerRepository.FindRunningAsync(tenant, dueño)` sigue devolviendo el
    mismo cronómetro con `StartedAt = T0` (CA-1).
  - `ASecondPassDoesNotRepeatTheAlert` — `RunOnceAsync(T0 + 8 h)` da 1 y `RunOnceAsync(T0 + 9 h)` da 0; sigue habiendo un solo evento
    (CA-2).
  - `ATimerOfSevenHoursFiftyNineMinutesDoesNotAlert` — `RunOnceAsync(T0 + 7 h 59 min)` da 0 y no hay evento; luego
    `RunOnceAsync(T0 + 8 h)` da 1 (CA-3).
  - `StoppingAnAlertedTimerLogsItsTimeAndANewTimerAlertsAgain` — tras el aviso, `POST /projects/timer/stop` (o `StopMyTimerHandler` por el
    cliente de la persona, como `ProjectTimerApiTests`) responde con su registro; se arranca otro cronómetro con `StartedAt = T1` y
    `RunOnceAsync(T1 + 8 h)` da 1, con un segundo evento de otro `timerId` (contrato: «detener no borra; uno nuevo puede volver a avisar»).
  - `ATenantBeingDeletedGetsNoAlert` — con la eliminación pedida (`RequestTenantDeletionAsync`), `RunOnceAsync(T0 + 8 h)` da 0, no hay
    evento y la columna sigue `NULL`.
  - `EachTenantsTimerIsAlertedInItsOwnTenant` — un cronómetro pasado de 8 h en cada tenant: dos eventos, cada uno con su `tenantId` y su
    dueño.
  Fallan porque el worker no existe.
- GREEN: `TimerRunningLongEventPublisher`, `ProjectsWorkerOptions`, `ProjectsTimerRunningLongWorker`, su registro condicionado en
  `ProjectsInfrastructureExtensions`, `Projects:Workers:Enabled=false` y `RequestTenantDeletionAsync` en `ProjectsApiHarness`, y **en el
  mismo commit** la entrada de `MultiReplicaInventory`:
  `new("Modules.Projects.Infrastructure.ProjectsTimerRunningLongWorker", WorkerClassification.Idempotent, "Modules/Projects/Modules.Projects.Infrastructure/Persistence/TimerRunningLongStore.cs:<línea> (TryMarkAsync) — UPDATE … SET running_long_notified_at WHERE … IS NULL en la misma transacción que el evento del outbox: dos réplicas sobre el mismo cronómetro, la segunda actualiza cero filas y no publica")`.
  Se corre `MultiReplicaInventoryTests` filtrada para verla en verde.

Cobertura de los criterios: CA-1 → tareas 2 y 6; CA-2 → tareas 2, 4 y 6; CA-3 → tareas 4 y 6; CA-4 → tareas 4 y 6 (instante como argumento,
`StartedAt` sembrado; ningún `Task.Delay`).

Avisos esperados del gate (se registran en el cierre, no frenan): `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs`
modificado (entrada nueva del worker, regla de `build-y-despliegue.md`): «Requiere autorización del owner». No hay referencia nueva entre
módulos (`Modules.Projects.Infrastructure` ya usa `Modules.Tenancy.Application` en `ProjectsUserReferenceProbe.cs`; Notifications y
Projects no se referencian). Migración nueva con `Up` aditivo: se informa al owner antes del merge.

## 7. Atajos prohibidos

- Insertar la entrada de la campana desde Projects (SQL crudo a `notifications.*` o un adaptador en Bootstrapper) en vez del outbox.
- Marcar el cronómetro por EF sin condición, o publicar y marcar en transacciones distintas: con dos réplicas sale el aviso doble.
- Detener el cronómetro, o resolver la entrada de la campana al detenerlo: el contrato lo prohíbe.
- Esperar tiempo real en una prueba (`Task.Delay`, timers reales) o depender del worker del host: el instante va por `RunOnceAsync(now)`.
- Una `dedupe_key` por mensaje en vez de por cronómetro, o meter título de historia o nombre de proyecto en `data`.
- Sacar el worker de `MultiReplicaInventory` o clasificarlo sin evidencia; escribir la migración a mano o con un `Up` que haga más que
  agregar la columna.
- Probar sólo el conteo de eventos sin leer el payload, o comprobar «sigue corriendo» mirando la tabla cuando el repositorio ya lo dice.
- Hacer configurable el umbral de 8 h o leer el reloj con `DateTimeOffset.UtcNow` dentro del job.

## 8. Lo que queda al criterio del implementador

- Los textos de los `LoggerMessage` y de los `<summary>` (en el tono de los vecinos), y los nombres de los métodos privados.
- La forma de sembrar cronómetros y leer el outbox en las pruebas (un helper local o uno en `ProjectsApiHarness`), mientras cada
  escritura vaya en su propio scope.
- Si `ListTenantIdsAsync` y `ListCandidatesAsync` van en LINQ o en `SqlQuery`, mientras filtren igual y la segunda filtre por tenant.
- El orden de los `using` y el lugar exacto de los registros dentro de `AddProjectsInfrastructure`.
- El timestamp de la migración (lo pone `dotnet ef`).

## Desviaciones del plan (registradas al cerrar la rama)

- `src/Api/appsettings.example.json` suma `Projects:Workers:RunningLongTimerIntervalMinutes: 5`: la línea «sin entrada en
  `appsettings*.json`» de § 5 era falsa, porque `ConfigurationExampleTests.EveryBoundConfigurationKeyIsDocumentedInTheExample`
  exige toda clave de una clase con `SectionName` (Soporte sí tiene su sección `Support:Workers` en el example).
- `MultiReplicaInventory` lleva la línea real (42) de `TryMarkAsync`, no el marcador del plan.
- La referencia a `Modules.Tenancy.Application` desde `Projects.Infrastructure` llega de forma transitiva por
  `Projects.Application`; no hay referencia nueva entre módulos.
- `StoppingAnAlertedTimerLogsItsTimeAndANewTimerAlertsAgain` detiene el cronómetro por dominio y repositorio, no por
  `StopMyTimerHandler`: el handler toma la hora de `ITenantClock` (reloj real) y no admite el `StartedAt` fijo ni el
  registro de 490 minutos de la prueba.
- `TheMarkRefusesATimerStoppedAfterTheCandidateRead` quita el cronómetro por el repositorio sin llamar `StoryTimer.Stop`
  (mismo efecto en la base); `ProjectsApiHarness` suma `RemoveTenantDeletionWorker` (calco de `SupportApiHarness`), que
  da sentido a `ATenantBeingDeletedGetsNoAlert`.

## Desviaciones del contrato aprobado

Ninguna. Lo que el contrato no fija y este spec decide (nombre y payload del evento, `resourceId = storyId`, formato de `startedAt`,
intervalo del job) está en § 2, «Lo que el contrato no fija y este spec decide».

## Decisiones abiertas

Decisiones abiertas: ninguna.
