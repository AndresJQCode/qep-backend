# 784 - Proyectos: guardar varias fechas del cronograma y proponer fechas

- Tarjeta: <https://trello.com/c/pVS9pxIU>. Rebanada 2 de 5.
- Rama: `feat/project-schedule-changes-784`, desde `develop` `5477f6486` (ya trae la 782).
- Habilita: <https://trello.com/c/V3VdH0vS>.

En las rutas, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Pedido, literal de la tarjeta (el prototipo, la evidencia y los criterios van después de la cita):

> [backend] Proyectos: guardar varias fechas del cronograma y proponer fechas
>
> Qué y por qué. Cambiar el cronograma toca varias historias a la vez, y hoy cada una se guarda aparte. Un proyecto que nace de una cotización
> arranca sin fechas: escribirlas una por una es el motivo típico para no usar el cronograma. Necesidad: https://trello.com/c/aw4OxL2E.
> Rebanada 2 de 5.
>
> Contrato (propuesto; lo decidió el agente el 2026-12-25 con la autonomía que dio el owner):
>
> - `PUT /api/v1/tenants/{tenantId}/projects/{id}/schedule`, permiso `projects.manage`, `If-Match`. Cuerpo
>   `{ changes: [{ storyId, startDate, dueDate }] }`; las dos fechas pueden ser nulas. Todo o nada. Responde el cronograma completo.
>   - 422 en `changes[i].startDate` si el inicio es posterior al fin; 422 en `changes` vacío, repetido o con más de 500; 422 en
>     `changes[i].storyId` si no es del proyecto; `projects.project.paused` si está pausado; 412 `concurrency.conflict`.
> - `POST /api/v1/tenants/{tenantId}/projects/{id}/schedule/suggest`, permiso `projects.manage`. Cuerpo `{ startsOn, hoursPerDay }`;
>   `hoursPerDay` de 1 a 24, 8 si falta. No escribe nada. Responde `{ changes: [{ storyId, startDate, dueDate }], withoutEstimate: [storyId] }`.
>   - Sólo propone para historias sin fechas y no hechas, en el orden de épicas del tablero.
>   - Dura las horas estimadas entre `hoursPerDay`, redondeado hacia arriba a días hábiles; sin estimado, un día, y va en `withoutEstimate`.
>   - Las de un mismo responsable van una tras otra; las que no tienen responsable, una tras otra dentro de su épica.
>
> Términos: ninguno (nuevos). El glosario ya trae **Cronograma** (`ProjectSchedule`), de la 782.
>
> Escenarios: ninguno. Fuera de esta rebanada: dependencias (786). Habilita: https://trello.com/c/V3VdH0vS. Decisiones pendientes del owner:
> ninguna.

Prototipo: https://claude.ai/artifact/F6wH4V3FKp1Z6hUMaohwwQ, mesa `2-cambiar-fechas`
Necesidad: https://trello.com/c/aw4OxL2E
Evidencia: ninguna

Criterios de aceptación (literales; el número es para citarlos):

- (CA-1) Un cambio inválido no guarda ninguno.
- (CA-2) `suggest` llamado dos veces con lo mismo responde lo mismo.
- (CA-3) Ninguna fecha propuesta empieza o termina en un día no laborable.
- (CA-4) El cambio queda en la auditoría.

Atajos aprobados por el owner: ninguno.

Decisión del owner (2026-12-25) para esta tarjeta: no se corre integración, ni la filtrada, ni la suite completa, ni hay video. Las pruebas de
integración se escriben, compilan y corren en <https://trello.com/c/lAJvDrRN>.

## 2. Diseño

Términos: ninguno nuevo. **Cronograma** (`ProjectSchedule`), **Historia** (`ProjectStory`) y **Épica** (`ProjectEpic`) ya están en
`docs/glosario.md`.

### 2.1 Lo verificado en el código

- **Lo que hace hoy el `PUT` de una historia** al cambiar una fecha: `Project.EditStory` deja una fila de actividad `Edited`, sube `Version` una
  vez y el handler audita `projects.story.updated` sobre el recurso de la historia con los nombres de los campos. No publica ningún evento.
- `ProjectStoryActivity.Edited` exige el id de la membresía de quien llama: por eso toda edición pasa por `ProjectsCaller.RequireAsync`.
- `ProjectsUnitOfWork` guarda la actividad, la auditoría y el cambio en un solo `SaveChanges`, y traduce el choque de `version` a 412.
- `ProjectBoardWriteGate.Ensure` ya da el orden 412 y después 422 `projects.project.paused`.
- `GetProjectScheduleHandler` arma la respuesta dentro del handler: para que el `PUT` la devuelva hay que extraerla.
- `ProjectBoardActions.ForSchedule` ya ofrece `EditSchedule` con `projects.manage` y el proyecto activo, y su comentario ya nombra esta tarjeta.
- **Una historia puede tener estimado 0 y no `null`:** `EstimatedMinutesOf` de un ítem cotizado sin estimaciones suma 0. Una estimación guardada es
  mayor que 0, así que 0 también es «sin estimado».
- Los minutos sirven para dividir: las horas traen dos decimales y 0,01 h ya redondea a 1 minuto, así que pasar a minutos no quita ni agrega un día.
- `IProjectsWorkCalendar` lee el país una vez y recorre el rango. Su recorrido usa `AddDays(1)` y **lanza si el rango llega a `9999-12-31`**. El `GET`
  no lo alcanza por su recorte; `suggest` sí, porque `startsOn` lo escribe una persona.
- `ProjectsRoutesTests.EveryWriteRouteDeclaresThe412OfAWriteRace` toma toda ruta que no es `GET` por escritura: `suggest` la pondría en rojo.
- No hay columna nueva: **no hay migración**.

### 2.2 El `PUT` del cronograma

**Domain**

- `P.Domain/ProjectSchedule.cs`: `public const int MaxChanges = 500;` y
  `public sealed record StoryScheduleChange(Guid StoryId, DateOnly? StartDate, DateOnly? DueDate);`.
- `ProjectStory.Reschedule(DateOnly? startDate, DateOnly? dueDate, DateTimeOffset now) : List<StoryEditField>`, `internal`: compara, asigna y devuelve
  `StartDate` y `DueDate` si cambiaron. La asignación se extrae a un método privado que también usa `Edit`: una sola copia. `Edit` conserva su orden
  y su comprobación previa. `Reschedule` no comprueba el par: lo hace antes el agregado, con el índice de la fila.
- `Project.RescheduleStories(IReadOnlyList<StoryScheduleChange> changes, Guid actorMemberId, DateTimeOffset now) : IReadOnlyList<StoryScheduleEdit>`,
  justo después de `EditStory`, con `public sealed record StoryScheduleEdit(Guid StoryId, IReadOnlyList<StoryEditField> Fields)`:
  1. `EnsureNotPaused()`.
  2. Revisa **todas** las filas sin tocar nada y junta los errores: `Changes` si un id se repite; `Changes[i].StoryId` si no es del proyecto;
     `Changes[i].StartDate` con `ProjectStory.StartsAfterDue`. Si hay alguno, un solo `ProjectsDomainException` `validation.failed` con todas las claves.
  3. Aplica en el orden recibido. Cada historia que cambió deja una fila `Edited`; las que no, nada.
  4. `Touch(now)` **una sola vez** si cambió al menos una. Devuelve sólo las que cambiaron.
  - Busca las historias en un diccionario por id, no con `RequireStory` por fila.

**Application:** `P.Application/ProjectScheduleChanges.cs`, nuevo.

- `SaveProjectScheduleRequest(IReadOnlyList<ProjectScheduleChangeRequest?>? Changes)` y
  `ProjectScheduleChangeRequest(Guid? StoryId, DateOnly? StartDate, DateOnly? DueDate)`: anulables para que lo ausente sea 422 con campo y no 400.
- `SaveProjectScheduleValidator`:
  - una sola regla en `Changes`, con `CascadeMode.Stop`: no nula ni vacía («Envía al menos un cambio.»), hasta `MaxChanges` («Puedes guardar hasta 500
    cambios a la vez.») y sin ids repetidos («Hay historias repetidas en la lista.»). Los nulos y los `Guid.Empty` no cuentan como repetidos;
  - por fila, sólo dentro del tope (como `ReplaceProjectTeamValidator.WithinTheLimit`): `NotNull`, y en `ChildRules` `StoryId` presente y no vacío y
    `StartDate` con `ProjectStory.StartsAfterDue` y `ProjectStory.StartAfterDueMessage`.
- `SaveProjectScheduleCommand(Guid TenantId, Guid ProjectId, long ExpectedVersion, SaveProjectScheduleRequest Request) : ICommand<ProjectScheduleDto>`.
- `SaveProjectScheduleHandler`, en este orden: `ProjectsAuthorization.EnsureAsync` con `projects.manage`; validador; `ProjectsCaller.RequireAsync`;
  `FindAsync` (404); `ProjectBoardWriteGate.Ensure` (412 y después `paused`); `Project.RescheduleStories`; una auditoría por historia que cambió; un
  `SaveChangesAsync`; la respuesta. Sin cambios no audita ni guarda.
- `ProjectScheduleComposer` en `P.Application/ProjectSchedule.cs`:
  `ComposeAsync(Guid tenantId, Project project, CancellationToken cancellationToken) : Task<ProjectScheduleDto>`, con el cuerpo que hoy está en
  `GetProjectScheduleHandler`. El `GET` y el `PUT` lo comparten; el `GET` no cambia su respuesta ni su número de consultas.

**Api:** `MapPut("/{id:guid}/schedule", SaveScheduleAsync)`, política `projects.manage`, `RequireVersion(httpContext)`. Declara 200, 403, 404, 412, 422 y
428. Sin `ETag`, como el `GET`: la versión nueva va en el cuerpo.

| `PUT` con | Resultado |
| --- | --- |
| Varias filas válidas | 200 con el cronograma; `version` sube en 1, no en una por historia |
| Una fila mala entre buenas | 422 con su índice; no se guarda ninguna (CA-1) |
| Varias filas malas | Un solo 422 con todas las claves de la misma etapa: primero las del validador y, si pasa, las del agregado |
| Todo igual a lo guardado | 200, misma `version`, sin actividad, auditoría ni guardado |
| Unas cambian y otras no | Actividad y auditoría sólo de las que cambian |
| `startDate` y `dueDate` en `null`, o ausentes | Se borran: la fila es el par completo |
| Una sola fecha | Se guarda sola |
| Historia hecha | Se guarda, como en el `PUT` de una historia |
| `changes` ausente, `null` o `[]` | 422 en `changes` |
| Una fila `null` | 422 en `changes[i]` |
| `storyId` ausente, vacío, o de otro proyecto o empresa | 422 `validation.failed` en `changes[i].storyId`; el mensaje no dice si existe en otro lado |
| Texto que no es fecha o Guid | 400 del binding, como hoy `dueDate` |
| Sin membresía activa | 403 `authorization.denied`, como en el `PUT` de una historia |
| Pausado | 422 `projects.project.paused`, sin mapa, también si no habría cambios |
| Ruta de otra empresa | 403 `authorization.denied`, nunca 404 |

### 2.3 `suggest`

**Domain:** `P.Domain/ProjectScheduleSuggestion.cs`, nuevo, puro, sin reloj ni puertos.

- `public sealed record ProjectScheduleProposal(IReadOnlyList<StoryScheduleChange> Changes, IReadOnlyList<Guid> WithoutEstimate)`.
- `CandidatesOf(Project project) : IReadOnlyList<ProjectStory>`: sin ninguna de las dos fechas y fuera de `Done`. Orden: posición de la épica, las
  que no tienen épica al final, y dentro de cada grupo por `Number`. Es un orden total: no depende de cómo EF trae las colecciones (CA-2).
- `CalendarWindow(DateOnly startsOn) : ProjectScheduleRange`: de `startsOn` a `ProjectSchedule.HorizonYears` (5) años después, topada en
  `DateOnly.MaxValue` sin desbordar.
- `Propose(Project project, DateOnly startsOn, int hoursPerDay, IReadOnlyCollection<DateOnly> nonWorkingDays) : ProjectScheduleProposal`:
  1. Arma la lista de días hábiles de la ventana, una sola vez (a lo sumo 1.827).
  2. Cada historia va a una fila: la de su responsable, sea cual sea la épica; sin responsable, la de su épica; sin ninguno de los dos, la fila «sin
     épica». Cada fila guarda la posición del siguiente día hábil libre, desde 0.
  3. Duración en días: minutos entre `hoursPerDay * 60`, hacia arriba, en aritmética entera; sin estimado (`null` o 0), un día y su id va en
     `WithoutEstimate`, en el orden de `Changes`.
  4. Inicio, el día en la posición de la fila; fin, el de la posición más duración menos uno. Son índices en `long`: ni un recorrido por día ni un
     desborde, por grande que sea el estimado. Todo extremo sale de la lista de días hábiles (CA-3).
  5. Si el fin cae después del último día de la lista, 422 (§2.5).

**Application:** `P.Application/ProjectScheduleSuggestions.cs`, nuevo.

- `SuggestProjectScheduleRequest(DateOnly? StartsOn, int? HoursPerDay)`. `SuggestProjectScheduleValidator`: `StartsOn` presente («Elige la fecha de
  inicio.») y `HoursPerDay`, si viene, de 1 a 24 («Las horas por día van de 1 a 24.»). Ausente o `null` vale 8 (`DefaultHoursPerDay`).
- `ProjectScheduleSuggestionDto(IReadOnlyList<ProjectScheduleChangeDto> Changes, IReadOnlyList<Guid> WithoutEstimate)` y
  `ProjectScheduleChangeDto(Guid StoryId, DateOnly StartDate, DateOnly DueDate)`. `changes` tiene la forma del cuerpo del `PUT` para que la pantalla la
  mande tal cual; el motivo va en el DTO.
- `SuggestProjectScheduleQuery(Guid TenantId, Guid ProjectId, SuggestProjectScheduleRequest Request) : IQuery<ProjectScheduleSuggestionDto>`. Es una
  consulta: el handler no recibe unidad de trabajo ni auditoría.
- `SuggestProjectScheduleHandler`: permiso `projects.manage`; validador; `FindAsync` (404); sin candidatas responde las dos listas vacías **sin leer el
  calendario**; si las hay, una sola lectura de `IProjectsWorkCalendar` con la ventana, y `Propose`.

**Bootstrapper:** `ProjectsWorkCalendar` recorre por `DayNumber` en vez de `AddDays`: corrige el desborde donde nace y no en quien lo llama.

**Api:** `MapPost("/{id:guid}/schedule/suggest", SuggestScheduleAsync)`, política `projects.manage`, con `QueryAsync`. Declara 200, 403, 404 y 422. No pide
`If-Match` ni declara 412, porque no escribe: `ProjectsRoutesTests` la exceptúa por nombre, con el motivo.

| Caso | Resultado |
| --- | --- |
| `startsOn` en sábado, domingo o festivo | La primera historia empieza el siguiente día hábil |
| `startsOn` pasado | Se acepta: el proyecto pudo empezar antes de cargar sus fechas |
| Historia con una sola fecha | Tiene fecha: no se propone |
| Historia hecha | No se propone, tampoco sale en `withoutEstimate` |
| Responsable con historias que ya tienen fechas | Esas no corren su fila: la propuesta parte de `startsOn` |
| Mismo responsable en dos épicas | Una tras otra, primero la épica de arriba |
| Responsable que ya no es miembro | Sigue siendo una fila propia |
| Proyecto pausado | Responde igual: no escribe. El `PUT` sí lo rechaza |
| Sin candidatas, o proyecto en blanco sin historias | 200 con `changes: []` y `withoutEstimate: []` |
| `hoursPerDay` con decimales | 400 del binding: el contrato habla de 1 a 24 |

### 2.4 Auditoría (CA-4)

Una entrada `projects.story.updated` por historia que cambió, sobre el recurso de la historia y con `["startDate"]`, `["dueDate"]` o los dos en ese
orden: el mismo rastro que deja el `PUT` de una historia, y el molde de `SetTimeEntriesBillableHandler`, que audita por registro. Van en el mismo
`SaveChanges`. Los nombres salen de `ProjectStoryEditFields.ContractNames`. No hay acción nueva.

### 2.5 Decisión abierta: una propuesta que no cabe

El contrato no dice qué pasa cuando lo propuesto no cabe en el calendario. Puede ocurrir: una estimación admite 10.000 horas por rol, y con
`hoursPerDay: 1` la fila de una persona pasa de décadas a más allá de `9999-12-31`. Sin un tope, la petición recorre millones de días o da 500.

**Recomendado, y lo que este spec describe mientras se decide:** la propuesta cubre cinco años desde `startsOn`, y lo que no cabe da 422
`validation.failed` en `hoursPerDay`: «El trabajo no cabe en los cinco años siguientes a esa fecha. Sube las horas por día o revisa los estimados.» No agrega
códigos; sí un caso de error que la tarjeta no enumera.

**Alternativa:** omitir en silencio las historias que no caben. Respeta el contrato a la letra, pero la persona ve historias sin fecha y no sabe por qué.

Cambiarla después es tocar `Propose`, el paso 6 y la fila del README.

### 2.6 Desviaciones del contrato y precisiones

Única desviación: el 422 de §2.5, abierta. Precisiones para el cierre y la tarjeta del frontend, que no cambian el contrato:

- Las dos fechas ausentes equivalen a `null`: la fila es el par completo. Difiere del `PUT` de una historia, donde `startDate` ausente conserva.
- `suggest` puede devolver más de 500 cambios si el proyecto tiene más de 500 historias sin fecha (la cotización admite 300 ítems; las agregadas no tienen
  tope). La pantalla los manda en tandas, cada una con la `version` que devolvió la anterior.
- Entre `suggest` y el `PUT` el tablero puede cambiar: lo atrapa el `If-Match` con la `version` del cronograma.
- `EditSchedule` no cambia y sigue siendo la única acción: habilita las dos rutas.

`tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` gana exactamente seis líneas, en estos dos lugares:

```text
Modules.Projects.Application.SaveProjectScheduleValidator | . | changes
Modules.Projects.Application.SaveProjectScheduleValidator | . | changes[]
Modules.Projects.Application.SaveProjectScheduleValidator | changes[] ChildRules | startDate
Modules.Projects.Application.SaveProjectScheduleValidator | changes[] ChildRules | storyId
```

entre `RespondProjectPreInvoiceValidator` y `ScopeTemplateWriteValidator`, y

```text
Modules.Projects.Application.SuggestProjectScheduleValidator | . | hoursPerDay
Modules.Projects.Application.SuggestProjectScheduleValidator | . | startsOn
```

entre `SetTimeEntriesBillableValidator` y `TimeEntryWriteValidator`. Sólo se agregan líneas y ninguna regla se afloja, pero
`test-feature.ps1 -DryRun` avisará «Requiere autorización del owner: cambió una prueba de arquitectura», y en las tarjetas de Proyectos ese aviso frena
el merge. Lo resuelve quien cierra la rama.

### 2.7 Cruce con `feat/project-update-800`

Esa rama toca los mismos archivos y sigue sin mergear. Para que los dos cambios no se pisen:

| Archivo | La 800 escribe | Esta tarjeta escribe |
| --- | --- | --- |
| `P.Application/ProjectStories.cs` | `ProjectBoardAction.Update`, `ForBoard`, `ByStatus` | Nada |
| `P.Application/ProjectsAuditActions.cs` | `ProjectUpdated` | Nada: reutiliza `StoryUpdated` |
| `P.Domain/Project.cs` | `ProjectEditField` arriba y `Update` antes de `Pause` | `RescheduleStories`, justo después de `EditStory` |
| `P.Api/ProjectsEndpoints.cs` | Antes de `pause` | Junto a `GetScheduleAsync`, ruta y método |
| `ProjectsRegistration.cs` | Antes de pausar | Junto a `GetProjectScheduleHandler` |
| `ValidationErrorKeys.snapshot.txt` | Tras `UpdateProjectStoryValidator` | Los dos lugares de §2.6 |
| `T.UnitTests/ProjectsRoutesTests.cs` | Un `using` y una prueba al final | El filtro de la prueba que ya existe |
| `T.UnitTests/ProjectTests.cs` y `ProjectsTestDoubles.cs` | Pruebas y `Actors` | Nada: las pruebas van en archivos nuevos |
| `README.md` y `projects.md` | Sección de pausar y viñeta de arriba | Sección y viñeta del cronograma (782) |

La 800 cambia `ByStatus`, pero `ForSchedule` le pasa `whilePaused` vacío: `EditSchedule` se comporta igual con las dos.

### 2.8 Decisiones tomadas

Decisión tomada: el lote deja una actividad y una auditoría por historia que cambió, con la acción `projects.story.updated`; alternativa: una sola entrada del proyecto con una acción nueva, que no dice qué historias cambiaron; se deshace con: publicar una entrada en `SaveProjectScheduleHandler`.

Decisión tomada: en el `PUT` del cronograma una fecha ausente es `null` y la borra; alternativa: un `JsonElement` como `startDate` en el `PUT` de una historia, que existe por un frontend viejo que aquí no hay; se deshace con: cambiar el tipo en `ProjectScheduleChangeRequest`.

Decisión tomada: una fecha mal escrita en el cronograma es el 400 del binding, como `dueDate` hoy; alternativa: 422 con campo mediante `JsonElement`; se deshace con: el mismo cambio de tipo.

Decisión tomada: guardar sin cambios responde 200 sin subir la versión, auditar ni guardar; alternativa: subirla siempre, que haría chocar a los demás por nada; se deshace con: quitar la condición en `RescheduleStories`.

Decisión tomada: `suggest` responde también con el proyecto pausado; alternativa: 422 `projects.project.paused`, que el contrato sólo pide en el `PUT`; se deshace con: llamar a `EnsureNotPaused` en el handler.

Decisión tomada: las historias que ya tienen fechas no corren la fila de su responsable; alternativa: empezar después de la última, y una fecha lejana mal escrita arrastraría toda la propuesta; se deshace con: calcular la posición inicial de cada fila en `Propose`.

Decisión tomada: una historia con una sola fecha no se propone; alternativa: completar la que falta, que podría contradecir la escrita; se deshace con: cambiar el filtro de `CandidatesOf`.

Decisión tomada: un estimado de 0 minutos cuenta como sin estimado; alternativa: tratarlo como un día estimado sin avisar; se deshace con: comparar sólo con `null`.

Decisión tomada: las historias sin épica van al final; alternativa: al principio; se deshace con: cambiar la clave de orden en `CandidatesOf`.

Decisión tomada: `suggest` es una consulta por `POST` sin 412, exceptuada por nombre en `ProjectsRoutesTests`; alternativa: declarar un 412 que nunca responde; se deshace con: quitar la excepción y declararlo.

### 2.9 Descartadas

- **El camino corto:** un bucle en el handler que llame a `Project.EditStory` por fila. Sube la versión una vez por historia, no revisa todo antes de tocar y
  obliga a reenviar título, criterios y responsable.
- Que el frontend llame al `PUT` de cada historia: no es todo o nada.
- Extraer el armado de la respuesta copiándolo en el `PUT`, o llamar al handler del `GET` desde el del `PUT`: el repo comparte un compositor.
- Calcular la propuesta en el handler: es una regla del dominio y se prueba sin puertos.
- Sumar un método «siguiente día hábil» al puerto, o llamarlo por historia: una consulta por paso.
- Topar `suggest` en 500 cambios: una segunda llamada solaparía a cada persona con lo ya guardado.
- Recortar la ventana un día para esquivar el desborde del adaptador: tapa el síntoma.
- Un código de error nuevo para lo ajeno al proyecto: el contrato pide el campo.

## 3. Código a imitar

| Pieza | Archivo que ya lo hace |
| --- | --- |
| `Project.RescheduleStories` | `P.Domain/Project.cs`, `EditStory`; revisar todo antes de tocar, `P.Domain/ProjectStory.cs`, `ReplaceCriteria` |
| `ProjectStory.Reschedule` | `P.Domain/ProjectStory.cs`, `Assign` y `Edit` |
| `SaveProjectScheduleValidator` | `P.Application/ProjectTeam.cs`, `ReplaceProjectTeamValidator` |
| `SaveProjectScheduleHandler` | `P.Application/ProjectStories.cs`, `UpdateProjectStoryHandler`; en lote, `P.Application/ProjectTimeBilling.cs`, `SetTimeEntriesBillableHandler` |
| `ProjectScheduleComposer` | `P.Application/ProjectTeam.cs`, `ProjectTeamComposer`, que comparten su `GET` y su `PUT` |
| `ProjectScheduleSuggestion` (dominio puro) | `P.Domain/ProjectSchedule.cs` |
| Consulta por `POST` con validador | `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/RackBlockHandlers.cs`, `PreviewRackBlockHandler`, y su ruta en `Modules.Wms.Api/LayoutEndpoints.cs` |
| Las rutas | `P.Api/ProjectsEndpoints.cs`, `UpdateStoryAsync` y `GetScheduleAsync` |
| Pruebas del validador | `T.UnitTests/ProjectTeamValidatorTests.cs` |
| Pruebas de los handlers | `T.UnitTests/ProjectScheduleHandlerTests.cs` y `ProjectStoriesHandlerTests.cs` |
| Pruebas HTTP | `T.IntegrationTests/ProjectScheduleApiTests.cs` y `ProjectStoryApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Reglas duras»: TDD con RED y GREEN literales; no inventar.
- `CLAUDE.md`, «Convenciones del backend»: backend for frontend con el motivo en el DTO; 403 y nunca 404 entre empresas; auditoría en la misma
  transacción; ningún status armado a mano.
- `CLAUDE.md`, «Gotchas generales»: los `.cs` se editan con la herramienta de edición; rutas absolutas del worktree.
- `CLAUDE.md`, «Verificación», excepción de las tarjetas de Proyectos: sin integración. «Ejecución de planes: por bloques».
- `.claude/rules/projects.md`: `StartsAfterDue` es la única regla del par; el estimado sale de `Project.EstimatedMinutesOf`; los días no laborables, de
  `IProjectsWorkCalendar`; el cronograma no muestra dinero; la auditoría lleva sólo nombres de campos.
- `.claude/rules/projects.md`, consumo de horas: cambiar fechas no toca minutos ni estimado, así que se guarda con `SaveChangesAsync` y no con
  `ProjectHoursWriter`.
- `.claude/rules/pruebas-y-entorno-local.md`: lo nuevo va en unitarias; el host con Postgres, sólo para el HTTP y la base.
- `.claude/rules/sql-entre-modulos.md`: no aplica; no hay SQL ni columnas nuevas.
- `docs/glosario.md`: **Cronograma**, **Historia**, **Épica**.

## 5. Archivos

**Crear en `src`**

- `P.Domain/ProjectScheduleSuggestion.cs`: candidatas, ventana y propuesta.
- `P.Application/ProjectScheduleChanges.cs`: cuerpo, validador, comando y handler del `PUT`.
- `P.Application/ProjectScheduleSuggestions.cs`: cuerpo, validador, DTO, consulta y handler de `suggest`.

**Modificar en `src`**

- `P.Domain/ProjectSchedule.cs`: `MaxChanges` y `StoryScheduleChange`.
- `P.Domain/ProjectStory.cs`: `Reschedule` y la asignación de fechas compartida con `Edit`.
- `P.Domain/Project.cs`: `StoryScheduleEdit` y `RescheduleStories`.
- `P.Application/ProjectSchedule.cs`: `ProjectScheduleComposer`; el handler del `GET` delega en él.
- `P.Api/ProjectsEndpoints.cs`: las dos rutas.
- `src/Bootstrapper/Registration/ProjectsRegistration.cs`: los dos handlers y el compositor.
- `src/Bootstrapper/ProjectsWorkCalendar.cs`: el recorrido por `DayNumber`.

**Crear en pruebas**

- `T.UnitTests/ProjectRescheduleTests.cs`: el agregado.
- `T.UnitTests/SaveProjectScheduleValidatorTests.cs` y `SaveProjectScheduleHandlerTests.cs`: el `PUT`.
- `T.UnitTests/ProjectScheduleSuggestionTests.cs`: la propuesta.
- `T.UnitTests/SuggestProjectScheduleValidatorTests.cs` y `SuggestProjectScheduleHandlerTests.cs`: `suggest`.
- `T.IntegrationTests/ProjectScheduleChangesApiTests.cs`: las dos rutas por HTTP. Se escribe y compila; no se corre acá.

**Modificar en pruebas**

- `T.UnitTests/ProjectScheduleHandlerTests.cs`: sólo cómo se construye el handler del `GET`; ninguna afirmación cambia.
- `T.UnitTests/ProjectsRoutesTests.cs`: la excepción de `suggest` y las respuestas de las dos rutas.
- `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectsWorkCalendarTests.cs`: el último día de `DateOnly`.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: las seis líneas de §2.6.
- `T.IntegrationTests/ProjectsAccessApiTests.cs`: las dos rutas en otra empresa y con el módulo apagado.

**Documentos**

- `README.md`: las dos rutas en la tabla del cronograma, con sus errores.
- `.claude/rules/projects.md`: una viñeta después de la de la 782.

`docs/estado.md` no se toca en la rama. `docs/glosario.md` no cambia.

## 6. Pasos

Cada paso deja su commit, con RED y GREEN literales. Si el fallo esperado es de compilación, el RED es la salida del build. Filtro:
`dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>"`. Los esperados son literales, nunca calculados con el código que se prueba.

### Bloque A: guardar varias fechas

1. **El agregado (CA-1).** `ProjectRescheduleTests`, sobre un proyecto cotizado de tres historias con la actividad ya vaciada y la versión anotada:
   - `SeveralStoriesChangeWithASingleVersion`: HU-1 a 2027-03-01 y 2027-03-05, HU-2 sólo inicio, HU-3 sólo fin → la versión sube en 1, `UpdatedAt` es el
     del cambio, hay tres filas `Edited` con el actor, y los campos devueltos son `[StartDate, DueDate]`, `[StartDate]` y `[DueDate]`.
   - `OneBadRowLeavesEveryStoryUntouched`: HU-1 válida, una historia ajena en la fila 1 y HU-3 con inicio 20 y fin 19 en la fila 2 → `validation.failed` con
     exactamente `Changes[1].StoryId` y `Changes[2].StartDate`; HU-1 sigue sin fechas, versión igual y sin actividad.
   - `ARepeatedStoryIsRejected`: la clave es `Changes`; nada cambia.
   - `OnlyTheStoriesThatChangeLeaveActivity`: HU-1 con lo que ya tenía y HU-2 distinta → devuelve y registra sólo HU-2. Repetir el lote devuelve vacío y no
     sube la versión.
   - `NullDatesClearThem` y `ADoneStoryCanBeRescheduled`.
   - `APausedProjectRejectsTheChangesEvenWithoutChanges`: `projects.project.paused`.

   Cambio: `StoryScheduleChange`, `StoryScheduleEdit`, `MaxChanges`, `ProjectStory.Reschedule` y `Project.RescheduleStories`. `ProjectStoryTests` sigue en
   verde sin tocarla.

2. **El validador.** `SaveProjectScheduleValidatorTests`:
   - `TheListIsRequiredBoundedAndWithoutRepeats`, teoría: `null`, vacía, 501 filas y dos con el mismo id → un solo error, en `Changes`; 500 distintas pasan.
   - `BeyondTheLimitNoRowIsRead`: 501 filas, todas nulas → sólo `Changes`.
   - `EachBadRowIsMarkedOnItsField`: una fila `null` → `Changes[0]`; sin `StoryId` o con `Guid.Empty` → `Changes[i].StoryId`; inicio 20 y fin 19 →
     `Changes[i].StartDate` con «La fecha de inicio no puede ser posterior a la fecha objetivo.».
   - `NullOneSidedAndEqualDatesAreValid`.
   - `ValidationErrorKeyTests.EveryValidatorRuleKeepsItsHttpKey` sale roja y nombra las cuatro líneas de §2.6; se agregan a mano en este commit.

   Cambio: el cuerpo y `SaveProjectScheduleValidator`.

3. **El caso de uso (CA-1, CA-4).** Primero, en un commit `refactor:`, `ProjectScheduleComposer`: `ProjectScheduleHandlerTests` en verde antes y después,
   cambiando sólo la construcción. Después, `SaveProjectScheduleHandlerTests`:
   - `SavingReturnsTheWholeScheduleWithOneVersionAndAuditsEachStory`: dos historias → `Version` más 1, sus fechas y las demás historias en la respuesta, y
     `AllowedActions` `["EditSchedule"]`; un guardado; dos entradas `projects.story.updated`, recurso de cada historia, con `["startDate", "dueDate"]` y
     `["dueDate"]`.
   - `AnInvalidChangeSavesNothing`: una buena y una ajena → 422 con `Changes[1].StoryId`; 0 guardados, sin auditoría y la buena sin fechas.
   - `SavingTheSameDatesNeitherAuditsNorSaves`: misma versión y 0 guardados.
   - `TheErrorsComeInTheOrderOfTheContract`: sin `projects.manage`, con sólo `projects.work` y otra empresa → 403 `authorization.denied`; lista vacía en un
     proyecto que no existe → `ValidationException`; sin membresía → 403; proyecto que no existe → `projects.project.not_found`; versión vieja y pausado → 412
     `concurrency.conflict`; pausado con una historia ajena → `projects.project.paused`. En todos, 0 guardados.
   - `ItReadsTheSameNumberOfTimesForAnySize`, 1 y 40 cambios: una lectura de proyecto, nombres, plan, reloj y calendario.

   `CompositionRootTests.EveryCommandAndQueryHasItsHandlerRegistered` sale roja hasta registrar el handler. Cambio: comando, handler y registros.

4. **La ruta.** `ProjectsRoutesTests.TheScheduleWriteRouteDeclaresItsPolicyAndItsAnswers`: `PUT /{id:guid}/schedule`, política `projects.manage`, y 200, 403,
   404, 412, 422 y 428. Cambio: `MapPut` y
   `SaveScheduleAsync(Guid tenantId, Guid id, SaveProjectScheduleRequest request, IRequestDispatcher dispatcher, HttpContext httpContext, CancellationToken cancellationToken)`.

### Bloque B: proponer fechas

5. **El calendario hasta el último día.** `ProjectsWorkCalendarTests.TheRangeCanEndOnTheLastDate`, `US`, del 9999-12-30 (jueves) al 9999-12-31 (viernes) → vacío.
   El RED es `ArgumentOutOfRangeException`. Cambio: `ProjectsWorkCalendar` recorre números de día.

6. **La propuesta (CA-2, CA-3).** `ProjectScheduleSuggestionTests`. Salvo que se diga otra cosa, `startsOn` es el jueves 2026-12-24, 8 horas por día, y los no
   laborables son literales: 2026-12-25, 26 y 27; 2027-01-01, 2, 3, 9, 10 y 11.
   - `EachAssigneeAndEachUnassignedEpicIsItsOwnLine`:

     | Historia | Épica | Responsable | Horas | Propuesta |
     | --- | --- | --- | --- | --- |
     | HU-1 | Diseño | Lina | 16 | 2026-12-24 a 2026-12-28 |
     | HU-2 | Diseño | ninguno | 4 | 2026-12-24 a 2026-12-24 |
     | HU-3 | Diseño | ninguno | 12 | 2026-12-28 a 2026-12-29 |
     | HU-4 | Desarrollo | Lina | 8,5 | 2026-12-29 a 2026-12-30 |
     | HU-5 | Desarrollo | ninguno | 8 | 2026-12-24 a 2026-12-24 |
     | HU-6 | sin épica | ninguno | sin estimaciones (0) | 2026-12-24 a 2026-12-24 |
     | HU-7, agregada | sin épica | ninguno | `null` | 2026-12-28 a 2026-12-28 |

     `Changes` sale en ese orden y `WithoutEstimate` es HU-6 y HU-7.
   - `TheOrderFollowsTheEpicsAndThenTheNumber`: HU-7 agregada a Diseño y de Lina → va antes que HU-4 en `Changes`, y HU-4 empieza cuando HU-7 termina.
   - `TheDurationRoundsUpToWorkingDays`, teoría (horas, horas por día → días), sin días no laborables: (8, 8 → 1), (8,01, 8 → 2), (0,5, 8 → 1), (16, 8 → 2),
     (10, 3 → 4), (24, 24 → 1), (5, 1 → 5). El esperado es la fecha final literal.
   - `ANonWorkingStartMovesToTheNextWorkingDay`: 2026-12-26 → 2026-12-28; 2027-01-01 → 2027-01-04.
   - `NoProposedDateFallsOnANonWorkingDay`: 7 historias de 12 horas de Lina → la última termina el 2027-01-15 y ningún inicio ni fin está en la lista. Es una propiedad:
     compara contra la lista literal.
   - `OnlyUndatedStoriesNotDoneAreProposed`: con las dos fechas, sólo inicio, sólo fin y hecha → fuera de `Changes` y de `WithoutEstimate`; la que ya tiene
     fechas y es de Lina no corre a la siguiente de Lina.
   - `TheProposalIsTheSameTwice`: dos llamadas dan las mismas listas y el proyecto conserva versión, fechas y actividad.
   - `WorkThatDoesNotFitInFiveYearsIsRejected`, 1 hora por día y sin días no laborables: 1.827 horas terminan el 2031-12-24; 1.828 dan `validation.failed` con la
     única clave `HoursPerDay`; 10.000 horas en 20 roles, lo mismo.
   - `TheLastDatesDoNotOverflow`: `startsOn` 9999-12-31 → la ventana es ese día, una historia de 8 horas lo ocupa y una de 16 da el 422.

   Cambio: `P.Domain/ProjectScheduleSuggestion.cs`.

7. **El caso de uso y la ruta (CA-2, CA-3).**
   - `SuggestProjectScheduleValidatorTests`: sin `StartsOn` → `StartsOn`; `HoursPerDay` 0, 25 y -1 → `HoursPerDay`; 1, 24 y `null` pasan. El snapshot suma sus dos
     líneas.
   - `SuggestProjectScheduleHandlerTests`:
     - `WithoutHoursPerDayItUsesEight`: una historia de 16 horas ocupa dos días.
     - `TheCalendarIsReadOnceForFiveYears`: una llamada, de 2026-12-24 a 2031-12-24, con 1 y con 40 historias.
     - `WithoutCandidatesTheListsAreEmptyAndTheCalendarIsNotRead`: todas con fechas, y un proyecto en blanco.
     - `APausedProjectStillGetsAProposal`.
     - `TheProposalCanBeSavedAsIs`: lo que responde, pasado al `PUT`, queda en el cronograma; un segundo `suggest` responde vacío.
     - `TheErrorsComeInOrder`: sin `projects.manage` y otra empresa → 403 `authorization.denied`; sin `startsOn` en un proyecto que no existe →
       `ValidationException`; proyecto que no existe → 404.
   - `ProjectsRoutesTests`: `EveryWriteRouteDeclaresThe412OfAWriteRace` exceptúa sólo `POST /{id:guid}/schedule/suggest`, y
     `TheSuggestRouteDeclaresItsPolicyAndItsAnswers` afirma `projects.manage` y 200, 403, 404 y 422.

   Cambio: `ProjectScheduleSuggestions.cs`, su registro y la ruta.

8. **El contrato por HTTP.** `ProjectScheduleChangesApiTests`, sobre `OpenedBoard` y `CreateManagerMemberClient` (Lina). El comportamiento ya lo dieron las
   unitarias; acá la evidencia es que compila, y la corrida queda para <https://trello.com/c/lAJvDrRN>.
   - `SeveralDatesAreSavedAtOnceAndAudited`: `If-Match` `"1"`, HU-1 y HU-4 → 200 con `version` 2 y las fechas; el `GET` responde lo mismo; una entrada
     `projects.story.updated` por historia y ninguna de HU-2; el detalle de HU-1 trae una fila `Edited` (CA-4).
   - `AnInvalidChangeSavesNone`: HU-1 válida más una historia desconocida → 422 con la única clave `changes[1].storyId`; más un inicio posterior →
     `changes[1].startDate`; lista vacía, repetida y de 501 → `changes`. Después, el `GET` sigue en `version` 1, sin fechas y sin auditoría (CA-1).
   - `TheVersionAndThePauseAreChecked`: versión vieja → 412 `concurrency.conflict`; sin `If-Match` → 428; pausado → 422 `projects.project.paused`.
   - `TheSuggestionSkipsHolidaysRepeatsAndWritesNothing`: país `CO`, `startsOn` 2026-12-24 y 4 horas por día (cada ítem del seed trae 8) → HU-1, 24 a 28;
     HU-2, 29 a 30; HU-3 y HU-4, 24 a 28. Dos llamadas dan el mismo cuerpo y el `GET` sigue en `version` 1 (CA-2, CA-3). Los nombres de propiedad son
     exactamente los del contrato.
   - `OnlyAManagerChangesOrSuggests`: con sólo `projects.read` y `projects.work` → 403 en las dos rutas.
   - `ProjectsAccessApiTests`: las dos rutas se suman a `AnotherTenantInTheRouteIs403Never404` y a `WithTheModuleOffEveryRouteIs403ModuleNotEnabled`.

9. **Cierre,** en un commit `docs:`. README y la viñeta de `projects.md`, que dice: el lote pasa por `Project.RescheduleStories`, que revisa todas las filas antes de
   tocar y sube la versión una vez; audita por historia; en el lote una fecha ausente borra; `suggest` no escribe, y su orden y sus filas viven sólo en
   `ProjectScheduleSuggestion`; 0 minutos es sin estimado; la ventana es de cinco años.

   Después corren completos `Modules.Projects.UnitTests`, `Bootstrapper.UnitTests` y `ArchitectureTests`, compilan `src/Api` y
   `Modules.Projects.IntegrationTests`, y quien cierra la rama corre `.\scripts\test-feature.ps1 -DryRun` leyendo sus avisos. **No se corre integración.**

| Criterio | Pasos |
| --- | --- |
| CA-1 | 1, 3, 8 |
| CA-2 | 6, 8 |
| CA-3 | 6, 8 |
| CA-4 | 3, 8 |

## 7. Atajos prohibidos

- Llamar a `Project.EditStory` en un bucle, o llamar a `Touch` por historia.
- Aplicar las filas a medida que se revisan, confiando en que «no se guarda».
- Repetir la comparación de fechas en vez de usar `ProjectStory.StartsAfterDue`, o copiar la asignación de `Edit`.
- Quitar del agregado una regla porque ya la mira el validador: el validador no sabe qué historias son del proyecto.
- Copiar el armado del cronograma en el handler del `PUT`.
- Responder 404 por una historia ajena, o decir en el mensaje que es de otro proyecto.
- Guardar con `ExecuteUpdate` o SQL, que se saltan la versión y la auditoría.
- Avanzar día por día hasta agotar el estimado, o leer el calendario por historia.
- Repetir los festivos o la regla de lunes a viernes en Projects.
- Atrapar `ArgumentOutOfRangeException` en vez de topar la ventana.
- Usar «hoy» en `suggest`: rompe CA-2.
- Declarar un 412 falso en `suggest`, o exceptuar todos los `POST` en `ProjectsRoutesTests`.
- Evitar el snapshot validando a mano o excluyendo el validador.
- Calcular el esperado de una prueba con `ProjectScheduleSuggestion`, o correr integración para tener un GREEN.

## 8. Lo que queda al criterio del implementador

- Los nombres de los métodos privados y de los ayudantes de prueba.
- Cómo representa la clave de cada fila, mientras el responsable mande sobre la épica.
- Si los casos de orden de errores van en una teoría o en pruebas separadas, mientras no falte ninguno.
- El orden entre las lecturas del compositor, que hoy ya existe.
- El texto de los comentarios, del README y de la viñeta, mientras digan lo de §2.

Risk: medio-bajo. Sin migración. El `PUT` escribe muchas historias a la vez, y un error borraría o mezclaría fechas: lo fijan los pasos 1 y 3. `suggest` no
escribe. De lo existente cambian el armado del `GET`, la asignación de fechas de `Edit` y el recorrido del calendario, con sus pruebas.
