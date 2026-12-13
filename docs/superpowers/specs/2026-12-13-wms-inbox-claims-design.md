# Inbox/outbox genérico 8/11: Wms usa `InboxClaims` de BuildingBlocks (conserva su consumidor por documento) — diseño

Fecha: 2026-12-13. Rama: `feature/wms-inbox-claims` (base `develop` f41fa10a9). Repo: `qep-backend`.
Tarjeta: <https://trello.com/c/uQXH0ogN>. Origen: seguimiento de <https://trello.com/c/CmzpFA0e> (merge `9fd07b518`).
Spec base: [`2026-12-12-generic-inbox-outbox-design.md`](2026-12-12-generic-inbox-outbox-design.md) §2 (tabla de diferencias,
fila 9; «Decisión — cuál se conserva», viñeta de Wms; «Rebanadas siguientes», punto 8). Ya mergeados como referencia: el piloto de
Storage (`ee80aa3f2`) y Shopify (`f41fa10a9`). Ramas hermanas en paralelo: Identity, Purchases, Quotations y Wholesale.

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> Qué: Wms tiene su propio Messaging/ClaimedOutboxConsumer.cs (lote en SQL crudo con marca de arranque startAt, un documento
> correlation_id avanza sólo si no hay uno más viejo pendiente, orden por versión del payload; ScheduleRetry sólo mientras
> n <= len(curva), y quien llama detiene con WmsInboxClaims.StopAsync) y su copia de las sentencias del inbox (WmsInboxClaims). La usa
> WmsInventoryEventsProcessor. El spec decidió que el consumidor de Wms queda fuera del genérico: su lote es regla del inventario, no
> del mecanismo.
> Arreglo: reemplazar sólo las sentencias del inbox (reclamo, ScheduleRetry, marca condicional) por InboxClaims de la base. Decidir en
> esta tarjeta si StopAsync/StoppedUntil se queda en Wms o pasa a InboxClaims (decisión técnica, se registra con su motivo). Entidad del
> inbox → IInboxEntry.

**Criterios de aceptación (de la tarjeta):**

1. Sin cambio de comportamiento ni de esquema (sin migración); el ledger y la idempotencia no cambian.
2. Se actualiza la entrada de Wms en `InboxOutboxConsolidationTests` y `MultiReplicaInventory`.
3. Integración de Wms filtrada a `WmsInventoryEventsProcessor`, en verde.

**Lo que dice el código (verificado, gana sobre la tarjeta):**

- La copia vive en `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WmsInbox.cs`: la entidad `WmsInboxMessage` y la clase
  estática `WmsInboxClaims` con `TryClaimAsync` (lease fijo: `now + lease` en el `INSERT` y en el `ON CONFLICT`), `ScheduleRetryAsync`,
  `TryMarkProcessedAsync` (condicional), `StoppedUntil` (`9999-12-31`) y `StopAsync`. Es el único archivo de Wms con
  `ON CONFLICT (consumer, message_id)`.
- `Messaging/ClaimedOutboxConsumer.cs` (Wms) llama `WmsInboxClaims.TryClaimAsync(…, ClaimLease = 2 min, …)` (línea 74),
  `WmsInboxClaims.ScheduleRetryAsync(…, leases[attempt - 1], …)` sólo si `attempt <= leases.Count` (líneas 92-95 y 118-132) y
  `WmsInboxClaims.TryMarkProcessedAsync` dentro de la transacción de quien llama, lanzando si devuelve `false` (líneas 109-116). Su lote
  (`BatchSql`, SQL crudo sobre `platform.outbox_messages` y `wms.inbox_messages`) se queda tal cual.
- `WmsInventoryEventsProcessor.StopAsync` llama `WmsInboxClaims.StopAsync` (línea 123) y su `<summary>` cita
  `WmsInboxClaims.StoppedUntil` (línea 106). `Persistence/InventoryEventStops.cs` (reintentar y descartar una detención, líneas 73 y 81)
  escribe `wms.inbox_messages` con SQL propio: no es una copia de las sentencias de la base y no se toca.
- **`InboxClaims` de la base reproduce la copia con una curva de un solo elemento.** `InboxClaims.TryClaimAsync<TInbox>` escribe
  `now + leases[1]` en el `INSERT` y `now + leases[LEAST(attempts + 1, cardinality)]` en el `ON CONFLICT`; con `leases = [ClaimLease]`
  los dos dan `now + 2 min`, igual que hoy (el spec base, tabla de reclamos: «un lease fijo es la curva de un solo elemento»). Mismas
  condiciones (`processed_at IS NULL AND claimed_until < now`), mismo `RETURNING attempts`. `ScheduleRetryAsync<TInbox>` y
  `TryMarkProcessedAsync<TInbox>` son textualmente las mismas sentencias. Un mensaje detenido (`claimed_until = 9999-12-31`) sigue sin
  poder reclamarse (`claimed_until < now` nunca se cumple).
- `InboxClaims` resuelve la tabla del modelo (`InboxTable.Resolve<TInbox>`): `WmsDbContext.ConfigureInbox` (líneas 496-508) ya mapea
  `inbox_messages` en el esquema `wms`, PK `(Consumer, MessageId)` y columnas `consumer`, `message_id`, `processed_at`, `claimed_until`,
  `attempts`. `WmsInboxMessage` ya tiene las cinco propiedades con los tipos de `IInboxEntry`; implementar la interfaz no cambia el modelo.
- `Modules.Wms.Infrastructure.csproj` **ya referencia** `BuildingBlocks.Infrastructure` (línea 13): no cambian referencias ni lock files.
- Ya existe `tests/Modules/Wms/Modules.Wms.UnitTests/WmsDbContextMappingTests.cs` con `HasPendingModelChanges` (línea 21): vigila
  «sin cambio de esquema».
- Cobertura de hoy (sin tocar): orden por documento, marca de arranque, versión, idempotencia, payload malformado, empresa en
  eliminación, primer reclamo de ~2 min y reintento a 5 s (`AClaimHoldsForMinutesAndAFailureRetriesSoonerThanThat`), espera de 8 h tras
  el intento 9 (`AttemptNineStillComesBackWithTheLongestWait`), parada al intento 10 que sigue frenando al documento
  (`AMessageThatFailsTenTimesIsNoLongerClaimedAndStillBlocksItsDocument` y las de detención), marca condicional con un reclamo vencido a
  mitad de camino (`BasicInventoryEndToEndTests.AMessageReclaimedAfterItsLeaseExpiredIsCountedOnce`). **Falta:** que el reclamo de un
  reintento (intento 2 en adelante) siga durando 2 min y no la curva, dos réplicas que drenan el mismo lote a la vez, y el valor exacto
  del reclamo de un mensaje detenido. Se suman antes de migrar (paso 1).

**Decisión técnica (la pide la tarjeta): `StopAsync` y `StoppedUntil` se quedan en Wms**, en `WmsInboxClaims`, con su SQL sobre
`wms.inbox_messages`. Motivos:

1. El spec base lo prohíbe en su § «Atajos prohibidos»: «meter en la base reglas de un módulo (lote por documento de Wms,
   `StoppedUntil`)».
2. La detención sólo tiene sentido junto con lo que se queda en Wms: el lote salta `claimed_until >= @now`, la puerta por documento
   sólo mira `processed_at` (`.claude/rules/wms.md`, «Un evento de inventario detenido…», spec 2026-11-28), y reintentar o descartar la
   detención escribe el inbox desde `InventoryEventStops.cs`. Partirlo deja el ciclo de vida de una detención en dos sitios.
3. Tiene un solo usuario; un `StopAsync` genérico en la base es diseñar para un caso.

El nombre `WmsInboxClaims` se conserva: lo que queda es un estado del reclamo (un `claimed_until` que no llega) y el comentario de
`PurchasesInbox.cs` (rama hermana) lo cita.

- **Prototipo:** no aplica.
- **Necesidad:** la tarjeta <https://trello.com/c/CmzpFA0e>.
- **Evidencia:** ninguna (refactor interno; no cambia UI ni contrato API).

**Decisiones pendientes del owner:** ninguna. **Contrato o arquitectura:** sin cambios de contrato HTTP ni de esquema; se modifican
`tests/ArchitectureTests/` (lista del trinquete y evidencia), que dispara el aviso «Requiere autorización del owner» del gate: se
registra en el cierre y no frena.

## 2. Diseño

- **Capa y módulo:** todo en `Modules.Wms.Infrastructure` (`Persistence/WmsInbox.cs`, `Persistence/WmsDbContext.cs` sólo comentario,
  `Messaging/ClaimedOutboxConsumer.cs`, `Messaging/WmsInventoryEventsProcessor.cs` sólo comentario si hace falta). La base
  `BuildingBlocks.Infrastructure.Messaging` **no se toca**. Pruebas en `Modules.Wms.IntegrationTests` y `ArchitectureTests`.
- **Patrón:** outbox/inbox transaccional del repo (README § «Outbox e Inbox (ADR 0009)») con las sentencias del inbox de la base
  (`InboxClaims`) en la semántica `FixedLease` que Wms ya tiene: reclamo de 2 min (curva de un elemento `[ClaimLease]`), espera de
  reintento con `ScheduleRetryAsync` y marca condicional en la transacción de quien llama. El consumidor propio de Wms (lote por
  documento y versión, marca de arranque, `processed > 0`, `onFailure` async, sin espera tras el último intento) **se conserva**, como
  decidió el spec base.
- **Piezas:**
  - `WmsInboxMessage : IInboxEntry` (en `Persistence/WmsInbox.cs`). Sin cambios de propiedades.
  - `WmsInboxClaims` queda sólo con `StoppedUntil` y `StopAsync`, sin cambios en ellos. Se borran `TryClaimAsync`,
    `ScheduleRetryAsync` y `TryMarkProcessedAsync`. El comentario de la clase dice que el reclamo, la espera y la marca viven en
    `InboxClaims` y por qué la parada se queda (los tres motivos, en una o dos líneas). Ningún comentario conserva el literal
    `ON CONFLICT (consumer, message_id)` (lo busca el trinquete).
  - `ClaimedOutboxConsumer` (Wms): una curva estática de un elemento (`[ClaimLease]`) para el reclamo, y las tres llamadas pasan a
    `InboxClaims.TryClaimAsync<WmsInboxMessage>`, `InboxClaims.ScheduleRetryAsync<WmsInboxMessage>` e
    `InboxClaims.TryMarkProcessedAsync<WmsInboxMessage>`. `ClaimLease` (2 min), la guarda `attempt <= leases.Count`, el `delay`
    `leases[attempt - 1]`, el `catch` que deja el reclamo largo, la excepción de la marca, `BatchSql`, `BatchSize` y los tipos `OutboxRow`
    y `ClaimedMessage` no cambian. El `<remarks>` deja de decir «Copia de `ClaimedOutboxConsumer` de Purchases» para lo que ya no es
    copia (el reclamo) y conserva la explicación del lote.
- **Pruebas que amarran el comportamiento antes de migrar:** el reclamo de un reintento dura 2 min, dos réplicas que drenan juntas
  aplican cada mensaje una vez, y un mensaje detenido queda con `claimed_until = 9999-12-31` y 10 intentos. Ninguna prueba existente
  cambia lo que afirma; `AMessageReclaimedAfterItsLeaseExpiredIsCountedOnce` sólo cambia la llamada al reclamo para seguir compilando.
- **Riesgo:** bajo. Las sentencias son las mismas; el único cambio de texto SQL es el alias (`inbox` en vez del nombre de tabla) y la
  tabla entre comillas (`"wms"."inbox_messages"`), que Postgres resuelve igual.

**Alternativas descartadas:**

- **Camino corto: sólo implementar `IInboxEntry` y dejar las sentencias de `WmsInboxClaims`.** No cumple el arreglo ni el criterio 2:
  la copia sigue viva y el trinquete no encoge.
- **Dejar `TryClaimAsync`/`ScheduleRetryAsync`/`TryMarkProcessedAsync` de `WmsInboxClaims` como envoltorios que delegan en
  `InboxClaims`.** Indirección sin lógica, otro sitio que mantener; el consumidor puede llamar la base directo como lo hace el genérico.
- **Pasar `InventoryRetryCurve.Delays` como curva del reclamo (curva-como-lease).** Cambia el comportamiento: el primer reclamo duraría
  5 s mientras se procesa (una transacción puede aprovisionar una bodega) y vencería a mitad de camino. Viola el criterio 1.
- **Mover `StopAsync`/`StoppedUntil` a `InboxClaims`.** Ver «Decisión técnica» (§1): el spec base lo prohíbe y parte el ciclo de vida
  de la detención.
- **Meter a Wms en el `ClaimedOutboxConsumer<…>` genérico con puntos de extensión.** El spec base ya lo descartó: su lote es regla del
  inventario.
- **Renombrar `WmsInboxClaims` (p. ej. `WmsInboxStops`).** Churn sin cambio de comportamiento y choque con el comentario de la rama
  hermana de Purchases; el nombre sigue siendo correcto.
- **Pasar las tablas literales del lote (`BatchSql`) o de `StopAsync` a `InboxTable`.** `InboxTable` es `internal` de la base y
  exponerlo cambia la base; el lote y la parada son SQL propio de Wms sobre su tabla y quedan fuera de la tarjeta.

## 3. Código a imitar

| Pieza | Imitar |
|---|---|
| Entidad de inbox que implementa `IInboxEntry` | `src/Modules/Storage/Modules.Storage.Infrastructure/Persistence/StorageInboxMessage.cs` (comentario que apunta a `InboxClaims`) |
| Llamadas a `InboxClaims.*<TInbox>` en `FixedLease` (curva `[ClaimLease]`, `ScheduleRetryAsync`, marca condicional que lanza) | `src/BuildingBlocks/BuildingBlocks.Infrastructure/Messaging/ClaimedOutboxConsumer.cs` (líneas 75, 125, 146 y 155) |
| Prueba de dos réplicas sobre el mismo `IServiceScopeFactory` | `tests/Modules/Storage/Modules.Storage.IntegrationTests/HrDocumentReleaseTests.cs` (`TwoReplicasPurgeOnce`) |
| Medir `claimed_until` mientras se aplica, descontando el desfase del reloj | `tests/Modules/Wms/Modules.Wms.IntegrationTests/InventoryEventsConsumerTests.cs` (`AClaimHoldsForMinutesAndAFailureRetriesSoonerThanThat`, `ClockSkewSecondsAsync`) |
| Llevar un mensaje a la parada | `InventoryEventsConsumerTests.AMessageThatFailsTenTimesIsNoLongerClaimedAndStillBlocksItsDocument` (`FailAlways`, `ExpireClaimsAsync`) |
| Evidencia en `MultiReplicaInventory` tras migrar | la entrada de `HrDocumentReleaseWorker` en `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` (línea 104) |
| Rama de la serie ya cerrada (forma del cambio y de los commits) | `docs/superpowers/specs/2026-12-13-shopify-claimed-consumer-design.md` y el merge `f41fa10a9` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; el código manda; commits convencionales con `Session:` y
  `Co-Authored-By:`; comprobar la rama antes de commitear; el `Up` nunca borra datos (aquí **no hay migración**: si
  `WmsDbContextMappingTests` da rojo, se para y se avisa, no se genera migración); specs y cambios en `tests/ArchitectureTests/` no piden
  aprobación: se registran.
- `CLAUDE.md` § Convenciones del backend: auditoría y outbox en la misma transacción; la marca del inbox sigue en la transacción del
  efecto (`IWmsUnitOfWork.BeginTransactionAsync` de `WmsInventoryEventsProcessor.ProcessAsync`).
- `CLAUDE.md` § Gotchas generales: `Api.exe` (o `dotnet.exe` con `Api.dll`) bloquea el build y la integración; `dotnet build … | tail`
  miente el exit code; `dotnet format` no es gate; editar `.cs` con la herramienta de edición, nunca `Set-Content`/`Out-File`; rutas
  absolutas del worktree y `Set-Location` en cada llamada de PowerShell; `git status --short` también en el checkout principal.
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador no corre el gate; integración filtrada por nombre; un solo bloque.
  Workspace `CLAUDE.md` § Presupuesto de pruebas: el RED de compilación no levanta contenedores; nunca dos corridas de integración a la
  vez (`Get-Process testhost, dotnet`); Kiri con `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `.claude/rules/wms.md`, «Un evento de inventario detenido es un mensaje con `claimed_until = 9999-12-31` y `processed_at` nulo»: la
  parada, el filtro `claimed_until < '9000-01-01'` de las pruebas y el tope del intento 10 no cambian; `ClaimedOutboxConsumer` sigue sin
  reprogramar pasado el último. «El consumidor de inventario no escribe nada de una empresa en eliminación»: `ProcessAsync` no se toca.
  Inmutabilidad del ledger: nada de esta rama escribe `wms.stock_movements`.
- `.claude/rules/build-y-despliegue.md` (líneas 24-25): la clasificación de `WmsInventoryEventsWorker` en `MultiReplicaInventory`
  (`Claimed`) no cambia, sólo su evidencia, en el mismo commit que el cambio.
- `.claude/rules/pruebas-y-entorno-local.md`: Wms no usa `TestHostPool`; las pruebas de `InventoryEventsConsumerTests` abren su host
  con `OpenAsync` y el arnés deja los workers de Wms quietos (`WmsApiHarness.cs:288-291`), así que la prueba llama a mano
  `ProcessBatchAsync`.
- `.claude/rules/sql-entre-modulos.md`: no aplica — `InboxClaims` escribe `wms.inbox_messages` con el `WmsDbContext`; el lote sigue
  leyendo `platform.outbox_messages` como hoy.

## 5. Archivos

**Crear:** ninguno.

**Modificar:**

| Archivo | Cambio |
|---|---|
| `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WmsInbox.cs` | `WmsInboxMessage : IInboxEntry`; `WmsInboxClaims` pierde `TryClaimAsync`, `ScheduleRetryAsync` y `TryMarkProcessedAsync` y conserva `StoppedUntil` y `StopAsync`; comentarios apuntan a `InboxClaims` y registran por qué la parada se queda. Sin el literal `ON CONFLICT (consumer, message_id)` |
| `src/Modules/Wms/Modules.Wms.Infrastructure/Messaging/ClaimedOutboxConsumer.cs` | Reclamo, espera y marca con `InboxClaims.*<WmsInboxMessage>`; curva de un elemento `[ClaimLease]`; `<remarks>` ajustado. Lote, guarda del último intento y tipos sin cambio |
| `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WmsDbContext.cs` | Sólo el comentario de `ConfigureInbox` (líneas 496-497, «Copia del inbox de Purchases … el reclamo los escribe en SQL crudo»): ahora los escribe `InboxClaims`, que los valida contra el modelo. El modelo no cambia |
| `src/Modules/Wms/Modules.Wms.Infrastructure/Messaging/WmsInventoryEventsProcessor.cs` | Nada de código; el `cref` a `WmsInboxClaims.StoppedUntil` sigue válido. Sólo si algún comentario nombra la copia del reclamo |
| `tests/Modules/Wms/Modules.Wms.IntegrationTests/InventoryEventsConsumerTests.cs` | Tres pruebas nuevas de caracterización (paso 1); las existentes no cambian |
| `tests/Modules/Wms/Modules.Wms.IntegrationTests/BasicInventoryEndToEndTests.cs` | `AMessageReclaimedAfterItsLeaseExpiredIsCountedOnce` (líneas 822 y 824): la llamada pasa a `InboxClaims.TryClaimAsync<WmsInboxMessage>(…, [ClaimedOutboxConsumer.ClaimLease], …)`; las aserciones no cambian |
| `tests/ArchitectureTests/ArchitectureTests/InboxOutboxConsolidationTests.cs` | Sale `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WmsInbox.cs` de `FilesKeepingTheirInboxClaim`. `Modules.Wms.Infrastructure/ClaimedOutboxConsumer` **se queda** en `ModulesKeepingTheirConsumer`, con un comentario en su línea: se conserva por diseño (spec 2026-12-12 §2) |
| `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` | Evidencia de `WmsInventoryEventsWorker` (líneas 144-145): consumidor propio de Wms con las sentencias de `InboxClaims` de la base; clasificación igual |
| `README.md` | Tabla de modos (línea 3401, fila `FixedLease`, «Quién lo usa»): Wms deja de hacerlo «a mano»; pasa a «Wms con su consumidor propio y las sentencias de `InboxClaims`» |

**Borrar:** ninguno (la clase `WmsInboxClaims` se reduce, no se borra).

**No cambian:** ninguna migración de Wms ni `WmsDbContextModelSnapshot.cs`, `Modules.Wms.Infrastructure.csproj` ni lock files, nada en
`src/BuildingBlocks/`, `Persistence/InventoryEventStops.cs`, `InventoryRetryCurve.cs`, `BatchSql`, y las demás pruebas de
`InventoryEventsConsumerTests`, `InventoryEventStopsApiTests` y `BasicInventoryEndToEndTests`.

**Riesgo de conflicto al mergear:** las ramas hermanas (Identity, Purchases, Quotations, Wholesale) editan las mismas dos listas (y su
comentario) de `InboxOutboxConsolidationTests` y la misma celda «Quién lo usa» de la fila `FixedLease` del README (Purchases y Quotations
la reescriben). `MultiReplicaInventory` toca líneas distintas. Quien mergee después resuelve conservando todas las salidas: ningún
archivo migrado en `FilesKeepingTheirInboxClaim`, Wms **sí** en `ModulesKeepingTheirConsumer`, y la celda con cada módulo en su forma
final. Ediciones mínimas en esos dos archivos.

## 6. Pasos

Un solo bloque, un commit por paso. El paso 1 es caracterización: se escribe **antes** de migrar y debe pasar contra el código de hoy
(su salida literal es el «antes» del criterio 1). Los RED de la rebanada son los de los pasos 2 y 3.

**Paso 0 — Línea base (criterio 1).**
- `WmsDbContextMappingTests.TheModelHasNoChangesPendingAMigration` en verde contra el código de hoy.
  **Si da rojo**, el modelo ya divergía del snapshot antes de esta rama: se para, no se genera migración y se avisa al owner.

**Paso 1 — Caracterización de lo que falta cubrir (criterio 1).** En `InventoryEventsConsumerTests`, con `OpenWithRecorderAsync`:
- `AReclaimAfterAFailureHoldsForTheSameTwoMinutes`: un mensaje con `applier.FailOnce(id)`; primera pasada (falla, intento 1);
  `ExpireClaimsAsync`; segunda pasada, y en `applier.OnApply` del intento 2 se mide `claimed_until - now()` descontando
  `ClockSkewSecondsAsync`. Afirma `InRange(held, 100, 145)` (literales, como la prueba vecina) y, al terminar, la fila con
  `processed_at` no nulo y `attempts = 2`. Distingue el lease fijo de la curva (que daría ~30 s en el intento 2).
- `TwoReplicasDrainingTogetherApplyEachMessageOnce`: tres mensajes de documentos distintos; dos
  `new WmsInventoryEventsProcessor(scopes, options, metrics, NullLogger<WmsInventoryEventsProcessor>.Instance)` con el
  `IServiceScopeFactory`, `IOptions<WmsInventoryEventsOptions>` y `WmsMetrics` del host; `Task.WhenAll` de sus `ProcessBatchAsync`. Afirma
  que `applier.Applied` tiene los tres ids una sola vez cada uno y que las tres filas de `wms.inbox_messages` del consumidor
  `wms.inventory-events` están terminadas con `attempts = 1`.
- `AStoppedMessageIsParkedUntilTheYear9999WithItsTenAttempts`: como `AMessageThatFailsTenTimesIsNoLongerClaimedAndStillBlocksItsDocument`
  (diez pasadas con `FailAlways` y `ExpireClaimsAsync`). Afirma `claimed_until = '9999-12-31 00:00:00+00'` (literal),
  `attempts = 10` y `processed_at` nulo.
- Las tres corren en verde contra el código de hoy (`--filter` por sus tres nombres). Evidencia: salida literal.

**Paso 2 — Trinquete de arquitectura (criterio 2). RED.**
- Prueba: `InboxOutboxConsolidationTests`, sacando `"src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WmsInbox.cs"` de
  `FilesKeepingTheirInboxClaim` (y el comentario de la línea de Wms en `ModulesKeepingTheirConsumer`).
  `OnlyFilesNotYetMigratedKeepTheirOwnInboxClaim` falla porque `WmsInbox.cs` todavía tiene la sentencia; las otras dos siguen verdes.
  Evidencia: salida de `dotnet test` de ArchitectureTests filtrada por la clase (no levanta contenedores).

**Paso 3 — La prueba de dos réplicas llama la base (criterio 1). RED de compilación.**
- Prueba: `BasicInventoryEndToEndTests.AMessageReclaimedAfterItsLeaseExpiredIsCountedOnce`, cambiando sólo las dos llamadas (líneas 822
  y 824) a `InboxClaims.TryClaimAsync<WmsInboxMessage>(dbX, WmsInventoryEventsProcessor.Consumer, row.Id, now, [ClaimedOutboxConsumer.ClaimLease], Ct)`.
  Falla la compilación con `CS0311` (`WmsInboxMessage` no implementa `IInboxEntry`). Evidencia: salida de `dotnet build` del proyecto
  de integración, sin pipe y sin contenedores.

**Paso 4 — Migrar las sentencias (criterios 1, 2 y 3). GREEN.**
- `WmsInboxMessage : IInboxEntry`; `ClaimedOutboxConsumer` (Wms) con `InboxClaims.*<WmsInboxMessage>` y la curva `[ClaimLease]`;
  `WmsInboxClaims` reducido a `StoppedUntil` y `StopAsync`; comentarios de `WmsInbox.cs`, `WmsDbContext.ConfigureInbox` y el `<remarks>`
  del consumidor.
- En el mismo commit, la evidencia de `WmsInventoryEventsWorker` en `MultiReplicaInventory.cs`, con el formato de la de
  `HrDocumentReleaseWorker`: `Modules/Wms/Modules.Wms.Infrastructure/Messaging/ClaimedOutboxConsumer.cs:<línea del reclamo>` —
  consumidor propio de Wms (lote por documento, spec 2026-12-12 §2) con las sentencias de `InboxClaims` de BuildingBlocks
  (`InboxClaims.cs:64`, `ON CONFLICT (consumer, message_id)`) y reclamo fijo de 2 min; conserva «el lote sólo toma el mensaje más viejo de
  cada documento (misma correlation_id), así que dos réplicas no invierten el orden de un pedido, y efecto e inbox van en una
  transacción», y añade que la marca es condicional.
- Verde, **sin tocar otras pruebas**:
  - `InboxOutboxConsolidationTests` y `MultiReplicaInventoryTests` (ArchitectureTests filtrado por las dos clases);
  - `WmsDbContextMappingTests` (criterio 1, sin cambio de esquema);
  - integración de Wms filtrada al consumidor (criterio 3):
    `FullyQualifiedName~InventoryEventsConsumerTests|FullyQualifiedName~InventoryEventStopsApiTests|FullyQualifiedName~BasicInventoryEndToEndTests.AMessageReclaimedAfterItsLeaseExpiredIsCountedOnce`
    mientras se itera; al final del bloque, una vez, las tres clases completas (`BasicInventoryEndToEndTests` cubre el ledger y la
    idempotencia de punta a punta: criterio 1, «el ledger y la idempotencia no cambian»).

**Paso 5 — Cierre.**
- `dotnet build` de la solución sin pipe (exit 0; cualquier `CS****` es real).
- `ArchitectureTests` completo (incluido `WmsLayerTests`) y `Modules.Wms.UnitTests` completo.
- `git diff develop --stat -- src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/Migrations` vacío (criterio 1).
- `git grep -n "ON CONFLICT (consumer, message_id)" -- src/Modules/Wms` vacío.
- README (celda de la fila `FixedLease`), en un commit `docs:`.
- `git status --short` en el worktree y en el checkout principal.

## 7. Atajos prohibidos

Además de los de `qcode-dev-ai/docs/atajos.md`:

- Pasar `InventoryRetryCurve.Delays` (o cualquier curva de más de un elemento) como `leases` de `TryClaimAsync`, o cambiar `ClaimLease`.
- Quitar la guarda `attempt <= leases.Count` o reemplazar `leases[attempt - 1]` por algo que dé una espera tras el intento 10.
- Mover `StopAsync`/`StoppedUntil` a la base, o tocar `BatchSql`, `InventoryEventStops.cs` o la lógica de parada del procesador.
- Dejar `TryClaimAsync`/`ScheduleRetryAsync`/`TryMarkProcessedAsync` en `WmsInboxClaims` como envoltorios, `[Obsolete]` o «por si acaso».
- Tocar `BuildingBlocks.Infrastructure.Messaging` (p. ej. hacer `public` a `InboxTable`) o migrar otro módulo.
- Generar una migración (ni vacía) o renombrar entidades, propiedades o columnas del inbox de Wms.
- Cambiar aserciones de pruebas existentes; en `AMessageReclaimedAfterItsLeaseExpiredIsCountedOnce` sólo cambia la llamada.
- Valores esperados de lease o de la parada calculados con `ClaimLease`, `InventoryRetryCurve` o `StoppedUntil`: literales.
- Sacar `Modules.Wms.Infrastructure/ClaimedOutboxConsumer` de `ModulesKeepingTheirConsumer`, o dejar en un comentario de
  `src/Modules/Wms/` el literal `ON CONFLICT (consumer, message_id)`.
- Un `UPDATE … SET claimed_until = …` masivo en las pruebas nuevas sin el filtro `claimed_until < '9000-01-01'` (revive el detenido).
- Editar `.cs` con `Set-Content`/`Out-File`.

## 8. Lo que queda al criterio del implementador

- El nombre de la curva de un elemento en el consumidor (p. ej. `ClaimLeaseCurve`) y si es campo privado o `internal`.
- Si la espera de reintento se calcula como `leases[attempt - 1]` (hoy) o `InboxClaims.LeaseFor(leases, attempt)`, siempre dentro de la
  guarda `attempt <= leases.Count` (dan lo mismo ahí).
- Cómo resolver la convivencia de nombres con la base en `ClaimedOutboxConsumer.cs` de Wms y en las pruebas (`using
  BuildingBlocks.Infrastructure.Messaging;` no choca: los tipos de la base son genéricos de otra aridad; un alias es aceptable).
- Payloads, documentos y márgenes de las pruebas del paso 1, siguiendo `PublishAsync` y las pruebas vecinas.
- El texto de los comentarios, de la evidencia, de la línea del README y del comentario de Wms en el trinquete (en español, tuteando).
