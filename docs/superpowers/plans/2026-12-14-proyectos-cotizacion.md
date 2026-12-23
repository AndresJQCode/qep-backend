# Proyectos, entrega 1: la cotización — plan de implementación (backend)

> **Histórico (2026-12-22).** Plan ya ejecutado: las seis rebanadas están en `develop`. Las casillas sin marcar no son trabajo
> pendiente. Si algo de aquí difiere del código, manda el código.

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development to implement this plan. En este repo se
> ejecuta **por bloques** (`CLAUDE.md`, «Ejecución de planes»): un implementador y una revisión por bloque, un commit por tarea, un
> gate por rebanada.

**Goal:** Una empresa con el módulo `projects` crea una cotización de proyecto, reparte la estimación, le pone precio y plan de
pagos, y el cliente la aprueba por un enlace o a mano.

**Architecture:** La cotización sigue en `Modules.Quotations`, con un plan nuevo (`ProjectPlan`, jsonb) dentro del agregado
`Quotation`. Nace `Modules.Projects` sólo con la configuración. Quotations, Projects, Support y Notifications se hablan por puertos
que implementa `Bootstrapper` y por eventos del outbox; ningún módulo nuevo referencia a otro.

**Tech Stack:** .NET 10, EF Core sobre PostgreSQL, FluentValidation, xUnit v3, Testcontainers (Kiri en Windows), Typst para el PDF.

**Spec:** `docs/superpowers/specs/2026-12-14-proyectos-cotizacion-design.md`. El spec manda; este plan dice dónde y con qué prueba.

## Global Constraints

- TDD: RED antes que GREEN, con la salida literal. Si el RED es de compilación, la evidencia es el build; no levanta contenedores.
- El `Up` de una migración nunca borra ni reescribe datos. Se revisa cada `Up` antes del merge y se informa al owner.
- `Application` no referencia EF Core ni Npgsql. Los errores de base se traducen en Infrastructure por nombre de índice.
- Otra empresa o sin permiso: 403, nunca 404. Handler y ruta validan los dos el permiso.
- Todo permiso tiene constante **y** política. Sin política el síntoma es 500.
- Auditoría y outbox salen en la misma transacción del cambio.
- Textos visibles en español colombiano, tuteando. Códigos, enums y rutas, en inglés y tal como los fija el spec §6.
- Los `.cs` se editan con la herramienta de edición, no con `Set-Content`. Rutas absolutas del worktree en cada encargo.
- Integración filtrada por nombre de prueba, con `-e DOCKER_HOST=npipe://./pipe/kiri` en Windows. El implementador nunca corre
  `.\scripts\test-feature.ps1`: lo corre quien cierra la rama.
- Cada commit termina con las líneas `Session:` y `Co-Authored-By:` que pase quien lanza.
- `docs/estado.md` no se toca en la rama.
- Un validador nuevo cambia `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: se actualiza en la misma tarea.

## Review Focus

1. **Quien no ve precios los recibe por una ruta lateral** (lista, historial, PDF, respuesta de `PUT /scope`, rutas de noviembre):
   espera no verlos en ninguna. → Tareas 2.5 y 4.4.
2. **Doble clic en «Generar tarea» o reintento por red caída:** espera una sola tarea. → Tarea 3.2.
3. **El líder edita el precio mientras el cliente tiene abierto el enlace y aprueba:** espera que no quede aprobado un precio que
   no leyó. → Tarea 6.3.
4. **Una fase con hitos y valores se borra o cambia:** espera que el error diga qué falta, no un 500 ni un total viejo. → Tareas
   2.2 y 4.2.
5. **El proveedor de correo falla o tarda:** espera poder reintentar, sin una cotización «enviada» que nadie recibió. → Tarea 6.2.

## Orden, ramas y despliegue

Una rama por rebanada, desde `develop` con la anterior ya mergeada. La rebanada 1 sigue en `feature/proyectos-cotizacion`, que ya
trae el spec y este plan; las demás, `feature/proyectos-<tema>`. La rebanada 2 tiene que estar en producción antes que la 5.

Comandos, con `<M>` el módulo y `<F>` el filtro de la tarea:

```powershell
dotnet test tests/Modules/<M>/Modules.<M>.UnitTests --filter "FullyQualifiedName~<F>"
dotnet test tests/Modules/<M>/Modules.<M>.IntegrationTests --filter "FullyQualifiedName~<F>" -e DOCKER_HOST=npipe://./pipe/kiri
dotnet test tests/ArchitectureTests/ArchitectureTests
dotnet ef migrations add <Nombre> --project src/Modules/<M>/Modules.<M>.Infrastructure --context <M>DbContext
```

**Ciclo de cada tarea**, que no se repite abajo:

- [ ] Escribir las pruebas nombradas.
- [ ] Correrlas con su filtro y verlas fallar por lo esperado.
- [ ] Implementar lo mínimo, con las firmas de «Produces».
- [ ] Correrlas y verlas pasar.
- [ ] Commit con el mensaje indicado.

Abreviaturas de ruta: `P/X` = `src/Modules/Projects/Modules.Projects.X`, `Q/X` = `src/Modules/Quotations/Modules.Quotations.X`,
`S/X` = `src/Modules/Support/Modules.Support.X`, `B/` = `src/Bootstrapper/`.

---

## Rebanada 1 — Configuración

Bloque A: 1.1 y 1.2. Bloque B: 1.3 y 1.4.

### Tarea 1.1: el módulo `Projects`, vacío y cableado

**Files**
- Create: `P/Domain`, `P/Application`, `P/Infrastructure` y `P/Api`, copiando la forma de `src/Modules/Suppliers/`: `ProjectsDbContext`
  (esquema `projects`), `ProjectsDbContextFactory`, `ProjectsOutboxMessage`, `ProjectsUnitOfWork`, `ProjectsAuditPublisher`,
  `ProjectsDatabaseInitializer`, `ProjectsInfrastructureExtensions`, `ProjectsAuthorization`, `ProjectsPermissions`,
  `ProjectsDomainException`, `ProjectsTenantDataPurger`.
- Create: `B/Registration/ProjectsRegistration.cs`, `tests/ArchitectureTests/ArchitectureTests/ProjectsLayerTests.cs`,
  `tests/Modules/Projects/{Modules.Projects.UnitTests,Modules.Projects.IntegrationTests}` con `ProjectsApiHarness.cs`.
- Modify: `Backend.slnx`, `src/Api/{Api.csproj,Program.cs}`, `B/{Bootstrapper.csproj,QepServiceCollectionExtensions.cs}`,
  `B/Registration/AuthorizationRegistration.cs`, `src/Modules/Authorization/Modules.Authorization.Application/PermissionVocabulary.cs`
  (`["Projects"] = "Proyectos"`), `tests/ArchitectureTests/ArchitectureTests/{ArchitectureTests.csproj,CompositionRootTests.cs}`,
  `src/Api/ApiExceptionHandler.cs` si `ProjectsDomainException` no cae en el mapeo común a 422.

**Interfaces — Produces**

```csharp
public static class ProjectsPermissions { public const string Read = "projects.read"; public const string Manage = "projects.manage"; }
```

Definiciones con `Category: "Projects"` y `RequiredModules: [ModuleKeys.Projects]`; las dos en `admin`, en ninguna plantilla.

**Pruebas**
- `ProjectsLayerTests`: las reglas de `SuppliersLayerTests`; `ProjectsReferencesNoOtherBusinessModule` niega Quotations, Support,
  Catalog y Siigo.
- `CompositionRootTests.TheProjectsPermissionsRequireTheProjectsModuleAndGoOnlyToAdmin`.

Commit: `feat(projects): add the projects module with its permissions`

### Tarea 1.2: roles con tarifa

**Files**
- Create: `P/Domain/ProjectRole.cs`, `P/Application/{ListProjectRoles,SaveProjectRoles,IProjectRoleRepository,IProjectRoleUsage,ProjectRoleDtos}.cs`,
  `P/Infrastructure/Persistence/ProjectRoleRepository.cs`, `P/Api/ProjectSettingsEndpoints.cs`; migración `InitialProjects`.
- Modify: `B/Registration/ProjectsRegistration.cs` (`IProjectRoleUsage` devuelve 0 por rol hasta la tarea 2.4).

**Interfaces — Produces**

```csharp
public sealed class ProjectRole
{
    public const int NameMaxLength = 80;
    public static ProjectRole Create(Guid id, Guid tenantId, string name, decimal hourlyRate, int position, DateTimeOffset now);
    public void Update(string name, decimal hourlyRate, int position, bool archived, DateTimeOffset now);
}
public sealed record SaveProjectRoleRequest(Guid Id, string? Name, decimal? HourlyRate, bool Archived);
public sealed record SaveProjectRolesRequest(IReadOnlyList<SaveProjectRoleRequest>? Roles);
public sealed record ProjectRoleDto(Guid Id, string Name, decimal? HourlyRate, bool Archived, int QuotationCount);
public interface IProjectRoleUsage { Task<IReadOnlyDictionary<Guid, int>> CountQuotationsAsync(Guid tenantId, CancellationToken ct); }
```

`PUT /roles` recibe la lista entera y la guarda en ese orden. Un rol guardado que falta en el cuerpo es `validation.failed` en
`Roles`: se archiva, no se borra. Índice único `IX_roles_tenant_name` sobre `lower(name)` → `projects.role.name_taken`.

**Pruebas** (`ProjectRolesApiTests`)
- `SavingTheListCreatesRenamesArchivesAndKeepsTheOrder`
- `ADuplicatedNameIgnoringCaseIs422` → `projects.role.name_taken`, también entre dos del mismo cuerpo.
- `AnEmptyNameMarksItsRow` → `errors["Roles[1].Name"]` con «Escribe el nombre del rol.»
- `WithOnlyReadTheRateIsNull`, `WithoutManageSavingIs403`, `AnotherTenantIs403`, `WithTheModuleOffIs403`

Commit: `feat(projects): manage project roles and their hourly rate`

### Tarea 1.3: tipos de servicio

**Files** — Create: `P/Domain/ServiceType.cs`, `P/Application/{ServiceTypes,IServiceTypeRepository,IProjectServiceVariantLookup}.cs`,
`P/Infrastructure/Persistence/ServiceTypeRepository.cs`, `B/ProjectServiceVariantLookup.cs`; migración `AddServiceTypes`.

**Interfaces — Produces**

```csharp
public sealed record ProjectServiceVariantRef(Guid VariantId, Guid ProductId, string Name, string Code, bool IsActiveService, int TaxPercentage, string? TaxKind, string? SiigoCode);
public interface IProjectServiceVariantLookup
{
    Task<IReadOnlyDictionary<Guid, ProjectServiceVariantRef>> FindAsync(Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken ct);
}
public sealed record SaveServiceTypeRequest(string? Name, Guid? VariantId, bool IsDefault);
public sealed record ServiceTypeDto(Guid Id, string Name, Guid ProductId, Guid VariantId, string VariantName, string VariantCode, int TaxPercentage, string? TaxKind, string? SiigoCode, bool IsDefault, bool VariantAvailable, bool Archived);
```

El adaptador lee Catalog y, sólo con el módulo `siigo` prendido, `SiigoVariantLink`. Una variante borrada o inactiva después no rompe
la lista: `VariantAvailable: false`. Índices únicos `IX_service_types_tenant_name` y `IX_service_types_tenant_default` (parcial);
marcar uno por defecto desmarca al otro en la misma transacción.

**Pruebas** (`ServiceTypesApiTests`)
- `TheTaxAndTheSiigoCodeComeFromTheCatalogVariant`, `WithSiigoOffTheCodeIsNull`
- `AVariantThatIsNotAnActiveServiceIs422` → `projects.service_type.variant_invalid`
- `ADuplicatedNameIs422` → `projects.service_type.name_taken`
- `MarkingADefaultUnmarksThePreviousOne`, `AVariantDeactivatedLaterIsListedAsUnavailable`

Commit: `feat(projects): manage service types backed by catalog services`

### Tarea 1.4: plantillas de alcance y purga

**Files**
- Create: `P/Domain/ScopeTemplate.cs`, `P/Application/ScopeTemplates.cs`, `P/Infrastructure/Persistence/ScopeTemplateRepository.cs`;
  migración `AddScopeTemplates`.
- Modify: `ProjectsTenantDataPurger`, `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantDeletionApiTests.cs`
  (`"projects"` en `SalesSources`).

**Interfaces — Produces**

```csharp
public sealed record ScopeTemplateEstimate(Guid RoleId, decimal Hours);
public sealed record ScopeTemplateItem(string Text, string? Detail, IReadOnlyList<ScopeTemplateEstimate> Estimates);
public sealed record ScopeTemplatePhase(string Name, bool Optional, IReadOnlyList<ScopeTemplateItem> Items);
public sealed record ScopeTemplateContent(IReadOnlyList<ScopeTemplatePhase> Phases, IReadOnlyList<ScopeTemplateItem> Items, string? Assumptions, string? Exclusions);
```

Mismos límites del plan (30 fases, 300 ítems). Sin precios: el contrato no los tiene. La lista trae `phaseCount` e `itemCount`.
«Guardar como plantilla» es el mismo `POST`, con el contenido que la pantalla ya tiene.

**Pruebas**
- `ScopeTemplatesApiTests`: `ATemplateKeepsPhasesItemsDetailsAndHours`, `TheListCountsPhasesAndItems`, `MoreThanThirtyPhasesIs422`
- `ProjectsTenantDataPurgerTests.DeletesEveryProjectsTableOfTheTenant`; `TenantDeletionCoverageTests` en verde.

Commit: `feat(projects): manage scope templates and purge the module`

---

## Rebanada 2 — Alcance y horas

Bloque A: 2.1 a 2.3. Bloque B: 2.4 a 2.6.

### Tarea 2.1: `Approved` y sus lectores, sin quien lo escriba

**Files**
- Modify: `Q/Domain/QuotationStatus.cs` (último valor), `Q/Application/{ExportStatusLabels,QuotationListing,QuotationsExportProcessor}.cs`,
  `Q/Infrastructure/Expiration/QuotationExpirationProcessor.cs`, los demás lectores que liste `grep -rn "QuotationStatus\." src`
  (spec §7), `QuotationsReportSource`, `ReportFilterEnums.cs`.
- Modify: Pipeline, `DealQuotationStatus.Approved`, `PipelineEnums`, `PipelineDbContext.cs:186` y migración
  `AllowApprovedDealQuotations` (quita y crea `CK_deal_quotations_status` con `'Approved'`).

**Pruebas** — siembran el estado por SQL, porque nadie lo escribe aún:
- `QuotationsReportSummaryApiTests`: `AnApprovedQuotationHasItsOwnSliceAndEveryOtherStatusStays`
- `QuotationApiTests`: `AnApprovedQuotationIsReadListedAndExportedAsAprobada`, `AnApprovedQuotationIsNotEditableVoidableNorExpired`
- `PipelinePersistenceTests.ASnapshotCanBeApproved`

Commit: `feat(quotations): read the approved status everywhere before anyone writes it`

### Tarea 2.2: el plan en el dominio

**Files**
- Create: `Q/Domain/{ProjectPlan,ProjectPlanPhase,ProjectPlanItem,ProjectPlanLimits,ProjectStage}.cs`, `Q/Domain/Quotation.ProjectPlan.cs`
  (parcial de `Quotation`).
- Modify: `Q/Domain/Quotation.cs`. Test: `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectPlanTests.cs`.

**Interfaces — Produces**

```csharp
public enum ProjectStage { Estimating, Pricing, Ready }
public sealed record ProjectEstimate(Guid RoleId, decimal Hours);
public sealed record ProjectRoleRate(Guid RoleId, string Name, decimal HourlyRate);
public sealed record ProjectPlanItem(Guid Id, string Text, string? Detail, IReadOnlyList<ProjectEstimate> Estimates, Guid? ServiceTypeId, decimal? Value);
public sealed record ProjectPlanPhase(Guid Id, string Name, bool Optional, decimal? Price, IReadOnlyList<ProjectPlanItem> Items);
public sealed record ProjectScopeEdit(IReadOnlyList<ProjectPlanPhase> Phases, IReadOnlyList<ProjectPlanItem> Items, string? Assumptions, string? Exclusions);
public sealed record ProjectPlanHeader(MemberId Lead, MemberId? Estimator, DateOnly? PromisedOn, string? ClientRequest);
public sealed record ProjectPlanProgress(int Phases, int Items, decimal Hours, IReadOnlyDictionary<Guid, decimal> HoursByRole, int ItemsWithoutEstimate);
public sealed record ProjectPlan
{
    public static ProjectPlan Create(string name, IReadOnlyList<ProjectRoleRate> rates);
    public ProjectPlan WithScope(ProjectScopeEdit edit, IReadOnlyDictionary<Guid, ProjectRoleRate> newRates);
    public decimal SuggestedOf(ProjectPlanItem item);
    public IReadOnlyList<string> MissingForPricing();   // "items", "phaseNames", "estimates"
    public ProjectPlanProgress Progress();
}
// Quotation
public static Quotation CreateProjectPlan(/* los parámetros de Create */ ProjectPlanHeader header, ProjectPlan plan);
public bool HasProjectPlan { get; }
public void ReplacePlanScope(ProjectScopeEdit edit, IReadOnlyDictionary<Guid, ProjectRoleRate> newRates, MemberId by, DateTimeOffset now);
public void SubmitScope(MemberId by, DateTimeOffset now);
public void ReturnToEstimation(MemberId by, DateTimeOffset now);
```

`WithScope` conserva por id `Price`, `Value` y `ServiceTypeId` de lo guardado e ignora los del cuerpo. `CreateProjectPlan` fija
`new PriceRounding(2, PriceRoundingMode.Nearest)`; `UsePriceRounding` no hace nada si `HasProjectPlan`. Editar una `Sent` la pasa a
`Draft`.

**Pruebas**
- `ScopeEditKeepsPricesByIdAndIgnoresTheOnesInTheBody`, `TheSuggestedPriceUsesTheSnapshotRate`
- `SubmittingNamesWhatIsMissing` → `quotation.project.scope_incomplete` sin ítems, con fase sin nombre y con un ítem en 0 horas.
- `RemovingAPricedPhaseSendsItBackToPricing`, `TheTenantRoundingRuleNeverChangesAPlan`
- `EditingASentPlanGoesBackToDraftAndKeepsTheStage`, `ADuplicatedItemIdIs422`

Commit: `feat(quotations): add the project plan to the quotation aggregate`

### Tarea 2.3: columnas, crear y editar el alcance

**Files**
- Create: `Q/Application/Projects/{ProjectQuotationPermissions,IProjectCatalogLookup,IProjectQuotationMembers,CreateProjectQuotation,UpdateProjectQuotation,SaveProjectScope,SubmitProjectScope,ReturnProjectToEstimation,ProjectPlanContract,ProjectQuotationComposer,ProjectQuotationAccess}.cs`,
  `Q/Api/ProjectQuotationEndpoints.cs`, `B/{ProjectCatalogLookup,ProjectQuotationMembers}.cs`; migración `AddProjectPlans`.
- Modify: `Q/Infrastructure/Persistence/{QuotationsDbContext,QuotationLifecycleEventPublisher}.cs`, el registro de Quotations en
  `B/Registration/`, `CompositionRootTests.cs`.

**Interfaces — Produces**

```csharp
public static class ProjectQuotationPermissions { public const string Read = "projects.read"; public const string Manage = "projects.manage"; }
public sealed record ProjectServiceTypeRef(Guid Id, string Name, Guid VariantId, Guid ProductId, int TaxPercentage, bool IsAvailable);
public interface IProjectCatalogLookup
{
    Task<IReadOnlyList<ProjectRoleRate>> ListActiveRolesAsync(Guid tenantId, CancellationToken ct);
    Task<IReadOnlyDictionary<Guid, ProjectRoleRate>> FindRolesAsync(Guid tenantId, IReadOnlyCollection<Guid> ids, CancellationToken ct);
    Task<IReadOnlyDictionary<Guid, ProjectServiceTypeRef>> FindServiceTypesAsync(Guid tenantId, IReadOnlyCollection<Guid> ids, CancellationToken ct);
}
public sealed record ProjectQuotationGrants(bool CanRead, bool CanManage, bool IsEstimator);
// ProjectQuotationAccess
public Task<ProjectQuotationGrants> ResolveAsync(Quotation quotation, CancellationToken ct);
```

Eventos: `quotations.project-quotation.estimation-started.v1`, `quotations.project-quotation.scope-submitted.v1` y
`quotations.project-quotation.returned-to-estimation.v1`, con `{ tenantId, quotationId, quotationNumber, projectName, estimationTaskId,
leadMemberId, actorMemberId, occurredAt }`. El primero sale en el guardado que pasa el plan de 0 horas a tener horas.
`POST /quotations` reutiliza la numeración y las partes de `CreateQuotationHandler`.

**Pruebas** (`ProjectPlanQuotationsApiTests`)
- `CreatingOpensItInEstimationWithTheActiveRoles`
- `ALeadWhoCannotManageIs422` → `quotation.project.member_invalid`
- `TheEstimatorEditsTheScopeWithOnlyRead`, `AReaderWhoIsNotTheEstimatorIs403`
- `AStaleVersionIs412`, `SubmittingPublishesOneEventForTheLead`
- `AnArchivedRoleAlreadyInThePlanIsStillAccepted`, `AnUnknownRoleIs422` → `quotation.project.role_invalid`
- `CompositionRootTests.TheProjectQuotationPermissionsAreTheOnesOfTheProjectsModule`

Commit: `feat(quotations): create project quotations and edit their scope`

### Tarea 2.4: lista, detalle, historial y uso de roles

**Files**
- Create: `Q/Application/Projects/{ListProjectQuotations,GetProjectQuotation,ListProjectQuotationHistory}.cs`, `B/ProjectRoleUsage.cs`
  (reemplaza el de 1.2).
- Modify: `Q/Infrastructure/Persistence/QuotationRepository.cs`.

`ProjectQuotationDto`: cabecera, `stage`, `status`, `scope`, `pricing` (`null` sin `projects.manage`), `progress`, `missing[]`,
`allowedActions[]`, `tasksAvailable` (`false` hasta la rebanada 3), `version`. Filtros de la lista: `search`, `stage`, `status`,
`leadMemberId`, `page`, `pageSize`.

**Pruebas** (`ProjectPlanQuotationsApiTests`): `TheListFiltersByStageAndCarriesProgress`,
`TheDetailNamesWhatIsMissingAndWhatCanBeDone`, `TheUsageCountsQuotationsWithThatRole`, `AnotherTenantIs403`.

Commit: `feat(quotations): list and read project quotations`

### Tarea 2.5: cerrar las rutas de noviembre a un plan

**Files**
- Create: `Q/Application/ProjectPlanGuard.cs`.
- Modify: los handlers que llaman `ProjectModuleGuard.EnsureAsync`, `QuotationListing.cs`, `ListQuotationHistory.cs`,
  `QuotationsExportProcessor.cs`, `QuotationRepository.cs` (`project_plan IS NULL`).

**Interfaces — Produces:** `ProjectPlanGuard.EnsureNone(Quotation quotation)` → `quotation.project.plan_required`.

**Pruebas** (`ProjectPlanIsolationApiTests`)
- `EveryNovemberRouteRejectsAPlan`: `Theory` con detalle, historial, guardar, ítems, cliente, enviar, marcar enviada, convertir y su
  vista previa, PDF y anular.
- `TheNovemberListHistoryAndExportDoNotCarryPlans`
- `AReaderNeverReceivesAPrice`: recorre las rutas `GET` y la respuesta de `PUT /scope` con sólo `projects.read`, y busca en el JSON la
  tarifa y el precio sembrados con un valor único.
- `ProjectQuotationsApiTests` y `ProjectOrdersApiTests` siguen verdes sin cambios.

Commit: `feat(quotations): keep project plans out of the november routes`

### Tarea 2.6: comentarios con adjuntos y aviso al líder

**Files**
- Create: `Q/Domain/ProjectQuotationComment.cs`, `Q/Application/Projects/{ProjectQuotationComments,IProjectCommentFiles}.cs`,
  `B/ProjectCommentFiles.cs`, `src/Modules/Notifications/Modules.Notifications.Infrastructure/InApp/ProjectsInAppConsumer.cs`;
  migración `AddProjectQuotationComments`.
- Modify: `FileOwnerType` (`ProjectComment`, con el siguiente número libre), `FileOwnerModules` (exige `projects`),
  `InAppNotificationKind` (`ProjectScopeSubmitted`), el purgador de Quotations.

El flujo de subida es el de las notas de Soporte (`OpenNoteAttachment`, `CompleteNoteAttachment`, `GetNoteFileDownload`), con sus
tipos y tamaño: abrir, `PUT` prefirmado, completar, comentar con `fileIds`. `POST /files` no acepta el dueño nuevo. Un archivo de otra
cotización o de otra persona: `quotation.project.comment_file_invalid`. La nota de «Devolver a estimación» entra como comentario.

**Pruebas**
- `ProjectQuotationCommentsApiTests`: `ACommentKeepsItsAuthorOrderAndFiles`, `AFileOfAnotherQuotationIs422`,
  `AFileOfAnotherTenantCannotBeDownloaded`, `ReturningWithANoteLeavesAComment`
- `InAppProjectsTests`: `TheLeadIsToldOnceWhenTheScopeIsSubmitted`, `ALeadWhoSubmitsItIsNotTold`
- La prueba del purgador de Quotations, con la tabla nueva.

Commit: `feat(quotations): comment project quotations and tell the lead when the scope is ready`

---

## Rebanada 3 — Tareas

Un bloque: 3.1 a 3.3.

### Tarea 3.1: el origen en una tarea de Soporte

**Files**
- Create: `S/Domain/SupportTaskOrigin.cs`, `S/Application/{InternalTaskCreation,ISupportOriginTasks,SupportOriginTasks}.cs`.
- Modify: `SupportTicket.cs` (`CreateInternal` recibe `SupportTaskOrigin? origin`), `CreateTask.cs` (el armado sale a
  `InternalTaskCreation`, que comparten el handler y el puerto), `SupportDtos.cs` (`Origin` en detalle y bandeja),
  `Tickets/SupportTicketDtoComposer.cs`, `SupportDbContext.cs`; migración `AddTaskOrigin`.

**Interfaces — Produces**

```csharp
public sealed record SupportTaskOrigin(string Kind, Guid Id, string Label, Guid RequestId);   // Kind = "ProjectQuotation"
public sealed record SupportTaskOriginDto(string Kind, Guid Id, string Label);
public sealed record CreateOriginTask(Guid TenantId, string Subject, string Description, Guid AssigneeMemberId, DateOnly? DueOn, SupportTaskOrigin Origin);
public sealed record SupportOriginTask(Guid Id, string Number, string Subject, SupportTicketStatus Status, Guid? AssigneeMemberId, DateOnly? DueOn, DateTimeOffset? ResolvedAt);
public interface ISupportOriginTasks
{
    Task<SupportOriginTask> CreateAsync(CreateOriginTask request, CancellationToken ct);
    Task<IReadOnlyList<SupportOriginTask>> ListAsync(Guid tenantId, string originKind, Guid originId, CancellationToken ct);
    Task<Guid?> FindAssigneeAsync(Guid tenantId, Guid taskId, CancellationToken ct);
}
```

Columnas `origin_kind`, `origin_id`, `origin_label`, `origin_request_id`; índices `IX_tickets_tenant_origin` y el único
`IX_tickets_tenant_origin_request`. `POST /tasks` no acepta origen: sólo lo pone el puerto. El puerto no exige `support.task.use` a
quien crea: ya lo autorizó la cotización con `projects.manage`.

**Pruebas** (`SupportTaskOriginApiTests`): `AnOriginTravelsInTheDetailAndTheInbox`, `TheSameRequestIdReturnsTheSameTask`,
`AnAssigneeWhoCannotUseTasksIs422`, `ATaskWithoutOriginIsUnchanged`.

Commit: `feat(support): let an internal task point at what it is for`

### Tarea 3.2: generar y listar tareas desde la cotización

**Files**
- Create: `Q/Application/Projects/{IProjectQuotationTasks,ProjectQuotationTasks}.cs`, `B/ProjectQuotationTasks.cs`.
- Modify: `ProjectQuotationAccess.cs`, `ProjectQuotationEndpoints.cs`.

**Interfaces — Produces**

```csharp
public sealed record CreateProjectTaskRequest(Guid? ClientRequestId, string? Title, string? Detail, Guid? AssigneeMemberId, DateOnly? DueOn, bool IsEstimation);
public sealed record NewProjectTask(Guid TenantId, Guid QuotationId, string QuotationLabel, Guid RequestId, string Title, string Detail, Guid AssigneeMemberId, DateOnly? DueOn);
public sealed record ProjectTaskDto(Guid Id, string Number, string Title, Guid? AssigneeMemberId, string? AssigneeName, DateOnly? DueOn, string State, DateTimeOffset? DoneAt, bool IsEstimation);   // State: Pending | InProgress | Done
public interface IProjectQuotationTasks
{
    Task<bool> AreAvailableAsync(Guid tenantId, CancellationToken ct);
    Task<ProjectTaskDto> CreateAsync(NewProjectTask task, CancellationToken ct);
    Task<IReadOnlyList<ProjectTaskDto>> ListAsync(Guid tenantId, Guid quotationId, CancellationToken ct);
    Task<IReadOnlyList<ProjectTaskAssignee>> ListAssigneesAsync(Guid tenantId, CancellationToken ct);
    Task<Guid?> FindAssigneeAsync(Guid tenantId, Guid taskId, CancellationToken ct);
}
public sealed record ProjectTaskAssignee(Guid MemberId, string Name);   // puede usar tareas y tiene projects.read
```

`GET /tasks` trae `{ tasks[], assignees[] }`. `IsEstimation` guarda `estimation_task_id` después de crear; si esa segunda transacción
falla, el reintento con el mismo `ClientRequestId` la completa. Una segunda tarea de estimación viva es `validation.failed` en
`IsEstimation`.

**Pruebas** (`ProjectQuotationTasksApiTests`)
- `GeneratingATaskShowsItInTheQuotationAndInTareas`, `RetryingTheSameRequestLeavesOneTask`
- `ReassigningTheEstimationTaskMovesTheAccess`: el anterior 403, el nuevo 200.
- `AnAssigneeWithoutProjectsReadIs422` → `quotation.project.member_invalid`
- `WithoutDetailTheQuotationIsNamed`
- `WithSupportOffCreatingIs422AndTheQuotationStillWorks` → `quotation.project.tasks_unavailable`

Commit: `feat(quotations): generate support tasks from a project quotation`

### Tarea 3.3: la tarea de estimación se mueve sola

**Files**
- Create: `S/Infrastructure/Messaging/{ProjectQuotationEventsProcessor,ProjectQuotationEventsWorker}.cs`,
  `S/Infrastructure/Persistence/SupportInboxMessage.cs`, `S/Application/OriginTaskProgress.cs`; migración `AddSupportInbox`.
- Modify: el purgador de Support.

Modelo: `QuotationsWmsEventsProcessor`. Escucha `DoorbellQueues.Outbox` y pregunta `ITenantDeletionState` sin caché.

**Interfaces — Consumes:** los tres eventos de la tarea 2.3. `estimation-started`: `New` → `Open`. `scope-submitted`: → `Resolved`.
`returned-to-estimation`: `Resolved` → `Open`. En `Closed`, o sin `estimationTaskId`, no hace nada.

**Pruebas** (`ProjectQuotationEventsTests`): `TheFirstSavePutsItInProgress`, `SubmittingResolvesIt`, `ReturningReopensIt`,
`AClosedTaskStaysClosed`, `ARepeatedEventChangesNothing`, `ATenantBeingDeletedIsLeftAlone`.

Commit: `feat(support): follow the estimation of a project quotation`

---

## Rebanada 4 — Precio y pagos

Bloque A: 4.1 y 4.2. Bloque B: 4.3 y 4.4.

### Tarea 4.1: precio, reparto y líneas

**Files**
- Create: `Q/Domain/{ProjectPlanPricing,ProjectPlanLines,ProjectSupport,ProjectMilestone}.cs`.
- Modify: `ProjectPlan.cs`, `Quotation.ProjectPlan.cs`, `Quotation.cs` (cambio de moneda o empresa, cerca de la línea 1097),
  `Q/Application/QuotationPricingRecalculation.cs`.

**Interfaces — Produces**

```csharp
public enum ProjectBillingMode { Fixed, Executed }
public enum ProjectMilestoneTrigger { Approval, PhaseDelivery, Closing, Date }
public enum ProjectMilestoneUnit { Percent, Amount }
public sealed record ProjectMilestone(Guid Id, string Name, ProjectMilestoneTrigger Trigger, Guid? PhaseId, DateOnly? Date, ProjectMilestoneUnit Unit, decimal Amount);
public sealed record ProjectServiceTypeSnapshot(Guid Id, string Name, Guid VariantId, Guid ProductId, int TaxPercentage);
public sealed record ProjectSupport(int Days, decimal? Price, Guid? ServiceTypeId);
public sealed record ProjectPhasePrice(Guid PhaseId, bool Optional, decimal? Price);
public sealed record ProjectItemPrice(Guid ItemId, Guid? ServiceTypeId, decimal? Value);
public sealed record ProjectPricingEdit(ProjectPricingMode Mode, decimal? GlobalPrice, Guid? DefaultServiceTypeId, ProjectBillingMode BillingMode,
    IReadOnlyList<ProjectRoleRate> Rates, IReadOnlyList<ProjectPhasePrice> Phases, IReadOnlyList<ProjectItemPrice> Items,
    ProjectSupport Support, IReadOnlyList<ProjectMilestone> Milestones);
public sealed record ProjectPlanLine(Guid VariantId, Guid ProductId, decimal Base, int TaxPercentage);
public static IReadOnlyList<decimal> ProjectPlanPricing.Distribute(decimal price, IReadOnlyList<decimal> suggested);
public static IReadOnlyList<ProjectPlanLine> ProjectPlanLines.Build(ProjectPlan plan, IReadOnlySet<Guid> acceptedOptionalPhaseIds);
public void ApplyPlanPricing(ProjectPricingEdit edit, IReadOnlyList<ProjectServiceTypeSnapshot> services, MemberId by, DateTimeOffset now);   // Quotation
```

`Distribute` redondea a dos decimales y deja el residuo en el último; con suma 0, partes iguales. La línea entra con precio unitario
`Round(Base × (1 + tasa efectiva), 2)`, con la tasa efectiva que hoy calcula `QuotationItem`.

**Pruebas** (`ProjectPlanPricingTests`)
- `TheCanvasPlanAddsUp`: total 68.000.000, con opcional 77.500.000, gravado 7.000.000, exento 61.000.000, IVA 1.330.000, con IVA
  69.330.000.
- `TheLineBaseIsExactlyTheWrittenValue`: `Theory` con COP, USD y EUR; tasas 0, 5, 19 y 21; valores 0,01, 1, 333.333,33 y 68.000.000.
- `TwoServiceTypesOfTheSameVariantShareALine`, `SupportWithPriceAddsToItsLine`, `WithoutVatTheLineIsTheValue`
- `ChangingTheCurrencyRebuildsTheLinesFromThePlan`, `AZeroSuggestionSplitsInEqualParts`, `ItemsThatDoNotAddUpMarkTheirPhase`
- `AGlobalPlanAdmitsNoOptionalPhase`, `APerPhasePlanAdmitsNoLooseItem`

Commit: `feat(quotations): price a project plan before taxes`

### Tarea 4.2: plan de pagos

**Files** — Create: `Q/Domain/ProjectMilestoneAllocation.cs`.

**Interfaces — Produces**

```csharp
public sealed record ProjectMilestoneAmount(Guid Id, string Name, decimal Base, decimal TaxableBase, decimal ExemptBase, decimal TaxAmount);
public static IReadOnlyList<ProjectMilestoneAmount> ProjectMilestoneAllocation.Allocate(ProjectPlan plan, IReadOnlySet<Guid> acceptedOptionalPhaseIds, bool chargesVat);
```

El algoritmo es el del spec §5: una bolsa de base por tasa; primero los montos atados a una fase, después los demás montos, después los
porcentajes en orden; el último toma el resto, base e IVA. El soporte y las fases opcionales aceptadas van aparte, con su propio hito.

**Pruebas** (`ProjectMilestoneAllocationTests`)
- `FortyThirtyThirty`: 27.200.000, 20.400.000 y 20.400.000; IVA 532.000, 399.000 y 399.000.
- `AFixedPhaseAndTheRestByPercentNeverExceedTheDocumentVat`: fase 1 por 12.000.000 y 82,35 %; bases 12.000.000 y 56.000.000; IVA
  760.000 y 570.000.
- `ThePartsAlwaysAddUpToTheDocument`: 500 planes generados con semilla fija; bases e IVA suman exacto y ninguno es negativo.
- `PercentsThatDoNotAddUpMarkMilestones` (40/30/29), `AMilestoneOfAMissingOrOptionalPhaseMarksIt`, `ExecutedOnlyAdmitsAnAdvance`
- `AnAcceptedOptionalPhaseAddsItsOwnMilestoneAndMovesNoOther`

Commit: `feat(quotations): split a project plan into milestones with their own taxes`

### Tarea 4.3: rutas de precio y etapa «Lista para enviar»

**Files**
- Create: `Q/Application/Projects/{SaveProjectPricing,PreviewProjectPricing,MarkProjectReady,SaveProjectClientView}.cs`.
- Modify: `ProjectPlanContract.cs`, `ProjectQuotationComposer.cs`, `ProjectQuotationEndpoints.cs`.

`pricing` de la respuesta: modo, servicio por defecto, tarifas, precio y sugerido por fase e ítem, hitos con base e IVA, soporte,
`totals { base, taxableBase, exemptBase, tax, total, totalWithOptional, suggested }`, `billingAccount` y `validUntil`. La vista previa
usa el mismo cuerpo y los mismos cálculos, y no escribe.

**Pruebas** (`ProjectPricingApiTests`)
- `SavingReturnsWhatThePreviewShowed`, `TheEstimatorCannotPrice`
- `PricingInEstimationIs422` → `quotation.project.stage_invalid`
- `ReadyNamesWhatIsMissing` → `quotation.project.pricing_incomplete`; `missing[]` usa `billingAccount`, `validUntil`, `prices`,
  `services` y `milestones`.
- `AnUnavailableServiceTypeIs422` → `quotation.project.service_type_invalid`
- `PricesInAnotherCurrencyMarkPricesCurrency`: cambiar a una empresa en USD con precios en COP no guarda nada.
- `ARoleRateChangedInSettingsDoesNotMoveTheQuotation`

Commit: `feat(quotations): save and preview the pricing of a project`

### Tarea 4.4: vista del cliente y PDF

**Files**
- Create: `Q/Application/Projects/{ProjectClientView,ExportProjectQuotationPdf}.cs`.
- Modify: `QuotationPdfDocument.cs`, `QuotationPdfDocumentMapper.cs`, `QuotationPdfSections.cs` (huella), `QuotationPdfProvider.cs`,
  `Q/Infrastructure/Pdf/quotation.typ` (sección «Alcance», líneas 450 a 475).

**Interfaces — Produces:** `ProjectClientViewDto ProjectClientView.Build(Quotation quotation, string tenantName, string? logoUrl, string customerName)`.
La usan la pantalla 5, el PDF y la página pública de la rebanada 6.

**Pruebas**
- `ProjectClientViewTests`: `HidesPhasePricesAndHoursWhenAsked`, `NeverCarriesRatesSuggestionsCommentsNorTheRequest`
- `QuotationPdfSectionsTests.TheFingerprintOfAQuotationWithoutAPlanDoesNotChange`
- `PdfContentApiTests.APlanPrintsPhasesMilestonesSupportAndAssumptions`, `ProjectPricingApiTests.AReaderCannotExportThePdf`

Commit: `feat(quotations): show the client view of a project and print it`

---

## Rebanada 5 — Aprobar a mano

Un bloque: 5.1 y 5.2. **No se despliega antes que la rebanada 2.**

### Tarea 5.1: aprobar

**Files**
- Create: `Q/Application/Projects/ApproveProjectQuotation.cs`.
- Modify: `Quotation.ProjectPlan.cs`, `ProjectPlan.cs` (`ApprovedMilestones`, `AcceptedOptionalPhaseIds`),
  `IQuotationLifecycleEventPublisher.cs` y su implementación, `ProjectQuotationEndpoints.cs`; migración `AddProjectApproval`.

**Interfaces — Produces**

```csharp
public enum ProjectApprovalChannel { Link, Phone, Meeting, WhatsApp, Email, Other }
public void ApproveProject(ProjectApprovalChannel channel, IReadOnlySet<Guid> acceptedOptionalPhaseIds, DateTimeOffset approvedAt, MemberId? recordedBy, DateTimeOffset now);   // Quotation
void PublishProjectApproved(Quotation quotation, DateTimeOffset occurredAt);   // quotations.project-quotation.approved.v1, campos de sent.v1
public sealed record ApproveProjectQuotationRequest(DateOnly? ApprovedOn, string? Channel, IReadOnlyList<Guid>? AcceptedOptionalPhaseIds);
```

**Pruebas** (`ProjectApprovalApiTests`)
- `ApprovingFromReadyAndFromSentFreezesTheMilestones`
- `AcceptingThePhaseAddsItsMilestone`: base total 77.500.000.
- `ApprovingUsesTheSnapshotAfterTheCatalogTaxChanged`, `ApprovingCreatesNoOrder` (cuenta `quotations.orders`)
- `TwoApprovalsAtOnceLeaveOne` (la otra, 412), `AnApprovedQuotationCannotBeEditedVoidedNorConverted`
- `AFutureDateMarksItsField`, `LinkIsNotAChannelForAPerson`: `validation.failed` en `ApprovedOn` y en `Channel`.

Commit: `feat(quotations): approve a project quotation by hand`

### Tarea 5.2: el negocio se gana

**Files** — Modify: `src/Modules/Pipeline/Modules.Pipeline.Application/QuotationEvents.cs`,
`src/Modules/Pipeline/Modules.Pipeline.Domain/DealQuotation.cs`,
`src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Messaging/QuotationEventsProcessor.cs` (`ApprovedEvent`).

**Interfaces — Produces:** `QuotationEventApplier.ApplyApprovedAsync(QuotationFact fact, DateTimeOffset now, CancellationToken ct)`.
Comparte el camino de `converted`, deja la foto en `Approved` sin pedido y gana el negocio. Un `sent` tardío no pisa una `Approved`.

**Pruebas** (`QuotationEventsWorkerTests`): `AnApprovedProjectWinsItsDealWithoutAnOrder`, `AnApprovalWithoutASnapshotCreatesAndWins`,
`ALateSentDoesNotUndoAnApproval`, `ARepeatedApprovalChangesNothing`.

Commit: `feat(pipeline): win the deal of an approved project quotation`

---

## Rebanada 6 — Correo y enlace del cliente

Un bloque: 6.1 a 6.3. Lleva `security-review` al cerrar.

### Tarea 6.1: el enlace

**Files**
- Create: `Q/Domain/ProjectApprovalLink.cs`,
  `Q/Application/Projects/{ProjectApprovalTokens,IProjectApprovalLinkRepository,IProjectApprovalUrls}.cs`,
  `Q/Infrastructure/Persistence/ProjectApprovalLinkRepository.cs`, `B/ProjectApprovalUrls.cs`; migración `AddProjectApprovalLinks`.
- Modify: el purgador de Quotations.

**Interfaces — Produces:** `ProjectApprovalTokens.NewToken()`, `.HashOf(string)` y `.IsWellFormed(string?)`, con el formato de
`SupportSurveyTokens`; `IProjectApprovalUrls.Compose(string tenantSlug, string token)` →
`{Notifications:AppBaseUrl}/cotizacion/{slug}?token=…`.

**Pruebas**
- `ProjectApprovalTokensTests`: `ATokenHas43CharactersAndItsHashIsStable`, `AMalformedTokenIsRejected`
- `ProjectApprovalLinkTests`: `EditingOrResendingRevokesTheLink`, `VoidingOrApprovingRevokesTheLink`

Commit: `feat(quotations): keep a revocable approval link per sent version`

### Tarea 6.2: enviar por correo

**Files**
- Create: `Q/Application/Projects/{SendProjectQuotation,IProjectQuotationEmail}.cs`, `B/ProjectQuotationEmailSender.cs`,
  `src/Modules/Notifications/Modules.Notifications.Application/ProjectQuotationEmailTemplate.cs`.
- Modify: `Quotation.ProjectPlan.cs`.

**Interfaces — Produces**

```csharp
public sealed record ProjectSendUndo(QuotationStatus Status, DateTimeOffset? SentAt);
public void RevertSend(ProjectSendUndo undo, DateTimeOffset now);   // Quotation
public sealed record ProjectQuotationEmail(string ToAddress, string TenantName, string QuotationNumber, string ProjectName, DateOnly ValidUntil, string ApprovalUrl, string Language);
public interface IProjectQuotationEmail { Task<bool> SendAsync(ProjectQuotationEmail email, CancellationToken ct); }   // false = el proveedor lo rechazó
```

El orden es el del spec §7. El lease se suelta en un `finally`. El idioma sale de `SupportedLanguages.Effective` y en `es-ES` el texto
dice «presupuesto». El log de un fallo lleva sólo el tipo de la excepción.

**Pruebas** (`SendProjectQuotationApiTests`)
- `TheLinkOpensTheVersionThatWasSent`
- `WithoutAnEmailIs422` → `quotation.project.customer_email_required`
- `ARejectedEmailGoesBackAndRevokesTheLink`: 502 `quotation.project.email_failed`, estado anterior, `SendFailed`, sin `sent.v1`; el
  reintento envía.
- `TwoSendsAtOnceSendOne`
- `TheTokenIsNowhereButInTheEmail`: lo busca en la base, el outbox, la auditoría y el log.

Commit: `feat(quotations): email a project quotation with its approval link`

### Tarea 6.3: la página del cliente

**Files**
- Create: `Q/Application/Projects/PublicProjectApproval.cs`, `Q/Api/PublicProjectQuotationEndpoints.cs`, `B/ProjectPublicPaths.cs`
  (`/api/v1/public/projects/`).
- Modify: `B/Csrf/RequireCsrfHeaderMiddleware.cs`, `B/BuyerNoStoreMiddleware.cs`, `RequestFailureCapture`, el registro de limitadores
  con `SharedRateLimitPartitions.FixedWindow` (por IP: 10 por minuto al aprobar y 30 al consultar).

**Interfaces — Consumes:** `ProjectClientView.Build` (4.4), `Quotation.ApproveProject` (5.1), `ProjectApprovalTokens` (6.1).

**Pruebas** (`PublicProjectApprovalApiTests`)
- `TheLookupCarriesOnlyTheClientView`, `TheClientApprovesWithAndWithoutTheOptionalPhase`
- `EveryUnknownTokenIsTheSame404`: mal formado, inexistente, de otra empresa, empresa inactiva y módulo apagado.
- `ARevokedExpiredOrVoidedOneIs409` → `quotation.approval.closed`; `ApprovingTwiceReturnsTheApproved`
- `EditingWhileTheClientHasThePageClosesTheApproval`: abre, el líder guarda el precio, aprobar da 409 y la cotización sigue en `Draft`.
- `APublicApprovalAgainstAManualOneLeavesOne`, `AnUnknownPhaseIdIs422`, `TheRouteNeedsNoCsrfNorSessionAndIsNotCached`
- `ProjectPublicPathsTests` ata el prefijo al grupo, como `SupportPublicPathsTests`.

Commit: `feat(quotations): let the client approve a project quotation from its link`

---

## Cierre de cada rebanada

La sesión que cierra trae `develop`, lee todos los `Up` nuevos, corre `.\scripts\test-feature.ps1`, pide la revisión de sólo lectura y
sigue la skill `cerrar-rama`. En la 1 agrega `.claude/rules/proyectos.md` (dónde viven los permisos, por qué el plan no está en
`project_scope`, quién es el estimador) y su fila en `CLAUDE.md`; en la 2 y la 4 lo completa con el redondeo fijo y el reparto del IVA.
