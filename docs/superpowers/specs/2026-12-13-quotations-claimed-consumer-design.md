# Inbox/outbox genérico 7/11: Quotations al `ClaimedOutboxConsumer` de BuildingBlocks — diseño

Fecha: 2026-12-13. Rama: `feature/quotations-claimed-consumer` (base `develop` f7864e89b). Repo: `qep-backend`.
Tarjeta: <https://trello.com/c/hrHmricd>. Origen: seguimiento de <https://trello.com/c/CmzpFA0e> (merge `9fd07b518`).
Spec base: [`2026-12-12-generic-inbox-outbox-design.md`](2026-12-12-generic-inbox-outbox-design.md) §2 (tabla de diferencias,
fila 8, y «Rebanadas siguientes», punto 7).

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> Qué: Quotations tiene su copia en Messaging/ClaimedOutboxConsumer.cs y su reclamo del inbox. La usa QuotationsWmsEventsProcessor.
> Semántica FixedLease, igual que Purchases (reclamo fijo de 2 min, ScheduleRetry con la curva, marca condicional, ScheduleRetry
> público).
> Arreglo: pasar a BuildingBlocks.Infrastructure.Messaging con ClaimMode.FixedLease. Entidad del inbox → IInboxEntry, proyección →
> IOutboxEntry. Borrar la copia. Si ya se hizo la tarjeta de Purchases (6/11), la base exige transacción en la marca: confirmar que
> quien llama la abre.

**Criterios de aceptación (de la tarjeta):**

1. **CA-1:** sin cambio de comportamiento ni de esquema (sin migración).
2. **CA-2:** se saca Quotations de `InboxOutboxConsolidationTests` y se actualiza `MultiReplicaInventory`.
3. **CA-3:** integración de Quotations filtrada a `QuotationsWmsEventsProcessor`, en verde.

**Lo que dice el código (verificado, gana sobre la tarjeta):**

- La copia está donde dice la tarjeta: `src/Modules/Quotations/Modules.Quotations.Infrastructure/Messaging/ClaimedOutboxConsumer.cs`
  (con el record `ClaimedMessage`) y `QuotationsInboxClaims` dentro de `Persistence/QuotationsInbox.cs`, el único archivo de
  Quotations con `ON CONFLICT (consumer, message_id)`. Su único usuario es `QuotationsWmsEventsProcessor` (consumidor
  `quotations.wms-events`, evento `wms.outbound.packed.v1`, curva 5 s, 30 s, 5 min, `ErrorAfterAttempts = 3`), que lo expone como
  `internal Claims`; **ninguna prueba usa `Claims`**, ni el `ScheduleRetryAsync(message)` público de la copia.
- La base en `FixedLease` reproduce la copia sin cambiarla: mismo lote LINQ (evento, sin fila terminada ni reclamo vigente, por
  `OccurredAt`, 20, `Count == 20`); reclamo con `[ClaimLease]` = `now + 2 min` en el `INSERT` y en el `ON CONFLICT`
  (`ClaimedOutboxOptions.DefaultClaimLease` = 2 min, igual que `ClaimLease` de la copia); tras una falla con intento contado,
  `ScheduleRetryAsync` con `curva[min(n, largo) - 1]` y el mismo `catch` que traga su propio fallo; marca condicional
  (`UPDATE … WHERE processed_at IS NULL`) que lanza `InvalidOperationException` con el mismo mensaje; misma firma de `onFailure`
  (`Action<Exception, TRecord, int?>`). **BuildingBlocks no cambia.**
- `QuotationsInboxMessage` y `QuotationsOutboxMessage` ya tienen las propiedades de `IInboxEntry` e `IOutboxEntry`, y
  `ConfigureInbox` (`QuotationsDbContext.cs:93`) ya mapea la clave `(Consumer, MessageId)` y las columnas `consumer`, `message_id`,
  `processed_at`, `claimed_until` y `attempts` que valida `InboxTable`. `QuotationsOutboxMessage` conserva `CorrelationId`,
  `ProcessedAt`, `Attempts` y `LastError`. Implementar las interfaces no cambia el modelo.
- `Modules.Quotations.Infrastructure.csproj` **ya referencia** `BuildingBlocks.Infrastructure`: no hay referencia nueva ni lock files.
- **Quotations ya tiene la prueba de «modelo sin cambios pendientes»**:
  `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationsDbContextMappingTests.cs` (`TheModelHasNoChangesPendingAMigration`).
  Se usa tal cual como evidencia del CA-1; no se crea otra.
- **Transacción en la marca (convivencia con la 6/11, Purchases, en paralelo en `feature/purchases-claimed-consumer`):** esa rama
  hace que `MarkProcessedAsync` en `FixedLease` lance `InvalidOperationException` sin transacción. Quotations ya la abre: en
  `QuotationsWmsEventsProcessor.ProcessAsync` (`:62`) `await using var transaction = await unitOfWork.BeginTransactionAsync(...)` va
  **antes** de las dos llamadas a `Claims.MarkProcessedAsync` (`:72`, empresa en eliminación, y `:96`, camino normal), y
  `IQuotationsUnitOfWork` se resuelve de `message.Services`, el mismo scope que `message.DbContext`: `QuotationsUnitOfWork`
  (`Persistence/QuotationsUnitOfWork.cs:73`) abre la transacción con `dbContext.Database.BeginTransactionAsync` sobre ese mismo
  `QuotationsDbContext` scoped, así que `message.DbContext.Database.CurrentTransaction` no es nulo al marcar. Las dos ramas conviven
  sin tocar nada más. Esta rama **no** añade esa guarda a la base.
- **El CA-3 nombra un procesador, no una clase de prueba.** Ninguna prueba se llama `QuotationsWmsEventsProcessor…`; la clase que lo
  ejercita es `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/WmsOrderPackedConsumerTests.cs` (seis pruebas). El filtro
  del CA-3 es `FullyQualifiedName~WmsOrderPackedConsumerTests`.
- Hoy no hay prueba de dos réplicas sobre este consumidor, ni de qué pasa tras una falla (el reclamo largo mientras procesa, la espera
  de la curva después), ni de la marca condicional. Se suman antes de migrar (pasos 1 a 3), como en las rebanadas 1/11 y 2/11.

- **Prototipo:** no aplica.
- **Necesidad:** <https://trello.com/c/CmzpFA0e>
- **Evidencia:** ninguna (refactor interno; no cambia UI ni endpoint).

## 2. Diseño

- **Capa y módulo:** todo en `Modules.Quotations.Infrastructure` (`Messaging/` y `Persistence/`). La base
  `BuildingBlocks.Infrastructure.Messaging` **no se toca**. Pruebas en `Modules.Quotations.IntegrationTests` y `ArchitectureTests`.
- **Patrón:** outbox/inbox transaccional del repo (README § «Outbox e Inbox (ADR 0009)») con el reclamo por consumidor de la base
  genérica en modo `ClaimMode.FixedLease`, el canónico (spec base §2, «Decisión»), que es lo que la copia ya hacía. El efecto, el
  evento de salida, la historia, la auditoría y la marca del inbox siguen en la misma transacción explícita
  (`IQuotationsUnitOfWork.BeginTransactionAsync` → efecto → `MarkProcessedAsync` → `SaveChangesAsync` → `CommitAsync`).
- **Piezas:**
  - `QuotationsInboxMessage : IInboxEntry` (`Persistence/QuotationsInbox.cs`) y `QuotationsOutboxMessage : IOutboxEntry`
    (`Persistence/QuotationsOutboxMessage.cs`), sin tocar propiedades.
  - `QuotationsWmsEventsProcessor` usa
    `ClaimedOutboxConsumer<QuotationsDbContext, QuotationsInboxMessage, QuotationsOutboxMessage>` con
    `new ClaimedOutboxOptions(Consumer, [PackedEvent], RetryDelays, ClaimMode.FixedLease)` (sin `claimLease`: el valor por defecto
    es los 2 min de hoy); `ProcessAsync` recibe `ClaimedMessage<QuotationsDbContext, QuotationsOutboxMessage>`. Consumidor, evento,
    curva, logs, métrica, `ErrorAfterAttempts`, la guarda de empresa en eliminación y el orden de la transacción no cambian.
  - Se borran `Messaging/ClaimedOutboxConsumer.cs` (con su `ClaimedMessage`) y la clase `QuotationsInboxClaims`.
- **Pruebas que amarran el comportamiento antes de migrar** (en `WmsOrderPackedConsumerTests`; las seis existentes no se tocan):
  dos réplicas preparan el pedido una sola vez (pool, `RentAsync()`); una falla deja el reclamo largo mientras procesa, lo mueve a la
  espera de la curva (5 s) y vuelve al vencer (host propio); y un mensaje que otra réplica terminó a mitad de camino deshace el efecto
  (host propio, mismo decorador).

**Choques con la rebanada 6/11 (Purchases, en paralelo):** las dos ramas editan las mismas listas de `InboxOutboxConsolidationTests`
(y su comentario «Ya migraron …») y la misma celda «Quién lo usa» de la fila `FixedLease` del README. No es una decisión: la rama que
mergee segunda resuelve el conflicto conservando las dos salidas (ni Purchases ni Quotations en las listas; `FixedLease` lo usan
Purchases y Quotations, y a mano queda Wms). En `MultiReplicaInventory` cada rama toca su propia entrada.

**Alternativas descartadas:**

- **Camino corto: implementar las interfaces y dejar la copia** (o borrar sólo `QuotationsInboxClaims` y llamar a `InboxClaims` desde
  la copia). No cumple «borrar la copia» ni el CA-2; deja otra copia viva.
- **Esperar a que la 6/11 mergee, o añadir aquí la guarda de transacción a la base.** No hace falta (la transacción ya se abre, §1) y
  tocar BuildingBlocks en dos ramas a la vez duplica trabajo y choca.
- **Pasar Quotations a `CurveLease`.** Cambia cuándo vuelve un mensaje y quita la marca condicional: viola el CA-1.
- **Probar la falla con un doble de `WmsOrderPackedApplier`, de `ITenantDeletionState` o con un payload trucado.** El applier es una
  clase propia, `ITenantDeletionState` es de otro módulo y el payload roto ya se marca procesado (no falla). El decorador de
  `IQuotationsUnitOfWork` es el patrón de las pruebas vecinas (`CountingUnitOfWork` en Quotations, `InterferingUnitOfWork` en Pipeline).
- **Montar las pruebas nuevas sobre `sharedHost.StartTestAsync()`** como sus vecinas. La regla de `pruebas-y-entorno-local.md` lo
  prohíbe para workers que reclaman filas de toda la base o que derivan el host.
- **Probar dos réplicas con dos hosts.** Dos instancias del procesador sobre el mismo `IServiceScopeFactory` es lo que hace
  `HrDocumentReleaseTests.TwoReplicasPurgeOnce`, y no deriva el host, así que cabe en el pool.

## 3. Código a imitar

| Pieza | Imitar |
|---|---|
| Procesador sobre el consumidor genérico (alias `using` del tipo cerrado, opciones, `MarkProcessedAsync` + `SaveChanges`) | `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Messaging/QuotationEventsProcessor.cs` (cambiando el modo a `FixedLease`) |
| Entidad de inbox y proyección del outbox que implementan los contratos | `src/Modules/Storage/Modules.Storage.Infrastructure/Persistence/StorageInboxMessage.cs` y `StorageOutboxMessage.cs` |
| Prueba de dos réplicas | `tests/Modules/Storage/Modules.Storage.IntegrationTests/HrDocumentReleaseTests.cs` (`TwoReplicasPurgeOnce`), sobre el préstamo del pool como `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ExternalOrderServiceTests.cs` (`RentAsync`, `lease.Factory`) |
| Falla provocada con un decorador de la unidad de trabajo, host propio derivado | `tests/Modules/Pipeline/Modules.Pipeline.IntegrationTests/ChatbotDealMoverTests.cs` (`InterferingUnitOfWork`) y `ExternalOrderServiceTests.cs:1093-1102` (`StartDatabaseAsync` + `new QepApiFactory` + `WithWebHostBuilder`) |
| Vencer el reclamo a mano | `HrDocumentReleaseTests` (`AnR2FailureIsRetriedWithItsClaim`: `UPDATE … claimed_until = now() - interval '1 second'`) |
| Evidencia en `MultiReplicaInventory` tras migrar | la entrada de `QuotationEventsWorker` (Pipeline) en `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs:88` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; el código manda (el filtro del CA-3); commits convencionales
  con `Session:` y `Co-Authored-By:`; comprobar la rama antes de commitear; el `Up` nunca borra datos (aquí **no hay migración**: si
  `HasPendingModelChanges` da `true`, se para y se avisa, no se genera migración); specs y cambios de arquitectura no piden
  aprobación, se registran.
- `CLAUDE.md` § Convenciones del backend: auditoría y outbox en la misma transacción (efecto, evento de salida, historia y marca del
  inbox en la transacción de `ProcessAsync`).
- `CLAUDE.md` § Gotchas generales: `Api.exe` bloquea el build; `dotnet build … | tail` miente el exit code; `dotnet format` no es gate;
  editar `.cs` con la herramienta de edición (las tildes de los comentarios); rutas absolutas del worktree y `Set-Location` en cada
  llamada de PowerShell; `git status --short` también en el checkout principal al terminar.
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador no corre el gate; integración filtrada por nombre; un bloque.
  Workspace `CLAUDE.md` § Presupuesto de pruebas: el RED de compilación no levanta contenedores; nunca dos corridas de integración a la
  vez (`Get-Process testhost, dotnet`); Kiri con `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `.claude/rules/quotations-pos-catalog.md`: nada de la regla toca el consumidor del WMS; se respeta que los payloads de Quotations son
  contrato (no se tocan `WmsEventPayloads` ni `WmsOrderPackedApplier`).
- `.claude/rules/pruebas-y-entorno-local.md`: Quotations está en `TestHostPool` y sus hosts arrancan **sin workers**; la prueba de dos
  réplicas usa `RentAsync()` (no deriva el host); las de falla derivan el host con `WithWebHostBuilder`, así que llevan host propio
  (`StartDatabaseAsync` + `new QepApiFactory`) con una línea de comentario del motivo; ninguna nueva usa `sharedHost.StartTestAsync()`
  (el procesador reclama filas de toda la base).
- `.claude/rules/build-y-despliegue.md`: la clasificación de `QuotationsWmsEventsWorker` en `MultiReplicaInventory` (`Claimed`) no
  cambia, sólo su evidencia, en el mismo commit; tocar `tests/ArchitectureTests/` dispara el aviso «Requiere autorización del owner»
  del gate, que se registra y no frena.
- `.claude/rules/sql-entre-modulos.md`: no aplica — la base escribe `quotations.inbox_messages` con el `QuotationsDbContext`.

## 5. Archivos

**Crear:** ninguno de producción ni de prueba (las pruebas nuevas van en la clase existente).

**Modificar:**

| Archivo | Cambio |
|---|---|
| `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsInbox.cs` | `QuotationsInboxMessage : IInboxEntry`; se borra `QuotationsInboxClaims`; el comentario apunta a `InboxClaims`. Ningún comentario puede conservar el literal `ON CONFLICT (consumer, message_id)` (lo busca el trinquete) |
| `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsOutboxMessage.cs` | `: IOutboxEntry`, sin tocar propiedades |
| `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsDbContext.cs` | Sólo el comentario de `ConfigureInbox` que nombra `QuotationsInboxClaims` (el modelo no cambia) |
| `src/Modules/Quotations/Modules.Quotations.Infrastructure/Messaging/QuotationsWmsEventsProcessor.cs` | Consumidor genérico en `FixedLease`, mismo consumidor, evento y curva; `ProcessAsync` con `ClaimedMessage<QuotationsDbContext, QuotationsOutboxMessage>`; el resumen deja de decir «copia de Compras» en lo que toca al consumidor |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/WmsOrderPackedConsumerTests.cs` | Tres pruebas nuevas (pasos 1 a 3) y el decorador de `IQuotationsUnitOfWork`; las seis existentes no cambian |
| `tests/ArchitectureTests/ArchitectureTests/InboxOutboxConsolidationTests.cs` | Sale Quotations de las dos listas; comentarios «Ya migraron Storage, Pipeline, Messaging y Quotations» |
| `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` | Evidencia de `QuotationsWmsEventsWorker` (`:94-95`) apunta al consumidor genérico en `FixedLease`; clasificación igual |
| `README.md` | Fila `FixedLease` de la tabla de modos (`:3403`): «Quién lo usa» pasa a Quotations en la base genérica; a mano quedan Purchases y Wms |

**Borrar:**

| Archivo | Motivo |
|---|---|
| `src/Modules/Quotations/Modules.Quotations.Infrastructure/Messaging/ClaimedOutboxConsumer.cs` | Reemplazado por la base (incluye el record `ClaimedMessage`) |

**No cambian (caracterización):** las seis pruebas existentes de `WmsOrderPackedConsumerTests`,
`QuotationsDbContextMappingTests.TheModelHasNoChangesPendingAMigration`, ninguna migración de Quotations, el `.csproj` y sus lock
files, nada en `src/BuildingBlocks/`.

## 6. Pasos

Un solo bloque, un commit por paso. Los pasos 1 a 3 son caracterización: se escriben **antes** de migrar y deben pasar contra el
código de hoy (su salida literal es el «antes» del CA-1). El RED de la rebanada es el del paso 4. Las pruebas nuevas afirman con
literales (`TimeSpan.FromMinutes(2)`, `TimeSpan.FromSeconds(5)`), nunca con `RetryDelays`, `ClaimLease` ni `LeaseFor`.

**Paso 1 — Dos réplicas preparan el pedido una vez (CA-1).**
- Prueba: `WmsOrderPackedConsumerTests.TwoReplicasPrepareAnOrderOnce` (pool, `await using var lease = await RentAsync()`): tenant y
  pedido con los ayudantes de la clase sobre `lease.Factory`, un `wms.outbound.packed.v1` con `PublishPackedAsync`; dos
  `new QuotationsWmsEventsProcessor(scopes, metrics, NullLogger<QuotationsWmsEventsProcessor>.Instance)` sobre el
  `IServiceScopeFactory` y el `QuotationsMetrics` del host, `Task.WhenAll` de sus `ProcessBatchAsync`. Afirma: pedido `Prepared`,
  `PreparedOriginsAsync` igual a `[WmsPacking]` (un solo evento de salida), y la fila de `quotations.inbox_messages` del consumidor
  `quotations.wms-events` terminada con `attempts = 1`.
- Corre en verde contra el código de hoy.

**Paso 2 — Una falla: reclamo largo mientras procesa, espera de la curva después, vuelve al vencer (CA-1).**
- Decorador `InterferingUnitOfWork(IQuotationsUnitOfWork inner, Interference interference)` registrado con `WithWebHostBuilder` sobre
  un host propio (comentario de una línea: deriva el host). Modo `FailFirstSave`: en el primer `SaveChangesAsync`, antes de lanzar,
  lee en un scope aparte `claimed_until` de la fila del inbox y lo guarda; luego lanza. Los siguientes delegan.
- Prueba: `WmsOrderPackedConsumerTests.AFailedPackedEventWaitsForTheRetryCurveAndIsAppliedWhenItsClaimExpires`. Con un instante `t0`
  tomado antes de la primera pasada: el `claimed_until` leído durante el proceso es ≥ `t0 + 2 min` menos un margen de reloj (reclamo
  fijo). Tras la pasada: pedido sin preparar, fila con `processed_at` nulo, `attempts = 1` y `claimed_until` ≤ `t0 + 5 s` más el
  margen (la espera de la curva, no los 2 min). Una segunda pasada inmediata no hace nada (sigue `attempts = 1`). Se vence el reclamo
  con `UPDATE quotations.inbox_messages SET claimed_until = now() - interval '1 second' WHERE consumer = 'quotations.wms-events' …`;
  la siguiente pasada deja el pedido `Prepared` y la fila terminada con `attempts = 2`.
- Corre en verde contra el código de hoy.

**Paso 3 — Un mensaje que otra réplica terminó a mitad de camino deshace el efecto (CA-1, marca condicional).**
- Mismo decorador, modo `FinishElsewhereOnBegin`: tras abrir la transacción real en `BeginTransactionAsync`, marca en un scope aparte
  `processed_at = now()` en la fila del inbox (simula la otra réplica) y devuelve la transacción.
- Prueba: `WmsOrderPackedConsumerTests.APackedEventFinishedByAnotherReplicaMidwayRollsBackItsEffect` (host propio). Afirma: pedido
  sin preparar (`NotPrepared`), sin evento `quotations.order.prepared.v1` del pedido, sin entrada `Prepared` en su historia, la fila
  del inbox sigue terminada con `attempts = 1`, y una pasada más no la vuelve a tomar.
- Corre en verde contra el código de hoy.

**Paso 4 — Trinquete de arquitectura (CA-2). RED.**
- Prueba: `InboxOutboxConsolidationTests`, sacando `"Modules.Quotations.Infrastructure/ClaimedOutboxConsumer"` de
  `ModulesKeepingTheirConsumer` y `"src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsInbox.cs"` de
  `FilesKeepingTheirInboxClaim`. `OnlyModulesNotYetMigratedKeepTheirOwnClaimedOutboxConsumer` y
  `OnlyFilesNotYetMigratedKeepTheirOwnInboxClaim` fallan porque Quotations todavía tiene su copia. Evidencia: salida de `dotnet test`
  de ArchitectureTests filtrada por la clase (no levanta contenedores).

**Paso 5 — Migrar Quotations (CA-1, CA-2, CA-3). GREEN.**
- `QuotationsInboxMessage : IInboxEntry`, `QuotationsOutboxMessage : IOutboxEntry`; `QuotationsWmsEventsProcessor` sobre
  `ClaimedOutboxConsumer<QuotationsDbContext, QuotationsInboxMessage, QuotationsOutboxMessage>` en `ClaimMode.FixedLease` con
  `RetryDelays` y `[PackedEvent]`; la transacción de `ProcessAsync` queda donde está, antes de las dos marcas. Borrar
  `Messaging/ClaimedOutboxConsumer.cs` y `QuotationsInboxClaims`; ajustar comentarios (`QuotationsInbox.cs`, `QuotationsDbContext.cs`,
  resumen del procesador).
- Evidencia de `QuotationsWmsEventsWorker` en `MultiReplicaInventory.cs`, en el mismo commit, con el formato de la de
  `QuotationEventsWorker`: archivo y línea del consumidor en `QuotationsWmsEventsProcessor.cs`, «ClaimedOutboxConsumer genérico de
  BuildingBlocks, modo FixedLease (InboxClaims.cs:64, ON CONFLICT (consumer, message_id), spec 2026-12-12); consumidor
  quotations.wms-events».
- Verde: `InboxOutboxConsolidationTests` y `MultiReplicaInventoryTests` (filtradas); `QuotationsDbContextMappingTests` filtrada a
  `TheModelHasNoChangesPendingAMigration` (CA-1); y la integración de Quotations con
  `--filter "FullyQualifiedName~WmsOrderPackedConsumerTests"` (las seis de siempre más las tres nuevas, **sin tocarlas**) — CA-3.

**Paso 6 — Cierre.**
- `dotnet build` de la solución sin pipe (exit 0; cualquier `CS****` es real).
- `ArchitectureTests` completo y `Modules.Quotations.UnitTests` completo.
- `git diff develop --stat -- '**/Migrations/**' 'src/BuildingBlocks/**' '**/packages.lock.json'` vacío (CA-1 y alcance).
- README (fila `FixedLease`), en un commit `docs:`.
- `git status --short` en el worktree y en el checkout principal.

## 7. Atajos prohibidos

Además de los de `qcode-dev-ai/docs/atajos.md`:

- Dejar `ClaimedOutboxConsumer.cs` o `QuotationsInboxClaims` «por si acaso», o marcarlos `[Obsolete]`.
- Cambiar el modo (`CurveLease`), pasar un `claimLease` distinto de 2 min, o cambiar la curva, el consumidor, el evento o `BatchSize`.
- Tocar `BuildingBlocks.Infrastructure.Messaging` (tampoco para añadir la guarda de transacción de la 6/11) o migrar otro módulo.
- Mover `BeginTransactionAsync` de `ProcessAsync` después de una marca, o quitarlo por «redundante»: con la 6/11 la marca lanzaría.
- Generar una migración (ni vacía) o renombrar entidades, propiedades o columnas de Quotations.
- Modificar las seis pruebas existentes de `WmsOrderPackedConsumerTests` para que pasen tras migrar.
- Montar las pruebas nuevas en `sharedHost.StartTestAsync()`, o la de falla sobre un host del pool derivado con `WithWebHostBuilder`.
- Provocar la falla con un doble de `WmsOrderPackedApplier`, `ITenantDeletionState` u otra clase que no sea el decorador de la unidad
  de trabajo.
- Valores esperados de lease calculados con `RetryDelays`, `ClaimLease`, `DefaultClaimLease` o `LeaseFor`: literales.
- Dejar el literal `ON CONFLICT (consumer, message_id)` en un comentario de Quotations para «documentar».
- Editar `.cs` con `Set-Content`/`Out-File`.

## 8. Lo que queda al criterio del implementador

- Si el consumidor queda como campo privado o como la propiedad `internal Claims` de hoy (ninguna prueba la usa).
- Usar alias `using` para los tipos genéricos cerrados, como Pipeline.
- Conservar o quitar los `DbSet` `Inbox` y `Outbox` de `QuotationsDbContext` si quedan sin uso (quitarlos no cambia el modelo porque
  `ConfigureInbox`/`ConfigureOutboxProjection` mapean las entidades; si se quitan, `TheModelHasNoChangesPendingAMigration` lo confirma,
  y antes se busca que ninguna prueba los use).
- Dónde viven el decorador y los ayudantes de las pruebas nuevas (en la clase de prueba o en `QuotationsApiHarness`), el margen de
  reloj exacto de los pasos 2 y 3 y cómo se toma `t0`.
- El texto de los comentarios, de la evidencia y de la celda del README (en español, tuteando).
