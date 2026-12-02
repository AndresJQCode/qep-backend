# Reporte de mensajería: cada espera dentro de una conversación abierta — plan

Spec: [2026-12-02-messaging-reporte-esperas-design.md](../specs/2026-12-02-messaging-reporte-esperas-design.md), aprobado por el
owner el 2026-12-02 con D-1..D-10 según sus recomendaciones y el contrato aditivo `waits`. Tarjeta:
<https://trello.com/c/7ohHcTVW>. Rama `feature/messaging-reporte-esperas`. Dos bloques, un implementador cada uno, un commit por tarea.

Reglas: RED antes de GREEN (un RED de compilación se prueba con el build, sin contenedores); integración filtrada por el nombre de
cada prueba mientras se itera; la clase del reporte y `ArchitectureTests` completas, una vez, al cerrar el bloque; el gate lo corre quien
cierra la rama. Los ejemplos X-1..X-14 del spec son los casos de prueba: si uno no cuadra se revisa a mano y se reporta, no se ajusta.
`MessagingReportApiTests.TheScenarioProducesTheSpecNumbers` pasa **sin editarse**.

## Bloque 1 — extracción

### Tarea 1 — `IMessagingReportSource.WaitsAsync`

- `Modules.Messaging.Application/MessagingReportDtos.cs`: `ReportWaitClock` (`AnyReply`, `AdvisorReply`), `ReportWaitOutcome` (`Pending`,
  `Answered`, `ResolvedWithoutReply`) y `ReportWaitRow(Clock, ConnectionId, AssignedMemberId, StartedAt, EndedAt, Outcome,
  AnsweredByMemberId)`. Son filas internas del puerto, no contrato HTTP.
- `GetMessagingReportSummary.cs`: `WaitsAsync(tenantId, startUtc, endExclusiveUtc, channel, cancellationToken)` en el puerto. El handler
  **no** lo llama todavía (Tarea 4).
- `MessagingReportSource.cs`: fragmentos `HumanAuthor` (sale de partir `HumanReply`, que queda como `Reply AND HumanAuthor`), `WaitInbound`
  y `WaitBoundary`; el SQL de § 5 del spec en `WaitsSql` (`internal`, para poder medir el mismo texto).
- RED 1 (build): `MessagingReportWaitsTests` contra un puerto que no existe. RED 2 (integración): el método existe y devuelve `[]`.
- Pruebas, en `Modules.Messaging.IntegrationTests/MessagingReportWaitsTests.cs`, con los ayudantes de siembra de `MessagingReportApiTests`:
  `EveryWaitOfAnOpenConversationIsExtracted` (X-1), `ABotReplyClosesOnlyTheAnyReplyClock` (X-2, X-10),
  `ResolvingWithoutReplyingClosesTheWaitWithoutATime` (X-3 y el «Resolver» de un chatbot), `AReactionOrASurveyTapDoesNotStartAWait`
  (X-4, X-13), `AWaitBelongsToThePeriodWhereItStarts` (X-5, X-6), `AutomaticSendsAndTransfersDoNotCloseAWait` (X-7, X-8, X-9),
  `AReopeningAndItsInboundAtTheSameInstantStartAWait` (X-11), `ImportedHistoryNeitherStartsNorClosesAWait` (X-14),
  `WaitsRespectTheChannelAndDoNotLeakAcrossTenants`.

### Tarea 2 — medición

`EXPLAIN (ANALYZE, BUFFERS)` de `WaitsSql` en un Postgres de Testcontainers con datos sintéticos: 92 días y 24 meses (cada uno más su
periodo anterior), un hilo de miles de mensajes, en frío y en caliente. Umbral: si 92 días pasa de 1 s no se crea un índice ni se cambia el
diseño; se reporta y se reabren D-7 y D-8. El resultado queda al final de este plan y en la tarjeta.

## Bloque 2 — agregación y contrato

### Tarea 3 — DTO y agregador

`MessagingReportWaitsDto`, `WaitTimeDto`, `WaitPointDto`, `WaitAdvisorDto`, `MessagingReportSummaryDto.Waits` al final, y el cálculo en
`MessagingReportAggregator`. RED: build. Unitarias en `MessagingReportAggregatorTests`:
`WaitsCarryCountsPercentilesAverageAndBuckets`, `WaitTimesAreNullWithoutAnswers`,
`WaitsCountOnlyBusinessHoursWhenTheConnectionHasASchedule` (X-12), `TheWaitSeriesIsZeroFilledByTheLocalDayOfTheStart`,
`WaitAdvisorsCreditWhoAnsweredAndChargeTheCurrentAssignee` (X-7, X-8), `WaitsDoNotChangeTheSessionBlocks`.

### Tarea 4 — handler

Una llamada a `WaitsAsync` para `[inicio del anterior, fin del actual)`, separación de periodos por `StartedAt`, nombres de los miembros que
sólo aparecen en esperas y el aviso de 250 000 filas. Integración: `MessagingReportApiTests.TheReportCarriesTheWaitsBlock` (agregado de § 3.3).

### Tarea 5 — copiloto y reglas

Descripción de `get_messaging_summary`, `CopilotDirectoryToolsTests.TheMessagingSummaryHasNoMessageText` en verde, comentarios de
`MessagingReportSource` y la regla del orden de H-3 en `.claude/rules/messaging.md`.

## Desviaciones internas

- **V-1** El spec pone la condición de los `LATERAL` en el `ON` (`ON t.prev_in IS NULL`, `ON t.end_at IS NULL`). Ahí es un filtro de la unión:
  Postgres puede ejecutar el `LATERAL` para cada fila y descartar después. Va dentro del `WHERE` del `LATERAL`, junto con `t.is_in`, como
  ya hace la consulta de sesiones con `si.at IS NOT NULL`. El resultado es el mismo.
- **V-2** `WaitBoundary` excluye los eventos `imported`, como `ResolutionsAsync`: el spec (§ 3.1) no lo dice para el cierre, pero X-14 sí
  («lo importado no cuenta») y su `created_at` es la hora de la importación. Hoy la importación no escribe eventos.
- **V-3** Las pruebas nuevas reutilizan los ayudantes de siembra de `MessagingReportApiTests`, que pasan de `private` a `internal`. Ninguna
  prueba de esa clase cambia.
- **V-4** La medición no deja una prueba en el repo: sembrar millones de filas no cabe en la corrida normal y no hay precedente de pruebas
  explícitas. Quedan aquí la distribución y los números.
