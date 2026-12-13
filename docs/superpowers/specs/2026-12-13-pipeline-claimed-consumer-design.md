# Inbox/outbox genérico 1/11: Pipeline al `ClaimedOutboxConsumer` de BuildingBlocks — diseño

Fecha: 2026-12-13. Rama: `feature/pipeline-claimed-consumer` (base `develop` 918331619). Repo: `qep-backend`.
Tarjeta: <https://trello.com/c/fqCIvTLf>. Origen: seguimiento de <https://trello.com/c/CmzpFA0e> (merge `9fd07b518`).
Spec base: [`2026-12-12-generic-inbox-outbox-design.md`](2026-12-12-generic-inbox-outbox-design.md) §2 (tabla de diferencias,
fila 2, y «Rebanadas siguientes», punto 1).

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> Qué: Pipeline tiene su propia copia de `Messaging/ClaimedOutboxConsumer.cs` y del reclamo del inbox (INSERT … ON CONFLICT
> (consumer, message_id)). La usa `QuotationEventsProcessor`. Semántica: `CurveLease` (la curva es el lease del reclamo; tras una
> falla no se hace nada, el mensaje vuelve cuando vence el reclamo).
> Arreglo: pasar a la base `BuildingBlocks.Infrastructure.Messaging` (`ClaimedOutboxConsumer<TContext,TInbox,TRecord>` con
> `ClaimMode.CurveLease`, `InboxClaims`), como ya se hizo con Storage (`HrDocumentReleaseProcessor`, piloto a imitar). La entidad
> del inbox implementa `IInboxEntry` y la proyección del outbox `IOutboxEntry`. Borrar la copia propia.

**Criterios de aceptación (de la tarjeta):**

1. Sin cambio de comportamiento observable ni de esquema (sin migración; la prueba de «modelo sin cambios pendientes» del módulo
   en verde).
2. Se saca Pipeline de la lista de `InboxOutboxConsolidationTests` y se actualiza su evidencia en `MultiReplicaInventory`.
3. Integración de Pipeline filtrada a sus procesadores, en verde.

**Lo que dice el código (verificado, gana sobre la tarjeta):**

- La copia está donde dice la tarjeta: `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Messaging/ClaimedOutboxConsumer.cs`
  (con el record `ClaimedMessage`) y `PipelineInboxClaims` dentro de `Persistence/PipelineInbox.cs`, el único archivo de Pipeline
  con `ON CONFLICT (consumer, message_id)`. Su único usuario es `QuotationEventsProcessor` (curva 5 s, 30 s, 5 min; consumidor
  `pipeline.quotation-events`; cuatro eventos).
- **Pipeline no tiene la prueba de «modelo sin cambios pendientes»**: ningún archivo de `tests/Modules/Pipeline/` llama
  `HasPendingModelChanges`. Hay que crearla (paso 1), como la de Storage.
- **`Modules.Pipeline.Infrastructure.csproj` no referencia `BuildingBlocks.Infrastructure`**: la referencia de proyecto es nueva
  para el módulo (ya la tienen Storage, Identity, Messaging, Purchases, Quotations y otros). Arrastra los lock files.
- La base genérica reproduce la copia de Pipeline sin cambiarla: mismo lote LINQ (eventos, sin fila terminada ni reclamo vigente,
  por `OccurredAt`, 20), misma sentencia de curva, en `CurveLease` no hace nada tras una falla, y `MarkProcessedAsync` deja la
  entidad rastreada con `ProcessedAt = Now` para el `SaveChanges` de quien llama. La firma de `onFailure`
  (`Action<Exception, TRecord, int?>`) es la misma. **No hay decisión abierta.**
- Hoy no hay prueba de dos réplicas sobre el consumidor de Pipeline ni de reintento tras una falla
  (`tests/Modules/Pipeline/Modules.Pipeline.IntegrationTests/QuotationEventsWorkerTests.cs` cubre los cuatro eventos, el doble
  drenado, el payload roto y el tenant sin capacidad). Se suman antes de migrar (pasos 2 y 3), como pide el «Ojo» de la tarjeta.

- **Prototipo:** no aplica.
- **Necesidad:** no aplica.
- **Evidencia:** ninguna (refactor interno; no cambia UI ni endpoint).

## 2. Diseño

- **Capa y módulo:** todo en `Modules.Pipeline.Infrastructure` (Messaging y Persistence) más su `.csproj`; la base
  `BuildingBlocks.Infrastructure.Messaging` **no se toca**. Pruebas en `Modules.Pipeline.UnitTests`,
  `Modules.Pipeline.IntegrationTests` y `ArchitectureTests`.
- **Patrón:** outbox/inbox transaccional del repo (README § «Outbox e Inbox (ADR 0009)») con el reclamo por consumidor de la
  base genérica en modo `ClaimMode.CurveLease`, el modo que existe para migrar sin cambio de comportamiento (spec base §2,
  «Decisión»). El efecto, la auditoría y la marca del inbox siguen en el mismo `SaveChanges` (`IPipelineUnitOfWork`).
- **Piezas:**
  - `PipelineInboxMessage : IInboxEntry` y `PipelineOutboxRecord : IOutboxEntry` (en `Persistence/PipelineInbox.cs`). Sus
    propiedades ya cumplen los contratos; el modelo de EF y el esquema no cambian.
  - `QuotationEventsProcessor` usa `ClaimedOutboxConsumer<PipelineDbContext, PipelineInboxMessage, PipelineOutboxRecord>` con
    `new ClaimedOutboxOptions(Consumer, [SentEvent, ConvertedEvent, OrderCreatedEvent, OrderCancelledEvent], RetryDelays, ClaimMode.CurveLease)`;
    `ProcessAsync` recibe `ClaimedMessage<PipelineDbContext, PipelineOutboxRecord>`. Curva, consumidor, eventos, logs y
    `ErrorAfterAttempts` no cambian.
  - Se borran `Messaging/ClaimedOutboxConsumer.cs` (con su `ClaimedMessage`) y la clase `PipelineInboxClaims`.
- **Pruebas que amarran el comportamiento antes de migrar:** la del modelo sin cambios pendientes, dos réplicas que aplican un
  mensaje una sola vez, y una falla que deja el mensaje reclamado con el lease de la curva y vuelve al vencer. Las cuatro
  existentes de `QuotationEventsWorkerTests` no se tocan.

**Alternativas descartadas:**

- **Camino corto: dejar la copia y sólo implementar las interfaces** (o borrar sólo `PipelineInboxClaims`). No cumple «borrar la
  copia propia» ni el criterio 2; deja otra copia viva.
- **Pasar Pipeline a `FixedLease` en esta rama.** Cambia cuándo vuelve un mensaje y obliga a abrir transacción para la marca
  condicional: viola el criterio 1. Es la rebanada 11 (convergencia) del spec base.
- **Ajustar la base genérica para Pipeline.** No hace falta (ver §1); tocarla afectaría a Storage y es otro alcance.
- **Probar dos réplicas con un host propio por réplica.** Dos hosts duplican conexiones sin aportar nada: dos instancias del
  procesador sobre el mismo `IServiceScopeFactory` es lo que hace `HrDocumentReleaseTests.TwoReplicasPurgeOnce`, y cabe en el pool.
- **Provocar la falla con un doble de `QuotationEventApplier` o de `IPipelineCustomerDirectory`.** Simula una clase propia;
  la falla sale del decorador de `IPipelineUnitOfWork` que ya usa `ChatbotDealMoverTests` (`InterferingUnitOfWork`).

## 3. Código a imitar

| Pieza | Imitar |
|---|---|
| Procesador sobre el consumidor genérico en `CurveLease` (alias `using` del tipo cerrado, opciones, `MarkProcessedAsync` + `SaveChanges`) | `src/Modules/Storage/Modules.Storage.Infrastructure/HrDocuments/HrDocumentReleaseProcessor.cs` y su commit `ee80aa3f2` |
| Entidad de inbox / proyección del outbox que implementan los contratos | `src/Modules/Storage/Modules.Storage.Infrastructure/Persistence/StorageInboxMessage.cs` y `StorageOutboxMessage.cs` |
| Prueba de modelo sin cambios pendientes | `tests/Modules/Storage/Modules.Storage.UnitTests/StorageDbContextMappingTests.cs` (`TheModelHasNoChangesPendingAMigration`) |
| Prueba de dos réplicas | `tests/Modules/Storage/Modules.Storage.IntegrationTests/HrDocumentReleaseTests.cs` (`TwoReplicasPurgeOnce`) |
| Prueba de falla y reintento al vencer el reclamo | `HrDocumentReleaseTests` (`AnR2FailureIsRetriedWithItsClaim`: vence el reclamo con `UPDATE … claimed_until = now() - interval '1 second'`) |
| Falla provocada con un decorador de la unidad de trabajo en host propio | `tests/Modules/Pipeline/Modules.Pipeline.IntegrationTests/ChatbotDealMoverTests.cs` (`InterferingUnitOfWork`, `WithInterference`, `Fixture.StartAsync(ownHost: true)`) |
| Evidencia en `MultiReplicaInventory` tras migrar | la entrada de `HrDocumentReleaseWorker` en `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; el código manda (la prueba de modelo que no existía);
  commits convencionales con `Session:` y `Co-Authored-By:`; comprobar la rama antes de commitear; el `Up` nunca borra datos
  (aquí **no hay migración**: si `HasPendingModelChanges` da `true`, se para y se avisa, no se genera migración); specs y
  cambios de arquitectura no piden aprobación, se registran.
- `CLAUDE.md` § Convenciones del backend: auditoría y outbox en la misma transacción (la marca del inbox sigue en el
  `SaveChanges` del efecto).
- `CLAUDE.md` § Gotchas generales: `Api.exe` bloquea el build; `dotnet build … | tail` miente el exit code; `dotnet format` no es
  gate; editar `.cs` con la herramienta de edición; rutas absolutas del worktree y `Set-Location` en cada llamada de PowerShell;
  `git status --short` también en el checkout principal al terminar.
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador no corre el gate; integración filtrada por nombre;
  un bloque. Workspace `CLAUDE.md` § Presupuesto de pruebas: el RED de compilación no levanta contenedores; nunca dos corridas de
  integración a la vez (`Get-Process testhost, dotnet`); Kiri con `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `.claude/rules/pipeline.md`: los hechos de cotización entran sólo por el outbox; el negocio creado por un evento conserva al
  asesor (no se toca `QuotationEventApplier`).
- `.claude/rules/pruebas-y-entorno-local.md`: Pipeline está en `TestHostPool` y sus hosts arrancan **sin workers**; la prueba
  de dos réplicas usa `RentAsync()` (no deriva el host); la de falla deriva el host con `WithWebHostBuilder`, así que lleva
  host propio (`StartDatabaseAsync` + `new QepApiFactory`) con una línea de comentario del motivo. Lo que no toca la base va en
  `*.UnitTests` (la prueba del modelo).
- `.claude/rules/build-y-despliegue.md`: lock files regenerados y commiteados con el cambio de referencias; la clasificación de
  `QuotationEventsWorker` en `MultiReplicaInventory` (`Claimed`) no cambia, sólo su evidencia, en el mismo commit; tocar
  `tests/ArchitectureTests/` dispara el aviso «Requiere autorización del owner» del gate, que se registra y no frena.
- `.claude/rules/sql-entre-modulos.md`: no aplica — la base escribe `pipeline.inbox_messages` con el `PipelineDbContext`.

## 5. Archivos

**Crear:**

| Archivo | Responsabilidad |
|---|---|
| `tests/Modules/Pipeline/Modules.Pipeline.UnitTests/PipelineDbContextMappingTests.cs` | `TheModelHasNoChangesPendingAMigration` con `PipelineDbContextFactory`, sin abrir base |

**Modificar:**

| Archivo | Cambio |
|---|---|
| `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Modules.Pipeline.Infrastructure.csproj` | `ProjectReference` a `BuildingBlocks.Infrastructure` |
| `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Persistence/PipelineInbox.cs` | Entidad y proyección implementan `IInboxEntry` / `IOutboxEntry`; se borra `PipelineInboxClaims`; comentarios apuntan a `InboxClaims` |
| `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Persistence/PipelineDbContext.cs` | Sólo el comentario que nombra `PipelineInboxClaims` (el modelo no cambia) |
| `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Messaging/QuotationEventsProcessor.cs` | Consumidor genérico en `CurveLease`, misma curva, consumidor y eventos |
| `tests/Modules/Pipeline/Modules.Pipeline.IntegrationTests/QuotationEventsWorkerTests.cs` | Dos pruebas nuevas (pasos 2 y 3); las cuatro existentes no cambian |
| `tests/ArchitectureTests/ArchitectureTests/InboxOutboxConsolidationTests.cs` | Sale Pipeline de las dos listas; comentario «Storage y Pipeline migraron» |
| `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` | Evidencia de `QuotationEventsWorker` apunta al consumidor genérico; clasificación igual |
| `README.md` | Tabla de modos (§ del reclamo por consumidor): `CurveLease` lo usan Storage y Pipeline, Pipeline sale de «a mano»; la nota de Shopify («copia literal de las de Pipeline») pasa a decir que es copia de la que tenía Pipeline antes de migrar |
| `packages.lock.json` que cambien por la referencia nueva (Pipeline.Infrastructure y sus dependientes) | Regenerados con `dotnet restore --force-evaluate` sobre esos proyectos |

**Borrar:**

| Archivo | Motivo |
|---|---|
| `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Messaging/ClaimedOutboxConsumer.cs` | Reemplazado por la base (incluye el record `ClaimedMessage`) |

**No cambian (caracterización):** `SentConvertedAndCancelledFlowThroughTheWorker`, `AnOrderWithoutQuotationAndItsCancellationFlowThroughTheWorker`,
`AMessageIsAppliedOnceEvenIfDrainedTwice`, `AMalformedPayloadIsMarkedProcessedWithoutEffect`,
`ATenantWithoutTheCapabilityIsProcessedWithoutEffect`, `Modules.Pipeline.UnitTests.QuotationEventsWorkerTests`, ninguna
migración de Pipeline, nada en `src/BuildingBlocks/`.

## 6. Pasos

Un solo bloque, un commit por paso. Los pasos 1 a 3 son caracterización: se escriben **antes** de migrar y deben pasar contra el
código de hoy (su salida literal es el «antes» del criterio 1). El RED de la rebanada es el del paso 4.

**Paso 1 — Modelo sin cambios pendientes (criterio 1).**
- Prueba: `PipelineDbContextMappingTests.TheModelHasNoChangesPendingAMigration` — con `new PipelineDbContextFactory().CreateDbContext([])`,
  `Assert.False(context.Database.HasPendingModelChanges())`.
- Corre en verde contra el código de hoy. **Si da rojo**, el modelo ya divergía del snapshot antes de esta rama: se para, no se
  genera migración, y se avisa al owner con la diferencia.

**Paso 2 — Dos réplicas aplican un mensaje una vez (criterio 1).**
- Prueba: `QuotationEventsWorkerTests.TwoReplicasApplyAMessageOnce` (pool, `RentAsync()`): tenant con Pipeline, un
  `quotations.quotation.sent.v1`; dos `new QuotationEventsProcessor(scopes, NullLogger<QuotationEventsProcessor>.Instance)` sobre
  el `IServiceScopeFactory` del host, `Task.WhenAll` de sus `ProcessBatchAsync`. Afirma: un solo negocio del cliente, una sola
  fila de `pipeline.deal_quotations` para la cotización, la fila del inbox terminada con `attempts = 1`.
- Corre en verde contra el código de hoy.

**Paso 3 — Una falla deja el mensaje reclamado con el lease de la curva y vuelve al vencer (criterio 1).**
- Prueba: `QuotationEventsWorkerTests.AFailedMessageStaysClaimedForTheFirstLeaseAndIsRetriedWhenItExpires` (host propio, una
  línea de comentario: deriva el host con `WithWebHostBuilder`). Un decorador de `IPipelineUnitOfWork` (como
  `InterferingUnitOfWork`) lanza en el primer `SaveChangesAsync` y delega en los siguientes. Primera pasada: sin negocio; la fila
  del inbox con `processed_at` nulo, `attempts = 1` y `claimed_until` no más de 5 s después de un instante tomado antes de la
  pasada (literal `TimeSpan.FromSeconds(5)` más un margen de reloj, no la curva del código). Una segunda pasada inmediata no
  hace nada (sigue `attempts = 1`). Se vence el reclamo con
  `UPDATE pipeline.inbox_messages SET claimed_until = now() - interval '1 second' …`; la siguiente pasada crea el negocio y deja
  la fila terminada con `attempts = 2`.
- Corre en verde contra el código de hoy.

**Paso 4 — Trinquete de arquitectura (criterio 2). RED.**
- Prueba: `InboxOutboxConsolidationTests`, sacando `"Modules.Pipeline.Infrastructure/ClaimedOutboxConsumer"` de
  `ModulesKeepingTheirConsumer` y `"src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Persistence/PipelineInbox.cs"` de
  `FilesKeepingTheirInboxClaim`. `OnlyModulesNotYetMigratedKeepTheirOwnClaimedOutboxConsumer` y
  `OnlyFilesNotYetMigratedKeepTheirOwnInboxClaim` fallan porque Pipeline todavía tiene su copia. Evidencia: salida de
  `dotnet test` de ArchitectureTests filtrada por la clase.

**Paso 5 — Migrar Pipeline (criterios 1 y 2). GREEN.**
- `ProjectReference` a `BuildingBlocks.Infrastructure` y lock files regenerados.
- `PipelineInboxMessage : IInboxEntry`, `PipelineOutboxRecord : IOutboxEntry`; `QuotationEventsProcessor` sobre
  `ClaimedOutboxConsumer<PipelineDbContext, PipelineInboxMessage, PipelineOutboxRecord>` en `ClaimMode.CurveLease` con
  `RetryDelays` y los cuatro eventos; borrar `Messaging/ClaimedOutboxConsumer.cs` y `PipelineInboxClaims`; ajustar comentarios
  (`PipelineInbox.cs`, `PipelineDbContext.cs`).
- Evidencia de `QuotationEventsWorker` en `MultiReplicaInventory.cs` en el mismo commit, con el formato de la de
  `HrDocumentReleaseWorker`: archivo y línea del consumidor en `QuotationEventsProcessor.cs`, «ClaimedOutboxConsumer genérico de
  BuildingBlocks, modo CurveLease (InboxClaims.cs:64, ON CONFLICT (consumer, message_id), spec 2026-12-12)».
- Verde: `InboxOutboxConsolidationTests` y `MultiReplicaInventoryTests` (filtradas), `PipelineDbContextMappingTests`, y la
  integración de Pipeline filtrada a `QuotationEventsWorkerTests` (las cuatro de siempre más las dos nuevas, **sin tocarlas**)
  — criterio 3.

**Paso 6 — Cierre.**
- `dotnet build` de la solución sin pipe (exit 0; cualquier `CS****` es real).
- `ArchitectureTests` completo (incluidos `PipelineLayerTests` e `ImageSharpReferenceTests`) y `Modules.Pipeline.UnitTests`
  completo.
- `git diff develop --stat -- '**/Migrations/**'` vacío (criterio 1).
- README (tabla de modos y nota de Shopify), en un commit `docs:`.
- `git status --short` en el worktree y en el checkout principal.

## 7. Atajos prohibidos

Además de los de `qcode-dev-ai/docs/atajos.md`:

- Dejar `ClaimedOutboxConsumer.cs` o `PipelineInboxClaims` «por si acaso», o marcarlos `[Obsolete]`.
- Cambiar la curva (5 s, 30 s, 5 min), el consumidor `pipeline.quotation-events`, los eventos, `BatchSize` o el modo
  (`FixedLease`) en esta rama.
- Tocar `BuildingBlocks.Infrastructure.Messaging` o migrar otro módulo, aunque sea «trivial».
- Generar una migración (ni vacía) o renombrar entidades, propiedades o columnas de Pipeline.
- Modificar las cuatro pruebas existentes de `QuotationEventsWorkerTests` para que pasen tras migrar.
- Provocar la falla con un doble de `QuotationEventApplier`, `IPipelineCustomerDirectory` u otra clase propia que no sea el
  decorador de la unidad de trabajo que ya usan las pruebas vecinas.
- Montar la prueba de falla sobre un host del pool derivándolo con `WithWebHostBuilder`.
- Valores esperados de lease calculados con `RetryDelays` o `LeaseFor`: literales.
- Regenerar los lock files de todo el repo, o no commitearlos.
- Editar `.cs` con `Set-Content`/`Out-File`.

## 8. Lo que queda al criterio del implementador

- Si el consumidor queda como campo privado (como Storage) o como la propiedad `internal Claims` de hoy (ninguna prueba la usa).
- Usar alias `using` para los tipos genéricos cerrados, como Storage.
- Conservar o quitar los `DbSet` `Inbox` y `Outbox` de `PipelineDbContext` si quedan sin uso (quitarlos no cambia el modelo
  porque `ConfigureInbox`/`ConfigureOutboxProjection` mapean las entidades; si se quitan, el paso 1 lo confirma).
- Dónde viven el decorador y los ayudantes de las pruebas nuevas (en la clase de prueba o en `PipelineApiHarness`), y el
  margen de reloj exacto de la prueba del paso 3.
- El texto de los comentarios, de la evidencia y de las líneas del README (en español, tuteando).
