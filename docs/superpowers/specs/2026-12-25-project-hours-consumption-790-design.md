# 790 - Proyectos: consumo de horas contra lo estimado, con aviso al 75 % y al 100 %

- Tarjeta: <https://trello.com/c/OdUdpyHx>. Rebanada 3 de 4.
- Rama: `feat/project-hours-consumption-790`, desde `develop` `137c73f36`.
- Habilita: <https://trello.com/c/BnXlHFTw>.

En las rutas, `P` es `src/Modules/Projects/Modules.Projects`, `T` es `tests/Modules/Projects/Modules.Projects`, `N` es
`src/Modules/Notifications/Modules.Notifications` y `NT` es `tests/Modules/Notifications/Modules.Notifications` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Pedido, literal de la tarjeta:

> 790 - [backend] Proyectos: consumo de horas contra lo estimado, con aviso al 75 % y al 100 %
>
> Qué y por qué. El owner anotó «alertas de consumo de tiempos invertidos» (https://trello.com/c/6sFfXgla) y no está construido. Hoy las horas
> contra lo estimado sólo salen en «Rentabilidad», que exige `projects.billing.manage`: quien ejecuta se entera tarde. Necesidad:
> https://trello.com/c/QsZy88pJ. Rebanada 3 de 4.
>
> Contrato (propuesto; lo decidió el agente el 2026-12-25 con la autonomía que dio el owner):
>
> - `GET /api/v1/tenants/{tenantId}/projects` y `GET …/projects/{id}` (permiso `projects.read`) ganan, por proyecto y por épica:
>   - `loggedMinutes`: minutos registrados dentro del alcance; los de historias fuera de alcance no cuentan.
>   - `estimatedMinutes`: lo estimado en la cotización, con las fases opcionales sólo si se agregaron. Nulo sin cotización.
>   - `hoursStatus`: `OnTrack` por debajo del 75 %, `AtRisk` desde 75 %, `Over` por encima del 100 %. Nulo sin estimado.
> - La lista acepta `hoursStatus` como filtro.
> - Campana al responsable, con dos `InAppNotificationKind` nuevos al final: `ProjectHoursAtRisk` y `ProjectHoursOver`. Datos: `projectId`,
>   `projectName`, `loggedMinutes`, `estimatedMinutes`.
>
> Reglas:
>
> - Cada aviso sale una vez por proyecto y umbral. Si el estimado sube o se corrigen horas y baja del umbral, puede volver a avisar al cruzarlo
>   de nuevo.
> - Saltar los dos umbrales de una vez manda sólo `ProjectHoursOver`.
> - Avisar no bloquea el registro de tiempo.
> - No viaja dinero.
>
> Términos: **Consumo de horas** (`HoursStatus`): horas registradas dentro del alcance contra las estimadas en la cotización. nuevo
>
> Escenarios: ninguno.
>
> Fuera de esta rebanada: umbrales configurables, avisos por correo o WhatsApp y consumo en dinero.
>
> Decisiones pendientes del owner: ninguna.

Prototipo: https://claude.ai/artifact/F6wH4V3FKp1Z6hUMaohwwQ, mesa `4-tablero`.
Necesidad: https://trello.com/c/QsZy88pJ
Evidencia: ninguna

Criterios de aceptación (literales; el número es para citarlos):

- (CA-1) Dos registros simultáneos no duplican el aviso.
- (CA-2) La lista no hace una consulta por proyecto.
- (CA-3) Las horas cuadran con las de «Rentabilidad» del mismo proyecto; si el spec encuentra una diferencia de regla, la explica.

Las reglas del contrato también se prueban: (R-1) una vez por umbral y vuelve al cruzarlo de nuevo, (R-2) el salto doble manda sólo `Over`,
(R-3) avisar no bloquea, (R-4) no viaja dinero.

Atajos aprobados por el owner: ninguno.

## 2. Diseño

Términos: **Consumo de horas** (`HoursStatus`): horas registradas dentro del alcance contra las estimadas en la cotización. nuevo. Entra a
`docs/glosario.md` al cerrar la rama, no en ella.

### 2.1 Lo verificado en el código

- **Fuera del alcance no cambia nunca.** `ProjectStory.OutOfScope` se escribe sólo al crear la historia (`FromItem` y `Added`); ninguna ruta lo marca
  ni lo quita después. En un proyecto en blanco ninguna historia lo lleva, así que cuentan todas.
- **El estimado sólo sube.** Sale de `Project.QuotedScope`, que cambia en un único sitio: `Project.AddOptionalPhase`.
- **El responsable siempre existe.** `ResponsibleMemberId` no es nulo, se escribe sólo al crear el proyecto y `ProjectsUserReferenceProbe` impide borrar
  a quien es responsable.
- **La lista no pagina y no trae `total`:** devuelve todos los proyectos. `waitingAdvance` ya se calcula en lote y se filtra en memoria.
- **Registrar tiempo no sube la versión del proyecto** ni pide `If-Match`; editar y borrar usan la versión del registro. Dos registros a la vez no chocan.
- **El cronómetro corriendo no es un registro:** sus minutos cuentan al detenerlo, como en Rentabilidad.

### 2.2 El JSON

Nombres y tipos cerrados. Los campos van al final de cada objeto y viajan siempre; `null` es explícito.

`GET /projects`, en cada elemento de `items`:

```json
{ "loggedMinutes": 1440, "estimatedMinutes": 1920, "hoursStatus": "AtRisk" }
```

`GET /projects/{id}` y toda respuesta que devuelve el tablero, en la raíz y en cada elemento de `epics`:

```json
{
  "loggedMinutes": 1440, "estimatedMinutes": 1920, "hoursStatus": "AtRisk",
  "epics": [
    { "id": "…", "name": "Descubrimiento", "position": 1, "sourcePhaseId": "…",
      "loggedMinutes": 1440, "estimatedMinutes": 960, "hoursStatus": "Over" },
    { "id": "…", "name": "Agregada", "position": 3, "sourcePhaseId": null,
      "loggedMinutes": 0, "estimatedMinutes": null, "hoursStatus": null }
  ]
}
```

- `hoursStatus` viaja por nombre: `OnTrack`, `AtRisk`, `Over` o `null`.
- La raíz incluye las historias dentro del alcance **sin épica** y los ítems sueltos, así que las épicas no suman la raíz.
- `GET /projects?hoursStatus=AtRisk` filtra por nombre exacto, sin distinguir mayúsculas; vacío es «sin filtro». Otro valor, también un número, es 422
  `validation.failed` con la clave `hoursStatus`. Un proyecto sin estimado no sale con ningún valor. Se combina con `status`, `q` y `waitingAdvance`.
  `quotationsWithoutProject` no cambia con los filtros, como hoy.

### 2.3 Las reglas

| Caso (registrado, estimado) | `hoursStatus` |
| --- | --- |
| (1439, 1920) | `OnTrack` |
| (1440, 1920), el 75 % exacto | `AtRisk` |
| (1920, 1920), el 100 % exacto | `AtRisk` |
| (1921, 1920) | `Over` |
| (500, `null`) | `null` |
| (0, 0) | `OnTrack` |
| (1, 0) | `Over`, como `ProjectStory.IsOverEstimate` |

Se compara en enteros y en `long` (`logged * 100 >= estimated * 75`), sin porcentaje redondeado. `Over` se mira primero y `AtRisk` exige estimado mayor
que 0. Un estimado 0 sólo aparece en datos armados a mano.

- **Proyecto:** suma de los minutos de sus historias con `OutOfScope` falso, contra las **horas** de las fases incluidas más los ítems sueltos,
  convertidas a minutos con un solo redondeo.
- **Épica:** minutos de sus historias dentro del alcance **por su épica de hoy**, contra las horas de la fase de la que nació (`SourcePhaseId`). Mover
  una historia de épica mueve sus minutos y no el estimado. Una épica creada en el proyecto no tiene estimado.

### 2.4 Cómo cuadra con Rentabilidad (CA-3)

- `loggedMinutes` del proyecto = `minutes` − `outOfScope.minutes` = suma de `byPhase[].minutes`.
- `loggedMinutes` y `estimatedMinutes` de una épica son los de su fila de `byPhase`: misma historia, misma épica, misma fase.

Dos diferencias de regla, a propósito:

1. **`minutes` de Rentabilidad incluye lo fuera del alcance** porque mide costo; el consumo no, porque esas horas no se estimaron.
2. **El estimado del proyecto puede diferir en minutos de la suma de `byPhase[].estimatedMinutes`:** cada fila ya viene redondeada y el total redondea
   una sola vez (regla de la tarjeta 779). Rentabilidad no muestra un estimado total.

### 2.5 Piezas

**Domain (`P.Domain`)**

- `HoursConsumption.cs`, nuevo: `enum HoursStatus { OnTrack, AtRisk, Over }` (el orden es el de gravedad y se compara) y
  `sealed record HoursConsumption(int LoggedMinutes, int? EstimatedMinutes)` con `HoursStatus? Status`. Es el único sitio de la regla.
- `QuotedItem.MinutesOf(IEnumerable<QuotedItem> items) : int`, estático, sobre `QuotedEstimate.MinutesOf`. Lo llaman la épica, el proyecto y
  `ProjectProfitabilityCalculator`, que suelta su `EstimatedMinutesOf` privado.
- `QuotedScope.EstimatedMinutes() : int`: `IncludedPhases` más `Items`. Método y no propiedad, para no entrar al `jsonb`.
- `Project.HoursOf(IReadOnlyDictionary<Guid, int> loggedByStory) : HoursConsumption` y
  `Project.HoursOf(ProjectEpic epic, IReadOnlyDictionary<Guid, int> loggedByStory) : HoursConsumption`.
- `ProjectHoursNotice.cs`, nuevo: el estado del aviso, fuera del agregado. `ProjectId`, `TenantId`, `Level` (`HoursStatus`), `Sent` (`int`),
  `UpdatedAt`; `static Start(Guid tenantId, Guid projectId, DateTimeOffset now)` nace en `OnTrack` y 0;
  `bool Observe(HoursStatus current, DateTimeOffset now)` deja `Level` en `current` y devuelve `true`, subiendo `Sent`, sólo si `current` es mayor que
  el nivel anterior.

**Application (`P.Application`)**

- `ProjectHours.cs`, nuevo: `ProjectHoursWriter`, el servicio que guarda y avisa (§2.6), y `ProjectHoursFacts(string Name, Guid ResponsibleMemberId,
  QuotedScope? Scope)`.
- Puertos en `ProjectsPorts.cs`:
  - `ITimeEntryRepository.SumInScopeMinutesByProjectAsync(Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken)`:
    `IReadOnlyDictionary<Guid, int>`, una consulta agrupada; sin ids no consulta.
  - `IProjectRepository.FindHoursFactsAsync(Guid tenantId, Guid projectId, CancellationToken)`: `ProjectHoursFacts?`, sin seguimiento.
  - `IProjectHoursNoticeRepository`: `FindAsync(tenantId, projectId, ct)` con seguimiento y `Add`.
  - `IProjectHoursEventPublisher.PublishThresholdReached(…)`.
  - `IProjectsUnitOfWork.LockHoursAsync(Guid tenantId, Guid projectId, CancellationToken)`; exige transacción abierta.
  - `ProjectListRow` gana `QuotedScope? QuotedScope` al final.
- `ProjectListItemDto`, `ProjectBoardDto` y `ProjectEpicDto` ganan los tres campos, con el motivo BFF en el comentario: la pantalla no tiene la foto del
  alcance ni debe repetir los umbrales.
- `ListProjectsQuery` gana `string? HoursStatus`. Es texto, como `waitingAdvance`, para responder 422 y no el 400 del binding.
- `ProjectsEventNames.HoursThresholdReached = "projects.hours.threshold-reached.v1"`.

**Infrastructure (`P.Infrastructure`)**: `ProjectHoursNoticeRepository`, `ProjectHoursEventPublisher`, `ProjectHoursLock` (la clave y el SQL del candado),
las consultas nuevas, el mapeo y la migración.

**Notifications**: los dos `InAppNotificationKind` al final, sus claves en `InAppNotificationMapper`, `ProjectHoursEvents.ThresholdReached` y una rama más
en `ProjectsInAppConsumer`.

### 2.6 El aviso: dónde se guarda y cómo se serializa (CA-1)

**Tabla `projects.project_hours_notices`**, una fila por proyecto:

| Columna | Tipo |
| --- | --- |
| `project_id` | `uuid`, llave primaria, FK a `projects.projects`, `CASCADE` (el purgador de un pod viejo no conoce la tabla y borra los proyectos) |
| `tenant_id` | `uuid` |
| `level` | `varchar(16)`, por nombre |
| `sent` | `integer`, cuántos avisos han salido |
| `updated_at` | `timestamptz` |

Sin fila es `OnTrack` con 0 avisos. No va en `projects`: subiría la versión del tablero, y quien registra tiempo chocaría con quien mueve historias (la
misma razón de `project_advance_waivers`). La fila nace cuando el nivel deja de ser `OnTrack` y se escribe sólo cuando cambia.

`ProjectHoursWriter.SaveAsync(Guid tenantId, Guid projectId, DateTimeOffset now, CancellationToken ct)`, en este orden:

1. `BeginTransactionAsync`.
2. `SaveChangesAsync`: el registro (o la fase) y su auditoría.
3. `LockHoursAsync`: `pg_advisory_xact_lock` de la clave `projects.hours:{tenant:N}:{project:N}`.
4. **Ya con el candado**, en sentencias aparte: `FindHoursFactsAsync` y `SumInScopeMinutesByProjectAsync`.
5. Sin estimado, sigue al paso 7. Con él, lee la fila del aviso y llama a `Observe`.
6. Si cruzó, agrega el evento al outbox. Si el nivel cambió, `SaveChangesAsync`.
7. `CommitAsync`.

Por qué así:

- **Leer antes del candado pierde el aviso:** con dos registros a la vez que sólo juntos cruzan, cada uno suma lo suyo y ninguno avisa. Con el candado,
  el segundo espera el commit del primero y, en `READ COMMITTED`, su suma lo incluye. Dos que cruzan por separado dejan un aviso: el segundo ya ve el
  nivel guardado.
- **El estimado se relee bajo el candado** y no se toma del `Project` cargado, que puede ser anterior a una fase agregada en paralelo.
- **No hay interbloqueo:** es siempre el último candado que se toma; después sólo se escriben la fila del aviso y el outbox.
- **R-3:** pasar el estimado nunca rechaza un registro; no hay código de error nuevo. El aviso va en la misma transacción que las horas, como todo outbox
  del repo; lo que espera el segundo registro es lo que tarda una suma. La campana se escribe aparte, cuando Notifications lee el evento.

Transiciones, con el nivel guardado y el de ahora:

| De | A | Qué pasa |
| --- | --- | --- |
| `OnTrack` | `AtRisk` | Avisa `ProjectHoursAtRisk` |
| `AtRisk` | `Over` | Avisa `ProjectHoursOver` |
| `OnTrack` | `Over` | Avisa sólo `ProjectHoursOver` (R-2) |
| `Over` | `AtRisk` | No avisa: bajar no es cruzar. Si vuelve a `Over`, avisa |
| cualquiera | `OnTrack` | No avisa. Cruzar después vuelve a avisar |
| igual | igual | Nada, ni escribe |

**Evento** `projects.hours.threshold-reached.v1`, `correlation_id` = id del proyecto:
`{ tenantId, projectId, projectName, responsibleMemberId, status, loggedMinutes, estimatedMinutes, notice, occurredAt }`. `status` es `AtRisk` u `Over`;
`notice` es `Sent` después de subir. Sin dinero.

**Campana:** una entrada para `responsibleMemberId`, `resourceId` = id del proyecto y clave `project-hours:{projectId}:{notice}`. El número la distingue
entre cruces, y un evento republicado trae el mismo y no duplica. `data` lleva las cuatro claves del contrato, con las cifras de ese momento. Le llega
también si fue el responsable quien registró las horas. Un `status` desconocido lanza, no se ignora. El aviso no se resuelve solo.

**Sin responsable no ocurre** (§2.1). Si su membresía está inactiva, la entrada se crea igual, como la del cronómetro largo; no se busca un reemplazo
porque el contrato sólo nombra al responsable.

### 2.7 Todos los caminos que cambian minutos o estimado

| Camino | Handler | Qué hace |
| --- | --- | --- |
| Registrar a mano | `LogTimeEntryHandler` | `ProjectHoursWriter.SaveAsync` |
| Editar un registro | `UpdateTimeEntryHandler` | Lo llama si cambió `Minutes`; si sólo cambió fecha o nota, guarda como hoy |
| Borrar un registro | `DeleteTimeEntryHandler` | Lo llama; puede bajar el nivel |
| Detener el cronómetro | `StopMyTimerHandler` | Lo llama con `entry.ProjectId`, también con el proyecto pausado |
| Arrancar otro cronómetro | `StartStoryTimerHandler` | Si detuvo uno, lo llama con el proyecto **del que detuvo**, que puede ser otro; si no, guarda como hoy |
| Agregar una fase opcional | `AddProjectOptionalPhaseHandler` | Lo llama: sube el estimado y puede bajar el nivel |

No lo llaman, porque no cambian la suma del proyecto: mover o editar una historia (cambiar de épica sólo mueve minutos entre épicas), agregar una historia
(nace sin horas), borrarla (con tiempo es 422), pausar, apartar horas del cobro, y crear, confirmar o anular cobros. Crear el proyecto empieza en 0. El
purgador de la empresa borra la fila.

Todos usan la hora que el handler ya tiene (`calendar.UtcNow` o `clock.UtcNow`). `ComposeAsync` sigue después del commit.

### 2.8 La lista sin una consulta por proyecto (CA-2)

1. `ListAsync` trae las filas con su `quoted_scope`, en la misma consulta.
2. `SumInScopeMinutesByProjectAsync` suma todos los proyectos listados en una consulta (registros unidos a historias, `OutOfScope` falso, agrupado por
   proyecto).
3. El handler arma `HoursConsumption` por fila y filtra en memoria, junto a `waitingAdvance`, antes de pedir los nombres.

La lista no pagina, así que el filtro ve todos los proyectos y la cantidad de `items` es la correcta. Si algún día pagina, este filtro obliga a llevar el
estimado a la base.

El tablero no suma consultas: usa `SumMinutesByStoryAsync`, que ya pide, y las historias cargadas.

### 2.9 Migración y despliegue

`AddProjectHoursNotices` (Projects): un `CreateTable`. El `Up` no borra, no altera y no corre SQL; el `Down` quita la tabla.

- **Proyectos existentes:** los campos salen bien desde la primera lectura. No se siembran niveles, así que uno que ya está en `AtRisk` u `Over` avisa una
  vez, la próxima vez que cambien sus minutos o su estimado, aunque ese cambio baje las horas. No sale una ráfaga en el despliegue.
- **Pod viejo:** registra tiempo sin evaluar. El nivel no se daña: la siguiente escritura en un pod nuevo suma todo y avisa.
- **Campana en un pod viejo:** no sabe leer una fila con un `kind` nuevo y la lista de ese miembro falla ahí hasta que se retire, igual que con
  `ProjectCutReady`. También en un rollback posterior al primer aviso.

**Cruce con `feat/project-schedule-782`.** Esa rama agrega `start_date` a `project_stories` (`AddStoryStartDate`). Las dos tocan `ProjectsDbContext`,
`ProjectsDbContextModelSnapshot`, `ProjectsPorts`, `ProjectsEndpoints`, `ProjectsRegistration`, `ProjectsTestDoubles`, `ProjectsMigrationTests`,
`ProjectsTenantDataPurgerTests`, el README y `projects.md`. Para que el merge sea sencillo, acá todo es una tabla y archivos nuevos: ninguna columna en
`project_stories`, ni cambios en `ProjectStory.cs` o `ProjectStories.cs`. La que mergee segunda trae `develop`, **borra su migración, deja el snapshot de
`develop` y la vuelve a generar** con el mismo nombre; el snapshot no se resuelve a mano.

### 2.10 Desviaciones del contrato

1. **La lista trae el consumo por proyecto, no por épica.** La tarjeta dice «por proyecto y por épica» de las dos rutas, pero la fila de la lista no tiene
   épicas, sólo `epicsTotal`. Por épica sale en el tablero.
2. **El 100 % exacto es `AtRisk` y no avisa `ProjectHoursOver`.** El título dice «al 100 %» y el contrato, «por encima del 100 %»: manda el contrato.

### 2.11 Decisiones tomadas

Decisión tomada: el consumo por épica sale sólo en el tablero y la lista lo trae por proyecto; alternativa: agregar un arreglo de épicas a cada fila de la lista; se deshace con: un campo aditivo en `ProjectListItemDto`.

Decisión tomada: el aviso se decide en la transacción que guarda las horas, bajo un candado por proyecto; alternativa: un worker que recorra los proyectos, con retraso y una pasada constante por todas las empresas; se deshace con: volver los seis handlers a `SaveChangesAsync` y mover `ProjectHoursWriter` a un worker.

Decisión tomada: el estado del aviso vive en `project_hours_notices`, fuera de `projects`; alternativa: columnas en `projects`, que chocan con la versión del tablero; se deshace con: revertir el commit y el `Down`, que quita la tabla.

Decisión tomada: un proyecto que ya pasó un umbral antes del despliegue avisa una vez en su siguiente cambio de horas; alternativa: sembrar el nivel en la migración para callarlo, repitiendo en SQL la regla del estimado; se deshace con: guardar la primera observación sin publicar.

Decisión tomada: bajar de `Over` a `AtRisk` no avisa; alternativa: mandar `ProjectHoursAtRisk` al bajar; se deshace con: cambiar la comparación de `ProjectHoursNotice.Observe`.

Decisión tomada: el estimado de la lista se calcula de `quoted_scope` al leer; alternativa: una columna `estimated_minutes`, que hay que rellenar y mantener; se deshace con: cambiar la proyección de `ProjectRepository.ListAsync`.

Decisión tomada: un solo evento con `status`; alternativa: un evento por umbral; se deshace con: dos nombres en `ProjectsEventNames` y en `ProjectHoursEvents`.

Decisión tomada: el responsable recibe el aviso aunque haya registrado él las horas; alternativa: omitirlo, como al pasar un alcance a precio; se deshace con: una condición en `ProjectsInAppConsumer` y el autor en el evento.

### 2.12 Descartadas

- **El camino corto:** sumar y publicar en `LogTimeEntryHandler` sin candado ni estado. Duplica o pierde avisos y olvida los otros cinco caminos.
- Avisar en un `try/catch` que trague el error para «no bloquear»: pierde el aviso sin rastro.
- La unicidad de la clave de la campana como única defensa: evita el duplicado, no el aviso perdido, y no deja volver a avisar.
- `FOR UPDATE` sobre la fila del proyecto: frenaría el tablero mientras alguien registra horas.
- Sumar los `estimatedMinutes` de las historias, o convertir a minutos en SQL: cambia el redondeo o repite la regla.
- Usar `ProjectProfitabilityCalculator` para el consumo: necesita tarifas y costos, detrás de `projects.billing.manage`.

### 2.13 Lo que no cambia

Rutas, permisos, `version`, `If-Match`, códigos de error, las respuestas de registrar tiempo y del cronómetro, y las cifras de Rentabilidad. Sin
configuración, sin worker y sin referencias nuevas entre módulos.

## 3. Código a imitar

| Pieza | Archivo que ya lo hace |
| --- | --- |
| `HoursConsumption`, regla pura | `P.Domain/ProjectStory.cs`, `IsOverEstimate` |
| `QuotedItem.MinutesOf`, `QuotedScope.EstimatedMinutes` | `P.Domain/QuotedScope.cs`, `QuotedEstimate.MinutesOf` |
| Minutos y estimado por épica | `P.Domain/ProjectProfitability.cs`, `PhasesOf` y `PhaseOf` |
| `ProjectHoursNotice`, fila por proyecto fuera del agregado | `P.Domain/ProjectAdvanceWaiver.cs` |
| Su repositorio | `P.Infrastructure/Persistence/ProjectAdvanceWaiverRepository.cs` |
| `ProjectHoursWriter`: transacción, candado y después leer | `P.Application/ProjectCharges.cs`, `ProjectChargeWriter` |
| `ProjectHoursLock` | `src/BuildingBlocks/BuildingBlocks.Infrastructure/ProjectChargeInvoiceLock.cs` |
| `LockHoursAsync` | `P.Infrastructure/Persistence/ProjectsUnitOfWork.cs`, `LockChargeInvoicingAsync` |
| `ProjectHoursEventPublisher` | `P.Infrastructure/ProjectChargeEventPublisher.cs` |
| Suma agrupada en una consulta | `P.Infrastructure/Persistence/ProjectsRepositories.cs`, `SumMinutesByStoryAsync` |
| Filtro en memoria y 422 con el campo | `P.Application/ProjectReads.cs`, `ParseStatus` y `waitingFilter` |
| Aviso a un solo miembro | `N.Infrastructure/InApp/ProjectsInAppConsumer.cs`, `BuildTimerRunningLong` |
| Nombre del evento en Notifications y su paridad | `N.Application/ProjectCutEvents.cs` y `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectCutEventParityTests.cs` |
| Prueba de la campana | `NT.IntegrationTests/InAppProjectCutReadyTests.cs` |
| Prueba de consultas constantes | `T.UnitTests/ProjectReadsHandlerTests.cs`, `TheBoardAsksTheSameNumberOfQueriesForAnySize` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Reglas duras»: el `Up` nunca borra; TDD con RED y GREEN literales; no inventar.
- `CLAUDE.md`, «Convenciones del backend»: backend for frontend con el motivo en el DTO, 403 y nunca 404 entre empresas, `tenantId` en todo método de
  repositorio, outbox y auditoría en la misma transacción, errores de base traducidos en Infrastructure.
- `CLAUDE.md`, «Gotchas generales»: `.cs` con la herramienta de edición; rutas absolutas del worktree.
- `CLAUDE.md`, «Verificación» y «Ejecución de planes: por bloques».
- `.claude/rules/projects.md`: el tablero no muestra dinero; `IProjectsBillingPlanSource` sólo lo lee `ProjectBillingPlanReader`; las horas se vuelven
  minutos sólo en `QuotedEstimate.MinutesOf`; el total no se saca sumando historias; el candado va antes de leer.
- `.claude/rules/build-y-despliegue.md`: expand/contract y migraciones con el factory de diseño.
- `.claude/rules/pruebas-y-entorno-local.md`: lo nuevo en unitarias; integración sólo para HTTP o base; host propio si la prueba mira el outbox o cambia
  el reloj.
- `.claude/rules/sql-entre-modulos.md` no aplica: ningún SQL cruza módulos. `.claude/rules/infra-valkey-sesiones.md` tampoco: no hay caché ni Valkey.

## 5. Archivos

**Crear en `src`**

- `P.Domain/HoursConsumption.cs`: `HoursStatus` y la regla de los umbrales.
- `P.Domain/ProjectHoursNotice.cs`: el nivel avisado y cuándo se vuelve a avisar.
- `P.Application/ProjectHours.cs`: `ProjectHoursFacts` y `ProjectHoursWriter`.
- `P.Infrastructure/Persistence/ProjectHoursNoticeRepository.cs`: lee y agrega la fila.
- `P.Infrastructure/Persistence/ProjectHoursLock.cs`: la clave y el SQL del candado.
- `P.Infrastructure/ProjectHoursEventPublisher.cs`: escribe el evento en el outbox.
- `P.Infrastructure/Persistence/Migrations/<marca>_AddProjectHoursNotices.cs` y su `.Designer.cs`: la tabla.
- `N.Application/ProjectHoursEvents.cs`: el nombre del evento que lee Notifications.

**Modificar en `src`**

- `P.Domain/QuotedScope.cs`: `QuotedItem.MinutesOf` y `QuotedScope.EstimatedMinutes`.
- `P.Domain/Project.cs`: los dos `HoursOf`.
- `P.Domain/ProjectProfitability.cs`: usa `QuotedItem.MinutesOf`; sus cifras no cambian.
- `P.Application/ProjectsPorts.cs`: los puertos y `ProjectListRow`.
- `P.Application/ProjectBoardDtos.cs`: los campos y su motivo.
- `P.Application/ProjectReads.cs`: la lista, su filtro y el tablero.
- `P.Application/ProjectTimeEntries.cs`: registrar, editar y borrar guardan por `ProjectHoursWriter`.
- `P.Application/ProjectTimers.cs`: detener y arrancar.
- `P.Application/ProjectOptionalPhases.cs`: agregar la fase.
- `P.Application/ProjectsEventNames.cs`: el evento y su cuerpo.
- `P.Api/ProjectsEndpoints.cs`: el parámetro `hoursStatus` de la lista.
- `P.Infrastructure/Persistence/ProjectsRepositories.cs`: `ListAsync`, `FindHoursFactsAsync` y `SumInScopeMinutesByProjectAsync`.
- `P.Infrastructure/Persistence/ProjectsUnitOfWork.cs`: `LockHoursAsync`.
- `P.Infrastructure/Persistence/ProjectsDbContext.cs`: la tabla nueva.
- `P.Infrastructure/Persistence/ProjectsTenantDataPurger.cs`: la tabla, antes que `projects`.
- `P.Infrastructure/Persistence/Migrations/ProjectsDbContextModelSnapshot.cs`: lo regenera la herramienta.
- `P.Infrastructure/ProjectsInfrastructureExtensions.cs`: el repositorio y el publicador.
- `src/Bootstrapper/Registration/ProjectsRegistration.cs`: `ProjectHoursWriter`.
- `N.Domain/InAppNotificationKind.cs`: `ProjectHoursAtRisk` y `ProjectHoursOver`, al final.
- `N.Application/InApp/InAppNotificationMapper.cs`: las cuatro claves de los dos tipos.
- `N.Infrastructure/InApp/ProjectsInAppConsumer.cs`: el evento nuevo y su entrada.

**Crear en pruebas**

- `T.UnitTests/HoursConsumptionTests.cs`: umbrales.
- `T.UnitTests/ProjectHoursNoticeTests.cs`: transiciones.
- `T.UnitTests/ProjectHoursWriterTests.cs`: cuándo publica y qué lleva.
- `T.IntegrationTests/ProjectHoursPersistenceTests.cs`: suma, candado y concurrencia.
- `T.IntegrationTests/ProjectHoursApiTests.cs`: contrato, filtro, caminos y cuadre con Rentabilidad.
- `NT.IntegrationTests/InAppProjectHoursTests.cs`: la campana del responsable.
- `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectHoursEventParityTests.cs`: el nombre del evento en los dos módulos.

**Modificar en pruebas**

- `T.UnitTests/ProjectsTestDoubles.cs`: los puertos nuevos en los dobles, `FakeProjectHoursNoticeRepository`, `FakeProjectHoursEventPublisher`, un
  ayudante que arma `ProjectHoursWriter` y el contador de la suma nueva.
- `T.UnitTests/ProjectTests.cs`: consumo del proyecto y de la épica.
- `T.UnitTests/ProjectReadsHandlerTests.cs`: lista, filtro, tablero y consultas constantes.
- `T.UnitTests/ProjectTimeEntriesHandlerTests.cs`, `ProjectTimerHandlerTests.cs` y `AddProjectOptionalPhaseHandlerTests.cs`: el constructor nuevo y el
  camino que avisa.
- `T.UnitTests/ListProjectsValidatorTests.cs` y `ProjectAdvanceHandlerTests.cs`: sólo el constructor y la consulta nuevos.
- `T.IntegrationTests/ProjectsMigrationTests.cs`: el `Up`.
- `T.IntegrationTests/ProjectsTenantDataPurgerTests.cs`: siembra una fila de la tabla nueva.
- `NT.UnitTests/InAppProjectsKindsTests.cs`: las cuatro claves.

**Documentos**

- `README.md`: las filas `GET /?status=&q=` y `GET /{id}`, y una sección «Proyectos (consumo de horas)» después de la del aviso del cronómetro, con
  umbrales, evento, campana, migración y despliegue.
- `.claude/rules/projects.md`: una viñeta (paso 9).

`docs/estado.md` y `docs/glosario.md` no se tocan en la rama.

## 6. Pasos

Cada paso deja su commit, con RED y GREEN literales. Si el fallo esperado es de compilación, el RED es la salida del build. Filtro:
`dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>"`. Los esperados son literales, nunca calculados con el código que se prueba.

El seed (`ProjectsQuotationSeed`) tiene 8 h por ítem: «Descubrimiento» (`HU-1`, `HU-2`) 960, «App móvil» (`HU-3`) 480 y un ítem suelto (`HU-4`) 480: 1920.
Con «Integraciones» (`HU-5`), 2400.

### Bloque A: la regla y las lecturas

1. **Los umbrales.** `HoursConsumptionTests.TheStatusFollowsTheThresholds`, teoría con las siete filas de §2.3 y (`2000000000`, `2000000000`) →
   `AtRisk`, que desborda en `int`.
   Cambio: `HoursConsumption.cs`.
2. **Proyecto y épica (CA-3).** En `ProjectTests`:
   - `TheProjectHoursCountOnlyTheScope`: 60 en `HU-1`, 15 en `HU-4` y 600 en una agregada dan 75 contra 1920; después de `AddOptionalPhase`, 75 contra
     2400.
   - `TheProjectEstimateIsRoundedOnce`: dos fases con un ítem de 0,01 h cada una dan 1 en el proyecto y 1 en cada épica.
   - `AnEpicComparesItsStoriesOfTodayWithItsPhase`: con 60 en `HU-1` y 30 en `HU-2`, «Descubrimiento» da 90 contra 960; al pasar `HU-2` a «App móvil», 60
     contra 960 y 30 contra 480. Una épica de `AddEpic` da estimado `null`.
   - `ABlankProjectCountsEveryStoryAndHasNoEstimate`: 45 minutos, estimado y estado `null`.

   Cambio: `QuotedItem.MinutesOf`, `QuotedScope.EstimatedMinutes`, los `HoursOf` y el calculador. `ProjectProfitabilityCalculatorTests` sigue en verde
   **sin tocarla**, y el viaje de ida y vuelta de `QuotedScope` no gana propiedades.
3. **El tablero.** `ProjectReadsHandlerTests.TheBoardCarriesTheHoursOfTheProjectAndEachEpic`: con 1440 en `HU-1` sale 1440, 1920 y `AtRisk` en la raíz, y
   1440, 960 y `Over` en «Descubrimiento»; una épica agregada sale con 0, `null` y `null`.
   `TheBoardAsksTheSameNumberOfQueriesForAnySize` sigue en verde sin tocarla.
   Cambio: `ProjectBoardDto`, `ProjectEpicDto` y el composer.
4. **La lista y el filtro (CA-2).**
   - `ProjectHoursPersistenceTests.TheScopeSumIsPerProjectAndSkipsWhatIsOutOfScope`: 30 y 45 en el alcance y 99 fuera dan 75; otro proyecto da su propia
     cifra; con otra empresa, vacío; sin ids, vacío.
   - `ProjectReadsHandlerTests.TheListCarriesTheHoursOfEachProject`: 1440 contra 1920 `AtRisk`, y uno en blanco con 45, `null`, `null`.
   - `TheListFiltersByHoursStatus`, teoría (`AtRisk`, `atrisk`, `Over`, `OnTrack`, vacío), con un proyecto de cada estado y uno en blanco: salen sólo los
     suyos; vacío trae los cuatro. Combinado con `status=Paused` sale la intersección.
   - `AnUnknownHoursStatusIsRejectedOnItsField`, teoría (`Late`, `1`): `ValidationException` con la única clave `hoursStatus`.
   - `TheListAsksForTheHoursOnceForAnySize`: con 1 y con 40 proyectos, una sola suma. De caracterización: su RED se ve rompiéndola un momento.

   Cambio: `ProjectListRow`, `SumInScopeMinutesByProjectAsync`, `ProjectListItemDto`, el handler y el parámetro del endpoint. `ParseStatus` se vuelve
   genérico y lo usan los dos filtros.

### Bloque B: el aviso

5. **Las transiciones (R-1, R-2).** `ProjectHoursNoticeTests.ItCrossesOnlyUpwards`, teoría con las filas de §2.6: qué devuelve `Observe`, `Level` y `Sent`.
   Además la secuencia `AtRisk`, `Over`, `AtRisk`, `Over` avisa en la primera, la segunda y la cuarta, y termina con `Sent` 3.
   `ProjectsMigrationTests.TheHoursNoticesUpOnlyCreatesItsTable`: el `Up` es un solo `CreateTableOperation`, `projects.project_hours_notices`.
   `ProjectsTenantDataPurgerTests` siembra la fila y sigue comprobando que no queda nada.
   Cambio: `ProjectHoursNotice`, repositorio, mapeo, purgador y migración, en el mismo commit:

   ```powershell
   dotnet ef migrations add AddProjectHoursNotices --project src/Modules/Projects/Modules.Projects.Infrastructure --context ProjectsDbContext -o Persistence/Migrations
   ```
6. **Guardar y avisar (CA-1, R-1, R-2).** `ProjectHoursWriterTests`, con los dobles de los puertos:
   - `ReachingAThresholdPublishesItOnce`: con 1440 publica `AtRisk`, 1440, 1920, `notice` 1 y el responsable; con 1500 no publica otro.
   - `JumpingBothThresholdsPublishesOnlyOver`: de 0 a 1921, un evento `Over`.
   - `GoingDownIsSilentAndCrossingAgainNotifies`: 1440, 1439, 1440 da dos eventos, `notice` 1 y 2.
   - `WithoutAnEstimateNothingIsPublished`: un proyecto en blanco con 5000 no publica ni crea fila, y sí confirma la transacción.
   - `TheEstimateIsTheOneSavedUnderTheLock`: `OnHoursLock`, el gancho del doble (calco de `OnChargeLock`), agrega la fase; con 1440 contra 2400 no
     publica.

   En `ProjectHoursPersistenceTests`:
   - `TwoEntriesThatOnlyTogetherCrossNotifyOnce`: la primera transacción guarda 700, toma el candado y queda abierta; la segunda guarda 740 por
     `ProjectHoursWriter` y queda esperando (se comprueba en `pg_locks`); al confirmar la primera hay un solo evento, con 1440. Su RED: leer antes del
     candado, o quitarlo, no deja ninguno.
   - `TheHoursLockNeedsATransaction`: `InvalidOperationException`.

   Cambio: puertos, `ProjectHoursWriter`, `ProjectHoursLock`, `LockHoursAsync`, `FindHoursFactsAsync`, el publicador y los registros.
7. **Los seis caminos (R-3).** Pruebas de handler, cada una mira el evento publicado o su ausencia:
   - `ProjectTimeEntriesHandlerTests`: `LoggingTimeThatCrossesAThresholdNotifies`; `EditingTheMinutesUpNotifies`, y cambiar sólo la nota no abre
     transacción; `DeletingAnEntryLowersTheLevel`, y volver a registrar avisa otra vez.
   - `ProjectTimerHandlerTests`: `StoppingATimerThatCrossesNotifies`, con el proyecto pausado; `StartingElsewhereNotifiesTheProjectOfTheStoppedTimer`: el
     evento es del proyecto anterior; arrancar sin otro corriendo no publica.
   - `AddProjectOptionalPhaseHandlerTests.AddingThePhaseLowersTheLevelInSilence`: con 1921 baja de `Over` a `AtRisk` sin evento, y llegar a 2401 avisa
     `Over`.

   Cambio: los handlers. Las pruebas que ya cuentan guardados siguen valiendo: sin cambio de nivel hay un solo `SaveChangesAsync`.

### Bloque C: la campana y el contrato

8. **La campana.**
   - `ProjectHoursEventParityTests`: los dos nombres son `projects.hours.threshold-reached.v1`.
   - `InAppProjectsKindsTests.HoursNoticesServeOnlyTheirFourKeys`, teoría con los dos tipos: `estimatedMinutes`, `loggedMinutes`, `projectId` y
     `projectName`; un `amount` guardado no sale.
   - `InAppProjectHoursTests.TheResponsibleGetsOneEntryPerNotice`: `AtRisk` con `notice` 1 deja una entrada `ProjectHoursAtRisk` sólo para el responsable,
     con clave `project-hours:{projectId}:1`; el mismo cuerpo en otro mensaje no agrega nada; `Over` con `notice` 2 y `Over` con `notice` 3 dejan dos
     `ProjectHoursOver`.

   Cambio: los tipos, el mapper, `ProjectHoursEvents` y el consumidor.
9. **El contrato por HTTP (CA-1, CA-3, R-1, R-3, R-4).** `ProjectHoursApiTests`:
   - `TheHoursMoveWithEveryWriteAndNotifyEachCrossing`, un solo host, leyendo el outbox después de cada paso:

     | Paso | Proyecto | Eventos |
     | --- | --- | --- |
     | `HU-1` con 1439 | 1439 / 1920 `OnTrack` | 0 |
     | `HU-2` con 1 | 1440 / 1920 `AtRisk` | 1, `AtRisk` |
     | Historia agregada con 600 | 1440 / 1920 `AtRisk` | 1 |
     | `HU-3` con 481 | 1921 / 1920 `Over` | 2, `Over` |
     | Fase «Integraciones» | 1921 / 2400 `AtRisk` | 2 |
     | `HU-5` con 480 | 2401 / 2400 `Over` | 3, `Over` |

     Cada registro responde 201. La lista muestra las mismas tres cifras, `?hoursStatus=over` lo trae y `?hoursStatus=OnTrack` no.
     `?hoursStatus=Late` es 422 con la clave `hoursStatus`.
   - `TwoSimultaneousEntriesLeaveOneNotice`: con 1400 registrados, dos `POST` a la vez de 100; los dos son 201 y hay un solo evento `AtRisk`.
   - `TheHoursMatchProfitability`: con `SetUpApprovedWithBillingAsync`, 60 en `HU-1`, 30 en `HU-2`, 15 en `HU-3` y 60 en una agregada. El tablero da 105
     contra 1920, «Descubrimiento» 90 contra 960 y «App móvil» 15 contra 480. Rentabilidad da `minutes` 165, `outOfScope.minutes` 60 y las mismas cifras en
     `byPhase`.

   `TheBoardRoutesStillCarryNoMoney` y `NoResponseCarriesPricesRatesOrAmounts` siguen en verde sin tocarlas (R-4).

   Cierre, en un commit `docs:`: README y la viñeta de `projects.md`, que dice: los umbrales viven sólo en `HoursConsumption`; todo camino que cambie
   minutos dentro del alcance o el estimado guarda por `ProjectHoursWriter`; el candado va antes de sumar y es el último que se toma; el nivel no se
   guarda en `projects`; el cuadre con Rentabilidad y sus dos diferencias.

   Después corren completos `Modules.Projects.UnitTests`, `Modules.Notifications.UnitTests`, `Bootstrapper.UnitTests` y `ArchitectureTests`; de
   integración, `ProjectHoursApiTests`, `ProjectHoursPersistenceTests`, `ProjectTimerApiTests`, `ProjectTimeEntriesApiTests`,
   `ProjectOptionalPhasesApiTests`, `ProjectsMigrationTests`, `ProjectsTenantDataPurgerTests` e `InAppProjectHoursTests`. El gate lo corre la sesión que
   cierra la rama.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 6, 9 |
| CA-2 | 4 |
| CA-3 | 2, 9 |
| R-1, R-2 | 5, 6, 9 |
| R-3 | 7, 9 |
| R-4 | 8, 9 |

## 7. Atajos prohibidos

- Sumar o leer el estimado antes del candado, o usar el `Project` ya cargado para decidir el aviso.
- Avisar sólo al registrar a mano y dejar por fuera editar, borrar, el cronómetro o la fase opcional.
- Evaluar en `StartStoryTimerHandler` el proyecto donde se arranca en vez del proyecto del cronómetro que se detuvo.
- Tragar el error del aviso con un `catch`, o publicarlo después del commit.
- Guardar el nivel, los minutos o el estimado en `projects`, o subir la versión del proyecto al registrar tiempo.
- Repetir los umbrales en el handler, el composer, SQL o el consumidor.
- Una suma por proyecto en la lista, o filtrar `hoursStatus` con `bool`, `Enum.TryParse` o un 400.
- Sacar el estimado del proyecto sumando historias o épicas.
- Leer Rentabilidad, tarifas o `IProjectsBillingPlanSource` para el consumo.
- Sembrar niveles con SQL en la migración, o resolver el snapshot a mano al cruzarse con la 782.
- Usar el id del mensaje, o sólo proyecto y umbral, como clave de la campana.
- Relajar una prueba de dinero o de Rentabilidad para que pase.

## 8. Lo que queda al criterio del implementador

- Los nombres de los ayudantes privados y de prueba, y cómo se arman los 40 proyectos.
- Si las dos lecturas bajo el candado van en un método privado, siempre que sean sentencias posteriores al candado.
- Cómo espera la prueba de concurrencia a que la segunda transacción quede bloqueada, sin pausas de tiempo fijo.
- El texto de los comentarios, del README y de la regla, mientras digan lo de §2.

Risk: medio. Los campos son aditivos y la migración sólo crea una tabla, pero seis escrituras existentes pasan a una transacción con un candado por proyecto. Lo cubren las pruebas de concurrencia y las de tiempo, cronómetro y fases que ya existen.
