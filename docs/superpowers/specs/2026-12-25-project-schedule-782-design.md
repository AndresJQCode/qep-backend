# 782 - Proyectos: fecha de inicio de la historia y lectura del cronograma

- Tarjeta: <https://trello.com/c/oQmYNIFs>. Rebanada 1 de 5.
- Rama: `feat/project-schedule-782`, desde `develop` `de1c33a59`.
- Habilita: <https://trello.com/c/vcbx34eT> (frontend).

En las rutas, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Pedido, literal de la tarjeta (el prototipo, la evidencia y los criterios van después de la cita):

> 782 - [backend] Proyectos: fecha de inicio de la historia y lectura del cronograma
>
> Qué y por qué. El owner pidió un cronograma tipo Gantt. Hoy `ProjectStory` tiene `DueDate`, pero no fecha de inicio, y no hay una lectura que
> junte fechas, hitos y días no laborables. Necesidad: https://trello.com/c/aw4OxL2E. Rebanada 1 de 5.
>
> Contrato (propuesto; lo decidió el agente el 2026-12-25 con la autonomía que dio el owner):
>
> - `PUT /api/v1/tenants/{tenantId}/projects/{id}/stories/{storyId}` — ya existe, cambia: acepta `startDate` (fecha o nulo). Clave ausente
>   conserva; `null` borra. Un inicio posterior al fin da 422 en `startDate`. El detalle de la historia devuelve `startDate`.
> - `GET /api/v1/tenants/{tenantId}/projects/{id}/schedule` — nueva, permiso `projects.read`. 404 `projects.project.not_found`. Responde:
>   - `version`, `today`, `startsOn`, `endsOn` (nulos sin fechas).
>   - `nonWorkingDays`: fechas no laborables entre `startsOn` y `endsOn`, con 60 días de margen a cada lado.
>   - `epics`: `id`, `name`, `startsOn`, `endsOn`, `storiesDone`, `storiesTotal`. Las fechas salen de sus historias.
>   - `stories`: `id`, `key`, `title`, `epicId`, `column`, `assigneeName`, `startDate`, `dueDate`, `estimatedMinutes`, `overdue`.
>   - `milestones`: `id`, `name`, `date`; sólo los de pago por fecha y sin montos.
>   - `allowedActions`: `EditSchedule` con `projects.manage` y el proyecto en ejecución.
>
> Términos (cópialos en Diseño): **Cronograma** (`ProjectSchedule`): fechas de las **Historias** de un **Proyecto** en el tiempo. _Evitar:_
> Gantt en la interfaz. nuevo
>
> Escenarios: ninguno.
>
> Fuera de esta rebanada: guardar varias fechas a la vez (784), dependencias (786) y línea base (788).
>
> Decisiones pendientes del owner: ninguna.

Prototipo: https://claude.ai/artifact/F6wH4V3FKp1Z6hUMaohwwQ, mesa `1-cronograma`
Necesidad: https://trello.com/c/aw4OxL2E
Evidencia: ninguna

Criterios de aceptación (literales; el número es para citarlos):

- (CA-1) Una historia con una sola de las dos fechas sale tal cual, sin inventar la otra.
- (CA-2) Los días no laborables salen del calendario que ya existe. El módulo Projects no referencia RR. HH.: va por un puerto propio con
  adaptador en `src/Bootstrapper`, como `HrBusinessCalendarSource.cs`.
- (CA-3) La migración sólo agrega la columna, con nulos en lo existente.
- (CA-4) La respuesta nunca trae dinero.

Atajos aprobados por el owner: ninguno.

## 2. Diseño

Término: **Cronograma** (`ProjectSchedule`): fechas de las **Historias** de un **Proyecto** en el tiempo. _Evitar:_ Gantt en la interfaz. nuevo.
`docs/glosario.md` lo actualiza el cierre, no esta rama.

### 2.1 Lo verificado en el código

- **`dueDate` hoy no distingue ausente de `null`:** `UpdateProjectStoryRequest.DueDate` es un `DateOnly?` y los dos casos borran la fecha. No cambia.
- **El repo ya sabe distinguirlos:** una propiedad `JsonElement` (no un parámetro del constructor, o `/openapi/v1.json` responde 500) y un tipo que la
  lee. El calco exacto es `SaveProjectPricingRequest.CutDay` con `ProjectCutDayChoice`; también `UpdateTaxRateRequest.MinimumBase`.
- **El 422 con campo desde el dominio** ya existe en `ProjectStory`: `CriteriaFailed` lanza `ProjectsDomainException` con
  `ProjectsErrorCodes.ValidationFailed` y el mapa de campos. `ApiExceptionHandler` baja las claves a camelCase.
- **El calendario** es `SupportBusinessCalendar` (Bootstrapper): lunes a viernes, menos los festivos nacionales si el país del tenant es `CO`. Lee
  `ITenantDirectory`, de Tenancy. **No depende de que el tenant tenga encendido RR. HH. ni Soporte.**
- **Los hitos** salen de `ProjectBillingPlanReader.ReadAsync`, el único consumidor de `IProjectsBillingPlanSource`, que ya une los agregados. Un
  hito agregado es `PhaseDelivery` y sin fecha, así que nunca sale en el cronograma. Un proyecto en blanco da un plan sin hitos.
- **El proyecto se carga entero** con `IProjectRepository.FindAsync` (`AsSplitQuery`, número fijo de consultas).
- **`project_stories` por SQL crudo:** en `src` sólo la borra `ProjectsTenantDataPurger` por `tenant_id`; ningún adaptador de Bootstrapper la lee. Los
  `INSERT` a mano están en pruebas y siguen valiendo, porque la columna es nula. No guarda un id de membresía: `ProjectsUserReferenceProbe` no cambia.
- **`ProjectStatus`** sólo tiene `Active` y `Paused`: «en ejecución» es `Active`.

### 2.2 La fecha de inicio

**Domain**

- `ProjectStory.StartDate : DateOnly?`, y `StoryEditField.StartDate` justo antes de `DueDate`. El enum no se guarda: sólo ordena los campos editados.
- `StoryEdit` gana `DateOnly? StartDate` entre `EpicId` y `DueDate`, **sin valor por defecto**: quien lo olvide no compila, en vez de borrar la fecha.
- `ProjectStory.StartsAfterDue(DateOnly? startDate, DateOnly? dueDate) : bool`, estático: hay las dos y el inicio es **posterior**. Es la única regla;
  la usan el validador y el agregado. `ProjectStory.StartAfterDueMessage` (constante) es el texto común: «La fecha de inicio no puede ser posterior a
  la fecha objetivo.»
- `ProjectStory.Edit` la comprueba antes de `ReplaceCriteria`, así que falla sin tocar nada: `ValidationFailed` con la clave `StartDate`. Después
  compara y asigna como los demás campos: cuenta como edición (actividad `Edited`, versión, auditoría) y, si no cambia, no.

**Application**

- `UpdateProjectStoryRequest.StartDate : JsonElement`, propiedad `init` con `[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]`.
- `ProjectStoryStartDateChoice(bool Keeps, DateOnly? Date)`, `internal readonly record struct` con `TryRead` y `Read` (que lanza si no se lee).
  Ausente conserva, `null` borra, un texto `yyyy-MM-dd` exacto es esa fecha y lo demás no se lee.
- `UpdateProjectStoryValidator`: un solo `RuleFor(request => request.StartDate)` con `CascadeMode.Stop`: primero que se lea («Escribe la fecha de
  inicio como AAAA-MM-DD.») y después `StartsAfterDue` contra el `dueDate` de la petición. La clave `startDate` suma una línea al snapshot.
- `UpdateProjectStoryHandler` resuelve la elección contra la historia ya cargada (`Keeps ? story.StartDate : choice.Date`) y arma el `StoryEdit`.
- `ProjectStoryEditFields.ContractNames` traduce `StartDate` a `startDate`; `ProjectStoryDetailDto` gana `DateOnly? StartDate` antes de `DueDate`.

**Infrastructure**

- `ConfigureStory`: `start_date`, tipo `date`, nula. Migración `AddStoryStartDate`: un `AddColumn`, sin SQL, índice ni `CHECK`.
- Aditiva. Un pod viejo durante el rollout ignora la columna, y podría mover `due_date` antes del inicio guardado: por eso no hay `CHECK` (le daría
  500) y la lectura tolera un par invertido. El siguiente `PUT` lo rechaza hasta que se corrija.

| `PUT` con | Resultado |
| --- | --- |
| Sin la clave `startDate` | Conserva la guardada; no es un cambio (el frontend anterior no la borra) |
| `startDate: null` | La borra |
| Inicio igual al fin, o una sola de las dos | Se guarda |
| Las dos en la petición, inicio posterior | 422 `validation.failed`, `errors.startDate`, desde el validador |
| Sin `startDate` y un `dueDate` anterior al inicio guardado | 422 `validation.failed`, `errors.startDate`, desde el dominio; no guarda nada |
| `dueDate` ausente o `null` | Borra el fin, como hoy; el inicio queda solo |
| `startDate` con `"15/03/2027"`, `20270315`, `true` | 422 `validation.failed`, `errors.startDate` |

`POST …/stories` no cambia: la historia nace sin fechas. `ProjectStoryDto` (tablero) tampoco: el contrato pide `startDate` en el detalle y el cronograma.

### 2.3 La lectura del cronograma

**Domain:** `P.Domain/ProjectSchedule.cs`, puro, sin reloj ni puertos.

- `ProjectScheduleRange(DateOnly StartsOn, DateOnly EndsOn)`, record.
- `ProjectSchedule.RangeOf(IEnumerable<DateOnly?> dates) : ProjectScheduleRange?`: la menor y la mayor de las fechas presentes; `null` sin ninguna.
- `ProjectSchedule.NonWorkingWindow(ProjectScheduleRange? range, DateOnly today) : ProjectScheduleRange?`: el rango con `MarginDays` (60) a cada
  lado, recortado a `HorizonYears` (5) antes y después de hoy; `null` sin rango o si queda por fuera. Suma el margen y recorta a la vez, con
  números de día (`DayNumber`): una historia en `0001-01-01` o `9999-12-31` no puede desbordar `DateOnly`.

**Application:** `P.Application/ProjectSchedule.cs`, con la consulta, los DTO y el handler, como `ProjectProfitability.cs`.

- `GetProjectScheduleQuery(Guid TenantId, Guid Id) : IQuery<ProjectScheduleDto>` y `GetProjectScheduleHandler`.
- `ProjectScheduleDto(long Version, DateOnly Today, DateOnly? StartsOn, DateOnly? EndsOn, IReadOnlyList<DateOnly> NonWorkingDays, Epics, Stories,
  Milestones, IReadOnlyList<string> AllowedActions)`, con `ProjectScheduleEpicDto`, `ProjectScheduleStoryDto` y `ProjectScheduleMilestoneDto` y
  exactamente los campos del contrato. Las listas viajan siempre (`[]`, nunca `null`). El motivo de cada campo calculado va en el DTO.
- Puerto `IProjectsWorkCalendar` en `ProjectsPorts.cs`: `Task<IReadOnlyList<DateOnly>> ListNonWorkingDaysAsync(Guid tenantId, DateOnly from,
  DateOnly through, CancellationToken cancellationToken)`, inclusive y en orden.
- `ProjectBoardAction.EditSchedule` y `ProjectBoardActions.ForSchedule(executionContext, status)`, sobre `ByStatus`: una sola fuente de acciones.
  El tablero y el detalle no la ofrecen.

El handler, en orden: `ProjectsAuthorization.EnsureAsync` con `projects.read` (403), `FindAsync` (404 `ProjectsNotFound.Project`), una llamada a
`FindNamesAsync` con los responsables, `ProjectBillingPlanReader.ReadAsync`, `ITenantClock.GetAsync` y, sólo si hay ventana, el calendario. Ninguna
dentro de un recorrido.

**Bootstrapper:** `ProjectsWorkCalendar(ITenantDirectory tenants)`, `internal sealed`. Lee el país una vez, arma `SupportBusinessCalendar.From(country)`
y devuelve los días del rango que no son hábiles. Se registra en `AddProjectsModuleAdapters`.

**Api:** `group.MapGet("/{id:guid}/schedule", GetScheduleAsync)` con `RequireAuthorization(ProjectsPermissions.Read)` y los 403 y 404 declarados. El
permiso y su política ya existen. Sin `ETag`: la versión va en el cuerpo, como en el tablero.

| Caso | Resultado |
| --- | --- |
| Historia con una sola fecha | Sale con esa y la otra en `null`; cuenta para el rango de su épica y del proyecto |
| Historia sin fechas | Sale en `stories` con las dos en `null`; no mueve ningún rango |
| Historia sin épica | `epicId: null`; no está en `epics`, pero sí cuenta en `startsOn` y `endsOn` del proyecto |
| Épica sin historias o sin fechas | Sale con fechas `null` y sus conteos (0 y 0 sin historias) |
| Proyecto sin ninguna fecha | `startsOn` y `endsOn` en `null`, `nonWorkingDays: []`, sin consultar el calendario |
| Sólo hay un hito con fecha | El rango es ese día |
| Proyecto en blanco | `milestones: []` |
| Hito por aprobación, por entrega o de cierre | No sale |
| Cotización sin plan o con uno ilegible | Falla con 500, como el tablero (`ReadAsync`): es un dato roto y no se disfraza |
| Tenant de otro país | Sólo sábados y domingos |
| Tenant sin RR. HH. | Igual: el calendario no depende de ese módulo |
| Proyecto pausado | Se lee completo; `allowedActions: []` |
| Ruta de otra empresa | 403 `authorization.denied`, nunca 404 |

Orden: épicas por `Position`, historias por `Number`, hitos por fecha y, en empate, el del plan. `overdue` es `ProjectStory.IsOverdue` con el día de la
empresa y `estimatedMinutes`, `Project.EstimatedMinutesOf` (tarjeta 779). `assigneeName` sigue la regla del tablero: `null` sin responsable o sin nombre.

### 2.4 Desviaciones del contrato

1. **`nonWorkingDays` se recorta a cinco años antes y después de hoy.** `dueDate` nunca tuvo límite: un año mal escrito (2206) devolvería miles de
   fechas, y `9999-12-31` más 60 días daría 500. `startsOn` y `endsOn` viajan sin recortar. Un proyecto normal no lo nota.

Precisiones para el comentario de cierre y la tarjeta del frontend, que no cambian el contrato:

- El 422 sale en `startDate` también cuando lo único que cambió fue `dueDate`.
- Un `startDate` que no es una fecha da 422 con campo; un `dueDate` mal escrito sigue siendo el 400 del binding.
- `EditSchedule` pide `projects.manage`, pero el `PUT` de una historia sigue pidiendo `projects.work`: quien sólo trabaja el tablero cambia las fechas
  desde el detalle. La acción la usa el guardado de la rebanada 784.
- Los nombres y las fechas de los hitos quedan visibles para `projects.read`; los montos, no.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` cambia en una línea (la clave `startDate`): el gate lo avisa como
  «Requiere autorización del owner». No frena; se nombra en el cierre.

### 2.5 Decisiones tomadas

Decisión tomada: `startDate` es un `JsonElement` leído por `ProjectStoryStartDateChoice`, y `dueDate` se queda como está; alternativa: darle a `dueDate` la misma regla, que cambia lo que hoy hace una clave ausente; se deshace con: volver `StartDate` un `DateOnly?`.

Decisión tomada: `startDate` es un campo más en la auditoría, la actividad y el «no cambió nada»; alternativa: dejarla por fuera, que perdería el rastro; se deshace con: quitar `StoryEditField.StartDate`.

Decisión tomada: el rango del proyecto (`startsOn`, `endsOn`) incluye los hitos por fecha, porque la pantalla los dibuja en el mismo eje; alternativa: sólo historias, que deja un hito por fuera del sombreado; se deshace con: no pasar las fechas de hitos a `RangeOf`.

Decisión tomada: `nonWorkingDays` se recorta a cinco años a cada lado de hoy; alternativa: rechazar fechas lejanas al guardar, que no arregla las ya guardadas y agrega un error fuera del contrato; se deshace con: cambiar `HorizonYears`.

Decisión tomada: salen todos los hitos por fecha del plan, también uno ya cobrado o anulado; alternativa: cruzarlos con los cobros, que mete estado de dinero en una lectura de `projects.read`; se deshace con: un filtro en el handler.

Decisión tomada: un plan ilegible hace fallar el cronograma igual que el tablero; alternativa: devolverlo sin hitos y registrar el error, que esconde un dato roto; se deshace con: leer con `ReadManyAsync`, que lo omite y lo registra.

Decisión tomada: `EditSchedule` entra en el enum `ProjectBoardAction`; alternativa: un enum propio del cronograma, con la regla de estado repetida; se deshace con: moverla a su enum.

### 2.6 Descartadas

- **El camino corto:** `DateOnly? StartDate` en el cuerpo, con «ausente es `null`». El frontend actual, que no manda la clave, borraría el inicio en
  cada guardado.
- Una bandera `clearStartDate` o un tipo `Optional<T>` propio: el repo ya resolvió este caso con `JsonElement`.
- Usar `IHrBusinessCalendar` o `ISupportBusinessCalendarSource` desde Projects: `ProjectsLayerTests` lo prohíbe.
- Copiar en el adaptador la regla de lunes a viernes y festivos, o usar sólo `HolidayCalendar`: ya vive en `SupportBusinessCalendar`.
- Calcular los días no laborables, los rangos o el atraso en el frontend: la necesidad pide que los calcule el backend.
- Guardar las fechas de la épica o crear una entidad de cronograma: la necesidad lo descarta.
- Agregar los datos a `GET /{id}`: engorda el tablero, que se relee en cada escritura, y `TheBoardRoutesStillCarryNoMoney` prohíbe ahí `milestones`.
- Un código de error nuevo para el inicio posterior: el contrato pide el campo, y `validation.failed` es el que el formulario marca.
- Una consulta propia sin los criterios: `FindAsync` promete una sola forma del agregado, y su costo es fijo.

## 3. Código a imitar

| Pieza | Archivo que ya lo hace |
| --- | --- |
| `UpdateProjectStoryRequest.StartDate` | `src/Modules/Quotations/Modules.Quotations.Application/ProjectPricingContract.cs`, `CutDay` |
| `ProjectStoryStartDateChoice` | `src/Modules/Quotations/Modules.Quotations.Application/ProjectCutDayChoice.cs` |
| Regla del validador | `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationValidators.cs`, `RuleFor(request => request.CutDay)` |
| 422 con campo desde el dominio | `P.Domain/ProjectStory.cs`, `CriteriaFailed` |
| Migración y su prueba | `P.Infrastructure/Persistence/Migrations/20261224010546_AddProjectChargeClientNote.cs`; `T.IntegrationTests/ProjectsMigrationTests.cs`, `TheClientNoteUpOnlyAddsANullableColumn` |
| `ProjectSchedule` (dominio puro) | `P.Domain/BillingCutSchedule.cs` |
| Consulta, DTO y handler en un archivo | `P.Application/ProjectProfitability.cs` |
| Tablero por puertos y un solo «hoy» | `P.Application/ProjectReads.cs`, `ProjectBoardComposer` |
| `IProjectsWorkCalendar` y `ProjectsWorkCalendar` | `src/Bootstrapper/HrBusinessCalendarSource.cs`; con rango, `src/Bootstrapper/SchedulingHolidayCalendar.cs` |
| Prueba del adaptador | `tests/Bootstrapper/Bootstrapper.UnitTests/HrBusinessCalendarSourceTests.cs` |
| Esquema OpenAPI y ausente contra `null` | `tests/Modules/Quotations/Modules.Quotations.UnitTests/SaveProjectPricingRequestTests.cs` |
| Consultas constantes | `T.UnitTests/ProjectReadsHandlerTests.cs`, `TheBoardAsksTheSameNumberOfQueriesForAnySize` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Reglas duras»: el `Up` nunca borra; se revisa y se le informa al owner antes del merge. TDD con evidencia literal.
- `CLAUDE.md`, «Convenciones del backend»: backend for frontend con el motivo en el DTO, 403 y nunca 404 para otra empresa, `tenantId` en todo puerto.
- `CLAUDE.md`, «Verificación» y «Ejecución de planes: por bloques»: pruebas filtradas por nombre; el implementador no corre el gate.
- `CLAUDE.md`, «Gotchas generales»: los `.cs` se editan con la herramienta de edición; rutas absolutas del worktree.
- `.claude/rules/build-y-despliegue.md`: expand/contract y `dotnet ef migrations add` sin `--startup-project`.
- `.claude/rules/projects.md`: sólo `ProjectBillingPlanReader` consume `IProjectsBillingPlanSource`; el tablero no muestra dinero; «hoy» es el de
  `ITenantClock`; el estimado sale de `Project.EstimatedMinutesOf`; `null` en `serviceTypeId` no borra, a diferencia de `dueDate`.
- `.claude/rules/sql-entre-modulos.md`: revisada; no hay lector de `project_stories` por nombre y no se agrega ninguno.
- `.claude/rules/rrhh.md`: no aplica, no se toca Hr.
- `.claude/rules/pruebas-y-entorno-local.md`: lo nuevo va en unitarias; un host con Postgres sólo para HTTP y base.
- `docs/glosario.md`: **Historia**, **Épica**, **Hito**; **Cronograma** es nuevo.

## 5. Archivos

**Crear en `src`**

- `P.Domain/ProjectSchedule.cs`: el rango de fechas y la ventana de días no laborables.
- `P.Application/ProjectSchedule.cs`: `GetProjectScheduleQuery`, los DTO y el handler.
- `P.Application/ProjectStoryStartDateChoice.cs`: lo que el cuerpo dice de `startDate`.
- `P.Infrastructure/Persistence/Migrations/<marca>_AddStoryStartDate.cs` y su `.Designer.cs`: la columna.
- `src/Bootstrapper/ProjectsWorkCalendar.cs`: el adaptador del calendario.

**Modificar en `src`**

- `P.Domain/ProjectStory.cs`: `StartDate`, `StoryEditField.StartDate`, `StoryEdit.StartDate`, `StartsAfterDue`, el mensaje y `Edit`.
- `P.Application/ProjectStoryDtos.cs`: `startDate` en el cuerpo del `PUT` y en el detalle, con su motivo.
- `P.Application/ProjectStories.cs`: validador, handler, nombre del campo, detalle, `EditSchedule` y `ForSchedule`.
- `P.Application/ProjectsPorts.cs`: `IProjectsWorkCalendar`.
- `P.Infrastructure/Persistence/ProjectsDbContext.cs`: `start_date`.
- `P.Infrastructure/Persistence/Migrations/ProjectsDbContextModelSnapshot.cs`: lo regenera la herramienta.
- `P.Api/ProjectsEndpoints.cs`: la ruta.
- `src/Bootstrapper/Registration/ProjectsRegistration.cs`: el handler y el adaptador.

**Crear en pruebas**

- `T.UnitTests/UpdateProjectStoryRequestTests.cs`: esquema y ausente, `null` y texto.
- `T.UnitTests/ProjectScheduleTests.cs`: rango y ventana.
- `T.UnitTests/ProjectScheduleHandlerTests.cs`: la lectura con puertos dobles.
- `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectsWorkCalendarTests.cs`: el adaptador.
- `T.IntegrationTests/ProjectStoryStartDateApiTests.cs`: el `PUT` por HTTP.
- `T.IntegrationTests/ProjectScheduleApiTests.cs`: el `GET` por HTTP.
- `T.IntegrationTests/ProjectsMoneyAssertions.cs`: la afirmación de «sin dinero», compartida con las pruebas del plan de cobro.

**Modificar en pruebas**

- `T.UnitTests/ProjectStoryTests.cs`: la regla; su ayudante `Edit` gana `startDate`.
- `T.UnitTests/ProjectStoryValidatorTests.cs` y `ProjectStoriesHandlerTests.cs`: el 422, conservar y auditar.
- `T.UnitTests/ProjectsTestDoubles.cs`: `FakeProjectsWorkCalendar`, que anota sus llamadas.
- `T.IntegrationTests/ProjectsMigrationTests.cs`: el `Up`.
- `T.IntegrationTests/ProjectsAccessApiTests.cs`: 403 de otra empresa y con el módulo apagado.
- `T.IntegrationTests/ProjectBillingApiTests.cs`: usa `ProjectsMoneyAssertions`, con sus mismas propiedades prohibidas.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: la línea `UpdateProjectStoryValidator | . | startDate`.
- Sólo para compilar con el `StoryEdit` nuevo (pasan `null`): `T.UnitTests/ProjectTests.cs`, `ProjectReadsHandlerTests.cs` y
  `ProjectStoryDetailComposerTests.cs`; `T.IntegrationTests/ProjectPersistenceTests.cs` y `ProjectsTenantDataPurgerTests.cs`.

**Documentos**

- `README.md`: `startDate` en las filas `GET` y `PUT /{id}/stories/{storyId}`, sus errores y la migración; la ruta `GET /{id}/schedule`.
- `.claude/rules/projects.md`: una viñeta (tarjeta 782) y `src/Bootstrapper/ProjectsWorkCalendar.cs` en `paths`.

`docs/estado.md` no se toca en la rama: se actualiza en `develop`, al mergear.

## 6. Pasos

Cada paso deja su commit, con RED y GREEN literales. Si el fallo esperado es de compilación, el RED es la salida del build. Filtro:
`dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>"`. Los esperados son literales, nunca calculados con el código que se prueba.

### Bloque A: la fecha de inicio

1. **La columna y la regla (CA-3).**
   - `ProjectStoryTests.AStoryCannotStartAfterItsDueDate`, teoría (inicio, fin): (20, 19) → `ProjectsDomainException` `validation.failed` con la única
     clave `StartDate`, y la historia, sus criterios y la versión quedan iguales aunque el `StoryEdit` traía otro título y un criterio nuevo;
     (19, 19), (18, 19), (20, sin fin) y (sin inicio, 19) → se guardan tal cual.
   - `ProjectStoryTests.ChangingOnlyTheStartDateIsAnEdit`: devuelve `[StoryEditField.StartDate]`, sube la versión en 1 y deja una fila `Edited`;
     repetir lo mismo devuelve vacío y no sube nada.
   - `ProjectsMigrationTests.TheStoryStartDateUpOnlyAddsANullableColumn`: el `Up` es un solo `AddColumnOperation` en `projects.project_stories`,
     `start_date`, tipo `date`, nula y sin valor por defecto.

   Cambio: el dominio, el mapeo y la migración, en el mismo commit (una propiedad sin mapear deja el modelo desfasado). El handler pasa por ahora
   `story.StartDate`. La migración:

   ```powershell
   dotnet ef migrations add AddStoryStartDate --project src/Modules/Projects/Modules.Projects.Infrastructure --context ProjectsDbContext -o Persistence/Migrations
   ```
2. **El `PUT` y el detalle.**
   - `UpdateProjectStoryRequestTests.ItsJsonSchemaCanBeExported` (el esquema trae `startDate`) y `AbsentNullAndTextStayDistinct`: `Undefined`, `Null`
     y `String`.
   - `ProjectStoryValidatorTests.TheStartDateIsMarkedOnItsField`, teoría: `"2027-03-16"` con `dueDate` 2027-03-15, `"15/03/2027"`, `20270315` y
     `true` → sólo `StartDate`; ausente, `null`, `"2027-03-15"` y una fecha sin `dueDate` → válido.
   - `ProjectStoriesHandlerTests.AnAbsentStartDateKeepsTheSavedOneAndNullClearsIt`: guardada 2027-03-01, un `PUT` sin la clave y sin cambios la conserva y
     no guarda ni audita; con `null` el detalle sale con `StartDate` `null` y audita `["startDate"]`.
   - `ProjectStoriesHandlerTests.ADueDateBeforeTheSavedStartIsMarkedOnStartDate`: guardada 2027-03-10, `dueDate` 2027-03-09 sin la clave → 422 con
     `StartDate`; no guarda ni audita.
   - `EditingEveryFieldAuditsAllSevenContractNamesInOrder` pasa a `…AllEight…`, con `startDate` antes de `dueDate`.
   - `ValidationErrorKeyTests.EveryValidatorRuleKeepsItsHttpKey`: rojo hasta sumar la línea al snapshot.
   - `ProjectStoryStartDateApiTests.ThePutKeepsClearsAndValidatesTheStartDate`, un solo host y `HU-1`: guarda 2027-03-01 a 2027-03-15 y el `GET` del
     detalle las trae; sin la clave se conserva; un `dueDate` 2027-02-28 da 422 `validation.failed` con la única clave `startDate` y el `GET` sigue
     igual; `null` la borra.

   Cambio: la propiedad del cuerpo, `ProjectStoryStartDateChoice`, el validador, el handler, el nombre del campo y el detalle.

### Bloque B: el cronograma

3. **El calendario (CA-2).** `ProjectsWorkCalendarTests`:
   - `NonWorkingDaysAreWeekendsAndColombianHolidays`, del 2026-12-04 al 2026-12-14: con `CO`, 5, 6, 8, 12 y 13; con `US`, 5, 6, 12 y 13. Una sola lectura
     del país.
   - `TheRangeIsInclusiveAndCrossesTheYear`, `CO`, del 2026-12-25 al 2027-01-03: 25, 26, 27, 1, 2 y 3.
   - `ItFailsForATenantWithoutRegionalSettings`: `InvalidOperationException`, como el de Hr.

   Cambio: el puerto, el adaptador y su registro. `ProjectsLayerTests` sigue en verde **sin tocarla**.
4. **Rango y ventana.** `ProjectScheduleTests`:
   - `TheRangeUsesOnlyTheDatesThatExist`: (`null`, 19), (12, `null`) y (`null`, `null`) dan 12 a 19; sólo nulos, `null`; una fecha, ese día dos veces; un par
     invertido (20, 15) da 15 a 20.
   - `TheNonWorkingWindowAddsTheMarginAndNeverOverflows`, teoría con hoy 2026-12-20:

     | Rango | Ventana |
     | --- | --- |
     | 2026-12-01 a 2027-01-31 | 2026-10-02 a 2027-04-01 |
     | 2021-11-01 a 2021-12-01 | 2021-12-20 a 2022-01-30 |
     | 2026-12-01 a 2206-12-20 | 2026-10-02 a 2031-12-20 |
     | 0001-01-01 a 9999-12-31 | 2021-12-20 a 2031-12-20 |
     | 2206-01-01 a 2206-02-01 | `null` |
     | 1990-01-01 a 1990-02-01 | `null` |
     | sin rango | `null` |

   Cambio: `P.Domain/ProjectSchedule.cs`.
5. **La lectura (CA-1, CA-4).** `ProjectScheduleHandlerTests`, por `GetProjectScheduleHandler`:
   - `StoriesKeepTheDatesTheyHave`: una con sólo inicio, una con sólo fin, una sin fechas y una sin épica salen tal cual y por número; `EstimatedMinutes`
     480 en la cotizada y `null` en la agregada.
   - `EpicsTakeTheirDatesAndProgressFromTheirStories`: dos historias (sólo inicio 2026-12-14; sólo fin 2026-12-18, hecha) dan 14 a 18, 1 de 2; una épica
     vacía, `null`, 0 y 0; salen por posición.
   - `OnlyDateMilestonesAreListedByDate`: de un plan con `Approval`, `PhaseDelivery`, `Closing` y dos `Date` desordenados salen los dos últimos, por
     fecha, y estiran `EndsOn`; un proyecto en blanco da vacío.
   - `AProjectWithoutDatesHasNoRangeAndDoesNotReadTheCalendar`: nulos, lista vacía y cero llamadas al calendario.
   - `TheCalendarIsAskedForTheWindowOnce`: con 2026-12-01 a 2027-01-31 y hoy 2026-12-20, una llamada de 2026-10-02 a 2027-04-01, y su respuesta sale en
     `NonWorkingDays`.
   - `TodayAndOverdueUseTheDayOfTheTenant`: reloj 2026-12-20 04:30 UTC y fin 2026-12-19: en `America/Bogota`, `Today` 19 y `Overdue` `false`; en
     `UTC`, 20 y `true`.
   - `EditScheduleNeedsManageAndAnActiveProject`: `[EditSchedule]` con `projects.manage` y activo; vacío pausado, y con sólo `projects.read` y
     `projects.work`. El tablero del mismo proyecto no la ofrece.
   - `AnotherTenantIsDeniedAndAnUnknownProjectIsNotFound`: `RequestForbiddenException` `authorization.denied`; `projects.project.not_found`.
   - `TheScheduleAsksTheSameNumberOfQueriesForAnySize` (1 y 40 historias): una lectura de proyecto, nombres, plan, hitos agregados, reloj y calendario.
     Es de caracterización: su RED se ve rompiéndola un momento.

   Cambio: DTO, handler, `EditSchedule`, `ForSchedule`, el registro del handler y `FakeProjectsWorkCalendar`.
   `OnlyThePlanReaderDependsOnTheBillingPlanSource` sigue en verde sin tocarla.
6. **La ruta (CA-1, CA-2, CA-4).**
   - `ProjectScheduleApiTests.TheScheduleShowsDatesNonWorkingDaysAndMilestonesWithoutMoney`, un solo host con `SetUpApprovedWithBillingAsync(Fixed)`, tarifa
     trampa y el reloj en 2026-12-20 12:00 UTC. `HU-1` va de 2026-12-14 a 2026-12-18 y `HU-4` sólo tiene inicio, 2027-01-12. Con `projects.read` y sin
     `projects.billing.manage`:
     - `startsOn` 2026-12-14 y `endsOn` 2027-03-31, el hito «Cierre», que es el único en `milestones`;
     - `nonWorkingDays` va de 2026-10-17 a 2027-05-30, trae 2026-12-25 y 2027-01-01 y no trae 2026-12-24;
     - `HU-4` sale con `dueDate` `null`;
     - los nombres de propiedad de la respuesta son **exactamente** los del contrato, los de un hito son `id`, `name` y `date`, y ningún número es un
       monto del seed ni la tarifa trampa.
   - `ProjectScheduleApiTests.AnUnknownProjectIs404`: `projects.project.not_found`.
   - `ProjectsAccessApiTests`: `schedule` se suma a `AnotherTenantInTheRouteIs403Never404` y a `WithTheModuleOffEveryRouteIs403ModuleNotEnabled`.

   Cambio: el endpoint. `TheBoardRoutesStillCarryNoMoney` y `NoResponseCarriesPricesRatesOrAmounts` siguen en verde sin tocarlas.
7. **Cierre del bloque.** README y regla, en un commit `docs:`. La viñeta dice: ausente conserva `startDate` y `null` lo borra, a diferencia de
   `dueDate`; la regla vive en `ProjectStory.StartsAfterDue`; el cronograma muestra nombre y fecha de los hitos por fecha a `projects.read` y nunca un
   monto; los días no laborables salen de `IProjectsWorkCalendar`; la ventana se recorta en `ProjectSchedule.NonWorkingWindow`. Después corren completos
   `Modules.Projects.UnitTests`, `Bootstrapper.UnitTests` y `ArchitectureTests`; de integración, `ProjectStoryStartDateApiTests`,
   `ProjectScheduleApiTests`, `ProjectStoryApiTests`, `ProjectPersistenceTests` y `ProjectsMigrationTests`. El gate lo corre la sesión que cierra la rama.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 5, 6 |
| CA-2 | 3, 6 |
| CA-3 | 1 |
| CA-4 | 5, 6 |

## 7. Atajos prohibidos

- Declarar `startDate` como `DateOnly?` y tratar ausente como `null`, o ponerlo como parámetro `JsonElement` del constructor.
- Darle a `StoryEdit.StartDate` un valor por defecto para no tocar las pruebas.
- Dejar la regla sólo en el validador: no ve el inicio guardado. O repetir la comparación en el handler.
- Rellenar la fecha que falta (con la otra, con hoy o con el estimado).
- Inyectar `IProjectsBillingPlanSource` en el handler, o devolver `ProjectsBillingMilestone` en vez de copiar los tres campos.
- Copiar los festivos o la regla de lunes a viernes en el adaptador; o referenciar Hr o Support desde Projects.
- Usar `DateTime.UtcNow`, `IClock` o una zona fija para «hoy».
- Una consulta por historia, por épica o por día.
- Atrapar la excepción del plan ilegible o del desborde de fechas en vez de evitarla.
- Poner SQL, `UPDATE`, valor por defecto o `CHECK` en la migración.
- Relajar `ProjectsLayerTests`, `TheBoardRoutesStillCarryNoMoney` o `OnlyThePlanReaderDependsOnTheBillingPlanSource`.
- Calcular el esperado de una prueba con `ProjectSchedule` o con el calendario que se prueba.

## 8. Lo que queda al criterio del implementador

- Si el handler arma cada historia y épica en métodos privados o en el mismo `Select`.
- El orden entre las lecturas de nombres, plan y reloj, siempre después del 403 y el 404.
- Los ayudantes privados de las pruebas y cómo se arman las 40 historias.
- Dónde va la ruta en el README y el texto exacto de los comentarios, mientras digan lo de §2.

Risk: medio-bajo. Una columna nula y una lectura nueva; lo existente que cambia es editar una historia, donde un error de «ausente» borraría fechas: lo fijan las pruebas del paso 2.
