# Proyectos: crear el proyecto desde la cotización aprobada, listarlo y leer su tablero

Tarjeta 557 — `[backend] Proyectos: crear el proyecto desde la cotización aprobada, listarlo y leer su tablero`. Rama
`feature/projects-from-quotation`, parte de `develop` `5fcf0a17b`. Rebanada 1 de 8 de la entrega 2 de Proyectos.

## 1. Qué y por qué

Pedido de la tarjeta, literal:

> Crear la entidad proyecto (con épicas e historias) a partir de una cotización de proyecto `Approved`, listar los proyectos y leer
> su tablero; agregar el permiso `projects.work` y los miembros elegibles. Es la base de toda la entrega 2.
>
> Contrato aprobado por el owner (2026-12-18, https://trello.com/c/Xz3nDjlk): base `/api/v1/tenants/{tenantId}/projects`.
> - `GET /projects?status=&q=` (`projects.read`): `items[] {id, name, customerName, quotationId?, quotationNumber?, responsibleName,
>   status, storiesDone, storiesTotal, epicsTotal}` y `quotationsWithoutProject[] {id, number, name, customerName}` (cotizaciones de
>   proyecto `Approved` sin proyecto; `null` sin `projects.manage`). `status`: `Active | Paused` (en esta rebanada sólo nace
>   `Active`; `Paused` llega en la 6). `q` busca por nombre del proyecto o del cliente.
> - `GET /projects/quotations/{quotationId}/project-preview` (`projects.manage`): `{quotationNumber, name, customerName,
>   leadMemberId?, epics[] {phaseId, name, stories[] {itemId, title}}, excludedOptionalPhases[] {phaseId, name}}`. Una fase opcional
>   es épica sólo si el cliente la aceptó al aprobar (`AcceptedOptionalPhaseIds`).
> - `POST /projects/from-quotation` (`projects.manage`) `{quotationId, name, responsibleMemberId}` → 201 con el proyecto. Copia el
>   alcance aprobado (sin precios) como alcance cotizado inmutable; una épica por fase incluida (en su orden) y una historia por ítem
>   en `ToDo`, con clave `HU-1…` correlativa por proyecto; cada historia guarda `sourceItemId` y el tipo de servicio del ítem.
> - `GET /projects/{id}` (`projects.read`): `{id, name, status, version, customerId, customerName, quotationId?, quotationNumber?,
>   responsibleMemberId, responsibleName, epics[] {id, name, position, sourcePhaseId?}, stories[] {id, key, epicId?, title, column,
>   assigneeMemberId?, assigneeName?, loggedMinutes, outOfScope}, outOfScopeCount, allowedActions[]}`. `column`: `ToDo | InProgress |
>   InReview | Done`. `loggedMinutes` vale 0 hasta la rebanada 7.
> - `GET /projects/{id}/quoted-scope` (`projects.read`): fases con ítems, supuestos y exclusiones tal como se aprobaron, sin precios
>   ni tarifas. 404 `projects.project.no_quoted_scope` en un proyecto sin cotización.
> - `GET /projects/members` (`projects.read`): `[{memberId, name, email}]` de los miembros activos con `projects.work` o
>   `projects.manage`. Puerto propio con adaptador en Bootstrapper (como `IProjectRoleQuotationCounts`).
> - Permiso nuevo `projects.work` en el catálogo (forma `projects.project`, «Trabajar el tablero»), concedible como los demás
>   (techo de privilegios).
> - Errores: 404 `projects.project.not_found`; 404 `projects.quotation.not_found`; 422 `projects.project.quotation_not_approved`
>   (cotización sin plan o no `Approved`); 409 `projects.project.quotation_has_project`; 422 `projects.project.responsible_not_eligible`
>   (campo `responsibleMemberId`); 422 de validación de `name` (obligatorio, tope 200, campo `name`).
> - Lo que no cambia: la cotización de proyecto, su estado, PDF, enlace y plan de pagos; las rutas de configuración de Proyectos.
>   Projects lee la cotización por un puerto propio (adaptador en Bootstrapper); ningún módulo de negocio referencia a otro.

Criterios de aceptación (copiados de la tarjeta):

1. **CA-1.** Una cotización `Approved` crea su proyecto con una épica por fase incluida y una historia por ítem en `ToDo`, claves
   `HU-1…` en orden; una fase opcional no aceptada no crea épica.
2. **CA-2.** Crear dos veces sobre la misma cotización responde 409 `projects.project.quotation_has_project` (también en carrera:
   índice único por cotización).
3. **CA-3.** Una cotización no aprobada o sin plan responde 422 `projects.project.quotation_not_approved`; un responsable sin
   `projects.work` ni `projects.manage` responde 422 `projects.project.responsible_not_eligible`.
4. **CA-4.** `quotationsWithoutProject` lista las aprobadas sin proyecto y llega `null` sin `projects.manage`; ninguna respuesta
   trae precios, valores ni tarifas.
5. **CA-5.** Editar la cotización después no cambia `quoted-scope`.
6. **CA-6.** Un proyecto de otro tenant responde 404. Auditoría de la creación. `ProjectsLayerTests` en verde.

Fuera de esta rebanada: mover y editar historias (2), historia nueva y épicas (3), proyecto en blanco (4), fase opcional después
(5), pausar (6), tiempo (7), aviso (8).

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesas «6 · Crear proyecto desde la cotización», «7 · Lista de
proyectos» y «8 · Tablero del proyecto» (sólo lectura).
Necesidad: https://trello.com/c/Xz3nDjlk
Evidencia: API

## 2. Diseño

Todo vive en el módulo `Modules.Projects` (Domain → Application → Infrastructure → Api), más dos adaptadores en `Bootstrapper`,
un método nuevo en el repositorio de cotizaciones y una etiqueta en el vocabulario de permisos. `Modules.Projects.Application`
sigue sin referenciar ningún módulo de negocio salvo Tenancy (`ProjectsLayerTests.ApplicationOnlyReferencesTenancyAmongTheBusinessModules`
no cambia y tiene que seguir en verde).

Términos de la tarjeta (todos nuevos; el paso 10 los agrega a `docs/glosario.md`):

- **Proyecto** (`Project`): trabajo que ejecuta el alcance cotizado de una cotización de proyecto aprobada, o uno en blanco.
- **Responsable del proyecto** (`ResponsibleMemberId`): miembro que responde por el proyecto.
- **Épica** (`ProjectEpic`): grupo de historias del tablero; nace de una fase o se crea en el proyecto.
- **Historia** (`ProjectStory`): trabajo concreto del tablero, con clave HU-n por proyecto; nace de un ítem o se agrega. _Evitar:_
  tarea (es de Soporte).
- **Columna** (`StoryColumn`): Por hacer, En progreso, En revisión, Hecho.
- **Alcance cotizado** (`QuotedScope`): copia inmutable, sin precios, del alcance aprobado al crear el proyecto.

Términos que ya existen y se usan: **Cotización de proyecto** (`Quotation` con `ProjectPlan`), **Alcance** (`ProjectPlanScope`),
**Fase** (`ProjectPlanPhase`) e **Ítem** (`ProjectPlanItem`), **Fase opcional** (`Optional`), **Líder** (`Lead`, en el código
`Quotation.AdvisorId`), **Tipo de servicio** (`ServiceType`), **Rol** (`ProjectRole`).

### Dominio (`Modules.Projects.Domain`)

- `QuotedScope.cs`: el alcance cotizado como foto `jsonb`, calco de `ScopeTemplateContent` (igualdad por contenido de las listas,
  `JsonOptions` estático `JsonSerializerDefaults.Web`):

  ```csharp
  public sealed record QuotedEstimate(Guid RoleId, decimal Hours);
  public sealed record QuotedItem(Guid Id, string Text, string? Detail, Guid? ServiceTypeId, IReadOnlyList<QuotedEstimate> Estimates);
  public sealed record QuotedPhase(Guid Id, string Name, bool Optional, bool Accepted, IReadOnlyList<QuotedItem> Items);
  public sealed record QuotedScope(IReadOnlyList<QuotedPhase> Phases, IReadOnlyList<QuotedItem> Items, string Assumptions, string Exclusions)
  {
      public static JsonSerializerOptions JsonOptions { get; }          // Web, como ScopeTemplateContent.JsonOptions
      [JsonIgnore] public IReadOnlyList<QuotedPhase> IncludedPhases     // !Optional || Accepted, en el orden del alcance
      [JsonIgnore] public IReadOnlyList<QuotedPhase> ExcludedOptionalPhases // Optional && !Accepted, en orden
  }
  ```

  Guarda **todas** las fases (las opcionales no aceptadas con `Accepted = false`), los ítems sueltos, supuestos y exclusiones, y las
  horas por rol de cada ítem. **Ningún campo de precio**: `ProjectPlanPhase.Price` y `ProjectPlanItem.Value` no tienen dónde
  caer. Las horas no son precio (el estimador y cualquier lector con `projects.read` ya las ven en la cotización); se guardan porque
  la rebanada 7 (tiempo) las compara con lo registrado. La regla «una fase opcional es épica sólo si se aceptó» vive aquí, en
  `IncludedPhases`, y la usan la vista previa y la creación: una sola fuente.
- `Project.cs`: el agregado, con `ProjectStatus` y el origen:

  ```csharp
  public enum ProjectStatus { Active, Paused }   // Paused existe ya para leer y filtrar (lector antes que escritor); nadie lo escribe hasta la 6
  public sealed record ProjectQuotationOrigin(Guid QuotationId, string QuotationNumber, Guid CustomerId, string CustomerName);
  public sealed class Project
  {
      public const int NameMaxLength = 200;
      public const int CustomerNameMaxLength = 200;   // foto: SnapshotText.Fit, como ServiceVariantSnapshot
      public Guid Id; Guid TenantId; string Name; ProjectStatus Status; Guid CustomerId; string CustomerName;
      public Guid? QuotationId; string? QuotationNumber; Guid ResponsibleMemberId; QuotedScope? QuotedScope;
      public long Version; DateTimeOffset CreatedAt; DateTimeOffset UpdatedAt;
      public IReadOnlyList<ProjectEpic> Epics => _epics;     // campo privado, como LoanInstallment.Segments
      public IReadOnlyList<ProjectStory> Stories => _stories;
      public int OutOfScopeCount => Stories.Count(story => story.OutOfScope);
      public static Project CreateFromQuotation(
          Guid tenantId, string name, Guid responsibleMemberId, ProjectQuotationOrigin origin, QuotedScope scope, DateTimeOffset now);
  }
  ```

  `CreateFromQuotation`: `Id = Guid.CreateVersion7()`, nombre recortado (vacío o más de 200 → `ArgumentException`, la red del
  dominio; el 422 con campo lo da antes el validador), `Status = Active`, `Version = 1`, `QuotedScope = scope`. Una épica por cada
  fase de `scope.IncludedPhases`, `Position` 1..n en ese orden y `SourcePhaseId = phase.Id`. Historias numeradas desde 1 en este
  orden: los ítems de cada fase incluida (en el orden de la fase), después los ítems sueltos (`scope.Items`) con `EpicId = null`.
  Los ítems de una fase no aceptada no crean historia. Cada historia en `StoryColumn.ToDo`, `SourceItemId = item.Id`,
  `ServiceTypeId = item.ServiceTypeId`, `OutOfScope = false`, sin asignado.
- `ProjectEpic.cs`: `Id`, `TenantId`, `ProjectId`, `Name` (tope 200, el de `ProjectPlanLimits.PhaseNameMaxLength`), `Position`
  (desde 1), `SourcePhaseId?`. Constructor interno: sólo el agregado la crea.
- `ProjectStory.cs`: `StoryColumn { ToDo, InProgress, InReview, Done }` y la historia: `Id`, `TenantId`, `ProjectId`, `EpicId?`,
  `Number` (desde 1, por proyecto), `Key => $"HU-{Number}"` (no se mapea), `Title` (tope 2000, el de
  `ProjectPlanLimits.ItemTextMaxLength`, porque nace del texto del ítem), `Column`, `AssigneeMemberId?`, `SourceItemId?`,
  `ServiceTypeId?`, `OutOfScope`, `CreatedAt`, `UpdatedAt`. Los topes repiten los de Quotations porque Projects no lo ve (mismo
  criterio que `ScopeTemplateLimits`).
- `ProjectsErrorCodes.cs`: `QuotationNotApproved = "projects.project.quotation_not_approved"`,
  `ResponsibleNotEligible = "projects.project.responsible_not_eligible"`, `QuotationHasProject = "projects.project.quotation_has_project"`
  (este último lo usan Application, para la comprobación previa, e Infrastructure, para el índice; por eso vive en Domain).

### Aplicación (`Modules.Projects.Application`)

Puertos nuevos en `ProjectsPorts.cs`:

```csharp
public sealed record ProjectListRow(
    Guid Id, string Name, string CustomerName, Guid? QuotationId, string? QuotationNumber, Guid ResponsibleMemberId,
    ProjectStatus Status, int StoriesDone, int StoriesTotal, int EpicsTotal);

/// Todo método recibe tenantId.
public interface IProjectRepository
{
    /// Sin seguimiento, de la más nueva a la más vieja (CreatedAt desc, Id desc). search: ILIKE sin comodines sobre name o customer_name.
    Task<IReadOnlyList<ProjectListRow>> ListAsync(Guid tenantId, ProjectStatus? status, string? search, CancellationToken cancellationToken);
    /// Con épicas e historias. null si no existe en el tenant.
    Task<Project?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);
    Task<bool> ExistsForQuotationAsync(Guid tenantId, Guid quotationId, CancellationToken cancellationToken);
    Task<IReadOnlySet<Guid>> ListQuotationIdsWithProjectAsync(Guid tenantId, CancellationToken cancellationToken);
    void Add(Project project);
}

/// Lo que Projects lee de una cotización, en su vocabulario y sin ningún campo de precio. El adaptador vive en Bootstrapper y no decide nada.
public sealed record ProjectsQuotationEstimate(Guid RoleId, decimal Hours);
public sealed record ProjectsQuotationItem(Guid Id, string Text, string? Detail, Guid? ServiceTypeId, IReadOnlyList<ProjectsQuotationEstimate> Estimates);
public sealed record ProjectsQuotationPhase(Guid Id, string Name, bool Optional, IReadOnlyList<ProjectsQuotationItem> Items);
public sealed record ProjectsQuotationScope(
    IReadOnlyList<ProjectsQuotationPhase> Phases, IReadOnlyList<ProjectsQuotationItem> Items, string Assumptions, string Exclusions);
public sealed record ProjectsQuotationFacts(
    Guid Id, string Number, Guid ClientId, string? CustomerName, Guid LeadMemberId,
    bool HasProjectPlan, bool IsApproved, string? Name, ProjectsQuotationScope? Scope, IReadOnlyList<Guid> AcceptedOptionalPhaseIds);
public sealed record ProjectsApprovedQuotation(Guid Id, string Number, string Name, string? CustomerName);

public interface IProjectsQuotationSource
{
    /// null si no existe en el tenant. Una estándar o una de noviembre llega con HasProjectPlan = false y Scope = null.
    Task<ProjectsQuotationFacts?> FindAsync(Guid tenantId, Guid quotationId, CancellationToken cancellationToken);
    /// Las cotizaciones con plan en Approved del tenant, de la más nueva a la más vieja.
    Task<IReadOnlyList<ProjectsApprovedQuotation>> ListApprovedAsync(Guid tenantId, CancellationToken cancellationToken);
}

public sealed record ProjectsMember(Guid MemberId, string Name, string? Email);

public interface IProjectsMemberDirectory
{
    /// Membresías Active del tenant cuyos roles conceden projects.work o projects.manage, por nombre.
    Task<IReadOnlyList<ProjectsMember>> ListEligibleAsync(Guid tenantId, CancellationToken cancellationToken);
    Task<bool> IsEligibleAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);
    /// El nombre visible (regla de consola: nombre o correo) en cualquier estado; las que no tienen ninguno no vienen.
    Task<IReadOnlyDictionary<Guid, string>> FindNamesAsync(Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken);
}
```

Casos de uso, todos con `ProjectsAuthorization.EnsureAsync` primero (tenant de la ruta distinto del activo o permiso faltante → 403
`authorization.denied`; módulo apagado → 403 `tenancy.module_not_enabled`):

| Caso de uso (archivo) | Permiso | Qué hace |
| --- | --- | --- |
| `ListProjectsQuery(Guid TenantId, string? Status, string? Search)` → `ProjectListDto` (`ProjectReads.cs`) | read | `status` por nombre (`Active`/`Paused`, sin distinguir mayúsculas; otro valor → `ValidationException` en `status`, calco de `ListProjectQuotationsHandler.ParseName`); filas del repositorio; `responsibleName` con una llamada a `FindNamesAsync` (`?? "Sin nombre"`, como `ListTaskAssigneesHandler`); con `ProjectsAuthorization.CanManage` arma `quotationsWithoutProject` = `ListApprovedAsync` menos `ListQuotationIdsWithProjectAsync`, si no `null` |
| `GetProjectQuotationPreviewQuery(Guid TenantId, Guid QuotationId)` → `ProjectPreviewDto` (`ProjectsFromQuotation.cs`) | manage | `ProjectQuotationGate.LoadAsync` (abajo) y arma la vista previa desde `QuotedScopeMapping.From(facts)`: épicas = `IncludedPhases` con sus ítems como historias (`itemId`, `title` = texto), `excludedOptionalPhases`; `leadMemberId` = el líder si `IsEligibleAsync`, si no `null` |
| `CreateProjectFromQuotationCommand(Guid TenantId, CreateProjectFromQuotationRequest Request)` → `ProjectBoardDto` (`ProjectsFromQuotation.cs`) | manage | validador → `ProjectQuotationGate.LoadAsync` → responsable elegible o `ProjectsDomainException(ResponsibleNotEligible, …, { ["ResponsibleMemberId"] = ["Elige a alguien que pueda trabajar en proyectos."] })` → `Project.CreateFromQuotation` → `Add` → auditoría `projects.project.created` → `SaveChangesAsync` → `ProjectBoardComposer` |
| `GetProjectQuery(Guid TenantId, Guid Id)` → `ProjectBoardDto` (`ProjectReads.cs`) | read | `FindAsync` o 404 `projects.project.not_found`; `ProjectBoardComposer` |
| `GetProjectQuotedScopeQuery(Guid TenantId, Guid Id)` → `QuotedScopeDto` (`ProjectReads.cs`) | read | `FindAsync` o 404; `QuotedScope is null` → 404 `projects.project.no_quoted_scope`; nombres de rol y de tipo de servicio de los repositorios propios del módulo (`IProjectRoleRepository.ListAsync`, `IServiceTypeRepository.ListAsync`, archivados incluidos) |
| `ListProjectMembersQuery(Guid TenantId)` → `IReadOnlyList<ProjectMemberDto>` (`ProjectReads.cs`) | read | `ListEligibleAsync` tal cual |

`ProjectQuotationGate` (clase pública registrada, en `ProjectsFromQuotation.cs`; la comparten vista previa y creación, como
`ServiceVariantResolver`): `Task<ProjectsQuotationFacts> LoadAsync(Guid tenantId, Guid quotationId, CancellationToken)` en este
orden: `FindAsync` nulo → 404 `projects.quotation.not_found` (`ProjectsNotFound.Quotation`); `!HasProjectPlan || !IsApproved` →
422 `ProjectsDomainException(QuotationNotApproved)`; `ExistsForQuotationAsync` → 409
`ResourceConflictException(QuotationHasProject)`. La vista previa también responde 409 a una cotización que ya tiene proyecto: la
pantalla no podría crearlo.

`CreateProjectFromQuotationValidator : AbstractValidator<CreateProjectFromQuotationRequest>` (texto libre ⇒ validador aunque el
dominio valide): `QuotationId` no nulo ni vacío («Elige la cotización.»), `Name` `NotEmpty` («Escribe el nombre del proyecto.») y
recortado ≤ 200 («El nombre del proyecto admite hasta 200 caracteres.»), `ResponsibleMemberId` no nulo ni vacío («Elige el
responsable del proyecto.»). El 422 sale `validation.failed` con las claves `name`, `quotationId`, `responsibleMemberId`.

`QuotedScopeMapping.From(ProjectsQuotationFacts facts)` (interno): `Accepted = AcceptedOptionalPhaseIds.Contains(phase.Id)` sólo
para las opcionales (las obligatorias van con `Accepted = true`), textos tal cual. El origen: `new ProjectQuotationOrigin(facts.Id,
facts.Number, facts.ClientId, facts.CustomerName ?? "Sin nombre")` — el nombre sólo falta si el cliente desapareció de Customers.

`ProjectBoardComposer` (público, registrado): una llamada a `FindNamesAsync` con el responsable y los asignados; `responsibleName ??
"Sin nombre"`, `assigneeName` nulo si no está; épicas por `Position`, historias por `Number`; `loggedMinutes = 0`;
`allowedActions = []` (ninguna acción del tablero existe en esta rebanada; cada rebanada agrega la suya).

DTOs nuevos en `ProjectBoardDtos.cs`, cada uno con el motivo de BFF en su `<summary>`:

```csharp
public sealed record CreateProjectFromQuotationRequest(Guid? QuotationId, string? Name, Guid? ResponsibleMemberId); // todo anulable: su ausencia es validation.failed con campo
public sealed record ProjectListDto(IReadOnlyList<ProjectListItemDto> Items, IReadOnlyList<QuotationWithoutProjectDto>? QuotationsWithoutProject);
public sealed record ProjectListItemDto(Guid Id, string Name, string CustomerName, Guid? QuotationId, string? QuotationNumber,
    string ResponsibleName, string Status, int StoriesDone, int StoriesTotal, int EpicsTotal);
public sealed record QuotationWithoutProjectDto(Guid Id, string Number, string Name, string CustomerName);
public sealed record ProjectPreviewDto(string QuotationNumber, string Name, string CustomerName, Guid? LeadMemberId,
    IReadOnlyList<ProjectPreviewEpicDto> Epics, IReadOnlyList<ProjectPreviewPhaseDto> ExcludedOptionalPhases);
public sealed record ProjectPreviewEpicDto(Guid PhaseId, string Name, IReadOnlyList<ProjectPreviewStoryDto> Stories);
public sealed record ProjectPreviewStoryDto(Guid ItemId, string Title);
public sealed record ProjectPreviewPhaseDto(Guid PhaseId, string Name);
public sealed record ProjectBoardDto(Guid Id, string Name, string Status, long Version, Guid CustomerId, string CustomerName,
    Guid? QuotationId, string? QuotationNumber, Guid ResponsibleMemberId, string ResponsibleName,
    IReadOnlyList<ProjectEpicDto> Epics, IReadOnlyList<ProjectStoryDto> Stories, int OutOfScopeCount, IReadOnlyList<string> AllowedActions);
public sealed record ProjectEpicDto(Guid Id, string Name, int Position, Guid? SourcePhaseId);
public sealed record ProjectStoryDto(Guid Id, string Key, Guid? EpicId, string Title, string Column, Guid? AssigneeMemberId,
    string? AssigneeName, int LoggedMinutes, bool OutOfScope);
public sealed record QuotedScopeDto(Guid QuotationId, string QuotationNumber, IReadOnlyList<QuotedPhaseDto> Phases,
    IReadOnlyList<QuotedItemDto> Items, string Assumptions, string Exclusions);
public sealed record QuotedPhaseDto(Guid PhaseId, string Name, bool Optional, bool Accepted, IReadOnlyList<QuotedItemDto> Items);
public sealed record QuotedItemDto(Guid ItemId, string Text, string? Detail, Guid? ServiceTypeId, string? ServiceTypeName,
    IReadOnlyList<QuotedEstimateDto> Estimates);
public sealed record QuotedEstimateDto(Guid RoleId, string? RoleName, decimal Hours);
public sealed record ProjectMemberDto(Guid MemberId, string Name, string? Email);
```

Motivos que van escritos en los DTO: los enums viajan por nombre (`Status`, `Column`), el diccionario lo tiene el frontend;
`QuotationsWithoutProject` es `null` (no se omite ni va vacío) sin `projects.manage`, así la pantalla esconde el bloque sin conocer el
permiso; los conteos `StoriesDone/StoriesTotal/EpicsTotal` los calcula el servidor porque la lista no trae las historias;
`ResponsibleName`, `AssigneeName`, `ServiceTypeName` y `RoleName` vienen resueltos para que la pantalla no cruce ids; las listas del
tablero llegan en orden (`Position`, `Number`), que es lo que la pantalla dibuja; el alcance cotizado trae también las fases
opcionales no aceptadas (`Accepted = false`) para que la pantalla las muestre tachadas sin pedir la cotización; ningún DTO tiene
campo de precio, valor ni tarifa.

`ProjectsPermissions.Work = "projects.work"`; `ProjectsAuthorization.CanManage(IExecutionContext) =>
HasPermission(ProjectsPermissions.Manage)` (no se reutiliza `CanSeeRates`: su nombre dice tarifas). `ProjectsNotFound.Project(id)`
(`projects.project.not_found`), `Quotation(id)` (`projects.quotation.not_found`), `NoQuotedScope(id)`
(`projects.project.no_quoted_scope`). `ProjectsAuditActions.ProjectCreated = "projects.project.created"`,
`Resources.Project = "project"`; campos `["name", "responsibleMemberId", "quotationId", "epics", "stories"]`.

La auditoría va por `IProjectsAuditPublisher` (camino atómico del módulo: la entrada se acumula en `ProjectsDbContext` y commitea
con el proyecto). **No** por `IAuditRecorder`: su implementación acumula en `TenancyDbContext`, que `ProjectsUnitOfWork` no guarda,
y la fila se perdería sin error (comentario de `ProjectsAuditPublisher`).

### Infraestructura (`Modules.Projects.Infrastructure`)

`ProjectsDbContext` suma `Projects`, `ProjectEpics`, `ProjectStories` y tres `Configure*`:

- `projects.projects`: `id` (PK, `ValueGeneratedNever`), `tenant_id`, `name` (200), `status` (texto por nombre, 16),
  `customer_id`, `customer_name` (200), `quotation_id` (nulo), `quotation_number` (20 = `Quotation.QuotationNumberMaxLength`, nulo),
  `responsible_member_id`, `quoted_scope` (`jsonb` nulo, convertidor y comparador por el JSON como `ConfigureScopeTemplate`, con
  `QuotedScope.JsonOptions`), `version` (`bigint`, token de concurrencia), `created_at`, `updated_at`. Índices:
  `IX_projects_tenant_quotation` único sobre `(tenant_id, quotation_id)` con filtro `quotation_id IS NOT NULL` (constante
  `internal const string ProjectQuotationIndex`), `IX_projects_tenant_status`. Ignora `OutOfScopeCount`.
- `projects.project_epics`: `id`, `tenant_id`, `project_id` (FK a `projects`, `Cascade`), `name` (200), `position`,
  `source_phase_id` (nulo). Índice único `IX_project_epics_project_position` `(project_id, position)`.
- `projects.project_stories`: `id`, `tenant_id`, `project_id` (FK `Cascade`), `epic_id` (nulo, FK a `project_epics`, `NoAction`:
  la rebanada 3 decide qué pasa al quitar una épica), `number`, `title` (2000), `column` (texto por nombre, 16),
  `assignee_member_id`, `source_item_id`, `service_type_id` (los tres nulos), `out_of_scope`, `created_at`, `updated_at`. Índices:
  único `IX_project_stories_project_number` `(project_id, number)` y `IX_project_stories_tenant_project` `(tenant_id, project_id)`.
  Ignora `Key`.
- Navegaciones `Epics` y `Stories` con `UsePropertyAccessMode(PropertyAccessMode.Field)`, como `LoansDbContext.ConfigureInstallment`.
- Sin `CHECK` sobre `status` ni `column`: agregar un valor después sería una migración de contrato.
- `ProjectRepository`: `ListAsync` proyecta los conteos en SQL (subconsultas `Count` sobre historias y épicas, sin cargarlas) y
  escapa la búsqueda con un `LikePattern` privado con `LikeEscapeCharacter = "\\"`, calco de `SupplierRepository`;
  `FindAsync` con `Include` de épicas e historias y `AsSplitQuery`.
- `ProjectsUnitOfWork`: nueva rama `catch (DbUpdateException) when (IsUniqueViolationOf(exception, ProjectsDbContext.ProjectQuotationIndex))`
  → `ResourceConflictException(ProjectsErrorCodes.QuotationHasProject, …, exception)`, antes de las demás ramas de `DbUpdateException`
  y después de la de concurrencia.
- `ProjectsTenantDataPurger`: las tres tablas en `Tables` y en `PurgeAsync`, en orden historias → épicas → proyectos.
- Migración `AddProjects` (factory de diseño): sólo `CreateTable`, `CreateIndex` y `AddForeignKey` sobre las tres tablas nuevas.
  Aditiva: un pod viejo no las conoce y sigue igual.

### API (`ProjectsEndpoints`)

En el grupo existente `/api/v1/tenants/{tenantId:guid}/projects`:

| Ruta | Política | Handler del endpoint | Produce |
| --- | --- | --- | --- |
| `GET /` | `ProjectsPermissions.Read` | `ListProjectsAsync(Guid tenantId, string? status, string? q, …)` | 200 `ProjectListDto`; 403; 422 |
| `GET /quotations/{quotationId:guid}/project-preview` | `Manage` | `GetProjectPreviewAsync` | 200 `ProjectPreviewDto`; 403, 404, 409, 422 |
| `POST /from-quotation` | `Manage` | `CreateFromQuotationAsync` → `Results.Created($"/api/v1/tenants/{tenantId}/projects/{created.Id}", created)` | 201 `ProjectBoardDto`; 403, 404, 409, 422 |
| `GET /members` | `Read` | `ListMembersAsync` | 200 `IReadOnlyList<ProjectMemberDto>`; 403 |
| `GET /{id:guid}` | `Read` | `GetProjectAsync` | 200 `ProjectBoardDto`; 403, 404 |
| `GET /{id:guid}/quoted-scope` | `Read` | `GetQuotedScopeAsync` | 200 `QuotedScopeDto`; 403, 404 |

Las rutas no chocan: `/projects/quotations/{quotationId:guid}/project-preview` no existe en `ProjectQuotationEndpoints` (que mapea
`/projects/quotations/{quotationId:guid}/…` con otros sufijos), y `{id:guid}` no captura `members`, `roles` ni `quotations`.

### Bootstrapper

- `ProjectsQuotationSource(IQuotationRepository quotations, IQuotationCustomerLookup customers) : IProjectsQuotationSource`.
  `FindAsync`: `quotations.FindUntrackedAsync(tenantId, new QuotationId(quotationId))`; mapea `QuotationNumber`, `ClientId`,
  `AdvisorId.Value` (el líder), `HasProjectPlan`, `Status == QuotationStatus.Approved`, `ProjectPlan?.Name`, el alcance del plan
  (fases con `Id`, `Name`, `Optional`, ítems con `Id`, `Text`, `Detail`, `ServiceTypeId`, estimaciones) **sin** `Price` ni `Value`,
  `ProjectApproval?.AcceptedOptionalPhaseIds ?? []` y el nombre del cliente con `customers.FindNamesAsync(tenantId, [clientId])`.
  `ListApprovedAsync`: `quotations.ListApprovedProjectPlansAsync(tenantId)` y una sola llamada a `FindNamesAsync` para todos. No
  decide nada: la regla de las fases la aplica Projects.
- `IQuotationRepository.ListApprovedProjectPlansAsync(Guid tenantId, CancellationToken)` (nuevo, en Quotations): las cotizaciones con
  `status = Approved` y `project_stage IS NOT NULL` del tenant, sin rastreo, sin líneas ni partes, `CreatedAt` descendente. Igual
  que `CountProjectPlansByRoleAsync`, existe para Projects.
- `ProjectsMemberDirectory(TenancyDbContext tenancy, IUserDirectory users, IRolePermissionChecker permissions) :
  IProjectsMemberDirectory`, calco de `ServiceContractsMemberDirectory` (activa + `AnyGrantsAsync` por `projects.work` o por
  `projects.manage`; correo con `GetEmailsAsync` en un solo viaje; nombre con `MemberDisplayName.ForConsole(…, MemberDisplayName.NoName)`;
  orden por nombre y después id) y de `WmsMemberDirectory.FindNamesAsync` para los nombres en cualquier estado.
- `ProjectsRegistration`: los seis handlers a mano, `ProjectQuotationGate` y `ProjectBoardComposer`; en `AddProjectsModuleAdapters`
  los dos adaptadores; en `AddProjectsModulePermissions` la definición de `projects.work`
  (`"Trabajar el tablero"`, descripción «Permite trabajar las historias del tablero de los proyectos y ser responsable de uno.»,
  categoría `"Proyectos"`, riesgo `"low"`, `RequiredModules: []`, `Shape = new("projects.project", "Proyectos", "work")`,
  `OfferedWith = [ModuleKeys.Projects]`); en `AddProjectsModulePolicies` su política.
- `AuthorizationRegistration`: `ProjectsPermissions.Work` en la lista de fábrica de `admin`, junto a `Read` y `Manage`. Ninguna
  plantilla de rol lo lleva. Conceder `projects.work` a otro rol pasa por el techo de privilegios genérico (`PrivilegeCeiling`), sin
  código nuevo.
- `PermissionVocabulary.ActionLabels` (módulo Authorization) gana `["work"] = "Trabajar"`: la acción `work` no existe en el
  vocabulario y `CompositionRootTests.EveryActionAndCategoryHasALabel` lo exige. No es columna de la matriz: va a «Otros» de la fila
  `projects.project`.

### Alternativas descartadas

- **Camino corto: SQL crudo desde un adaptador sobre `quotations.quotations.project_plan`.** Rompe «Projects lee la cotización por un
  puerto propio» sólo en espíritu y suma una entrada a `sql-entre-modulos` (renombrar un campo del plan compilaría y rompería); el
  repositorio de Quotations ya carga el agregado tipado.
- **Que el adaptador devuelva `QuotedScope` ya con `Accepted`.** Pondría una regla de negocio en Bootstrapper; el adaptador no decide
  (comentario de `ProjectsCatalogLookup`).
- **Nombre del cliente en vivo (puerto a Customers) en lugar de la foto `customer_name`.** El contrato pide `customerName` no nulo y
  que `q` busque por el nombre del cliente; en vivo haría falta un segundo puerto de búsqueda de clientes por nombre y una consulta
  entre módulos por cada lista. La foto sigue el precedente de `ServiceVariantSnapshot`; el costo es que renombrar al cliente no se
  ve en proyectos ya creados.
- **Paginar `GET /projects` reusando `SearchProjectPlansAsync` en bucle para `quotationsWithoutProject`.** Un bucle de páginas para
  esquivar `MaxPageSize` es un parche; un método propio del repositorio es lo que hizo `CountProjectPlansByRoleAsync`.
- **Épicas e historias dentro del `jsonb`.** Las rebanadas 2 a 7 mueven, asignan y cuentan historias por fila; el `jsonb` sólo vale
  para la foto inmutable (`QuotedScope`).
- **`IAuditRecorder` para la creación.** Se perdería la fila (ver arriba).
- **Contador `next_story_number` en el proyecto.** No hace falta en esta rebanada: la creación numera todo de una vez y el índice único
  `(project_id, number)` es la red; la rebanada 3 decide cómo agrega.
- **Reusar la acción `perform` («Registrar») para `projects.work`.** Pintaría «Registrar» en la matriz para un permiso que es
  «Trabajar el tablero».

## 3. Código a imitar

| Pieza nueva | Archivo que hace lo mismo |
| --- | --- |
| `QuotedScope` (foto `jsonb` con igualdad por listas) | `src/Modules/Projects/Modules.Projects.Domain/ScopeTemplate.cs` (`ScopeTemplateContent`) |
| `Project` con hijos en campo privado y `Version` | `src/Modules/Loans/Modules.Loans.Domain/LoanInstallment.cs` (`_segments`), `src/Modules/Projects/Modules.Projects.Domain/ServiceType.cs` |
| Mapeo EF de hijos y `jsonb` | `src/Modules/Loans/Modules.Loans.Infrastructure/Persistence/LoansDbContext.cs` (`ConfigureInstallment`), `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsDbContext.cs` (`ConfigureScopeTemplate`) |
| 409 por nombre de índice | `src/Modules/Customers/Modules.Customers.Infrastructure/Persistence/CustomersUnitOfWork.cs` (`customers.tag.name_taken`), `ProjectsUnitOfWork.IsUniqueViolationOf` |
| Búsqueda sin comodines | `src/Modules/Suppliers/Modules.Suppliers.Infrastructure/Persistence/SupplierRepository.cs` (`LikePattern`) |
| Handlers con validador y auditoría | `src/Modules/Projects/Modules.Projects.Application/ScopeTemplates.cs` (`CreateScopeTemplateHandler`) |
| Pieza compartida entre dos handlers | `src/Modules/Projects/Modules.Projects.Application/ServiceTypes.cs` (`ServiceVariantResolver`, `ServiceTypeComposer`) |
| Filtro de enum por nombre con 422 | `src/Modules/Quotations/Modules.Quotations.Application/ListProjectQuotations.cs` (`ParseName`) |
| Puerto a Quotations y adaptador | `src/Modules/Projects/Modules.Projects.Application/ProjectsPorts.cs` (`IProjectRoleQuotationCounts`), `src/Bootstrapper/ProjectRoleQuotationCounts.cs` |
| Directorio de miembros con permiso y correo | `src/Bootstrapper/ServiceContractsMemberDirectory.cs`, `src/Bootstrapper/WmsMemberDirectory.cs` (`FindNamesAsync`) |
| Handler de elegibles | `src/Modules/Loans/Modules.Loans.Application/ListLoanAssignees.cs`, `src/Modules/Wms/Modules.Wms.Application/Tasks/ListTaskAssignees.cs` |
| Método del repositorio de Quotations para Projects | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationRepository.cs` (`CountProjectPlansByRoleAsync`, `FindUntrackedAsync`) |
| Endpoints | `src/Modules/Projects/Modules.Projects.Api/ProjectsEndpoints.cs` |
| Permiso y política | `src/Bootstrapper/Registration/ProjectsRegistration.cs` |
| Prueba de que el `Up` sólo crea | `tests/Modules/Wms/Modules.Wms.IntegrationTests/RelocationMigrationTests.cs` (`TheUpOnlyCreatesTheTwoTablesWithTheirChecksAndForeignKeys`) |
| Sembrar la cotización aprobada | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationApprovedApiTests.cs` (`SetUpAsync`, `ApproveAsync` por SQL), `QuotationsApiHarness.SeedMemberAsync`, `SeedCustomRoleAsync`, `SeedProjectPlanAsync`, `CreateActiveCustomerAsync` |
| Ningún nombre de campo de precio | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectPricingSupport.cs` (`PropertyNamesDeep`) |
| Purgador y su prueba | `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsTenantDataPurger.cs`, `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsTenantDataPurgerTests.cs` |
| Dobles de puertos en unitarias | `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectsTestDoubles.cs` (`FakeProjectRoleQuotationCounts`) |
| Pruebas del catálogo de permisos | `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` (`TheProjectsPermissionsAreCoreAndGoOnlyToAdmin`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «IMPORTANTE: el `Up` de una migración nunca borra datos»: `AddProjects` sólo crea; lo fija
  `ProjectsMigrationTests`. Antes del merge se revisa el `Up` y se le informa al owner aunque no borre.
- `CLAUDE.md`, «Un permiso nuevo necesita dos mitades»: `ProjectsPermissions.Work` **y** su política en `AddProjectsModulePolicies`
  (sin ella, 500 y no 403), más la definición en `AddProjectsModulePermissions` y la lista de `admin`.
- `CLAUDE.md`, «Aislamiento de tenant, doble capa»: política en la ruta y `ProjectsAuthorization.EnsureAsync` en cada handler; otra
  empresa en la ruta es 403 `authorization.denied`, nunca 404. Todo método de repositorio recibe `tenantId`; el proyecto de otro
  tenant pedido por la ruta propia no se encuentra y responde 404 `projects.project.not_found` (CA-6).
- `CLAUDE.md`, «Las APIs se construyen como backend for frontend»: el motivo de cada decisión va en el `<summary>` del DTO;
  enums por nombre; `null` explícito y no omisión en `quotationsWithoutProject`; colecciones en el orden que se dibuja. No hay
  colecciones de tamaño fijo en este contrato (las épicas, historias y fases son las que hay).
- `CLAUDE.md`, «Un caso de uso con texto libre lleva validador de FluentValidation aunque el dominio ya valide» y «Ningún status HTTP
  se arma a mano en un handler»: 404 `ResourceNotFoundException`, 409 `ResourceConflictException`, 422 `ProjectsDomainException` y
  `ValidationException`; el mapeo es de `src/Api/ApiExceptionHandler.cs`.
- `CLAUDE.md`, «Traducir errores de base va en Infrastructure» y «Discriminar por nombre de índice»: el 409 de la carrera sale de
  `ProjectsUnitOfWork` por `IX_projects_tenant_quotation`.
- `CLAUDE.md`, «Auditoría y outbox en la misma transacción»: la entrada de auditoría se guarda en el mismo `SaveChanges` que el
  proyecto; la prueba afirma la fila, no sólo el 201.
- `CLAUDE.md`, «Convenciones del backend» y `tests/ArchitectureTests/ArchitectureTests/ProjectsLayerTests.cs`: ningún módulo de
  negocio referencia a otro; Projects lee la cotización y los miembros por puertos con adaptador en Bootstrapper.
- `CLAUDE.md`, «Specs, planes y contratos no piden aprobación»: tocar `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs`
  (permiso nuevo) dispara el aviso «Requiere autorización del owner» del gate; no frena, pero se nombra con su archivo y motivo en el
  comentario de cierre.
- `.claude/rules/tenancy-y-servicios.md`, «Techo de privilegios» y «Un permiso de núcleo (`RequiredModules: []`) cuyo handler revisa
  una capacidad declara `OfferedWith`»: `projects.work` es de núcleo con `OfferedWith = [projects]`; conceder pasa por
  `PrivilegeCeiling`.
- `.claude/rules/tenancy-y-servicios.md`, «Eliminar una empresa»: las tres tablas nuevas tienen `tenant_id` y van en
  `ProjectsTenantDataPurger`, o `TenantDeletionCoverageTests` falla.
- `.claude/rules/build-y-despliegue.md`, «Toda migración es expand/contract» (aditiva: tablas nuevas) y «Las migraciones se generan
  con el factory de diseño»:
  `dotnet ef migrations add AddProjects --project src/Modules/Projects/Modules.Projects.Infrastructure --context ProjectsDbContext -o Persistence/Migrations`.
- `.claude/rules/quotations-pos-catalog.md`, «Aprobar a mano una cotización con plan congela el plan de pagos en `project_approval`…
  una aprobada no se edita»: por eso CA-5 se prueba editando el plan por SQL, como las pruebas de Quotations ponen estados que
  ninguna ruta alcanza (`SeedProjectPlanAsync`, `ProjectQuotationApprovedApiTests`).
- `.claude/rules/pruebas-y-entorno-local.md`, «El stub de desarrollo concede sólo los permisos de tenancy»: cada cliente pide
  `projects.*` (y lo de cotizaciones y clientes para sembrar) por `X-Permissions`. «Un tenant insertado directo después del arranque
  no tiene los cinco roles de fábrica»: `ProjectsApiHarness.SeedTenantAsync` ya llama `ITenantRoleSeeder`. Quién es elegible se
  calcula con los roles de la base, no con el stub: los miembros se siembran con roles reales.
- `.claude/rules/sql-entre-modulos.md`: no aplica entrada nueva (ningún SQL crudo entre módulos); los adaptadores pasan por
  `IQuotationRepository`, `IQuotationCustomerLookup`, `TenancyDbContext` e `IRolePermissionChecker`, como los existentes.
- `CLAUDE.md`, «Edita los `.cs` con la herramienta de edición» (sin mojibake en «Trabajar el tablero», «Sin nombre» y los mensajes del
  validador) y «Cómo se escriben los mensajes» (tuteo: «Escribe el nombre del proyecto.»).

## 5. Archivos

Dominio (`src/Modules/Projects/Modules.Projects.Domain/`):

- `QuotedScope.cs` (nuevo): `QuotedScope`, `QuotedPhase`, `QuotedItem`, `QuotedEstimate`, `IncludedPhases`, `ExcludedOptionalPhases`.
- `Project.cs` (nuevo): el agregado, `ProjectStatus`, `ProjectQuotationOrigin`, `CreateFromQuotation`.
- `ProjectEpic.cs` (nuevo): la épica.
- `ProjectStory.cs` (nuevo): la historia y `StoryColumn`.
- `ProjectsErrorCodes.cs` (modificar): los tres códigos nuevos.

Aplicación (`src/Modules/Projects/Modules.Projects.Application/`):

- `ProjectsPermissions.cs` (modificar): `Work`.
- `ProjectsAuthorization.cs` (modificar): `CanManage`.
- `ProjectsNotFound.cs` (modificar): `Project`, `Quotation`, `NoQuotedScope`.
- `ProjectsAuditActions.cs` (modificar): `ProjectCreated`, `Resources.Project`.
- `ProjectsPorts.cs` (modificar): `IProjectRepository`, `ProjectListRow`, `IProjectsQuotationSource` y sus records,
  `IProjectsMemberDirectory`, `ProjectsMember`.
- `ProjectBoardDtos.cs` (nuevo): el cuerpo del POST y los DTO de lista, vista previa, tablero, alcance cotizado y miembros.
- `ProjectsFromQuotation.cs` (nuevo): `ProjectQuotationGate`, `QuotedScopeMapping`, validador, vista previa y creación.
- `ProjectReads.cs` (nuevo): `ProjectBoardComposer`, lista, tablero, alcance cotizado y miembros.

Infraestructura (`src/Modules/Projects/Modules.Projects.Infrastructure/`):

- `Persistence/ProjectsDbContext.cs` (modificar): las tres entidades, sus índices y `ProjectQuotationIndex`.
- `Persistence/ProjectsRepositories.cs` (modificar): `ProjectRepository`.
- `Persistence/ProjectsUnitOfWork.cs` (modificar): 409 por `IX_projects_tenant_quotation`.
- `Persistence/ProjectsTenantDataPurger.cs` (modificar): las tres tablas nuevas.
- `Persistence/Migrations/<timestamp>_AddProjects.cs`, `.Designer.cs` y `ProjectsDbContextModelSnapshot.cs` (generados).
- `ProjectsInfrastructureExtensions.cs` (modificar): registra `IProjectRepository`.

API: `src/Modules/Projects/Modules.Projects.Api/ProjectsEndpoints.cs` (modificar): las seis rutas.

Otros módulos y Bootstrapper:

- `src/Modules/Quotations/Modules.Quotations.Application/IQuotationRepository.cs` (modificar): `ListApprovedProjectPlansAsync`.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationRepository.cs` (modificar): su implementación.
- `src/Modules/Authorization/Modules.Authorization.Application/PermissionVocabulary.cs` (modificar): la etiqueta de `work`.
- `src/Bootstrapper/ProjectsQuotationSource.cs` (nuevo): adaptador de `IProjectsQuotationSource`.
- `src/Bootstrapper/ProjectsMemberDirectory.cs` (nuevo): adaptador de `IProjectsMemberDirectory`.
- `src/Bootstrapper/Registration/ProjectsRegistration.cs` (modificar): handlers, piezas compartidas, adaptadores, permiso y política.
- `src/Bootstrapper/Registration/AuthorizationRegistration.cs` (modificar): `projects.work` en `admin`.

Pruebas:

- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectTests.cs` (nuevo): el agregado y `QuotedScope`.
- `tests/Modules/Projects/Modules.Projects.UnitTests/CreateProjectFromQuotationValidatorTests.cs` (nuevo): el validador.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectFromQuotationHandlerTests.cs` (nuevo): orden de errores y líder sugerido.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectsTestDoubles.cs` (modificar): `FakeProjectRepository`,
  `FakeProjectsQuotationSource`, `FakeProjectsMemberDirectory`.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsQuotationSeed.cs` (nuevo): siembra de cliente, miembros, rol
  propio, cotización con plan, plan por SQL y aprobación por SQL.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsMigrationTests.cs` (nuevo): el `Up` sólo crea.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectPersistenceTests.cs` (nuevo): ida y vuelta y el 409 del índice.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectMembersApiTests.cs` (nuevo): `GET /members`.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsFromQuotationApiTests.cs` (nuevo): vista previa y creación.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsReadApiTests.cs` (nuevo): lista, tablero y alcance cotizado.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsTenantDataPurgerTests.cs` (modificar): tablas nuevas sembradas.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationsTestDoubles.cs` (modificar): el doble de `IQuotationRepository`
  implementa el método nuevo.
- `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` (modificar): `projects.work` en el conteo, en las pruebas de
  Proyectos y en la teoría de `OfferedWith`.

Documentación: `README.md` (modificar, sección de Proyectos: rutas, errores, permiso, migración, purgador) y `docs/glosario.md`
(modificar, los seis términos). `docs/estado.md` no se toca en la rama.

## 6. Pasos

Tres bloques, un implementador por bloque, un commit por paso (conventional commits en inglés). RED antes que GREEN con evidencia
literal de ambos; un RED que falla por compilación se evidencia con la salida del build. Las de integración se corren filtradas por
nombre, una clase a la vez:
`dotnet test tests/Modules/Projects/Modules.Projects.IntegrationTests --filter "FullyQualifiedName~<Prueba>"` (en Windows, más
`-e DOCKER_HOST=npipe://./pipe/kiri`). El implementador no corre el gate.

Datos de seed, inventados y fijos (ninguno real), en `ProjectsQuotationSeed`: cliente «Verde Esencial S.A.S.» (por la API de
clientes, copia de `QuotationsApiHarness.CreateActiveCustomerAsync`); miembros sembrados por SQL (copia de `SeedMemberAsync`):
«Lina Líder» con rol `admin` (líder y quien crea la cotización: su `UserId` va como `X-Subject-Id`, porque
`QuotationAdvisorResolver` exige membresía activa), «Walter Trabajador» con un rol propio que sólo concede `projects.work` (copia de
`SeedCustomRoleAsync`), «Ada Asesora» con `advisor` y «Sara Suspendida» con `admin` en estado `Suspended`; la cotización con plan
«Portal de pacientes» creada por `POST /projects/quotations`; su plan puesto por SQL (copia de `SeedProjectPlanAsync`) con ids fijos:
fase «Descubrimiento» (obligatoria, ítems «Talleres con el cliente» y «Mapa de procesos»), fase «App móvil» (opcional, ítem «App
iOS y Android»), fase «Integraciones» (opcional, ítem «Conector con el ERP») e ítem suelto «Capacitación»; cada ítem con un
`ServiceTypeId` fijo, una estimación de 8 h y `Value = 1234567`, y cada fase con `Price = 7654321` (precios trampa que no deben
aparecer en ninguna respuesta). La aprobación, por SQL: `status = 'Approved'` y `project_approval` serializado desde un
`ProjectApproval` con `AcceptedOptionalPhaseIds = [App móvil]`, con las opciones de `QuotationsDbContext` (Web y enums por nombre,
las mismas de `SeedProjectPlanAsync`). Con eso el proyecto esperado es: épicas «Descubrimiento» (1) y «App móvil» (2); historias
`HU-1` «Talleres con el cliente», `HU-2` «Mapa de procesos», `HU-3` «App iOS y Android», `HU-4` «Capacitación» (sin épica);
«Integraciones» excluida.

Archivos de evidencia esperados en `TestResults/evidencia/` (los deja `ProjectsApiHarness.SendAsync(…, evidenceFile:)`, que llama
`ApiEvidence.WriteAsync`; sólo datos de seed):

| Archivo | Prueba que lo deja |
| --- | --- |
| `projects_members.json` | `ProjectMembersApiTests.TheMembersAreTheActiveOnesWithWorkOrManage` |
| `projects_project_preview.json` | `ProjectsFromQuotationApiTests.ThePreviewShowsTheEpicsAndTheExcludedOptionalPhase` |
| `projects_preview_quotation_not_found.json` | `ProjectsFromQuotationApiTests.ThePreviewOfAMissingQuotationIs404` |
| `projects_create_from_quotation.json` | `ProjectsFromQuotationApiTests.CreatingFromTheApprovedQuotationBuildsTheBoard` |
| `projects_create_twice_conflict.json` | `ProjectsFromQuotationApiTests.CreatingTwiceIs409` |
| `projects_create_quotation_not_approved.json` | `ProjectsFromQuotationApiTests.ANotApprovedOrPlanlessQuotationIs422` |
| `projects_create_responsible_not_eligible.json` | `ProjectsFromQuotationApiTests.AResponsibleWithoutWorkNorManageIs422` |
| `projects_create_name_required.json` | `ProjectsFromQuotationApiTests.TheNameIsRequiredAndCapped` |
| `projects_list_manager.json` | `ProjectsReadApiTests.TheListShowsTheProjectAndTheApprovedQuotationsWithoutProject` |
| `projects_list_reader.json` | `ProjectsReadApiTests.AReaderGetsNullQuotationsWithoutProject` |
| `projects_board.json` | `ProjectsReadApiTests.TheBoardReadsTheEpicsAndStories` |
| `projects_project_other_tenant_not_found.json` | `ProjectsReadApiTests.AProjectOfAnotherTenantIs404` |
| `projects_quoted_scope.json` | `ProjectsReadApiTests.TheQuotedScopeIsTheApprovedOneWithoutPrices` |
| `projects_quoted_scope_without_quotation.json` | `ProjectsReadApiTests.AProjectWithoutQuotationHasNoQuotedScope` |

### Bloque 1 — dominio, persistencia y permiso

**Paso 1 — el agregado y el alcance cotizado (CA-1).** Pruebas primero, en `ProjectTests` (unitarias, con un `QuotedScope` armado a
mano con el caso del seed):

- `CreatingFromAQuotationMakesAnEpicPerIncludedPhaseAndAStoryPerItem`: épicas `["Descubrimiento", "App móvil"]` con `Position` 1 y
  2 y `SourcePhaseId` de cada fase; historias con `Key` `["HU-1", "HU-2", "HU-3", "HU-4"]`, títulos en ese orden, `EpicId` de
  «Descubrimiento» en las dos primeras, de «App móvil» en la tercera y `null` en «Capacitación»; todas `ToDo`, sin asignado,
  `OutOfScope = false`, con `SourceItemId` y `ServiceTypeId` del ítem; `Status = Active`, `Version = 1`, `OutOfScopeCount = 0`.
- `AnOptionalPhaseNotAcceptedMakesNoEpicButStaysInTheQuotedScope`: ninguna épica ni historia de «Integraciones»;
  `QuotedScope.ExcludedOptionalPhases` es `["Integraciones"]` y la fase sigue en `QuotedScope.Phases` con `Accepted = false`.
- `TheNameIsTrimmedAndMustFit`: `"  Portal  "` queda `"Portal"`; vacío y 201 caracteres lanzan `ArgumentException`.
- `TheQuotedScopeRoundTripsThroughJsonAndComparesByContent`: serializar con `QuotedScope.JsonOptions` y deserializar da un valor
  `Equals` al original; dos alcances con listas distintas pero mismo contenido son iguales.

RED: no compila (`Project` no existe). Cambio: `QuotedScope.cs`, `Project.cs`, `ProjectEpic.cs`, `ProjectStory.cs` como en § 2.

**Paso 2 — el permiso `projects.work`.** Pruebas primero, en `CompositionRootTests` (modificar):
`TheProjectsPermissionsAreCoreAndGoOnlyToAdmin` con `[Read, Manage, Work]` y `["projects.read", "projects.manage", "projects.work"]`,
tres definiciones, y para `projects.work` `DisplayName == "Trabajar el tablero"` y `Shape.Action == "work"`;
`TheProjectsPermissionsHaveTheirPolicies` con `Work`; `[InlineData("projects.work", "projects")]` en
`TheCorePermissionsOfACapabilityAreOfferedOnlyWithIt`; el conteo de `PermissionConstants()` pasa de 153 a 154 con su línea de
comentario. `EveryActionAndCategoryHasALabel` tiene que quedar en verde. RED: no compila (`ProjectsPermissions.Work`). Cambio:
`ProjectsPermissions.Work`, definición y política en `ProjectsRegistration`, la lista de `admin` en `AuthorizationRegistration`,
`["work"] = "Trabajar"` en `PermissionVocabulary`. Corre también `ProjectsLayerTests` (CA-6): sin cambios, en verde.

**Paso 3 — persistencia, migración y purgador.** Pruebas primero:

- `ProjectsMigrationTests.TheUpOnlyCreatesTheThreeProjectTables`: cada operación de `new AddProjects().UpOperations` es
  `CreateTableOperation`, `CreateIndexOperation` o `AddForeignKeyOperation` y su tabla está en `["projects", "project_epics",
  "project_stories"]` (calco de `RelocationMigrationTests`). Sin base.
- `ProjectPersistenceTests.AProjectRoundTripsWithItsEpicsStoriesAndQuotedScope`: en un scope, `Project.CreateFromQuotation` con el
  alcance del seed (`quotationId` cualquiera: es referencia blanda), `IProjectRepository.Add` y `IProjectsUnitOfWork.SaveChangesAsync`;
  en otro scope, `FindAsync` devuelve las mismas épicas, historias (número, título, columna, `SourceItemId`, `ServiceTypeId`, épica)
  y un `QuotedScope` igual por valor. Aquí lo guardado es lo que se prueba: mirar la tabla no es canal lateral.
- `ProjectPersistenceTests.ASecondProjectForTheSameQuotationIs409`: dos proyectos con el mismo `quotationId` en dos scopes; el
  segundo `SaveChangesAsync` lanza `ResourceConflictException` con `Code == "projects.project.quotation_has_project"`.
- `ProjectsTenantDataPurgerTests.ThePurgeLeavesNoProjectsRowOfTheTenantAndKeepsTheOther` (modificar): la lista de tablas suma
  `projects.project_epics`, `projects.project_stories` y `projects.projects`; `SeedProjectsDataAsync` agrega un proyecto por empresa
  por el repositorio, como el de arriba.

RED: no compila (`IProjectRepository`, `AddProjects`). Cambio: puertos de repositorio en `ProjectsPorts.cs`, `ProjectsDbContext`,
`ProjectRepository`, la rama del 409 en `ProjectsUnitOfWork`, `ProjectsErrorCodes`, el purgador, el registro en
`ProjectsInfrastructureExtensions` y la migración generada con el comando de § 4. Revisa a mano que el `Up` generado no tenga
nada fuera de crear.

### Bloque 2 — puertos, vista previa y creación

**Paso 4 — miembros elegibles.** Prueba primero, `ProjectMembersApiTests.TheMembersAreTheActiveOnesWithWorkOrManage`: con los
cuatro miembros del seed, `GET /projects/members` con `projects.read` → 200 con exactamente «Lina Líder» y «Walter Trabajador», en
ese orden por nombre, cada uno con su `memberId` y su `email`; ni «Ada Asesora» ni «Sara Suspendida». Deja
**`projects_members.json`**. Y `WithoutProjectsReadTheMembersAre403`. RED: 404 de ruta inexistente (la evidencia es la salida de la
prueba). Cambio: `IProjectsMemberDirectory`, `ProjectsMemberDirectory`, `ListProjectMembersQuery` y su handler, la ruta, el registro.

**Paso 5 — vista previa (CA-1, CA-3).** Pruebas primero:

- Unitarias en `ProjectFromQuotationHandlerTests` (dobles de los puertos, que son el borde hacia otros módulos, como
  `FakeProjectRoleQuotationCounts`): `ThePreviewProposesTheLeadOnlyWhenEligible` (líder elegible → `LeadMemberId` es él; no
  elegible → `null`); `TheGateChecksExistenceThenApprovalThenAnExistingProject` (nulo → `ResourceNotFoundException`
  `projects.quotation.not_found`; `HasProjectPlan = false` → `ProjectsDomainException` `projects.project.quotation_not_approved`;
  plan sin `IsApproved` → lo mismo; aprobada con proyecto → `ResourceConflictException` `projects.project.quotation_has_project`).
- Integración en `ProjectsFromQuotationApiTests`: `ThePreviewShowsTheEpicsAndTheExcludedOptionalPhase` (cotización del seed
  aprobada; `GET /projects/quotations/{id}/project-preview` con manage → 200: `quotationNumber` el de la cotización, `name` «Portal
  de pacientes», `customerName` «Verde Esencial S.A.S.», `leadMemberId` el de «Lina Líder», `epics` «Descubrimiento» (2 historias)
  y «App móvil» (1), `excludedOptionalPhases` `[{phaseId: Integraciones, name: "Integraciones"}]`; deja
  **`projects_project_preview.json`**); `ThePreviewOfAMissingQuotationIs404` (id inventado → 404 `projects.quotation.not_found`;
  deja **`projects_preview_quotation_not_found.json`**); `ThePreviewNeedsProjectsManage` (sólo `projects.read` → 403).

RED: no compila (`ProjectQuotationGate`). Cambio: `IProjectsQuotationSource` y records, `ListApprovedProjectPlansAsync` en Quotations
(y el doble de `QuotationsTestDoubles`), `ProjectsQuotationSource`, `ProjectQuotationGate`, `QuotedScopeMapping`, la vista previa, la
ruta y el registro.

**Paso 6 — crear el proyecto (CA-1, CA-2, CA-3, CA-6 auditoría).** Pruebas primero:

- `CreateProjectFromQuotationValidatorTests`: `name` nulo, vacío y de 201 caracteres → error en `Name`; 200 pasa; `quotationId` y
  `responsibleMemberId` nulos o `Guid.Empty` → error en su campo.
- `ProjectsFromQuotationApiTests.CreatingFromTheApprovedQuotationBuildsTheBoard`: `POST /projects/from-quotation`
  `{quotationId, name: "Portal de pacientes", responsibleMemberId: Walter}` → 201 con `Location` `/api/v1/tenants/{t}/projects/{id}`
  y el tablero: `status` `Active`, `version` 1, `customerName`, `quotationNumber`, `responsibleName` «Walter Trabajador», épicas y
  claves `HU-1…HU-4` como en el seed, todas `ToDo`, `loggedMinutes` 0, `outOfScope` falso, `outOfScopeCount` 0, `allowedActions`
  vacío. `GET /projects/{id}` devuelve el mismo cuerpo. `CountAuditEntriesAsync(factory, "projects.project.created", id)` es 1. Por
  `IProjectRepository.FindAsync` en un scope, cada historia tiene el `SourceItemId` y el `ServiceTypeId` de su ítem. Deja
  **`projects_create_from_quotation.json`**.
- `CreatingTwiceIs409`: segundo POST igual → 409 `projects.project.quotation_has_project`; deja
  **`projects_create_twice_conflict.json`**. `TwoCreationsAtOnceLeaveOneProject`: dos POST con `Task.WhenAll` → los status son
  `{201, 409}` y la lista trae un solo proyecto de esa cotización.
- `ANotApprovedOrPlanlessQuotationIs422`: cotización con plan en `Draft` → 422 `projects.project.quotation_not_approved` (deja
  **`projects_create_quotation_not_approved.json`**); otra con `status = 'Approved'` y `project_plan`, `project_stage` en `NULL` por
  SQL (sin plan) → el mismo 422.
- `AResponsibleWithoutWorkNorManageIs422`: «Ada Asesora» como responsable → 422 `projects.project.responsible_not_eligible` con
  `errors.responsibleMemberId`; deja **`projects_create_responsible_not_eligible.json`**. «Sara Suspendida» → el mismo 422.
- `TheNameIsRequiredAndCapped`: `name: ""` → 422 `validation.failed` con `errors.name` (deja
  **`projects_create_name_required.json`**); 201 caracteres → lo mismo.

RED: no compila (`CreateProjectFromQuotationRequest`). Cambio: DTO, validador, `CreateProjectFromQuotationHandler`,
`ProjectBoardComposer`, `ProjectsAuditActions`, `ProjectsNotFound`, la ruta y el registro.

### Bloque 3 — lecturas

**Paso 7 — la lista (CA-4).** Pruebas primero, en `ProjectsReadApiTests`:

- `TheListShowsTheProjectAndTheApprovedQuotationsWithoutProject`: dos cotizaciones aprobadas del seed y una en `Draft`; se crea el
  proyecto de la primera. `GET /projects` con manage → `items` con una fila (`storiesDone` 0, `storiesTotal` 4, `epicsTotal` 2,
  `status` `Active`, `responsibleName`, `quotationNumber`) y `quotationsWithoutProject` con sólo la segunda aprobada (ni la del
  proyecto ni la borrador). Deja **`projects_list_manager.json`**.
- `AReaderGetsNullQuotationsWithoutProject`: con sólo `projects.read`, `quotationsWithoutProject` es `null` en el JSON (la propiedad
  existe con `null`). Deja **`projects_list_reader.json`**.
- `TheListFiltersByStatusAndSearchesByProjectOrCustomerName`: `status=Paused` → `items` vacío; `status=Active` → la fila;
  `status=Archived` → 422 `validation.failed` con `errors.status`; `q=esencial` (parte del cliente) y `q=pacientes` (parte del
  proyecto) → la fila; `q=%` → vacío (sin comodines).

RED: 405/404 de la ruta. Cambio: `ListProjectsQuery` y su handler, `ProjectRepository.ListAsync` con los conteos, la ruta.

**Paso 8 — el tablero y otro tenant (CA-6).** Pruebas primero:

- `TheBoardReadsTheEpicsAndStories`: `GET /projects/{id}` con `projects.read` → el tablero del seed (épicas en orden con
  `sourcePhaseId`, historias en orden de clave, `column` `ToDo`, `assigneeMemberId` y `assigneeName` nulos). Deja
  **`projects_board.json`**.
- `AProjectOfAnotherTenantIs404`: el proyecto existe en el tenant del harness; un cliente del otro tenant (`OtherTenantId`, sembrado,
  con `projects.read`) pide `/tenants/{Other}/projects/{id}` → 404 `projects.project.not_found` (deja
  **`projects_project_other_tenant_not_found.json`**); pide `/tenants/{Tenant}/projects/{id}` → 403 `authorization.denied`. Un id
  inventado en el tenant propio → 404.

RED: la ruta no existe. Cambio: `GetProjectQuery` y su handler, la ruta (y lo que falte del compositor).

**Paso 9 — el alcance cotizado y ningún precio (CA-4, CA-5).** Pruebas primero:

- `TheQuotedScopeIsTheApprovedOneWithoutPrices`: `GET /projects/{id}/quoted-scope` → 200 con las tres fases en orden
  («Integraciones» con `optional` verdadero y `accepted` falso, «App móvil» con los dos verdaderos), el ítem suelto, supuestos y
  exclusiones, horas 8 por ítem. Deja **`projects_quoted_scope.json`**.
- `NoResponseCarriesPricesRatesOrAmounts`: los cuerpos de la lista (manager), la vista previa, la creación, el tablero y el alcance
  cotizado no contienen `1234567` ni `7654321` en el texto crudo, y ningún nombre de propiedad (con `PropertyNamesDeep`, copiado)
  contiene `price`, `rate`, `value`, `amount`, `tax`, `milestone`, `suggested` ni `currency` (sin distinguir mayúsculas).
- `EditingTheQuotationLaterDoesNotChangeTheQuotedScope`: tras crear el proyecto, el plan de la cotización se reescribe por SQL
  (fase «Descubrimiento» renombrada «Descubrimiento v2», un ítem nuevo); `GET …/quoted-scope` y `GET /projects/{id}` siguen
  idénticos a los de antes (comparación del texto crudo).
- `AProjectWithoutQuotationHasNoQuotedScope`: un proyecto sin cotización insertado por SQL en `projects.projects` (`quotation_id`,
  `quotation_number` y `quoted_scope` nulos; el estado que alcanzará la rebanada 4) → `GET …/quoted-scope` 404
  `projects.project.no_quoted_scope` (deja **`projects_quoted_scope_without_quotation.json`**) y `GET /projects/{id}` 200 con
  `quotationId` nulo.

RED: la ruta no existe. Cambio: `GetProjectQuotedScopeQuery` y su handler con los nombres de rol y de tipo de servicio, la ruta.

**Paso 10 — documentación.** README, sección de Proyectos: las seis rutas con permiso y forma, los errores, `projects.work`
(«Trabajar el tablero», sólo en `admin` de fábrica), la migración `AddProjects` (aditiva, tres tablas), el purgador con las tres
tablas y los dos adaptadores. `docs/glosario.md`: los seis términos de § 2 en orden alfabético. Commit `docs(projects): …`.

## 7. Atajos prohibidos

- Leer `quotations.quotations` (o su `jsonb` `project_plan`) con SQL crudo desde Projects o desde un adaptador: va por
  `IQuotationRepository`.
- Referenciar `Modules.Quotations.*`, `Modules.Customers.*` o `Modules.Authorization.*` desde `Modules.Projects.Application`, o
  relajar `ProjectsLayerTests` para que pase.
- Decidir qué fases son épicas en el adaptador de Bootstrapper o duplicar esa regla en la vista previa y en la creación: vive en
  `QuotedScope.IncludedPhases`.
- Copiar `ProjectPlanPhase.Price`, `ProjectPlanItem.Value`, tarifas o montos de `ProjectApproval` a un record de Projects, aunque sea
  para no mostrarlos.
- Responder el 409 de la carrera sólo con la comprobación previa (sin índice único) o traducirlo por `SqlState` sin mirar el nombre
  del índice; traducirlo en Application.
- Armar el status HTTP a mano en un handler o un endpoint.
- Usar `IAuditRecorder` para la auditoría de la creación, o probar sólo el 201 sin la fila de auditoría.
- Olvidar la política de `projects.work` (500 en vez de 403) o meterlo en alguna plantilla de rol.
- Tablas nuevas fuera de `ProjectsTenantDataPurger`, o un `Up` con algo que no sea crear.
- Paginar en bucle `SearchProjectPlansAsync` para listar las aprobadas.
- Simular en las pruebas de integración el repositorio, el `DbContext` o los adaptadores: los dobles sólo en las unitarias y sólo de
  los puertos hacia otros módulos, como las vecinas.
- Pruebas tautológicas (el esperado calculado con `QuotedScope.IncludedPhases` o con el mismo mapeo): los esperados son los literales
  del seed.
- Evidencia tomada a mano.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- Los textos de las descripciones `<summary>` y de los mensajes de error en inglés (`message`), siempre que los visibles en
  español tuteen.
- Si `ProjectsFromQuotation.cs` y `ProjectReads.cs` se parten en más archivos (uno por caso de uso), mientras queden en
  `Modules.Projects.Application`.
- La forma exacta de las consultas de `ProjectRepository.ListAsync` (subconsultas o `GroupJoin`), mientras no cargue las historias y
  pase las pruebas.
- El `ProjectApproval` del seed por SQL (fecha, medio, hitos vacíos), mientras se serialice con las opciones del `DbContext` de
  Quotations y traiga `AcceptedOptionalPhaseIds = [App móvil]`.
- Si los helpers de siembra van en `ProjectsQuotationSeed.cs` o en `ProjectsApiHarness.cs`.
- El nombre del timestamp de la migración y el orden de los commits dentro de un mismo paso.

## Desviaciones del contrato

- **La vista previa no tiene dónde mostrar los ítems sueltos.** `ProjectPlanScope.Items`
  (`src/Modules/Quotations/Modules.Quotations.Domain/ProjectPlan.cs`) son ítems fuera de toda fase, y el contrato de
  `project-preview` sólo trae `epics[] {phaseId, name, stories[]}`. El `POST` sí cumple «una historia por ítem»: los sueltos nacen
  como historias con `epicId` nulo (el contrato lo permite: `epicId?`) y salen en el tablero y en el alcance cotizado. La vista
  previa no los muestra; agregar, por ejemplo, `looseStories[] {itemId, title}` es un cambio de contrato que decide el owner.
- **`email` de `GET /projects/members` viaja como `string?`.** `IUserDirectory.GetEmailsAsync`
  (`src/Modules/Identity/Modules.Identity.Application/IUserDirectory.cs`) no devuelve los ids sin usuario, así que el adaptador no
  puede garantizar el correo; mismo tipo que `ServiceContractsMemberRef.Email`. En la práctica toda membresía activa tiene usuario
  con correo.
