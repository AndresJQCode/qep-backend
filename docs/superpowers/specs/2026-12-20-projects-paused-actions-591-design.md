# Proyectos: `pausedActions` en el tablero y el detalle de historia de un proyecto pausado

Tarjeta 591 — `[backend] Proyectos: pausedActions en el tablero y el detalle de historia de un proyecto pausado`
(<https://trello.com/c/1yJbojp1>). Rama `feature/projects-paused-actions-591`. Se apoya en la rebanada de pausar y reanudar
(`docs/superpowers/specs/2026-12-20-projects-pause-resume-design.md`, merge `40d71d2f6`), ya en `develop`.

## 1. Qué y por qué

Pedido de la tarjeta, literal:

> **Qué y por qué.** Con el proyecto `Paused`, `GET /projects/{id}` trae `allowedActions` sólo con `Resume` y el detalle de historia viene con `[]` (merge `40d71d2f6`, tarjeta https://trello.com/c/hjA5ZhVN). La pantalla debe mostrar los controles apagados con su motivo, nunca escondidos, pero sin esa lista no sabe cuáles tendría la persona y tendría que copiar la regla de permisos en el cliente (prohibido: el contrato lo manda la pantalla). Viene de https://trello.com/c/5eEfY5XH. Necesidad: https://trello.com/c/Xz3nDjlk.
>
> **Contrato** (verificado en el código, `ProjectBoardActions` y `ForStoryAsync` en `ProjectStories.cs`, `ProjectBoardDto` en `ProjectBoardDtos.cs`):
> - Rutas: sin rutas nuevas. Cambian las respuestas de `GET /api/v1/tenants/{tenantId}/projects/{id}` (y de toda respuesta que devuelva el tablero: pause, resume, escrituras) y del detalle de historia.
> - Campos: `pausedActions: string[]`, siempre presente, `[]` en `Active`. En `Paused`, el tablero trae lo que daría `ProjectBoardActions.For(…, Active)` sin `Pause`; el detalle de historia, lo que daría `ForStoryAsync(…, Active, canDelete)`. Mismos nombres de acción que `allowedActions`. Con `Paused`, `allowedActions` no cambia (sólo `Resume`).
> - Errores: ninguno nuevo.
> - Lo que no cambia: `allowedActions` (qué se puede hacer ahora), el 422 `projects.project.paused` en toda escritura, permisos y rutas.
>
> **Requisitos:** el frontend ya lee `pausedActions` si llega (ausente = `[]`). Pruebas: proyecto pausado con y sin `projects.manage` / `projects.work`, historia con `DeleteStory` y sin él.
>
> **Decisiones pendientes del owner:** ninguna (nombres de acción idénticos a `allowedActions`).
> **Habilita:** https://trello.com/c/5eEfY5XH

Criterios de aceptación (derivados de la tarjeta):

1. **CA-1.** El tablero de un proyecto `Active` trae `pausedActions: []`.
2. **CA-2.** El tablero de un proyecto `Paused` trae en `pausedActions` las acciones de `ProjectBoardActions.For(…, Active)` sin `Pause`,
   según permisos (con y sin `projects.manage`, con y sin `projects.work`), y `allowedActions` sigue sólo con `Resume` (o vacía sin
   `projects.manage`).
3. **CA-3.** El detalle de historia de un proyecto `Active` trae `pausedActions: []`.
4. **CA-4.** El detalle de historia de un proyecto `Paused` trae las acciones de `ForStoryAsync(…, Active, canDelete)`, con `DeleteStory`
   sólo si `canDelete` sería verdadero, y `allowedActions` sigue `[]`.
5. **CA-5.** Toda respuesta que devuelve el tablero o el detalle (pause, resume, escrituras) lleva el campo.

Prototipo: no aplica (backend).
Necesidad: https://trello.com/c/Xz3nDjlk
Evidencia: API

## 2. Diseño

Todo vive en `Modules.Projects.Application`; no hay cambios de dominio, infraestructura, endpoints, permisos ni migraciones.

**Fuente única de las acciones — `ProjectBoardActions` (`ProjectStories.cs`).** Sigue siendo el único lugar donde se decide qué acción
sale con qué permiso y qué estado (patrón «una sola fuente de `allowedActions`», calco de `ProjectQuotationActions`). Se le agregan dos
métodos públicos que **reutilizan** `For` y `ForStoryAsync` con `ProjectStatus.Active`, sin copiar la regla de permisos:

```csharp
/// Lo que el tablero ofrecería con el proyecto activo, sin Pause; vacía si el proyecto no está pausado.
public static IReadOnlyList<string> PausedFor(IExecutionContext executionContext, ProjectStatus status) =>
    status == ProjectStatus.Paused
        ? [.. For(executionContext, ProjectStatus.Active).Where(action => action != nameof(ProjectBoardAction.Pause))]
        : [];

/// Lo que el detalle ofrecería con el proyecto activo; vacía si el proyecto no está pausado.
public static async Task<IReadOnlyList<string>> PausedForStoryAsync(
    IExecutionContext executionContext, ProjectStatus status, Func<Task<bool>> canDelete) =>
    status == ProjectStatus.Paused ? await ForStoryAsync(executionContext, ProjectStatus.Active, canDelete) : [];
```

`For` y `ForStoryAsync` no cambian de comportamiento: `allowedActions` sigue igual en los dos estados.

**Regla de borrado consultada una sola vez — `ProjectStoryDetailComposer.ComposeAsync`.** Pasa la misma lambda
`() => CanDeleteAsync(tenantId, project, story, cancellationToken)` a `ForStoryAsync(…, project.Status, …)` (para `AllowedActions`) y a
`PausedForStoryAsync(…, project.Status, …)` (para `PausedActions`). Por construcción sólo una de las dos la evalúa: `Active` la evalúa
`ForStoryAsync` y `PausedForStoryAsync` devuelve `[]` sin llamarla; `Paused` es al revés. Así el puerto de tiempo
(`IProjectStoryTimeProbe.HasTimeAsync`) se sigue consultando como mucho una vez por detalle, y ahora también con el proyecto pausado, porque
la pantalla necesita saber si `DeleteStory` estaría encendido. `CanDeleteAsync` no cambia (permiso `projects.manage`,
`Project.CanRemoveStory`, sin tiempo); sólo su `<summary>`, que hoy dice que no se llama con el proyecto pausado.

**Compositor del tablero — `ProjectBoardComposer.ComposeAsync` (`ProjectReads.cs`).** Agrega
`ProjectBoardActions.PausedFor(executionContext, project.Status)` como último argumento del `ProjectBoardDto`. Como leer, pausar, reanudar,
agregar una fase, borrar una historia, crear o renombrar una épica y crear un proyecto devuelven el tablero por este compositor, todas esas
respuestas llevan el campo sin tocar sus handlers (CA-5). Lo mismo con el detalle: leer, editar, mover y crear una historia pasan por
`ProjectStoryDetailComposer`.

**DTOs (BFF) — `ProjectBoardDto` (`ProjectBoardDtos.cs`) y `ProjectStoryDetailDto` (`ProjectStoryDtos.cs`).** Cada uno gana
`IReadOnlyList<string> PausedActions`, justo después de `AllowedActions` (en el detalle, entre `AllowedActions` y `Version`). Viaja siempre,
`[]` (nunca `null` ni omitida) en `Active`: es una colección que la pantalla recorre, y una omitida la obligaría a conocer el estado para
dibujar. El `<summary>` de cada DTO explica el motivo, como pide la regla BFF: la pantalla dibuja los controles apagados con su motivo y no
los esconde, y sin esta lista tendría que copiar la regla de permisos y de borrado en el cliente; `AllowedActions` dice qué se puede hacer
ahora, `PausedActions` qué se podría hacer al reanudar, con los mismos nombres. El `<param name="AllowedActions">` de `ProjectBoardDto` se
corrige para nombrar a `PausedActions`.

Alternativas descartadas:

- **Camino corto: que la pantalla deduzca las acciones del `status` y de los permisos de la sesión.** La tarjeta lo prohíbe: copia en el
  cliente la regla de permisos y la de borrado (alcance y tiempo), que el cliente ni siquiera puede ver.
- **Cambiar `allowedActions` por objetos `{ name, enabled, reason }`.** Rompe el contrato de `allowedActions`, que la tarjeta deja igual, y
  al frontend que ya lo lee.
- **Mandar `pausedActions` sólo con `Paused` (omitida o `null` en `Active`).** La tarjeta la fija siempre presente; las colecciones de tamaño
  variable viajan vacías, no ausentes (precedente: `AvailableOptionalPhases`).
- **Calcular la lista en cada handler o en el endpoint.** Duplica la regla en ocho lugares; la fuente única es `ProjectBoardActions` y los
  dos compositores ya son el único camino de salida.
- **Copiar dentro de `PausedFor` la lista de acciones de `For`.** Duplicaría la regla de permisos; `PausedFor` reutiliza `For(…, Active)` y
  sólo quita `Pause`.
- **Resolver `CanDeleteAsync` antes y pasar un `bool` a las dos listas.** Consultaría el puerto de tiempo aunque no haga falta (sin
  `projects.manage`, el `&&` ya corta; con `Active` y sin la lambda perezosa, se perdería la garantía de «sólo si hace falta» que
  `ForStoryAsync` ya da). Se conserva la lambda.

Términos: ninguno nuevo. «Pausado» (`Paused`) ya está en `docs/glosario.md`; `pausedActions` se nombra como en el contrato.

## 3. Código a imitar

- `ProjectBoardActions.PausedFor` / `PausedForStoryAsync`: `ProjectBoardActions.For` y `ProjectBoardActions.ForStoryAsync`, en
  `src/Modules/Projects/Modules.Projects.Application/ProjectStories.cs` (misma clase, mismos nombres por `nameof(ProjectBoardAction.…)`).
- Campo nuevo de colección siempre presente en el DTO, con el motivo en el `<summary>`: `AvailableOptionalPhases` en `ProjectBoardDto`,
  `src/Modules/Projects/Modules.Projects.Application/ProjectBoardDtos.cs`.
- Pruebas unitarias del tablero por permisos: `ThePausedBoardShowsWhoAndWhenAndOffersOnlyResume`, en
  `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectReadsHandlerTests.cs`.
- Pruebas unitarias del detalle pausado y del borrado: `TheStoryOfAPausedProjectOffersNoAction`, en
  `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectStoryDetailComposerTests.cs` (con `FakeProjectStoryTimeProbe.WithTime` de
  `ProjectsTestDoubles.cs` para la historia con tiempo).
- Pruebas de pausar y reanudar en la respuesta: `PausingSavesAuditsAndReturnsThePausedBoard` y
  `ResumingSavesAuditsAndReturnsTheActiveBoard` en `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectPauseHandlerTests.cs`.
- Integración del tablero pausado por cliente: `APausedProjectStillReadsAndOffersOnlyResume`, en
  `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectPauseApiTests.cs`.
- Integración del detalle con y sin `DeleteStory`, con tiempo sembrado: `TheDetailOffersDeleteOnlyForAnAddedStoryWithoutTime`, en
  `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectStoryAddDeleteApiTests.cs` (`SeededStoryTime` y
  `OpenAsync(configureServices: time.Replace())` de `ProjectsApiHarness.cs`).
- Evidencia: el parámetro `evidenceFile` de `ProjectsApiHarness.SendAsync`, que llama a `ApiEvidence.WriteAsync`
  (`tests/Shared/ApiEvidence.cs`); no se escribe otro helper.

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Las APIs se construyen como backend for frontend» y «Qué significa eso en concreto»: la lista la calcula el servidor para que
  la pantalla no replique permisos ni borrado; viaja siempre, vacía en `Active`; los nombres de acción viajan por nombre; el motivo va en el
  `<summary>` de cada DTO.
- `CLAUDE.md`, «No inventar»: los nombres de acción son los de `ProjectBoardAction`; no hay acción, campo ni código de error nuevo fuera
  de `pausedActions`.
- `CLAUDE.md`, «La autoridad es el código»: se corrigen los `<summary>` que dejan de ser ciertos: `ProjectBoardActions` (clase y
  `ForStoryAsync`, «sólo se consulta si el proyecto no está pausado»), `ProjectStoryDetailComposer.CanDeleteAsync` («no llama esto con el
  proyecto pausado»), `ProjectBoardDto` (`<summary>` y `<param name="AllowedActions">`), `ProjectStoryDetailDto` y, si lo menciona,
  `ProjectBoardComposer`.
- `CLAUDE.md`, «Aislamiento de tenant, doble capa» y «Un permiso nuevo necesita dos mitades»: no cambian; no hay permiso ni ruta nueva.
- `CLAUDE.md`, «Ningún status HTTP se arma a mano en un handler»: no hay error nuevo; el 422 `projects.project.paused` sigue igual.
- `CLAUDE.md`, «Convenciones del backend» y `tests/ArchitectureTests/ArchitectureTests/ProjectsLayerTests.cs`: ninguna referencia nueva.
- `CLAUDE.md`, «TDD obligatorio» y «Verificación»: RED con el build o la prueba unitaria en rojo, GREEN con unitarias e integración filtrada
  por nombre; el implementador no corre el gate.
- `CLAUDE.md`, «Ejecución de planes: por bloques»: los pasos 1–4 (unitarias) son un bloque y el paso 5 (integración) otro.
- `CLAUDE.md`, «Edita los `.cs` con la herramienta de edición» y «Cómo se escriben los mensajes»: `<summary>` tuteando y sin mojibake.
- `CLAUDE.md`, «`docs/estado.md` se actualiza en `develop`, al mergear»: la rama no lo toca.
- `.claude/rules/pruebas-y-entorno-local.md`, «La lógica nueva se prueba con pruebas unitarias o de contrato»: las listas por permiso y
  estado se cubren en `*.UnitTests`; la integración sólo prueba que el campo viaja por HTTP con el camelCase y en cada respuesta.
- `.claude/rules/pruebas-y-entorno-local.md`, «El stub de desarrollo concede sólo los permisos de tenancy por defecto»: cada cliente pide sus
  `projects.*` por `X-Permissions` con los helpers del harness (`CreateManagerMemberClient` = read + manage, `CreateWorkerClient` = read +
  work, `CreateReader` = read).
- No hay regla de `.claude/rules/` propia del módulo Projects (`pipeline.md` es el embudo de ventas, otro módulo).

## 5. Archivos

Producción (`src/Modules/Projects/Modules.Projects.Application/`):

- `ProjectStories.cs` — `ProjectBoardActions.PausedFor` y `PausedForStoryAsync`; `ProjectStoryDetailComposer.ComposeAsync` pasa la
  lista nueva al DTO; `<summary>` de `ProjectBoardActions`, `ForStoryAsync` y `CanDeleteAsync` corregidos.
- `ProjectReads.cs` — `ProjectBoardComposer.ComposeAsync` pasa `ProjectBoardActions.PausedFor(…)` al DTO.
- `ProjectBoardDtos.cs` — `ProjectBoardDto.PausedActions` (después de `AllowedActions`) y su motivo en el `<summary>`.
- `ProjectStoryDtos.cs` — `ProjectStoryDetailDto.PausedActions` (entre `AllowedActions` y `Version`) y su motivo en el `<summary>`.

Pruebas:

- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectReadsHandlerTests.cs` — CA-1 y CA-2 por el handler de leer.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectStoryDetailComposerTests.cs` — CA-3 y CA-4 por el compositor.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectPauseHandlerTests.cs` — CA-5 en las respuestas de pausar y reanudar.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectPauseApiTests.cs` — CA-2, CA-4 y CA-5 por HTTP, con la evidencia.

Ningún otro archivo construye `ProjectBoardDto` ni `ProjectStoryDetailDto` (sólo los dos compositores), así que ninguna prueba existente
cambia para compilar. Ninguna aserción existente cambia.

## 6. Pasos

Los esperados son literales escritos a mano a partir de la tarjeta y del orden de `ProjectBoardActions.For` que ya fijan las pruebas
vecinas (`["MoveStory", "EditStory", "CreateStory", "CreateEpic", "RenameEpic", "AddOptionalPhase", "Pause"]`), nunca calculados con
`ProjectBoardActions`.

**Bloque 1 — unitarias y producción.**

1. **Tablero (CA-1, CA-2).** En `ProjectReadsHandlerTests.cs`, con el helper existente `BoardAsync(project, params string[] permissions)`:
   - `TheBoardOfAnActiveProjectHasNoPausedActions`: proyecto `Stored()` activo, con read + work + manage → `board.PausedActions` vacía.
   - `ThePausedBoardListsWhatEachCallerCouldDoOnceResumed`: `project.Pause(MemberId, …)`; con read + work + manage →
     `PausedActions == ["MoveStory", "EditStory", "CreateStory", "CreateEpic", "RenameEpic", "AddOptionalPhase"]` y
     `AllowedActions == ["Resume"]`; con read + manage → `["CreateStory", "CreateEpic", "RenameEpic", "AddOptionalPhase"]` y
     `AllowedActions == ["Resume"]`; con read + work → `["MoveStory", "EditStory"]` y `AllowedActions` vacía; con read → ambas vacías.

   RED: el build falla (`ProjectBoardDto` no tiene `PausedActions`): la evidencia es la salida del build. GREEN: agrega `PausedActions` a
   `ProjectBoardDto`, `ProjectBoardActions.PausedFor(IExecutionContext, ProjectStatus)` y el argumento en `ProjectBoardComposer.ComposeAsync`.

2. **Detalle (CA-3, CA-4).** En `ProjectStoryDetailComposerTests.cs`, armando el proyecto como `TheStoryOfAPausedProjectOffersNoAction`
   (cotización con alcance vacío, `project.AddStory("Soporte posterior", …)` = historia agregada, que se puede borrar) y un compositor por
   juego de permisos:
   - `TheStoryOfAnActiveProjectHasNoPausedActions`: activo, read + work + manage → `Story.PausedActions` vacía y
     `Story.AllowedActions == ["MoveStory", "EditStory", "DeleteStory"]`.
   - `TheStoryOfAPausedProjectListsWhatEachCallerCouldDoOnceResumed`: pausado; read + work + manage →
     `PausedActions == ["MoveStory", "EditStory", "DeleteStory"]`; read + manage → `["DeleteStory"]`; read + work →
     `["MoveStory", "EditStory"]`; read → vacía. En todos, `AllowedActions` vacía.
   - `ThePausedStoryOffersNoDeleteWhenItCouldNotBeDeleted`: pausado, read + work + manage; (a) la historia agregada con su id en
     `FakeProjectStoryTimeProbe.WithTime` → `["MoveStory", "EditStory"]`; (b) una historia del alcance cotizado (alcance con un ítem, como
     `TheActivityShowsColumnsForAMoveNamesForAnAssignmentAndNothingForCreatedOrEdited`, `project.Stories[0]`) → `["MoveStory", "EditStory"]`.

   RED: build en rojo (`ProjectStoryDetailDto` sin `PausedActions`). GREEN: agrega `PausedActions` a `ProjectStoryDetailDto`,
   `ProjectBoardActions.PausedForStoryAsync(IExecutionContext, ProjectStatus, Func<Task<bool>>)` y el argumento en
   `ProjectStoryDetailComposer.ComposeAsync`, con la misma lambda de `CanDeleteAsync` para las dos listas (§ 2). La prueba existente
   `TheStoryOfAPausedProjectOffersNoAction` sigue en verde sin tocarla.

3. **Pausar y reanudar devuelven el campo (CA-5, unitario).** En `ProjectPauseHandlerTests.cs`:
   - `PausingReturnsTheBoardWithWhatTheCallerCouldDoOnceResumed`: el contexto por defecto de los helpers de la clase (sólo
     `projects.manage`) → el tablero devuelto trae `AllowedActions == ["Resume"]` y
     `PausedActions == ["CreateStory", "CreateEpic", "RenameEpic", "AddOptionalPhase"]`.
   - `ResumingReturnsTheBoardWithNoPausedActions`: reanudar un proyecto pausado → `PausedActions` vacía.

   Con el GREEN del paso 1 ya pasan; si pasan al primer intento, la evidencia de RED es comentar el argumento en `ProjectBoardComposer` y ver
   la prueba en rojo (o declararlo como «verde al escribirla, cubierta por el RED del paso 1» en el comentario de cierre).

4. **`<summary>` corregidos.** `ProjectBoardActions` (clase, `ForStoryAsync`, los dos métodos nuevos), `CanDeleteAsync`, `ProjectBoardDto`
   (incluido `<param name="AllowedActions">`) y `ProjectStoryDetailDto`, según § 2 y § 4. Corre las unitarias del proyecto
   `Modules.Projects.UnitTests` completas: verde.

**Bloque 2 — integración y evidencia** (en `ProjectPauseApiTests.cs`, reutilizando `PauseAsync`, `JsonOfAsync` y `ActionsOf`; agrega
un helper privado `PausedActionsOf(JsonElement)` igual a `ActionsOf` pero sobre `"pausedActions"`).

5. **Tablero pausado por cliente (CA-2).** `APausedBoardListsWhatEachCallerCouldDoOnceResumed`: `OpenedBoard.OpenAsync`, Lina pausa en la
   versión 1; `GET opened.BoardUrl` con `CreateManagerMemberClient(Lead)` (read + manage) con
   `evidenceFile: "projects_board_paused_actions.json"` → `pausedActions == ["CreateStory", "CreateEpic", "RenameEpic", "AddOptionalPhase"]` y
   `allowedActions == ["Resume"]`; con `CreateWorkerClient(Worker)` → `["MoveStory", "EditStory"]` y `allowedActions` vacía; con
   `CreateReader` → las dos vacías. Antes de pausar, el mismo `GET` con Lina con
   `evidenceFile: "projects_board_active_paused_actions.json"` → `pausedActions` vacía y presente (`ValueKind == Array`) (CA-1).

6. **Detalle pausado con y sin `DeleteStory` (CA-3, CA-4).** `APausedStoryListsWhatEachCallerCouldDoOnceResumed`, con
   `var time = new SeededStoryTime(); OpenAsync(configureServices: time.Replace())`: Lina crea una historia (`POST opened.StoriesUrl`,
   `{ title = "Soporte posterior", serviceTypeId = opened.DevelopmentType }`, `If-Match "1"`, 201); `GET` del detalle con Lina antes de pausar
   con `evidenceFile: "projects_story_detail_active_paused_actions.json"` → `pausedActions` vacía; Lina pausa en la versión 2; luego:
   - detalle de la historia agregada con Lina, `evidenceFile: "projects_story_detail_paused_actions.json"` → `pausedActions == ["DeleteStory"]`,
     `allowedActions` vacía;
   - la misma con Walter (`CreateWorkerClient`) → `["MoveStory", "EditStory"]`;
   - `opened.StoryUrl("HU-1")` (del alcance) con Lina → vacía;
   - `time.Seed(<id de la agregada>)` y otra vez con Lina → vacía.

7. **Toda respuesta lleva el campo (CA-5).** `PauseResumeAndEveryWriteCarryPausedActions`: Lina pausa con
   `evidenceFile: "projects_pause_paused_actions.json"` (`If-Match "1"`) → `pausedActions == ["CreateStory", "CreateEpic", "RenameEpic",
   "AddOptionalPhase"]`; reanuda (`If-Match "2"`) → `pausedActions` vacía y presente; Lina crea una épica (`POST opened.EpicsUrl`,
   `{ name = "Soporte posterior" }`, `If-Match "3"`) → el tablero devuelto con `pausedActions` vacía y presente; Walter mueve HU-1
   (`POST {StoryUrl("HU-1")}/move`, `{ column = "InProgress" }`, `If-Match "4"`) → el detalle devuelto con `pausedActions` vacía y presente.

   RED de los pasos 5–7: con el bloque 1 ya en verde, el RED es la prueba corrida contra el código sin el argumento del compositor (o, si se
   escribe antes del bloque 1, el build). Mientras se itera: `dotnet test … -e DOCKER_HOST=npipe://./pipe/kiri --filter
   "FullyQualifiedName~ProjectPauseApiTests"`; al cerrar el bloque, también `ProjectStoryAddDeleteApiTests` y `ProjectsReadApiTests`
   (filtradas por clase, una a la vez) para confirmar que nada existente cambió.

Archivos de evidencia esperados en `TestResults/evidencia` (los deja `ProjectsApiHarness.SendAsync` con `evidenceFile`, vía
`ApiEvidence.WriteAsync`, con el contrato `{ prueba, peticion: { metodo, ruta, cabeceras, cuerpo }, respuesta: { status, cabeceras, cuerpo } }`
de `docs/evidencia.md` del plugin; sólo datos de seed del harness y sólo las cabeceras de contrato que `ApiEvidence` copia):

| Archivo | Prueba que lo deja | Qué muestra |
|---|---|---|
| `projects_board_active_paused_actions.json` | `APausedBoardListsWhatEachCallerCouldDoOnceResumed` | `GET` tablero activo, 200, `pausedActions: []` |
| `projects_board_paused_actions.json` | `APausedBoardListsWhatEachCallerCouldDoOnceResumed` | `GET` tablero pausado (read + manage), 200, `allowedActions: ["Resume"]`, `pausedActions` con las cuatro de gestión |
| `projects_story_detail_active_paused_actions.json` | `APausedStoryListsWhatEachCallerCouldDoOnceResumed` | `GET` detalle activo, 200, `pausedActions: []` |
| `projects_story_detail_paused_actions.json` | `APausedStoryListsWhatEachCallerCouldDoOnceResumed` | `GET` detalle pausado, 200, `allowedActions: []`, `pausedActions: ["DeleteStory"]` |
| `projects_pause_paused_actions.json` | `PauseResumeAndEveryWriteCarryPausedActions` | `POST …/pause`, 200, tablero con `pausedActions` |

Cobertura: CA-1 pasos 1 y 5; CA-2 pasos 1 y 5; CA-3 pasos 2 y 6; CA-4 pasos 2 y 6; CA-5 pasos 3 y 7.

## 7. Atajos prohibidos

- Decidir `pausedActions` fuera de `ProjectBoardActions` (en un handler, el endpoint o el compositor con su propia lista).
- Copiar en `PausedFor` o `PausedForStoryAsync` las acciones y permisos de `For`/`ForStoryAsync` en vez de llamarlos con
  `ProjectStatus.Active`.
- Cambiar lo que devuelve `allowedActions` en cualquier estado, o el 422 `projects.project.paused`.
- Omitir `pausedActions` o mandarla `null` en `Active`.
- Ofrecer `DeleteStory` en pausado sin evaluar `CanDeleteAsync` (o evaluarlo dos veces por detalle, o resolver el tiempo antes de saber si
  hace falta).
- Ajustar lo que afirma una prueba existente; las nuevas son pruebas aparte.
- Pruebas tautológicas (esperados calculados con `ProjectBoardActions`, `Enum.GetNames` o el compositor): los esperados son listas literales.
- Simular en integración el repositorio, el `DbContext` o los compositores; el único doble de integración es `SeededStoryTime`, como ya lo
  usan las vecinas.
- Evidencia tomada a mano.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- El texto exacto de los `<summary>`, siempre que tuteen y digan el motivo BFF.
- Si `PausedFor` filtra `Pause` con `Where` sobre el resultado de `For` o extrae un método privado común que `For` y `PausedFor` comparten,
  siempre que la regla de permisos quede en un solo lugar.
- Cómo arma cada prueba unitaria los contextos por permiso (un helper local o un compositor por juego) y si junta casos en `[Theory]`.
- Cómo se encadenan las versiones en las pruebas de integración, siempre que los `If-Match` sean los reales.
- El orden de los commits dentro de cada bloque.
