# Proyectos: historia nueva fuera del alcance, borrar historias y épicas

Tarjeta 561 — `[backend] Proyectos: historia nueva fuera del alcance, borrar y épicas` (https://trello.com/c/bYGQeGot). Rama
`feature/projects-story-out-of-scope-delete-epics`, parte de `develop` `262255134`. Rebanada 3 de 8 de la entrega 2 de Proyectos; se
apoya en la rebanada 1 (`docs/superpowers/specs/2026-12-19-projects-from-quotation-design.md`) y en la 2
(`docs/superpowers/specs/2026-12-19-projects-story-detail-edit-move-design.md`), las dos ya en `develop`.

## 1. Qué y por qué

Pedido de la tarjeta, literal:

> **Qué y por qué.** Agregar al tablero trabajo que no estaba cotizado (marcado «Fuera del alcance cotizado» y con tipo de servicio,
> que la entrega 3 necesita para cobrarlo con su IVA), borrar sólo lo agregado sin tiempo, y crear y renombrar épicas. Necesidad:
> https://trello.com/c/Xz3nDjlk. Rebanada 3 de 8.
>
> **Contrato aprobado por el owner (2026-12-18, https://trello.com/c/Xz3nDjlk):** base `/api/v1/tenants/{tenantId}/projects`. Todo
> propuesto.
> - Rutas:
>   - `POST /projects/{id}/stories` (`projects.manage`, `If-Match`): `{title, epicId?, serviceTypeId?}` → 201 con la historia en `ToDo`
>     y la clave `HU-n` siguiente. En un proyecto con `quotationId`: `outOfScope: true` y `serviceTypeId` obligatorio (la pantalla
>     siembra el de la épica: el tipo de servicio de los ítems de su fase, si todos comparten uno). En un proyecto sin cotización:
>     `outOfScope: false` y `serviceTypeId` se ignora (P9).
>   - `DELETE /projects/{id}/stories/{storyId}` (`projects.manage`, `If-Match`): sólo una historia `outOfScope` sin registros de tiempo
>     (P14). En un proyecto en blanco, cualquier historia sin tiempo.
>   - `POST /projects/{id}/epics` (`projects.manage`, `If-Match`): `{name}` → 201, al final. `PUT /projects/{id}/epics/{epicId}`:
>     `{name}`.
>   - `GET /projects/{id}/stories/{storyId}` agrega `serviceTypeId?` y `serviceTypeName?` (el de la historia agregada; el de una
>     historia del alcance sigue en `quotedItem`).
> - Errores: 422 `projects.story.service_type_required` (campo `serviceTypeId`); 422 `projects.story.service_type_not_found` (campo
>   `serviceTypeId`; archivado cuenta como no encontrado); 422 `projects.story.from_quoted_scope` (borrar una del alcance); 422
>   `projects.story.has_time` (borrar con tiempo); 404 `projects.epic.not_found`; validación de `name` de épica (obligatorio, tope 200)
>   y de `title`.
> - Lo que no cambia: las historias del alcance; `outOfScopeCount` de `GET /projects/{id}` cuenta las `outOfScope`.
>
> **Fuera de esta rebanada:** proyecto en blanco (4), fase opcional después (5). **Habilita:** tarjeta [frontend]
> https://trello.com/c/VaeauDpX. **Decisiones pendientes del owner:** ninguna.

Criterios de aceptación (copiados de la tarjeta):

1. **CA-1.** En un proyecto desde cotización, una historia nueva sin tipo de servicio responde 422 `service_type_required`; con él,
   nace `outOfScope` y sube `outOfScopeCount`.
2. **CA-2.** En un proyecto en blanco, la historia nueva no lleva marca ni pide tipo de servicio.
3. **CA-3.** Borrar una historia del alcance responde 422 `from_quoted_scope`; una con tiempo, 422 `has_time` (la regla se prueba con un
   registro sembrado: el tiempo llega en la rebanada 7).
4. **CA-4.** Las claves `HU-n` no se reutilizan tras borrar.
5. **CA-5.** Sin `projects.manage`, crear, borrar y épicas responden 403.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesas «8 · Tablero del proyecto» («Nueva historia», contador y marca
«Fuera del alcance cotizado») y «9 · Detalle de una historia».
Necesidad: https://trello.com/c/Xz3nDjlk
Evidencia: API

## 2. Diseño

Todo vive en `Modules.Projects` (Domain → Application → Infrastructure → Api). **Ningún módulo gana una referencia nueva**: el tipo de
servicio (`ServiceType`) es de Projects (`src/Modules/Projects/Modules.Projects.Domain/ServiceType.cs`, tabla `projects.service_types`,
puerto propio `IServiceTypeRepository`), así que validar `serviceTypeId` no necesita puerto ni adaptador en Bootstrapper. Proyectos ya
lo consulta así para `quotedItem.serviceTypeName` (`ProjectStoryDetailComposer`) y para el alcance cotizado
(`GetProjectQuotedScopeHandler`). `ProjectsLayerTests` no cambia y tiene que seguir en verde.

Términos de la tarjeta:

- **Fuera del alcance cotizado** (`OutOfScope`): marca de una historia agregada después en un proyecto que nació de una cotización. —
  nuevo (el paso 9 lo agrega a `docs/glosario.md`; hoy no está)
- **Épica** (`ProjectEpic`): grupo de historias del tablero; nace de una fase o se crea en el proyecto. — ya en `docs/glosario.md`
- **Historia** (`ProjectStory`): trabajo concreto del tablero, con clave HU-n por proyecto; nace de un ítem o se agrega. _Evitar:_
  tarea (es de Soporte). — ya en `docs/glosario.md`

Términos que ya existen y se usan: **Proyecto** (`Project`), **Proyecto en blanco** (`Project.QuotationId == null`), **Alcance
cotizado** (`QuotedScope`), **Tipo de servicio** (`ServiceType`), **Columna** (`StoryColumn`), **Registro de tiempo** (`TimeEntry`,
término de la necesidad; la entidad llega en la rebanada 7, tarjeta https://trello.com/c/44jhFnso).

### Decisiones que el spec toma

**(a) La clave `HU-n` hoy no tiene contador.** Se numera una sola vez, al crear el proyecto (`Project.CreateFromQuotation`, variable
local `number` con `++number`), con el índice único `IX_project_stories_project_number` `(project_id, number)` como red; el spec de la
rebanada 1 lo dejó escrito: «Contador `next_story_number` en el proyecto. No hace falta en esta rebanada… la rebanada 3 decide cómo
agrega». Con borrar, un `MAX(number) + 1` reutilizaría la clave de la última historia borrada y rompería CA-4. Se agrega un contador
persistido en el agregado:

- `Project.LastStoryNumber` (`int`), columna `projects.projects.last_story_number`, `integer NOT NULL DEFAULT 0`: el número más alto que
  el proyecto entregó alguna vez. Nunca baja.
- `Project.CreateFromQuotation` lo deja en el último número que asignó.
- Toda historia nueva toma `NextStoryNumber()` = `Math.Max(LastStoryNumber, max(Number de las historias)) + 1` y lo guarda en
  `LastStoryNumber`; `RemoveStory` deja antes `LastStoryNumber = Math.Max(LastStoryNumber, max(Number))`. El `Math.Max` es la red del
  expand/contract (`.claude/rules/build-y-despliegue.md`): un pod viejo que cree un proyecto durante el rollout no escribe la columna (se
  queda en 0) y aun así ninguna clave se repite.
- Migración `AddStoryNumberCounter`: `AddColumn` (no nula, `defaultValue: 0`) y **un** `migrationBuilder.Sql` que escribe **sólo la
  columna recién creada** desde lo que ya existe:
  `UPDATE projects.projects AS p SET last_story_number = s.max_number FROM (SELECT project_id, MAX(number) AS max_number FROM projects.project_stories GROUP BY project_id) AS s WHERE s.project_id = p.id;`.
  No borra, no pisa ningún valor guardado (la columna acaba de nacer en 0) y no toca otra columna. Precedente:
  `src/Modules/Companies/Modules.Companies.Infrastructure/Persistence/Migrations/20261213212527_AddCompanyBankCodeAndAccountType.cs`
  («escribe la columna recién creada; bank_name no se toca»), posterior a la regla del 2026-12-02. El `Down` quita la columna. **Antes
  del merge se revisa este `Up` y se le informa al owner** (regla dura de `CLAUDE.md`), aunque no borre.
- La carrera entre dos altas la cierra `Project.Version` (token de concurrencia): las dos cargan la misma versión y la segunda
  `SaveChanges` falla con `DbUpdateConcurrencyException` → 412. Como EF puede mandar el `INSERT` de la historia antes del `UPDATE` del
  proyecto, la carrera también puede asomar como `23505` sobre `IX_project_stories_project_number` (o
  `IX_project_epics_project_position` en épicas): `ProjectsUnitOfWork` traduce esos dos índices a 412 `concurrency.conflict`, por nombre
  de índice (calco de la rama de `StoryActivityOrdinalIndex`), para que no salga 500.

**(b) Los «registros de tiempo» no existen todavía.** No hay entidad, tabla ni ruta de tiempo en el código (`ProjectStoryDto.LoggedMinutes`
vale 0 «hasta que exista el registro de tiempo», `ProjectBoardComposer`). El modelo de `TimeEntry` lo fija la tarjeta de la rebanada 7
(fecha, minutos, nota, origen `Timer | Manual`, autor, cronómetro), así que crear su tabla ahora sería inventar o adelantar ese modelo.
La costura mínima es un puerto del módulo:

```csharp
/// Si una historia tiene registros de tiempo. Hasta la rebanada 7 (tarjeta 44jhFnso) no existen: el adaptador responde false; esa
/// rebanada lo reemplaza por la consulta a su tabla, y su criterio «Borrar una historia con registros sigue respondiendo 422 has_time»
/// lo vuelve a probar con un registro real.
public interface IProjectStoryTimeProbe
{
    Task<bool> HasTimeAsync(Guid tenantId, Guid storyId, CancellationToken cancellationToken);
}
```

Declarado en `ProjectsPorts.cs` (Application); adaptador `ProjectStoryTimeProbe` en `Modules.Projects.Infrastructure/Persistence/`
(es el que en la rebanada 7 leerá la tabla), registrado en `ProjectsInfrastructureExtensions`. «Registro sembrado» se cumple así: la
prueba de integración de CA-3 arranca la API con `QepApiFactory(connectionString, configureServices)` (el gancho ya existe en
`ProjectsApiHarness`) y reemplaza el puerto por `SeededStoryTime`, un doble de pruebas al que la prueba le siembra el id de la historia
«con tiempo». Es el único doble de integración de la rebanada y se nombra como desviación (abajo): la pieza real que reemplaza no
existe todavía. **Punto a confirmar** en el cierre, sin cambiar el contrato: que la rebanada 7 cambie el adaptador y convierta esa
prueba en una con un `TimeEntry` guardado.

**(c) Qué pasa con la actividad y los criterios al borrar una historia.** La FK de `project_story_activities.story_id` es `NoAction` «la
rebanada que quita historias decide» (`ProjectsDbContext.ConfigureStoryActivity`). Toda historia tiene al menos su fila `Created`, así
que borrar la historia sin más choca con la FK. Se decide: **la actividad se va con la historia, en el mismo `SaveChanges`**, sin tocar
la FK ni el esquema. El agregado acumula los ids de las historias quitadas (`_removedStoryIds`, entregados una vez con
`PullRemovedStoryIds()`, calco de `PullActivity`) y `ProjectsUnitOfWork.SaveChangesAsync` carga sus filas de actividad (filtrando por
`tenant_id` y `story_id`) y las marca con `RemoveRange` antes de guardar; EF ordena los `DELETE` de dependientes antes del de la historia
porque la relación está modelada. Los criterios ya se van por `Cascade` (y EF los borra porque vienen cargados con el agregado). La
historia sale de `Project._stories` y EF la borra por huérfana (relación requerida). Lo que queda del borrado es la fila de auditoría
`projects.story.deleted`. Es un borrado de la aplicación pedido por el owner (P14), no de una migración.

**(d) Dónde vive cada regla.**

- **Dominio (`Project`)**, con `Project.Version` y `Touch(now)` en toda escritura, como la rebanada 2:
  - `AddStory(string title, Guid? epicId, Guid? serviceTypeId, Guid actorMemberId, DateTimeOffset now)` → `ProjectStory`. Épica ajena →
    `ProjectsDomainException(ProjectsErrorCodes.StoryEpicNotFound, …, { ["EpicId"] = ["Esa épica ya no está en el proyecto."] })` (el
    mismo código y mensaje del `PUT` de la rebanada 2). Proyecto con `QuotationId` y `serviceTypeId` nulo →
    `ProjectsDomainException(ProjectsErrorCodes.StoryServiceTypeRequired, …, { ["ServiceTypeId"] = ["Elige el tipo de servicio de la
    historia."] })`. La historia nace con `ProjectStory.Added(...)`: `Column = ToDo`, `SourceItemId = null`, `OutOfScope = QuotationId is
    not null`, `ServiceTypeId` = el dado si hay cotización y `null` si no (P9: en blanco se ignora), `Number = NextStoryNumber()`,
    `ActivityCount = 1`. Deja una fila `Created` con el actor (el `AddStory` privado ya existente pasa a `AppendStory`).
  - `RemoveStory(Guid storyId, bool hasTime, DateTimeOffset now)`. En este orden: proyecto con `QuotationId` y historia sin
    `OutOfScope` → `ProjectsDomainException(ProjectsErrorCodes.StoryFromQuotedScope, …)`; `hasTime` →
    `ProjectsDomainException(ProjectsErrorCodes.StoryHasTime, …)`; si no, sube `LastStoryNumber` (ver (a)), quita la historia, anota su
    id en `_removedStoryIds` y `Touch(now)`. Sin campo en `errors`: el contrato no les da campo (es un diálogo de confirmación).
  - `CanRemoveStory(ProjectStory story)` → `bool`: la misma regla sin el tiempo (`QuotationId is null || story.OutOfScope`), para
    `allowedActions`.
  - `AddEpic(string name, DateTimeOffset now)` → `ProjectEpic`: `ProjectEpic.Create(tenantId, projectId, position = max(Position) + 1
    (1 si no hay), name)` con `SourcePhaseId = null`; `Touch(now)`.
  - `RenameEpic(Guid epicId, string name, DateTimeOffset now)` → `bool` (cambió). Mismo nombre recortado → `false`, sin `Touch`
    (precedente «guardar sin cambios no sube versión» de la rebanada 2). La épica tiene que ser del agregado (el handler ya respondió
    404).
- `ProjectEpic`: `Create` y `Rename` internos; nombre recortado, vacío o > 200 → `ArgumentException` (red: el 422 con campo lo da el
  validador). Sin unicidad de nombre: el contrato no la pide.
- **Aplicación**: la existencia del tipo de servicio. `IServiceTypeRepository.FindAsync(tenantId, id)` nulo **o** `IsArchived` →
  `ProjectsDomainException(ProjectsErrorCodes.StoryServiceTypeNotFound, …, { ["ServiceTypeId"] = ["Ese tipo de servicio ya no está
  disponible; elige otro."] })`. Sólo se busca en un proyecto con cotización y con `serviceTypeId` presente; en uno en blanco no se mira
  (P9). El orden «requerido» (dominio) / «no encontrado» (aplicación) no choca: la búsqueda sólo corre con id.
- **El tipo de servicio que siembra la pantalla** (el de la épica si todos sus ítems comparten uno) lo calcula el frontend con
  `GET …/quoted-scope`, que ya trae `serviceTypeId` por ítem; el backend no pone un valor por defecto: el contrato lo hace obligatorio.

**(e) `allowedActions`.** La tarjeta `[frontend]` pide «Borrar historia en el detalle sólo si `allowedActions` lo permite (agregada y sin
tiempo)» y «sin `projects.manage` no aparecen Nueva historia, Borrar ni la gestión de épicas». Se extiende la fuente única
`ProjectBoardActions` (enum `ProjectBoardAction` suma `CreateStory`, `CreateEpic`, `RenameEpic`, `DeleteStory`):

- `ProjectBoardActions.For(IExecutionContext)` (tablero): `[MoveStory, EditStory]` con `projects.work`, más `[CreateStory, CreateEpic,
  RenameEpic]` con `projects.manage`, en ese orden.
- `ProjectBoardActions.ForStory(IExecutionContext, bool canDelete)` (detalle): `[MoveStory, EditStory]` con `projects.work`, más
  `DeleteStory` si `canDelete`. `ProjectStoryDetailComposer` calcula `canDelete` = `projects.manage` **y** `project.CanRemoveStory(story)`
  **y** `!await timeProbe.HasTimeAsync(...)` (el puerto sólo se llama si las dos primeras se cumplen).

**(f) Respuestas.**

- `POST …/stories` → **201** `ProjectStoryDetailDto` (la historia nueva, compuesta por `ProjectStoryDetailComposer`: `column` `ToDo`,
  `quotedItem` `null`, actividad `[Created]`, `version` del proyecto) con `ETag` y `Location`
  `/api/v1/tenants/{tenantId}/projects/{id}/stories/{storyId}` (precedente `CreateScopeTemplateAsync` y el `Ok(httpContext, …)` de la
  rebanada 2).
- `DELETE …/stories/{storyId}`, `POST …/epics` (**201**, `Location` `/api/v1/tenants/{tenantId}/projects/{id}`) y `PUT …/epics/{epicId}`
  (200) → `ProjectBoardDto`, el tablero entero que compone `ProjectBoardComposer`. Motivo BFF (va escrito en el `<summary>` del
  endpoint y en `ProjectBoardDto`): la pantalla que borra o toca épicas es el tablero; trae la versión nueva (`version`, que la SPA lee
  del cuerpo porque CORS no expone el `ETag`), el contador `outOfScopeCount` recalculado y las épicas en orden, que es lo que repinta,
  sin un segundo viaje.
- `ProjectStoryDetailDto` suma `ServiceTypeId` (`Guid?`) y `ServiceTypeName` (`string?`): **sólo los de una historia agregada**
  (`SourceItemId == null`); en una del alcance van `null` y el tipo sigue en `quotedItem.serviceTypeName` (literal del contrato). El
  nombre sale de `IServiceTypeRepository.ListAsync` (archivados incluidos, como `quotedItem`): una historia cuyo tipo se archivó después
  sigue mostrando su nombre. Un id que ya no existe → `null`.

**(g) Actor.** Crear una historia deja la fila `Created`, así que usa `ProjectsCaller.RequireAsync` (sin membresía activa → 403
`authorization.denied`, el mismo criterio que `PUT` y `move`). Borrar y las épicas no dejan actividad: no piden membresía; la auditoría
lleva `executionContext.SubjectId` como todo el módulo.

### Dominio (`Modules.Projects.Domain`)

- `Project.cs` (modificar): `LastStoryNumber`, `_removedStoryIds`, `PullRemovedStoryIds()`, `NextStoryNumber()` privado, `AddStory`,
  `RemoveStory`, `CanRemoveStory`, `AddEpic`, `RenameEpic`; `CreateFromQuotation` deja `LastStoryNumber`; el `AddStory(ProjectStory, …)`
  privado de hoy se renombra `AppendStory`.
- `ProjectStory.cs` (modificar): `internal static ProjectStory Added(Guid tenantId, Guid projectId, Guid? epicId, int number, string
  title, bool outOfScope, Guid? serviceTypeId, DateTimeOffset now)` con el título por `NormalizeTitle` (rechaza, no recorta: lo escribe
  el usuario).
- `ProjectEpic.cs` (modificar): `Create`, `Rename`, `NormalizeName`.
- `ProjectsErrorCodes.cs` (modificar): `StoryServiceTypeRequired = "projects.story.service_type_required"`, `StoryServiceTypeNotFound =
  "projects.story.service_type_not_found"`, `StoryFromQuotedScope = "projects.story.from_quoted_scope"`, `StoryHasTime =
  "projects.story.has_time"`.

### Aplicación (`Modules.Projects.Application`)

Casos de uso nuevos, en un archivo nuevo `ProjectBoardWrites.cs`, todos con `ProjectsAuthorization.EnsureAsync(…, ProjectsPermissions.Manage, …)`
primero (otra empresa en la ruta o permiso faltante → 403 `authorization.denied`; módulo apagado → 403 `tenancy.module_not_enabled`) y
`ProjectVersions.Ensure` (412) antes de tocar el agregado:

| Caso de uso | Orden | Auditoría (`IProjectsAuditPublisher`) |
| --- | --- | --- |
| `CreateProjectStoryCommand(Guid TenantId, Guid ProjectId, long ExpectedVersion, CreateProjectStoryRequest Request)` → `ProjectStoryResult` | validador → `ProjectsCaller.RequireAsync` → proyecto 404 → versión 412 → tipo de servicio (sólo con cotización y con id: 422 `service_type_not_found`) → `Project.AddStory` (422 `epic_not_found`, 422 `service_type_required`) → auditoría → `SaveChangesAsync` → `ListActivityAsync` → compositor | `projects.story.created`, recurso `story`, campos `["title", "epicId", "serviceTypeId"]` (los que vinieron) |
| `DeleteProjectStoryCommand(Guid TenantId, Guid ProjectId, Guid StoryId, long ExpectedVersion)` → `ProjectBoardDto` | proyecto 404 → historia 404 `projects.story.not_found` → versión 412 → `IProjectStoryTimeProbe.HasTimeAsync` → `Project.RemoveStory` (422 `from_quoted_scope`, 422 `has_time`) → auditoría → `SaveChangesAsync` → `ProjectBoardComposer` | `projects.story.deleted`, recurso `story`, campos `["story"]` |
| `CreateProjectEpicCommand(Guid TenantId, Guid ProjectId, long ExpectedVersion, ProjectEpicWriteRequest Request)` → `ProjectBoardDto` | validador → proyecto 404 → versión 412 → `Project.AddEpic` → auditoría → `SaveChangesAsync` → compositor | `projects.epic.created`, recurso `epic`, `["name"]` |
| `RenameProjectEpicCommand(Guid TenantId, Guid ProjectId, Guid EpicId, long ExpectedVersion, ProjectEpicWriteRequest Request)` → `ProjectBoardDto` | validador → proyecto 404 → épica 404 `projects.epic.not_found` → versión 412 → `Project.RenameEpic` → si cambió: auditoría y `SaveChangesAsync` → compositor | `projects.epic.renamed`, recurso `epic`, `["name"]` |

- `ProjectsNotFound.Epic(Guid id)` → `ResourceNotFoundException("projects.epic.not_found", …)`.
- `ProjectsAuditActions`: `StoryCreated`, `StoryDeleted`, `EpicCreated`, `EpicRenamed`, `Resources.Epic = "epic"`.
- `ProjectsPermissions`: sin cambios (`Manage` y su política ya existen).
- `IProjectStoryTimeProbe` en `ProjectsPorts.cs` (ver (b)).
- `ProjectStories.cs` (modificar): `ProjectBoardAction` y `ProjectBoardActions` como en (e); `ProjectStoryDetailComposer` recibe
  `IProjectStoryTimeProbe`, llena `ServiceTypeId`/`ServiceTypeName` y usa `ForStory`.
- `ProjectReads.cs`: sin cambios de código (`ProjectBoardComposer` ya llama `ProjectBoardActions.For`); su `<summary>` se actualiza.
- Validadores (texto libre ⇒ validador aunque el dominio valide; mismas claves que el contrato):
  - `CreateProjectStoryValidator : AbstractValidator<CreateProjectStoryRequest>`: `Title` con la misma regla y mensajes que
    `UpdateProjectStoryValidator` («Escribe el título de la historia.», «El título admite hasta 2000 caracteres.») **extraída a una regla
    compartida** (no copiada); `EpicId` y `ServiceTypeId`, si vienen, distintos de `Guid.Empty`. Claves `title`, `epicId`,
    `serviceTypeId`.
  - `ProjectEpicWriteValidator : AbstractValidator<ProjectEpicWriteRequest>`: `Name` `NotEmpty` («Escribe el nombre de la épica.») y
    recortado ≤ 200 («El nombre de la épica admite hasta 200 caracteres.»). Clave `name`.

DTOs nuevos en `ProjectStoryDtos.cs`, con su motivo BFF en el `<summary>`:

```csharp
public sealed record CreateProjectStoryRequest(string? Title, Guid? EpicId, Guid? ServiceTypeId);   // anulables: ausencia = 422 con campo
public sealed record ProjectEpicWriteRequest(string? Name);
// ProjectStoryDetailDto suma: Guid? ServiceTypeId, string? ServiceTypeName (después de OutOfScope)
```

### Infraestructura (`Modules.Projects.Infrastructure`)

- `ProjectsDbContext.ConfigureProject`: `last_story_number` (`HasDefaultValue(0)`). Constantes internas `ProjectStoryNumberIndex =
  "IX_project_stories_project_number"` y `ProjectEpicPositionIndex = "IX_project_epics_project_position"` usadas por los `HasDatabaseName`
  que ya existen.
- `ProjectsUnitOfWork.SaveChangesAsync`: (1) por cada `Project` rastreado, `PullRemovedStoryIds()` → carga y `RemoveRange` de sus filas de
  `StoryActivities`; (2) dos ramas nuevas `IsUniqueViolationOf(…, ProjectStoryNumberIndex | ProjectEpicPositionIndex)` → 412
  `concurrency.conflict`, después de la de concurrencia.
- `ProjectStoryTimeProbe` (nuevo, `Persistence/`): `HasTimeAsync` → `false`, con el `<summary>` de (b).
- `ProjectsInfrastructureExtensions`: `services.AddScoped<IProjectStoryTimeProbe, ProjectStoryTimeProbe>()`.
- Migración `AddStoryNumberCounter`, generada con el factory de diseño y completada a mano con el `Sql` de (a):
  `dotnet ef migrations add AddStoryNumberCounter --project src/Modules/Projects/Modules.Projects.Infrastructure --context ProjectsDbContext -o Persistence/Migrations`.
  Aditiva: un pod viejo ignora la columna.
- `ProjectsTenantDataPurger`: sin cambios (no hay tabla nueva).

### API (`ProjectsEndpoints`)

En el grupo `/api/v1/tenants/{tenantId:guid}/projects`, todas con `ProjectsIfMatch.RequireVersion(httpContext, "project")` (428
`precondition.if_match_required` sin cabecera):

| Ruta | Política | Produce |
| --- | --- | --- |
| `POST /{id:guid}/stories` | `ProjectsPermissions.Manage` | 201 `ProjectStoryDetailDto` + `ETag` + `Location`; 403, 404, 412, 422, 428 |
| `DELETE /{id:guid}/stories/{storyId:guid}` | `ProjectsPermissions.Manage` | 200 `ProjectBoardDto`; 403, 404, 412, 422, 428 |
| `POST /{id:guid}/epics` | `ProjectsPermissions.Manage` | 201 `ProjectBoardDto` + `Location`; 403, 404, 412, 422, 428 |
| `PUT /{id:guid}/epics/{epicId:guid}` | `ProjectsPermissions.Manage` | 200 `ProjectBoardDto`; 403, 404, 412, 422, 428 |

`GET /{id:guid}/stories/{storyId:guid}` no cambia de ruta; su cuerpo suma los dos campos.

### Desviaciones del contrato (se nombran en el comentario de cierre)

- **Forma de las respuestas que el contrato no fija** (`ProjectsEndpoints.cs`, `ProjectBoardWrites.cs`): `POST …/stories` devuelve el
  detalle de la historia (`ProjectStoryDetailDto`, con `version`); `DELETE …/stories/{storyId}` devuelve 200 con el tablero en vez de un
  204, y `POST`/`PUT …/epics` devuelven el tablero. Motivo en (f): la pantalla necesita la versión nueva y repintar el tablero sin otro
  viaje.
- **Valores nuevos de `allowedActions`** (`ProjectStories.cs`): `CreateStory`, `CreateEpic`, `RenameEpic` en el tablero y `DeleteStory`
  en el detalle. El contrato no los nombra; la tarjeta `[frontend]` pide decidir «Borrar» por `allowedActions`. Cambia lo que afirman
  dos pruebas existentes con el cliente manager (tablero con `allowedActions` vacío): `ProjectsReadApiTests` (línea 196) y
  `ProjectsFromQuotationApiTests` (línea 139); el caso cambió, no se ajustan para esquivarlo.
- **`serviceTypeId`/`serviceTypeName` del detalle van `null` en una historia del alcance**, aunque `ProjectStory.ServiceTypeId` sí guarda
  el del ítem: es la lectura literal del contrato («el de la historia agregada; el de una del alcance sigue en `quotedItem`»).
- **El «registro sembrado» de CA-3 es una respuesta sembrada del puerto `IProjectStoryTimeProbe`** (ver (b)): no existe la tabla de
  registros de tiempo. Único doble en una prueba de integración de la rebanada (`SeededStoryTime`).
- **Crear una historia pide membresía activa** (403 sin ella), como `PUT` y `move` de la rebanada 2.
- **428 `precondition.if_match_required` sin `If-Match`** y **412 `concurrency.conflict` por carrera de índice** (`ProjectsUnitOfWork`): el
  contrato sólo dice `If-Match`; es el comportamiento de todo el repo.
- **`epicId` de otra épica al crear una historia responde 422 `projects.story.epic_not_found`** (campo `epicId`, código ya existente de la
  rebanada 2); el 404 `projects.epic.not_found` queda para la ruta de la épica (`PUT …/epics/{epicId}`), como lo lista el contrato.
- **Migración con `UPDATE` de relleno** sobre la columna recién creada (ver (a)); se informa al owner antes del merge.
- **`ProjectsReadApiTests.TheBoardReadsTheEpicsAndStories` lee ahora con el cliente manager (antes lector)**: `allowedActions` del tablero
  difiere por rol (el manager suma `CreateStory`, `CreateEpic` y `RenameEpic`) y la prueba fija esa lista. Cambia también la evidencia
  `projects_board.json`.
- **Algunas pruebas quedaron en otra ubicación que la de `Pasos`** (`AnyStoryOfABlankProjectWithoutTimeCanBeDeleted` y
  `ProjectEpicsApiTests.AnOldVersionIs412AndNoIfMatchIs428`): igual o mayor cobertura, agrupadas con las de su ruta.
- **Borrar una historia mientras otra petición le agrega actividad responde 412** (`ProjectsUnitOfWork`, FK
  `FK_project_story_activities_project_stories_story_id`, 23503/23001): la misma carrera que los índices únicos; cubierto por
  `ProjectPersistenceTests.DeletingAStoryWhoseActivityGrewMeanwhileIs412`.

### Alternativas descartadas

- **Camino corto: `MAX(number) + 1` al agregar.** Reutiliza la clave tras borrar la última: rompe CA-4.
- **Secuencia de Postgres por proyecto o `SELECT … FOR UPDATE`.** Saca la regla del agregado y duplica lo que ya hace `Project.Version`.
- **Contador sin relleno en el `Up`, sólo con el `Math.Max` del dominio.** Funciona, pero deja `last_story_number` mintiendo (0) para
  cualquier lectura o SQL entre módulos; el relleno de la columna nueva tiene precedente y no pisa nada.
- **Crear ya la tabla `time_entries` para sembrar un registro real.** Adelanta e inventa el modelo de la rebanada 7 (nota, origen,
  cronómetro); la costura del puerto no toca el contrato.
- **FK de actividad en `Cascade` por migración.** Cambia el esquema (`DropForeignKey`/`AddForeignKey` en un `Up`) para algo que la unidad
  de trabajo resuelve en el mismo `SaveChanges`; además dejaría que un borrado por SQL se lleve la actividad sin pasar por la regla.
- **Conservar la actividad de la historia borrada.** Imposible con la FK requerida y sin pantalla que la lea; la auditoría conserva el
  borrado.
- **Validar el tipo de servicio con un puerto a otro módulo.** El dueño es Projects: el repositorio propio basta.
- **204 en el borrado y la épica sola en `POST …/epics`.** Obligaría a un `GET /projects/{id}` extra para la versión (la SPA no lee el
  `ETag`) y el contador.
- **Repositorio propio de épicas o historias.** Son hijas del agregado y la versión vive en `Project`.

### Fuera de alcance (anotado para la sesión que cierra)

- La deuda heredada de `IUserReferenceProbe` (ids de membresía sin probe) que nombra el spec de la rebanada 2; esta rebanada no agrega
  columnas de membresía.

## 3. Código a imitar

| Pieza nueva | Archivo que hace lo mismo |
| --- | --- |
| Escritura sobre un hijo del agregado con `Touch`, `If-Match`, 412, auditoría y compositor | `src/Modules/Projects/Modules.Projects.Application/ProjectStories.cs` (`UpdateProjectStoryHandler`, `MoveProjectStoryHandler`, `ProjectVersions`) |
| Hijo nuevo del agregado con posición al final | `src/Modules/Projects/Modules.Projects.Domain/Project.cs` (`CreateFromQuotation`, `ProjectEpic.FromPhase`), `src/Modules/Projects/Modules.Projects.Domain/ProjectRoleCatalog.cs` |
| Lo pendiente del agregado que guarda la unidad de trabajo | `src/Modules/Projects/Modules.Projects.Domain/Project.cs` (`PullActivity`), `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsUnitOfWork.cs` |
| 23505 por nombre de índice → 412 | `ProjectsUnitOfWork.cs` (rama `StoryActivityOrdinalIndex`) |
| Relleno en el `Up` de una columna recién creada | `src/Modules/Companies/Modules.Companies.Infrastructure/Persistence/Migrations/20261213212527_AddCompanyBankCodeAndAccountType.cs` |
| Prueba del relleno con `IMigrator` hasta la migración anterior | `tests/Modules/Companies/Modules.Companies.IntegrationTests/CompanyBankCodeMigrationTests.cs` |
| Prueba de que el `Up` sólo agrega | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsMigrationTests.cs` |
| Validar contra el repositorio propio y responder 422 con campo | `src/Modules/Projects/Modules.Projects.Application/ServiceTypes.cs` (`ServiceVariantResolver`) |
| `allowedActions` por nombre desde una sola fuente | `ProjectStories.cs` (`ProjectBoardActions`), `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationActions.cs` |
| `201` con `Location` | `src/Modules/Projects/Modules.Projects.Api/ProjectsEndpoints.cs` (`CreateScopeTemplateAsync`) |
| `ETag` + `version` en el cuerpo | `ProjectsEndpoints.cs` (`Ok(httpContext, ProjectStoryResult)`) |
| Proyecto en blanco insertado por SQL en una prueba | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsReadApiTests.cs` (`AProjectWithoutQuotationHasNoQuotedScope`) |
| Tipo de servicio sembrado con id del seed | `ProjectsReadApiTests.cs` (`SeedRoleAndServiceTypeAsync`), `ProjectsQuotationSeed.DevelopmentServiceType` |
| Reemplazar un servicio en la fábrica de pruebas | `ProjectsApiHarness.QepApiFactory(connectionString, configureServices)` |
| Validador con la misma regla de título | `ProjectStories.cs` (`UpdateProjectStoryValidator`) |
| Dobles de puertos en unitarias | `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectsTestDoubles.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «IMPORTANTE: el `Up` de una migración nunca borra datos»: `AddStoryNumberCounter` agrega una columna no nula con default y
  rellena **sólo** esa columna; no hay `DELETE`, `TRUNCATE`, `DROP` ni `UPDATE` sobre un valor guardado. Lo fijan
  `ProjectsMigrationTests` y la prueba de relleno. Antes del merge se revisa el `Up` y se informa al owner.
- `CLAUDE.md`, «Aislamiento de tenant, doble capa»: política `ProjectsPermissions.Manage` en cada ruta nueva y
  `ProjectsAuthorization.EnsureAsync` en cada handler; otra empresa en la ruta es 403, nunca 404; todo método de repositorio y del puerto
  nuevo recibe `tenantId` (la carga de actividad a borrar también filtra por `tenant_id`).
- `CLAUDE.md`, «Un permiso nuevo necesita dos mitades»: no hay permiso nuevo; `projects.manage` y su política ya están en
  `ProjectsRegistration.AddProjectsModulePolicies`.
- `CLAUDE.md`, «Las APIs se construyen como backend for frontend»: el tablero entero tras borrar y tocar épicas, enums por nombre,
  nombres resueltos (`serviceTypeName`), `null` explícito, motivo escrito en cada DTO y endpoint.
- `CLAUDE.md`, «Un caso de uso con texto libre lleva validador de FluentValidation aunque el dominio ya valide» y «Ningún status HTTP se
  arma a mano»: 404 `ResourceNotFoundException`, 412 `RequestConcurrencyException`, 428 por `ProjectsIfMatch`, 422
  `ProjectsDomainException`/`ValidationException`; mapeo central en `src/Api/ApiExceptionHandler.cs`, claves en camelCase sin
  `OverridePropertyName`.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeyTests.cs`: los dos validadores nuevos cambian
  `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`; se regenera desde `ValidationErrorKeys.actual.txt` y se
  revisa línea por línea. Tocarlo puede disparar «Requiere autorización del owner» del gate: no frena (regla «Specs, planes y contratos no
  piden aprobación»), se nombra en el cierre.
- `CLAUDE.md`, «Traducir errores de base va en Infrastructure»: las dos ramas nuevas de 23505 discriminan por nombre de índice en
  `ProjectsUnitOfWork`, no en Application.
- `CLAUDE.md`, «Auditoría y outbox en la misma transacción»: auditoría por `IProjectsAuditPublisher` (no `IAuditRecorder`), actividad y su
  borrado por la unidad de trabajo, todo en el mismo `SaveChanges`; las pruebas afirman la fila de auditoría y el estado guardado, no
  sólo el status.
- `CLAUDE.md`, «Convenciones del backend» y `tests/ArchitectureTests/ArchitectureTests/ProjectsLayerTests.cs`: ninguna referencia nueva
  entre módulos.
- `.claude/rules/build-y-despliegue.md`, «Toda migración es expand/contract» (la red `Math.Max` de (a); la migración es aditiva y no
  pide corte) y «Las migraciones se generan con el factory de diseño» (comando en § 2).
- `.claude/rules/tenancy-y-servicios.md`, «Eliminar una empresa»: no hay tabla nueva; `ProjectsTenantDataPurger` no cambia.
- `.claude/rules/pruebas-y-entorno-local.md`, «El stub de desarrollo concede sólo los permisos de tenancy»: cada cliente pide
  `projects.*` por `X-Permissions`; el que crea historias usa el `UserId` de una membresía activa como `X-Subject-Id` (lo exige
  `ProjectsCaller`).
- `.claude/rules/sql-entre-modulos.md`: no aplica entrada nueva; ningún adaptador lee o escribe tablas de otro módulo.
- `CLAUDE.md`, «Cómo se escriben los mensajes» (tuteo en los mensajes de § 2) y «Edita los `.cs` con la herramienta de edición» (sin
  mojibake en «Esa épica ya no está en el proyecto.», «Escribe el nombre de la épica.» y demás mensajes con tilde).

## 5. Archivos

Dominio (`src/Modules/Projects/Modules.Projects.Domain/`):

- `Project.cs` (modificar): contador `LastStoryNumber`, `AddStory`, `RemoveStory`, `CanRemoveStory`, `AddEpic`, `RenameEpic`,
  `PullRemovedStoryIds`.
- `ProjectStory.cs` (modificar): factoría `Added` de una historia agregada.
- `ProjectEpic.cs` (modificar): `Create` y `Rename` con su normalización.
- `ProjectsErrorCodes.cs` (modificar): los cuatro códigos nuevos.

Aplicación (`src/Modules/Projects/Modules.Projects.Application/`):

- `ProjectBoardWrites.cs` (nuevo): los cuatro comandos, sus handlers y los dos validadores.
- `ProjectStoryDtos.cs` (modificar): `CreateProjectStoryRequest`, `ProjectEpicWriteRequest`, `ServiceTypeId`/`ServiceTypeName` en el
  detalle.
- `ProjectStories.cs` (modificar): acciones nuevas, `ForStory`, compositor con el puerto de tiempo y el tipo de servicio, regla de título
  compartida.
- `ProjectBoardDtos.cs` (modificar): `<summary>` de `ProjectBoardDto` con las acciones nuevas y por qué las escrituras devuelven el tablero.
- `ProjectReads.cs` (modificar): sólo el `<summary>` de `ProjectBoardComposer`.
- `ProjectsPorts.cs` (modificar): `IProjectStoryTimeProbe`.
- `ProjectsNotFound.cs` (modificar): `Epic`.
- `ProjectsAuditActions.cs` (modificar): cuatro acciones y `Resources.Epic`.

Infraestructura (`src/Modules/Projects/Modules.Projects.Infrastructure/`):

- `Persistence/ProjectsDbContext.cs` (modificar): `last_story_number` y las dos constantes de índice.
- `Persistence/ProjectsUnitOfWork.cs` (modificar): borrar la actividad de las historias quitadas; dos ramas 23505 → 412.
- `Persistence/ProjectStoryTimeProbe.cs` (nuevo): el adaptador que responde `false` hasta la rebanada 7.
- `ProjectsInfrastructureExtensions.cs` (modificar): registro del puerto.
- `Persistence/Migrations/<timestamp>_AddStoryNumberCounter.cs`, `.Designer.cs` y `ProjectsDbContextModelSnapshot.cs` (generados; el
  `Sql` del relleno, a mano).

API (`src/Modules/Projects/Modules.Projects.Api/`):

- `ProjectsEndpoints.cs` (modificar): las cuatro rutas.

Bootstrapper:

- `src/Bootstrapper/Registration/ProjectsRegistration.cs` (modificar): cuatro handlers y dos validadores.

Pruebas:

- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectBoardWritesTests.cs` (nuevo): dominio de agregar, borrar, contador y épicas.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectBoardWritesValidatorTests.cs` (nuevo): los dos validadores.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectBoardWritesHandlerTests.cs` (nuevo): orden del handler de crear (tipo de
  servicio archivado/inexistente) y de borrar (puerto de tiempo), con los dobles.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectsTestDoubles.cs` (modificar): `FakeProjectStoryTimeProbe`.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsMigrationTests.cs` (modificar): el `Up` de `AddStoryNumberCounter`.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectStoryNumberMigrationTests.cs` (nuevo): el relleno sobre una base real.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectPersistenceTests.cs` (modificar): contador persistido y borrado con
  actividad y criterios.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectStoryAddDeleteApiTests.cs` (nuevo): crear y borrar historias.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectEpicsApiTests.cs` (nuevo): crear y renombrar épicas.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsApiHarness.cs` (modificar): `CreateManagerMemberClient(factory,
  member)` (`UserId` de la membresía, `projects.read` + `projects.manage`), `OpenAsync` con `configureServices` opcional,
  `SeededStoryTime`, `InsertBlankProjectAsync` (el `INSERT` de `AProjectWithoutQuotationHasNoQuotedScope` extraído, no copiado) y la
  siembra del tipo de servicio (hoy `ProjectsReadApiTests.SeedRoleAndServiceTypeAsync`, privada: se mueve al harness, no se copia).
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsReadApiTests.cs` (modificar): `allowedActions` del manager y la
  prueba del proyecto en blanco usando `InsertBlankProjectAsync`.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsFromQuotationApiTests.cs` (modificar): `allowedActions` del tablero
  creado por el manager.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` (modificar): claves de los dos validadores nuevos.

Documentación: `README.md` (modificar: sección «Proyectos (historia nueva fuera del alcance, borrar historias y épicas)» después de la
de la rebanada 2) y `docs/glosario.md` (modificar: **Fuera del alcance cotizado** (`OutOfScope`)). `docs/estado.md` no se toca en la rama.

## 6. Pasos

Tres bloques, un implementador por bloque, un commit por paso (conventional commits en inglés). RED antes que GREEN con evidencia
literal de ambos; un RED que falla por compilación se evidencia con la salida del build. Las de integración se corren filtradas por
clase: `dotnet test tests/Modules/Projects/Modules.Projects.IntegrationTests --filter "FullyQualifiedName~<Clase>"` (en Windows, más
`-e DOCKER_HOST=npipe://./pipe/kiri`). El implementador no corre el gate.

Datos de seed (inventados, fijos, los de `ProjectsQuotationSeed`): «Lina Líder» (`admin`), «Walter Trabajador» (sólo `projects.work`);
la cotización aprobada «Portal de pacientes» del cliente «Verde Esencial S.A.S.» y el proyecto creado desde ella por
`POST /projects/from-quotation` (épicas «Descubrimiento» y «App móvil»; `HU-1` a `HU-4`, `version` 1); tipos de servicio sembrados con
los ids `ProjectsQuotationSeed.DevelopmentServiceType` («Desarrollo») y `MobileServiceType` («Desarrollo móvil»), uno de ellos archivado
cuando la prueba lo pide. El proyecto en blanco «Proyecto en blanco» se inserta por SQL (`InsertBlankProjectAsync`; el estado que
alcanzará la rebanada 4). El cliente que escribe es `CreateManagerMemberClient` con Lina; los de CA-5 son `CreateReader` y
`CreateWorkerClient` (Walter). Textos: historia «Integración con la pasarela de pagos», épica nueva «Soporte posterior», renombre «App
móvil y tablet».

Archivos de evidencia esperados en `TestResults/evidencia/` (los deja `ProjectsApiHarness.SendAsync(…, evidenceFile:)`, que llama
`ApiEvidence.WriteAsync`; sólo datos de seed):

| Archivo | Prueba que lo deja |
| --- | --- |
| `projects_story_service_type_required.json` | `ProjectStoryAddDeleteApiTests.AnOutOfScopeStoryWithoutServiceTypeIs422` |
| `projects_story_service_type_not_found.json` | `ProjectStoryAddDeleteApiTests.AnUnknownOrArchivedServiceTypeIs422` |
| `projects_story_created_out_of_scope.json` | `ProjectStoryAddDeleteApiTests.ANewStoryInAQuotationProjectIsOutOfScopeAndCounted` |
| `projects_story_created_blank.json` | `ProjectStoryAddDeleteApiTests.ANewStoryInABlankProjectHasNoMarkNorServiceType` |
| `projects_story_create_validation_failed.json` | `ProjectStoryAddDeleteApiTests.TheTitleAndTheEpicAreValidated` |
| `projects_story_create_stale_version.json` | `ProjectStoryAddDeleteApiTests.AnOldVersionIs412AndNoIfMatchIs428` |
| `projects_story_delete_from_quoted_scope.json` | `ProjectStoryAddDeleteApiTests.DeletingAScopeStoryIs422` |
| `projects_story_delete_has_time.json` | `ProjectStoryAddDeleteApiTests.DeletingAStoryWithTimeIs422` |
| `projects_story_deleted.json` | `ProjectStoryAddDeleteApiTests.DeletingAnAddedStoryNeverReusesItsKey` |
| `projects_story_created_after_delete.json` | `ProjectStoryAddDeleteApiTests.DeletingAnAddedStoryNeverReusesItsKey` |
| `projects_story_detail_out_of_scope.json` | `ProjectStoryAddDeleteApiTests.TheDetailOffersDeleteOnlyForAnAddedStoryWithoutTime` |
| `projects_story_create_forbidden.json` | `ProjectStoryAddDeleteApiTests.WithoutProjectsManageCreatingAndDeletingAre403` |
| `projects_epic_created.json` | `ProjectEpicsApiTests.ANewEpicGoesLast` |
| `projects_epic_renamed.json` | `ProjectEpicsApiTests.RenamingAnEpicKeepsItsPlace` |
| `projects_epic_not_found.json` | `ProjectEpicsApiTests.AnUnknownEpicIs404` |
| `projects_epic_validation_failed.json` | `ProjectEpicsApiTests.TheEpicNameIsValidated` |
| `projects_epic_forbidden.json` | `ProjectEpicsApiTests.WithoutProjectsManageEpicsAre403` |
| `projects_board_manager_actions.json` | `ProjectsReadApiTests.TheBoardOffersCreateAndEpicActionsOnlyWithProjectsManage` |

### Bloque 1 — dominio, contador y persistencia

**Paso 1 — agregar, borrar y épicas en el agregado (CA-1, CA-3, CA-4).** Pruebas primero, unitarias en `ProjectBoardWritesTests` (el
proyecto sale de `Project.CreateFromQuotation` con un `QuotedScope` a mano como el del seed; actor y `now` fijos):

- `ANewStoryInAQuotationProjectIsOutOfScopeWithItsServiceType`: `AddStory("Integración con la pasarela de pagos", épica «App móvil»,
  tipo X)` → `Key` `HU-5`, `Column` `ToDo`, `OutOfScope` verdadero, `ServiceTypeId` X, `SourceItemId` nulo, `OutOfScopeCount` 1,
  `Version` 2, `LastStoryNumber` 5; `PullActivity()` trae una `Created` con el actor y ordinal 1.
- `ANewStoryInAQuotationProjectWithoutServiceTypeIsServiceTypeRequired`: tipo nulo → `ProjectsDomainException`
  `projects.story.service_type_required` con clave `ServiceTypeId`; `Version` 1 y siguen cuatro historias.
- `AnEpicOfAnotherProjectIsEpicNotFoundWhenAdding`: `epicId` inventado → `projects.story.epic_not_found` con clave `EpicId`, nada cambió.
- `RemovingAScopeStoryIsFromQuotedScope`: `RemoveStory(HU-1, false, now)` → `projects.story.from_quoted_scope`; `CanRemoveStory(HU-1)`
  falso.
- `RemovingAStoryWithTimeIsHasTime`: historia agregada con `hasTime: true` → `projects.story.has_time`; sigue ahí, `Version` igual.
- `RemovingAnAddedStoryNeverReusesItsNumber`: agregar `HU-5`, quitarla (`PullRemovedStoryIds()` trae su id una vez), agregar otra →
  `HU-6`; quitar `HU-6` y agregar → `HU-7`.
- `ANewEpicGoesLastAndARenameKeepsItsPlace`: `AddEpic("Soporte posterior")` → `Position` 3, `SourcePhaseId` nulo, `Version` 2;
  `RenameEpic(épica 2, "App móvil y tablet")` → `true`, `Position` 2, `Version` 3; renombrar con el mismo nombre (con espacios de borde)
  → `false`, `Version` 3.
- `AnEpicNameOrStoryTitleOutOfRangeIsRejected`: nombre vacío o de 201 → `ArgumentException`; título vacío o de 2001 → `ArgumentException`.

RED: no compila (`AddStory`, `RemoveStory`, `AddEpic`). Cambio: `Project`, `ProjectStory.Added`, `ProjectEpic`, `ProjectsErrorCodes`.

**Paso 2 — persistencia, migración y unidad de trabajo (CA-4).** Pruebas primero:

- `ProjectsMigrationTests.TheStoryNumberCounterUpOnlyAddsTheColumnAndFillsIt`: las operaciones de `new AddStoryNumberCounter().UpOperations`
  son exactamente una `AddColumnOperation` (`projects`, `last_story_number`, no nula, `DefaultValue` 0) y una `SqlOperation` cuyo texto
  empieza por `UPDATE projects.projects`, escribe sólo `last_story_number` y no contiene `DELETE`, `TRUNCATE` ni `DROP` (sin distinguir
  mayúsculas). Sin base.
- `ProjectStoryNumberMigrationTests.TheMigrationFillsTheCounterWithTheHighestNumber`: con `IMigrator`, base migrada hasta
  `20261219104259_AddStoryDetail`; se insertan por SQL un proyecto con historias 1, 2 y 4 y otro sin historias; tras migrar al final,
  `last_story_number` es 4 y 0, y las filas de `project_stories` siguen iguales (mismo conteo y números). Lo guardado es lo que se prueba.
- `ProjectPersistenceTests.TheStoryCounterSurvivesADeletion`: en un scope se crea el proyecto, se agrega `HU-5` y se guarda; en otro se
  quita `HU-5` y se guarda; en un tercero se agrega otra → `HU-6`. En el segundo scope, después de guardar, `project_story_activities` y
  `project_story_criteria` no tienen filas de `HU-5` (consulta directa: lo guardado es lo que se prueba) y las de `HU-1` siguen.
- `ProjectPersistenceTests.ARowWrittenByAnOldPodStillGetsTheNextKey`: el proyecto se crea y se guarda; por SQL se deja
  `last_story_number = 0` (lo que escribe un pod viejo durante el rollout); en otro scope se agrega una historia → `HU-5`.
- `ProjectPersistenceTests.TwoConcurrentAdditionsAre412`: dos scopes cargan el mismo proyecto; los dos agregan una historia; el primero
  guarda, el segundo `SaveChangesAsync` lanza `RequestConcurrencyException` con `Code == "concurrency.conflict"` (por versión o por el
  índice de número, cualquiera de los dos).

RED: no compila (`AddStoryNumberCounter`). Cambio: `ProjectsDbContext`, `ProjectsUnitOfWork`, la migración con el comando de § 2 y el
`Sql` del relleno; revisa a mano que el `Up` no tenga nada más.

### Bloque 2 — API

**Paso 3 — validadores.** Pruebas primero, `ProjectBoardWritesValidatorTests`: `CreateProjectStoryValidator` con `Title` nulo, vacío,
sólo espacios o de 2001 → error en `Title`; 2000 pasa; `EpicId`/`ServiceTypeId` `Guid.Empty` → error en su campo; nulos pasan.
`ProjectEpicWriteValidator`: `Name` nulo, vacío o de 201 → error en `Name`; 200 pasa. Las de `UpdateProjectStoryValidator` siguen verdes
con la regla de título extraída. RED: no compila. Cambio: DTOs de petición, validadores y la regla compartida. Regenera
`ValidationErrorKeys.snapshot.txt` y revisa que sólo sume las líneas de estos dos validadores.

**Paso 4 — crear una historia (CA-1, CA-2, CA-5).** Pruebas primero:

- Unitarias, `ProjectBoardWritesHandlerTests`: `AnArchivedServiceTypeIsServiceTypeNotFound` (doble `FakeServiceTypeRepository` con el
  tipo archivado → 422 `projects.story.service_type_not_found` con clave `ServiceTypeId`, sin auditoría ni guardado). El proyecto en
  blanco no tiene factoría de dominio hasta la rebanada 4: CA-2 lo cubre la prueba de integración de abajo, con el proyecto insertado
  por SQL.
- Integración, `ProjectStoryAddDeleteApiTests`:
  - `AnOutOfScopeStoryWithoutServiceTypeIs422`: `POST …/stories` `{title}` con `If-Match: "1"` → 422
    `projects.story.service_type_required` con `errors` exactamente `serviceTypeId`; el tablero sigue en `version` 1 con cuatro
    historias. Deja **`projects_story_service_type_required.json`**.
  - `AnUnknownOrArchivedServiceTypeIs422`: id inventado → 422 `projects.story.service_type_not_found` con `errors.serviceTypeId` (deja
    **`projects_story_service_type_not_found.json`**); el tipo «Desarrollo móvil» archivado por `POST /service-types/{id}/archive` → el
    mismo 422.
  - `ANewStoryInAQuotationProjectIsOutOfScopeAndCounted`: con «Desarrollo» y épica «App móvil» → 201, `Location` de la historia, `ETag`
    `"2"`, `key` `HU-5`, `column` `ToDo`, `outOfScope` verdadero, `serviceTypeId` el sembrado, `serviceTypeName` «Desarrollo»,
    `quotedItem` `null`, `activity` con una `Created` de «Lina Líder», `version` 2; `GET /projects/{id}` trae `outOfScopeCount` 1 y
    `HU-5` con `outOfScope` verdadero; `CountAuditEntriesAsync(factory, "projects.story.created", <id>)` es 1. Deja
    **`projects_story_created_out_of_scope.json`**.
  - `ANewStoryInABlankProjectHasNoMarkNorServiceType`: proyecto en blanco; `POST` con un `serviceTypeId` inventado → 201, `key` `HU-1`,
    `outOfScope` falso, `serviceTypeId` y `serviceTypeName` `null`; sin `serviceTypeId` → 201 `HU-2`; el tablero trae
    `outOfScopeCount` 0. Deja **`projects_story_created_blank.json`** (el primero).
  - `TheTitleAndTheEpicAreValidated`: título vacío → 422 `validation.failed` con `errors` exactamente `title` (deja
    **`projects_story_create_validation_failed.json`**); `epicId` inventado → 422 `projects.story.epic_not_found` con `errors.epicId`.
  - `AnOldVersionIs412AndNoIfMatchIs428`: tras un alta con `"1"`, otra con `"1"` → 412 `concurrency.conflict` (deja
    **`projects_story_create_stale_version.json`**); sin `If-Match` → 428 `precondition.if_match_required`.
  - Parte de alta de `WithoutProjectsManageCreatingAndDeletingAre403`: con `CreateReader` y con `CreateWorkerClient` (Walter, sólo
    `projects.work`) → 403 `authorization.denied` (deja **`projects_story_create_forbidden.json`** el del worker); con `CreateManager`
    (sujeto sin membresía) → 403. Nada cambió.

RED: 404/405 de la ruta (salida de la prueba) y no compila en las unitarias. Cambio: `CreateProjectStoryCommand` y su handler,
`ServiceTypeId`/`ServiceTypeName` en el detalle, la ruta, el registro; `CreateManagerMemberClient`, `InsertBlankProjectAsync` y
`OpenAsync(configureServices)` en el harness.

**Paso 5 — borrar una historia y `allowedActions` del detalle (CA-3, CA-4, CA-5).** Pruebas primero:

- Unitaria, `ProjectBoardWritesHandlerTests.AStoryWithTimeCannotBeDeleted`: `FakeProjectStoryTimeProbe` con la
  historia agregada → 422 `projects.story.has_time`, sin auditoría ni guardado.
- Integración, `ProjectStoryAddDeleteApiTests`:
  - `DeletingAScopeStoryIs422`: `DELETE …/stories/{HU-1}` con `If-Match: "1"` → 422 `projects.story.from_quoted_scope` (deja
    **`projects_story_delete_from_quoted_scope.json`**); `HU-1` sigue en el tablero, `version` 1.
  - `DeletingAStoryWithTimeIs422`: fábrica abierta con `SeededStoryTime`; se crea `HU-5`, se le siembra «tiempo» en el doble y el
    `DELETE` → 422 `projects.story.has_time` (deja **`projects_story_delete_has_time.json`**); sigue en el tablero.
  - `DeletingAnAddedStoryNeverReusesItsKey`: crear `HU-5`, `DELETE` con la versión del alta → 200 con el tablero sin `HU-5`,
    `outOfScopeCount` 0 y `version` subida (deja **`projects_story_deleted.json`**); `GET …/stories/{HU-5}` → 404
    `projects.story.not_found`; auditoría `projects.story.deleted` 1; crear otra → `key` `HU-6` (deja
    **`projects_story_created_after_delete.json`**). En un proyecto en blanco, crear `HU-1` y borrarla → 200.
  - `TheDetailOffersDeleteOnlyForAnAddedStoryWithoutTime`: con `CreateManagerMemberClient`, `GET …/stories/{HU-5}` →
    `allowedActions` `["DeleteStory"]` (deja **`projects_story_detail_out_of_scope.json`**); `GET …/stories/{HU-1}` → `[]`; con el doble
    sembrado para `HU-5` → `[]`; con `CreateWorkerClient` → `["MoveStory", "EditStory"]`.
  - Parte de borrado de `WithoutProjectsManageCreatingAndDeletingAre403`: reader y worker → 403; `HU-5` sigue.

RED: la ruta no existe. Cambio: `IProjectStoryTimeProbe`, `ProjectStoryTimeProbe` y su registro, `DeleteProjectStoryCommand` y su
handler, `ForStory` en el compositor, la ruta, el registro del handler; `SeededStoryTime` en el harness.

**Paso 6 — épicas y `allowedActions` del tablero (CA-5).** Pruebas primero:

- `ProjectEpicsApiTests`:
  - `ANewEpicGoesLast`: `POST …/epics` `{name: "Soporte posterior"}` con `If-Match: "1"` → 201, `Location` del proyecto, el tablero con
    tres épicas en orden y la nueva en `position` 3 con `sourcePhaseId` `null`, `version` 2; auditoría `projects.epic.created` 1. Una
    historia nueva con esa épica → 201 con su `epicId`. Deja **`projects_epic_created.json`**.
  - `RenamingAnEpicKeepsItsPlace`: `PUT …/epics/{App móvil}` `{name: "App móvil y tablet"}` → 200, mismo `position`, nombre nuevo,
    `version` sube (deja **`projects_epic_renamed.json`**); repetir con el mismo nombre → 200 sin subir `version` ni auditar.
  - `AnUnknownEpicIs404`: `PUT` con un `epicId` inventado → 404 `projects.epic.not_found` (deja **`projects_epic_not_found.json`**).
  - `TheEpicNameIsValidated`: nombre vacío → 422 `validation.failed` con `errors` exactamente `name` (deja
    **`projects_epic_validation_failed.json`**); 201 caracteres → `errors.name`.
  - `WithoutProjectsManageEpicsAre403`: reader y worker → 403 en `POST` y `PUT` (deja **`projects_epic_forbidden.json`**); versión vieja
    → 412; sin `If-Match` → 428.
- `ProjectsReadApiTests.TheBoardOffersCreateAndEpicActionsOnlyWithProjectsManage`: `GET /projects/{id}` con el manager →
  `allowedActions` `["CreateStory", "CreateEpic", "RenameEpic"]` (deja **`projects_board_manager_actions.json`**); con read + work +
  manage → `["MoveStory", "EditStory", "CreateStory", "CreateEpic", "RenameEpic"]`; con el reader → `[]`. Se actualizan las dos pruebas
  existentes que afirmaban `[]` con el manager (§ 2, desviaciones).

RED: la ruta no existe y la lista del manager llega vacía. Cambio: `CreateProjectEpicCommand`, `RenameProjectEpicCommand`, sus handlers,
`ProjectsNotFound.Epic`, las rutas, el registro, `ProjectBoardActions.For` con las acciones de `manage`.

### Bloque 3 — arquitectura y documentación

**Paso 7 — `ProjectsLayerTests` y claves.** Sin cambios: `dotnet test tests/ArchitectureTests --filter
"FullyQualifiedName~ProjectsLayerTests|FullyQualifiedName~ValidationErrorKey"` en verde. Si alguna pide una referencia nueva, el diseño
está mal: se para y se revisa, no se relaja la prueba.

**Paso 8 — revisión del `Up`.** Lee el `Up` generado de `AddStoryNumberCounter` y deja en el reporte del bloque, para el comentario de
cierre y el aviso al owner: «una columna nueva con default 0 y un `UPDATE` que sólo la llena desde `MAX(number)`; no borra ni pisa».

**Paso 9 — documentación.** README: sección «Proyectos (historia nueva fuera del alcance, borrar historias y épicas)» con las cuatro rutas
(permiso, cuerpo, respuesta, `If-Match`, 428/412), los errores, P9 (en blanco se ignora el tipo), la regla de borrado (P14) y la costura
`IProjectStoryTimeProbe` hasta la rebanada 7, el contador `last_story_number` (las claves no se reutilizan), la actividad que se va con la
historia, los valores nuevos de `allowedActions` y la migración `AddStoryNumberCounter` (aditiva, relleno de la columna nueva).
`docs/glosario.md`: **Fuera del alcance cotizado** (`OutOfScope`) con la definición de la tarjeta, en orden alfabético. Commit
`docs(projects): …`.

Cobertura de criterios: CA-1 → pasos 1, 4; CA-2 → paso 4; CA-3 → pasos 1, 5; CA-4 → pasos 1, 2, 5; CA-5 → pasos 4, 5, 6.

## 7. Atajos prohibidos

- Numerar con `MAX(number) + 1` o con `Stories.Count + 1`, o bajar `LastStoryNumber` al borrar.
- Crear una tabla de registros de tiempo, un campo `logged_minutes` o cualquier modelo de `TimeEntry` en esta rebanada.
- Que `ProjectStoryTimeProbe` lea algo que no existe o que el handler esquive el puerto con un `false` literal.
- Cambiar la FK de la actividad por migración, o borrar la actividad con `ExecuteDelete`/SQL fuera del `SaveChanges` del cambio.
- Mutar historias o épicas sin pasar por `Project` (sin `Touch`), o un repositorio propio para ellas.
- Validar el tipo de servicio con un puerto a otro módulo, aceptar uno archivado, o buscarlo en un proyecto en blanco.
- Poner un tipo de servicio por defecto en el backend (el contrato lo hace obligatorio; la siembra es de la pantalla).
- Copiar la regla de título de `UpdateProjectStoryValidator` en vez de extraerla; copiar el `INSERT` del proyecto en blanco en vez de
  extraerlo.
- Traducir el 23505 de los índices en Application o por `SqlState` sin nombre de índice; responder 409 en vez de 412.
- Armar un status HTTP a mano, un `OverridePropertyName`, o usar `IAuditRecorder`.
- Un `Up` con algo más que la columna nueva y su relleno.
- Ajustar lo que afirma una prueba existente fuera de las dos de `allowedActions` nombradas en § 2.
- Más dobles en integración que `SeededStoryTime`; simular el repositorio, el `DbContext` o los adaptadores existentes.
- Pruebas tautológicas (esperados calculados con `NextStoryNumber`, `ProjectBoardActions` o el compositor): los esperados son los
  literales del seed (`HU-5`, `HU-6`, nombres, posiciones).
- Evidencia tomada a mano.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- Los textos de los `<summary>` y de los `message` en inglés de las excepciones, siempre que los visibles en español tuteen y sean los de
  § 2.
- Si `ProjectBoardWrites.cs` se parte en un archivo por caso de uso, mientras quede en `Modules.Projects.Application`.
- La forma de la regla de título compartida (método de extensión sobre `IRuleBuilder` o validador hijo), siempre que las claves y los
  mensajes no cambien.
- Si `SeededStoryTime` es un singleton con un `ConcurrentDictionary`/`HashSet` que la prueba llena, mientras la prueba siembre el id
  después de crear la historia.
- El timestamp de la migración y el orden de los commits dentro de un paso.
- El texto exacto del `UPDATE` de relleno, siempre que escriba sólo `last_story_number` y pase las dos pruebas de la migración.

## Decisiones abiertas

Ninguna para el owner. Punto a confirmar (técnico, sin cambiar el contrato): la rebanada 7 reemplaza `ProjectStoryTimeProbe` por la
consulta a su tabla y convierte `DeletingAStoryWithTimeIs422` en una prueba con un registro de tiempo guardado.
