# Proyectos: tres datos que la pantalla del tablero necesita

Tarjeta 575 — `[backend] Proyectos: tres datos que la pantalla del tablero necesita`. Rama `feature/projects-board-three-fields`,
parte de `develop` `8b3d44268` (que ya contiene el merge `5cc3802c3` de la tarjeta https://trello.com/c/L5NbbD9d). Viene de
https://trello.com/c/hlIuX6Yq. Spec vecino del que parte: `docs/superpowers/specs/2026-12-19-projects-from-quotation-design.md`.

## 1. Qué y por qué

Pedido de la tarjeta, literal:

> **Qué y por qué.** La rebanada 1 del frontend (lista, crear desde la cotización y tablero) quedó integrada leyendo el contrato de
> https://trello.com/c/L5NbbD9d, pero a tres pantallas les falta un dato que sólo el backend tiene; hoy el frontend las lee
> tolerantes y no calcula nada en el cliente. Viene de https://trello.com/c/hlIuX6Yq. Necesidad: https://trello.com/c/Xz3nDjlk.
>
> **Contrato pedido** (verificado en el código del backend: ProjectBoardDtos.cs, ProjectQuotationDto, ProjectsFromQuotation.cs):
> - **D-1 `GET /projects/{id}`** (permiso `projects.read`): agregar a `ProjectBoardDto` `storiesDone: int` y `storiesTotal: int`
>   (no nulos), para la línea «N de M historias hechas» del tablero. Hoy el tablero sólo trae `outOfScopeCount`; el frontend no
>   cuenta historias en el cliente. Mientras no lleguen, la línea no se dibuja.
> - **D-2 `POST /projects/from-quotation` y `GET /projects/quotations/{quotationId}/project-preview`**: el 409
>   `projects.project.quotation_has_project` debe traer en `extensions` el `projectId` (Guid) del proyecto existente, para ofrecer
>   «Abrir el proyecto». Hoy el 409 llega sin extensiones y el aviso sólo ofrece «Ver proyectos».
> - **D-3 detalle de la cotización de proyecto** (`ProjectQuotationDto`): agregar `projectId: Guid?` (nulo = la cotización aún no
>   tiene proyecto), para el botón «Crear proyecto» / enlace «Ver proyecto» del detalle. El frontend ya lo lee como opcional; si
>   eligen otro nombre, avisar en esta tarjeta y se ajusta al cerrar.
> - **Lo que no cambia:** rutas, permisos, nombres de los demás campos y códigos de error del contrato aprobado.
>
> **Requisitos:** los tres campos son aditivos (un frontend viejo los ignora). Pruebas del backend por cada uno y comentar el
> `Estado` con el contrato final al integrar.

Criterios de aceptación (derivados de D-1, D-2 y D-3; la tarjeta no los trae literales):

- **CA-1 (D-1)** `GET /api/v1/tenants/{tenantId}/projects/{id}` devuelve `storiesDone` y `storiesTotal` (enteros, nunca nulos ni
  omitidos): `storiesTotal` es el número de historias del proyecto y `storiesDone` las que están en la columna `Done`. Con el seed
  de 4 historias y 2 en `Done`: `2` y `4`.
- **CA-2 (D-1)** Un proyecto sin historias devuelve `storiesDone = 0` y `storiesTotal = 0` (los dos viajan, en cero).
- **CA-3 (D-1)** La respuesta de `POST …/projects/from-quotation` (que es el mismo `ProjectBoardDto`) trae `storiesDone = 0` y
  `storiesTotal` igual al número de historias que nacieron (4 con el seed), y sigue siendo idéntica a la del `GET` del tablero.
- **CA-4 (D-2)** El segundo `POST …/projects/from-quotation` sobre la misma cotización responde `409`
  `projects.project.quotation_has_project` con `extensions.projectId` igual al `id` del proyecto que ya existe; `code` y `traceId`
  siguen en su lugar.
- **CA-5 (D-2)** Dos creaciones a la vez sobre la misma cotización: la que pierde responde 409 con `projectId` igual al `id` de la
  que ganó (también cuando el choque lo separa el índice único y no la comprobación previa).
- **CA-6 (D-2)** `GET …/projects/quotations/{quotationId}/project-preview` de una cotización que ya tiene proyecto responde 409
  `projects.project.quotation_has_project` con `extensions.projectId` del proyecto existente.
- **CA-7 (D-3)** `GET /api/v1/tenants/{tenantId}/projects/quotations/{quotationId}` (detalle de la cotización de proyecto,
  `projects.read`) trae `projectId: null` mientras la cotización no tiene proyecto, y el `id` del proyecto una vez creado.
- **CA-8 (D-3)** El `projectId` sólo sale de un proyecto del mismo tenant: el puerto no encuentra un proyecto de otra empresa
  aunque tenga el mismo `quotationId`.
- **CA-9** Nada más cambia: rutas, permisos, códigos de error y los demás campos de las tres respuestas quedan iguales.

Fuera de alcance, decisión pendiente del owner (no frena esta tarjeta y no se diseña aquí): que la vista previa (`project-preview`)
devuelva los ítems sueltos del plan (la propuesta de la tarjeta es `looseStories[]`). Hoy no los muestra y el `POST` los crea como
historias sin épica (`ProjectPreviewDto`, `<summary>`, y `Project.CreateFromQuotation`).

Prototipo: ninguno (es backend)
Necesidad: https://trello.com/c/Xz3nDjlk
Evidencia: API — cambia el contrato de tres respuestas (dos campos del tablero, la extensión del 409 y un campo del detalle de la
cotización).

## 2. Diseño

Términos del glosario (`docs/glosario.md`): **Proyecto** (`Project`), **Historia** (`ProjectStory`), **Columna** (`StoryColumn`:
Por hacer, En progreso, En revisión o Hecho) y **Cotización de proyecto** (`Quotation` con `ProjectPlan`). «Hecha» es una historia
en la columna `StoryColumn.Done`.

Los tres datos son aditivos: ningún campo se renombra ni se quita, ningún código de error ni permiso cambia, y no hay migración. Los
nombres son los que pide la tarjeta (`storiesDone`, `storiesTotal`, `projectId`): no hay desviación de contrato.

### D-1 — `storiesDone` y `storiesTotal` en el tablero (módulo Projects, Domain + Application)

- **Qué cuenta como hecha, en el código real:** `StoryColumn.Done` (`src/Modules/Projects/Modules.Projects.Domain/ProjectStory.cs:11`).
  Es la misma regla que ya usa la lista: `ProjectRepository.ListAsync` cuenta
  `story.Column == StoryColumn.Done` (`ProjectsRepositories.cs:59`) para `ProjectListItemDto.StoriesDone`. Hoy ninguna ruta mueve
  una historia de columna (todas nacen en `ToDo`, `ProjectStory.FromItem`); la regla queda lista para la rebanada de mover.
- **Domain:** propiedad derivada `public int StoriesDone => Stories.Count(story => story.Column == StoryColumn.Done);` en
  `Project` (`Project.cs`, junto a `OutOfScopeCount`, línea 67), mismo patrón. El total es `Stories.Count`, sin propiedad nueva.
  `ProjectsDbContext` la ignora como ya ignora `OutOfScopeCount` (`ProjectsDbContext.cs:166`:
  `project.Ignore(value => value.StoriesDone);`), para que EF no intente mapearla.
- **Application:** `ProjectBoardDto` (`ProjectBoardDtos.cs:79`) gana `int StoriesDone, int StoriesTotal` justo después de
  `int OutOfScopeCount` y antes de `AllowedActions`. `ProjectBoardComposer.ComposeAsync` (`ProjectReads.cs:193`, el único que
  construye el DTO) pasa `project.StoriesDone` y `project.Stories.Count`. Como crear y leer comparten el compositor, el
  `POST /from-quotation` también los trae (CA-3) y la prueba que compara las dos respuestas byte a byte sigue en verde.
- **BFF, motivo escrito en el DTO:** se agrega al `<summary>` de `ProjectBoardDto` que los conteos los da el servidor para la línea
  «N de M historias hechas», con la misma regla que la lista, para que la pantalla no repita qué columna cuenta como hecha; los dos
  viajan siempre, en cero si no hay historias.

### D-2 — `projectId` en el 409 `projects.project.quotation_has_project` (módulo Projects, Application)

- **Cómo llega a `extensions` hoy en el repo:** `ApiExceptionHandler` (`src/Api/ApiExceptionHandler.cs:115`) copia con `TryAdd`
  cada par de `IHasProblemExtensions.ProblemExtensions` (`src/BuildingBlocks/BuildingBlocks.Domain/IHasProblemExtensions.cs`) en
  `ProblemDetails.Extensions`, sin pisar `code`, `traceId` ni `errors`. `ResourceConflictException` no es sellada justo para esto
  (`ApplicationExceptions.cs:33-38`): un 409 con datos es una subclase que implementa `IHasProblemExtensions`, y el mapeo central a
  409 la sigue reconociendo por el tipo base. Ningún handler arma el status.
- **Excepción nueva** en `Modules.Projects.Application` (archivo propio `ProjectQuotationHasProjectException.cs`):

  ```csharp
  /// <summary>409 projects.project.quotation_has_project con el proyecto que ya existe en extensions.projectId, para que la pantalla
  /// ofrezca «Abrir el proyecto» sin otra consulta (tarjeta 575, D-2).</summary>
  public sealed class ProjectQuotationHasProjectException(Guid projectId, Exception? innerException = null)
      : ResourceConflictException(ProjectsErrorCodes.QuotationHasProject, "That quotation already has a project.", innerException),
        IHasProblemExtensions
  {
      public Guid ProjectId { get; } = projectId;

      public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } =
          new Dictionary<string, object?>(StringComparer.Ordinal) { ["projectId"] = projectId };
  }
  ```

  La clave es `projectId` en camelCase literal (las extensiones no pasan por la política de nombres del serializador para las
  claves del diccionario: así lo hacen `occupant` en `ConnectionInUseByBotException` y los demás).
- **Repositorio:** `IProjectRepository.ExistsForQuotationAsync` (`ProjectsPorts.cs:49`) se **reemplaza** por

  ```csharp
  /// <summary>El id del proyecto de esa cotización en el tenant, o null si no tiene. Sin seguimiento.</summary>
  Task<Guid?> FindIdForQuotationAsync(Guid tenantId, Guid quotationId, CancellationToken cancellationToken);
  ```

  Su único llamador era la compuerta. Implementación en `ProjectRepository` (`ProjectsRepositories.cs:72`):
  `dbContext.Projects.AsNoTracking().Where(p => p.TenantId == tenantId && p.QuotationId == quotationId).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct)`
  (usa el índice `IX_projects_tenant_quotation`). La misma consulta sirve a D-3. El doble de `ProjectsTestDoubles.cs:211` se
  reemplaza igual.
- **Camino 1, la compuerta** (`ProjectQuotationGate.LoadAsync`, `ProjectsFromQuotation.cs:27-32`), que comparten la vista previa
  y la creación: `if (await projects.FindIdForQuotationAsync(...) is { } existing) throw new ProjectQuotationHasProjectException(existing);`.
  Cubre CA-4 y CA-6 de una vez, porque `GetProjectQuotationPreviewHandler` y `CreateProjectFromQuotationHandler` usan la misma
  compuerta.
- **Camino 2, la carrera** (CA-5): dos creaciones a la vez pasan las dos la compuerta y las separa el índice único; hoy
  `ProjectsUnitOfWork.SaveChangesAsync` (`ProjectsUnitOfWork.cs:33-40`) lo traduce a un `ResourceConflictException` sin datos, y
  **esa traducción se queda en Infrastructure tal cual** (regla: traducir errores de base va en Infrastructure, por nombre de
  índice). La unidad de trabajo no sabe qué proyecto ganó. Lo enriquece `CreateProjectFromQuotationHandler`, que sí sabe el tenant y
  la cotización: envuelve su `SaveChangesAsync` en

  ```csharp
  catch (ResourceConflictException conflict)
      when (conflict.Code == ProjectsErrorCodes.QuotationHasProject && conflict is not ProjectQuotationHasProjectException)
  {
      // El índice único separó dos creaciones a la vez: la ganadora ya está guardada; se relee por el repositorio para dar su id.
      if (await projects.FindIdForQuotationAsync(command.TenantId, request.QuotationId!.Value, cancellationToken) is { } winner)
      {
          throw new ProjectQuotationHasProjectException(winner, conflict);
      }

      throw;
  }
  ```

  La consulta va a la base (no ve la entidad `Added` que falló) y, con `READ COMMITTED`, ve a la ganadora, que ya hizo commit
  cuando Postgres reporta la violación. No hay transacción explícita en ese handler, así que la conexión sigue usable tras el
  fallo. El `throw;` deja el 409 de siempre si la relectura no encuentra nada (no se traga nada).

### D-3 — `projectId` en `ProjectQuotationDto` (módulo Quotations, puerto + adaptador en Bootstrapper)

- **Dueños:** `ProjectQuotationDto` es de `Modules.Quotations.Application` (`ProjectQuotationDtos.cs:109`) y lo arma
  `ProjectQuotationComposer.ComposeAsync` (`ProjectQuotationComposer.cs:22`), que usan el detalle (`GetProjectQuotationHandler`) y
  todas las mutaciones de la cotización de proyecto. La tabla `projects.projects` es de `Modules.Projects`. Quotations no referencia
  Projects (`tests/ArchitectureTests/ArchitectureTests/QuotationsLayerTests.cs`), así que la lectura cruza módulos.
- **Patrón ya existente para exactamente este cruce:** `IProjectRoleDirectory` (puerto declarado en Quotations,
  `IProjectRoleDirectory.cs`) con su adaptador `Bootstrapper/ProjectRoleDirectory.cs`, que lee el **repositorio** de Projects
  (`IProjectRoleRepository`), ya filtrado por tenant. Se repite tal cual:
  - Puerto nuevo en `Modules.Quotations.Application/IQuotationProjectLookup.cs`:

    ```csharp
    /// <summary>Puerto hacia Projects (tarjeta 575, D-3): el proyecto que nació de una cotización, si nació. Declarado acá y no como
    /// referencia a Modules.Projects.Application: ningún módulo de negocio referencia a otro (QuotationsLayerTests), y el adaptador vive
    /// en Bootstrapper.</summary>
    public interface IQuotationProjectLookup
    {
        /// <summary>El id del proyecto de la cotización en el tenant, o null si no tiene. Uno de otro tenant no aparece.</summary>
        Task<Guid?> FindProjectIdAsync(Guid tenantId, Guid quotationId, CancellationToken cancellationToken);
    }
    ```

  - Adaptador `src/Bootstrapper/QuotationProjectLookup.cs`:
    `internal sealed class QuotationProjectLookup(IProjectRepository projects) : IQuotationProjectLookup`, que delega en
    `projects.FindIdForQuotationAsync(tenantId, quotationId, ct)`. Registro en `QuotationsRegistration.cs`, junto al de
    `IProjectRoleDirectory` (línea 374): `services.AddScoped<IQuotationProjectLookup, QuotationProjectLookup>();`.
    Bootstrapper ya referencia los dos módulos: **no hay referencia nueva entre módulos** ni prueba de `ArchitectureTests` que cambie.
- **Sin SQL crudo:** el adaptador pasa por el repositorio de Projects; no aplica `.claude/rules/sql-entre-modulos.md` (esa regla es
  para adaptadores que leen columnas por nombre).
- **Composer:** `ProjectQuotationComposer` recibe `IQuotationProjectLookup projects` como último parámetro del constructor y, en
  `ComposeAsync`, llama una vez `await projects.FindProjectIdAsync(tenantId, quotation.Id.Value, cancellationToken)`. Se llama
  siempre, sin mirar el estado de la cotización: el proyecto es un hecho de Projects, y si la cotización cambiara de estado después,
  el enlace al proyecto debe seguir. `ComposeRowsAsync` (la lista) y `ComposePricingAsync` no cambian.
- **DTO:** `ProjectQuotationDto` gana `Guid? ProjectId = null` como **último** parámetro (después de `string? CustomerEmail = null`),
  igual que los opcionales que se fueron agregando, para no mover los demás. Se agrega un `<item>` al `<summary>`:
  «`ProjectId` es el proyecto que nació de la cotización, o `null` si todavía no tiene; nunca omitido. Viaja a todo lector del
  detalle para que la pantalla elija entre «Crear proyecto» y «Ver proyecto» sin pedir la lista de proyectos.»
- **Aislamiento de tenant:** el detalle ya exige `projects.read` y revalida tenant en `ProjectQuotationAccess.EnsureReaderAsync`; el
  puerto recibe `tenantId` y el repositorio filtra por él (CA-8). Ningún 404 nuevo.

### Alternativas descartadas

- **Contar las historias en el cliente** con `stories[]` del tablero: es justo lo que la tarjeta descarta y repetiría en el frontend
  qué columna es «hecha».
- **`StoriesDone` calculado en el compositor sin propiedad de dominio:** dejaría la regla de «hecha» en Application; el precedente
  `OutOfScopeCount` la pone en el agregado.
- **El `projectId` dentro del `Detail` (mensaje) del 409:** la pantalla no lee el mensaje sino `code` y `extensions`
  (`ApiExceptionHandler`, comentario de `UnexpectedDetail`).
- **Enriquecer la carrera dentro de `ProjectsUnitOfWork`** (buscar la entidad `Added` en el `ChangeTracker` y releer): la unidad de
  trabajo pasaría a hacer consultas de negocio y a adivinar qué entidad chocó; el handler ya tiene el tenant y la cotización.
- **Dejar la carrera sin `projectId`:** el 409 perdedor quedaría con una forma distinta según el momento del choque, y la pantalla
  no podría ofrecer «Abrir el proyecto» en ese caso.
- **`projectId` de D-3 con una consulta SQL cruda desde Quotations a `projects.projects`** o una referencia de
  `Modules.Quotations.*` a `Modules.Projects.*`: rompe `QuotationsLayerTests`, y el repo ya tiene el puerto + adaptador para este
  cruce.
- **Guardar el `projectId` en la cotización** (columna o evento de Projects a Quotations): migración, consumidor y una copia que se
  puede desincronizar, para un dato que una lectura por índice ya da.
- **Conservar `ExistsForQuotationAsync` además del método nuevo:** dos consultas casi iguales en el puerto; su único llamador pasa al
  nuevo.

### Avisos esperados del gate

Ninguno. No cambia ningún validador (sin cambio en `ValidationErrorKeys.snapshot.txt`), ninguna prueba de
`tests/ArchitectureTests/` ni `<Modulo>LayerTests`, ninguna referencia entre módulos (el adaptador va en Bootstrapper, que ya ve a
los dos) y no hay migración.

### Lo que hay que registrar al cerrar

Contrato HTTP cambiado (aditivo), para el comentario de cierre y la tarjeta del frontend: `ProjectBoardDto.storiesDone`,
`ProjectBoardDto.storiesTotal`, `extensions.projectId` del 409 `projects.project.quotation_has_project` en
`POST …/projects/from-quotation` y `GET …/projects/quotations/{quotationId}/project-preview`, y `ProjectQuotationDto.projectId`. El
spec del frontend (`qep-frontend`, rama `feat/projects-list-create-board`) no está en el clon local (ni la rama ni el archivo
aparecen en `git log --all`), así que los nombres se toman de la tarjeta, que los fija.

## 3. Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
| --- | --- |
| `Project.StoriesDone` + `Ignore` en EF | `Project.OutOfScopeCount` (`src/Modules/Projects/Modules.Projects.Domain/Project.cs:67`) y `ProjectsDbContext.cs:166` |
| Conteo de «hecha» | `ProjectRepository.ListAsync` (`src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsRepositories.cs:59`) |
| Campos en `ProjectBoardDto` y su `<summary>` BFF | `ProjectListItemDto` (`src/Modules/Projects/Modules.Projects.Application/ProjectBoardDtos.cs:23-38`) |
| `ProjectQuotationHasProjectException` (409 con extensions) | `ConnectionInUseByBotException` (`src/Modules/Integrations/Modules.Integrations.Application/ConnectionBotOccupancy.cs:25`) |
| `FindIdForQuotationAsync` sin seguimiento | `ProjectRepository.ListQuotationIdsWithProjectAsync` (`ProjectsRepositories.cs:76`) |
| Puerto `IQuotationProjectLookup` | `IProjectRoleDirectory` (`src/Modules/Quotations/Modules.Quotations.Application/IProjectRoleDirectory.cs`) |
| Adaptador `QuotationProjectLookup` | `ProjectRoleDirectory` (`src/Bootstrapper/ProjectRoleDirectory.cs`), `QuotationCompanyLookup` (`src/Bootstrapper/QuotationCompanyLookup.cs`) |
| Opcional al final de `ProjectQuotationDto` | `CustomerEmail` (`ProjectQuotationDtos.cs:135`) y su `<item>` del `<summary>` |
| Doble del puerto en las unitarias de Quotations | `StubProjectRoleDirectory` (`tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationsTestDoubles.cs:2268`) |
| Integración con evidencia | `ProjectsReadApiTests.TheBoardReadsTheEpicsAndStories` (`SendAsync(..., evidenceFile: ...)`, `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsReadApiTests.cs:155`) |
| Estado que ninguna ruta alcanza, puesto por SQL en la prueba | `ProjectsReadApiTests.AProjectWithoutQuotationHasNoQuotedScope` (`ExecuteSqlAsync`, línea 354) |
| Prueba de repositorio con otro tenant | `ProjectPersistenceTests` (`FindAsync` con `OtherTenantId`, línea 78) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones: **las APIs son backend for frontend**; el motivo de cada campo se escribe en el DTO
  (`ProjectBoardDto` y `ProjectQuotationDto`, `<summary>`). Los campos de forma fija viajan completos, incluso en cero:
  `storiesDone`/`storiesTotal` nunca se omiten; `projectId` viaja `null`, nunca omitido.
- `CLAUDE.md` § Convenciones: **aislamiento de tenant, doble capa; 403, nunca 404** en la ruta de otra empresa. Las rutas ya llevan
  `{tenantId:guid}` y política; los handlers revalidan (`ProjectsAuthorization.EnsureAsync`, `ProjectQuotationAccess.EnsureReaderAsync`).
  Todo método de repositorio y de puerto nuevo recibe `tenantId`. El 404 `projects.project.not_found` de un proyecto que no existe
  en tu propia empresa es contrato vigente y no cambia (`ProjectsReadApiTests.AProjectOfAnotherTenantIs404`).
- `CLAUDE.md` § Convenciones: **ningún status HTTP se arma a mano en un handler**; el mapeo es central en
  `src/Api/ApiExceptionHandler.cs` (aquí vía `IHasProblemExtensions`).
- `CLAUDE.md` § Convenciones: **traducir errores de base va en Infrastructure**, por nombre de índice. La traducción del índice
  `IX_projects_tenant_quotation` se queda en `ProjectsUnitOfWork`; Application sólo enriquece la excepción de aplicación.
- `CLAUDE.md` § Convenciones y `tests/ArchitectureTests/ArchitectureTests/QuotationsLayerTests.cs` /
  `ProjectsLayerTests.cs`: ningún módulo de negocio referencia a otro; el cruce va por puerto + adaptador en Bootstrapper.
- `.claude/rules/quotations-pos-catalog.md`: aplica a `ProjectQuotationComposer`/`ProjectQuotationDto`. La guarda de plan de los
  handlers de `/quotations/{id}` (línea 174) no se toca: no hay handler nuevo, sólo un campo más del compositor de
  `/projects/quotations`.
- `.claude/rules/sql-entre-modulos.md`: **no aplica**, no se escribe SQL crudo entre módulos (el adaptador usa el repositorio).
- `.claude/rules/pruebas-y-entorno-local.md` y `CLAUDE.md` § Verificación: el implementador hace TDD con build, unitarias e
  integración **filtrada por el nombre** de sus pruebas; no corre `.\scripts\test-feature.ps1`. Nunca dos corridas de integración a
  la vez en la máquina.
- `CLAUDE.md` § Gotchas: los `.cs` se editan con la herramienta de edición, nunca con `Set-Content`/`Out-File` de PowerShell 5.1;
  revisar `git diff --cached` sin mojibake.
- `CLAUDE.md` § Reglas duras: commits conventional con las líneas `Session:` y `Co-Authored-By:`; nada en `main`, sin push.
- `CLAUDE.md` § Cómo se escriben los mensajes: los comentarios y `<summary>` nuevos tutean en español colombiano.

## 5. Archivos

Producción:

- `src/Modules/Projects/Modules.Projects.Domain/Project.cs` — propiedad derivada `StoriesDone`.
- `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsDbContext.cs` — `Ignore(value => value.StoriesDone)`.
- `src/Modules/Projects/Modules.Projects.Application/ProjectBoardDtos.cs` — `StoriesDone` y `StoriesTotal` en `ProjectBoardDto`, con
  su motivo en el `<summary>`.
- `src/Modules/Projects/Modules.Projects.Application/ProjectReads.cs` — `ProjectBoardComposer` pasa los dos conteos.
- `src/Modules/Projects/Modules.Projects.Application/ProjectQuotationHasProjectException.cs` (nuevo) — el 409 con
  `extensions.projectId`.
- `src/Modules/Projects/Modules.Projects.Application/ProjectsPorts.cs` — `FindIdForQuotationAsync` reemplaza a
  `ExistsForQuotationAsync`.
- `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsRepositories.cs` — implementación de
  `FindIdForQuotationAsync`.
- `src/Modules/Projects/Modules.Projects.Application/ProjectsFromQuotation.cs` — la compuerta lanza la excepción nueva; el handler de
  crear enriquece el 409 de la carrera.
- `src/Modules/Quotations/Modules.Quotations.Application/IQuotationProjectLookup.cs` (nuevo) — puerto hacia Projects.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationDtos.cs` — `ProjectId` opcional al final de
  `ProjectQuotationDto`, con su `<item>`.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationComposer.cs` — recibe el puerto y llena `ProjectId`.
- `src/Bootstrapper/QuotationProjectLookup.cs` (nuevo) — adaptador sobre `IProjectRepository`.
- `src/Bootstrapper/Registration/QuotationsRegistration.cs` — registro del adaptador.

Pruebas:

- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectTests.cs` — `StoriesDone` y total de un proyecto recién creado.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectsTestDoubles.cs` — el doble del repositorio implementa
  `FindIdForQuotationAsync`; el doble de la unidad de trabajo admite simular el choque del índice.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectFromQuotationHandlerTests.cs` — 409 con `ProjectId` en la compuerta
  (vista previa y crear) y en la carrera.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectReadsHandlerTests.cs` — el tablero compuesto trae los conteos.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsReadApiTests.cs` — tablero con 2 de 4 hechas y con 0/0.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsFromQuotationApiTests.cs` — `projectId` en el 409 de crear dos
  veces, de la carrera y de la vista previa; conteos en la respuesta de crear.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectPersistenceTests.cs` — `FindIdForQuotationAsync` por tenant.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsQuotationDetailApiTests.cs` (nuevo) — `projectId` del detalle de
  la cotización antes y después de crear el proyecto. Va en el proyecto de pruebas de Projects porque ahí están la siembra de la
  cotización aprobada (`ProjectsQuotationSeed`) y la creación del proyecto.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationsTestDoubles.cs` — `StubQuotationProjectLookup`.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectQuotationHandlerTests.cs` — el compositor recibe el doble y el
  detalle trae `ProjectId`.

## 6. Pasos

Tres bloques, uno por dato; cada paso es un commit (`test`+`feat` juntos o en dos commits, como el implementador prefiera, pero con
RED antes que GREEN y la salida literal de ambos). El RED que es de compilación se evidencia con la salida del build, sin levantar
contenedores. La integración se filtra por el nombre de la prueba (`--filter "FullyQualifiedName~<Nombre>"`), con
`-e DOCKER_HOST=npipe://./pipe/kiri` en Windows; la clase completa corre una vez al final de cada bloque.

Los archivos de evidencia los deja `ApiEvidence.WriteAsync` (`tests/Shared/ApiEvidence.cs`) a través de
`ProjectsApiHarness.SendAsync(..., evidenceFile: "<nombre>.json")`, en `TestResults/evidencia/` de la raíz del worktree, con el
contrato de `docs/evidencia.md` del plugin (`prueba`, `peticion`, `respuesta`). Sólo datos de seed.

### Bloque 1 — D-1: `storiesDone` y `storiesTotal`

1. **Dominio.** Prueba primero en `ProjectTests`:
   `ANewProjectHasNoStoriesDoneAndCountsAllItsStories` — un proyecto creado con 2 fases incluidas y 1 ítem suelto (3 ítems) tiene
   `StoriesDone == 0` y `Stories.Count == 3`. RED: no compila (`StoriesDone` no existe). GREEN: `Project.StoriesDone` y el `Ignore`
   en `ProjectsDbContext`. (La rama «con historias en Done» no se alcanza por dominio: no hay método que mueva una historia; la cubre
   la integración del paso 3.)
2. **Compositor.** Prueba primero en `ProjectReadsHandlerTests`:
   `TheBoardCarriesStoriesDoneAndStoriesTotal` — `GetProjectHandler` sobre un proyecto de 3 historias devuelve
   `StoriesDone == 0` y `StoriesTotal == 3`. RED: no compila. GREEN: los dos campos en `ProjectBoardDto` (con el `<summary>`) y en
   `ProjectBoardComposer.ComposeAsync`.
3. **Integración (CA-1, CA-2, CA-3).** En `ProjectsReadApiTests`:
   - `TheBoardCountsTheStoriesDone` — crea el proyecto del seed, pasa `HU-1` y `HU-3` a `Done` con
     `ExecuteSqlAsync(factory, "UPDATE projects.project_stories SET \"column\" = 'Done' WHERE project_id = '<id>' AND number IN (1, 3)")`
     (estado que ninguna ruta alcanza todavía, como en `AProjectWithoutQuotationHasNoQuotedScope`), y
     `GET …/projects/{id}` con `evidenceFile: "projects_board_stories_done.json"` afirma `storiesDone == 2` y `storiesTotal == 4`.
   - En `AProjectWithoutQuotationHasNoQuotedScope` (el proyecto en blanco insertado por SQL, sin historias) se agrega que el tablero
     trae `storiesDone == 0` y `storiesTotal == 0`, y el `GET` del tablero pasa a dejar `evidenceFile: "projects_board_without_stories.json"`.
   - En `ProjectsFromQuotationApiTests.CreatingFromTheApprovedQuotationBuildsTheBoard` se agregan
     `storiesDone == 0` y `storiesTotal == 4` sobre la respuesta del `POST`. `TheBoardReadsTheEpicsAndStories` (crear == leer) debe
     seguir en verde sin cambios.
   Correr filtrado por esos tres nombres; al final del bloque, `ProjectsReadApiTests` completa.

### Bloque 2 — D-2: `projectId` en el 409

4. **Repositorio.** Prueba primero en `ProjectPersistenceTests`:
   `FindIdForQuotationGivesTheProjectOfThatQuotationOnlyInItsTenant` — guarda un proyecto con `quotationId`; en `Tenant` devuelve su
   `Id`, con `OtherTenantId` y con otro `quotationId` devuelve `null`. RED: no compila. GREEN: `FindIdForQuotationAsync` en
   `IProjectRepository` y `ProjectRepository`, se quita `ExistsForQuotationAsync` (puerto, implementación y doble en
   `ProjectsTestDoubles`).
5. **Compuerta (CA-4, CA-6 en unitaria).** Prueba primero en `ProjectFromQuotationHandlerTests`: se amplía el caso existente que
   termina en `taken` (línea ~135) y se agrega su gemelo para crear:
   - `ThePreviewOfAQuotationWithProjectIs409WithItsProjectId` — con un proyecto guardado para la cotización, la vista previa lanza
     `ProjectQuotationHasProjectException` con `Code == "projects.project.quotation_has_project"`, `ProjectId == <id del guardado>`
     y `ProblemExtensions["projectId"]` igual a ese id.
   - `CreatingForAQuotationWithProjectIs409WithItsProjectId` — lo mismo por `CreateProjectFromQuotationHandler`, y no se guarda nada
     (`FakeProjectsUnitOfWork.Saves == 0`).
   RED: no compila. GREEN: `ProjectQuotationHasProjectException` y la compuerta que la lanza.
6. **Carrera (CA-5 en unitaria).** Prueba primero en `ProjectFromQuotationHandlerTests`:
   `WhenTheUniqueIndexSeparatesTwoCreationsTheLoserGetsTheWinnersId` — la compuerta no ve proyecto; al guardar, el doble de la unidad
   de trabajo agrega al doble del repositorio un proyecto «ganador» para la misma cotización y lanza
   `ResourceConflictException("projects.project.quotation_has_project", …)` (como la traduce `ProjectsUnitOfWork`); el handler lanza
   `ProjectQuotationHasProjectException` con `ProjectId == <id del ganador>` y la excepción original como `InnerException`. Un
   segundo caso, `AConflictWithoutAWinnerKeepsThePlain409`, sin ganador en el repositorio: sale la misma
   `ResourceConflictException` sin envolver. RED: la primera falla (sale la excepción sin datos). GREEN: el `catch … when` del
   handler de crear.
7. **Integración (CA-4, CA-5, CA-6).** En `ProjectsFromQuotationApiTests`:
   - `CreatingTwiceIs409` gana: `extensions.projectId == first.id` (leído de la respuesta 201) y `code` sigue igual; su segundo
     `POST` pasa a `evidenceFile: "projects_from_quotation_conflict_project_id.json"`.
   - `TwoCreationsAtOnceLeaveOneProject` gana: el `projectId` del 409 es el `id` del 201.
   - `ThePreviewOfAQuotationWithProjectIs409WithItsProjectId` (nueva) — crea el proyecto y pide la vista previa con
     `evidenceFile: "projects_preview_conflict_project_id.json"`; afirma 409, `code` y `projectId == id del proyecto`.
   Si `ProjectsApiHarness` no tiene un lector de extensiones, se agrega un helper chico (`ProblemExtensionAsync(response, "projectId")`)
   junto a `ProblemOfAsync`, sin cambiar la firma de éste. Correr filtrado; al final del bloque, `ProjectsFromQuotationApiTests` y
   `ProjectPersistenceTests` completas.

### Bloque 3 — D-3: `projectId` en el detalle de la cotización

8. **Compositor de Quotations.** Prueba primero en `ProjectQuotationHandlerTests`:
   `TheDetailCarriesTheProjectIdOfItsProjectOrNull` — con `StubQuotationProjectLookup` que conoce la cotización, `GetProjectQuotationHandler`
   devuelve `ProjectId == <id>`; con el doble vacío, `ProjectId == null`. RED: no compila. GREEN: `IQuotationProjectLookup`,
   `ProjectId` al final de `ProjectQuotationDto` (con su `<item>`), el parámetro nuevo de `ProjectQuotationComposer` y el doble en
   `QuotationsTestDoubles` (el `new ProjectQuotationComposer(...)` de la línea 197 recibe el doble vacío).
9. **Adaptador e integración (CA-7, CA-8).** Prueba primero, nueva clase `ProjectsQuotationDetailApiTests`:
   - `TheQuotationDetailCarriesItsProjectIdOnceTheProjectExists` — con el seed aprobado (`SetUpApprovedAsync`), un lector
     (`CreateReader`, `projects.read`) pide `GET {ProjectsUrl()}/quotations/{quotationId}` con
     `evidenceFile: "projects_quotation_detail_without_project.json"` y ve `projectId` en `null` (presente, no omitido); el gestor
     crea el proyecto; el mismo `GET`, con `evidenceFile: "projects_quotation_detail_project_id.json"`, trae `projectId == id` del
     proyecto creado.
   - CA-8 lo cubre el paso 4 (el repositorio filtra por tenant) más esta prueba (el adaptador pasa `tenantId`).
   RED: la integración falla con `Unable to resolve service for type 'IQuotationProjectLookup'` (o el campo ausente). GREEN:
   `QuotationProjectLookup` en Bootstrapper y su registro en `QuotationsRegistration`. Correr filtrado; al final del bloque,
   `ProjectsQuotationDetailApiTests` completa y las unitarias de Quotations y Projects completas.
10. **Regresión de contrato (CA-9).** `ProjectsReadApiTests.NoResponseCarriesPricesRatesOrAmounts` y la clase
    `ProjectQuotationPlanApiTests` de Quotations (filtrada por clase, una vez) en verde: ningún nombre nuevo contiene
    `price/rate/value/amount/…` y el detalle sigue igual salvo `projectId`.

Archivos de evidencia esperados en `TestResults/evidencia/` (cada uno lo deja la prueba indicada):

| Archivo | Prueba |
| --- | --- |
| `projects_board_stories_done.json` | `ProjectsReadApiTests.TheBoardCountsTheStoriesDone` |
| `projects_board_without_stories.json` | `ProjectsReadApiTests.AProjectWithoutQuotationHasNoQuotedScope` |
| `projects_from_quotation_conflict_project_id.json` | `ProjectsFromQuotationApiTests.CreatingTwiceIs409` |
| `projects_preview_conflict_project_id.json` | `ProjectsFromQuotationApiTests.ThePreviewOfAQuotationWithProjectIs409WithItsProjectId` |
| `projects_quotation_detail_without_project.json` | `ProjectsQuotationDetailApiTests.TheQuotationDetailCarriesItsProjectIdOnceTheProjectExists` |
| `projects_quotation_detail_project_id.json` | `ProjectsQuotationDetailApiTests.TheQuotationDetailCarriesItsProjectIdOnceTheProjectExists` |

Cobertura: CA-1 → paso 3; CA-2 → pasos 3; CA-3 → pasos 2 y 3; CA-4 → pasos 5 y 7; CA-5 → pasos 6 y 7; CA-6 → pasos 5 y 7;
CA-7 → pasos 8 y 9; CA-8 → pasos 4 y 9; CA-9 → paso 10.

## 7. Atajos prohibidos

- Contar las historias en el frontend, o calcular `storiesDone` en el endpoint o con una consulta propia del handler que se salte
  `IProjectRepository`/el agregado.
- Poner el `projectId` en el mensaje (`Detail`) del 409 o en un header en vez de `extensions` vía `IHasProblemExtensions`.
- Armar el 409 a mano en el handler o en el endpoint (`Results.Conflict(...)`, `ProblemDetails` propio) en vez de la excepción.
- Mover la traducción del índice único a Application o discriminar sólo por `SqlState 23505` sin el nombre del índice.
- Un `catch` que se trague el choque de la carrera (devolver 201, o un 409 sin código) cuando la relectura no encuentra ganador.
- Calcular el `projectId` de D-3 con SQL crudo entre módulos, con un `DbContext` de Projects inyectado en Quotations o con una
  referencia de `Modules.Quotations.*` a `Modules.Projects.*`.
- Responder 404 donde hoy hay 403 por la ruta de otra empresa, o un método de repositorio/puerto sin `tenantId`.
- Omitir `projectId` (o `storiesDone`/`storiesTotal`) de la respuesta cuando vale `null` o `0`.
- Cambiar el nombre de un campo, una ruta, un permiso o un código de error del contrato aprobado.
- Una prueba que sólo mire el status HTTP sin afirmar el valor (`projectId` igual al id real, conteos con literales del seed), o que
  calcule el esperado igual que el código (p. ej. contar `Done` en la respuesta para comparar con `storiesDone`).
- Evidencia tomada a mano (un `curl`, una captura): sólo la que dejan las pruebas.
- Datos reales en una captura o en un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- Cómo extiende `FakeProjectsUnitOfWork` para simular el choque del índice (un `Func`/`Action` al guardar, o un doble aparte), siempre
  que sólo simule la unidad de trabajo (el borde con la base) y no el handler.
- Si el helper para leer una extensión del problema va en `ProjectsApiHarness` o local a la clase de pruebas, y su nombre.
- El texto exacto de los `<summary>` nuevos, con el motivo BFF que fija la sección 2 y en tuteo.
- Si `TheBoardCountsTheStoriesDone` es un `[Fact]` nuevo o se agrega como otro bloque de una prueba existente, mientras deje su
  archivo de evidencia con el nombre de la tabla.
- El orden de los commits dentro de cada bloque y si separa `test:` de `feat:`.
- La redacción del mensaje en inglés de la excepción (hoy `"That quotation already has a project."`, que conviene conservar para no
  mover logs).
