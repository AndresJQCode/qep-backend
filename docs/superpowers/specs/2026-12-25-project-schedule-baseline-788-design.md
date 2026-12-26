# 788 - Proyectos: línea base del cronograma y días de atraso

- Tarjeta 788. Rebanada 4 de 5.
- Rama: `feat/project-schedule-baseline-788`, desde `develop` `92aaa8d82` (ya trae la 782, la 784, la 786 y la 800).
- Habilita: <https://trello.com/c/7OUXD9XT> (frontend).

En las rutas, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Pedido, literal de la tarjeta (el prototipo, la evidencia y los criterios van después de la cita):

> [backend] Proyectos: línea base del cronograma y días de atraso
>
> Qué y por qué. Si las fechas se corren sin guardar las acordadas, el proyecto siempre parece a tiempo. Necesidad: https://trello.com/c/aw4OxL2E.
> Rebanada 4 de 5.
>
> Contrato (propuesto; lo decidió el agente el 2026-12-25 con la autonomía que dio el owner):
>
> - `POST /api/v1/tenants/{tenantId}/projects/{id}/schedule/baseline`, permiso `projects.manage`, `If-Match`, sin cuerpo. Copia las fechas de hoy
>   como línea base y reemplaza la anterior. Responde el cronograma. 422 `projects.schedule.nothing_scheduled` si ninguna historia tiene las dos
>   fechas.
> - `GET …/schedule` gana:
>   - `baseline`: `{ setAt, setByName, endsOn } | null`.
>   - En cada historia: `baselineStartDate`, `baselineDueDate` (nulos si no estaba) y `delayBusinessDays` (entero con signo; nulo si no se puede
>     medir).
>   - `delayBusinessDays` del proyecto: fecha final de hoy contra la de la línea base, en días hábiles.
> - `allowedActions` gana `SetBaseline`.
>
> Términos: **Línea base** (`ScheduleBaseline`): copia de las fechas acordadas contra la que se mide el atraso. nuevo
>
> Escenarios: ninguno. Fuera de esta rebanada: guardar varias líneas base y compararlas. Habilita: https://trello.com/c/7OUXD9XT (frontend).
> Decisiones pendientes del owner: ninguna.

Prototipo: https://claude.ai/artifact/F6wH4V3FKp1Z6hUMaohwwQ, mesa `1-cronograma`
Necesidad: https://trello.com/c/aw4OxL2E
Evidencia: ninguna

Criterios de aceptación (literales; el número es para citarlos):

- (CA-1) Hay una sola línea base por proyecto. Reemplazarla queda en la auditoría con quién y cuándo.
- (CA-2) Una historia creada después no tiene línea base y no rompe el cálculo.
- (CA-3) Adelantarse da un número negativo.

Atajos aprobados por el owner: ninguno.

Respuesta del owner (2026-12-25): «La idea es Que no se corran las pruebas de Integracion ni completas se hace al final cuando no se tengan más
cards» y «No crear video todo esto es del mismo módulo». Se cierra con build, unitarias de los módulos tocados, `ArchitectureTests` y
`.\scripts\test-feature.ps1 -DryRun`. Las pruebas de integración se escriben y compilan; corren en <https://trello.com/c/lAJvDrRN>.

## 2. Diseño

Término: **Línea base** (`ScheduleBaseline`): copia de las fechas acordadas contra la que se mide el atraso. nuevo. Ya están en `docs/glosario.md`
**Historia** (`ProjectStory`) y **Cronograma** (`ProjectSchedule`). El glosario lo actualiza quien cierra la rama.

### 2.1 Lo verificado en el código

- **`endsOn` del `GET` no es el fin del trabajo.** `ProjectScheduleComposer.RangeOf` une las fechas de las historias con las de los hitos de pago
  por fecha, porque «la pantalla los dibuja en el mismo eje» (spec de la 782, §2.5). Un pago el 31 de marzo taparía dos semanas de atraso.
- `GET …/schedule`, `PUT …/schedule` y `PUT …/dependencies` responden por el mismo `ProjectScheduleComposer.ComposeAsync`: los campos nuevos salen
  en los tres. `preview` tiene su propio DTO y no cambia.
- `ProjectSchedule.NonWorkingWindow` da el rango con 60 días a cada lado, recortado a cinco años de hoy. Los festivos se calculan por año
  (`ColombianHolidays.For`), no salen de una tabla: dentro de esa ventana no hay «años sin festivos».
- `OutOfScope` se fija al crear la historia y nada lo cambia después: no existe «mover a fuera de alcance».
- `ProjectStory` no guarda cuándo se terminó. Sólo lo dice la actividad `Moved`, que el cronograma no lee. `IsOverdue` ya excluye las hechas.
- `Project` guarda en columnas propias el precedente más cercano: `PausedAt` y `PausedByMemberId`.
- `FindNamesAsync` da el nombre de una membresía en cualquier estado. Si no lo hay, el módulo muestra `ProjectBoardComposer.NoName` («Sin nombre»).
- `ProjectsUserReferenceProbe`: «una columna nueva con un id de membresía entra acá».
- `ProjectBoardWriteGate.Ensure` mira la versión (412) y después la pausa (422). `projects.version` es el token de concurrencia.
- Sólo se borra una historia con `Project.RemoveStory`; no hay ruta que borre un proyecto.

### 2.2 El dato

**Cinco columnas nulas, sin tabla nueva.** Que haya una sola línea base por proyecto (CA-1) lo garantiza la base: es parte de la fila de
`projects.projects`, cuya llave es el proyecto. No hay `INSERT` que pueda duplicarla ni carrera que traducir.

| Tabla | Columna | Tipo |
| --- | --- | --- |
| `projects.projects` | `baseline_set_at` | `timestamptz` nula |
| `projects.projects` | `baseline_set_by_member_id` | `uuid` nula |
| `projects.projects` | `baseline_ends_on` | `date` nula |
| `projects.project_stories` | `baseline_start_date` | `date` nula |
| `projects.project_stories` | `baseline_due_date` | `date` nula |

**Domain**

- `P.Domain/ScheduleBaseline.cs`, nuevo: `public sealed record ScheduleBaseline(DateTimeOffset SetAt, Guid? SetByMemberId, DateOnly EndsOn);`.
- `Project`: `BaselineSetAt`, `BaselineSetByMemberId` y `BaselineEndsOn`, con `private set`; `ScheduleBaseline? ScheduleBaseline`, calculada (`null` si
  falta `BaselineSetAt` o `BaselineEndsOn`), con su `Ignore` en `ProjectsDbContext`, o EF la toma por una navegación; y
  `DateOnly? StoriesEndOn()`, un método: `ProjectSchedule.RangeOf` sobre las dos fechas de cada historia, su `EndsOn`.
- `ProjectStory`: `BaselineStartDate`, `BaselineDueDate` e `internal void CaptureBaseline()`, que copia `StartDate` y `DueDate` tal cual. No toca
  `UpdatedAt`: nadie editó la historia.
- `Project.SetScheduleBaseline(Guid actorMemberId, DateTimeOffset now) : void`, después de `SetStoryDependencies`:
  1. `EnsureNotPaused()`.
  2. Si ninguna historia tiene **las dos** fechas, `ProjectsDomainException` `projects.schedule.nothing_scheduled`, sin mapa `errors`: no hay cuerpo ni
     campo que marcar. Nada cambia y la línea base anterior sigue.
  3. `CaptureBaseline()` en **todas**, también las sin fechas: así la que ya no tiene fechas suelta las de la línea base anterior.
  4. `BaselineSetAt = now`, `BaselineSetByMemberId = actorMemberId`, `BaselineEndsOn = StoriesEndOn()`, y `Touch(now)` una vez.
  5. Sin actividad: es de las historias, y ninguna cambió.
- `ProjectsErrorCodes.ScheduleNothingScheduled = "projects.schedule.nothing_scheduled"`, nuevo.

`baseline_ends_on` se guarda y no se deduce de las historias: si se borra la última, lo acordado no puede moverse.

**Infrastructure**

- `ConfigureProject` y `ConfigureStory`: las cinco propiedades y el `Ignore`.
- `ProjectsUserReferenceProbe`: `BaselineSetByMemberId` junto a `PausedByMemberId`, y su comentario pasa de once a doce columnas.
- `ProjectsTenantDataPurger`, `ProjectsUnitOfWork` y `ProjectRepository.FindAsync` no cambian: no hay tabla, restricción ni `Include` nuevos.
- **Migración `AddScheduleBaseline`:** aditiva. Su `Up` son cinco `AddColumn` nulas, sin valor por defecto, SQL, índice ni `CHECK`: no borra, no
  estrecha y no toca ninguna fila. El `Down` quita las columnas.
- **Pods viejos durante el despliegue:** EF sólo escribe las columnas que cambiaron, así que mover fechas, borrar historias o pausar desde un pod viejo
  conserva la línea base. Una historia que cree nace con las dos en `null`, que es el comportamiento pedido. Se despliega sin corte.

### 2.3 Cómo se cuenta el atraso

**Domain:** `P.Domain/ScheduleDelay.cs`, nuevo, puro, sin reloj ni puertos.

- `public sealed class ScheduleDelay(ProjectScheduleRange? window, IReadOnlySet<DateOnly> nonWorkingDays)`.
- `public int? Between(DateOnly agreed, DateOnly current)`: los días hábiles hasta `current` menos los que hay hasta `agreed`, los dos inclusive. Es
  decir, los hábiles **después** del día acordado y hasta el de hoy; positivo es atraso y negativo, adelanto (CA-3).
- Si las dos fechas son iguales da 0, también fuera de la ventana. Si son distintas y alguna queda fuera, o no hay ventana, da `null`: no se puede medir.
- Usa `ProjectSchedule.WorkingDaysOf`, una sola vez, y búsqueda binaria; no recorre día por día en cada historia.

Con no laborables 6, 7, 13, 14, 20, 21, 22 (festivo), 25, 26 (festivos), 27 y 28 de marzo de 2027, y ventana de todo el mes:

| Acordada | De hoy | Días | Por qué |
| --- | --- | --- | --- |
| 5, viernes | 5 | 0 | |
| 5 | 8, lunes | 1 | El fin de semana no cuenta |
| 5 | 12 | 5 | |
| 19 | 23 | 1 | 20 y 21 son fin de semana y 22, festivo |
| 24 | 29 | 1 | Semana Santa |
| 8 | 5 | -1 | Adelanto |
| 12 | 5 | -5 | El mismo tramo, con el signo contrario |
| 5 | 6, sábado | 0 | Correrse a un día no laborable no quita ninguno hábil |
| 6, sábado | 8 | 1 | |
| 6, sábado | 5 | 0 | |

Un 0 no afirma que las fechas sean iguales, y la pantalla tiene las dos para mostrarlas.

**Qué se mide**

- **Historia:** `dueDate` de hoy contra `baselineDueDate`. Si falta cualquiera de las dos, `null`. El inicio se muestra pero no entra: empezar tarde y
  terminar a tiempo no es atraso.
- **Proyecto:** `Project.StoriesEndOn()` de hoy contra `baseline.endsOn`, que se calculó con ese mismo método. Es la mayor fecha de las historias,
  también una suelta. **No cuenta los hitos de pago**, ni en un lado ni en el otro. Sin línea base, o si hoy no queda ninguna fecha, `null`.

| Caso | Resultado |
| --- | --- |
| Historia creada después (CA-2) | `baselineStartDate`, `baselineDueDate` y `delayBusinessDays` en `null`. Si termina de última, corre el fin del proyecto y eso sí se ve |
| Historia sin fechas al fijarla | Igual que la creada después; no se distinguen, como pide el contrato |
| Sólo inicio, o sólo fecha objetivo, al fijarla | Se copia la que hay. Sin `baselineDueDate` no se mide, pero cuenta para `endsOn` |
| Se le quitó la fecha objetivo | `delayBusinessDays: null`; conserva las de la línea base |
| Hecha | Igual que las demás: su fecha objetivo contra la acordada, no el día en que se movió a Hecho |
| Vencida y sin mover su fecha | `overdue: true` y `delayBusinessDays: 0`: la fecha no cambió. Son dos señales distintas |
| Fuera de alcance | Igual que las demás: ocupa el cronograma |
| Borrada | Sale de la lista; `baseline.endsOn` no cambia. Si era la última, el proyecto puede dar negativo |
| Hito de pago después de la última historia | `endsOn` sigue siendo el del hito, pero el atraso se ve igual |
| Fecha a más de cinco años de hoy | `null` si difiere de la acordada; 0 si es la misma |
| Proyecto pausado | El `GET` responde todo, con `allowedActions: []` |
| Sin línea base | `baseline` y todos los campos nuevos en `null` |

### 2.4 El `GET` y los `PUT`

En `P.Application/ProjectSchedule.cs`:

- `ProjectScheduleBaselineDto(DateTimeOffset SetAt, string SetByName, DateOnly EndsOn)`.
- `ProjectScheduleDto` gana `ProjectScheduleBaselineDto? Baseline` e `int? DelayBusinessDays`, entre `Milestones` y `AllowedActions`.
- `ProjectScheduleStoryDto` gana al final `DateOnly? BaselineStartDate`, `DateOnly? BaselineDueDate` e `int? DelayBusinessDays`.
- El motivo va en el DTO: el conteo depende de los festivos, que sabe el backend, y `baseline.endsOn` es el fin de las historias, no el `endsOn` de la
  raíz. La pantalla no resta fechas.
- `ComposeAsync`:
  - `BaselineSetByMemberId` se suma a los ids de la **misma** llamada a `FindNamesAsync`; `setByName` es ese nombre o `NoName`, nunca `null`.
  - La ventana se calcula sobre el rango de siempre más las fechas de la línea base (las de las historias y `BaselineEndsOn`), con
    `NonWorkingWindow`. Una sola lectura del calendario alimenta `nonWorkingDays` y `ScheduleDelay`.
  - `startsOn` y `endsOn` siguen saliendo del rango de siempre.
- `ProjectBoardAction.SetBaseline`, al final del enum, y `ForSchedule` la agrega después de `EditSchedule`, con `projects.manage`. `ByStatus` la quita con
  el proyecto pausado. Ni el tablero ni el detalle la ofrecen.

Sin línea base la ventana, y por tanto `nonWorkingDays`, es idéntica a la de hoy.

### 2.5 El `POST`

**Application:** `P.Application/ProjectScheduleBaselines.cs`, nuevo.

- `SetScheduleBaselineCommand(Guid TenantId, Guid ProjectId, long ExpectedVersion) : ICommand<ProjectScheduleDto>`.
- `SetScheduleBaselineHandler`, en este orden: `ProjectsAuthorization.EnsureAsync` con `projects.manage` (403); `ProjectsCaller.RequireAsync` (403);
  `FindAsync` (404); `ProjectBoardWriteGate.Ensure` (412 y 422 `paused`); el agregado (422 `nothing_scheduled`); auditoría; un `SaveChangesAsync`;
  `ComposeAsync`. Sin validador: no hay cuerpo.
- Auditoría: `ProjectsAuditActions.ProjectBaselineSet = "projects.project.baseline_set"`, recurso `project`, campos `["baseline"]`. El actor es
  `SubjectId` y la hora, el mismo `now` de `baseline.setAt`. Cada reemplazo es otra entrada: ahí queda quién y cuándo (CA-1).

**Api:** `group.MapPost("/{id:guid}/schedule/baseline", SetScheduleBaselineAsync)`, después de `preview`, con `projects.manage` y `RequireVersion`. Declara
200, 403, 404, 412, 422 y 428. Sin `ETag`, como el `PUT …/schedule`: la versión va en el cuerpo.

| `POST …/schedule/baseline` con | Resultado |
| --- | --- |
| Alguna historia con las dos fechas | 200 con el cronograma, `version` más 1 y todos los atrasos en 0 o `null` |
| Otra vez, con la versión nueva | 200: reemplaza, aunque las fechas sean iguales, con otro `setAt` y `setByName`, y otra entrada de auditoría |
| Reintento con la versión vieja, o dos a la vez | 412 `concurrency.conflict` el segundo: queda una sola escritura |
| Ninguna con las dos fechas, o sin historias | 422 `projects.schedule.nothing_scheduled`; la anterior no se toca |
| Proyecto pausado | 422 `projects.project.paused`, también si no hay nada programado |
| Sin `If-Match` | 428 |
| Proyecto que no existe | 404 `projects.project.not_found` |
| Sin `projects.manage`, sin membresía activa o ruta de otra empresa | 403 `authorization.denied`, nunca 404 |

### 2.6 Desviaciones y precisiones del contrato

Desviaciones: ninguna en rutas, campos, permisos ni códigos. Una ampliación: con línea base, `nonWorkingDays` cubre también sus fechas, para sombrear
las barras acordadas.

Precisiones para el cierre y la tarjeta del frontend:

- «Fecha final» es el último día de las historias. Con un hito de pago posterior, la raíz trae un `endsOn` mayor que `baseline.endsOn` y
  `delayBusinessDays` puede ser 0: la pantalla muestra el número que recibe y no resta esas dos fechas.
- `SetBaseline` depende del permiso y del estado, no de que haya fechas: el 422 `nothing_scheduled` hay que mostrarlo.
- La raíz también trae los campos en las respuestas de los dos `PUT` del cronograma. `preview` no los trae.
- Durante el despliegue, un pod viejo responde sin los campos nuevos.

`tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` **no cambia**: no hay validador nuevo. Ninguna otra prueba de arquitectura
se modifica.

Con otras ramas: `feat/project-quotation-phase-duration-798` toca de Projects `ProjectsDtos.cs`, `ScopeTemplates.cs` y `ScopeTemplate.cs`, que esta no
toca. Si `develop` recibe otra migración de Projects antes del merge, `AddScheduleBaseline` se vuelve a generar encima; el snapshot no se edita a mano.

### 2.7 Decisiones tomadas

Ninguna requiere al owner: no hay secretos ni borrado de datos en el `Up`, y reemplazar la línea base anterior es lo que pide el contrato.

Decisión tomada: el fin que se compara es el de las historias, sin los hitos de pago; alternativa: el `endsOn` de la raíz, que un pago posterior dejaría quieto y el proyecto volvería a parecer a tiempo; se deshace con: sumar los hitos a los dos lados en el compositor (lo guardado no cambia, y los hitos por fecha están congelados en la cotización).

Decisión tomada: la línea base vive en columnas nulas de `projects` y `project_stories`; alternativa: una tabla por proyecto y otra por historia, con `Include`, purga, llaves foráneas y una carrera que traducir para guardar lo mismo; se deshace con: una migración que cree las tablas y copie las columnas.

Decisión tomada: el atraso de una historia mira sólo la fecha objetivo; alternativa: medir también el inicio, y habría dos números para una historia que termina a tiempo; se deshace con: cambiar el argumento en el compositor.

Decisión tomada: una historia hecha se mide con su fecha objetivo; alternativa: el día en que pasó a Hecho, que exige leer la actividad, cambia si alguien la devuelve y no cuadra con el fin del proyecto; se deshace con: pasar esa fecha a `Between`.

Decisión tomada: se cuentan los días hábiles después de la fecha acordada y hasta la de hoy, y moverse entre días no laborables da 0; alternativa: contar días calendario o los dos extremos, y pasar del viernes al lunes daría 3 o 2; se deshace con: cambiar `ScheduleDelay.Between`.

Decisión tomada: fuera de la ventana de cinco años el atraso es `null` si las fechas difieren; alternativa: recortar la cuenta, que mostraría un número falso por un año mal escrito; se deshace con: topar las fechas en `Between`.

Decisión tomada: fijarla otra vez con las mismas fechas siempre reemplaza, sube la versión y audita; alternativa: no hacer nada, y se perdería quién la reconfirmó y cuándo; se deshace con: comparar antes de escribir en `SetScheduleBaseline`.

Decisión tomada: se copia también la fecha suelta de una historia; alternativa: sólo las que tienen las dos, y una acordada con fecha objetivo nunca mostraría atraso; se deshace con: una condición en `CaptureBaseline`.

Decisión tomada: fijarla exige membresía activa, como guardar el cronograma; alternativa: guardarla sin autor, como la pausa, y `setByName` podría no existir; se deshace con: usar `FindAsync` en el handler.

Decisión tomada: `SetBaseline` se ofrece con permiso y proyecto activo, haya o no fechas; alternativa: ocultarla sin nada programado, y la pantalla no podría decir por qué falta; se deshace con: una condición en `ForSchedule`.

Decisión tomada: la acción de auditoría es `projects.project.baseline_set`, sobre el proyecto; alternativa: reutilizar `projects.project.updated`, que mezcla la línea base con el nombre y el responsable; se deshace con: cambiar la constante.

Decisión tomada: `nonWorkingDays` se amplía a las fechas de la línea base; alternativa: una segunda lectura del calendario sólo para medir, con las barras acordadas sin sombrear; se deshace con: calcular dos ventanas en el compositor.

### 2.8 Descartadas

- **El camino corto:** un `jsonb` con la foto en `projects`. No tiene tipos en la base, un pod viejo que borra una historia deja su id dentro, y un
  documento ilegible tumba la carga del proyecto (ya pasó con `quoted_scope`, tarjeta 812).
- **Otro corto:** guardar sólo `baseline_ends_on` y calcular lo demás de la auditoría o la actividad, que no guardan fechas.
- Que el frontend reste fechas: los festivos los sabe el backend.
- Guardar el atraso: se desactualiza con cada cambio de fecha.
- Un historial de líneas base: está fuera de la rebanada.
- Un `CHECK` que ate las tres columnas del proyecto: las escribe un solo método, y agregarlo recorre la tabla con un bloqueo.
- Fijarla sola al aprobar la cotización o al guardar el cronograma: nadie la acordó.

## 3. Código a imitar

| Pieza | Archivo que ya lo hace |
| --- | --- |
| Columnas de autor y fecha en `Project`, con su nombre al leer | `P.Domain/Project.cs`, `PausedAt` y `PausedByMemberId`; `P.Application/ProjectReads.cs`, `PausedByName` |
| Propiedad calculada con `Ignore` | `P.Infrastructure/Persistence/ProjectsDbContext.cs`, `AvailableOptionalPhases` |
| `ScheduleBaseline` | `P.Domain/ProjectSchedule.cs`, `ProjectScheduleRange` |
| `Project.SetScheduleBaseline` | `P.Domain/Project.cs`, `Pause` y `RescheduleStories` |
| `ScheduleDelay` | `P.Domain/ProjectScheduleShift.cs` (dominio puro, `WorkingDaysOf` y búsqueda binaria) |
| Migración y su prueba | `P.Infrastructure/Persistence/Migrations`, `AddStoryStartDate`; `T.IntegrationTests/ProjectsMigrationTests.cs`, `TheStoryStartDateUpOnlyAddsANullableColumn` |
| `SetScheduleBaselineHandler` | `P.Application/ProjectScheduleChanges.cs`, `SaveProjectScheduleHandler`; sin cuerpo, `P.Application/ProjectPause.cs` |
| La ruta | `P.Api/ProjectsEndpoints.cs`, `SaveScheduleAsync` y `PauseAsync` |
| La sonda y su prueba | `P.Infrastructure/Persistence/ProjectsUserReferenceProbe.cs`; `T.IntegrationTests/ProjectsUserReferenceProbeTests.cs`, `WhoPausedAProjectIsRetained` |
| Pruebas del dominio | `T.UnitTests/ProjectRescheduleTests.cs` y `ProjectScheduleTests.cs` |
| Pruebas de los handlers | `T.UnitTests/SaveProjectScheduleHandlerTests.cs` y `ProjectScheduleHandlerTests.cs` |
| Pruebas HTTP y de persistencia | `T.IntegrationTests/ProjectStoryDependenciesApiTests.cs` y `ProjectPersistenceTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Reglas duras»: TDD con RED y GREEN literales; no inventar; el `Up` nunca borra datos y se le informa al owner antes del merge.
- `CLAUDE.md`, «Convenciones del backend»: backend for frontend con el motivo en el DTO; 403 y nunca 404 entre empresas; auditoría en la misma transacción.
- `CLAUDE.md`, «Gotchas generales»: los `.cs` se editan con la herramienta de edición; rutas absolutas del worktree.
- `CLAUDE.md`, «Verificación», excepción de las tarjetas de Proyectos: sin integración. «Ejecución de planes: por bloques».
- `.claude/rules/projects.md`: los días no laborables salen de `IProjectsWorkCalendar`; el cronograma no muestra dinero; «hoy» es el de `ITenantClock`; esto
  no toca minutos, así que se guarda con `SaveChangesAsync` y no con `ProjectHoursWriter`.
- `.claude/rules/build-y-despliegue.md`: expand/contract; la migración se genera con el factory de diseño, sin `--startup-project`.
- `.claude/rules/pruebas-y-entorno-local.md`: lo nuevo va en unitarias; el host con Postgres, sólo para el HTTP y la base.
- `.claude/rules/sql-entre-modulos.md`: revisada; nadie fuera de Projects lee estas columnas, y no se renombra ninguna.
- `docs/glosario.md`: **Historia**, **Cronograma** y, nuevo, **Línea base**.

## 5. Archivos

**Crear en `src`**

- `P.Domain/ScheduleBaseline.cs`: la línea base de un proyecto.
- `P.Domain/ScheduleDelay.cs`: los días hábiles, con signo, entre dos fechas.
- `P.Application/ProjectScheduleBaselines.cs`: comando y handler del `POST`.
- `P.Infrastructure/Persistence/Migrations/<fecha>_AddScheduleBaseline.cs` y su `.Designer.cs`: generados.

**Modificar en `src`**

- `P.Domain/Project.cs`: las tres propiedades, `ScheduleBaseline`, `StoriesEndOn` y `SetScheduleBaseline`.
- `P.Domain/ProjectStory.cs`: las dos fechas y `CaptureBaseline`.
- `P.Domain/ProjectsErrorCodes.cs`: `ScheduleNothingScheduled`.
- `P.Application/ProjectSchedule.cs`: el DTO de la línea base, los campos nuevos, la ventana y el atraso.
- `P.Application/ProjectStories.cs`: `ProjectBoardAction.SetBaseline` y `ForSchedule`.
- `P.Application/ProjectsAuditActions.cs`: `ProjectBaselineSet`.
- `P.Infrastructure/Persistence/ProjectsDbContext.cs`: el mapeo y el `Ignore`.
- `P.Infrastructure/Persistence/Migrations/ProjectsDbContextModelSnapshot.cs`: generado.
- `P.Infrastructure/Persistence/ProjectsUserReferenceProbe.cs`: quien fijó la línea base.
- `P.Api/ProjectsEndpoints.cs`: la ruta.
- `src/Bootstrapper/Registration/ProjectsRegistration.cs`: el handler.

**Crear en pruebas**

- `T.UnitTests/ProjectScheduleBaselineTests.cs`: el agregado.
- `T.UnitTests/ScheduleDelayTests.cs`: el conteo.
- `T.UnitTests/SetScheduleBaselineHandlerTests.cs`: el `POST` por su caso de uso.
- `T.IntegrationTests/ProjectScheduleBaselineApiTests.cs`: el `POST` y el `GET` por HTTP. Se escribe y compila; no se corre acá.

**Modificar en pruebas**

- `T.UnitTests/ProjectScheduleHandlerTests.cs`: la línea base y el atraso en el `GET`, las acciones y el número de consultas.
- `T.UnitTests/SaveProjectScheduleHandlerTests.cs`: `allowedActions` pasa a `["EditSchedule", "SetBaseline"]`.
- `T.UnitTests/ProjectsRoutesTests.cs`: la ruta nueva.
- `T.IntegrationTests/ProjectsMigrationTests.cs`: el `Up`.
- `T.IntegrationTests/ProjectPersistenceTests.cs`: guardar, releer, el pod viejo y la carrera.
- `T.IntegrationTests/ProjectsUserReferenceProbeTests.cs`: quien la fijó queda retenido.
- `T.IntegrationTests/ProjectScheduleApiTests.cs`: los nombres de propiedad de la raíz y de una historia.
- `T.IntegrationTests/ProjectsAccessApiTests.cs`: la ruta en otra empresa y con el módulo apagado.

**Documentos**

- `README.md`: la ruta y los campos en la tabla del cronograma, y la línea de la migración.
- `.claude/rules/projects.md`: una viñeta después de la de la 786.

`docs/estado.md`, su registro y `docs/glosario.md` no se tocan en la rama: van al cerrar.

## 6. Pasos

Cada paso deja su commit, con RED y GREEN literales. Si el fallo esperado es de compilación, el RED es la salida del build. Filtro:
`dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>"`. Los esperados son literales, nunca calculados con el código que se prueba.

### Bloque A: guardar y medir

1. **El agregado y las columnas (CA-1, CA-2).** `ProjectScheduleBaselineTests`, sobre un proyecto cotizado de cuatro historias, en marzo de 2027, con la
   actividad vaciada:
   - `TheBaselineCopiesTheDatesOfToday`: HU-1 del 1 al 5, HU-2 sólo inicio el 15, HU-3 sólo fecha objetivo el 12, HU-4 sin fechas → `ScheduleBaseline` con
     `SetAt`, el actor y `EndsOn` 15; cada historia tiene en la línea base las mismas fechas, con sus nulos; la versión sube en 1; ninguna fila de
     actividad y `UpdatedAt` de las historias igual.
   - `MovingDatesLeavesTheBaselineAlone`: después, `RescheduleStories`, `EditStory` y `MoveStory` sobre HU-1 → conserva 1 a 5 y `EndsOn` 15.
   - `SettingItAgainReplacesThePreviousOne`: HU-1 pasa a 3 a 9, HU-2 y HU-3 quedan sin fechas, y otro miembro la fija un día después → `EndsOn` 9, el autor y la
     hora nuevos, HU-1 con 3 a 9 y las otras con las dos en `null`. Fijarla otra vez sin cambiar fechas sube la versión y cambia `SetAt`.
   - `WithoutAStoryWithBothDatesNothingIsSaved`, teoría: sin historias, sin fechas, y una con sólo inicio y otra con sólo fecha objetivo →
     `projects.schedule.nothing_scheduled`, `FieldErrors` vacío y la misma versión. Con una anterior, sigue intacta.
   - `APausedProjectRejectsIt`: `projects.project.paused`, también sin nada programado.
   - `AStoryAddedLaterHasNoBaseline`: las dos en `null` (CA-2).
   - `RemovingTheLastStoryKeepsTheAgreedEnd`: en un proyecto en blanco, se borra la que terminaba el 12 → `ScheduleBaseline.EndsOn` sigue en 12 y
     `StoriesEndOn()` pasa a 5.

   Además, escritas y compiladas; corren en <https://trello.com/c/lAJvDrRN>:
   - `ProjectsMigrationTests.TheScheduleBaselineUpOnlyAddsNullableColumns`: el `Up` son exactamente cinco `AddColumnOperation`, las de §2.2 con su tabla y tipo,
     nulas y sin `DefaultValue` ni `DefaultValueSql`.
   - `ProjectPersistenceTests.TheBaselineRoundTrips`: guarda y relee en otro ámbito las cinco.
   - `ProjectPersistenceTests.AStoryWrittenByAnOldPodHasNoBaseline`: una historia insertada por SQL sin las columnas se lee con las dos en `null`, y el proyecto conserva la suya.
   - `ProjectPersistenceTests.TwoBaselinesAtOnceAre412`: dos ámbitos leen la misma versión y la fijan → el segundo, `RequestConcurrencyException` `concurrency.conflict`.
   - `ProjectsUserReferenceProbeTests.WhoSetTheBaselineIsRetained`: por SQL, como la de la pausa; con `NULL` se suelta.

   Cambio: dominio, mapeo, sonda y migración en un solo commit, o el modelo queda desfasado:

   ```powershell
   dotnet ef migrations add AddScheduleBaseline --project src/Modules/Projects/Modules.Projects.Infrastructure --context ProjectsDbContext -o Persistence/Migrations
   ```

2. **El conteo (CA-3).** `ScheduleDelayTests`, con los no laborables literales de §2.3:
   - `TheDelayCountsTheWorkingDaysAfterTheAgreedOne`, teoría con las diez filas de §2.3.
   - `ADateOutsideTheWindowCannotBeMeasured`: ventana del 1 al 31 de marzo; del 5 al 1 de abril, y del 28 de febrero al 5 → `null`; 9999-12-31 contra 5 → `null`, sin
     `ArgumentOutOfRangeException`.
   - `TheSameDateIsZeroEvenWithoutAWindow`: ventana `null`, 5 contra 5 → 0; 5 contra 8 → `null`.

   Cambio: `ScheduleDelay`.

### Bloque B: leer, fijar y documentar

3. **El `GET` (CA-2, CA-3).** `ProjectScheduleHandlerTests`, con `Days` los literales de §2.3 y la línea base puesta por `Project.SetScheduleBaseline`:
   - `WithoutABaselineTheNewFieldsAreNull`: `Baseline`, `DelayBusinessDays` y los tres campos de cada historia.
   - `TheDelayIsMeasuredAgainstTheBaseline`: HU-1 1 a 5, HU-2 8 a 12 y HU-3 sin fechas; se fija. HU-1 pasa a 1 a 9, HU-2 a 8 a 11, y HU-4 se crea después, 10 a 18 → por historia 2, -1, `null` y
     `null`; proyecto 4; `Baseline.EndsOn` 12; HU-1 trae `BaselineStartDate` 1 y `BaselineDueDate` 5 (CA-2).
   - `AnEarlierEndIsNegative`: la misma línea base; HU-1 termina el 4 y HU-2 el 10 → -1, -2 y proyecto -2 (CA-3).
   - `APaymentMilestoneDoesNotHideTheDelay`: hito por fecha el 31; HU-2 pasa a terminar el 15 → `EndsOn` 31, `Baseline.EndsOn` 12 y proyecto 1.
   - `DoneOverdueAndUndatedStories`: con hoy en 2027-03-10, HU-1 sin mover y vencida → `Overdue` `true` y 0; hecha → 0; sin fecha objetivo → `null` y conserva `BaselineDueDate`. Sin ninguna
     fecha en el proyecto → proyecto `null`.
   - `ADateTooFarAwayIsNotMeasured`: HU-2 pasa a terminar el 2099-03-12 → HU-2 y el proyecto en `null`; HU-1 se sigue midiendo.
   - `TheCalendarCoversTheBaselineInOneRead`: hoy 2026-12-20; la única historia se acordó del 2026-06-10 al 2026-06-12 y está del 2026-12-01 al 2026-12-18 → una llamada, del 2026-04-11 al
     2027-02-16; `StartsOn` y `EndsOn` siguen en 2026-12-01 y 2026-12-18.
   - `WhoSetTheBaselineIsNamed`: «Lina Líder»; sin nombre, «Sin nombre»; una sola llamada de nombres, aunque no tenga historias asignadas.
   - `EditScheduleNeedsManageAndAnActiveProject` pasa a esperar `["EditSchedule", "SetBaseline"]`, vacía para quien sólo trabaja y con el proyecto pausado, y que ni el tablero ni el detalle traigan
     `SetBaseline`.
   - `TheScheduleAsksTheSameNumberOfQueriesForAnySize` fija la línea base antes de leer: mismos conteos con 1 y con 40.

   Cambio: los DTO, el compositor y la acción. `TheCalendarIsAskedForTheWindowOnce` queda en verde sin tocarla: sin línea base la ventana no cambia.

4. **El `POST` (CA-1).** `SetScheduleBaselineHandlerTests`:
   - `SettingItReturnsTheScheduleAndAuditsIt`: `Version` más 1, `Baseline` con la hora del reloj, el nombre y el fin, atraso 0; un guardado y una entrada `projects.project.baseline_set`, recurso
     `project`, el id del proyecto, `success`, el actor y `["baseline"]`.
   - `ReplacingItLeavesAnotherAuditEntry`: otra persona, otra hora y las mismas fechas → dos entradas, dos guardados y la respuesta con el autor y la hora nuevos.
   - `NothingScheduledSavesNothing`: `projects.schedule.nothing_scheduled`, 0 guardados y sin auditoría.
   - `TheErrorsComeInTheOrderOfTheContract`: sin `projects.manage`, con sólo `projects.work` y otra empresa → 403 `authorization.denied`; proyecto que no existe y sin membresía → 403; proyecto que no
     existe → 404; versión vieja y pausado → 412; pausado sin nada programado → `projects.project.paused`; activo sin nada programado → `nothing_scheduled`.
   - `ProjectsRoutesTests.TheBaselineRouteDeclaresItsPolicyAndItsAnswers`: `POST`, `projects.manage` y 200, 403, 404, 412, 422 y 428. No se suma a la excepción del 412: esta sí escribe.

   Cambio: `ProjectScheduleBaselines.cs`, la acción de auditoría, el registro y la ruta. `CompositionRootTests` cubre el registro.

5. **El contrato por HTTP.** `ProjectScheduleBaselineApiTests`, sobre `OpenedBoard` y `CreateManagerMemberClient` (Lina), país `CO`. Acá la evidencia es que compila; corre en
   <https://trello.com/c/lAJvDrRN>.
   - `TheBaselineIsSetShownAndAudited`: HU-1 del 2026-12-21 al 2026-12-24; `POST` sin cuerpo → 200, `baseline.endsOn` 2026-12-24 y los nombres de `baseline` exactamente `setAt`, `setByName`, `endsOn`; el
     `GET` responde lo mismo; una entrada `projects.project.baseline_set` del proyecto.
   - `TheDelaySkipsTheHolidayAndHasSign`: después, HU-1 termina el 2026-12-28 → 1 en la historia y en la raíz; termina el 2026-12-23 → -1 (CA-3).
   - `AStoryCreatedLaterHasNoBaseline`: `null` en sus tres campos y 200 (CA-2).
   - `ReplacingItLeavesOneBaselineAndTwoAuditEntries` (CA-1).
   - `TheVersionThePauseAndTheEmptyScheduleAreChecked`: 412, 428, 422 `projects.project.paused` y 422 `projects.schedule.nothing_scheduled` sin mapa `errors`.
   - `ProjectScheduleApiTests` suma `baseline` y `delayBusinessDays` a los nombres de la raíz, antes de `allowedActions`, y los tres de una historia; `ProjectsAccessApiTests`, la ruta a sus dos pruebas.

6. **Cierre,** en un commit `docs:`. README: la fila del `POST`, los campos en la fila del `GET`, la ampliación de `nonWorkingDays`, `SetBaseline` y la migración. La viñeta de `projects.md` dice: la línea
   base son columnas de `projects` y `project_stories` y sólo la escribe `Project.SetScheduleBaseline`; el atraso se calcula al leer, sólo en `ScheduleDelay`; el fin del proyecto que se compara es
   `Project.StoriesEndOn`, sin los hitos de pago, y no se cambia por el `endsOn` de la raíz; `baseline_ends_on` se guarda porque una historia borrada no puede mover lo acordado.

   Después corren completos `Modules.Projects.UnitTests` y `ArchitectureTests`, compilan `src/Api` y `Modules.Projects.IntegrationTests`, y quien cierra la rama corre
   `.\scripts\test-feature.ps1 -DryRun` leyendo sus avisos. **No se corre integración.**

| Criterio | Pasos |
| --- | --- |
| CA-1 | 1, 4, 5 |
| CA-2 | 1, 3, 5 |
| CA-3 | 2, 3, 5 |

## 7. Atajos prohibidos

- Guardar la línea base en un `jsonb`, o deducirla de la auditoría o la actividad.
- Comparar el `endsOn` de la raíz (con hitos) contra el de la línea base (sin hitos), o calcular el fin de cada lado con un código distinto.
- Restar `DayNumber`, o contar días corridos.
- Recorrer día por día por cada historia, o leer el calendario por historia o dos veces.
- Repetir en Projects la regla de fines de semana o los festivos.
- Devolver 0 cuando no se puede medir, o recortar la fecha a la ventana para dar un número.
- Guardar el atraso, o recalcular `baseline_ends_on` al leer o al borrar una historia.
- Comprobar `nothing_scheduled` en el handler o el endpoint en vez del agregado.
- Dejar por fuera de `ProjectsUserReferenceProbe` a quien la fijó, porque ninguna prueba unitaria lo nota.
- Rellenar la línea base de los proyectos existentes en la migración, ponerle SQL o editar a mano el snapshot.
- Exceptuar la ruta nueva en `EveryWriteRouteDeclaresThe412OfAWriteRace`.
- Calcular el esperado de una prueba con `ScheduleDelay`, o correr integración para tener un GREEN.

## 8. Lo que queda al criterio del implementador

- Los nombres de los métodos privados y de los ayudantes de prueba.
- Cómo busca `ScheduleDelay` en la lista de días hábiles, mientras la arme una sola vez.
- Cómo arma el compositor el rango ampliado, mientras haya una sola lectura del calendario.
- Si los casos de orden de errores van en una teoría o en pruebas separadas, mientras no falte ninguno.
- El texto del mensaje en inglés de `nothing_scheduled`, el de los comentarios, del README y de la viñeta, mientras digan lo de §2.

Risk: bajo. La migración es aditiva, con columnas nulas y sin datos, y la escritura pasa por un solo método con la versión del proyecto. Lo delicado es que hoy y la línea base midan el mismo fin: lo fijan
los pasos 1 y 3. La parte con base sólo corre en <https://trello.com/c/lAJvDrRN>.
