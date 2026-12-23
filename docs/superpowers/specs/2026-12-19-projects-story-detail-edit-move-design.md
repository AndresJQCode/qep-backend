# Proyectos: detalle de la historia, editarla y moverla entre columnas

Tarjeta 559 — `[backend] Proyectos: detalle de la historia, editarla y moverla entre columnas`. Rama
`feature/projects-story-detail-edit-move`, parte de `develop` `a7ec281d6`. Rebanada 2 de 8 de la entrega 2 de Proyectos; se apoya en
la rebanada 1 (`docs/superpowers/specs/2026-12-19-projects-from-quotation-design.md`, ya en `develop`).

## 1. Qué y por qué

Pedido de la tarjeta, literal:

> Que el equipo trabaje las historias: leer el detalle, editar descripción, criterios, responsable, épica y fecha, y moverlas entre
> columnas, con el permiso `projects.work`. Además la cotización de proyecto deja el padrón con `advisorship.read` y elige líder y
> estimador de los miembros elegibles. Rebanada 2 de 8.
>
> Contrato aprobado por el owner (2026-12-18, https://trello.com/c/Xz3nDjlk): base `/api/v1/tenants/{tenantId}/projects`. Todo
> propuesto salvo lo marcado.
> - Rutas:
>   - `GET /projects/{id}/stories/{storyId}` (`projects.read`): `{id, key, title, description?, column, epicId?, assigneeMemberId?,
>     assigneeName?, dueDate?, outOfScope, quotedItem? {text, detail?, phaseName, serviceTypeName?}, criteria[] {id, text, done},
>     activity[] {at, actorName, kind, from?, to?}, allowedActions[]}`. `quotedItem` es `null` en una historia sin ítem cotizado; lo
>     lee del alcance cotizado y no cambia al editar la historia.
>   - `PUT /projects/{id}/stories/{storyId}` (`projects.work`, `If-Match`): `{title, description?, assigneeMemberId?, epicId?,
>     dueDate?, criteria[] {id?, text, done}}`. Reemplaza los criterios (id ausente = nuevo; omitido = se quita).
>   - `POST /projects/{id}/stories/{storyId}/move` (`projects.work`, `If-Match`): `{column}` con `ToDo | InProgress | InReview |
>     Done`; cualquier columna, también hacia atrás (P13).
>   - `GET /projects/members` pasa a ser también la fuente de líder y estimador de la cotización de proyecto. Ya existe, cambia: la
>     cotización de proyecto valida que líder y estimador estén entre esos miembros (P16).
> - Errores: 404 `projects.story.not_found`; 422 `projects.story.assignee_not_eligible` (campo `assigneeMemberId`); 422
>   `projects.story.epic_not_found` (campo `epicId`); validación de `title` (obligatorio, tope 2000), `description` (tope 4000),
>   criterios (tope 50, texto tope 500; claves `criteria[n].text`); 412 con versión vieja; 403 sin `projects.work`.
> - Cada cambio deja una entrada de actividad (creada, movida, asignada, editada) y auditoría.
> - Lo que no cambia: las rutas de la rebanada 1; los cálculos de avance (`storiesDone` cuenta `Done`).

Criterios de aceptación (copiados de la tarjeta):

1. **CA-1.** Con `projects.work`, mover una historia a cualquier columna la deja ahí y actualiza el avance del proyecto; sin el
   permiso responde 403.
2. **CA-2.** Editar la historia no cambia su `quotedItem`.
3. **CA-3.** Un responsable sin `projects.work` ni `projects.manage` responde 422 `projects.story.assignee_not_eligible`.
4. **CA-4.** La actividad registra movimiento, asignación y edición con actor y fecha.
5. **CA-5.** Una versión vieja responde 412.
6. **CA-6.** La cotización de proyecto rechaza un líder o estimador fuera de `GET /projects/members`.

Fuera de esta rebanada: historia nueva, borrar historias y épicas (3); pausado bloquea mover (6); tiempo (7).

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesas «8 · Tablero del proyecto» (flecha) y «9 · Detalle de una
historia» (sin la sección Tiempo).
Necesidad: https://trello.com/c/Xz3nDjlk
Evidencia: API

## 2. Diseño

Todo vive en `Modules.Projects` (Domain → Application → Infrastructure → Api), más un puerto renombrado en `Modules.Quotations`, su
adaptador en `Bootstrapper` y ajustes de siembra en las pruebas. **Ningún módulo de negocio gana una referencia a otro**:
`Modules.Projects.Application` sigue referenciando sólo Tenancy (usa `IMembershipDirectory`, que ya es de `Modules.Tenancy.Application`)
y `Modules.Quotations.Application` no ve Projects (el adaptador del puerto vive en Bootstrapper). `ProjectsLayerTests` y
`QuotationsLayerTests` no cambian y tienen que seguir en verde.

Términos de la tarjeta:

- **Historia** (`ProjectStory`): trabajo concreto del tablero, con clave HU-n por proyecto; nace de un ítem o se agrega. _Evitar:_
  tarea (es de Soporte). — nuevo (ya en `docs/glosario.md` desde la rebanada 1)
- **Columna** (`StoryColumn`): Por hacer, En progreso, En revisión, Hecho. — nuevo (ya en `docs/glosario.md`)
- **Criterio de aceptación** (`AcceptanceCriterion`): condición con casilla que una historia debe cumplir. — nuevo (el paso 10 lo
  agrega a `docs/glosario.md`)

Términos que ya existen y se usan: **Proyecto** (`Project`), **Épica** (`ProjectEpic`), **Alcance cotizado** (`QuotedScope`),
**Ítem** (`QuotedItem` en Projects), **Fase** (`QuotedPhase`), **Tipo de servicio** (`ServiceType`), **Líder** (`Quotation.AdvisorId`,
`LeadMemberId` en el contrato), **Estimador** (`ProjectPlan.EstimatorMemberId`), **Miembros elegibles** (`IProjectsMemberDirectory`,
`GET /projects/members`).

### Decisiones que el spec toma (las (a)–(g) del encargo)

**(a) Dónde vive la versión del `If-Match`.** En el agregado: `Project.Version` (columna `projects.version`, ya `IsConcurrencyToken`
desde la rebanada 1). Es la única versión que el contrato expone: el tablero trae `version` y el detalle no trae ninguna, así que la
flecha del tablero y el panel de detalle mandan la misma. Toda escritura sobre una historia pasa por un método del agregado que llama
`Touch(now)` (`Version++`, `UpdatedAt`): la fila de `projects.projects` se actualiza con `WHERE version = <cargada>` y una carrera
termina en `DbUpdateConcurrencyException` → 412 (`ProjectsUnitOfWork`, rama existente). El handler compara antes `project.Version` con
la del `If-Match` (precedente `UpdateLoanHandler`, `UpdateProjectQuotationHandler`) y responde 412 `concurrency.conflict` con
`RequestConcurrencyException`. Sin `If-Match` (o mal formado): 428 `precondition.if_match_required` con `ProjectsIfMatch` (copia de
`PurchasesIfMatch`; Projects.Api no referencia otro módulo). El `GET` del detalle, el `PUT` y el `move` responden con
`ETag: "<version del proyecto>"` (precedente `ProjectQuotationEndpoints.Ok(httpContext, …)`), además del `version` que ya trae el
tablero. Consecuencia que se acepta: dos personas que mueven historias distintas a la vez chocan (la segunda recibe 412 y relee, como
pide la tarjeta `[frontend]`); una versión por historia exigiría un campo nuevo en el tablero, que el contrato no trae.

**(b) Criterios y actividad.** Dos tablas nuevas más tres columnas nuevas en `project_stories`; la migración `AddStoryDetail` es
aditiva: su `Up` sólo hace `AddColumn` (nulas o con default), `CreateTable`, `CreateIndex` y `AddForeignKey`. No borra, no reescribe
ni convierte nada guardado. El `Down` las quita (permitido).

- `AcceptanceCriterion` (hijo de `ProjectStory`, colección privada `_criteria` como `Project._stories`): `Id`, `TenantId`, `StoryId`,
  `Position` (desde 1, el orden en que se dibuja), `Text` (tope 500), `Done`. Tabla `projects.project_story_criteria`, FK
  `story_id` → `project_stories` en `Cascade` (un criterio no existe sin su historia; quitarlo del arreglo lo borra por huérfano).
  **Sin índice único sobre `(story_id, position)`**: reordenar en un `PUT` chocaría a mitad del `UPDATE` fila por fila (el mismo
  motivo que `ConfigureRole`); el orden lo garantiza el dominio.
- `ProjectStoryActivity` (append-only, calco de `DealStageHistoryEntry` de Pipeline): `Id`, `TenantId`, `ProjectId`, `StoryId`,
  `Ordinal` (1, 2, 3… por historia, lo asigna el agregado con `ProjectStory.ActivityCount`, como `Deal.HistoryCount`: dos filas del
  mismo `SaveChanges` comparten la hora y sólo el ordinal dice cuál fue primero), `Kind` (`StoryActivityKind { Created, Moved,
  Assigned, Edited }`, texto por nombre, 16), `OccurredAt`, `ActorMemberId?`, `FromColumn?`/`ToColumn?` (`StoryColumn`, texto 16),
  `FromMemberId?`/`ToMemberId?`. Tabla `projects.project_story_activities`; índice único `IX_project_story_activities_story_ordinal`
  `(story_id, ordinal)` (la red; la versión del proyecto ya serializa las escrituras), índice `(tenant_id, story_id)`. FK `story_id` →
  `project_stories` en `NoAction`: la rebanada 3 decide qué pasa con la actividad al quitar una historia (mismo criterio que la FK de
  la épica). El agregado acumula las filas en `_pendingActivity` y las entrega con `PullActivity()`; `ProjectsUnitOfWork.SaveChangesAsync`
  las agrega al `DbContext` antes de guardar, recorriendo los `Project` rastreados (calco de `PipelineUnitOfWork` con
  `Deal.PullHistory()`), así la actividad commitea o revierte con el cambio.
- Columnas nuevas en `project_stories`: `description` (`varchar(4000)`, nula), `due_date` (`date`, nula), `activity_count` (`integer`,
  no nula, `defaultValue: 0`). Las historias que ya existen quedan con `activity_count = 0` y sin descripción ni fecha.
- Qué fila deja cada cambio: `Created` al crear la historia (`Project.CreateFromQuotation`, una por historia, `ToColumn = ToDo`);
  `Moved` con `FromColumn`/`ToColumn`; `Assigned` con `FromMemberId`/`ToMemberId` (cualquiera de los dos puede ser `null`: «sin
  asignar»); `Edited` sin `from`/`to`, una sola por `PUT` cuando cambia el título, la descripción, la épica, la fecha o los criterios
  (texto, casilla, orden o cantidad). Un `PUT` que cambia responsable **y** otra cosa deja `Assigned` y después `Edited`. Un `PUT` o
  un `move` que no cambia nada no deja fila, no sube la versión, no audita ni guarda (precedente `UpdateProjectQuotationHandler`:
  «una lista de editó vacíos esconde las ediciones que sí importan»), pero sí valida el `If-Match`.
- Sin *backfill* de `Created` para las historias creadas antes de esta migración: la rebanada 1 está en `develop` sin despliegue
  (`docs/estado.md`, fila «Proyectos: crear el proyecto…»), así que sólo existen en bases de desarrollo; su detalle sale sin esa fila.

**(c) Responsable elegible sin referenciar otro módulo.** El puerto ya existe: `IProjectsMemberDirectory.IsEligibleAsync` (activa y con
`projects.work` o `projects.manage`, adaptador `src/Bootstrapper/ProjectsMemberDirectory.cs`). El handler del `PUT` lo llama **sólo si
`assigneeMemberId` cambia** y no es `null` (precedente `UpdateLoanHandler`: «Sólo lo que cambia se valida: un encargado que perdió el
permiso … no bloquea corregir la nota»); falla → `ProjectsDomainException(ProjectsErrorCodes.StoryAssigneeNotEligible, …,
{ ["AssigneeMemberId"] = ["Elige a alguien que pueda trabajar en proyectos."] })` → 422 con `errors.assigneeMemberId`. Quitar el
responsable (`null`) siempre se permite.

**(d) Líder y estimador de la cotización de proyecto.** Hoy se validan en `Modules.Quotations.Application/ProjectPlanMembers.EnsureActiveAsync`
(llamado por `CreateProjectQuotationHandler` y `UpdateProjectQuotationHandler`) con el puerto `IQuotationActiveMembers`, cuyo adaptador
es `src/Bootstrapper/PipelineActiveMembers.cs` (membresía `Active`, sin mirar permisos: D-10 del spec 2026-12-15). «Deja el padrón con
`advisorship.read`» se verificó en `qep-frontend` (`develop`): los selectores de líder y estimador usan `useActiveMembers`, que llama
`GET /memberships` y exige `advisorship.read` (`src/features/projects/CLAUDE.md`, nota «Líder y estimador se eligen del padrón… hasta
que el backend exponga los miembros elegibles»). Del lado del backend `GET /projects/members` ya existe con `projects.read` y **no
cambia**; lo que cambia es la regla de la cotización: líder y estimador tienen que ser miembros elegibles de Proyectos, la misma regla
de ese endpoint. Se hace así:

- `IQuotationActiveMembers` se **renombra** a `IQuotationProjectMembers` con `Task<IReadOnlySet<Guid>> FindEligibleAsync(Guid tenantId,
  IReadOnlyCollection<Guid> memberIds, CancellationToken)` (mismo archivo renombrado, `<summary>` nuevo). No se le cambia el sentido
  conservando el nombre: «active» mentiría.
- Adaptador nuevo `src/Bootstrapper/QuotationProjectMembers.cs`: `QuotationProjectMembers(IProjectsMemberDirectory directory) :
  IQuotationProjectMembers`, que llama `directory.IsEligibleAsync` por cada id distinto (son dos como mucho) y devuelve los elegibles.
  **Una sola fuente de la regla** (`ProjectsMemberDirectory`): lo que ofrece `GET /projects/members` y lo que acepta la cotización no
  pueden divergir. Bootstrapper puede referenciar los dos módulos (precedente `ProjectRoleQuotationCounts`, en sentido contrario).
- `PipelineActiveMembers` deja de implementar el puerto de Quotations (queda sólo `IPipelineActiveMembers`) y su `<summary>` pierde
  el párrafo de la cotización. `QuotationsRegistration` registra `IQuotationProjectMembers` → `QuotationProjectMembers` en lugar de la
  línea de `IQuotationActiveMembers`.
- `ProjectPlanMembers.EnsureActiveAsync` pasa a `EnsureEligibleAsync`, mismo código `quotation.project.member_invalid`
  (`ProjectErrors.MemberInvalid`, ya existe) y mismo mapa por campo, con mensajes nuevos: «Quien lidera la cotización tiene que poder
  trabajar en proyectos.» y «Quien estima el alcance tiene que poder trabajar en proyectos.». Crear y editar siguen validando
  **los dos** campos siempre (comportamiento actual; el `MemberSelect` del frontend ya espera `member_invalid` sobre un miembro que se
  conserva y dejó de ser elegible).
- Límite conocido, sin cambio: con tarea de estimación y `support` prendido, el estimador lo escribe el consumidor
  `quotations.support-events` al reasignarse la tarea en Soporte (`ProjectEstimationTaskReassignedApplier`, regla de
  `.claude/rules/quotations-pos-catalog.md`); ese camino no es una elección en el formulario y no se valida contra
  `GET /projects/members` (sigue exigiendo lo que ya exige: `projects.read`). El contrato habla del formulario («elige líder y
  estimador»).

**(e) `allowedActions[]`.** El tablero de la rebanada 1 (`ProjectBoardDto.AllowedActions`) va vacío «hasta que existan las acciones
del tablero: cada rebanada agrega la suya» (`ProjectBoardComposer`). Esta rebanada agrega las dos y el detalle **reutiliza el mismo
cálculo**: enum `ProjectBoardAction { MoveStory, EditStory }` (viaja por nombre, como `ProjectQuotationAction`) y
`ProjectBoardActions.For(IExecutionContext)` que devuelve `[MoveStory, EditStory]` con `projects.work` y `[]` sin él. Lo usan
`ProjectBoardComposer` (tablero) y `ProjectStoryDetailComposer` (detalle). La tarjeta `[frontend]` pide justo esto: «flecha… sólo con
`projects.work` (por `allowedActions`)» y «sin `projects.work`, todo de sólo lectura». La rebanada 6 sumará el estado pausado a esta
misma función.

**(f) `quotedItem`.** Se lee de `Project.QuotedScope` (la foto inmutable de la rebanada 1) por `ProjectStory.SourceItemId`, con un
método nuevo del dominio `QuotedScope.Locate(Guid itemId)` → `QuotedItemLocation(QuotedItem Item, QuotedPhase? Phase)?` (busca en
las fases y después en los ítems sueltos; `null` si no está). `phaseName` = `Phase?.Name`; `serviceTypeName` del
`IServiceTypeRepository.ListAsync` del módulo (archivados incluidos, como `GetProjectQuotedScopeHandler`) por `Item.ServiceTypeId`.
Ningún método de edición toca `QuotedScope` ni `SourceItemId`/`ServiceTypeId` de la historia: `quotedItem` no cambia al editar
(CA-2). Historia sin `SourceItemId`, o proyecto sin `QuotedScope` → `quotedItem: null`.

**(g) `storiesDone`.** Es derivado, no guardado: `ProjectRepository.ListAsync` lo cuenta en SQL
(`ProjectStories.Count(story => … && story.Column == StoryColumn.Done)`). Mover a `Done` (o sacar de `Done`) lo cambia solo; no hay
contador que mantener.

### Dominio (`Modules.Projects.Domain`)

- `ProjectStory.cs` (modificar): suma `DescriptionMaxLength = 4000`, `MaxCriteria = 50`, `Description` (`string?`), `DueDate`
  (`DateOnly?`), `ActivityCount` (`int`), `Criteria` (`IReadOnlyList<AcceptanceCriterion>`, campo privado `_criteria`). Métodos
  `internal` que sólo llama el agregado: `Move(StoryColumn)` → `bool` (cambió), `Edit(StoryEdit)` → `bool` (cambió algo de lo
  «editable»), `Assign(Guid?)` → `bool`, `NextActivityOrdinal()` → `++ActivityCount`. `FromItem` deja `ActivityCount = 1` (la fila
  `Created`). Título recortado, vacío o > 2000 → `ArgumentException` (red; el 422 con campo lo da el validador); descripción recortada,
  vacía → `null`, > 4000 → `ArgumentException`.
- `AcceptanceCriterion.cs` (nuevo): `TextMaxLength = 500`; constructor interno; `Place(string text, bool done, int position)` →
  `bool` (cambió).
- `StoryEdit` (record nuevo, en `ProjectStory.cs`): `(string Title, string? Description, Guid? EpicId, DateOnly? DueDate,
  IReadOnlyList<AcceptanceCriterionInput> Criteria)`; `AcceptanceCriterionInput(Guid? Id, string Text, bool Done)`.
- Reemplazo de criterios (dentro de `ProjectStory.Edit`), en este orden, calco de `ProjectRoleCatalog.Replace`: más de 50 →
  `ProjectsDomainException(validation.failed, { ["Criteria"] = ["Puedes guardar hasta 50 criterios."] })` (red: el validador lo
  frena antes); un `Id` repetido → `{ ["Criteria[n].Id"] = ["Hay criterios repetidos en la lista."] }`; un `Id` que no es de esta
  historia → `{ ["Criteria[n].Id"] = ["Ese criterio ya no está en la historia; recarga y vuelve a intentar."] }`. Después: los que
  traen id se actualizan en su lugar (`Place`), los sin id nacen con `Guid.CreateVersion7()`, los guardados que no vienen se quitan de
  `_criteria` (EF los borra por huérfanos), y cada uno queda en la posición de su índice + 1.
- `ProjectStoryActivity.cs` (nuevo): la fila y `StoryActivityKind`. Factorías `internal` `Created`, `Moved`, `Assigned`, `Edited`.
- `Project.cs` (modificar):
  - `CreateFromQuotation(…, Guid? actorMemberId, DateTimeOffset now)` (parámetro nuevo antes de `now`): además de lo que ya hace,
    deja una `Created` por historia con ese actor.
  - `MoveStory(Guid storyId, StoryColumn column, Guid actorMemberId, DateTimeOffset now)` → `bool`: historia del agregado (si no
    está, `InvalidOperationException`: el handler ya respondió 404); si cambia, `Moved` + `Touch(now)`.
  - `EditStory(Guid storyId, Guid? assigneeMemberId, StoryEdit edit, Guid actorMemberId, DateTimeOffset now)` →
    `IReadOnlyList<string>` con los campos que cambiaron (para la auditoría, en este orden posible: `title`, `description`,
    `assigneeMemberId`, `epicId`, `dueDate`, `criteria`). Un `EpicId` que no es una épica de **este** proyecto →
    `ProjectsDomainException(ProjectsErrorCodes.StoryEpicNotFound, …, { ["EpicId"] = ["Esa épica ya no está en el proyecto."] })`
    antes de tocar nada. Si cambia el responsable: `Assigned`; si cambia algo más: `Edited`; con algún cambio, `Touch(now)`.
  - `PullActivity()` y el `Touch` privado (`Version++`, `UpdatedAt = now`).
- `QuotedScope.cs` (modificar): `QuotedItemLocation` y `Locate`.
- `ProjectsErrorCodes.cs` (modificar): `StoryAssigneeNotEligible = "projects.story.assignee_not_eligible"`,
  `StoryEpicNotFound = "projects.story.epic_not_found"`.

### Aplicación (`Modules.Projects.Application`)

- `ProjectsCaller` (nuevo, en `ProjectStories.cs`): calco de `PipelineCaller` — la membresía activa de quien llama, resuelta una vez
  por request con `IMembershipDirectory.FindActiveMembershipIdAsync(executionContext.SubjectId, tenantId)`; `FindAsync` (nula) y
  `RequireAsync` (sin membresía activa → 403 `authorization.denied`, «no hay a quién atribuir el cambio», como
  `QuotationAdvisorResolver`). `PUT` y `move` usan `RequireAsync`; la creación de la rebanada 1 usa `FindAsync` y pasa el resultado
  como actor de las `Created` (no cambia su comportamiento: quien crea sin membresía activa sigue pudiendo crear; la fila sale con
  actor `null` y `actorName` «Sin nombre»).
- `IProjectRepository` (modificar): `FindAsync` documenta que trae también los criterios de cada historia (una sola forma del agregado:
  ninguna instancia tiene historias con criterios a medio cargar); método nuevo `Task<IReadOnlyList<ProjectStoryActivity>>
  ListActivityAsync(Guid tenantId, Guid storyId, CancellationToken)` (sin seguimiento, `Ordinal` descendente: lo último arriba).
- `ProjectsPermissions`: sin cambios (`Work` ya existe con su política desde la rebanada 1).
- `ProjectsNotFound.Story(Guid id)` → `ResourceNotFoundException("projects.story.not_found", …)`.
- `ProjectsAuditActions`: `StoryUpdated = "projects.story.updated"`, `StoryMoved = "projects.story.moved"`, `Resources.Story = "story"`.
  Por `IProjectsAuditPublisher` (camino atómico del módulo), **no** por `IAuditRecorder` (su fila se perdería: comentario de
  `ProjectsAuditPublisher`).
- `ProjectBoardActions` y `ProjectBoardAction` (nuevos, en `ProjectStories.cs`), ver (e). `ProjectBoardComposer` recibe además
  `IExecutionContext` y llena `AllowedActions` con ellos.
- `ProjectStoryDetailComposer` (nuevo, público, registrado): una llamada a `FindNamesAsync` con el responsable, los actores y los
  `From/ToMemberId` de la actividad; `IServiceTypeRepository.ListAsync` sólo si el ítem cotizado tiene tipo de servicio; criterios por
  `Position`; actividad tal como la devuelve el repositorio. `actorName` = nombre o «Sin nombre» (actor `null` o membresía sin
  nombre); `from`/`to`: en `Moved` los nombres de columna (`ToDo`…), en `Assigned` el nombre del miembro (o «Sin nombre» si no
  resuelve, `null` si es «sin asignar»), en `Created`/`Edited` `null`.

Casos de uso, todos con `ProjectsAuthorization.EnsureAsync` primero (otra empresa en la ruta o permiso faltante → 403
`authorization.denied`; módulo apagado → 403 `tenancy.module_not_enabled`):

| Caso de uso (archivo `ProjectStories.cs`) | Permiso | Orden |
| --- | --- | --- |
| `GetProjectStoryQuery(Guid TenantId, Guid ProjectId, Guid StoryId)` → `ProjectStoryDetailDto` | read | `FindAsync` o 404 `projects.project.not_found`; historia del proyecto o 404 `projects.story.not_found`; `ListActivityAsync`; compositor |
| `UpdateProjectStoryCommand(Guid TenantId, Guid ProjectId, Guid StoryId, long ExpectedVersion, UpdateProjectStoryRequest Request)` → `ProjectStoryDetailDto` | work | validador → `ProjectsCaller.RequireAsync` → proyecto 404 → historia 404 → versión 412 → responsable elegible si cambia (422) → `Project.EditStory` (épica 422, criterios) → si hubo cambios: auditoría `projects.story.updated` con los campos y `SaveChangesAsync` → compositor |
| `MoveProjectStoryCommand(Guid TenantId, Guid ProjectId, Guid StoryId, long ExpectedVersion, MoveProjectStoryRequest Request)` → `ProjectStoryDetailDto` | work | validador → `RequireAsync` → proyecto 404 → historia 404 → versión 412 → `Project.MoveStory` → si cambió: auditoría `projects.story.moved` `["column"]` y `SaveChangesAsync` → compositor |

Validadores (texto libre ⇒ validador aunque el dominio valide):

- `UpdateProjectStoryValidator : AbstractValidator<UpdateProjectStoryRequest>`: `Title` `NotEmpty` («Escribe el título de la
  historia.») y recortado ≤ 2000 («El título admite hasta 2000 caracteres.»); `Description` recortada ≤ 4000 («La historia de usuario
  admite hasta 4000 caracteres.»); `AssigneeMemberId` y `EpicId`, si vienen, distintos de `Guid.Empty`; `Criteria` `NotNull` («Envía la
  lista de criterios, aunque esté vacía.») y `Count ≤ 50` («Puedes guardar hasta 50 criterios.»); `RuleForEach(Criteria).NotNull()
  .ChildRules`: `Id` si viene ≠ `Guid.Empty`, `Text` `NotEmpty` («Escribe el criterio.») y recortado ≤ 500 («Cada criterio admite hasta
  500 caracteres.»). Claves resultantes: `title`, `description`, `assigneeMemberId`, `epicId`, `criteria`, `criteria[n].text`,
  `criteria[n].id` (calco de `ReplaceProjectRolesValidator`).
- `MoveProjectStoryValidator : AbstractValidator<MoveProjectStoryRequest>`: `Column` uno de los nombres de `StoryColumn` sin distinguir
  mayúsculas y no un número («Usa una de: ToDo, InProgress, InReview, Done.»), clave `column`. El handler lo convierte por nombre como
  `ListProjectsHandler.ParseStatus`.

DTOs nuevos en `ProjectStoryDtos.cs` (Application), cada uno con su motivo de BFF en el `<summary>`:

```csharp
public sealed record UpdateProjectStoryRequest(string? Title, string? Description, Guid? AssigneeMemberId, Guid? EpicId,
    DateOnly? DueDate, IReadOnlyList<AcceptanceCriterionRequest>? Criteria);   // anulables: su ausencia es validation.failed con campo
public sealed record AcceptanceCriterionRequest(Guid? Id, string? Text, bool Done);
public sealed record MoveProjectStoryRequest(string? Column);
public sealed record ProjectStoryDetailDto(Guid Id, string Key, string Title, string? Description, string Column, Guid? EpicId,
    Guid? AssigneeMemberId, string? AssigneeName, DateOnly? DueDate, bool OutOfScope, StoryQuotedItemDto? QuotedItem,
    IReadOnlyList<AcceptanceCriterionDto> Criteria, IReadOnlyList<StoryActivityDto> Activity, IReadOnlyList<string> AllowedActions);
public sealed record StoryQuotedItemDto(string Text, string? Detail, string? PhaseName, string? ServiceTypeName);
public sealed record AcceptanceCriterionDto(Guid Id, string Text, bool Done);
public sealed record StoryActivityDto(DateTimeOffset At, string ActorName, string Kind, string? From, string? To);
```

Motivos que van escritos: `Column` y `Kind` por nombre (el diccionario lo tiene el frontend); `AssigneeName`, `ActorName`,
`ServiceTypeName`, `PhaseName` y los nombres de `From`/`To` de una asignación vienen resueltos para que el panel no cruce ids;
`QuotedItem` es `null` explícito (no se omite) en la historia sin ítem, así el panel esconde «Ítem cotizado» sin saber de dónde nace;
los criterios llegan en orden y la colección que se edita vuelve entera (lo que el formulario repinta); la actividad llega de la más
nueva a la más vieja, que es como se dibuja; ningún campo de precio.

### Infraestructura (`Modules.Projects.Infrastructure`)

- `ProjectsDbContext`: `ConfigureStory` suma `description` (4000), `due_date`, `activity_count` (default 0), la navegación `Criteria`
  (`HasMany(...).WithOne().HasForeignKey(c => c.StoryId).OnDelete(Cascade)`, `UsePropertyAccessMode(Field)`); `ConfigureCriterion`
  (tabla `project_story_criteria`: `id` `ValueGeneratedNever`, `tenant_id`, `story_id`, `position`, `text` 500, `done`; índice
  `IX_project_story_criteria_story` `(story_id)`) y `ConfigureStoryActivity` (tabla `project_story_activities` como en (b), `kind`,
  `from_column`, `to_column` por nombre; FK a la historia `NoAction`, sin navegación). `DbSet`s `StoryCriteria` y `StoryActivities`.
  Sin `CHECK` sobre `kind` ni las columnas: un valor nuevo sería una migración de contrato.
- `ProjectRepository.FindAsync`: `.Include(p => p.Stories).ThenInclude(s => s.Criteria)` además de lo que trae, con `AsSplitQuery`.
  `ListActivityAsync` nuevo.
- `ProjectsUnitOfWork.SaveChangesAsync`: antes de guardar, `dbContext.StoryActivities.AddRange(entry.Entity.PullActivity())` por cada
  `Project` rastreado (calco de `PipelineUnitOfWork`). Las ramas de error existentes no cambian.
- `ProjectsTenantDataPurger`: `project_story_activities` y `project_story_criteria` en `Tables` y en `PurgeAsync`, **antes** de
  `project_stories` (FK).
- Migración `AddStoryDetail` generada con el factory de diseño:
  `dotnet ef migrations add AddStoryDetail --project src/Modules/Projects/Modules.Projects.Infrastructure --context ProjectsDbContext -o Persistence/Migrations`.
  Aditiva: un pod viejo ignora las columnas y tablas nuevas.

### API (`ProjectsEndpoints`)

En el grupo existente `/api/v1/tenants/{tenantId:guid}/projects`:

| Ruta | Política | Handler del endpoint | Produce |
| --- | --- | --- | --- |
| `GET /{id:guid}/stories/{storyId:guid}` | `ProjectsPermissions.Read` | `GetStoryAsync` | 200 `ProjectStoryDetailDto` + `ETag`; 403, 404 |
| `PUT /{id:guid}/stories/{storyId:guid}` | `ProjectsPermissions.Work` | `UpdateStoryAsync` (`ProjectsIfMatch.RequireVersion(httpContext, "project")`) | 200 `ProjectStoryDetailDto` + `ETag`; 403, 404, 412, 422, 428 |
| `POST /{id:guid}/stories/{storyId:guid}/move` | `ProjectsPermissions.Work` | `MoveStoryAsync` (ídem) | 200 `ProjectStoryDetailDto` + `ETag`; 403, 404, 412, 422, 428 |

`ProjectsIfMatch.cs` (nuevo en `Modules.Projects.Api`): copia literal de `PurchasesIfMatch` con su comentario «si cambias cómo se lee
el header, cambia todas».

### Quotations y Bootstrapper

- `src/Modules/Quotations/Modules.Quotations.Application/IQuotationActiveMembers.cs` → `IQuotationProjectMembers.cs` (renombrar).
- `ProjectPlanMembers.cs`, `CreateProjectQuotation.cs`, `UpdateProjectQuotation.cs`: el puerto renombrado y `EnsureEligibleAsync`.
- `src/Bootstrapper/QuotationProjectMembers.cs` (nuevo), `src/Bootstrapper/PipelineActiveMembers.cs` (pierde la segunda interfaz),
  `src/Bootstrapper/Registration/QuotationsRegistration.cs` (registro), `src/Bootstrapper/Registration/ProjectsRegistration.cs` (tres
  handlers, dos validadores, `ProjectsCaller`, `ProjectStoryDetailComposer`).

### Desviaciones del contrato

- **`quotedItem.phaseName` viaja como `string?`.** El contrato lo da no nulo, pero la rebanada 1 crea historias de los ítems sueltos
  del alcance (`QuotedScope.Items`, `src/Modules/Projects/Modules.Projects.Domain/Project.cs`, `CreateFromQuotation`), que no tienen
  fase. Para esas historias `phaseName` es `null`; la alternativa (un texto inventado como «Sin fase») sería un texto de producto que
  el contrato no da.
- **Una clave de validación más: `criteria[n].id`.** El contrato nombra `criteria[n].text`; un id repetido o que no es de la historia
  sale `422 validation.failed` con `errors["criteria[n].id"]` (mismo patrón que `ProjectRoleCatalog.Replace`). Sólo lo alcanza un
  cliente con datos viejos sin pasar por el 412 o un cliente defectuoso.
- **428 `precondition.if_match_required` sin `If-Match`.** El contrato sólo dice `If-Match` y 412; el 428 es el de todo el repo
  (`PurchasesIfMatch`, `LoansEndpoints.RequireVersion`, `QuotationsIfMatch`).
- **`ETag` en las respuestas del detalle, `PUT` y `move`.** Cabecera, no campo: la versión del proyecto, para que el panel pueda
  mandar el siguiente `If-Match` sin releer el tablero (precedente `ProjectQuotationEndpoints`).
- **Los valores de `allowedActions` los define esta rebanada**: `MoveStory` y `EditStory` (ver (e)); el contrato no los nombra y la
  rebanada 1 los dejó a «cada rebanada». Van en la tarjeta `[frontend]` al cerrar.
- **403 sin membresía activa en `PUT`/`move`.** Quien tiene `projects.work` pero no tiene membresía activa en el tenant no puede quedar
  como actor de la actividad (precedente `PipelineCaller.RequireAsync`, `QuotationAdvisorResolver`). En producción los permisos salen
  de la membresía, así que sólo lo alcanza el stub de pruebas.

### Alternativas descartadas

- **Camino corto: guardar criterios y actividad como `jsonb` en `project_stories`.** Evita dos tablas, pero la actividad es
  append-only con orden propio y los criterios se reemplazan por id; el precedente del repo para historial es tabla
  (`deal_stage_history`, historial de cotizaciones) y `jsonb` queda para fotos inmutables (`QuotedScope`).
- **Versión por historia.** Más fina contra choques, pero el contrato no la expone en el tablero ni en el detalle; agregarla es cambio
  de contrato.
- **Validar en Quotations con `IRolePermissionChecker` (Authorization) o leyendo `projects.work` por su cuenta.** Duplicaría la regla
  de `ProjectsMemberDirectory` y `Modules.Quotations.Application` ganaría una dependencia que `QuotationsLayerTests` prohíbe; el
  adaptador en Bootstrapper la reutiliza.
- **Cambiar el adaptador de `IQuotationActiveMembers` conservando el nombre.** El nombre diría «activos» y la regla sería «elegibles»;
  además `PipelineActiveMembers` lo comparte con Pipeline.
- **Repositorio propio de historias (`IProjectStoryRepository`).** La historia es hija del agregado y la versión vive en `Project`:
  escribir la historia por fuera dejaría el `Touch` del proyecto a cargo de cada handler.
- **Cargar sólo la historia pedida con un *filtered include*.** Dejaría instancias de `Project` con historias a medio cargar (trampa
  para la siguiente rebanada); se carga el agregado entero.
- **`IAuditRecorder` para la auditoría.** Se perdería la fila.
- **Validar el responsable en cada `PUT` aunque no cambie.** Bloquearía corregir la descripción de una historia cuyo responsable perdió
  el permiso (precedente `UpdateLoanHandler`).
- **Backfill de `Created` en el `Up`.** Innecesario (rebanada 1 sin despliegue) y sería escribir datos en una migración.

### Fuera de alcance (anotado para la sesión que cierra)

- `Modules.Projects` guarda ids de membresía (`responsible_member_id`, `assignee_member_id` desde la rebanada 1; ahora también
  `actor_member_id`, `from_member_id`, `to_member_id`) y no registra un `IUserReferenceProbe`. Es una deuda heredada de la rebanada 1,
  no de esta tarjeta; se nombra en el comentario de cierre para que se cree su tarjeta `Deuda:`.

## 3. Código a imitar

| Pieza nueva | Archivo que hace lo mismo |
| --- | --- |
| Historial append-only con ordinal que acumula el agregado y guarda la unidad de trabajo | `src/Modules/Pipeline/Modules.Pipeline.Domain/DealStageHistoryEntry.cs`, `src/Modules/Pipeline/Modules.Pipeline.Domain/Deal.cs` (`HistoryCount`, `PullHistory`, `Record`), `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Persistence/PipelineUnitOfWork.cs` |
| Mapeo EF del historial | `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Persistence/PipelineDbContext.cs` (`deal_stage_history`) |
| Colección hija reemplazada por id (criterios) | `src/Modules/Projects/Modules.Projects.Domain/ProjectRoleCatalog.cs` (`Replace`), `src/Modules/Projects/Modules.Projects.Domain/Project.cs` (`_stories`) |
| Mapeo EF de hijos con campo privado | `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsDbContext.cs` (`ConfigureProject`, navegación `Stories`) |
| Validador con hijos y claves `x[n].y` | `src/Modules/Projects/Modules.Projects.Application/ProjectRoles.cs` (`ReplaceProjectRolesValidator`) |
| `If-Match` → versión, 428 sin él, 412 en el handler | `src/Modules/Purchases/Modules.Purchases.Api/PurchasesIfMatch.cs`, `src/Modules/Loans/Modules.Loans.Application/UpdateLoan.cs`, `src/Modules/Quotations/Modules.Quotations.Application/UpdateProjectQuotation.cs` |
| `ETag` en la respuesta | `src/Modules/Quotations/Modules.Quotations.Api/ProjectQuotationEndpoints.cs` (`Ok(httpContext, …)`) |
| Actor como membresía activa de quien llama | `src/Modules/Pipeline/Modules.Pipeline.Application/PipelineSupport.cs` (`PipelineCaller`) |
| Nombres de actores en una sola lectura | `src/Modules/Wms/Modules.Wms.Application/Inventory/MovementActorNamer.cs`, `src/Modules/Pipeline/Modules.Pipeline.Application/DealDetailBuilder.cs` |
| `allowedActions` por nombre | `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationActions.cs` |
| Validar sólo lo que cambia | `src/Modules/Loans/Modules.Loans.Application/UpdateLoan.cs` (`AssigneeMemberId != loan.AssigneeMemberId`) |
| «Guardar sin cambios no deja fila» | `src/Modules/Quotations/Modules.Quotations.Application/UpdateProjectQuotation.cs` (`summary is not null`) |
| Compositor compartido entre handlers | `src/Modules/Projects/Modules.Projects.Application/ProjectReads.cs` (`ProjectBoardComposer`) |
| Puerto con adaptador en Bootstrapper que delega en otro módulo | `src/Bootstrapper/ProjectRoleQuotationCounts.cs`, `src/Bootstrapper/PipelineActiveMembers.cs` |
| Prueba de que el `Up` sólo crea o agrega | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsMigrationTests.cs` |
| Siembra del proyecto y miembros con roles reales | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsQuotationSeed.cs` (`SetUpApprovedAsync`, `SeedMembersAsync`), `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsReadApiTests.cs` (`CreateProjectAsync`) |
| `SendAsync` con `If-Match` y evidencia | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationPlanApiTests.cs` (`SendAsync(…, evidence, ifMatch)`), `ProjectsApiHarness.SendAsync` |
| Rol propio con un permiso para un miembro sembrado | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationsApiHarness.cs` (`SeedCustomRoleAsync`, `SeedMemberAsync`) |
| Purgador y su prueba | `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsTenantDataPurger.cs`, `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsTenantDataPurgerTests.cs` |
| Dobles de puertos en unitarias | `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectsTestDoubles.cs`, `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationsTestDoubles.cs` (`StubQuotationActiveMembers`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «IMPORTANTE: el `Up` de una migración nunca borra datos»: `AddStoryDetail` sólo agrega columnas nulas o con default,
  crea dos tablas, índices y FK; lo fija `ProjectsMigrationTests`. Antes del merge se revisa el `Up` y se le informa al owner.
- `CLAUDE.md`, «Aislamiento de tenant, doble capa»: política en cada ruta y `ProjectsAuthorization.EnsureAsync` en cada handler; otra
  empresa en la ruta es 403, nunca 404; todo método de repositorio recibe `tenantId` (`ListActivityAsync` también).
- `CLAUDE.md`, «Un permiso nuevo necesita dos mitades»: no hay permiso nuevo; `projects.work` y su política ya existen
  (`ProjectsRegistration.AddProjectsModulePolicies`). Las rutas nuevas usan `RequireAuthorization(ProjectsPermissions.Work)`.
- `CLAUDE.md`, «Las APIs se construyen como backend for frontend»: nombres resueltos, enums por nombre, `null` explícito en
  `quotedItem`, colección editable que vuelve entera y en orden, motivo en cada `<summary>`.
- `CLAUDE.md`, «Un caso de uso con texto libre lleva validador de FluentValidation aunque el dominio ya valide» y «Ningún status HTTP se
  arma a mano»: 404 `ResourceNotFoundException`, 412 `RequestConcurrencyException`, 428 `PreconditionRequiredException`, 422
  `ProjectsDomainException`/`ValidationException`; el mapeo es de `src/Api/ApiExceptionHandler.cs` (las claves de `errors` salen en
  camelCase por `ErrorKeyCasing.ToCamelCasePath`: no hay `OverridePropertyName`).
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeyTests.cs`: los dos validadores nuevos cambian
  `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`; se regenera con lo que la prueba deja en
  `ValidationErrorKeys.actual.txt` y se revisa línea por línea.
- `CLAUDE.md`, «Auditoría y outbox en la misma transacción»: auditoría por `IProjectsAuditPublisher` y actividad por la unidad de
  trabajo, en el mismo `SaveChanges` que el cambio; las pruebas afirman la fila de auditoría y la actividad, no sólo el 200.
- `CLAUDE.md`, «Convenciones del backend», y `tests/ArchitectureTests/ArchitectureTests/ProjectsLayerTests.cs` /
  `QuotationsLayerTests.cs`: ninguna referencia nueva entre módulos de negocio; el cruce Quotations → Projects va por puerto con
  adaptador en Bootstrapper.
- `CLAUDE.md`, «Specs, planes y contratos no piden aprobación»: tocar `ValidationErrorKeys.snapshot.txt` (bajo `tests/ArchitectureTests/`)
  puede disparar el aviso «Requiere autorización del owner» del gate; no frena, se nombra en el comentario de cierre con su motivo, junto
  con las desviaciones de § 2.
- `.claude/rules/tenancy-y-servicios.md`, «Eliminar una empresa»: las dos tablas nuevas tienen `tenant_id` y van en
  `ProjectsTenantDataPurger`, o `TenantDeletionCoverageTests` falla.
- `.claude/rules/build-y-despliegue.md`, «Toda migración es expand/contract» y «Las migraciones se generan con el factory de diseño»
  (comando en § 2).
- `.claude/rules/quotations-pos-catalog.md`, «El estimador de una cotización con tarea de estimación lo escribe el consumidor
  `quotations.support-events`…»: el camino del consumidor no cambia (§ 2 (d)); la validación nueva es la del formulario.
- `.claude/rules/pruebas-y-entorno-local.md`, «El stub de desarrollo concede sólo los permisos de tenancy»: cada cliente pide
  `projects.*` por `X-Permissions`; quién es elegible se calcula con los roles de la base, así que los miembros se siembran con roles
  reales (los de `ProjectsQuotationSeed.SeedMembersAsync`), y el cliente que escribe usa el `UserId` de una membresía activa como
  `X-Subject-Id` (lo exige `ProjectsCaller`).
- `.claude/rules/sql-entre-modulos.md`: no aplica entrada nueva; el adaptador nuevo pasa por `IProjectsMemberDirectory`, sin SQL.
- `SnapshotText.Fit` (`BuildingBlocks.Domain`): no aplica a lo que escribe el usuario (título, descripción, criterio), que se valida y
  se rechaza con 422 en vez de recortarse; sigue aplicando sólo a las fotos de la rebanada 1.
- `CLAUDE.md`, «Cómo se escriben los mensajes» (tuteo en los mensajes de § 2) y «Edita los `.cs` con la herramienta de edición» (sin
  mojibake en «Esa épica ya no está en el proyecto.», «Sin nombre» y los mensajes con tilde).

## 5. Archivos

Dominio (`src/Modules/Projects/Modules.Projects.Domain/`):

- `ProjectStory.cs` (modificar): descripción, fecha, `ActivityCount`, criterios, `StoryEdit`, `AcceptanceCriterionInput`, métodos
  internos `Move`, `Edit`, `Assign`.
- `AcceptanceCriterion.cs` (nuevo): el criterio de aceptación.
- `ProjectStoryActivity.cs` (nuevo): la fila de actividad y `StoryActivityKind`.
- `Project.cs` (modificar): actor en `CreateFromQuotation`, `MoveStory`, `EditStory`, `PullActivity`, `Touch`.
- `QuotedScope.cs` (modificar): `QuotedItemLocation` y `Locate`.
- `ProjectsErrorCodes.cs` (modificar): `StoryAssigneeNotEligible`, `StoryEpicNotFound`.

Aplicación (`src/Modules/Projects/Modules.Projects.Application/`):

- `ProjectStoryDtos.cs` (nuevo): cuerpos del `PUT` y del `move` y DTO del detalle.
- `ProjectStories.cs` (nuevo): `ProjectsCaller`, `ProjectBoardAction`, `ProjectBoardActions`, validadores, `ProjectStoryDetailComposer`
  y los tres casos de uso.
- `ProjectReads.cs` (modificar): `ProjectBoardComposer` con `IExecutionContext` y `AllowedActions`.
- `ProjectsFromQuotation.cs` (modificar): `CreateProjectFromQuotationHandler` pasa el actor (`ProjectsCaller.FindAsync`).
- `ProjectsPorts.cs` (modificar): `ListActivityAsync` y el comentario de `FindAsync`.
- `ProjectsNotFound.cs` (modificar): `Story`.
- `ProjectsAuditActions.cs` (modificar): `StoryUpdated`, `StoryMoved`, `Resources.Story`.

Infraestructura (`src/Modules/Projects/Modules.Projects.Infrastructure/`):

- `Persistence/ProjectsDbContext.cs` (modificar): columnas nuevas de la historia, criterios, actividad.
- `Persistence/ProjectsRepositories.cs` (modificar): `FindAsync` con criterios, `ListActivityAsync`.
- `Persistence/ProjectsUnitOfWork.cs` (modificar): agrega la actividad pendiente antes de guardar.
- `Persistence/ProjectsTenantDataPurger.cs` (modificar): las dos tablas nuevas, antes de `project_stories`.
- `Persistence/Migrations/<timestamp>_AddStoryDetail.cs`, `.Designer.cs` y `ProjectsDbContextModelSnapshot.cs` (generados).

API (`src/Modules/Projects/Modules.Projects.Api/`):

- `ProjectsEndpoints.cs` (modificar): las tres rutas.
- `ProjectsIfMatch.cs` (nuevo): lectura del `If-Match`.

Quotations y Bootstrapper:

- `src/Modules/Quotations/Modules.Quotations.Application/IQuotationActiveMembers.cs` → `IQuotationProjectMembers.cs` (renombrar y
  redefinir).
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectPlanMembers.cs` (modificar): `EnsureEligibleAsync` y mensajes.
- `src/Modules/Quotations/Modules.Quotations.Application/CreateProjectQuotation.cs` y `UpdateProjectQuotation.cs` (modificar): el
  puerto renombrado.
- `src/Bootstrapper/QuotationProjectMembers.cs` (nuevo): adaptador sobre `IProjectsMemberDirectory`.
- `src/Bootstrapper/PipelineActiveMembers.cs` (modificar): sólo `IPipelineActiveMembers`.
- `src/Bootstrapper/Registration/QuotationsRegistration.cs` (modificar): registro del puerto.
- `src/Bootstrapper/Registration/ProjectsRegistration.cs` (modificar): handlers, validadores, `ProjectsCaller`,
  `ProjectStoryDetailComposer`.

Pruebas:

- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectStoryTests.cs` (nuevo): mover, editar, criterios, actividad, `Locate`.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectStoryValidatorTests.cs` (nuevo): los dos validadores.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectTests.cs` (modificar): el actor nuevo de `CreateFromQuotation` y la fila
  `Created`.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectsTestDoubles.cs` (modificar): `FakeProjectRepository.ListActivityAsync`.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsMigrationTests.cs` (modificar): prueba del `Up` de `AddStoryDetail`.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectPersistenceTests.cs` (modificar): ida y vuelta de criterios y
  actividad.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsTenantDataPurgerTests.cs` (modificar): tablas nuevas sembradas.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectStoryApiTests.cs` (nuevo): detalle, edición y movimiento.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsReadApiTests.cs` (modificar): `allowedActions` del tablero.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsApiHarness.cs` (modificar): `SendAsync` con `ifMatch` y un
  `CreateWorkerClient(factory, Member)`.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsQuotationSeed.cs` (modificar): el estimador de la cotización del
  seed pasa de «Ada Asesora» a «Walter Trabajador» (elegible).
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationsApiHarness.cs` (modificar): `SeedProjectMemberAsync`.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationPlanApiTests.cs` (modificar): las pruebas nuevas de
  CA-6 y el estimador del `SetUpAsync`.
- Las demás clases de `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/` que crean o editan una cotización de proyecto con
  un líder o estimador sembrado sin `projects.work` ni `projects.manage` (modificar sólo la siembra): `ProjectRoleQuotationCountApiTests`,
  `ProjectPricingSupport`, `QuotationUserReferenceProbeTests`, `ProjectPlanNovemberRoutesApiTests`, `ProjectQuotationCommentsApiTests`,
  `ProjectQuotationScopeApiTests`, `ProjectQuotationApprovedApiTests`, `ProjectApprovalApiTests` y las que usan el rol `task-reader`
  (`ProjectQuotationTasksApiTests`, `ProjectQuotationTaskEventsApiTests`, `QuotationsSupportEventsConsumerTests`). La lista sale de
  `grep -rln "estimatorMemberId" tests/Modules/Quotations`; las que no crean ni editan la cabecera no se tocan.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationsTestDoubles.cs` y `ProjectQuotationHandlerTests.cs` (modificar):
  el doble renombrado `StubQuotationProjectMembers` (cambio para compilar).
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` (modificar): las claves de los dos validadores nuevos.

Documentación: `README.md` (modificar: sección nueva «Proyectos (detalle, edición y movimiento de historias)» después de «Proyectos
(crear el proyecto desde la cotización aprobada)», con las tres rutas, errores, `If-Match`/`ETag`, `allowedActions`, la migración, el
purgador y el cambio de la cotización de proyecto) y `docs/glosario.md` (modificar: **Criterio de aceptación**). `docs/estado.md` no
se toca en la rama.

## 6. Pasos

Tres bloques, un implementador por bloque, un commit por paso (conventional commits en inglés). RED antes que GREEN con evidencia
literal de ambos; un RED que falla por compilación se evidencia con la salida del build. Las de integración se corren filtradas por
clase: `dotnet test tests/Modules/Projects/Modules.Projects.IntegrationTests --filter "FullyQualifiedName~<Clase>"` (y lo mismo con
`Modules.Quotations.IntegrationTests` en el bloque 3; en Windows, más `-e DOCKER_HOST=npipe://./pipe/kiri`). El implementador no corre
el gate.

Datos de seed (inventados, fijos, los de `ProjectsQuotationSeed`): «Lina Líder» (`admin`), «Walter Trabajador» (rol `board_worker` con
sólo `projects.work`), «Ada Asesora» (`advisor`, no elegible), «Sara Suspendida» (`admin`, suspendida); la cotización aprobada
«Portal de pacientes» del cliente «Verde Esencial S.A.S.» y el proyecto creado desde ella por `POST /projects/from-quotation` (épicas
«Descubrimiento» y «App móvil»; `HU-1` «Talleres con el cliente», `HU-2` «Mapa de procesos», `HU-3` «App iOS y Android», `HU-4`
«Capacitación» sin épica). El cliente que escribe historias es `CreateWorkerClient`: `X-Subject-Id` = `UserId` de Walter, permisos
`projects.read` y `projects.work`. El lector es `CreateReader` (sólo `projects.read`). Textos de edición de las pruebas: título «Talleres
de descubrimiento», descripción «Como coordinadora quiero agendar los talleres para validar el alcance.», criterios «Agenda enviada al
cliente» (hecho) y «Acta firmada» (sin hacer), fecha `2027-03-15`.

Archivos de evidencia esperados en `TestResults/evidencia/` (los deja `ProjectsApiHarness.SendAsync(…, evidenceFile:)`, que llama
`ApiEvidence.WriteAsync`; sólo datos de seed):

| Archivo | Prueba que lo deja |
| --- | --- |
| `projects_story_detail.json` | `ProjectStoryApiTests.TheDetailReadsTheStoryWithItsQuotedItemAndActivity` |
| `projects_story_detail_loose_item.json` | `ProjectStoryApiTests.ALooseItemStoryHasAQuotedItemWithoutPhase` |
| `projects_story_not_found.json` | `ProjectStoryApiTests.AStoryOutsideTheProjectIs404` |
| `projects_story_updated.json` | `ProjectStoryApiTests.EditingTheStoryKeepsTheQuotedItemAndLeavesActivity` |
| `projects_story_assignee_not_eligible.json` | `ProjectStoryApiTests.AnAssigneeWithoutWorkNorManageIs422` |
| `projects_story_epic_not_found.json` | `ProjectStoryApiTests.AnEpicOfAnotherProjectIs422` |
| `projects_story_validation_failed.json` | `ProjectStoryApiTests.TheTitleDescriptionAndCriteriaAreValidated` |
| `projects_story_stale_version.json` | `ProjectStoryApiTests.AnOldVersionIs412` |
| `projects_story_moved_done.json` | `ProjectStoryApiTests.MovingToDoneLeavesItThereAndUpdatesTheProgress` |
| `projects_story_moved_back.json` | `ProjectStoryApiTests.MovingBackwardsIsAllowed` |
| `projects_story_move_forbidden.json` | `ProjectStoryApiTests.WithoutProjectsWorkEditingAndMovingAre403` |
| `projects_board_worker.json` | `ProjectsReadApiTests.TheBoardOffersMoveAndEditOnlyWithProjectsWork` |
| `projects_quotation_member_not_eligible.json` | `ProjectQuotationPlanApiTests.ALeadOrEstimatorOutsideProjectMembersIs422` |

### Bloque 1 — dominio y persistencia

**Paso 1 — la historia se mueve, se edita y deja actividad (CA-1, CA-2, CA-4).** Pruebas primero, unitarias en `ProjectStoryTests`
(el proyecto se arma con `Project.CreateFromQuotation` y un `QuotedScope` a mano con el caso del seed; actor `walter` y `now` fijos):

- `CreatingFromAQuotationLeavesACreatedActivityPerStory`: `PullActivity()` devuelve cuatro filas `Created`, una por historia, ordinal 1,
  `ToColumn = ToDo`, actor el dado; un segundo `PullActivity()` está vacío.
- `MovingToAnyColumnLeavesItThereAndBumpsTheVersion`: `HU-1` de `ToDo` a `Done` → `Column = Done`, `Version = 2`, una fila `Moved`
  (`ToDo` → `Done`, ordinal 2); después a `InProgress` (hacia atrás) → `Version = 3`, `Moved` `Done` → `InProgress`, ordinal 3.
- `MovingToTheSameColumnChangesNothing`: `MoveStory` a `ToDo` devuelve `false`, `Version` sigue 1, sin filas.
- `EditingRecordsAssignedThenEditedAndTheChangedFields`: `EditStory` con responsable nuevo, título, descripción, épica «App móvil»,
  fecha y dos criterios → campos `["title", "description", "assigneeMemberId", "epicId", "dueDate", "criteria"]`, filas `Assigned`
  (`null` → walter) y `Edited` con ordinales consecutivos, `Version = 2`; los criterios quedan en orden con `Position` 1 y 2.
- `EditingKeepsTheQuotedScopeAndTheSourceItem`: tras `EditStory`, `QuotedScope` es igual por valor al de antes y `SourceItemId` /
  `ServiceTypeId` de la historia no cambian.
- `SavingTheSameValuesChangesNothing`: `EditStory` con lo que ya tiene → lista vacía, `Version` igual, sin filas.
- `CriteriaAreReplacedByIdNewOnesAddedAndMissingOnesRemoved`: con criterios `a`, `b` guardados, editar con `[b (texto nuevo, hecho),
  sin id «c»]` deja `[b, c]` en ese orden, `b` con el mismo id, `a` fuera.
- `AnUnknownOrRepeatedCriterionIdIsValidationFailed`: id ajeno → `ProjectsDomainException` `validation.failed` con clave
  `Criteria[0].Id`; id repetido → lo mismo en el segundo índice.
- `AnEpicOfAnotherProjectIsEpicNotFound`: `EpicId` inventado → `ProjectsDomainException` `projects.story.epic_not_found` con clave
  `EpicId`, nada cambió (`Version` 1).
- `LocateFindsThePhaseItemAndTheLooseOne`: `Locate(WorkshopsItem)` → fase «Descubrimiento»; `Locate(TrainingItem)` → fase `null`;
  `Locate(Guid.NewGuid())` → `null`.

Más `ProjectTests` (modificar): las llamadas a `CreateFromQuotation` con el actor nuevo (cambio para compilar).

RED: no compila (`MoveStory`, `EditStory`, `PullActivity`). Cambio: `ProjectStory`, `AcceptanceCriterion`, `ProjectStoryActivity`,
`Project`, `QuotedScope`, `ProjectsErrorCodes` como en § 2.

**Paso 2 — persistencia, migración y purgador (CA-4).** Pruebas primero:

- `ProjectsMigrationTests.TheStoryDetailUpOnlyAddsColumnsAndCreatesTheTwoTables`: cada operación de `new AddStoryDetail().UpOperations`
  es `AddColumnOperation` sobre `project_stories` (columnas `description`, `due_date`, `activity_count`, cada una nula o con
  `DefaultValue`), o `CreateTableOperation`/`CreateIndexOperation`/`AddForeignKeyOperation` sobre `project_story_criteria` o
  `project_story_activities`; ninguna otra. Sin base.
- `ProjectPersistenceTests.AStoryRoundTripsWithItsCriteriaAndActivity`: en un scope, proyecto creado y guardado; en otro, `FindAsync`,
  `EditStory` (dos criterios) y `MoveStory`, guardado; en un tercero, `FindAsync` trae los criterios en orden con su `Done`, la
  descripción y la fecha, y `ListActivityAsync` devuelve `Moved`, `Edited`, `Created` (ordinal descendente) con el actor. Lo guardado
  es lo que se prueba.
- `ProjectPersistenceTests.AConcurrentStoryChangeIs412`: dos scopes cargan el mismo proyecto; el primero mueve y guarda; el segundo
  mueve otra historia y `SaveChangesAsync` lanza `RequestConcurrencyException` con `Code == "concurrency.conflict"`.
- `ProjectsTenantDataPurgerTests.ThePurgeLeavesNoProjectsRowOfTheTenantAndKeepsTheOther` (modificar): la lista de tablas suma
  `projects.project_story_activities` y `projects.project_story_criteria`; la siembra edita una historia con un criterio y la mueve.

RED: no compila (`AddStoryDetail`, `ListActivityAsync`). Cambio: `ProjectsDbContext`, `ProjectRepository`, `ProjectsUnitOfWork`, el
purgador, `ProjectsPorts.ListActivityAsync`, el doble de `FakeProjectRepository` y la migración con el comando de § 2. Revisa a mano
que el `Up` generado no tenga nada fuera de agregar y crear.

### Bloque 2 — API de la historia

**Paso 3 — validadores.** Pruebas primero, `ProjectStoryValidatorTests`: `Title` nulo, vacío, sólo espacios y de 2001 caracteres →
error en `Title`; 2000 pasa; `Description` de 4001 → error en `Description`, 4000 y `null` pasan; `Criteria` `null` → error en
`Criteria`; 51 criterios → error en `Criteria`; un criterio con texto vacío o de 501 → error en `Criteria[0].Text`; `Id = Guid.Empty`
→ error en `Criteria[0].Id`; `AssigneeMemberId`/`EpicId` `Guid.Empty` → error en su campo. `MoveProjectStoryValidator`: `"Done"`,
`"inreview"` pasan; `"Archived"`, `"2"`, `null` → error en `Column`. RED: no compila. Cambio: DTOs de petición y los dos validadores.
Regenera `ValidationErrorKeys.snapshot.txt` y revisa que sólo sume las líneas de estos dos validadores.

**Paso 4 — leer el detalle (CA-2).** Pruebas primero, en `ProjectStoryApiTests` (integración; proyecto del seed creado por la API):

- `TheDetailReadsTheStoryWithItsQuotedItemAndActivity`: `GET …/stories/{HU-1}` con el lector → 200, `ETag` `"1"`, `key` `HU-1`,
  `title` «Talleres con el cliente», `column` `ToDo`, `epicId` de «Descubrimiento», `description`/`dueDate`/`assigneeMemberId`/
  `assigneeName` nulos, `outOfScope` falso, `quotedItem` `{text: "Talleres con el cliente", detail: null, phaseName:
  "Descubrimiento", serviceTypeName: <el del tipo sembrado o null si el seed no lo crea>}`, `criteria` vacío, `activity` con una fila
  `Created` y `allowedActions` vacío (lector). Deja **`projects_story_detail.json`**.
- `ALooseItemStoryHasAQuotedItemWithoutPhase`: `HU-4` → `quotedItem.phaseName` `null` y `epicId` `null`. Deja
  **`projects_story_detail_loose_item.json`**.
- `AStoryOutsideTheProjectIs404`: un `storyId` inventado → 404 `projects.story.not_found` (deja **`projects_story_not_found.json`**);
  un proyecto inventado → 404 `projects.project.not_found`; la ruta del otro tenant con el cliente de este → 403
  `authorization.denied`.

RED: 404 de ruta inexistente (salida de la prueba). Cambio: `ProjectStoryDetailComposer`, `ProjectBoardActions`, `GetProjectStoryQuery`
y su handler, `ProjectsNotFound.Story`, la ruta con `ETag`, registro.

**Paso 5 — editar (CA-2, CA-3, CA-4, CA-5).** Pruebas primero, en `ProjectStoryApiTests`:

- `EditingTheStoryKeepsTheQuotedItemAndLeavesActivity`: `PUT …/stories/{HU-1}` con `If-Match: "1"`, cuerpo con los textos del seed,
  responsable Walter, épica «App móvil» y los dos criterios → 200, `ETag` `"2"`, el detalle con todo lo enviado, criterios en orden con
  ids nuevos, `assigneeName` «Walter Trabajador», `quotedItem` **idéntico** al del `GET` previo (comparación del JSON crudo de esa
  propiedad), `activity` = `[Edited, Assigned, Created]` (de la más nueva a la más vieja) con `actorName` «Walter Trabajador», `at` no
  vacío, `Assigned.from` `null` y `Assigned.to` «Walter Trabajador»; `allowedActions` `["MoveStory", "EditStory"]`.
  `CountAuditEntriesAsync(factory, "projects.story.updated", HU-1)` es 1. Un segundo `PUT` con `If-Match: "2"` que quita el primer
  criterio, marca el segundo y no manda el responsable → criterios `[«Acta firmada» hecho]` con el mismo id que tenía, `Assigned` de
  Walter a `null`. Deja **`projects_story_updated.json`** (el primero).
- `AnAssigneeWithoutWorkNorManageIs422`: responsable «Ada Asesora» → 422 `projects.story.assignee_not_eligible` con
  `errors.assigneeMemberId` (deja **`projects_story_assignee_not_eligible.json`**); «Sara Suspendida» → el mismo 422; el `GET` posterior
  sigue con versión 1 y sin responsable.
- `AnEpicOfAnotherProjectIs422`: `epicId` inventado → 422 `projects.story.epic_not_found` con `errors.epicId`. Deja
  **`projects_story_epic_not_found.json`**.
- `TheTitleDescriptionAndCriteriaAreValidated`: título vacío, descripción de 4001 y un criterio vacío en un mismo cuerpo → 422
  `validation.failed` con `errors` exactamente `title`, `description`, `criteria[0].text` (deja
  **`projects_story_validation_failed.json`**); 51 criterios → `errors.criteria`.
- `AnOldVersionIs412`: tras un `PUT` válido con `"1"`, otro con `"1"` → 412 `concurrency.conflict` (deja
  **`projects_story_stale_version.json`**); sin `If-Match` → 428 `precondition.if_match_required`; el `GET` muestra lo del primero.
- `SavingWithoutChangesLeavesNoActivity`: `PUT` con exactamente lo que el detalle trae → 200, `ETag` igual, `activity` sin filas nuevas
  y sin auditoría nueva.

RED: 405 o 404 de la ruta. Cambio: `ProjectsCaller`, `ProjectsIfMatch`, `UpdateProjectStoryCommand` y su handler, auditoría, la ruta,
registro; `CreateWorkerClient` y `SendAsync(…, ifMatch)` en el harness.

**Paso 6 — mover y el avance (CA-1, CA-4, CA-5).** Pruebas primero, en `ProjectStoryApiTests`:

- `MovingToDoneLeavesItThereAndUpdatesTheProgress`: `POST …/stories/{HU-2}/move` `{column: "Done"}` con `If-Match: "1"` → 200,
  `column` `Done`, `ETag` `"2"`, primera fila de `activity` `Moved` con `from` `ToDo`, `to` `Done` y `actorName` «Walter Trabajador»;
  `GET /projects/{id}` trae `HU-2` en `Done` y `version` 2; `GET /projects` (con manage) trae `storiesDone` 1 de `storiesTotal` 4;
  `CountAuditEntriesAsync(…, "projects.story.moved", HU-2)` es 1. Deja **`projects_story_moved_done.json`**.
- `MovingBackwardsIsAllowed`: `HU-2` de `Done` a `InReview` y después a `InProgress` → cada uno 200 con su `Moved`; `storiesDone`
  vuelve a 0. Deja **`projects_story_moved_back.json`** (el de `InReview` → `InProgress`).
- `AStaleMoveIs412AndAnUnknownColumnIs422`: `move` con `If-Match` viejo → 412 `concurrency.conflict`; `{column: "Archived"}` → 422
  `validation.failed` con `errors.column`.
- `WithoutProjectsWorkEditingAndMovingAre403`: con el lector (sin `projects.work`) el `move` → 403 (deja
  **`projects_story_move_forbidden.json`**) y el `PUT` → 403; con `projects.read` + `projects.manage` sin `work` → 403; nada cambió.

RED: la ruta no existe. Cambio: `MoveProjectStoryCommand` y su handler, auditoría, la ruta, registro.

**Paso 7 — `allowedActions` del tablero (reutiliza el cálculo).** Prueba primero, `ProjectsReadApiTests.TheBoardOffersMoveAndEditOnlyWithProjectsWork`:
`GET /projects/{id}` con `CreateWorkerClient` → `allowedActions` `["MoveStory", "EditStory"]` (deja **`projects_board_worker.json`**);
con el lector → `[]`. Las pruebas de la rebanada 1 que afirman `allowedActions` vacío con el cliente manager (sin `work`) siguen en
verde sin cambios. RED: la lista llega vacía. Cambio: `ProjectBoardComposer` con `IExecutionContext` y `ProjectBoardActions.For`.

### Bloque 3 — cotización de proyecto y documentación

**Paso 8 — líder y estimador entre los miembros elegibles (CA-6).** Pruebas primero:

- `ProjectQuotationPlanApiTests.ALeadOrEstimatorOutsideProjectMembersIs422`: estimador sembrado **activo** con el rol `advisor` (sin
  `projects.work` ni `projects.manage`) → `POST /projects/quotations` 422 `quotation.project.member_invalid` con `errors` exactamente
  `estimatorMemberId` (deja **`projects_quotation_member_not_eligible.json`**); el mismo miembro como líder → `errors` exactamente
  `leadMemberId`; en un `PUT` de cabecera con `If-Match` vigente, líder `advisor` → el mismo 422 y la versión no sube.
- `ProjectQuotationPlanApiTests.AMemberWithProjectsWorkCanLeadAndEstimate`: líder y estimador sembrados con `SeedProjectMemberAsync`
  (rol propio con sólo `projects.work`) → 201; y el `GET /projects/members` del mismo tenant (con `projects.read`) los lista a los dos.
- La prueba existente `AnEstimatorWhoIsNotAnActiveMemberIs422` sigue en verde (una suspendida tampoco es elegible).
- Unitarias de Quotations: renombrar `StubQuotationActiveMembers` → `StubQuotationProjectMembers` (implementa
  `IQuotationProjectMembers.FindEligibleAsync`) y sus usos en `ProjectQuotationHandlerTests` (cambio para compilar;
  `AnInactiveLeadOrEstimatorIsMemberInvalid` conserva su caso).

RED: la primera prueba responde 201 (hoy basta con estar activo); evidencia: la salida de la prueba. Cambio: el puerto renombrado,
`EnsureEligibleAsync` y mensajes, `QuotationProjectMembers` en Bootstrapper, `PipelineActiveMembers` sin la segunda interfaz, el
registro en `QuotationsRegistration`. Después, la siembra de las pruebas que se rompen por la regla nueva: `SeedProjectMemberAsync` en
`QuotationsApiHarness` (asegura una sola vez por tenant el rol propio `project-worker` con `ProjectsPermissions.Work` y siembra la
membresía con él), reemplazo de los estimadores/líderes sembrados con `advisor` en las clases de § 5, `ProjectsPermissions.Work` sumado
a los roles propios `task-reader` de `ProjectQuotationTasksApiTests`, `ProjectQuotationTaskEventsApiTests` y
`QuotationsSupportEventsConsumerTests` (no a `task-only` ni `projects-only`, que existen para ser rechazados como asignatarios de
tareas), y en `ProjectsQuotationSeed.CreateQuotationWithPlanAsync` el estimador pasa a `members.Worker` (también en `SeedPlan`). Corre
filtrado cada clase de Quotations tocada y las de Projects que usan `SetUpApprovedAsync`; ninguna prueba cambia lo que afirma, sólo a
quién siembra.

**Paso 9 — `ProjectsLayerTests` y `QuotationsLayerTests`.** Sin cambios: se corren (`dotnet test tests/ArchitectureTests --filter
"FullyQualifiedName~LayerTests|FullyQualifiedName~ValidationErrorKey"`) y quedan en verde. Si alguna pide una referencia nueva, el
diseño está mal: se para y se revisa, no se relaja la prueba.

**Paso 10 — documentación.** README: sección «Proyectos (detalle, edición y movimiento de historias)» con las tres rutas (permiso,
cuerpo, respuesta, `If-Match`/`ETag`, 428/412), los errores, `allowedActions` (`MoveStory`, `EditStory` con `projects.work`), la
actividad (`Created`/`Moved`/`Assigned`/`Edited`), la migración `AddStoryDetail` (aditiva), el purgador con las dos tablas y el cambio
de la cotización de proyecto (líder y estimador elegibles, `quotation.project.member_invalid`, adaptador `QuotationProjectMembers`).
`docs/glosario.md`: **Criterio de aceptación** (`AcceptanceCriterion`) en orden alfabético. Commit `docs(projects): …`.

Cobertura de criterios: CA-1 → pasos 1, 6; CA-2 → pasos 1, 4, 5; CA-3 → paso 5; CA-4 → pasos 1, 2, 5, 6; CA-5 → pasos 2, 5, 6; CA-6 →
paso 8.

## 7. Atajos prohibidos

- Guardar criterios o actividad en un `jsonb` de la historia, o escribir la actividad desde el handler en vez del agregado y la unidad
  de trabajo.
- Mutar la historia sin pasar por `Project` (sin `Touch`): el `If-Match` dejaría de proteger y la actividad no tendría ordinal.
- Comparar la versión sólo en el handler sin el token de concurrencia, o responder 409 en vez de 412.
- Tocar `QuotedScope`, `SourceItemId` o `ServiceTypeId` al editar, o leer `quotedItem` de otra fuente que la foto.
- Guardar `storiesDone` en una columna.
- Validar líder/estimador en Quotations con `IRolePermissionChecker`, SQL crudo o un literal `"projects.work"` en
  `Modules.Quotations.Application`; referenciar `Modules.Projects.*` desde Quotations o relajar `QuotationsLayerTests`/`ProjectsLayerTests`.
- Dejar `IQuotationActiveMembers` con el nombre viejo y la regla nueva, o implementar el puerto nuevo en `PipelineActiveMembers`.
- Cambiar lo que afirma una prueba existente de Quotations para que pase con la regla nueva (sólo cambia a quién siembra), o dar el rol
  `admin` a los miembros sembrados para esquivarla.
- Usar `IAuditRecorder`, o probar sólo el 200 sin la fila de auditoría y la de actividad.
- Armar un status HTTP a mano, o un `OverridePropertyName` para las claves de `errors`.
- Recortar en silencio (`SnapshotText.Fit`) lo que escribe el usuario en vez de responder 422.
- Un `Up` con algo que no sea agregar columnas nulas o con default y crear; tablas nuevas fuera del purgador.
- Simular el repositorio, el `DbContext` o los adaptadores en las de integración; los dobles sólo en las unitarias y sólo de los
  puertos hacia otros módulos, como las vecinas.
- Pruebas tautológicas (esperados calculados con `Locate`, `ProjectBoardActions.For` o el mismo compositor): los esperados son los
  literales del seed.
- Evidencia tomada a mano.
- Datos reales en un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- Los textos de los `<summary>` y de los `message` en inglés de las excepciones, siempre que los visibles en español tuteen y sean los
  de § 2.
- Si `ProjectStories.cs` se parte en un archivo por caso de uso, mientras quede en `Modules.Projects.Application`.
- La forma de recorrer los `Project` rastreados en `ProjectsUnitOfWork` (como `PipelineUnitOfWork` o con `ChangeTracker.Entries<Project>()`).
- El nombre del timestamp de la migración y el orden de los commits dentro de un paso.
- Si `SeedProjectMemberAsync` crea el rol con `SeedCustomRoleAsync` comprobando antes si existe, o lo hace cada prueba una vez en su
  `SetUpAsync`.
- Si `serviceTypeName` en `projects_story_detail.json` sale con nombre (sembrando el tipo de servicio con el id del seed, como
  `ProjectsReadApiTests.SeedRoleAndServiceTypeAsync`) o `null`; la prueba afirma el que corresponda a su siembra.

## Decisiones abiertas

Ninguna. Las desviaciones de § 2 son técnicas y se resuelven con la solución mínima coherente; se nombran en el comentario de cierre.
