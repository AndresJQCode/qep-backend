# 779 - Proyectos: fecha objetivo, horas estimadas y criterios de cada historia en el tablero

- Tarjeta: <https://trello.com/c/8IzREyjz>. Rebanada 1 de 4.
- Rama: `feat/project-story-board-779`, desde `develop` `fcd4191b9`.
- Habilita: <https://trello.com/c/JJh9kRLa> (frontend: tarjeta de historia, filtros y conteo).

En las rutas, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Pedido, literal de la tarjeta:

> 779 - [backend] Proyectos: fecha objetivo, horas estimadas y criterios de cada historia en el tablero
>
> Qué y por qué: para saber si una historia va tarde o pasada de horas hay que abrirla. ProjectStoryDto trae id, clave, épica, título,
> columna, responsable, minutos registrados y si está fuera de alcance; no trae la fecha objetivo, las horas estimadas ni los criterios, que
> ya existen en ProjectStory y en el alcance cotizado.
>
> Contrato (propuesto; lo decidió el agente el 2026-12-25 con la autonomía que dio el owner):
>
> - GET /api/v1/tenants/{tenantId}/projects/{id}, ya existe, cambia. Permiso projects.read, no cambia. Lo mismo en toda respuesta que
>   devuelve el tablero.
> - Campos nuevos en ProjectStoryDto:
>   - dueDate: fecha o nulo.
>   - estimatedMinutes: suma de las horas de todos los roles del ítem cotizado de la historia (SourceItemId); nulo si no nació de un ítem.
>   - overEstimate: true si los minutos registrados pasan los estimados; false sin estimado.
>   - criteriaDone y criteriaTotal: enteros, 0 si no tiene.
>   - overdue: true si pasó dueDate en la zona del tenant y la historia no está hecha.
>
> Términos: ninguno.
>
> Escenarios: ninguno. Fuera de esta rebanada: consumo del proyecto completo y avisos (790).

Prototipo: https://claude.ai/artifact/F6wH4V3FKp1Z6hUMaohwwQ, mesa `4-tablero`
Necesidad: https://trello.com/c/QsZy88pJ
Evidencia: ninguna

Criterios de aceptación (literales; el número es para citarlos):

- (CA-1) El tablero no hace una consulta por historia para armar estos datos.
- (CA-2) Si varias historias nacen del mismo ítem, el spec dice cómo se reparte el estimado; nunca se cuenta dos veces.
- (CA-3) Una historia hecha no sale con overdue.
- (CA-4) No viaja dinero.

Atajos aprobados por el owner: ninguno.

## 2. Diseño

### 2.1 Lo verificado en el código

- **Las horas ya están en el proyecto.** `Project.QuotedScope` (`jsonb`, `P.Domain/QuotedScope.cs`) es la foto del alcance aprobado y guarda
  `QuotedItem.Estimates`: `(RoleId, Hours)`, sin precios. La copia `QuotedScopeMapping.From` al crear el proyecto. No hace falta leer
  Quotations, ni un puerto nuevo, ni `ProjectBillingPlanReader` (ese trae dinero).
- **La fecha y los criterios ya se cargan.** `ProjectRepository.FindAsync` incluye `Stories` y `Criteria` con `AsSplitQuery`: un número fijo de
  consultas. Hoy el tablero carga los criterios y no los usa.
- **Los minutos registrados** salen de una suma agrupada por proyecto (`ITimeEntryRepository.SumMinutesByStoryAsync`). No incluyen el
  cronómetro que sigue corriendo, así que `overEstimate` tampoco.
- **«Hoy»** es `ITenantClock.GetAsync(tenantId, ct)` → `TenantCalendar.Today`, en la zona de la empresa. Agrega una sola lectura (la zona),
  recordada durante la petición. `Modules.Projects.Application` ya lo usa.
- **De horas a minutos** ya hay una regla: `ProjectProfitabilityCalculator.EstimatedMinutesOf` (privada) suma las horas, multiplica por 60 y
  redondea una vez, con el medio alejándose de cero.
- **Un ítem da una sola historia.** `ProjectStory.FromItem` es el único sitio que llena `SourceItemId` y se llama en tres puntos de
  `P.Domain/Project.cs`: las fases incluidas y los sueltos en `CreateFromQuotation`, y `AddOptionalPhase`, que sólo admite una fase aún no
  aceptada y la deja aceptada. `ProjectStory.Added` siempre lo pone en `null`, `EditStory` no lo toca y no existe duplicar ni partir una historia.
  Los ids de ítem tampoco se repiten: `ProjectPlanScope.Create` los comprueba con un solo conjunto para sueltos y fases.
- **Un ítem cotizado siempre tiene horas.** «Pasar a precio» (`Quotation.SubmitProjectScope`) falla con `ItemWithoutEstimate` y cada hora es
  mayor que 0, con dos decimales. Un estimado de 0 sólo aparece en datos armados a mano.
- **Todo tablero sale de `ProjectBoardComposer.ComposeAsync`:** leer, crear (en blanco y desde cotización), borrar una historia, crear y renombrar una
  épica, agregar una fase opcional, pausar y reanudar. Crear, editar y mover una historia devuelven su detalle (`ProjectStoryDetailDto`), no el tablero.

### 2.2 Piezas

**Domain**

- `QuotedEstimate.MinutesOf(IEnumerable<QuotedEstimate> estimates) : int`, estático, en `QuotedScope.cs`. Es la regla que hoy vive en el
  calculador de rentabilidad: suma, por 60, un solo redondeo `AwayFromZero`. `ProjectProfitabilityCalculator` pasa a llamarla. Es un método
  y no una propiedad de `QuotedItem` para no entrar al `jsonb`.
- `Project.EstimatedMinutesOf(ProjectStory story) : int?`. Con `SourceItemId`, busca el ítem con `QuotedScope.Locate` y devuelve
  `QuotedEstimate.MinutesOf(item.Estimates)`; sin él, o si el ítem no está en la foto, `null`.
- `ProjectStory.IsOverdue(DateOnly today) : bool`: tiene `DueDate`, es **anterior** a `today` y `Column` no es `Done`.
- `ProjectStory.IsOverEstimate(int loggedMinutes, int? estimatedMinutes) : bool`, estático: hay estimado y lo registrado es **mayor**.

**Application**

- `ProjectStoryDto` gana, al final y en este orden: `DateOnly? DueDate`, `int? EstimatedMinutes`, `bool OverEstimate`, `int CriteriaDone`,
  `int CriteriaTotal`, `bool Overdue`. Cada uno con su motivo en un `<param>` (BFF): los calcula el servidor para que la pantalla no
  repita la zona de la empresa, la columna que cuenta como hecha ni la foto del alcance.
- `ProjectBoardComposer` recibe `ITenantClock`, pide el calendario **una vez** por tablero y arma cada historia con los métodos de arriba. Cuenta los
  criterios sobre una sola lectura de `story.Criteria`, que ordena y copia la lista cada vez que se lee.

`P.Infrastructure`, `P.Api` y Bootstrapper no cambian: `ProjectBoardComposer` se registra por tipo y el contenedor ya resuelve `ITenantClock`.

### 2.3 Casos

| Caso | Resultado |
| --- | --- |
| `dueDate` es hoy en la zona de la empresa | `overdue: false`; pasa a `true` a las 00:00 locales del día siguiente |
| `dueDate` pasó y la historia está en `ToDo`, `InProgress` o `InReview` | `overdue: true`, también con el proyecto pausado |
| `dueDate` pasó y está en `Done` | `overdue: false`; si vuelve a otra columna, `true` |
| Sin `dueDate` | `dueDate: null`, `overdue: false` |
| Ítem con 1,25 h de un rol y 0,5 h de otro | `estimatedMinutes: 105` |
| Ítem con 0,01 h y 0,01 h | `estimatedMinutes: 1` (se redondea la suma, no cada rol) |
| 480 estimados y 480 registrados; con 481 | `overEstimate: false`; `true` |
| Historia agregada, o de un proyecto en blanco | `estimatedMinutes: null`, `overEstimate: false`, aunque tenga horas |
| Ítem sin horas (no pasa por el flujo normal) | `estimatedMinutes: 0` y `overEstimate: true` con cualquier minuto, como ya hace Rentabilidad |
| Historia hecha y pasada de horas | `overEstimate: true`: el contrato no la exceptúa |
| Sin criterios | `criteriaDone: 0`, `criteriaTotal: 0` |

### 2.4 El reparto del estimado (CA-2)

No hay reparto: cada ítem da una sola historia (§2.1), que lleva el estimado entero. Una prueba de dominio fija las dos cosas: ningún
`SourceItemId` repetido y la suma de los estimados igual a la de los ítems incluidos. Si una tarjeta futura permite partir una historia, esa
prueba falla y obliga a decidir el reparto.

**Para la rebanada 790:** el estimado del proyecto se saca sumando las **horas** del alcance y redondeando una vez, como la rentabilidad. Sumar los
`estimatedMinutes` de las historias puede diferir en minutos, porque cada una ya viene redondeada.

### 2.5 Desviaciones del contrato

Ninguna: nombres, tipos, permiso y ruta son los de la tarjeta. Dos precisiones para el comentario de cierre y la tarjeta del frontend:

- `POST …/stories`, `PUT …/stories/{storyId}` y `POST …/move` siguen devolviendo el detalle, sin `estimatedMinutes`, `overEstimate` ni `overdue`. Después de
  crear, editar o mover, la pantalla relee el tablero para verlos al día. Registrar tiempo tampoco devuelve el tablero.
- `overdue` se calcula al leer: una pestaña abierta desde ayer lo muestra al releer.

### 2.6 Decisiones tomadas

Decisión tomada: el estimado sale de la foto `QuotedScope` del proyecto; alternativa: leer la cotización por `IProjectsQuotationSource`, que suma una consulta y puede traer un alcance distinto del aprobado; se deshace con: cambiar la fuente en `Project.EstimatedMinutesOf`.

Decisión tomada: el estimado va entero a la única historia del ítem, sin lógica de reparto; alternativa: dividirlo entre las historias que compartan `SourceItemId`, un caso que el código no permite; se deshace con: cambiar `Project.EstimatedMinutesOf`.

Decisión tomada: la regla de horas a minutos se mueve a `QuotedEstimate.MinutesOf` y la comparten el tablero y la rentabilidad; alternativa: repetirla en el tablero; se deshace con: devolverla al calculador como método privado.

Decisión tomada: vencer hoy no es atraso; alternativa: contar el mismo día como atrasado; se deshace con: cambiar `<` por `<=` en `ProjectStory.IsOverdue`.

Decisión tomada: un ítem cotizado sin horas da 0 y no `null`, como la fase en Rentabilidad; alternativa: `null`, que esconde el ítem sin estimar; se deshace con: una condición en `Project.EstimatedMinutesOf`.

### 2.7 Descartadas

- **El camino corto:** calcular todo dentro del `Select` del composer. Deja las reglas de atraso y de estimado en Application y repite el redondeo.
- Guardar `overdue` o `estimated_minutes` en columnas: el primero cambia con el reloj y el segundo ya está en la foto. Exigiría migración.
- Calcular con `DateTime.UtcNow` o `IClock`: a las 19:00 en Bogotá ya es mañana en UTC.
- Pedir «hoy» en cada handler y pasarlo a `ComposeAsync`: son nueve handlers y ninguno más lo necesita. Lo pide el composer, el único que lo usa.
- Propiedades `CriteriaDone` y `CriteriaTotal` en `ProjectStory`: obligan a tocar el `DbContext` con dos `Ignore` para contar una lista.
- Agregar los campos al detalle de la historia: la tarjeta pide el tablero.

### 2.8 Lo que no cambia

Rutas, permisos, errores, `version`, orden de las historias, `ProjectStoryDetailDto`, `quoted-scope`, la rentabilidad y sus números. Sin migración, sin
configuración y sin cambios en `tests/ArchitectureTests/`. Los campos son aditivos: el frontend anterior los ignora.

**Cruce con `feat/project-quotation-list-777`:** no hay archivos de código en común. Esa rama también usa `ITenantClock`, pero ninguna lo cambia. Las dos
editan `README.md`, en secciones distintas.

## 3. Código a imitar

| Pieza | Archivo que ya lo hace |
| --- | --- |
| `QuotedEstimate.MinutesOf` | `P.Domain/ProjectProfitability.cs`, `EstimatedMinutesOf` |
| `Project.EstimatedMinutesOf` | `P.Application/ProjectStories.cs`, `ProjectStoryDetailComposer` (`SourceItemId` + `Locate`) |
| `ProjectStory.IsOverdue`, `IsOverEstimate` | `P.Domain/ProjectChargeDraft.cs` (`spent > limit`) y las reglas de `P.Domain/Project.cs` |
| `ITenantClock` en un lector compartido | `P.Application/ProjectDueMilestones.cs` |
| Motivo de cada campo en el DTO | `P.Application/ProjectBoardDtos.cs`, `LoggedMinutes` |
| Consultas constantes | `T.UnitTests/ProjectProfitabilityHandlerTests.cs`, `ItAsksTheSameNumberOfQueriesForAnySize` |
| Reloj movible en integración | `T.IntegrationTests/ProjectTimeEntriesApiTests.cs`, `OpenWithClockAsync` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Convenciones del backend»: backend for frontend con el motivo en el DTO; capas; tuteo.
- `CLAUDE.md`, «Verificación» y «Ejecución de planes: por bloques»: TDD filtrado por nombre, sin gate del implementador.
- `CLAUDE.md`, «Gotchas generales»: editar los `.cs` con la herramienta de edición, nunca con `Set-Content`; rutas absolutas del worktree.
- `.claude/rules/projects.md`: el tablero no muestra dinero (`TheBoardRoutesStillCarryNoMoney`); sólo `ProjectBillingPlanReader` consume
  `IProjectsBillingPlanSource`; «hoy» es el de `ITenantClock`; la rentabilidad se calcula sólo en `ProjectProfitabilityCalculator`.
- `.claude/rules/pruebas-y-entorno-local.md`: lo nuevo va en unitarias; integración sólo para lo que toca HTTP o la base.
- `docs/glosario.md`: **Historia**, **Ítem**, **Criterio de aceptación**, **Fuera del alcance cotizado**. Sin términos nuevos.
- `.claude/rules/quotations-pos-catalog.md` no aplica: no se toca Quotations.

## 5. Archivos

**Modificar en `src`**

- `P.Domain/QuotedScope.cs`: `QuotedEstimate.MinutesOf`.
- `P.Domain/ProjectProfitability.cs`: usa `QuotedEstimate.MinutesOf`; los resultados no cambian.
- `P.Domain/ProjectStory.cs`: `IsOverdue` e `IsOverEstimate`.
- `P.Domain/Project.cs`: `EstimatedMinutesOf`.
- `P.Application/ProjectBoardDtos.cs`: los seis campos de `ProjectStoryDto` y sus motivos.
- `P.Application/ProjectReads.cs`: `ProjectBoardComposer` recibe `ITenantClock` y llena los campos; su `<summary>` lo dice.

**Modificar en pruebas**

- `T.UnitTests/ProjectTests.cs`: estimado por historia e ítem único.
- `T.UnitTests/ProjectStoryTests.cs`: atraso y exceso.
- `T.UnitTests/ProjectReadsHandlerTests.cs`: el tablero con los campos y las consultas constantes.
- `T.UnitTests/ProjectsTestDoubles.cs`: `TestBoardComposer.Create` gana `ITenantClock? clock = null` (por defecto, un `FakeTenantClock` con un
  instante literal); `FakeTenantClock` gana `Calls` y `FakeTimeEntryRepository`, `SumCalls`.
- `T.UnitTests/ProjectAdvanceHandlerTests.cs`: su `new ProjectBoardComposer(...)` recibe el reloj; ninguna afirmación cambia.

**Crear en pruebas**

- `T.UnitTests/QuotedEstimateTests.cs`: de horas a minutos.
- `T.IntegrationTests/ProjectBoardStoryFieldsApiTests.cs`: el contrato por HTTP.

**Documentos**

- `README.md`: la fila `GET /{id}` de la tabla de rutas de Proyectos y el párrafo «**Tablero.**» de la sección de tiempo.
- `.claude/rules/projects.md`: una viñeta: el estimado de una historia sale de `Project.EstimatedMinutesOf` y de la foto, las horas se vuelven minutos
  sólo en `QuotedEstimate.MinutesOf`, un ítem da una sola historia, y el total del proyecto no se obtiene sumando historias.

`docs/estado.md` no se toca en la rama: se actualiza en `develop`, al mergear.

## 6. Pasos

Cada tarea deja su commit, con RED y GREEN literales. Si el fallo esperado es de compilación, el RED es la salida del build. Filtro:
`dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>"`. Los esperados son literales, nunca calculados con el código que se prueba.

### Bloque A: reglas del dominio

1. **De horas a minutos.** `QuotedEstimateTests.HoursBecomeMinutesRoundingTheSumOnce`, teoría: sin horas → 0; 8 → 480; 1,5 → 90; 1,25 y 0,5 → 105;
   0,01 → 1; 0,01 y 0,01 → 1.
   Cambio: `QuotedEstimate.MinutesOf`, y `ProjectProfitabilityCalculator` la llama. `ProjectProfitabilityCalculatorTests` sigue en verde **sin tocarla**.
2. **El estimado de una historia (CA-2).** En `ProjectTests`, con el alcance de la clase (ítems de 8 h):
   - `AStoryFromAnItemIsEstimatedWithAllItsRoles`: un ítem con 1,25 h y 0,5 h de dos roles da 105.
   - `AnAddedStoryHasNoEstimate`: una historia de `AddStory` da `null`, en un proyecto con cotización y en uno en blanco.
   - `EachQuotedItemGivesItsEstimateToASingleStory`: recién creado hay 4 `SourceItemId` distintos y los estimados suman 1920; después de
     `AddOptionalPhase(IntegrationsPhase)` y de una historia agregada, 5 distintos y 2400.

   Cambio: `Project.EstimatedMinutesOf`.
3. **Atraso y exceso (CA-3).** En `ProjectStoryTests`:
   - `AStoryIsOverdueOnlyAfterItsDueDateAndUntilDone`, teoría con `dueDate` 2026-12-19: hoy 18 → no; hoy 19 → no; hoy 20 en `ToDo`, `InProgress` e
     `InReview` → sí; hoy 20 en `Done` → no; sin fecha → no.
   - `AStoryGoesOverItsEstimateOnlyAboveIt`, teoría (registrado, estimado): (480, 480) → no; (481, 480) → sí; (0, 0) → no; (1, 0) → sí;
     (500, `null`) → no.

   Cambio: `ProjectStory.IsOverdue` e `IsOverEstimate`.

### Bloque B: tablero y HTTP

4. **El tablero lleva los campos (CA-2, CA-3).** En `ProjectReadsHandlerTests`, por `GetProjectHandler`:
   - `TheBoardCarriesTheDueDateEstimateAndCriteriaOfEachStory`: una historia cotizada de 8 h, con 481 minutos, fecha 2026-12-19 y dos criterios (uno hecho)
     sale con `DueDate` 2026-12-19, `EstimatedMinutes` 480, `OverEstimate` `true`, `CriteriaDone` 1 y `CriteriaTotal` 2; una agregada, sin nada, sale con
     `null`, `null`, `false`, 0, 0 y `Overdue` `false`.
   - `TheBoardDecidesOverdueWithTheDayOfTheTenant`: fecha 2026-12-19 y reloj en 2026-12-20 04:30 UTC. En `America/Bogota` aún es 19: `false`. En `UTC`
     ya es 20: `true`. Con la historia en `Done`, `false` en las dos.

   Cambio: los campos del DTO, `ITenantClock` en el composer y los dobles.
5. **Sin consultas por historia (CA-1).** `ProjectReadsHandlerTests.TheBoardAsksTheSameNumberOfQueriesForAnySize`, teoría con 1 y 40 historias, todas con fecha y
   criterios: el tablero trae ese número de historias y se pidió una vez el reloj, una la suma de minutos y una los nombres.
   Es una prueba de caracterización: nace en verde. Su RED se demuestra moviendo por un momento la llamada al reloj dentro del armado de cada
   historia, y se deja la salida como evidencia. La carga de criterios ya es constante (`FindAsync`) y no se toca.
6. **El contrato por HTTP (CA-3, CA-4).** `ProjectBoardStoryFieldsApiTests`, con `MutableTenantClock` en 2026-12-20 04:30 UTC (el 19 a las 23:30 en Bogotá):
   - `TheBoardShowsDueDateEstimateCriteriaAndOverdue`: con el proyecto recién creado, `HU-1` trae `estimatedMinutes` 480, `dueDate` `null`,
     `criteriaTotal` 0 y los dos avisos en `false`. Se edita `HU-1` con `dueDate` `"2026-12-19"` y dos criterios (uno hecho), y se registran 481 minutos: el
     tablero trae `dueDate` `"2026-12-19"`, `criteriaDone` 1, `criteriaTotal` 2, `overEstimate` `true` y `overdue` `false`. Se
     adelanta el reloj a 2026-12-20 05:00 UTC: `overdue` `true`. Se mueve a `Done`: `false`.
   - `EveryBoardResponseCarriesTheStoryFields`: agregar la fase «Integraciones» responde con `HU-5` y `estimatedMinutes` 480, y ese cuerpo es igual al del
     `GET` siguiente.

   El RED de HTTP se ve corriéndolas antes del cambio del paso 4 (falta la propiedad). `TheBoardRoutesStillCarryNoMoney`,
   `NoResponseCarriesPricesRatesOrAmounts` y `TheBoardReadsTheEpicsAndStories` siguen en verde **sin tocarlas**: son la prueba de CA-4.
7. **Cierre del bloque.** README y regla, en un commit `docs:`. Después `Modules.Projects.UnitTests` completo, `ProjectsReadApiTests` y
   `ProjectBoardStoryFieldsApiTests` completas y `.\scripts\test-feature.ps1 -DryRun`. El gate real lo corre la sesión que cierra la rama.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 5 |
| CA-2 | 2, 4 |
| CA-3 | 3, 4, 6 |
| CA-4 | 6 |

## 7. Atajos prohibidos

- Copiar la conversión de horas a minutos en vez de compartir `QuotedEstimate.MinutesOf`, o redondear por rol.
- Decidir `overdue` u `overEstimate` en el composer, el endpoint o el repositorio.
- Usar `DateTime.UtcNow`, `IClock` o una zona fija para «hoy», o pedir el calendario dentro del recorrido de historias.
- Leer Quotations, sumar un puerto o consumir `IProjectsBillingPlanSource` para sacar las horas; o SQL entre módulos.
- Una consulta por historia, o una nueva para los criterios que ya vienen cargados.
- Agregar al tablero roles, tarifas o valores del ítem.
- Devolver 0 en `estimatedMinutes` cuando la historia no nació de un ítem.
- Relajar `TheBoardRoutesStillCarryNoMoney`, `NoResponseCarriesPricesRatesOrAmounts` o una prueba de rentabilidad para que pase.
- Calcular el valor esperado de una prueba con el código que se prueba.

## 8. Lo que queda al criterio del implementador

- Si el composer arma cada historia en un método privado o en el mismo `Select`, siempre que el reloj se pida una sola vez.
- Los ayudantes privados de las pruebas y cómo se arman las 40 historias.
- El texto exacto de los comentarios del DTO, del README y de la regla, mientras digan lo de §2.2 y §2.4.
- Si `ProjectProfitabilityCalculator` conserva un método privado de una línea que delega o llama directo.

Risk: bajo. Campos aditivos sobre datos ya cargados, sin migración, permisos ni configuración. Lo único existente que se toca es la conversión de horas a minutos de la rentabilidad, que se mueve sin cambiar y la cubren sus pruebas.
