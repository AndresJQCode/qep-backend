# Inbox/outbox genérico 6/11: Purchases al `ClaimedOutboxConsumer` de BuildingBlocks (`FixedLease`) y transacción exigida en la marca — diseño

Fecha: 2026-12-13. Rama: `feature/purchases-claimed-consumer` (base `develop` f7864e89b). Repo: `qep-backend`.
Tarjeta: <https://trello.com/c/bQIXq9oy> «[backend] Inbox/outbox genérico 6/11: migrar Purchases (FixedLease) y exigir la transacción
en la marca condicional». Origen: seguimiento de <https://trello.com/c/CmzpFA0e> (merge `9fd07b518`). Spec base:
[`2026-12-12-generic-inbox-outbox-design.md`](2026-12-12-generic-inbox-outbox-design.md) §2 (tabla de diferencias, fila 7, y
«Rebanadas siguientes», punto 6).

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> Qué: Purchases tiene su copia en Messaging/ClaimedOutboxConsumer.cs y PurchasesInboxClaims (PurchasesInbox.cs). La usan
> WholesaleOrderEventsProcessor y WmsInboundEventsProcessor. Semántica FixedLease: reclamo fijo de 2 min, ScheduleRetry con la curva
> tras una falla, marca condicional `UPDATE … WHERE processed_at IS NULL` que lanza si otra réplica ya terminó, y ScheduleRetryAsync
> público («todavía no», RetryLater del mayorista).
> La revisión de CmzpFA0e dejó un hueco: FixedLease dice exigir la transacción de quien llama pero no lo comprueba (mismo hueco que la
> copia de Purchases). Hoy ningún consumidor de producción usa FixedLease de la base.

**Criterios de aceptación (de la tarjeta, «Arreglo» y «Hecho cuando»):**

1. Purchases pasa a `BuildingBlocks.Infrastructure.Messaging` con `ClaimMode.FixedLease` y `ScheduleRetryAsync(message)`. Entidad del
   inbox → `IInboxEntry`, proyección → `IOutboxEntry`. Se borran la copia (`Messaging/ClaimedOutboxConsumer.cs`) y `PurchasesInboxClaims`.
2. En la base, `MarkProcessedAsync` en `FixedLease` lanza `InvalidOperationException` si `DbContext.Database.CurrentTransaction` es
   `null` (con prueba).
3. Sin cambio de comportamiento ni de esquema (sin migración).
4. Se saca Purchases de `InboxOutboxConsolidationTests` y se actualiza `MultiReplicaInventory`.
5. Integración de Purchases filtrada a los dos procesadores, en verde.

**Lo que dice el código (verificado; la tarjeta está al día):**

- La copia y el reclamo están donde dice la tarjeta:
  `src/Modules/Purchases/Modules.Purchases.Infrastructure/Messaging/ClaimedOutboxConsumer.cs` (con el record `ClaimedMessage`) y
  `PurchasesInboxClaims` dentro de `Persistence/PurchasesInbox.cs`, que también define `PurchasesInboxMessage` y `PurchasesOutboxRecord`.
  Sus dos únicos usuarios son los de la tarjeta, ambos con curva 5 s, 30 s, 5 min y `ErrorAfterAttempts = 3`.
- **La base `FixedLease` reproduce la copia línea por línea**, salvo el hueco de la transacción:
  - Lote: mismo LINQ (eventos, sin fila terminada ni reclamo vigente, por `OccurredAt`, `Take(20)`), devuelve `Count == 20`.
  - Reclamo: la copia hace `claimed_until = now + lease` con `lease = 2 min`; la base pasa la curva de un elemento `[ClaimLease]`
    (`ClaimLease` por defecto = `DefaultClaimLease` = 2 min), y `({3})[LEAST(attempts + 1, 1)]` es siempre ese elemento: mismo
    resultado. `attempts` suma 1 igual.
  - Tras una falla con intento contado: `ScheduleRetryAsync` con `curva[min(n, largo) - 1]` en un scope propio, y si eso falla se
    traga (menos `OperationCanceledException`) y queda el reclamo largo. La base hace lo mismo (`LeaseFor`, que además lanza con
    intento < 1; el intento sale del reclamo y siempre es ≥ 1).
  - Marca: `UPDATE … SET processed_at = now WHERE … AND processed_at IS NULL`, y si no movió fila, la misma
    `InvalidOperationException($"Outbox message '{id}' was already processed by another replica.")`.
  - `ScheduleRetryAsync(message)` público: igual (la base lanza en `CurveLease`, que Purchases no usa).
  - `ClaimedMessage` con `Attempts`: igual. `onFailure` es `Action<Exception, TRecord, int?>`: igual.
  - Tabla: la copia escribe el literal `purchases.inbox_messages`; la base la saca del modelo (`InboxTable`). `ConfigureInbox`
    (`PurchasesDbContext.cs:194`) ya mapea `inbox_messages` en el esquema `purchases` (`PurchasesDbContext.Schema`), clave
    `(Consumer, MessageId)` y columnas `consumer`, `message_id`, `processed_at`, `claimed_until`, `attempts`: pasa la validación.
- `PurchasesInboxMessage` y `PurchasesOutboxRecord` ya tienen las propiedades de `IInboxEntry` e `IOutboxEntry` con los tipos exactos.
  `PurchasesOutboxRecord` conserva `CorrelationId`, `ProcessedAt`, `Attempts` y `LastError`, que escribe `PurchaseOrderEventPublisher`.
  Implementar las interfaces no cambia el modelo.
- `Modules.Purchases.Infrastructure.csproj` **ya referencia** `BuildingBlocks.Infrastructure`: no hay referencia nueva ni lock files
  (a diferencia de Pipeline).
- Los dos procesadores ya abren la transacción antes de marcar: `unitOfWork.BeginTransactionAsync` → `PurchasesUnitOfWork` →
  `dbContext.Database.BeginTransactionAsync` sobre el **mismo** `PurchasesDbContext` del scope del mensaje (`AddScoped<IPurchasesUnitOfWork,
  PurchasesUnitOfWork>`, `PurchasesInfrastructureExtensions.cs:34`). Con la guarda nueva, `CurrentTransaction` no es `null` en ningún
  camino de producción: **la guarda no cambia el comportamiento de Purchases**.
- `WmsInboundClosedConsumerTests.TwoScopesProcessingTheSameMessageReceiveOnceAndTheLoserFailsOnce` usa `processor.Claims`,
  `processor.ProcessAsync` y `processor.LogFailure` (todos `internal`): `Claims` tiene que seguir siendo una propiedad `internal` con
  ese nombre, o esa prueba deja de compilar.
- Los procesadores se registran como singleton en `PurchasesInfrastructureExtensions.cs:43` y `:49`, no en Bootstrapper; los workers
  (`WholesaleOrderEventsWorker`, `WmsInboundEventsWorker`) sólo llaman `ProcessBatchAsync`. Nada de eso cambia.
- **Hueco de pruebas:** ninguna prueba amarra hoy lo que distingue a `FixedLease`: que el reclamo dure 2 min mientras se procesa, que
  una falla reprograme a 5 s (no 2 min) ni que el `RetryLater` del mayorista reprograme con la curva.
  `AFailingAttemptCountsInTheFailureMetric` adelanta `claimed_until` a mano. Purchases tampoco tiene la prueba de «modelo sin cambios
  pendientes». Se suman antes de migrar (pasos 1 y 2).
- La guarda de la transacción se pone en `ClaimedOutboxConsumer.MarkProcessedAsync`, **no** en `InboxClaims.TryMarkProcessedAsync`:
  la tarjeta la pide en la marca del consumidor, y el ayudante `FinishAsync` de `GenericClaimedOutboxConsumerTests` usa la sentencia
  estática sin transacción para simular la otra réplica.

- **Prototipo:** no aplica.
- **Necesidad:** no aplica (seguimiento de <https://trello.com/c/CmzpFA0e>).
- **Evidencia:** ninguna (refactor interno; no cambia UI ni endpoint).

## 2. Diseño

- **Capa y módulo:**
  - `BuildingBlocks.Infrastructure.Messaging` (`ClaimedOutboxConsumer.cs`): sólo la guarda de la transacción en la rama `FixedLease` de
    `MarkProcessedAsync` y su comentario XML. Nada más de la base cambia.
  - `Modules.Purchases.Infrastructure` (`Messaging/`, `Persistence/`): los dos procesadores sobre el consumidor genérico; la entidad y
    la proyección implementan los contratos; se borran la copia y `PurchasesInboxClaims`.
  - Pruebas en `Modules.Storage.IntegrationTests` (la de la base, junto a sus vecinas), `Modules.Purchases.UnitTests`,
    `Modules.Purchases.IntegrationTests` y `ArchitectureTests`.
- **Patrón:** outbox/inbox transaccional del repo (README § «Outbox e Inbox (ADR 0009)») con el reclamo por consumidor de la base
  genérica en `ClaimMode.FixedLease`, el modo canónico (spec base §2, «Decisión»). Purchases es el **primer usuario de producción** de
  `FixedLease`. La guarda calca la de `PurchaseOrderNumberGenerator.NextAsync` (`CurrentTransaction is null` → `InvalidOperationException`
  que nombra lo que falta).
- **Piezas:**
  - Base: en `MarkProcessedAsync`, rama `FixedLease`, **antes** de `InboxClaims.TryMarkProcessedAsync`:
    `if (message.DbContext.Database.CurrentTransaction is null) throw new InvalidOperationException("…")`. Va antes de la sentencia
    porque sin transacción el `UPDATE` se commitea solo y deja el mensaje terminado aunque el efecto se deshaga: lanzar después ya no
    protege nada. `CurveLease` no cambia.
  - `PurchasesInboxMessage : IInboxEntry` y `PurchasesOutboxRecord : IOutboxEntry` en `Persistence/PurchasesInbox.cs`, sin tocar
    propiedades.
  - `WholesaleOrderEventsProcessor` y `WmsInboundEventsProcessor`:
    `internal ClaimedOutboxConsumer<PurchasesDbContext, PurchasesInboxMessage, PurchasesOutboxRecord> Claims { get; } = new(scopeFactory,
    new ClaimedOutboxOptions(Consumer, [<sus eventos>], RetryDelays, ClaimMode.FixedLease));` (claim lease por defecto, 2 min).
    `ProcessAsync` recibe `ClaimedMessage<PurchasesDbContext, PurchasesOutboxRecord>`. Consumidores, eventos, curva, logs (plantillas
    incluidas), `ErrorAfterAttempts`, `RetryLaterWarningAfterAttempts`, métricas y el orden transacción → efecto → marca →
    `SaveChanges` → `Commit` (→ `CopyPendingImagesAsync` en el mayorista) no cambian. `RetryLater` sigue llamando
    `Claims.ScheduleRetryAsync(message, …)` sin marcar.
- **Choques con las rebanadas en paralelo** (Identity, Shopify y Wholesale en `feature/*-claimed-consumer`): editan las mismas listas de
  `InboxOutboxConsolidationTests` (y su comentario), `MultiReplicaInventory.cs` y la tabla de modos del README. No es una decisión: la
  rama que mergee después resuelve conservando todas las salidas. Ninguna toca la base, así que la guarda no choca.

**Alternativas descartadas:**

- **Camino corto: implementar las interfaces y dejar la copia** (o que la copia llame a `InboxClaims`). No cumple «borrar la copia» ni el
  criterio 4; deja otra copia viva.
- **Guarda en `InboxClaims.TryMarkProcessedAsync` (la sentencia estática).** La tarjeta la pide en la marca del consumidor, y la
  sentencia estática la usan pruebas (y la usará la rebanada de Wms) para simular otra réplica fuera de transacción.
- **Guarda en cada procesador de Purchases en vez de en la base.** Deja el hueco abierto para el próximo usuario de `FixedLease`
  (Quotations, rebanada 7), que es justo lo que señaló la revisión.
- **Abrir la transacción dentro de `MarkProcessedAsync` si falta.** La transacción tiene que envolver el efecto; una abierta en la marca
  sólo cubre la marca, y el efecto ya se habría guardado aparte.
- **Pasar `ClaimLease` explícito en las opciones.** El valor por defecto es el de Purchases (`DefaultClaimLease`, documentado así); se
  deja al criterio (§8) sólo si se prefiere legibilidad, nunca con otro valor.
- **Convertir `Claims` en campo privado como Pipeline.** Rompe la compilación de `WmsInboundClosedConsumerTests`, que no se toca.

## 3. Código a imitar

| Pieza | Imitar |
|---|---|
| Procesador sobre el consumidor genérico (alias `using` de los tipos cerrados, opciones, `MarkProcessedAsync`) | `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Messaging/QuotationEventsProcessor.cs` (alias) y `src/Modules/Storage/Modules.Storage.Infrastructure/HrDocuments/HrDocumentReleaseProcessor.cs` |
| Entidad de inbox y proyección que implementan los contratos | `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Persistence/PipelineInbox.cs` |
| Guarda de transacción de quien llama | `src/Modules/Purchases/Modules.Purchases.Infrastructure/Persistence/PurchaseOrderNumberGenerator.cs:16` |
| Prueba de la base en `FixedLease` | `tests/Modules/Storage/Modules.Storage.IntegrationTests/GenericClaimedOutboxConsumerTests.cs` (`InFixedLeaseModeTheMarkThrowsWhenAnotherReplicaAlreadyFinished`, `FindAsync`) |
| Prueba de modelo sin cambios pendientes | `tests/Modules/Storage/Modules.Storage.UnitTests/StorageDbContextMappingTests.cs` (`TheModelHasNoChangesPendingAMigration`), con `PurchasesDbContextFactory` |
| Prueba de lease con margen literal | `GenericClaimedOutboxConsumerTests.InFixedLeaseModeAFailedMessageIsRescheduledWithTheCurve` (`before.AddSeconds(4)` … `UtcNow.AddSeconds(6)`) |
| Pruebas de los procesadores de Purchases (host, outbox, inbox, `ThrowOnceSwitch`) | `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/WmsInboundClosedConsumerTests.cs` y `Linked/WholesaleOrderEventsTests.cs` con `LinkedPurchasesHarness` |
| Evidencia en `MultiReplicaInventory` tras migrar | la entrada de `QuotationEventsWorker` en `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` |
| Trinquete tras migrar | los commits `6b110c6d8` (Pipeline) y `bd649b97a` (Messaging) sobre `InboxOutboxConsolidationTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; el código manda; commits convencionales con `Session:` y
  `Co-Authored-By:`; comprobar la rama antes de commitear; el `Up` nunca borra datos (aquí **no hay migración**: si
  `HasPendingModelChanges` da `true`, se para y se avisa, no se genera migración); specs y cambios de arquitectura no piden aprobación, se
  registran.
- `CLAUDE.md` § Convenciones del backend: auditoría y outbox en la misma transacción — el efecto, el evento de salida, la auditoría y la
  marca del inbox siguen confirmándose juntos en la transacción del procesador.
- `CLAUDE.md` § Gotchas generales: `Api.exe` bloquea el build; `dotnet build … | tail` miente el exit code; `dotnet format` no es gate;
  editar `.cs` con la herramienta de edición (las tildes de los comentarios); rutas absolutas del worktree y `Set-Location` en cada
  llamada de PowerShell; `git status --short` también en el checkout principal al terminar.
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador no corre el gate; integración filtrada por nombre; bloques.
  Workspace `CLAUDE.md` § Presupuesto de pruebas: el RED de compilación no levanta contenedores; nunca dos corridas de integración a la
  vez (`Get-Process testhost, dotnet`); Kiri con `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `.claude/rules/mayorista-compras.md` (líneas 155-171): los eventos de vuelta del mayorista se consumen con inbox propio y la creación
  de productos va en **su** transacción (`PurchasesCatalogWriter` enrola el `CatalogDbContext`); `RetryLater` no marca; la foto se copia
  **después** del commit (`CopyPendingImagesAsync`), nunca dentro. Nada de eso se mueve.
- `.claude/rules/build-y-despliegue.md`: la clasificación `Claimed` de `WholesaleOrderEventsWorker` y `WmsInboundEventsWorker` en
  `MultiReplicaInventory` no cambia, sólo su evidencia, en el mismo commit; tocar `tests/ArchitectureTests/` dispara el aviso «Requiere
  autorización del owner» del gate, que se registra y no frena.
- `.claude/rules/pruebas-y-entorno-local.md`: lo que no toca la base va en `*.UnitTests` (la prueba del modelo); Purchases no está en
  `TestHostPool`: `WmsInboundClosedConsumerTests` tiene host propio y `WholesaleOrderEventsTests` el `SharedPurchasesHost`; las pruebas
  nuevas usan el de su clase.
- `.claude/rules/infra-valkey-sesiones.md` (cubre `src/BuildingBlocks/**`): los workers siguen escuchando el timbre del outbox; la guarda
  no toca colas ni `QueueDoorbellInterceptor`.
- `.claude/rules/sql-entre-modulos.md`: no aplica — la base escribe `purchases.inbox_messages` con el `PurchasesDbContext`.

## 5. Archivos

**Crear:**

| Archivo | Responsabilidad |
|---|---|
| `tests/Modules/Purchases/Modules.Purchases.UnitTests/PurchasesDbContextMappingTests.cs` | `TheModelHasNoChangesPendingAMigration` con `PurchasesDbContextFactory`, sin abrir base |

**Modificar:**

| Archivo | Cambio |
|---|---|
| `src/BuildingBlocks/BuildingBlocks.Infrastructure/Messaging/ClaimedOutboxConsumer.cs` | Guarda de `CurrentTransaction` en la rama `FixedLease` de `MarkProcessedAsync`, antes de la sentencia; comentario XML que la nombra |
| `src/Modules/Purchases/Modules.Purchases.Infrastructure/Persistence/PurchasesInbox.cs` | Entidad y proyección implementan `IInboxEntry` / `IOutboxEntry`; se borra `PurchasesInboxClaims`; comentarios apuntan a `InboxClaims`. Ningún comentario conserva el literal `ON CONFLICT (consumer, message_id)` (lo busca el trinquete) |
| `src/Modules/Purchases/Modules.Purchases.Infrastructure/Persistence/PurchasesDbContext.cs` | Sólo el comentario de `ConfigureInbox` (línea 202) que nombra `PurchasesInboxClaims` (el modelo no cambia) |
| `src/Modules/Purchases/Modules.Purchases.Infrastructure/Messaging/WholesaleOrderEventsProcessor.cs` | Consumidor genérico en `FixedLease`, `Claims` sigue `internal`; el `<para>` de `RetryLater` dice que el mensaje vuelve tras la espera de la curva (`ScheduleRetryAsync`), que es lo que hace el código; plantillas de log sin cambios |
| `src/Modules/Purchases/Modules.Purchases.Infrastructure/Messaging/WmsInboundEventsProcessor.cs` | Consumidor genérico en `FixedLease`, `Claims`, `ProcessAsync` y `LogFailure` siguen `internal` |
| `tests/Modules/Storage/Modules.Storage.IntegrationTests/GenericClaimedOutboxConsumerTests.cs` | Prueba nueva de la guarda (paso 3); las existentes no cambian |
| `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/WmsInboundClosedConsumerTests.cs` | Dos pruebas nuevas de caracterización (paso 2); las existentes no cambian |
| `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/WholesaleOrderEventsTests.cs` | Una prueba nueva de caracterización de `RetryLater` (paso 2); las existentes no cambian |
| `tests/ArchitectureTests/ArchitectureTests/InboxOutboxConsolidationTests.cs` | Sale Purchases de las dos listas; los comentarios nombran lo ya migrado |
| `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` | Evidencia de `WholesaleOrderEventsWorker` y `WmsInboundEventsWorker` (líneas 89-92) apunta al consumidor genérico en `FixedLease`; clasificación igual |
| `.claude/rules/mayorista-compras.md` | Línea 160: un `RetryLater` se reprograma con la curva (`ScheduleRetryAsync`) en vez de esperar el reclamo largo |
| `README.md` | Tabla de modos (§ del reclamo por consumidor), fila `FixedLease`: Purchases lo usa en la base; «a mano» quedan Quotations y Wms; la marca lanza sin la transacción de quien llama |

**Borrar:**

| Archivo | Motivo |
|---|---|
| `src/Modules/Purchases/Modules.Purchases.Infrastructure/Messaging/ClaimedOutboxConsumer.cs` | Reemplazado por la base (incluye el record `ClaimedMessage`) |

**No cambian (caracterización):** las pruebas existentes de `WmsInboundClosedConsumerTests`, `WholesaleOrderEventsTests`,
`LinkedPurchaseOrderApiTests`, `WholesaleOrderEventsProcessorTests`, `WholesaleOrderEventApplierTests` y `GenericClaimedOutboxConsumerTests`;
`LinkedPurchasesHarness`, `PurchasesApiHarness`; los workers; `PurchasesInfrastructureExtensions.cs`; ninguna migración, `.csproj` ni lock
file; nada fuera de `ClaimedOutboxConsumer.cs` en `src/BuildingBlocks/`; los comentarios de otros módulos que citan `PurchasesInboxClaims`
(Quotations, Wholesale, Wms: son sus rebanadas). `docs/estado.md` no se toca en la rama.

## 6. Pasos

Dos bloques, un commit por paso. A = pasos 1 a 3; B = pasos 4 a 6. Los pasos 1 y 2 son caracterización: se escriben **antes** de migrar y
deben pasar contra el código de hoy (su salida literal es el «antes» del criterio 3).

**Paso 1 — Modelo sin cambios pendientes (criterio 3).**
- Prueba: `PurchasesDbContextMappingTests.TheModelHasNoChangesPendingAMigration` — con
  `new PurchasesDbContextFactory().CreateDbContext([])`, `Assert.False(context.Database.HasPendingModelChanges())`.
- Corre en verde contra el código de hoy. **Si da rojo**, el modelo ya divergía del snapshot antes de esta rama: se para, no se genera
  migración, y se avisa al owner con la diferencia.

**Paso 2 — Amarrar la semántica `FixedLease` de Purchases (criterio 3).** Las tres corren en verde contra el código de hoy. Margen de
reloj literal (por ejemplo ±1 s), nunca calculado con `RetryDelays`, `ClaimLease` ni `LeaseFor`.
- `WmsInboundClosedConsumerTests.WhileAMessageIsProcessedItsClaimLastsTwoMinutes`: orden confirmada y evento publicado; se toma
  `before`; `processor.Claims.ProcessBatchAsync` con un `process` que lee la fila del inbox (`consumer = 'purchases.wms-inbound-events'`,
  ese `message_id`) y no marca. Afirma: `attempts = 1`, `processed_at` nulo y `claimed_until` entre `before + 2 min - 1 s` y
  `UtcNow + 2 min + 1 s`.
- `WmsInboundClosedConsumerTests.AFailedAttemptReturnsAfterFiveSecondsNotAfterTheClaim`: con `ThrowOnceSwitch.Armed = true` y `before`,
  `DrainAsync()`. Afirma: la fila con `attempts = 1`, `processed_at` nulo y `claimed_until` entre `before + 4 s` y `UtcNow + 6 s` (no 2 min);
  la orden sigue `Confirmed`. (Desarma el interruptor si la prueba no lo consume, para no contaminar el host.)
- `WholesaleOrderEventsTests.ACancellationForAnUnsentDraftIsRetriedWithTheCurveAndChangesNothing`: `world.CreateDraftAsync(...)` (borrador
  vinculado, sin pedido todavía: `MatchAsync` devuelve `RetryLater`); se inserta en `platform.outbox_messages` un
  `quotations.order.wholesale-cancelled.v1` con payload `{"tenantId": <WholesalerTenant.TenantId>, "orderId": <guid nuevo>,
  "buyerTenantId": <BuyerTenant.TenantId>, "purchaseOrderId": <draft.Id>}` (insert como `PublishClosedAsync`); `before`;
  `world.ProcessEventsAsync()`. Afirma: la orden sigue `Draft` con su versión; la fila del inbox (`purchases.wholesale-order-events`, ese
  `message_id`) con `processed_at` nulo, `attempts = 1` y `claimed_until` entre `before + 4 s` y `UtcNow + 6 s`; un segundo
  `ProcessEventsAsync()` inmediato deja `attempts = 1`.
- Verificación: integración de Purchases filtrada a esas tres por nombre.

**Paso 3 — La marca `FixedLease` exige la transacción de quien llama (criterio 2). RED → GREEN.**
- RED: `GenericClaimedOutboxConsumerTests.InFixedLeaseModeTheMarkWithoutTheCallersTransactionThrowsAndMarksNothing`: un evento; consumidor
  `FixedLease`; `process` llama `consumer.MarkProcessedAsync(message, token)` **sin** abrir transacción; `onFailure` junta las excepciones.
  Afirma: una sola excepción y es `InvalidOperationException`; la fila del inbox (`FindAsync`) sigue con `processed_at` nulo y
  `attempts = 1`. Hoy falla en ejecución (la marca se commitea sola, no lanza y deja `processed_at` puesto): es RED de comportamiento, con
  contenedor, filtrado por nombre. Evidencia: la salida literal.
- GREEN: la guarda en `ClaimedOutboxConsumer.MarkProcessedAsync`, rama `FixedLease`, antes de `InboxClaims.TryMarkProcessedAsync`; mensaje en
  inglés como sus vecinos, que nombre la transacción de quien llama (por ejemplo `"The fixed lease mark needs the caller's transaction:
  begin it on the message DbContext before marking."`). Actualizar el `<summary>` del método.
- Verde: `GenericClaimedOutboxConsumerTests` completa (filtrada por clase), en especial
  `InFixedLeaseModeTheMarkThrowsWhenAnotherReplicaAlreadyFinished` (con transacción, sigue lanzando por la otra réplica).

**Paso 4 — Trinquete de arquitectura (criterio 4). RED.**
- `InboxOutboxConsolidationTests`: sacar `"Modules.Purchases.Infrastructure/ClaimedOutboxConsumer"` de `ModulesKeepingTheirConsumer` y
  `"src/Modules/Purchases/Modules.Purchases.Infrastructure/Persistence/PurchasesInbox.cs"` de `FilesKeepingTheirInboxClaim`; los
  comentarios «Ya migraron …» suman Purchases. `OnlyModulesNotYetMigratedKeepTheirOwnClaimedOutboxConsumer` y
  `OnlyFilesNotYetMigratedKeepTheirOwnInboxClaim` fallan porque Purchases todavía tiene su copia. Evidencia: salida de `dotnet test` de
  ArchitectureTests filtrada por la clase.

**Paso 5 — Migrar Purchases (criterios 1, 3, 4 y 5). GREEN.**
- `PurchasesInboxMessage : IInboxEntry`, `PurchasesOutboxRecord : IOutboxEntry`; borrar `PurchasesInboxClaims` (y el `using
  Microsoft.EntityFrameworkCore;` que quede sin uso).
- `WholesaleOrderEventsProcessor` y `WmsInboundEventsProcessor` sobre
  `ClaimedOutboxConsumer<PurchasesDbContext, PurchasesInboxMessage, PurchasesOutboxRecord>` con
  `new ClaimedOutboxOptions(Consumer, [ApprovedEvent, CancelledEvent] | [ClosedEvent], RetryDelays, ClaimMode.FixedLease)`;
  `ProcessAsync(ClaimedMessage<PurchasesDbContext, PurchasesOutboxRecord> message, CancellationToken)`; `LogFailure(Exception,
  PurchasesOutboxRecord, int?)` igual.
- Borrar `Messaging/ClaimedOutboxConsumer.cs`. Ajustar comentarios (`PurchasesInbox.cs`, `PurchasesDbContext.cs:202`, el `<para>` de
  `RetryLater` del mayorista).
- En el mismo commit, la evidencia de los dos workers en `MultiReplicaInventory.cs`, con el formato de la de `QuotationEventsWorker`:
  archivo y línea de `Claims` en cada procesador, «ClaimedOutboxConsumer genérico de BuildingBlocks, modo FixedLease (InboxClaims.cs:64,
  ON CONFLICT (consumer, message_id), marca condicional dentro de la transacción del procesador, spec 2026-12-12); consumidor
  purchases.…».
- Verde (todo filtrado, una corrida de integración a la vez):
  - `InboxOutboxConsolidationTests` y `MultiReplicaInventoryTests` de ArchitectureTests.
  - `Modules.Purchases.UnitTests` completo (incluye `PurchasesDbContextMappingTests` y `WholesaleOrderEventsProcessorTests`).
  - Integración de Purchases, criterio 5:
    `FullyQualifiedName~WmsInboundClosedConsumerTests|FullyQualifiedName~WholesaleOrderEventsTests|FullyQualifiedName~LinkedPurchaseOrderApiTests`
    (las de siempre más las tres del paso 2, **sin tocarlas**; `LinkedPurchaseOrderApiTests` entra porque drena el mayorista con
    `ProcessEventsAsync`).

**Paso 6 — Cierre.**
- `dotnet build` de la solución sin pipe (exit 0; cualquier `CS****` es real).
- `ArchitectureTests` completo (incluido `PurchasesLayerTests`) y `GenericClaimedOutboxConsumerTests` filtrada por clase.
- `git diff develop --stat -- '**/Migrations/**' '**/*.csproj' '**/packages.lock.json'` vacío (criterio 3).
- README (fila `FixedLease`) y `.claude/rules/mayorista-compras.md` (línea 160), en un commit `docs:`.
- `git status --short` en el worktree y en el checkout principal.

## 7. Atajos prohibidos

Además de los de `qcode-dev-ai/docs/atajos.md`:

- Dejar `Messaging/ClaimedOutboxConsumer.cs` o `PurchasesInboxClaims` «por si acaso», o marcarlos `[Obsolete]`.
- Migrar Purchases a `CurveLease` (o pasarle un `ClaimLease` distinto de 2 min) para esquivar la guarda o la transacción.
- Poner la guarda después de la sentencia de marca, en `InboxClaims.TryMarkProcessedAsync`, o sólo en los procesadores de Purchases.
- Abrir o inventar una transacción dentro de `MarkProcessedAsync`, o quitar/mover la transacción de un procesador, la marca fuera de ella o
  `CopyPendingImagesAsync` dentro de ella.
- Que `RetryLater` marque o lance en vez de `ScheduleRetryAsync`.
- Cambiar consumidores, eventos, curva (5 s, 30 s, 5 min), `BatchSize`, `ErrorAfterAttempts`, `RetryLaterWarningAfterAttempts`, métricas o las
  plantillas de log.
- Volver `Claims` privado o renombrarlo, o tocar `WmsInboundClosedConsumerTests.TwoScopesProcessingTheSameMessageReceiveOnceAndTheLoserFailsOnce`
  u otra prueba existente para que pase tras migrar.
- Tocar otra cosa de `BuildingBlocks.Infrastructure.Messaging`, migrar otro módulo o editar comentarios de Quotations, Wholesale o Wms, aunque
  sea «trivial».
- Generar una migración (ni vacía) o renombrar entidades, propiedades o columnas de Purchases.
- Valores esperados de lease calculados con `RetryDelays`, `ClaimLease`, `DefaultClaimLease` o `LeaseFor`: literales.
- Ampliar el `catch` que traga el fallo de `ScheduleRetryAsync`.
- Editar `.cs` con `Set-Content`/`Out-File`.

## 8. Lo que queda al criterio del implementador

- Alias `using` para los tipos genéricos cerrados (como Pipeline), y si se declaran en cada procesador.
- Pasar `ClaimLease: ClaimedOutboxOptions.DefaultClaimLease` explícito u omitirlo (mismo valor).
- El texto exacto del mensaje de la excepción de la guarda, de los comentarios, de la evidencia y de las líneas de README y de la regla (en
  español, tuteando; la excepción en inglés como sus vecinas).
- Dónde viven los ayudantes de las pruebas nuevas (lectura de la fila del inbox, publicación de la anulación): en la clase de prueba o en
  `PurchasesApiHarness`/`LinkedPurchasesHarness`, sin cambiar los existentes.
- El margen de reloj exacto del paso 2, siempre literal.
- Conservar o quitar los `DbSet` `Inbox`/`Outbox` de `PurchasesDbContext` si quedan sin uso (`Outbox` lo usa `PurchaseOrderEventPublisher`;
  si se quita `Inbox`, el paso 1 confirma que el modelo no cambió).
