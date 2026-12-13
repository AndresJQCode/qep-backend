# Inbox/outbox genérico 4/11: Identity al `ClaimedOutboxConsumer` de BuildingBlocks — diseño

Fecha: 2026-12-13. Rama: `feature/identity-claimed-consumer` (base `develop` f7864e89b). Repo: `qep-backend`.
Tarjeta: <https://trello.com/c/g1cPhGLo>. Origen: seguimiento de <https://trello.com/c/CmzpFA0e> (merge `9fd07b518`).
Spec base: [`2026-12-12-generic-inbox-outbox-design.md`](2026-12-12-generic-inbox-outbox-design.md) §2 (tabla de diferencias,
fila 1, y «Rebanadas siguientes», punto 4). Hermanas ya mergeadas: Storage (piloto), Pipeline
([spec](2026-12-13-pipeline-claimed-consumer-design.md)) y Messaging ([spec](2026-12-13-messaging-claimed-consumer-design.md)).

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> Qué: Identity tiene su copia en Messaging/ClaimedOutboxConsumer.cs (expone LeaseFor, no valida nulos) más el reclamo del inbox.
> La usan OrphanUserCleanupWorker y SessionRevocationWorker. Semántica: CurveLease.
> Arreglo: pasar a BuildingBlocks.Infrastructure.Messaging (ClaimedOutboxConsumer<…> con ClaimMode.CurveLease, InboxClaims; LeaseFor
> ya existe en la base), imitando el piloto de Storage. Entidad del inbox → IInboxEntry, proyección → IOutboxEntry. Borrar la copia.

**Criterios de aceptación (copiados de «Hecho cuando»):**

1. Sin cambio de comportamiento ni de esquema (sin migración).
2. `SessionRevocationTests` y `OrphanUserCleanupTests` citan `ClaimedOutboxConsumer.LeaseFor`: pasan a la base y siguen en verde.
3. Se saca Identity de `InboxOutboxConsolidationTests` y se actualiza `MultiReplicaInventory`.
4. Integración de Identity filtrada a esos workers, en verde.
5. Aviso del gate por `tests/ArchitectureTests/`: se registra, no frena.

**Lo que dice el código (verificado; gana sobre la tarjeta):**

- La copia está donde dice la tarjeta: `src/Modules/Identity/Modules.Identity.Infrastructure/Messaging/ClaimedOutboxConsumer.cs`
  (clase no genérica con el record `ClaimedMessage`, `Leases`, `LeaseFor`, `BatchSize = 20`, sin `ArgumentNullException`) y el
  reclamo en `Persistence/IdentityInboxClaims.cs` (único archivo de Identity con `ON CONFLICT (consumer, message_id)`).
- La usan los dos workers, cada uno con una propiedad `internal ClaimedOutboxConsumer Claims` que leen las pruebas:
  - `OrphanUserCleanupWorker`: consumidor `identity.orphan-user-cleanup`, evento `tenancy.membership-removed.v1`, curva 1, 5 y
    15 min, `ErrorAfterAttempts = 4`, y `internal const int BatchSize = ClaimedOutboxConsumer.BatchSize` (lo usa
    `OrphanUserCleanupTests.MessagesThatKeepFailingDoNotStarveANewerOne`). Abre su propia transacción con
    `pg_advisory_xact_lock` **antes** de `MarkProcessedAsync`; en `CurveLease` la marca es la entidad rastreada, así que no choca.
  - `SessionRevocationWorker`: consumidor `identity.session-revocation`, eventos `tenancy.membership-suspended.v1` y
    `tenancy.membership-removed.v1`, curva 5 s, 30 s y 5 min, `ErrorAfterAttempts = 3`.
- La base reproduce la copia sin cambiarla: mismo lote LINQ (eventos, sin fila terminada ni reclamo vigente, por `OccurredAt`,
  20), misma sentencia de curva (`leases[LEAST(attempts + 1, cardinality)]`), en `CurveLease` no hace nada tras una falla,
  `MarkProcessedAsync` deja `ProcessedAt = Now` en la entidad rastreada para el `SaveChanges` de quien llama, misma firma de
  `onFailure` (`Action<Exception, TRecord, int?>`), y `LeaseFor`/`Leases` con la misma regla (`curva[min(n, largo) - 1]`). Lo único
  nuevo es que valida nulos y `attempt >= 1` (las pruebas llaman `LeaseFor(attempt - 1)` con `attempt >= 2`) y que
  `ClaimedMessage<,>` trae `Attempts`, que Identity no usa. **No hay decisión abierta.**
- `InboxTable` valida la entidad contra el modelo: `IdentityDbContext.ConfigureInbox` ya mapea `identity.inbox_messages` con clave
  `(Consumer, MessageId)` y columnas `consumer`, `message_id`, `processed_at`, `claimed_until`, `attempts`. `IdentityInboxMessage`
  (`Consumer`/`MessageId` con `init`, `ProcessedAt`/`ClaimedUntil`/`Attempts` con `set`) y `OutboxRecord` (`Id`, `EventName`,
  `PayloadJson`, `OccurredAt` con `init`) ya cumplen `IInboxEntry` / `IOutboxEntry`; el modelo de EF no cambia.
- `Modules.Identity.Infrastructure.csproj` **ya referencia** `BuildingBlocks.Infrastructure`: no hay referencia nueva ni lock files.
- **Identity no tiene la prueba de «modelo sin cambios pendientes»**: ningún archivo de `tests/Modules/Identity/` llama
  `HasPendingModelChanges`. Se crea (paso 1).
- Lo que ya amarra el comportamiento de hoy: `AFailingMessageKeepsBeingRetriedWithACappedBackoff` (en las dos clases: reclamo
  vigente tras la falla, espera que crece y se satura, nunca se abandona; la de sesiones afirma el literal de 5 s),
  `APoisonMessageDoesNotBlockALaterRevocation`, `AFailedMessageDoesNotLeakTrackedChangesIntoTheNextOne`,
  `MessagesThatKeepFailingDoNotStarveANewerOne` y `ReprocessingTheSameMessageIsHarmless`. **Falta:** dos réplicas sobre el mismo
  mensaje, y la curva de cada worker escrita como literal (la del huérfano sólo se lee de `Claims.Leases`). Se suman antes de
  migrar (pasos 2 a 4).
- Identity **no** está en `TestHostPool`: cada prueba de integración levanta su Postgres (`StartDatabaseAsync`) y su
  `QepApiFactory` con los workers corriendo.
- README § del reclamo por consumidor (tabla de modos) dice «Storage, Pipeline y Messaging; hoy lo hacen a mano Identity, Shopify
  y Wholesale»: queda falsa al migrar. Ninguna otra línea del README, de `.claude/rules/` ni del glosario nombra la copia de
  Identity ni `IdentityInboxClaims`.

- **Prototipo:** no aplica
- **Necesidad:** no aplica
- **Evidencia:** ninguna

## 2. Diseño

- **Capa y módulo:** todo en `Modules.Identity.Infrastructure` (`Messaging/` y `Persistence/`); la base
  `BuildingBlocks.Infrastructure.Messaging` **no se toca**. Pruebas en `Modules.Identity.UnitTests`,
  `Modules.Identity.IntegrationTests` y `ArchitectureTests`.
- **Patrón:** outbox/inbox transaccional del repo (README § «Outbox e Inbox (ADR 0009)») con el reclamo por consumidor de la base
  genérica en `ClaimMode.CurveLease`, el modo que existe para migrar sin cambio de comportamiento (spec base §2, «Decisión»). El
  efecto, la auditoría y la marca del inbox siguen en el mismo `SaveChanges` (y, en el huérfano, en la misma transacción con el
  advisory lock).
- **Nombres:** `docs/glosario.md` no define términos de inbox/outbox; se usan los del código y del spec base (reclamo, curva,
  lease, consumidor, `IInboxEntry`, `IOutboxEntry`, `ClaimedOutboxConsumer<TContext, TInbox, TRecord>`, `ClaimedMessage<TContext,
  TRecord>`, `ClaimedOutboxOptions`, `ClaimMode.CurveLease`, `InboxClaims`).
- **Piezas:**
  - `IdentityInboxMessage : IInboxEntry` y `OutboxRecord : IOutboxEntry` (en `Persistence/IdentityInboxMessage.cs`). Sin cambiar
    propiedades ni mapeo.
  - Cada worker conserva su propiedad `internal … Claims` (las pruebas la leen) con el tipo cerrado
    `ClaimedOutboxConsumer<IdentityDbContext, IdentityInboxMessage, OutboxRecord>`, construido con
    `new ClaimedOutboxOptions(Consumer, [eventos], RetryDelays, ClaimMode.CurveLease)`. `CleanupAsync` / `RevokeAsync` reciben
    `ClaimedMessage<IdentityDbContext, OutboxRecord>`. `OrphanUserCleanupWorker.BatchSize` apunta a la constante de la base.
    Consumidores, eventos, curvas, `ErrorAfterAttempts`, logs, `PollInterval` y timbre no cambian.
  - Se borran `Messaging/ClaimedOutboxConsumer.cs` (con su `ClaimedMessage`) y `Persistence/IdentityInboxClaims.cs`.
  - Las crefs `ClaimedOutboxConsumer.LeaseFor` de las dos clases de prueba pasan a la base
    (`ClaimedOutboxConsumer{TContext, TInbox, TRecord}.LeaseFor`); el cuerpo de esas pruebas no cambia.

**Alternativas descartadas:**

- **Camino corto: implementar las interfaces y dejar la copia** (o borrar sólo `IdentityInboxClaims`). No cumple «borrar la copia»
  ni el criterio 3; deja otra copia viva.
- **Pasar Identity a `FixedLease`.** Cambia cuándo vuelve un mensaje y exige transacción para la marca condicional: viola el
  criterio 1. Es la rebanada de convergencia del spec base.
- **Extraer `CleanupAsync`/`RevokeAsync` a procesadores aparte, como Storage o Pipeline.** El piloto tiene procesador porque ya lo
  tenía; en Identity sería mover código sin que la tarjeta lo pida y cambiaría cómo las pruebas consiguen el worker.
- **Ajustar la base para Identity** (por ejemplo, un `ClaimedMessage` sin `Attempts`). No hace falta; afectaría a las hermanas.
- **Quitar la propiedad `Claims` y que las pruebas usen literales en vez de `LeaseFor`.** El criterio 2 pide que las pruebas pasen
  a la base, no reescribirlas.
- **Probar dos réplicas con dos hosts.** Dos instancias del worker sobre el `IServiceScopeFactory` del mismo host es lo que hace
  `HrDocumentReleaseTests.TwoReplicasPurgeOnce`; un segundo host duplica conexiones sin aportar.

## 3. Código a imitar

| Pieza | Imitar |
|---|---|
| Consumidor genérico en `CurveLease` (alias `using` del tipo cerrado, `ClaimedOutboxOptions`, `MarkProcessedAsync` + `SaveChanges`) | `src/Modules/Storage/Modules.Storage.Infrastructure/HrDocuments/HrDocumentReleaseProcessor.cs` y la migración de Messaging (`00c5bfaa0`, `src/Modules/Messaging/Modules.Messaging.Infrastructure/HistorySync/CoexistenceEventsProcessor.cs`) |
| Entidad de inbox / proyección del outbox con los contratos | `src/Modules/Storage/Modules.Storage.Infrastructure/Persistence/StorageInboxMessage.cs` y `StorageOutboxMessage.cs` |
| Prueba de modelo sin cambios pendientes | `tests/Modules/Pipeline/Modules.Pipeline.UnitTests/PipelineDbContextMappingTests.cs` |
| Pruebas de dos réplicas | `tests/Modules/Storage/Modules.Storage.IntegrationTests/HrDocumentReleaseTests.cs` (`TwoReplicasPurgeOnce`) con los ayudantes de Identity (`InsertSuspendedEventAsync`, `RemoveAsync`, `Worker(factory)`) |
| Evidencia en `MultiReplicaInventory` | las entradas de `HrDocumentReleaseWorker` y `QuotationEventsWorker` en `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` |
| Trinquete de arquitectura | la salida de Pipeline y Messaging en `tests/ArchitectureTests/ArchitectureTests/InboxOutboxConsolidationTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; el código manda (la prueba de modelo que no existía);
  commits convencionales con `Session:` y `Co-Authored-By:`; comprobar la rama antes de commitear; el `Up` nunca borra datos (aquí
  **no hay migración**: si `HasPendingModelChanges` da `true`, se para y se avisa, no se genera migración); specs y cambios de
  arquitectura no piden aprobación, se registran (criterio 5).
- `CLAUDE.md` § Convenciones del backend: auditoría y outbox en la misma transacción (la marca del inbox sigue en el `SaveChanges`
  del efecto).
- `CLAUDE.md` § Gotchas generales: `Api.exe` bloquea el build; `dotnet build … | tail` miente el exit code; `dotnet format` no es
  gate; editar `.cs` con la herramienta de edición; rutas absolutas del worktree y `Set-Location` en cada llamada de PowerShell;
  `git status --short` también en el checkout principal.
- `CLAUDE.md` § Verificación y § Ejecución de planes; workspace `CLAUDE.md` § Presupuesto de pruebas: el implementador no corre el
  gate; integración filtrada por nombre; un bloque; el RED de compilación no levanta contenedores; nunca dos corridas de
  integración a la vez (`Get-Process testhost, dotnet`); Kiri con `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `.claude/rules/pruebas-y-entorno-local.md`: lo que no toca la base va en `*.UnitTests` (la prueba del modelo); Identity no usa
  el pool, así que las pruebas nuevas de integración siguen el patrón de su clase (`StartDatabaseAsync` + `QepApiFactory`).
- `.claude/rules/tenancy-y-servicios.md`: `OrphanUserCleanupWorker` borra un usuario sin historia, purga antes con
  `IUserReferencePurger` y decide por cada `tenancy.membership-removed.v1`: nada de eso se toca.
- `.claude/rules/infra-valkey-sesiones.md`: los dos workers limpian la caché de sesión antes y después del guardado, y un
  consumidor de `platform.outbox_messages` escucha `DoorbellQueues.Outbox`: se conservan tal cual.
- `.claude/rules/build-y-despliegue.md`: la clasificación `Claimed` de los dos workers en `MultiReplicaInventory` no cambia, sólo
  su evidencia, en el mismo commit; tocar `tests/ArchitectureTests/` dispara el aviso «Requiere autorización del owner» del gate,
  que se registra y no frena.
- `.claude/rules/sql-entre-modulos.md`: no aplica — la base escribe `identity.inbox_messages` con el `IdentityDbContext`.

## 5. Archivos

**Crear:**

| Archivo | Responsabilidad |
|---|---|
| `tests/Modules/Identity/Modules.Identity.UnitTests/IdentityDbContextMappingTests.cs` | `TheModelHasNoChangesPendingAMigration` con `IdentityDbContextFactory`, sin abrir base |
| `tests/Modules/Identity/Modules.Identity.IntegrationTests/IdentityWorkerRetryCurveTests.cs` | Las curvas de los dos workers como literales, sin contenedor (vive aquí por el `InternalsVisibleTo`) |

**Modificar:**

| Archivo | Cambio |
|---|---|
| `src/Modules/Identity/Modules.Identity.Infrastructure/Persistence/IdentityInboxMessage.cs` | Entidad y proyección implementan `IInboxEntry` / `IOutboxEntry`; comentarios apuntan a `InboxClaims` y al consumidor genérico |
| `src/Modules/Identity/Modules.Identity.Infrastructure/Persistence/IdentityDbContext.cs` | Sólo el comentario que nombra `IdentityInboxClaims` (el modelo no cambia) |
| `src/Modules/Identity/Modules.Identity.Infrastructure/Messaging/OrphanUserCleanupWorker.cs` | `Claims` sobre el consumidor genérico en `CurveLease`; `BatchSize` de la base; firmas de `CleanupAsync`/`LogFailure`; comentarios |
| `src/Modules/Identity/Modules.Identity.Infrastructure/Messaging/SessionRevocationWorker.cs` | Igual: `Claims` genérico, firmas de `RevokeAsync`/`LogFailure`, comentarios |
| `tests/Modules/Identity/Modules.Identity.IntegrationTests/SessionRevocationTests.cs` | Prueba nueva de dos réplicas (paso 3); cref de `LeaseFor` a la base |
| `tests/Modules/Identity/Modules.Identity.IntegrationTests/OrphanUserCleanupTests.cs` | Prueba nueva de dos réplicas (paso 4); cref de `LeaseFor` a la base |
| `tests/ArchitectureTests/ArchitectureTests/InboxOutboxConsolidationTests.cs` | Sale Identity de las dos listas; comentarios «Ya migraron Storage, Pipeline, Messaging e Identity» |
| `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` | Evidencia de `SessionRevocationWorker` y `OrphanUserCleanupWorker` apunta al consumidor genérico; clasificación igual |
| `README.md` | Tabla de modos: `CurveLease` lo usan Storage, Pipeline, Messaging e Identity; «a mano», Shopify y Wholesale |

**Borrar:**

| Archivo | Motivo |
|---|---|
| `src/Modules/Identity/Modules.Identity.Infrastructure/Messaging/ClaimedOutboxConsumer.cs` | Reemplazado por la base (incluye el record `ClaimedMessage`) |
| `src/Modules/Identity/Modules.Identity.Infrastructure/Persistence/IdentityInboxClaims.cs` | Reemplazado por `InboxClaims` |

**No cambian:** el cuerpo de las pruebas existentes de `SessionRevocationTests` y `OrphanUserCleanupTests` (sólo las crefs), las
migraciones de Identity (incluida `20261003010629_AddInboxClaims`), `IdentityOutboxWriter`, los `.csproj` y lock files, nada en
`src/BuildingBlocks/`, `docs/estado.md` (se actualiza en `develop` al mergear).

**Conflicto previsto con la rama de Shopify (en paralelo, sin mergear):** las dos listas y sus comentarios en
`InboxOutboxConsolidationTests.cs`, la fila `CurveLease` del README y, si toca, líneas vecinas de `MultiReplicaInventory.cs`. Se
resuelve con la unión de las salidas (ninguna de las dos copias vuelve) y el comentario con todos los módulos migrados.

## 6. Pasos

Un solo bloque, un commit por paso. Los pasos 1 a 4 son caracterización: se escriben **antes** de migrar y deben pasar contra el
código de hoy (su salida es el «antes» del criterio 1). El RED de la rebanada es el del paso 5.

**Paso 1 — Modelo sin cambios pendientes (criterio 1).**
- Prueba: `IdentityDbContextMappingTests.TheModelHasNoChangesPendingAMigration` — con
  `new IdentityDbContextFactory().CreateDbContext([])`, `Assert.False(context.Database.HasPendingModelChanges())`.
- Verde contra el código de hoy. **Si da rojo**, el modelo ya divergía del snapshot antes de esta rama: se para, no se genera
  migración, y se avisa con la diferencia.

**Paso 2 — Las curvas como literales (criterio 1).**
- Prueba: `IdentityWorkerRetryCurveTests.TheWorkersKeepTheirRetryCurves` — construye cada worker sin host (un
  `IServiceScopeFactory` de un `ServiceCollection` vacío, `NullLogger<T>`, y las dependencias que el constructor sólo guarda) y
  afirma `OrphanUserCleanupWorker.Claims.Leases` igual a `[1 min, 5 min, 15 min]` y `SessionRevocationWorker.Claims.Leases` igual a
  `[5 s, 30 s, 5 min]`, escritos como literales (spec 2026-10-02), no leídos de `RetryDelays`.
- Verde contra el código de hoy, y sin tocarla tras migrar.

**Paso 3 — Dos réplicas revocan una vez (criterio 1).**
- Prueba: `SessionRevocationTests.TwoReplicasRevokeOnce` — tenant con dueño, miembro activo con una sesión sembrada
  (`SeedSessionAsync`); el evento de suspensión se inserta con `InsertSuspendedEventAsync` (SQL directo: no toca el timbre, así que
  el worker del host no despierta antes del próximo intervalo). Dos `new SessionRevocationWorker(...)` con el `IQueueDoorbell`, el
  `IServiceScopeFactory` y el `ISessionCache` del host y `NullLogger`; `Task.WhenAll` de sus `TickAsync`. Afirma: la sesión
  revocada, **una sola** auditoría `identity.session.revoked` para esa sesión, la fila del inbox terminada con `attempts = 1`.
- Verde contra el código de hoy.

**Paso 4 — Dos réplicas borran al huérfano una vez (criterio 1).**
- Prueba: `OrphanUserCleanupTests.TwoReplicasDeleteTheOrphanOnce` — miembro sin historia, `RemoveAsync`; enseguida dos
  `new OrphanUserCleanupWorker(...)` sobre los servicios del host y `Task.WhenAll` de sus `TickAsync` (el worker del host puede
  ganar la carrera: es el mismo caso de tres réplicas y las afirmaciones valen igual). Afirma: el usuario borrado, **una sola**
  auditoría `identity.user.deleted`, la fila del inbox de `identity.orphan-user-cleanup` terminada con `attempts = 1`.
- Verde contra el código de hoy.

**Paso 5 — Trinquete de arquitectura (criterio 3). RED.**
- Prueba: `InboxOutboxConsolidationTests`, sacando `"Modules.Identity.Infrastructure/ClaimedOutboxConsumer"` de
  `ModulesKeepingTheirConsumer` y `"src/Modules/Identity/Modules.Identity.Infrastructure/Persistence/IdentityInboxClaims.cs"` de
  `FilesKeepingTheirInboxClaim`. `OnlyModulesNotYetMigratedKeepTheirOwnClaimedOutboxConsumer` y
  `OnlyFilesNotYetMigratedKeepTheirOwnInboxClaim` fallan porque Identity todavía tiene su copia. Evidencia: salida de `dotnet test`
  de ArchitectureTests filtrada por la clase.

**Paso 6 — Migrar Identity (criterios 1 a 4). GREEN.**
- `IdentityInboxMessage : IInboxEntry`, `OutboxRecord : IOutboxEntry`.
- Los dos workers sobre `ClaimedOutboxConsumer<IdentityDbContext, IdentityInboxMessage, OutboxRecord>` en `ClaimMode.CurveLease`
  con su `Consumer`, sus eventos y su `RetryDelays`; `ClaimedMessage<IdentityDbContext, OutboxRecord>` en `CleanupAsync` /
  `RevokeAsync`; `OrphanUserCleanupWorker.BatchSize` desde la base. Borrar `Messaging/ClaimedOutboxConsumer.cs` y
  `Persistence/IdentityInboxClaims.cs`; ajustar comentarios (`IdentityInboxMessage.cs`, `IdentityDbContext.cs`, encabezados de los
  workers que nombran `IdentityInboxClaims` o «compartido en ClaimedOutboxConsumer»).
- Crefs de `LeaseFor` en `SessionRevocationTests` y `OrphanUserCleanupTests` a la base (criterio 2), sin tocar los cuerpos.
- Evidencia de los dos workers en `MultiReplicaInventory.cs`, en el mismo commit, con el formato de la de `HrDocumentReleaseWorker`:
  archivo y línea de `Claims` en cada worker, «ClaimedOutboxConsumer genérico de BuildingBlocks, modo CurveLease (InboxClaims.cs:64,
  ON CONFLICT (consumer, message_id), spec 2026-12-12)»; el huérfano conserva «el borrado además bajo pg_advisory_xact_lock» con su
  línea actual.
- Verde: `InboxOutboxConsolidationTests` y `MultiReplicaInventoryTests` (filtradas), `IdentityDbContextMappingTests`, y la
  integración de Identity filtrada a
  `FullyQualifiedName~SessionRevocationTests|FullyQualifiedName~OrphanUserCleanupTests|FullyQualifiedName~IdentityWorkerRetryCurveTests`
  — todas las de siempre más las nuevas, **sin tocarlas** (criterios 2 y 4).

**Paso 7 — Cierre.**
- `dotnet build` de la solución sin pipe (exit 0; cualquier `CS****` es real).
- `ArchitectureTests` completo (incluido `IdentityLayerTests`) y `Modules.Identity.UnitTests` completo.
- `git diff develop --stat -- '**/Migrations/**'` vacío (criterio 1).
- README (fila `CurveLease` de la tabla de modos), en un commit `docs:`.
- En el comentario de cierre se registra el aviso del gate por `tests/ArchitectureTests/` (criterio 5).
- `git status --short` en el worktree y en el checkout principal.

## 7. Atajos prohibidos

Además de los de `qcode-dev-ai/docs/atajos.md`:

- Dejar `ClaimedOutboxConsumer.cs` o `IdentityInboxClaims.cs` «por si acaso», marcarlos `[Obsolete]` o renombrar la clase para
  esquivar el trinquete.
- Cambiar curvas, consumidores, eventos, `BatchSize`, `ErrorAfterAttempts`, mensajes de log o el modo (`FixedLease`).
- Tocar `BuildingBlocks.Infrastructure.Messaging` o migrar otro módulo, aunque sea «trivial».
- Generar una migración (ni vacía) o renombrar entidades, propiedades o columnas de Identity.
- Modificar el cuerpo de las pruebas existentes de `SessionRevocationTests` y `OrphanUserCleanupTests` para que pasen tras migrar;
  sólo cambian las crefs.
- Mover la marca del inbox fuera del `SaveChanges` y la transacción del efecto, o sacar el advisory lock del huérfano.
- Valores esperados de la prueba del paso 2 leídos de `RetryDelays`, `Leases` de otro lado o `LeaseFor`: literales.
- Hacer `public` lo interno de Identity para que las pruebas lo vean, o sumar `InternalsVisibleTo` nuevos.
- Editar `.cs` con `Set-Content`/`Out-File`.

## 8. Lo que queda al criterio del implementador

- Usar alias `using` para los tipos genéricos cerrados (como Storage) o escribirlos completos.
- Conservar o quitar los `DbSet` `Inbox` y `Outbox` de `IdentityDbContext` si quedan sin uso (`IdentityOutboxWriter` usa `Outbox`;
  si se quita alguno, el paso 1 confirma que el modelo no cambió).
- Cómo se construyen los workers sin host en el paso 2 (qué dependencias van con `null!` o con un doble mínimo), siempre que no se
  ejecute nada de ellas.
- Dónde viven los ayudantes nuevos de las pruebas (en la clase o en `PasswordAuthApiHarness`).
- El texto de los comentarios, de la evidencia y de la línea del README (en español, tuteando).
