# Inbox/outbox genérico 5/11: Wholesale al `ClaimedOutboxConsumer` de BuildingBlocks — diseño

Fecha: 2026-12-13. Rama: `feature/wholesale-claimed-consumer` (base `develop` f7864e89b). Repo: `qep-backend`.
Tarjeta: <https://trello.com/c/9xgueKR8>. Origen: seguimiento de <https://trello.com/c/CmzpFA0e> (merge `9fd07b518`).
Spec base: [`2026-12-12-generic-inbox-outbox-design.md`](2026-12-12-generic-inbox-outbox-design.md) §2 (tabla de diferencias,
fila 6, y «Rebanadas siguientes», punto 5). Esfuerzo S.

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> Qué: Wholesale tiene su copia en Messaging/ClaimedOutboxConsumer.cs más el reclamo del inbox. La usa InvitationNoticeProcessor.
> Semántica: CurveLease, y el mensaje lleva Attempts (la base ya lo trae siempre en ClaimedMessage).
> Arreglo: Pasar a BuildingBlocks.Infrastructure.Messaging (ClaimedOutboxConsumer<…> con ClaimMode.CurveLease, InboxClaims), imitando
> el piloto de Storage. Entidad del inbox → IInboxEntry, proyección → IOutboxEntry. Borrar la copia.

**Criterios de aceptación (de «Hecho cuando»):**

1. Sin cambio de comportamiento ni de esquema (sin migración; `WholesaleDbContextMappingTests.TheModelHasNoChangesPendingAMigration`
   en verde).
2. Se saca Wholesale de `InboxOutboxConsolidationTests` y se actualiza su evidencia en `MultiReplicaInventory`.
3. Integración de Wholesale filtrada a `InvitationNoticeProcessor` (la clase `DistributorWhatsAppNoticeApiTests`), en verde.

**Lo que dice el código (verificado, gana sobre la tarjeta):**

- La copia está donde dice la tarjeta: `src/Modules/Wholesale/Modules.Wholesale.Infrastructure/Messaging/ClaimedOutboxConsumer.cs`,
  con el record `ClaimedMessage` (que ya trae `Attempts`). El reclamo es `WholesaleInboxClaims`, dentro de
  `Persistence/WholesaleInbox.cs`: el único archivo de Wholesale con `ON CONFLICT (consumer, message_id)`.
- Su único usuario es `InvitationNoticeProcessor`: consumidor `wholesale.invitation-whatsapp-notice`, eventos `NoticeEvent`
  (`wholesale.distributor-invitation-notice.v1`, sólo se drena) y `LinkEvent` (`wholesale.distributor-invitation-link.v1`), curva
  5 s, 30 s, 5 min, `ErrorAfterAttempts = 3`. Expone el consumidor como `internal Claims`, que **ninguna prueba usa**; la propiedad
  `Leases` de la copia tampoco la usa nadie.
- `WholesaleInboxMessage` y `WholesaleOutboxMessage` (esta última en `Persistence/WholesaleDbContext.cs`) ya tienen las propiedades
  de `IInboxEntry` e `IOutboxEntry`, y `ConfigureInbox` mapea la clave `(Consumer, MessageId)` y las columnas `consumer`,
  `message_id`, `processed_at`, `claimed_until`, `attempts` que valida `InboxTable`. Implementar las interfaces no cambia el modelo.
- `Modules.Wholesale.Infrastructure.csproj` **ya referencia** `BuildingBlocks.Infrastructure`: no hay referencia nueva ni lock files.
- **Wholesale ya tiene la prueba de «modelo sin cambios pendientes»**
  (`tests/Modules/Wholesale/Modules.Wholesale.UnitTests/WholesaleDbContextMappingTests.cs:156`): no se crea, se corre.
- La base genérica reproduce la copia sin cambiarla: mismo lote LINQ (eventos, sin fila terminada ni reclamo vigente, por
  `OccurredAt`, 20), misma sentencia de curva, en `CurveLease` no hace nada tras una falla, y `MarkProcessedAsync` deja la entidad
  rastreada con `ProcessedAt = Now` para el `SaveChanges` de `FinishAsync`. La firma de `onFailure` (`Action<Exception, TRecord, int?>`)
  es la misma, así que `LogFailure` no cambia. **BuildingBlocks no cambia. No hay decisión abierta.**
- Las pruebas del consumidor viven en `tests/Modules/Wholesale/Modules.Wholesale.IntegrationTests/DistributorWhatsAppNoticeApiTests.cs`,
  con host propio de clase (`NoticeHost`: fakes de conexiones y envío, worker quitado; Wholesale no está en `TestHostPool`). Cubren
  envío, fallo como resultado, generación vieja y aviso viejo, pero **no** dos réplicas ni una excepción que deja el mensaje reclamado
  y vuelve con el mismo `clientId`. Se suman antes de migrar (pasos 1 y 2), como en las rebanadas 1/11 y 2/11.

- **Prototipo:** no aplica.
- **Necesidad:** no aplica (seguimiento de <https://trello.com/c/CmzpFA0e>).
- **Evidencia:** ninguna (refactor interno; no cambia UI ni endpoint).

## 2. Diseño

- **Capa y módulo:** todo en `Modules.Wholesale.Infrastructure` (`Messaging/` y `Persistence/`). La base
  `BuildingBlocks.Infrastructure.Messaging` **no se toca**. Pruebas en `Modules.Wholesale.IntegrationTests`, `Modules.Wholesale.UnitTests`
  (sólo se corre) y `ArchitectureTests`.
- **Patrón:** outbox/inbox transaccional del repo (README § «Outbox e Inbox (ADR 0009)») con el reclamo por consumidor de la base
  genérica en modo `ClaimMode.CurveLease`, el modo que existe para migrar sin cambio de comportamiento (spec base §2, «Decisión»). El
  resultado del aviso y la marca del inbox siguen en el mismo `SaveChanges` (`IWholesaleUnitOfWork`, en `FinishAsync`).
- **Piezas:**
  - `WholesaleInboxMessage : IInboxEntry` (en `Persistence/WholesaleInbox.cs`) y `WholesaleOutboxMessage : IOutboxEntry` (en
    `Persistence/WholesaleDbContext.cs`). Sin tocar propiedades: la proyección conserva `CorrelationId`, `ProcessedAt`, `Attempts` y
    `LastError`, que escribe `WholesaleEventPublisher`.
  - `InvitationNoticeProcessor` usa `ClaimedOutboxConsumer<WholesaleDbContext, WholesaleInboxMessage, WholesaleOutboxMessage>` con
    `new ClaimedOutboxOptions(Consumer, [NoticeEvent, LinkEvent], RetryDelays, ClaimMode.CurveLease)`; `ProcessAsync` y `FinishAsync`
    reciben `ClaimedMessage<WholesaleDbContext, WholesaleOutboxMessage>`. Consumidor, eventos, curva, logs, `ErrorAfterAttempts`,
    `TryRead`, la relectura con `DiscardPendingChanges` (D-4) y el `clientId` = id del mensaje (D-5) no cambian.
  - Se borran `Messaging/ClaimedOutboxConsumer.cs` (con su `ClaimedMessage`) y la clase `WholesaleInboxClaims`.
- **Pruebas que amarran el comportamiento antes de migrar:** dos réplicas que mandan un aviso una sola vez, y un envío que lanza,
  queda reclamado con el lease de la curva (5 s), no vuelve antes y al vencer se reintenta con el mismo `clientId`. Las existentes no
  se tocan.

**Alternativas descartadas:**

- **Camino corto: implementar las interfaces y dejar la copia** (o borrar sólo `WholesaleInboxClaims` y llamar a `InboxClaims` desde
  la copia). No cumple «borrar la copia» ni el criterio 2; deja otra copia viva.
- **Pasar Wholesale a `FixedLease` en esta rama.** Cambia cuándo vuelve un mensaje y la marca pasa a condicional: viola el criterio 1.
  Es la rebanada 11 (convergencia) del spec base.
- **Ajustar la base genérica para Wholesale.** No hace falta (ver §1); tocarla afecta a Storage, Pipeline, Messaging y las rebanadas
  en paralelo.
- **Provocar la falla con un doble de `DistributorInvitationNotices`, `IWholesaleUnitOfWork` u otra clase propia.** Simula una pieza
  interna; el envío (`IWholesaleInvitationNoticeSender`, adaptador a Mensajería en Bootstrapper) es el borde y ya tiene doble en la
  clase (`FakeNoticeSender`).
- **Probar dos réplicas con dos hosts.** Dos instancias del procesador sobre el mismo `IServiceScopeFactory` es lo que hacen
  `HrDocumentReleaseTests.TwoReplicasPurgeOnce` y `QuotationEventsWorkerTests.TwoReplicasApplyAMessageOnce`.
- **Una clase de prueba nueva con su propio host.** Arrancaría otro Postgres y otro host para dos pruebas; `NoticeHost` ya trae los
  fakes y saca el worker.

## 3. Código a imitar

| Pieza | Imitar |
|---|---|
| Procesador sobre el consumidor genérico en `CurveLease` con `Attempts` y `LogFailure` (alias `using` de los tipos cerrados, opciones, `MarkProcessedAsync` + `SaveChanges`) | `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Messaging/QuotationEventsProcessor.cs` (misma curva y `ErrorAfterAttempts`) y el piloto `src/Modules/Storage/Modules.Storage.Infrastructure/HrDocuments/HrDocumentReleaseProcessor.cs` |
| Entidad de inbox y proyección del outbox que implementan los contratos | `src/Modules/Storage/Modules.Storage.Infrastructure/Persistence/StorageInboxMessage.cs` y `StorageOutboxMessage.cs` |
| Prueba de dos réplicas | `tests/Modules/Pipeline/Modules.Pipeline.IntegrationTests/QuotationEventsWorkerTests.cs` (`TwoReplicasApplyAMessageOnce`) |
| Prueba de falla con el lease del primer intento y reintento al vencer | `tests/Modules/Pipeline/Modules.Pipeline.IntegrationTests/QuotationEventsWorkerTests.cs` (`AFailedMessageStaysClaimedForTheFirstLeaseAndIsRetriedWhenItExpires`) y `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/CustomerMediaPurgeTests.cs` (`AFailedDeleteStaysClaimedForTheFirstLeaseAndIsRetriedWhenItExpires`, doble que falla una vez) |
| Doble del envío que lanza una vez | el propio `FakeNoticeSender` de `DistributorWhatsAppNoticeApiTests.cs` (`Answer`, `Hold`: respuesta por tenant) |
| Evidencia en `MultiReplicaInventory` tras migrar | la entrada de `QuotationEventsWorker` en `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; el código manda; commits convencionales con `Session:` y
  `Co-Authored-By:`; comprobar la rama antes de commitear; el `Up` nunca borra datos (aquí **no hay migración**: si
  `HasPendingModelChanges` da `true`, se para y se avisa, no se genera migración); specs y cambios de arquitectura no piden
  aprobación, se registran.
- `CLAUDE.md` § Convenciones del backend: auditoría y outbox en la misma transacción (la marca del inbox sigue en el `SaveChanges` del
  resultado del aviso).
- `CLAUDE.md` § Gotchas generales: `Api.exe` bloquea el build; `dotnet build … | tail` miente el exit code; `dotnet format` no es gate;
  editar `.cs` con la herramienta de edición (las tildes de los comentarios); rutas absolutas del worktree y `Set-Location` en cada
  llamada de PowerShell; `git status --short` también en el checkout principal al terminar.
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador no corre el gate; integración filtrada por nombre; un bloque.
  Workspace `CLAUDE.md` § Presupuesto de pruebas: el RED de compilación no levanta contenedores; nunca dos corridas de integración a la
  vez (`Get-Process testhost, dotnet`); Kiri con `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `.claude/rules/mayorista-compras.md`: el consumidor del aviso vive en Mayorista con inbox propio (`InvitationNoticeProcessor`,
  `wholesale.invitation-whatsapp-notice`); el resultado se aplica sólo a la `generation` vigente (D-3, D-4); **el `clientId` del aviso es
  el id del mensaje del outbox** (D-5): el reintento del paso 2 lo amarra. Logs sin teléfono ni token.
- `.claude/rules/pruebas-y-entorno-local.md`: Wholesale no está en `TestHostPool`; las pruebas nuevas usan el host propio de la clase
  (`NoticeHost`), que ya saca el worker. No se deriva el host con `WithWebHostBuilder`.
- `.claude/rules/build-y-despliegue.md`: la clasificación de `InvitationNoticeWorker` en `MultiReplicaInventory` (`Claimed`) no cambia,
  sólo su evidencia, en el mismo commit; tocar `tests/ArchitectureTests/` dispara el aviso «Requiere autorización del owner» del gate,
  que se registra y no frena.
- `.claude/rules/sql-entre-modulos.md`: no aplica — la base escribe `wholesale.inbox_messages` con el `WholesaleDbContext`.

## 5. Archivos

**Crear:** ninguno.

**Modificar:**

| Archivo | Cambio |
|---|---|
| `src/Modules/Wholesale/Modules.Wholesale.Infrastructure/Persistence/WholesaleInbox.cs` | `WholesaleInboxMessage : IInboxEntry`; se borra `WholesaleInboxClaims`; el comentario apunta a `InboxClaims`. Ningún comentario puede conservar el literal `ON CONFLICT (consumer, message_id)` (lo busca el trinquete) |
| `src/Modules/Wholesale/Modules.Wholesale.Infrastructure/Persistence/WholesaleDbContext.cs` | `WholesaleOutboxMessage : IOutboxEntry`; el comentario de `ConfigureInbox` que nombra `WholesaleInboxClaims` (el modelo no cambia) |
| `src/Modules/Wholesale/Modules.Wholesale.Infrastructure/Messaging/InvitationNoticeProcessor.cs` | Consumidor genérico en `CurveLease`; mismo consumidor, eventos, curva, logs y flujo |
| `tests/Modules/Wholesale/Modules.Wholesale.IntegrationTests/DistributorWhatsAppNoticeApiTests.cs` | Dos pruebas nuevas (pasos 1 y 2) y un modo «lanza una vez» en `FakeNoticeSender`; las existentes no cambian |
| `tests/ArchitectureTests/ArchitectureTests/InboxOutboxConsolidationTests.cs` | Sale Wholesale de las dos listas; los dos comentarios nombran lo ya migrado (Storage, Pipeline, Messaging y Wholesale, más los que hayan mergeado antes) |
| `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` | Evidencia de `InvitationNoticeWorker` apunta al consumidor genérico; clasificación igual |
| `README.md` | Tabla de modos (§ del reclamo por consumidor, fila `CurveLease`, línea ~3404): Wholesale pasa de «a mano» a la base genérica |

**Borrar:**

| Archivo | Motivo |
|---|---|
| `src/Modules/Wholesale/Modules.Wholesale.Infrastructure/Messaging/ClaimedOutboxConsumer.cs` | Reemplazado por la base (incluye el record `ClaimedMessage`) |

**No cambian (caracterización):** las diez pruebas existentes de `DistributorWhatsAppNoticeApiTests`,
`WholesaleDbContextMappingTests` (se corre, no se edita), `InvitationNoticeWorker`, `WholesaleEventPublisher`, ninguna migración de
Wholesale, nada en `src/BuildingBlocks/`, ningún `.csproj` ni lock file.

## 6. Pasos

Un solo bloque, un commit por paso. Los pasos 1 y 2 son caracterización: se escriben **antes** de migrar y deben pasar contra el
código de hoy (su salida literal es el «antes» del criterio 1). El RED de la rebanada es el del paso 3.

**Paso 1 — Dos réplicas mandan un aviso una vez (criterio 1).**
- Prueba: `DistributorWhatsAppNoticeApiTests.TwoReplicasSendANoticeOnce` (en `NoticeHost`): `ArrangeAsync(connections: 1)` e
  `InviteCreatedAsync`; dos `new InvitationNoticeProcessor(scopes, NullLogger<InvitationNoticeProcessor>.Instance)` sobre el
  `IServiceScopeFactory` de `Factory.Services`, `Task.WhenAll` de sus `ProcessBatchAsync`. Afirma: `host.Sender.CallsFor(tenant)` tiene
  un solo envío, el detalle pinta el aviso `Sent`, y la fila de `wholesale.inbox_messages` del consumidor
  `wholesale.invitation-whatsapp-notice` para ese mensaje está terminada con `attempts = 1` (un solo reclamo ganó).
- Corre en verde contra el código de hoy.

**Paso 2 — Un envío que lanza queda reclamado con el lease de la curva y vuelve al vencer con el mismo `clientId` (criterio 1).**
- Doble: `FakeNoticeSender` gana un modo por tenant que anota la llamada y lanza una excepción en el próximo envío (y responde normal
  en los siguientes), al estilo de `Answer`/`Hold`.
- Prueba: `DistributorWhatsAppNoticeApiTests.AThrowingSendStaysClaimedForTheFirstLeaseAndIsRetriedWithTheSameClientId`. Se toma un
  instante antes de la primera pasada (`ProcessNoticesAsync`). Primera pasada: un envío anotado; el aviso del detalle no pasa a `Sent` ni a
  `Failed`; la fila del inbox con `processed_at` nulo, `attempts = 1` y `claimed_until` no más de 5 s después del instante tomado
  (literal `TimeSpan.FromSeconds(5)` más un margen de reloj, no la curva del código). Una segunda pasada inmediata no manda nada (sigue
  un envío y `attempts = 1`). Se vence el reclamo con
  `UPDATE wholesale.inbox_messages SET claimed_until = now() - interval '1 second' WHERE consumer = … AND message_id = …`
  (`WholesaleApiHarness.ExecuteAsync`); la siguiente pasada manda otra vez: dos envíos con el **mismo** `MessageId` (D-5), el detalle
  pinta `Sent` y la fila queda terminada con `attempts = 2`.
- Corre en verde contra el código de hoy.

**Paso 3 — Trinquete de arquitectura (criterio 2). RED.**
- Prueba: `InboxOutboxConsolidationTests`, sacando `"Modules.Wholesale.Infrastructure/ClaimedOutboxConsumer"` de
  `ModulesKeepingTheirConsumer` y `"src/Modules/Wholesale/Modules.Wholesale.Infrastructure/Persistence/WholesaleInbox.cs"` de
  `FilesKeepingTheirInboxClaim`. `OnlyModulesNotYetMigratedKeepTheirOwnClaimedOutboxConsumer` y
  `OnlyFilesNotYetMigratedKeepTheirOwnInboxClaim` fallan porque Wholesale todavía tiene su copia. Evidencia: salida de `dotnet test` de
  ArchitectureTests filtrada por la clase.

**Paso 4 — Migrar Wholesale (criterios 1, 2 y 3). GREEN.**
- `WholesaleInboxMessage : IInboxEntry`, `WholesaleOutboxMessage : IOutboxEntry`.
- `InvitationNoticeProcessor` sobre `ClaimedOutboxConsumer<WholesaleDbContext, WholesaleInboxMessage, WholesaleOutboxMessage>` en
  `ClaimMode.CurveLease`, con `RetryDelays` y `[NoticeEvent, LinkEvent]`; `ProcessAsync` y `FinishAsync` con
  `ClaimedMessage<WholesaleDbContext, WholesaleOutboxMessage>`.
- Borrar `Messaging/ClaimedOutboxConsumer.cs` y `WholesaleInboxClaims`; ajustar comentarios (`WholesaleInbox.cs`,
  `WholesaleDbContext.cs`, el resumen del procesador si nombra la copia).
- En el mismo commit, la evidencia de `InvitationNoticeWorker` en `MultiReplicaInventory.cs`, con el formato de la de
  `QuotationEventsWorker`: archivo y línea del consumidor en `InvitationNoticeProcessor.cs`, «ClaimedOutboxConsumer genérico de
  BuildingBlocks, modo CurveLease (InboxClaims.cs:64, ON CONFLICT (consumer, message_id), spec 2026-12-12); consumidor
  wholesale.invitation-whatsapp-notice».
- Verde: `InboxOutboxConsolidationTests` y `MultiReplicaInventoryTests` (filtradas), `WholesaleDbContextMappingTests` y la integración
  de Wholesale filtrada a `FullyQualifiedName~DistributorWhatsAppNoticeApiTests` (las diez de siempre más las dos nuevas, **sin
  tocarlas**) — criterio 3.

**Paso 5 — Cierre.**
- `dotnet build` de la solución sin pipe (exit 0; cualquier `CS****` es real).
- `ArchitectureTests` completo (incluido `WholesaleLayerTests`) y `Modules.Wholesale.UnitTests` completo.
- `git diff develop --stat -- '**/Migrations/**' '**/*.csproj' '**/packages.lock.json'` vacío (criterio 1).
- README (fila `CurveLease` de la tabla de modos), en un commit `docs:`.
- `git status --short` en el worktree y en el checkout principal.

**Choques con rebanadas en paralelo:** las de Identity, Shopify y las de modo fijo editan las mismas listas de
`InboxOutboxConsolidationTests` (y sus comentarios), y Identity y Shopify la misma celda de la fila `CurveLease` del README. No es una
decisión: la rama que mergee después resuelve conservando todas las salidas.

## 7. Atajos prohibidos

Además de los de `qcode-dev-ai/docs/atajos.md`:

- Dejar `ClaimedOutboxConsumer.cs` o `WholesaleInboxClaims` «por si acaso», o marcarlos `[Obsolete]`.
- Cambiar la curva (5 s, 30 s, 5 min), el consumidor, los eventos (también dejar de drenar `NoticeEvent`), `BatchSize`,
  `ErrorAfterAttempts` o el modo (`FixedLease`).
- Tocar `DiscardPendingChanges`, la regla de `generation` o el `clientId` = id del mensaje.
- Tocar `BuildingBlocks.Infrastructure.Messaging` o migrar otro módulo, aunque sea «trivial».
- Generar una migración (ni vacía) o renombrar entidades, propiedades o columnas de Wholesale.
- Modificar las pruebas existentes de `DistributorWhatsAppNoticeApiTests` para que pasen tras migrar.
- Provocar la falla con un doble de una clase propia que no sea el borde del envío (`IWholesaleInvitationNoticeSender`).
- Crear otra clase de prueba con host propio, o derivar `NoticeHost` con `WithWebHostBuilder`.
- Valores esperados de lease calculados con `RetryDelays` o `LeaseFor`: literales.
- Editar `.cs` con `Set-Content`/`Out-File`.

## 8. Lo que queda al criterio del implementador

- Si el consumidor queda como la propiedad `internal Claims` de hoy o como campo privado (como Storage y Pipeline): ninguna prueba la
  usa.
- Usar alias `using` para los tipos genéricos cerrados, como Pipeline y Storage.
- Conservar o quitar el `DbSet` `Inbox` de `WholesaleDbContext` si queda sin uso (quitarlo no cambia el modelo porque `ConfigureInbox`
  mapea la entidad; si se quita, `TheModelHasNoChangesPendingAMigration` lo confirma). `Outbox` se queda: lo usa
  `WholesaleEventPublisher`.
- El nombre y la forma del modo «lanza una vez» de `FakeNoticeSender`, los ayudantes de lectura del inbox en la clase de prueba y el
  margen de reloj exacto del paso 2.
- El texto de los comentarios, de la evidencia y de la línea del README (en español, tuteando).
