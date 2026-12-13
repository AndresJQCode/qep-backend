# Inbox/outbox genérico 2/11: Messaging (HistorySync) al `ClaimedOutboxConsumer` de BuildingBlocks — diseño

Fecha: 2026-12-13. Rama: `feature/messaging-claimed-consumer` (base `develop` 918331619). Repo: `qep-backend`.
Tarjeta: «[backend] Inbox/outbox genérico 2/11: migrar Messaging (HistorySync) al ClaimedOutboxConsumer de BuildingBlocks».
Origen: seguimiento de <https://trello.com/c/CmzpFA0e> (merge `9fd07b518`). Spec base:
[`2026-12-12-generic-inbox-outbox-design.md`](2026-12-12-generic-inbox-outbox-design.md) §2 (tabla de diferencias, fila 3, y
«Rebanadas siguientes», punto 2).

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> Qué: Messaging tiene su copia en HistorySync/ClaimedOutboxConsumer.cs (namespace Coexistence) más el reclamo del inbox. La usan
> CustomerMediaPurgeProcessor y CoexistenceEventsProcessor. Semántica: CurveLease.
> Arreglo: Pasar a BuildingBlocks.Infrastructure.Messaging (ClaimedOutboxConsumer<…> con ClaimMode.CurveLease, InboxClaims), imitando
> el piloto de Storage (HrDocumentReleaseProcessor). Entidad del inbox → IInboxEntry, proyección del outbox → IOutboxEntry. Borrar la
> copia.

**Criterios de aceptación (de la tarjeta, «Hecho cuando»):**

1. Sin cambio de comportamiento ni de esquema (sin migración).
2. Se saca Messaging de `InboxOutboxConsolidationTests` y se actualiza `MultiReplicaInventory`.
3. Integración de Messaging filtrada a los dos procesadores, en verde.

**Lo que dice el código (verificado, gana sobre la tarjeta):**

- La copia está donde dice la tarjeta: `src/Modules/Messaging/Modules.Messaging.Infrastructure/HistorySync/ClaimedOutboxConsumer.cs`,
  namespace `Modules.Messaging.Infrastructure.Coexistence`, con el record `ClaimedMessage`. El reclamo es `MessagingInboxClaims`, dentro
  de `Persistence/MessagingInbox.cs`: es el único archivo de Messaging con `ON CONFLICT (consumer, message_id)`.
- Sus dos únicos usuarios son los de la tarjeta, los dos con la curva 5 s, 30 s, 5 min y `ErrorAfterAttempts = 3`:
  - `CoexistenceEventsProcessor` (consumidor `messaging.coexistence-events`, evento `integrations.whatsapp-coexistence-connected.v1`).
    Abre una **transacción explícita** porque el alta de `messaging.history_syncs` es SQL crudo; la marca del inbox va en el
    `SaveChanges` de esa transacción. Expone el consumidor como `internal Claims`, que **ninguna prueba usa**.
  - `CustomerMediaPurgeProcessor` (consumidor `messaging.customer-media-purge`, evento `MessagingSubscribedEvents.CustomerMediaReleased`).
    Campo privado `claims`; importa el namespace `Coexistence` sólo por el consumidor.
- `MessagingInboxMessage` y `MessagingOutboxRecord` ya tienen las propiedades de `IInboxEntry` e `IOutboxEntry`, y `ConfigureInbox`
  (`MessagingDbContext.cs:1001`) ya mapea la clave `(Consumer, MessageId)` y las columnas `consumer`, `message_id`, `processed_at`,
  `claimed_until` y `attempts` que valida `InboxTable`. Implementar las interfaces no cambia el modelo.
- `Modules.Messaging.Infrastructure.csproj` **ya referencia** `BuildingBlocks.Infrastructure`: no hay referencia nueva ni lock files.
- La base genérica reproduce la copia sin cambiarla: mismo lote LINQ (eventos, sin fila terminada ni reclamo vigente, por
  `OccurredAt`, 20), misma sentencia de curva, en `CurveLease` no hace nada tras una falla, y `MarkProcessedAsync` deja la entidad
  rastreada con `ProcessedAt = Now` para el `SaveChanges` de quien llama (que en Coexistence sigue dentro de su transacción). La firma de
  `onFailure` (`Action<Exception, TRecord, int?>`) es la misma. **BuildingBlocks no cambia.**
- **Messaging no tiene la prueba de «modelo sin cambios pendientes»**: ningún archivo de `tests/Modules/Messaging/` llama
  `HasPendingModelChanges`. Hay que crearla (paso 1) para que el criterio 1 tenga evidencia.
- Hoy no hay prueba de dos réplicas sobre ningún consumidor de Messaging, ni una que amarre el lease del primer intento fallido
  (`CustomerMediaPurgeTests.AFailedDeleteIsRetried` sólo comprueba que vuelve tras vencer el reclamo). Se suman antes de migrar
  (pasos 2 y 3), como en la rebanada 1/11 (Pipeline).

- **Prototipo:** no aplica.
- **Necesidad:** no aplica (seguimiento de <https://trello.com/c/CmzpFA0e>).
- **Evidencia:** ninguna (refactor interno; no cambia UI ni endpoint).

## 2. Diseño

- **Capa y módulo:** todo en `Modules.Messaging.Infrastructure` (`HistorySync/`, `CustomerDeletion/`, `Persistence/`). La base
  `BuildingBlocks.Infrastructure.Messaging` **no se toca**. Pruebas en `Modules.Messaging.UnitTests`, `Modules.Messaging.IntegrationTests`
  y `ArchitectureTests`.
- **Patrón:** outbox/inbox transaccional del repo (README § «Outbox e Inbox (ADR 0009)») con el reclamo por consumidor de la base
  genérica en modo `ClaimMode.CurveLease`, el modo que existe para migrar sin cambio de comportamiento (spec base §2, «Decisión»). El
  efecto y la marca del inbox siguen en el mismo `SaveChanges` (`MessagingSaveChanges.SaveAsync`); en Coexistence, además, dentro de su
  transacción explícita, que no cambia.
- **Piezas:**
  - `MessagingInboxMessage : IInboxEntry` y `MessagingOutboxRecord : IOutboxEntry` (en `Persistence/MessagingInbox.cs`). Sin tocar
    propiedades: `MessagingOutboxRecord` conserva `CorrelationId`, `ProcessedAt`, `Attempts` y `LastError`, que usan
    `ConversationAssignmentOutbox`, `TemplateHeaderImageReleasePublisher` y `MessagingSaveChanges`.
  - `CoexistenceEventsProcessor` y `CustomerMediaPurgeProcessor` usan
    `ClaimedOutboxConsumer<MessagingDbContext, MessagingInboxMessage, MessagingOutboxRecord>` con
    `new ClaimedOutboxOptions(Consumer, [<su evento>], RetryDelays, ClaimMode.CurveLease)`; `ProcessAsync` recibe
    `ClaimedMessage<MessagingDbContext, MessagingOutboxRecord>`. Consumidor, evento, curva, logs, `ErrorAfterAttempts`, el orden
    transacción → efecto → marca → `SaveAsync` → `Commit` y la guarda de empresa en eliminación no cambian.
  - Se borran `HistorySync/ClaimedOutboxConsumer.cs` (con su `ClaimedMessage`) y la clase `MessagingInboxClaims`. El namespace
    `Coexistence` sigue: lo usan `CoexistenceEventPayload`, `CoexistenceEventsWorker`, `HistorySyncRequestProcessor`,
    `HistorySyncRequestWorker`, `MessagingApiHarness` y `CoexistenceEventParityTests`.
- **Pruebas que amarran el comportamiento antes de migrar:** modelo sin cambios pendientes; dos réplicas que aplican un evento de
  coexistencia una sola vez (host del pool, barato); y una purga que falla, queda reclamada con el lease de la curva (5 s), no vuelve
  antes y vuelve al vencer con `attempts = 2` (host propio, con el `FailingOnceBucket` que ya usa la clase). Entre las dos cubren los dos
  procesadores sobre el reclamo. Las existentes no se tocan.

**Choques con la rebanada 1/11 (Pipeline, en paralelo en `feature/pipeline-claimed-consumer`):** las dos ramas editan las mismas
listas de `InboxOutboxConsolidationTests` (y su comentario) y la misma celda «Quién lo usa» de la fila `CurveLease` del README. No es
una decisión: la rama que mergee segunda resuelve el conflicto conservando las dos salidas (ni Pipeline ni Messaging en las listas;
`CurveLease` lo usan Storage, Pipeline y Messaging).

**Alternativas descartadas:**

- **Camino corto: implementar las interfaces y dejar la copia** (o borrar sólo `MessagingInboxClaims` y llamar a `InboxClaims` desde
  la copia). No cumple «borrar la copia» ni el criterio 2; deja otra copia viva.
- **Pasar Messaging a `FixedLease` en esta rama.** Cambia cuándo vuelve un mensaje y la marca pasa a condicional: viola el criterio 1.
  Es la rebanada 11 (convergencia) del spec base.
- **Ajustar la base genérica para Messaging.** No hace falta (ver §1); tocarla afecta a Storage y a las rebanadas en paralelo.
- **Mover `CoexistenceEventsProcessor` o los archivos de `HistorySync/` de namespace o de carpeta.** Fuera de alcance; el
  `MultiReplicaInventory` y el harness los nombran por su nombre completo.
- **Provocar la falla con un doble de `MessagingSaveChanges`, de `ITenantDeletionState` u otra clase propia.** Simula una pieza
  interna; la falla de R2 en `IMessagingMediaStore` es un borde y ya tiene doble en la clase (`FailingOnceBucket`).
- **Probar dos réplicas con dos hosts.** Dos instancias del procesador sobre el mismo `IServiceScopeFactory` es lo que hace
  `HrDocumentReleaseTests.TwoReplicasPurgeOnce`, y no deriva el host, así que cabe en el pool.

## 3. Código a imitar

| Pieza | Imitar |
|---|---|
| Procesador sobre el consumidor genérico en `CurveLease` (alias `using` de los tipos cerrados, opciones, `MarkProcessedAsync` + `SaveChanges`) | `src/Modules/Storage/Modules.Storage.Infrastructure/HrDocuments/HrDocumentReleaseProcessor.cs` |
| Entidad de inbox y proyección del outbox que implementan los contratos | `src/Modules/Storage/Modules.Storage.Infrastructure/Persistence/StorageInboxMessage.cs` y `StorageOutboxMessage.cs` |
| Prueba de modelo sin cambios pendientes | `tests/Modules/Storage/Modules.Storage.UnitTests/StorageDbContextMappingTests.cs` (`TheModelHasNoChangesPendingAMigration`) |
| Prueba de dos réplicas | `tests/Modules/Storage/Modules.Storage.IntegrationTests/HrDocumentReleaseTests.cs` (`TwoReplicasPurgeOnce`), sobre el préstamo del pool como `CoexistenceEventsTests` (`RentAsync`, `FactoryFor`) |
| Prueba de falla con el lease del primer intento | `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/CustomerMediaPurgeTests.cs` (`AFailedDeleteIsRetried`, `FailingOnceBucket`, vencimiento con `UPDATE … claimed_until = now() - interval …`) |
| Evidencia en `MultiReplicaInventory` tras migrar | la entrada de `HrDocumentReleaseWorker` en `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; el código manda; commits convencionales con `Session:` y
  `Co-Authored-By:`; comprobar la rama antes de commitear; el `Up` nunca borra datos (aquí **no hay migración**: si
  `HasPendingModelChanges` da `true`, se para y se avisa, no se genera migración); specs y cambios de arquitectura no piden aprobación,
  se registran.
- `CLAUDE.md` § Convenciones del backend: auditoría y outbox en la misma transacción (la marca del inbox sigue en el `SaveChanges` del
  efecto, y en Coexistence dentro de su transacción).
- `CLAUDE.md` § Gotchas generales: `Api.exe` bloquea el build; `dotnet build … | tail` miente el exit code; `dotnet format` no es gate;
  editar `.cs` con la herramienta de edición (las tildes de los comentarios); rutas absolutas del worktree y `Set-Location` en cada
  llamada de PowerShell; `git status --short` también en el checkout principal al terminar.
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador no corre el gate; integración filtrada por nombre; un bloque.
  Workspace `CLAUDE.md` § Presupuesto de pruebas: el RED de compilación no levanta contenedores; nunca dos corridas de integración a la
  vez (`Get-Process testhost, dotnet`); Kiri con `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `.claude/rules/messaging.md`: las colas de Mensajería, incluido el evento de coexistencia, preguntan si la empresa está en
  eliminación antes de escribir y sueltan el trabajo sin efecto (spec 2026-12-09 §2.6): la llamada a `ITenantDeletionState` de
  `CoexistenceEventsProcessor` se queda tal cual, y `TenantDeletionIntakeTests.ACoexistenceEventOfATenantBeingDeletedOpensNoHistorySync`
  entra en el filtro de verificación. La purga sólo borra bajo los prefijos del tenant (`BelongsToTenant`): no se toca.
- `.claude/rules/pruebas-y-entorno-local.md`: Messaging está en `TestHostPool` y sus hosts arrancan **sin workers**; la prueba de dos
  réplicas usa `RentAsync()` (no deriva el host); la de falla deriva el host con `WithWebHostBuilder`, así que lleva host propio
  (`StartDatabaseAsync` + `new QepApiFactory`) con la línea de comentario del motivo, como sus vecinas. Lo que no toca la base va en
  `*.UnitTests` (la prueba del modelo).
- `.claude/rules/build-y-despliegue.md`: la clasificación de `CustomerMediaPurgeWorker` y `CoexistenceEventsWorker` en
  `MultiReplicaInventory` (`Claimed`) no cambia, sólo su evidencia, en el mismo commit; tocar `tests/ArchitectureTests/` dispara el
  aviso «Requiere autorización del owner» del gate, que se registra y no frena.
- `.claude/rules/sql-entre-modulos.md`: no aplica — la base escribe `messaging.inbox_messages` con el `MessagingDbContext`, y el alta
  de `messaging.history_syncs` es del propio módulo.

## 5. Archivos

**Crear:**

| Archivo | Responsabilidad |
|---|---|
| `tests/Modules/Messaging/Modules.Messaging.UnitTests/MessagingDbContextMappingTests.cs` | `TheModelHasNoChangesPendingAMigration` con `MessagingDbContextFactory`, sin abrir base |

**Modificar:**

| Archivo | Cambio |
|---|---|
| `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingInbox.cs` | Entidad y proyección implementan `IInboxEntry` / `IOutboxEntry`; se borra `MessagingInboxClaims`; comentarios apuntan a `InboxClaims`. Ningún comentario puede conservar el literal `ON CONFLICT (consumer, message_id)` (lo busca el trinquete) |
| `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingDbContext.cs` | Sólo el comentario de `ConfigureInbox` que nombra `MessagingInboxClaims` (el modelo no cambia) |
| `src/Modules/Messaging/Modules.Messaging.Infrastructure/HistorySync/CoexistenceEventsProcessor.cs` | Consumidor genérico en `CurveLease`; mismo consumidor, evento, curva, transacción y logs |
| `src/Modules/Messaging/Modules.Messaging.Infrastructure/CustomerDeletion/CustomerMediaPurgeProcessor.cs` | Consumidor genérico en `CurveLease`; se quita el `using …Coexistence` que queda sin uso |
| `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/CoexistenceEventsTests.cs` | Prueba nueva de dos réplicas (paso 2); las existentes no cambian |
| `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/CustomerMediaPurgeTests.cs` | Prueba nueva del lease del primer intento fallido (paso 3); las existentes no cambian |
| `tests/ArchitectureTests/ArchitectureTests/InboxOutboxConsolidationTests.cs` | Sale Messaging de las dos listas; el comentario nombra lo ya migrado |
| `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` | Evidencia de `CustomerMediaPurgeWorker` y `CoexistenceEventsWorker` apunta al consumidor genérico; clasificación igual |
| `README.md` | Tabla de modos (§ del reclamo por consumidor, fila `CurveLease`): Messaging pasa de «a mano» a la base genérica |

**Borrar:**

| Archivo | Motivo |
|---|---|
| `src/Modules/Messaging/Modules.Messaging.Infrastructure/HistorySync/ClaimedOutboxConsumer.cs` | Reemplazado por la base (incluye el record `ClaimedMessage`) |

**No cambian (caracterización):** las cuatro de `CoexistenceEventsTests` (`TheEventCreatesAPendingSyncWithTheConnectionTime`,
`ProcessingTheSameEventTwiceKeepsOneRow`, `TwoDistinctMessagesForTheSameConnectionKeepOneRow`,
`AMalformedPayloadIsMarkedProcessedWithoutARow`), las cinco de `CustomerMediaPurgeTests`,
`TenantDeletionIntakeTests.ACoexistenceEventOfATenantBeingDeletedOpensNoHistorySync`, `CoexistenceEventParityTests`,
`MessagingApiHarness`, ninguna migración de Messaging, nada en `src/BuildingBlocks/`, ningún `.csproj` ni lock file.

## 6. Pasos

Un solo bloque, un commit por paso. Los pasos 1 a 3 son caracterización: se escriben **antes** de migrar y deben pasar contra el código
de hoy (su salida literal es el «antes» del criterio 1). El RED de la rebanada es el del paso 4.

**Paso 1 — Modelo sin cambios pendientes (criterio 1).**
- Prueba: `MessagingDbContextMappingTests.TheModelHasNoChangesPendingAMigration` — con
  `new MessagingDbContextFactory().CreateDbContext([])`, `Assert.False(context.Database.HasPendingModelChanges())`.
- Corre en verde contra el código de hoy. **Si da rojo**, el modelo ya divergía del snapshot antes de esta rama: se para, no se genera
  migración, y se avisa al owner con la diferencia.

**Paso 2 — Dos réplicas aplican un evento de coexistencia una vez (criterio 1).**
- Prueba: `CoexistenceEventsTests.TwoReplicasApplyAnEventOnce` (pool, `RentAsync()` + `FactoryFor`): un evento con tenant y conexión
  nuevos; dos `new CoexistenceEventsProcessor(scopes, NullLogger<CoexistenceEventsProcessor>.Instance)` sobre el
  `IServiceScopeFactory` del host, `Task.WhenAll` de sus `ProcessBatchAsync`. Afirma: una sola fila de `messaging.history_syncs` para la
  conexión, y la fila del inbox del consumidor `messaging.coexistence-events` terminada con `attempts = 1` (un solo reclamo ganó).
- Corre en verde contra el código de hoy.

**Paso 3 — Una purga fallida queda reclamada con el lease de la curva y vuelve al vencer (criterio 1).**
- Prueba: `CustomerMediaPurgeTests.AFailedDeleteStaysClaimedForTheFirstLeaseAndIsRetriedWhenItExpires` (host propio, con la línea de
  comentario de sus vecinas; `FailingOnceBucket`). Se toma un instante antes de la primera pasada. Primera pasada: devuelve 0, la clave
  sigue en el bucket, la fila del inbox con `processed_at` nulo, `attempts = 1` y `claimed_until` no más de 5 s después del instante
  tomado (literal `TimeSpan.FromSeconds(5)` más un margen de reloj, no la curva del código). Una segunda pasada inmediata devuelve 0 y
  sigue `attempts = 1`. Se vence el reclamo con `UPDATE messaging.inbox_messages SET claimed_until = now() - interval '1 second' …`; la
  siguiente pasada devuelve 1, el bucket queda vacío y la fila terminada con `attempts = 2`.
- Corre en verde contra el código de hoy.

**Paso 4 — Trinquete de arquitectura (criterio 2). RED.**
- Prueba: `InboxOutboxConsolidationTests`, sacando `"Modules.Messaging.Infrastructure/ClaimedOutboxConsumer"` de
  `ModulesKeepingTheirConsumer` y `"src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingInbox.cs"` de
  `FilesKeepingTheirInboxClaim`. `OnlyModulesNotYetMigratedKeepTheirOwnClaimedOutboxConsumer` y
  `OnlyFilesNotYetMigratedKeepTheirOwnInboxClaim` fallan porque Messaging todavía tiene su copia. Evidencia: salida de `dotnet test` de
  ArchitectureTests filtrada por la clase.

**Paso 5 — Migrar Messaging (criterios 1, 2 y 3). GREEN.**
- `MessagingInboxMessage : IInboxEntry`, `MessagingOutboxRecord : IOutboxEntry`.
- `CoexistenceEventsProcessor` y `CustomerMediaPurgeProcessor` sobre
  `ClaimedOutboxConsumer<MessagingDbContext, MessagingInboxMessage, MessagingOutboxRecord>` en `ClaimMode.CurveLease`, con su
  `RetryDelays` y su evento; `ProcessAsync` con `ClaimedMessage<MessagingDbContext, MessagingOutboxRecord>`.
- Borrar `HistorySync/ClaimedOutboxConsumer.cs` y `MessagingInboxClaims`; quitar el `using` sin uso de `CustomerMediaPurgeProcessor`;
  ajustar comentarios (`MessagingInbox.cs`, `MessagingDbContext.cs`, el resumen de los dos procesadores si nombran la copia).
- En el mismo commit, la evidencia de `CustomerMediaPurgeWorker` y `CoexistenceEventsWorker` en `MultiReplicaInventory.cs`, con el
  formato de la de `HrDocumentReleaseWorker`: archivo y línea del consumidor en cada procesador, «ClaimedOutboxConsumer genérico de
  BuildingBlocks, modo CurveLease (InboxClaims.cs:64, ON CONFLICT (consumer, message_id), spec 2026-12-12)»; la de Coexistence conserva
  «el alta además con ON CONFLICT (connection_id) DO NOTHING» con su línea nueva.
- Verde: `InboxOutboxConsolidationTests` y `MultiReplicaInventoryTests` (filtradas), `MessagingDbContextMappingTests`, y la integración
  de Messaging filtrada a
  `FullyQualifiedName~CoexistenceEventsTests|FullyQualifiedName~CustomerMediaPurgeTests|FullyQualifiedName~ACoexistenceEventOfATenantBeingDeletedOpensNoHistorySync`
  (las de siempre más las dos nuevas, **sin tocarlas**) — criterio 3.

**Paso 6 — Cierre.**
- `dotnet build` de la solución sin pipe (exit 0; cualquier `CS****` es real; `CoexistenceEventParityTests` de `Bootstrapper.UnitTests`
  tiene que seguir compilando).
- `ArchitectureTests` completo (incluido `MessagingLayerTests`) y `Modules.Messaging.UnitTests` completo.
- `git diff develop --stat -- '**/Migrations/**' '**/*.csproj' '**/packages.lock.json'` vacío (criterio 1).
- README (tabla de modos), en un commit `docs:`.
- `git status --short` en el worktree y en el checkout principal.

## 7. Atajos prohibidos

Además de los de `qcode-dev-ai/docs/atajos.md`:

- Dejar `ClaimedOutboxConsumer.cs` o `MessagingInboxClaims` «por si acaso», o marcarlos `[Obsolete]`.
- Cambiar la curva (5 s, 30 s, 5 min), los consumidores, los eventos, `BatchSize`, `ErrorAfterAttempts` o el modo (`FixedLease`).
- Quitar la transacción explícita de `CoexistenceEventsProcessor` o mover la marca fuera de ella, o tocar la guarda de
  `ITenantDeletionState` o `BelongsToTenant`.
- Tocar `BuildingBlocks.Infrastructure.Messaging` o migrar otro módulo, aunque sea «trivial».
- Generar una migración (ni vacía) o renombrar entidades, propiedades o columnas de Messaging.
- Modificar las pruebas existentes de `CoexistenceEventsTests`, `CustomerMediaPurgeTests` o `TenantDeletionIntakeTests` para que pasen
  tras migrar.
- Provocar la falla con un doble de una clase propia que no sea el borde de R2 (`IMessagingMediaStore`).
- Montar la prueba de falla sobre un host del pool derivándolo con `WithWebHostBuilder`.
- Valores esperados de lease calculados con `RetryDelays` o `LeaseFor`: literales.
- Silenciar el `using` sin uso con un `#pragma` en vez de quitarlo.
- Editar `.cs` con `Set-Content`/`Out-File`.

## 8. Lo que queda al criterio del implementador

- Si el consumidor de `CoexistenceEventsProcessor` queda como la propiedad `internal Claims` de hoy o como campo privado (como Storage y
  la purga): ninguna prueba la usa.
- Usar alias `using` para los tipos genéricos cerrados, como Storage, y si se declaran en cada procesador o una sola vez.
- Conservar o quitar el `DbSet` `InboxMessages` de `MessagingDbContext` si queda sin uso (quitarlo no cambia el modelo porque
  `ConfigureInbox` mapea la entidad; si se quita, el paso 1 lo confirma). `OutboxMessages` se queda: lo usan los publicadores.
- Dónde viven los ayudantes de las pruebas nuevas (en la clase de prueba o en `MessagingApiHarness`) y el margen de reloj exacto del
  paso 3.
- El texto de los comentarios, de la evidencia y de la línea del README (en español, tuteando).
