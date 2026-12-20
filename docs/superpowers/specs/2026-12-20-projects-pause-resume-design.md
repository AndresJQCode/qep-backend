# Proyectos: pausar y reanudar un proyecto

Tarjeta 567 — `[backend] Proyectos: pausar y reanudar un proyecto`. Rama `feature/projects-pause-resume`, parte de `develop` `08027a3c1`.
Rebanada 6 de 8 de la entrega 2 de Proyectos; se apoya en la rebanada 1
(`docs/superpowers/specs/2026-12-19-projects-from-quotation-design.md`), la 3
(`docs/superpowers/specs/2026-12-19-projects-story-out-of-scope-delete-epics-design.md`), la 4
(`docs/superpowers/specs/2026-12-19-projects-blank-project-design.md`) y la 5
(`docs/superpowers/specs/2026-12-19-projects-optional-phase-design.md`), todas ya en `develop`.

## 1. Qué y por qué

Pedido de la tarjeta, literal:

> 567 - [backend] Proyectos: pausar y reanudar un proyecto
> **Qué y por qué.** Pausar un proyecto congela su tablero (P8): nadie mueve, edita ni crea historias ni registra tiempo hasta reanudarlo.
> Es el estado que la entrega 3 usará para el anticipo vencido. Necesidad: https://trello.com/c/Xz3nDjlk. Rebanada 6 de 8.
> **Prototipo:** https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesas «7 · Lista de proyectos» (filtro «Pausados») y «8 · Tablero del
> proyecto» (estado pausado). (No abras el Design; usa el contrato en texto.)
> **Contrato aprobado por el owner (2026-12-18):** base `/api/v1/tenants/{tenantId}/projects`. Todo propuesto.
> - Rutas: `POST /projects/{id}/pause` (`projects.manage`, `If-Match`): `status` pasa a `Paused`. `POST /projects/{id}/resume`: vuelve a
>   `Active`. `GET /projects/{id}` agrega `pausedAt?` y `pausedByName?`; con `Paused`, `allowedActions` no trae acciones de escritura de
>   historias, épicas ni fases (sólo resume). `GET /projects?status=Paused` filtra los pausados.
> - Errores: 422 `projects.project.paused` en toda escritura de historias, épicas, fases opcionales y (desde la rebanada 7) cronómetro y
>   tiempo sobre un proyecto pausado; 422 `projects.project.already_paused` y `projects.project.not_paused`; 412; 403.
> - No cambia: leer el proyecto, el tablero, el detalle y el alcance cotizado sigue permitido estando pausado.
> **Criterios de aceptación:**
> - CA-1 Con el proyecto pausado, mover, editar, crear o borrar historias, épicas o fases responde 422 `projects.project.paused`; reanudado,
>   vuelven a funcionar.
> - CA-2 `GET /projects?status=Paused` sólo devuelve los pausados.
> - CA-3 Pausar dos veces responde 422 `already_paused`. Auditoría de pausar y reanudar.
> **Fuera de esta rebanada:** pausa automática por anticipo vencido (entrega 3); tiempo (rebanada 7).
> **Habilita:** https://trello.com/c/5eEfY5XH (tarjeta [frontend]). **Decisiones pendientes del owner:** ninguna.

Criterios de aceptación (copiados de la tarjeta):

1. **CA-1.** Con el proyecto pausado, mover, editar, crear o borrar historias, épicas o fases responde 422 `projects.project.paused`;
   reanudado, vuelven a funcionar.
2. **CA-2.** `GET /projects?status=Paused` sólo devuelve los pausados.
3. **CA-3.** Pausar dos veces responde 422 `already_paused`. Auditoría de pausar y reanudar.

Fuera de esta rebanada: pausa automática por anticipo vencido (entrega 3); tiempo (rebanada 7).

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesas «7 · Lista de proyectos» (filtro «Pausados») y «8 · Tablero del proyecto» (estado pausado).
Necesidad: https://trello.com/c/Xz3nDjlk
Evidencia: API

## 2. Diseño

Se desvía del contrato aprobado en: `allowedActions` del tablero suma `Pause` (además de `Resume`); el detalle de una historia también vacía
sus `allowedActions` con el proyecto pausado; `pause` y `resume` responden 200 con el tablero entero; `resume` exige `projects.manage` e
`If-Match` como `pause`. Detalle y motivo en «Desviaciones del contrato», abajo.

Todo vive en `Modules.Projects` (Domain → Application → Infrastructure → Api, más el registro en `Bootstrapper`). **No hay puerto nuevo,
adaptador nuevo ni referencia nueva entre módulos**, y ninguna prueba de `tests/ArchitectureTests/` cambia. **Sí hay migración**: dos
columnas anulables en `projects.projects` (§ «Infraestructura»); su `Up` sólo agrega.

Términos de la tarjeta (mandan sobre el glosario; `docs/glosario.md` todavía no lo tiene y lo escribe `cerrar-rama` en `develop`, no esta
rama):

- **Pausado** (`Paused`): estado del proyecto en que no se mueven historias ni se registra tiempo. — nuevo

Términos que ya existen y se usan: **Proyecto** (`Project`), **Proyecto en blanco** (`Project` con `QuotationId` nulo), **Historia**
(`ProjectStory`, clave HU-n), **Épica** (`ProjectEpic`), **Fase opcional** (`Optional`, en Projects `QuotedPhase`), **Alcance cotizado**
(`QuotedScope`), **Columna** (`StoryColumn`), **Responsable del proyecto** (`ResponsibleMemberId`).

### Dónde vive el estado `Paused`: ya existe

Verificado en `develop` `08027a3c1`:

- `ProjectStatus` (`src/Modules/Projects/Modules.Projects.Domain/Project.cs`) ya tiene `Active` y `Paused`: la rebanada 1 lo puso «para
  leer y filtrar (lector antes que escritor); nadie lo escribe hasta la rebanada de pausar». Esta rebanada es la que lo escribe.
- La columna `projects.projects.status` es texto (`HasConversion<string>().HasMaxLength(16)`), **sin CHECK** (comentario de
  `ConfigureProject`: «agregar un valor después sería una migración de contrato»), y ya hay índice `IX_projects_tenant_status`.
- `GET /projects?status=…` **ya filtra**: `ListProjectsHandler.ParseStatus` acepta los nombres de `ProjectStatus` sin distinguir
  mayúsculas y responde 422 `validation.failed` con la clave `status` a cualquier otro valor; `ProjectRepository.ListAsync` aplica el
  `Where` en SQL. `ProjectsReadApiTests.TheListFiltersByStatusAndSearchesByProjectOrCustomerName` ya prueba `status=Paused` → 0 y
  `status=Archived` → 422. CA-2 no necesita código: necesita la prueba con un proyecto realmente pausado (paso 9).

Lo que falta es **cuándo y quién** pausó (el contrato pide `pausedAt?` y `pausedByName?`). No cabe en un `jsonb` existente (el único es
`quoted_scope`, la foto inmutable del alcance), así que va en dos columnas nuevas.

### Dominio (`Modules.Projects.Domain`)

- `ProjectsErrorCodes.cs` (modificar): `ProjectPaused = "projects.project.paused"`, `AlreadyPaused = "projects.project.already_paused"`,
  `NotPaused = "projects.project.not_paused"`.
- `Project.cs` (modificar):
  - `public DateTimeOffset? PausedAt { get; private set; }` y `public Guid? PausedByMemberId { get; private set; }`: los dos `null` en
    `Active`. `PausedByMemberId` es una membresía (como `ResponsibleMemberId`) y es `null` también si quien pausó no tiene membresía activa
    o si pausa el sistema (la pausa automática de la entrega 3).
  - `public void Pause(Guid? actorMemberId, DateTimeOffset now)`: con `Status == Paused` →
    `ProjectsDomainException(ProjectsErrorCodes.AlreadyPaused, "The project is already paused.")`, sin mapa de campos y sin tocar nada. Si
    no, `Status = Paused`, `PausedAt = now`, `PausedByMemberId = actorMemberId`, `Touch(now)` (la versión sube una vez).
  - `public void Resume(DateTimeOffset now)`: con `Status != Paused` →
    `ProjectsDomainException(ProjectsErrorCodes.NotPaused, "The project is not paused.")`. Si no, `Status = Active`, `PausedAt = null`,
    `PausedByMemberId = null`, `Touch(now)`. El historial de pausas vive en la auditoría, no en el agregado.
  - **El guardián único:** `public void EnsureNotPaused()`: con `Status == Paused` →
    `ProjectsDomainException(ProjectsErrorCodes.ProjectPaused, "The project is paused.")`, sin mapa de campos (el 422 sale con su `code`,
    como `StoryFromQuotedScope`). Es la **primera línea** de cada método del agregado que escribe el tablero, antes de cualquier otra regla
    y antes del «no cambió nada»: `MoveStory`, `EditStory`, `AddStory`, `RemoveStory`, `AddEpic`, `RenameEpic` y `AddOptionalPhase`. Así una
    escritura sin cambios (mover a la misma columna, guardar el mismo nombre) también responde 422 en un proyecto pausado, y ninguna escritura
    del tablero, presente o futura, entra al agregado sin pasar por él. Es público porque Application lo anticipa para fijar el orden de los
    errores (§ Aplicación) y porque la rebanada 7 (cronómetro y tiempo) lo llamará desde sus métodos: el `<summary>` lo dice.
  - `<summary>` de `ProjectStatus`: `Paused` lo escriben `Pause` y `Resume`; con `Paused` el agregado rechaza toda escritura del tablero
    (`EnsureNotPaused`). `<summary>` de `Project`: suma pausar y reanudar.

Lista exhaustiva de escrituras del tablero, verificada en el código (`ProjectsEndpoints.cs`, `ProjectBoardWrites.cs`, `ProjectStories.cs`,
`ProjectOptionalPhases.cs`):

| Ruta | Handler | Método del agregado |
| --- | --- | --- |
| `POST /{id}/stories/{storyId}/move` | `MoveProjectStoryHandler` | `MoveStory` |
| `PUT /{id}/stories/{storyId}` | `UpdateProjectStoryHandler` | `EditStory` |
| `POST /{id}/stories` | `CreateProjectStoryHandler` | `AddStory` |
| `DELETE /{id}/stories/{storyId}` | `DeleteProjectStoryHandler` | `RemoveStory` |
| `POST /{id}/epics` | `CreateProjectEpicHandler` | `AddEpic` |
| `PUT /{id}/epics/{epicId}` | `RenameProjectEpicHandler` | `RenameEpic` |
| `POST /{id}/optional-phases/{phaseId}` | `AddProjectOptionalPhaseHandler` | `AddOptionalPhase` |

No existe hoy ninguna ruta para borrar una épica ni para quitar una fase (sólo se renombra la épica y se agrega la fase): CA-1 se cumple sobre
lo que existe, y una escritura que llegue después pasa por el mismo `EnsureNotPaused`. Quedan **fuera** del guardián, a propósito, las
escrituras que no son del tablero: `CustomerMergeReferences` (SQL de Bootstrapper que cambia `projects.projects.customer_id` al fusionar
clientes, «en cualquier estado», `.claude/rules/sql-entre-modulos.md`) y `ProjectsTenantDataPurger` (borrar la empresa).

### Aplicación (`Modules.Projects.Application`)

**El orden de los errores en las escrituras del tablero.** Hoy cada handler hace permiso (403), validador (422 `validation.failed`),
membresía cuando la pide (403), proyecto y, si aplica, historia o épica (404), versión (412) y después sus reglas propias, algunas antes de
llegar al agregado: el tipo de servicio de `CreateProjectStoryHandler` (422 `story.service_type_not_found`), el responsable elegible de
`UpdateProjectStoryHandler` (422 `story.assignee_not_eligible`), el puerto de tiempo de `DeleteProjectStoryHandler` y el 409
`phase_already_added` de `AddProjectOptionalPhaseHandler`. El 422 `paused` va **justo después del 412 y antes de esas reglas**: es el estado de
todo el proyecto, y una regla de contenido no tiene que responder sobre un tablero congelado (ni gastar la consulta del tipo de servicio o
del directorio de miembros).

Para eso, una sola compuerta en Application, junto a `ProjectVersions` en `ProjectStories.cs`:

```csharp
/// La versión que el cliente leyó (412) y, después, que el proyecto no esté pausado (422 projects.project.paused): el orden de toda
/// escritura del tablero. La regla vive en el agregado (Project.EnsureNotPaused, que cada método de escritura llama primero); acá sólo se
/// anticipa para que el 422 salga antes de las reglas propias de cada handler.
internal static class ProjectBoardWriteGate
{
    public static void Ensure(Project project, long expectedVersion)
    {
        ProjectVersions.Ensure(project, expectedVersion);
        project.EnsureNotPaused();
    }
}
```

Y la usan las siete escrituras, cambiando una línea en cada sitio:

- `ProjectStoryLoader.LoadForWriteAsync` (la comparten `MoveProjectStoryHandler`, `UpdateProjectStoryHandler` y
  `DeleteProjectStoryHandler`): `ProjectVersions.Ensure` → `ProjectBoardWriteGate.Ensure`. Su `<summary>` dice que es la carga para escribir
  el tablero.
- `CreateProjectStoryHandler`, `CreateProjectEpicHandler`, `RenameProjectEpicHandler` y `AddProjectOptionalPhaseHandler`:
  `ProjectVersions.Ensure(project, command.ExpectedVersion)` → `ProjectBoardWriteGate.Ensure(project, command.ExpectedVersion)`. Sus
  `<summary>` suman «422 `paused` después del 412».

`ProjectVersions.Ensure` sigue igual y lo usan sólo `pause` y `resume`, que no pueden pasar por la compuerta (reanudar es justamente escribir
sobre un proyecto pausado). Si alguien escribe mañana una escritura del tablero con `ProjectVersions.Ensure`, el agregado igual responde 422:
sólo cambiaría el orden frente a las reglas del handler.

**Casos de uso nuevos**, en un archivo nuevo `ProjectPause.cs`:

```csharp
public sealed record PauseProjectCommand(Guid TenantId, Guid ProjectId, long ExpectedVersion) : ICommand<ProjectBoardDto>;
public sealed record ResumeProjectCommand(Guid TenantId, Guid ProjectId, long ExpectedVersion) : ICommand<ProjectBoardDto>;
```

`PauseProjectHandler(IExecutionContext, ITenantModules, IClock, IProjectRepository, IProjectsUnitOfWork, IProjectsAuditPublisher,
ProjectsCaller, ProjectBoardComposer)`, en este orden (el de `AddProjectOptionalPhaseHandler`):

1. `ProjectsAuthorization.EnsureAsync(…, ProjectsPermissions.Manage, …)`: otra empresa en la ruta o sin permiso → 403 `authorization.denied`;
   módulo apagado → 403 `tenancy.module_not_enabled`.
2. `projects.FindAsync` o `ProjectsNotFound.Project` (404 `projects.project.not_found`).
3. `ProjectVersions.Ensure(project, command.ExpectedVersion)` (412 `concurrency.conflict`).
4. `var actorMemberId = await caller.FindAsync(…)`: quien pausa sin membresía activa sigue pudiendo y la pausa queda sin `PausedByMemberId`
   (criterio de `AddProjectOptionalPhaseHandler`). No `RequireAsync`: daría un 403 que el contrato no tiene, y la pausa automática de la
   entrega 3 tampoco tiene actor.
5. `project.Pause(actorMemberId, clock.UtcNow)` (422 `already_paused`).
6. Auditoría por `IProjectsAuditPublisher` (no `IAuditRecorder`: su entrada se acumula en `TenancyDbContext` y se perdería sin error, ver el
   `<summary>` de `CreateProjectFromQuotationHandler`): acción `ProjectsAuditActions.ProjectPaused` (`"projects.project.paused"`), recurso
   `ProjectsAuditActions.Resources.Project`, `resourceId` el id del proyecto, `"success"`, campos `["status", "pausedAt", "pausedByMemberId"]`.
7. `unitOfWork.SaveChangesAsync` y `composer.ComposeAsync(…)`: devuelve el tablero entero.

`ResumeProjectHandler(IExecutionContext, ITenantModules, IClock, IProjectRepository, IProjectsUnitOfWork, IProjectsAuditPublisher,
ProjectBoardComposer)`: los mismos pasos 1 a 3, después `project.Resume(clock.UtcNow)` (422 `not_paused`), auditoría
`ProjectsAuditActions.ProjectResumed` (`"projects.project.resumed"`) con los mismos campos, guardar y devolver el tablero. No pide membresía:
reanudar no guarda actor (queda en la auditoría por el sujeto).

**Sin validador** en los dos: no hay cuerpo ni texto libre (el id viaja en la ruta). `ValidationErrorKeys.snapshot.txt` no cambia.

`ProjectsAuditActions.cs` (modificar): `ProjectPaused` y `ProjectResumed`.

**Tablero (`ProjectBoardDtos.cs`, `ProjectReads.cs`):**

```csharp
public sealed record ProjectBoardDto(
    /* … lo de hoy hasta StoriesTotal … */
    DateTimeOffset? PausedAt,
    string? PausedByName,
    IReadOnlyList<AvailableOptionalPhaseDto> AvailableOptionalPhases,
    IReadOnlyList<string> AllowedActions);
```

- `PausedAt` y `PausedByName` viajan **siempre** (el serializador de la API no omite `null`): `null` con `Active`. Con `Paused`, `PausedAt` es
  la fecha de la pausa y `PausedByName` el nombre visible de quien pausó; `null` si se pausó sin membresía (o, desde la entrega 3, por el
  sistema), y `ProjectBoardComposer.NoName` («Sin nombre») si la membresía ya no tiene nombre, como el responsable. El motivo va en el
  `<summary>`: la pantalla dibuja «Pausado por X el …» sin cruzar ids (BFF), y distingue «sin quién» (`null`) de «ya no está» («Sin nombre»).
- `ProjectBoardComposer.ComposeAsync`: suma `project.PausedByMemberId` (si no es `null`) a los ids de la **misma** llamada a
  `FindNamesAsync`; arma los dos campos; pasa el estado a `ProjectBoardActions.For`.
- `ProjectListItemDto` no cambia: ya lleva `Status` por nombre y la lista no pide fecha ni autor de la pausa.

**`allowedActions` (`ProjectStories.cs`):** `ProjectBoardAction` suma `Pause` y `Resume` (al final del enum).

- `ProjectBoardActions.For(IExecutionContext executionContext, ProjectStatus status)`:
  - `Active`: lo de hoy (`MoveStory`, `EditStory` con `projects.work`; `CreateStory`, `CreateEpic`, `RenameEpic`, `AddOptionalPhase` con
    `projects.manage`) y, al final, `Pause` con `projects.manage`.
  - `Paused`: sólo `Resume` con `projects.manage`; sin él, vacía. Ninguna acción de escritura de historias, épicas ni fases.
- `ProjectBoardActions.ForStory(IExecutionContext executionContext, ProjectStatus status, bool canDelete)`: con `Paused`, vacía (ni mover, ni
  editar, ni borrar). `ProjectStoryDetailComposer` pasa `project.Status`, y `CanDeleteAsync` comprueba primero que el proyecto esté `Active`,
  así que con `Paused` no consulta el puerto de tiempo.
- `<summary>` y `<param name="AllowedActions">` de `ProjectBoardDto` y de `ProjectStoryDetailDto`: el estado manda sobre el permiso.

Un proyecto en blanco y uno desde cotización siguen dando **la misma** lista para el mismo usuario (la regla de la rebanada 4): `Pause` y
`Resume` no dependen de cómo nació el proyecto.

### Infraestructura (`Modules.Projects.Infrastructure`)

- `ProjectsDbContext.ConfigureProject` (modificar): `PausedAt` → `paused_at` (`timestamp with time zone`, anulable) y `PausedByMemberId` →
  `paused_by_member_id` (`uuid`, anulable). Sin índice (nadie busca por ellas) y sin CHECK (mismo criterio que `status`).
- Migración nueva `AddProjectPause`, generada con el factory de diseño
  (`dotnet ef migrations add AddProjectPause --project src/Modules/Projects/Modules.Projects.Infrastructure --context ProjectsDbContext -o Persistence/Migrations`):
  - `Up`: **sólo** dos `AddColumn` anulables, sin `defaultValue`, sin `Sql(...)`, sin `UPDATE`. Las filas existentes quedan con `null`, que es
    lo correcto: todas están `Active`. No borra ni pisa nada.
  - `Down`: los dos `DropColumn` (permitido: sólo corre en un rollback manual).
  - Después: `dotnet ef migrations has-pending-model-changes --project src/Modules/Projects/Modules.Projects.Infrastructure --context ProjectsDbContext`
    tiene que decir que no hay cambios.
  - Expand/contract (`.claude/rules/build-y-despliegue.md`): es **aditiva**. Un pod viejo durante el rollout no selecciona las columnas
    nuevas, ya conoce `Paused` (lector antes que escritor) y, al guardar un proyecto, EF sólo escribe las columnas que cambió, así que no
    pisa `status`, `paused_at` ni `paused_by_member_id`. Lo único que un pod viejo no hace es rechazar una escritura del tablero sobre un
    proyecto que un pod nuevo acaba de pausar: ventana de minutos durante el rollout, sin pérdida de datos. Se dice así en el handoff.
- `ProjectsUserReferenceProbe` (modificar): `paused_by_member_id` es una columna con un id de membresía, y su `<summary>` lo exige («Una
  columna nueva con un id de membresía entra acá»): `Projects.AnyAsync(project => project.PausedByMemberId != null &&
  membershipIds.Contains(project.PausedByMemberId.Value))`, y el `<summary>` pasa de cinco a seis columnas.
- La carrera de dos `pause` a la vez la cierra el token de concurrencia de `version` (`DbUpdateConcurrencyException` → 412, rama existente de
  `ProjectsUnitOfWork`). `ProjectsUnitOfWork` y `ProjectsTenantDataPurger` no cambian (no hay tabla nueva).

### API (`ProjectsEndpoints`)

En el grupo `/api/v1/tenants/{tenantId:guid}/projects`:

| Ruta | Política | Handler del endpoint | Produce |
| --- | --- | --- | --- |
| `POST /{id:guid}/pause` | `ProjectsPermissions.Manage` | `PauseAsync(Guid tenantId, Guid id, …)` con `ProjectsIfMatch.RequireVersion(httpContext, "project")` → `Results.Ok(board)` | 200 `ProjectBoardDto`; 403, 404, 412, 422, 428 |
| `POST /{id:guid}/resume` | `ProjectsPermissions.Manage` | `ResumeAsync(Guid tenantId, Guid id, …)` igual | 200 `ProjectBoardDto`; 403, 404, 412, 422, 428 |

Sin cuerpo. `GET /{id:guid}` y `GET /` no cambian de firma.

### Bootstrapper

- `ProjectsRegistration.AddProjectsModule` (modificar): `PauseProjectHandler` y `ResumeProjectHandler` a mano, junto a
  `AddProjectOptionalPhaseHandler`. Sin permiso ni política nuevos (`projects.manage` ya está, con su política), sin adaptador.

### Cronómetro y tiempo: rebanada 7

El contrato ya fija el 422 `projects.project.paused` para el cronómetro y el registro de tiempo, pero esas escrituras no existen todavía
(`ProjectStoryTimeProbe` devuelve siempre `false`: «El registro de tiempo (`TimeEntry`) no existe todavía»). **No se implementa nada de tiempo
aquí.** El `<summary>` de `Project.EnsureNotPaused` y la sección del README dejan escrito que la rebanada 7 llama `EnsureNotPaused` (o la
compuerta) desde cada escritura de tiempo.

### Desviaciones del contrato (se nombran en el comentario de cierre y van a la tarjeta [frontend])

- **`allowedActions` suma `Pause`** (`src/Modules/Projects/Modules.Projects.Application/ProjectStories.cs`, `ProjectBoardActions.For`), con
  `projects.manage` y sólo en `Active`. El contrato nombra sólo resume, pero el frontend saca todos sus botones de `allowedActions` (precedente
  documentado en el spec de la rebanada 5, «Desviaciones del contrato»): sin `Pause`, la pantalla tendría que replicar el permiso y el estado.
  Cambia las listas literales de siete aserciones existentes (§ 5); lo que afirman no cambia.
- **El detalle de una historia también vacía sus `allowedActions` con `Paused`** (`ProjectBoardActions.ForStory`): el contrato lo dice del
  `GET /projects/{id}`, pero el panel de la historia sale del mismo diccionario y ofrecería mover, editar o borrar algo que responde 422.
- **`pause` y `resume` responden 200 con el tablero entero** (`ProjectsEndpoints.cs`). El contrato no fija status ni cuerpo; no crean un
  recurso (no es 201) y la pantalla que pausa es el tablero: repinta estado, `pausedAt`, `pausedByName`, `allowedActions` y la versión nueva
  sin un segundo viaje. Precedente: `PUT /{id}/epics/{epicId}` (200, tablero).
- **`resume` exige `projects.manage` e `If-Match`**, igual que `pause`. El contrato lo escribe sólo en la línea de `pause`; los 412 y 403 de la
  lista de errores no tendrían sentido en `resume` sin ellos.
- **El 412 sale antes que el 422 `paused`, y el 422 `paused` antes que las reglas propias de cada escritura** (409 `phase_already_added`, 422
  `story.service_type_not_found`, `story.assignee_not_eligible`, `story.epic_not_found`, `from_quoted_scope`, `has_time`, `phase_not_optional`).
  El 403 de membresía de crear, editar y mover una historia y el 422 `validation.failed` siguen antes del 404, como hoy.
- **`pausedAt` y `pausedByName` viajan siempre**, `null` en `Active` (el contrato los marca opcionales con `?`); `pausedByName` es `null` cuando
  se pausó sin membresía y «Sin nombre» cuando la membresía ya no tiene nombre.
- **Reanudar borra `pausedAt` y `pausedByMemberId`**: el tablero muestra sólo la pausa vigente; cuándo y quién pausó o reanudó antes queda en
  la auditoría.

### Revisión de migraciones

Una migración nueva, `AddProjectPause`. Su `Up` sólo agrega `paused_at` y `paused_by_member_id`, anulables y sin valor por defecto: no hay
`DELETE`, `TRUNCATE`, `DROP`, `UPDATE` ni conversión de columna. La sesión que cierra lo revisa contra el archivo generado y se lo informa al
owner antes del merge (regla dura de `CLAUDE.md`).

### Decisiones abiertas

Ninguna para el owner. Para la sesión que cierra: la tarjeta [frontend] https://trello.com/c/5eEfY5XH necesita, además del contrato, las
acciones `Pause` y `Resume`, el detalle de historia sin acciones estando pausado, el 200 con el tablero en las dos rutas, el orden de los
errores y que `pausedByName` puede ser `null` o «Sin nombre».

### Alternativas descartadas

- **Camino corto: copiar `if (project.Status == ProjectStatus.Paused) throw …` en cada uno de los siete handlers.** Siete copias de la regla en
  la capa equivocada; la escritura que se olvide pasa sin error. La regla vive una vez en el agregado y la compuerta sólo fija el orden.
- **Sólo el guardián en el agregado, sin la compuerta de Application.** Cumple CA-1, pero el 409 `phase_already_added` y los 422 del tipo de
  servicio y del responsable saldrían antes que `paused` en un tablero congelado, después de consultas que no hacía falta hacer.
- **Un decorador o filtro de endpoint que mire el estado antes del handler.** Patrón nuevo en el repo (los handlers se registran a mano y no hay
  pipeline de decoradores), y tendría que cargar el proyecto dos veces.
- **Guardar la pausa en el `jsonb` `quoted_scope` o en una tabla de historial de pausas.** La foto del alcance es inmutable salvo la fase
  opcional (rebanada 5), y un proyecto en blanco no la tiene; una tabla nueva es más de lo que pide el contrato (el historial ya está en la
  auditoría).
- **`caller.RequireAsync` al pausar.** 403 por falta de membresía que el contrato no tiene; la pausa automática de la entrega 3 tampoco tendrá
  actor.
- **Filtrar `Paused` en el cliente o con un endpoint nuevo.** El filtro ya existe en SQL (`ProjectRepository.ListAsync`) y valida el valor.
- **Dejar `Pause` fuera de `allowedActions`.** La pantalla tendría que conocer el permiso y el estado para pintar el botón.
- **Validador de FluentValidation para `pause`/`resume`.** No hay cuerpo ni texto libre; sería una entrada muerta.

## 3. Código a imitar

| Pieza nueva | Archivo que hace lo mismo |
| --- | --- |
| `Project.Pause`, `Resume`, `EnsureNotPaused`, `PausedAt`, `PausedByMemberId` | `src/Modules/Projects/Modules.Projects.Domain/Project.cs` (`AddOptionalPhase`: falla antes de tocar nada, `Touch`; `RemoveStory`: 422 sin mapa de campos) |
| Códigos 422 nuevos | `src/Modules/Projects/Modules.Projects.Domain/ProjectsErrorCodes.cs` (`PhaseNotOptional`, `StoryFromQuotedScope`) |
| Columnas anulables y su configuración | `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsDbContext.cs` (`ConfigureProject`: `QuotationId`, `QuotationNumber`) |
| Migración `AddProjectPause` | `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/Migrations/20261219141406_AddStoryNumberCounter.cs` (`AddColumn` en `projects.projects`, sin la parte de `Sql`) |
| Columna de membresía en la sonda | `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsUserReferenceProbe.cs` (`AssigneeMemberId`, anulable) |
| `ProjectBoardWriteGate` | `src/Modules/Projects/Modules.Projects.Application/ProjectStories.cs` (`ProjectVersions`), `src/Modules/Projects/Modules.Projects.Application/ProjectStoryLoader.cs` (`LoadForWriteAsync`) |
| `PauseProjectHandler`, `ResumeProjectHandler` | `src/Modules/Projects/Modules.Projects.Application/ProjectOptionalPhases.cs` (`AddProjectOptionalPhaseHandler`: `caller.FindAsync`, auditoría, tablero) |
| `PausedAt`, `PausedByName` en el tablero | `src/Modules/Projects/Modules.Projects.Application/ProjectReads.cs` (`ProjectBoardComposer`: `ResponsibleName` con `NoName`), `src/Modules/Projects/Modules.Projects.Application/ProjectBoardDtos.cs` |
| Acciones `Pause` y `Resume` | `src/Modules/Projects/Modules.Projects.Application/ProjectStories.cs` (`ProjectBoardActions.For`, `ForStory`) |
| Endpoints con `If-Match` y 200 con tablero | `src/Modules/Projects/Modules.Projects.Api/ProjectsEndpoints.cs` (`RenameEpicAsync`) |
| Registro de los handlers | `src/Bootstrapper/Registration/ProjectsRegistration.cs` (`AddProjectOptionalPhaseHandler`) |
| Pruebas de dominio | `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectTests.cs` |
| Pruebas de handlers con dobles | `tests/Modules/Projects/Modules.Projects.UnitTests/AddProjectOptionalPhaseHandlerTests.cs`, `ProjectBoardWritesHandlerTests.cs`, `ProjectStoriesHandlerTests.cs`, `ProjectsTestDoubles.cs` |
| Pruebas del compositor y de las acciones | `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectReadsHandlerTests.cs`, `ProjectStoryDetailComposerTests.cs` |
| Pruebas de integración con tablero abierto, `If-Match`, evidencia y carrera | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectOptionalPhasesApiTests.cs`, `ProjectStoryAddDeleteApiTests.cs` (`OpenedBoard`) |
| Filtro de la lista | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsReadApiTests.cs` (`TheListFiltersByStatusAndSearchesByProjectOrCustomerName`) |
| Retención por la sonda | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsUserReferenceProbeTests.cs` (`TheAssigneeOfAStoryIsRetained`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «IMPORTANTE: el `Up` de una migración nunca borra datos»: `AddProjectPause` sólo agrega columnas anulables; la sesión que cierra
  revisa el `Up` y se lo informa al owner antes del merge (§ 2, «Revisión de migraciones»).
- `CLAUDE.md`, «Aislamiento de tenant, doble capa»: política `ProjectsPermissions.Manage` en las dos rutas y `ProjectsAuthorization.EnsureAsync`
  en cada handler; otra empresa en la ruta es **403, nunca 404**. `IProjectRepository.FindAsync` ya recibe `tenantId`.
- `CLAUDE.md`, «Un permiso nuevo necesita dos mitades»: no hay permiso nuevo; `projects.manage` y su política en
  `src/Bootstrapper/Registration/ProjectsRegistration.cs` ya existen.
- `CLAUDE.md`, «Las APIs se construyen como backend for frontend»: las dos rutas devuelven el tablero entero; `pausedAt` y `pausedByName` viajan
  siempre y resueltos; `allowedActions` lleva `Pause`/`Resume` para que la pantalla no replique permiso ni estado; el motivo va en el
  `<summary>` de cada DTO.
- `CLAUDE.md`, «Ningún status HTTP se arma a mano en un handler»: 404 `ResourceNotFoundException`, 412 `RequestConcurrencyException`, 422
  `ProjectsDomainException`, 428 `PreconditionRequiredException`; el mapeo es de `src/Api/ApiExceptionHandler.cs`. «Un caso de uso con texto
  libre lleva validador»: no hay texto libre (§ 2).
- `CLAUDE.md`, «Auditoría y outbox en la misma transacción»: `IProjectsAuditPublisher` en el mismo `SaveChanges`; las pruebas afirman la fila
  de auditoría, no sólo el 200.
- `CLAUDE.md`, «Convenciones del backend» y `tests/ArchitectureTests/ArchitectureTests/ProjectsLayerTests.cs`: ninguna referencia nueva;
  ninguna prueba de arquitectura cambia.
- `CLAUDE.md`, «La autoridad es el código»: los `<summary>` de `ProjectStatus`, `Project`, `ProjectStoryLoader`, los handlers de escritura,
  `ProjectBoardDto`, `ProjectStoryDetailDto` y `ProjectsUserReferenceProbe` se corrigen para decir lo que el código hace ahora.
- `CLAUDE.md`, «No inventar»: los códigos, rutas y campos son los del contrato; lo que el contrato no fija está en «Desviaciones del contrato».
- `CLAUDE.md`, «`docs/estado.md` se actualiza en `develop`, al mergear»: la rama no lo toca, ni el glosario (lo escribe `cerrar-rama`).
- `CLAUDE.md`, «Cómo se escriben los mensajes» y «Edita los `.cs` con la herramienta de edición»: no hay textos visibles nuevos en español;
  los `<summary>` tutean y sin mojibake.
- `.claude/rules/build-y-despliegue.md`, «Toda migración es expand/contract» y «Las migraciones se generan con el factory de diseño»: la
  migración es aditiva y se genera con `dotnet ef migrations add … --context ProjectsDbContext` (§ 2, Infraestructura).
- `.claude/rules/pruebas-y-entorno-local.md`, «La lógica nueva se prueba con pruebas unitarias o de contrato»: las reglas de pausa, la
  compuerta, el orden y las acciones van en `*.UnitTests`; integración sólo para HTTP, base y sonda.
- `.claude/rules/pruebas-y-entorno-local.md`, «El stub de desarrollo concede sólo los permisos de tenancy»: cada cliente pide `projects.*` por
  `X-Permissions` (los helpers del harness ya lo hacen). La pausa se atribuye por membresía: el cliente que pausa es
  `CreateManagerMemberClient(factory, Members.Lead)` («Lina Líder»).
- `.claude/rules/pruebas-y-entorno-local.md`, «Endurecer una regla de dominio rompe las pruebas de integración que arman el cuerpo a mano»:
  ninguna prueba existente pausa un proyecto, así que ninguna escritura existente debería cambiar de respuesta; el implementador lo comprueba
  corriendo las clases de integración de Proyectos que escriben el tablero (paso 8).
- `.claude/rules/sql-entre-modulos.md`: `CustomerMergeReferences` sigue escribiendo `projects.projects.customer_id` en cualquier estado; no cambia
  ninguna columna que lea o escriba otro módulo.
- `.claude/rules/tenancy-y-servicios.md` (borrar una empresa): no hay tabla nueva; `ProjectsTenantDataPurger` no cambia.
- `ProjectsUserReferenceProbe` (`<summary>`): «Una columna nueva con un id de membresía entra acá» (§ 2, Infraestructura).

## 5. Archivos

Dominio (`src/Modules/Projects/Modules.Projects.Domain/`):

- `ProjectsErrorCodes.cs` (modificar): `ProjectPaused`, `AlreadyPaused`, `NotPaused`.
- `Project.cs` (modificar): `PausedAt`, `PausedByMemberId`, `Pause`, `Resume`, `EnsureNotPaused` como primera línea de las siete escrituras del
  tablero, `<summary>` de `ProjectStatus` y de `Project`.

Aplicación (`src/Modules/Projects/Modules.Projects.Application/`):

- `ProjectPause.cs` (nuevo): `PauseProjectCommand`, `ResumeProjectCommand`, `PauseProjectHandler`, `ResumeProjectHandler`.
- `ProjectStories.cs` (modificar): `ProjectBoardWriteGate`; `ProjectBoardAction.Pause`/`Resume`; `ProjectBoardActions.For` y `ForStory` con el
  estado; `ProjectStoryDetailComposer` pasa el estado y `CanDeleteAsync` no consulta el tiempo con `Paused`; `CreateProjectStoryHandler`,
  `UpdateProjectStoryHandler` y `MoveProjectStoryHandler` (sus `<summary>`).
- `ProjectStoryLoader.cs` (modificar): `LoadForWriteAsync` usa `ProjectBoardWriteGate.Ensure`.
- `ProjectBoardWrites.cs` (modificar): `CreateProjectEpicHandler` y `RenameProjectEpicHandler` usan la compuerta; `<summary>` de los tres
  handlers.
- `ProjectOptionalPhases.cs` (modificar): `AddProjectOptionalPhaseHandler` usa la compuerta; `<summary>`.
- `ProjectBoardDtos.cs` (modificar): `ProjectBoardDto.PausedAt` y `PausedByName`, `<summary>` y `<param name="AllowedActions">`.
- `ProjectStoryDtos.cs` (modificar): `<summary>` de `ProjectStoryDetailDto` sobre `allowedActions` con `Paused`.
- `ProjectReads.cs` (modificar): `ProjectBoardComposer` arma `PausedAt`, `PausedByName` y pasa el estado a las acciones.
- `ProjectsAuditActions.cs` (modificar): `ProjectPaused`, `ProjectResumed`.

Infraestructura (`src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/`):

- `ProjectsDbContext.cs` (modificar): `paused_at` y `paused_by_member_id`.
- `Migrations/<timestamp>_AddProjectPause.cs` y `.Designer.cs` (nuevos, generados): dos `AddColumn` anulables en el `Up`, dos `DropColumn` en el
  `Down`.
- `Migrations/ProjectsDbContextModelSnapshot.cs` (modificar, generado).
- `ProjectsUserReferenceProbe.cs` (modificar): `PausedByMemberId` y el `<summary>` con seis columnas.

API: `src/Modules/Projects/Modules.Projects.Api/ProjectsEndpoints.cs` (modificar): `POST /{id:guid}/pause` y `POST /{id:guid}/resume`.

Bootstrapper: `src/Bootstrapper/Registration/ProjectsRegistration.cs` (modificar): los dos handlers.

Pruebas:

- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectTests.cs` (modificar): pausar, reanudar y el guardián en las siete escrituras.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectPauseHandlerTests.cs` (nuevo): orden de errores, auditoría, pausa sin membresía,
  tablero devuelto.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectBoardWritesHandlerTests.cs` (modificar): 422 `paused` en crear y borrar historia y
  en crear y renombrar épica, con el orden frente al 412 y al tipo de servicio.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectStoriesHandlerTests.cs` (modificar): 422 `paused` en editar y mover, con el orden
  frente al 412 y al responsable elegible.
- `tests/Modules/Projects/Modules.Projects.UnitTests/AddProjectOptionalPhaseHandlerTests.cs` (modificar): 422 `paused` antes del 409.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectReadsHandlerTests.cs` (modificar): `pausedAt`, `pausedByName` y `allowedActions`
  del tablero según estado y permiso.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectStoryDetailComposerTests.cs` (modificar): detalle sin acciones con `Paused`.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectPauseApiTests.cs` (nuevo): las dos rutas, el tablero pausado, las siete
  escrituras con 422, reanudar, la lista filtrada, los errores, la carrera y la evidencia.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsUserReferenceProbeTests.cs` (modificar): quien pausó retiene al usuario.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsReadApiTests.cs` (modificar): las listas literales de `allowedActions` del
  gerente suman `"Pause"` (líneas 197, 224 y 226 de hoy).
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsFromQuotationApiTests.cs` (modificar): la lista del gerente (línea 143).
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsBlankApiTests.cs` (modificar): las listas literales (líneas 73 y 293); la
  igualdad con el tablero desde cotización (línea 294) no cambia y sigue en verde.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectOptionalPhasesApiTests.cs` (modificar): la lista del gerente (línea 53).

Documentación: `README.md` (modificar: sección «Proyectos (pausar y reanudar)» después de «Proyectos (agregar después una fase opcional)»).
`docs/glosario.md` y `docs/estado.md` no se tocan en la rama.

## 6. Pasos

Tres bloques, un implementador por bloque, un commit por paso (conventional commits en inglés). RED antes que GREEN con evidencia literal de
ambos; un RED que falla por compilación se evidencia con la salida del build. Las de integración se corren filtradas por clase, una a la vez:
`dotnet test tests/Modules/Projects/Modules.Projects.IntegrationTests --filter "FullyQualifiedName~<Clase>"` (en Windows, más
`-e DOCKER_HOST=npipe://./pipe/kiri`). El implementador **no** corre el gate.

Datos de seed (inventados, fijos, los de `ProjectsQuotationSeed`; ninguno real): miembros «Lina Líder» (`admin`, `Members.Lead`), «Walter
Trabajador» (sólo `projects.work`, `Members.Worker`), «Ada Asesora», «Sara Suspendida»; el cliente «Verde Esencial S.A.S.»; la cotización
aprobada «Portal de pacientes» (`SetUpApprovedAsync`) con «Descubrimiento» (obligatoria), «App móvil» (opcional, aceptada) e «Integraciones»
(opcional, no aceptada, `IntegrationsPhase`). El proyecto desde esa cotización (`OpenedBoard.OpenAsync`) tiene épicas «Descubrimiento» y
«App móvil» e historias `HU-1`…`HU-4`, `version` 1. Proyecto en blanco: «Mantenimiento del portal» (`CreateBlankProjectAsync`).

Archivos de evidencia esperados en `TestResults/evidencia/` (los deja `ProjectsApiHarness.SendAsync(…, evidenceFile:)`, que llama
`ApiEvidence.WriteAsync`; sólo datos de seed):

| Archivo | Prueba que lo deja |
| --- | --- |
| `projects_pause.json` | `ProjectPauseApiTests.PausingReturnsThePausedBoardWithWhoAndWhen` |
| `projects_board_paused.json` | `ProjectPauseApiTests.APausedProjectStillReadsAndOffersOnlyResume` |
| `projects_paused_move_story.json` | `ProjectPauseApiTests.EveryStoryWriteOnAPausedProjectIs422Paused` |
| `projects_paused_create_story.json` | `ProjectPauseApiTests.EveryStoryWriteOnAPausedProjectIs422Paused` |
| `projects_paused_create_epic.json` | `ProjectPauseApiTests.EveryEpicAndPhaseWriteOnAPausedProjectIs422Paused` |
| `projects_paused_add_optional_phase.json` | `ProjectPauseApiTests.EveryEpicAndPhaseWriteOnAPausedProjectIs422Paused` |
| `projects_resume.json` | `ProjectPauseApiTests.ResumingReopensEveryBoardWrite` |
| `projects_pause_already_paused.json` | `ProjectPauseApiTests.PausingTwiceIs422AlreadyPausedAndResumingAnActiveProjectIs422NotPaused` |
| `projects_resume_not_paused.json` | `ProjectPauseApiTests.PausingTwiceIs422AlreadyPausedAndResumingAnActiveProjectIs422NotPaused` |
| `projects_pause_forbidden.json` | `ProjectPauseApiTests.WithoutProjectsManagePauseAndResumeAre403` |
| `projects_pause_stale_version.json` | `ProjectPauseApiTests.AStaleIfMatchIs412AMissingOneIs428AndAnUnknownProjectIs404` |
| `projects_list_paused.json` | `ProjectPauseApiTests.TheListFilteredByPausedReturnsOnlyThePausedProjects` |

### Bloque 1 — dominio y persistencia

**Paso 1 — pausar y reanudar en el agregado (CA-3).** Pruebas primero, unitarias en `ProjectTests` (proyecto desde el alcance del seed,
`Now` y `later = Now.AddDays(1)`):

- `PausingAnActiveProjectRecordsWhenAndWhoAndBumpsTheVersion`: `Pause(lina, later)` → `Status == Paused`, `PausedAt == later`,
  `PausedByMemberId == lina`, `Version` 2, `UpdatedAt == later`; épicas, historias y `PullActivity()` sin cambios (la pausa no deja actividad
  de historia).
- `APauseWithoutActorLeavesNoPauser`: `Pause(null, later)` → `PausedByMemberId` `null`, `PausedAt == later`.
- `PausingAPausedProjectIs422AlreadyPaused`: segundo `Pause` → `ProjectsDomainException` con `Code == "projects.project.already_paused"`;
  `Version`, `PausedAt` y `PausedByMemberId` siguen siendo los de la primera pausa.
- `ResumingClearsThePauseAndBumpsTheVersion`: `Pause` y después `Resume(later.AddHours(1))` → `Status == Active`, `PausedAt` y
  `PausedByMemberId` `null`, `Version` 3.
- `ResumingAnActiveProjectIs422NotPaused`: `Resume` sobre uno activo → `Code == "projects.project.not_paused"`; `Version` 1.

RED: no compila (`Pause`, `Resume`, `PausedAt`). Cambio: `ProjectsErrorCodes` (los tres códigos), `PausedAt`, `PausedByMemberId`, `Pause`,
`Resume`, `<summary>` de `ProjectStatus`.

**Paso 2 — el guardián en las siete escrituras del agregado (CA-1).** Pruebas primero, en `ProjectTests` (proyecto del seed pausado con
`Pause(lina, later)`, `PullActivity()` vaciada; una historia agregada antes de pausar para poder borrarla):

- `EveryBoardWriteOnAPausedProjectIs422PausedAndChangesNothing`: `MoveStory(HU-1, InProgress)`, `MoveStory(HU-1, ToDo)` (la misma columna),
  `EditStory(HU-1, …)` con un título nuevo, `AddStory("Soporte posterior", …)`, `RemoveStory(<la agregada>, false, …)`, `AddEpic("Soporte")`,
  `RenameEpic(Descubrimiento, "Descubrimiento")` (el mismo nombre) y `AddOptionalPhase(IntegrationsPhase, …)` → cada una
  `ProjectsDomainException` con `Code == "projects.project.paused"`; al final `Version` 2, las mismas épicas e historias (claves, títulos,
  columnas), `LastStoryNumber` igual, `AvailableOptionalPhases` sigue con «Integraciones» y `PullActivity()` vacía.
- `AfterResumingEveryBoardWriteWorksAgain`: `Resume` y después las mismas escrituras (con cambios reales) → ninguna lanza; `HU-1` en
  `InProgress`, la épica nueva y «Integraciones» están, la historia agregada se borró.

RED: las dos fallan por aserción (las escrituras pasan sobre el proyecto pausado). Cambio: `EnsureNotPaused` y su llamada como primera línea de
`MoveStory`, `EditStory`, `AddStory`, `RemoveStory`, `AddEpic`, `RenameEpic` y `AddOptionalPhase`; `<summary>` de `Project` y de
`EnsureNotPaused` (incluida la nota de la rebanada 7). Las pruebas existentes de `ProjectTests` siguen verdes.

**Paso 3 — columnas, migración y sonda.** Prueba primero, integración en `ProjectsUserReferenceProbeTests`:

- `WhoPausedAProjectIsRetained`: como las vecinas (cada columna aislada, por SQL), un proyecto cuyo único vínculo con la membresía del usuario
  es `paused_by_member_id` → `HasReferencesAsync` verdadero; con `paused_by_member_id` en `NULL`, falso.

RED: la columna no existe (`42703`, salida de la prueba). Cambio: `ConfigureProject` con `paused_at` y `paused_by_member_id`; `dotnet ef
migrations add AddProjectPause …` (§ 2); revisar a mano que el `Up` sólo tenga los dos `AddColumn` anulables; `has-pending-model-changes` sin
cambios; `ProjectsUserReferenceProbe` con `PausedByMemberId` y su `<summary>`. La clase `ProjectsMigrationTests` sigue verde (filtrada).

### Bloque 2 — aplicación

**Paso 4 — la compuerta en las siete escrituras (CA-1, orden de errores).** Pruebas primero, unitarias con los dobles de las vecinas, cada una
con el proyecto guardado en el doble ya pausado (`project.Pause(…)` antes de `_projects.Add`):

- En `ProjectBoardWritesHandlerTests`:
  - `CreatingAStoryOnAPausedProjectIs422PausedBeforeTheServiceTypeLookup`: tipo de servicio archivado y proyecto pausado →
    `ProjectsDomainException` `projects.project.paused` (no `story.service_type_not_found`); nada guardado ni auditado.
  - `DeletingAStoryOnAPausedProjectIs422Paused`, `CreatingAnEpicOnAPausedProjectIs422Paused`, `RenamingAnEpicOnAPausedProjectIs422Paused`:
    el mismo código; nada guardado ni auditado.
  - `AStaleVersionOnAPausedProjectIs412`: crear épica con versión esperada 1 sobre el proyecto pausado (versión 2) →
    `RequestConcurrencyException` `concurrency.conflict`.
- En `ProjectStoriesHandlerTests`:
  - `EditingAStoryOnAPausedProjectIs422PausedBeforeTheAssigneeCheck`: responsable no elegible y proyecto pausado → `projects.project.paused`
    (no `story.assignee_not_eligible`); nada guardado ni auditado.
  - `MovingAStoryOnAPausedProjectIs422Paused`: también a la misma columna; nada guardado ni auditado.
- En `AddProjectOptionalPhaseHandlerTests`:
  - `AddingAPhaseToAPausedProjectIs422PausedBeforeThe409`: «App móvil» (ya aceptada) sobre el proyecto pausado → `projects.project.paused`
    (no `phase_already_added`).

RED: las de crear historia, editar historia y fase fallan con la excepción equivocada (el 422 del tipo, el del responsable, el 409); las demás
pueden pasar ya por el guardián del agregado: el reporte lo dice así, y su rojo de control es comentar `EnsureNotPaused` en el agregado (no se
commitea). Cambio: `ProjectBoardWriteGate` en `ProjectStories.cs`, `ProjectStoryLoader.LoadForWriteAsync` y los cuatro handlers que llamaban
`ProjectVersions.Ensure`; sus `<summary>`.

**Paso 5 — los casos de uso de pausar y reanudar (CA-3).** Pruebas primero, unitarias en `ProjectPauseHandlerTests` con
`FakeProjectRepository`, `FakeProjectsUnitOfWork`, `FakeProjectsAuditPublisher`, `FakeProjectsMemberDirectory` y `FakeMembershipDirectory`
(para `ProjectsCaller`), como `AddProjectOptionalPhaseHandlerTests`:

- `PausingSavesAuditsAndReturnsThePausedBoard`: contexto con `projects.manage`, `FakeMembershipDirectory(lina)`, nombre «Lina Líder» en el
  directorio, versión 1 → DTO con `Status` `"Paused"`, `Version` 2, `PausedAt == Now`, `PausedByName` «Lina Líder», `AllowedActions`
  `["Resume"]`; una entrada de auditoría `projects.project.paused`, recurso `project`, `resourceId` el id del proyecto, campos
  `["status", "pausedAt", "pausedByMemberId"]`; un guardado.
- `ACallerWithoutMembershipStillPausesWithoutPauser`: `FakeMembershipDirectory(null)` → se pausa, `PausedByName` `null`.
- `PausingTwiceIs422AlreadyPaused`: proyecto ya pausado en el doble → `projects.project.already_paused`; nada guardado ni auditado.
- `ResumingSavesAuditsAndReturnsTheActiveBoard`: proyecto pausado (versión 2) → DTO `"Active"`, `Version` 3, `PausedAt` y `PausedByName`
  `null`, `AllowedActions` con `"Pause"` al final; auditoría `projects.project.resumed` con los mismos campos.
- `ResumingAnActiveProjectIs422NotPaused`: → `projects.project.not_paused`; nada guardado ni auditado.
- `WithoutProjectsManagePauseAndResumeAreForbidden`: sólo `projects.read` + `projects.work` → `RequestForbiddenException`
  `authorization.denied` en los dos.
- `AnUnknownProjectIs404AndAStaleVersionIs412`: → `ResourceNotFoundException` `projects.project.not_found`; versión esperada 2 con el proyecto
  en 1 → `RequestConcurrencyException`, aunque ya esté pausado (el 412 va antes del 422).

RED: no compila (`PauseProjectHandler`). Cambio: `ProjectPause.cs`, `ProjectsAuditActions.ProjectPaused`/`ProjectResumed`, y lo mínimo del
DTO para compilar (los dos campos; el compositor los llena en el paso 6).

**Paso 6 — el tablero y el detalle muestran la pausa.** Pruebas primero, unitarias:

- En `ProjectReadsHandlerTests`:
  - `TheBoardOfAnActiveProjectHasNoPauseAndOffersPause`: `GetProjectHandler` con `projects.read` + `projects.work` + `projects.manage` →
    `PausedAt` y `PausedByName` `null`; `AllowedActions` exactamente `["MoveStory", "EditStory", "CreateStory", "CreateEpic", "RenameEpic",
    "AddOptionalPhase", "Pause"]`.
  - `ThePausedBoardShowsWhoAndWhenAndOffersOnlyResume`: proyecto pausado por Lina con `Now` → `PausedAt == Now`, `PausedByName` «Lina Líder»;
    con los tres permisos, `AllowedActions` `["Resume"]`; con `projects.read` + `projects.work`, `[]`; con sólo `projects.read`, `[]`.
  - `APauserWithoutNameShowsSinNombre`: el directorio no trae el nombre de quien pausó → `PausedByName` «Sin nombre».
- En `ProjectStoryDetailComposerTests`:
  - `TheStoryOfAPausedProjectOffersNoAction`: proyecto pausado, historia agregada sin tiempo, contexto con los tres permisos →
    `AllowedActions` `[]`; el mismo proyecto reanudado → `["MoveStory", "EditStory", "DeleteStory"]`.

RED: aserción (`AllowedActions` sin `Pause`/con escrituras; `PausedAt` `null`). Cambio: `ProjectBoardAction.Pause`/`Resume`,
`ProjectBoardActions.For(context, status)` y `ForStory(context, status, canDelete)`, `ProjectBoardComposer` (nombre en la misma llamada a
`FindNamesAsync`), `ProjectStoryDetailComposer` y `CanDeleteAsync`, `<summary>` y `<param>` de `ProjectBoardDto` y `ProjectStoryDetailDto`.

### Bloque 3 — API, integración y documentación

**Paso 7 — las rutas `pause` y `resume` y el tablero pausado (CA-3 auditoría).** Pruebas primero, integración en `ProjectPauseApiTests`
(tablero abierto con `OpenedBoard.OpenAsync`; Lina con `CreateManagerMemberClient(factory, opened.Setup.Members.Lead)`):

- `PausingReturnsThePausedBoardWithWhoAndWhen`: `POST {BoardUrl}/pause` con `If-Match: "1"` y sin cuerpo → 200; `status` `"Paused"`,
  `version` 2, `pausedAt` entre el instante antes y después de la petición, `pausedByName` «Lina Líder», `allowedActions` `["Resume"]`; `GET`
  del tablero devuelve lo mismo; `CountAuditEntriesAsync(factory, "projects.project.paused", id)` es 1. Deja **`projects_pause.json`**.
- `APausedProjectStillReadsAndOffersOnlyResume`: con el proyecto pausado, `GET` del tablero con `CreateManager` → `allowedActions`
  `["Resume"]` (deja **`projects_board_paused.json`**); con `CreateReader` y con `CreateWorkerClient(Walter)` → `[]`;
  `GET {BoardUrl}/quoted-scope` → 200 con las tres fases; `GET {StoryUrl("HU-1")}` con Walter → 200 y `allowedActions` `[]`; la lista
  (`GET /projects`) trae la fila con `status` `"Paused"`.
- Las listas literales de `allowedActions` del gerente en `ProjectsReadApiTests` (197, 224, 226), `ProjectsFromQuotationApiTests` (143),
  `ProjectsBlankApiTests` (73, 293) y `ProjectOptionalPhasesApiTests` (53) suman `"Pause"` al final; `ProjectsBlankApiTests` línea 294 queda igual
  y en verde.

RED: 404/405 de la ruta y las listas sin `"Pause"` (salida de las pruebas). Cambio: las dos rutas en `ProjectsEndpoints.cs` y el registro de los
dos handlers en `ProjectsRegistration.cs`.

**Paso 8 — toda escritura del tablero pausado responde 422 y reanudar la reabre (CA-1).** Pruebas primero, en `ProjectPauseApiTests`:

- `EveryStoryWriteOnAPausedProjectIs422Paused`: Lina agrega una historia fuera del alcance (`version` 2, para tener qué borrar) y pausa con
  `If-Match: "2"` (`version` 3). Con cuerpos válidos e `If-Match: "3"`: mover `HU-1` a `InProgress` con Walter
  (deja **`projects_paused_move_story.json`**), editar `HU-1` con Walter (título nuevo, `criteria` `[]`), crear la historia «Soporte posterior»
  con Lina y el tipo de servicio del seed (deja **`projects_paused_create_story.json`**) y borrar la historia agregada con Lina → cada una 422
  con `code` `projects.project.paused`. El tablero sigue igual: mismas claves, `HU-1` en `ToDo`, `version` 3; ninguna entrada de
  auditoría `projects.story.moved`, `updated` ni `deleted`, y una sola `projects.story.created` (la de antes de pausar).
- `EveryEpicAndPhaseWriteOnAPausedProjectIs422Paused`: Lina pausa con `If-Match: "1"` (`version` 2); con `If-Match: "2"`, crear la épica
  «Soporte» (deja **`projects_paused_create_epic.json`**), renombrar
  «Descubrimiento» a «Descubrimiento y talleres» y agregar «Integraciones» (deja **`projects_paused_add_optional_phase.json`**) → 422
  `projects.project.paused`; épicas y `availableOptionalPhases` sin cambio.
- `ResumingReopensEveryBoardWrite`: Lina pausa con `If-Match: "1"` (`version` 2); `POST {BoardUrl}/resume` con `If-Match: "2"` → 200, `status` `"Active"`, `pausedAt` y `pausedByName` `null`,
  `version` 3, `allowedActions` del gerente con `"Pause"` al final (deja **`projects_resume.json`**); `CountAuditEntriesAsync(…,
  "projects.project.resumed", id)` es 1. Después las siete escrituras, encadenando la versión que devuelve cada una: mover `HU-1`, editarla,
  crear una historia, borrarla, crear una épica, renombrarla y agregar «Integraciones» → cada una con su status de éxito de hoy (200 o 201).

RED: si pasan a la primera (la regla es la de los pasos 2 y 4 y las rutas las del 7), el reporte lo dice así: el rojo de esta lógica es el de
esos pasos, y aquí son pruebas del contrato por HTTP; su rojo de control es quitar la llamada a `EnsureNotPaused` de `MoveStory` (no se
commitea). Después, el implementador corre filtradas las clases que escriben el tablero (`ProjectEpicsApiTests`, `ProjectStoryApiTests`,
`ProjectStoryAddDeleteApiTests`, `ProjectOptionalPhasesApiTests`): siguen verdes.

**Paso 9 — la lista filtrada, los errores y la carrera (CA-2, CA-3).** Pruebas primero, en `ProjectPauseApiTests`:

- `TheListFilteredByPausedReturnsOnlyThePausedProjects`: el proyecto desde cotización y uno en blanco por `CreateBlankProjectAsync`; se pausa
  sólo el de la cotización → `GET /projects?status=Paused` trae exactamente una fila, ese id, con `status` `"Paused"` (deja
  **`projects_list_paused.json`**); `?status=Active` trae sólo el en blanco; sin filtro, los dos; `?status=paused` (minúsculas) igual que
  `Paused`. Tras reanudarlo, `?status=Paused` trae `[]`.
- `PausingTwiceIs422AlreadyPausedAndResumingAnActiveProjectIs422NotPaused`: segundo `pause` con `If-Match: "2"` → 422
  `projects.project.already_paused` (deja **`projects_pause_already_paused.json`**), `version` sigue en 2 y una sola entrada
  `projects.project.paused`; `resume` sobre un proyecto activo con `If-Match: "1"` → 422 `projects.project.not_paused` (deja
  **`projects_resume_not_paused.json`**), ninguna entrada `projects.project.resumed`.
- `WithoutProjectsManagePauseAndResumeAre403`: Walter → 403 `authorization.denied` en `pause` (deja **`projects_pause_forbidden.json`**) y en
  `resume`; el gerente con la ruta `/tenants/{OtherTenantId}/projects/{id}/pause` → 403. El proyecto sigue `Active`.
- `AStaleIfMatchIs412AMissingOneIs428AndAnUnknownProjectIs404`: `pause` con `If-Match: "2"` y el proyecto en 1 → 412 `concurrency.conflict`
  (deja **`projects_pause_stale_version.json`**); sin `If-Match` → 428 `precondition.if_match_required`; un proyecto inventado con
  `If-Match: "1"` → 404 `projects.project.not_found`.
- `TwoPausesAtOnceLeaveOnePause`: dos `pause` con `If-Match: "1"` en `Task.WhenAll` → status `{200, 412}`; el tablero `Paused`, `version` 2, una
  sola entrada `projects.project.paused`.

RED: si pasan a la primera (el filtro existe desde la rebanada 1 y los errores son los de los pasos 1 y 5), el reporte lo dice así; su rojo de
control es quitar el `Where` de estado en `ProjectRepository.ListAsync` (no se commitea). Cambio: el que haga falta, en su capa.

**Paso 10 — documentación.** `dotnet test tests/ArchitectureTests --filter
"FullyQualifiedName~ProjectsLayerTests|FullyQualifiedName~ValidationErrorKey"` en verde sin tocar ninguna prueba de arquitectura (si alguna pide
un cambio, el diseño está mal: se para y se revisa). README, sección «Proyectos (pausar y reanudar)»: las dos rutas (permiso, `If-Match`, sin
cuerpo, 200 con el tablero), `pausedAt` y `pausedByName` en el tablero (siempre presentes, `null` en `Active`, «Sin nombre»), `allowedActions`
según estado (`Pause` en `Active`, sólo `Resume` en `Paused`, detalle de historia vacío), las siete escrituras que responden 422 `paused` y el
orden de los errores (403, 422 `validation.failed`, 404, 412, 422 `paused`, reglas propias; 428 sin `If-Match`), qué sigue permitido (leer el
tablero, el detalle, el alcance cotizado y la lista), el filtro `?status=Paused`, la auditoría (`projects.project.paused`/`resumed`), la
migración `AddProjectPause` (aditiva, sólo agrega) y que la rebanada 7 llamará `EnsureNotPaused` desde el tiempo. Commit `docs(projects): …`.

Cobertura de criterios: CA-1 → pasos 2, 4, 6 (sin acciones de escritura), 8; CA-2 → paso 9 (`TheListFilteredByPausedReturnsOnlyThePausedProjects`);
CA-3 → pasos 1, 5, 7 (auditoría de pausar), 8 (auditoría de reanudar), 9 (`already_paused` y `not_paused`).

## 7. Atajos prohibidos

- Copiar el chequeo del estado en cada handler (o en el endpoint) en vez del guardián del agregado y la compuerta; dejar una de las siete
  escrituras sin `EnsureNotPaused` como primera línea, o ponerlo después del «no cambió nada» (mover a la misma columna o guardar el mismo nombre
  responderían 200 en un proyecto pausado).
- Usar `ProjectBoardWriteGate` en `pause` o `resume` (no se podría reanudar), o dejar alguno de los cuatro handlers o `LoadForWriteAsync` con
  `ProjectVersions.Ensure`.
- Filtrar los pausados en el cliente, en el compositor o con un endpoint nuevo: el filtro es el `Where` de `ProjectRepository.ListAsync`.
- Decidir `allowedActions` fuera de `ProjectBoardActions` o dejar que la pantalla deduzca las acciones del `status`.
- Omitir `pausedAt`/`pausedByName` en `Active`, resolver el nombre con una segunda llamada a `FindNamesAsync`, o mandar el id en vez del nombre.
- Un `Up` que haga algo más que agregar las dos columnas anulables (un `defaultValue` que invente una fecha, un `UPDATE`, un `DROP`); escribir la
  migración a mano en vez de generarla con el factory de diseño.
- Olvidar `paused_by_member_id` en `ProjectsUserReferenceProbe`.
- `caller.RequireAsync` al pausar, o guardar el usuario en vez de la membresía.
- Armar el status HTTP a mano en el handler o en el endpoint; usar `IAuditRecorder`, o probar sólo el 200 sin la fila de auditoría.
- Saltarse `If-Match` (`ProjectsIfMatch.RequireVersion`) o `ProjectVersions.Ensure` en `pause`/`resume`.
- Implementar aquí cronómetro o tiempo, o cambiar `ProjectStoryTimeProbe`.
- Ajustar lo que afirma una prueba existente: sólo cambian las listas literales de `allowedActions` nombradas en § 5.
- Simular en integración el repositorio, el `DbContext` o el compositor: los dobles sólo en las unitarias y sólo como las vecinas.
- Pruebas tautológicas (el esperado calculado con `ProjectBoardActions`, el compositor o `Enum.GetNames`): los esperados son los literales del
  seed y del contrato («Lina Líder», `projects.project.paused`, las listas de acciones escritas).
- Evidencia tomada a mano.
- Datos reales en una captura o `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- Los textos de los `<summary>` y de los `message` en inglés de las excepciones, siempre que los `<summary>` tuteen.
- Si `ProjectBoardWriteGate` vive en `ProjectStories.cs` o en `ProjectStoryLoader.cs`, mientras quede en `Modules.Projects.Application` y sea la
  única compuerta.
- Si `PauseProjectHandler` y `ResumeProjectHandler` viven en `ProjectPause.cs` o en `ProjectBoardWrites.cs`.
- La forma de pasar el estado a `ProjectBoardActions.ForStory` y de evitar la consulta del tiempo con `Paused` en `ProjectStoryDetailComposer`,
  mientras el resultado sea el de § 2.
- Cómo arma cada prueba de integración la historia agregada antes de pausar y cómo encadena las versiones al reanudar.
- El nombre del archivo de la migración (lo pone `dotnet ef` con su marca de tiempo), siempre que la clase se llame `AddProjectPause`.
- El orden de los commits dentro de un paso.
