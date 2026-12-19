# Proyectos: limpieza menor tras detalle, edición y movimiento de historias (deuda)

Tarjeta: <https://trello.com/c/TUA16f3d> (577). Viene de <https://trello.com/c/H7I9oJnW> (merge `c657f5546` en `develop`).
Rama: `feature/projects-story-debt-cleanup`, desde `develop` `f61a459b1`.

Pedido literal (descripción de la tarjeta):

> 577 - [backend] Deuda: Proyectos, limpieza menor tras detalle, edición y movimiento de historias
> Deuda. Viene de https://trello.com/c/H7I9oJnW (merge c657f5546 en develop). Necesidad: https://trello.com/c/Xz3nDjlk.
> Pendientes:
> - Condicional repetido: el mismo ternario anidado sobre `row.Kind` (Moved, Assigned) para `From` y `To` — src/Modules/Projects/Modules.Projects.Application/ProjectStories.cs (~l.117-118). Extraer una función local que devuelva (From, To) según el Kind.
> - Inicio repetido en los tres handlers (proyecto 404, historia 404, `ProjectVersions.Ensure`) y cierre repetido en los dos de escritura (`ListActivityAsync` + `ComposeAsync`) — ProjectStories.cs (~l.143, 182, 259). Extraer un cargador de historia (precedente: `ProjectQuotationLoader` de Quotations). Refactor sin cambio de comportamiento.
> - `ProjectsIfMatch.cs` es copia literal de `PurchasesIfMatch` (el repo ya tiene ~20 copias por módulo). Extraerlo a `BuildingBlocks` en un cambio aparte, con todos los módulos.
> - Obsesión por primitivos: `Project.EditStory` arma la lista de campos cambiados con los nombres del contrato HTTP como texto y los ordena con `changed.Insert(...)` — src/Modules/Projects/Modules.Projects.Domain/Project.cs (~l.168). Usar un enum de campos cambiados y que Application lo traduzca a los nombres del contrato.
> - Las historias creadas antes de esta rama quedan sin fila `Created` en su actividad (la migración `AddStoryDetail` deja `activity_count` en 0 y su `Up` no reescribe datos). Decidir y, si se quiere, hacer un backfill en una migración aparte cuyo `Up` sólo inserte (NOT EXISTS), revisado por el owner.
> - Soporte reasigna la tarea de estimación y el consumidor cambia el estimador sin validarlo contra `GET /projects/members` (el estimador reasignado puede no ser elegible). Confirmar con el owner si debe validarse allí o seguir así.
> - El módulo Projects no registra un `IUserReferenceProbe` (deuda heredada de la rebanada 1). Registrarlo con su prueba.
> Criterios de aceptación: (copiados abajo)
> Decisiones pendientes del owner: ninguna (en la descripción).

## 1. Qué y por qué

Limpieza sin cambio de comportamiento de lo que dejó la rebanada 2 de Proyectos (detalle, edición y movimiento de historias), más
la sonda de retención de usuarios que el módulo nunca registró. Ningún endpoint cambia de forma, código ni orden de validación.

Criterios de aceptación (copiados de la tarjeta):

- CA-1. El ternario de `Kind` vive en un solo lugar y las pruebas de actividad siguen en verde.
- CA-2. Los tres handlers comparten un cargador de historia sin cambiar sus respuestas.
- CA-3. `ProjectsIfMatch` sale de Projects sin cambiar el comportamiento de ningún módulo.
- CA-4. `Project.EditStory` no usa nombres del contrato HTTP como texto en el dominio.
- CA-5. Hay decisión registrada sobre el backfill de `Created` y, si se hace, una migración cuyo `Up` sólo inserta.
- CA-6. El consumidor de Soporte tiene la decisión registrada sobre validar al estimador reasignado.
- CA-7. Projects registra su `IUserReferenceProbe` con prueba.

Prototipo: ninguno
Necesidad: https://trello.com/c/Xz3nDjlk
Evidencia: ninguna

(Refactor sin superficie visible. La sonda no es HTTP: la consulta `OrphanUserCleanupWorker`. Ningún DTO, ruta, código de error ni
`ETag` cambia.)

**CA-3 sale de esta rama** (ver § 2, «`If-Match` a BuildingBlocks: tarjeta aparte»): la propia tarjeta lo pide «en un cambio
aparte, con todos los módulos», y el inventario da 30 sitios en 25 módulos más `src/Api` con cinco semánticas distintas. Queda como tarjeta
`Deuda:` nueva, con el texto de § 2, que crea la sesión que despacha esta tarjeta.

### Decisiones abiertas del owner

Las dos se publican en la tarjeta como pregunta; ninguna frena el resto de la rama.

**D-1. Backfill de la fila `Created` para historias viejas (CA-5).**

Estado real verificado en el código:

- `Project.CreateFromQuotation` y `Project.AddStory` dejan la fila `Created` desde la rebanada 2 (`ProjectStoryActivity.Created`,
  ordinal 1, `ActivityCount = 1`). Las historias insertadas antes de `AddStoryDetail` quedaron con `activity_count = 0` y sin filas.
  Cuando se editan o mueven, su primera fila toma ordinal 1 (`ProjectStory.NextActivityOrdinal`).
- **Impacto medido:** el módulo Projects **no está en `main`** (`git ls-tree origin/main` no tiene ningún archivo
  `Modules.Projects`) y el pipeline (`azure-pipelines.yml`) sólo se dispara con `main`, que despliega a `prod`. En `develop`,
  `AddProjects` llegó con el merge `5cc3802c3` (2026-12-19 05:19 -05:00) y `AddStoryDetail` con `c657f5546` (07:16 del mismo día):
  la ventana en que una base pudo crear historias sin `Created` es de **unas dos horas, sólo en `develop`**. `docs/estado.md` no
  registra ningún despliegue de `develop`. En producción hay **cero** historias afectadas, y cuando Projects llegue a `main`
  las tres migraciones corren juntas sobre tablas vacías: un backfill insertaría cero filas en todo ambiente que importa.
- Lo único que puede tener historias afectadas es una base local de desarrollo (o un ambiente `dev` desplegado a mano desde
  `develop` en esa ventana, si lo hubo). Se cuenta sin modificar nada:

  ```sql
  SELECT count(*) FROM projects.project_stories s
  WHERE NOT EXISTS (SELECT 1 FROM projects.project_story_activities a WHERE a.story_id = s.id AND a.kind = 'Created');
  ```

**Recomiendo: no hacer el backfill**, y registrar la decisión. Motivo: no hay datos reales afectados en ningún ambiente que
importe, y la migración no es gratis aunque inserte cero filas: tendría que **inventar** el actor (`actor_member_id` nulo, la
pantalla lo pinta con `ProjectBoardComposer.NoName`) y usar **ordinal 0** para siempre como excepción del invariante «1, 2, 3… por
historia» (el 1 ya puede estar tomado por una edición posterior, y subir `activity_count` es un `UPDATE` que pisa un valor
guardado, prohibido en un `Up`). Una base local afectada se arregla recreando la base de desarrollo o su semilla. **Alternativa**
(si confirmas que un ambiente compartido corrió `develop` en esa ventana y el conteo da más de cero): migración aparte en
Projects, `BackfillStoryCreatedActivity`, cuyo `Up` sólo hace
`INSERT INTO projects.project_story_activities (id, tenant_id, project_id, story_id, ordinal, kind, occurred_at, actor_member_id,
from_column, to_column, from_member_id, to_member_id) SELECT …, 0, 'Created', s.created_at, NULL, NULL, 'ToDo', NULL, NULL FROM
projects.project_stories s WHERE NOT EXISTS (… kind = 'Created')` —`to_column = 'ToDo'` porque así la escribe
`ProjectStoryActivity.Created`—, sin tocar `activity_count`; su `Down` borra sólo `kind = 'Created' AND ordinal = 0`. La revisas
antes del merge (regla dura de `CLAUDE.md`). Cuesta una migración más, su prueba de migración y documentar la excepción del ordinal.

**D-2. Validar al estimador que reasigna Soporte (CA-6).**

Estado real verificado en el código:

- La reasignación entra por `QuotationsSupportEventsProcessor` (`src/Modules/Quotations/Modules.Quotations.Infrastructure/Messaging/`)
  y la aplica `ProjectEstimationTaskReassignedApplier` (`Modules.Quotations.Application`). La única guarda es
  `IProjectQuotationTasks.CanReadProjectsAsync` (`src/Bootstrapper/ProjectQuotationTasks.cs`): **algún rol con `projects.read`**,
  y **no filtra el estado de la membresía** (no pide `Active`). Es la D-10 del spec 2026-12-15; la regla está en
  `.claude/rules/quotations-pos-catalog.md` («El estimador de una cotización con tarea de estimación lo escribe el consumidor…») y la
  fija `QuotationsSupportEventsConsumerTests.AReassignmentToSomeoneWithoutProjectsReadLeavesTheEstimatorAsIs`.
- `GET /projects/members` y el formulario usan otra regla, la de `ProjectsMemberDirectory.IsEligibleAsync`
  (`src/Bootstrapper/ProjectsMemberDirectory.cs`): **membresía activa** y `projects.work` **o** `projects.manage`. El spec
  2026-12-19 (CA-6 de la rebanada 2) la impuso al líder y al estimador del formulario y dejó el consumidor como «límite conocido,
  sin cambio».
- Hoy, entonces, hay dos reglas para «quién puede ser estimador»: Soporte puede dejar de estimador a alguien con sólo
  `projects.read` (rol de lectura) o con la membresía suspendida, que el formulario rechazaría con
  `quotation.project.member_invalid`. `ProjectPlanMembers.EnsureEligibleAsync` tolera a ese estimador al editar (sólo valida el id
  que cambia), así que no bloquea a nadie; el efecto es que la cotización queda con un estimador que no aparece en el selector.

**Recomiendo: validar con la misma regla de `GET /projects/members`.** `ProjectEstimationTaskReassignedApplier` pasa a preguntar
`IQuotationProjectMembers.FindEligibleAsync` (el puerto que ya usa el formulario y que delega en `IsEligibleAsync`) en lugar de
`CanReadProjectsAsync`, conservando lo demás: si no es elegible, el estimador queda como está, se registra en `Warning` y el mensaje
se da por procesado (reintentarlo no cambia nada). Motivo: una sola regla para un mismo dato, que además cierra el hueco de la
membresía no activa. Lo que cuesta: la tarea de Soporte y el estimador se separan en un caso más (cuando Soporte asigna a alguien de
sólo lectura), igual que ya pasa con quien no tiene `projects.read`; cambia la D-10 del spec 2026-12-15 y su párrafo en
`quotations-pos-catalog.md`; y `CanReadProjectsAsync` queda sin uso y se quita. Es trabajo de **Quotations y Bootstrapper**, no de
Projects: si lo apruebas, va en una tarjeta `[backend]` propia (sus pruebas son `QuotationsSupportEventsConsumerTests` y la unitaria
del applier), no en esta rama. **Alternativa:** seguir así y dejar escrito en la regla que el consumidor usa `projects.read` a
propósito; no cuesta código y deja las dos reglas.

## 2. Diseño

Todo vive en el módulo **Projects**; ninguna pieza nueva cruza módulos ni toca `Bootstrapper`, `BuildingBlocks` o `ArchitectureTests`.

**(a) Ternario de `Kind` → función local (CA-1).** Capa Application, `ProjectStoryDetailComposer.ComposeAsync`
(`ProjectStories.cs`). Una función local junto a `NameOf`, que ya es local porque cierra sobre `names`:

```csharp
(string? From, string? To) Transition(ProjectStoryActivity row) => row.Kind switch
{
    StoryActivityKind.Moved => (row.FromColumn?.ToString(), row.ToColumn?.ToString()),
    StoryActivityKind.Assigned => (NameOf(row.FromMemberId), NameOf(row.ToMemberId)),
    _ => (null, null),
};
```

El `Select` de la actividad la llama una vez por fila. `Created` y `Edited` siguen en `(null, null)`, como dice el resumen de
`StoryActivityDto`.

- Descartado: un método de extensión o una clase en `ProjectStoryDtos.cs`. Necesita `NameOf`, que depende de los nombres que el
  composer ya resolvió; sacarlo obliga a pasar el diccionario y no gana nada. La tarjeta pide función local.

**(b) Cierre repetido → el composer lee la actividad (CA-2, mitad del cierre).** `ProjectStoryDetailComposer` recibe
`IProjectRepository` y su única entrada pasa a `ComposeAsync(Guid tenantId, Project project, ProjectStory story, CancellationToken)`:
lee `ListActivityAsync(tenantId, story.Id)` adentro. Los cuatro handlers que hoy repiten `ListActivityAsync` + `ComposeAsync`
(`GetProjectStoryHandler`, `UpdateProjectStoryHandler`, `MoveProjectStoryHandler` y `CreateProjectStoryHandler` de
`ProjectBoardWrites.cs`) llaman sólo al composer. El momento de la lectura no cambia: en los de escritura ya ocurría después de
`SaveChangesAsync`, y sigue ocurriendo después, porque el composer se llama en el mismo punto.

- Por qué en el composer: su contrato ya es «el detalle de una historia tal como el panel lo dibuja», y ya hace lecturas propias
  (nombres, tipos de servicio, puerto de tiempo). La actividad es parte del detalle; pasarla desde afuera es lo que obligó a copiar
  las dos líneas cuatro veces. El registro en `src/Bootstrapper/Registration/ProjectsRegistration.cs` no cambia: el contenedor
  resuelve el parámetro nuevo solo.
- Descartado: un método estático `ProjectStoryLoader.ComposeAsync(projects, composer, …)`. Mezcla cargar con componer y deja al
  composer con una entrada que nadie debería usar sola.

**(c) Inicio repetido → `ProjectStoryLoader` (CA-2, el cargador).** Capa Application, clase `internal static`, calco de
`ProjectQuotationLoader` (`Modules.Quotations.Application`). Archivo propio `ProjectStoryLoader.cs`:

- `LoadAsync(IProjectRepository projects, Guid tenantId, Guid projectId, Guid storyId, CancellationToken)` → `(Project Project,
  ProjectStory Story)`: `FindAsync` del proyecto o `ProjectsNotFound.Project(projectId)`; la historia de `project.Stories` o
  `ProjectsNotFound.Story(storyId)`. Para el detalle (`GetProjectStoryHandler`), que no compara versión.
- `LoadForWriteAsync(…, long expectedVersion, CancellationToken)`: lo mismo y después `ProjectVersions.Ensure(project,
  expectedVersion)`. Para `UpdateProjectStoryHandler`, `MoveProjectStoryHandler` y `DeleteProjectStoryHandler`
  (`ProjectBoardWrites.cs`, que repite las mismas tres líneas: dejarla fuera sería dejar la cuarta copia).

El orden de cada handler no cambia: permiso → validador → membresía de quien llama (donde la hay) → cargador (proyecto 404, historia
404, versión 412) → lo demás. `ProjectVersions` sigue igual y lo siguen usando las épicas y crear historia, que no cargan historia.
Todo método del repositorio sigue recibiendo `tenantId`.

- Descartado: un método de repositorio `FindStoryAsync`. El 404 y la versión son reglas de Application, y el repositorio devuelve el
  agregado entero porque el handler lo muta y lo guarda.
- Descartado: incluir `RenameProjectEpicHandler` (carga épica, no historia) y `CreateProjectEpicHandler`/`CreateProjectStoryHandler`
  (sólo proyecto): no comparten el patrón; forzarlos amplía el alcance.

**(d) Campos cambiados → enum de dominio (CA-4).** Capa Domain: enum `StoryEditField` en
`Modules.Projects.Domain/ProjectStory.cs`, con los valores **en el orden del contrato** y el orden documentado en su resumen:
`Title, Description, Assignee, Epic, DueDate, Criteria`. `ProjectStory.Edit` devuelve `List<StoryEditField>` y
`Project.EditStory` devuelve `IReadOnlyList<StoryEditField>` ordenada por el valor del enum (se quita el `changed.Insert(...)` y el
`changed.Any(field => field != "assigneeMemberId")` pasa a comparar con `StoryEditField.Assignee`). Capa Application: clase
`internal static ProjectStoryEditFields` en `ProjectStories.cs`, junto al handler que la usa, con
`ContractNames(IReadOnlyList<StoryEditField>)` → `IReadOnlyCollection<string>` por un `switch` exhaustivo
(`Title → "title"`, `Description → "description"`, `Assignee → "assigneeMemberId"`, `Epic → "epicId"`, `DueDate → "dueDate"`,
`Criteria → "criteria"`, el resto `ArgumentOutOfRangeException`). `UpdateProjectStoryHandler` publica la auditoría con esa
traducción: los `changed_fields` de `audit.entries` quedan **idénticos** (mismos textos, mismo orden).

- Descartado: dejar los textos y sólo cambiar el orden con un `OrderBy` sobre una tabla de posiciones: sigue siendo el contrato HTTP
  dentro del dominio, que es lo que la tarjeta pide quitar.
- Descartado: `[Description("assigneeMemberId")]` en el enum: vuelve a poner el nombre del contrato en el dominio.

**(e) `IUserReferenceProbe` de Projects (CA-7).** Capa Infrastructure, `internal sealed class ProjectsUserReferenceProbe(
ProjectsDbContext dbContext, IMembershipDirectory membershipDirectory) : IUserReferenceProbe` en
`Modules.Projects.Infrastructure/Persistence/`, `Source => "projects"`, registrada en `ProjectsInfrastructureExtensions` con
`services.AddScoped<IUserReferenceProbe, ProjectsUserReferenceProbe>()` (calco de `PosUserReferenceProbe` y de su registro en
`PosInfrastructureExtensions`). Resuelve las membresías del usuario con `ListMembershipIdsByUserAsync` (incluye las quitadas, a
propósito) y responde `true` si alguna aparece en **alguna** de las cinco columnas del esquema `projects` que guardan un id de
membresía, inventariadas en `ProjectsDbContextModelSnapshot`:

| Tabla | Columna | Qué es |
| --- | --- | --- |
| `projects` | `responsible_member_id` | Responsable del proyecto (no nula) |
| `project_stories` | `assignee_member_id` | Responsable de la historia |
| `project_story_activities` | `actor_member_id` | Quien dejó la fila |
| `project_story_activities` | `from_member_id` | Responsable anterior en una fila `Assigned` |
| `project_story_activities` | `to_member_id` | Responsable nuevo en una fila `Assigned` |

La actividad retiene aunque sea append-only: no guarda el nombre (lo resuelve `FindNamesAsync` al leer), así que no es «referencia
con snapshot» en el sentido de `IUserReferenceProbe`; mismo criterio que `purchase_order_history.member_id`
(`PurchasesUserReferenceProbe`) y `task_events.member_id` (`WmsUserReferenceProbe`). Al borrar una historia su actividad se va con
ella (`PullRemovedStoryIds`), y la retención se suelta sola. Las consultas son LINQ sobre `ProjectsDbContext` (`AnyAsync` por tabla,
como Pos), no SQL crudo: renombrar una columna rompe la compilación, no la sonda. No hace falta `IUserReferencePurger`: Projects no
guarda nada efímero del usuario.

- **Sin referencia nueva:** `IMembershipDirectory` es de `Modules.Tenancy.Application`, que `Modules.Projects.Application` ya
  referencia (única dependencia permitida por `ProjectsLayerTests.ApplicationOnlyReferencesTenancyAmongTheBusinessModules`) y llega
  transitiva a Infrastructure, como en `Modules.Pos.Infrastructure`. **No** se agrega un `<ProjectReference>` al `.csproj`.
- Descartado: la sonda en `src/Bootstrapper/` (precedente `PurchasesUserReferenceProbe`). Ese camino es para el módulo que no ve
  `IMembershipDirectory` desde su Infrastructure; Projects sí la ve, y en Bootstrapper el cambio sería transversal sin necesidad
  (aviso del gate y `sql-entre-modulos.md`).
- Descartado: SQL crudo con `= ANY(...)` (precedente `WmsUserReferenceProbe`). Wms lo usa por sus 14 tablas en una sola consulta;
  con tres tablas, LINQ es más seguro ante renombres.

**(f) `If-Match` a BuildingBlocks: tarjeta aparte (CA-3, fuera de esta rama).** Inventario verificado con
`grep -rn 'StartsWith("W/"' src`: **30 sitios en 25 módulos más `src/Api`** (10 archivos `*IfMatch*.cs`/`IfMatchHeader.cs`, 19
métodos privados o internos —17 en `*Endpoints.cs` de módulos, uno en `SchedulingSupport.cs` y uno en `src/Api/RoleEndpoints.cs`— y
la lista de Wms), con
estas diferencias reales, no cosméticas:

- **Versión aceptada:** `> 0` en la mayoría (Projects, Purchases, Catalog, Companies, Wholesale, Hr, Quotations ×4, Tenancy ×2,
  `src/Api/RoleEndpoints.cs`, Customers, Loans, Integrations, Shopify, Pos, ServiceContracts, Automations, Messaging, Scheduling);
  `>= 0` en Invoicing, Coordinadora, Siigo, Support y Store (la versión 0 de «todavía sin fila»); las dos por parámetro en Payroll
  (`Require`/`RequireAllowingZero`) y Ai (`allowZero`).
- **Capa:** la mayoría en Api con `HttpContext`; Hr, Payroll y Scheduling lo leen en **Application** con el texto crudo, después de
  autorizar (403 antes que 428).
- **Formato:** Tenancy tiene además un ETag **opaco** (`IfMatchHeader.RequireETag`, secciones de `/settings`); Wms
  (`LocationEndpoints.cs:94`) parsea una lista con comparación `Ordinal`; Scheduling usa `CultureInfo.InvariantCulture`.
- **Mensaje del 428:** fijo en unos, con `{resource}` en otros.

Una copia común tiene que respetar las cinco semánticas o cambia el comportamiento de algún módulo, toca 25 módulos
(el gate pediría integración de cada uno o avisaría «cambió producción y no corre ninguna prueba de integración» en cada uno) y lleva
un trinquete en `tests/ArchitectureTests/` (precedente `InboxOutboxConsolidationTests`), que es «Requiere autorización del owner».
Mezclarlo con este refactor de Projects pierde la revisión de los dos. **Texto de la tarjeta nueva**, para crear en «Por hacer»:

> [backend] Deuda: `If-Match` en BuildingBlocks, todas las copias por módulo
> Deuda. Viene de https://trello.com/c/TUA16f3d (spec `docs/superpowers/specs/2026-12-19-projects-story-debt-cleanup-design.md`, § 2 f).
> Necesidad: https://trello.com/c/Xz3nDjlk.
> Hay 30 lecturas del `If-Match` copiadas en 25 módulos y `src/Api` (inventario en el spec) con cinco semánticas: versión `> 0`, versión `>= 0`,
> las dos por parámetro (Payroll, Ai), ETag opaco (Tenancy) y lista (Wms). Extraer a `BuildingBlocks.Application` una lectura común
> sin `HttpContext` (recibe el texto del header, para que Hr, Payroll y Scheduling la usen en Application) que normalice `W/` y
> comillas, con la regla del cero explícita por llamada y el mensaje del 428 de cada módulo; migrar todas las copias idénticas en
> semántica y dejar un trinquete en `tests/ArchitectureTests/` que liste las que queden y por qué.
> Criterios de aceptación:
> - Ningún módulo cambia qué `If-Match` acepta ni su 428 (mismo código y mensaje); lo fija una prueba unitaria de la lectura común por
>   cada semántica.
> - `ProjectsIfMatch`, `PurchasesIfMatch` y las demás copias de la misma semántica desaparecen.
> - El trinquete de arquitectura falla si aparece una copia nueva.
> Avisos esperados del gate: «Requiere autorización del owner» por la prueba de arquitectura nueva; cambio transversal por
> `BuildingBlocks`.

## 3. Código a imitar

- Cargador de historia (`ProjectStoryLoader`): `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationLoader.cs`.
- Composer que hace sus propias lecturas (actividad): el mismo `ProjectStoryDetailComposer` con `members.FindNamesAsync` y
  `serviceTypes.ListAsync` (`src/Modules/Projects/Modules.Projects.Application/ProjectStories.cs`).
- Enum de dominio que viaja traducido por Application: `StoryActivityKind`
  (`src/Modules/Projects/Modules.Projects.Domain/ProjectStoryActivity.cs`) y `ProjectBoardAction` / `ProjectBoardActions`
  (`ProjectStories.cs`), que convierte el enum a texto en Application.
- Sonda de usuarios dentro de Infrastructure con `IMembershipDirectory` y LINQ:
  `src/Modules/Pos/Modules.Pos.Infrastructure/Persistence/PosUserReferenceProbe.cs` y su registro en
  `src/Modules/Pos/Modules.Pos.Infrastructure/PosInfrastructureExtensions.cs`.
- Prueba de la sonda (host propio, `Single(candidate => candidate.Source == …)`, el que no tiene nada no se retiene):
  `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/PurchasesUserReferenceProbeTests.cs`.
- Guardar un proyecto con actividad en una prueba de integración (la unidad de trabajo guarda lo de `PullActivity`):
  `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectPersistenceTests.cs`, `AStoryRoundTripsWithItsCriteriaAndActivity`.
- Prueba unitaria de handler con puertos dobles: `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectBoardWritesHandlerTests.cs`.

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: **TDD obligatorio** (para el refactor, verde antes y verde después con evidencia literal; para la sonda,
  RED y GREEN); **No inventar** (las columnas de la sonda salen del snapshot, no se suponen); **La autoridad es el código**;
  **commits** con la línea `Session:`; **el `Up` nunca borra** (D-1: si se hace el backfill, sólo `INSERT … WHERE NOT EXISTS`, sin
  `UPDATE` de `activity_count`, y lo revisa el owner); **Specs, planes y contratos no piden aprobación** (D-1 y D-2 sí, porque son
  de producto/operación).
- `CLAUDE.md` § Convenciones del backend: **aislamiento de tenant** (el cargador sigue pasando `tenantId` al repositorio y conserva
  el 404 de proyecto/historia; el 403 de otra empresa sigue en `ProjectsAuthorization` antes del cargador); **auditoría** (los
  `changed_fields` de `projects.story.updated` no cambian: «una prueba que verifica sólo el status HTTP deja pasar el efecto que
  importa»); **BFF** (ningún DTO cambia).
- `CLAUDE.md` § Ejecución de planes: por bloques, una revisión por bloque, un gate por rama.
- `CLAUDE.md` § Verificación: el implementador corre build, unitarias e integración **filtrada por nombre**; nunca el gate.
- `CLAUDE.md` § Gotchas: editar `.cs` sólo con la herramienta de edición (nunca `Set-Content`); rutas absolutas del worktree y
  `git status --short` también en el checkout principal; `dotnet build | tail` esconde el exit code; `Api.exe` bloquea la
  integración.
- `.claude/rules/pruebas-y-entorno-local.md`: lo que no toca la base va en `*.UnitTests` (composer, handler, traducción del enum);
  la prueba de la sonda lee **sin tenant**, así que levanta su propio host (`StartDatabaseAsync` + `new QepApiFactory`), no comparte.
- `.claude/rules/tenancy-y-servicios.md` («No me deja reusar el código del asesor…»): una sonda no se pone sobre filas efímeras; la
  actividad no lo es.
- `.claude/rules/soporte-tickets.md` y `.claude/rules/wms.md` (precedente): toda columna nueva con id de membresía del esquema entra
  en la sonda. Se deja escrito en el resumen de `ProjectsUserReferenceProbe` para Projects.
- `.claude/rules/quotations-pos-catalog.md` («El estimador… lo escribe el consumidor…»): base de D-2; no se toca en esta rama.
- `.claude/rules/sql-entre-modulos.md`: **no aplica** a esta rama (no hay SQL crudo, ni Bootstrapper, ni migración). Aplicaría al
  backfill de D-1 si el owner lo pide (es una migración), aunque sólo lee y escribe el esquema `projects`.

## 5. Archivos

Producción (todo en `src/Modules/Projects/`):

- `Modules.Projects.Application/ProjectStories.cs` (modificar): función local `Transition` en el composer; el composer recibe
  `IProjectRepository` y lee la actividad; los tres handlers usan `ProjectStoryLoader` y la nueva firma del composer; clase
  `ProjectStoryEditFields` que traduce `StoryEditField` a los nombres del contrato para la auditoría.
- `Modules.Projects.Application/ProjectStoryLoader.cs` (crear): `LoadAsync` y `LoadForWriteAsync` (proyecto 404, historia 404,
  versión 412).
- `Modules.Projects.Application/ProjectBoardWrites.cs` (modificar): `DeleteProjectStoryHandler` usa `LoadForWriteAsync`;
  `CreateProjectStoryHandler` usa la nueva firma del composer.
- `Modules.Projects.Domain/ProjectStory.cs` (modificar): enum `StoryEditField` en orden del contrato; `Edit` devuelve
  `List<StoryEditField>`.
- `Modules.Projects.Domain/Project.cs` (modificar): `EditStory` devuelve `IReadOnlyList<StoryEditField>` ordenada por el enum, sin
  `Insert` ni textos.
- `Modules.Projects.Infrastructure/Persistence/ProjectsUserReferenceProbe.cs` (crear): la sonda sobre las cinco columnas.
- `Modules.Projects.Infrastructure/ProjectsInfrastructureExtensions.cs` (modificar): registra la sonda.

Pruebas:

- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectStoryDetailComposerTests.cs` (crear): caracterización de `From`/`To`
  por cada `Kind`.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectStoriesHandlerTests.cs` (crear): caracterización de la auditoría de la
  edición y del orden 404 antes que 412 en editar y mover; traducción de `StoryEditField`.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectsTestDoubles.cs` (modificar): `FakeProjectsAuditPublisher` guarda
  también `changedFields` (hoy los descarta).
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectBoardWritesHandlerTests.cs` (modificar sólo para compilar): el
  constructor del composer recibe el repositorio.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectStoryTests.cs` (modificar): `EditingRecordsAssignedThenEditedAndTheChangedFields`
  y el caso de sólo criterios afirman `StoryEditField` en vez de textos.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsUserReferenceProbeTests.cs` (crear): la sonda contra Postgres.

## 6. Pasos

Dos bloques, un implementador por bloque, un commit por tarea. **Red de seguridad del refactor** (existentes, deben seguir en verde
y el implementador da su salida literal al final de cada bloque, filtradas por clase porque el gate no las elige: sólo corre la
integración de las clases cuyo archivo cambió):

- Unitarias: `ProjectStoryTests` (las 12), `ProjectBoardWritesHandlerTests` (las 4), `ProjectBoardWritesTests`.
- Integración: `ProjectStoryApiTests` (`TheDetailReadsTheStoryWithItsQuotedItemAndActivity`, `ALooseItemStoryHasAQuotedItemWithoutPhase`,
  `AStoryOutsideTheProjectIs404`, `EditingTheStoryKeepsTheQuotedItemAndLeavesActivity`, `AnAssigneeWithoutWorkNorManageIs422`,
  `AnEpicOfAnotherProjectIs422`, `TheTitleDescriptionAndCriteriaAreValidated`, `AnOldVersionIs412`, `SavingWithoutChangesLeavesNoActivity`,
  `MovingToDoneLeavesItThereAndUpdatesTheProgress`, `MovingBackwardsIsAllowed`, `AStaleMoveIs412AndAnUnknownColumnIs422`,
  `WithoutProjectsWorkEditingAndMovingAre403`) y `ProjectStoryAddDeleteApiTests` (las 13, en especial
  `ANewStoryInAQuotationProjectIsOutOfScopeAndCounted`, `DeletingAnAddedStoryNeverReusesItsKey`, `AnOldVersionIs412AndNoIfMatchIs428`
  y `TheDetailOffersDeleteOnlyForAnAddedStoryWithoutTime`).

### Bloque 1 — Application: ternario, cierre y cargador (CA-1, CA-2)

1. **Caracterización antes de tocar nada.** Pruebas nuevas, en verde contra el código actual (es la evidencia «antes»):
   - `ProjectStoryDetailComposerTests.TheActivityShowsColumnsForAMoveNamesForAnAssignmentAndNothingForCreatedOrEdited`: proyecto de
     `Project.CreateFromQuotation`, mover la primera historia de `ToDo` a `InProgress`, editarla cambiando título y asignándola a
     Walter (nombre en `FakeProjectsMemberDirectory.Names`); las filas de `PullActivity` en `FakeProjectRepository.Activity`.
     Afirma, de la más nueva a la más vieja: `Edited` (`null`, `null`), `Assigned` (`null`, `"Walter Trabajador"`), `Moved`
     (`"ToDo"`, `"InProgress"`), `Created` (`null`, `null`). Literales escritos a mano, no calculados.
   - `ProjectStoriesHandlerTests.EditingAuditsTheChangedFieldsWithTheContractNamesInOrder`: `UpdateProjectStoryHandler` con dobles
     cambiando título, responsable y criterios → una entrada `projects.story.updated` con
     `["title", "assigneeMemberId", "criteria"]`. Requiere que `FakeProjectsAuditPublisher` guarde `changedFields`.
   - `ProjectStoriesHandlerTests.AMissingStoryIsNotFoundEvenWithAStaleVersion` (editar y mover): historia inexistente con versión
     vieja → `projects.story.not_found`, no `concurrency.conflict`; y proyecto inexistente → `projects.project.not_found`.
2. **Ternario → función local `Transition`** (§ 2 a). Siguen en verde: la prueba 1 del composer y las de actividad de
   `ProjectStoryApiTests` (`TheDetailReadsTheStoryWithItsQuotedItemAndActivity`, `EditingTheStoryKeepsTheQuotedItemAndLeavesActivity`,
   `MovingToDoneLeavesItThereAndUpdatesTheProgress`, `MovingBackwardsIsAllowed`). **CA-1.**
3. **El composer lee la actividad** (§ 2 b): `IProjectRepository` en el constructor, firma `ComposeAsync(tenantId, project, story,
   ct)`, los cuatro llamadores sin `ListActivityAsync`. La prueba del composer y `ProjectBoardWritesHandlerTests` cambian sólo la
   construcción/llamada para compilar. Siguen en verde: las del paso 1, `ProjectBoardWritesHandlerTests` y la red de integración
   (crear historia incluida). **CA-2 (cierre).**
4. **`ProjectStoryLoader`** (§ 2 c) en Get, Update, Move y Delete. Siguen en verde: `AMissingStoryIsNotFoundEvenWithAStaleVersion`,
   `AStoryOutsideTheProjectIs404`, `AnOldVersionIs412`, `AStaleMoveIs412AndAnUnknownColumnIs422`, `AStoryWithTimeCannotBeDeleted`,
   `DeletingAnAddedStoryWithoutTimeRemovesItAndAudits`, `AnOldVersionIs412AndNoIfMatchIs428`. **CA-2 (inicio).**

Cierre del bloque: build de `src/Api`, unitarias de Projects y la red de integración filtrada por `ProjectStoryApiTests` y
`ProjectStoryAddDeleteApiTests`, con salida literal.

### Bloque 2 — Dominio sin nombres del contrato y sonda de usuarios (CA-4, CA-7)

5. **Enum `StoryEditField` en el dominio** (§ 2 d). Prueba primero (RED: no compila): `ProjectStoryTests.EditingRecordsAssignedThenEditedAndTheChangedFields`
   afirma `[Title, Description, Assignee, Epic, DueDate, Criteria]` y el caso de sólo criterios `[Criteria]`; el resto de la prueba
   (filas `Assigned` y `Edited`, ordinales 2 y 3) sin cambio. GREEN: `ProjectStory.Edit` y `Project.EditStory` devuelven el enum en
   su orden, sin `Insert` ni textos. **CA-4.**
6. **Traducción en Application.** Prueba primero: `ProjectStoriesHandlerTests.EachChangedFieldHasItsContractName` (`Theory` con los
   seis pares escritos a mano: `Title`/`"title"` … `Assignee`/`"assigneeMemberId"`, `Epic`/`"epicId"`) y que la lista sale en el
   orden recibido. GREEN: `ProjectStoryEditFields.ContractNames` y el handler la usa al publicar. Sigue en verde, sin tocarla,
   `EditingAuditsTheChangedFieldsWithTheContractNamesInOrder` (paso 1): es la prueba de que la auditoría no cambió. **CA-4.**
7. **La sonda, RED.** `ProjectsUserReferenceProbeTests` (host propio, sin compartir):
   - `TheResponsibleOfAProjectIsRetained`: antes de insertar nada, el responsable no se retiene; con un proyecto suyo
     (`InsertBlankProjectAsync`), sí; un miembro sembrado sin nada en Projects, no.
   - `TheAssigneeOfAStoryIsRetained`: una historia asignada a un miembro (proyecto de cotización guardado por la unidad de trabajo,
     como `ProjectPersistenceTests`) → ese usuario se retiene.
   - `WhoActedOnOrWasNamedInTheActivityIsRetained`: el actor de una fila, el responsable anterior (`from_member_id`) y el nuevo
     (`to_member_id`) de una reasignación, tres miembros distintos y ninguno responsable del proyecto ni de la historia al final
     → los tres se retienen.
   Los miembros salen de `ProjectsQuotationSeed.SeedMemberAsync` (traen `UserId`). RED literal: `Single` no encuentra una sonda con
   `Source == "projects"`.
8. **La sonda, GREEN** (§ 2 e): `ProjectsUserReferenceProbe` y su registro en `ProjectsInfrastructureExtensions`, sin
   `<ProjectReference>` nuevo. Las tres pruebas en verde. **CA-7.**

Cierre del bloque: lo mismo que el bloque 1 más `ProjectsUserReferenceProbeTests`.

### Fuera del trabajo del implementador

- **CA-5 (backfill de `Created`): espera la decisión del owner** (D-1). Si la respuesta es «no», la sesión que cierra la rama lo
  registra en la tarjeta y en el comentario de cierre; si es «sí», va en una tarjeta aparte con su migración (`Up` sólo `INSERT …
  WHERE NOT EXISTS`) y su prueba de migración, revisada por el owner antes del merge.
- **CA-6 (estimador reasignado por Soporte): espera la decisión del owner** (D-2). Cualquier cambio es de Quotations y Bootstrapper
  y va en su tarjeta.
- **CA-3 (`If-Match` a BuildingBlocks): fuera de esta rama** por diseño (§ 2 f); la sesión que despacha crea la tarjeta `Deuda:` con
  el texto de § 2 f.

### Avisos esperados del gate

- Ninguno «Requiere autorización del owner»: no se toca `tests/ArchitectureTests/` ni se agrega un `<ProjectReference>` entre
  módulos.
- La integración que el gate elige es sólo `ProjectsUserReferenceProbeTests` (la única clase de integración cuyo archivo cambia).
  Por eso los dos bloques entregan la red de integración corrida a mano (arriba).

## 7. Atajos prohibidos

- **Cambiar comportamiento al refactorizar:** reordenar las validaciones (por ejemplo, comparar la versión antes de buscar la
  historia, o cargar antes del validador o de `caller.RequireAsync`), cambiar un código de error, o leer la actividad antes del
  `SaveChangesAsync` en los handlers de escritura.
- **Tocar el contrato:** cambiar `StoryActivityDto`, `ProjectStoryDetailDto`, los `changed_fields` de la auditoría (textos u orden)
  o el `ETag`.
- **Borrar, saltar o aflojar pruebas** para que el refactor pase; reescribir una aserción existente salvo las dos de `ProjectStoryTests`
  del paso 5, cuyo caso cambia de texto a enum.
- **Pruebas de caracterización tautológicas:** calcular el `From`/`To` o los nombres esperados con el mismo `switch` o la misma
  tabla que el código; los literales van escritos a mano.
- **Dejar copias:** cargar proyecto e historia a mano en `DeleteProjectStoryHandler`, o dejar algún llamador con
  `ListActivityAsync` + `ComposeAsync`.
- **Volver a meter el contrato en el dominio** por otra puerta: atributos, constantes de texto o un `ToString()` camelCase del enum.
- **Sonda incompleta o por canal lateral:** omitir alguna de las cinco columnas; acotarla a membresías activas
  (`FindActiveMembershipIdAsync`); ponerla en Bootstrapper o con SQL crudo sin motivo; agregar un `<ProjectReference>` explícito a
  Tenancy (dispara el aviso de referencia nueva sin necesidad); probarla con un doble de `IMembershipDirectory` en vez de Postgres.
- **Adelantar decisiones del owner:** escribir el backfill (D-1) o tocar `ProjectEstimationTaskReassignedApplier` (D-2) en esta rama;
  un backfill con `UPDATE` de `activity_count` o `DELETE` en el `Up`.
- **Sacar `ProjectsIfMatch` a BuildingBlocks en esta rama**, solo o con Purchases: deja una copia común a medias que el resto del
  repo no usa, y si se hace después con una semántica distinta (aceptar el 0, por ejemplo) cambia qué `If-Match` acepta Projects.

## 8. Lo que queda al criterio del implementador

- La forma del valor que devuelve el cargador: tupla con nombre o `readonly record struct`.
- Si la sonda consulta una vez por membresía (como Pos) o con `membershipIds.Contains(...)` en una consulta por tabla.
- Los nombres de los miembros sembrados y los textos de las historias en las pruebas nuevas (en español, como las vecinas).
- Si `ProjectStoryEditFields` va al final de `ProjectStories.cs` o en un archivo propio dentro de Application.
- El texto exacto de los resúmenes XML (tuteo), siempre que el de `StoryEditField` diga que su orden es el del contrato y el de la
  sonda liste las cinco columnas y la regla «una columna nueva con id de membresía entra acá».
