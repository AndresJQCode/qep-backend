# 832 - Proyectos: entrega de una fase cuando sus historias cotizadas cambian de fase

- Tarjeta: <https://trello.com/c/df5ufpvM>. Viene de la 802 (<https://trello.com/c/WhKbWaQE>), spec
  [`2026-12-25-project-phase-delivery-802-design.md`](2026-12-25-project-phase-delivery-802-design.md).
- Rama: `fix/phase-delivery-moved-stories-832`, desde `develop` `7ba5f517e`.

En las rutas, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Pedido literal del owner (2026-12-27): «cambiar: lo que me recomiendes». Responde a estas dos recomendaciones, que quedan aprobadas:

1. Que cuenten las historias cotizadas de la fase aunque estén en otra épica (o sin épica): así no se cobra un hito con trabajo pendiente.
2. Una historia sacada de una fase ya entregada puede volver a ella si nació en esa fase y está hecha.

Lo que pasa hoy:

- Una fase tiene A hecha y B abierta. Alguien con `projects.work` pasa B a otra épica o la deja sin épica, la fase se entrega y nace el cobro
  confirmado por el hito entero. `Project.StoriesBlockingDelivery` sólo mira las historias que hoy están en la épica.
- Sacar una historia de su fase entregada se permite, pero devolverla responde 422 `projects.epic.already_delivered`. Si el hito ya se cobró, hay que
  anular el cobro para revertir la entrega y poder devolverla.

Criterios de aceptación:

- (CA-1) Con A hecha y B abierta movida a otra épica (o sin épica), la entrega se rechaza, con una prueba.
- (CA-2) Una historia que salió de una fase entregada vuelve si nació en ella y está hecha; si no, sigue el 422, con pruebas.

Escenarios: ninguno.

Necesidad: https://trello.com/c/l0pZYDbq
Prototipo: no hay.
Evidencia: ninguna

Atajos aprobados por el owner: ninguno. Términos nuevos: ninguno. Se usan los de `docs/glosario.md`: **Entrega de fase** (`PhaseDelivery`), **Fase**,
**Ítem**, **Hito**, **Épica**, **Historia** y **Fuera del alcance cotizado** (`OutOfScope`).

## 2. Diseño

### 2.1 Lo verificado en el código

- **En qué fase nació una historia ya se puede deducir.** `ProjectStory.SourceItemId` guarda el ítem cotizado y no cambia nunca;
  `ProjectEpic.SourcePhaseId` guarda la fase, tampoco cambia, y `QuotedScope` conserva qué ítems tiene cada fase. No hace falta columna ni migración.
- Los ids de fases e ítems son únicos en todo el alcance (`ProjectPlanScope`, `EnsureUnique` con un solo conjunto) y llegan iguales al proyecto
  (`ProjectsFromQuotation`).
- Una fase opcional agregada después (`AddOptionalPhase`) usa los mismos campos: `ProjectEpic.FromPhase` y `ProjectStory.FromItem`. La foto sólo cambia
  en su `Accepted`. Cronograma, línea base y dependencias no tocan ni el ítem de origen ni la épica.
- `OutOfScope` se fija al crear la historia y nadie lo cambia: una historia cotizada nunca queda fuera del alcance.
- Una historia cotizada no se puede borrar: `CanRemoveStory` responde 422 `projects.story.from_quoted_scope`. No hay historias de la fase «perdidas».
- La épica de una historia se escribe sólo en `AddStory`, `AddOptionalPhase`, la creación y `EditStory`. De esos, sólo `AddStory` y `EditStory` pueden
  apuntar a una fase entregada, y los dos pasan por `EnsureEpicAcceptsStory`.
- En un proyecto en blanco no hay `SourceItemId`, `SourcePhaseId` ni `QuotedScope`: no se guarda en qué épica nació una historia.
- `ApiExceptionHandler` manda el mensaje de la excepción de dominio en `detail`.
- El tablero trae todas las historias, pero `ProjectStoryDto` no dice de qué fase nació cada una. Con la regla nueva, la pantalla no puede saber sola
  por qué una fase con todo hecho no ofrece `RecordDelivery`.

### 2.2 Dónde vive

Todo en `Project` (Domain), que ya es dueño de la regla. Los handlers no cambian. Application sólo lleva el motivo al tablero.

```csharp
// Nació en la fase de la épica: su ítem de origen está en esa fase de la foto. Falsa en una épica creada en el proyecto y en un proyecto en blanco.
private bool IsBornIn(ProjectStory story, ProjectEpic epic);

// Las que cuentan para entregarla. La única definición: de aquí salen CanDeliverEpic, el 422 y OpenStoriesOfDelivery.
private List<ProjectStory> StoriesOfDelivery(ProjectEpic epic);

// Las que cuentan y no están hechas, por número; vacía si ya está entregada.
public IReadOnlyList<ProjectStory> OpenStoriesOfDelivery(ProjectEpic epic);

private string? StoriesBlockingDelivery(ProjectEpic epic);   // ya existe

private void EnsureEpicAcceptsStory(Guid? epicId, bool outOfScope, ProjectStory? existing);
```

`IsBornIn` usa `QuotedScope?.Locate(story.SourceItemId)` y compara el id de la fase del ítem con `epic.SourcePhaseId`; falsa si falta cualquiera de los dos.

### 2.3 Qué historias cuentan para entregar

`StoriesOfDelivery`: las que están dentro del alcance **y** (están en la épica **o** nacieron en su fase, estén donde estén). Si no hay ninguna y la épica se
creó en el proyecto (`SourcePhaseId` nulo), cuentan todas las suyas, como hoy. La fase se entrega si hay al menos una y todas están en `Done`.

| Situación | ¿Se entrega? |
| --- | --- |
| A hecha y B abierta, B en otra épica | No (CA-1). Hoy sí |
| A hecha y B abierta, B sin épica | No (CA-1). Hoy sí |
| A y B hechas, B en otra épica o sin épica | Sí |
| A y B hechas, las dos en otra épica, y ésta vacía o sólo con historias de fuera del alcance | Sí: lo cotizado está terminado. Hoy no |
| Las dos en otra épica y abiertas; en ésta, sólo una de fuera hecha | No, como hoy; cambia el mensaje |
| Historia cotizada de otra fase metida aquí y abierta | No, como hoy. Mientras esté abierta detiene las dos fases |
| Historia cotizada suelta (sin fase) metida aquí y abierta | No, como hoy |
| Historia de fuera del alcance abierta, aquí o en otra épica | No la detiene, como hoy |
| Fase opcional agregada | La misma regla |
| Fase de la foto sin ítems y sin historias dentro del alcance | No, como hoy |
| Épica creada en el proyecto, o de un proyecto en blanco | Igual que hoy: sólo cuentan las que están en ella |

Los mensajes de `projects.epic.stories_open` (en inglés, como todos los del dominio, y sin mapa `errors`):

- Hay abiertas: `Stories that count for this delivery are not done: HU-2, HU-5.`, por número y con `ProjectStory.Key`. Nombra también las que están en otra épica.
- Ninguna cuenta, en una fase cotizada: `The quoted phase has no quoted stories to deliver.`, el de hoy.
- Ninguna cuenta, en una épica creada en el proyecto: `The epic has no stories to deliver.`, el de hoy.

### 2.4 Cuándo entra una historia a una fase entregada

| Historia | ¿Entra? |
| --- | --- |
| De fuera del alcance | Sí, como hoy |
| Nació en esa fase y está en `Done` | Sí (CA-2). Hoy no |
| Nació en esa fase y no está en `Done` | No. 422 en `EpicId`: «Esa fase ya se entregó. Termina la historia antes de devolverla.» |
| Nació en otra fase o es un ítem suelto, aunque esté hecha | No. 422 en `EpicId`: «Esa fase ya se entregó.», el de hoy |
| Nueva o existente, en un proyecto en blanco | No, el mismo 422 de hoy |

El código no cambia: `projects.epic.already_delivered`. `EditStory` pasa la historia en `existing` y sólo llama si cambia la épica; `AddStory` pasa `null`.
La columna que vale es la guardada: el `PUT` no cambia la columna. Volver no toca la entrega ni el cobro, y deja la actividad `Edited`, la auditoría y la
versión de cualquier edición. Vale igual para una historia que estaba en otra fase entregada: salir siempre se permite.

**Orden de los errores.** No cambia en ninguna ruta. En el `PUT`: épica que no existe, `already_delivered`, tipo de servicio del agregado. En el `POST` de la
entrega: 409 `already_delivered`, 422 `stories_open` y después la fecha futura.

### 2.5 El tablero explica por qué no se entrega

`allowedActions` sale de `CanDeliverEpic`, así que `RecordDelivery` deja de ofrecerse sola en el caso nuevo. Pero entonces nadie ve el 422: la pantalla
mostraría una fase con todas sus tarjetas hechas y sin botón. Por eso `ProjectEpicDto` gana al final:

```csharp
IReadOnlyList<Guid> DeliveryOpenStoryIds
```

Son los ids de `OpenStoriesOfDelivery`. La pantalla ya tiene esas historias en el mismo tablero, con su clave, título y épica. Viaja siempre, con cualquier
permiso y estado del proyecto (no es dinero ni una acción), y va vacía si la fase está entregada, si nada de lo que cuenta está abierto y también si no cuenta ninguna historia (una épica sin historias, una fase de la foto sin ítems), que no se entrega: si se puede entregar lo dice `allowedActions`, no la lista vacía. Es la regla «backend for frontend» de
`CLAUDE.md`: lo que la pantalla no puede calcular va en un campo, y el motivo se escribe en el DTO. No agrega consultas.

### 2.6 Concurrencia y datos ya guardados

- Editar o mover una historia y entregar suben `Project.Version`, que es el token de concurrencia. Si alguien saca B mientras otro entrega, el segundo
  recibe 412. No hay candado nuevo.
- Una entrega ya registrada con trabajo cotizado pendiente en otra épica se queda como está: no se revierte, no se toca su cobro y no hay migración.
- El estado de la fase en Rentabilidad no cambia. Agrupa por dónde está cada historia y de él depende el margen; puede decir `Done` en una fase que
  todavía no se puede entregar.

### 2.7 Cambios de contrato

No frenan el merge. Van en el comentario de cierre.

| Cambio | Motivo |
| --- | --- |
| `POST …/epics/{epicId}/delivery` responde 422 `projects.epic.stories_open` en casos que hoy entregan | Recomendación 1 |
| El mismo `POST` entrega una fase cuyas historias cotizadas están hechas y todas en otra épica; hoy es 422 | Recomendación 1, por el otro lado |
| `PUT …/stories/{storyId}` acepta un caso que hoy es 422 `projects.epic.already_delivered` | Recomendación 2 |
| `ProjectEpicDto` gana `deliveryOpenStoryIds` (aditivo) | Sin él, la fase «hecha» no se puede entregar y la pantalla no puede decir por qué |
| El `detail` de `stories_open` nombra las historias | Orienta a quien llama a la API |

El frontend necesita saberlo: quien cierra la rama lo cuenta en <https://trello.com/c/56GsornF> o crea la tarjeta `[frontend]`.

### 2.8 Decisiones tomadas

- Decisión tomada: una fase cuyas historias cotizadas están todas hechas se entrega aunque ninguna siga en su épica; alternativa: exigir al menos una dentro; se deshace con: una condición en `StoriesBlockingDelivery`.
- Decisión tomada: una historia cotizada ajena que está dentro de la fase sigue contando, además de las propias; alternativa: contar sólo las que nacieron en la fase; se deshace con: quitar «está en la épica» de `StoriesOfDelivery` cuando hay `SourcePhaseId`.
- Decisión tomada: vuelve cualquier historia que nació en la fase y está hecha, sin mirar si salió antes o después de la entrega; alternativa: guardar cuándo salió, que pide un dato nuevo; se deshace con: quitar la excepción de `EnsureEpicAcceptsStory`.
- Decisión tomada: en un proyecto en blanco no cambia nada, porque no se guarda en qué épica nació una historia; alternativa: una columna con la épica de origen; se deshace con: agregarla en otra tarjeta.
- Decisión tomada: el estado de la fase en Rentabilidad no cambia; alternativa: que `Done` siga la regla de la entrega; se deshace con: un cambio en `ProjectProfitabilityCalculator`.

### 2.9 Alternativas descartadas

- **El camino corto:** prohibir sacar de su fase una historia cotizada abierta. No es lo que aprobó el owner y quita una edición que hoy sirve.
- **Una columna `source_epic_id` en la historia.** Repite lo que ya dicen `SourceItemId` y la foto, y pide migración.
- **Comprobarlo en el handler o en el compositor.** Serían dos reglas; `RecordDelivery` y el 422 podrían no coincidir.
- **Un código de error nuevo.** `stories_open` y `already_delivered` ya dicen lo que pasa.
- **Sólo mejorar el mensaje del 422.** Sin `RecordDelivery`, la pantalla nunca hace la petición que lo trae.
- **Ofrecer `RecordDelivery` aunque responda 422.** Rompe la regla del tablero de no ofrecer lo que va a fallar.

## 3. Código a imitar

| Pieza | Archivo que ya lo hace |
| --- | --- |
| La regla de la entrega y su mensaje | `P.Domain/Project.cs`: `CanDeliverEpic`, `StoriesBlockingDelivery` |
| Buscar la fase de la foto desde una épica | `P.Domain/Project.cs`: `HoursOf(ProjectEpic, …)`; `P.Domain/QuotedScope.cs`: `FindPhase` |
| El 422 con campo | `P.Domain/Project.cs`: `EnsureEpicAcceptsStory` de hoy |
| Una lista de ids de historias en un DTO | `P.Application/ProjectSchedule.cs`: `DependsOnStoryIds` |
| Armar la épica del tablero | `P.Application/ProjectReads.cs`: `ProjectBoardComposer.EpicOf` |
| Pruebas del agregado | `T.UnitTests/ProjectEpicDeliveryTests.cs` |
| Pruebas del handler y del tablero | `T.UnitTests/ProjectEpicDeliveryHandlerTests.cs` y `T.UnitTests/ProjectReadsHandlerTests.cs` (`TheEpicActionsFollowTheirState`) |
| Prueba HTTP | `T.IntegrationTests/ProjectEpicDeliveryApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Reglas duras»: TDD con RED y GREEN literales; no inventar; la autoridad es el código y el documento se corrige.
- `CLAUDE.md`, «Convenciones del backend»: backend for frontend con el motivo en el DTO; ningún status HTTP a mano en un handler.
- `CLAUDE.md`, «Gotchas generales»: los `.cs` se editan con la herramienta de edición, con rutas absolutas del worktree.
- `CLAUDE.md`, «Verificación»: integración filtrada por el nombre de la prueba; el implementador no corre el gate. La excepción temporal de Proyectos no
  incluye la 832.
- `CLAUDE.md`, «Cómo se escriben los mensajes»: español colombiano, tuteando.
- `.claude/rules/projects.md`, «La entrega de una fase y su cobro»: la regla de entrega y la de entrada viven una sola vez, en `Project`.
- No aplica `sql-entre-modulos`: no hay SQL ni columnas nuevas.

## 5. Archivos

Todos se modifican; no se crea ninguno.

- `P.Domain/Project.cs`: `IsBornIn`, `StoriesOfDelivery`, `OpenStoriesOfDelivery`, `StoriesBlockingDelivery`, `EnsureEpicAcceptsStory` y sus dos llamadas, y los
  comentarios de `CanDeliverEpic` y de la regla de entrada.
- `P.Domain/ProjectsErrorCodes.cs`: los comentarios de `EpicStoriesOpen` y `EpicAlreadyDelivered`.
- `P.Application/ProjectBoardDtos.cs`: `ProjectEpicDto.DeliveryOpenStoryIds`, con su motivo.
- `P.Application/ProjectReads.cs`: `EpicOf` lo llena.
- `T.UnitTests/ProjectEpicDeliveryTests.cs`: la regla de entrega y la de entrada.
- `T.UnitTests/ProjectEpicDeliveryHandlerTests.cs`: que la entrega rechazada no cobra.
- `T.UnitTests/ProjectReadsHandlerTests.cs`: el tablero.
- `T.IntegrationTests/ProjectEpicDeliveryApiTests.cs`: el recorrido por HTTP.
- `README.md`: «Entrega de fase», con las dos reglas y el campo nuevo.
- `.claude/rules/projects.md`: la viñeta «La entrega de una fase y su cobro».
- `docs/superpowers/specs/2026-12-25-project-phase-delivery-802-design.md`: una nota en §2.3 que remite a este spec.

`docs/glosario.md` no cambia: ninguna definición queda falsa.

## 6. Pasos

Cada paso es un commit, con la prueba primero.

### Bloque A: el agregado

1. **Cuentan las historias de la fase, estén donde estén (CA-1).** `ProjectEpicDeliveryTests`:
   - `AQuotedStoryMovedOutStillHoldsItsPhase`, teoría con destino «otra épica» y «sin épica»: «Talleres» hecha y «Mapa» abierta y movida. `CanDeliverEpic`
     es `false`, `OpenStoriesOfDelivery` trae sólo «Mapa», y `DeliverEpic` lanza `projects.epic.stories_open` con
     `Stories that count for this delivery are not done: HU-2.`, sin `FieldErrors`, sin mover la versión y con `Delivery` nula. Hecha «Mapa» donde está, se entrega.
   - `APhaseWhoseStoriesAreDoneElsewhereIsDelivered`: las dos en otra épica y hechas, y la fase vacía → se entrega.
   - `AForeignQuotedStoryInsideHoldsBothPhases`: dos fases, todo hecho salvo una de la segunda, que está metida en la primera → ninguna se entrega; al
     terminarla, las dos.
   - `AnAddedOptionalPhaseFollowsTheSameRule`: `AddOptionalPhase`, su historia abierta pasa a otra épica → no se entrega; hecha, sí.
   - `AnOutOfScopeStoryElsewhereDoesNotHoldThePhase`: una de fuera abierta en otra épica y otra sin épica → se entrega.
   - `TheOpenStoriesAreListedByNumber`: con las dos abiertas, una fuera de la épica → en orden de número y el mensaje con `HU-1, HU-2.`; entregada una fase y
     reabierta una historia, `OpenStoriesOfDelivery` es vacía.
   - `WhichStoriesHoldTheDelivery` sigue con sus siete filas y resultados. El caso `QuotedPhaseLeftWithoutQuotedStories` sigue en `false`, ahora porque
     lo cotizado está abierto en otra épica: cámbiale el nombre a `QuotedStoriesOpenElsewhere`.
   - `AQuotedPhaseWithoutQuotedStoriesSaysSo` se arma con una fase de la foto **sin ítems** y una historia de fuera hecha, y conserva su mensaje.

   Cambio: `IsBornIn`, `StoriesOfDelivery`, `OpenStoriesOfDelivery`, `StoriesBlockingDelivery` y los comentarios.

2. **Volver a la fase entregada (CA-2).** `ProjectEpicDeliveryTests`:
   - `ADoneStoryReturnsToTheDeliveredPhaseItWasBornIn`, teoría con origen «otra épica» y «sin épica»: sale después de entregar y vuelve con `EditStory` →
     `[StoryEditField.Epic]`, su `EpicId` es la fase, la versión sube uno, deja una fila `Edited` y la `Delivery` es la misma.
   - `AnOpenStoryDoesNotReturnToItsDeliveredPhase`: sale y pasa a `InProgress` → `projects.epic.already_delivered` con la única clave `EpicId` y «Esa fase ya se
     entregó. Termina la historia antes de devolverla.»; no cambian título, épica ni versión. En `Done`, vuelve.
   - `ADoneStoryOfAnotherPhaseDoesNotEnterADeliveredPhase`: una hecha de otra fase → el mismo código, con «Esa fase ya se entregó.».
   - `ABlankProjectStoryDoesNotReturnToItsDeliveredEpic`: hecha, sale y no vuelve → el mismo 422.
   - `AnInScopeStoryDoesNotMoveIntoADeliveredPhase`: termina la suelta antes de moverla, para que pruebe el origen y no la columna. Sigue en 422.
   - `ABlankProjectRejectsANewStoryInADeliveredEpic` y `ANewStoryInADeliveredPhaseIsOutOfScope` siguen en verde sin tocarlas.

   Cambio: `EnsureEpicAcceptsStory`, sus dos llamadas y los comentarios de `ProjectsErrorCodes`.

3. **No nace el cobro (CA-1).** `ProjectEpicDeliveryHandlerTests.APhaseWithQuotedWorkOpenElsewhereIsNotCharged`: con el hito de «Descubrimiento», «Mapa» reabierta y
   sin épica → `projects.epic.stories_open` y `AssertNothingHappened()`. Es la prueba del dinero: pasa con el cambio del paso 1. Va en el commit de ese paso y
   su RED se toma ahí, junto con las del agregado.

### Bloque B: el tablero, HTTP y documentos

4. **El tablero lo explica.** `ProjectReadsHandlerTests.TheBoardSaysWhichStoriesHoldEachDelivery`, con las fases «Uno», «Dos» y «Tres» y `projects.manage`: la historia de
   «Uno» pasa a `InProgress` y se mueve a «Dos»; «Tres» se entrega y su historia se reabre.
   - «Uno» y «Dos» traen ese id en `DeliveryOpenStoryIds` y no ofrecen `RecordDelivery`; «Tres» trae `[]`.
   - Terminada la historia, «Uno» y «Dos» traen `[]` y `["RecordDelivery"]`.
   - Con sólo `projects.read`, y con el proyecto pausado, los ids son los mismos y las acciones van vacías.

   El RED es de compilación: el campo no existe. Cambio: el DTO, su `<param>` y `EpicOf`.

5. **El recorrido por HTTP.** `ProjectEpicDeliveryApiTests.AQuotedStoryMovedOutHoldsTheDeliveryAndReturnsAfterIt`, sobre `OpenProjectAsync`:
   1. Walter (`projects.work`) deja «Mapa de procesos» sin épica con el `PUT`, versión 1 → 200.
   2. El tablero la trae en `deliveryOpenStoryIds` de «Descubrimiento», aunque ya no está en ella.
   3. La entrega con la versión 2 → 422 `projects.epic.stories_open`; el `detail` nombra su clave y no hay cobros.
   4. `FinishStoriesAsync` y la entrega con la versión 2 → 200, un cobro y `deliveryOpenStoryIds` vacía.
   5. Walter la devuelve con la versión 3 → 200; el tablero la muestra en la fase, con la entrega y un solo cobro.

   Se corre filtrada por su nombre, después de mirar que no haya otra corrida de integración en la máquina. Como el código ya existe, su primera corrida puede ser
   verde: el RED del comportamiento es el de los pasos 1, 2 y 4.

6. **Documentos,** en un commit `docs:`.
   - `README.md`, «Entrega de fase»: cuentan las historias cotizadas de la fase aunque estén en otra épica o sin épica, y las cotizadas que estén en ella; la
     que nació en la fase y está hecha puede volver; y `deliveryOpenStoryIds`. Se corrige «si se quedó sin ellas responde `422`».
   - `.claude/rules/projects.md`: la misma regla en una frase, que `Project.StoriesOfDelivery` es la única definición de cuáles cuentan, que el origen se deduce de
     `SourceItemId` contra la foto y que Rentabilidad no la sigue. Se cita este spec.
   - El spec de la 802: en §2.3, «Corregido por la 832», con el enlace, sobre la tabla de qué historias cuentan y la de «Después de entregar».

   Después corren completos `Modules.Projects.UnitTests` y `ArchitectureTests`, y compilan `src/Api` y `Modules.Projects.IntegrationTests`. El gate lo corre quien cierra
   la rama.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 1, 3, 4, 5 |
| CA-2 | 2, 5 |

## 7. Atajos prohibidos

- Repetir en un handler, en el compositor o en un DTO cuáles historias cuentan o en qué fase nació una.
- Agregar una columna o una migración para guardar la fase de origen.
- Deducir el origen por el nombre de la fase, el título o la actividad de la historia.
- Crear un código de error nuevo, o poner mapa `errors` en `stories_open`.
- Resolver la entrega prohibiendo mover historias, o resolver el regreso quitando `EnsureEpicAcceptsStory` o revirtiendo la entrega por dentro.
- Marcar una historia como fuera del alcance, o cambiar su columna, para que pase la regla.
- Tocar entregas o cobros ya guardados.
- Cambiar los números o los estados de Rentabilidad.
- Borrar o aflojar una prueba de la 802 para que pase: sólo cambian las dos que nombra el paso 1 y la que nombra el paso 2.
- Probar los métodos privados: las pruebas entran por `CanDeliverEpic`, `OpenStoriesOfDelivery`, `DeliverEpic`, `EditStory` y el tablero.

## 8. Lo que queda al criterio del implementador

- Los nombres de los métodos privados y de los ayudantes de prueba, y cómo se arman las fases en ellos.
- Si `StoriesBlockingDelivery` y `OpenStoriesOfDelivery` comparten un paso intermedio, mientras la selección viva una sola vez.
- Si los casos de una teoría van en pruebas separadas, mientras no falte ninguno.
- La redacción de los comentarios, del README, de la viñeta y de la nota, mientras digan lo de §2.

Risk: medio. No hay migración ni SQL. Lo delicado es que la regla decide si nace un cobro confirmado: lo cubren los pasos 1, 3 y 5.
