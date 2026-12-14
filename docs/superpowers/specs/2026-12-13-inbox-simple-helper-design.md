# Inbox/outbox genérico 10/11: helper común para el «inbox simple» — diseño

Tarjeta Trello: <https://trello.com/c/n8xENJBP> «[backend] Inbox/outbox genérico 10/11: helper común para el «inbox simple»
(fila ya terminada)». Rama `feature/inbox-simple-helper`, desde `develop` `586ba7a5c`. Esfuerzo M.
Origen: seguimiento de CmzpFA0e (merge `9fd07b518`). Spec base:
`docs/superpowers/specs/2026-12-12-generic-inbox-outbox-design.md` §2 («Piloto: Storage» y «Rebanadas siguientes», 10).

## 1. Qué y por qué

**Pedido (de la tarjeta):** varios consumidores no reclaman: insertan la fila del inbox ya terminada en la misma transacción
del efecto («ya procesado / marcar»), y cada uno repite su sentencia. Arreglo: (1) inventariar todos los consumidores de inbox
simple del repo (el código manda sobre la lista); (2) agregar a `InboxClaims`, o a una pieza hermana en
`BuildingBlocks.Infrastructure.Messaging`, un helper «¿ya procesado?» + «marcar procesado» sobre la tabla del inbox resuelta del
modelo de EF, como hace `InboxClaims`; (3) migrar los consumidores por módulo.

**Criterios de aceptación (copiados de la tarjeta, «Hecho cuando»):**

- **CA-1** Sin cambio de comportamiento ni de esquema (sin migración).
- **CA-2** Se actualizan `InboxOutboxConsolidationTests` (trinquete de copias) y `MultiReplicaInventory` si aplica.
- **CA-3** Integración filtrada de cada módulo tocado en verde.

El aviso del gate por `tests/ArchitectureTests/` se registra, no frena. Decisiones pendientes del owner: ninguna.

**Lo que dice el código hoy (gana sobre la tarjeta).** Inventario hecho sobre las 13 entidades de inbox con clave
`(Consumer, MessageId)` (`HasKey(value => new { value.Consumer, value.MessageId })` en `src/Modules/**/Persistence/*DbContext.cs`)
y sobre todo `.cs` de `src/` que escribe o lee esas tablas. Un consumidor es de **inbox simple** si no reclama: decide «ya
procesado» por la sola existencia de la fila y, al terminar, **agrega la fila ya terminada** al `DbContext` para que la guarde el
mismo `SaveChanges` del efecto. Son **7 consumidores en 3 módulos**:

| # | Módulo | Archivo | «¿Ya procesado?» | «Marcar» |
|---|---|---|---|---|
| 1 | Storage | `ChatbotMedia/ChatbotMediaReleaseProcessor.cs` | anti-join en el lote (`!dbContext.Inbox.Any(...)`) | `Inbox.Add(new StorageInboxMessage { … ProcessedAt })` + `SaveChangesAsync` |
| 2 | Storage | `PaymentProofs/PaymentProofDetachProcessor.cs` | anti-join | igual |
| 3 | Storage | `PaymentProofs/PaymentProofMoveProcessor.cs` | anti-join | igual |
| 4 | Storage | `ProductImages/ProductImageReleaseProcessor.cs` | anti-join | igual |
| 5 | Storage | `TemplateImages/TemplateHeaderImageReleaseProcessor.cs` | anti-join | igual |
| 6 | Audit | `Messaging/AuditProjectionWorker.cs` | anti-join | `Inbox.Add(new AuditInboxMessage { … })`, guardado con la entrada de `audit.entries` |
| 7 | Tenancy | `Messaging/IntegrationEventDispatcher.cs` | `Set<InboxMessage>().AnyAsync(...)` por handler | `Set<InboxMessage>().Add(new InboxMessage { … })`; guarda `OutboxProcessor` en su transacción |

**No son inbox simple** (reclaman; ya migrados o en otra tarjeta): `HrDocumentReleaseProcessor` (Storage, base genérica), Pipeline,
Messaging, Shopify, Wholesale, Purchases (base genérica); Identity (4/11, `feature/identity-claimed-consumer`), Quotations (7/11,
`feature/quotations-claimed-consumer`), Wms (8/11, `feature/wms-inbox-claims`), Notifications `OutboxDeliveryWorker` /
`InAppOutboxConsumer` y Buyers `BuyerSignupRequestedWorker` (9/11, `feature/inbox-claims-notifications-buyers`). Tampoco
`messaging.automation_inbox` (`AutomationInbox.cs`): es la cola del motor de chatbots, no una guarda de idempotencia.

**Diferencia de forma que el diseño tiene que respetar:** las entidades de Audit (`AuditInboxMessage`) y Tenancy (`InboxMessage`)
sólo tienen `Consumer`, `MessageId` y `ProcessedAt` **no anulable**; no tienen `claimed_until` ni `attempts`. No pueden implementar
`IInboxEntry` sin cambiar el modelo (CA-1 lo prohíbe). Storage sí tiene las cinco columnas (`StorageInboxMessage : IInboxEntry`).

**Corte:** los 7 caben en esta tarjeta (3 bloques chicos). No queda nada para otra tarjeta.

- **Prototipo:** no aplica (refactor interno, sin pantalla).
- **Necesidad:** no aplica (origen: seguimiento técnico de CmzpFA0e).
- **Evidencia:** ninguna (sin contrato HTTP ni cambio observable).

## 2. Diseño

**Capa y módulo:** `BuildingBlocks.Infrastructure`, carpeta y namespace `BuildingBlocks.Infrastructure.Messaging` (los de
`InboxClaims`). **Patrón:** outbox/inbox transaccional del repo (README § «Outbox e Inbox (ADR 0009)»), la guarda de idempotencia
por consumidor. El glosario (`docs/glosario.md`) no define términos de mensajería; se usan los del README y del spec base («inbox
simple», «marca de terminado», «anti-join», «reclamo»).

**Piezas nuevas (todas `public`):**

1. **`ISimpleInboxEntry<TSelf>`** (`where TSelf : class, ISimpleInboxEntry<TSelf>`) — la entidad de inbox vista por el inbox simple:
   `string Consumer { get; }`, `Guid MessageId { get; }` y `static abstract TSelf Processed(string consumer, Guid messageId,
   DateTimeOffset processedAt)`, la fábrica de la fila ya terminada. Cada entidad la implementa con una línea que arma la fila
   **igual que hoy** (Storage sin tocar `Attempts` ni `ClaimedUntil`, así `attempts` toma el default 1 de la columna y
   `claimed_until` queda `NULL`). No toca el modelo de EF: no agrega propiedades mapeadas.
2. **`SimpleInbox`** (estática, hermana de `InboxClaims`) — la única copia de las dos mitades:
   - `IQueryable<TRecord> ExcludeProcessed<TInbox, TRecord>(IQueryable<TRecord> records, DbContext dbContext, string consumer)`
     (`where TInbox : class, ISimpleInboxEntry<TInbox> where TRecord : class, IOutboxEntry`) — el anti-join del lote:
     `records.Where(record => !dbContext.Set<TInbox>().Any(entry => entry.Consumer == consumer && entry.MessageId == record.Id))`.
     Compone sobre la consulta de quien llama (su filtro de evento, su orden, su `Take`, su `AsNoTracking`) sin cambiarla.
   - `Task<bool> IsProcessedAsync<TInbox>(DbContext dbContext, string consumer, Guid messageId, CancellationToken)` — «hay fila de
     ese consumidor para ese mensaje», como el `AnyAsync` de Tenancy.
   - `void MarkProcessed<TInbox>(DbContext dbContext, string consumer, Guid messageId, DateTimeOffset processedAt)` —
     `dbContext.Set<TInbox>().Add(TInbox.Processed(...))`, **sin guardar**: quien llama la guarda con el `SaveChanges` de su efecto,
     así la marca y el efecto quedan en la misma transacción (y la réplica que pierde choca con la PK y descarta, como hoy).
   - La tabla sale del modelo: todo pasa por `dbContext.Set<TInbox>()`, nunca por un literal ni SQL crudo. Antes de la primera
     operación se valida que `TInbox` esté mapeada y que su PK sea `(Consumer, MessageId)` (de esa PK depende la idempotencia); si
     no, `InvalidOperationException` que nombra la entidad. La validación de la clave se **extrae** de `InboxTable.Resolve` a un
     método interno compartido de `InboxTable` (mismo mensaje), no se copia.
   - «Procesado» es **la existencia de la fila del consumidor**, sin mirar `processed_at`: es lo que hacen hoy los 7. En inbox simple
     toda fila nace terminada; en `storage.inbox_messages`, que comparte tabla con el consumidor reclamado
     `storage.hr-document-release`, el consumidor distinto separa las filas. El XML doc lo dice.
3. **Entidades y proyecciones de los módulos** (sin cambiar el modelo):
   - `StorageInboxMessage : IInboxEntry, ISimpleInboxEntry<StorageInboxMessage>`.
   - `AuditInboxMessage : ISimpleInboxEntry<AuditInboxMessage>`; `OutboxRecord` (Audit) `: IOutboxEntry` (ya tiene `Id`, `EventName`,
     `PayloadJson`, `OccurredAt`). `Modules.Audit.Infrastructure` gana la `ProjectReference` a `BuildingBlocks.Infrastructure`, como
     la ganó Storage en el piloto (commit `bcb194ad5`), con sus lock files.
   - `InboxMessage` (Tenancy) `: ISimpleInboxEntry<InboxMessage>`. Tenancy ya referencia `BuildingBlocks.Infrastructure`.

**Migración de los consumidores (comportamiento igual):** cada procesador cambia su `Where(!dbContext.Inbox.Any(...))` por
`SimpleInbox.ExcludeProcessed<…>` y su `Inbox.Add(new … { … })` por `SimpleInbox.MarkProcessed<…>`; conserva su `SaveChangesAsync`, su
orden (efecto → marca → guardado), su `try/catch`, su `ChangeTracker.Clear()`, su `BatchSize` y su consumidor. Tenancy cambia el
`AnyAsync` y el `Add` del dispatcher; `OutboxProcessor` no cambia.

**Alternativas descartadas:**

- **Camino corto: ampliar `IInboxEntry` / `InboxClaims` y que Audit y Tenancy lo implementen.** Exige `claimed_until`, `attempts` y
  `ProcessedAt` anulable en `audit.inbox_messages` y `platform.inbox_messages`: migración, rompe CA-1.
- **Marcar con SQL crudo (`INSERT … ON CONFLICT DO NOTHING`, como `InboxClaims`).** Se ejecuta en el acto, fuera del `SaveChanges`
  del efecto: la marca podría quedar sin efecto (o al revés) y la réplica que pierde ya no chocaría con la PK. Cambia el
  comportamiento (CA-1).
- **`new()` + propiedades `init` en la interfaz en vez de la fábrica estática.** `ProcessedAt` es `DateTimeOffset?` en Storage y
  `DateTimeOffset` en Audit y Tenancy: una sola propiedad de interfaz obliga a cambiar el tipo CLR, y con él el modelo.
- **La fábrica como delegado que pasa quien llama (`Func<TInbox>`).** Cada consumidor seguiría armando su fila: la copia queda.
- **Entidad de inbox simple compartida en BuildingBlocks.** Cambia el tipo de entidad del snapshot de tres módulos y empuja a una
  migración; el spec base ya lo descartó por lo mismo.
- **Meter los consumidores simples en `ClaimedOutboxConsumer` (que reclamen).** Cambia cuándo vuelve un mensaje y agrega
  escrituras: es comportamiento nuevo, no un helper. Si se quiere, es otra tarjeta.
- **Dejar Audit fuera para no tocar sus referencias ni los lock files.** Deja una copia viva y el trinquete no podría quedar vacío.

**Conflictos previstos con ramas sin mergear** (leídas con `git diff --name-only develop...<rama>`):

- `tests/ArchitectureTests/ArchitectureTests/InboxOutboxConsolidationTests.cs`: lo tocan `quotations-claimed-consumer` y
  `wms-inbox-claims` (y tocarán `identity-claimed-consumer` e `inbox-claims-notifications-buyers`) en las dos listas existentes y su
  comentario. Esta rama **no toca esas listas**: agrega una prueba y una lista nuevas al final de la clase. Al resolver, se conservan
  las dos partes.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs`: las otras ramas tocan otras entradas; esta sólo las de
  Storage (4) y Audit (1). Conflicto sólo por vecindad de líneas.
- `README.md` § «Outbox e Inbox (ADR 0009)»: quotations y wms editan la fila «Quién lo usa» de la tabla; esta rama agrega un párrafo
  **después** del párrafo que cierra con «Storage (`HrDocumentReleaseProcessor`) es el piloto.». Conflicto posible por vecindad.
- `packages.lock.json`: la referencia nueva de Audit cambia una línea en los lock de sus dependientes; `inbox-claims-notifications-buyers`
  hará lo mismo para Notifications y Buyers en los mismos archivos. Se resuelve regenerando con `dotnet restore --force-evaluate`, no
  a mano.
- `src/BuildingBlocks/`: ninguna de las cuatro ramas lo modifica (la 9/11 lo dice explícitamente en su spec). Sin conflicto.

## 3. Código a imitar

| Pieza nueva | Imitar |
|---|---|
| `SimpleInbox` (estática, sobre el `DbContext` del módulo, tabla del modelo) | `src/BuildingBlocks/BuildingBlocks.Infrastructure/Messaging/InboxClaims.cs` |
| Anti-join genérico sobre `Set<TInbox>()` con miembros de interfaz | `src/BuildingBlocks/BuildingBlocks.Infrastructure/Messaging/ClaimedOutboxConsumer.cs` (`ProcessBatchAsync`, el `Where(record => !dbContext.Set<TInbox>().Any(...))`) |
| Validación de la clave desde el modelo | `src/BuildingBlocks/BuildingBlocks.Infrastructure/Messaging/InboxTable.cs` |
| `ISimpleInboxEntry<TSelf>` (contrato de entidad, XML doc) | `src/BuildingBlocks/BuildingBlocks.Infrastructure/Messaging/IInboxEntry.cs` |
| Pruebas unitarias sin conexión (`UseNpgsql("Host=unused")`) | `tests/Bootstrapper/Bootstrapper.UnitTests/Messaging/InboxTableResolutionTests.cs` |
| Pruebas contra `storage.inbox_messages` real | `tests/Modules/Storage/Modules.Storage.IntegrationTests/GenericInboxClaimsTests.cs` (arnés `PaymentProofStorageHarness`) |
| Eventos en `platform.outbox_messages` desde la prueba | `AddReleasedEventAsync` de `tests/Modules/Storage/Modules.Storage.IntegrationTests/HrDocumentReleaseTests.cs` |
| Prueba de «el modelo no tiene cambios pendientes» | `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/TenancyDbContextMappingTests.cs` |
| Trinquete por texto sobre `src/` | `OnlyFilesNotYetMigratedKeepTheirOwnInboxClaim` en `tests/ArchitectureTests/ArchitectureTests/InboxOutboxConsolidationTests.cs` |
| `ProjectReference` a `BuildingBlocks.Infrastructure` + lock files | commit `bcb194ad5` (Storage en el piloto) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (el inventario de §1 sale del código); el código manda
  sobre la tarjeta; el `Up` nunca borra datos (aquí **no hay migración**; si un `HasPendingModelChanges` da `true`, se para y se
  avisa, no se genera migración); commits convencionales con `Session:` y `Co-Authored-By:`; comprobar la rama con
  `git branch --show-current` antes de commitear; specs y avisos de `ArchitectureTests` no piden aprobación, se registran.
- `CLAUDE.md` § Convenciones del backend: capas verificadas por `tests/ArchitectureTests/`; **auditoría y outbox en la misma
  transacción** (la marca del inbox simple sigue guardándose con el `SaveChanges` del efecto).
- `CLAUDE.md` § Gotchas generales: `Api.exe` bloquea el build; `dotnet build … | tail` miente el exit code; `dotnet format` no es
  gate; editar `.cs` con la herramienta de edición, nunca con `Set-Content`; el subagente usa rutas absolutas del worktree y
  `Set-Location` en cada llamada de PowerShell, y al final `git status --short` también en el checkout principal.
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador no corre el gate; integración filtrada por nombre; bloques
  con un implementador y una revisión por bloque. Workspace `CLAUDE.md` § Presupuesto de pruebas: el RED de compilación no levanta
  contenedores; nunca dos corridas de integración a la vez (`Get-Process testhost, dotnet`); Kiri con
  `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `.claude/rules/build-y-despliegue.md`: lock files regenerados con `dotnet restore --force-evaluate` y commiteados con el cambio de
  referencias; la evidencia de un worker en `MultiReplicaInventory` se mantiene al día en el mismo commit; toda prueba de
  `tests/ArchitectureTests/` modificada dispara el aviso «Requiere autorización del owner» del gate, que se registra.
- `.claude/rules/pruebas-y-entorno-local.md`: lo que no toca la base va en `*.UnitTests`; lo que toca Postgres, en integración
  con Testcontainers, filtrada por nombre mientras se itera.
- `.claude/rules/storage-r2.md`: el orden de cada procesador de Storage (borrar o mover en R2, luego marcar y guardar; con R2 caído
  no hay fila en el inbox) no cambia.
- `.claude/rules/tenancy-y-servicios.md` (`IntegrationEventDispatcher`, líneas 102-107): un evento sin handler sigue devolviendo 0
  sin lanzar; `OutboxProcessor` no cambia.
- `.claude/rules/infra-valkey-sesiones.md` (cubre `src/BuildingBlocks/**`): los workers siguen con su timbre; no hay tabla de cola
  nueva.
- `.claude/rules/sql-entre-modulos.md`: **no aplica** — cada módulo escribe su propio inbox con su propio `DbContext`, y el helper no
  usa SQL crudo.
- `.claude/rules/messaging.md`: **no aplica** — Messaging no tiene consumidores de inbox simple.

## 5. Archivos

**Crear:**

| Archivo | Responsabilidad |
|---|---|
| `src/BuildingBlocks/BuildingBlocks.Infrastructure/Messaging/ISimpleInboxEntry.cs` | Contrato de la entidad de inbox simple y su fábrica de fila ya terminada |
| `src/BuildingBlocks/BuildingBlocks.Infrastructure/Messaging/SimpleInbox.cs` | `ExcludeProcessed`, `IsProcessedAsync`, `MarkProcessed` y la validación de la entidad |
| `tests/Bootstrapper/Bootstrapper.UnitTests/Messaging/SimpleInboxTests.cs` | Marca sin guardar y rechazo de entidades mal mapeadas, sin conexión |
| `tests/Modules/Storage/Modules.Storage.IntegrationTests/SimpleInboxTests.cs` | Las tres operaciones contra `storage.inbox_messages` real |
| `tests/Modules/Audit/Modules.Audit.UnitTests/AuditDbContextMappingTests.cs` | El modelo de Audit no tiene cambios pendientes de migración (CA-1) |

**Modificar:**

| Archivo | Cambio |
|---|---|
| `src/BuildingBlocks/BuildingBlocks.Infrastructure/Messaging/InboxTable.cs` | Extraer la validación de mapeo y clave a un método interno que usan `Resolve` y `SimpleInbox` (mismos mensajes) |
| `src/Modules/Storage/Modules.Storage.Infrastructure/Persistence/StorageInboxMessage.cs` | Implementa `ISimpleInboxEntry<StorageInboxMessage>`; el comentario nombra `SimpleInbox` |
| `src/Modules/Storage/Modules.Storage.Infrastructure/ChatbotMedia/ChatbotMediaReleaseProcessor.cs` | Anti-join y marca por `SimpleInbox` |
| `src/Modules/Storage/Modules.Storage.Infrastructure/PaymentProofs/PaymentProofDetachProcessor.cs` | Igual |
| `src/Modules/Storage/Modules.Storage.Infrastructure/PaymentProofs/PaymentProofMoveProcessor.cs` | Igual |
| `src/Modules/Storage/Modules.Storage.Infrastructure/ProductImages/ProductImageReleaseProcessor.cs` | Igual |
| `src/Modules/Storage/Modules.Storage.Infrastructure/TemplateImages/TemplateHeaderImageReleaseProcessor.cs` | Igual |
| `src/Modules/Audit/Modules.Audit.Infrastructure/Modules.Audit.Infrastructure.csproj` | `ProjectReference` a `BuildingBlocks.Infrastructure` |
| `src/Modules/Audit/Modules.Audit.Infrastructure/Persistence/AuditInboxMessage.cs` | `AuditInboxMessage : ISimpleInboxEntry<AuditInboxMessage>`; `OutboxRecord : IOutboxEntry` |
| `src/Modules/Audit/Modules.Audit.Infrastructure/Messaging/AuditProjectionWorker.cs` | Anti-join y marca por `SimpleInbox` |
| `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/InboxMessage.cs` | `InboxMessage : ISimpleInboxEntry<InboxMessage>` |
| `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Messaging/IntegrationEventDispatcher.cs` | `IsProcessedAsync` y `MarkProcessed` de `SimpleInbox` |
| `tests/ArchitectureTests/ArchitectureTests/InboxOutboxConsolidationTests.cs` | Prueba y lista nuevas del inbox simple (trinquete); las dos listas existentes no se tocan |
| `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` | Evidencia (archivo:línea y mecanismo) de `PaymentProofMoveWorker`, `ProductImageReleaseWorker`, `TemplateHeaderImageReleaseWorker`, `ChatbotMediaReleaseWorker` y `AuditProjectionWorker`; clasificación `Noisy` igual |
| `README.md` § «Outbox e Inbox (ADR 0009)» | Un párrafo: el inbox simple vive en `SimpleInbox`, quién lo usa, y que no reclama |
| `packages.lock.json` que cambien por la referencia nueva de Audit | Regenerados con `dotnet restore --force-evaluate` de los proyectos afectados |

**No cambian (caracterización):** `ChatbotMediaReleaseTests`, `PaymentProofDetachTests`, `PaymentProofMoveTests`,
`ProductImageReleaseTests`, `TemplateHeaderImageReleaseTests` (Storage, integración), `PaymentProofMoveWorkerTests` y
`StorageDbContextMappingTests` (Storage, unitarias), `AuditRecordingTests` (Audit, integración), `AuditProjectionWorkerTests`,
`OutboxIdempotencyTests` (Tenancy, integración), `TenancyDbContextMappingTests`, `InboxTableResolutionTests`; ninguna migración.

## 6. Pasos

Tres bloques, un implementador por bloque, un commit por paso. **A** = pasos 0 a 2 (base), **B** = pasos 3 y 4 (Storage),
**C** = pasos 5 a 7 (Audit, Tenancy y cierre). Las integraciones corren con Testcontainers (Kiri), filtradas por nombre.

**Paso 0 — Línea base (CA-1, sin commit de código).** Sin cambiar código, correr y guardar la salida literal (es el «antes»):
- Storage integración: `--filter "FullyQualifiedName~ChatbotMediaReleaseTests|FullyQualifiedName~PaymentProofDetachTests|FullyQualifiedName~PaymentProofMoveTests|FullyQualifiedName~ProductImageReleaseTests|FullyQualifiedName~TemplateHeaderImageReleaseTests"`.
- Audit integración: `--filter "FullyQualifiedName~AuditRecordingTests.OperationalAuditEventIsProjectedExactlyOnce"`.
- Tenancy integración: `--filter "FullyQualifiedName~OutboxIdempotencyTests"`.
- `Modules.Storage.UnitTests`, `Modules.Audit.UnitTests` y `Modules.Tenancy.UnitTests` completos.
Una roja en la línea base se reporta y se para: no se migra sobre una base roja.

**Paso 1 — El modelo de Audit queda vigilado (CA-1).**
- Prueba: `AuditDbContextMappingTests.TheModelHasNoChangesPendingAMigration` — con `AuditDbContextFactory`, `HasPendingModelChanges()`
  es `false`. Es caracterización: se espera verde desde el primer intento (si sale roja, se para y se avisa: hay un cambio de modelo
  sin migración que no es de esta rama). Commit `test:`.

**Paso 2 — El helper (base).**
- RED (unitarias, `Bootstrapper.UnitTests/Messaging/SimpleInboxTests.cs`, `DbContext` de prueba con `UseNpgsql("Host=unused")` que
  mapea una entidad `ISimpleInboxEntry<…>` a `"test_schema"."inbox_messages"`):
  - `MarkingAddsTheProcessedRowWithoutSaving`: tras `MarkProcessed(context, "test.consumer", id, 2026-12-13T15:00Z)`, el
    `ChangeTracker` tiene una sola entrada `Added` con ese consumidor, ese id y ese instante (literales), y nada se guardó (sin
    conexión, guardar lanzaría).
  - `AnInboxWhoseKeyIsNotConsumerAndMessageIdIsRejected`: con PK sólo en `MessageId`, `MarkProcessed` lanza
    `InvalidOperationException` que nombra la entidad.
  - `AnInboxEntityThatIsNotMappedIsRejected`: con un contexto que no la mapea, `MarkProcessed` lanza nombrando la entidad.
  RED de compilación (los tipos no existen): evidencia, la salida del build.
- RED (integración, `Modules.Storage.IntegrationTests/SimpleInboxTests.cs`, sobre `StorageInboxMessage` y `StorageOutboxMessage`
  reales). Para que compile, `StorageInboxMessage : ISimpleInboxEntry<StorageInboxMessage>` entra en este paso (los procesadores no
  cambian todavía):
  - `AMarkCountsOnlyAfterTheCallersSaveChanges`: marcar sin guardar → desde otro `DbContext`, `IsProcessedAsync` da `false`; guardar
    → `true`.
  - `AMarkedStorageRowIsBornProcessedWithTheColumnDefaults`: la fila guardada es `(processed_at = 2026-12-13T15:00Z, claimed_until
    NULL, attempts 1)`, leída por SQL (lo guardado es lo que se prueba).
  - `IsProcessedAnswersPerConsumerAndMessage`: con la fila de `storage.a` para el mensaje M, `IsProcessedAsync("storage.a", M)` es
    `true`, `("storage.b", M)` es `false` y `("storage.a", otro)` es `false`.
  - `ExcludeProcessedLeavesOutOnlyTheConsumersOwnRows`: con tres eventos en `platform.outbox_messages` (uno marcado por el
    consumidor, uno marcado por otro consumidor, uno sin fila), la consulta compuesta devuelve exactamente los dos últimos.
  - `ExcludeProcessedKeepsTheCallersFilterOrderAndTake`: con el filtro de evento, `OrderBy(OccurredAt)` y `Take(2)` de quien llama
    sobre cuatro eventos pendientes, devuelve los dos más viejos de ese evento, en orden.
  - `ASecondMarkOfTheSameMessageCollidesWithTheKey`: dos `DbContext` marcan el mismo mensaje; el segundo `SaveChangesAsync` lanza
    `DbUpdateException` (la réplica que pierde, como hoy) y queda una sola fila.
  Corren en GREEN, filtradas: `--filter "FullyQualifiedName~Modules.Storage.IntegrationTests.SimpleInboxTests"`.
- GREEN: `ISimpleInboxEntry<TSelf>`, `SimpleInbox` y la extracción de la validación de clave en `InboxTable`. Re-correr
  `InboxTableResolutionTests` (sin tocarla) y `StorageDbContextMappingTests.TheModelHasNoChangesPendingAMigration`: verdes.
  Commits sugeridos: `test:` de las pruebas, `feat(buildingblocks):` del helper (o uno solo si el RED es de compilación y el
  implementador prefiere, §8).

**Paso 3 — Trinquete del inbox simple (CA-2).**
- RED: en `InboxOutboxConsolidationTests`, `OnlyFilesNotYetMigratedInsertTheirOwnProcessedInboxRow`: los `.cs` de `src/` fuera de
  `src/BuildingBlocks/` (sin `bin/` ni `obj/`) cuyo texto casa con la regex `\.Add\(new \w*InboxMessage\b` son exactamente los de la
  lista nueva `FilesKeepingTheirOwnSimpleInbox` = `[src/Modules/Audit/Modules.Audit.Infrastructure/Messaging/AuditProjectionWorker.cs,
  src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Messaging/IntegrationEventDispatcher.cs]` (comentario: «Ya migró Storage»; la
  lista sólo puede encoger). Falla porque los cinco de Storage todavía insertan su fila. Evidencia: `dotnet test` de
  `ArchitectureTests` filtrado por el nombre de la prueba.

**Paso 4 — Migrar Storage (CA-1, CA-3).**
- GREEN del paso 3: los cinco procesadores usan `SimpleInbox.ExcludeProcessed<StorageInboxMessage, StorageOutboxMessage>` y
  `SimpleInbox.MarkProcessed<StorageInboxMessage>`; cada uno conserva su `SaveChangesAsync`, su orden y su manejo de errores. Se borra
  cada `MarkProcessedAsync` privado sólo si queda reducido a una línea (§8).
- No regresión: la integración de Storage del paso 0, **sin tocarla**, con la misma salida; `Modules.Storage.UnitTests` completo;
  `SimpleInboxTests` de Storage filtrada; `ArchitectureTests` filtrado a `InboxOutboxConsolidationTests`.
- Mismo commit: evidencia de los cuatro workers de Storage en `MultiReplicaInventory.cs` (archivo:línea nueva y «anti-join contra el
  inbox sin reclamar (`SimpleInbox.ExcludeProcessed`); el que pierde choca con la clave del inbox»; `ChatbotMediaReleaseWorker`
  conserva su mención a `UnreferencedFileReleaser`), clasificación igual.

**Paso 5 — Trinquete vacío (CA-2).**
- RED: `FilesKeepingTheirOwnSimpleInbox` pasa a vacía y la prueba afirma `Assert.Empty` sobre lo encontrado (el comentario dice que
  ya no queda ninguna copia). Falla con Audit y Tenancy. Evidencia: `ArchitectureTests` filtrado por el nombre.

**Paso 6 — Migrar Audit y Tenancy (CA-1, CA-3).**
- GREEN del paso 5:
  - Audit: `ProjectReference` a `BuildingBlocks.Infrastructure`; `AuditInboxMessage : ISimpleInboxEntry<AuditInboxMessage>`,
    `OutboxRecord : IOutboxEntry`; `AuditProjectionWorker` usa `ExcludeProcessed` y `MarkProcessed`, con la entrada y la marca en el
    mismo `SaveChangesAsync`. `dotnet restore --force-evaluate` de `Modules.Audit.Infrastructure.csproj` y sus dependientes; se
    commitean sólo los `packages.lock.json` que cambien.
  - Tenancy: `InboxMessage : ISimpleInboxEntry<InboxMessage>`; `IntegrationEventDispatcher` usa `IsProcessedAsync` y `MarkProcessed`
    (mismo recorrido de handlers, mismo `applied`).
- No regresión: Audit y Tenancy del paso 0, **sin tocarlas**; `AuditDbContextMappingTests` y `TenancyDbContextMappingTests` verdes;
  `ArchitectureTests` filtrado a `InboxOutboxConsolidationTests` y `AuditLayerTests`.
- Mismo commit: evidencia de `AuditProjectionWorker` en `MultiReplicaInventory.cs` (clasificación `Noisy` igual). Un commit por
  módulo si el implementador lo prefiere (§8).

**Paso 7 — Cierre (CA-1, CA-2, CA-3).**
- README § «Outbox e Inbox (ADR 0009)»: el párrafo de §5, después del que cierra con «es el piloto.».
- `dotnet build` de la solución sin pipe (exit 0; cualquier `CS****` es real).
- `ArchitectureTests` completo: verde, incluidas `InboxOutboxConsolidationTests`, `MultiReplicaInventoryTests`, `AuditLayerTests`,
  `TenancyLayerTests` y `StorageLayerTests`. El aviso del gate por `tests/ArchitectureTests/` se registra en el comentario de cierre.
- `Bootstrapper.UnitTests` filtrado a `Messaging`.
- `git diff develop --stat -- '**/Migrations/**'` vacío (CA-1: sin migración).
- `git status --short` en el worktree y en el checkout principal.

## 7. Atajos prohibidos

Además de los de `qcode-dev-ai/docs/atajos.md`:

- Marcar con SQL crudo o con un `SaveChanges` propio dentro del helper: la marca va al `SaveChanges` del efecto.
- Cambiar el tipo, la nulabilidad o el mapeo de `ProcessedAt` (o agregar columnas) en Audit o Tenancy para que implementen
  `IInboxEntry`; generar una migración, aunque sea vacía. Si un `HasPendingModelChanges` da `true`, se para y se avisa.
- Cambiar qué cuenta como «procesado» (por ejemplo exigir `processed_at IS NOT NULL`): hoy es la existencia de la fila.
- Escribir el nombre de una tabla de inbox en BuildingBlocks o aceptarlo como `string`: sale del modelo (`Set<TInbox>()`).
- Copiar la validación de la clave en `SimpleInbox` en vez de extraerla de `InboxTable`.
- Reordenar el efecto, la marca y el guardado de un procesador, mover su `ChangeTracker.Clear()`, o cambiar su `BatchSize`, su
  consumidor o su `catch`.
- Hacer que un consumidor simple reclame, o pasarlo a `ClaimedOutboxConsumer`, en esta rama.
- Tocar las dos listas existentes de `InboxOutboxConsolidationTests` o migrar consumidores de las tarjetas 4/11, 7/11, 8/11 o 9/11.
- Tocar las pruebas de caracterización (§5) para que pasen.
- Probar `SimpleInbox` con el proveedor InMemory o con un doble del `DbContext` en lo que necesita la base: la integración va contra
  Postgres real, como `GenericInboxClaimsTests`.
- Instantes esperados calculados con el reloj o con el código: literales.
- Regenerar los lock files de todo el repo, editarlos a mano o no commitearlos.
- Editar `.cs` con `Set-Content`/`Out-File`.

## 8. Lo que queda al criterio del implementador

- Si `ExcludeProcessed` es método estático o de extensión (`this IQueryable<TRecord>`), mientras el nombre y el orden de los tipos
  genéricos sean los de §2.
- Si cada procesador de Storage conserva su `MarkProcessedAsync` privado (ahora `MarkProcessed` + `SaveChangesAsync`) o lo
  reemplaza en línea.
- Cómo se cachea la validación por `(DbContext type, TInbox)`; si se cachea, inmutable y sin estado por pod que haya que clasificar en
  `MultiReplicaInventory`.
- El nombre del método interno extraído de `InboxTable`.
- Si el paso 2 va en uno o dos commits, y el paso 6 en uno o dos (uno por módulo).
- Dónde viven los ayudantes de `SimpleInboxTests` de Storage (en la clase o en `PaymentProofStorageHarness`).
- Si EF no traduce el acceso a miembros de la interfaz en `ExcludeProcessed`, resolverlo dentro de la base (por ejemplo con
  `EF.Property<T>`) sin tocar entidades ni modelo, y anotarlo en el comentario de cierre.
- El texto de los XML doc, de los comentarios de las entidades y del párrafo del README (en español, tuteando).
