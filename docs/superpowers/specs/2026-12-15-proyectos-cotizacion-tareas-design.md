# Cotización de proyecto: generar tareas (rebanada 3)

Tarjeta: Trello 491 (<https://trello.com/c/QZDBkVfU>), «[backend] Cotización de proyecto: generar tareas». Rebanada 3 de 6 de la
necesidad <https://trello.com/c/UvP1xZpE>. Rama: `feature/projects-quotation-tasks` (desde `develop` `a179bee85`, con la rebanada 2 ya
mergeada). Habilita la tarjeta [frontend] 492 (<https://trello.com/c/xLXjcvb5>). El spec y el plan previos de la necesidad (rama
`feature/proyectos-cotizacion`) no existen en este equipo: este spec sale de la tarjeta, del prototipo y del código de `develop`.
Migraciones: **dos, aditivas**, una por módulo dueño de su esquema: `AddTaskOrigin` en Support (cuatro columnas nulas en
`support.tickets`, un `CHECK`, un índice y la tabla `support.inbox_messages`) y `AddProjectEstimationTask` en Quotations (una columna nula
en `quotations.quotations` y un índice único parcial). Sin corte.

## 1. Qué y por qué

Pedido literal de la tarjeta:

> Desde la cotización se reparten tareas (estimar, revisar, preparar algo) con el motor de tareas internas de Soporte. No hay ticket de
> cotización: la tarea sólo señala a la cotización. Rebanada 3 de 6.

Contrato de la tarjeta (prefijo `/api/v1/tenants/{tenantId}/projects`, propuesto):

- `GET /quotations/{id}/tasks` → `{ tasks[{ id, number, title, assigneeMemberId, assigneeName, dueOn, state, doneAt, isEstimation }],
  assignees[{ memberId, name }] }`: `projects.read`. `state`: `Pending`, `InProgress`, `Done`.
- `POST /quotations/{id}/tasks` `{ clientRequestId, title, detail, assigneeMemberId, dueOn, isEstimation }`: `projects.manage`.
  `clientRequestId` es obligatorio: repetirlo devuelve la misma tarea.
- **Cambia, aditivo:** el detalle y la bandeja de tareas de Soporte traen `origin { kind: "ProjectQuotation", id, label }`, o `null`.
  `POST /support/tasks` no acepta origen.
- Errores 422: `quotation.project.tasks_unavailable` (módulo `support` apagado), `quotation.project.member_invalid`, `validation.failed`.

Términos de la tarjeta:

- **Tarea de estimación** (`EstimationTaskId`): tarea interna cuyo responsable es el estimador de la cotización. — nuevo

Criterios de aceptación (copiados de la tarjeta):

- **CA-1.** La tarea generada sale en la cotización y en «Tareas», con su enlace de vuelta; un reintento no la duplica.
- **CA-2.** El primer guardado con horas la pone en curso, pasar a precio la resuelve y devolver a estimación la reabre. Una cerrada sigue
  cerrada.
- **CA-3.** Al reasignar la tarea de estimación, el nuevo responsable edita el alcance y el anterior recibe 403.
- **CA-4.** Sólo se ofrece, y sólo se acepta, a quien puede recibir tareas y tiene `projects.read`.
- **CA-5.** Con `support` apagado la cotización funciona igual y responde `tasksAvailable: false`.
- **CA-6.** El consumidor de Soporte no escribe nada de una empresa en eliminación.

Fuera de esta rebanada (de la tarjeta): el tablero y las tareas del proyecto (entrega 2). Decisiones pendientes del owner según la
tarjeta: ninguna.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa «2 · Cotización: generar tareas (líder)».
Necesidad: https://trello.com/c/UvP1xZpE
Evidencia: API

## 2. Diseño

### Términos

Término nuevo de la tarjeta (manda; `docs/glosario.md` todavía no lo tiene y lo suma el commit `docs:` del cierre en `develop`):

- **Tarea de estimación** (`EstimationTaskId`): tarea interna cuyo responsable es el estimador de la cotización. — nuevo

Términos del glosario y de la rebanada 2 que se usan: **Cotización de proyecto** (`Quotation` con `ProjectPlan`), **Alcance**
(`ProjectPlanScope` en el código), **Líder** (`Lead`, `Quotation.AdvisorId`), **Estimador** (`Estimator`,
`ProjectPlan.EstimatorMemberId`), **Espacio de trabajo** (`Tenant`), **Eliminación de empresa** (`TenantDeletion`). «Tarea» es la tarea interna de
Soporte de la spec 2026-11-22 (`SupportTicket` con `IsInternal`), no un tipo nuevo.

| Término | Nombre en código | Capa / módulo | Patrón |
| --- | --- | --- | --- |
| Tarea de estimación | `ProjectPlan.EstimationTaskId` (`jsonb`) con espejo `project_estimation_task_id` | Quotations.Domain + Infrastructure | Foto `jsonb` con espejo en columna, como `project_estimator_id` (D-4 de la rebanada 2) |
| Origen de una tarea (el «enlace de vuelta») | `SupportTaskOrigin(SupportTaskOriginKind Kind, Guid Id, string Label)`, columnas `origin_kind`, `origin_id`, `origin_label` de `support.tickets` | Support.Domain + Infrastructure | Valor del agregado `SupportTicket`, enum por nombre con `CHECK`, como `reply_channel` |
| Alta de una tarea con origen | `ISupportOriginTasks` (público, Support.Application) → `SupportOriginTasks` (interno, Support.Application) | Support.Application | Contrato de servicio de un módulo, como `IQuotationVariantDeletion` |
| Tareas de la cotización | `IProjectQuotationTasks` (Quotations.Application) → `ProjectQuotationTasks` (Bootstrapper, sobre `ISupportOriginTasks`, `ISupportMemberDirectory` e `IRolePermissionChecker`) | Quotations.Application / Bootstrapper | Puerto del módulo con adaptador en el composition root, como `IProjectRoleDirectory` → `ProjectRoleDirectory` |
| Estado de la tarea en la cotización | `ProjectTaskState { Pending, InProgress, Done }` | Quotations.Application | Enum por nombre; la traducción desde `SupportTicketStatus` va en el adaptador |
| La cotización mueve su tarea de estimación | eventos `quotations.project-quotation.estimation-started.v1`, `…scope-submitted.v1` (existe), `…returned-to-estimation.v1` → `SupportProjectQuotationEventsProcessor` | Quotations.Infrastructure / Support.Infrastructure | Outbox de plataforma + consumidor con inbox propio (`ClaimedOutboxConsumer`), como `QuotationsWmsEventsProcessor` |
| La tarea de estimación mueve al estimador | evento existente `support.ticket.assignee-released.v1` (`reason: Reassigned`) → `QuotationsSupportEventsProcessor`, que relee el responsable por `IProjectQuotationTasks` | Support.Infrastructure / Quotations.Infrastructure | Igual, con relectura de la fuente (D-9) |
| Guarda de eliminación | `ITenantDeletionState.IsDeletionRequestedAsync` | Tenancy.Application | La de `QuotationsWmsEventsProcessor` y `WmsInventoryEventsProcessor` |

### Lo verificado en el código

- **El motor de tareas es `SupportTicket` con `IsInternal`.** `CreateTaskHandler` (`src/Modules/Support/Modules.Support.Application/Tasks/CreateTask.cs`)
  autoriza (`support.ticket.manage` o `support.task.use`), valida el responsable con `SupportTicketRules.EnsureTaskAssigneeAsync`,
  aprovisiona el tipo interno (`ISupportProvisioner.EnsureAsync` / `EnsureInternalTypeAsync`), y en una transacción toma el radicado
  (`ISupportTicketNumberGenerator.NextAsync`), crea con `SupportTicket.CreateInternal`, audita `support.ticket.created` y, si el
  responsable no es quien crea, publica `support.ticket.task-assigned.v1`; después del commit avisa en tiempo real
  (`SupportTicketNotices.ChangedAsync`). La descripción es obligatoria (1 a `DescriptionMaxLength` = 5000), el asunto 1 a
  `SubjectMaxLength` = 200, la prioridad por defecto `Medium` y la fecha no puede ser anterior a hoy en la zona del tenant
  (`support.ticket.internal_due_in_past`). `CreateTaskRequest` no tiene origen y no lo va a tener.
- **Los estados de una tarea.** `SupportTicketStatus` `New, Open, WaitingOnCustomer, WaitingInternal, Resolved, Closed`;
  `SupportTicketStatuses.AllowedFor(from, isInternal)` quita `WaitingOnCustomer` en una tarea. `New → Open|Resolved`, `Open →
  WaitingInternal|Resolved`, `WaitingInternal → Open|Resolved`, `Resolved → Closed|Open`, `Closed` terminal. `ChangeStatus(target, Guid?
  actor, now, clock)` acepta actor nulo (el sistema, como `SupportAutoCloser`). `ResolvedAt` y `ClosedAt` existen en el agregado.
- **Resolver una tarea suelta al responsable.** `ChangeTicketStatusHandler` publica `support.ticket.assignee-released.v1` (`Resolved` o
  `Closed`) al terminar; `SupportInAppConsumer` (Notifications) cierra con él la entrada y el escalamiento del responsable. Un cambio de
  estado del sistema que se lo salte deja la campanita abierta.
- **Toda reasignación de una tarea publica `assignee-released` con `Reassigned`.** Una tarea siempre tiene responsable (`AssignTicketHandler`
  rechaza `null` en una interna), y `AssignTicketHandler` y `TakeTicketHandler` publican `PublishAssigneeReleased(…, Reassigned, …)`
  cada vez que el responsable cambia, también cuando quien la toma es el nuevo responsable. `task-assigned` en cambio no sale cuando
  alguien se la asigna a sí mismo: no sirve de disparador. El payload trae `ticketId`, `tenantId`, `ticketNumber`,
  `formerAssigneeMemberId`, `reason`, `isInternal`; el nombre vive como `internal const` en
  `Modules.Support.Infrastructure/Persistence/SupportIntegrationEvents.cs` y la razón en `SupportAssigneeReleaseReasons` (público).
- **Idempotencia ya existe en `support.tickets`.** `client_request_id` con el índice único parcial `IX_tickets_tenant_client_request`
  (`SupportDbContext.TicketClientRequestIndex`), `ISupportTicketRepository.FindByClientRequestAsync` y
  `SupportClientRequestTakenException`, que `SupportUnitOfWork` lanza por nombre de índice; `FilePublicTicketHandler` busca la clave
  antes y, si pierde la carrera, contesta con la ganadora. Hoy sólo `CreateFromPublicForm` la escribe.
- **Detalle y bandeja de Soporte salen del agregado.** `SupportTicketDtoComposer.ComposeDetailAsync` y `ComposeListAsync` reciben
  `SupportTicket`; `SupportTicketDetailDto` y `SupportTicketListItemDto` ya crecieron con parámetros opcionales al final (`IsInternal`,
  `CreatedBy`). Un campo nuevo del agregado llega a los dos sin tocar el repositorio.
- **Soporte no consume el outbox todavía.** `SupportOutboxMessage` es sólo proyección de escritura de `platform.outbox_messages` (sin
  `IOutboxEntry`) y Soporte no tiene inbox. El patrón del consumidor es `ClaimedOutboxConsumer<TContext, TInbox, TRecord>` +
  `ClaimedOutboxOptions` + `InboxClaims` (BuildingBlocks, spec 2026-12-12), con el inbox del módulo (`QuotationsInboxMessage`,
  `quotations.inbox_messages`, migración `AddQuotationsInbox`) y un worker con `IQueueDoorbell.Listen(DoorbellQueues.Outbox)` +
  `DoorbellPolling.RunAsync` (`QuotationsWmsEventsWorker`). `InboxOutboxConsolidationTests` prohíbe copiar el reclamo; todo worker nuevo
  entra en `MultiReplicaInventory` (`build-y-despliegue.md`).
- **Quotations ya consume del outbox.** `QuotationsWmsEventsProcessor` (consumidor `quotations.wms-events`) delega en
  `WmsOrderPackedApplier` (Application), pregunta `ITenantDeletionState` antes de escribir y marca procesado sin efecto a la empresa en
  eliminación (prueba `WmsOrderPackedConsumerTests.APackedEventOfATenantBeingDeletedIsProcessedWithoutEffect`).
- **«Espacio de trabajo» es el tenant.** El glosario dice **Espacio de trabajo** (`Tenant`) y **Eliminación de empresa** (`TenantDeletion`,
  el borrado de un espacio de trabajo); la persona jurídica que factura es la **Empresa** (`Company`) y se evita «compañía». Lo que el
  usuario lee del tenant dice «espacio de trabajo» (por ejemplo, el 422 `tasks_unavailable`). La guarda que pide CA-6 es la de `tenancy-y-servicios.md`
  (`ITenantDeletionState`, sin caché), no `CompanyReferenceLock` de `companies.md`, que protege el borrado de una empresa (`Company`).
- **La rebanada 2 dejó listo el gancho.** `ProjectQuotationComposer.TasksAvailableAsync` ya calcula `tasksAvailable` = módulo
  `TenantModuleKeys.Support` prendido (o el tenant del stub sin conjunto de módulos). `ProjectQuotationAccess.EnsureScopeEditorAsync`
  deja editar el alcance a quien gestiona o a quien es `quotation.ProjectEstimatorId`. `SubmitProjectScopeHandler` publica
  `ProjectQuotationEventNames.ScopeSubmitted` con payload `{ tenantId, quotationId, quotationNumber, name, leadMemberId,
  submittedByMemberId, version, occurredAt }`, que lee Notifications (`ProjectQuotationEvents.ScopeSubmitted`,
  `ProjectsInAppConsumer`). `ReturnProjectToEstimationHandler` no publica nada. `ProjectPlan` es un record en `jsonb`: un campo nuevo
  nulo no necesita migración (las filas viejas lo leen en `null`).
- **Candidatos a responsable.** `ISupportMemberDirectory.ListTaskMembersAsync` (adaptador `SupportMemberDirectory` en Bootstrapper,
  sobre Tenancy + `IRolePermissionChecker.AnyGrantsAsync`, sin caché) es «puede recibir tareas»: membresía activa con
  `support.task.use` o `support.ticket.manage`. `projects.read` es `ProjectsPermissions.Read`, repetido en Quotations como
  `QuotationsPermissions.ProjectRead`.
- **Paridad de nombres de eventos.** Cada copia de un nombre entre módulos se amarra en Bootstrapper.UnitTests con el literal del contrato
  (`ProjectQuotationEventParityTests`, `ChatbotMediaReleasedEventParityTests` con `StorageSubscribedEvents`).
- **Evidencia.** `tests/Shared/ApiEvidence.cs` (`ApiEvidence.WriteAsync(name, request, body, response)`).

### Piezas por capa

**Support.Domain** (`src/Modules/Support/Modules.Support.Domain/`)

- `SupportTaskOrigin.cs` (nuevo): `enum SupportTaskOriginKind { ProjectQuotation }` (por nombre, comentario «lo lee el frontend para
  armar el enlace; un valor nuevo va al final») y `sealed record SupportTaskOrigin(SupportTaskOriginKind Kind, Guid Id, string Label)`
  con `const int LabelMaxLength = 200` y fábrica `Create` que recorta el rótulo a ese tope y rechaza `Guid.Empty` o rótulo vacío
  (`ArgumentException`: lo arma el sistema, no una persona).
- `SupportTicket`: propiedad `SupportTaskOrigin? Origin`; `CreateInternal` gana dos parámetros opcionales al final, `SupportTaskOrigin?
  origin = null, Guid? clientRequestId = null` (`ClientRequestId` ya existe). Un origen sólo en una tarea (es la única fábrica que lo
  recibe). Nada lo cambia después: no hay método de escritura.
- `SupportOriginTaskTransitions` (nuevo, estático): la regla de CA-2 en un solo lugar. `SupportTicketStatus? TargetFor(SupportOriginEvent
  @event, SupportTicketStatus current)` con `enum SupportOriginEvent { EstimationStarted, ScopeSubmitted, ReturnedToEstimation }`:
  `EstimationStarted`: `New → Open`, cualquier otro estado → `null`; `ScopeSubmitted`: `New|Open|WaitingInternal → Resolved`,
  `Resolved|Closed → null`; `ReturnedToEstimation`: `Resolved → Open`, cualquier otro → `null` (una cerrada sigue cerrada; una abierta ya
  está en curso). Toda transición que devuelve está en `SupportTicketStatuses.AllowedFor(current, true)`.

**Support.Application** (`src/Modules/Support/Modules.Support.Application/`)

- `Tasks/SupportTaskFiling.cs` (nuevo, interno, scoped): el cuerpo de `CreateTaskHandler` desde el aprovisionamiento hasta el aviso en
  tiempo real (provisión y tipo interno, transacción con radicado, `CreateInternal`, auditoría, `task-assigned` si el responsable no es
  quien crea, commit, `SupportTicketNotices.ChangedAsync`), con origen y clave opcionales. `CreateTaskHandler` pasa a usarlo sin cambiar
  su comportamiento ni su contrato (sin origen, sin clave).
- `Tasks/SupportOriginTasks.cs` (nuevo):
  - `public interface ISupportOriginTasks` con `CreateAsync(SupportOriginTaskDraft draft, CancellationToken)` →
    `SupportOriginTaskResult`; `ListAsync(Guid tenantId, SupportTaskOriginKind kind, Guid originId, CancellationToken)` →
    `IReadOnlyList<SupportOriginTaskView>`; `FindAsync(Guid tenantId, Guid taskId, CancellationToken)` → `SupportOriginTaskView?`.
  - `SupportOriginTaskDraft(Guid TenantId, Guid ClientRequestId, SupportTaskOriginKind Kind, Guid OriginId, string Label, string
    Subject, string Description, Guid AssigneeMemberId, DateOnly? DueOn, Guid ActorMemberId)`.
  - `SupportOriginTaskView(Guid Id, string Number, string Subject, Guid? AssigneeMemberId, string? AssigneeName, DateOnly? DueOn,
    SupportTicketStatus Status, DateTimeOffset? ResolvedAt, DateTimeOffset? ClosedAt, DateTimeOffset CreatedAt)` (`Number` es
    `DisplayNumber`, el nombre del responsable por `ISupportMemberDirectory.NamesAsync`).
  - `SupportOriginTaskResult(SupportOriginTaskOutcome Outcome, SupportOriginTaskView? Task)` con `enum SupportOriginTaskOutcome {
    Created, Repeated, KeyTaken }`: la clave ya existe con el mismo origen → `Repeated` con esa tarea; con otro origen (o un ticket
    sin origen) → `KeyTaken` sin tarea.
  - `internal sealed class SupportOriginTasks`: busca la clave (`FindByClientRequestAsync`); revalida el responsable con
    `SupportTicketRules.EnsureTaskAssigneeAsync` (red; el filtro fino con `projects.read` es de Quotations); crea con `SupportTaskFiling`;
    si pierde la carrera (`SupportClientRequestTakenException`), relee la ganadora y contesta `Repeated` o `KeyTaken` como
    `FilePublicTicketHandler`. No pasa por `SupportTicketScope`: la autorización es de quien llama (Quotations exige `projects.manage`).
- `SupportSubscribedEvents.cs` (nuevo, público): las copias de los nombres que Soporte consume: `EstimationStarted =
  "quotations.project-quotation.estimation-started.v1"`, `ScopeSubmitted = "quotations.project-quotation.scope-submitted.v1"`,
  `ReturnedToEstimation = "quotations.project-quotation.returned-to-estimation.v1"`.
- `SupportIntegrationEventNames.cs` (nuevo, público): `AssigneeReleased = "support.ticket.assignee-released.v1"`; la constante interna de
  `SupportIntegrationEvents` pasa a apuntarle (así la paridad con Quotations se compara contra el productor y no contra un literal suelto).
- `SupportOriginTaskApplier` (nuevo, scoped, calco de `WmsOrderPackedApplier`): `ApplyAsync(SupportOriginEvent @event, Guid tenantId,
  Guid quotationId, Guid taskId, DateTimeOffset now, CancellationToken)` → `SupportTicket?` (el ticket cambiado, para avisar después del
  commit). Carga por `(tenantId, taskId)`; sin ticket, no interno, u origen distinto de `(ProjectQuotation, quotationId)` → `null`; con
  `SupportOriginTaskTransitions.TargetFor` nulo → `null`; si no, `ChangeStatus(target, null, now, clock)` (actor nulo, el sistema),
  `PublishAssigneeReleased(…, Resolved, …)` al pasar a `Resolved` con responsable (la misma regla de `ChangeTicketStatusHandler`, que se
  extrae a `SupportTicketReleases.OnFinished(ticket, wasFinished, target, integrationEvents, now)` y usan los dos) y auditoría de sistema
  `SupportAuditActions.TicketStatusChanged` (`PublishSystem`, como `SupportAutoCloser`). No guarda: guarda el procesador en su
  transacción.
- `SupportDtos.cs`: `SupportTaskOriginDto(string Kind, Guid Id, string Label)` con nota BFF («el frontend arma el enlace con `kind` e
  `id`; `label` es la foto del nombre al crear la tarea»), y `Origin` como último parámetro opcional (`= null`) de
  `SupportTicketDetailDto` y `SupportTicketListItemDto`; `SupportTicketDtoComposer` los llena.

**Support.Infrastructure**

- `SupportDbContext.ConfigureTicket`: `Origin` como complejo/owned en columnas `origin_kind` (texto por nombre, 30), `origin_id` (uuid),
  `origin_label` (200), todas nulas; `CHECK` `CK_tickets_origin`: `(origin_kind IS NULL AND origin_id IS NULL AND origin_label IS NULL) OR
  (origin_kind IN ('ProjectQuotation') AND origin_id IS NOT NULL AND origin_label IS NOT NULL AND is_internal)`; índice
  `IX_tickets_tenant_origin (tenant_id, origin_kind, origin_id)` filtrado `origin_id IS NOT NULL`.
- `SupportInboxMessage : IInboxEntry` (nuevo, `support.inbox_messages`, calco de `QuotationsInboxMessage` y `ConfigureInbox`).
  `SupportOutboxMessage` implementa `IOutboxEntry` (ya tiene los cuatro miembros).
- `SupportTicketRepository.ListByOriginAsync(Guid tenantId, SupportTaskOriginKind kind, Guid originId, CancellationToken)` (por número
  ascendente) en `ISupportTicketRepository`.
- `Messaging/SupportProjectQuotationEventsProcessor.cs` (nuevo, singleton, consumidor `support.project-quotation-events`, los tres
  nombres de `SupportSubscribedEvents`, curva 5 s / 30 s / 5 min), `Messaging/ProjectQuotationEventPayloads.cs` (lee `tenantId`,
  `quotationId`, `estimationTaskId`; un `estimationTaskId` nulo o ausente es «sin tarea de estimación»: procesado sin efecto y sin contar
  como falla) y `Messaging/SupportProjectQuotationEventsWorker.cs` (timbre del outbox, 10 s de red de seguridad). En cada mensaje:
  transacción → payload malformado: procesado y log → **empresa en eliminación** (`ITenantDeletionState`, sin caché): procesado sin
  efecto, log `LogTenantDeleted` → `SupportOriginTaskApplier.ApplyAsync` → marca → `SaveChangesAsync` → commit → aviso en tiempo real
  del ticket cambiado (fuera de la transacción, como `SupportAutoCloser`). Un `RequestConcurrencyException` (alguien tocó la tarea a la
  vez) relanza y el mensaje vuelve con la curva.
- `SupportInfrastructureExtensions`: registra procesador, worker y repositorio; `SupportRegistration` (Bootstrapper) registra
  `SupportOriginTasks`, `SupportTaskFiling` y `SupportOriginTaskApplier`.
- Migración `AddTaskOrigin` (`dotnet ef migrations add AddTaskOrigin --project src/Modules/Support/Modules.Support.Infrastructure
  --context SupportDbContext -o Persistence/Migrations`). **`Up` = tres `AddColumn` nulas, un `AddCheckConstraint`, un `CreateIndex` y un
  `CreateTable` (`inbox_messages`) con su PK.** Nada de `UPDATE`, `DELETE`, `DROP` ni conversión. `Down` = lo inverso.

**Quotations.Domain** (`src/Modules/Quotations/Modules.Quotations.Domain/`)

- `ProjectPlan`: dos campos nuevos al final con valor por defecto, `Guid? EstimationTaskId = null` y `DateTimeOffset?
  EstimationStartedAt = null` (el `jsonb` viejo los lee nulos).
- `ProjectErrors`: `TasksUnavailable = "quotation.project.tasks_unavailable"`.
- `Quotation`, todo con `Version++` y `UpdatedBy`/`UpdatedAt` salvo lo dicho:
  - espejo `Guid? ProjectEstimationTaskId` (lo escribe sólo `AssignProjectPlan`, como `ProjectEstimatorId`).
  - `void AssignEstimationTask(Guid taskId, MemberId estimator, MemberId by, DateTimeOffset occurredAt)`: exige `Draft` y etapa
    `Estimating` (si no `StageInvalid`) y que no haya tarea de estimación (si no `InvalidOperationException`: el handler ya lo revisó y
    responde `validation.failed`); fija `EstimationTaskId`, `EstimatorMemberId = estimator` y `EstimationStartedAt = null`.
  - `bool ReplaceProjectPlanScope(...)` (hoy `void`) devuelve `true` sólo cuando este guardado **empezó la estimación**: hay
    `EstimationTaskId`, `EstimationStartedAt` es nulo y el alcance guardado tiene `Progress().Hours > 0`; en ese caso fija
    `EstimationStartedAt = occurredAt`. Las llamadas existentes ignoran el valor.
  - `bool ReassignEstimator(MemberId estimator, DateTimeOffset occurredAt)`: si es el mismo, `false` y nada cambia; si no, cambia
    `EstimatorMemberId` (y su espejo) con `Version++`, `UpdatedAt` y `UpdatedBy` = el nuevo estimador (lo hizo el sistema por él; no hay
    otro miembro a quien atribuirlo). Vale en cualquier estado y etapa: refleja un hecho de Soporte.
  - `UpdateProjectPlanHeader`: con `EstimationTaskId` y un estimador distinto lanza `InvalidOperationException` (red del dominio; el
    handler lo revisa antes y responde `validation.failed`, D-11).

**Quotations.Application** (`src/Modules/Quotations/Modules.Quotations.Application/`)

- `IProjectQuotationTasks.cs` (nuevo, puerto): `ListAssigneesAsync(Guid tenantId, CancellationToken)` →
  `IReadOnlyList<ProjectTaskAssignee(Guid MemberId, string Name)>` (puede recibir tareas **y** tiene `projects.read`; sin orden);
  `CreateAsync(ProjectTaskDraft draft, CancellationToken)` → `ProjectTaskCreation(ProjectTaskCreationOutcome Outcome, ProjectTaskView?
  Task)` con `enum ProjectTaskCreationOutcome { Created, Repeated, KeyTaken }`; `ListAsync(Guid tenantId, Guid quotationId,
  CancellationToken)` → `IReadOnlyList<ProjectTaskView>`; `FindAssigneeAsync(Guid tenantId, Guid taskId, CancellationToken)` → `Guid?`.
  `ProjectTaskDraft(Guid TenantId, Guid QuotationId, string Label, Guid ClientRequestId, string Title, string Description, Guid
  AssigneeMemberId, DateOnly? DueOn, Guid ActorMemberId)`; `ProjectTaskView(Guid Id, string Number, string Title, Guid?
  AssigneeMemberId, string? AssigneeName, DateOnly? DueOn, ProjectTaskState State, DateTimeOffset? DoneAt)`; `enum ProjectTaskState {
  Pending, InProgress, Done }`.
- `ProjectTaskAvailability.IsAvailableAsync(ITenantModules, Guid tenantId, CancellationToken)` (nuevo, interno): la regla de
  `TasksAvailableAsync` del compositor, extraída; el compositor y los handlers nuevos la usan.
- `ProjectQuotationEventNames`: `EstimationStarted = "quotations.project-quotation.estimation-started.v1"`, `ReturnedToEstimation =
  "quotations.project-quotation.returned-to-estimation.v1"`.
- `QuotationsSubscribedEvents.cs` (nuevo, público): `SupportAssigneeReleased = "support.ticket.assignee-released.v1"`,
  `SupportReassignedReason = "Reassigned"`.
- `IQuotationLifecycleEventPublisher`: `PublishProjectEstimationStarted(Quotation, DateTimeOffset)`,
  `PublishProjectReturnedToEstimation(Quotation, DateTimeOffset)`; `PublishProjectScopeSubmitted` suma `estimationTaskId` al payload
  (aditivo: Notifications ignora el campo).
- `IQuotationRepository.FindByEstimationTaskAsync(Guid tenantId, Guid taskId, CancellationToken)` → `Quotation?` (rastreada).
- `ProjectQuotationTaskDtos.cs` (nuevo, nota BFF en cada uno): `CreateProjectTaskRequest(Guid? ClientRequestId, string? Title, string?
  Detail, Guid? AssigneeMemberId, DateOnly? DueOn, bool? IsEstimation)`; `ProjectQuotationTasksDto(IReadOnlyList<ProjectQuotationTaskDto>
  Tasks, IReadOnlyList<ProjectTaskAssigneeDto> Assignees)` (las dos listas siempre presentes, la de responsables en el orden en que se
  ofrecen, por nombre); `ProjectQuotationTaskDto(Guid Id, string Number, string Title, Guid? AssigneeMemberId, string? AssigneeName,
  DateOnly? DueOn, string State, DateTimeOffset? DoneAt, bool IsEstimation)`; `ProjectTaskAssigneeDto(Guid MemberId, string Name)`.
- `ProjectQuotationDto` suma al final `Guid? EstimationTaskId` (desviación 3) para que el formulario de cabecera sepa que el estimador
  se cambia en «Tareas».
- `CreateProjectTaskValidator` (FluentValidation, mensajes en español tuteando): `ClientRequestId` no nulo ni vacío; `Title` 1 a 200 tras
  recortar; `Detail` hasta 5000; `AssigneeMemberId` no nulo ni vacío; `IsEstimation` no nulo. Los topes repiten
  `SupportTicket.SubjectMaxLength` y `DescriptionMaxLength` en `ProjectTaskLimits` (Quotations.Domain), amarrados por
  `ProjectTaskLimitsParityTests`.
- `ListProjectQuotationTasksQuery(TenantId, QuotationId)` → `ProjectQuotationTasksDto`: lector (`ProjectQuotationAccess.EnsureReaderAsync`)
  → carga (`ProjectQuotationLoader`) → `support` apagado: `QuotationsDomainException(TasksUnavailable)` → `ListAsync` + `ListAssigneesAsync`
  → `IsEstimation = task.Id == plan.EstimationTaskId`, `State` por nombre; tareas por número ascendente.
- `CreateProjectQuotationTaskCommand(TenantId, QuotationId, Request)` → `ProjectQuotationTaskDto`: gestor → validador → carga → estado
  (`Draft`, si no `StageInvalid`; con `IsEstimation`, etapa `Estimating`, si no `StageInvalid`) → `support` apagado: `TasksUnavailable` →
  con `IsEstimation` y ya hay tarea de estimación: `ValidationException` en `isEstimation` → `dueOn` anterior a hoy en la zona del tenant
  (`ITenantClock`): `ValidationException` en `dueOn` → responsable fuera de `ListAssigneesAsync`: `QuotationsDomainException(MemberInvalid,
  …, errors["AssigneeMemberId"])` → `CreateAsync` (rótulo `"{QuotationNumber} · {ProjectName}"`; descripción = `Detail` recortado o, vacío,
  el título, D-6) → `KeyTaken`: `ValidationException` en `clientRequestId` → con `IsEstimation` y `Created` o `Repeated` cuya tarea no es
  todavía la de estimación: `quotation.AssignEstimationTask` + auditoría `quotation.project.estimation_task_assigned` + guardar → si no,
  sólo auditoría `quotation.project.task_created` cuando `Created` → 201 con la tarea.
- `ProjectEstimationTaskReassignedApplier` (nuevo, scoped, calco de `WmsOrderPackedApplier`): `ApplyAsync(Guid tenantId, Guid taskId,
  DateTimeOffset now, CancellationToken)` → `FindByEstimationTaskAsync`; sin cotización → nada; `FindAssigneeAsync` (relee la fuente,
  D-9); sin responsable → nada; `ReassignEstimator` → si cambió, auditoría de sistema `quotation.project.estimator_reassigned`. No guarda:
  guarda el procesador.
- `UpdateProjectQuotationHandler`: después de cargar y de comparar la versión, si el plan tiene `EstimationTaskId` y el cuerpo trae otro
  `EstimatorMemberId`, lanza `ValidationException` en `estimatorMemberId` («Cambia el responsable de la tarea de estimación en Tareas»)
  antes de tocar el agregado (desviación 4).
- `SaveProjectScopeHandler`: si `ReplaceProjectPlanScope` devolvió `true`, `PublishProjectEstimationStarted` en el mismo guardado.
  `ReturnProjectToEstimationHandler`: con `EstimationTaskId`, `PublishProjectReturnedToEstimation` en el mismo guardado.
- `ProjectQuotationAccess.EnsureScopeEditorAsync` no cambia: sigue leyendo `ProjectEstimatorId`, que ahora mantiene el consumidor.

**Quotations.Infrastructure**

- `QuotationsDbContext.ConfigureQuotation`: `project_estimation_task_id` (uuid nulo) y el índice único
  `IX_quotations_tenant_estimation_task (tenant_id, project_estimation_task_id)` filtrado `project_estimation_task_id IS NOT NULL`.
  Revisar los `FromSql` que leen `quotations.quotations` (`quotations-pos-catalog.md`) y sumarles la columna.
- `QuotationRepository.FindByEstimationTaskAsync`.
- `QuotationLifecycleEventPublisher`: los dos eventos nuevos con payload camelCase `{ tenantId, quotationId, estimationTaskId, version,
  occurredAt }` y correlación el id de la cotización; `ProjectScopeSubmittedPayload` suma `estimationTaskId` (nulo sin tarea).
- `Messaging/QuotationsSupportEventsProcessor.cs` (nuevo, singleton, consumidor `quotations.support-events`, evento
  `QuotationsSubscribedEvents.SupportAssigneeReleased`), `Messaging/SupportEventPayloads.cs` (lee `tenantId`, `ticketId`, `reason`,
  `isInternal`) y `Messaging/QuotationsSupportEventsWorker.cs`. Un mensaje que no es `isInternal` con `reason == Reassigned` se marca
  procesado sin efecto y sin contar como falla (no es de este consumidor). Empresa en eliminación: procesado sin efecto, como
  `QuotationsWmsEventsProcessor`. Sobre el inbox existente (`QuotationsInboxMessage`): sin migración de inbox.
- `QuotationsInfrastructureExtensions`: procesador y worker.
- Migración `AddProjectEstimationTask`. **`Up` = un `AddColumn` nula y un `CreateIndex` único parcial.** Sin `UPDATE`, `DELETE`, `DROP` ni
  conversión.

**Quotations.Api**

- `ProjectQuotationEndpoints`: `GET /{quotationId:guid}/tasks` con `RequireAuthorization(QuotationsPermissions.ProjectRead)` y `POST
  /{quotationId:guid}/tasks` con `ProjectManage` (201 con `Location` a la tarea de Soporte, `/api/v1/tenants/{tenantId}/support/tickets/{id}`,
  también en el reintento). Sin `If-Match` (no cambian la versión de la cotización, salvo la tarea de estimación; D-4).

**Bootstrapper**

- `ProjectQuotationTasks` (nuevo) → `IProjectQuotationTasks`: `ListAssigneesAsync` = `ISupportMemberDirectory.ListTaskMembersAsync`
  filtrado por `projects.read` con `IRolePermissionChecker` sobre los roles de cada membresía (como `SupportMemberDirectory.ToRefAsync`);
  `CreateAsync`, `ListAsync` y `FindAssigneeAsync` sobre `ISupportOriginTasks` con `SupportTaskOriginKind.ProjectQuotation`. La
  traducción de estado: `New → Pending`; `Open`, `WaitingInternal`, `WaitingOnCustomer → InProgress`; `Resolved`, `Closed → Done`;
  `DoneAt = ClosedAt ?? ResolvedAt` sólo en `Done`.
- `QuotationsRegistration`: handler, validador, aplicador y adaptador nuevos, a mano.

**ArchitectureTests**

- `MultiReplicaInventory`: `SupportProjectQuotationEventsWorker` y `QuotationsSupportEventsWorker` como `Claimed`, con la justificación de
  `QuotationsWmsEventsWorker` (reclamo de `ClaimedOutboxConsumer`, marca en la transacción del procesador).
- `ValidationErrorKeys.snapshot.txt`: las claves de `CreateProjectTaskValidator`.

### Decidida sin bloquear

El contrato no fija esto; se implementa así y se nombra en el comentario de cierre y en el handoff. Ninguna es de producto.

1. **D-1. La tarea vive en Soporte; la cotización sólo guarda el id de la de estimación.** Las demás tareas se leen por su origen
   (`IX_tickets_tenant_origin`). Así «Tareas» y la cotización ven la misma fila y un solo motor manda avisos y escalamiento (decisión de
   arquitectura de la necesidad).
2. **D-2. Alta síncrona por contrato de servicio, cambios de estado asíncronos por eventos.** El `POST` necesita la tarea en la
   respuesta: se crea por `ISupportOriginTasks` dentro del request. Lo que la cotización le hace después a su tarea (en curso, resuelta,
   reabierta) y lo que la tarea le hace al estimador viajan por el outbox, como entre Quotations y Pipeline o Wms. Las dos escrituras
   (tarea en Soporte, id en la cotización) no comparten transacción: si la segunda falla, el reintento con la misma `clientRequestId`
   encuentra la tarea (`Repeated`) y la vuelve a enlazar. Por eso la clave es obligatoria. **Al volver a enlazar** el estimador es el
   responsable que devuelve el puerto (no el `assigneeId` del cuerpo, que puede estar viejo) y sólo se enlaza una tarea que se pidió de
   estimación con esa clave (`ProjectTaskView.RequestedAsEstimation`, que Soporte recuerda: la tarea radicada con
   `SupportOriginTaskDraft.FollowsOriginEvents` arranca con `origin_event_version = 0`) y que no terminó (`Done`); si no, `422
   validation.failed` en `isEstimation`. Un responsable actual que ya no se ofrece (sin `projects.read`) es `member_invalid`, como en
   D-10. **El reintento de una tarea de estimación ya enlazada** (misma clave, cotización con `EstimationTaskId` igual a la tarea que
   esa clave radicó) responde 201 con la misma tarea antes de la guarda de D-5 y de la etapa, por `ISupportOriginTasks.FindByClientRequestAsync`.
3. **D-3. El reintento responde 201 con la misma tarea**, igual que el primero; la misma clave con otra cotización es `422
   validation.failed` en `clientRequestId`.
4. **D-4. Sólo la tarea de estimación sube la versión de la cotización** (cambia el estimador). Las demás no tocan la cotización, como
   los comentarios; ninguna fila de historial nueva en esta rebanada.
5. **D-5. Una sola tarea de estimación por cotización**, en `Draft` y `Estimating`; la segunda es `validation.failed` en `isEstimation`.
   Cualquier tarea exige `Draft` (anulada o en otro estado, `stage_invalid`). Una carrera entre dos altas de estimación con claves
   distintas deja la perdedora como tarea común (412 al guardar la cotización; su reintento ya no la marca de estimación).
6. **D-6. Soporte exige descripción:** sin `detail`, la descripción de la tarea es el título. Prioridad `Medium`. `dueOn` anterior a hoy en
   la zona del tenant es `validation.failed` en `dueOn` (Quotations lo revisa con `ITenantClock` antes de llamar a Soporte, para no
   devolver un código de Soporte).
7. **D-7. Rótulo del origen:** `"{QuotationNumber} · {ProjectName}"`, foto al crear la tarea (hasta 200). Renombrar la cotización no lo
   cambia; el enlace va por `id`.
8. **D-8. Estados:** `Pending` = `New`; `InProgress` = `Open`/`WaitingInternal` (y `WaitingOnCustomer`, que una tarea no alcanza);
   `Done` = `Resolved`/`Closed`. `doneAt` = `ClosedAt ?? ResolvedAt` en `Done`, `null` si no.
9. **D-9. Reasignar mueve al estimador releyendo Soporte.** El disparador es `assignee-released` con `Reassigned` (toda reasignación de una
   tarea lo publica, también tomarla uno mismo); el consumidor no usa el payload para el nuevo responsable sino `FindAssigneeAsync`, así
   dos reasignaciones fuera de orden terminan en el responsable vigente. Entre la reasignación y el consumo (el timbre lo hace casi
   inmediato; la red de seguridad, 10 s) manda el estimador anterior.
10. **D-10. El nuevo responsable sólo es estimador si tiene `projects.read`.** CA-4 filtra a quién se ofrece y acepta desde la cotización;
    reasignar es de Soporte, que no conoce Proyectos, y quien tiene `support.ticket.manage` sin `projects.manage` podría tomar la tarea
    allá y ganar escritura sobre el alcance (`EnsureScopeEditorAsync`). Por eso el consumidor (`ProjectEstimationTaskReassignedApplier`)
    pregunta por el puerto (`IProjectQuotationTasks.CanReadProjectsAsync`, en la base y no en claims): sin `projects.read` el estimador
    queda como está, se registra un log con los ids y el mensaje se marca procesado, sin falla ni reintento (reintentar no cambia nada).
    Cuando le den el permiso, una reasignación nueva lo mueve. Prueba:
    `QuotationsSupportEventsConsumerTests.AReassignmentToSomeoneWithoutProjectsReadLeavesTheEstimatorAsIs`.
11. **D-11. Con tarea de estimación, el estimador se cambia en «Tareas»:** `PUT /projects/quotations/{id}` con otro `estimatorMemberId` es
    `422 validation.failed` en `estimatorMemberId` (el mismo valor pasa). Un solo escritor del dato; la alternativa (reasignar la tarea
    desde la cabecera) es otra escritura cruzada en un `PUT` con `If-Match`.
12. **D-12. «El primer guardado con horas»** es el primer `PUT /scope` con horas > 0 después de asignar la tarea de estimación
    (`EstimationStartedAt`), aunque el alcance ya trajera horas de antes. Se avisa una vez por tarea; devolver a estimación la reabre por su
    propio evento.
13. **D-13. Transiciones de la tarea de estimación** (`SupportOriginTaskTransitions`): empezar sólo mueve `New`; pasar a precio resuelve
    `New`, `Open` y `WaitingInternal`; devolver sólo reabre `Resolved`. `Closed` nunca cambia. Actor nulo (el sistema), auditoría de
    sistema y la liberación del responsable como un cambio manual.
14. **D-14. Con `support` apagado** `GET /tasks` y `POST /tasks` responden `422 quotation.project.tasks_unavailable`; el resto de la
    cotización funciona igual. Los eventos siguen saliendo si la cotización ya tenía tarea; el consumidor de Soporte los aplica igual.
15. **D-15. Sin paginación** en `GET /tasks`: las tareas de preparar una cotización son pocas; orden por número.
16. **D-16. Orden fuera de secuencia en el consumidor de Soporte (reemplazada por D-17).** Se había aceptado que un reintento tardío se
    aplicara después de un evento posterior; la revisión mostró que deja la tarea `Resolved` con la cotización devuelta a estimación.
17. **D-17. Soporte guarda por tarea la última `version` aplicada del evento de la cotización.** Los tres eventos (`estimation-started`,
    `scope-submitted`, `returned-to-estimation`) llevan la `version` de la cotización, que sube en cada escritura. `support.tickets`
    gana `origin_event_version bigint null` (columna aditiva, en la migración `AddTaskOrigin`, que no se ha aplicado en ningún ambiente;
    `SupportTicket.OriginEventVersion` y `TryRecordOriginEventVersion`). `SupportOriginTaskApplier` anota la versión del mensaje y, si no
    supera la guardada, lo descarta: el mensaje se marca procesado sin efecto y con un log (ids y versiones), sin falla ni reintento. La
    versión se anota aunque el evento no mueva la tarea (un `returned` sobre una abierta no hace nada, pero hace viejo al `submitted`
    retrasado), y anotarla no es una edición: no sube `Version` del ticket, no deja traza ni se audita. Alternativas descartadas: ordenar por
    `occurredAt` (relojes y el mismo instante) y un inbox con versión (el inbox es por mensaje, no por tarea). Prueba:
    `SupportProjectQuotationEventsConsumerTests.AnOlderVersionArrivingAfterANewerOneIsDiscarded`. El payload sin `version` es malformado.

### Desviaciones del contrato

El contrato está «propuesto» (no «aprobado por el owner»); lo que difiere de él se lista acá y en el comentario de cierre:

1. **`422 quotation.project.stage_invalid`** (código de la rebanada 2) en `POST /tasks` fuera de `Draft`, o con `isEstimation` fuera de
   `Estimating` (D-5). La tarjeta lista sólo tres códigos.
2. **`404 quotation.quotation.not_found`** en `GET`/`POST /tasks` con un id inexistente o sin plan (`ProjectQuotationLoader`, D-15 de la
   rebanada 2).
3. **Campo nuevo `estimationTaskId`** (`Guid?`) en el detalle de la cotización (`ProjectQuotationDto`).
4. **`PUT /projects/quotations/{id}` cambia:** con tarea de estimación, otro `estimatorMemberId` es `422 validation.failed` en esa clave
   (D-11).
5. **`validation.failed` en `clientRequestId`** (clave usada con otra cotización, D-3), **en `isEstimation`** (ya hay una, D-5) y **en
   `dueOn`** (anterior a hoy, D-6).
6. **El reintento responde 201** (la tarjeta no fija el status, D-3).
7. **Payload aditivo** de `quotations.project-quotation.scope-submitted.v1`: suma `estimationTaskId` (contrato entre módulos, no HTTP).
8. **Prueba de arquitectura modificada** (aviso «Requiere autorización del owner» de `.\scripts\test-feature.ps1`):
   `tests/ArchitectureTests/ArchitectureTests/SupportLayerTests.cs`. `SupportOriginTaskApplier` y `SupportOriginTasks` entran a
   `SystemPathsThatLoadATicket`, porque cargan un ticket por id (`ISupportTicketRepository.FindAsync`) sin `SupportTicketScope`; la
   autorización no es de Soporte sino de quien llama (el consumidor del outbox no tiene miembro; el contrato de servicio lo usa la
   cotización, que exige `projects.read` o `projects.manage`). Sin cambio de código en la corrección: sólo se registra.
9. **Contratos entre módulos que crecieron en la corrección de la revisión** (no HTTP): `ISupportOriginTasks.FindByClientRequestAsync` y
   `SupportOriginTaskDraft/View.FollowsOriginEvents` (D-2, D-3), `IProjectQuotationTasks.FindByClientRequestAsync` y
   `CanReadProjectsAsync` (D-3, D-10), `ProjectTaskDraft.IsEstimation` y `ProjectTaskView.RequestedAsEstimation`, y la columna
   `support.tickets.origin_event_version` (D-17) en `AddTaskOrigin`, que no se había aplicado en ningún ambiente: el `Up` sólo suma una
   columna nula.

### Decisiones abiertas

Ninguna de producto.

### Alternativas descartadas

- **Camino corto: escribir `support.tickets` con SQL crudo desde Quotations o un adaptador de Bootstrapper.** Saltaría el radicado, la
  auditoría, el aviso y el escalamiento del motor; el contrato de servicio (`ISupportOriginTasks`) es el patrón
  (`IQuotationVariantDeletion`).
- **Camino corto: copiar el cuerpo de `CreateTaskHandler` en `SupportOriginTasks`.** Se extrae `SupportTaskFiling` y lo usan los dos.
- **Camino corto: aceptar `origin` en `POST /support/tasks`.** La tarjeta lo prohíbe y cualquiera podría apuntar una tarea a una cotización
  ajena.
- **Camino corto: cambiar el estado de la tarea desde el handler de la cotización, en el mismo request.** Ataría cada guardado del alcance
  (que se hace mientras se escribe) a una escritura en otro módulo y a su 412; el evento la desacopla y la reintenta.
- **Camino corto: leer el responsable de la tarea en cada `PUT /scope` en vez de sincronizar el estimador.** Dejaría `project_estimator_id`
  y el detalle desactualizados y la regla del editor dependiendo de que Soporte esté prendido.
- **Camino corto: usar `task-assigned` como disparador de la reasignación.** No sale cuando alguien se la asigna a sí mismo; `assignee-released`
  sí sale en toda reasignación.
- **Camino corto: guardar las tareas de la cotización en una tabla de Quotations.** Duplicaría el motor; la necesidad decidió uno solo.
- **Camino corto: `CompanyReferenceLock` como guarda de CA-6.** Protege el borrado de una empresa (`Company`), no de un espacio de trabajo (tenant).
- **Tarea con origen genérica (`originKind` libre).** Un `CHECK` con la lista cerrada y un enum por nombre, como el resto del esquema;
  la entrega 2 sumará su valor al final.
- **Que la cabecera reasigne la tarea de estimación** (D-11): dos escritores del mismo dato y una escritura cruzada en un `PUT` versionado.
- **Un evento nuevo de Soporte para la reasignación.** `assignee-released` ya cubre todos los caminos y la relectura evita confiar en su
  payload.

## 3. Código a imitar

| Pieza nueva | Imitar |
| --- | --- |
| `SupportTaskOrigin` y su mapeo con `CHECK` | `SupportReplyChannel` y su conversión en `ConfigureTicket` de `src/Modules/Support/Modules.Support.Infrastructure/Persistence/SupportDbContext.cs` |
| `CreateInternal` con origen y clave | `CreateFromPublicForm` (`ClientRequestId`) en `src/Modules/Support/Modules.Support.Domain/SupportTicket.cs` |
| `SupportTaskFiling` (extraído) | `src/Modules/Support/Modules.Support.Application/Tasks/CreateTask.cs` |
| `ISupportOriginTasks` / `SupportOriginTasks` (contrato de servicio) | `src/Modules/Quotations/Modules.Quotations.Application/QuotationVariantDeletion.cs` |
| Reintento con clave y carrera perdida | `src/Modules/Support/Modules.Support.Application/Public/FilePublicTicket.cs` (`FindByClientRequestAsync`, `SupportClientRequestTakenException`) |
| `SupportOriginTaskApplier` y cambio de estado del sistema | `src/Modules/Support/Modules.Support.Application/AutoClose/SupportAutoCloser.cs` y `Tickets/ChangeTicketStatus.cs` |
| `SupportInboxMessage` y `ConfigureInbox` | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsInbox.cs` y `ConfigureInbox` de `QuotationsDbContext.cs` |
| Procesadores, payloads y workers nuevos | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Messaging/QuotationsWmsEventsProcessor.cs`, `WmsEventPayloads.cs` y `QuotationsWmsEventsWorker.cs` |
| Aplicadores de Application | `src/Modules/Quotations/Modules.Quotations.Application/WmsOrderPackedApplier.cs` |
| `SupportSubscribedEvents`, `QuotationsSubscribedEvents` y sus paridades | `StorageSubscribedEvents` y `tests/Bootstrapper/Bootstrapper.UnitTests/ChatbotMediaReleasedEventParityTests.cs`, `ProjectQuotationEventParityTests.cs` |
| `ProjectQuotationTasks` (adaptador y filtro por permiso) | `src/Bootstrapper/ProjectRoleDirectory.cs` y `src/Bootstrapper/SupportMemberDirectory.cs` |
| Handlers de `GET`/`POST /tasks` | `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationComments.cs` y `CreateProjectQuotation.cs` |
| `CreateProjectTaskValidator` | `src/Modules/Support/Modules.Support.Application/Tasks/CreateTask.cs` (`CreateTaskValidator`) y `ProjectQuotationValidators.cs` |
| Eventos nuevos de la cotización | `PublishProjectScopeSubmitted` en `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationLifecycleEventPublisher.cs` |
| Endpoints | `src/Modules/Quotations/Modules.Quotations.Api/ProjectQuotationEndpoints.cs` (comentarios, 201) |
| Origen en los DTO de Soporte | `IsInternal` / `CreatedBy` en `src/Modules/Support/Modules.Support.Application/SupportDtos.cs` y `Tickets/SupportTicketDtoComposer.cs` |
| Inventario de réplicas | la entrada de `QuotationsWmsEventsWorker` en `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` |
| Prueba de un consumidor (empresa en eliminación, dos réplicas, malformado) | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/WmsOrderPackedConsumerTests.cs` |
| Pruebas de tareas de Soporte (siembra de miembros y tareas) | `tests/Modules/Support/Modules.Support.IntegrationTests/SupportTaskAccessApiTests.cs`, `SupportTasksApiTests.cs`, `SupportApiHarness.cs` |
| Rol propio con permisos en una prueba | `SeedCustomRoleAsync` de `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantModulesApiTests.cs` |
| Integración de la cotización de proyecto | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationScopeApiTests.cs` y `QuotationsApiHarness.cs` |
| Unitarias del dominio de tareas | `tests/Modules/Support/Modules.Support.UnitTests/SupportTicketInternalTests.cs` y `SupportTicketStatusesTests.cs` |
| Migración con filas viejas | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationsMigrationTests.cs` |
| Evidencia de API | `tests/Shared/ApiEvidence.cs`; uso en `ProjectQuotationScopeApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras:
  - **El `Up` de una migración nunca borra datos:** `AddTaskOrigin` (cuatro columnas nulas, un `CHECK` que las filas viejas cumplen con
    todo nulo, un índice, una tabla) y `AddProjectEstimationTask` (una columna nula, un índice) sólo agregan; se revisan y se informa al
    owner antes del merge.
  - **TDD obligatorio** con RED y GREEN literales; **no inventar** (lo no fijado va en «Decidida sin bloquear» y las diferencias en
    «Desviaciones»); **la autoridad es el código**; commits con `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Convenciones del backend:
  - **BFF:** `tasks` y `assignees` siempre presentes; `state` e `isEstimation` los calcula el backend; `origin` es `null` y no omitido;
    enums por nombre; el motivo en cada DTO.
  - **Aislamiento de tenant, doble capa, 403 nunca 404:** política de ruta y `ProjectQuotationAccess` en cada handler; cada método del
    puerto y del contrato de servicio recibe `tenantId`; Soporte busca la tarea por `(tenantId, id)`.
  - **Un permiso nuevo necesita dos mitades:** no hay permiso nuevo.
  - **Texto libre con validador aunque el dominio valide:** `CreateProjectTaskValidator`; ningún status a mano.
  - **Traducir errores de base en Infrastructure, por nombre de índice:** la carrera de la clave la traduce `SupportUnitOfWork` por
    `IX_tickets_tenant_client_request` (ya existe); el índice nuevo `IX_quotations_tenant_estimation_task` no necesita traducción (lo
    protege la versión de la cotización).
  - **Auditoría y outbox en la misma transacción:** cada evento sale en el `SaveChanges` del cambio; las pruebas afirman el evento, la
    tarea y la auditoría, no sólo el status.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición; `dotnet build … | tail` esconde el exit code; rutas
  absolutas del worktree y `git status --short` también en el checkout principal.
- `.claude/rules/soporte-tickets.md`:
  - **Una columna con id de membresía en `support` entra en `SupportUserReferenceProbe`:** las columnas nuevas no son de membresía; no
    aplica entrada nueva.
  - **Pruebas de Soporte con `SupportThreadFollowWorker` prendido** y `SupportHostWithoutWorkers` / `OpenOwnHostAsync` que sacan workers por
    tipo: las pruebas del consumidor nuevo llaman a `ProcessBatchAsync` directo; si el worker real corre en el mismo host compite con la
    prueba, así que se saca igual que los otros (o la prueba usa su host).
  - **`ClockedSupportHost`:** las pruebas nuevas de Soporte no tocan el reloj; usan `SharedSupportHost`.
- `.claude/rules/tenancy-y-servicios.md`:
  - **La guarda de eliminación** en los dos consumidores nuevos, con su prueba con la eliminación pedida por el agregado `TenantDeletion`
    (CA-6 y su gemela en Quotations).
  - **Eliminar una empresa:** `support.inbox_messages` no tiene `tenant_id` (como `quotations.inbox_messages`); las columnas nuevas viven
    en tablas ya purgadas. `TenantDeletionCoverageTests` sigue verde.
  - **Un evento nuevo en `platform.outbox_messages` no necesita handler no-op.**
- `.claude/rules/quotations-pos-catalog.md`:
  - **Un `FromSql` crudo debe listar todas las columnas mapeadas:** al sumar `project_estimation_task_id`, buscar los `FromSql` de
    `quotations.quotations` y sumarla.
  - **El payload de los eventos de Quotations es contrato:** los dos nuevos y el campo sumado a `scope-submitted` se amarran con pruebas en
    los dos lados y la paridad de nombres.
- `.claude/rules/build-y-despliegue.md`: **expand/contract** (aditiva, sin corte: un pod viejo de Soporte ignora las columnas nuevas, y
  uno viejo de Quotations no publica los eventos nuevos, que es lo de hoy); **un hosted service nuevo entra en `MultiReplicaInventory` en
  el mismo commit**; migraciones con el factory de diseño de cada módulo; lock files si cambian referencias.
- `.claude/rules/infra-valkey-sesiones.md`: el worker nuevo espera con `doorbell.Listen(DoorbellQueues.Outbox)`; `SupportDbContext` escribe
  ya en el outbox, así que verificar que tenga el `QueueDoorbellInterceptor` (lo exige
  `CompositionRootTests.EveryDbContextThatMapsADoorbellTableHasTheInterceptor`).
- `.claude/rules/sql-entre-modulos.md`: no aplica entrada nueva: ningún adaptador lee tablas de otro módulo por nombre (Bootstrapper usa
  `ISupportOriginTasks`, `ISupportMemberDirectory` e `IRolePermissionChecker`).
- `.claude/rules/companies.md`: no aplica: ninguna referencia a una empresa (`Company`) (ver «Lo verificado»: CA-6 es el espacio de trabajo/tenant).
- `.claude/rules/pruebas-y-entorno-local.md`: lógica nueva en `*.UnitTests`; host compartido por clase sólo si la prueba no toca nada
  global (las del consumidor siembran mensajes en `platform.outbox_messages` y drenan su consumidor: usan su host o `RentAsync`, como las
  de `WmsOrderPackedConsumerTests`); el stub concede sólo los permisos de `X-Permissions` (`projects.*`, `support.*`), pero los
  candidatos a responsable se calculan con los **roles en la base**: cada prueba siembra roles propios con `support.task.use` y
  `projects.read`; integración filtrada por nombre mientras se itera (Docker Desktop en el Mac, Kiri en Windows).

## 5. Archivos

Producción, Support:

- `src/Modules/Support/Modules.Support.Domain/SupportTaskOrigin.cs` (nuevo): tipo y valor del origen.
- `src/Modules/Support/Modules.Support.Domain/SupportOriginTaskTransitions.cs` (nuevo): qué estado toma la tarea ante cada evento.
- `src/Modules/Support/Modules.Support.Domain/SupportTicket.cs`: `Origin` y los dos parámetros de `CreateInternal`; `OriginEventVersion` y
  `TryRecordOriginEventVersion` (D-17).
- `src/Modules/Support/Modules.Support.Application/Tasks/SupportTaskFiling.cs` (nuevo): el alta de una tarea, compartida.
- `src/Modules/Support/Modules.Support.Application/Tasks/CreateTask.cs`: usa `SupportTaskFiling`.
- `src/Modules/Support/Modules.Support.Application/Tasks/SupportOriginTasks.cs` (nuevo): contrato de servicio y su implementación.
- `src/Modules/Support/Modules.Support.Application/Tasks/SupportOriginTaskApplier.cs` (nuevo): aplica un evento de la cotización.
- `src/Modules/Support/Modules.Support.Application/Tickets/SupportTicketReleases.cs` (nuevo): la liberación al terminar, extraída.
- `src/Modules/Support/Modules.Support.Application/Tickets/ChangeTicketStatus.cs`: usa `SupportTicketReleases`.
- `src/Modules/Support/Modules.Support.Application/SupportSubscribedEvents.cs` (nuevo): nombres que Soporte consume.
- `src/Modules/Support/Modules.Support.Application/SupportIntegrationEventNames.cs` (nuevo): nombre público de `assignee-released`.
- `src/Modules/Support/Modules.Support.Application/ISupportTicketRepository.cs`: `ListByOriginAsync`.
- `src/Modules/Support/Modules.Support.Application/SupportDtos.cs`: `SupportTaskOriginDto` y `Origin` en detalle y fila.
- `src/Modules/Support/Modules.Support.Application/Tickets/SupportTicketDtoComposer.cs`: llena `Origin`.
- `src/Modules/Support/Modules.Support.Infrastructure/Persistence/SupportDbContext.cs`: columnas, `CHECK`, índice, inbox.
- `src/Modules/Support/Modules.Support.Infrastructure/Persistence/SupportInboxMessage.cs` (nuevo): inbox del módulo.
- `src/Modules/Support/Modules.Support.Infrastructure/Persistence/SupportOutboxMessage.cs`: implementa `IOutboxEntry`.
- `src/Modules/Support/Modules.Support.Infrastructure/Persistence/SupportIntegrationEvents.cs`: la constante apunta a la pública.
- `src/Modules/Support/Modules.Support.Infrastructure/Persistence/SupportTicketRepository.cs`: `ListByOriginAsync`.
- `src/Modules/Support/Modules.Support.Infrastructure/Messaging/SupportProjectQuotationEventsProcessor.cs` (nuevo): consumidor.
- `src/Modules/Support/Modules.Support.Infrastructure/Messaging/ProjectQuotationEventPayloads.cs` (nuevo): lectura del payload.
- `src/Modules/Support/Modules.Support.Infrastructure/Messaging/SupportProjectQuotationEventsWorker.cs` (nuevo): worker con timbre.
- `src/Modules/Support/Modules.Support.Infrastructure/SupportInfrastructureExtensions.cs`: registro de procesador y worker.
- `src/Modules/Support/Modules.Support.Infrastructure/Persistence/Migrations/<ts>_AddTaskOrigin.cs` (+ `.Designer.cs` y
  `SupportDbContextModelSnapshot.cs`): migración aditiva.

Producción, Quotations:

- `src/Modules/Quotations/Modules.Quotations.Domain/ProjectPlan.cs`: `EstimationTaskId`, `EstimationStartedAt` y `ProjectTaskLimits`.
- `src/Modules/Quotations/Modules.Quotations.Domain/ProjectErrors.cs`: `TasksUnavailable`.
- `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs`: espejo, `AssignEstimationTask`, `ReassignEstimator`, retorno de
  `ReplaceProjectPlanScope`, candado del estimador en `UpdateProjectPlanHeader`.
- `src/Modules/Quotations/Modules.Quotations.Application/IProjectQuotationTasks.cs` (nuevo): puerto y sus tipos.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectTaskAvailability.cs` (nuevo): `support` prendido.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationTaskDtos.cs` (nuevo): request y DTO con nota BFF.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationTasks.cs` (nuevo): `ListProjectQuotationTasks`,
  `CreateProjectQuotationTask` y `CreateProjectTaskValidator`.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectEstimationTaskReassignedApplier.cs` (nuevo): sincroniza el estimador.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationsSubscribedEvents.cs` (nuevo): nombres que Quotations consume.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationEventNames.cs`: dos nombres nuevos.
- `src/Modules/Quotations/Modules.Quotations.Application/IQuotationLifecycleEventPublisher.cs`: dos métodos nuevos.
- `src/Modules/Quotations/Modules.Quotations.Application/IQuotationRepository.cs`: `FindByEstimationTaskAsync`.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationComposer.cs`: usa `ProjectTaskAvailability`; llena
  `EstimationTaskId`.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationDtos.cs`: `EstimationTaskId` en el detalle.
- `src/Modules/Quotations/Modules.Quotations.Application/SaveProjectScope.cs`: publica `estimation-started`.
- `src/Modules/Quotations/Modules.Quotations.Application/ReturnProjectToEstimation.cs`: publica `returned-to-estimation`.
- `src/Modules/Quotations/Modules.Quotations.Application/UpdateProjectQuotation.cs`: el candado como `validation.failed`.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsDbContext.cs`: columna e índice.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationRepository.cs`: `FindByEstimationTaskAsync` (y los
  `FromSql`, si leen la tabla).
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationLifecycleEventPublisher.cs`: eventos y payload.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Messaging/QuotationsSupportEventsProcessor.cs` (nuevo): consumidor.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Messaging/SupportEventPayloads.cs` (nuevo): lectura del payload.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Messaging/QuotationsSupportEventsWorker.cs` (nuevo): worker con timbre.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/QuotationsInfrastructureExtensions.cs`: registro.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/Migrations/<ts>_AddProjectEstimationTask.cs` (+ `.Designer.cs`
  y snapshot): migración aditiva.
- `src/Modules/Quotations/Modules.Quotations.Api/ProjectQuotationEndpoints.cs`: `GET` y `POST /{id}/tasks`.

Producción, Bootstrapper y documentación:

- `src/Bootstrapper/ProjectQuotationTasks.cs` (nuevo): adaptador del puerto sobre Soporte y Authorization.
- `src/Bootstrapper/Registration/QuotationsRegistration.cs`: handlers, validador, aplicador y adaptador.
- `src/Bootstrapper/Registration/SupportRegistration.cs`: `ISupportOriginTasks`, `SupportTaskFiling`, `SupportOriginTaskApplier`.
- `packages.lock.json` de los proyectos cuyas referencias cambien (si alguno cambia).
- `README.md`: «Cotización de proyecto (tareas)» junto a la de alcance y horas (rutas, permisos, estados, eventos, consumidores,
  migraciones aditivas) y `origin` en la sección de tareas internas de Soporte.
- `.claude/rules/soporte-tickets.md`: regla nueva: «una tarea con origen sólo nace por `ISupportOriginTasks`; su estado lo mueve también
  el consumidor `support.project-quotation-events` (`SupportOriginTaskTransitions`), y un cambio de estado del sistema publica la
  liberación como uno manual», con las pruebas que la amarran.
- `.claude/rules/quotations-pos-catalog.md`: regla nueva: «el estimador de una cotización con tarea de estimación lo escribe el
  consumidor `quotations.support-events` releyendo Soporte; la cabecera no lo cambia», con sus pruebas.

Pruebas:

- `tests/Modules/Support/Modules.Support.UnitTests/SupportTicketInternalTests.cs`: origen y clave en `CreateInternal`.
- `tests/Modules/Support/Modules.Support.UnitTests/SupportOriginTaskTransitionsTests.cs` (nuevo): la tabla de CA-2 por estado.
- `tests/Modules/Support/Modules.Support.IntegrationTests/SupportOriginTasksTests.cs` (nuevo): alta, reintento, clave ajena, carrera,
  lista por origen.
- `tests/Modules/Support/Modules.Support.IntegrationTests/SupportTaskOriginApiTests.cs` (nuevo): `origin` en detalle y bandeja; `POST
  /support/tasks` sin origen.
- `tests/Modules/Support/Modules.Support.IntegrationTests/SupportProjectQuotationEventsConsumerTests.cs` (nuevo): transiciones, cerrada,
  sin tarea, malformado, empresa en eliminación, dos réplicas.
- `tests/Modules/Support/Modules.Support.IntegrationTests/SupportTaskOriginMigrationTests.cs` (nuevo): la migración sobre filas viejas.
- `tests/Modules/Support/Modules.Support.IntegrationTests/SupportApiHarness.cs`: sembrar una tarea con origen y un mensaje de la cotización.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectPlanQuotationTests.cs`: tarea de estimación, inicio, reasignación, candado.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectQuotationValidatorsTests.cs`: `CreateProjectTaskValidator`.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectQuotationHandlerTests.cs` (+ doble de `IProjectQuotationTasks` en
  `QuotationsTestDoubles.cs`): reglas del alta.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationTasksApiTests.cs` (nuevo): CA-1, CA-4, CA-5 y errores.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationTaskEventsApiTests.cs` (nuevo): CA-2 del lado de la
  cotización (eventos en el outbox).
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationsSupportEventsConsumerTests.cs` (nuevo): CA-3 de punta a punta,
  empresa en eliminación, mensajes ajenos.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationsMigrationTests.cs`: la migración nueva.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationsApiHarness.cs`: `support` prendido, rol propio, `ProjectsUrl`
  de tareas.
- `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectQuotationTaskStateTests.cs` (nuevo): traducción de cada `SupportTicketStatus`.
- `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectQuotationTaskEventsParityTests.cs` (nuevo): nombres en los dos sentidos.
- `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectTaskLimitsParityTests.cs` (nuevo): topes de título y detalle.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` y `ValidationErrorKeys.snapshot.txt`.
- `tests/ArchitectureTests/ArchitectureTests/SupportLayerTests.cs` (modificada, desviación 8): `SupportOriginTaskApplier` y `SupportOriginTasks` en
  `SystemPathsThatLoadATicket`, porque cargan un ticket por id sin `SupportTicketScope` y la autorización es de quien llama.

## 6. Pasos

Tres bloques, un implementador cada uno, en orden (el 2 usa el contrato de servicio del 1; el 3, los eventos del 2); cada tarea es un
commit. RED de compilación con la salida del build; integración filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`). La
evidencia la escribe cada prueba nombrada con `ApiEvidence.WriteAsync("<archivo>.json", request, body, response)` en
`TestResults/evidencia/` de la raíz del worktree, al contrato `{ prueba, peticion: { metodo, ruta, cabeceras, cuerpo }, respuesta: {
status, cabeceras, cuerpo } }`, **sólo con datos de seed** del harness y textos de prueba inventados (cliente de `CreateActiveCustomerAsync`;
proyecto «Portal de pacientes»; tareas «Estimar alcance y horas» y «Revisar la documentación de la API de agendas»; miembros sembrados
«Tomás Rueda» y «Camila Ortiz» con correos `@example.com`). En una `[Theory]` la evidencia se escribe sólo en el caso nombrado.

**Dos migraciones, una por módulo.** Después de generarlas se revisa que cada `Up` tenga sólo `AddColumn` nulas, `AddCheckConstraint`,
`CreateIndex` y `CreateTable`.

### Bloque 1: Soporte (origen, alta con clave, consumidor) — CA-1 (Soporte), CA-2 (Soporte), CA-6

**Tarea 1.1: el origen en el dominio.** Primero:

- `SupportTicketInternalTests.ATaskCanCarryAnOriginAndAClientRequestId`: `CreateInternal(…, origin: ProjectQuotation/Q/"QUO-0001 ·
  Portal de pacientes", clientRequestId: K)` → `Origin` igual, `ClientRequestId == K`; sin ellos, los dos `null`.
- `SupportTicketInternalTests.AnOriginLabelLongerThanItsLimitIsCut` y `…AnOriginWithoutIdOrLabelIsRejected` (`ArgumentException`).
- `SupportOriginTaskTransitionsTests.EachEventMovesOnlyWhatItShould` (`[Theory]` sobre los 3 eventos × los 5 estados de una tarea, con el
  esperado escrito a mano): `EstimationStarted`: `New→Open`, resto `null`; `ScopeSubmitted`: `New|Open|WaitingInternal→Resolved`,
  `Resolved|Closed→null`; `ReturnedToEstimation`: `Resolved→Open`, resto `null`.
- `SupportOriginTaskTransitionsTests.AClosedTaskStaysClosed` (**CA-2**): los tres eventos sobre `Closed` → `null`.
- `SupportOriginTaskTransitionsTests.EveryTargetIsAnAllowedTransition`: cada destino no nulo está en `AllowedFor(current, true)`.

Cambio: `SupportTaskOrigin.cs`, `SupportOriginTaskTransitions.cs`, `SupportTicket` (`Origin`, `CreateInternal`).

**Tarea 1.2: persistencia, migración y DTO.** Primero:

- `SupportTaskOriginMigrationTests.TheOriginMigrationOnlyAddsNullableColumnsAndTheInbox`: con un ticket y una tarea sembrados en la migración
  anterior, aplicar `AddTaskOrigin` → los dos se leen iguales con `origin_*` en `NULL`; `support.inbox_messages` existe; insertar
  `origin_kind = 'Other'` o un origen en un ticket no interno viola `CK_tickets_origin`.
- `SupportTaskOriginApiTests.TheTaskDetailAndTheInboxCarryTheOrigin` (**CA-1**, lado Soporte): tarea con origen sembrada →
  `GET /support/tickets/{id}` trae `origin { kind: "ProjectQuotation", id, label }`; `GET /support/tickets?kind=…` (la bandeja de tareas,
  con el filtro que use `SupportTaskInboxApiTests`) trae la fila con el mismo `origin`; un ticket de cliente trae `origin: null`.
  Evidencia: el detalle `support_task_detail_with_origin.json`; la bandeja `support_task_inbox_with_origin.json`.
- `SupportTaskOriginApiTests.CreatingATaskIgnoresAnOriginInTheBody`: `POST /support/tasks` con JSON crudo que trae `origin` → 201 con
  `origin: null`. Evidencia: `support_task_created_without_origin.json`.

Cambio: `SupportDbContext` (columnas, `CHECK`, índice, inbox), `SupportInboxMessage`, `SupportOutboxMessage : IOutboxEntry`, migración
`AddTaskOrigin`, `SupportTaskOriginDto`, `Origin` en los dos DTO y el compositor.

**Tarea 1.3: el alta compartida y el contrato de servicio.** Primero, en `SupportOriginTasksTests` (resuelve `ISupportOriginTasks` del
contenedor):

- `CreatingATaskWithAnOriginFilesAnInternalTask`: → `Created`, tarea `New` con radicado, responsable, fecha, origen y clave; auditoría
  `support.ticket.created`; un `support.ticket.task-assigned.v1` en el outbox cuando el responsable no es quien crea.
- `TheSameKeyReturnsTheSameTask` (**CA-1**, reintento): dos llamadas con la misma clave y el mismo origen → `Repeated` con el mismo id; una
  sola fila con esa clave.
- `TheSameKeyWithAnotherOriginIsKeyTaken`: → `KeyTaken`, sin tarea nueva.
- `TwoConcurrentCallsWithTheSameKeyFileOneTask`: dos scopes a la vez → una fila; una respuesta `Created` y otra `Repeated` con el mismo id.
- `ListingByOriginReturnsOnlyThatQuotationsTasksInNumberOrder`: tareas de dos cotizaciones y de otro tenant → sólo las tres de Q, por
  número, con nombre del responsable y estado.
- `SupportTasksApiTests` (existente) sigue verde: `POST /support/tasks` no cambió.

Cambio: `SupportTaskFiling` (extraído de `CreateTaskHandler`, que lo usa), `ISupportOriginTasks` y `SupportOriginTasks`,
`ListByOriginAsync`, registro en `SupportRegistration`.

**Tarea 1.4: el aplicador y la liberación compartida.** Primero, en `SupportProjectQuotationEventsConsumerTests` (host propio, como
`WmsOrderPackedConsumerTests`; cada prueba siembra una tarea con origen por `ISupportOriginTasks` y un mensaje en
`platform.outbox_messages` con el payload del contrato escrito a mano, luego drena el procesador):

- `EstimationStartedPutsAPendingTaskInProgress` (**CA-2**): `New` → `Open`; traza `StatusChanged` sin actor; auditoría de sistema; mensaje
  procesado.
- `ScopeSubmittedResolvesTheTaskAndReleasesItsAssignee` (**CA-2**): `Open` → `Resolved`; un `support.ticket.assignee-released.v1` con
  `reason: "Resolved"` en el outbox.
- `ReturnedToEstimationReopensAResolvedTask` (**CA-2**): `Resolved` → `Open`.
- `AClosedTaskStaysClosed` (**CA-2**): tarea cerrada por `PUT /support/tickets/{id}/status` → los tres eventos la dejan `Closed`, sin
  versión nueva, mensajes procesados.
- `AnEventWithoutEstimationTaskOrForAnotherQuotationChangesNothing`: `estimationTaskId: null`, una tarea de otra cotización o un ticket de
  cliente → nada cambia; procesados.
- `ChangeTicketStatus` existente (`SupportTicketActionsApiTests`, filtrada) sigue verde tras extraer `SupportTicketReleases`.

Cambio: `SupportTicketReleases` (y `ChangeTicketStatusHandler` lo usa), `SupportOriginTaskApplier`, `SupportSubscribedEvents`.

**Tarea 1.5: el consumidor, el worker y la empresa en eliminación (CA-6).** Primero, en la misma clase:

- `AnEventOfATenantBeingDeletedIsProcessedWithoutEffect` (**CA-6**): eliminación pedida por el agregado `TenantDeletion` (como
  `WmsOrderPackedConsumerTests.APackedEventOfATenantBeingDeletedIsProcessedWithoutEffect`) → la tarea sigue `New`, sin traza, sin
  auditoría, sin `assignee-released`; el mensaje queda procesado.
- `AMalformedPayloadIsMarkedProcessed`: → procesado sin efecto.
- `TwoReplicasApplyAnEventOnce`: dos procesadores sobre el mismo mensaje → una transición, una traza.
- `MultiReplicaInventoryTests` (ArchitectureTests) en rojo hasta clasificar `SupportProjectQuotationEventsWorker`.

Cambio: `SupportProjectQuotationEventsProcessor`, `ProjectQuotationEventPayloads`, `SupportProjectQuotationEventsWorker`, registro,
`MultiReplicaInventory`; si `SupportDbContext` no tenía el interceptor del timbre, sumarlo (`CompositionRootTests`).

**Tarea 1.6: el nombre público de la liberación.** Primero: `SupportAssigneeEventsApiTests` (existente) sigue verde y
`SupportIntegrationEventNames.AssigneeReleased == "support.ticket.assignee-released.v1"` se amarra en la paridad del bloque 3 (tarea 3.1).
Cambio: `SupportIntegrationEventNames` y la constante interna apuntándole (refactor sin cambio de comportamiento, commit `refactor:`).

Al cerrar el bloque: unitarias de Support, `ArchitectureTests` (con `MultiReplicaInventory`), las clases nuevas de integración del bloque,
`SupportTasksApiTests`, `SupportTaskInboxApiTests`, `SupportTicketActionsApiTests` y `SupportAssigneeEventsApiTests`; revisión del `Up` de
`AddTaskOrigin`.

### Bloque 2: Quotations (tareas de la cotización, tarea de estimación, eventos) — CA-1, CA-2 (cotización), CA-4, CA-5

**Tarea 2.1: el plan con tarea de estimación.** Primero, en `ProjectPlanQuotationTests`:

- `AssigningTheEstimationTaskSetsTheEstimatorAndBumpsTheVersion`: → `ProjectPlan.EstimationTaskId`, espejo, `EstimatorMemberId` el
  responsable, `Version` +1; fuera de `Estimating` → `stage_invalid`; anulada → `stage_invalid`; una segunda → `InvalidOperationException`.
- `TheFirstScopeSaveWithHoursStartsTheEstimationOnce` (**CA-2**): sin tarea → `false`; con tarea y sin horas → `false`; con horas →
  `true` y `EstimationStartedAt`; el siguiente con horas → `false`.
- `ReassigningTheEstimatorChangesItOnlyWhenItDiffers`: mismo → `false` sin versión nueva; otro → `true`, espejo y `Version` +1, también
  en `Pricing` y anulada.
- `WithAnEstimationTaskTheHeaderCannotChangeTheEstimator`: otro estimador → `InvalidOperationException`; el mismo → pasa.
- `ThePlanWithoutTheNewFieldsReadsThemAsNull`: `jsonb` de la rebanada 2 (sin los campos) → `EstimationTaskId` y `EstimationStartedAt`
  nulos.

Cambio: `ProjectPlan` (dos campos, `ProjectTaskLimits`), `ProjectErrors.TasksUnavailable`, `Quotation` (espejo y métodos).

**Tarea 2.2: persistencia y migración.** Primero, en `ProjectQuotationsMigrationTests`:

- `TheEstimationTaskMigrationOnlyAddsANullableColumn`: una cotización con plan de la rebanada 2 sembrada en la migración anterior → tras
  `AddProjectEstimationTask` se lee igual con `project_estimation_task_id` `NULL`; dos cotizaciones del mismo tenant con la misma tarea
  violan `IX_quotations_tenant_estimation_task`.
- `APlanWithItsEstimationTaskRoundTripsAndIsFoundByTask`: guardar con `AssignEstimationTask` → `FindByEstimationTaskAsync(tenant, task)` la
  trae; con otro tenant, `null`.

Cambio: `QuotationsDbContext`, `QuotationRepository.FindByEstimationTaskAsync` (y los `FromSql`), migración `AddProjectEstimationTask`.

**Tarea 2.3: el puerto y su adaptador.** Primero:

- `ProjectQuotationTaskStateTests.EverySupportStatusHasItsTaskState` (`[Theory]` sobre `Enum.GetValues<SupportTicketStatus>()`, esperado
  escrito a mano: `New→Pending`, `Open→InProgress`, `WaitingOnCustomer→InProgress`, `WaitingInternal→InProgress`, `Resolved→Done`,
  `Closed→Done`); un valor nuevo del enum la deja roja.
- `ProjectQuotationTaskStateTests.DoneAtIsClosedOrResolvedOnlyWhenDone`.
- `ProjectTaskLimitsParityTests.TitleAndDetailMatchSupport`: `ProjectTaskLimits.TitleMaxLength == SupportTicket.SubjectMaxLength` y
  `DetailMaxLength == SupportTicket.DescriptionMaxLength`.

Cambio: `IProjectQuotationTasks` y tipos, `ProjectTaskAvailability` (el compositor la usa), `ProjectQuotationTasks` (Bootstrapper),
registro.

**Tarea 2.4: `GET` y `POST /tasks` (CA-1, CA-4, CA-5).** Primero:

- `ProjectQuotationValidatorsTests.ATaskOutOfShapeIsAValidationErrorOnItsField` (`[Theory]`): sin clave → `ClientRequestId`; título vacío
  o de 201 → `Title`; detalle de 5001 → `Detail`; sin responsable → `AssigneeMemberId`; `IsEstimation` nulo → `IsEstimation`.
- `ProjectQuotationHandlerTests.AnAssigneeOutsideTheOfferedListIsMemberInvalid` (**CA-4**): el doble del puerto no lo ofrece →
  `quotation.project.member_invalid` con `FieldErrors` `{"AssigneeMemberId"}`; el doble no recibió `CreateAsync`.
- `ProjectQuotationHandlerTests.WithSupportOffTasksAreUnavailable` (**CA-5**): → `quotation.project.tasks_unavailable`, sin llamar al puerto.
- `ProjectQuotationHandlerTests.AKeyTakenByAnotherQuotationIsAValidationError`: `KeyTaken` → `validation.failed` en `clientRequestId`.
- `ProjectQuotationTasksApiTests.TheLeadGeneratesATaskThatShowsInTheQuotationAndInTasks` (**CA-1**): gestor → `POST
  /projects/quotations/{id}/tasks` → 201 con `state: "Pending"`, `isEstimation: false`, número, título, responsable con nombre; `GET
  …/tasks` la trae; `GET /support/tickets/{taskId}` (cliente con `support.ticket.manage`) trae `origin { kind: "ProjectQuotation", id: la
  cotización, label: "<número> · Portal de pacientes" }`; la versión de la cotización no cambió; auditoría `quotation.project.task_created`.
  Evidencia: el alta `projects_quotation_task_created.json`; la lista `projects_quotation_tasks_list.json`.
- `ProjectQuotationTasksApiTests.RetryingWithTheSameKeyDoesNotDuplicate` (**CA-1**): el mismo cuerpo dos veces → 201 y 201 con el mismo
  `id`; `GET …/tasks` trae una. La misma clave en otra cotización → 422 `validation.failed`, `errors["clientRequestId"]`. Evidencia (el
  reintento): `projects_quotation_task_retry_same_task.json`.
- `ProjectQuotationTasksApiTests.OnlyWhoReceivesTasksAndReadsProjectsIsOfferedAndAccepted` (**CA-4**): cuatro miembros con roles propios
  (tareas + `projects.read`; tareas sin `projects.read`; `projects.read` sin tareas; suspendido con los dos) → `assignees` trae sólo el
  primero (y quien gestiona si cumple); `POST` con cada uno de los otros → 422 `quotation.project.member_invalid`,
  `errors["assigneeMemberId"]`. Evidencia (el 422): `projects_quotation_task_assignee_invalid.json`.
- `ProjectQuotationTasksApiTests.WithSupportOffTheQuotationWorksAndTasksAreUnavailable` (**CA-5**): módulo `support` apagado → `GET
  /projects/quotations/{id}` 200 con `tasksAvailable: false`; `PUT /scope`, `submit-scope` y `return-to-estimation` siguen 200; `GET` y
  `POST /tasks` → 422 `quotation.project.tasks_unavailable`. Evidencias: `projects_quotation_detail_tasks_unavailable.json` y
  `projects_quotation_tasks_unavailable.json`.
- `ProjectQuotationTasksApiTests.TasksNeedADraftAndADateFromToday`: anulada → 422 `stage_invalid`; `dueOn` de ayer en la zona del tenant →
  422 `validation.failed`, `errors["dueOn"]`; con sólo `projects.read` → 403; otro tenant → 403.

Cambio: `CreateProjectTaskValidator`, `ListProjectQuotationTasks`, `CreateProjectQuotationTask`, DTO, endpoints, harness (`support`
prendido, rol propio con `SeedCustomRoleAsync`), `ValidationErrorKeys.snapshot.txt`.

**Tarea 2.5: la tarea de estimación y el candado de la cabecera.** Primero:

- `ProjectQuotationTasksApiTests.AnEstimationTaskMakesItsAssigneeTheEstimator`: `POST …/tasks` con `isEstimation: true` a «Tomás Rueda» →
  201 `isEstimation: true`; el detalle trae `estimatorMemberId` Tomás, `estimationTaskId` la tarea y `version` +1; auditoría
  `quotation.project.estimation_task_assigned`; Tomás con sólo `projects.read` guarda el alcance (200). Una segunda con `isEstimation` → 422
  `validation.failed`, `errors["isEstimation"]`; en `Pricing` → 422 `stage_invalid`. Evidencia: `projects_quotation_estimation_task_created.json`.
- `ProjectQuotationTasksApiTests.WithAnEstimationTaskTheHeaderKeepsTheEstimator`: `PUT /projects/quotations/{id}` con otro
  `estimatorMemberId` → 422 `validation.failed`, `errors["estimatorMemberId"]`; con el mismo → 200. Evidencia:
  `projects_quotation_header_estimator_locked.json`.

Cambio: rama `IsEstimation` del alta, `EstimationTaskId` en el DTO y el compositor, `UpdateProjectQuotation` con el candado.

**Tarea 2.6: los eventos de la cotización (CA-2, lado de la cotización).** Primero, en `ProjectQuotationTaskEventsApiTests`:

- `TheFirstScopeSaveWithHoursPublishesEstimationStartedOnce` (**CA-2**): con tarea de estimación, `PUT /scope` sin horas → ningún evento;
  con horas → exactamente un `quotations.project-quotation.estimation-started.v1` con `tenantId`, `quotationId`, `estimationTaskId` y
  `version`; un segundo guardado con horas → ninguno más. Sin tarea de estimación → ninguno.
- `SubmittingCarriesTheEstimationTaskAndReturningPublishesItsEvent` (**CA-2**): `submit-scope` → el `scope-submitted.v1` trae
  `estimationTaskId`; `return-to-estimation` → un `returned-to-estimation.v1` con `estimationTaskId`; sin tarea, `return` no publica y
  `scope-submitted` trae `estimationTaskId: null`. `InAppProjectsTests` (Notifications, filtrada) sigue verde con el campo sumado.
- `ProjectQuotationTaskEventsParityTests.SupportConsumesTheNamesQuotationsPublishes`: `ProjectQuotationEventNames.EstimationStarted`,
  `ScopeSubmitted` y `ReturnedToEstimation` iguales a los de `SupportSubscribedEvents` y a su literal.

Cambio: `ProjectQuotationEventNames`, `IQuotationLifecycleEventPublisher` y su implementación, `SaveProjectScope`,
`ReturnProjectToEstimation`.

Al cerrar el bloque: unitarias de Quotations y Bootstrapper, `ArchitectureTests`, las clases nuevas de integración del bloque,
`ProjectQuotationScopeApiTests`, `ProjectQuotationPlanApiTests`, `ProjectQuotationsMigrationTests` e `InAppProjectsTests`; revisión del `Up`
de `AddProjectEstimationTask`.

### Bloque 3: la reasignación mueve al estimador, y documentación — CA-3

**Tarea 3.1: el consumidor de Quotations (CA-3).** Primero, en `QuotationsSupportEventsConsumerTests` (host propio):

- `ReassigningTheEstimationTaskHandsTheScopeToTheNewAssignee` (**CA-3**): cotización con tarea de estimación de Tomás (por `POST …/tasks`);
  `PUT /support/tickets/{taskId}/assignee` a Camila (con `If-Match`) → drenar `QuotationsSupportEventsProcessor` → el detalle trae
  `estimatorMemberId` Camila; Camila (sólo `projects.read`) `PUT /scope` → 200; Tomás `PUT /scope` → 403 `authorization.denied`; auditoría
  de sistema `quotation.project.estimator_reassigned`. Evidencias: `projects_quotation_scope_by_new_estimation_assignee.json` y
  `projects_quotation_scope_former_estimator_forbidden.json`.
- `TakingTheTaskAlsoMovesTheEstimator`: Camila `POST /support/tickets/{taskId}/take` → tras drenar, Camila es la estimadora.
- `TheConsumerRereadsTheCurrentAssignee`: dos reasignaciones (Camila, luego Tomás) y los mensajes drenados en orden inverso → el estimador
  es Tomás.
- `MessagesThatAreNotATaskReassignmentChangeNothing`: `reason: "Resolved"`, `isInternal: false`, una tarea que no es de estimación →
  procesados sin efecto, versión igual.
- `AnEventOfATenantBeingDeletedIsProcessedWithoutEffect`: eliminación pedida → el estimador no cambia; procesado.
- `ProjectQuotationTaskEventsParityTests.QuotationsConsumesTheReleaseSupportPublishes`: `QuotationsSubscribedEvents.SupportAssigneeReleased
  == SupportIntegrationEventNames.AssigneeReleased == "support.ticket.assignee-released.v1"` y `SupportReassignedReason ==
  SupportAssigneeReleaseReasons.Reassigned`.
- `MultiReplicaInventoryTests` en rojo hasta clasificar `QuotationsSupportEventsWorker`.

Cambio: `QuotationsSubscribedEvents`, `ProjectEstimationTaskReassignedApplier`, `QuotationsSupportEventsProcessor`, `SupportEventPayloads`,
`QuotationsSupportEventsWorker`, registro, `MultiReplicaInventory`.

**Tarea 3.2: CA-2 contado entero en la cotización.** Primero: `ProjectQuotationTasksApiTests.TheEstimationTaskStateFollowsTheQuotation`
(**CA-2**, lectura): con la tarea movida por `PUT /support/tickets/{taskId}/status` a `Open`, `Resolved` y `Closed`, `GET …/tasks` trae
`InProgress`, `Done` con `doneAt` y `Done`. Evidencia: `projects_quotation_tasks_estimation_done.json`. (El movimiento automático lo
cubren 2.6, productor, y 1.4, consumidor; ningún proyecto de pruebas ve los internos de los dos módulos a la vez.)

Cambio: ninguno si las tareas anteriores están completas.

**Tarea 3.3: documentación.** Sin prueba nueva (documentación): `README.md` gana «Cotización de proyecto (tareas)» (rutas, permisos,
estados y su traducción, tarea de estimación, eventos y consumidores, migraciones aditivas) y `origin` en las tareas internas de Soporte;
`.claude/rules/soporte-tickets.md` y `.claude/rules/quotations-pos-catalog.md` ganan las reglas de §5 con las pruebas que las amarran
(`SupportProjectQuotationEventsConsumerTests`, `SupportOriginTaskTransitionsTests`, `QuotationsSupportEventsConsumerTests`). Commit
`docs(projects):`.

Al cerrar el bloque: unitarias de Quotations, Support y Bootstrapper, `ArchitectureTests`, las clases nuevas de integración del bloque,
`TenantDeletionCoverageTests` (Tenancy, filtrada) y la revisión final de los dos `Up`.

Cobertura: CA-1 → 1.2, 1.3, 2.4; CA-2 → 1.1, 1.4, 2.1, 2.6, 3.2; CA-3 → 2.5, 3.1; CA-4 → 2.4; CA-5 → 2.4; CA-6 → 1.5 (y su gemela de
Quotations en 3.1). Contrato sin criterio propio: errores 422 y 403 → 2.4, 2.5; `origin` en Soporte y `POST /support/tasks` sin origen →
1.2.

Evidencia esperada (14; cada una la deja la prueba nombrada en su tarea; las pruebas de consumidor no dejan archivo porque no son un
intercambio HTTP):
`support_task_detail_with_origin.json`, `support_task_inbox_with_origin.json`, `support_task_created_without_origin.json`,
`projects_quotation_task_created.json`, `projects_quotation_tasks_list.json`, `projects_quotation_task_retry_same_task.json`,
`projects_quotation_task_assignee_invalid.json`, `projects_quotation_detail_tasks_unavailable.json`,
`projects_quotation_tasks_unavailable.json`, `projects_quotation_estimation_task_created.json`,
`projects_quotation_header_estimator_locked.json`, `projects_quotation_scope_by_new_estimation_assignee.json`,
`projects_quotation_scope_former_estimator_forbidden.json`, `projects_quotation_tasks_estimation_done.json`.

## 7. Atajos prohibidos

- Escribir o leer `support.tickets` con SQL crudo desde Quotations o Bootstrapper, o crear la tarea sin pasar por el motor (radicado,
  auditoría, `task-assigned`, aviso en tiempo real).
- Copiar el cuerpo de `CreateTaskHandler` en vez de extraer `SupportTaskFiling`, o la regla de liberación de `ChangeTicketStatusHandler` en
  vez de extraer `SupportTicketReleases`.
- Aceptar `origin` en `POST /support/tasks`, o permitir cambiar el origen de una tarea.
- Referenciar `Modules.Support.*` desde `Modules.Quotations.*` (o al revés): todo cruza por `IProjectQuotationTasks` con adaptador en
  Bootstrapper y por eventos.
- Mover el estado de la tarea desde el handler de la cotización en el mismo request, o la reasignación desde el handler de Soporte.
- Confiar en el payload de `assignee-released` para el nuevo estimador en vez de releer Soporte.
- Un consumidor sin la guarda de `ITenantDeletionState` (o con caché), o usar `CompanyReferenceLock` como guarda de CA-6.
- Copiar el reclamo del inbox o un `ClaimedOutboxConsumer` propio en vez del de BuildingBlocks; un worker nuevo sin su entrada en
  `MultiReplicaInventory`.
- Ofrecer o aceptar un responsable sin revisar a la vez «puede recibir tareas» y `projects.read` en la base (no en los claims de quien
  llama).
- Devolver un código de Soporte (`support.ticket.*`) desde las rutas de la cotización: Quotations valida antes y traduce.
- Hacer opcional `clientRequestId`, o deduplicar por título o responsable en vez de por la clave.
- Subir la versión de la cotización por una tarea que no es de estimación.
- Armar un 422 a mano en un handler o un endpoint; capturar `PostgresException` en Application.
- Un `Up` con `UPDATE`, `DELETE`, `DROP` o conversión de columnas.
- Pruebas que sólo miran el status HTTP sin afirmar la tarea, el origen, el evento, la auditoría o el estimador; dobles de clases propias
  en las de integración (Soporte, roles y membresías se siembran de verdad); en las unitarias sólo se doblan los puertos del módulo.
- Pruebas tautológicas de la traducción de estados o de las transiciones: el esperado se escribe a mano, no se calcula con el mismo
  `switch`.
- Evidencia tomada a mano.
- Datos reales en un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- La partición de los archivos de Application (un caso de uso por archivo es la guía) sin cambiar los nombres públicos.
- Los textos de los mensajes de validación y de las excepciones, en español y tuteando, sin repetir el valor enviado.
- Si `Origin` se mapea como tipo complejo u owned de EF, siempre en las tres columnas nombradas y con el `CHECK`.
- Cómo `ProjectQuotationTasks` arma el filtro por `projects.read` (una consulta de membresías y `IRolePermissionChecker` por rol, como
  `SupportMemberDirectory`), sin caché.
- El texto del mensaje del candado del estimador, siempre que salga como `422 validation.failed` en `estimatorMemberId`.
- Cómo siembran las pruebas el mensaje del outbox (SQL o el `DbContext`), siempre con el payload del contrato escrito a mano.
- Si las pruebas de Soporte sacan el worker nuevo del host compartido o usan host propio.
- Notas para el cierre (comentario de la tarjeta y handoff al frontend 492): las decisiones D-1 a D-16 con su motivo; las siete
  desviaciones del contrato; el glosario del cierre registra «Tarea de estimación (`EstimationTaskId`)»; las claves de `errors` en
  camelCase (`assigneeMemberId`, `clientRequestId`, `isEstimation`, `dueOn`, `estimatorMemberId`); los dos `Up` sólo agregan (se informa al
  owner antes del merge); orden de despliegue: backend antes que frontend.
