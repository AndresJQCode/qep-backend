# Cotización de proyecto: alcance, horas, comentarios y etapas (rebanada 2)

Tarjeta: Trello 489 (<https://trello.com/c/a9wkiyKw>), «[backend] Cotización de proyecto: alcance, horas, comentarios y etapas».
Rebanada 2 de 6 de la necesidad <https://trello.com/c/UvP1xZpE>. Rama: `feature/projects-quotation` (desde `develop` `c1a558717`,
con la rebanada 1 ya mergeada). Habilita la tarjeta [frontend] 490 (<https://trello.com/c/aqsp3un1>). El spec y el plan previos de la
necesidad (rama `feature/proyectos-cotizacion`, `5a1480796`) no existen en este equipo: este spec sale de la tarjeta, del prototipo y del
código de `develop`. Migraciones: **una, aditiva** en Quotations (`AddProjectQuotationPlan`: cuatro columnas nulas en
`quotations.quotations`, un `CHECK` sobre una de ellas y dos tablas nuevas), sin corte. `QuotationStatus.Approved` no necesita migración
(`status` se guarda como texto y no tiene `CHECK`).

## 1. Qué y por qué

Pedido literal de la tarjeta:

> El líder crea la cotización de proyecto directamente, sin ticket, y el estimador arma fases, ítems y horas sin ver precios.

Contrato de la tarjeta (prefijo `/api/v1/tenants/{tenantId}/projects`, todo propuesto; las escrituras llevan `If-Match`):

- `POST /quotations` `{ clientId, name, clientRequest, leadMemberId, estimatorMemberId, promisedOn }` · `PUT /quotations/{id}` con lo
  mismo, sin cliente: `projects.manage`.
- `GET /quotations?search=&stage=&status=&leadMemberId=&page=&pageSize=` · `GET /quotations/{id}` · `GET /quotations/{id}/history`:
  `projects.read`.
- `PUT /quotations/{id}/scope` `{ phases[{ id, name, optional, items[] }], items[], assumptions, exclusions }`; ítem `{ id, text, detail,
  estimates[{ roleId, hours }] }`. `POST /quotations/{id}/submit-scope`. Los dos: `projects.manage`, o el estimador con `projects.read`.
- `POST /quotations/{id}/return-to-estimation` `{ note }` · `POST /quotations/{id}/void`: `projects.manage`.
- `GET`, `POST /quotations/{id}/comments` `{ text, fileIds[] }` · `POST …/comments/attachments` · `POST
  …/comments/attachments/{fileId}/complete` · `GET …/comments/attachments/{fileId}/download`: `projects.read`.
- Detalle: cabecera, `stage` (`Estimating`, `Pricing`, `Ready`), `status`, `scope`, `pricing` (`null` sin `projects.manage`, en detalle y
  lista), `progress { phases, items, hours, hoursByRole, itemsWithoutEstimate }`, `missing[]`, `allowedActions[]`, `tasksAvailable`,
  `version`.
- Errores 422: `quotation.project.scope_incomplete`, `quotation.project.stage_invalid`, `quotation.project.role_invalid`,
  `quotation.project.member_invalid`, `quotation.project.comment_file_invalid`, `quotation.project.plan_required`, `validation.failed`;
  412 con versión vieja.
- **Cambia:** las rutas de noviembre (`/quotations/{id}`, historial, PDF y sus escrituras) responden `quotation.project.plan_required`
  ante una cotización con plan, y su lista, el histórico por cliente y el Excel no las traen.
- **Cambia:** `QuotationStatus` gana `Approved` y el informe de cotizaciones su parte, en cero. En esta rebanada nadie lo escribe.
- No cambian las cotizaciones de proyecto de noviembre: siguen con su precio con IVA y su paso a pedido.

Criterios de aceptación (copiados de la tarjeta):

- **CA-1.** El estimador edita el alcance con sólo `projects.read`; otro lector recibe 403.
- **CA-2.** Con sólo `projects.read` ninguna ruta devuelve tarifa, sugerido, precio ni total, tampoco las de noviembre.
- **CA-3.** `PUT /scope` conserva precios, valores y tipos de servicio por id e ignora los que traiga el cuerpo.
- **CA-4.** «Pasar a precio» dice qué falta (`missing[]`) y avisa una vez al líder dentro de la app.
- **CA-5.** Un archivo de otra cotización no se puede adjuntar ni descargar.
- **CA-6.** Una cotización de noviembre se sigue editando y convirtiendo.
- **CA-7.** Una `Approved` sembrada por SQL se lee, se lista y sale en el informe y en el embudo sin error.

Fuera de esta rebanada (de la tarjeta): tareas (3), precio, vista del cliente y PDF (4), aprobar (5), correo (6). Orden de despliegue:
tiene que estar en producción antes que la rebanada 5, porque un pod sin esta versión falla al leer `Approved`. Decisiones pendientes del
owner según la tarjeta: ninguna.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesas «1 · Nueva cotización de proyecto (líder)» y «3 · Cotización: alcance y horas (técnico)».
Necesidad: https://trello.com/c/UvP1xZpE
Evidencia: API

## 2. Diseño

### Términos

Términos vigentes de la tarjeta (mandan; `docs/glosario.md` todavía no los tiene y los suma el commit `docs:` del cierre en `develop`):

- **Cotización de proyecto** (`Quotation` con `ProjectPlan`): propuesta por fases e ítems estimada en horas. _Evitar:_ ticket de
  cotización. — nuevo
- **Alcance** (`ProjectScope`): fases, ítems, supuestos y exclusiones de una cotización de proyecto. — nuevo (en el código se llama
  `ProjectPlanScope`; ver «Decidida sin bloquear» D-2)
- **Fase** (`ProjectPlanPhase`): etapa del alcance. — nuevo
- **Ítem** (`ProjectPlanItem`): trabajo concreto de una fase. — nuevo
- **Fase opcional** (`Optional`): la que el cliente puede aceptar o no; no suma al total. — nuevo
- **Líder** (`Lead`): responde por la cotización y le pone precio. — nuevo
- **Estimador** (`Estimator`): arma el alcance y las horas, sin ver precios. — nuevo

Términos del glosario que se usan: **Rol** (`ProjectRole`), **Tarifa** (`HourlyRate`), **Tipo de servicio** (`ServiceType`), **Plantilla
de alcance** (`ScopeTemplate`), **Empresa** (`Tenant`), **Eliminación de empresa** (`TenantDeletion`).

| Término | Nombre en código | Capa / módulo | Patrón |
| --- | --- | --- | --- |
| Cotización de proyecto | `Quotation` con `Kind = Project`, `ProjectScope = null` y `ProjectPlan` (`jsonb` `project_plan`) | Quotations.Domain + Infrastructure | Foto `jsonb` con espejos en columnas, como `ProjectScope` + `project_pricing_mode` (spec 2026-11-26 §5) |
| Alcance | `ProjectPlanScope` (fases, ítems sueltos, `Assumptions`, `Exclusions`) | Quotations.Domain | Record con listas e igualdad propia, como `ProjectScope`/`ProjectPhase` |
| Fase / Fase opcional | `ProjectPlanPhase` (`Optional`) | Quotations.Domain | Igual |
| Ítem | `ProjectPlanItem` con `ProjectPlanEstimate(RoleId, Hours)` | Quotations.Domain | Igual |
| Etapa | `ProjectQuotationStage { Estimating, Pricing, Ready }`, espejo `project_stage` | Quotations.Domain | Enum por nombre con `CHECK`, como `project_pricing_mode` |
| Líder | `Quotation.AdvisorId` de una cotización con plan, expuesto como `leadMemberId` | Quotations.Domain | Referencia blanda a una membresía (§1.4 del modelo de datos) |
| Estimador | `ProjectPlan.EstimatorMemberId`, espejo `project_estimator_id` | Quotations.Domain | Igual |
| Rol y tarifa (de la configuración) | `IProjectRoleDirectory` → `ProjectRoleDirectory` (Bootstrapper, sobre `IProjectRoleRepository` de Projects) | Quotations.Application / Bootstrapper | Puerto del módulo con adaptador en el composition root, como `IQuotationAdvisorLookup` |
| Membresía activa (líder, estimador) | `IQuotationActiveMembers` → `PipelineActiveMembers` (Bootstrapper) | Quotations.Application / Bootstrapper | Un adaptador para dos puertos, como `MessagingMemberNames` sirve a `IPipelineMemberNames` |
| Comentario y adjuntos | `ProjectQuotationComment` + `ProjectQuotationCommentFile` (tablas `project_quotation_comments`, `project_quotation_comment_files`) | Quotations.Domain + Infrastructure | Notas internas de Soporte (`SupportTicketNote`, `ticket_note_files`) |
| Archivo del comentario | `FileOwnerType.ProjectQuotation` (dueño de sistema) e `IProjectCommentAttachmentStorage` → `ProjectCommentAttachmentStorage` (Bootstrapper) | Storage.Domain / Quotations.Application / Bootstrapper | `FileOwnerType.LeaveAttachment` + `LeaveAttachmentStore` (spec 2026-12-14) |
| Aviso al líder | evento `quotations.project-quotation.scope-submitted.v1` → `ProjectsInAppConsumer`, `InAppNotificationKind.ProjectQuotationScopeSubmitted` | Quotations.Infrastructure / Notifications.Infrastructure | `PayrollInAppConsumer` sobre `platform.outbox_messages` |
| Conteo de cotizaciones por rol | `IProjectRoleQuotationCounts` (Projects) → `ProjectRoleQuotationCounts` (Bootstrapper) → `IQuotationRepository.CountProjectPlansByRoleAsync` | Projects.Application / Bootstrapper / Quotations.Infrastructure | Puerto + adaptador; el SQL es del propio módulo sobre su propia tabla |

### Lo verificado en el código

- **La cotización vive en Quotations.** La necesidad lo decidió («la cotización sigue en `Modules.Quotations`, que ya tiene numeración,
  impuestos, PDF e historial»). `QuotationsLayerTests.ApplicationOnlyReferencesTenancyAmongTheBusinessModules` impide que
  `Modules.Quotations.Application` referencie `Modules.Projects.*`, y `ProjectsLayerTests` lo mismo al revés: todo lo que cruza va por
  puertos con adaptador en Bootstrapper.
- **Los permisos se repiten como literal.** `projects.read` y `projects.manage` son de `ProjectsPermissions` (rebanada 1), con su
  definición y su política en `ProjectsRegistration`. Quotations los nombra como `QuotationsPermissions.ProjectRead` y `ProjectManage`, con
  el mismo literal y un comentario: precedente `WholesalePermissions.PriceListManage = "catalog.price_list.manage"`. Ninguna política nueva.
- **Ya existe un `ProjectScope`.** `Modules.Quotations.Domain.ProjectScope` es el alcance-con-precio de noviembre (servicio, modo,
  precio global, fases con precio, ítems `{ id, text }`), sin horas, detalle, fase opcional, supuestos ni exclusiones. La tarjeta pide no
  tocar noviembre, así que el alcance nuevo es otro tipo (D-2).
- **`QuotationKind.Project` y su guarda.** El constructor de `Quotation` asigna `ProjectScope.Empty` cuando `kind == Project`;
  `ProjectModuleGuard.EnsureAsync` devuelve `403 tenancy.module_not_enabled` para todo documento `Project` con el módulo apagado. Lo usan
  quince handlers por id (`GetQuotation`, `ListQuotationHistory`, `SaveQuotation`, `PreviewQuotation`, `ChangeQuotationClient`,
  `AddQuotationItem`, `BatchUpdateQuotationItems`, `UpdateQuotationItem`, `RemoveQuotationItem`, `SendQuotation`, `MarkQuotationSent`,
  `ExportQuotationPdf`, `VoidQuotation`, `ConvertQuotationToOrder`, `PreviewQuotationConversion`), y la guarda nueva de plan va justo
  después en esos quince. `ListQuotationHistory` sólo lee el tipo (`IQuotationRepository.FindKindAsync`).
- **Lista, histórico por cliente y Excel salen de un solo filtro.** `QuotationRepository.FilteredQuery` sirve a `SearchAsync`
  (`ListQuotations`, histórico de la ficha del cliente con `kind=All`, copiloto), `ListForExportAsync` y `AnyForExportAsync`
  (`QuotationsExportProcessor`). Excluir las cotizaciones con plan ahí cubre los tres.
- **El estado se guarda como texto sin `CHECK`.** `QuotationStatus` dice en su comentario que agregar un valor no necesita migración;
  `CK_quotations_*` no incluye `status`. Lo que se rompe con un valor nuevo: `ExportStatusLabels.For(QuotationStatus)` tira en la rama por
  defecto (lo amarra `ExportStatusLabelsTests`), y el informe (`QuotationsReportSource.SummarizeByStatusAsync` recorre
  `Enum.GetValues<QuotationStatus>()`, así que la parte `Approved` aparece sola, en cero) tiene `QuotationStatusFilter` con cinco valores y
  un comentario que dice «No hay "Approved"». `QuotationsReportSummaryApiTests` afirma hoy `ByStatus.Count == 5` y `DoesNotContain
  "Approved"`, y `QuotationsReportSummaryHandlerTests` recorre los cinco: el cambio de la tarjeta los corrige.
- **El embudo no lee el estado de la cotización.** Pipeline conoce las cotizaciones sólo por sus eventos (`DealQuotationStatus { Sent,
  Converted }`, `QuotationEvents`); `PipelineBoardQueries` lee sólo `pipeline.*` y ningún adaptador de Bootstrapper de Pipeline consulta
  `quotations.quotations`. Una `Approved` no puede romperlo; la prueba de CA-7 lo deja amarrado con el tablero real.
- **Cómo nace un borrador sin cuerpo.** `QuotationDraftBuilder.BuildAsync` con `IsOnlyTheClient` crea con `QuotationParties.Empty`, sin
  cuenta, en la moneda por defecto del tenant (`ITenantDefaultCurrency`), con las retenciones del cliente
  (`IQuotationWithholdingLookup.ForCustomerAsync`) y `MunicipalContext.None`, después de `QuotationCustomerEligibility.Ensure`. La
  numeración la da `CreateQuotationHandler` (formato, contador y cotización en una transacción).
- **Versión y `If-Match`.** `Quotation.Version` es token de concurrencia; `SaveQuotationHandler` compara `ExpectedVersion` y lanza
  `RequestConcurrencyException("concurrency.conflict")` (412); el endpoint pide `If-Match` (`428 precondition.if_match_required`) y
  responde el `ETag`. `TryParseVersion` está copiado en cuatro archivos de `Modules.Quotations.Api`.
- **422 con datos extra.** `IHasProblemExtensions` (`BuildingBlocks.Domain`) copia pares en `ProblemDetails.Extensions` sin pisar `code`,
  `traceId` ni `errors` (precedente `CustomerIdentificationTakenException`). Así viaja `missing` en `scope_incomplete`.
- **Membresía activa.** `IPipelineActiveMembers.FindActiveAsync` (adaptador `PipelineActiveMembers` sobre `IMembershipRepository`) es la
  regla «membresía `Active` del tenant» que valida `pipeline.deal.owner_not_member`.
- **Adjuntos de sistema.** `IStorageSystemUploads` (Open, Complete, FindAvailable, CreateDownloadUrl) exige el par `(ownerType, ownerId)`
  en cada operación; `LeaveAttachmentStore` lo usa con la entidad (el empleado) como dueño. Un dueño nuevo entra en `FileOwnerType`
  (por nombre, `varchar(20)`, sin migración), `SystemOwnedFiles` (la consola de Storage no lo ve) y `FileOwnerModules.ByOwnerType` (la
  prueba exige todas las claves del enum).
- **Avisos en la campanita.** `InAppOutboxConsumer` lee `platform.outbox_messages` por `EventName`; `PayrollInAppConsumer` es el último
  precedente (nombres en `PayrollLeaveRequestEvents` de Notifications.Application, `dedupeKey` semántica, `InAppNotificationKind` por
  nombre sin migración). `SupportInAppConsumer` no avisa la autoasignación. Los consumidores los drena `NotificationsDeliveryWorker`:
  ninguno está en `MultiReplicaInventory`.
- **Purga y sondas.** `QuotationsTenantDataPurger.Tables` declara cada tabla con `tenant_id` (`TenantDeletionCoverageTests`); borrar
  `quotations.quotations` cascada a sus hijas. `QuotationUserReferenceProbe` cubre cada columna con un `MemberId`.
- **Evidencia.** `tests/Shared/ApiEvidence.cs` (`ApiEvidence.WriteAsync(name, request, body, response)`) entra a todo `*.IntegrationTests`.
- **Validadores en la foto.** `ValidationErrorKeyTests` compara contra `ValidationErrorKeys.snapshot.txt`: los validadores nuevos suman
  sus líneas ahí.

### Piezas por capa

**Quotations.Domain** (`src/Modules/Quotations/Modules.Quotations.Domain/`)

- `QuotationStatus`: suma `Approved` al final, con comentario («Spec 2026-12-15 (proyectos, rebanada 2): lo escribirá la rebanada 5;
  existe antes para que un pod de esta versión pueda leerla»), y se corrige el párrafo «Historia» del resumen.
- `QuotationHistoryEventType`: suma al final `ScopeSubmitted` y `ReturnedToEstimation` (por nombre, sin migración).
- `ProjectErrors` (archivo existente): `ScopeIncomplete = "quotation.project.scope_incomplete"`, `StageInvalid =
  "quotation.project.stage_invalid"`, `RoleInvalid = "quotation.project.role_invalid"`, `MemberInvalid = "quotation.project.member_invalid"`,
  `CommentFileInvalid = "quotation.project.comment_file_invalid"`, `PlanRequired = "quotation.project.plan_required"` y
  `CommentFileNotFound = "quotation.project.comment_file_not_found"` (404, D-15).
- `ProjectPlan.cs` (nuevo):
  - `enum ProjectQuotationStage { Estimating, Pricing, Ready }`.
  - `ProjectPlanEstimate(Guid RoleId, decimal Hours)`.
  - `ProjectPlanItem(Guid Id, string Text, string? Detail, IReadOnlyList<ProjectPlanEstimate> Estimates, Guid? ServiceTypeId = null,
    decimal? Value = null)` con `Equals`/`GetHashCode` por listas (calco de `ProjectPhase`).
  - `ProjectPlanPhase(Guid Id, string Name, bool Optional, IReadOnlyList<ProjectPlanItem> Items, decimal? Price = null)`, igual.
  - `ProjectPlanScope(IReadOnlyList<ProjectPlanPhase> Phases, IReadOnlyList<ProjectPlanItem> Items, string Assumptions, string
    Exclusions)`: `static Empty`; `static Create(...)` (red del dominio: `ArgumentException` fuera de `ProjectPlanLimits`, id repetido
    entre fases e ítems, `roleId` repetido en un ítem, horas `<= 0`; textos vacíos **sí** valen, D-7); `[JsonIgnore] int ItemCount`;
    `[JsonIgnore] IReadOnlySet<Guid> RoleIds`; `ProjectPlanScope WithPricingOf(ProjectPlanScope saved)` (CA-3: cada fase toma el `Price`
    de la guardada con su id, cada ítem el `ServiceTypeId` y el `Value` del guardado con su id —esté en una fase o suelto—; lo nuevo queda
    en `null`; precedente `ProjectScope.WithPricesOf`); `ProjectPlanProgress Progress()`; `IReadOnlyList<ProjectPlanGap> Gaps()`.
  - `ProjectPlanProgress(int Phases, int Items, decimal Hours, IReadOnlyList<ProjectPlanRoleHours> HoursByRole, int ItemsWithoutEstimate)`
    y `ProjectPlanRoleHours(Guid RoleId, decimal Hours)`. Las horas incluyen las fases opcionales (la mesa 3 suma las cinco fases).
    `HoursByRole` trae sólo los roles con horas, en el orden de su primera aparición (la aplicación lo reordena por la posición del rol).
  - `enum ProjectPlanGapCode { ScopeEmpty, PhaseNameMissing, PhaseWithoutItems, ItemTextMissing, ItemWithoutEstimate }` y
    `ProjectPlanGap(ProjectPlanGapCode Code, Guid? PhaseId, int Count)`. `Gaps()` en este orden: sin ítems en todo el alcance →
    `ScopeEmpty` (y nada más); por cada fase en orden: sin nombre → `PhaseNameMissing`, sin ítems → `PhaseWithoutItems`, ítems sin texto
    → `ItemTextMissing` con `Count`, ítems sin estimación → `ItemWithoutEstimate` con `Count`; después los sueltos con `PhaseId = null`.
    Es la lista «Para pasarla a precio» de la mesa 3.
  - `ProjectPlanHeader(string Name, string ClientRequest, Guid EstimatorMemberId, DateOnly? PromisedOn)`.
  - `ProjectPlan(string Name, string ClientRequest, Guid EstimatorMemberId, DateOnly? PromisedOn, ProjectQuotationStage Stage,
    ProjectPlanScope Scope)` con igualdad por valor (el `Scope` ya la trae).
  - `ProjectPlanLimits`: `NameMaxLength = 200`, `ClientRequestMaxLength = 4000`, `Phases = 30`, `Items = 300` (fases + sueltos),
    `PhaseNameMaxLength = 200`, `ItemTextMaxLength = 2000`, `ItemDetailMaxLength = 4000`, `NotesMaxLength = 4000` (supuestos y
    exclusiones), `MaxHours = 10_000m` (dos decimales), `ReturnNoteMaxLength = 2000`, `CommentTextMaxLength = 4000`, `CommentMaxFiles = 5`.
    Los siete que comparten nombre con `ScopeTemplateLimits` (Projects) repiten su valor, porque la pantalla copia una plantilla al alcance;
    lo amarra `ProjectPlanLimitsParityTests` (Bootstrapper.UnitTests).
  - `ProjectPlanScopeIncompleteException : DomainException, IHasProblemExtensions` (código `ScopeIncomplete`, mensaje en español):
    `ProblemExtensions["missing"]` = los huecos como `ProjectPlanGapView(string Code, Guid? PhaseId, int Count)` con el nombre del enum
    (los enums viajan por nombre; calco de `CustomerIdentificationTakenException`).
- `Quotation` (archivo existente), todo con `Version++` y `UpdatedBy`/`UpdatedAt`:
  - Propiedades `ProjectPlan? ProjectPlan`, espejos `ProjectQuotationStage? ProjectStage`, `string? ProjectName`, `MemberId?
    ProjectEstimatorId` (los escribe sólo `AssignProjectPlan`, como `AssignProjectScope`) y `bool HasProjectPlan => ProjectPlan is not null`.
  - `static Quotation CreateProjectPlan(QuotationId id, Guid tenantId, string quotationNumber, Guid clientId, MemberId leadId,
    ProjectPlanHeader header, string defaultCurrency, bool customerVatSurplus, IReadOnlyList<WithholdingRate> customerWithholdings,
    MemberId createdBy, DateTimeOffset occurredAt)`: el constructor de siempre con `QuotationKind.Project`, sin vigencia, sin partes, sin
    cuenta y `MunicipalContext.None`; después `ProjectScope = null`, `ProjectPricingMode = null` y `AssignProjectPlan(new(header…,
    Estimating, ProjectPlanScope.Empty))`. Nace en `Draft`, versión 1.
  - `void UpdateProjectPlanHeader(ProjectPlanHeader header, MemberId leadId, MemberId updatedBy, DateTimeOffset occurredAt)`:
    `EnsureEditable()` (`quotation.quotation.not_editable` fuera de `Draft`/`Sent`), cambia el líder (`AdvisorId`) y la cabecera.
  - `void ReplaceProjectPlanScope(ProjectPlanScope scope, MemberId updatedBy, DateTimeOffset occurredAt)`: `EnsurePlanStage(Estimating)`;
    guarda `scope.WithPricingOf(ProjectPlan.Scope)`.
  - `void SubmitProjectScope(MemberId submittedBy, DateTimeOffset occurredAt)`: `EnsurePlanStage(Estimating)`; con `Gaps()` no vacío lanza
    `ProjectPlanScopeIncompleteException`; pasa a `Pricing`.
  - `void ReturnProjectToEstimation(MemberId returnedBy, DateTimeOffset occurredAt)`: exige `Draft` y etapa `Pricing` o `Ready`, si no
    `StageInvalid`; pasa a `Estimating`.
  - `void EnsureNoProjectPlan()`: con plan lanza `QuotationsDomainException(PlanRequired, …)`; lo llama la guarda de noviembre.
  - `EnsurePlanStage(stage)` (privado): sin plan, `PlanRequired`; fuera de `Draft` o en otra etapa, `StageInvalid`.
  - `Void` no cambia: anular una cotización con plan es el mismo `Void`.
- `ProjectQuotationComment.cs` (nuevo): `ProjectQuotationComment` (`Guid Id`, `Guid TenantId`, `QuotationId QuotationId`, `Guid
  AuthorMemberId`, `string Text`, `DateTimeOffset CreatedAt`, `IReadOnlyList<ProjectQuotationCommentFile> Files`), fábrica
  `Create(Guid tenantId, QuotationId quotationId, Guid authorMemberId, string text, IReadOnlyList<ProjectQuotationCommentFile> files,
  DateTimeOffset now)` con red de dominio (texto 1 a 4000 tras recortar, a lo sumo 5 archivos, sin repetidos); `ProjectQuotationCommentFile`
  (`Guid CommentId`, `Guid FileId`, `int Position`, `string FileName`, `string MimeType`, `long SizeBytes`). Calco de `SupportTicketNote` y
  `SupportTicketNoteFile`, sin pasar por el agregado `Quotation` (comentar no sube la versión).
- `ProjectCommentAttachmentRules` (nuevo): nombre plano de 1 a 260, PDF/JPEG/PNG/WebP por extensión y tipo, de 1 byte a 10 MB, con
  `IsValidName`, `IsAllowedType`, `IsValidSize`, `NormalizeMimeType` (mismas reglas que `SupportPublicAttachmentRules`; Quotations no ve
  Support, como `LeaveAttachmentPolicy` tampoco).

**Quotations.Application** (`src/Modules/Quotations/Modules.Quotations.Application/`)

- `QuotationsPermissions`: `ProjectRead = "projects.read"`, `ProjectManage = "projects.manage"`, con el comentario de Wholesale (la
  constante, la definición y la política son las de `ProjectsPermissions`). Lo amarra `ProjectsPermissionsParityTests`.
- Puertos (archivos nuevos):
  - `IProjectRoleDirectory.ListAsync(Guid tenantId, CancellationToken)` → `IReadOnlyList<ProjectRoleFacts>`;
    `ProjectRoleFacts(Guid Id, string Name, decimal HourlyRate, bool Archived, int Position)`.
  - `IQuotationActiveMembers.FindActiveAsync(Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken)` →
    `IReadOnlySet<Guid>`.
  - `IProjectCommentAttachmentStorage`: `OpenAsync(Guid tenantId, Guid quotationId, string name, string mimeType, long sizeBytes,
    CancellationToken)` → `ProjectCommentUpload(Guid FileId, Uri UploadUrl, IReadOnlyDictionary<string, string> Headers)`;
    `CompleteAsync(Guid tenantId, Guid quotationId, Guid fileId, CancellationToken)` → `ProjectCommentAttachmentCompletion { Available,
    Rejected, NotUploaded, NotFound }`; `FindAvailableAsync(Guid tenantId, Guid quotationId, Guid fileId, CancellationToken)` →
    `ProjectCommentFileInfo?(Guid FileId, string Name, string MimeType, long SizeBytes)`; `CreateDownloadUrlAsync(Guid tenantId, Guid
    quotationId, Guid fileId, CancellationToken)` → `Uri?`. El dueño del archivo es la cotización (D-14).
  - `IProjectQuotationCommentRepository`: `ListAsync(Guid tenantId, QuotationId quotationId, CancellationToken)` (más nuevo primero, con
    archivos), `HasFileAsync(Guid tenantId, QuotationId quotationId, Guid fileId, CancellationToken)`, `Add(ProjectQuotationComment)`.
- `IQuotationRepository` (existente):
  - `FindKindAsync` pasa a `FindHeaderAsync(Guid tenantId, QuotationId quotationId, CancellationToken)` → `QuotationHeader?(QuotationKind
    Kind, bool HasProjectPlan)`; su único llamador es el historial.
  - `SearchProjectPlansAsync(Guid tenantId, string? search, ProjectQuotationStage? stage, QuotationStatus? status, MemberId? leadId, int
    page, int pageSize, CancellationToken)` → `(IReadOnlyList<Quotation> Items, int Total)`.
  - `CountProjectPlansByRoleAsync(Guid tenantId, CancellationToken)` → `IReadOnlyDictionary<Guid, int>` (cotizaciones con plan no
    anuladas que usan cada rol en alguna estimación).
- `IQuotationLifecycleEventPublisher.PublishProjectScopeSubmitted(Quotation quotation, MemberId submittedBy, DateTimeOffset occurredAt)`.
- `ProjectQuotationEventNames.ScopeSubmitted = "quotations.project-quotation.scope-submitted.v1"` (público: lo compara la prueba de
  paridad con Notifications).
- `ProjectPlanGuard.EnsureNone(Quotation)` y `EnsureNone(QuotationHeader)`: `plan_required` para las rutas de noviembre.
- `ProjectQuotationAccess` (interno): `EnsureReaderAsync(IExecutionContext, ITenantModules, Guid tenantId, CancellationToken)` (tenant y
  `projects.read` con `QuotationsAuthorization.EnsureAuthorized`, después `TenantModuleGuard.EnsureEnabledAsync(…, TenantModuleKeys.Projects,
  …)`), `EnsureManagerAsync(...)` (lo mismo con `projects.manage`), `EnsureScopeEditorAsync(IExecutionContext, IMembershipDirectory,
  Quotation, CancellationToken)` → `MemberId` (con `projects.manage` pasa; con sólo `projects.read` pasa si su membresía es el estimador;
  si no, `RequestForbiddenException("authorization.denied")`), `CanSeePricing(IExecutionContext)` = `HasPermission(ProjectManage)`.
- `ProjectQuotationLoader.LoadAsync(IQuotationRepository, Guid tenantId, Guid quotationId, CancellationToken)`: inexistente o sin plan →
  `QuotationNotFound.For` (404, D-15).
- `ProjectQuotationActions.For(Quotation quotation, bool canManage, bool isEstimator)` → `IReadOnlyList<string>` con los nombres de
  `enum ProjectQuotationAction { Update, EditScope, SubmitScope, ReturnToEstimation, Void, Comment }`: `Update` y `Void` con
  `canManage` y `Draft`; `EditScope` y `SubmitScope` con (`canManage` o `isEstimator`), `Draft` y `Estimating` (se ofrece aunque falte algo:
  `missing[]` dice qué); `ReturnToEstimation` con `canManage`, `Draft` y `Pricing` o `Ready`; `Comment` siempre.
- `ProjectQuotationDtos.cs` (nuevo, nota BFF en cada DTO):
  - `CreateProjectQuotationRequest(Guid? ClientId, string? Name, string? ClientRequest, Guid? LeadMemberId, Guid? EstimatorMemberId,
    DateOnly? PromisedOn)` y `UpdateProjectQuotationRequest` igual sin `ClientId`.
  - `SaveProjectScopeRequest(IReadOnlyList<ProjectPlanPhaseRequest?>? Phases, IReadOnlyList<ProjectPlanItemRequest?>? Items, string?
    Assumptions, string? Exclusions)`, `ProjectPlanPhaseRequest(Guid? Id, string? Name, bool? Optional, IReadOnlyList<ProjectPlanItemRequest?>?
    Items)`, `ProjectPlanItemRequest(Guid? Id, string? Text, string? Detail, IReadOnlyList<ProjectPlanEstimateRequest?>? Estimates)`,
    `ProjectPlanEstimateRequest(Guid? RoleId, decimal? Hours)`. Sin campos de precio: lo que el cuerpo traiga de más lo descarta el
    deserializador (CA-3).
  - `ReturnToEstimationRequest(string? Note)`, `AddProjectCommentRequest(string? Text, IReadOnlyList<Guid>? FileIds)`,
    `ProjectCommentAttachmentRequest(string? Name, string? MimeType, long? SizeBytes)`.
  - `ProjectQuotationDto(Guid Id, string QuotationNumber, string Name, Guid ClientId, string? ClientName, string ClientRequest, Guid
    LeadMemberId, string? LeadName, Guid EstimatorMemberId, string? EstimatorName, DateOnly? PromisedOn, string Stage, string Status,
    ProjectPlanScopeDto Scope, ProjectPlanPricingDto? Pricing, ProjectPlanProgressDto Progress, IReadOnlyList<ProjectPlanGapDto> Missing,
    IReadOnlyList<string> AllowedActions, bool TasksAvailable, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, long Version)`.
  - `ProjectPlanScopeDto(Phases, Items, string Assumptions, string Exclusions)`, `ProjectPlanPhaseDto(Guid Id, string Name, bool Optional,
    Items)`, `ProjectPlanItemDto(Guid Id, string Text, string? Detail, IReadOnlyList<ProjectPlanEstimateDto> Estimates)`,
    `ProjectPlanEstimateDto(Guid RoleId, decimal Hours)`: listas siempre presentes, ningún dinero.
  - `ProjectPlanProgressDto(int Phases, int Items, decimal Hours, IReadOnlyList<ProjectPlanRoleHoursDto> HoursByRole, int
    ItemsWithoutEstimate)`, `ProjectPlanRoleHoursDto(Guid RoleId, string RoleName, decimal Hours)` en el orden de los roles.
  - `ProjectPlanGapDto(string Code, Guid? PhaseId, int Count)`.
  - `ProjectPlanPricingDto(IReadOnlyList<ProjectRoleRateDto> Rates, decimal SuggestedTotal, IReadOnlyList<ProjectPhasePricingDto> Phases,
    IReadOnlyList<ProjectItemPricingDto> Items)`, `ProjectRoleRateDto(Guid RoleId, string RoleName, decimal HourlyRate, decimal Hours,
    decimal Suggested)`, `ProjectPhasePricingDto(Guid PhaseId, bool Optional, decimal Hours, decimal Suggested, decimal? Price)`,
    `ProjectItemPricingDto(Guid ItemId, Guid? ServiceTypeId, decimal? Value)` (D-6). `null` sin `projects.manage`.
  - `ProjectQuotationListItemDto(Guid Id, string QuotationNumber, string Name, Guid ClientId, string? ClientName, Guid LeadMemberId, string?
    LeadName, string Stage, string Status, DateOnly? PromisedOn, DateTimeOffset CreatedAt, ProjectPlanProgressDto Progress,
    ProjectQuotationListPricingDto? Pricing, long Version)`, `ProjectQuotationListPricingDto(decimal SuggestedTotal)` y
    `ProjectQuotationPage(Items, int Total, int Page, int PageSize)`.
  - `ProjectQuotationCommentDto(Guid Id, Guid AuthorMemberId, string? AuthorName, string Text, DateTimeOffset CreatedAt,
    IReadOnlyList<ProjectQuotationCommentFileDto> Files)`, `ProjectQuotationCommentFileDto(Guid FileId, string Name, string MimeType, long
    SizeBytes)`, `ProjectCommentAttachmentSessionDto(Guid FileId, string UploadUrl, IReadOnlyDictionary<string, string> Headers)`,
    `ProjectCommentAttachmentStatusDto(string Status)` (`available` o `rejected`, como Soporte), `ProjectCommentDownloadDto(string Url)`.
- `ProjectQuotationComposer` (scoped): arma el detalle y las filas de una página en lote (una llamada a cada puerto: `IQuotationCustomerLookup.FindNamesAsync`,
  `IQuotationAdvisorLookup.FindAsync` con líder y estimador, `IProjectRoleDirectory.ListAsync`, `ITenantModules.FindAsync` para
  `TasksAvailable` = módulo `support` prendido, o `true` con el tenant del stub como `ProjectModuleGuard.IsEnabledAsync`). El sugerido de
  cada rol es `Hours × HourlyRate` del catálogo, redondeado a 2 decimales con `MidpointRounding.AwayFromZero`; el de la fase y el total son la
  suma de los redondeados (D-19).
- Validadores (FluentValidation, mensajes en español tuteando):
  - `ProjectQuotationWriteValidator<T>` para crear (con `ClientId` no vacío) y editar: `Name` 1 a 200 tras recortar, `ClientRequest` 1 a
    4000 tras recortar, `LeadMemberId` y `EstimatorMemberId` no nulos ni vacíos.
  - `ProjectPlanScopeValidator`: `Phases` e `Items` no nulos; ≤ 30 fases (`Phases`); ≤ 300 ítems en total (`Items`); fase no nula, `Id`
    no vacío, `Name` ≤ 200 (vacío vale), `Optional` no nulo, `Items` no nulo; ítem no nulo, `Id` no vacío, `Text` ≤ 2000 (vacío vale),
    `Detail` ≤ 4000, `Estimates` no nulo; estimación con `RoleId` no vacío y sin repetir en el ítem, `Hours` > 0, ≤ 10000 y dos decimales;
    ids únicos entre todas las fases e ítems (en el id repetido); `Assumptions` y `Exclusions` ≤ 4000. Claves por ruta CLR
    (`Phases[0].Items[1].Estimates[0].Hours`, `Items[0].Text`), que el cable baja a camelCase.
  - `ReturnToEstimationValidator` (`Note` ≤ 2000), `AddProjectCommentValidator` (`Text` 1 a 4000 tras recortar, `FileIds` ≤ 5 y sin
    repetidos), `OpenProjectCommentAttachmentValidator` (nombre, tipo y tamaño de `ProjectCommentAttachmentRules`, cada uno en su campo).
- `ProjectPlanRoles.EnsureKnownAsync(IProjectRoleDirectory, Guid tenantId, ProjectPlanScope scope, ProjectPlanScope? saved,
  CancellationToken)`: cada `roleId` existe en el tenant y no está archivado, salvo que ya estuviera en el alcance guardado (D-9); si no,
  `QuotationsDomainException(RoleInvalid, …, errors)` con la ruta de cada estimación inválida.
- `ProjectPlanMembers.EnsureActiveAsync(IQuotationActiveMembers, Guid tenantId, Guid leadId, Guid estimatorId, CancellationToken)`:
  `QuotationsDomainException(MemberInvalid, …, errors)` con `LeadMemberId` y/o `EstimatorMemberId`.
- Casos de uso (un archivo cada uno, comando o consulta + handler):
  - `CreateProjectQuotationCommand(TenantId, Request)`: manager → validador → miembros → cliente (`QuotationCustomerEligibility.Ensure`) →
    número en transacción (como `CreateQuotationHandler`) → `Quotation.CreateProjectPlan` (líder = `leadMemberId`) → historial `Created`
    (`QuotationChangeSummary.Created`) → auditoría `quotation.project.created` → guardar → 201.
  - `GetProjectQuotationQuery`, `ListProjectQuotationsQuery(TenantId, Search, Stage, Status, LeadMemberId, Page, PageSize)` (lector; `Stage` y
    `Status` por nombre sin distinguir mayúsculas, otro valor `ValidationException` en `stage`/`status`, como `QuotationListing.ParseKind`;
    paginado con `QuotationPaging`; orden por creación descendente).
  - `UpdateProjectQuotationCommand(TenantId, Id, ExpectedVersion, Request)`: manager → validador → carga → versión (412) → miembros →
    `UpdateProjectPlanHeader` → historial `Edited` con el resumen de la cabecera → auditoría `quotation.project.updated`.
  - `SaveProjectScopeCommand(TenantId, Id, ExpectedVersion, Request)`: lector → validador → carga → `EnsureScopeEditorAsync` → versión →
    roles → `ReplaceProjectPlanScope` → auditoría `quotation.project.scope_saved` (sin fila de historial, D-12).
  - `SubmitProjectScopeCommand(TenantId, Id, ExpectedVersion)`: lector → carga → `EnsureScopeEditorAsync` → versión →
    `SubmitProjectScope` → historial `ScopeSubmitted` → evento `PublishProjectScopeSubmitted` → auditoría `quotation.project.scope_submitted`.
  - `ReturnProjectToEstimationCommand(TenantId, Id, ExpectedVersion, Note)`: manager → validador → carga → versión →
    `ReturnProjectToEstimation` → historial `ReturnedToEstimation` con la nota → auditoría `quotation.project.returned_to_estimation`.
  - `VoidProjectQuotationCommand(TenantId, Id, ExpectedVersion)`: manager → carga → versión → `Void` → historial `Voided` → auditoría
    `OriginQuotationVoiding.AuditAction`.
  - `ListProjectQuotationHistoryQuery`: lector → carga → la lectura compartida `QuotationHistoryReader.ReadAsync(IQuotationRepository,
    IQuotationAdvisorLookup, Guid tenantId, QuotationId, CancellationToken)`, que se extrae de `ListQuotationHistoryHandler` (que pasa a
    usarla).
  - `ListProjectCommentsQuery`, `AddProjectCommentCommand`, `OpenProjectCommentAttachmentCommand`, `CompleteProjectCommentAttachmentCommand`,
    `GetProjectCommentFileDownloadQuery` (lector siempre; ver bloque 3).
  - Todos escriben con `IQuotationsUnitOfWork` y devuelven el detalle compuesto (`ProjectQuotationDto`) salvo comentarios.
- `ListProjectRolesHandler` de Projects no se toca aquí; ver Projects.

**Quotations.Infrastructure**

- `QuotationsDbContext.ConfigureQuotation`: `project_plan` `jsonb` con conversor y comparador por JSON (opciones Web +
  `JsonStringEnumConverter`, calco de `ConfigureProject`), `project_stage` texto con conversión a string y `CHECK`
  `CK_quotations_project_stage` (`project_stage IN ('Estimating','Pricing','Ready')`), `project_name` (200), `project_estimator_id`
  (`MemberId` nulo). Todas nulas, sin default.
- Comentarios: `project_quotation_comments` (`id` PK `PK_project_quotation_comments`, `tenant_id`, `quotation_id` FK a `quotations` con
  cascada, `author_member_id`, `text` (4000), `created_at`; índice `IX_project_quotation_comments_tenant_quotation_created (tenant_id,
  quotation_id, created_at desc, id desc)` e `IX_project_quotation_comments_author`) y `project_quotation_comment_files` (PK `(comment_id,
  file_id)`, FK al comentario con cascada, `position`, `file_name` (260), `mime_type` (150), `size_bytes`; únicos
  `IX_project_quotation_comment_files_file (file_id)`; `CHECK` de tamaño y posición). Calco de `ConfigureTicketNote`.
- `QuotationRepository`: `FilteredQuery` suma `.Where(quotation => quotation.ProjectStage == null)` (lista, histórico por cliente y Excel
  dejan de traer cotizaciones con plan); `FindHeaderAsync`; `SearchProjectPlansAsync` (sin rastreo, `ProjectStage != null`, búsqueda
  `ILIKE` escapada con `LikePattern` sobre `quotation_number` y `project_name`, filtros por espejo, `advisor_id` y `status`);
  `CountProjectPlansByRoleAsync` (SQL sobre su propia tabla: los `roleId` de `$.scope.phases[*].items[*].estimates[*]` y
  `$.scope.items[*].estimates[*]` con `jsonb_path_query`, `count(DISTINCT q.id)` por rol, `tenant_id` filtrado y `status <> 'Voided'`).
- `ProjectQuotationCommentRepository` (nuevo).
- `QuotationsUnitOfWork`: `23505` en `IX_project_quotation_comment_files_file` → `QuotationsDomainException(CommentFileInvalid, …,
  errors["FileIds"])` (un archivo en dos comentarios a la vez), por nombre de índice.
- `QuotationLifecycleEventPublisher.PublishProjectScopeSubmitted`: payload camelCase `{ tenantId, quotationId, quotationNumber, name,
  leadMemberId, submittedByMemberId, version, occurredAt }`, correlación el id de la cotización.
- `QuotationsTenantDataPurger.Tables` suma `project_quotation_comments` (la cascada desde `quotations` ya los borra).
- `QuotationUserReferenceProbe` suma `quotations.project_estimator_id` y `project_quotation_comments.author_member_id`.
- Migración `AddProjectQuotationPlan` (`dotnet ef migrations add AddProjectQuotationPlan --project
  src/Modules/Quotations/Modules.Quotations.Infrastructure --context QuotationsDbContext -o Persistence/Migrations`). **`Up` = cuatro
  `AddColumn` nulas, un `AddCheckConstraint`, dos `CreateTable` e índices.** Nada de `UPDATE`, `DELETE`, `DROP` ni conversión de columnas.
  `Down` = los dos `DropTable`, el `DropCheckConstraint` y los cuatro `DropColumn` (sólo corre en un rollback manual). Antes del merge se le
  informa al owner que el `Up` sólo agrega.

**Quotations.Api**

- `ProjectQuotationEndpoints.MapProjectQuotationEndpoints` (nuevo): grupo `/api/v1/tenants/{tenantId:guid}/projects/quotations`,
  `WithTags("Projects")`. Con `RequireAuthorization(QuotationsPermissions.ProjectRead)`: `GET /`, `GET /{quotationId:guid}`, `GET
  /{quotationId:guid}/history`, `PUT /{quotationId:guid}/scope`, `POST /{quotationId:guid}/submit-scope` (la regla del estimador la
  revisa el handler), `GET` y `POST /{quotationId:guid}/comments` (201), `POST …/comments/attachments` (201), `POST
  …/comments/attachments/{fileId:guid}/complete`, `GET …/comments/attachments/{fileId:guid}/download`. Con `ProjectManage`: `POST /` (201),
  `PUT /{quotationId:guid}`, `POST /{quotationId:guid}/return-to-estimation`, `POST /{quotationId:guid}/void`. `If-Match` (428 sin él) en
  `PUT /{id}`, `PUT /scope`, `submit-scope`, `return-to-estimation` y `void`; `ETag` en toda respuesta que trae el detalle.
  `Produces`/`ProducesProblem` como `QuotationEndpoints`.
- `QuotationsIfMatch.TryParse(string? etag, out long version)` (nuevo, interno): la lectura de `If-Match` que hoy está copiada en
  `QuotationEndpoints`; el archivo nuevo la usa en vez de sumar una quinta copia, y `QuotationEndpoints` pasa a usarla.

**Storage.Domain / Storage.Application**

- `FileOwnerType.ProjectQuotation = 22` con comentario (dueño de sistema, `OwnerId` = id de la cotización, por nombre en `varchar(20)`: 16
  caracteres, sin migración); en `SystemOwnedFiles.OwnerTypes` y en `FileOwnerModules.ByOwnerType` con `TenantModuleKeys.Projects`.

**Notifications**

- `InAppNotificationKind.ProjectQuotationScopeSubmitted` al final (por nombre, sin migración).
- `ProjectQuotationEvents.ScopeSubmitted` (Notifications.Application, calco de `PayrollLeaveRequestEvents`).
- `ProjectsInAppConsumer` (Notifications.Infrastructure/InApp, `Consumer = "notifications.in-app.projects"`): una entrada para
  `leadMemberId`, `resourceId` = la cotización, `data` `{ quotationId, quotationNumber, name, submittedByMemberId }`, `dedupeKey =
  $"project-quotation:{quotationId:D}:scope-submitted:{version}"`; sin entrada si `submittedByMemberId == leadMemberId` (como la
  autoasignación de Soporte). Registrado con los demás en `NotificationsInfrastructureExtensions`.

**Projects**

- `IProjectRoleQuotationCounts.CountAsync(Guid tenantId, CancellationToken)` → `IReadOnlyDictionary<Guid, int>` en `ProjectsPorts.cs`;
  `ListProjectRolesHandler` llena `QuotationCount` con él (0 para el rol que no aparece) y se quita el comentario «0 hasta la rebanada 2»
  de `ProjectRoleDto` y del handler.

**Bootstrapper**

- `ProjectRoleDirectory(IProjectRoleRepository)` → `IProjectRoleDirectory`.
- `PipelineActiveMembers` implementa también `IQuotationActiveMembers` (mismo `FindActiveAsync`).
- `ProjectCommentAttachmentStorage(IStorageSystemUploads)` → `IProjectCommentAttachmentStorage` (calco de `LeaveAttachmentStore`: dueño
  `ProjectQuotation` con el id de la cotización, tope de 10 MB, `StorageDomainException` de declaración → `ValidationException` en el
  campo; la descarga comprueba primero el par con `FindAvailableAsync`).
- `ProjectRoleQuotationCounts(IQuotationRepository)` → `IProjectRoleQuotationCounts`.
- `QuotationsRegistration`: cada handler y validador nuevo a mano, `ProjectQuotationComposer`, y los cuatro adaptadores; `ProjectsRegistration.
  AddProjectsModuleAdapters` suma `IProjectRoleQuotationCounts`.
- `src/Api/Program.cs`: `app.MapProjectQuotationEndpoints();` después de `MapQuotationEndpoints()`.

### Las rutas de noviembre (CA-2, CA-6)

`ProjectPlanGuard.EnsureNone(quotation)` va en los quince handlers por id **después** de `ProjectModuleGuard.EnsureAsync` (con el módulo
apagado sigue saliendo `403 tenancy.module_not_enabled`; con el módulo prendido, `422 quotation.project.plan_required`). En el historial va
sobre `FindHeaderAsync`: un id que no existe sigue respondiendo un historial vacío. Crear y la vista previa sin id no cambian (no pueden
crear plan). La lista, el histórico por cliente y el Excel filtran `project_stage IS NULL`. `GET /quotations/{id}/order` no cambia: una
cotización con plan no tiene pedido.

### Decidida sin bloquear

El contrato no fija esto; se implementa así y se nombra en el comentario de cierre y en el handoff. Ninguna es de producto.

1. **D-1. Una cotización con plan es una `Quotation` `Kind = Project` con `ProjectScope = null`.** Hereda la guarda del módulo `projects` y
   `RequiresShipping = false`; el discriminador es `project_stage IS NOT NULL`. Un `QuotationKind` nuevo obligaba a reescribir
   `CK_quotations_kind` y a revisar cada lector de `kind` de noviembre.
2. **D-2. El Alcance se llama `ProjectPlanScope` en el código.** `ProjectScope` ya es el tipo de noviembre en el mismo namespace y la
   tarjeta prohíbe cambiarlo. El glosario del cierre registra «Alcance (`ProjectPlanScope`)»; el contrato HTTP sigue diciendo `scope`.
3. **D-3. El líder es `Quotation.AdvisorId`.** El filtro `leadMemberId` va por `advisor_id`, el informe por asesor y los eventos que lea
   Pipeline en la rebanada 5 ven al líder sin otra columna.
4. **D-4. Espejos.** `project_stage` (filtro y discriminador), `project_name` (búsqueda y fila), `project_estimator_id` (sonda de
   usuarios y futuras listas «mis estimaciones»); los escribe sólo el agregado, como `project_pricing_mode`.
5. **D-5. Los campos de precio viven en la fase y el ítem** (`Price`, `ServiceTypeId`, `Value`), nulos en esta rebanada: así `PUT /scope`
   los conserva por id y un ítem borrado se lleva los suyos. Nadie los escribe hasta la rebanada 4; la prueba de CA-3 los siembra por SQL.
6. **D-6. `pricing` de esta rebanada:** tarifas del catálogo por rol con horas y sugerido, sugerido total, y por id el precio de cada fase y
   el tipo de servicio y el valor de cada ítem. Sin `total` ni plan de pagos: los define la rebanada 4. En la lista, sólo
   `suggestedTotal`.
7. **D-7. `PUT /scope` acepta nombres de fase y textos de ítem vacíos** (la mesa 3 guarda mientras escribes) y `missing[]` los reporta;
   `submit-scope` los rechaza con `scope_incomplete`.
8. **D-8. Vocabulario cerrado:** `missing[].code` ∈ `ScopeEmpty`, `PhaseNameMissing`, `PhaseWithoutItems`, `ItemTextMissing`,
   `ItemWithoutEstimate`; `allowedActions` ∈ `Update`, `EditScope`, `SubmitScope`, `ReturnToEstimation`, `Void`, `Comment`. Viajan por
   nombre; el diccionario lo tiene el frontend.
9. **D-9. Rol archivado:** una estimación con un rol archivado sólo vale si ese rol ya estaba en el alcance guardado; uno de otro tenant o
   inexistente, nunca (`role_invalid`).
10. **D-10. Líder y estimador** son membresías `Active` del tenant (`member_invalid` si no); pueden ser la misma persona. No se revisa qué
    permisos tiene cada uno.
11. **D-11. `If-Match`** en `PUT /{id}`, `PUT /scope`, `submit-scope`, `return-to-estimation` y `void`; no en crear, comentar ni adjuntar,
    que no cambian la versión (como las notas de Soporte).
12. **D-12. Historial:** `Created`, `Edited` (cabecera), `ScopeSubmitted`, `ReturnedToEstimation` (con la nota) y `Voided`. Guardar el
    alcance no deja fila (se guarda mientras se escribe); la auditoría sí registra cada guardado.
13. **D-13. Aviso:** uno por cada «Pasar a precio», deduplicado por la versión resultante; ninguno si quien pasa a precio es el líder;
    devolver a estimación no avisa en esta rebanada.
14. **D-14. Comentarios:** más nuevo primero y sin paginar; texto de 1 a 4000; hasta 5 archivos PDF/JPEG/PNG/WebP de hasta 10 MB; en
    cualquier estado. El dueño del archivo en Storage es la cotización (`LeaveAttachmentStore`), así que un archivo de otra cotización no
    se completa, no se adjunta ni se descarga. Completar antes del `PUT` o un archivo ajeno responden `422 comment_file_invalid` (sin código
    428 nuevo). Una subida que nunca se adjunta queda como la de una nota de Soporte: no hay barrido de huérfanos en esta rebanada.
15. **D-15. 404:** un id sin plan en las rutas nuevas es `404 quotation.quotation.not_found`; descargar un archivo que ningún comentario de
    esa cotización nombra es `404 quotation.project.comment_file_not_found`.
16. **D-16. Informe y estados:** el informe de cotizaciones cuenta también las de plan (precedente P5); `QuotationStatusFilter` suma
    `Approved` (y `MapStatus`); `ExportStatusLabels` dice «Aprobada».
17. **D-17. `quotationCount`** de `GET /projects/roles` cuenta las cotizaciones con plan no anuladas que usan el rol (la rebanada 1 lo
    dejó en 0 «hasta la rebanada 2»).
18. **D-18. Sin vigencia** (`valid_until` nulo) y con la numeración de siempre (`QUO-…`) en esta rebanada.
19. **D-19. Sugerido:** incluye las fases opcionales (la mesa 4 lo dice), por rol `horas × tarifa` redondeado a 2 decimales.
20. **D-20. Lista:** `search` busca en número y nombre del proyecto; `stage`/`status` inválidos son `validation.failed`.
21. **D-21. `tasksAvailable`** = módulo `support` prendido (decisión 4 de la necesidad).

### Decisiones abiertas

- **¿El estimador guarda plantillas?** La tarjeta [frontend] 490 dice que el estimador «usa una plantilla y guarda la suya», pero `POST
  /projects/scope-templates` exige `projects.manage` (rebanada 1) y esta tarjeta no lo cambia. Esta rebanada no lo toca: con sólo
  `projects.read` el estimador lee y usa plantillas, no las guarda. Si el owner quiere que las guarde, es un cambio de permiso en Projects
  para otra tarjeta.

### Alternativas descartadas

- **Camino corto: un `QuotationKind.ProjectPlan` nuevo.** Reescribe un `CHECK` y obliga a revisar cada lector de `kind`; `Project` +
  plan reusa la guarda del módulo sin tocar noviembre (D-1).
- **Camino corto: rutas en `Modules.Projects.Api` con un puerto hacia Quotations.** La necesidad dejó la cotización en Quotations; un
  puerto que expone el agregado entero a otro módulo duplica casos de uso.
- **Camino corto: reusar `ProjectScope` de noviembre agregándole horas.** Cambia el `jsonb` y el contrato de noviembre, que la tarjeta
  congela.
- **Camino corto: mandar los precios y que la pantalla los esconda.** CA-2 exige que el backend no los mande (`pricing: null`).
- **Camino corto: leer `projects.roles` con SQL crudo desde Quotations.** Ya hay repositorio (`IProjectRoleRepository`); el puerto con
  adaptador es el patrón, sin acoplamiento por nombre de columna.
- **Camino corto: un 422 armado en el handler con la lista `missing`.** Ningún status se arma a mano: va por `IHasProblemExtensions`.
- **Precios en una estructura aparte del alcance, por id.** Deja claves huérfanas al borrar un ítem y obliga a podarlas; en la fase y el
  ítem se van con ellos (D-5).
- **Cabecera en columnas propias y alcance en `jsonb`.** Partiría el plan en dos fuentes; el precedente es foto `jsonb` + espejos.
- **Tablas normalizadas para fases, ítems y estimaciones.** Es una foto que se reemplaza entera y viaja a la gestión de proyectos; nadie
  la consulta por campo salvo el conteo por rol.
- **Comentarios dentro del `jsonb` del plan.** Cada comentario subiría la versión y chocaría con el estimador que guarda (412 en cada
  comentario); tabla aparte como las notas de Soporte.
- **Dueño del archivo derivado de (cotización, miembro), como las notas de Soporte.** El contrato descarga por cotización, no por autor;
  con el id de la cotización basta para CA-5 (`LeaveAttachmentStore`).
- **Notificar por correo.** Es la rebanada 6.
- **Una fila de historial por cada guardado del alcance.** El guardado mientras escribes la llenaría (D-12).

## 3. Código a imitar

| Pieza nueva | Imitar |
| --- | --- |
| `ProjectPlan`, `ProjectPlanScope`, fases e ítems con `Equals` | `src/Modules/Quotations/Modules.Quotations.Domain/ProjectScope.cs` |
| `ProjectPlanScope.WithPricingOf` | `ProjectScope.WithPricesOf` en el mismo archivo |
| `ProjectPlanScopeIncompleteException` (422 con `missing`) | `src/Modules/Customers/Modules.Customers.Application/CustomerIdentificationTaken.cs` |
| `Quotation.CreateProjectPlan`, `AssignProjectPlan` y espejos | `Quotation` constructor y `AssignProjectScope` en `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs` |
| Mapeo `jsonb` y espejo con `CHECK` | `ConfigureProject` y `project_pricing_mode` en `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsDbContext.cs` |
| `CreateProjectQuotationHandler` (número en transacción, cliente, historial, auditoría) | `src/Modules/Quotations/Modules.Quotations.Application/CreateQuotation.cs` y la rama `IsOnlyTheClient` de `QuotationDraftBuilder.cs` |
| Handlers con `ExpectedVersion` | `src/Modules/Quotations/Modules.Quotations.Application/SaveQuotation.cs` |
| `VoidProjectQuotationHandler` | `src/Modules/Quotations/Modules.Quotations.Application/VoidQuotation.cs` |
| `ProjectPlanGuard` y su lugar en los handlers | `src/Modules/Quotations/Modules.Quotations.Application/ProjectModuleGuard.cs` |
| `QuotationHistoryReader` (extraído) | `src/Modules/Quotations/Modules.Quotations.Application/ListQuotationHistory.cs` |
| `ListProjectQuotations`, paginado y filtros por nombre | `src/Modules/Quotations/Modules.Quotations.Application/ListQuotations.cs` y `QuotationListing.cs` (`ParseKind`) |
| `SearchProjectPlansAsync` y la exclusión en `FilteredQuery` | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationRepository.cs` |
| `ProjectQuotationAccess` (tenant, permiso, módulo, estimador) | `src/Modules/Quotations/Modules.Quotations.Application/QuotationsAuthorization.cs`, `QuotationAdvisorResolver.cs` y `src/Modules/Projects/Modules.Projects.Application/ProjectsAuthorization.cs` |
| Ocultar `pricing` por permiso | `ProjectsAuthorization.CanSeeRates` y `ListProjectRolesHandler` en `src/Modules/Projects/Modules.Projects.Application/ProjectRoles.cs` |
| Permisos repetidos como literal | `src/Modules/Wholesale/Modules.Wholesale.Application/WholesalePermissions.cs` |
| `ProjectPlanScopeValidator` (rutas por índice, listas anidadas) | `ScopeTemplateWriteValidator` en `src/Modules/Projects/Modules.Projects.Application/ScopeTemplates.cs` |
| `ProjectPlanRoles.EnsureKnownAsync` | `ScopeTemplateRoles.EnsureKnownAsync` en el mismo archivo |
| `IQuotationActiveMembers` y su adaptador | `IPipelineActiveMembers` en `src/Modules/Pipeline/Modules.Pipeline.Application/PipelineDirectories.cs` y `src/Bootstrapper/PipelineActiveMembers.cs` |
| `ProjectRoleDirectory` y `ProjectRoleQuotationCounts` | `src/Bootstrapper/QuotationAdvisorLookup.cs` |
| Comentarios y archivos (dominio, tablas, `AddProjectComment`) | `src/Modules/Support/Modules.Support.Domain/SupportTicketNote.cs`, `ConfigureTicketNote` en `src/Modules/Support/Modules.Support.Infrastructure/Persistence/SupportDbContext.cs` y `src/Modules/Support/Modules.Support.Application/Notes/AddTicketNote.cs` |
| Abrir y completar el adjunto | `src/Modules/Support/Modules.Support.Application/Notes/OpenNoteAttachment.cs` y `CompleteNoteAttachment.cs` |
| `ProjectCommentAttachmentStorage` y `FileOwnerType.ProjectQuotation` | `src/Bootstrapper/LeaveAttachmentStore.cs` y `src/Modules/Storage/Modules.Storage.Domain/FileResourceEnums.cs` (`LeaveAttachment`) |
| Descarga del adjunto | `src/Modules/Support/Modules.Support.Application/Notes/GetNoteFileDownload.cs` |
| `ProjectCommentAttachmentRules` | `src/Modules/Support/Modules.Support.Domain/SupportPublicAttachmentRules.cs` |
| Evento y consumidor de la campanita | `QuotationLifecycleEventPublisher.cs` y `src/Modules/Notifications/Modules.Notifications.Infrastructure/InApp/PayrollInAppConsumer.cs` + `src/Modules/Notifications/Modules.Notifications.Application/PayrollLeaveRequestEvents.cs` |
| Endpoints, `If-Match` y `ETag` | `src/Modules/Quotations/Modules.Quotations.Api/QuotationEndpoints.cs` (`SaveQuotationAsync`, `TryParseVersion`) |
| Registro de handlers y adaptadores | `src/Bootstrapper/Registration/QuotationsRegistration.cs` |
| Pruebas de paridad | `tests/Bootstrapper/Bootstrapper.UnitTests/MessagingConnectionPermissionsParityTests.cs` y `ProductImageReleaseEventParityTests.cs` |
| Integración de cotizaciones de proyecto (host compartido, módulo, servicio) | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationsApiTests.cs` y `QuotationsApiHarness.cs` (`EnableModuleAsync`, `CreateActiveCustomerAsync`, `CreateClient`) |
| Sembrar una membresía | `PipelineApiHarness.SeedMemberAsync` en `tests/Modules/Pipeline/Modules.Pipeline.IntegrationTests/PipelineApiHarness.cs` |
| Subir un adjunto con el R2 en memoria | `UploadAsync` en `tests/Modules/Support/Modules.Support.IntegrationTests/SupportTicketNoteFilesApiTests.cs` y `QepApiFactory.ObjectStorage` del harness |
| Prueba del consumidor de la campanita | `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/InAppPayrollTests.cs` e `InAppTestSupport.cs` |
| Unitarias de handlers con dobles | `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationsTestDoubles.cs` y `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectRolesHandlerTests.cs` |
| Evidencia de API | `tests/Shared/ApiEvidence.cs`; uso en `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectRolesApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras:
  - **El `Up` de una migración nunca borra datos:** `AddProjectQuotationPlan` sólo agrega columnas nulas, un `CHECK` sobre una columna nueva,
    dos tablas e índices; se revisa y se informa al owner antes del merge.
  - **TDD obligatorio** con RED y GREEN literales; **no inventar** (lo que el contrato no fija va en «Decidida sin bloquear»); **la
    autoridad es el código**; commits con `Session:` y `Co-Authored-By:`; **specs y contratos no piden aprobación** (las desviaciones se
    nombran en el cierre).
- `CLAUDE.md` § Convenciones del backend:
  - **BFF:** `pricing: null` y no omitido; `missing[]`, `allowedActions[]`, `progress` y `tasksAvailable` los calcula el backend para que la
    pantalla no repita reglas; listas siempre presentes; enums por nombre; el motivo escrito en cada DTO.
  - **Aislamiento de tenant, doble capa, 403 nunca 404:** ruta con `{tenantId:guid}` y política, y `ProjectQuotationAccess` en cada handler
    antes del repositorio; todo método de repositorio recibe `tenantId`.
  - **Un permiso nuevo necesita dos mitades:** aquí no hay permiso nuevo; los literales repiten los de Projects, cuya constante y política ya
    existen (sin política sería 500).
  - **Texto libre con validador aunque el dominio valide:** `ProjectQuotationWriteValidator`, `ProjectPlanScopeValidator`,
    `ReturnToEstimationValidator`, `AddProjectCommentValidator`, `OpenProjectCommentAttachmentValidator`; ningún status a mano
    (`src/Api/ApiExceptionHandler.cs`).
  - **Traducir errores de base en Infrastructure, por nombre de índice:** `IX_project_quotation_comment_files_file` en `QuotationsUnitOfWork`.
  - **Auditoría y outbox en la misma transacción:** `IQuotationAuditPublisher` y el evento salen en el `SaveChanges` del cambio; las pruebas
    afirman el evento y lo guardado, no sólo el status.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición (sin `Set-Content`); `dotnet build … | tail` esconde el exit
  code; rutas absolutas del worktree y `git status --short` también en el checkout principal; `Api.exe`/`Api.dll` corriendo bloquea las de
  integración.
- `.claude/rules/quotations-pos-catalog.md`:
  - **Un `FromSql` crudo debe listar todas las columnas mapeadas:** al sumar columnas a `quotations.quotations`, buscar los `FromSql` que la
    leen y sumarlas.
  - **El payload de los eventos de Quotations es contrato** (con Pipeline): el evento nuevo es para Notifications y se amarra con su prueba de
    paridad; los de Pipeline no cambian.
  - **Un `bool` con default `true`** no aplica (las columnas nuevas son nulas sin default).
- `.claude/rules/sql-entre-modulos.md`: no aplica entrada nueva: ningún adaptador lee tablas de otro módulo por nombre (el conteo por rol es
  SQL de Quotations sobre su propia tabla, servido por un puerto). Se revisa que `CustomerMergeReferences`, `CustomerDeletionReferences` y
  `CompanyUsageChecker` sigan válidos: no leen las columnas nuevas.
- `.claude/rules/pipeline.md`: el embudo nace en su primer acceso (`PipelineProvisioner`): la prueba de CA-7 prende `pipeline` y pide el
  tablero, no consulta `pipeline.stages` directo.
- `.claude/rules/tenancy-y-servicios.md`:
  - **Eliminar una empresa:** `project_quotation_comments` (con `tenant_id`) entra en `QuotationsTenantDataPurger.Tables`, o
    `TenantDeletionCoverageTests` falla.
  - **Un evento nuevo en `platform.outbox_messages` no necesita un handler no-op;** el consumidor de Notifications lo filtra por `EventName`.
- `.claude/rules/storage-r2.md`: la URL prefirmada de subida y la de descarga se toman de `Uri.AbsoluteUri`, nunca de `ToString()`.
- `.claude/rules/build-y-despliegue.md`: **expand/contract** (columnas nulas y tablas nuevas: aditiva, sin corte; un pod viejo listaría una
  cotización con plan como de noviembre, pero nadie las crea hasta desplegar el frontend con todos los pods nuevos); la migración con el
  factory de diseño; ningún hosted service nuevo (`MultiReplicaInventory` no cambia: el consumidor lo drena `NotificationsDeliveryWorker`);
  lock files de los proyectos que cambian de referencias. **Orden de despliegue de la tarjeta:** esta versión en producción antes que la
  rebanada 5.
- `.claude/rules/pruebas-y-entorno-local.md`: lógica nueva en `*.UnitTests`; host compartido por clase (`SharedQuotationsHost`) sólo para
  pruebas que no tocan nada global (la del consumidor y la del outbox de toda la base usan su host o `RentAsync`); el stub concede sólo
  permisos de tenancy: cada prueba pide `projects.*`, `quotations.*`, `reporting.*`, `pipeline.*` por `X-Permissions`; `Seed:Enabled=false`;
  `ReportingApiHarness` siembra por Quotations y no se actualiza solo; integración filtrada por nombre mientras se itera (Docker Desktop en el
  Mac, Kiri en Windows con `-e DOCKER_HOST=npipe://./pipe/kiri`).

## 5. Archivos

Producción, Quotations (nuevos):

- `src/Modules/Quotations/Modules.Quotations.Domain/ProjectPlan.cs`: plan, alcance, fases, ítems, estimaciones, etapa, progreso, huecos,
  cabecera, topes y la excepción de alcance incompleto.
- `src/Modules/Quotations/Modules.Quotations.Domain/ProjectQuotationComment.cs`: comentario y sus archivos.
- `src/Modules/Quotations/Modules.Quotations.Domain/ProjectCommentAttachmentRules.cs`: nombre, tipo y tamaño del adjunto.
- `src/Modules/Quotations/Modules.Quotations.Application/IProjectRoleDirectory.cs`: roles y tarifas de la configuración.
- `src/Modules/Quotations/Modules.Quotations.Application/IQuotationActiveMembers.cs`: membresías activas.
- `src/Modules/Quotations/Modules.Quotations.Application/IProjectCommentAttachmentStorage.cs`: adjuntos sobre Storage.
- `src/Modules/Quotations/Modules.Quotations.Application/IProjectQuotationCommentRepository.cs`: comentarios.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationEventNames.cs`: nombre del evento de «Pasar a precio».
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectPlanGuard.cs`: `plan_required` para noviembre.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationAccess.cs`: lector, gestor, estimador y `CanSeePricing`.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationLoader.cs`: carga con plan o 404.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationActions.cs`: `allowedActions`.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationDtos.cs`: requests y DTO con su nota BFF.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationComposer.cs`: detalle, filas, nombres, `pricing` y sugeridos.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationValidators.cs`: los cinco validadores.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectPlanRoles.cs`: roles válidos de las estimaciones.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectPlanMembers.cs`: líder y estimador activos.
- `src/Modules/Quotations/Modules.Quotations.Application/CreateProjectQuotation.cs`: crear.
- `src/Modules/Quotations/Modules.Quotations.Application/GetProjectQuotation.cs`: detalle.
- `src/Modules/Quotations/Modules.Quotations.Application/ListProjectQuotations.cs`: lista con filtros.
- `src/Modules/Quotations/Modules.Quotations.Application/UpdateProjectQuotation.cs`: cabecera.
- `src/Modules/Quotations/Modules.Quotations.Application/SaveProjectScope.cs`: alcance.
- `src/Modules/Quotations/Modules.Quotations.Application/SubmitProjectScope.cs`: pasar a precio.
- `src/Modules/Quotations/Modules.Quotations.Application/ReturnProjectToEstimation.cs`: devolver a estimación.
- `src/Modules/Quotations/Modules.Quotations.Application/VoidProjectQuotation.cs`: anular.
- `src/Modules/Quotations/Modules.Quotations.Application/ListProjectQuotationHistory.cs`: historial.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationHistoryReader.cs`: lectura del historial extraída y compartida.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationComments.cs`: listar y agregar comentarios.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectCommentAttachments.cs`: abrir, completar y descargar adjuntos.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/ProjectQuotationCommentRepository.cs`: repositorio de comentarios.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/Migrations/<ts>_AddProjectQuotationPlan.cs` (+ `.Designer.cs` y
  `QuotationsDbContextModelSnapshot.cs`): migración aditiva.
- `src/Modules/Quotations/Modules.Quotations.Api/ProjectQuotationEndpoints.cs`: las rutas.
- `src/Modules/Quotations/Modules.Quotations.Api/QuotationsIfMatch.cs`: lectura compartida de `If-Match`.

Producción, Quotations (existentes que cambian):

- `src/Modules/Quotations/Modules.Quotations.Domain/QuotationStatus.cs`: `Approved` y su comentario.
- `src/Modules/Quotations/Modules.Quotations.Domain/QuotationHistoryEventType.cs`: `ScopeSubmitted`, `ReturnedToEstimation`.
- `src/Modules/Quotations/Modules.Quotations.Domain/ProjectErrors.cs`: siete códigos nuevos.
- `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs`: plan, espejos, fábrica y transiciones.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationsPermissions.cs`: los dos literales de Projects.
- `src/Modules/Quotations/Modules.Quotations.Application/IQuotationRepository.cs`: `FindHeaderAsync`, `SearchProjectPlansAsync`,
  `CountProjectPlansByRoleAsync`.
- `src/Modules/Quotations/Modules.Quotations.Application/IQuotationLifecycleEventPublisher.cs`: `PublishProjectScopeSubmitted`.
- `src/Modules/Quotations/Modules.Quotations.Application/ExportStatusLabels.cs`: «Aprobada».
- `src/Modules/Quotations/Modules.Quotations.Application/ListQuotationHistory.cs`: usa `FindHeaderAsync`, la guarda de plan y
  `QuotationHistoryReader`.
- Los catorce handlers restantes de noviembre por id, cada uno con `ProjectPlanGuard.EnsureNone` tras `ProjectModuleGuard`:
  `GetQuotation.cs`, `SaveQuotation.cs`, `PreviewQuotation.cs`, `ChangeQuotationClient.cs`, `AddQuotationItem.cs`,
  `BatchUpdateQuotationItems.cs`, `UpdateQuotationItem.cs`, `RemoveQuotationItem.cs`, `SendQuotation.cs`, `MarkQuotationSent.cs`,
  `ExportQuotationPdf.cs`, `VoidQuotation.cs`, `ConvertQuotationToOrder.cs`, `PreviewQuotationConversion.cs`.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsDbContext.cs`: columnas, `CHECK`, tablas de comentarios.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationRepository.cs`: exclusión, búsqueda, cabecera y conteo
  por rol.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsUnitOfWork.cs`: índice único de archivos.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationLifecycleEventPublisher.cs`: el evento nuevo.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsTenantDataPurger.cs`: tabla de comentarios.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationUserReferenceProbe.cs`: estimador y autor.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/QuotationsInfrastructureExtensions.cs`: repositorio de comentarios.
- `src/Modules/Quotations/Modules.Quotations.Api/QuotationEndpoints.cs`: usa `QuotationsIfMatch`.

Producción, otros módulos:

- `src/Modules/Storage/Modules.Storage.Domain/FileResourceEnums.cs`: `ProjectQuotation` y `SystemOwnedFiles`.
- `src/Modules/Storage/Modules.Storage.Application/FileOwnerModules.cs`: `ProjectQuotation` → `projects`.
- `src/Modules/Notifications/Modules.Notifications.Domain/InAppNotificationKind.cs`: `ProjectQuotationScopeSubmitted`.
- `src/Modules/Notifications/Modules.Notifications.Application/ProjectQuotationEvents.cs` (nuevo): nombre del evento.
- `src/Modules/Notifications/Modules.Notifications.Infrastructure/InApp/ProjectsInAppConsumer.cs` (nuevo): la entrada del líder.
- `src/Modules/Notifications/Modules.Notifications.Infrastructure/NotificationsInfrastructureExtensions.cs`: registra el consumidor.
- `src/Modules/Reporting/Modules.Reporting.Domain/ReportFilterEnums.cs`: `QuotationStatusFilter.Approved` y su comentario.
- `src/Bootstrapper/QuotationsReportSource.cs`: `MapStatus` con `Approved`.
- `src/Modules/Projects/Modules.Projects.Application/ProjectsPorts.cs`: `IProjectRoleQuotationCounts`.
- `src/Modules/Projects/Modules.Projects.Application/ProjectRoles.cs` y `ProjectsDtos.cs`: `QuotationCount` real.
- `src/Bootstrapper/ProjectRoleDirectory.cs` (nuevo): roles para Quotations.
- `src/Bootstrapper/PipelineActiveMembers.cs`: implementa también `IQuotationActiveMembers`.
- `src/Bootstrapper/ProjectCommentAttachmentStorage.cs` (nuevo): adjuntos de comentarios sobre Storage.
- `src/Bootstrapper/ProjectRoleQuotationCounts.cs` (nuevo): conteo por rol para Projects.
- `src/Bootstrapper/Registration/QuotationsRegistration.cs`: handlers, validadores, compositor y adaptadores.
- `src/Bootstrapper/Registration/ProjectsRegistration.cs`: `IProjectRoleQuotationCounts`.
- `src/Api/Program.cs`: `MapProjectQuotationEndpoints()`.
- `packages.lock.json` de los proyectos cuyas referencias cambien (si alguno cambia).
- `README.md`: sección «Cotización de proyecto (alcance y horas)» junto a «Proyectos (configuración)» (línea 6773): rutas, permisos,
  etapas, columnas y tablas, migración, guarda de noviembre, `Approved` y orden de despliegue; y `quotationCount` en la de configuración.
- `.claude/rules/quotations-pos-catalog.md`: regla nueva: «un handler nuevo de `/quotations/{id}` llama `ProjectPlanGuard.EnsureNone` tras
  `ProjectModuleGuard`, y un lector nuevo de la lista filtra `project_stage IS NULL`; si no, filtra precios de una cotización con plan
  (CA-2)», con las pruebas que lo amarran.

Pruebas:

- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectPlanScopeTests.cs`: red del dominio, conteos, progreso, huecos y
  `WithPricingOf`.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectPlanQuotationTests.cs`: fábrica, transiciones, etapas, versión y guarda.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectQuotationValidatorsTests.cs`: rutas y topes de los validadores.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectQuotationActionsTests.cs`: `allowedActions` por estado y quien llama.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectQuotationHandlerTests.cs` (+ dobles en `QuotationsTestDoubles.cs`):
  estimador, roles, miembros, sugeridos y `pricing` oculto.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectCommentHandlerTests.cs`: adjuntos válidos, ajenos y repetidos.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ExportStatusLabelsTests.cs`: «Aprobada».
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationPlanApiTests.cs` (nuevo): crear, leer, editar, lista,
  412, CA-2.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectPlanNovemberRoutesApiTests.cs` (nuevo): `plan_required`, lista
  e histórico de noviembre, CA-6.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationScopeApiTests.cs` (nuevo): CA-1, CA-3, roles, etapas,
  CA-4 del lado de Quotations, historial y anular.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationApprovedApiTests.cs` (nuevo): CA-7 (detalle, lista, lista
  de noviembre, embudo).
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationCommentsApiTests.cs` (nuevo): comentarios, adjuntos y CA-5.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectRoleQuotationCountApiTests.cs` (nuevo): `quotationCount`.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationsMigrationTests.cs`: la migración nueva sobre filas viejas.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationsTenantDataPurgerTests.cs`: la tabla de comentarios.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationsApiHarness.cs`: `SeedMemberAsync`, `ProjectsUrl`, permisos de
  proyectos, roles y subida de adjunto.
- `tests/Modules/Reporting/Modules.Reporting.IntegrationTests/QuotationsReportSummaryApiTests.cs`: seis partes y la `Approved` sembrada.
- `tests/Modules/Reporting/Modules.Reporting.UnitTests/QuotationsReportSummaryHandlerTests.cs`: recorre los seis estados.
- `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/InAppProjectsTests.cs` (nuevo): la entrada del líder.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectRolesHandlerTests.cs` (+ `ProjectsTestDoubles.cs`): `QuotationCount` desde el
  puerto.
- `tests/Modules/Storage/Modules.Storage.UnitTests/FileOwnerModulesTests.cs`: `ProjectQuotation` → `projects` y dueño de sistema.
- `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectsPermissionsParityTests.cs` (nuevo): literales de permisos.
- `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectQuotationEventParityTests.cs` (nuevo): nombre del evento.
- `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectPlanLimitsParityTests.cs` (nuevo): topes compartidos con `ScopeTemplateLimits`.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: las claves de los validadores nuevos.

## 6. Pasos

Tres bloques, un implementador cada uno, en orden (el 2 y el 3 necesitan el plan y las rutas del 1); cada tarea es un commit. RED de
compilación con la salida del build; integración filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`). La evidencia la escribe
cada prueba nombrada con `ApiEvidence.WriteAsync("<archivo>.json", request, body, response)` en `TestResults/evidencia/` de la raíz del
worktree, al contrato `{ prueba, peticion: { metodo, ruta, cabeceras, cuerpo }, respuesta: { status, cabeceras, cuerpo } }`, con datos de
seed del harness y textos de prueba inventados (cliente sembrado por `CreateActiveCustomerAsync`; proyecto «Portal de pacientes»; roles
«Desarrollo» 120000 y «Diseño» 110000 guardados por `PUT /projects/roles`; líder el dueño del tenant, estimador sembrado con
`SeedMemberAsync`). En una `[Theory]` la evidencia se escribe sólo en el caso nombrado. Las pruebas de integración nuevas usan
`SharedQuotationsHost` salvo que se diga otra cosa, con `EnableModuleAsync(…, TenantModuleKeys.Projects)` por tenant.

**La migración es una sola.** El bloque 1 crea `AddProjectQuotationPlan` con las columnas; el bloque 3 la regenera (`dotnet ef migrations
remove` + `add AddProjectQuotationPlan`) al sumar las tablas de comentarios. Después de cada generación se revisa que el `Up` sólo tenga
`AddColumn` nulas, `AddCheckConstraint`, `CreateTable` e índices.

### Bloque 1: el plan, crear, leer, listar y la guarda de noviembre (CA-2, CA-6, CA-7 parcial)

**Tarea 1.1: dominio del alcance.** Primero, en `ProjectPlanScopeTests`:

- `CreateRejectsWhatTheLimitsForbid` (`[Theory]`): 31 fases; 301 ítems entre fases y sueltos; id repetido entre una fase y un ítem; un rol
  dos veces en un ítem; horas 0; horas 10000,01 → `ArgumentException`. Un nombre de fase y un texto de ítem vacíos → válido (D-7).
- `ProgressCountsPhasesItemsAndHoursIncludingOptionalPhases`: fase A (2 ítems: Desarrollo 10 + Diseño 4; Desarrollo 6), fase B opcional (1
  ítem sin estimación), 1 suelto (Diseño 2,5) → `Phases 2`, `Items 4`, `Hours 22,5`, `HoursByRole` = `[(Desarrollo, 16), (Diseño, 6,5)]`,
  `ItemsWithoutEstimate 1`.
- `GapsListWhatIsMissingInPhaseOrder`: alcance vacío → sólo `(ScopeEmpty, null, 1)`; fase 1 sin nombre con 1 ítem sin texto y 2 sin
  estimación, fase 2 sin ítems, 1 suelto sin estimación → `[(PhaseNameMissing, f1, 1), (ItemTextMissing, f1, 1), (ItemWithoutEstimate, f1,
  2), (PhaseWithoutItems, f2, 1), (ItemWithoutEstimate, null, 1)]`; alcance completo → vacío.
- `WithPricingOfKeepsPricesValuesAndServiceTypesById` (**CA-3**): guardado con fase F (`Price` 5000000) e ítems I1 (`ServiceTypeId` S,
  `Value` 2000000) en F y I2 suelto (`Value` 1000000); nuevo alcance con F renombrada, I1 movido a otra fase G nueva, I2 quitado e I3
  nuevo, todos sin precio → F `Price` 5000000, I1 `S`/2000000, G e I3 en `null`, I2 no aparece.
- `TwoScopesBuiltApartWithTheSameListsAreEqual` y `ThePlanRoundTripsThroughJsonUnchanged` (con las opciones del `DbContext`).

Cambio: `ProjectPlan.cs` (todo menos la excepción).

**Tarea 1.2: el agregado con plan y `Approved`.** Primero:

- `ProjectPlanQuotationTests.CreateProjectPlanIsBornDraftEstimatingWithoutScopeOrLines`: `Kind == Project`, `ProjectScope == null`,
  `ProjectPricingMode == null`, `HasProjectPlan`, `Status == Draft`, `ProjectStage == Estimating`, `ProjectName == "Portal de pacientes"`,
  `ProjectEstimatorId` el estimador, `AdvisorId` el líder, sin ítems, `ValidUntil == null`, `Version == 1`, `RequiresShipping == false`.
- `ProjectPlanQuotationTests.UpdateHeaderChangesTheLeadAndBumpsTheVersion` y `…OnAVoidedQuotationIsNotEditable`
  (`quotation.quotation.not_editable`).
- `ProjectPlanQuotationTests.ReplacingTheScopeKeepsPricingAndBumpsTheVersion` y `…OutsideEstimatingIsStageInvalid` (en `Pricing` →
  `quotation.project.stage_invalid`; anulada → la misma).
- `ProjectPlanQuotationTests.SubmittingAnIncompleteScopeThrowsWithTheGaps`: `ProjectPlanScopeIncompleteException` con `Code ==
  "quotation.project.scope_incomplete"` y `ProblemExtensions["missing"]` igual a los huecos como texto (`"ScopeEmpty"`), sin cambiar etapa
  ni versión.
- `ProjectPlanQuotationTests.SubmittingACompleteScopeMovesToPricing` y `ReturningFromPricingGoesBackToEstimating`; devolver desde
  `Estimating` → `stage_invalid`.
- `ProjectPlanQuotationTests.EnsureNoProjectPlanRejectsOnlyPlanQuotations`: con plan → `quotation.project.plan_required`; una `Project` de
  noviembre y una `Standard` → no lanzan.
- `ExportStatusLabelsTests.EveryQuotationStatusHasTheLabelOfTheQuotesTable` suma `[QuotationStatus.Approved] = "Aprobada"` (RED: la rama por
  defecto tira).

Cambio: `QuotationStatus.Approved`, `QuotationHistoryEventType`, `ProjectErrors`, `ProjectPlanScopeIncompleteException`, `Quotation`
(propiedades, espejos, `CreateProjectPlan`, `UpdateProjectPlanHeader`, `ReplaceProjectPlanScope`, `SubmitProjectScope`,
`ReturnProjectToEstimation`, `EnsureNoProjectPlan`), `ExportStatusLabels`.

**Tarea 1.3: persistencia del plan y migración.** Primero, en `ProjectQuotationsMigrationTests` (base vacía, como las vecinas):

- `TheProjectPlanMigrationOnlyAddsNullableColumns`: con una cotización `Standard` y una `Project` de noviembre sembradas en la migración
  anterior, aplicar `AddProjectQuotationPlan` → las dos siguen leyéndose iguales (número, total, `project_scope`), y sus cuatro columnas
  nuevas en `NULL`; insertar `project_stage = 'Other'` viola `CK_quotations_project_stage`.
- `APlanQuotationRoundTripsThroughTheDbContext`: guardar una creada con `CreateProjectPlan` con un alcance de dos fases y releerla en otro
  contexto → plan igual, espejos llenos.

Cambio: `QuotationsDbContext` (cuatro columnas, `CHECK`, `jsonb`), revisar los `FromSql` que leen `quotations.quotations`
(`.claude/rules/quotations-pos-catalog.md`), migración `AddProjectQuotationPlan`.

**Tarea 1.4: puertos, permisos y crear/leer/editar.** Primero:

- `ProjectsPermissionsParityTests.QuotationsRepeatsTheProjectsLiterals`: `QuotationsPermissions.ProjectRead == ProjectsPermissions.Read` y
  `ProjectManage == ProjectsPermissions.Manage`.
- `ProjectPlanLimitsParityTests.TheSharedLimitsMatchTheScopeTemplateOnes`: `Phases`, `Items`, `PhaseNameMaxLength`, `ItemTextMaxLength`,
  `ItemDetailMaxLength`, `NotesMaxLength` y `MaxHours` iguales a los de `ScopeTemplateLimits`.
- `ProjectQuotationValidatorsTests.AHeaderOutOfShapeIsAValidationErrorOnItsField` (`[Theory]`): nombre vacío → `Name`; nombre de 201 →
  `Name`; `ClientRequest` vacío → `ClientRequest`; `LeadMemberId` nulo → `LeadMemberId`; `EstimatorMemberId` vacío → `EstimatorMemberId`;
  `ClientId` vacío al crear → `ClientId`.
- `ProjectQuotationHandlerTests.AnInactiveLeadOrEstimatorIsMemberInvalid`: el doble de `IQuotationActiveMembers` no devuelve al estimador
  → `quotation.project.member_invalid` con `FieldErrors` exactamente `{"EstimatorMemberId"}`; nada guardado.
- `ProjectQuotationHandlerTests.WithoutManageThePricingIsNull`: contexto con sólo `projects.read` → `Pricing == null`; con
  `projects.manage` → `Rates` con `Desarrollo` 120000 × 16 h = `Suggested 1920000`, `SuggestedTotal` la suma.
- `ProjectQuotationActionsTests.ActionsFollowStageStatusAndCaller` (`[Theory]`): gestor en `Draft`/`Estimating` → `Update, EditScope,
  SubmitScope, Void, Comment`; estimador lector en `Estimating` → `EditScope, SubmitScope, Comment`; otro lector → `Comment`; gestor en
  `Pricing` → `Update, ReturnToEstimation, Void, Comment`; anulada → `Comment`.
- `ProjectQuotationPlanApiTests.CreatingAProjectQuotationOpensItInEstimating`: `POST /projects/quotations` → 201 con `stage: "Estimating"`,
  `status: "Draft"`, nombre, cliente con su nombre, líder y estimador con su nombre, `scope` vacío (listas presentes), `progress` en cero,
  `missing == [{ code: "ScopeEmpty", phaseId: null, count: 1 }]`, `pricing` presente (gestor), `version: 1`, `ETag "1"`; la fila de historial
  `Created`; el evento de auditoría `quotation.project.created` en el outbox. Evidencia: `projects_quotation_created.json`.
- `ProjectQuotationPlanApiTests.AnEstimatorWhoIsNotAnActiveMemberIs422`: estimador con membresía `Suspended` → 422
  `quotation.project.member_invalid`, `errors["estimatorMemberId"]`. Evidencia: `projects_quotation_member_invalid.json`.
- `ProjectQuotationPlanApiTests.UpdatingTheHeaderNeedsTheCurrentVersion`: `PUT /projects/quotations/{id}` con `If-Match "1"` → 200, otro
  líder, `version: 2`; sin `If-Match` → 428; con `If-Match "1"` otra vez → 412 `concurrency.conflict`. Evidencia (el 200):
  `projects_quotation_updated.json`; (el 412): `projects_quotation_stale_version.json`.
- `ProjectQuotationPlanApiTests.AnotherTenantIs403AndTheModuleOffIs403ModuleNotEnabled`: ruta con otro tenant → 403 `authorization.denied`;
  módulo `projects` apagado → 403 `tenancy.module_not_enabled`; un id `Standard` → 404 `quotation.quotation.not_found`.

Cambio: `QuotationsPermissions`, los puertos `IProjectRoleDirectory` e `IQuotationActiveMembers`, `ProjectQuotationAccess`,
`ProjectQuotationLoader`, `ProjectQuotationActions`, DTO, `ProjectQuotationComposer`, `ProjectQuotationWriteValidator`, `ProjectPlanMembers`,
`CreateProjectQuotation`, `GetProjectQuotation`, `UpdateProjectQuotation`, `ProjectQuotationEndpoints` (`POST /`, `GET /{id}`, `PUT /{id}`),
`QuotationsIfMatch` (y `QuotationEndpoints` la usa), `ProjectRoleDirectory`, `PipelineActiveMembers` con el segundo puerto,
`QuotationsRegistration`, `Program.cs`, harness (`SeedMemberAsync`, `ProjectsUrl`, permisos `projects.*`).

**Tarea 1.5: lista y lectura sin precios (CA-2).** Primero:

- `ProjectQuotationPlanApiTests.TheListFiltersBySearchStageStatusAndLead`: tres cotizaciones con plan (dos de un líder, una de otro; una en
  `Pricing` puesta por SQL sobre los espejos y el `jsonb`) → `?search=pacientes` trae la del nombre; `?stage=Pricing` una;
  `?leadMemberId=` dos; `?status=Draft` las tres; `?stage=Other` → 422 `validation.failed`, `errors["stage"]`; paginado con `total`. Evidencia
  (sin filtros, gestor): `projects_quotation_list.json`.
- `ProjectQuotationPlanApiTests.WithOnlyReadNoRouteReturnsRatesSuggestedPricesOrTotals` (**CA-2**): con precios sembrados por SQL en el
  `jsonb` (precio de fase y valor de ítem), cliente con sólo `projects.read` y `quotations.quotation.read` → el detalle y cada fila de la
  lista (`items[]`; el `total` de la página es un conteo y queda fuera) traen `pricing: null` y ningún nombre de propiedad, a cualquier
  profundidad, contiene `rate`, `price`, `suggested`, `total` ni `value`; el historial tampoco. Evidencia (el detalle): `projects_quotation_detail_reader_without_pricing.json`; (la lista):
  `projects_quotation_list_reader.json`.
- `ProjectQuotationPlanApiTests.WithManageTheDetailCarriesThePricing`: el mismo detalle como gestor trae `pricing.rates`,
  `suggestedTotal`, el `price` de la fase y el `value` y `serviceTypeId` del ítem sembrados. Evidencia:
  `projects_quotation_detail_manager_with_pricing.json`.

Cambio: `IQuotationRepository.SearchProjectPlansAsync` y su implementación, `ListProjectQuotations`, `GET /`.

**Tarea 1.6: la guarda de noviembre (CA-2, CA-6).** Primero, en `ProjectPlanNovemberRoutesApiTests`:

- `EveryNovemberRouteByIdAnswersPlanRequired` (`[Theory]` sobre los quince: `GET /quotations/{id}`, `GET …/history`, `PUT`, `POST
  …/preview`, `PUT …/client`, `POST …/items`, `POST …/items/batch`, `PUT …/items/{itemId}`, `DELETE …/items/{itemId}`, `POST …/send`, `POST
  …/mark-sent`, `POST …/pdf`, `POST …/void`, `POST …/order`, `GET …/order/preview`) con una cotización con plan y permisos
  `quotations.*` → 422 `quotation.project.plan_required`, y la cotización no cambió (`version` igual por la ruta nueva). Evidencia (el
  `GET`): `projects_quotation_november_route_plan_required.json`.
- `TheNovemberListCustomerHistoryAndExcelLeaveOutPlanQuotations`: `GET /quotations?kind=All`, `?kind=Project` y `?clientId=` (histórico del
  cliente) no traen la cotización con plan y sí la `Project` de noviembre del mismo cliente; `POST /quotations/export` con `kind=All` y
  el procesador del Excel (como `QuotationExportApiTests`) no la incluye. Evidencia (la lista `All`):
  `projects_quotation_november_list_excludes_plan.json`.
- `ANovemberProjectQuotationStillSavesAndConverts` (**CA-6**): la cotización `Project` de noviembre (servicio y precio por fase, como
  `ProjectQuotationsApiTests`) se guarda con `PUT /quotations/{id}` y se convierte con `POST /quotations/{id}/order` → 200 y 201, con su
  línea al total. Evidencia (la conversión): `projects_quotation_november_project_still_converts.json`.
- `ProjectPlanQuotationTests` no cambia; `QuotationListApiTests` sigue verde (ninguna fila `Standard` cambia).

Cambio: `ProjectPlanGuard`, `FindKindAsync` → `FindHeaderAsync`, `QuotationHistoryReader` extraído, la guarda en los quince handlers,
`FilteredQuery` con `ProjectStage == null`.

Al cerrar el bloque: unitarias de Quotations y Bootstrapper, `ArchitectureTests` (con la foto de claves de validación al día), las clases
nuevas de integración del bloque, `ProjectQuotationsApiTests`, `ProjectOrdersApiTests`, `QuotationListApiTests`, `QuotationExportApiTests` y
`ProjectQuotationsMigrationTests`.

### Bloque 2: alcance, etapas, aviso, historial y `Approved` (CA-1, CA-3, CA-4, CA-7)

**Tarea 2.1: guardar el alcance (CA-1, CA-3).** Primero:

- `ProjectQuotationValidatorsTests.AScopeOutOfShapeIsAValidationErrorOnItsPath` (`[Theory]`): 31 fases → `Phases`; 301 ítems → `Items`;
  fase sin id → `Phases[0].Id`; `Optional` nulo → `Phases[0].Optional`; texto de 2001 → `Phases[0].Items[0].Text`; detalle de 4001 →
  `Items[0].Detail`; horas 0 → `Items[0].Estimates[0].Hours`; horas con tres decimales → la misma; rol repetido en el ítem →
  `Items[0].Estimates[1].RoleId`; id repetido entre fase e ítem → el del ítem; supuestos de 4001 → `Assumptions`. Un nombre de fase vacío y
  un texto vacío no dan error.
- `ProjectQuotationHandlerTests.AnotherReaderCannotEditTheScope` (**CA-1**): lector que no es el estimador → `RequestForbiddenException`
  `authorization.denied`, sin llamadas de escritura al repositorio doble; el estimador con sólo `projects.read` → guarda.
- `ProjectQuotationHandlerTests.AnUnknownOrNewlyArchivedRoleIsRoleInvalid`: rol de otro tenant → `quotation.project.role_invalid` con
  `FieldErrors` `{"Phases[0].Items[0].Estimates[0].RoleId"}`; rol archivado nuevo → lo mismo; rol archivado que ya estaba guardado → válido.
- `ProjectQuotationScopeApiTests.TheEstimatorEditsTheScopeWithOnlyRead` (**CA-1**): estimador con sólo `projects.read` → `PUT
  /projects/quotations/{id}/scope` con `If-Match` → 200, `scope` con las fases e ítems en orden, `progress` y `missing` recalculados,
  `pricing: null`, `version` +1. Evidencia: `projects_quotation_scope_saved_by_estimator.json`.
- `ProjectQuotationScopeApiTests.AnotherReaderGets403` (**CA-1**): otro miembro con sólo `projects.read` → 403 `authorization.denied`; el
  alcance sigue igual. Evidencia: `projects_quotation_scope_other_reader_forbidden.json`.
- `ProjectQuotationScopeApiTests.SavingTheScopeKeepsPricingByIdAndIgnoresTheBody` (**CA-3**): precio de fase, valor y tipo de servicio
  sembrados por SQL en el `jsonb`; `PUT /scope` con JSON crudo que trae `price`, `value` y `serviceTypeId` distintos, la fase renombrada, un
  ítem movido, uno quitado y uno nuevo → el detalle del gestor conserva por id lo sembrado, deja en `null` lo nuevo y no tiene lo quitado;
  nada del cuerpo llegó. Evidencia: `projects_quotation_scope_keeps_pricing.json`.
- `ProjectQuotationScopeApiTests.ARoleOfAnotherTenantIs422RoleInvalid`: → 422 `quotation.project.role_invalid`,
  `errors["phases[0].items[0].estimates[0].roleId"]`. Evidencia: `projects_quotation_scope_role_invalid.json`.

Cambio: `ProjectPlanScopeValidator`, `ProjectPlanRoles`, `SaveProjectScope`, `PUT /{id}/scope`.

**Tarea 2.2: pasar a precio (CA-4, lado de Quotations).** Primero:

- `ProjectQuotationScopeApiTests.SubmittingAnIncompleteScopeSaysWhatIsMissing` (**CA-4**): un ítem sin estimación en la fase 1 → `POST
  …/submit-scope` → 422 `quotation.project.scope_incomplete` con `missing` igual al `missing[]` del `GET` (`[{ code:
  "ItemWithoutEstimate", phaseId, count: 1 }]`); etapa y versión sin cambio; ningún evento. Evidencia:
  `projects_quotation_submit_incomplete.json`.
- `ProjectQuotationScopeApiTests.SubmittingACompleteScopeMovesToPricingAndPublishesOneEvent` (**CA-4**): → 200 `stage: "Pricing"`,
  `allowedActions` del estimador sin `EditScope`; historial `ScopeSubmitted`; exactamente un `quotations.project-quotation.scope-submitted.v1`
  en el outbox con `leadMemberId`, `submittedByMemberId` el estimador y `version`; `PUT /scope` después → 422 `stage_invalid`; repetir el
  `submit-scope` con la versión nueva → 422 `stage_invalid` y ningún evento más. Evidencia: `projects_quotation_submitted.json`.
- `ProjectQuotationEventParityTests.TheProducerAndTheBellUseTheSameEventName`: `ProjectQuotationEventNames.ScopeSubmitted ==
  ProjectQuotationEvents.ScopeSubmitted`.

Cambio: `SubmitProjectScope`, `PublishProjectScopeSubmitted`, `ProjectQuotationEventNames`, `POST /{id}/submit-scope`.

**Tarea 2.3: el aviso al líder (CA-4, la campanita).** Primero, en `InAppProjectsTests` (host propio, como `InAppPayrollTests`):

- `ScopeSubmittedCreatesOneEntryForTheLead`: un mensaje del evento en `platform.outbox_messages` → `DrainAsync(…,
  "notifications.in-app.projects")` → una entrada `ProjectQuotationScopeSubmitted` del líder con `resourceId` la cotización y `data` con
  número y nombre.
- `ARepublishedMessageDoesNotDuplicateTheEntry`: el mismo payload con otro id de mensaje → sigue una entrada (la `dedupeKey`).
- `TheLeadWhoSubmitsHimselfGetsNoEntry`: `submittedByMemberId == leadMemberId` → ninguna entrada, mensaje procesado.
- `ASecondSubmissionAfterAReturnNotifiesAgain`: misma cotización con `version` mayor → dos entradas.

Cambio: `InAppNotificationKind.ProjectQuotationScopeSubmitted`, `ProjectQuotationEvents`, `ProjectsInAppConsumer`, registro en
`NotificationsInfrastructureExtensions`.

**Tarea 2.4: devolver, anular e historial.** Primero:

- `ProjectQuotationValidatorsTests.AReturnNoteLongerThan2000IsAValidationError` → `Note`.
- `ProjectQuotationScopeApiTests.ReturningToEstimationReopensTheScope`: en `Pricing`, gestor → `POST …/return-to-estimation` `{ note:
  "Falta el módulo de pagos." }` con `If-Match` → 200 `stage: "Estimating"`; historial `ReturnedToEstimation` con la nota; desde
  `Estimating` → 422 `stage_invalid`; con sólo `projects.read` → 403. Evidencia: `projects_quotation_returned_to_estimation.json`.
- `ProjectQuotationScopeApiTests.VoidingNeedsTheCurrentVersionAndFreezesTheQuotation`: `POST …/void` con `If-Match` → 200 `status:
  "Voided"`, `allowedActions == ["Comment"]`; `PUT /scope` después → 422 `stage_invalid`; `PUT /{id}` → 422 `quotation.quotation.not_editable`;
  versión vieja → 412. Evidencia: `projects_quotation_voided.json`.
- `ProjectQuotationScopeApiTests.TheHistoryListsTheMilestonesWithoutScopeSaves`: tras crear, editar cabecera, guardar el alcance dos veces,
  pasar a precio y devolver → `GET …/history` trae `Created`, `Edited`, `ScopeSubmitted`, `ReturnedToEstimation` (sin filas por los
  guardados), con correo del miembro. Evidencia: `projects_quotation_history.json`.

Cambio: `ReturnProjectToEstimation`, `VoidProjectQuotation`, `ListProjectQuotationHistory`, `ReturnToEstimationValidator`, las tres rutas.

**Tarea 2.5: `Approved` en el informe y el filtro (CA-7).** Primero:

- `QuotationsReportSummaryHandlerTests` recorre `Draft, Sent, Expired, Voided, Converted, Approved` (RED hasta el filtro).
- `QuotationsReportSummaryApiTests`: las dos afirmaciones de cinco partes pasan a seis y la de «ninguna es Approved» pasa a «la parte
  `Approved` está en cero» (cambio de contrato de la tarjeta); nueva `AnApprovedQuotationSeededBySqlCountsInItsSlice`: una cotización
  sembrada por el harness y puesta en `Approved` por SQL → `GET /reports/quotations/summary` 200 con la parte `Approved` en 1 y su total;
  `GET /reports/quotations?status=Approved` la lista. Evidencia: `quotations_report_summary_approved_slice.json`.

Cambio: `QuotationStatusFilter.Approved` (con el comentario corregido) y `MapStatus` en `QuotationsReportSource`.

**Tarea 2.6: una `Approved` sembrada se lee, se lista y no rompe el embudo (CA-7).** Primero, en `ProjectQuotationApprovedApiTests`:

- `AnApprovedPlanQuotationIsReadAndListed`: cotización con plan puesta en `Approved` por SQL → `GET /projects/quotations/{id}` 200 con
  `status: "Approved"`; `GET /projects/quotations?status=Approved` la trae. Evidencia: `projects_quotation_approved_seeded_detail.json`.
- `AnApprovedNovemberQuotationIsListed`: una `Standard` en `Approved` por SQL → `GET /quotations?status=Approved` 200 con la fila y `GET
  /quotations/{id}` 200.
- `ThePipelineBoardIgnoresAnApprovedQuotation`: con `pipeline` prendido y las dos `Approved` del tenant → `GET /pipeline/board` y el
  resumen de negocios del cliente responden 200.

Cambio: ninguno si las tareas anteriores están completas (es la red de CA-7).

Al cerrar el bloque: unitarias de Quotations, Reporting y Bootstrapper, `ArchitectureTests`, las clases nuevas de integración del bloque,
`QuotationsReportSummaryApiTests`, `QuotationsReportApiTests` e `InAppProjectsTests`.

### Bloque 3: comentarios y adjuntos, conteo por rol, purga y documentación (CA-5)

**Tarea 3.1: el dueño `ProjectQuotation` y el adaptador.** Primero:

- `FileOwnerModulesTests`: `ProjectQuotation` mapea a `projects` y está en `SystemOwnedFiles.OwnerTypes` (la prueba de claves completas se
  pone roja al sumar el valor sin mapear).
- `ProjectCommentHandlerTests.OpeningAnUploadOutOfShapeIsAValidationErrorOnItsField` (`[Theory]`): `.exe` → `Name`; tipo que no casa con la
  extensión → `MimeType`; 0 bytes y 10 MB + 1 → `SizeBytes`.

Cambio: `FileOwnerType.ProjectQuotation`, `SystemOwnedFiles`, `FileOwnerModules`, `ProjectCommentAttachmentRules`,
`IProjectCommentAttachmentStorage`, `ProjectCommentAttachmentStorage`, `OpenProjectCommentAttachmentValidator`, registro.

**Tarea 3.2: comentarios con adjuntos (CA-5).** Primero:

- `ProjectCommentHandlerTests.AFileThatIsNotAvailableForThisQuotationIsCommentFileInvalid`: el doble de `IProjectCommentAttachmentStorage`
  no encuentra el archivo para esta cotización → `quotation.project.comment_file_invalid` con `FieldErrors` `{"FileIds[1]"}`; nada
  guardado; seis archivos o uno repetido → `validation.failed` en `FileIds`.
- `ProjectQuotationCommentsApiTests.AReaderUploadsAndCommentsWithAFile`: lector con `projects.read` → `POST …/comments/attachments` →
  201 con `uploadUrl` absoluta y cabeceras; el harness pone los bytes en el R2 en memoria; `POST …/complete` → `{ status: "available" }`;
  `POST …/comments` `{ text, fileIds: [fileId] }` → 201 con el autor, el texto y el archivo (nombre, tipo, tamaño); el `GET …/comments` lo
  trae primero; la cotización no cambió de versión; auditoría `quotation.project.comment_added`. Evidencias: el abrir
  `projects_quotation_comment_attachment_opened.json`; el comentario `projects_quotation_comment_added.json`; la lista
  `projects_quotation_comments_list.json`.
- `ProjectQuotationCommentsApiTests.AFileOfAnotherQuotationCannotBeAttachedOrDownloaded` (**CA-5**): archivo subido y completado en la
  cotización B → `POST /projects/quotations/{A}/comments` con ese `fileId` → 422 `quotation.project.comment_file_invalid`,
  `errors["fileIds[0]"]`; `POST …/{A}/comments/attachments/{fileB}/complete` → 422 lo mismo; `GET …/{A}/comments/attachments/{fileB}/download`
  (con el archivo ya en un comentario de B) → 404 `quotation.project.comment_file_not_found`. Evidencias: el adjuntar
  `projects_quotation_comment_foreign_file_invalid.json`; la descarga `projects_quotation_comment_foreign_file_download_not_found.json`.
- `ProjectQuotationCommentsApiTests.TheDownloadOfOwnFileGivesAFiveMinuteUrl`: el archivo del comentario de A → 200 con `url` (la de
  Storage del R2 en memoria).
- `ProjectQuotationCommentsApiTests.TheSameFileCannotBeInTwoComments`: segundo comentario con el mismo archivo → 422
  `comment_file_invalid` (la traducción de `IX_project_quotation_comment_files_file`).

Cambio: `ProjectQuotationComment`, `IProjectQuotationCommentRepository` y su implementación, `QuotationsDbContext` (dos tablas),
`QuotationsUnitOfWork` (índice), `ProjectQuotationComments`, `ProjectCommentAttachments`, `AddProjectCommentValidator`, las cinco rutas,
regenerar `AddProjectQuotationPlan`.

**Tarea 3.3: `quotationCount` de los roles.** Primero:

- `ProjectRolesHandlerTests.TheListCarriesTheQuotationCountOfEachRole`: el doble de `IProjectRoleQuotationCounts` devuelve `{Desarrollo: 2}`
  → `Desarrollo` con 2 y `Diseño` con 0, con o sin `projects.manage`. La afirmación `QuotationCount == 0` de `WithOnlyReadTheListHasNoRate` se
  ajusta a lo que da el doble.
- `ProjectRoleQuotationCountApiTests.TheRolesCountThePlanQuotationsThatUseThem`: dos cotizaciones con plan que estiman con «Desarrollo» y
  una con «Diseño»; anular una de las de «Desarrollo» → `GET /projects/roles` trae `quotationCount` 1 y 1; otra empresa no cuenta.
  Evidencia: `projects_roles_quotation_count.json`.

Cambio: `IProjectRoleQuotationCounts`, `ListProjectRolesHandler`, `ProjectRoleDto` (comentario), `CountProjectPlansByRoleAsync`,
`ProjectRoleQuotationCounts`, `ProjectsRegistration`.

**Tarea 3.4: purga, sonda de usuarios y coberturas.** Primero:

- `QuotationsTenantDataPurgerTests`: la empresa con una cotización con plan y un comentario con archivo → antes, filas en
  `project_quotation_comments`; después de `PurgeAsync`, en 0; la otra empresa igual; `Tables` declara `project_quotation_comments`.
- `QuotationUserReferenceProbeTests.TheEstimatorAndTheCommentAuthorKeepTheirUser`: un usuario que sólo es estimador de un plan, y otro que
  sólo comentó → `HasReferencesAsync` verdadero.
- `TenantDeletionCoverageTests` (Tenancy.IntegrationTests, filtrada) sigue verde.

Cambio: `QuotationsTenantDataPurger.Tables`, `QuotationUserReferenceProbe`.

**Tarea 3.5: documentación.** Sin prueba nueva (documentación): `README.md` gana «Cotización de proyecto (alcance y horas)» (rutas,
permisos, etapas, `missing`/`allowedActions`, columnas y tablas, migración aditiva, guarda de noviembre, `Approved` y el orden de despliegue
antes de la rebanada 5) y `quotationCount` en «Proyectos (configuración)»; `.claude/rules/quotations-pos-catalog.md` gana la regla de la
guarda de plan con las pruebas que la amarran (`EveryNovemberRouteByIdAnswersPlanRequired`,
`TheNovemberListCustomerHistoryAndExcelLeaveOutPlanQuotations`). Commit `docs(projects):`.

Al cerrar el bloque: unitarias de Quotations, Projects, Storage y Bootstrapper, `ArchitectureTests`, las clases nuevas de integración del
bloque, `ProjectRolesApiTests`, `QuotationsTenantDataPurgerTests`, `TenantDeletionCoverageTests` y la revisión del `Up` de
`AddProjectQuotationPlan` (cuatro `AddColumn` nulas, un `AddCheckConstraint`, dos `CreateTable` e índices).

Cobertura: CA-1 → 2.1; CA-2 → 1.4, 1.5, 1.6; CA-3 → 1.1, 2.1; CA-4 → 2.2, 2.3; CA-5 → 3.2; CA-6 → 1.6; CA-7 → 1.2, 2.5, 2.6. Contrato
sin criterio propio: crear y editar → 1.4; lista y filtros → 1.5; devolver, anular e historial → 2.4; comentarios → 3.2; 412/428 → 1.4, 2.4;
`quotationCount` → 3.3.

Evidencia esperada (28; cada una la deja la prueba nombrada en su tarea):
`projects_quotation_created.json`, `projects_quotation_member_invalid.json`, `projects_quotation_updated.json`,
`projects_quotation_stale_version.json`, `projects_quotation_list.json`, `projects_quotation_detail_reader_without_pricing.json`,
`projects_quotation_list_reader.json`, `projects_quotation_detail_manager_with_pricing.json`,
`projects_quotation_november_route_plan_required.json`, `projects_quotation_november_list_excludes_plan.json`,
`projects_quotation_november_project_still_converts.json`, `projects_quotation_scope_saved_by_estimator.json`,
`projects_quotation_scope_other_reader_forbidden.json`, `projects_quotation_scope_keeps_pricing.json`,
`projects_quotation_scope_role_invalid.json`, `projects_quotation_submit_incomplete.json`, `projects_quotation_submitted.json`,
`projects_quotation_returned_to_estimation.json`, `projects_quotation_voided.json`, `projects_quotation_history.json`,
`quotations_report_summary_approved_slice.json`, `projects_quotation_approved_seeded_detail.json`,
`projects_quotation_comment_attachment_opened.json`, `projects_quotation_comment_added.json`, `projects_quotation_comments_list.json`,
`projects_quotation_comment_foreign_file_invalid.json`, `projects_quotation_comment_foreign_file_download_not_found.json`,
`projects_roles_quotation_count.json`.

## 7. Atajos prohibidos

- Mandar `pricing`, tarifas, sugeridos o precios a quien no tiene `projects.manage` y que la pantalla los esconda; o devolver los campos de
  precio dentro de `scope`.
- Saltarse `ProjectQuotationAccess` en un handler porque la ruta ya tiene política; dejar pasar a cualquier lector por `PUT /scope` porque
  la política es `projects.read`; devolver 404 a otra empresa.
- Referenciar `Modules.Projects.*` desde `Modules.Quotations.Application` (o al revés), o leer `projects.roles` con SQL crudo desde
  Quotations: van por `IProjectRoleDirectory` e `IProjectRoleQuotationCounts`.
- Crear políticas o definiciones nuevas para `projects.read|manage`, o escribir los literales sin la prueba de paridad.
- Cambiar `ProjectScope`, `ProjectPhase` o `ProjectItem` de noviembre, o el `jsonb` `project_scope`.
- Un `QuotationKind` nuevo o reescribir `CK_quotations_kind`.
- Guardar el alcance tal como llega pisando precios, valores o tipos de servicio (CA-3), o aceptar esos campos en el request.
- Poner la guarda de plan sólo en algunas rutas de noviembre, o filtrar la lista de noviembre en el handler y no en `FilteredQuery` (el
  Excel y el histórico quedarían afuera).
- Armar el 422 de `scope_incomplete` (o cualquier status) a mano en el handler o el endpoint; capturar `PostgresException` en Application;
  traducir `23505` sin mirar el nombre del índice.
- Validar sólo en el dominio o sólo en el validador: el validador da el campo, el dominio la regla.
- Subir la versión de la cotización al comentar, o meter los comentarios en el `jsonb` del plan.
- Adjuntar un archivo sin comprobar en Storage que es de esta cotización y está disponible, o descargar sin comprobar que un comentario de
  esta cotización lo nombra.
- Duplicar la lectura del historial o `TryParseVersion` en el archivo nuevo en vez de extraer y reusar.
- Copiar las reglas de adjuntos de Soporte sin dejarlas en un solo lugar del módulo (`ProjectCommentAttachmentRules`).
- Avisar al líder desde el handler (llamada directa a Notifications) en vez de por el outbox, o sin `dedupeKey`.
- Un `Up` con `UPDATE`, `DELETE`, `DROP` o conversión de columnas, o dejar en la rama más de una migración nueva.
- Olvidar `project_quotation_comments` en `QuotationsTenantDataPurger.Tables` o el estimador y el autor en `QuotationUserReferenceProbe`.
- Pruebas que sólo miran el status HTTP de una escritura sin afirmar lo guardado, el historial, el evento o la auditoría.
- Dobles de clases propias en las pruebas de integración (Storage, roles y membresías se siembran de verdad); en las unitarias sólo se
  doblan los puertos del módulo, como en las pruebas vecinas.
- Evidencia tomada a mano.
- Datos reales en un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- La partición de los archivos de Application (un caso de uso por archivo es la guía, no un mandato) sin cambiar los nombres públicos.
- Los textos de los mensajes, del historial (`Edited` de la cabecera, `ScopeSubmitted`, `ReturnedToEstimation`) y de las excepciones, en
  español y tuteando, sin repetir el valor enviado.
- La expresión exacta de `jsonb_path_query` de `CountProjectPlansByRoleAsync` y cómo siembran las pruebas los precios en el `jsonb`
  (`jsonb_set` o reescribir el documento), siempre sobre la forma camelCase que serializa el `DbContext`.
- Si `SearchProjectPlansAsync` arma la consulta con LINQ o con SQL, mientras use el escapado de `LikePattern` y filtre `tenant_id`.
- Cómo arma cada prueba el `HttpRequestMessage` para `ApiEvidence` y qué columnas mínimas usa el SQL que pone `Approved` o `Pricing`
  (los espejos y el `jsonb` deben quedar coherentes).
- Pasar también `OrderEndpoints`, `CarrierEndpoints` y `OrdersExportLayoutEndpoints` a `QuotationsIfMatch`, en un commit `refactor:` aparte,
  sólo si no amplía el riesgo de la rama.
- El generador de los ids de comentario (`Guid.CreateVersion7()` como el resto).
- Notas para el cierre (comentario de la tarjeta y handoff al frontend): las decisiones D-1 a D-21 con su motivo; la decisión abierta de
  las plantillas del estimador; el glosario del cierre registra los siete términos con `ProjectPlanScope` para el Alcance; las claves de
  `errors` salen en camelCase (`phases[0].items[0].estimates[0].roleId`); el `Up` de `AddProjectQuotationPlan` sólo agrega (se informa al
  owner antes del merge); orden de despliegue: esta versión en producción antes que la rebanada 5.
