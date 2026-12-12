# Inbox/outbox genéricos en BuildingBlocks — primera rebanada (base + Storage)

Tarjeta Trello: `[backend] 381 «Inbox/outbox genéricos en BuildingBlocks»`. Rama `feature/generic-inbox-outbox`.
Origen: revisiones global y del núcleo, 2026-12-11.

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> - 11 copias del `INSERT … ON CONFLICT (consumer, message_id)` del inbox.
> - 8 `ClaimedOutboxConsumer`, ~984 líneas casi idénticas pero con semántica que ya difiere. ~16 entidades de outbox.
> - Arreglo propuesto: base genérica en BuildingBlocks.Infrastructure (inbox por DbContext, consumidor reclamado con lease,
>   SKIP LOCKED y backoff), migrar módulo por módulo. Primero documentar las diferencias de semántica entre las 8 copias para
>   decidir cuál se conserva.
> - Riesgo: refactor transversal; hacerlo por rebanadas (un módulo por PR) con la integración filtrada a ese módulo.

**Lo que dice el código hoy (gana sobre la tarjeta):** son **9** consumidores reclamados, no 8 (el de Mensajería en
`HistorySync/` también es copia), con ~1 083 líneas; las **11** copias del `ON CONFLICT (consumer, message_id)` sí cuadran; las
proyecciones del outbox de plataforma por `DbContext` son ~20, no ~16. Ninguna copia usa `SKIP LOCKED`: el ganador único lo da
la PK `(consumer, message_id)` con el `ON CONFLICT … DO UPDATE … WHERE` condicional (ver §2, «Alternativas descartadas»).

**Criterios de aceptación (de la tarjeta):**

1. Tabla documentada de diferencias de semántica entre las copias y la decisión de cuál se conserva (§2, en este spec).
2. Base genérica en `BuildingBlocks.Infrastructure`.
3. Migración de módulos, sin cambio de comportamiento observable ni de esquema (el `Up` de una migración nunca borra datos;
   idealmente sin migración). **En esta rebanada: un módulo piloto, Storage, y sin migración.**
4. Tests de arquitectura verdes.

**Alcance de esta rebanada:** la base genérica, la tabla de diferencias y la migración del piloto (Storage). Las demás
rebanadas quedan como tarjetas de seguimiento sugeridas (§2, «Rebanadas siguientes»); no se implementan acá.

- **Prototipo:** ninguno.
- **Necesidad:** ninguna (origen: revisiones global y del núcleo, 2026-12-11).
- **Evidencia:** ninguna (refactor interno, sin contrato HTTP).

## 2. Diseño

### Tabla de diferencias (criterio 1)

**Consumidores reclamados** (`*ClaimedOutboxConsumer`, todos `BatchSize = 20`, un scope por mensaje, `OperationCanceledException`
se relanza, una falla no corta el lote):

| # | Módulo (archivo) | Usuarios | Lease del reclamo | Tras una falla | Marcar terminado | `ScheduleRetry` público | `Attempts` en el mensaje | Lote | «Hay más» | `onFailure` |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | Identity (`Messaging/ClaimedOutboxConsumer.cs`) | `OrphanUserCleanupWorker`, `SessionRevocationWorker` | curva: reclamo n dura `leases[min(n,len)-1]` | nada: vuelve al vencer el reclamo | entidad rastreada, `ProcessedAt = now`, la guarda el `SaveChanges` de quien llama | no | no (expone `LeaseFor`) | LINQ, `OccurredAt` | `Count == 20` | `Action` síncrona |
| 2 | Pipeline (`Messaging/ClaimedOutboxConsumer.cs`) | `QuotationEventsProcessor` | curva | nada | rastreada | no | no | LINQ | `Count == 20` | `Action` |
| 3 | Messaging (`HistorySync/ClaimedOutboxConsumer.cs`, namespace `Coexistence`) | `CustomerMediaPurgeProcessor`, `CoexistenceEventsProcessor` | curva | nada | rastreada | no | no | LINQ | `Count == 20` | `Action` |
| 4 | Shopify (`ShopifyClaimedOutboxConsumer.cs`) | `CitySynonymEventsProcessor`, `QuotationOrderEventsProcessor` | curva | nada | rastreada | no | no | LINQ | `Count == 20` | `Action` |
| 5 | Storage (`Messaging/ClaimedOutboxConsumer.cs`) | `HrDocumentReleaseProcessor` | curva | nada | rastreada | no | no | LINQ | `Count == 20` | `Action` |
| 6 | Wholesale (`Messaging/ClaimedOutboxConsumer.cs`) | `InvitationNoticeProcessor` | curva | nada | rastreada | no | **sí** | LINQ | `Count == 20` | `Action` |
| 7 | Purchases (`Messaging/ClaimedOutboxConsumer.cs`) | `WholesaleOrderEventsProcessor`, `WmsInboundEventsProcessor` | **fijo 2 min** (`ClaimLease`) | `ScheduleRetry`: `claimed_until = ahora + curva[min(n,len)-1]`; si falla, queda el reclamo de 2 min | **condicional**: `UPDATE … WHERE processed_at IS NULL`, lanza si otra réplica ya terminó (exige transacción de quien llama) | **sí** («todavía no» sin excepción) | sí | LINQ | `Count == 20` | `Action` |
| 8 | Quotations (`Messaging/ClaimedOutboxConsumer.cs`) | `QuotationsWmsEventsProcessor` | fijo 2 min | igual que Purchases | condicional | sí | sí | LINQ | `Count == 20` | `Action` |
| 9 | Wms (`Messaging/ClaimedOutboxConsumer.cs`) | `WmsInventoryEventsProcessor` | fijo 2 min | `ScheduleRetry` **sólo si** `n <= len(curva)`; pasado el último intento no hay espera (quien llama detiene con `WmsInboxClaims.StopAsync`) | condicional | no | sí | **SQL crudo**: marca de arranque `startAt`, un documento (`correlation_id`) avanza sólo si no hay uno más viejo sin procesar, orden por versión del payload | `processed > 0` | `Func<…, Task>` async |

Diferencias menores: Identity no valida argumentos nulos; Shopify prefija los tipos (`ShopifyClaimedMessage`).

**Reclamos del inbox** (las 11 copias del `INSERT … ON CONFLICT (consumer, message_id) DO UPDATE … WHERE processed_at IS NULL
AND claimed_until < now RETURNING attempts`):

| Variante | Copias | Lease |
|---|---|---|
| Curva (`interval[]`, `LEAST(attempts + 1, cardinality)`) | Identity, Pipeline, Messaging, Shopify, Storage, Wholesale, Notifications (con sobrecarga de lease fijo = curva de un elemento) | `now + curva[n]` en SQL |
| Fijo en SQL + `ScheduleRetryAsync` + `TryMarkProcessedAsync` | Purchases, Quotations, Wms (Wms además `StopAsync` / `StoppedUntil`) | `now + lease` en SQL |
| Fijo calculado en C# | Buyers (`BuyersInboxClaims`) | `now.Add(lease)` |

Un lease fijo es la curva de un solo elemento (`leases[LEAST(n, 1)] = leases[1]`): Notifications ya lo hace así. Por eso
**una sola sentencia** cubre las tres variantes.

**Decisión — cuál se conserva:**

- **El reclamo:** una sola sentencia, la de curva (la de Notifications), parametrizada por la tabla del inbox. Cubre las 11 copias.
- **El consumidor: se conserva la semántica de Purchases/Quotations (`FixedLease`) como la canónica** y la que usa por defecto
  todo consumidor nuevo: separa el lease de quien procesa (2 min, más que cualquier transacción) de la espera antes del
  reintento, y su marca condicional impide que un reclamo vencido a mitad de camino cuente un mensaje dos veces. La
  semántica de curva-como-lease (`CurveLease`, filas 1 a 6) **se mantiene como modo explícito de la base** sólo para migrar sin
  cambio de comportamiento observable (criterio 3): pasar un módulo de `CurveLease` a `FixedLease` cambia cuándo vuelve un
  mensaje y obliga a quien llama a abrir transacción para la marca condicional, así que es una tarjeta aparte por módulo, con
  su cambio registrado.
- **Wms queda fuera del consumidor genérico:** su lote (orden por documento y versión, marca de arranque, parada tras el último
  intento) es regla del inventario, no del mecanismo. Su rebanada migra sólo las sentencias del inbox a la base y conserva
  su consumidor.

### Capa, módulo y patrón

- **Capa:** `BuildingBlocks.Infrastructure` (ya referencia `Microsoft.EntityFrameworkCore.Relational` y ya tiene SQL de
  Postgres compartido: `ReferenceLock`). Carpeta y namespace nuevos `BuildingBlocks.Infrastructure.Messaging`. Ni
  `BuildingBlocks.*` ni el piloto ganan dependencias nuevas de paquetes; Storage gana la referencia de proyecto a
  `BuildingBlocks.Infrastructure`, que ya tienen Identity, Messaging, Purchases, Quotations, Wholesale y otros.
- **Patrón:** outbox/inbox transaccional del repo (README § «Outbox e Inbox (ADR 0009)»), con el reclamo por consumidor que hoy
  copia cada módulo. La base es **genérica sobre el `DbContext` del módulo**: cada módulo conserva sus entidades, su tabla
  `<esquema>.inbox_messages` y su proyección de `platform.outbox_messages`; sólo implementan dos interfaces. Nada cambia en el
  modelo de EF ni en el esquema.

**Piezas nuevas (todas `public`, en `BuildingBlocks.Infrastructure.Messaging`):**

1. `IInboxEntry` — `string Consumer { get; }`, `Guid MessageId { get; }`, `DateTimeOffset? ProcessedAt { get; set; }`,
   `DateTimeOffset? ClaimedUntil { get; }`, `int Attempts { get; }`. Lo implementa la entidad de inbox de cada módulo.
2. `IOutboxEntry` — `Guid Id { get; }`, `string EventName { get; }`, `string PayloadJson { get; }`,
   `DateTimeOffset OccurredAt { get; }`. Lo implementa la proyección del outbox de cada módulo.
3. `InboxClaims` (estática) — la única copia de las sentencias del inbox, para la tabla a la que el modelo de EF del `DbContext`
   mapea `TInbox`:
   - `Task<int?> TryClaimAsync<TInbox>(DbContext, string consumer, Guid messageId, DateTimeOffset now, IReadOnlyList<TimeSpan> leases, CancellationToken)`
     — la sentencia de curva de `Notifications/.../InboxClaims.cs`; devuelve los intentos contando éste o `null`.
   - `Task<int> ScheduleRetryAsync<TInbox>(DbContext, string consumer, Guid messageId, DateTimeOffset now, TimeSpan delay, CancellationToken)`.
   - `Task<bool> TryMarkProcessedAsync<TInbox>(DbContext, string consumer, Guid messageId, DateTimeOffset now, CancellationToken)`.
   - `TimeSpan LeaseFor(IReadOnlyList<TimeSpan> curve, int attempt)` — `curve[min(attempt, len) - 1]`; `attempt < 1` o curva
     vacía lanzan `ArgumentOutOfRangeException` / `ArgumentException`.
   - La tabla sale del modelo (`IEntityType.GetSchema()` / `GetTableName()`, delimitada con `ISqlGenerationHelper`), nunca de
     un literal. Antes de la primera sentencia se valida que `TInbox` esté mapeada, que su PK sea `(Consumer, MessageId)` y que
     las columnas sean `consumer`, `message_id`, `processed_at`, `claimed_until`, `attempts`; si no, `InvalidOperationException`
     que nombra la entidad y la columna. Los valores van siempre como parámetros.
4. `ClaimMode` (enum) — `CurveLease` (filas 1 a 6 de la tabla) y `FixedLease` (filas 7 y 8).
5. `ClaimedOutboxOptions` (record) — `Consumer`, `EventNames`, `RetryCurve`, `Mode`, `ClaimLease` (por defecto
   `DefaultClaimLease = 2 min`, sólo cuenta en `FixedLease`). Valida en su construcción: consumidor no vacío, al menos un
   evento, curva no vacía y sin valores `<= 0`.
6. `ClaimedOutboxConsumer<TContext, TInbox, TRecord>` (`where TContext : DbContext where TInbox : class, IInboxEntry where TRecord : class, IOutboxEntry`),
   construido con `(IServiceScopeFactory, ClaimedOutboxOptions)`:
   - `const int BatchSize = 20`; `IReadOnlyList<TimeSpan> Leases` (la curva); `TimeSpan LeaseFor(int attempt)`.
   - `Task<bool> ProcessBatchAsync(Func<ClaimedMessage<TContext, TRecord>, CancellationToken, Task> process, Action<Exception, TRecord, int?> onFailure, CancellationToken)`
     — el lote LINQ común (eventos de `EventNames`, sin fila terminada ni reclamo vigente, por `OccurredAt`, `Take(20)`) sobre
     `Set<TRecord>()` y `Set<TInbox>()`; reclamo con `InboxClaims.TryClaimAsync` (en `CurveLease` con la curva; en `FixedLease`
     con `[ClaimLease]`); en `FixedLease`, tras una falla con intento contado, `ScheduleRetryAsync` con `LeaseFor(n)` y, si eso
     falla, se queda el reclamo largo (mismo `catch` documentado de Purchases). Devuelve `pending.Count == BatchSize`.
   - `Task MarkProcessedAsync(ClaimedMessage<…>, CancellationToken)` — en `CurveLease`, la entidad rastreada con
     `ProcessedAt = message.Now` (la guarda quien llama); en `FixedLease`, `InboxClaims.TryMarkProcessedAsync` y
     `InvalidOperationException` si devuelve `false`.
   - `Task ScheduleRetryAsync(ClaimedMessage<…>, CancellationToken)` — sólo `FixedLease`; en `CurveLease` lanza
     `InvalidOperationException` (no tiene significado ahí).
7. `ClaimedMessage<TContext, TRecord>` (record) — `IServiceProvider Services`, `TContext DbContext`, `TRecord Record`,
   `DateTimeOffset Now`, `int Attempts` (siempre; lo tienen 4 de las 9 copias y no cuesta nada).

**Piloto: Storage**, porque:

- tiene **un solo usuario** del consumidor (`HrDocumentReleaseProcessor`) y la variante más común (`CurveLease`, 6 de 9);
- su comportamiento observable ya está amarrado por pruebas de integración que no cambian: `HrDocumentReleaseTests` (purga,
  conservado si Hr lo usa, reintento con el reclamo de 5 s y `attempts = 2`, marca confirmada antes de R2, dos réplicas purgan
  una vez);
- el criterio «sin cambio de esquema» ya lo vigila `StorageDbContextMappingTests.TheModelHasNoChangesPendingAMigration`;
- Pipeline era el otro candidato (un usuario, `CurveLease`) y queda como siguiente rebanada: está en `TestHostPool` (hosts
  sin workers) y no tiene una prueba de dos réplicas sobre su consumidor; Storage da más red de seguridad para estrenar la base.

Los consumidores de Storage **sin reclamo** (`ChatbotMediaReleaseProcessor`, `PaymentProofDetachProcessor`,
`PaymentProofMoveProcessor`, `ProductImageReleaseProcessor`, `TemplateHeaderImageReleaseProcessor`, que insertan la fila del
inbox ya terminada) no se tocan: son el «inbox simple», otra rebanada.

### Alternativas descartadas

- **Camino corto: mover una copia a BuildingBlocks y dejar las demás.** No cumple el criterio 2 (otra copia más) y deja la
  semántica divergente sin decidir. Descartado.
- **Una sola semántica ya en el piloto (pasar Storage a `FixedLease`).** Rompe el criterio 3: el mensaje vuelve en otro
  momento, la prueba `AnR2FailureIsRetriedWithItsClaim` cambia, y la marca condicional exige transacción de quien llama.
  Va en una tarjeta de convergencia aparte.
- **Entidad de inbox compartida (`InboxMessage` en BuildingBlocks) mapeada por cada `DbContext`.** Cambia el nombre del tipo de
  entidad en el snapshot de cada módulo y empuja a una migración (aunque vacía de DDL); el criterio pide «idealmente sin
  migración». Descartado: las interfaces dan lo mismo sin tocar el modelo.
- **Clase base abstracta por módulo (`StorageClaimedOutboxConsumer : ClaimedOutboxConsumerBase`).** Vuelve a dejar un archivo
  por módulo sin lógica propia. El genérico cerrado basta.
- **`SKIP LOCKED` (propuesto en la tarjeta).** Ninguna copia lo usa ni lo necesita: el reclamo es un upsert condicional sobre la
  PK, que ya da un ganador sin sostener candados de fila ni transacción larga. Añadirlo cambiaría la consulta del lote y el
  comportamiento con dos réplicas. Descartado; queda registrado como desviación de la propuesta de la tarjeta.
- **Tabla del inbox por parámetro (`string table`) o literal por módulo.** Un literal es un valor fijo que el repo ya tiene en
  el modelo de EF, y un `string` libre abre la puerta a SQL armado a mano. Se resuelve del modelo.
- **Meter a Wms en el consumidor genérico con puntos de extensión** (lote propio, parada, `onFailure` async). Diseñar ganchos
  para un solo usuario en esta rebanada es especulativo; lo decide la tarjeta de Wms.

### Rebanadas siguientes (tarjetas `[backend]` sugeridas, no se implementan aquí)

Cada una: un módulo por rama, integración filtrada a ese módulo, se saca su entrada de la lista de
`InboxOutboxConsolidationTests` y se actualiza su evidencia en `MultiReplicaInventory`.

1. **Pipeline** — `CurveLease`, `QuotationEventsProcessor`.
2. **Messaging** — `CurveLease`, `CustomerMediaPurgeProcessor` y `CoexistenceEventsProcessor`.
3. **Shopify** — `CurveLease`, dos procesadores; corregir README (línea «`ShopifyClaimedOutboxConsumer` y `ShopifyInbox` son copia literal de las de Pipeline»).
4. **Identity** — `CurveLease`, dos workers; `SessionRevocationTests` y `OrphanUserCleanupTests` citan `ClaimedOutboxConsumer.LeaseFor`.
5. **Wholesale** — `CurveLease` con `Attempts`.
6. **Purchases** — `FixedLease`, con `ScheduleRetryAsync(message)` (`RetryLater` del mayorista).
7. **Quotations** — `FixedLease`.
8. **Wms** — sólo `InboxClaims` (reclamo, `ScheduleRetry`, marca condicional); `StopAsync`/`StoppedUntil` se queda en Wms o
   pasa a la base, lo decide esa tarjeta; el consumidor con su lote por documento se conserva.
9. **Notifications y Buyers** — sólo el reclamo (`InboxClaims` y `BuyersInboxClaims`); Buyers calcula `now.Add(lease)` en C#,
   equivalente a `now + interval` para leases en segundos o minutos: comprobarlo en su rebanada.
10. **Inbox simple** — los consumidores que insertan la fila ya terminada (Storage ×5, Audit y otros): helper común de «ya
    procesado / marcar».
11. **Convergencia `CurveLease` → `FixedLease`** — por módulo, con el cambio de comportamiento registrado (cuándo vuelve un
    mensaje; transacción de quien llama). Cuando no quede ninguno, se quita `CurveLease`.

## 3. Código a imitar

| Pieza nueva | Imitar |
|---|---|
| `InboxClaims.TryClaimAsync` | `src/Modules/Notifications/Modules.Notifications.Infrastructure/Persistence/InboxClaims.cs` (sentencia de curva, `ToListAsync` sin `FirstOrDefaultAsync` sobre `INSERT … RETURNING`) |
| `InboxClaims.ScheduleRetryAsync` / `TryMarkProcessedAsync` | `src/Modules/Purchases/Modules.Purchases.Infrastructure/Persistence/PurchasesInbox.cs` (`PurchasesInboxClaims`) |
| SQL de Postgres compartido en BuildingBlocks sobre el `DbContext` del módulo | `src/BuildingBlocks/BuildingBlocks.Infrastructure/ReferenceLock.cs` |
| `ClaimedOutboxConsumer<…>` modo `CurveLease` | `src/Modules/Storage/Modules.Storage.Infrastructure/Messaging/ClaimedOutboxConsumer.cs` |
| `ClaimedOutboxConsumer<…>` modo `FixedLease` | `src/Modules/Purchases/Modules.Purchases.Infrastructure/Messaging/ClaimedOutboxConsumer.cs` |
| `LeaseFor` | `src/Modules/Identity/Modules.Identity.Infrastructure/Messaging/ClaimedOutboxConsumer.cs` (`LeaseFor`) |
| Pruebas de la sentencia contra Postgres | `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/InboxClaimsTests.cs` |
| Pruebas del consumidor (arnés, outbox, inbox) | `tests/Modules/Storage/Modules.Storage.IntegrationTests/HrDocumentReleaseTests.cs` y su `PaymentProofStorageHarness` |
| Pruebas unitarias de BuildingBlocks.Infrastructure | `tests/Bootstrapper/Bootstrapper.UnitTests/Imaging/ImageSharpImageOptimizerTests.cs` (BuildingBlocks.Infrastructure no tiene proyecto de pruebas propio) |
| Prueba de arquitectura que barre ensamblados `Modules.*` | `tests/ArchitectureTests/ArchitectureTests/ImageSharpReferenceTests.cs` |
| Leer un archivo del repo desde ArchitectureTests | `MultiReplicaInventoryTests.RepositoryFile` (`tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventoryTests.cs`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; el código manda sobre la tarjeta (los 9 consumidores
  y las ~20 proyecciones de §1); commits convencionales con `Session:` y `Co-Authored-By:`; comprobar la rama antes de
  commitear; el `Up` de una migración nunca borra datos (aquí **no hay migración**; si `HasPendingModelChanges` diera `true`,
  se para y se avisa, no se genera migración); specs y cambios de arquitectura no piden aprobación, se registran.
- `CLAUDE.md` § Convenciones del backend: capas verificadas por `tests/ArchitectureTests/`; auditoría y outbox en la misma
  transacción (la marca en `CurveLease` sigue guardándose con el `SaveChanges` del efecto).
- `CLAUDE.md` § Gotchas generales: `Api.exe` bloquea el build; `dotnet build … | tail` miente el exit code; `dotnet format` no
  es gate; editar `.cs` con la herramienta de edición, nunca con `Set-Content`; el subagente usa rutas absolutas del worktree
  y `Set-Location` al worktree en cada llamada de PowerShell, y al final `git status --short` también en el checkout principal.
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador no corre el gate; integración filtrada por nombre;
  bloques, no tarea por tarea. Workspace `CLAUDE.md` § Presupuesto de pruebas: el RED de compilación no levanta contenedores;
  nunca dos corridas de integración a la vez (mirar `Get-Process testhost, dotnet`); motor Kiri con
  `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `.claude/rules/build-y-despliegue.md`: lock files (`packages.lock.json`) regenerados y commiteados junto con el cambio de
  referencias; un hosted service o singleton con estado se clasifica en `MultiReplicaInventory` en el mismo commit (aquí se
  actualiza la evidencia de `HrDocumentReleaseWorker`, cuya clasificación `Claimed` no cambia); toda prueba de
  `tests/ArchitectureTests/` modificada dispara el aviso «Requiere autorización del owner» del gate, que se registra.
- `.claude/rules/pruebas-y-entorno-local.md`: lo que no toca la base va en `*.UnitTests`; la sentencia y el consumidor sí tocan
  Postgres y van en integración; Storage no está en `TestHostPool`, así que cada prueba levanta su base como las vecinas.
- `.claude/rules/infra-valkey-sesiones.md` (cubre `src/BuildingBlocks/**`): el worker de Storage sigue escuchando
  `DoorbellQueues.Outbox`; el reclamo no es una tabla de cola nueva, así que `QueueDoorbellInterceptor` no cambia.
- `.claude/rules/sql-entre-modulos.md`: **no aplica** al piloto — la base escribe la tabla de inbox del propio módulo con el
  `DbContext` del propio módulo; no hay SQL de un módulo sobre tablas de otro.
- `.claude/rules/storage-r2.md`: `HrDocumentPurge` y su orden «marca confirmada antes de R2» no se tocan.
- `.claude/rules/messaging.md`: no aplica a esta rebanada (Messaging es la rebanada 2).

## 5. Archivos

**Crear (base):**

| Archivo | Responsabilidad |
|---|---|
| `src/BuildingBlocks/BuildingBlocks.Infrastructure/Messaging/IInboxEntry.cs` | Contrato de la entidad de inbox de un módulo |
| `src/BuildingBlocks/BuildingBlocks.Infrastructure/Messaging/IOutboxEntry.cs` | Contrato de la proyección del outbox de un módulo |
| `src/BuildingBlocks/BuildingBlocks.Infrastructure/Messaging/InboxClaims.cs` | Las sentencias del inbox (reclamo, reintento, marca condicional), `LeaseFor` y la resolución/validación de la tabla desde el modelo |
| `src/BuildingBlocks/BuildingBlocks.Infrastructure/Messaging/ClaimedOutboxConsumer.cs` | `ClaimMode`, `ClaimedOutboxOptions`, `ClaimedOutboxConsumer<TContext, TInbox, TRecord>`, `ClaimedMessage<TContext, TRecord>` (el implementador puede partirlo en más archivos, §8) |

**Crear (pruebas):**

| Archivo | Responsabilidad |
|---|---|
| `tests/Bootstrapper/Bootstrapper.UnitTests/Messaging/InboxClaimsCurveTests.cs` | `LeaseFor` y validación de `ClaimedOutboxOptions` |
| `tests/Bootstrapper/Bootstrapper.UnitTests/Messaging/InboxTableResolutionTests.cs` | Resolución y validación de la tabla desde el modelo, con un `DbContext` de prueba sobre `UseNpgsql` sin conexión |
| `tests/Modules/Storage/Modules.Storage.IntegrationTests/GenericInboxClaimsTests.cs` | Las sentencias de `InboxClaims` contra `storage.inbox_messages` real |
| `tests/Modules/Storage/Modules.Storage.IntegrationTests/GenericClaimedOutboxConsumerTests.cs` | El consumidor genérico en los dos modos contra Storage real |
| `tests/ArchitectureTests/ArchitectureTests/InboxOutboxConsolidationTests.cs` | Trinquete: qué módulos conservan copia propia (lista que cada rebanada achica) y que BuildingBlocks no referencia módulos |

**Modificar:**

| Archivo | Cambio |
|---|---|
| `src/Modules/Storage/Modules.Storage.Infrastructure/Modules.Storage.Infrastructure.csproj` | `ProjectReference` a `BuildingBlocks.Infrastructure` |
| `src/Modules/Storage/Modules.Storage.Infrastructure/Persistence/StorageInboxMessage.cs` | Implementa `IInboxEntry`; comentario apunta a `InboxClaims` |
| `src/Modules/Storage/Modules.Storage.Infrastructure/Persistence/StorageOutboxMessage.cs` | Implementa `IOutboxEntry` |
| `src/Modules/Storage/Modules.Storage.Infrastructure/Persistence/StorageDbContext.cs` | Sólo el comentario que nombra `StorageInboxClaims` (el modelo no cambia) |
| `src/Modules/Storage/Modules.Storage.Infrastructure/HrDocuments/HrDocumentReleaseProcessor.cs` | Usa `ClaimedOutboxConsumer<StorageDbContext, StorageInboxMessage, StorageOutboxMessage>` en `ClaimMode.CurveLease` con la misma curva (5 s, 30 s, 5 min) y consumidor `storage.hr-document-release`; firma de `LogFailure` igual |
| `tests/Modules/Storage/Modules.Storage.UnitTests/StorageDbContextMappingTests.cs` | Sólo el comentario que nombra `StorageInboxClaims` |
| `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` | Evidencia de `HrDocumentReleaseWorker`: apunta a `InboxClaims` de BuildingBlocks; clasificación igual |
| `README.md` § «Outbox e Inbox (ADR 0009)» | Un párrafo: el reclamo por consumidor vive en `BuildingBlocks.Infrastructure.Messaging`, los dos modos, cuál es el canónico, y que los módulos aún no migrados conservan su copia |
| `packages.lock.json` que cambien por la referencia nueva (Storage.Infrastructure y sus dependientes) | Regenerados con `dotnet restore --force-evaluate` |

**Borrar:**

| Archivo | Motivo |
|---|---|
| `src/Modules/Storage/Modules.Storage.Infrastructure/Messaging/ClaimedOutboxConsumer.cs` | Reemplazado por la base |
| `src/Modules/Storage/Modules.Storage.Infrastructure/Persistence/StorageInboxClaims.cs` | Reemplazado por `InboxClaims` |

**No cambian (caracterización):** `tests/Modules/Storage/Modules.Storage.IntegrationTests/HrDocumentReleaseTests.cs`,
`tests/Modules/Storage/Modules.Storage.UnitTests/HrDocumentReleaseProcessorTests.cs`,
`tests/Modules/Storage/Modules.Storage.IntegrationTests/StorageInboxClaimsMigrationTests.cs`, ninguna migración de Storage.

## 6. Pasos

Bloques sugeridos: A = pasos 1 a 3 (base), B = pasos 4 a 6 (piloto y cierre). Un commit por paso.

**Paso 0 — Línea base de caracterización.** Sin cambiar código: correr filtrado
`--filter "FullyQualifiedName~HrDocumentReleaseTests"` (integración de Storage, Kiri) y
`Modules.Storage.UnitTests` completo. Guardar la salida literal: es el «antes» del criterio 3.

**Paso 1 — Curva y opciones (unitarias, criterio 2).**
- RED: `InboxClaimsCurveTests`:
  - `TheLeaseOfEachAttemptFollowsTheCurveAndStaysOnTheLast` (teoría): con la curva `[5 s, 30 s, 5 min]`, el intento 1 da 5 s,
    el 2 da 30 s, el 3 da 5 min y el 7 da 5 min (literales, no calculados con `LeaseFor`).
  - `AnAttemptBelowOneIsRejected`: intento 0 lanza `ArgumentOutOfRangeException`.
  - `OptionsWithoutEventsOrWithAnEmptyCurveAreRejected` (teoría): sin eventos, curva vacía, un valor `<= 0` o consumidor vacío
    lanzan al construir `ClaimedOutboxOptions`.
  - `TheDefaultClaimLeaseIsTwoMinutes`: `ClaimedOutboxOptions.DefaultClaimLease == TimeSpan.FromMinutes(2)` (el valor de
    Purchases/Quotations/Wms).
  RED es de compilación (los tipos no existen): evidencia, la salida del build.
- GREEN: crear `IInboxEntry`, `IOutboxEntry`, `ClaimMode`, `ClaimedOutboxOptions` y `InboxClaims.LeaseFor`.

**Paso 2 — Sentencias del inbox (criterio 2).**
- RED (unitarias), `InboxTableResolutionTests`, con un `DbContext` de prueba (`UseNpgsql("Host=unused")`) que mapea una entidad
  de inbox a `"test_schema"."inbox_messages"`:
  - `TheClaimTargetsTheTableTheModelMapsTheInboxTo`: la tabla resuelta es `"test_schema"."inbox_messages"` (delimitada).
  - `AnInboxEntityThatIsNotMappedIsRejected`: lanza `InvalidOperationException` que nombra el tipo.
  - `AnInboxWithAColumnNamedOtherwiseIsRejected`: una entidad que mapea `ClaimedUntil` a `claimed_till` lanza nombrando la
    columna.
- RED (integración, Storage real), `GenericInboxClaimsTests`, sobre `storage.inbox_messages` con `StorageInboxMessage` (sin
  fila en el outbox: el inbox no tiene FK, como en `InboxClaimsTests` de Notifications):
  - `TheFirstClaimWinsWithOneAttemptAndTheFirstLeaseOfTheCurve`: devuelve 1; fila `(processed_at null, claimed_until = now + 5 s, attempts 1)`.
  - `WhileTheClaimIsAliveASecondClaimGetsNothing`: segundo reclamo antes de vencer devuelve `null` y `attempts` sigue en 1.
  - `AnExpiredClaimIsRetakenAndItsLeaseFollowsTheCurve` (teoría por intento): el reclamo n deja `claimed_until = now + {5 s, 30 s, 5 min, 5 min}`.
  - `AProcessedMessageIsNeverClaimedAgain`: con `processed_at` puesto, un reclamo con el lease vencido devuelve `null`.
  - `TwoConcurrentClaimsHaveOneWinner`: dos `DbContext` reclamando a la vez: uno devuelve 1 y el otro `null`.
  - `AOneElementCurveIsAFixedLease`: con `[2 min]`, tres reclamos sucesivos vencidos dejan siempre `now + 2 min`.
  - `ScheduleRetryMovesTheClaimOnlyWhileUnprocessed`: mueve `claimed_until` a `now + delay` y devuelve 1; sobre una fila
    terminada devuelve 0 y no la toca.
  - `MarkProcessedSucceedsOnceAndThenReportsFalse`: el primero devuelve `true` y pone `processed_at`; el segundo, `false`.
  RED de compilación (evidencia: build). Los de integración corren en GREEN, filtrados por clase.
- GREEN: `InboxClaims.TryClaimAsync`, `ScheduleRetryAsync`, `TryMarkProcessedAsync` y la resolución/validación de la tabla.

**Paso 3 — Consumidor genérico (criterio 2).**
- RED (integración, Storage real), `GenericClaimedOutboxConsumerTests`, con eventos insertados en `platform.outbox_messages`
  con el ayudante `AddReleasedEventAsync` que usa `HrDocumentReleaseTests`, y un `process` de prueba (la entrada del consumidor, no un doble de una
  clase propia):
  - `ABatchTakesOnlyItsEventsAndSkipsProcessedOnes`: con un evento de otro nombre y uno ya terminado por el consumidor, el
    lote procesa sólo el pendiente.
  - `AFailureDoesNotStopTheBatchAndReportsTheAttempt`: el primero lanza; `onFailure` recibe `(excepción, registro, 1)` y el
    segundo se procesa.
  - `InCurveLeaseModeAFailedMessageReturnsWhenItsClaimExpires`: tras la falla, `claimed_until` es el del reclamo (`ahora + 5 s`)
    y no se reprograma.
  - `InFixedLeaseModeAFailedMessageIsRescheduledWithTheCurve`: con `ClaimLease = 2 min` y curva `[5 s, …]`, tras la falla
    `claimed_until` queda en `≈ ahora + 5 s`, no en `ahora + 2 min`.
  - `InCurveLeaseModeTheMarkIsSavedOnlyWithTheCallersSaveChanges`: `process` marca y no guarda → la fila sigue sin
    `processed_at`; marca y guarda → terminada.
  - `InFixedLeaseModeTheMarkThrowsWhenAnotherReplicaAlreadyFinished`: con la fila ya terminada por otro, `MarkProcessedAsync`
    lanza `InvalidOperationException` y la transacción de `process` se deshace (su efecto no queda).
  - `ScheduleRetryIsOnlyForFixedLease`: en `CurveLease`, `ScheduleRetryAsync(message)` lanza `InvalidOperationException`.
  - `AFullBatchReportsThatThereIsMore`: con 21 eventos, la primera pasada devuelve `true` y procesa 20; la segunda, `false`.
  RED de compilación (evidencia: build).
- GREEN: `ClaimedOutboxConsumer<TContext, TInbox, TRecord>` y `ClaimedMessage<TContext, TRecord>`. Para que compile la prueba,
  `StorageInboxMessage : IInboxEntry` y `StorageOutboxMessage : IOutboxEntry` entran en este paso (con la referencia del
  `.csproj` y los lock files); el procesador todavía no cambia.
- Verificar en GREEN que `TheModelHasNoChangesPendingAMigration` sigue verde tras implementar las interfaces.

**Paso 4 — Trinquete de arquitectura (criterios 3 y 4).**
- RED: `InboxOutboxConsolidationTests`:
  - `OnlyModulesNotYetMigratedKeepTheirOwnClaimedOutboxConsumer`: en los ensamblados `Modules.*.Infrastructure`, los tipos no
    genéricos cuyo nombre termina en `ClaimedOutboxConsumer` son exactamente los de la lista
    (Identity, Messaging, Pipeline, Purchases, Quotations, Shopify, Wholesale, Wms) — **sin Storage**.
  - `OnlyFilesNotYetMigratedKeepTheirOwnInboxClaim`: los `.cs` de `src/` fuera de `src/BuildingBlocks/` que contienen
    `ON CONFLICT (consumer, message_id)` son exactamente los de la lista (las 10 copias sin `StorageInboxClaims.cs`).
  - `BuildingBlocksInfrastructureReferencesNoModule`: `BuildingBlocks.Infrastructure` no referencia ningún ensamblado `Modules.*`.
  Falla porque Storage todavía tiene su consumidor y su reclamo. Evidencia: salida de `dotnet test` de ArchitectureTests
  filtrada por la clase.

**Paso 5 — Migrar el piloto (criterio 3).**
- GREEN del paso 4: `HrDocumentReleaseProcessor` pasa a
  `ClaimedOutboxConsumer<StorageDbContext, StorageInboxMessage, StorageOutboxMessage>` con
  `new ClaimedOutboxOptions(Consumer, [StorageSubscribedEvents.HrDocumentsReleased], RetryDelays, ClaimMode.CurveLease)`;
  borrar `Messaging/ClaimedOutboxConsumer.cs` y `Persistence/StorageInboxClaims.cs`; ajustar los comentarios
  (`StorageInboxMessage`, `StorageDbContext`, `StorageDbContextMappingTests`).
- Prueba de no regresión: las del paso 0, **sin tocarlas**, deben dar la misma salida (`HrDocumentReleaseTests` filtrada,
  `Modules.Storage.UnitTests` completo, incluida `TheModelHasNoChangesPendingAMigration`). Además `GenericClaimedOutboxConsumerTests`
  y `GenericInboxClaimsTests` filtradas.
- Actualizar la evidencia de `HrDocumentReleaseWorker` en `MultiReplicaInventory.cs` (misma clasificación) en el mismo commit.

**Paso 6 — Cierre de la rebanada (criterios 1, 3 y 4).**
- `dotnet restore --force-evaluate` de lo que cambió y commitear los `packages.lock.json`; `dotnet build` de la solución sin pipe
  (exit 0; cualquier `CS****` es real).
- `ArchitectureTests` completo (criterio 4): verde, incluido `MultiReplicaInventoryTests` y `StorageLayerTests`.
- `Bootstrapper.UnitTests` filtrado a `Messaging`, `Modules.Storage.UnitTests` completo.
- `git diff develop --stat -- '**/Migrations/**'` vacío (criterio 3: sin migración).
- README § «Outbox e Inbox (ADR 0009)» con el párrafo de §5. La tabla de diferencias (criterio 1) es la de §2 de este spec.
- `git status --short` en el worktree y en el checkout principal.

## 7. Atajos prohibidos

Además de los de `qcode-dev-ai/docs/atajos.md`:

- Dejar las copias de Storage «por si acaso» o marcarlas `[Obsolete]`: se borran en el paso 5.
- Pasar Storage a `FixedLease`, o cambiar su curva (5 s, 30 s, 5 min), su consumidor o su `BatchSize`, en esta rama.
- Migrar otro módulo en esta rama, aunque sea «trivial».
- Escribir `storage.inbox_messages` (u otro nombre de tabla) como literal en BuildingBlocks, o aceptar la tabla como `string`
  libre: sale del modelo de EF.
- Armar el SQL concatenando valores: sólo el identificador delimitado sale del modelo; consumidor, id, instantes e intervalos
  van como parámetros.
- Añadir `SKIP LOCKED` o una transacción alrededor del reclamo: el reclamo se commitea solo para que el intento cuente aunque el
  mensaje falle.
- Generar una migración (ni vacía) o cambiar el nombre de una entidad, propiedad o columna de Storage. Si
  `HasPendingModelChanges` da `true`, se para y se avisa.
- Tocar `HrDocumentReleaseTests`, `HrDocumentReleaseProcessorTests` o `StorageInboxClaimsMigrationTests` para que pasen.
- Probar las sentencias con el proveedor InMemory o con un doble del `DbContext`: van contra Postgres real, como
  `InboxClaimsTests` de Notifications.
- Valores esperados de una prueba calculados con `LeaseFor` o con la propia curva del código: literales.
- Ampliar el `catch` que traga el fallo de `ScheduleRetryAsync` en `FixedLease` más allá de lo que ya hace Purchases (sólo
  `Exception` no `OperationCanceledException`, con su comentario), o tragar cualquier otra excepción.
- Que `BuildingBlocks.Infrastructure` referencie un módulo, o meter en la base reglas de un módulo (lote por documento de Wms,
  `StoppedUntil`).
- Regenerar los lock files de todo el repo o no commitearlos.
- Editar `.cs` con `Set-Content`/`Out-File`.

## 8. Lo que queda al criterio del implementador

- Partir `ClaimedOutboxConsumer.cs` en un archivo por tipo (`ClaimMode.cs`, `ClaimedOutboxOptions.cs`, `ClaimedMessage.cs`).
- Cómo se resuelve la tabla (helper interno, método privado) y si se guarda en caché por `(TContext, TInbox)`; si se cachea,
  que sea inmutable y sin estado por pod que haya que clasificar en `MultiReplicaInventory`.
- Construir la sentencia con `SqlQueryRaw`/`ExecuteSqlRaw` y parámetros posicionales o con `FormattableStringFactory`, mientras
  el identificador venga del modelo y los valores sean parámetros.
- Usar un alias `using` en Storage para el tipo genérico cerrado (`ClaimedMessage<StorageDbContext, StorageOutboxMessage>`).
- Dónde viven los ayudantes de las pruebas nuevas de Storage (en `PaymentProofStorageHarness` o en la clase de prueba).
- El texto de los comentarios XML y del párrafo del README (en español, tuteando).
- Si EF no traduce el acceso a miembros de la interfaz sobre `TInbox`/`TRecord` en el lote LINQ, resolverlo dentro de la base
  (por ejemplo con `EF.Property<T>` sobre los nombres del contrato) sin tocar las entidades ni el modelo, y anotarlo en el
  comentario de cierre.
