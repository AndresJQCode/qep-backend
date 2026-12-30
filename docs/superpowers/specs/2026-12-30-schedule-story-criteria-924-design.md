# 924 - Proyectos: criterios por historia y fin de las historias en el cronograma

- Tarjeta: <https://trello.com/c/ew25CQmn>. Clase: compleja, sólo porque suma campos a un contrato.
- Rama: `feature/schedule-criteria-924`, desde `develop` `70d4e52ae`.

En las rutas, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects` (`P.Application/X.cs` es
`src/Modules/Projects/Modules.Projects.Application/X.cs`).

## Qué y por qué

El gráfico del cronograma se rediseña: cada historia muestra su avance y el encabezado dice cuándo termina el proyecto. La respuesta de hoy
no trae ninguno de los dos datos. Se agregan tres campos a `ProjectScheduleDto`, sin ruta, permiso, error ni migración nuevos:

| Campo | Tipo | Qué es |
| --- | --- | --- |
| `stories[].criteriaDone` | `int`, nunca nulo | Criterios de aceptación cumplidos |
| `stories[].criteriaTotal` | `int`, nunca nulo | Criterios de aceptación; `0` si no tiene |
| `storiesEndOn` | fecha o `null` | En la raíz: el último día de las historias, sin los hitos de pago; `null` si ninguna tiene fecha |

Criterios de aceptación, copiados de la tarjeta:

- **CA-1.** Una historia con 3 criterios y 2 cumplidos responde `2` y `3`, en el `GET` y al guardar fechas.
- **CA-2.** Una historia sin criterios responde `0` y `0`.
- **CA-3.** Con un hito de pago posterior a la última historia, `endsOn` es el del hito y `storiesEndOn` el de la historia.
- **CA-4.** Sin historias con fecha, `storiesEndOn` es nulo aunque haya hitos.

Lo que no cambia: `endsOn` sigue contando los hitos de pago; `baseline`, `delayBusinessDays` y los permisos quedan igual.

Necesidad: ninguna

Evidencia: ninguna

## Diseño

Todo va en `Modules.Projects.Application`, en el armador que ya comparten las cuatro rutas. Términos del glosario: **Cronograma**
(`ProjectSchedule`), **Historia** (`ProjectStory`) y **Criterio de aceptación** (`AcceptanceCriterion`). No hay término nuevo.

Verificado en el código:

- **Un solo sitio construye `ProjectScheduleDto` y `ProjectScheduleStoryDto`:** `ProjectScheduleComposer.ComposeAsync`
  (`P.Application/ProjectSchedule.cs`). Ninguna prueba los construye con `new`: sólo los leen, así que agregar parámetros no rompe su compilación.
- **Las cuatro rutas que responden el DTO cargan los criterios,** porque todas parten de `IProjectRepository.FindAsync`, que hace
  `Include(Stories).ThenInclude(Criteria)` (`P.Infrastructure/Persistence/ProjectsRepositories.cs`):

  | Ruta | Handler | Carga |
  | --- | --- | --- |
  | `GET …/schedule` | `GetProjectScheduleHandler` | `FindAsync` |
  | `PUT …/schedule` | `SaveProjectScheduleHandler` | `FindAsync` |
  | `POST …/schedule/baseline` | `SetScheduleBaselineHandler` | `FindAsync` |
  | `PUT …/stories/{storyId}/dependencies` | `SetStoryDependenciesHandler` | `ProjectStoryLoader.LoadForWriteAsync`, que llama a `FindAsync` |

  `suggest` y `preview` responden otros DTO y no cambian.
- **`Project.StoriesEndOn()`** es la mayor fecha entre `StartDate` y `DueDate` de las historias, sin hitos. Una historia que sólo tiene inicio
  también cuenta. Es la misma fecha contra la que se mide el atraso.

Cambios en los dos records, en estas posiciones (el orden de los parámetros es el orden del JSON):

```csharp
public sealed record ProjectScheduleDto(
    long Version, DateOnly Today, DateOnly? StartsOn, DateOnly? EndsOn,
    DateOnly? StoriesEndOn,                       // nuevo
    IReadOnlyList<DateOnly> NonWorkingDays, /* … lo demás igual */);

public sealed record ProjectScheduleStoryDto(
    /* … */ int? EstimatedMinutes,
    int CriteriaDone, int CriteriaTotal,          // nuevos
    bool Overdue, /* … lo demás igual */);
```

En `ComposeAsync`:

- `var storiesEndOn = project.StoriesEndOn();` antes del `return`. Se usa en el campo nuevo y en el `delayBusinessDays` de la raíz, que hoy
  llama a `project.StoriesEndOn()` ahí mismo: una lectura y los dos datos no se pueden separar.
- La lambda de las historias pasa a tener cuerpo, con `var criteria = story.Criteria;` una sola vez (la propiedad ordena y copia la lista en cada
  lectura), y de ahí `criteria.Count(criterion => criterion.Done)` y `criteria.Count`.
- El motivo de cada campo va en el `<summary>` de su record: los conteos, porque el cronograma no trae los criterios y son los mismos del
  tablero, y van los dos y no un porcentaje para distinguir «sin criterios» de «ninguno cumplido»; `storiesEndOn`, porque `endsOn` incluye los
  hitos de pago y no dice cuándo termina el trabajo.

Decisión tomada: los campos nuevos van junto a sus parientes (`storiesEndOn` tras `endsOn`; los conteos entre `estimatedMinutes` y `overdue`, como en `ProjectStoryDto`); alternativa: al final de cada record; se deshace con: mover los parámetros, porque el JSON se lee por nombre; fuente: `ProjectBoardDtos.cs` y las listas de nombres de `ProjectScheduleApiTests`.

Decisión tomada: el conteo se escribe en el composer con la misma expresión de `ProjectReads.StoryOf`; alternativa: extraer propiedades `CriteriaDone` y `CriteriaTotal` a `ProjectStory`, descartada porque la regla ya vive en `AcceptanceCriterion.Done` y contar es una línea, como el conteo de historias hechas de `ProjectScheduleComposer.EpicOf`; se deshace con: extraer las dos propiedades y usarlas en los dos sitios; fuente: `ProjectReads.cs` y `ProjectSchedule.cs`.

Otras alternativas descartadas:

- Un porcentaje calculado: la tarjeta pide los dos conteos.
- Una consulta aparte para contar en SQL: los criterios ya están cargados.
- Recalcular el fin con `ProjectSchedule.RangeOf` en el composer (el camino corto): repetiría la regla de `Project.StoriesEndOn()`.
- Que `endsOn` deje de contar los hitos: cambia un campo que la pantalla ya usa como eje.

## Código a imitar

- Conteos: `ProjectReads.StoryOf`, en `P.Application/ProjectReads.cs`.
- Documentación de los conteos: los `param` `CriteriaDone` y `CriteriaTotal` de `ProjectStoryDto`, en `P.Application/ProjectBoardDtos.cs`.
- Prueba unitaria de los conteos: `TheBoardCarriesTheDueDateEstimateAndCriteriaOfEachStory`, en `T.UnitTests/ProjectReadsHandlerTests.cs`.
- Prueba unitaria con un hito posterior: `APaymentMilestoneDoesNotHideTheDelay`, en `T.UnitTests/ProjectScheduleHandlerTests.cs`.
- Guardar criterios por HTTP: `TheBoardShowsDueDateEstimateCriteriaAndOverdue`, en `T.IntegrationTests/ProjectBoardStoryFieldsApiTests.cs`.
- Escrituras del cronograma por HTTP: `SaveDatesAsync` y `SetBaselineAsync`, en `T.IntegrationTests/ProjectScheduleBaselineApiTests.cs`.

## Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: las APIs son backend for frontend, y el motivo de cada campo se escribe en el DTO.
- `CLAUDE.md` § Reglas duras: TDD con evidencia literal de RED y GREEN; no inventar campos.
- `CLAUDE.md` § Verificación: integración filtrada por el nombre de la prueba; el implementador no corre el gate.
- `.claude/rules/projects.md`: el cronograma no lleva dinero, y el atraso se mide con `Project.StoriesEndOn`, sin los hitos, y no con el
  `endsOn` de la raíz.
- `.claude/rules/pruebas-y-entorno-local.md`: harness y contenedores de integración.

## Archivos

| Archivo | Qué cambia |
| --- | --- |
| `P.Application/ProjectSchedule.cs` | Los tres campos en los records, su motivo en los `<summary>` y su cálculo en `ComposeAsync` |
| `T.UnitTests/ProjectScheduleHandlerTests.cs` | Tres pruebas nuevas del `GET` |
| `T.IntegrationTests/ProjectScheduleApiTests.cs` | Los nombres nuevos en las dos listas exactas de propiedades, y `storiesEndOn` frente a `endsOn` |
| `T.IntegrationTests/ProjectScheduleBaselineApiTests.cs` | Una prueba nueva: las cuatro rutas responden los conteos y `storiesEndOn` |
| `README.md` | La fila `GET /{id}/schedule` de la tabla **Cronograma** |

## Pasos

Las pruebas unitarias corren con
`dotnet test tests/Modules/Projects/Modules.Projects.UnitTests --filter "FullyQualifiedName~ProjectScheduleHandlerTests"`. Las de integración, con
`dotnet test tests/Modules/Projects/Modules.Projects.IntegrationTests --filter "FullyQualifiedName~<Prueba>" -e DOCKER_HOST=npipe://./pipe/kiri`.

1. **Conteos por historia (CA-1 en el `GET`, CA-2).** En `ProjectScheduleHandlerTests`, prueba
   `TheStoriesCarryTheirAcceptanceCriteriaCounts`: `Quoted(Item("Uno"), Item("Dos"))`; a la primera se le ponen tres criterios, dos hechos, con
   `project.EditStory` y `AcceptanceCriterionInput(null, "…", done)` (el ayudante `Schedule` de la clase manda la lista vacía y no sirve para
   esto). Afirma `CriteriaDone` 2 y `CriteriaTotal` 3 en la primera, y 0 y 0 en la segunda. RED: no compila, falta `CriteriaDone`. GREEN: los dos
   campos en `ProjectScheduleStoryDto` y su cálculo.
2. **Fin de las historias (CA-3, CA-4).** En la misma clase, dos pruebas. RED: no compila, falta `StoriesEndOn`. GREEN: el campo en
   `ProjectScheduleDto` y la variable local compartida con el atraso.
   - `TheStoriesEndLeavesOutThePaymentMilestones`: hito por fecha «Cierre» el 31 de marzo de 2027 (`PlansWith`) e historia del 1 al 5 de marzo.
     Afirma `EndsOn` 31 de marzo y `StoriesEndOn` 5 de marzo.
   - `WithoutDatedStoriesTheStoriesEndIsNullEvenWithMilestones`: el mismo hito y una historia sin fechas. Afirma `EndsOn` 31 de marzo y
     `StoriesEndOn` nulo.
3. **Forma del JSON (CA-3 por HTTP).** En `ProjectScheduleApiTests.TheScheduleShowsDatesNonWorkingDaysAndMilestonesWithoutMoney`: agrega
   `"storiesEndOn"` después de `"endsOn"` en la lista de la raíz, y `"criteriaDone"` y `"criteriaTotal"` después de `"estimatedMinutes"` en la de la
   historia. Afirma además `storiesEndOn` `"2027-01-12"`: HU-4 sólo tiene inicio ese día y es la última fecha, mientras `endsOn` sigue en
   `"2027-03-31"`. Edítala antes de los pasos 1 y 2; no hace falta correr su RED con contenedor, porque el fallo esperado ya lo da la compilación
   de esos pasos. Corre en GREEN.
4. **Las cuatro rutas (CA-1 al guardar fechas).** En `ProjectScheduleBaselineApiTests`, prueba
   `EveryScheduleResponseCarriesTheCriteriaCountsAndTheStoriesEnd`, con `OpenedBoard.OpenAsync`:
   - Un cliente `CreateWorkerClient(factory, opened.Setup.Members.Worker)` guarda HU-1 con `PUT opened.StoryUrl("HU-1")`, `If-Match: "1"`, título,
     `epicId = opened.Epics["Descubrimiento"]` y tres criterios, dos con `done = true`. Tiene que ser este cliente: editar una historia pide
     `projects.work` y `CreateManagerMemberClient` no lo tiene.
   - Lina (`CreateManagerMemberClient`) guarda fechas de HU-1 del `2027-03-01` al `2027-03-05` con versión 2 (`SaveDatesAsync`), fija la línea base
     con versión 3 (`SetBaselineAsync`), cambia las dependencias de HU-2 a `[HU-1]` con versión 4
     (`PUT {opened.StoryUrl("HU-2")}/dependencies`, cuerpo `{ dependsOnStoryIds }`) y lee el `GET`.
   - En las cuatro respuestas afirma HU-1 `criteriaDone` 2 y `criteriaTotal` 3, HU-2 0 y 0, y `storiesEndOn` `"2027-03-05"`.

   Es de caracterización: pasa con los pasos 1 y 2 hechos. Protege que ninguna ruta deje de cargar los criterios, algo que las unitarias no ven
   porque su repositorio está en memoria.
5. **README.** En la fila `GET /{id}/schedule`: `storiesEndOn?` después de `endsOn?`; `criteriaDone, criteriaTotal` después de `estimatedMinutes?`; y una
   frase, con «(tarjeta 924)»: los conteos son los del tablero, `0` sin criterios; `storiesEndOn` es el último día de las historias, sin los hitos de
   pago, `null` si ninguna tiene fecha, y es el que se compara contra `baseline.endsOn`. Las filas de las otras tres rutas ya dicen que responden el
   cronograma y no cambian.
6. **Cierre del bloque.** El proyecto unitario de Projects completo, y las clases `ProjectScheduleApiTests` y `ProjectScheduleBaselineApiTests` una vez.

Cobertura: CA-1, pasos 1 y 4; CA-2, pasos 1 y 4; CA-3, pasos 2 y 3; CA-4, paso 2.

## Atajos prohibidos

- Agregar los campos con valor por defecto (`int CriteriaDone = 0`): esconde a quien no los llene.
- Recalcular el fin de las historias en el composer, o cambiar `endsOn`.
- Leer `story.Criteria` dos veces por historia.
- Otra consulta, u otro método de repositorio, para contar.
- Aflojar las listas exactas de propiedades de `ProjectScheduleApiTests` (por ejemplo, con `Contains`).
- Calcular el esperado de una prueba con `project.StoriesEndOn()` o contando `Criteria`: van literales.

## Lo que queda al criterio del implementador

- Los textos de los criterios de prueba, los ayudantes privados de las pruebas y la redacción exacta de los `<summary>`.
- Si las pruebas de los pasos 1 y 2 van en uno o dos commits.
