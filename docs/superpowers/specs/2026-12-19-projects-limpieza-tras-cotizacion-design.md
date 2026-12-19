# Proyectos: limpieza menor tras crear el proyecto desde la cotización

Tarjeta 574 — `[backend] Deuda: Proyectos, limpieza menor tras crear el proyecto desde la cotización`. Rama
`feature/projects-quotation-cleanup`, parte de `develop` `a7ec281d6`. Viene de la tarjeta 557 (https://trello.com/c/L5NbbD9d,
merge `5cc3802c4`) y de su spec `docs/superpowers/specs/2026-12-19-projects-from-quotation-design.md`.

## 1. Qué y por qué

Pedido de la tarjeta, literal:

> Deuda. Viene de https://trello.com/c/L5NbbD9d (merge 5cc3802c4 en develop). Necesidad: https://trello.com/c/Xz3nDjlk.
> Pendientes:
> - Constante única para el literal «Sin nombre» — `ListProjectsHandler.NoName`, `ProjectBoardComposer.NoName` y dos literales en
>   `ProjectsFromQuotation.cs` (vista previa y `ProjectQuotationOrigin`).
> - `ProjectsAuthorization.CanManage` y `CanSeeRates` tienen el mismo cuerpo (`HasPermission(ProjectsPermissions.Manage)`); que una
>   llame a la otra.
> - Decidir si `ProjectStoryDto.LoggedMinutes` (siempre 0) y `ProjectBoardDto.AllowedActions` (siempre `[]`) se quedan: si el
>   contrato con el frontend ya los fija para las rebanadas siguientes (559 en adelante), descartarlo; si no, quitarlos.
> - Prueba de integración que cubra el 422 `validation.failed` con mapa `errors` (`search`) por HTTP cuando `q` pasa de 200
>   caracteres (`GET …/projects`); hoy sólo hay unitarias del validador y del handler.
> - Documentar en el spec (o en el `<summary>` del DTO) que sin nombre de plan la vista previa usa el número de cotización
>   (`facts.Name ?? facts.Number`, `ProjectsQuotationSource.ListApprovedAsync`), y corregir la redacción confusa del `<summary>` de
>   `CreateProjectFromQuotationRequest` (`ProjectBoardDtos.cs`).

Criterios de aceptación (copiados de la tarjeta):

1. Una sola constante «Sin nombre» en el módulo Projects.
2. `CanManage` y `CanSeeRates` sin cuerpo duplicado.
3. `LoggedMinutes` y `AllowedActions` con decisión escrita (se quedan por contrato o se quitan).
4. Prueba de integración del 422 de `q` largo en verde.
5. La regla del nombre de la vista previa y el `<summary>` aclarados.

Decisiones pendientes del owner: ninguna. Alcance: sin cambio de contrato HTTP ni de arquitectura.

Prototipo: no aplica (deuda técnica)
Necesidad: https://trello.com/c/Xz3nDjlk
Evidencia: ninguna — ningún endpoint ni contrato cambia; la prueba nueva fija un 422 que ya existe, y las demás piezas son
refactor y documentación.

## 2. Diseño

Todo vive en `Modules.Projects.Application` (más pruebas). Ningún archivo de Domain, Infrastructure, Api ni Bootstrapper cambia.
Términos del glosario (`docs/glosario.md`): **Proyecto**, **Historia**, **Responsable del proyecto** y **Cotización de proyecto**
(«tablero» se usa en su sentido de la definición de **Historia**).

**Cambios mínimos y localizados.** La rama `feature/projects-story-detail-edit-move` (tarjeta 559, rebanada 2: mover y editar
historias) toca el mismo módulo en paralelo y va a escribir en `ProjectBoardComposer` (las acciones del tablero), en
`ProjectBoardDtos.cs` y quizá en `ProjectsAuthorization`. Por eso aquí: no se reescribe ninguna línea de `<summary>` que no haya que
corregir, la documentación nueva entra como líneas `<param>` **añadidas**, y la firma de `ProjectBoardComposer.ComposeAsync` y el
cuerpo del `new ProjectBoardDto(...)` no se tocan salvo el literal.

- **Criterio 1 — una sola constante.** `ProjectBoardComposer` (`ProjectReads.cs:191`) pasa de `private const string NoName` a
  `internal const string NoName = "Sin nombre"`. Se borra `ListProjectsHandler.NoName` (`ProjectReads.cs:31`) y sus dos usos (`:50`,
  `:70`) leen `ProjectBoardComposer.NoName`; los dos literales de `ProjectsFromQuotation.cs` (`:87` vista previa, `:166`
  `ProjectQuotationOrigin`) también. Patrón del repo: la constante vive en el composer y los demás handlers del módulo la leen —
  `LoanDtoComposer.UnknownName` (lo usa `ListLoanInstallments`), `SupportTicketDtoComposer.UnknownName`,
  `ChargeDtoComposer.UnknownCustomerName`. Se conserva el nombre `NoName` (el de la tarjeta y el de `MemberDisplayName.NoName`).
- **Criterio 2 — sin cuerpo duplicado.** `CanManage` (`ProjectsAuthorization.cs:30`) conserva el cuerpo
  `executionContext.HasPermission(ProjectsPermissions.Manage)`; `CanSeeRates` (`:25`) pasa a `=> CanManage(executionContext)`. Así la
  regla vive en el método de nombre general y la de tarifas dice por qué la reutiliza («la tarifa la ve quien gestiona»). El
  `<summary>` de `CanManage` deja de decir «No se reutiliza `CanSeeRates`: su nombre dice tarifas» (ahora es al revés).
- **Criterio 3 — `LoggedMinutes` y `AllowedActions` se quedan.** El contrato aprobado por el owner el 2026-12-18 en la necesidad
  (https://trello.com/c/Xz3nDjlk) los fija para rebanadas siguientes: la 569 (rebanada 7, tiempo) llena `loggedMinutes` por
  historia en `GET /projects/{id}`; la 567 (rebanada 6, pausar) deja en `allowedActions` sólo `resume` con `Paused`; la 563
  (rebanada 4, proyecto en blanco) quita de `allowedActions` la de ver el alcance cotizado; y la 559 (rebanada 2) es la primera
  que agrega acciones. El código es consistente: el contrato del spec anterior ya los trae (§ 1: «`loggedMinutes` vale 0 hasta la
  rebanada 7») y el frontend los usa — su spec `2026-12-19-projects-list-create-board-design.md` (commit `9dda87318` de
  `qep-frontend`, rama `feat/projects-list-create-board`; todavía no está en `develop` de ese repo) pinta `loggedMinutes` en horas y
  lee `allowedActions` para los botones. No se encontró evidencia contraria. La decisión se escribe en cada DTO con
  `<param name="…">`, como `ProjectPlanGap` (`src/Modules/Quotations/Modules.Quotations.Domain/ProjectPlan.cs:102-104`): en
  `ProjectStoryDto` (`ProjectBoardDtos.cs:88`, hoy sin `<summary>`) un `<param name="LoggedMinutes">` y en `ProjectBoardDto`
  (`:70`) un `<param name="AllowedActions">`, cada uno con el motivo (contrato aprobado, la pantalla ya lo lee) y la rebanada que lo
  llena.
- **Criterio 4 — 422 de `q` largo por HTTP.** Una prueba en `ProjectsReadApiTests` que manda `GET /projects?q=<201 caracteres>` con
  `projects.read` y afirma 422, `code` `validation.failed` y la clave `search` en `errors` (sale de `ListProjectsQuery.Search` por
  `ErrorKeyCasing.ToCamelCasePath` en `ApiExceptionHandler`; la ruta llama `q` al parámetro, el campo del error es `search`, y eso
  no cambia). Con 200 caracteres, 200 OK. Pasa por el host real (`OpenAsync`, Testcontainers): validador registrado por
  `AddValidatorsFromAssemblyContaining` (`ProjectsRegistration.cs:85`), handler y `ApiExceptionHandler`.
- **Criterio 5 — la regla del nombre y el `<summary>`.**
  - El `Name` de la vista previa y de la cotización que espera proyecto es el nombre del plan, que en Quotations es obligatorio
    (`ProjectQuotationWriteValidator`, `ProjectQuotationValidators.cs:17-21`; `ProjectPlan.Name` es `string` no anulable). El
    respaldo del número (`facts.Name ?? facts.Number` en `GetProjectQuotationPreviewHandler`, `ProjectsFromQuotation.cs:86`;
    `ProjectPlan?.Name ?? QuotationNumber` en `ProjectsQuotationSource.ListApprovedAsync`, `src/Bootstrapper/ProjectsQuotationSource.cs:49`)
    sólo actuaría en una cotización sin plan, que la compuerta (`ProjectQuotationGate.LoadAsync`, 422 sin plan) y el filtro
    `ProjectStage != null` de `ListApprovedProjectPlansAsync` ya excluyen: es una red defensiva, no un caso de la pantalla. Se
    documenta con un `<param name="Name">` en `ProjectPreviewDto` (`ProjectBoardDtos.cs:49`) y otro en `QuotationWithoutProjectDto`
    (`:41`); el código no cambia.
  - El `<summary>` de `CreateProjectFromQuotationRequest` (`ProjectBoardDtos.cs:7-11`) hoy pega «que es el único 422 que el
    formulario sabe leer» al «400 del binding». Queda: todo anulable para que un campo ausente responda 422 `validation.failed` con
    su clave en `errors` (`name`, `quotationId`, `responsibleMemberId`), el único 422 que el formulario sabe leer para marcar el
    input, y no un 400 del binding.

Alternativas descartadas:

- **Camino corto: dejar los literales duplicados con un comentario «mantener igual a…».** Es duplicación con aviso; el criterio 1
  pide una constante y el repo ya tiene el patrón del composer.
- **Una clase nueva `ProjectsTexts` para la constante.** Inventa un lugar donde el repo ya usa el composer
  (`LoanDtoComposer.UnknownName`).
- **`CanManage => CanSeeRates(...)`.** Dejaría la regla general colgando del nombre de tarifas; es justo lo que el `<summary>` actual
  evitaba.
- **Quitar `LoggedMinutes` y `AllowedActions`.** Rompe el contrato aprobado y la pantalla del frontend, y la 559 los volvería a
  poner: cambio de contrato dos veces.
- **Mover el respaldo del nombre del adaptador a Application (`ProjectsApprovedQuotation.Name` anulable).** Cambia un puerto por una
  rama inalcanzable (el plan siempre trae nombre); la tarjeta pide documentar, no mover.
- **Probar el 422 con el handler y un validador en memoria.** Ya existe (`ListProjectsValidatorTests`); el criterio pide HTTP real
  para cubrir el registro del validador y el mapa `errors` del `ApiExceptionHandler`.

## 3. Código a imitar

| Pieza | Archivo que hace lo mismo |
| --- | --- |
| Constante «Sin nombre» en el composer, leída por otros handlers | `src/Modules/Loans/Modules.Loans.Application/LoanDtoComposer.cs:30` y su uso en `src/Modules/Loans/Modules.Loans.Application/ListLoanInstallments.cs:83` |
| 422 `validation.failed` con `errors` por HTTP en la lista de proyectos | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsReadApiTests.cs:105-109` (`status=Archived` → `errors.status`), con `ProjectsApiHarness.OpenAsync`, `CreateReader` y `ProblemOfAsync` (`tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsApiHarness.cs:126,198,211`) |
| `<param>` en un record posicional | `src/Modules/Quotations/Modules.Quotations.Domain/ProjectPlan.cs:102-104` (`ProjectPlanGap`) |
| Handler de lectura con puertos dobles | `tests/Modules/Projects/Modules.Projects.UnitTests/ListProjectsValidatorTests.cs:24-40` (arma `ListProjectsHandler` con `FakeProjectRepository`, `FakeProjectsMemberDirectory`, `FakeProjectsQuotationSource`) |
| Vista previa y creación con dobles | `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectFromQuotationHandlerTests.cs` (`Facts(...)`, `PreviewHandler()`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Las APIs se construyen como backend for frontend»: el motivo va en el DTO; por eso la decisión del criterio 3 y la
  regla del nombre se escriben en `ProjectBoardDtos.cs` y no sólo aquí.
- `CLAUDE.md`, «TDD obligatorio» (RED antes que GREEN con evidencia literal): en lo que ya funciona el RED se obtiene por mutación
  (§ 6).
- `CLAUDE.md`, «No inventar» y «La autoridad es el código»: los campos y rutas citados existen; la clave del error es `search`
  porque así la arma el código.
- `CLAUDE.md`, «Un caso de uso con texto libre lleva validador…» y «Ningún status HTTP se arma a mano»: el 422 sale de
  `ListProjectsValidator` por `src/Api/ApiExceptionHandler.cs:94-95`.
- `CLAUDE.md`, «Specs, planes y contratos no piden aprobación»: sin contrato nuevo ni prueba de `tests/ArchitectureTests/` tocada;
  nada que registrar como aviso.
- `CLAUDE.md`, «`docs/estado.md` se actualiza en `develop`, al mergear»: la rama no lo toca.
- `CLAUDE.md`, «Edita los `.cs` con la herramienta de edición» y «Cómo se escriben los mensajes» (comentarios que tutean, tildes sin
  mojibake en «Sin nombre», «sólo», «cotización»).
- `.claude/rules/pruebas-y-entorno-local.md`, «La lógica nueva se prueba con pruebas unitarias…; un host con Postgres, sólo para lo
  que de verdad toca la base, el HTTP o el hub»: las pruebas de «Sin nombre» y de la autorización son unitarias; sólo el criterio 4
  levanta host, porque lo que se prueba es el HTTP.
- `.claude/rules/pruebas-y-entorno-local.md`, «El stub de desarrollo concede sólo los permisos de tenancy»: el cliente pide
  `projects.read` (`CreateReader`).
- `.claude/rules/pruebas-y-entorno-local.md`, «Un named pipe en `DOCKER_HOST` se escribe distinto…»: en Windows
  `-e DOCKER_HOST=npipe://./pipe/kiri`; en el Mac, Docker Desktop sin `DOCKER_HOST`.

## 5. Archivos

- `src/Modules/Projects/Modules.Projects.Application/ProjectReads.cs` (modificar): `ProjectBoardComposer.NoName` interno; sin
  `ListProjectsHandler.NoName`.
- `src/Modules/Projects/Modules.Projects.Application/ProjectsFromQuotation.cs` (modificar): los dos literales leen
  `ProjectBoardComposer.NoName`.
- `src/Modules/Projects/Modules.Projects.Application/ProjectsAuthorization.cs` (modificar): `CanSeeRates => CanManage(...)` y los
  dos `<summary>`.
- `src/Modules/Projects/Modules.Projects.Application/ProjectBoardDtos.cs` (modificar): `<summary>` de
  `CreateProjectFromQuotationRequest`; `<param>` de `Name` en `QuotationWithoutProjectDto` y `ProjectPreviewDto`, de
  `AllowedActions` en `ProjectBoardDto` y de `LoggedMinutes` en `ProjectStoryDto`.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectReadsHandlerTests.cs` (nuevo): «Sin nombre» en la lista y el tablero, y
  `quotationsWithoutProject` según el permiso.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectFromQuotationHandlerTests.cs` (modificar): «Sin nombre» en la vista
  previa y la creación; respaldo del número en la vista previa; `Facts(...)` gana `customerName` y `planName` opcionales.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsReadApiTests.cs` (modificar): el 422 de `q` largo.

## 6. Pasos

Un solo bloque, un implementador, un commit por paso (conventional commits en inglés). Las piezas 1, 2 y 5 no traen comportamiento
nuevo: la prueba se escribe primero, pasa en verde contra el código actual, y el **RED se evidencia por mutación** (se cambia a
mano el literal o la condición, se corre y se copia la salida roja, se revierte); después el refactor la deja verde.

Comandos (el implementador no corre el gate ni la suite completa):

- Unitarias: `dotnet test tests/Modules/Projects/Modules.Projects.UnitTests --filter "FullyQualifiedName~ProjectReadsHandlerTests|FullyQualifiedName~ProjectFromQuotationHandlerTests|FullyQualifiedName~ProjectRolesHandlerTests|FullyQualifiedName~ListProjectsValidatorTests"`
- Integración (Testcontainers; en el Mac con Docker Desktop, en Windows más `-e DOCKER_HOST=npipe://./pipe/kiri`):
  `dotnet test tests/Modules/Projects/Modules.Projects.IntegrationTests --filter "FullyQualifiedName~ProjectsReadApiTests.ASearchLongerThan200CharactersIs422WithTheSearchField"`

**Paso 1 — una sola constante «Sin nombre» (criterio 1).** Pruebas primero, con el literal `"Sin nombre"` escrito en la prueba (no
la constante):

- `ProjectReadsHandlerTests.AMissingResponsibleOrCustomerNameShowsSinNombreInTheList`: `ListProjectsHandler` con una fila cuyo
  responsable no está en `FakeProjectsMemberDirectory.Names` y una `ProjectsApprovedQuotation` con `CustomerName = null`, como
  gestor → `ResponsibleName` y `QuotationsWithoutProject[0].CustomerName` valen `"Sin nombre"`.
- `ProjectReadsHandlerTests.AMissingResponsibleNameShowsSinNombreOnTheBoard`: `GetProjectHandler` con un proyecto guardado en
  `FakeProjectRepository` (`Project.CreateFromQuotation`) y sin nombre para el responsable → `ResponsibleName == "Sin nombre"`.
- `ProjectFromQuotationHandlerTests.AMissingCustomerNameShowsSinNombreInThePreviewAndTheProject`: `Facts(customerName: null)` →
  la vista previa trae `CustomerName == "Sin nombre"`, y el proyecto creado (en `FakeProjectRepository.Stored`) también.

RED por mutación: cambia los cuatro sitios a otro texto, corre, copia la salida, revierte. Cambio: `ProjectBoardComposer.NoName`
`internal`, se borra `ListProjectsHandler.NoName` y los cuatro usos leen `ProjectBoardComposer.NoName`. Verde: las tres nuevas. Las de integración de la lista y la creación no se corren en este
paso: lo que viaja no cambia.

**Paso 2 — `CanSeeRates` llama a `CanManage` (criterio 2).** Prueba primero:
`ProjectReadsHandlerTests.AReaderGetsNullQuotationsWithoutProjectAndAManagerGetsThem` (`ListProjectsHandler` con `Read` →
`QuotationsWithoutProject` es `null`; con `Read` + `Manage` → la lista con la cotización del doble). La protege también
`ProjectRolesHandlerTests.WithOnlyReadTheListHasNoRate` (existente, cubre `CanSeeRates`): las dos tienen que seguir verdes. RED por
mutación: `CanManage` devuelve `false`. Cambio: `CanSeeRates => CanManage(executionContext)` y los dos `<summary>`.

**Paso 3 — el 422 de `q` largo por HTTP (criterio 4).** Prueba primero, en `ProjectsReadApiTests`, **justo después** de
`TheListFiltersByStatusAndSearchesByProjectOrCustomerName` (no al final del archivo):
`ASearchLongerThan200CharactersIs422WithTheSearchField` — `OpenAsync()`, `CreateReader(factory)`; `GET {ProjectsUrl()}?q=` +
201 letras `a` → 422, `ProblemOfAsync` da `code == "validation.failed"` y `errors` contiene la clave `search`; con 200 letras → 200.
Sin `evidenceFile` (Evidencia: ninguna). RED por mutación: sube a mano el tope de `ListProjectsValidator` a 300, corre (sale 200 en
vez de 422), copia la salida, revierte. Sin cambio de producción.

**Paso 4 — la decisión de `LoggedMinutes` y `AllowedActions` y la regla del nombre (criterios 3 y 5).** Sólo documentación en
`ProjectBoardDtos.cs`, sin prueba nueva de comportamiento; la protege
`ProjectFromQuotationHandlerTests.ThePreviewNameFallsBackToTheQuotationNumberWithoutAPlanName`, que se escribe primero:
`Facts(planName: null)` → la vista previa trae `Name == "COT-0001"` (RED por mutación: quita `?? facts.Number` y el build o la
prueba fallan; revierte). Cambio: el `<summary>` corregido de `CreateProjectFromQuotationRequest`; `<param name="Name">` en
`ProjectPreviewDto` y `QuotationWithoutProjectDto` (nombre del plan, obligatorio en Quotations; el número es la red de una
cotización sin plan, que la compuerta y el filtro de `ListApprovedProjectPlansAsync` excluyen); `<param name="AllowedActions">` en
`ProjectBoardDto` y `<param name="LoggedMinutes">` en `ProjectStoryDto` (se quedan por el contrato del 2026-12-18 de la necesidad
Xz3nDjlk; la pantalla ya los lee; los llenan las rebanadas 2, 4 y 6 y la rebanada 7). `dotnet build` de
`src/Modules/Projects/Modules.Projects.Application` sin advertencias (con `TreatWarningsAsErrors`, un `<param>` con un nombre que no
existe rompe el build).

## 7. Atajos prohibidos

- Dejar un literal «Sin nombre» con un comentario «igual al de…», o crear una segunda constante en otro archivo del módulo.
- Escribir la prueba comparando contra `ProjectBoardComposer.NoName` (tautológica): el esperado es el literal `"Sin nombre"`.
- Tocar el contrato HTTP: renombrar `q`, cambiar la clave `search`, quitar o volver anulables `LoggedMinutes` o `AllowedActions`.
- Borrar los DTO o sus campos sin mirar las rebanadas siguientes y el frontend.
- Simular el 422 con un mock o con el handler en memoria y llamarlo «de integración»: pasa por `OpenAsync` y HTTP real.
- Reescribir el `<summary>` entero de `ProjectBoardDto` o de `ProjectBoardComposer` «de paso»: choca con la 559; sólo líneas nuevas.
- Mover la regla del nombre al adaptador o al puerto sin que la tarjeta lo pida.
- Saltarse el RED porque «ya funciona»: la evidencia por mutación es la que muestra que la prueba protege algo.

## 8. Lo que queda al criterio del implementador

- El texto exacto de los `<summary>` y `<param>`, siempre que digan el motivo, citen la necesidad y la rebanada, y tuteen.
- Si `Facts(...)` gana parámetros opcionales o se arma un `with` sobre el record en cada prueba.
- **Choque con la 559 en el merge:** quien mergee segundo a `develop` resuelve tomando la versión de la 559 en el cuerpo de
  `ProjectBoardComposer` y en el `<summary>` de `ProjectBoardDto` (es la que agrega acciones) y vuelve a aplicar encima los dos
  cambios de esta tarjeta: el literal → `NoName` interno y las líneas `<param>`. Si la 559 ya cambió `AllowedActions` o su
  `<summary>`, el `<param>` se ajusta a lo que ella dejó. En `ProjectsReadApiTests` y `ProjectsAuthorization` se conservan las dos
  versiones. Después, las unitarias del módulo y la integración filtrada de § 6.
