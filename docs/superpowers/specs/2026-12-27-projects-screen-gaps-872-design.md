# 872 - Proyectos: tres datos que las pantallas no pueden decir sin el backend

- Tarjeta: <https://trello.com/c/qsjzuS5n>. Sigue a la 659 ([`2026-12-23-project-pre-invoice-email-659-design.md`](2026-12-23-project-pre-invoice-email-659-design.md)),
  la 784 ([`2026-12-25-project-schedule-changes-784-design.md`](2026-12-25-project-schedule-changes-784-design.md)) y la 786
  ([`2026-12-25-project-story-dependencies-786-design.md`](2026-12-25-project-story-dependencies-786-design.md)).
- Rama: `feature/projects-screen-gaps-872`, desde `develop` `da0aa5904`.

En las rutas, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Pedido, tal como lo trae el encargo de la tarjeta «[backend] Deuda: tres datos que las pantallas de Proyectos no pueden decir sin el backend»:

> 1. Envío de prefactura en curso. POST …/pre-invoice/send responde 412 concurrency.conflict mientras dura el reclamo (ProjectPreInvoiceSending.cs,
>    IsPreInvoiceBeingSent; SendLease 2 min). Es el mismo código de versión vieja, y la pantalla dice "El cobro cambió… vuelve a intentar" y reintentar
>    sigue fallando. Propuesta: código propio (p. ej. 409 projects.pre_invoice.send_in_progress).
> 2. "Proponer fechas" no mira dependencias. ProjectScheduleSuggestion.Propose ordena por épica y número y reparte por responsable sin leer
>    dependsOnStoryIds; el frontend aplica la propuesta con PUT …/schedule sin pasar por preview. Propuesta: que respete las dependencias; si no se puede,
>    que la respuesta diga qué filas quedarían en conflicto.
> 3. GET /projects/quotations/{quotationId}/project-preview sólo trae las fases; Project.CreateFromQuotation crea además una historia sin épica por cada
>    ítem suelto. Propuesta: looseStories[] en ProjectPreviewDto, aditivo.
>
> Lo que no cambia: rutas, permisos y los demás campos y códigos. Al integrar se comenta el contrato final en la tarjeta.

Criterios de aceptación de la tarjeta:

- (CA-1) Un envío de prefactura con otro en curso responde un código distinto del de la versión vieja, con una prueba.
- (CA-2) Una propuesta de fechas con dependencias no deja a una historia antes de su antecesora, o la respuesta nombra las que quedan en conflicto, con una prueba.
- (CA-3) La vista previa de un alcance con ítems sueltos los trae, con una prueba.

Escenarios: ninguno.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: ninguna

Decisiones pendientes del owner: ninguna; «En los tres casos el backend puede tomar la propuesta sin consultar». Atajos aprobados: ninguno. Términos
nuevos: ninguno. Se usan los de `docs/glosario.md`: **Prefactura** (`PreInvoice`), **Cobro** (`ProjectCharge`), **Cronograma** (`ProjectSchedule`),
**Dependencia** (`StoryDependency`), **Historia** (`ProjectStory`) y **Alcance cotizado** (`QuotedScope`). «Anterior» es la historia de la que otra depende, como en
`StoryDependencyGraph.PreviousOf`.

## 2. Diseño

### 2.1 El envío en curso

**Lo verificado en el código**

- `ApiExceptionHandler` responde 409 a `ResourceConflictException` y 412 a `RequestConcurrencyException`. Todo error de dominio es 422, así que un 409
  tiene que salir de Application.
- `ProjectCharge.IsPreInvoiceBeingSent` lo consulta un solo sitio de producción: `ProjectPreInvoiceSender.SendAsync`. Anular, responder y facturar no lo miran: durante
  un envío pasan, y su cambio gana (spec 659). Eso no cambia.
- Cuatro cosas suben la `version` del cobro: el guardado A (`SendPreInvoice`), el cierre (`FinishPreInvoiceSend`), el deshacer (`UndoPreInvoiceSend`) y lo
  que haga otra petición.
- Quotations ya resolvió lo mismo: `SendProjectQuotation.cs` mira primero la versión (412) y después responde 409 `quotation.send.in_progress`.
- Las dos pruebas que fijan el 412 son `SendProjectPreInvoiceHandlerTests.TheErrorsComeInTheOrderOfTheContract` y
  `SendProjectPreInvoiceApiTests.TwoSendsAtOnceSendOneEmail`.

**El cambio.** Donde hoy se lanza `RequestConcurrencyException`, `SendAsync` lanza
`ResourceConflictException(ProjectsErrorCodes.PreInvoiceSendInProgress, "Another send of this pre-invoice is already in progress.")`, con la constante nueva
`projects.pre_invoice.send_in_progress`. La comprobación queda en el mismo lugar del orden: `428`, `403`, `422 validation.failed`, los dos `404`, `412`,
`422 …closed`, `422 …billing_account_required`, **`409 …send_in_progress`**, `422 …customer_email_required`, `502 …email_failed`.

**Qué ve la pantalla en cada caso**, con el cobro en la versión 5 y un primer envío que lo deja en 6:

| Segundo envío | Respuesta | Por qué |
| --- | --- | --- |
| Con la 5, antes del guardado A: los dos leyeron la 5 | `412 concurrency.conflict` al guardar | Perdió la carrera de versión. No mandó nada |
| Con la 5, después del guardado A | `412 concurrency.conflict` en `FindExpectedAsync` | Su versión es vieja de verdad: el cobro ya dice `Sent` y ella no lo ha visto |
| Con la 6, mientras sale el correo | **`409 projects.pre_invoice.send_in_progress`** | Está al día y no hay nada que releer: hay que esperar |
| Con la 6, después de cerrar o deshacer (el cobro va en 7) | `412 concurrency.conflict` | Otra vez cambió |
| Con la 6, si el proceso murió y el reclamo venció (2 min) | Se envía | Nadie subió la versión |

La pantalla con la versión vieja recibe el 412, relee (hoy ya lo hace) y su siguiente intento recibe el 409. Lo que se rompía era ese segundo paso, que
repetía «el cobro cambió» sin que hubiera cambiado. El criterio se cumple con el orden actual: con el cobro al día, el código del envío en curso es distinto, y
quien trae una versión vieja recibe el de versión vieja porque eso es lo que le pasa.

**Para la pantalla:** después del 409 hay que releer el cobro antes de reintentar, porque terminar el envío sube la versión. Es la misma regla del 502.

- Decisión tomada: 409 `projects.pre_invoice.send_in_progress`; alternativa: 412 con otro código; se deshace con: cambiar la excepción en `SendAsync`. El 412 es «cambió desde que lo leíste», y acá no cambió; el 409 es lo que usa Quotations.
- Decisión tomada: la versión se sigue mirando antes que el envío en curso; alternativa: mirar primero el envío, para que también la versión vieja reciba 409; se deshace con: mover la comprobación antes de `FindExpectedAsync`. Se dejó así porque es el orden de todas las escrituras de un cobro y el de Quotations, y porque una versión vieja no autoriza a decir nada más del cobro.

Descartado:

- **Traducir a 409 el 412 del perdedor del guardado A.** Ahí también pudo ganar un anular o un responder: decir «se está enviando» sería inventar.
- **Mandar `retryAfter` o un campo `sending` en el cobro.** Nadie lo pidió.
- **Ponerlo en `ProjectConflicts`.** Esa clase es del estado del proyecto; este conflicto es de un cobro, como `ChargeMilestoneAlreadyCharged`, que se lanza donde se decide.

### 2.2 Proponer fechas con dependencias

**Lo verificado en el código**

- La única regla de choque es `ProjectScheduleShift.Clash`: choca si el inicio de la dependiente (o su fecha objetivo, sin inicio) es menor **o igual** al fin de la
  anterior (su fecha objetivo o, sin ella, su inicio). No pueden compartir día. Una anterior en `Done` no choca, y sin fechas de un lado tampoco.
  Que la **dependiente** esté en `Done` no la exime.
- No hay ciclos guardados: `Project.SetStoryDependencies` los rechaza y `projects.version` cubre la carrera. `ProjectScheduleShift` igual falla con
  `InvalidOperationException` si encuentra uno.
- Una anterior puede faltar en la carga (consultas partidas); `StoryDependencyGraph.PreviousOf` la ignora.
- `CandidatesOf` trae las historias sin **ninguna** fecha y fuera de `Done`. Por eso una anterior sin fechas y sin terminar es siempre otra candidata.
- El `PUT …/schedule` guarda lo que recibe: no corre ni rechaza por dependencias.
- `ProjectScheduleSuggestion.Propose` y el DTO se construyen en un solo sitio cada uno (más el retorno vacío del handler).

**El algoritmo**, en `ProjectScheduleSuggestion.Propose`:

1. Las candidatas se recorren en orden de dependencias: de las que ya tienen todas sus anteriores candidatas puestas, va la primera según `CandidatesOf`
   (épica y número). Es un orden total, y sin dependencias es exactamente el de hoy.
2. Cada fila sigue como hoy: un responsable, o una épica sin responsable. La historia empieza en el mayor de dos días: el siguiente libre de su
   fila y el primer día hábil posterior al fin más tardío de sus anteriores, sean candidatas ya puestas o historias con fecha. Las hechas no cuentan, y una anterior que
   terminó antes de `startsOn` no atrasa nada.
3. La fila avanza hasta el fin de esa historia. El hueco que deje la espera **no** se rellena con una historia posterior.
4. Lo que no cabe en los cinco años sigue siendo `422 validation.failed` en `hoursPerDay`.

`changes` y `withoutEstimate` van en el orden en que se armaron, así que una anterior siempre sale antes que su dependiente, también si el `PUT` se manda en tandas.

**Lo que la propuesta no puede arreglar.** Una historia que **ya tiene fechas** y depende de una candidata puede quedar empezando antes de que ésta termine. Las que
ya tienen fechas no se mueven, así que el choque puede ser inevitable, y la pantalla aplica la propuesta sin pasar por `preview`. Sin nombrarlo, el CA-2 no se
cumple. Por eso la respuesta gana `conflicts: [{ storyId, dependsOnStoryId }]`, con la forma y el DTO que ya usa `preview` (`ProjectScheduleConflictDto`): los choques
que quedarían y tocan alguna historia de `changes`. `storyId` es siempre una historia que ya tenía fechas: entre las propuestas no queda ninguno. Los choques que ya existían entre
historias con fechas no salen; ésos los dice `dependencyConflict` del `GET`. Viaja siempre, `[]` sin ninguno.

**El 422 que nombra a la culpable.** Una anterior con una fecha lejana (un año mal escrito) hace que lo que viene detrás no quepa, y el texto de hoy («elige una fecha de inicio
anterior») mandaría a corregir lo que no es. Si una historia no cabe y **sin las fechas guardadas sí cabía**, el mensaje nombra la historia con fecha de la que viene la
espera, aunque haya llegado de forma indirecta (por otra propuesta de la que depende, o porque su fila quedó corrida):
`HU-2 no se puede proponer después de HU-1: no cabe en los cinco años siguientes a la fecha de inicio. Revisa las fechas de HU-1.` El código y la clave no cambian.
Si tampoco cabía sin ellas, o ninguna fecha guardada la corrió, queda el texto de hoy. Para saberlo, cada fila y cada historia propuesta llevan la historia con fecha que
originó su posición y la posición que tendrían sin las fechas guardadas (el máximo entre su fila y los fines de **todas** sus anteriores propuestas, calculados igual).
Las fechas propuestas y `conflicts` no cambian.

**Las piezas, todas en Domain** (el handler sólo pasa `conflicts` al DTO):

```csharp
// StoryDependencyGraph (internal)
/// Las de `stories`, cada una después de sus anteriores que estén en la lista; entre las que ya pueden ir, la que venga antes.
public List<ProjectStory> InDependencyOrder(IReadOnlyList<ProjectStory> stories);

// ProjectScheduleShift
internal static StoryScheduleChange DatesOf(ProjectStory story);        // hoy private
internal static DateOnly? EndOf(StoryScheduleChange dates);             // hoy private
/// La anterior no hecha que termina más tarde; empatadas, la de menor número. null si ninguna tiene fin.
internal static ProjectStory? LatestPreviousOf(IEnumerable<ProjectStory> previous, IReadOnlyDictionary<Guid, StoryScheduleChange> dates);
/// Los choques con esas fechas que tocan alguna de `touched`, por número.
internal static IReadOnlyList<StoryDependencyConflict> ConflictsTouching(
    Project project, IReadOnlyDictionary<Guid, StoryScheduleChange> dates, IReadOnlySet<Guid> touched);

// ProjectScheduleSuggestion
public sealed record ProjectScheduleProposal(
    IReadOnlyList<StoryScheduleChange> Changes, IReadOnlyList<Guid> WithoutEstimate, IReadOnlyList<StoryDependencyConflict> Conflicts);
```

El orden topológico, «la anterior que termina más tarde» y el filtro de choques ya existen dentro de `ProjectScheduleShift`. Se **extraen** y `Shift` pasa a usarlos; no
se copian. `InDependencyOrder` usa una `PriorityQueue<ProjectStory, int>` con la posición en la lista de entrada, sin recursión, y lanza `InvalidOperationException` ante un
ciclo. `Shift` le entrega las historias de `WithDependents(fixedRows)` por número: sus fechas no dependen del orden, y si varias no caben nombra una
de forma estable. El primer día hábil después de un fin sale de `ProjectSchedule.CountWorkingDaysThrough`, como en el corrimiento.

- Decisión tomada: el hueco de una espera no se rellena; alternativa: adelantar en la fila la siguiente historia que quepa; se deshace con: buscar el primer tramo libre en vez del final de la fila. Rellenar cambia el orden por épica y número, que es el contrato de `suggest`.
- Decisión tomada: `conflicts` nombra las historias con fecha que la propuesta deja en choque; alternativa: callarlas y que las muestre el `GET` después de guardar; se deshace con: quitar el campo antes de que el frontend lo use.
- Decisión tomada: una anterior cuya fecha no deja caber a su dependiente es 422 y la nombra; alternativa: proponerla ignorando esa dependencia y sumarla a `conflicts`; se deshace con: tratar esa anterior como sin fecha en `LatestPreviousOf`. Un trabajo que no cabe ya es 422, y esa fecha casi siempre es un error que conviene corregir.

Descartado:

- **Correr también las historias con fecha.** `suggest` sólo propone para las que no tienen, y correr es lo que hace `preview`.
- **Que el `PUT` corra o rechace por dependencias.** Cambia una ruta que la tarjeta no toca.
- **Un campo `dependencyConflict` por fila de `changes`.** Siempre sería `false`.
- **Ordenar por la cola de `InDependencyOrder` de hoy.** Es por llegada: cambiaría el orden actual en cuanto hubiera una dependencia.

### 2.3 Los ítems sueltos en la vista previa

`GetProjectQuotationPreviewHandler` arma `epics` desde `QuotedScope.IncludedPhases` e ignora `QuotedScope.Items`, que `Project.CreateFromQuotation` convierte en
historias sin épica, después de las de las fases y en el orden del alcance. `ProjectPreviewDto` gana al final:

```csharp
IReadOnlyList<ProjectPreviewStoryDto> LooseStories   // looseStories: [{ itemId, title }]
```

Sale de `scope.Items`, en su orden, con la misma conversión de las historias de una fase. Viaja siempre, `[]` si no hay ninguno. El comentario del DTO hoy dice que
los sueltos «no se muestran acá: el contrato no tiene dónde»; pasa a decir que viajan aparte porque nacen sin épica, y que la pantalla los necesita para no
mostrar menos historias de las que se crean (BFF).

- Decisión tomada: una lista aparte; alternativa: una épica con `phaseId` nulo; se deshace con: cambiar el armado en el handler. Una épica falsa rompería el tipo de `phaseId`, y el tablero no la tiene.

### 2.4 Contrato final

| Ruta | Cambio |
| --- | --- |
| `POST …/projects/{id}/charges/{chargeId}/pre-invoice/send` | Con otro envío en curso y el cobro al día: `409 projects.pre_invoice.send_in_progress` (antes `412 concurrency.conflict`). La versión vieja sigue en `412 concurrency.conflict` |
| `POST …/projects/{id}/schedule/suggest` | `{ changes[], withoutEstimate[], conflicts[{ storyId, dependsOnStoryId }] }`. `changes` respeta las dependencias. Mismos errores; el `422` en `hoursPerDay` puede traer el texto que nombra las dos historias |
| `GET …/projects/quotations/{quotationId}/project-preview` | Gana `looseStories[{ itemId, title }]` |

Sin migración, permisos, rutas, eventos ni auditoría nuevos. Se registra en el comentario de cierre, y quien cierra la rama crea la tarjeta `[frontend]`. No es
obligatorio desplegar los dos a la vez: dos cambios son campos nuevos y el tercero cambia un error que ya impedía enviar.

## 3. Código a imitar

| Pieza | Archivo que ya lo hace |
| --- | --- |
| 409 de un envío en curso, después de la versión | `src/Modules/Quotations/Modules.Quotations.Application/SendProjectQuotation.cs`: `quotation.send.in_progress` |
| 409 lanzado desde un caso de uso de cobros | `P.Application/ProjectCharges.cs`: `SaveDeliveryRevertAsync` |
| Constante de error con su resumen | `P.Domain/ProjectsErrorCodes.cs`: `PreInvoiceEmailFailed` |
| Orden topológico, fin más tardío y filtro de choques | `P.Domain/ProjectScheduleShift.cs`: `InDependencyOrder`, `Shift` |
| Recorrido del grafo con cola | `P.Domain/StoryDependencyGraph.cs`: `WithDependents` |
| 422 que nombra las dos historias | `P.Domain/ProjectScheduleShift.cs`: `DoesNotFit` |
| `conflicts` en una respuesta | `P.Application/ProjectSchedulePreview.cs`: `ProjectSchedulePreviewDto` |
| Historias de la vista previa | `P.Application/ProjectsFromQuotation.cs`: `GetProjectQuotationPreviewHandler` |
| Pruebas de dependencias en memoria | `T.UnitTests/ProjectScheduleShiftTests.cs`: `Depends`, `Stored`, `Done` |
| Dependencias por HTTP | `T.IntegrationTests/ProjectStoryDependenciesApiTests.cs`: `SaveDependenciesAsync`, `StoryOf` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Reglas duras»: TDD con RED y GREEN literales; no inventar; «Specs, planes y contratos no piden aprobación».
- `CLAUDE.md`, «Convenciones del backend»: backend for frontend, con el motivo en el DTO; las colecciones viajan completas, incluso vacías; ningún status se arma a mano.
- `CLAUDE.md`, «Cómo se escriben los mensajes»: español colombiano, tuteando.
- `CLAUDE.md`, «Gotchas generales»: los `.cs` se editan con la herramienta de edición, con rutas absolutas del worktree.
- `CLAUDE.md`, «Verificación»: integración filtrada por nombre, con Kiri; el implementador no corre el gate.
- `.claude/rules/projects.md`: «Dependencias y corrimiento» (la regla de choque vive sólo en `Clash`; se recorre con `StoryDependencyGraph`), «Guardar y proponer fechas del
  cronograma» (`suggest` no escribe; su orden y sus filas viven sólo en `ProjectScheduleSuggestion`) y «Enviar la prefactura guarda antes de mandar».
- `.claude/rules/pruebas-y-entorno-local.md`: `-- xUnit.MaxParallelThreads=4` en la integración de Projects.
- `docs/atajos.md` del plugin `qcode-dev-ai`.

## 5. Archivos

Todos se modifican; no se crea ninguno.

- `P.Domain/ProjectsErrorCodes.cs`: `PreInvoiceSendInProgress`, con su resumen (409).
- `P.Application/ProjectPreInvoiceSending.cs`: el 409 y el comentario del orden, que hoy dice «un envío en curso (412)».
- `P.Api/ProjectsEndpoints.cs`: `ProducesProblem(StatusCodes.Status409Conflict)` en `pre-invoice/send`.
- `P.Domain/StoryDependencyGraph.cs`: `InDependencyOrder`, y su resumen, que nombra a quienes lo usan.
- `P.Domain/ProjectScheduleShift.cs`: extrae `LatestPreviousOf` y `ConflictsTouching`, abre `DatesOf` y `EndOf` y usa el orden del grafo.
- `P.Domain/ProjectScheduleSuggestion.cs`: la propuesta con dependencias, `Conflicts`, el 422 que nombra y los resúmenes que describen el orden.
- `P.Application/ProjectScheduleSuggestions.cs`: `Conflicts` en el DTO, con su motivo, y en el handler.
- `P.Application/ProjectBoardDtos.cs`: `ProjectPreviewDto.LooseStories` y el comentario que hoy dice que no se muestran.
- `P.Application/ProjectsFromQuotation.cs`: llena `LooseStories`.
- `T.UnitTests/SendProjectPreInvoiceHandlerTests.cs`: el código del envío en curso y el de la versión vieja durante un envío.
- `T.UnitTests/ProjectScheduleSuggestionTests.cs`: las dependencias en la propuesta.
- `T.UnitTests/SuggestProjectScheduleHandlerTests.cs`: `Conflicts` en la respuesta.
- `T.UnitTests/ProjectFromQuotationHandlerTests.cs`: los ítems sueltos.
- `T.IntegrationTests/SendProjectPreInvoiceApiTests.cs`: 409 y 412 por HTTP.
- `T.IntegrationTests/ProjectScheduleChangesApiTests.cs`: la propuesta con dependencias guardadas, y la lista de propiedades de la respuesta.
- `T.IntegrationTests/ProjectsFromQuotationApiTests.cs`: `looseStories` por HTTP.
- `README.md`: el párrafo «Enviar (tarjeta 659)», la fila de `suggest` y la de `project-preview`.
- `.claude/rules/projects.md`: «Guardar y proponer fechas», «Dependencias y corrimiento» y «Enviar la prefactura».

`docs/glosario.md` no cambia. `docs/estado.md` lo actualiza quien mergea, en `develop`. Los specs 659, 784 y 786 son históricos y no se tocan.

## 6. Pasos

Un solo bloque y un implementador, con tres commits. En cada uno la prueba va primero, y los documentos de ese cambio van en el mismo commit.

### Commit 1 — `fix: tell a pre-invoice send in progress apart from a stale version` (CA-1)

1. `SendProjectPreInvoiceHandlerTests.TheErrorsComeInTheOrderOfTheContract`: con `sending` y su versión actual, espera `ResourceConflictException` con
   `projects.pre_invoice.send_in_progress`. Se suma `sending` con la versión anterior a la actual, que espera `RequestConcurrencyException` con `concurrency.conflict`. Siguen sin salir
   correos y sin guardados.

   RED: la prueba falla porque llega `RequestConcurrencyException`. Escribe el código esperado como literal, para que el fallo no sea de compilación. Cambio: la constante y la
   excepción de §2.1.

2. `SendProjectPreInvoiceApiTests.TwoSendsAtOnceSendOneEmail`, con el correo retenido: el envío con la versión vieja es 412 `concurrency.conflict` y el de la versión recién leída, **409**
   `projects.pre_invoice.send_in_progress`. Después de soltar el correo y de que el primero responda 200, reintentar con esa misma versión leída durante el envío es 412. Un
   solo correo intentado.

3. `ProducesProblem` 409 en el endpoint, el comentario de `ProjectPreInvoiceSender`, el README (el 409 en el orden; releer antes de reintentar) y la viñeta «Enviar la prefactura» de la
   regla: el envío en curso es 409, y se mira después de la versión.

### Commit 2 — `feat: respect story dependencies when suggesting dates` (CA-2)

4. **Refactor, sin cambio de comportamiento:** mueve `InDependencyOrder` a `StoryDependencyGraph` y extrae `LatestPreviousOf` y `ConflictsTouching`. `ProjectScheduleShiftTests` y
   `PreviewProjectScheduleHandlerTests` siguen en verde sin tocarlas. Va en este commit.

5. `ProjectScheduleSuggestionTests`, con `Start` = jueves 2026-12-24, 8 horas por día y los `Holidays` de la clase (25, 26 y 27 de diciembre no son hábiles). Las historias sin responsable de
   una épica son una sola fila.

   | Prueba | Caso | Espera |
   | --- | --- | --- |
   | `AStoryStartsTheWorkingDayAfterTheOneItDependsOn` | HU-1 (16 h, Diseño) y HU-2 (8 h, Desarrollo); HU-2 depende de HU-1 | HU-1 24–28 dic; HU-2 29 dic; `Conflicts` vacío |
   | `APreviousStoryWithAHigherNumberGoesFirst` | HU-1 (8 h), HU-2 (16 h) y HU-3 (8 h) en Diseño; HU-1 depende de HU-2 | En este orden: HU-2 24–28, HU-1 29, HU-3 30 |
   | `AChainCrossesTheLinesAndLeavesItsGap` | Diseño con 8, 16, 8 y 8 h; HU-1, HU-3 y HU-4 de Lina; HU-2 depende de HU-1 y HU-3 de HU-2 | HU-1 24; HU-2 28–29; HU-3 30; HU-4 31 (Lina queda libre el 28 y el 29) |
   | `ADatedPreviousStoryHoldsTheOneThatDependsOnIt` (teoría) | HU-2 (8 h) depende de HU-1, con inicio y fin guardados | (28, 29) → 30; (29, sin) → 30; (sin, 29) → 30; (sin, sábado 26) → 28; (sin, 24) → 28; (sin, 20) → 24 |
   | `ADonePreviousStoryDoesNotHold` (teoría) | HU-1 en `Done`: con fechas 28–29, y sin fechas | HU-2 el 24 en los dos |
   | `TheLatestPreviousStoryDecides` | HU-3 depende de HU-1 (termina el 28) y de HU-2 (termina el 30) | HU-3 el 31 |
   | `ADatedStoryLeftBeforeItsPreviousOneIsNamed` | HU-1 (16 h) sin fechas; HU-2 fechada 28–29 depende de HU-1; HU-3 y HU-4 fechadas el 28 y HU-4 depende de HU-3 | HU-1 24–28; `Conflicts` = (HU-2, HU-1) y nada más. Con HU-2 en 29–30, vacío |
   | `AFarPreviousStoryIsNamedWhenItDoesNotFit` (teoría, sin días no laborables) | HU-2 (16 h) depende de HU-1, con fecha objetivo 2040-01-02, y con 2031-12-23 | 422 `validation.failed`, clave `HoursPerDay`, con el texto literal de §2.2 |
   | `AProposedPreviousStoryKeepsTheGenericMessage` | 1 hora por día, sin días no laborables; HU-1 (1827 h, Diseño) y HU-2 (1 h, Desarrollo) que depende de ella | 422 con el texto de hoy |

   RED: para ver las filas de fechas fallar por comportamiento, agrega primero `Conflicts` vacío al record y corre; la evidencia es que HU-2 sale el 24. Cambio: §2.2. Las pruebas
   que ya estaban siguen en verde sin tocarlas: sin dependencias nada cambia.

6. `SuggestProjectScheduleHandlerTests`:
   - `TheConflictsLeftByTheProposalTravel`: HU-1 sin fechas (16 h) y HU-2 fechada el 2026-12-28 que depende de ella → `Conflicts` trae el par con sus ids y `Changes` sólo HU-1.
   - `WithoutCandidatesTheListsAreEmptyAndTheCalendarIsNotRead` afirma también `Conflicts` vacío.

7. `ProjectScheduleChangesApiTests`:
   - `TheSuggestionSkipsHolidaysRepeatsAndWritesNothing`: las propiedades son `["changes", "withoutEstimate", "conflicts"]` y `conflicts` va vacío.
   - `TheSuggestionRespectsTheSavedDependencies`: HU-1 depende de HU-4 y HU-3 de HU-2 (dos `PUT …/dependencies`), y HU-3 queda con fechas 2026-12-24 a 2026-12-24. `suggest` desde el
     2026-12-24 con 8 horas propone, en orden, HU-2 el 24, HU-4 el 24 y HU-1 el 28; `conflicts` es (HU-3, HU-2). Al mandar esos `changes` tal cual al `PUT …/schedule`,
     `dependencyConflict` queda en `false` en HU-1 y en `true` en HU-3.

8. README, fila de `suggest`: respeta las dependencias (con la regla de `dependencyConflict`), el orden, el hueco, `conflicts` y el texto del 422. En la regla, «Guardar y proponer
   fechas» dice que el orden es el de dependencias, y dentro de él épica y número, y que una historia con fechas no se mueve, sino que se nombra en `conflicts`. «Dependencias y
   corrimiento» suma que la propuesta usa los mismos `Clash`, `LatestPreviousOf` e `InDependencyOrder`.

### Commit 3 — `feat: show the loose items in the project preview` (CA-3)

9. `ProjectFromQuotationHandlerTests`:
   - `ThePreviewListsTheLooseItemsInTheirOrder`: un alcance con los sueltos «Capacitación» y «Manual» → `LooseStories` con esos títulos y los ids de sus ítems, y ninguno en `Epics`.
   - `ThePreviewWithoutLooseItemsHasAnEmptyList`: lista vacía, no nula.

   RED: de compilación, `ProjectPreviewDto` no tiene `LooseStories`. Cambio: §2.3.

10. `ProjectsFromQuotationApiTests.ThePreviewShowsTheEpicsAndTheExcludedOptionalPhase` afirma además `looseStories` con el ítem `TrainingItem`, «Capacitación». `NoResponseCarriesPricesRatesOrAmounts` sigue en
    verde sin tocarla.

11. El comentario del DTO y la fila de `project-preview` del README.

### Comandos

Antes de la integración, mira que no haya otra corrida en la máquina.

```powershell
dotnet test tests/Modules/Projects/Modules.Projects.UnitTests --filter "FullyQualifiedName~SendProjectPreInvoiceHandlerTests|FullyQualifiedName~ProjectSchedule|FullyQualifiedName~SuggestProjectSchedule|FullyQualifiedName~ProjectFromQuotationHandlerTests"
dotnet test tests/Modules/Projects/Modules.Projects.IntegrationTests -e DOCKER_HOST=npipe://./pipe/kiri --filter "FullyQualifiedName~TwoSendsAtOnceSendOneEmail|FullyQualifiedName~TheSuggestionSkipsHolidaysRepeatsAndWritesNothing|FullyQualifiedName~TheSuggestionRespectsTheSavedDependencies|FullyQualifiedName~ThePreviewShowsTheEpicsAndTheExcludedOptionalPhase|FullyQualifiedName~NoResponseCarriesPricesRatesOrAmounts" -- xUnit.MaxParallelThreads=4
```

Al final corren completos `Modules.Projects.UnitTests` y `ArchitectureTests`, y compila `src/Api`. El gate lo corre quien cierra la rama.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 1, 2 |
| CA-2 | 5, 6, 7 |
| CA-3 | 9, 10 |

## 7. Atajos prohibidos

- Comparar fechas de dependencias en `ProjectScheduleSuggestion` o en el handler en vez de usar `Clash` y `EndOf`.
- Copiar el orden topológico, el fin más tardío o el filtro de choques en vez de extraerlos de `ProjectScheduleShift`.
- Llamar a `Shift` sobre la propuesta para «arreglarla»: las filas del cuerpo son fijas y movería historias con fechas.
- Ordenar una vez por dependencias y perder el orden por épica y número, o repetir pasadas hasta que no haya choques.
- Leer `ProjectStory.Dependencies` contra un diccionario de historias: puede faltar una.
- Atrapar el 422 de lo que no cabe, o quitar en silencio la dependencia que lo causa.
- Lanzar el 409 desde Domain, armar el status en el endpoint o mapear un código en `ApiExceptionHandler`.
- Cambiar el 412 de la versión vieja, el del guardado A, `SendLease`, o hacer que anular o responder miren el envío en curso.
- Contar los ítems sueltos sin mandarlos, o meterlos en una épica inventada.
- Relajar las pruebas de `ProjectScheduleShiftTests` o las que ya tenía `ProjectScheduleSuggestionTests` para que pase el refactor.
- Probar por separado `InDependencyOrder`, `LatestPreviousOf` o `ConflictsTouching`: las pruebas entran por `Propose` y `Shift`.

## 8. Lo que queda al criterio del implementador

- Los nombres de los ayudantes internos y privados, y si el 422 que nombra es un método aparte o una sobrecarga de `DoesNotFit`.
- Los ayudantes de prueba, y si los casos de una teoría van juntos o separados, mientras no falte ninguno.
- Cómo `Facts` recibe los ítems sueltos en `ProjectFromQuotationHandlerTests`.
- La redacción de los comentarios, del README y de la regla, mientras digan lo de §2. El texto del 422 y los códigos sí son literales.

Risk: bajo. Sin migración, permisos ni escrituras nuevas. Lo delicado es el refactor de `ProjectScheduleShift`, que `preview` también usa: lo cubren sus pruebas, que no se tocan.
