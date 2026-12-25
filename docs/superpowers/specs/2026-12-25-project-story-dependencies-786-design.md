# 786 - Proyectos: dependencias entre historias y corrimiento en cadena

- Tarjeta: <https://trello.com/c/c8Xrtrlf>. Rebanada 3 de 5.
- Rama: `feat/project-story-dependencies-786`, desde `develop` `3ec468903` (ya trae la 782 y la 784).
- Habilita: <https://trello.com/c/I9xi4FZp>.

En las rutas, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Pedido, literal de la tarjeta (el prototipo, la evidencia y los criterios van después de la cita):

> [backend] Proyectos: dependencias entre historias y corrimiento en cadena
>
> Qué y por qué. Si una historia se atrasa, las que dependen de ella también. Hoy nada lo dice. Necesidad: https://trello.com/c/aw4OxL2E.
> Rebanada 3 de 5.
>
> Contrato (propuesto; lo decidió el agente el 2026-12-25 con la autonomía que dio el owner):
>
> - Un solo tipo de dependencia: una historia empieza cuando otra termina.
> - `PUT /api/v1/tenants/{tenantId}/projects/{id}/stories/{storyId}/dependencies`, permiso `projects.manage`, `If-Match`. Cuerpo
>   `{ dependsOnStoryIds: [] }`, que reemplaza las anteriores; máximo 20. Responde el cronograma.
>   - 422 `projects.schedule.dependency_cycle` si se cierra un ciclo o depende de sí misma; 422 en `dependsOnStoryIds[i]` si no es del proyecto.
> - `POST /api/v1/tenants/{tenantId}/projects/{id}/schedule/preview`, permiso `projects.manage`. Mismo cuerpo que el `PUT …/schedule`. No escribe.
>   Responde `{ changes: [{ storyId, startDate, dueDate, moved }], conflicts: [{ storyId, dependsOnStoryId }], endsOn, previousEndsOn }`; `moved` es
>   `true` en las que se corren por la cadena.
> - `GET …/schedule` gana en cada historia `dependsOnStoryIds` y `dependencyConflict` (`true` si empieza antes de que termine alguna de la que
>   depende).
> - `PUT …/schedule` guarda exactamente lo que recibe. No corre nada por su cuenta.
>
> Reglas del corrimiento:
>
> - Sólo mueve hacia adelante y sólo si hay conflicto; una holgura no se recorta.
> - Conserva la duración en días hábiles y nunca empieza en un día no laborable.
> - No mueve historias hechas ni sin fechas: si estorban, van en `conflicts`.
>
> Términos: **Dependencia** (`StoryDependency`): una **Historia** que no empieza hasta que otra termina. nuevo
>
> Escenarios: ninguno. Fuera de esta rebanada: otros tipos de dependencia, ruta crítica y dependencias entre proyectos. Habilita:
> https://trello.com/c/I9xi4FZp. Decisiones pendientes del owner: ninguna.

Prototipo: https://claude.ai/artifact/F6wH4V3FKp1Z6hUMaohwwQ, mesa `2-cambiar-fechas`
Necesidad: https://trello.com/c/aw4OxL2E
Evidencia: ninguna

Criterios de aceptación (literales; el número es para citarlos):

- (CA-1) Borrar una historia borra sus dependencias.
- (CA-2) Un ciclo indirecto (A, B, C, A) se rechaza.
- (CA-3) Dos caminos a la misma historia dan la fecha más tardía.
- (CA-4) Una pestaña vieja que guarda sin conocer dependencias no las borra.

Atajos aprobados por el owner: ninguno.

Decisión del owner (2026-12-25): «La idea es Que no se corran las pruebas de Integracion ni completas se hace al final cuando no se tengan más
cards» y «No crear video todo esto es del mismo módulo». Las pruebas de integración se escriben y compilan; corren en
<https://trello.com/c/lAJvDrRN>.

## 2. Diseño

Términos: **Dependencia** (`StoryDependency`): una **Historia** que no empieza hasta que otra termina. nuevo. Ya están en `docs/glosario.md`:
**Historia** (`ProjectStory`) y **Cronograma** (`ProjectSchedule`). El glosario lo actualiza quien cierra la rama.

En este documento, la historia que depende es la **dependiente** y la otra, la **anterior**.

### 2.1 Lo verificado en el código

- `Project.RemoveStory` es el único camino que quita una historia, y lo llama sólo `DeleteProjectStoryHandler`. Con tiempo registrado o cronómetro
  responde 422 `projects.story.has_time`. No hay ruta que borre un proyecto ni una épica. Fuera de eso sólo borra `ProjectsTenantDataPurger`.
- `ProjectRepository.FindAsync` es la única consulta que carga historias con hijos (`Include` de `Criteria`, `AsSplitQuery`).
- `ProjectsUnitOfWork` traduce por nombre de restricción; EF puede mandar un `INSERT` antes del `UPDATE` que revisa `projects.version`.
- Ni el cuerpo del `PUT` de una historia ni el del `PUT …/schedule` conocen dependencias, y ningún `PUT` toca lo que no conoce.
- La API no usa `UnmappedMemberHandling.Disallow`: un `moved` de más en el cuerpo del `PUT …/schedule` se ignora.
- `ProjectScheduleSuggestion` tiene privada la lista de días hábiles, y pública la ventana de cinco años.
- El `endsOn` del `GET` sale de las historias **y** de los hitos de pago por fecha.

### 2.2 Una sola regla de choque

«Termina el día X» incluye todo el día X: la dependiente puede empezar desde el día siguiente. Es lo que ya hace `suggest` con las de un responsable.

- **Fin de la anterior:** `dueDate`; sin ella, `startDate` (no puede terminar antes de empezar). Hecha o sin fechas: no tiene fin pendiente.
- **Inicio de la dependiente:** `startDate`; sin ella, `dueDate` (no puede empezar después de terminar). Sin fechas: no tiene inicio.
- **Chocan** si los dos existen y `inicio <= fin`.

Vive en `ProjectScheduleShift.Clash` y la usan `dependencyConflict`, `conflicts` y el corrimiento. No necesita calendario: empezar un sábado después de un
viernes no choca.

| Anterior | Dependiente | ¿Choca? |
| --- | --- | --- |
| termina el 5 | empieza el 5 | Sí |
| termina el 5 | empieza el 6, sábado | No, y no se mueve |
| sólo inicio, el 5 | empieza el 4 o el 5 | Sí |
| termina el 5 | sólo fecha objetivo, el 5 | Sí |
| hecha, con fecha objetivo el 5 | empieza el 4 | No: ya terminó |
| termina el 5 | hecha, empezó el 4 | Sí, pero no se mueve |
| cualquiera de las dos sin fechas | | No se sabe: no choca y la cadena se corta ahí |

### 2.3 El dato

**Domain**

- `P.Domain/StoryDependency.cs`, nuevo: `StoryDependency` con `TenantId`, `StoryId` y `DependsOnStoryId`, e `internal static Create(...)`. Hijo de
  `ProjectStory`, como `AcceptanceCriterion`; su llave es el par, sin id propio.
- `ProjectStory`: `MaxDependencies = 20`, `RepeatedDependencyMessage`, `IReadOnlyList<StoryDependency> Dependencies`,
  `internal bool ReplaceDependencies(IReadOnlyCollection<Guid> dependsOnStoryIds, DateTimeOffset now)` (quita las que sobran, agrega las que faltan y
  deja quietas las demás; si cambió algo, `UpdatedAt`) e `internal void ForgetDependencyOn(Guid storyId)`.
- `Project.SetStoryDependencies(Guid storyId, IReadOnlyList<Guid> dependsOnStoryIds, Guid actorMemberId, DateTimeOffset now) : bool`, después de
  `RescheduleStories`:
  1. `EnsureNotPaused()` y `RequireStory`.
  2. Junta los errores sin tocar nada: `DependsOnStoryIds` si hay repetidos; `DependsOnStoryIds[i]` si no es del proyecto. Si hay alguno,
     `validation.failed`.
  3. Ciclo: recorre hacia adelante, con una cola y un conjunto de visitadas, todas las que dependen de `storyId`, directa o indirectamente, contándola a
     ella. Un id de la lista que esté ahí cierra el ciclo: `projects.schedule.dependency_cycle`, con cada índice culpable en `errors`.
  4. Si el conjunto cambió: fila de actividad `Edited`, `Touch(now)` una vez y `true`. El orden recibido no cuenta como cambio.
- `Project.RemoveStory`: además de quitar la historia, llama a `ForgetDependencyOn` en las demás (CA-1). Las que dependían de ella no dejan actividad.
- `ProjectsErrorCodes.ScheduleDependencyCycle = "projects.schedule.dependency_cycle"`, nuevo.

**Infrastructure**

- Tabla `projects.project_story_dependencies`: `story_id`, `depends_on_story_id`, `tenant_id`, las tres `uuid NOT NULL`. Llave primaria
  `PK_project_story_dependencies` (`story_id`, `depends_on_story_id`); índice `IX_project_story_dependencies_depends_on`; llaves foráneas a
  `project_stories.id`, las dos en `CASCADE`: `FK_project_story_dependencies_story` y `FK_project_story_dependencies_depends_on`. Los nombres son
  explícitos porque el que arma EF para la segunda pasa de los 63 caracteres de Postgres.
- `CASCADE` y no `NoAction`: durante el despliegue un pod viejo borra historias, o purga una empresa, sin conocer la tabla.
- `FindAsync` suma `Include(Stories).ThenInclude(Dependencies)`: una consulta más por proyecto cargado. Siempre, porque un agregado a medias aceptaría un
  ciclo sin fallar.
- `ProjectsUnitOfWork`: la llave primaria (dos guardados a la vez) y las dos foráneas (la otra historia se borró mientras tanto) son 412
  `concurrency.conflict`. Dos cambios que sólo juntos cierran un ciclo los separa `projects.version`.
- **Lectura con carrera:** `FindAsync` va partida en consultas (`AsSplitQuery`). Si entre la de historias y la de dependencias otra petición crea la
  historia X y guarda A→X, el agregado trae esa dependencia sin X. `StoryDependencyGraph.PreviousOf` (§2.5) la ignora, así que el `GET …/schedule` y
  `preview` responden en vez de fallar. La fila sigue en `ProjectStory.Dependencies`: guardar dependencias y borrar historias usan la colección real, y
  una escritura sobre esa lectura choca con `projects.version`.
- `ProjectsTenantDataPurger`: la tabla en `Tables` y su `DELETE` antes que las historias.
- **Migración `AddStoryDependencies`:** aditiva. Su `Up` sólo crea la tabla y el índice: sin SQL, sin tocar otras tablas ni datos. El `Down` borra la tabla.
  Se despliega sin corte y no hay nada que declarar fuera de la línea del README.

**Application:** `P.Application/ProjectStoryDependencies.cs`, nuevo.

- `SetStoryDependenciesRequest(IReadOnlyList<Guid?>? DependsOnStoryIds)`: anulable para que lo ausente sea 422 con campo y no 400.
- `SetStoryDependenciesValidator`: una regla en la lista, con `CascadeMode.Stop`: no nula («Envía la lista de dependencias, aunque esté vacía.»), hasta 20
  («Una historia puede depender de hasta 20 historias.») y sin repetidos («Hay historias repetidas en la lista.»; los nulos y vacíos no cuentan). Por
  elemento, sólo dentro del tope: presente y no `Guid.Empty` («Indica la historia.»).
- `SetStoryDependenciesCommand(Guid TenantId, Guid ProjectId, Guid StoryId, long ExpectedVersion, SetStoryDependenciesRequest Request) : ICommand<ProjectScheduleDto>`.
- `SetStoryDependenciesHandler`, en este orden: `ProjectsAuthorization.EnsureAsync` con `projects.manage` (403); validador; `ProjectsCaller.RequireAsync`
  (403); `ProjectStoryLoader.LoadForWriteAsync` (404 proyecto, 404 historia, 412, 422 `paused`); el agregado. Si cambió, una auditoría
  `projects.story.updated` sobre la historia con `["dependsOnStoryIds"]` y un `SaveChangesAsync`. Responde `ProjectScheduleComposer.ComposeAsync`.

**Api:** `MapPut("/{id:guid}/stories/{storyId:guid}/dependencies", SetStoryDependenciesAsync)`, `projects.manage`, `RequireVersion`. Declara 200, 403, 404,
412, 422 y 428. Sin `ETag`, como el `PUT …/schedule`: la versión va en el cuerpo.

| `PUT …/dependencies` con | Resultado |
| --- | --- |
| Lista nueva | 200 con el cronograma, `version` más 1. No mueve ninguna fecha, aunque quede un choque |
| `[]` | Las quita todas |
| Las mismas, también en otro orden | 200, misma `version`, sin actividad, auditoría ni guardado |
| Lista ausente o `null` | 422 en `dependsOnStoryIds`: no se toma por vacía |
| Más de 20, o repetidos | 422 en `dependsOnStoryIds` |
| Un elemento `null`, vacío, o de otro proyecto o empresa | 422 `validation.failed` en `dependsOnStoryIds[i]`; el mensaje no dice si existe en otro lado |
| La misma historia, o un ciclo directo o indirecto | 422 `projects.schedule.dependency_cycle`, con `errors["dependsOnStoryIds[i]"]` |
| Un id ajeno y otro que cierra un ciclo | Sólo `validation.failed`: el ciclo se busca después |
| Depender de una hecha o sin fechas | Se guarda |
| La historia de la ruta no es del proyecto | 404 `projects.story.not_found` |
| Texto que no es Guid | 400 del binding |
| Ruta de otra empresa | 403 `authorization.denied`, nunca 404 |

### 2.4 El `GET` y el `PUT` del cronograma

`ProjectScheduleStoryDto` gana al final `IReadOnlyList<Guid> DependsOnStoryIds`, por número de historia y vacía si no hay, y `bool DependencyConflict`. Los arma
`ProjectScheduleComposer`, así que salen igual en el `GET` y en los dos `PUT`. El motivo de `dependencyConflict` va en el DTO: la regla cuenta historias hechas y
fechas sueltas, y la pantalla no debe repetirla. El `PUT …/schedule` no cambia: guarda lo que recibe y no toca dependencias (CA-4).

### 2.5 El corrimiento

**Domain:** `P.Domain/ProjectScheduleShift.cs`, nuevo, puro, sin reloj ni puertos.

- `internal sealed class StoryDependencyGraph` (`P.Domain/StoryDependencyGraph.cs`): las dependencias de las historias cargadas en los dos sentidos.
  `PreviousOf(story)` (ignora las que nombran una historia que no vino, §2.3), `DependentsOf(storyId)` y `WithDependents(roots)`, el cierre transitivo
  que usan el ciclo del agregado y el orden del corrimiento. Hacia Application sale como `Project.DependsOnByStory()`, que usa el compositor.

- `public sealed record StoryDependencyConflict(Guid StoryId, Guid DependsOnStoryId);`
- `public sealed record ShiftedStory(Guid StoryId, DateOnly? StartDate, DateOnly? DueDate, bool Moved);`
- `public sealed record ProjectScheduleShiftResult(IReadOnlyList<ShiftedStory> Changes, IReadOnlyList<StoryDependencyConflict> Conflicts, DateOnly? StoriesEndOn);`
- `Clash(StoryScheduleChange dependent, StoryScheduleChange previous, bool previousDone) : bool`: la regla de §2.2.
- `ConflictsOf(Project project) : IReadOnlyList<StoryDependencyConflict>`: con las fechas guardadas, para el compositor.
- `CalendarWindow(Project project, IReadOnlyList<StoryScheduleChange> changes) : ProjectScheduleRange?`: `null` si ninguna fila del cuerpo choca con una
  dependiente que se pueda mover; entonces nada se corre y no se lee el calendario. Si las hay, del fin más tardío de esas filas, cinco años
  (`ProjectSchedule.HorizonYears`) atrás y cinco adelante, topado en los extremos de `DateOnly`.
- `Shift(Project project, IReadOnlyList<StoryScheduleChange> changes, IReadOnlyCollection<DateOnly> nonWorkingDays) : ProjectScheduleShiftResult`:
  1. Parte de las fechas guardadas y les pone encima las del cuerpo. Las filas del cuerpo son **fijas**: lo que la persona escribió no se corrige.
  2. Recorre las alcanzables desde el cuerpo en orden topológico, con cola y sin recursión: cada una se decide una vez, cuando todas sus anteriores
     alcanzables ya tienen fecha final.
  3. Una se corre si no es fija, no está hecha, tiene alguna fecha y choca con al menos una anterior **tocada** (del cuerpo o ya corrida).
  4. Su inicio nuevo es el primer día hábil después del fin más tardío entre **todas** sus anteriores (CA-3).
  5. Conserva los días hábiles de `[startDate, dueDate]`, mínimo uno. El fin es el último de esa cuenta, y nunca antes del que ya tenía.
  6. Con una sola fecha mueve esa al inicio nuevo; la otra sigue en `null`.
  7. Si un inicio, un fin o la cuenta de días se sale de la ventana: `validation.failed` en `Changes`.
  8. Un ciclo guardado, imposible por la aplicación, es `InvalidOperationException`: ni se cuelga ni responde algo inventado.
- La lista de días hábiles pasa de privada en `ProjectScheduleSuggestion` a `ProjectSchedule.WorkingDaysOf(ProjectScheduleRange, IReadOnlySet<DateOnly>)`,
  que las dos usan. Se busca por posición con búsqueda binaria, no día por día.
- `Project.EnsureScheduleChanges(IReadOnlyList<StoryScheduleChange> changes)`: el paso de revisión que hoy está dentro de `RescheduleStories` (repetidas, ajenas,
  inicio posterior al fin), extraído y público, como `EnsureStoryAcceptsServiceType`. `RescheduleStories` lo llama igual que antes.

**Application:** `P.Application/ProjectSchedulePreview.cs`, nuevo.

- `ProjectSchedulePreviewDto(IReadOnlyList<ProjectSchedulePreviewChangeDto> Changes, IReadOnlyList<ProjectScheduleConflictDto> Conflicts, DateOnly? EndsOn, DateOnly? PreviousEndsOn)`,
  `ProjectSchedulePreviewChangeDto(Guid StoryId, DateOnly? StartDate, DateOnly? DueDate, bool Moved)` y
  `ProjectScheduleConflictDto(Guid StoryId, Guid DependsOnStoryId)`.
- `PreviewProjectScheduleQuery(Guid TenantId, Guid ProjectId, SaveProjectScheduleRequest Request) : IQuery<ProjectSchedulePreviewDto>`. Reutiliza el cuerpo y
  `SaveProjectScheduleValidator`: la misma forma y los mismos errores que el `PUT`, sin validador nuevo.
- `PreviewProjectScheduleHandler`, sin unidad de trabajo ni auditoría: permiso `projects.manage`; validador; `FindAsync` (404); `EnsureScheduleChanges`; ventana; una
  lectura de `IProjectsWorkCalendar` si hay ventana; `Shift`; hitos.
- `ProjectScheduleComposer.ListDateMilestonesAsync(Guid tenantId, Project project, CancellationToken cancellationToken)`: los hitos por fecha, extraído de `ComposeAsync`,
  que también lo usa. `endsOn` y `previousEndsOn` salen de `ProjectScheduleComposer.RangeOf` (las historias, con las fechas nuevas y con las guardadas,
  más esos hitos), el mismo cálculo del `GET`.

**Api:** `MapPost("/{id:guid}/schedule/preview", PreviewScheduleAsync)`, `projects.manage`, `QueryAsync`. Declara 200, 403, 404 y 422; `ProjectsRoutesTests` la exceptúa
del 412 por nombre, como a `suggest`.

| Caso | Resultado |
| --- | --- |
| `changes` de la respuesta | Primero las filas del cuerpo, en su orden, con `moved: false`, aunque no cambien nada; después las corridas, por número, con `moved: true` |
| Una fila del cuerpo que además se correría | Queda como vino, `moved: false`, y el choque sale en `conflicts` |
| Una fila igual a lo guardado | Cuenta como tocada: sirve para resolver un choque que ya existía |
| Una fila que borra las dos fechas | No empuja a nadie |
| Cambio que adelanta, o que cabe en la holgura | No corre nada y no lee el calendario |
| Dependiente hecha que choca | No se mueve, sale en `conflicts` y no empuja a las suyas |
| Dependiente sin fechas | No se mueve, no sale en `conflicts` y corta la cadena |
| `conflicts` | Los choques que quedan con las fechas nuevas y tocan al menos una historia de `changes`, por número de la dependiente y luego de la anterior |
| Choque previo entre dos historias que no se tocan | Ni se corre ni sale: el `GET` ya lo marca |
| Inicio guardado en día no laborable, duración de 0 días hábiles | Dura uno; si no choca, no se toca |
| Sin fechas ni hitos | `endsOn` o `previousEndsOn` en `null` |
| Un corrimiento a más de cinco años | 422 `validation.failed` en `changes` |
| Proyecto pausado | Responde igual: no escribe. El `PUT` sí lo rechaza |

El mensaje de lo que no cabe nombra por su clave la historia que se iba a correr y su anterior no hecha con el fin más tardío (si empatan, la de menor
número), porque la fecha culpable puede estar guardada en cualquiera de las dos: «HU-2 no se puede correr después de HU-1: no cabe en los cinco años
anteriores y siguientes a las fechas que cambiaste. Revisa las fechas de las dos historias.»

### 2.6 Desviaciones y precisiones del contrato

Se agregan dos cosas que la tarjeta no enumera: el 422 en `changes` de lo que no cabe, y el mapa `errors` en `dependency_cycle`, que el formulario necesita para marcar
la fila. Precisiones para el cierre y la tarjeta del frontend:

- «Sin fechas: si estorban, van en `conflicts`»: sin fechas no hay con qué comparar, así que nunca salen. Las que salen por no poder moverse son las hechas.
- La pantalla manda a `preview` sólo lo que cambió la persona. Si reenvía las que se corrieron en una vista anterior, quedan fijas y no vuelven a correrse.
- `changes` se manda tal cual al `PUT …/schedule`. Si pasa de 500, en tandas, cada una con la `version` que devolvió la anterior.
- Entre `preview` y el `PUT` el tablero puede cambiar: lo atrapa el `If-Match`.
- `EditSchedule` sigue siendo la única acción y habilita también estas dos rutas.

`tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` gana exactamente dos líneas, entre `SetProjectRoleCostValidator` y
`SetTimeEntriesBillableValidator`:

```text
Modules.Projects.Application.SetStoryDependenciesValidator | . | dependsOnStoryIds
Modules.Projects.Application.SetStoryDependenciesValidator | . | dependsOnStoryIds[]
```

Son inevitables: todo validador nuevo sale ahí. Ninguna regla se afloja, pero `test-feature.ps1 -DryRun` avisará «Requiere autorización del owner», y en las tarjetas de
Proyectos ese aviso frena el merge. Lo resuelve quien cierra la rama.

### 2.7 Cruce con otras ramas

`feat/project-quotation-followup-796` no toca `src/Modules/Projects` ni su `DbContext`; en el README escribe en Cotizaciones. Con `feat/project-update-800`:

| Archivo | La 800 escribe | Esta tarjeta escribe |
| --- | --- | --- |
| `P.Domain/Project.cs` | `ProjectEditField` arriba y `Update` antes de `Pause` | Junto a `RescheduleStories`, y el cuerpo de `RemoveStory` |
| `P.Application/ProjectStories.cs`, `ProjectBoardDtos.cs` y `ProjectsAuditActions.cs` | Acciones, cuerpo y `ProjectUpdated` | Nada: reutiliza `StoryUpdated` |
| `P.Api/ProjectsEndpoints.cs` | Antes de `pause` | Después de `suggest`, ruta y método |
| `ProjectsRegistration.cs` | Antes de pausar | Después de `SuggestProjectScheduleHandler` |
| `ValidationErrorKeys.snapshot.txt` | Junto a `UpdateProjectStoryValidator` | El lugar de §2.6 |
| `T.UnitTests/ProjectsRoutesTests.cs` | Una prueba al final | El filtro, y las pruebas antes de `TheSuggestRouteDeclaresItsPolicyAndItsAnswers` |
| `README.md` y `projects.md` | Sección de pausar y viñeta de arriba | Tabla del cronograma y viñeta después de la de la 784 |

La 800 no trae migración. Si `develop` recibe otra de Projects antes del merge, `AddStoryDependencies` se vuelve a generar encima, no se edita el snapshot a mano.

### 2.8 Decisiones tomadas

Decisión tomada: terminar el día X ocupa ese día y la siguiente empieza después, así que `inicio <= fin` es conflicto; alternativa: dejar empezar el mismo día; se deshace con: cambiar `<=` por `<` en `ProjectScheduleShift.Clash` y buscar el primer día hábil desde X.

Decisión tomada: una historia hecha ya terminó, así que no choca con las que dependen de ella ni las corre; alternativa: usar su fecha objetivo, que marcaría un choque falso cuando se terminó antes; se deshace con: quitar `previousDone` de `Clash`.

Decisión tomada: con una sola fecha, esa vale como inicio y como fin; alternativa: tratarla como sin fechas y no avisar un choque seguro; se deshace con: exigir `startDate` y `dueDate` en `Clash`.

Decisión tomada: una historia sin fechas corta la cadena y no sale en `conflicts`; alternativa: pasar el corrimiento a través de ella, inventándole una duración; se deshace con: cambiar el recorrido de `Shift`.

Decisión tomada: las filas del cuerpo de `preview` no se corren, y su choque sale en `conflicts`; alternativa: correrlas también, y la vista previa cambiaría lo que la persona acaba de escribir; se deshace con: quitar la condición de fija en `Shift`.

Decisión tomada: `preview` sólo corre lo que choca con una historia tocada y sólo informa choques de historias tocadas; alternativa: arreglar todo el proyecto en cada cambio; se deshace con: marcar todas como tocadas al empezar `Shift`.

Decisión tomada: un corrimiento que no cabe en cinco años a cada lado da 422 en `changes`; alternativa: dejar esas historias quietas en `conflicts`, y un año mal escrito parecería un choque normal; se deshace con: cambiar el paso 7 de `Shift` y su fila del README.

Decisión tomada: `endsOn` y `previousEndsOn` cuentan los hitos por fecha, como el `endsOn` del `GET`; alternativa: sólo las historias, y la pantalla mostraría dos finales distintos; se deshace con: no sumar los hitos en el handler.

Decisión tomada: `preview` responde también con el proyecto pausado, como `suggest`; alternativa: 422 `projects.project.paused`; se deshace con: llamar a `EnsureNotPaused` en el handler.

Decisión tomada: `dependsOnStoryIds` ausente o `null` es 422; alternativa: tomarla por vacía, y un cuerpo mal armado borraría todas; se deshace con: quitar `NotNull` del validador.

Decisión tomada: cambiar dependencias deja actividad `Edited` y auditoría `projects.story.updated` con `dependsOnStoryIds`; alternativa: una acción de auditoría nueva; se deshace con: cambiar la constante en `SetStoryDependenciesHandler`.

Decisión tomada: `dependency_cycle` lleva `errors` en cada `dependsOnStoryIds[i]` culpable; alternativa: el código solo, que no dice cuál quitar; se deshace con: no pasar el mapa.

### 2.9 Descartadas

- **El camino corto:** una columna `uuid[]` en `project_stories`. No tiene llave foránea: borrar una historia, o que lo haga un pod viejo, dejaría ids colgando.
- Correr las fechas dentro del `PUT …/schedule`: el contrato dice que guarda lo que recibe.
- Buscar el ciclo en la base con un CTE recursivo: el agregado ya está en memoria y la versión cubre la carrera.
- Un `dependencyConflict` guardado: se desactualiza con cada cambio de fecha o de columna.
- Preguntar al calendario por historia, o sumar al puerto un «siguiente día hábil»: una consulta por paso.
- Un valor nuevo en `StoryEditField`: ese enum es lo que devuelve `EditStory`, y esto no pasa por ahí.
- Un `CHECK` de «no depende de sí misma»: cubre sólo el ciclo más corto; la regla completa vive en el agregado.

## 3. Código a imitar

| Pieza | Archivo que ya lo hace |
| --- | --- |
| `StoryDependency` | `P.Domain/AcceptanceCriterion.cs` |
| Tabla con llave compuesta e hija de un padre | `P.Infrastructure/Persistence/ProjectsDbContext.cs`, `ProjectTeamMember`; el campo privado, `ConfigureStory` con `Criteria` |
| Migración y su prueba | `P.Infrastructure/Persistence/Migrations/20261225071046_AddProjectHoursNotices.cs`; `T.IntegrationTests/ProjectsMigrationTests.cs`, `TheHoursNoticesUpOnlyCreatesItsTable` |
| Traducción de la carrera | `P.Infrastructure/Persistence/ProjectsUnitOfWork.cs`, `StoryActivityStoryForeignKey` y `ChargeLinePrimaryKey` |
| `Project.SetStoryDependencies` | `P.Domain/Project.cs`, `RescheduleStories` |
| `SetStoryDependenciesValidator` | `P.Application/ProjectScheduleChanges.cs`, `SaveProjectScheduleValidator` |
| `SetStoryDependenciesHandler` | `P.Application/ProjectStories.cs`, `MoveProjectStoryHandler` (un `ChangedFields` fijo) |
| `ProjectScheduleShift` | `P.Domain/ProjectScheduleSuggestion.cs` |
| `PreviewProjectScheduleHandler` | `P.Application/ProjectScheduleSuggestions.cs`, `SuggestProjectScheduleHandler` |
| Las rutas | `P.Api/ProjectsEndpoints.cs`, `SaveScheduleAsync` y `SuggestScheduleAsync` |
| Pruebas del dominio | `T.UnitTests/ProjectRescheduleTests.cs` y `ProjectScheduleSuggestionTests.cs` |
| Pruebas de los handlers | `T.UnitTests/SaveProjectScheduleHandlerTests.cs` y `SuggestProjectScheduleHandlerTests.cs` |
| Pruebas HTTP y de persistencia | `T.IntegrationTests/ProjectScheduleChangesApiTests.cs` y `ProjectPersistenceTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Reglas duras»: TDD con RED y GREEN literales; no inventar; el `Up` nunca borra datos.
- `CLAUDE.md`, «Convenciones del backend»: backend for frontend con el motivo en el DTO; 403 y nunca 404 entre empresas; errores de base traducidos en Infrastructure por
  nombre de restricción, `23503` o `23001`; auditoría en la misma transacción.
- `CLAUDE.md`, «Gotchas generales»: los `.cs` se editan con la herramienta de edición; rutas absolutas del worktree.
- `CLAUDE.md`, «Verificación», excepción de las tarjetas de Proyectos: sin integración. «Ejecución de planes: por bloques».
- `.claude/rules/projects.md`: `StartsAfterDue` es la única regla del par; el lote pasa por `RescheduleStories`; los días no laborables salen de `IProjectsWorkCalendar`; el
  cronograma no muestra dinero; cambiar fechas o dependencias no toca minutos, así que se guarda con `SaveChangesAsync` y no con `ProjectHoursWriter`.
- `.claude/rules/build-y-despliegue.md`: expand/contract; la migración se genera con el factory de diseño, sin `--startup-project`.
- `.claude/rules/pruebas-y-entorno-local.md`: lo nuevo va en unitarias; el host con Postgres, sólo para el HTTP y la base.
- `.claude/rules/sql-entre-modulos.md`: no aplica; nadie fuera de Projects lee la tabla.
- `docs/glosario.md`: **Historia**, **Cronograma** y, nuevo, **Dependencia**.

## 5. Archivos

**Crear en `src`**

- `P.Domain/StoryDependency.cs`: la dependencia.
- `P.Domain/ProjectScheduleShift.cs`: la regla de choque, la ventana y el corrimiento.
- `P.Domain/StoryDependencyGraph.cs`: la lectura de las dependencias y su cierre transitivo.
- `P.Application/ProjectStoryDependencies.cs`: cuerpo, validador, comando y handler del `PUT`.
- `P.Application/ProjectSchedulePreview.cs`: DTO, consulta y handler de `preview`.
- `P.Infrastructure/Persistence/Migrations/<fecha>_AddStoryDependencies.cs` y su `.Designer.cs`: generados.

**Modificar en `src`**

- `P.Domain/ProjectStory.cs`: la colección, su tope y sus dos métodos internos.
- `P.Domain/Project.cs`: `SetStoryDependencies`, `EnsureScheduleChanges` y `RemoveStory`.
- `P.Domain/ProjectsErrorCodes.cs`: `ScheduleDependencyCycle`.
- `P.Domain/ProjectSchedule.cs` y `ProjectScheduleSuggestion.cs`: `WorkingDaysOf` compartido.
- `P.Application/ProjectSchedule.cs`: los dos campos del DTO y `ListDateMilestonesAsync`.
- `P.Infrastructure/Persistence/ProjectsDbContext.cs`: `ConfigureStoryDependency` y los nombres de las restricciones.
- `P.Infrastructure/Persistence/Migrations/ProjectsDbContextModelSnapshot.cs`: generado.
- `P.Infrastructure/Persistence/ProjectsRepositories.cs`: el `Include`.
- `P.Infrastructure/Persistence/ProjectsUnitOfWork.cs`: las tres restricciones a 412.
- `P.Infrastructure/Persistence/ProjectsTenantDataPurger.cs`: la tabla.
- `P.Api/ProjectsEndpoints.cs`: las dos rutas.
- `src/Bootstrapper/Registration/ProjectsRegistration.cs`: los dos handlers.

**Crear en pruebas**

- `T.UnitTests/ProjectStoryDependenciesTests.cs`: el agregado.
- `T.UnitTests/SetStoryDependenciesValidatorTests.cs` y `SetStoryDependenciesHandlerTests.cs`: el `PUT`.
- `T.UnitTests/ProjectScheduleShiftTests.cs`: la regla y el corrimiento.
- `T.UnitTests/PreviewProjectScheduleHandlerTests.cs`: `preview`.
- `T.IntegrationTests/ProjectStoryDependenciesApiTests.cs`: las dos rutas y el `GET` por HTTP. Se escribe y compila; no se corre acá.

**Modificar en pruebas**

- `T.UnitTests/ProjectScheduleHandlerTests.cs`: los dos campos nuevos del `GET`.
- `T.UnitTests/ProjectsRoutesTests.cs`: la excepción de `preview` y las respuestas de las dos rutas.
- `T.IntegrationTests/ProjectsMigrationTests.cs`: el `Up`.
- `T.IntegrationTests/ProjectPersistenceTests.cs`: guardar, borrar y las carreras.
- `T.IntegrationTests/ProjectsTenantDataPurgerTests.cs`: una dependencia sembrada y la tabla en la lista esperada.
- `T.IntegrationTests/ProjectScheduleApiTests.cs`: los nombres de propiedad de una historia.
- `T.IntegrationTests/ProjectsAccessApiTests.cs`: las dos rutas en otra empresa y con el módulo apagado.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: las dos líneas de §2.6.

**Documentos**

- `README.md`: las dos rutas y los dos campos en la tabla del cronograma, sus errores y la línea de la migración.
- `.claude/rules/projects.md`: una viñeta después de la de la 784.

`docs/estado.md` y `docs/glosario.md` no se tocan en la rama.

## 6. Pasos

Cada paso deja su commit, con RED y GREEN literales. Si el fallo esperado es de compilación, el RED es la salida del build. Filtro:
`dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>"`. Los esperados son literales, nunca calculados con el código que se prueba.

### Bloque A: guardar y leer dependencias

1. **El agregado (CA-1, CA-2, CA-4).** `ProjectStoryDependenciesTests`, sobre un proyecto cotizado de cuatro historias con la actividad vaciada:
   - `SettingDependenciesReplacesThePreviousOnes`: HU-3 con [HU-1, HU-2] y después con [HU-2, HU-4] → quedan HU-2 y HU-4; cada guardado devuelve `true`, sube la versión en 1 y
     deja una fila `Edited` con el actor. Con `[]` queda vacía.
   - `TheSameSetIsNotAChange`: [HU-2, HU-1] después de [HU-1, HU-2] → `false`, misma versión y sin actividad.
   - `ACycleIsRejected`, teoría: HU-1 con [HU-1]; HU-1 depende de HU-2 y HU-2 pide [HU-1]; HU-1 de HU-2, HU-2 de HU-3 y HU-3 pide [HU-4, HU-1] →
     `projects.schedule.dependency_cycle` con la única clave `DependsOnStoryIds[0]`, `[0]` y `[1]`; nada cambia (CA-2).
   - `TwoPathsAreNotACycle`: HU-2 y HU-3 dependen de HU-1, y HU-4 de [HU-2, HU-3] → se guarda.
   - `ReplacingFreesTheOldPath`: HU-1 depende de HU-2; HU-1 pasa a `[]`; HU-2 con [HU-1] se guarda.
   - `ForeignAndRepeatedStoriesAreMarked`: [HU-1, desconocida] → `validation.failed` con `DependsOnStoryIds[1]`; [HU-1, HU-1] → `DependsOnStoryIds`; una ajena junto a sí misma →
     sólo `validation.failed`.
   - `APausedProjectRejectsThem`: `projects.project.paused`, también sin cambios.
   - `RemovingAStoryRemovesItsDependenciesBothWays`, en un proyecto en blanco: HU-2 depende de HU-1 y HU-3 de HU-2; se borra HU-2 → HU-3 queda sin dependencias, la versión sube en
     1 y HU-3 no deja actividad (CA-1).
   - `OtherWritesKeepTheDependencies`: HU-2 depende de HU-1; `EditStory`, `RescheduleStories` y `MoveStory` sobre HU-2 → sigue dependiendo de HU-1 (CA-4).

   Cambio: `StoryDependency`, `ProjectStory`, `Project` y el código de error.

2. **La tabla (CA-1).** Se escriben y compilan; corren en <https://trello.com/c/lAJvDrRN>.
   - `ProjectsMigrationTests.TheStoryDependenciesUpOnlyCreatesItsTable`: el `Up` es un `CreateTableOperation` de `projects.project_story_dependencies` y un `CreateIndexOperation`; la
     llave son `story_id` y `depends_on_story_id`; las dos foráneas, en `Cascade`.
   - `ProjectPersistenceTests.DependenciesRoundTripAndLeaveWithTheirStory`: guarda, relee en otro ámbito y borra la del medio → 0 filas con ese id en cualquiera de las dos columnas.
   - `ProjectPersistenceTests.AnOldPodDeletingAStoryTakesItsDependencies`: `DELETE` por SQL de la actividad de una historia y de la historia → sus dependencias se van, en los dos sentidos.
   - `ProjectPersistenceTests.ConcurrentDependencyChangesAre412`: dos ámbitos guardan la misma dependencia; y uno depende de la historia que el otro acaba de borrar → `RequestConcurrencyException`
     `concurrency.conflict`.
   - `ProjectsTenantDataPurgerTests`: una dependencia sembrada y `projects.project_story_dependencies` en la lista.

   El RED es la compilación: `AddStoryDependencies` no existe. Cambio: el mapeo, la migración, el `Include`, la unidad de trabajo y el purgador, en un solo commit con el paso 1 si el modelo
   queda desfasado:

   ```powershell
   dotnet ef migrations add AddStoryDependencies --project src/Modules/Projects/Modules.Projects.Infrastructure --context ProjectsDbContext -o Persistence/Migrations
   ```

3. **La regla y el `GET`.**
   - `ProjectScheduleShiftTests.TheClashRuleCoversEveryCase`, teoría con las siete filas de §2.2 en marzo de 2027.
   - `ProjectScheduleHandlerTests.TheStoriesShowTheirDependenciesAndConflicts`: HU-1 del 1 al 5, HU-2 del 5 al 8 que depende de HU-1, HU-3 del 9 al 10 que depende de [HU-2, HU-1] → listas
     `[]`, `[HU-1]` y `[HU-1, HU-2]`, y conflictos `false`, `true` y `false`. Con HU-1 hecha, `false` en las tres.

   Cambio: `Clash`, `ConflictsOf` y los dos campos en el compositor.

4. **El `PUT` de dependencias (CA-2).**
   - `SetStoryDependenciesValidatorTests`: `null`, 21 ids y dos iguales → sólo `DependsOnStoryIds`; `[]` y 20 distintos pasan; `[null]` y `[Guid.Empty]` → `DependsOnStoryIds[0]`; 21 nulos → sólo
     `DependsOnStoryIds`. `ValidationErrorKeyTests.EveryValidatorRuleKeepsItsHttpKey` sale roja y nombra las dos líneas de §2.6, que se agregan a mano en este commit.
   - `SetStoryDependenciesHandlerTests`:
     - `SavingReturnsTheScheduleAndAuditsTheStory`: `Version` más 1, `DependsOnStoryIds` en la respuesta, fechas iguales, un guardado y una entrada `projects.story.updated` de esa historia con
       `["dependsOnStoryIds"]`.
     - `TheSameListNeitherAuditsNorSaves`.
     - `TheErrorsComeInTheOrderOfTheContract`: sin `projects.manage`, con sólo `projects.work` y otra empresa → 403 `authorization.denied`; lista `null` en un proyecto que no existe →
       `ValidationException`; sin membresía → 403; proyecto e historia que no existen → `projects.project.not_found` y `projects.story.not_found`; versión vieja y pausado → 412; pausado con un
       ciclo → `projects.project.paused`; ciclo → `projects.schedule.dependency_cycle`. En todos, 0 guardados y sin auditoría.
   - `ProjectsRoutesTests.TheDependenciesRouteDeclaresItsPolicyAndItsAnswers`: `PUT`, `projects.manage` y 200, 403, 404, 412, 422 y 428.

   Cambio: `ProjectStoryDependencies.cs`, su registro y la ruta. `CompositionRootTests` sale roja hasta registrar el handler.

### Bloque B: el corrimiento

5. **Tres extracciones,** en un commit `refactor:` y sin pruebas nuevas: `ProjectSchedule.WorkingDaysOf`, `Project.EnsureScheduleChanges` y `ListDateMilestonesAsync`. `ProjectScheduleSuggestionTests`,
   `ProjectRescheduleTests` y `ProjectScheduleHandlerTests` quedan en verde antes y después, sin tocarlas.

6. **El corrimiento (CA-3).** `ProjectScheduleShiftTests`, en marzo de 2027 (el 1 es lunes). Los no laborables son literales: 6, 7, 13, 14, 20, 21, 22, 27 y 28.
   - `TheChainMovesForwardAndKeepsItsWorkingDays`: HU-1 1 a 3, HU-2 4 a 5 depende de HU-1, HU-3 8 a 9 depende de HU-2. HU-1 pasa a 1 a 5 → `changes` HU-1 1 a 5 `false`, HU-2 8 a 9 `true`, HU-3
     10 a 11 `true`; sin conflictos; `StoriesEndOn` 11.
   - `SlackIsNotTrimmed`: lo mismo con HU-3 del 15 al 16 → HU-3 no sale. Y HU-1 pasando a 1 a 2 → sólo HU-1.
   - `TwoPathsGiveTheLatestDate`: HU-1 1 a 3; HU-2 4 a 5 y HU-3 4 a 9 dependen de HU-1; HU-4 10 a 11 depende de las dos. HU-1 pasa a 1 a 5 → HU-2 8 a 9, HU-3 8 a 11, HU-4 12 a 15. El mismo resultado con
     las dependencias de HU-4 guardadas al revés (CA-3).
   - `HolidaysAreSkipped`: HU-2 18 a 19 depende de HU-1, que pasa a terminar el 19 → HU-2 23 a 24.
   - `ARangeWithoutWorkingDaysLastsOne`: HU-2 6 a 7 y HU-1 termina el 6 → HU-2 8 a 8. Con HU-2 6 a 14 → 8 a 14: el fin no retrocede.
   - `ASingleDateMovesAlone`: HU-1 termina el 5; HU-2 sólo inicio 4 → inicio 8 y fin `null`; HU-2 sólo fecha objetivo 4 → fin 8 e inicio `null`.
   - `DoneAndUndatedStoriesDoNotMove`: HU-1 termina el 5. HU-2 hecha, 4 a 5 → no sale en `changes`, el conflicto es (HU-2, HU-1), y HU-3 4 a 5, que depende de HU-2, no se mueve ni choca. HU-2 sin fechas → nada se mueve y no
     hay conflictos. HU-1 hecha → no corre a HU-2.
   - `TheRowsOfTheBodyStayAsSent`: el cuerpo trae HU-1 1 a 5 y HU-2 4 a 5 → las dos `false`, conflicto (HU-2, HU-1). Con el cuerpo en orden HU-2, HU-1, `changes` conserva ese orden.
   - `AnUnrelatedConflictIsLeftAlone`: HU-4 choca con HU-3 desde antes y se cambia HU-1 → ni en `changes` ni en `conflicts`. Con la fila de HU-3 igual a lo guardado, HU-4 sí se corre.
   - `ClearingTheDatesPushesNobody`.
   - `TheWindowIsNullWithoutAClash`, y con HU-1 terminando el 2027-03-05 es de 2022-03-05 a 2032-03-05.
   - `AShiftThatDoesNotFitIsRejected`: HU-1 termina el 2099-12-31 y HU-2 empieza el 2027-03-04 → `validation.failed` con la única clave `Changes`. Con 9999-12-31, lo mismo y sin
     `ArgumentOutOfRangeException`.

   Cambio: `CalendarWindow` y `Shift`.

7. **`preview`.** `PreviewProjectScheduleHandlerTests`:
   - `ThePreviewShowsTheChainAndBothEnds`: la cadena del paso 6 → las tres filas, `EndsOn` 2027-03-11 y `PreviousEndsOn` 2027-03-09; con un hito por fecha el 2027-03-31, los dos son 2027-03-31.
   - `ThePreviewWritesNothing`: el proyecto conserva versión, fechas y actividad.
   - `TheCalendarIsReadOnceAndOnlyIfSomethingMoves`: con 1 y con 40 dependientes, una llamada; con holgura, ninguna.
   - `ThePreviewCanBeSavedAsIs`: sus `changes` pasados al `PUT …/schedule` dejan esas fechas, sin conflictos.
   - `APausedProjectStillGetsAPreview`, y `WithoutAnyDateBothEndsAreNull`.
   - `TheErrorsComeInOrder`: sin `projects.manage` y otra empresa → 403; `changes` vacío en un proyecto que no existe → `ValidationException`; proyecto que no existe → 404; una historia ajena →
     `Changes[0].StoryId`.
   - `ProjectsRoutesTests`: `EveryWriteRouteDeclaresThe412OfAWriteRace` exceptúa por nombre `suggest` y `preview`, y `ThePreviewRouteDeclaresItsPolicyAndItsAnswers` afirma `POST`, `projects.manage` y 200, 403, 404
     y 422.

   Cambio: `ProjectSchedulePreview.cs`, su registro y la ruta.

8. **El contrato por HTTP.** `ProjectStoryDependenciesApiTests`, sobre `OpenedBoard` y `CreateManagerMemberClient` (Lina), país `CO`. Acá la evidencia es que compila; corre en
   <https://trello.com/c/lAJvDrRN>.
   - `DependenciesAreSavedShownAndAudited`: `If-Match` `"1"`, HU-2 con [HU-1] → 200, `version` 2 y `dependsOnStoryIds`; el `GET` responde lo mismo; una entrada `projects.story.updated` de HU-2.
   - `AnOldTabDoesNotClearThem`: después, el `PUT …/schedule` y el `PUT` de HU-2 con los cuerpos de siempre → HU-2 sigue dependiendo de HU-1 (CA-4).
   - `AnIndirectCycleIs422`: HU-1 de HU-2, HU-2 de HU-3 y HU-3 pide [HU-1] → 422 `projects.schedule.dependency_cycle` con la única clave `dependsOnStoryIds[0]`; una desconocida → `validation.failed` en
     `dependsOnStoryIds[0]`; cuerpo `{}` → `dependsOnStoryIds` (CA-2).
   - `DeletingAStoryClearsItsDependencies`: una historia agregada de la que depende HU-1 → se borra y el `GET` trae `[]` en HU-1 (CA-1).
   - `ThePreviewSkipsTheHolidayAndWritesNothing`: HU-1 2026-12-21 a 22, HU-2 23 a 24 que depende de HU-1; HU-1 pasa a terminar el 24 → HU-2 28 a 29, `moved` `true`; `previousEndsOn` es el `endsOn` del `GET`; el
     `GET` sigue igual. Los nombres de propiedad son exactamente los del contrato.
   - `TheVersionAndThePauseAreChecked`: 412, 428 y 422 `projects.project.paused` en el `PUT`; 200 en `preview` pausado.
   - `ProjectScheduleApiTests` suma `dependsOnStoryIds` y `dependencyConflict` a los nombres de una historia; `ProjectsAccessApiTests`, las dos rutas a sus dos pruebas.

9. **Cierre,** en un commit `docs:`. README y la viñeta de `projects.md`, que dice: la regla de choque vive sólo en `ProjectScheduleShift.Clash`; el ciclo lo mira el agregado y la versión cubre la carrera; las foráneas
   son `CASCADE` por los pods viejos; el `PUT …/schedule` no corre nada; en `preview` las filas del cuerpo son fijas; hecha no empuja y sin fechas corta la cadena.

   Después corren completos `Modules.Projects.UnitTests` y `ArchitectureTests`, compilan `src/Api` y `Modules.Projects.IntegrationTests`, y quien cierra la rama corre `.\scripts\test-feature.ps1 -DryRun` leyendo sus
   avisos. **No se corre integración.**

| Criterio | Pasos |
| --- | --- |
| CA-1 | 1, 2, 8 |
| CA-2 | 1, 4, 8 |
| CA-3 | 6 |
| CA-4 | 1, 8 |

## 7. Atajos prohibidos

- Guardar los ids en un arreglo o un `jsonb` de la historia.
- Poner las foráneas en `NoAction` y borrar a mano, o confiar sólo en la cascada y dejar el agregado con dependencias colgando.
- Mirar sólo el ciclo directo, o buscarlo en el handler o en el validador.
- Repetir la comparación de fechas en el compositor, en `conflicts` o en el corrimiento, en vez de usar `Clash`.
- Copiar la revisión de filas de `RescheduleStories`, la lista de días hábiles o la lectura de hitos, en vez de extraerlas.
- Simular el corrimiento llamando a `RescheduleStories` sobre el agregado cargado y no guardar.
- Correr con un recorrido en profundidad que fija la fecha del primer camino que llega.
- Contar días corridos en vez de hábiles, avanzar día por día, o repetir los festivos en Projects.
- Leer el calendario por historia, o atrapar `ArgumentOutOfRangeException` en vez de topar la ventana.
- Tomar una lista ausente por vacía.
- Editar a mano la migración o su snapshot, o ponerle SQL.
- Declarar un 412 falso en `preview`, o exceptuar todos los `POST` en `ProjectsRoutesTests`.
- Calcular el esperado de una prueba con `ProjectScheduleShift`, o correr integración para tener un GREEN.

## 8. Lo que queda al criterio del implementador

- Los nombres de los métodos privados y de los ayudantes de prueba.
- Las estructuras del recorrido, mientras sea iterativo y cada historia se decida una sola vez.
- Si el paso 1 y el 2 van en uno o dos commits.
- Si los casos de orden de errores van en una teoría o en pruebas separadas, mientras no falte ninguno.
- El texto de los comentarios, del README y de la viñeta, mientras digan lo de §2.

Risk: medio. La migración es aditiva y sin datos. Lo delicado es el `Include` nuevo en la carga de todo proyecto y el borrado de historias, que ahora tiene dos foráneas en cascada: los fijan los pasos 1 y 2, y la parte con base sólo
corre en <https://trello.com/c/lAJvDrRN>. `preview` no escribe.
