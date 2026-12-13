# Inbox/outbox genérico 3/11: Shopify al `ClaimedOutboxConsumer` de BuildingBlocks — diseño

Fecha: 2026-12-13. Rama: `feature/shopify-claimed-consumer` (base `develop` 918331619). Repo: `qep-backend`.
Tarjeta: <https://trello.com/c/6ITjT60w>. Origen: seguimiento de <https://trello.com/c/CmzpFA0e> (merge `9fd07b518`).
Spec base: [`2026-12-12-generic-inbox-outbox-design.md`](2026-12-12-generic-inbox-outbox-design.md) §2 (tabla de diferencias,
fila 4, y «Rebanadas siguientes», punto 3). Ramas hermanas con el mismo enfoque: `feature/pipeline-claimed-consumer` y
`feature/messaging-claimed-consumer` (specs `2026-12-13-pipeline-claimed-consumer-design.md` y
`2026-12-13-messaging-claimed-consumer-design.md`).

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> Qué: Shopify tiene ShopifyClaimedOutboxConsumer.cs (tipos con prefijo, p. ej. ShopifyClaimedMessage) y ShopifyInbox. Los usan
> CitySynonymEventsProcessor y QuotationOrderEventsProcessor. Semántica: CurveLease.
> Arreglo: pasar a BuildingBlocks.Infrastructure.Messaging (ClaimedOutboxConsumer<…> con ClaimMode.CurveLease, InboxClaims),
> imitando el piloto de Storage. Entidad del inbox → IInboxEntry, proyección → IOutboxEntry. Borrar la copia. Corregir el README:
> la línea «ShopifyClaimedOutboxConsumer y ShopifyInbox son copia literal de las de Pipeline» deja de ser cierta.

**Criterios de aceptación (de la tarjeta):**

1. Sin cambio de comportamiento ni de esquema (sin migración).
2. Se saca Shopify de `InboxOutboxConsolidationTests` y se actualiza `MultiReplicaInventory`.
3. Integración de Shopify filtrada a los dos procesadores, en verde.

**Lo que dice el código (verificado, gana sobre la tarjeta):**

- La copia está en `src/Modules/Shopify/Modules.Shopify.Infrastructure/Messaging/ShopifyClaimedOutboxConsumer.cs` (con el record
  `ShopifyClaimedMessage`) y la clase `ShopifyInboxClaims` dentro de `Persistence/ShopifyInbox.cs`, el único archivo de Shopify con
  `ON CONFLICT (consumer, message_id)`. En el mismo archivo viven `ShopifyInboxMessage` y `ShopifyOutboxRecord`, que se quedan.
- Usuarios: `CitySynonymEventsProcessor` (consumidor `shopify.city-synonym-events`, eventos `ResolvedEvent` y `CorrectedEvent`,
  procesa dentro de `IShopifyUnitOfWork.BeginTransactionAsync`) y `QuotationOrderEventsProcessor` (consumidor
  `shopify.quotation-order-events`, evento `ShippingPartyChangedEvent`). Los dos: curva 5 s, 30 s, 5 min; `ErrorAfterAttempts = 3`;
  `MarkProcessedAsync` y luego `SaveChangesAsync` del `IShopifyUnitOfWork`. Ninguna prueba usa la propiedad `internal Claims`.
- La base genérica reproduce la copia sin cambiarla: mismo lote LINQ (eventos, sin fila terminada ni reclamo vigente, por
  `OccurredAt`, 20), misma sentencia de curva (`InboxClaims.TryClaimAsync`, `LEAST(attempts + 1, cardinality)`), en `CurveLease` no
  hace nada tras una falla, y `MarkProcessedAsync` deja la entidad rastreada con `ProcessedAt = Now` para el `SaveChanges` de quien
  llama. La firma de `onFailure` (`Action<Exception, TRecord, int?>`) es la misma. **No hay decisión abierta.**
- **`Modules.Shopify.Infrastructure.csproj` ya referencia `BuildingBlocks.Infrastructure`**: no cambian referencias ni lock files.
- **Shopify no tiene prueba de «modelo sin cambios pendientes»** (ningún archivo de `tests/Modules/Shopify/` llama
  `HasPendingModelChanges`). Se crea en el paso 1, como la de Storage, con `ShopifyDbContextFactory`.
- Cobertura de hoy de los consumidores: doble drenado con `attempts = 1`
  (`ShopifyCityCorrectionFlowTests.AResolvedEventInTheOutboxSeedsJobsOnceEvenIfProcessedTwice`,
  `ShopifyDeliveryEditPushTests.TheConsumerEnqueuesAShippingAddressPush`), payload roto, candado del sinónimo y tenant en
  eliminación. **No hay** prueba de dos réplicas ni de falla y reintento al vencer el reclamo: se suman antes de migrar (pasos 2 y 3).

- **Prototipo:** no aplica.
- **Necesidad:** no aplica.
- **Evidencia:** ninguna (refactor interno; no cambia UI ni contrato API).

## 2. Diseño

- **Capa y módulo:** todo en `Modules.Shopify.Infrastructure` (Messaging y Persistence); la base
  `BuildingBlocks.Infrastructure.Messaging` **no se toca**. Pruebas en `Modules.Shopify.UnitTests`, `Modules.Shopify.IntegrationTests`
  y `ArchitectureTests`.
- **Patrón:** outbox/inbox transaccional del repo (README § «Outbox e Inbox (ADR 0009)») con el reclamo por consumidor de la base
  genérica en `ClaimMode.CurveLease`, el modo que existe para migrar sin cambio de comportamiento (spec base §2, «Decisión»). El
  efecto y la marca del inbox siguen en el mismo `SaveChanges` del `IShopifyUnitOfWork` (y, en `CitySynonymEventsProcessor`, dentro
  de su transacción explícita, que no cambia).
- **Piezas:**
  - `ShopifyInboxMessage : IInboxEntry` y `ShopifyOutboxRecord : IOutboxEntry` (en `Persistence/ShopifyInbox.cs`). Sus propiedades
    ya cumplen los contratos; el modelo de EF y el esquema no cambian.
  - Los dos procesadores usan `ClaimedOutboxConsumer<ShopifyDbContext, ShopifyInboxMessage, ShopifyOutboxRecord>` con
    `new ClaimedOutboxOptions(Consumer, [<sus eventos>], RetryDelays, ClaimMode.CurveLease)`; `ProcessAsync` recibe
    `ClaimedMessage<ShopifyDbContext, ShopifyOutboxRecord>` y `LogFailure` recibe `ShopifyOutboxRecord`. Curva, consumidor, eventos,
    logs y `ErrorAfterAttempts` no cambian.
  - Se borran `Messaging/ShopifyClaimedOutboxConsumer.cs` (con `ShopifyClaimedMessage`) y la clase `ShopifyInboxClaims`.
- **Pruebas que amarran el comportamiento antes de migrar:** modelo sin cambios pendientes, dos réplicas que aplican un mensaje una
  sola vez, y una falla que deja el mensaje reclamado con el lease de la curva y vuelve al vencer. Ninguna prueba existente se toca.

**Alternativas descartadas:**

- **Camino corto: dejar la copia y sólo implementar las interfaces** (o borrar sólo `ShopifyInboxClaims`). No cumple «borrar la
  copia» ni el criterio 2; deja otra copia viva que hay que arreglar en dos sitios.
- **Pasar Shopify a `FixedLease` en esta rama.** Cambia cuándo vuelve un mensaje y exige transacción para la marca condicional:
  viola el criterio 1. Es la rebanada 11 (convergencia) del spec base.
- **Ajustar la base genérica para Shopify.** No hace falta (§1); tocarla afecta a Storage y a las ramas hermanas.
- **Un solo procesador sobre un consumidor compartido entre los dos.** Cambia la forma del módulo sin pedirlo; cada procesador
  conserva su instancia, como hoy.
- **Probar dos réplicas con un host propio por réplica.** Dos instancias del procesador sobre el mismo `IServiceScopeFactory` es lo
  que hace `HrDocumentReleaseTests.TwoReplicasPurgeOnce`, y cabe en el pool sin duplicar conexiones.
- **Provocar la falla con un doble de `ShopifyCitySynonymEventApplier`.** Es una clase propia, no un puerto: la falla sale de un
  decorador del puerto `IShopifyUnitOfWork` registrado en host propio, como las pruebas vecinas reemplazan puertos propios
  (`AJobThatKeepsFailingEndsFailedWithItsError` con `IShopifyCityCorrectionWriter`).

## 3. Código a imitar

| Pieza | Imitar |
|---|---|
| Procesador sobre el consumidor genérico en `CurveLease` (alias `using` del tipo cerrado, opciones, `MarkProcessedAsync` + `SaveChanges`) | `src/Modules/Storage/Modules.Storage.Infrastructure/HrDocuments/HrDocumentReleaseProcessor.cs` (commit `ee80aa3f2`) |
| Entidad de inbox / proyección del outbox que implementan los contratos | `src/Modules/Storage/Modules.Storage.Infrastructure/Persistence/StorageInboxMessage.cs` y `StorageOutboxMessage.cs` |
| Prueba de modelo sin cambios pendientes | `tests/Modules/Storage/Modules.Storage.UnitTests/StorageDbContextMappingTests.cs` (`TheModelHasNoChangesPendingAMigration`) |
| Prueba de dos réplicas | `tests/Modules/Storage/Modules.Storage.IntegrationTests/HrDocumentReleaseTests.cs` (`TwoReplicasPurgeOnce`) |
| Prueba de falla y reintento al vencer el reclamo | `HrDocumentReleaseTests.AnR2FailureIsRetriedWithItsClaim` (vence el reclamo con `UPDATE … claimed_until = now() - interval '1 second'`) |
| Puerto propio reemplazado en host propio | `tests/Modules/Shopify/Modules.Shopify.IntegrationTests/ShopifyCityCorrectionFlowTests.cs` (`AJobThatKeepsFailingEndsFailedWithItsError`; `CalliShop.StartAsync`: `StartDatabaseAsync` + `new QepApiFactory(...) { ConfigureTestServices = … }`) |
| Evento de sinónimo escrito a mano en el outbox (pool) | `ShopifyCityCorrectionFlowTests.AResolvedEventInTheOutboxSeedsJobsOnceEvenIfProcessedTwice` (`InsertOutboxAsync`, `RentAsync()`) |
| Evidencia en `MultiReplicaInventory` tras migrar | la entrada de `HrDocumentReleaseWorker` en `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; el código manda; commits convencionales con `Session:` y
  `Co-Authored-By:`; comprobar la rama antes de commitear; el `Up` nunca borra datos (aquí **no hay migración**: si
  `HasPendingModelChanges` da `true`, se para y se avisa, no se genera migración); specs y cambios que tocan
  `tests/ArchitectureTests/` no piden aprobación: se registran.
- `CLAUDE.md` § Convenciones del backend: auditoría y outbox en la misma transacción (la marca del inbox sigue en el `SaveChanges`
  del efecto).
- `CLAUDE.md` § Gotchas generales: `Api.exe` bloquea el build y la integración; `dotnet build … | tail` miente el exit code;
  `dotnet format` no es gate; editar `.cs` con la herramienta de edición, nunca `Set-Content`/`Out-File`; rutas absolutas del
  worktree y `Set-Location` en cada llamada de PowerShell; `git status --short` también en el checkout principal al terminar.
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador no corre el gate; integración filtrada por nombre; un bloque.
  Workspace `CLAUDE.md` § Presupuesto de pruebas: el RED de compilación no levanta contenedores; nunca dos corridas de integración a
  la vez (`Get-Process testhost, dotnet`); Kiri con `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `.claude/rules/shopify.md`: el evento de una empresa con la eliminación pedida se consume sin efecto (no se toca
  `QuotationOrderEventsProcessor.ProcessAsync` más allá del tipo del mensaje); los envíos y el candado del sinónimo no cambian.
- `.claude/rules/pruebas-y-entorno-local.md`: Shopify está en `TestHostPool` y sus hosts arrancan **sin workers**; la prueba de dos
  réplicas usa `RentAsync()`; la de falla cambia servicios del host, así que va en host propio (`StartDatabaseAsync` +
  `new QepApiFactory`) con una línea de comentario del motivo. Lo que no toca la base va en `*.UnitTests` (la del modelo).
- `.claude/rules/build-y-despliegue.md`: la clasificación de `CitySynonymEventsWorker` y `QuotationOrderEventsWorker` en
  `MultiReplicaInventory` (`Claimed`) no cambia, sólo su evidencia, en el mismo commit; tocar `tests/ArchitectureTests/` dispara el
  aviso «Requiere autorización del owner» del gate, que se registra y no frena.
- `.claude/rules/sql-entre-modulos.md`: no aplica — la base escribe `shopify.inbox_messages` con el `ShopifyDbContext`.

## 5. Archivos

**Crear:**

| Archivo | Responsabilidad |
|---|---|
| `tests/Modules/Shopify/Modules.Shopify.UnitTests/ShopifyDbContextMappingTests.cs` | `TheModelHasNoChangesPendingAMigration` con `ShopifyDbContextFactory`, sin abrir base |

**Modificar:**

| Archivo | Cambio |
|---|---|
| `src/Modules/Shopify/Modules.Shopify.Infrastructure/Persistence/ShopifyInbox.cs` | Entidad y proyección implementan `IInboxEntry` / `IOutboxEntry`; se borra `ShopifyInboxClaims`; comentarios apuntan a `InboxClaims`. Ningún comentario conserva el literal `ON CONFLICT (consumer, message_id)` (lo busca el trinquete) |
| `src/Modules/Shopify/Modules.Shopify.Infrastructure/Persistence/ShopifyDbContext.cs` | Sólo el comentario de la línea 318, que nombra `ShopifyInboxClaims` (el modelo no cambia) |
| `src/Modules/Shopify/Modules.Shopify.Infrastructure/Messaging/CitySynonymEventsProcessor.cs` | Consumidor genérico en `CurveLease`; misma curva, consumidor, eventos, transacción y logs |
| `src/Modules/Shopify/Modules.Shopify.Infrastructure/Messaging/QuotationOrderEventsProcessor.cs` | Ídem |
| `tests/Modules/Shopify/Modules.Shopify.IntegrationTests/ShopifyCityCorrectionFlowTests.cs` | Dos pruebas nuevas (pasos 2 y 3) y su decorador; las existentes no cambian |
| `tests/ArchitectureTests/ArchitectureTests/InboxOutboxConsolidationTests.cs` | Sale Shopify de las dos listas; los comentarios dicen qué módulos migraron |
| `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` | Evidencia de `CitySynonymEventsWorker` y `QuotationOrderEventsWorker` apunta al consumidor genérico; clasificación igual |
| `README.md` | Tabla de modos (fila `CurveLease`, «Quién lo usa»): Shopify pasa de «a mano» a la base genérica. En «Riesgos conocidos» se quita la viñeta «`ShopifyClaimedOutboxConsumer` y `ShopifyInbox` son copia literal de las de Pipeline» (ya no hay copia) |

**Borrar:**

| Archivo | Motivo |
|---|---|
| `src/Modules/Shopify/Modules.Shopify.Infrastructure/Messaging/ShopifyClaimedOutboxConsumer.cs` | Reemplazado por la base (incluye el record `ShopifyClaimedMessage`) |

**No cambian:** ninguna migración de Shopify, `Modules.Shopify.Infrastructure.csproj` ni lock files, nada en `src/BuildingBlocks/`,
las pruebas existentes de los consumidores (`AResolvedEventInTheOutboxSeedsJobsOnceEvenIfProcessedTwice`,
`AMalformedEventIsMarkedProcessedWithoutJobs`, `ACorrectedEventWaitsForTheSynonymLockAndSeesTheCorrectionWrittenUnderIt`, las de
`ShopifyDeliveryEditPushTests`, `ShopifyTenantDeletionIntakeTests`, `CitySynonymEndToEndTests`, `ShopifyTestPoolTests`).

**Riesgo de conflicto al mergear:** las ramas hermanas `feature/pipeline-claimed-consumer` y `feature/messaging-claimed-consumer`
editan las mismas dos listas (y su comentario) de `InboxOutboxConsolidationTests`, la misma celda «Quién lo usa» de la fila
`CurveLease` del README, y la de Pipeline reescribe la viñeta de Shopify de «Riesgos conocidos» («copia de la que tenía Pipeline
antes de migrar»). `MultiReplicaInventory` toca líneas distintas (no adyacentes). Quien mergee después resuelve conservando todas
las salidas: ningún módulo migrado en las listas, todos los migrados en la celda, y **la viñeta de Shopify fuera** (esta rama manda
sobre la reescritura de Pipeline, porque ya no queda copia).

## 6. Pasos

Un solo bloque, un commit por paso. Los pasos 1 a 3 son caracterización: se escriben **antes** de migrar y deben pasar contra el
código de hoy (su salida literal es el «antes» del criterio 1). El RED de la rebanada es el del paso 4.

**Paso 1 — Modelo sin cambios pendientes (criterio 1).**
- Prueba: `ShopifyDbContextMappingTests.TheModelHasNoChangesPendingAMigration` — con
  `new ShopifyDbContextFactory().CreateDbContext([])`, `Assert.False(context.Database.HasPendingModelChanges())`.
- Corre en verde contra el código de hoy. **Si da rojo**, el modelo ya divergía del snapshot antes de esta rama: se para, no se
  genera migración y se avisa al owner con la diferencia.

**Paso 2 — Dos réplicas aplican un mensaje una vez (criterio 1).**
- Prueba: `ShopifyCityCorrectionFlowTests.TwoReplicasApplyACitySynonymEventOnce` (pool, `RentAsync()`): un `ResolvedEvent` escrito
  con `InsertOutboxAsync` con dos ocurrencias, como en `AResolvedEventInTheOutboxSeedsJobsOnceEvenIfProcessedTwice`; dos
  `new CitySynonymEventsProcessor(scopes, NullLogger<CitySynonymEventsProcessor>.Instance)` sobre el `IServiceScopeFactory` del host
  prestado, `Task.WhenAll` de sus `ProcessBatchAsync`. Afirma: exactamente los trabajos esperados, escritos como literales (p. ej. 3
  filas en `shopify.city_correction_jobs` para el mensaje), y la fila del inbox de `shopify.city-synonym-events` terminada con
  `attempts = 1`.
- Corre en verde contra el código de hoy.

**Paso 3 — Una falla deja el mensaje reclamado con el lease de la curva y vuelve al vencer (criterio 1).**
- Prueba: `ShopifyCityCorrectionFlowTests.AFailedCitySynonymEventStaysClaimedForTheFirstLeaseAndIsRetriedWhenItExpires` (host
  propio: `StartDatabaseAsync` + `new QepApiFactory(...) { ConfigureTestServices = … }`, con una línea de comentario del motivo:
  reemplaza un servicio del host). Un decorador de `IShopifyUnitOfWork` (envuelve el `ShopifyUnitOfWork` real y delega todo) lanza en
  el primer `SaveChangesAsync` y delega en los siguientes. Con un `ResolvedEvent` en el outbox:
  - primera pasada: sin trabajos; la fila del inbox con `processed_at` nulo, `attempts = 1` y `claimed_until` entre
    `antes + 4 s` y `antes + 5 s + margen`, con `antes` tomado antes de la pasada (literales de segundos, no la curva del código);
  - una segunda pasada inmediata no hace nada (sigue `attempts = 1`, sin trabajos);
  - se vence el reclamo con `UPDATE shopify.inbox_messages SET claimed_until = now() - interval '1 second' WHERE consumer = … AND message_id = …`;
    la siguiente pasada siembra los trabajos y deja la fila terminada con `attempts = 2`.
- Corre en verde contra el código de hoy.

**Paso 4 — Trinquete de arquitectura (criterio 2). RED.**
- Prueba: `InboxOutboxConsolidationTests`, sacando `"Modules.Shopify.Infrastructure/ShopifyClaimedOutboxConsumer"` de
  `ModulesKeepingTheirConsumer` y `"src/Modules/Shopify/Modules.Shopify.Infrastructure/Persistence/ShopifyInbox.cs"` de
  `FilesKeepingTheirInboxClaim`. `OnlyModulesNotYetMigratedKeepTheirOwnClaimedOutboxConsumer` y
  `OnlyFilesNotYetMigratedKeepTheirOwnInboxClaim` fallan porque Shopify todavía tiene su copia. Evidencia: salida de `dotnet test` de
  ArchitectureTests filtrada por la clase.

**Paso 5 — Migrar Shopify (criterios 1, 2 y 3). GREEN.**
- `ShopifyInboxMessage : IInboxEntry`, `ShopifyOutboxRecord : IOutboxEntry`; los dos procesadores sobre
  `ClaimedOutboxConsumer<ShopifyDbContext, ShopifyInboxMessage, ShopifyOutboxRecord>` en `ClaimMode.CurveLease` con su `RetryDelays`
  y sus eventos; borrar `Messaging/ShopifyClaimedOutboxConsumer.cs` y `ShopifyInboxClaims`; ajustar los comentarios
  (`ShopifyInbox.cs`, `ShopifyDbContext.cs`, el `<remarks>` de los procesadores si nombra la copia).
- Evidencia de `CitySynonymEventsWorker` y `QuotationOrderEventsWorker` en `MultiReplicaInventory.cs` en el mismo commit, con el
  formato de la de `HrDocumentReleaseWorker`: archivo y línea del consumidor en cada procesador, «ClaimedOutboxConsumer genérico de
  BuildingBlocks, modo CurveLease (InboxClaims.cs:64, ON CONFLICT (consumer, message_id), spec 2026-12-12)»; la de
  `QuotationOrderEventsWorker` conserva «dos réplicas encolando a la vez sobre la misma fila chocan con
  IX_order_pushes_mirror_pending y se reintenta».
- Verde: `InboxOutboxConsolidationTests` y `MultiReplicaInventoryTests` (filtradas), `ShopifyDbContextMappingTests`, y la
  integración de Shopify filtrada a los dos procesadores (criterio 3), **sin tocar las pruebas**:
  `FullyQualifiedName~ShopifyCityCorrectionFlowTests|FullyQualifiedName~ShopifyDeliveryEditPushTests|FullyQualifiedName~ShopifyTenantDeletionIntakeTests|FullyQualifiedName~CitySynonymEndToEndTests`
  (incluye las dos nuevas).

**Paso 6 — Cierre.**
- `dotnet build` de la solución sin pipe (exit 0; cualquier `CS****` es real).
- `ArchitectureTests` completo (incluido `ShopifyLayerTests`) y `Modules.Shopify.UnitTests` completo.
- `git diff develop --stat -- '**/Migrations/**'` vacío (criterio 1).
- README (tabla de modos y viñeta de «Riesgos conocidos»), en un commit `docs:`.
- `git status --short` en el worktree y en el checkout principal.

## 7. Atajos prohibidos

Además de los de `qcode-dev-ai/docs/atajos.md`:

- Dejar `ShopifyClaimedOutboxConsumer.cs`, `ShopifyClaimedMessage` o `ShopifyInboxClaims` «por si acaso», o marcarlos `[Obsolete]`.
- Cambiar la curva (5 s, 30 s, 5 min), los consumidores, los eventos, `BatchSize`, `ErrorAfterAttempts`, los mensajes de log o el
  modo (`FixedLease`) en esta rama; quitar la transacción explícita de `CitySynonymEventsProcessor`.
- Tocar `BuildingBlocks.Infrastructure.Messaging` o migrar otro módulo, aunque sea «trivial».
- Generar una migración (ni vacía) o renombrar entidades, propiedades o columnas de Shopify.
- Modificar pruebas existentes para que pasen tras migrar.
- Provocar la falla con un doble de `ShopifyCitySynonymEventApplier` u otra clase propia que no sea el puerto `IShopifyUnitOfWork`.
- Montar la prueba de falla sobre un host del pool cambiándole servicios.
- Valores esperados de lease calculados con `RetryDelays`, `Leases` o `LeaseFor`: literales.
- Dejar en un comentario el literal `ON CONFLICT (consumer, message_id)` en `src/Modules/Shopify/` (rompe el trinquete) o sacar
  Shopify de las listas sin haber borrado la copia.
- Editar `.cs` con `Set-Content`/`Out-File`.

## 8. Lo que queda al criterio del implementador

- Si el consumidor queda como campo privado (como Storage) o como la propiedad `internal Claims` de hoy (ninguna prueba la usa).
- Usar alias `using` para los tipos genéricos cerrados, como Storage.
- Conservar o quitar los `DbSet` `Inbox` y `Outbox` de `ShopifyDbContext` si quedan sin uso (el modelo los mapea igual con
  `ConfigureInbox`/`ConfigureOutboxProjection`; si se quitan, el paso 1 lo confirma).
- Dónde viven el decorador y los ayudantes de las pruebas nuevas (en la clase de prueba o en `ShopifyApiHarness`), el payload exacto
  del evento y el margen de reloj de la prueba del paso 3.
- El texto de los comentarios, de la evidencia y de las líneas del README (en español, tuteando).
