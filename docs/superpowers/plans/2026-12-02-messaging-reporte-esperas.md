# Reporte de mensajería: cada espera dentro de una conversación abierta — plan

Spec: [2026-12-02-messaging-reporte-esperas-design.md](../specs/2026-12-02-messaging-reporte-esperas-design.md). El owner aprobó D-1..D-10 el
2026-12-02 y, tras la medición, eligió «A: ruta aparte». El bloque 1 está hecho. **El bloque 2 no empieza hasta que apruebe el
contrato de la ruta (§ 4), D-11 y D-13.** Tarjeta: <https://trello.com/c/7ohHcTVW>. Rama `feature/messaging-reporte-esperas`. Dos bloques, un
implementador cada uno, un commit por tarea.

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

## Bloque 2 — agregación y ruta propia

`GET …/messaging/reports/waits/summary`. `summary`, su DTO, su respuesta y sus pruebas no cambian.

### Tarea 3 — DTO y agregador

`MessagingWaitsReportDto`, `WaitTimeDto`, `WaitPointDto` y `WaitAdvisorDto` (spec § 4.2) y un agregador puro que reutiliza percentiles,
promedio, buckets y calendario de `MessagingReportAggregator` sin copiarlos (pasan a `internal` los que hagan falta). `MessagingReportSummaryDto`
**no** gana campos. RED: build. Unitarias en `MessagingWaitsAggregatorTests` (nueva): `WaitsCarryCountsPercentilesAverageAndBuckets`,
`WaitTimesAreNullWithoutAnswers`, `WaitsCountOnlyBusinessHoursWhenTheConnectionHasASchedule` (X-12),
`TheWaitSeriesIsZeroFilledByTheLocalDayOfTheStart`, `WaitAdvisorsCreditWhoAnsweredAndChargeTheCurrentAssignee` (X-7, X-8).

### Tarea 4 — consulta, handler y ruta

- Consulta y validador con las reglas de `GetMessagingReportSummaryValidator` compartidas, no copiadas; tope de D-11 (92 días, 53 semanas, 12 meses)
  con `messaging.report.range_too_large`.
- Handler: `MessagingAuthorization.EnsureAsync`, una llamada a `WaitsAsync` para `[inicio del anterior, fin del actual)`, separación por
  `StartedAt`, horarios como en `summary` (la misma resolución, compartida), nombres de miembros y aviso de 250 000 filas.
- `GET /waits/summary` en `MessagingReportEndpoints`, con la política de `summary`, y registro en `QepServiceCollectionExtensions`.
- Unitarias: `TheWaitsRangeIsLimitedPerGrouping`; `MessagingReportQueryTests.MonthsAreLimitedTo24Buckets` sigue igual.
- Integración en `MessagingReportWaitsApiTests` (nueva): `TheWaitsReportCarriesTheSpecNumbers` (spec § 4.2),
  `WithoutThePermissionOrTheModuleItIsForbidden`, `BadFiltersAndLongRangesAreUnprocessable`, `TheWaitsReportDoesNotLeakAcrossTenants`.

### Tarea 5 — comentarios y reglas

Comentarios de `MessagingReportSource` y de `MessagingErrorCodes.ReportRangeTooLarge`, y la regla del orden de H-3 en
`.claude/rules/messaging.md`. `get_messaging_summary` no se toca (D-13). Si el owner elige la alternativa de D-13, la herramienta nueva es otra
tarea: contrato, prueba en `CopilotDirectoryToolsTests`, `EvalSetValidator` y README.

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
- **V-5** El toque de la encuesta (D-6) se reconoce con un escalar (`COALESCE((SELECT true … LIMIT 1), false)`) y no con `EXISTS`: en la primera
  medición el plan del barrido convertía el `EXISTS` en una tabla hash que leería `messages` entera, de todos los tenants. Mismo resultado.
- **V-6** `businessHoursApplied` sigue la regla de `summary`: alguna espera del periodo actual es de una conexión con horario, aunque esté pendiente y
  no tenga tiempo que medir. El spec dice «usó un horario de atención»; con otra regla, las dos pantallas dirían cosas distintas del mismo tenant.
- **V-7** Las reglas del filtro se comparten con un record base (`MessagingReportFilter`) y un validador genérico
  (`MessagingReportFilterValidator<T>`); una interfaz con un miembro `To` la rechaza el analizador (CA1716). Los periodos y el horario por
  conexión pasan del handler de `summary` a `MessagingReportSetup`, sin cambiar su lógica.
- **V-8** El aviso de 250 000 filas cuenta lo que devuelve `WaitsAsync`: los dos relojes y los dos periodos juntos.
- **V-9** Pruebas de más sobre las del spec, pedidas tras la revisión del bloque 1: los bordes de la ventana, `Reopened` como único cierre, el agente
  de IA y la encuesta de otra conexión o tenant, en `MessagingReportWaitsTests`.

## Resultado de la medición (Tarea 2, 2026-12-02)

**Son datos sintéticos en el PC de desarrollo, no el tiempo de producción.** Postgres `postgres:18-alpine` de Testcontainers con `fsync=off` y la
configuración por defecto (`shared_buffers` 128 MB, `work_mem` 4 MB, `jit=on`). No se tocó ninguna base real: no se sabe cuánto se parece
esta distribución a la de un tenant.

- **Volumen:** 2 973 136 mensajes (1 029 MB de tabla, 860 MB de índices sin el GIN de búsqueda, que se quitó para cargar) en 48 meses. Tenant A:
  2 162 165 mensajes y 40 000 conversaciones; tenant B: 810 971 y 15 000. Hilos: p50 27, p90 149, p99 199, 22 de más de 1 000 y el mayor de
  11 914. En A: 866 183 entrantes, 819 866 salientes, 476 116 eventos. 30 414 destinatarios de campaña y 5 726 programados, sólo en A.
- **Distribución:** cada conversación tiene episodios al azar dentro de una vida de hasta 400 días: entrante, 50 % repregunta, 40 % bot,
  85 % asesor, 40 % «gracias», 50 % `Resolved`, 40 % `Reopened` en el mismo instante, plantillas automáticas, reacciones y toques.
  Las filas se insertaron en orden de `created_at`.
- **Frío** = `pg_buffercache_evict_all()` antes: `shared_buffers` vacío, pero no la caché de disco del sistema. **Caliente** = las tres corridas siguientes.

| `EXPLAIN (ANALYZE, BUFFERS)` de `WaitsSql` | Mensajes en la ventana | Frío | Caliente |
| --- | --- | --- | --- |
| A, 7 + 7 días | 58 236 | 2,4 s | 2,4–2,5 s |
| **A, 92 + 92 días** | 409 307 | **5,6 s** | **5,7 s** |
| **B, 92 + 92 días** | 151 980 | **3,3 s** | **2,9–3,0 s** |
| A, 24 + 24 meses | 2 162 165 | 10,4 s | 9,9–10,9 s |
| A, 92 + 92 días, `jit=off` | 409 307 | 4,2 s | 4,1–4,7 s |
| B, 92 + 92 días, `jit=off` | 151 980 | 1,3 s | 1,3 s |
| A, 24 + 24 meses, `jit=off` | 2 162 165 | 9,1 s | 8,5–9,4 s |
| A, 92 + 92 días, `jit=off` e índice `(conversation_id, created_at)` | 409 307 | 2,7 s | 2,7 s |
| A, 24 + 24 meses, `jit=off` e índice `(conversation_id, created_at)` | 2 162 165 | 9,2 s | 8,7–8,8 s |

El índice y `jit=off` existieron sólo en ese contenedor, para comparar. `WaitsAsync` completo da lo mismo que el `EXPLAIN` (A: 2,4 s, 5,7 s y
10–12 s); devuelve 207 272 filas en A con 92 + 92 días (supera el aviso de 250 000 filas sólo con 24 + 24 meses: 1 097 583).

**Pasa de 1 s: se reabren D-7 y D-8.** No se creó índice ni se cambió el diseño. Qué se ve:

1. **JIT: entre 1,7 y 2,6 s** en cada consulta (hasta con 7 días), porque el costo estimado de los `LATERAL` supera `jit_above_cost`.
2. **Barrido:** con 7 + 7 días usa `IX_messages_tenant_created`; con 92 + 92 en A y en B el planificador prefiere recorrer `messages` entera.
3. **`LATERAL`:** entran por `IX_messages_thread` y leen el hilo completo (el de «después», con `BitmapAnd` de ese y de
   `IX_messages_tenant_created`); ahí ayuda el índice candidato. Con 24 + 24 meses no hay bordes que mirar y no ayuda.
4. **Ordenamientos:** a disco (27–29 MB por reloj con 92 + 92 días; 140–152 MB con 24 + 24 meses) por `work_mem` 4 MB.

**Referencia, el reporte de hoy con los mismos datos:** las dos llamadas a `LoadAsync` (actual y anterior) sumaron 8 s (A, 7 + 7), 51 s
(A, 92 + 92), 13 s (B, 92 + 92) y 254–265 s (A, 24 + 24 meses). Ese costo ya existe y no es de esta rama.
