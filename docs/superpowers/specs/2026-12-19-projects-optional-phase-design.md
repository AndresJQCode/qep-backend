# Proyectos: agregar después una fase opcional que el cliente no aceptó

Tarjeta 565 — `[backend] Proyectos: agregar después una fase opcional que el cliente no aceptó`. Rama
`feature/projects-optional-phase`, parte de `develop` `e992c79f9`. Rebanada 5 de 8 de la entrega 2 de Proyectos; se apoya en la
rebanada 1 (`docs/superpowers/specs/2026-12-19-projects-from-quotation-design.md`), la 3
(`docs/superpowers/specs/2026-12-19-projects-story-out-of-scope-delete-epics-design.md`) y la 4
(`docs/superpowers/specs/2026-12-19-projects-blank-project-design.md`), las tres ya en `develop`.

## 1. Qué y por qué

Pedido de la tarjeta, literal:

> 565 - [backend] Proyectos: agregar después una fase opcional que el cliente no aceptó
> **Qué y por qué.** Cuando el cliente acepta más tarde una fase opcional que no aceptó al aprobar, el proyecto la agrega como épica con
> sus historias, dentro del alcance cotizado (P5). Necesidad: https://trello.com/c/Xz3nDjlk. Rebanada 5 de 8.
> **Prototipo:** https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa «8 · Tablero del proyecto» (fases opcionales no incluidas).
> **Contrato aprobado por el owner (2026-12-18, https://trello.com/c/Xz3nDjlk):** base `/api/v1/tenants/{tenantId}/projects`. Todo
> propuesto.
> - Rutas:
>   - `POST /projects/{id}/optional-phases/{phaseId}` (`projects.manage`, `If-Match`): crea la épica de esa fase al final y una historia
>     por ítem en `ToDo` con las claves `HU-n` siguientes, `outOfScope: false`, y suma la fase al alcance cotizado del proyecto. No cambia
>     la cotización ni su estado.
>   - `GET /projects/{id}` agrega `availableOptionalPhases[] {phaseId, name, itemsCount}` (fases opcionales de la cotización que todavía
>     no están en el proyecto; vacío en un proyecto en blanco).
> - Errores: 422 `projects.project.phase_not_optional` (la fase no existe en la cotización o no es opcional); 409
>   `projects.project.phase_already_added`; 412; 403 sin `projects.manage`.
> - Lo que no cambia: la cotización, su estado y `AcceptedOptionalPhaseIds`; el cobro de la fase es de la entrega 3.
> **Términos:** **Épica** (`ProjectEpic`): grupo de historias del tablero; nace de una fase o se crea en el proyecto — nuevo. **Alcance
> cotizado** (`QuotedScope`): copia inmutable, sin precios, del alcance aprobado al crear el proyecto — nuevo.
> **Criterios de aceptación:**
> - Agregar una fase opcional no incluida crea su épica y sus historias en «Por hacer», sin la marca «Fuera del alcance cotizado», y la
>   fase sale de `availableOptionalPhases`.
> - Agregarla dos veces responde 409 `phase_already_added`; una fase no opcional, 422 `phase_not_optional`.
> - `quoted-scope` muestra la fase agregada. Auditoría.
> **Fuera de esta rebanada:** cobrar la fase (entrega 3), pausar (6).
> **Habilita:** https://trello.com/c/YjEhN2DT (tarjeta [frontend]).
> **Decisiones pendientes del owner:** ninguna.

Criterios de aceptación (copiados de la tarjeta):

1. **CA-1.** Agregar una fase opcional no incluida crea su épica y sus historias en «Por hacer», sin la marca «Fuera del alcance
   cotizado», y la fase sale de `availableOptionalPhases`.
2. **CA-2.** Agregarla dos veces responde 409 `phase_already_added`; una fase no opcional, 422 `phase_not_optional`.
3. **CA-3.** `quoted-scope` muestra la fase agregada. Auditoría.

Fuera de esta rebanada: cobrar la fase (entrega 3), pausar (6).

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa «8 · Tablero del proyecto» (fases opcionales no incluidas).
Necesidad: https://trello.com/c/Xz3nDjlk
Evidencia: API

## 2. Diseño

Se desvía del contrato aprobado en: `allowedActions` del tablero suma la acción `AddOptionalPhase` (con `projects.manage`), y el `POST`
responde 201 con el tablero entero y `Location` del proyecto (el contrato no fija ni el status ni el cuerpo). Detalle y motivo en
«Desviaciones del contrato», abajo.

Todo vive en `Modules.Projects` (Domain → Application → Api, más el registro en `Bootstrapper`). **No hay puerto nuevo, adaptador nuevo,
referencia nueva entre módulos ni migración**, y ninguna prueba de `tests/ArchitectureTests/` cambia.

Términos de la tarjeta (mandan sobre el glosario; los dos ya están en `docs/glosario.md` con el mismo texto):

- **Épica** (`ProjectEpic`): grupo de historias del tablero; nace de una fase o se crea en el proyecto. — nuevo
- **Alcance cotizado** (`QuotedScope`): copia inmutable, sin precios, del alcance aprobado al crear el proyecto. — nuevo

Términos que ya existen y se usan: **Fase opcional** (`Optional`), **Fase** (`ProjectPlanPhase`, en Projects `QuotedPhase`) e **Ítem**
(`ProjectPlanItem`, en Projects `QuotedItem`), **Historia** (`ProjectStory`, clave HU-n), **Columna** (`StoryColumn`, «Por hacer» =
`ToDo`), **Fuera del alcance cotizado** (`OutOfScope`), **Proyecto en blanco** (`Project` con `QuotationId == null`).

### De dónde sale la fase: el alcance cotizado, no la cotización

Verificado en el código de `develop` `e992c79f9`:

- `QuotedScope` (`src/Modules/Projects/Modules.Projects.Domain/QuotedScope.cs`) guarda **todas** las fases de la cotización aprobada,
  también las opcionales que el cliente no aceptó (`Optional = true`, `Accepted = false`), con sus ítems (texto, detalle, tipo de servicio
  y horas por rol) y **sin precios**. `QuotedScope.ExcludedOptionalPhases` ya las devuelve en orden. Lo puso así la rebanada 1 a propósito
  («Guarda todas las fases (las opcionales no aceptadas con `Accepted = false`)»).
- Una cotización aprobada no se edita (`.claude/rules/quotations-pos-catalog.md`, «Aprobar a mano una cotización con plan…»: «una aprobada
  no se edita, anula, vence ni convierte»), así que la foto del alcance coincide con la cotización: «la fase existe en la cotización» es
  «la fase existe en `QuotedScope.Phases`».
- Por eso esta rebanada **no lee Quotations**: no necesita `IProjectsQuotationSource` ni un método nuevo en `IQuotationRepository`. Leer
  la cotización en vivo daría el mismo dato por un camino más largo y con un viaje entre módulos por cada `GET /projects/{id}`.

### Cómo se cumple «copia inmutable» al sumar la fase

La tarjeta pide «suma la fase al alcance cotizado del proyecto» y que `quoted-scope` la muestre. La foto no se edita: el agregado la
**reemplaza** por otra instancia (`QuotedScope` es un `record`) en la que esa sola fase pasa de `Accepted = false` a `Accepted = true`.
Ningún nombre, ítem, texto, hora, supuesto ni exclusión cambia, y la cotización tampoco (su `AcceptedOptionalPhaseIds` sigue siendo el de
la aprobación). Es la única transición que admite la foto. El texto del término en el glosario no se toca (es el de la tarjeta); el
`<summary>` de `QuotedScope` y de `QuotedPhase` y el README dicen que ésta es la única excepción.

`Accepted = true` pasa a significar «la fase está en el proyecto»: aceptada al aprobar o agregada después. Lo que distingue a las dos (lo
que necesitará cobrar la fase en la entrega 3) sigue disponible sin campo nuevo: la cotización conserva `AcceptedOptionalPhaseIds` de la
aprobación y la auditoría registra cuándo se agregó.

### Dominio (`Modules.Projects.Domain`)

- `QuotedScope.cs` (modificar):
  - `public QuotedPhase? FindPhase(Guid phaseId)`: la fase con ese id, o `null` (calco de `Locate`).
  - `public QuotedScope WithOptionalPhaseAccepted(Guid phaseId)`: devuelve un alcance nuevo (`this with { Phases = … }`) con esa fase en
    `Accepted = true` y todo lo demás igual; la instancia original no cambia. Si la fase no existe, no es opcional o ya está aceptada,
    `InvalidOperationException` (la red: el agregado ya respondió el código).
  - `<summary>` de `QuotedScope` y de `QuotedPhase`: `Accepted` vale verdadero en las obligatorias y, en las opcionales, si el cliente la
    aceptó al aprobar **o el proyecto la agregó después** (la única transición de la foto).
- `Project.cs` (modificar):
  - `public IReadOnlyList<QuotedPhase> AvailableOptionalPhases => QuotedScope?.ExcludedOptionalPhases ?? [];` — las fases opcionales que
    todavía no están en el proyecto, en el orden del alcance; vacía en un proyecto en blanco. Una sola fuente para el tablero
    (`availableOptionalPhases`) y para la regla de agregar.
  - `public ProjectEpic AddOptionalPhase(Guid phaseId, Guid? actorMemberId, DateTimeOffset now)`, en este orden:
    1. `var phase = QuotedScope?.FindPhase(phaseId)`; si es `null` (proyecto en blanco, id desconocido o un id de ítem) o
       `!phase.Optional` → `ProjectsDomainException(ProjectsErrorCodes.PhaseNotOptional, "The phase does not exist in the quotation or is
       not optional.")`, sin mapa de campos (el id va en la ruta, no en el cuerpo; el 422 sale con su `code`, como
       `StoryFromQuotedScope`).
    2. `phase.Accepted` → `InvalidOperationException` (la red: el handler ya respondió 409, ver Aplicación).
    3. La épica al final: `ProjectEpic.FromPhase(TenantId, Id, NextEpicPosition(), phase)` (nombre con `SnapshotText.Fit`,
       `SourcePhaseId = phase.Id`). `NextEpicPosition()` se **extrae** de `AddEpic` (hoy `_epics.Count == 0 ? 1 : Max(Position) + 1`), que
       pasa a usarla: no se copia.
    4. Una historia por ítem de la fase, en su orden: `ProjectStory.FromItem(TenantId, Id, epic.Id, número, item, now)` (ya deja `ToDo`,
       `OutOfScope = false`, `SourceItemId` y `ServiceTypeId` del ítem), numeradas desde `NextStoryNumber()` (nunca un número ya
       entregado, la regla de la rebanada 3), cada una con `AppendStory(…, actorMemberId, now)` (fila `Created` de la actividad). Al
       terminar, `LastStoryNumber` es el último número entregado (si la fase no tiene ítems, `NextStoryNumber() - 1`, como
       `RemoveStory`).
    5. `QuotedScope = QuotedScope.WithOptionalPhaseAccepted(phase.Id)` y `Touch(now)`: la versión sube **una** vez por operación.
  - El `<summary>` de `CreateFromQuotation` no cambia; el de la clase suma «una fase opcional no aceptada puede agregarse después».
- `ProjectsErrorCodes.cs` (modificar): `PhaseNotOptional = "projects.project.phase_not_optional"` y
  `PhaseAlreadyAdded = "projects.project.phase_already_added"` (éste lo usa Application; vive en la misma lista que `QuotationHasProject`,
  el otro 409 del módulo).

### Aplicación (`Modules.Projects.Application`)

Caso de uso nuevo, en un archivo nuevo `ProjectOptionalPhases.cs`:

```csharp
public sealed record AddProjectOptionalPhaseCommand(Guid TenantId, Guid ProjectId, Guid PhaseId, long ExpectedVersion) : ICommand<ProjectBoardDto>;
```

`AddProjectOptionalPhaseHandler(IExecutionContext, ITenantModules, IClock, IProjectRepository, IProjectsUnitOfWork,
IProjectsAuditPublisher, ProjectsCaller, ProjectBoardComposer)`, en este orden (el de `CreateProjectEpicHandler` y
`DeleteProjectStoryHandler`: permiso, 404, 412 y después las reglas):

1. `ProjectsAuthorization.EnsureAsync(…, ProjectsPermissions.Manage, …)`: otra empresa en la ruta o sin permiso → 403
   `authorization.denied`; módulo apagado → 403 `tenancy.module_not_enabled`.
2. `projects.FindAsync` o `ProjectsNotFound.Project` (404 `projects.project.not_found`).
3. `ProjectVersions.Ensure(project, command.ExpectedVersion)` (412 `concurrency.conflict`).
4. Si `project.QuotedScope?.FindPhase(command.PhaseId) is { Optional: true, Accepted: true }` →
   `ResourceConflictException(ProjectsErrorCodes.PhaseAlreadyAdded, "That optional phase is already in the project.")` (409). Vive aquí y
   no en el dominio porque `ResourceConflictException` es de `BuildingBlocks.Application` y Domain no la ve (precedente:
   `ProjectQuotationGate.LoadAsync` responde `quotation_has_project` desde Application). Una fase obligatoria también tiene
   `Accepted = true`, pero no es opcional: sigue al paso 6 y sale 422, que es lo que pide el contrato.
5. `var actorMemberId = await caller.FindAsync(…)`: quien agrega sin membresía activa sigue pudiendo; la fila `Created` de cada historia
   sale sin actor (criterio de `CreateProjectFromQuotationHandler`: las historias nacen del alcance cotizado, no las escribe nadie a mano).
   No se usa `RequireAsync`: daría un 403 que el contrato no tiene.
6. `project.AddOptionalPhase(command.PhaseId, actorMemberId, clock.UtcNow)` (422 `phase_not_optional`).
7. Auditoría por `IProjectsAuditPublisher` (no `IAuditRecorder`: su entrada se acumula en `TenancyDbContext` y se perdería sin error, ver
   el `<summary>` de `CreateProjectFromQuotationHandler`): acción `ProjectsAuditActions.OptionalPhaseAdded`
   (`"projects.project.optional_phase_added"`), recurso `ProjectsAuditActions.Resources.Project`, `resourceId` el id del proyecto,
   `"success"`, campos `["quotedScope", "epics", "stories"]`. La fase queda trazada por el `sourcePhaseId` de la épica creada.
8. `unitOfWork.SaveChangesAsync` (la actividad pendiente y la auditoría van en el mismo `SaveChanges`) y
   `composer.ComposeAsync(…)`: devuelve el tablero entero.

El `<summary>` del handler explica el orden, por qué el 409 está en Application y por qué devuelve el tablero (la pantalla que agrega es el
tablero: repinta épicas, historias, `availableOptionalPhases` y la versión nueva sin un segundo viaje).

**Sin validador**: no hay cuerpo ni texto libre (el id viaja en la ruta con `{phaseId:guid}`). `ValidationErrorKeys.snapshot.txt` no
cambia.

DTO nuevo y cambio del tablero, en `ProjectBoardDtos.cs`:

```csharp
/// Una fase opcional de la cotización que todavía no está en el proyecto: la pantalla la ofrece para agregarla. ItemsCount lo cuenta el
/// servidor para el texto «N historias» sin mandar los ítems (BFF).
public sealed record AvailableOptionalPhaseDto(Guid PhaseId, string Name, int ItemsCount);

public sealed record ProjectBoardDto(
    /* … lo de hoy hasta StoriesTotal … */
    IReadOnlyList<AvailableOptionalPhaseDto> AvailableOptionalPhases,
    IReadOnlyList<string> AllowedActions);
```

`AvailableOptionalPhases` viaja **siempre**, vacía (`[]`, no `null` ni omitida) en un proyecto en blanco o cuando no queda ninguna:
la pantalla esconde el bloque por la lista, sin conocer cómo nació el proyecto. Viaja también a quien sólo lee (no es un dato sensible:
`quoted-scope` ya muestra esas fases a `projects.read`); qué puede hacer cada quien lo dice `AllowedActions`. Motivo escrito en el
`<summary>` del DTO. El `<summary>` de `ProjectBoardDto` suma la lista y la acción nueva; el de `QuotedScopeDto` deja de decir que
`Accepted = false` es «no la aceptó» y dice «todavía no está en el proyecto».

`ProjectBoardComposer.ComposeAsync` (modificar, `ProjectReads.cs`): `project.AvailableOptionalPhases.Select(phase => new
AvailableOptionalPhaseDto(phase.Id, phase.Name, phase.Items.Count)).ToList()`. Lo comparten `GET /projects/{id}`, las dos altas y toda
escritura que devuelve el tablero: todas muestran la lista sin código nuevo.

`ProjectBoardActions` (modificar, `ProjectStories.cs`): `ProjectBoardAction.AddOptionalPhase` (al final del enum) y, en `For`, con
`projects.manage`, después de `RenameEpic`. Sólo por permiso, como `RenameEpic` (que sale aunque el proyecto no tenga épicas): la lista
dice si hay algo que agregar. Así `allowedActions` de un proyecto en blanco sigue siendo la misma lista que la de uno desde cotización para
el mismo usuario (la regla de la rebanada 4, que fija `ProjectsBlankApiTests.TheBlankBoardHasNoQuotationNorQuotedScopeAction`).

`ProjectsAuditActions.cs` (modificar): `OptionalPhaseAdded`.

### Infraestructura (`Modules.Projects.Infrastructure`)

- `ProjectsDbContext.ConfigureProject` (modificar): `project.Ignore(value => value.AvailableOptionalPhases)`, como `OutOfScopeCount` y
  `StoriesDone`. El cambio de `quoted_scope` lo detecta el comparador por JSON que ya existe (`ValueComparer<QuotedScope?>`), así que el
  `UPDATE` de la columna sale solo.
- **Sin migración**: la forma del `jsonb` no cambia (`accepted` ya existe en cada fase) y no hay columna, tabla ni índice nuevo. El
  implementador lo comprueba con
  `dotnet ef migrations has-pending-model-changes --project src/Modules/Projects/Modules.Projects.Infrastructure --context ProjectsDbContext`
  (tiene que decir que no hay cambios). Expand/contract: un pod viejo durante el rollout lee una fase con `accepted: true` y su épica como
  cualquier fase aceptada al aprobar; no conoce la ruta nueva.
- La carrera de dos `POST` a la vez ya está cubierta: `version` es token de concurrencia (`DbUpdateConcurrencyException` → 412) y, si EF
  manda antes el `INSERT` de la épica o de la historia, `IX_project_epics_project_position` o `IX_project_stories_project_number` → 412
  (ramas existentes de `ProjectsUnitOfWork`). No cambia `ProjectsUnitOfWork` ni `ProjectsTenantDataPurger`.

### API (`ProjectsEndpoints`)

En el grupo `/api/v1/tenants/{tenantId:guid}/projects`:

| Ruta | Política | Handler del endpoint | Produce |
| --- | --- | --- | --- |
| `POST /{id:guid}/optional-phases/{phaseId:guid}` | `ProjectsPermissions.Manage` | `AddOptionalPhaseAsync(Guid tenantId, Guid id, Guid phaseId, …)` con `ProjectsIfMatch.RequireVersion(httpContext, "project")` → `Results.Created($"/api/v1/tenants/{tenantId}/projects/{id}", board)` | 201 `ProjectBoardDto`; 403, 404, 409, 412, 422, 428 |

Sin cuerpo (`Accepts` no aplica). `GET /{id:guid}` no cambia de firma: la lista nueva llega por el compositor.

### Bootstrapper

- `ProjectsRegistration.AddProjectsModule` (modificar): `AddProjectOptionalPhaseHandler` a mano, junto a `CreateProjectEpicHandler`. Sin
  permiso ni política nuevos (`projects.manage` ya está), sin adaptador.

### Desviaciones del contrato (se nombran en el comentario de cierre y van a la tarjeta [frontend])

- **`allowedActions` suma `AddOptionalPhase`** (`src/Modules/Projects/Modules.Projects.Application/ProjectStories.cs`,
  `ProjectBoardActions.For`), con `projects.manage`. El contrato no la nombra, pero el frontend saca **todos** sus botones de
  `allowedActions` y nunca de `can(…)` (`qep-frontend` `develop` `a857f583b`, `src/features/projects/CLAUDE.md`, líneas 184 y 205-206); sin
  la acción, la pantalla tendría que replicar la regla de permisos o colgarse de `CreateEpic`. Es el mismo criterio con que las rebanadas
  2 y 3 agregaron `CreateStory`, `CreateEpic` y `RenameEpic` («nombres que el contrato no fija y la pantalla necesita», `<param>` de
  `ProjectBoardDto.AllowedActions`). Cambia las listas literales de cinco aserciones existentes (§ 5); lo que afirman no cambia.
- **`POST /optional-phases/{phaseId}` responde 201 con el tablero entero y `Location` del proyecto** (`ProjectsEndpoints.cs`). El contrato
  no fija status ni cuerpo; es el precedente de `POST /{id}/epics` (crea una épica, 201, tablero, `Location` del proyecto).
- **El 412 sale antes que el 409 y el 422**: una versión vieja responde 412 aunque la fase ya esté o no sea opcional (orden de las demás
  escrituras del tablero). Al recargar, la pantalla ya no la ofrece.

### Revisión de migraciones

No hay migración en esta rebanada: ningún `Up` nuevo que revisar. La sesión que cierra lo dice así al owner («sin migraciones»).

### Decisiones abiertas

Ninguna para el owner. Para la sesión que cierra: la tarjeta [frontend] https://trello.com/c/YjEhN2DT necesita, además del contrato, la
acción `AddOptionalPhase`, el 201 con el tablero y que `availableOptionalPhases` llega siempre (vacía en un proyecto en blanco).

### Alternativas descartadas

- **Camino corto: leer la fase de la cotización con SQL crudo sobre `quotations.quotations.project_plan`.** Suma una lectura por nombre
  entre módulos (`sql-entre-modulos`: renombrar compila y rompe) para un dato que ya está en la foto del proyecto.
- **Leerla por `IProjectsQuotationSource` (puerto existente).** Correcto en capas, pero innecesario: la cotización aprobada no cambia y la
  foto ya tiene las fases no aceptadas; costaría un viaje a Quotations y a Customers por cada `GET /projects/{id}` sólo para
  `availableOptionalPhases`.
- **Campo nuevo `addedAt` (o `addedAfterApproval`) en `QuotedPhase` y en `QuotedPhaseDto`.** Cambio de contrato que nadie pidió; lo que
  distingue «aceptada al aprobar» de «agregada después» ya lo dan `AcceptedOptionalPhaseIds` de la cotización (no cambia) y la auditoría.
  La entrega 3 decidirá si necesita más.
- **Tirar el 409 desde el dominio con una excepción propia de conflicto.** Sería un patrón nuevo (el dominio sólo lanza
  `ProjectsDomainException`, que es 422); el precedente del módulo es el 409 en Application (`ProjectQuotationGate`).
- **Comprobar «ya agregada» por `Epics.Any(epic => epic.SourcePhaseId == phaseId)`.** Dos fuentes para lo mismo; la foto ya dice qué fases
  están (`Accepted`), y es la que `quoted-scope` muestra.
- **`AddOptionalPhase` sólo cuando hay fases disponibles.** Rompe la regla de la rebanada 4 (misma lista en blanco y desde cotización) y es
  distinto de `RenameEpic`; la lista vacía ya esconde el bloque.
- **`caller.RequireAsync` (como agregar una historia).** Daría un 403 por falta de membresía que el contrato no tiene; las historias nacen
  del alcance cotizado, como al crear el proyecto.
- **Validador de FluentValidation.** No hay texto libre ni cuerpo; un validador vacío sólo agregaría una entrada muerta.

## 3. Código a imitar

| Pieza nueva | Archivo que hace lo mismo |
| --- | --- |
| `QuotedScope.FindPhase` y `WithOptionalPhaseAccepted` | `src/Modules/Projects/Modules.Projects.Domain/QuotedScope.cs` (`Locate`, igualdad por listas) |
| `Project.AddOptionalPhase` (épica desde fase, historias desde ítems) | `src/Modules/Projects/Modules.Projects.Domain/Project.cs` (`CreateFromQuotation`, `AddEpic`, `AddStory`, `NextStoryNumber`, `Touch`) |
| `Project.AvailableOptionalPhases` (propiedad calculada e ignorada en EF) | `src/Modules/Projects/Modules.Projects.Domain/Project.cs` (`OutOfScopeCount`, `StoriesDone`), `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsDbContext.cs` (`Ignore`) |
| `AddProjectOptionalPhaseHandler` | `src/Modules/Projects/Modules.Projects.Application/ProjectBoardWrites.cs` (`CreateProjectEpicHandler`), `src/Modules/Projects/Modules.Projects.Application/ProjectsFromQuotation.cs` (`CreateProjectFromQuotationHandler`: `caller.FindAsync`) |
| 409 desde Application | `src/Modules/Projects/Modules.Projects.Application/ProjectsFromQuotation.cs` (`ProjectQuotationGate.LoadAsync`) |
| `AvailableOptionalPhaseDto` y su lugar en el tablero | `src/Modules/Projects/Modules.Projects.Application/ProjectBoardDtos.cs` (`ProjectPreviewPhaseDto`), `src/Modules/Projects/Modules.Projects.Application/ProjectReads.cs` (`ProjectBoardComposer`) |
| Acción nueva del tablero | `src/Modules/Projects/Modules.Projects.Application/ProjectStories.cs` (`ProjectBoardActions.For`) |
| Endpoint con `If-Match` y `Location` | `src/Modules/Projects/Modules.Projects.Api/ProjectsEndpoints.cs` (`CreateEpicAsync`) |
| Registro del handler | `src/Bootstrapper/Registration/ProjectsRegistration.cs` (`CreateProjectEpicHandler`) |
| Pruebas de dominio | `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectTests.cs` |
| Pruebas del handler con dobles | `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectBoardWritesHandlerTests.cs`, `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectsTestDoubles.cs` |
| Pruebas de integración con tablero abierto e `If-Match` | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectEpicsApiTests.cs`, `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectStoryAddDeleteApiTests.cs` (`OpenedBoard`) |
| Carrera de dos peticiones | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsFromQuotationApiTests.cs` (`TwoCreationsAtOnceLeaveOneProject`) |
| Proyecto en blanco por la ruta | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsBlankApiTests.cs`, `ProjectsApiHarness.CreateBlankProjectAsync` |
| Alcance cotizado sin precios | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsReadApiTests.cs` (`TheQuotedScopeIsTheApprovedOneWithoutPrices`, `NoResponseCarriesPricesRatesOrAmounts`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Aislamiento de tenant, doble capa»: política `ProjectsPermissions.Manage` en la ruta y `ProjectsAuthorization.EnsureAsync`
  en el handler; otra empresa en la ruta es 403, nunca 404. `IProjectRepository.FindAsync` ya recibe `tenantId`.
- `CLAUDE.md`, «Un permiso nuevo necesita dos mitades»: no hay permiso nuevo; `projects.manage` y su política ya están.
- `CLAUDE.md`, «Las APIs se construyen como backend for frontend»: el `POST` devuelve el tablero entero; `availableOptionalPhases` viaja
  siempre, también vacía; `itemsCount` lo cuenta el servidor; la acción `AddOptionalPhase` evita que la pantalla replique el permiso; el
  motivo va en el `<summary>` de cada DTO.
- `CLAUDE.md`, «Ningún status HTTP se arma a mano en un handler»: 404 `ResourceNotFoundException`, 409 `ResourceConflictException`, 412
  `RequestConcurrencyException`, 422 `ProjectsDomainException`, 428 `PreconditionRequiredException`; el mapeo es de
  `src/Api/ApiExceptionHandler.cs`. «Un caso de uso con texto libre lleva validador»: no hay texto libre (§ 2).
- `CLAUDE.md`, «Auditoría y outbox en la misma transacción»: `IProjectsAuditPublisher` en el mismo `SaveChanges`; la prueba afirma la fila
  de auditoría, no sólo el 201.
- `CLAUDE.md`, «Convenciones del backend» y `tests/ArchitectureTests/ArchitectureTests/ProjectsLayerTests.cs`: ninguna referencia nueva;
  ninguna prueba de arquitectura cambia.
- `CLAUDE.md`, «IMPORTANTE: el `Up` de una migración nunca borra datos»: no hay migración (§ 2, «Revisión de migraciones»).
- `CLAUDE.md`, «La autoridad es el código»: los `<summary>` de `QuotedScope`, `QuotedPhase`, `QuotedScopeDto` y `ProjectBoardDto` se
  corrigen para decir lo que el código hace ahora.
- `CLAUDE.md`, «`docs/estado.md` se actualiza en `develop`, al mergear»: la rama no lo toca.
- `CLAUDE.md`, «Cómo se escriben los mensajes» y «Edita los `.cs` con la herramienta de edición»: no hay textos visibles nuevos en español;
  los `<summary>` tutean y sin mojibake.
- `.claude/rules/build-y-despliegue.md`, «Toda migración es expand/contract»: sin cambio de esquema; un pod viejo lee la foto nueva sin
  problema (§ 2, Infraestructura).
- `.claude/rules/quotations-pos-catalog.md`, «Aprobar a mano una cotización con plan congela…» («una aprobada no se edita»): es lo que
  permite tomar la fase de la foto. No se toca nada de Quotations.
- `.claude/rules/pruebas-y-entorno-local.md`, «El stub de desarrollo concede sólo los permisos de tenancy»: cada cliente pide
  `projects.*` por `X-Permissions` (los helpers del harness ya lo hacen). La actividad se atribuye por membresía: el cliente que agrega es
  `CreateManagerMemberClient(Lina)`.
- `.claude/rules/sql-entre-modulos.md`: no aplica entrada nueva (ningún SQL entre módulos).
- `.claude/rules/tenancy-y-servicios.md`, «Eliminar una empresa»: no hay tabla nueva; `ProjectsTenantDataPurger` no cambia.

## 5. Archivos

Dominio (`src/Modules/Projects/Modules.Projects.Domain/`):

- `QuotedScope.cs` (modificar): `FindPhase`, `WithOptionalPhaseAccepted` y los `<summary>` de `QuotedScope` y `QuotedPhase`.
- `Project.cs` (modificar): `AvailableOptionalPhases`, `AddOptionalPhase`, `NextEpicPosition` extraída de `AddEpic`, `<summary>` de la clase.
- `ProjectsErrorCodes.cs` (modificar): `PhaseNotOptional`, `PhaseAlreadyAdded`.

Aplicación (`src/Modules/Projects/Modules.Projects.Application/`):

- `ProjectOptionalPhases.cs` (nuevo): `AddProjectOptionalPhaseCommand` y `AddProjectOptionalPhaseHandler`.
- `ProjectBoardDtos.cs` (modificar): `AvailableOptionalPhaseDto`, `ProjectBoardDto.AvailableOptionalPhases` y los `<summary>` de
  `ProjectBoardDto` y `QuotedScopeDto`.
- `ProjectReads.cs` (modificar): `ProjectBoardComposer` arma `AvailableOptionalPhases`.
- `ProjectStories.cs` (modificar): `ProjectBoardAction.AddOptionalPhase` y `ProjectBoardActions.For`.
- `ProjectsAuditActions.cs` (modificar): `OptionalPhaseAdded`.

Infraestructura: `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsDbContext.cs` (modificar): `Ignore` de
`AvailableOptionalPhases`.

API: `src/Modules/Projects/Modules.Projects.Api/ProjectsEndpoints.cs` (modificar): `POST /{id:guid}/optional-phases/{phaseId:guid}`.

Bootstrapper: `src/Bootstrapper/Registration/ProjectsRegistration.cs` (modificar): el handler.

Pruebas:

- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectTests.cs` (modificar): `WithOptionalPhaseAccepted`, `AvailableOptionalPhases`
  y `AddOptionalPhase`.
- `tests/Modules/Projects/Modules.Projects.UnitTests/AddProjectOptionalPhaseHandlerTests.cs` (nuevo): orden de los errores, auditoría,
  actor nulo.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectOptionalPhasesApiTests.cs` (nuevo): la lista del tablero, el `POST`, sus
  errores, la carrera, `quoted-scope` y la cotización sin cambios.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsReadApiTests.cs` (modificar): las listas literales de `allowedActions`
  del gerente suman `AddOptionalPhase` (líneas 197, 224 y 226 de hoy).
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsFromQuotationApiTests.cs` (modificar): la lista del gerente (línea 143).
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsBlankApiTests.cs` (modificar): las listas literales (líneas 73 y 293);
  la igualdad con el tablero desde cotización (línea 294) no cambia y tiene que seguir en verde.

Documentación: `README.md` (modificar: sección «Proyectos (agregar después una fase opcional)» después de «Proyectos (proyecto en
blanco)»). `docs/glosario.md` no cambia (los dos términos ya están con el texto de la tarjeta). `docs/estado.md` no se toca en la rama.

## 6. Pasos

Dos bloques, un implementador por bloque, un commit por paso (conventional commits en inglés). RED antes que GREEN con evidencia literal
de ambos; un RED que falla por compilación se evidencia con la salida del build. Las de integración se corren filtradas por clase, una a la
vez: `dotnet test tests/Modules/Projects/Modules.Projects.IntegrationTests --filter "FullyQualifiedName~<Clase>"` (en Windows, más
`-e DOCKER_HOST=npipe://./pipe/kiri`). El implementador **no** corre el gate.

Datos de seed (inventados, fijos, los de `ProjectsQuotationSeed`; ninguno real): miembros «Lina Líder» (`admin`), «Walter Trabajador»
(sólo `projects.work`), «Ada Asesora», «Sara Suspendida»; el cliente «Verde Esencial S.A.S.»; la cotización aprobada «Portal de pacientes»
(`SetUpApprovedAsync`) con «Descubrimiento» (obligatoria, ítems «Talleres con el cliente» y «Mapa de procesos»), «App móvil» (opcional,
**aceptada**, ítem «App iOS y Android»), «Integraciones» (opcional, **no aceptada**, ítem `ConnectorItem` «Conector con el ERP», tipo
`MobileServiceType`) y el ítem suelto «Capacitación». El proyecto desde esa cotización tiene épicas «Descubrimiento» (1) y «App móvil» (2) e
historias `HU-1`…`HU-4`. Tras agregar «Integraciones»: épica «Integraciones» (3) e historia `HU-5` «Conector con el ERP». Proyecto en blanco:
«Mantenimiento del portal» (`CreateBlankProjectAsync`).

Archivos de evidencia esperados en `TestResults/evidencia/` (los deja `ProjectsApiHarness.SendAsync(…, evidenceFile:)`, que llama
`ApiEvidence.WriteAsync`; sólo datos de seed):

| Archivo | Prueba que lo deja |
| --- | --- |
| `projects_board_available_optional_phases.json` | `ProjectOptionalPhasesApiTests.TheBoardListsTheOptionalPhasesNotYetInTheProject` |
| `projects_board_blank_no_optional_phases.json` | `ProjectOptionalPhasesApiTests.ABlankProjectHasNoAvailableOptionalPhases` |
| `projects_optional_phase_added.json` | `ProjectOptionalPhasesApiTests.AddingTheOptionalPhaseCreatesItsEpicAndStoriesInToDo` |
| `projects_optional_phase_already_added.json` | `ProjectOptionalPhasesApiTests.AddingItTwiceIs409` |
| `projects_optional_phase_not_optional.json` | `ProjectOptionalPhasesApiTests.AMandatoryOrUnknownPhaseIs422` |
| `projects_optional_phase_blank_not_optional.json` | `ProjectOptionalPhasesApiTests.InABlankProjectNoPhaseIsOptional` |
| `projects_optional_phase_forbidden.json` | `ProjectOptionalPhasesApiTests.WithoutProjectsManageItIs403` |
| `projects_optional_phase_stale_version.json` | `ProjectOptionalPhasesApiTests.AStaleIfMatchIs412AndAMissingOneIs428` |
| `projects_quoted_scope_with_added_phase.json` | `ProjectOptionalPhasesApiTests.TheQuotedScopeShowsTheAddedPhase` |

### Bloque 1 — dominio y caso de uso

**Paso 1 — la foto acepta la fase sin perder nada (CA-3).** Pruebas primero, unitarias en `ProjectTests`, con un `QuotedScope` armado a
mano con el caso del seed (literales, no derivados de `IncludedPhases`):

- `AcceptingAnOptionalPhaseReturnsANewScopeWithOnlyThatPhaseChanged`: `WithOptionalPhaseAccepted(Integraciones)` devuelve un alcance donde
  «Integraciones» tiene `Accepted = true` y `Optional = true`, y «Descubrimiento», «App móvil», los ítems (con sus horas), el ítem suelto,
  supuestos y exclusiones son iguales a los del original; el original sigue con «Integraciones» en `Accepted = false`; `ExcludedOptionalPhases`
  del nuevo está vacía.
- `AcceptingAMandatoryUnknownOrAcceptedPhaseIsABug`: «Descubrimiento», un id inventado y «App móvil» → `InvalidOperationException`.
- `FindPhaseReturnsThePhaseOrNull`: «Integraciones» por su id; el id de un ítem → `null`.
- `TheAvailableOptionalPhasesAreTheOnesNotYetInTheProject`: el proyecto desde ese alcance → `AvailableOptionalPhases` = `["Integraciones"]`;
  un proyecto en blanco (`CreateBlank`) → vacía.

RED: no compila (`WithOptionalPhaseAccepted`, `AvailableOptionalPhases`). Cambio: `QuotedScope.FindPhase`, `WithOptionalPhaseAccepted`,
`Project.AvailableOptionalPhases`, `Ignore` en `ProjectsDbContext` y los `<summary>`. Corre `has-pending-model-changes` (§ 2): sin cambios.

**Paso 2 — el agregado agrega la fase (CA-1, CA-2).** Pruebas primero, unitarias en `ProjectTests` (proyecto desde el alcance del seed con
`actor` Lina, `PullActivity()` vaciada antes de actuar):

- `AddingAnOptionalPhaseAppendsItsEpicAndStoriesWithTheNextKeys`: `AddOptionalPhase(Integraciones, lina, later)` → épicas
  `["Descubrimiento", "App móvil", "Integraciones"]` con `Position` `[1, 2, 3]` y `SourcePhaseId` de «Integraciones» en la tercera;
  historias `HU-1`…`HU-5`, la quinta «Conector con el ERP» con `EpicId` de la épica nueva, `ToDo`, `OutOfScope = false`,
  `SourceItemId = ConnectorItem`, `ServiceTypeId` del ítem y sin asignado; `OutOfScopeCount` 0; `LastStoryNumber` 5; `Version` 2;
  `UpdatedAt == later`; `PullActivity()` trae una sola fila `Created` de `HU-5` con actor Lina; `QuotedScope` con «Integraciones»
  aceptada; `AvailableOptionalPhases` vacía; devuelve la épica nueva.
- `AnOptionalPhaseGoesAfterAnEpicCreatedInTheProjectAndSkipsGivenKeys`: `AddEpic("Soporte posterior")`, `AddStory` (HU-5) y `RemoveStory`
  de esa historia (fuera del alcance, sin tiempo) → al agregar «Integraciones» la épica queda en `Position` 4 y la historia es `HU-6` (la
  clave borrada no se reutiliza).
- `AnActorlessAdditionLeavesTheActivityWithoutActor`: `actorMemberId` `null` → la fila `Created` sin actor.
- `AMandatoryOrUnknownPhaseOrABlankProjectIsNotOptional`: «Descubrimiento», un id inventado, el id del ítem `ConnectorItem` y, en un
  proyecto en blanco, el id de «Integraciones» → `ProjectsDomainException` con `Code == "projects.project.phase_not_optional"`; el proyecto
  no cambia (mismas épicas e historias, `Version` igual, `PullActivity()` vacía).
- `AnAlreadyAcceptedPhaseIsABugInTheAggregate`: «App móvil» → `InvalidOperationException` (el 409 lo da el handler).

RED: no compila (`AddOptionalPhase`). Cambio: `ProjectsErrorCodes.PhaseNotOptional`/`PhaseAlreadyAdded`, `NextEpicPosition` extraída
(`AddEpic` la usa; las pruebas de épicas siguen verdes), `AddOptionalPhase`, `<summary>` de `Project`.

**Paso 3 — el caso de uso (CA-1, CA-2, CA-3 auditoría).** Pruebas primero, unitarias en `AddProjectOptionalPhaseHandlerTests` con
`FakeProjectRepository`, `FakeProjectsUnitOfWork`, `FakeProjectsAuditPublisher`, `FakeProjectsMemberDirectory` (puerto hacia otro módulo:
el borde) y `FakeMembershipDirectory` (para `ProjectsCaller`), como `ProjectBoardWritesHandlerTests`:

- `AddingTheOptionalPhaseSavesAuditsAndReturnsTheBoard`: contexto con `projects.manage`, versión 1 → el DTO trae tres épicas, `HU-5` y
  `Version` 2; una entrada de auditoría `projects.project.optional_phase_added` con recurso `project`, `resourceId` el id del proyecto y campos
  `["quotedScope", "epics", "stories"]`; un guardado.
- `WithoutProjectsManageItIsForbidden`: sólo `projects.read` + `projects.work` → `RequestForbiddenException` `authorization.denied`; nada
  guardado ni auditado.
- `AnUnknownProjectIs404`: → `ResourceNotFoundException` `projects.project.not_found`.
- `AStaleVersionIs412`: versión esperada 2 con el proyecto en 1 → `RequestConcurrencyException` `concurrency.conflict`, aunque la fase sea
  «App móvil» (el 412 va primero).
- `AnAlreadyAddedPhaseIs409AndAMandatoryOneIs422`: «App móvil» → `ResourceConflictException` `projects.project.phase_already_added`;
  «Descubrimiento» → `ProjectsDomainException` `projects.project.phase_not_optional`; nada guardado ni auditado en los dos.
- `ACallerWithoutMembershipStillAdds`: `FakeMembershipDirectory(null)` → se agrega igual y la actividad pendiente sale sin actor (se lee del
  proyecto guardado en el doble con `PullActivity`, o del doble de la unidad de trabajo, como las vecinas).

RED: no compila (`AddProjectOptionalPhaseHandler`). Cambio: `ProjectOptionalPhases.cs`, `ProjectsAuditActions.OptionalPhaseAdded`.

### Bloque 2 — API, lecturas y documentación

**Paso 4 — `availableOptionalPhases` y la acción en el tablero (CA-1).** Pruebas primero, integración en `ProjectOptionalPhasesApiTests`
(el tablero abierto con `OpenedBoard.OpenAsync`, o `SetUpApprovedAsync` + creación desde la cotización):

- `TheBoardListsTheOptionalPhasesNotYetInTheProject`: `GET /projects/{id}` con `CreateReader` → `availableOptionalPhases` exactamente
  `[{phaseId: IntegrationsPhase, name: "Integraciones", itemsCount: 1}]` («App móvil» no está: se aceptó al aprobar) y `allowedActions`
  vacía; con `CreateManager` → `allowedActions` `["CreateStory", "CreateEpic", "RenameEpic", "AddOptionalPhase"]`; con
  `CreateWorkerClient(Walter)` → `["MoveStory", "EditStory"]`. Deja **`projects_board_available_optional_phases.json`** (el del lector).
- `ABlankProjectHasNoAvailableOptionalPhases`: proyecto en blanco por `CreateBlankProjectAsync` → `GET` con el gerente:
  `availableOptionalPhases` es un arreglo vacío (la propiedad existe y es `[]`, no `null`) y `allowedActions` igual a la del gerente en un
  proyecto desde cotización. Deja **`projects_board_blank_no_optional_phases.json`**.
- Las listas literales de `ProjectsReadApiTests` (líneas 197, 224, 226), `ProjectsFromQuotationApiTests` (143) y `ProjectsBlankApiTests`
  (73, 293) suman `"AddOptionalPhase"` donde está `projects.manage`; `ProjectsBlankApiTests` línea 294 (misma lista en blanco y desde
  cotización) queda igual y en verde. `ProjectsReadApiTests.NoResponseCarriesPricesRatesOrAmounts` sigue en verde con la propiedad nueva.

RED: `KeyNotFoundException` al leer `availableOptionalPhases` y la lista del gerente sin `AddOptionalPhase` (salida de la prueba). Cambio:
`AvailableOptionalPhaseDto`, `ProjectBoardDto.AvailableOptionalPhases`, `ProjectBoardComposer`, `ProjectBoardAction.AddOptionalPhase` y
`ProjectBoardActions.For`, los `<summary>` de `ProjectBoardDto` y `QuotedScopeDto`.

**Paso 5 — `POST /optional-phases/{phaseId}` (CA-1, CA-3 auditoría).** Prueba primero,
`AddingTheOptionalPhaseCreatesItsEpicAndStoriesInToDo`: con `CreateManagerMemberClient(Lina)`,
`POST /projects/{id}/optional-phases/{IntegrationsPhase}` con `If-Match: "1"` y sin cuerpo → 201, `Location`
`/api/v1/tenants/{t}/projects/{id}`, cuerpo con épicas `["Descubrimiento", "App móvil", "Integraciones"]` y `position` `[1, 2, 3]`,
`sourcePhaseId` de la tercera = `IntegrationsPhase`; claves `["HU-1", "HU-2", "HU-3", "HU-4", "HU-5"]`, `HU-5` con `title` «Conector con el
ERP», `epicId` de «Integraciones», `column` `ToDo`, `outOfScope` falso; `outOfScopeCount` 0; `storiesTotal` 5; `version` 2;
`availableOptionalPhases` `[]`. `GET /projects/{id}` devuelve el mismo cuerpo. `CountAuditEntriesAsync(factory,
"projects.project.optional_phase_added", id)` es 1. Por `IProjectRepository.FindAsync` en un scope, `HU-5` tiene `SourceItemId =
ConnectorItem` y `ServiceTypeId = MobileServiceType`. `GET /projects/{id}/stories/{HU-5}` trae `quotedItem` con `text` «Conector con el
ERP» y `phaseName` «Integraciones» (sale de la foto) y una sola fila de `activity` con `kind` `Created` y `actorName` «Lina Líder». Deja **`projects_optional_phase_added.json`**.

RED: 404/405 de la ruta (salida de la prueba). Cambio: la ruta `POST /{id:guid}/optional-phases/{phaseId:guid}` y el registro del handler.

**Paso 6 — los errores y la carrera (CA-2).** Pruebas primero, en `ProjectOptionalPhasesApiTests`:

- `AddingItTwiceIs409`: tras el `POST` del paso 5, el mismo con `If-Match: "2"` → 409 `projects.project.phase_already_added` (deja
  **`projects_optional_phase_already_added.json`**); «App móvil» (aceptada al aprobar) con la versión vigente → el mismo 409. El tablero sigue
  con tres épicas y cinco historias, `version` 2.
- `AMandatoryOrUnknownPhaseIs422`: «Descubrimiento» con `If-Match: "1"` → 422 `projects.project.phase_not_optional` (deja
  **`projects_optional_phase_not_optional.json`**); un id inventado y el id del ítem `ConnectorItem` → el mismo 422. `version` sigue en 1.
- `InABlankProjectNoPhaseIsOptional`: proyecto en blanco, `IntegrationsPhase` con `If-Match: "1"` → 422 `projects.project.phase_not_optional`
  (deja **`projects_optional_phase_blank_not_optional.json`**).
- `WithoutProjectsManageItIs403`: `CreateWorkerClient(Walter)` → 403 `authorization.denied` (deja **`projects_optional_phase_forbidden.json`**);
  el gerente pidiendo `/tenants/{OtherTenantId}/projects/{id}/optional-phases/{…}` → 403. El tablero no cambia.
- `AStaleIfMatchIs412AndAMissingOneIs428`: `If-Match: "2"` con el proyecto en 1 → 412 `concurrency.conflict` (deja
  **`projects_optional_phase_stale_version.json`**); sin `If-Match` → 428 `precondition.if_match_required`; un proyecto inventado con
  `If-Match: "1"` → 404 `projects.project.not_found`.
- `TwoAdditionsAtOnceLeaveOnePhase`: dos `POST` de «Integraciones» con `If-Match: "1"` en `Task.WhenAll` → los status son `{201, 412}`; el
  tablero trae una sola épica «Integraciones» y una sola `HU-5`; una sola entrada de auditoría.

RED: si pasan a la primera (la lógica es la de los pasos 2 y 3 y la ruta la del 5), el reporte lo dice así: el rojo de esta lógica es el de
los pasos 2 y 3, y aquí son pruebas del contrato por HTTP; su rojo de control es comentar la comprobación del 409 en el handler (no se
commitea). Cambio: el que haga falta, en su capa.

**Paso 7 — `quoted-scope` muestra la fase y la cotización no cambia (CA-3).** Pruebas primero:

- `TheQuotedScopeShowsTheAddedPhase`: tras agregar «Integraciones», `GET /projects/{id}/quoted-scope` → las tres fases en el mismo orden,
  «Integraciones» con `optional` y `accepted` verdaderos y su ítem «Conector con el ERP» con 8 h, «App móvil» y «Descubrimiento» como
  antes; ítem suelto, supuestos y exclusiones iguales; el texto crudo no contiene `1234567` ni `7654321`. Deja
  **`projects_quoted_scope_with_added_phase.json`**.
- `TheQuotationAndItsApprovalDoNotChange`: con el cliente de Lina (`setup.Lead`, que ya pide `projects.read`), el texto crudo de
  `GET /projects/quotations/{quotationId}` antes y después de agregar la fase es idéntico, con `status` `Approved` y
  `acceptedOptionalPhaseIds` `[MobilePhase]`.

RED: si pasan a la primera (el paso 2 ya acepta la fase en la foto y el lector existe), el reporte lo dice así; su rojo de control es no
reemplazar `QuotedScope` en `AddOptionalPhase` (no se commitea). Cambio: ninguno esperado.

**Paso 8 — documentación.** `dotnet test tests/ArchitectureTests --filter
"FullyQualifiedName~ProjectsLayerTests|FullyQualifiedName~ValidationErrorKey"` en verde sin tocar ninguna prueba de arquitectura (si
alguna pide un cambio, el diseño está mal: se para y se revisa). README, sección «Proyectos (agregar después una fase opcional)»: la ruta
(permiso, `If-Match`, sin cuerpo, 201 con el tablero y `Location`), `availableOptionalPhases` en el tablero (siempre presente, vacía en un
proyecto en blanco), la acción `AddOptionalPhase`, los errores y su orden (403, 404, 412, 409, 422; 428 sin `If-Match`), que la fase sale de
la foto del alcance y no de la cotización, la única transición de la foto (`accepted` de esa fase) y que la cotización y su
`AcceptedOptionalPhaseIds` no cambian; sin migración. Commit `docs(projects): …`.

Cobertura de criterios: CA-1 → pasos 1, 2, 3, 4, 5; CA-2 → pasos 2, 3, 6; CA-3 → pasos 1, 3 (auditoría), 5 (fila de auditoría), 7.

## 7. Atajos prohibidos

- Leer la fase de `quotations.quotations` (o de su `jsonb`) con SQL crudo, o referenciar `Modules.Quotations.*` desde `Modules.Projects.*`.
- Cambiar la cotización, su estado o su `ProjectApproval.AcceptedOptionalPhaseIds` para «sumar» la fase.
- Editar la foto por dentro (listas mutables, `set` público en `QuotedPhase`) en vez de reemplazarla por un `QuotedScope` nuevo; tocar
  nombres, ítems, horas, supuestos o exclusiones de la foto.
- Crear la épica con `AddEpic` y las historias con `AddStory` (nacerían sin `SourcePhaseId`, con `OutOfScope = true` y sin `SourceItemId`), o
  copiar la lógica de posición y numeración en vez de extraer `NextEpicPosition` y usar `NextStoryNumber`.
- Reutilizar un número `HU-n` ya entregado o numerar desde `Stories.Count`.
- Poner la regla «qué fases están disponibles» en el compositor o en el endpoint: vive en `Project.AvailableOptionalPhases` /
  `QuotedScope.ExcludedOptionalPhases`.
- Omitir `availableOptionalPhases` o mandarla `null` en un proyecto en blanco.
- Armar el status HTTP a mano en el handler o en el endpoint; un 409 o un 422 desde el endpoint.
- Usar `IAuditRecorder`, o probar sólo el 201 sin la fila de auditoría.
- Saltarse `If-Match` (`ProjectsIfMatch.RequireVersion`) o `ProjectVersions.Ensure`.
- Una migración (no hace falta ninguna) o relajar una prueba de arquitectura.
- Ajustar lo que afirma una prueba existente: sólo cambian las listas literales de `allowedActions` nombradas en § 5.
- Simular en integración el repositorio, el `DbContext` o el compositor: los dobles sólo en las unitarias y sólo como las vecinas.
- Pruebas tautológicas (el esperado calculado con `ExcludedOptionalPhases`, `ProjectBoardActions` o el compositor): los esperados son los
  literales del seed («Integraciones», `HU-5`, «Conector con el ERP», las listas de acciones escritas).
- Evidencia tomada a mano.
- Datos reales en un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- Los textos de los `<summary>` y de los `message` en inglés de las excepciones, siempre que los `<summary>` tuteen.
- Si `AddProjectOptionalPhaseHandler` vive en `ProjectOptionalPhases.cs` o en `ProjectBoardWrites.cs`, mientras quede en
  `Modules.Projects.Application`.
- La forma interna de `WithOptionalPhaseAccepted` (`with` sobre el record o constructor), mientras devuelva una instancia nueva y deje la
  original igual.
- Si las pruebas de integración abren el tablero con `OpenedBoard.OpenAsync` o con `SetUpApprovedAsync` y un `POST /from-quotation` propio.
- Cómo se lee la actividad sin actor en `ACallerWithoutMembershipStillAdds`, siguiendo lo que ya hacen las pruebas vecinas del handler.
- El orden de los commits dentro de un paso.
