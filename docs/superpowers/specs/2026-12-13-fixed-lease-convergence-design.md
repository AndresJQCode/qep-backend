# Inbox/outbox genérico 11/11: converger `CurveLease` → `FixedLease` y quitar `CurveLease` — diseño

Fecha: 2026-12-13. Rama: `feature/fixed-lease-convergence` (base `develop` 32a0e5a37). Repo: `qep-backend`.
Tarjeta: <https://trello.com/c/rBWESCcE>. Origen: seguimiento de <https://trello.com/c/CmzpFA0e> (merge `9fd07b518`).
Spec base: [`2026-12-12-generic-inbox-outbox-design.md`](2026-12-12-generic-inbox-outbox-design.md) §2 («Decisión — cuál se
conserva» y «Rebanadas siguientes», punto 11).

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> Qué: la base dejó dos modos: FixedLease (canónico; lease de 2 min separado de la espera del reintento, marca condicional que
> impide contar un mensaje dos veces si el reclamo vence a mitad de camino) y CurveLease (la curva es el lease; se conserva sólo
> para migrar sin cambiar comportamiento). Usan CurveLease: Storage, Pipeline, Messaging, Shopify, Identity y Wholesale.
> Arreglo: por módulo, pasar de CurveLease a FixedLease. SÍ cambia comportamiento, y se registra: cuándo vuelve un mensaje tras
> una falla, y quien llama debe abrir transacción para la marca condicional. Pruebas que fijan el comportamiento actual (p. ej.
> AnR2FailureIsRetriedWithItsClaim de Storage) se ajustan con motivo. Cuando no quede ningún usuario, quitar ClaimMode.CurveLease
> de la base.

**Criterios de aceptación (copiados de «Hecho cuando»):**

1. Cada módulo con `FixedLease` y su integración filtrada en verde, incluida la prueba de dos réplicas si existe.
2. `CurveLease` borrado de la base y de `InboxOutboxConsolidationTests`.
3. Aviso del gate por `tests/ArchitectureTests/`: se registra, no frena.

Prototipo: no aplica
Necesidad: no aplica
Evidencia: ninguna (no cambia ningún contrato HTTP ni pantalla; el cambio se ve en el inbox y lo amarran pruebas de integración)

**Dependencia verificada en el código (2026-12-13):** los nueve consumidores en `CurveLease` ya usan el
`ClaimedOutboxConsumer<TContext, TInbox, TRecord>` de `BuildingBlocks.Infrastructure.Messaging` (ninguno conserva copia:
`InboxOutboxConsolidationTests.ModulesKeepingTheirConsumer` sólo lista a Wms). Los usos de `ClaimMode.CurveLease` en `src/` son
exactamente estos:

| Módulo | Consumidor | Archivo |
| --- | --- | --- |
| Identity | `OrphanUserCleanupWorker`, `SessionRevocationWorker` | `src/Modules/Identity/Modules.Identity.Infrastructure/Messaging/` |
| Messaging | `CustomerMediaPurgeProcessor` | `src/Modules/Messaging/Modules.Messaging.Infrastructure/CustomerDeletion/` |
| Messaging | `CoexistenceEventsProcessor` | `src/Modules/Messaging/Modules.Messaging.Infrastructure/HistorySync/` |
| Pipeline | `QuotationEventsProcessor` | `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Messaging/` |
| Shopify | `CitySynonymEventsProcessor`, `QuotationOrderEventsProcessor` | `src/Modules/Shopify/Modules.Shopify.Infrastructure/Messaging/` |
| Storage | `HrDocumentReleaseProcessor` | `src/Modules/Storage/Modules.Storage.Infrastructure/HrDocuments/` |
| Wholesale | `InvitationNoticeProcessor` | `src/Modules/Wholesale/Modules.Wholesale.Infrastructure/Messaging/` |

Ya están en `FixedLease`: `WholesaleOrderEventsProcessor`, `WmsInboundEventsProcessor` (Purchases) y
`QuotationsWmsEventsProcessor` (Quotations).

### El cambio de comportamiento que se registra

Medido sobre `ClaimedOutboxConsumer.cs` (`ClaimCurve`, el `catch` de `ProcessBatchAsync`, `MarkProcessedAsync`):

| | Hoy (`CurveLease`) | Después (`FixedLease`) |
| --- | --- | --- |
| Reclamo mientras se procesa | `curva[n]`: el primero dura **5 s** | **2 min** (`ClaimedOutboxOptions.DefaultClaimLease`) |
| Tras una falla | vuelve cuando vence el reclamo, contado **desde el reclamo** | `ScheduleRetryAsync` lo reprograma a `curva[n]` contado **desde la falla**; si esa escritura falla, vuelve a los 2 min |
| Marca de terminado | la entidad rastreada con `ProcessedAt = ahora`, se guarda con el `SaveChanges` de quien llama | `UPDATE … WHERE processed_at IS NULL` inmediato, **exige la transacción de quien llama** (sin ella lanza antes de escribir) |
| Reclamo vencido a mitad y otra réplica ya terminó | la segunda réplica pisa `processed_at` y su efecto **también se confirma** (el mensaje cuenta dos veces) | la marca lanza, la transacción entera se deshace y el `onFailure` lo cuenta como intento fallido |

La curva (5 s, 30 s, 5 min) y los intentos no cambian, así que las pruebas que miden la espera tras la primera falla siguen
viendo ~5 s. Lo que cambia de verdad es el reclamo durante el proceso (5 s → 2 min: un borrado en R2 o un envío de WhatsApp de más
de 5 s ya no deja que otra réplica tome el mismo mensaje) y la marca condicional.

## 2. Diseño

**Capa:** `Infrastructure` de cada módulo (los procesadores) y `BuildingBlocks.Infrastructure.Messaging` (la base). Ningún
`Domain`, `Application` ni contrato HTTP cambia, salvo un método de `IHrDocumentPurgeStore` (interno de Storage Infrastructure).
Sin migración: el inbox ya tiene `claimed_until` y `attempts`.

**Patrón:** outbox/inbox transaccional del repo (README § «Outbox e Inbox»), con el `ClaimedOutboxConsumer` genérico en su
semántica canónica, la de `QuotationsWmsEventsProcessor` y `WholesaleOrderEventsProcessor`: el reclamo se commitea solo; desde ahí
el efecto, la marca condicional y el `SaveChanges` van en **una** transacción que se confirma al final (sin `Commit`, el `Dispose`
la deshace). Los efectos que no son de la base (R2, WhatsApp, Valkey) van **fuera** de esa transacción, como ya hace Purchases con
`CopyPendingImagesAsync` (`.claude/rules/mayorista-compras.md`): nunca se sostiene una transacción abierta durante una llamada
externa.

### Cómo abre la transacción cada consumidor

Regla: si el procesador ya toma el unit of work del módulo **y** su puerto ya expone `BeginTransactionAsync`, se usa ese (como
Purchases y Quotations). Si no, se abre sobre `message.DbContext.Database` dentro del procesador, que vive en Infrastructure,
como ya hacen `CoexistenceEventsProcessor` y `OrphanUserCleanupWorker`. El `DbContext` del mensaje y el del unit of work son la
misma instancia: los dos salen del scope del mensaje (`ClaimedMessage.Services`), así que el `SaveChanges` del unit of work entra
en la transacción. **No se agrega `BeginTransactionAsync` a ningún puerto de Application** (ver alternativas descartadas).

| Consumidor | Transacción | Efectos fuera de la base | Si el reclamo vence a mitad (otra réplica ya terminó) |
| --- | --- | --- | --- |
| `CoexistenceEventsProcessor` | ya la abre sobre `message.DbContext.Database`: **sin cambio**, sólo el modo | ninguno | la marca lanza; el `INSERT … ON CONFLICT (connection_id) DO NOTHING` se deshace; queda la fila de la ganadora |
| `CustomerMediaPurgeProcessor` | nueva, sobre `message.DbContext.Database`, **después** del bucle de borrados, sólo alrededor de marca + `MessagingSaveChanges.SaveAsync` | `IMessagingMediaStore.DeleteAsync` (R2), idempotente | los borrados ya pasaron y son idempotentes; la marca lanza y no hay nada más que deshacer |
| `CitySynonymEventsProcessor` | ya la abre con `IShopifyUnitOfWork.BeginTransactionAsync`: **sin cambio**, sólo el modo | ninguno | la marca lanza; los trabajos sembrados se deshacen |
| `QuotationOrderEventsProcessor` | nueva, `IShopifyUnitOfWork.BeginTransactionAsync` al inicio (calco de `CitySynonymEventsProcessor`, mismo módulo), commit tras el `SaveChanges` | ninguno: encola la fila en `shopify.order_pushes`, el envío a Shopify lo hace otro worker | la marca lanza; el encolado se deshace |
| `QuotationEventsProcessor` | nueva, `message.DbContext.Database.BeginTransactionAsync` al inicio (`IPipelineUnitOfWork` no expone transacción) | ninguno | la marca lanza; negocio, historial y auditoría se deshacen |
| `HrDocumentReleaseProcessor` | payload malformado: nueva, sobre `message.DbContext.Database`. Purga: la abre `IHrDocumentPurgeStore` (ya la abre `LockAsync` en cada archivo; la lista vacía necesita `BeginAsync`, nuevo) | `IObjectStorage.DeleteAsync` (R2), idempotente, bajo `FOR UPDATE` de la fila | cada archivo va bajo `FOR UPDATE`: la perdedora espera, relee el archivo `Purged` y lo salta; su marca lanza y deshace sólo la transacción del último archivo |
| `InvitationNoticeProcessor` | nueva, `IWholesaleUnitOfWork.BeginTransactionAsync` en `FinishAsync` (marca + `SaveChanges` + commit), **después** del envío | `IWholesaleInvitationNoticeSender.SendAsync` (WhatsApp) con el id del mensaje como `clientId` | el reenvío lleva el mismo `clientId` (D-5); la marca lanza y el `RecordAsync` de la perdedora se deshace |
| `SessionRevocationWorker` | nueva, `message.DbContext.Database.BeginTransactionAsync` al inicio (calco de `OrphanUserCleanupWorker`, mismo módulo); el segundo `RemoveAsync` de la caché va **después** del commit | `ISessionCache.RemoveAsync` (Valkey), antes y después del guardado | la marca lanza; revocaciones y auditoría se deshacen (las de la ganadora ya están) |
| `OrphanUserCleanupWorker` | hoy la abre sólo si el usuario existe; pasa a abrirla **siempre** (el `pg_advisory_xact_lock` sigue sólo con usuario) | `IUserReferencePurger` de otros módulos (cada uno commitea lo suyo, idempotente) y `ISessionCache` | la marca lanza; el borrado del usuario y la auditoría se deshacen |

**Hallazgo que obliga a tocar Pipeline fuera del procesador:** `PipelineProvisioner.EnsureAsync`
(`src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Persistence/PipelineProvisioner.cs:25`) abre **su propia** transacción con
`dbContext.Database.BeginTransactionAsync`. `QuotationEventApplier` lo llama en los cuatro eventos, y con la transacción del
procesador abierta EF lanza `InvalidOperationException` (la conexión ya está en una transacción). Se cambia a reusar la del llamador
si existe, como `ReferenceLock.SaveHoldingAsync` (`src/BuildingBlocks/BuildingBlocks.Infrastructure/ReferenceLock.cs`,
`CurrentTransaction is not null`) y `AutomationsUnitOfWork`: abre y confirma la suya sólo si no hay una. El `INSERT … ON CONFLICT
(tenant_id) DO NOTHING` no aborta la transacción en un choque, así que es seguro dentro de la del procesador. Consecuencia
registrada: un embudo aprovisionado por un mensaje que falla se deshace con él y se vuelve a aprovisionar en el reintento.

**Verificado sin cambio:** `ShopifyUnitOfWork.SaveChangesAsync` y `WholesaleUnitOfWork.SaveChangesAsync` pasan por
`ReferenceLock.SaveHoldingAsync`, que reusa la transacción actual; `ShopifyUnitOfWork` traduce y relanza los `23505` (no sigue tras
una sentencia fallida, que en Postgres abortaría la transacción entera); `CitySynonymEventsProcessor` y
`CoexistenceEventsProcessor` ya corren en transacción.

### La base, cuando no queda ningún usuario

`ClaimMode` se **borra entero** (el archivo `ClaimMode.cs`), junto con `ClaimedOutboxOptions.Mode` y su parámetro `mode`. Un enum
de un solo valor es una perilla que nadie puede elegir y una invitación a volver a meter `CurveLease`. Firmas finales:

```csharp
// BuildingBlocks.Infrastructure.Messaging
public sealed record ClaimedOutboxOptions
{
    public static readonly TimeSpan DefaultClaimLease = TimeSpan.FromMinutes(2);
    public ClaimedOutboxOptions(
        string consumer, IReadOnlyList<string> eventNames, IReadOnlyList<TimeSpan> retryCurve, TimeSpan? claimLease = null);
    public string Consumer { get; }
    public IReadOnlyList<string> EventNames { get; }
    public IReadOnlyList<TimeSpan> RetryCurve { get; }   // espera tras la falla número n: curva[min(n, largo) - 1]
    public TimeSpan ClaimLease { get; }                  // reclamo mientras se procesa
}

public sealed class ClaimedOutboxConsumer<TContext, TInbox, TRecord>(IServiceScopeFactory scopeFactory, ClaimedOutboxOptions options)
{
    public const int BatchSize = 20;
    public IReadOnlyList<TimeSpan> Leases { get; }       // la curva (lo leen IdentityWorkerRetryCurveTests y las de Identity)
    public TimeSpan LeaseFor(int attempt);
    public Task<bool> ProcessBatchAsync(
        Func<ClaimedMessage<TContext, TRecord>, CancellationToken, Task> process,
        Action<Exception, TRecord, int?> onFailure,
        CancellationToken cancellationToken);           // reclama con [ClaimLease]; tras una falla contada, ScheduleRetryAsync
    public Task MarkProcessedAsync(ClaimedMessage<TContext, TRecord> message, CancellationToken cancellationToken); // siempre condicional
    public Task ScheduleRetryAsync(ClaimedMessage<TContext, TRecord> message, CancellationToken cancellationToken);  // sin chequeo de modo
}
```

`InboxClaims` no cambia (`TryClaimAsync` sigue recibiendo una curva: Wms, Notifications y Buyers la usan directo).

### Storage: `IHrDocumentPurgeStore.BeginAsync`

```csharp
internal interface IHrDocumentPurgeStore
{
    /// <summary>Abre la transacción si no hay una; LockAsync la reusa y SaveAsync o AbandonAsync la cierran.</summary>
    Task BeginAsync(CancellationToken ct);
    Task<FileResource?> LockAsync(Guid tenantId, FileResourceId id, CancellationToken ct);
    Task SaveAsync(CancellationToken ct);
    Task AbandonAsync();
}
```

`HrDocumentPurgeStore.LockAsync` pasa a llamar `BeginAsync` (hoy abre la transacción en línea). `HrDocumentPurge.PurgeAsync` con la
lista vacía hace `BeginAsync` → `markProcessed()` → `SaveAsync`. Con archivos no cambia: verificado que, al llamar
`markProcessed()` en el último índice, siempre hay una transacción abierta por el `LockAsync` de ese archivo (también si el archivo
se salta, y tras la marca confirmada `PurgeOneAsync` vuelve a llamar `LockAsync`). `HrDocumentOrphanSweep` pasa un `markProcessed`
vacío y no cambia.

### Alternativas descartadas

- **Camino corto: dejar `CurveLease` y sólo cambiar el valor por defecto.** No cumple el criterio 2 y deja dos semánticas vivas.
- **Camino corto: el procesador marca y guarda sin transacción explícita confiando en el `SaveChanges`.** La marca condicional es
  un `UPDATE` inmediato: sin transacción se commitea sola aunque el efecto falle después. Por eso la base lanza.
- **Agregar `BeginTransactionAsync` a `IPipelineUnitOfWork`, `IIdentityUnitOfWork` e `IStorageUnitOfWork`.** Ensancha tres puertos de
  Application por algo que sólo necesita el procesador de Infrastructure, que ya tiene el `DbContext` del mensaje
  (`CoexistenceEventsProcessor`, `OrphanUserCleanupWorker` lo hacen así).
- **Abrir la transacción alrededor del envío de WhatsApp o del borrado en R2.** Sostiene candados y una conexión durante una llamada
  externa; tampoco la deshace. Va sólo alrededor de marca + guardado.
- **Que la marca de `HrDocumentReleaseProcessor` abra su propia transacción.** Separaría la marca del guardado del último archivo:
  un mensaje terminado podría quedar con su último archivo sin confirmar.
- **Conservar `ClaimMode` con un solo valor.** Perilla muerta; ver arriba.
- **Una rama por módulo.** La tarjeta lo permite, pero el cambio de la base (bloque 3) necesita a los nueve migrados; un lote de tres
  bloques en una rama da un solo gate (`CLAUDE.md` § «Ejecución de planes: por bloques»).

### Decisiones registradas (sin pedir aprobación, CLAUDE.md «Specs, planes y contratos no piden aprobación»)

- Cambio de comportamiento: la tabla de §1, por consumidor.
- `ClaimMode` se borra entero, no sólo su valor `CurveLease`.
- `PipelineProvisioner` reusa la transacción del llamador.
- `IHrDocumentPurgeStore` gana `BeginAsync`.
- Pruebas que cambian de nombre o de comentario por el cambio (paso a paso en §6).

## 3. Código a imitar

| Pieza | Imitar |
| --- | --- |
| Procesador `FixedLease` con transacción del unit of work, marca, guardado y commit | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Messaging/QuotationsWmsEventsProcessor.cs` (`ProcessAsync`) |
| Efecto externo después del commit | `src/Modules/Purchases/Modules.Purchases.Infrastructure/Messaging/WholesaleOrderEventsProcessor.cs` (`CopyPendingImagesAsync`) |
| Transacción sobre `message.DbContext.Database` en el procesador | `src/Modules/Messaging/Modules.Messaging.Infrastructure/HistorySync/CoexistenceEventsProcessor.cs` |
| Reusar la transacción del llamador si existe | `src/BuildingBlocks/BuildingBlocks.Infrastructure/ReferenceLock.cs` (`SaveHoldingAsync`) |
| Prueba «el reclamo dura 2 min mientras procesa» y «otra réplica lo terminó a mitad: se deshace el efecto» | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/WmsOrderPackedConsumerTests.cs` (`Interference`, `AFailedPackedEventWaitsForTheRetryCurveAndIsAppliedWhenItsClaimExpires`, `APackedEventFinishedByAnotherReplicaMidwayRollsBackItsEffect`) |
| Pruebas de la base sin modo | `tests/Modules/Storage/Modules.Storage.IntegrationTests/GenericClaimedOutboxConsumerTests.cs` (las `InFixedLeaseMode…` de hoy) |
| Trinquete de arquitectura por reflexión | `tests/ArchitectureTests/ArchitectureTests/InboxOutboxConsolidationTests.cs` (`BuildingBlocksInfrastructureReferencesNoModule`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` (repo): TDD con RED y GREEN literales; «No inventar»; «La autoridad es el código»; commits conventional con
  `Session:` y `Co-Authored-By:`; el implementador **no** corre `.\scripts\test-feature.ps1` (lo corre quien cierra la rama);
  integración filtrada por nombre de prueba mientras se itera, clase completa una vez por bloque; nunca dos corridas de
  integración a la vez; motor Kiri (`-e DOCKER_HOST=npipe://./pipe/kiri` en corridas a mano).
- `CLAUDE.md` § «Gotchas generales»: editar los `.cs` con la herramienta de edición, nunca con `Set-Content`/`Out-File`;
  `dotnet build … | tail` miente el exit code; `Api.exe` bloquea las pruebas de integración; el subagente trabaja con rutas
  absolutas del worktree y `git status --short` también en el checkout principal.
- `CLAUDE.md` «Specs, planes y contratos no piden aprobación»: el aviso por `tests/ArchitectureTests/` (`InboxOutboxConsolidationTests`,
  `MultiReplicaInventory`) se nombra en el cierre, no frena.
- `.claude/rules/pruebas-y-entorno-local.md`: los hosts del pool (`RentAsync()`, Pipeline, Messaging, Shopify, Quotations…) arrancan
  **sin workers**; una prueba que deriva el host (`WithWebHostBuilder`) se queda con host propio y un comentario de una línea.
- `.claude/rules/infra-valkey-sesiones.md`: todo camino que revoque o borre sesiones llama `RemoveAsync` antes **y después** del
  guardado; el de después va tras el commit (`SessionRevocationWorker`, `OrphanUserCleanupWorker`, amarrado por `CachedSessionTests`).
- `.claude/rules/tenancy-y-servicios.md`: el purgador de `OrphanUserCleanupWorker` nunca toma el lock de ciclo de vida; el worker
  evalúa a cada usuario una vez por baja; reintentos sin abandono.
- `.claude/rules/rrhh.md`: un `HrDocument` sólo pasa a `Deleted` por la marca de `HrDocumentPurge`; nada de esta tarjeta lo cambia.
- `.claude/rules/mayorista-compras.md`: la semántica de Purchases (curva tras `RetryLater`, foto después del commit) y el consumidor
  `wholesale.invitation-whatsapp-notice` (resultado sólo a la `generation` vigente, `clientId` = id del mensaje).
- `.claude/rules/sql-entre-modulos.md`: no aplica; ningún adaptador lee columnas de otro módulo en este cambio.
- `docs/glosario.md`: no define términos del inbox; se usan los nombres del código (`reclamo`, `marca`, `ClaimLease`, `RetryCurve`).

## 5. Archivos

**Base (bloque 3):**

| Archivo | Responsabilidad |
| --- | --- |
| `src/BuildingBlocks/BuildingBlocks.Infrastructure/Messaging/ClaimMode.cs` | **Se borra** |
| `src/BuildingBlocks/BuildingBlocks.Infrastructure/Messaging/ClaimedOutboxOptions.cs` | Sin `Mode` ni parámetro `mode`; doc de `ClaimLease` y `RetryCurve` sin modos |
| `src/BuildingBlocks/BuildingBlocks.Infrastructure/Messaging/ClaimedOutboxConsumer.cs` | Una sola semántica: reclamo `[ClaimLease]`, `ScheduleRetryAsync` tras la falla, marca condicional; sin ramas por modo |
| `src/Modules/Purchases/Modules.Purchases.Infrastructure/Messaging/WholesaleOrderEventsProcessor.cs` | Quita el argumento `ClaimMode.FixedLease` |
| `src/Modules/Purchases/Modules.Purchases.Infrastructure/Messaging/WmsInboundEventsProcessor.cs` | Quita el argumento `ClaimMode.FixedLease` |
| `src/Modules/Quotations/Modules.Quotations.Infrastructure/Messaging/QuotationsWmsEventsProcessor.cs` | Quita el argumento y el `<see cref="ClaimMode.FixedLease"/>` del summary |
| `tests/Modules/Storage/Modules.Storage.IntegrationTests/GenericClaimedOutboxConsumerTests.cs` | Borra las tres pruebas de `CurveLease`; las demás sin modo; `AFullBatchReportsThatThereIsMore` marca dentro de una transacción |
| `tests/Bootstrapper/Bootstrapper.UnitTests/Messaging/InboxClaimsCurveTests.cs` | Construye `ClaimedOutboxOptions` sin modo |
| `tests/ArchitectureTests/ArchitectureTests/InboxOutboxConsolidationTests.cs` | Prueba nueva: la base tiene una sola semántica (sin `ClaimMode`, sin `ClaimedOutboxOptions.Mode`) |
| `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` | Evidencia de los nueve consumidores: «reclamo fijo de 2 min, marca condicional dentro de la transacción del procesador» y línea vigente; Purchases y Quotations sin «modo» |
| `README.md` | Sección del reclamo por consumidor: una sola fila (sin `CurveLease`), lista de usuarios completa; el párrafo de `storage.hr-document-release` dice «espera de la curva tras la falla» |

**Messaging (bloque 1):**

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Messaging/Modules.Messaging.Infrastructure/HistorySync/CoexistenceEventsProcessor.cs` | `FixedLease` |
| `src/Modules/Messaging/Modules.Messaging.Infrastructure/CustomerDeletion/CustomerMediaPurgeProcessor.cs` | `FixedLease`; transacción alrededor de marca + guardado tras los borrados; summary con la espera de la curva |
| `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/CoexistenceEventsTests.cs` | Pruebas nuevas del reclamo de 2 min y de la réplica que terminó a mitad |
| `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/CustomerMediaPurgeTests.cs` | Prueba nueva del reclamo de 2 min; `AFailedDeleteStaysClaimedForTheFirstLeaseAndIsRetriedWhenItExpires` se renombra y se corrige su comentario |

**Shopify (bloque 1):**

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Shopify/Modules.Shopify.Infrastructure/Messaging/CitySynonymEventsProcessor.cs` | `FixedLease` |
| `src/Modules/Shopify/Modules.Shopify.Infrastructure/Messaging/QuotationOrderEventsProcessor.cs` | `FixedLease`; transacción con `IShopifyUnitOfWork.BeginTransactionAsync` |
| `tests/Modules/Shopify/Modules.Shopify.IntegrationTests/ShopifyCityCorrectionFlowTests.cs` | Pruebas nuevas del reclamo de 2 min y de la réplica que terminó a mitad; comentario de la espera tras la falla |
| `tests/Modules/Shopify/Modules.Shopify.IntegrationTests/ShopifyDeliveryEditPushTests.cs` | Prueba nueva del reclamo de 2 min de `QuotationOrderEventsProcessor` |

**Pipeline (bloque 1):**

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Persistence/PipelineProvisioner.cs` | Reusa la transacción del llamador; abre y confirma la suya sólo si no hay una |
| `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Messaging/QuotationEventsProcessor.cs` | `FixedLease`; transacción sobre `message.DbContext.Database` |
| `tests/Modules/Pipeline/Modules.Pipeline.IntegrationTests/PipelinePersistenceTests.cs` | Prueba nueva del aprovisionamiento dentro de la transacción del llamador |
| `tests/Modules/Pipeline/Modules.Pipeline.IntegrationTests/QuotationEventsWorkerTests.cs` | Pruebas nuevas (reclamo de 2 min, réplica a mitad); `AFailedMessageStaysClaimedForTheFirstLeaseAndIsRetriedWhenItExpires` se renombra y se corrige su comentario |

**Storage (bloque 2):**

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Storage/Modules.Storage.Infrastructure/HrDocuments/HrDocumentPurgeStore.cs` | `BeginAsync` en la interfaz y la implementación; `LockAsync` lo usa |
| `src/Modules/Storage/Modules.Storage.Infrastructure/HrDocuments/HrDocumentPurge.cs` | Lista vacía: `BeginAsync` antes de marcar; summary «vuelve tras la espera de la curva» |
| `src/Modules/Storage/Modules.Storage.Infrastructure/HrDocuments/HrDocumentReleaseProcessor.cs` | `FixedLease`; transacción en el camino del payload malformado; summary |
| `tests/Modules/Storage/Modules.Storage.UnitTests/HrDocumentPurgeTests.cs` | `InMemoryPurgeStore` implementa `BeginAsync` y registra si había transacción al marcar; prueba nueva |
| `tests/Modules/Storage/Modules.Storage.IntegrationTests/HrDocumentReleaseTests.cs` | Pruebas nuevas (reclamo de 2 min, malformado); `AnR2FailureIsRetriedWithItsClaim` se ajusta con motivo |

**Wholesale (bloque 2):**

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Wholesale/Modules.Wholesale.Infrastructure/Messaging/InvitationNoticeProcessor.cs` | `FixedLease`; transacción en `FinishAsync`; summary con la espera de la curva |
| `tests/Modules/Wholesale/Modules.Wholesale.IntegrationTests/DistributorWhatsAppNoticeApiTests.cs` | Prueba nueva del reclamo de 2 min; `AThrowingSendStaysClaimedForTheFirstLeaseAndIsRetriedWithTheSameClientId` se renombra |

**Identity (bloque 2):**

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Identity/Modules.Identity.Infrastructure/Messaging/SessionRevocationWorker.cs` | `FixedLease`; transacción; segundo `RemoveAsync` tras el commit; comentario de cabecera |
| `src/Modules/Identity/Modules.Identity.Infrastructure/Messaging/OrphanUserCleanupWorker.cs` | `FixedLease`; transacción siempre (candado sólo con usuario); comentario de cabecera |
| `tests/Modules/Identity/Modules.Identity.IntegrationTests/SessionRevocationTests.cs` | Pruebas nuevas (reclamo de 2 min, réplica a mitad) |
| `tests/Modules/Identity/Modules.Identity.IntegrationTests/OrphanUserCleanupTests.cs` | Pruebas nuevas (reclamo de 2 min, mensaje de un usuario que ya no existe) |

## 6. Pasos

Convención de las pruebas nuevas «el reclamo dura 2 min»: un doble que la clase ya usa (o un decorador del unit of work, como
`InterferingUnitOfWork` de Quotations) lee `claimed_until` de la fila del inbox desde su propia conexión **mientras** el mensaje se
procesa, y la prueba afirma `>= startedAt + 2 min - 1 s`. En `CurveLease` da ~5 s: falla. Las de «otra réplica lo terminó a mitad»
marcan la fila `processed_at = now()` desde otra conexión en ese mismo punto y afirman que el efecto del procesador no quedó y que
`onFailure` contó el intento (fila con `attempts = 1`, terminada por la «otra»). En `CurveLease` el efecto queda: falla. Las que
derivan el host van con host propio (regla del pool).

Además, al pasar un consumidor sin transacción a `FixedLease`, sus pruebas existentes fallan con
`The fixed lease mark needs the caller's transaction` (o, en Pipeline, con la transacción anidada del aprovisionador): esa salida
se pega como RED del cambio de transacción.

### Bloque 1 — Messaging, Shopify y Pipeline

1. **Coexistencia.** RED: `CoexistenceEventsTests.TheClaimLastsTheFixedLeaseWhileTheEventIsApplied` (afirma el reclamo de 2 min) y
   `CoexistenceEventsTests.AnEventFinishedByAnotherReplicaMidwayLeavesNoSync` (sin fila en `messaging.history_syncs` de la
   perdedora; la marca lanzó). GREEN: `ClaimMode.FixedLease` en `CoexistenceEventsProcessor`.
2. **Purga de medios del cliente.** RED: `CustomerMediaPurgeTests.TheClaimLastsTheFixedLeaseWhileTheKeysAreDeleted` (el doble del
   bucket lee el reclamo en `DeleteAsync`). GREEN: `FixedLease`; las pruebas existentes quedan rojas sin transacción (pegar la
   salida) y se abre `await using var transaction = await message.DbContext.Database.BeginTransactionAsync(ct)` después del bucle,
   marca, `MessagingSaveChanges.SaveAsync`, `CommitAsync`. Renombrar
   `AFailedDeleteStaysClaimedForTheFirstLeaseAndIsRetriedWhenItExpires` → `AFailedDeleteWaitsForTheRetryCurveAndIsRetriedWhenItExpires`
   y su comentario a «5 s de la curva desde la falla» (motivo: la duración ya no es la del reclamo).
3. **Sinónimos de ciudad (Shopify).** RED: `ShopifyCityCorrectionFlowTests.TheClaimLastsTheFixedLeaseWhileACitySynonymEventIsApplied`
   y `ShopifyCityCorrectionFlowTests.ACitySynonymEventFinishedByAnotherReplicaMidwaySeedsNoJob` (cero filas nuevas en
   `shopify.city_correction_jobs`). GREEN: `FixedLease` en `CitySynonymEventsProcessor`. Corregir el comentario de la espera tras la
   falla de la prueba que hoy mide `claimed_until` (la `InRange` de 4 s a 15 s sigue valiendo).
4. **Cambio de destinatario (Shopify).** RED: `ShopifyDeliveryEditPushTests.TheClaimLastsTheFixedLeaseWhileAShippingPartyChangeIsQueued`.
   GREEN: `FixedLease`; las pruebas existentes de `QuotationOrderEventsProcessor` (`ShopifyDeliveryEditPushTests`,
   `ShopifyTenantDeletionIntakeTests`) quedan rojas sin transacción (pegar) y se abre `IShopifyUnitOfWork.BeginTransactionAsync` al
   inicio de `ProcessAsync`, con `CommitAsync` tras el `SaveChangesAsync`.
5. **Aprovisionador de Pipeline.** RED: `PipelinePersistenceTests.ProvisioningInsideTheCallersTransactionIsUndoneWithIt`: abre una
   transacción sobre `PipelineDbContext`, llama `IPipelineProvisioner.EnsureAsync`, hace rollback y afirma cero filas en
   `pipeline.pipelines` para el tenant (hoy lanza `InvalidOperationException`). GREEN: en `EnsureAsync`,
   `var own = dbContext.Database.CurrentTransaction is null ? await dbContext.Database.BeginTransactionAsync(ct) : null;` y
   `CommitAsync` sólo de `own`. `ProvisioningSeedsOnceEvenWithTwoConcurrentCalls` sigue verde.
6. **Eventos de cotización (Pipeline).** RED: `QuotationEventsWorkerTests.TheClaimLastsTheFixedLeaseWhileAMessageIsApplied` y
   `QuotationEventsWorkerTests.AMessageFinishedByAnotherReplicaMidwayRollsBackItsDeal` (cero `pipeline.deals` del cliente), host
   propio. GREEN: `FixedLease`; transacción `message.DbContext.Database.BeginTransactionAsync` al inicio de `ProcessAsync`, marca,
   `IPipelineUnitOfWork.SaveChangesAsync`, `CommitAsync`. Renombrar
   `AFailedMessageStaysClaimedForTheFirstLeaseAndIsRetriedWhenItExpires` → `AFailedMessageWaitsForTheRetryCurveAndIsRetriedWhenItExpires`
   y su comentario («espera tras la primera falla: 5 s»).
7. **Cierre del bloque:** clases completas, una vez, en serie: `CoexistenceEventsTests`, `CustomerMediaPurgeTests`,
   `ShopifyCityCorrectionFlowTests`, `ShopifyDeliveryEditPushTests`, `ShopifyTenantDeletionIntakeTests`, `QuotationEventsWorkerTests`,
   `PipelinePersistenceTests` (incluye `TwoReplicasApplyAnEventOnce`, `TwoReplicasApplyACitySynonymEventOnce`,
   `TwoReplicasApplyAMessageOnce`). Un commit por paso (`refactor(messaging): …`, `fix(pipeline): …`, etc.).

### Bloque 2 — Storage, Wholesale e Identity

8. **Purga de PDF de RRHH, unidad.** RED (compilación): `HrDocumentPurgeTests.TheMarkAlwaysRunsInsideAnOpenTransaction`, teoría con
   lista vacía, último archivo saltado y último archivo purgado; `InMemoryPurgeStore` registra `TransactionOpenWhenMarked` y la
   prueba afirma `true` en los tres. GREEN: `IHrDocumentPurgeStore.BeginAsync(CancellationToken ct)` en interfaz, `HrDocumentPurgeStore`
   (y `LockAsync` lo llama) y el doble; `PurgeAsync` con lista vacía llama `store.BeginAsync(ct)` antes de `markProcessed()`.
   `AnEmptyListIsMarkedInOneSave` sigue verde.
9. **Purga de PDF de RRHH, integración.** RED: `HrDocumentReleaseTests.TheClaimLastsTheFixedLeaseWhileTheFilesArePurged` (el doble
   de `IHrDocumentReferences` lee el reclamo) y `HrDocumentReleaseTests.AMalformedReleaseIsMarkedProcessedWithoutDeletingAnything`
   (procesado, `attempts = 1`, ningún archivo tocado). GREEN: `FixedLease`; en el camino malformado de
   `HrDocumentReleaseProcessor.ProcessAsync`, transacción sobre `message.DbContext.Database`, marca, `SaveChangesAsync`,
   `CommitAsync`. Ajuste con motivo de `AnR2FailureIsRetriedWithItsClaim` → `AnR2FailureWaitsForTheRetryCurveAndIsRetried`: el
   comentario dice «mientras borraba, el reclamo era de 2 min; tras la falla, 5 s de la curva» y se agrega la cota superior
   `claimed_until <= ahora + 5 s + margen` (prueba que la espera es la de la curva, no la del reclamo largo).
10. **Aviso de invitación (Wholesale).** RED: `DistributorWhatsAppNoticeApiTests.TheClaimLastsTheFixedLeaseWhileTheNoticeIsSent` (el
    doble del sender lee el reclamo en `SendAsync`). GREEN: `FixedLease`; las pruebas existentes quedan rojas sin transacción (pegar)
    y `FinishAsync` abre `IWholesaleUnitOfWork.BeginTransactionAsync`, marca, guarda y confirma (el envío queda fuera). Renombrar
    `AThrowingSendStaysClaimedForTheFirstLeaseAndIsRetriedWithTheSameClientId` →
    `AThrowingSendWaitsForTheRetryCurveAndIsRetriedWithTheSameClientId`.
11. **Revocación de sesiones (Identity).** RED: `SessionRevocationTests.TheClaimLastsTheFixedLeaseWhileSessionsAreRevoked` (el doble
    de `ISessionCache` lee el reclamo en el primer `RemoveAsync`) y
    `SessionRevocationTests.ARevocationFinishedByAnotherReplicaMidwayRollsBackItsAudit` (sin `identity.session.revoked` de la
    perdedora). GREEN: `FixedLease`; `RevokeAsync` abre la transacción sobre `dbContext.Database` al inicio, marca, guarda,
    `CommitAsync` y después el segundo `RemoveAsync`. `CachedSessionTests` y las de la curva con reloj falso
    (`clock.UtcNow + 5 s`, `Leases[^1]`) siguen verdes: `ScheduleRetryAsync` toma la hora del mismo `IClock`.
12. **Usuario huérfano (Identity).** RED: `OrphanUserCleanupTests.TheClaimLastsTheFixedLeaseWhileTheOrphanIsEvaluated` (un
    `IUserReferenceProbe` de prueba lee el reclamo) y `OrphanUserCleanupTests.AMessageForAUserThatNoLongerExistsIsMarkedProcessed`
    (hoy pasa; tras el cambio de modo sin transacción queda rojo: es la evidencia). GREEN: `FixedLease`; la transacción se abre
    siempre (`await using var transaction = await dbContext.Database.BeginTransactionAsync(ct)`), el `pg_advisory_xact_lock` sigue
    dentro de `if (user is not null)`, commit incondicional.
13. **Cierre del bloque:** clases completas, en serie: `HrDocumentReleaseTests`, `HrDocumentPurgeTests`,
    `DistributorWhatsAppNoticeApiTests`, `SessionRevocationTests`, `OrphanUserCleanupTests`, `CachedSessionTests`,
    `IdentityWorkerRetryCurveTests` (incluye `TwoReplicasPurgeOnce`, `TwoReplicasSendANoticeOnce`, `TwoReplicasRevokeOnce`,
    `TwoReplicasDeleteTheOrphanOnce`).

### Bloque 3 — Quitar `CurveLease` de la base

14. RED: `InboxOutboxConsolidationTests.BuildingBlocksHasASingleClaimSemantics`: carga `BuildingBlocks.Infrastructure.dll` y afirma
    que no existe el tipo `BuildingBlocks.Infrastructure.Messaging.ClaimMode` y que `ClaimedOutboxOptions` no tiene propiedad `Mode`
    (hoy falla). GREEN: borrar `ClaimMode.cs`; `ClaimedOutboxOptions` y `ClaimedOutboxConsumer` con las firmas de §2; quitar el
    argumento de modo en los doce consumidores; doc comments sin «modo».
15. Pruebas de la base: en `GenericClaimedOutboxConsumerTests` borrar `InCurveLeaseModeAFailedMessageReturnsWhenItsClaimExpires`,
    `InCurveLeaseModeTheMarkIsSavedOnlyWithTheCallersSaveChanges` y `ScheduleRetryIsOnlyForFixedLease` (su comportamiento ya no
    existe); quitar el prefijo `InFixedLeaseMode` de las demás; `ConsumerFor` sin modo; `AFullBatchReportsThatThereIsMore` marca
    dentro de `message.DbContext.Database.BeginTransactionAsync`. `InboxClaimsCurveTests` sin el argumento.
16. `MultiReplicaInventory`: evidencia de los nueve consumidores y de Purchases/Quotations con «reclamo fijo de 2 min, marca
    condicional dentro de la transacción del procesador» y la línea vigente. `README.md`: la tabla de modos pasa a una descripción
    de la única semántica con la lista completa de usuarios; el párrafo de `storage.hr-document-release`, con la espera de la curva.
17. **Cierre del bloque:** `ArchitectureTests` completo, `Bootstrapper.UnitTests` filtrado a `Messaging`, `GenericClaimedOutboxConsumerTests`
    y `GenericInboxClaimsTests`; `dotnet build src/Api` sin pipe. Comprobar `git grep -n "CurveLease\|ClaimMode" -- src tests`
    vacío salvo specs viejos en `docs/`. El gate lo corre la sesión que cierra la rama.

Cobertura: criterio 1 → pasos 1–13 (cada consumidor con su prueba de 2 min y sus dos réplicas en el cierre de bloque); criterio 2
→ pasos 14–16; criterio 3 → registrado en §2 y en el comentario de cierre (cambian `InboxOutboxConsolidationTests` y
`MultiReplicaInventory`).

## 7. Atajos prohibidos

- Abrir la transacción **antes** de una llamada externa (R2, WhatsApp, Valkey) para «simplificar»: sostiene candados durante la red y
  no deshace nada. Va sólo alrededor de marca + guardado, salvo donde el efecto ya es de la base.
- Silenciar la `InvalidOperationException` de la marca condicional (un `catch` en el procesador, o un `try` que la convierta en
  éxito): es justo lo que impide contar un mensaje dos veces. Debe llegar a `onFailure`.
- Arreglar el aprovisionador de Pipeline con un `catch` de la transacción anidada, o sacando el aprovisionamiento fuera de la
  transacción del procesador con un `SaveChanges` aparte: el arreglo es reusar la del llamador.
- Agregar `BeginTransactionAsync` a puertos de Application que hoy no lo tienen.
- Dejar `ClaimMode` con un solo valor, o un `[Obsolete]` sobre `CurveLease`, en vez de borrarlo.
- Ajustar una prueba existente para que pase sin escribir el motivo (renombre y comentario) o borrar una prueba de dos réplicas.
- Pruebas que afirman cuántas veces se llamó a `MarkProcessedAsync` o que simulan el `ClaimedOutboxConsumer`: se entra por el
  procesador real y se mira el inbox y el efecto, como las vecinas.
- Correr el gate o la clase completa en cada paso; o correr dos integraciones a la vez.
- Tocar `docs/estado.md` en la rama.

## 8. Lo que queda al criterio del implementador

- Qué doble o decorador usa cada prueba para mirar el reclamo «mientras procesa» o para terminar el mensaje «en otra réplica»,
  siempre que sea un borde o un decorador del unit of work como el de Quotations, y si comparte un helper `Interference` por clase.
- Los márgenes de tiempo de las afirmaciones (1 s abajo, holgura arriba), siguiendo los de `WmsOrderPackedConsumerTests`.
- La redacción de los summaries y de los mensajes de log («it is retried when its claim expires» puede quedar: Purchases la
  conserva en `FixedLease`).
- El orden de los consumidores dentro de cada bloque y el texto exacto de cada commit, uno por paso.
- Si `AMessageForAUserThatNoLongerExistsIsMarkedProcessed` ya está cubierta por `ReprocessingTheSameMessageIsHarmless`: si lo está,
  no se duplica y se pega como evidencia la salida roja de esa.
