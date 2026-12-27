# 859 - Proyectos: el tablero dice qué hitos deja cobrables la entrega de una fase

- Tarjeta: <https://trello.com/c/SoqXL4Bb>. Sigue a la 802 ([`2026-12-25-project-phase-delivery-802-design.md`](2026-12-25-project-phase-delivery-802-design.md)),
  la 804 ([`2026-12-26-project-close-cancel-804-design.md`](2026-12-26-project-close-cancel-804-design.md)) y la 832
  ([`2026-12-27-phase-delivery-moved-stories-832-design.md`](2026-12-27-phase-delivery-moved-stories-832-design.md)).
- Rama: `feature/phase-delivery-milestone-859`, desde `develop` `a2c135f25`.

En las rutas, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Pedido, literal de la tarjeta:

> El diálogo «Registrar entrega» debe avisar si va a quedar un hito cobrable. El tablero no lo dice, así que hoy avisa en condicional («Si esta fase
> tiene un hito…»), y leerlo de «Cobros» exige un permiso que quien entrega puede no tener.

Contrato propuesto en la tarjeta: rutas sin cambios; en `ProjectEpicDto`, un campo con el hito por entrega que quedará cobrable al registrar la entrega
(por ejemplo su nombre), al estilo de `closingMilestones`. Sin errores nuevos. No cambian las reglas de entrega ni los permisos.

La tarjeta no trae criterios de aceptación. Estos salen de lo anterior, sin sumar alcance:

- (CA-1) Cada fase que se puede entregar dice en el tablero los nombres de los hitos que registrar su entrega dejaría cobrables; si no hay ninguno, lo dice vacío.
- (CA-2) Lo que dice coincide con lo que la entrega cobra: no nombra un hito ya cobrado ni uno anulado sin cobrar, y sí uno que se marcó y se anuló.
- (CA-3) Quien puede entregar lo ve sin `projects.billing.manage`, y el tablero sigue sin mostrar montos.
- (CA-4) Lo traen todas las respuestas que devuelven el tablero, sin una consulta por fase.
- (CA-5) Rutas, errores, reglas de entrega y permisos no cambian.

Escenarios: ninguno.

Prototipo: no hay.
Necesidad: https://trello.com/c/l0pZYDbq
Evidencia: ninguna

Atajos aprobados por el owner: ninguno. Términos nuevos: ninguno. Se usan los de `docs/glosario.md`: **Entrega de fase** (`PhaseDelivery`), **Fase**,
**Épica**, **Plan de pagos** e **Hito** (`ProjectMilestone`) y **Cobro** (`ProjectCharge`).

## 2. Diseño

### 2.1 Lo verificado en el código

- **Qué hitos cobra una entrega** lo decide sólo `ProjectPlanMilestones.OfPhase(plan, phaseId)`: los `PhaseDelivery` de esa fase, después de quitar ids
  repetidos del plan entero, en el orden del plan.
- **Si de verdad los cobra** lo decide `ProjectCharge.IsChargedOnEvent(latest)`, con el último cobro del hito: sin cobro, o marcado y después anulado, sí;
  con un cobro vivo (`Confirmed`, `Invoiced`, `Paid`) o anulado sin haberse cobrado, no. `ProjectChargeWriter.ChargeMilestonesAsync` usa la misma.
- **Una fase puede tener varios hitos.** El validador de la cotización sólo prohíbe repetir el `Id` de un hito, no su `PhaseId`, y
  `ProjectEpicDeliveryHandlerTests.EveryMilestoneOfThePhaseIsCharged` entrega una fase con dos y crea dos cobros. Un solo nombre no alcanza.
- El plan que lee el tablero (`ProjectBillingPlanReader.ReadAsync`) ya une los hitos de las fases opcionales agregadas (tarjeta 670). En blanco no hay hitos;
  `Executed` sólo admite el de `Approval`.
- Una épica creada en el proyecto tiene `SourcePhaseId` nulo: se puede entregar y no cobra nada.
- `RecordDelivery` se ofrece con `projects.manage`, el proyecto `Active` y `Project.CanDeliverEpic(epic)` (no entregada y con todo lo que cuenta hecho). Lo
  arma `ProjectBoardActions.ForEpic`. En pausa o terminado no se ofrece, y el `POST` responde 422 o 409.
- `closingMilestones` viaja `[]` sin `projects.manage` o con el proyecto terminado: justo cuando no se ofrece `Close`. No mira `projects.billing.manage`.
- `ProjectBoardComposer.ComposeAsync` ya lee el plan una vez, y los cobros con dos consultas condicionales: `ListLiveMilestonesAsync` (revertir) y
  `ListLatestOfMilestonesAsync` (cierre).
- El tablero lo arman **sólo** `ComposeAsync` y `EpicOf`, con la única construcción de `ProjectEpicDto`. Lo devuelven 15 rutas: `GET /{id}`, las dos altas
  (`POST /`, `POST /from-quotation`), `PUT /{id}`, borrar una historia, crear y renombrar una épica, agregar una fase opcional, registrar y revertir la entrega,
  pausar, reanudar, cerrar, cancelar y reabrir. El cronograma y el detalle de una historia usan otros compositores y no cambian.
- `ProjectsReadApiTests.NoResponseCarriesPricesRatesOrAmounts` prohíbe «milestone» en los nombres de propiedad, salvo `closingMilestones`.
  `ProjectBillingApiTests.TheBoardRoutesStillCarryNoMoney` compara nombres exactos (`milestones`, `totals`, `currency`) y no choca. Ninguna prueba fija la lista
  de propiedades de una épica: la de `ProjectClosingApiTests` es la de la raíz.

### 2.2 El campo

`ProjectEpicDto` gana al final:

```csharp
IReadOnlyList<string> DeliveryMilestones   // deliveryMilestones
```

Los nombres, en el orden del plan, de los hitos que registrar ahora la entrega de esa fase dejaría cobrables. Viaja siempre, nunca `null`:

| Situación | `deliveryMilestones` |
| --- | --- |
| Se ofrece `RecordDelivery` y la fase tiene hitos sin cobrar | Todos sus nombres |
| Un hito ya cobrado, o anulado sin cobrarlo | Ése no sale; los demás de la fase sí |
| Un hito cuyo cobro se marcó y después se anuló | Sale: entregar lo vuelve a cobrar |
| La fase no tiene hito, el proyecto es por lo ejecutado o en blanco, o la épica se creó en el proyecto | `[]` |
| Fase ya entregada, o con historias que detienen su entrega | `[]` |
| Proyecto en pausa, cerrado o cancelado | `[]` |
| Quien lo pide no tiene `projects.manage` | `[]` |

Las tres últimas filas son una sola regla: sin `RecordDelivery` en las `allowedActions` de esa épica, la lista va vacía. Por eso `[]` no significa «la fase no
tiene hito», y el comentario del DTO lo dice.

El `<param name="DeliveryMilestones">` lleva el motivo: la pantalla que lo obliga es el diálogo «Registrar entrega», que tiene que nombrar lo que va a quedar
cobrable; el plan y los cobros están en «Cobros», que pide `projects.billing.manage`, y quien entrega puede no tenerlo (BFF). Dice también que son sólo nombres,
porque el tablero no muestra dinero; que es una lista porque una fase puede tener varios hitos; y qué no significa `[]`.

### 2.3 Dónde se arma

Todo en Application, en `ProjectBoardComposer` (`ProjectReads.cs`). Dominio, puertos, Infrastructure y endpoints no cambian: no hay SQL ni migración.

`ClosingMilestonesAsync` se reemplaza por un método que responde las dos preguntas con **una** lectura de cobros:

```csharp
// Los nombres de los hitos que un hecho dejaría cobrables ahora: cerrar, y entregar cada fase (por id de épica; sin entrada, ninguno).
private sealed record EventMilestones(IReadOnlyList<string> Closing, IReadOnlyDictionary<Guid, IReadOnlyList<string>> ByEpic);

private async Task<EventMilestones> EventMilestonesAsync(
    Guid tenantId, Project project, ProjectsBillingPlan plan, CancellationToken cancellationToken);

private bool OffersRecordDelivery(Project project, ProjectEpic epic);

private ProjectEpicDto EpicOf(
    Project project, ProjectEpic epic, IReadOnlyDictionary<Guid, int> logged, IReadOnlyDictionary<Guid, string> names,
    bool charged, IReadOnlyList<string> deliveryMilestones);
```

1. Con el proyecto terminado o sin `projects.manage`: las dos vacías, sin consultar (la guarda de hoy).
2. Los del cierre: `ProjectPlanMilestones.OfClosing(plan)`, como hoy, también en pausa.
3. Los de cada épica con `SourcePhaseId` para la que `OffersRecordDelivery` es verdadero: `ProjectPlanMilestones.OfPhase(plan, phaseId)`.
4. Si no hay ningún hito entre los dos grupos, no se consulta.
5. Un solo `charges.ListLatestOfMilestonesAsync` con todos los ids, y el mismo filtro para los dos grupos: `ProjectCharge.IsChargedOnEvent`.

`OffersRecordDelivery` pregunta a la fuente de las acciones, no repite la regla: `ProjectBoardActions.ForEpic(executionContext, project.Status,
project.CanDeliverEpic(epic), canRevert: false)` contiene `RecordDelivery`.

**Consultas.** Ninguna nueva si ya se preguntaba por el cierre; una por tablero si hay una fase entregable con hito y no había hito de cierre. Nunca una por fase.

**Concurrencia.** El campo es informativo. Si alguien marca el hito entre leer y entregar, decide el `POST`, que lee bajo el candado del consecutivo. La versión del
proyecto no cambia al cobrar, así que no lo detecta: es la misma ventana de `closingMilestones`.

### 2.4 Cambio de contrato

`ProjectEpicDto` gana `deliveryMilestones: string[]`, aditivo, en las 15 rutas. No frena el merge: se registra en el comentario de cierre. La tarjeta `[frontend]`
la crea quien cierra la rama, con este contrato.

### 2.5 Decisiones tomadas

- Decisión tomada: una lista de nombres (`deliveryMilestones`), vacía si no hay ninguno, en vez de un solo nombre nulable; alternativa: el nombre nulable que la tarjeta da como ejemplo, que callaría hitos en una fase con varios; se deshace con: cambiar el tipo del campo antes de que el frontend lo use.
- Decisión tomada: la lista sigue a `RecordDelivery` (vacía si esa acción no se ofrece), como `closingMilestones` sigue a `Close`; alternativa: nombrar también los hitos de una fase con historias abiertas o en pausa, que hoy no se pueden entregar; se deshace con: quitar la condición `OffersRecordDelivery`.
- Decisión tomada: lo ve quien tiene `projects.manage`, sin pedir `projects.billing.manage`; alternativa: ocultarlo sin el permiso de cobros, que contradice la tarjeta; se deshace con: una condición de permiso en `EventMilestonesAsync`.
- Decisión tomada: el cierre y las entregas comparten una sola lectura de cobros; alternativa: un método y una consulta aparte para las entregas; se deshace con: separar el método en dos.

### 2.6 Alternativas descartadas

- **Un booleano «tiene hito».** La pantalla no podría nombrarlo, que es lo que pide la tarjeta.
- **Mandar el hito con id, porcentaje o monto.** El tablero no muestra dinero, y el diálogo sólo necesita el nombre.
- **Una lista en la raíz con el id de la fase.** Obliga a la pantalla a cruzar ids; la entrega y sus acciones ya viajan por épica.
- **Una ruta aparte para el diálogo.** Otro viaje para un dato que el tablero ya puede calcular con lo que lee.
- **Dar a quien entrega lectura de «Cobros».** Cambia permisos.
- **Usar `ListLiveMilestonesAsync`.** No distingue el hito anulado sin cobrar del marcado y anulado: nombraría uno que la entrega no cobra.
- **Unir también la consulta de revertir.** Responde otra pregunta y ya funciona; no hace falta para esta tarjeta.

## 3. Código a imitar

| Pieza | Archivo que ya lo hace |
| --- | --- |
| Nombres de hitos que un hecho cobraría, con una consulta | `P.Application/ProjectReads.cs`: `ClosingMilestonesAsync` |
| Hitos agrupados por épica y consultados juntos | `P.Application/ProjectReads.cs`: `ChargedEpicsAsync` |
| Campo por épica con su motivo en el DTO | `P.Application/ProjectBoardDtos.cs`: `DeliveryOpenStoryIds` |
| Qué hitos son de la fase | `P.Application/ProjectPlanMilestones.cs`: `OfPhase` |
| Cuándo se ofrece la entrega | `P.Application/ProjectStories.cs`: `ProjectBoardActions.ForEpic` |
| Teoría del tablero con estados del cobro y contador de consultas | `T.UnitTests/ProjectReadsHandlerTests.cs`: `TheBoardNamesWhatClosingWouldCharge` |
| Tablero con fases hechas e hitos por entrega | `T.UnitTests/ProjectReadsHandlerTests.cs`: `WithDonePhases`, `DeliveryPlans`, `DeliveryBoardAsync` |
| Prueba HTTP | `T.IntegrationTests/ProjectEpicDeliveryApiTests.cs`: `DeliveringAPhaseChargesItsMilestoneAndNotifies` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Reglas duras»: TDD con RED y GREEN literales; no inventar; la autoridad es el código. «Specs, planes y contratos no piden aprobación»: el cambio de
  contrato se registra y sigue.
- `CLAUDE.md`, «Convenciones del backend»: backend for frontend, con el motivo escrito en el DTO; las colecciones viajan completas, incluso vacías.
- `CLAUDE.md`, «Gotchas generales»: los `.cs` se editan con la herramienta de edición, con rutas absolutas del worktree.
- `CLAUDE.md`, «Verificación»: integración filtrada por nombre, con Kiri; el implementador no corre el gate.
- `CLAUDE.md`, «Cómo se escriben los mensajes»: español colombiano, tuteando.
- `.claude/rules/projects.md`: «La entrega de una fase y su cobro» (los hitos de una fase salen sólo de `OfPhase`), «Cerrar, cancelar y reabrir» (los hitos que un
  hecho cobra salen de `ProjectPlanMilestones`; `IsFinished`, no comparar estados) y «El dinero de un proyecto sale sólo por `IProjectsBillingPlanSource`»
  (el tablero no muestra dinero).
- `.claude/rules/pruebas-y-entorno-local.md`: `-- xUnit.MaxParallelThreads=4` al correr a mano la integración de Projects.
- No aplica `sql-entre-modulos.md`: no hay SQL ni columnas nuevas.

## 5. Archivos

Todos se modifican; no se crea ninguno.

- `P.Application/ProjectBoardDtos.cs`: `ProjectEpicDto.DeliveryMilestones`, con su motivo.
- `P.Application/ProjectReads.cs`: `EventMilestonesAsync` en lugar de `ClosingMilestonesAsync`, `OffersRecordDelivery` y `EpicOf`.
- `T.UnitTests/ProjectReadsHandlerTests.cs`: las reglas del campo y el número de consultas.
- `T.IntegrationTests/ProjectEpicDeliveryApiTests.cs`: el recorrido por HTTP.
- `T.IntegrationTests/ProjectsReadApiTests.cs`: `NoResponseCarriesPricesRatesOrAmounts` admite el nombre nuevo.
- `README.md`: «Entrega de fase», en el párrafo de lo que trae cada épica del tablero.
- `.claude/rules/projects.md`: la viñeta «La entrega de una fase y su cobro».

`docs/glosario.md` no cambia. `docs/estado.md` lo actualiza quien mergea, en `develop`.

## 6. Pasos

Un solo bloque y un implementador. Cada paso es un commit, con la prueba primero.

1. **El tablero nombra los hitos de cada entrega (CA-1, CA-2, CA-3, CA-4).** `ProjectReadsHandlerTests`, con `DeliveryBoardAsync`, `projects.read` y
   `projects.manage` (sin `projects.billing.manage`):

   - `TheBoardNamesWhatDeliveringThePhaseWouldCharge(string state, string expected, int calls)`: una fase «Descubrimiento» con su historia hecha y el hito
     «Entrega de Descubrimiento». Afirma `DeliveryMilestones` de la épica y `charges.LatestOfMilestonesCalls`.

     | `state` | `expected` | `calls` |
     | --- | --- | --- |
     | `Uncharged` | `Entrega de Descubrimiento` | 1 |
     | `Confirmed` (marcado a mano, fase sin entregar) | vacío | 1 |
     | `VoidedAfterMarked` | `Entrega de Descubrimiento` | 1 |
     | `VoidedWithoutCharging` (`ProjectCharge.BornVoided`) | vacío | 1 |
     | `StoryOpen` | vacío | 0 |
     | `Delivered` | vacío | 0 |
     | `Paused` | vacío | 0 |
     | `Cancelled` | vacío | 0 |
     | `WithoutManage` (`projects.work`) | vacío | 0 |
     | `WithoutADeliveryMilestone` (el plan sólo tiene uno `Approval`) | vacío | 0 |

   - `APhaseWithSeveralMilestonesNamesTheOnesLeftToCharge`: «Primera parte» y «Segunda parte» de la misma fase → las dos, en ese orden; con «Primera parte» cobrada →
     sólo «Segunda parte».
   - `ClosingAndEveryDeliveryAreAskedTogether`: tres fases hechas, un hito por cada una y uno `Closing` «Saldo final». Cada épica trae sólo el suyo,
     `ClosingMilestones` es `["Saldo final"]` y `LatestOfMilestonesCalls` es 1. Con el proyecto en pausa, las épicas traen `[]` y `ClosingMilestones` sigue igual.
   - `AnEpicWithoutAQuotedPhaseNamesNoMilestone`: en un proyecto cotizado, una épica creada con `AddEpic` y su historia hecha, y un plan con un hito `PhaseDelivery`
     sin fase (`PhaseId` nulo) → ofrece `RecordDelivery` y `DeliveryMilestones` es `[]`.

   RED: de compilación, `ProjectEpicDto` no tiene `DeliveryMilestones`. Cambio: el campo con su `<param>`, `EventMilestonesAsync`, `OffersRecordDelivery` y `EpicOf`
   (§2.2 y §2.3). `TheBoardNamesWhatClosingWouldCharge`, `TheLiveMilestonesAreAskedOnceAndOnlyWhenNeeded` y `TheEpicActionsFollowTheirState` siguen en verde sin
   tocarlas (CA-5).

   ```powershell
   dotnet test tests/Modules/Projects/Modules.Projects.UnitTests --filter "FullyQualifiedName~ProjectReadsHandlerTests"
   ```

2. **El recorrido por HTTP (CA-1 a CA-4).**

   - `ProjectEpicDeliveryApiTests.TheBoardNamesTheMilestoneThatTheDeliveryCharges`, sobre `OpenProjectAsync`:
     1. Con las historias abiertas, Lina (`projects.manage`, sin cobros) lee `[]` en las dos fases.
     2. Después de `FinishStoriesAsync` lee `["Entrega de Descubrimiento"]` en «Descubrimiento» y `["App móvil"]` en «App móvil». Un miembro con sólo `projects.read` y
        `projects.work` lee `[]` en las dos.
     3. Lina entrega «Descubrimiento» con la versión 1: la respuesta trae `[]` en esa fase y `["App móvil"]` en la otra, y el único cobro que ve el cliente de cobros
        tiene el `concept` que el tablero había nombrado.
   - `ProjectsReadApiTests.NoResponseCarriesPricesRatesOrAmounts`: se corre primero sin tocarla y falla por «milestone» en `deliveryMilestones`; ése es el RED. La
     excepción pasa a nombrar exactamente `closingMilestones` y `deliveryMilestones`, y su comentario explica las dos. La lista de palabras prohibidas y los números
     trampa no cambian.

   La primera prueba puede salir verde de entrada, porque el código ya existe: el RED del comportamiento es el del paso 1. Antes de correr, mira que no haya otra
   corrida de integración en la máquina.

   ```powershell
   dotnet test tests/Modules/Projects/Modules.Projects.IntegrationTests -e DOCKER_HOST=npipe://./pipe/kiri --filter "FullyQualifiedName~TheBoardNamesTheMilestoneThatTheDeliveryCharges|FullyQualifiedName~NoResponseCarriesPricesRatesOrAmounts|FullyQualifiedName~TheBoardRoutesStillCarryNoMoney|FullyQualifiedName~ClosingChargesTheMilestoneAndNotifies" -- xUnit.MaxParallelThreads=4
   ```

3. **Documentos,** en un commit `docs:`.
   - `README.md`, «Entrega de fase»: `deliveryMilestones`, sólo nombres, una lista porque una fase puede tener varios hitos, vacía cuando no se ofrece `RecordDelivery`, y
     que no pide `projects.billing.manage`.
   - `.claude/rules/projects.md`, «La entrega de una fase y su cobro»: `deliveryMilestones` y `closingMilestones` salen de la misma lectura en `ProjectBoardComposer`, con
     `ProjectPlanMilestones` e `IsChargedOnEvent`, las mismas reglas que cobran; no los calcules aparte. Cita este spec.

   Después corren completos `Modules.Projects.UnitTests` y `ArchitectureTests`, y compilan `src/Api` y `Modules.Projects.IntegrationTests`. El gate lo corre quien cierra
   la rama.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 1, 2 |
| CA-2 | 1, 2 |
| CA-3 | 1, 2 |
| CA-4 | 1, 2 |
| CA-5 | 1 (pruebas existentes en verde), 2 |

## 7. Atajos prohibidos

- Devolver sólo el primer hito de la fase, o unir los nombres en un texto.
- Repetir en el compositor qué hitos son de una fase, cuándo se cobran o cuándo se ofrece `RecordDelivery`, en vez de usar `OfPhase`, `IsChargedOnEvent` y `ForEpic`.
- Preguntar por los cobros dentro del ciclo de épicas, o leer el plan otra vez.
- Leer el plan por `IProjectsBillingPlanSource` en vez de `ProjectBillingPlanReader`: faltarían los hitos de las fases opcionales agregadas.
- Mandar montos, porcentajes, moneda o ids del hito.
- Cambiar permisos, reglas de entrega, la acción `RecordDelivery` o el comportamiento de `closingMilestones`.
- Quitar «milestone» de las palabras prohibidas de `NoResponseCarriesPricesRatesOrAmounts`, o exceptuar por prefijo o sufijo: sólo los dos nombres exactos.
- Probar `EventMilestonesAsync` u `OffersRecordDelivery` por separado: las pruebas entran por el tablero.

## 8. Lo que queda al criterio del implementador

- Los nombres de los métodos privados y del record privado, y si el filtro común es una función local.
- Los ayudantes de prueba, y si los casos de la teoría van juntos o en pruebas separadas, mientras no falte ninguno.
- La redacción de los comentarios, del README y de la regla, mientras digan lo de §2.

Risk: bajo. Es una lectura aditiva, sin migración ni cambios en el cobro. Lo delicado es que el aviso diga lo mismo que la entrega cobra: lo cubren los pasos 1 y 2.
