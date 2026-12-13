# Inbox/outbox genérico 9/11: Notifications y Buyers usan `InboxClaims` de BuildingBlocks — diseño

Fecha: 2026-12-13. Rama: `feature/inbox-claims-notifications-buyers` (base `develop` 586ba7a5c). Repo: `qep-backend`.
Tarjeta: <https://trello.com/c/6GpnutDj>. Origen: seguimiento de <https://trello.com/c/CmzpFA0e> (merge `9fd07b518`).
Spec base: [`2026-12-12-generic-inbox-outbox-design.md`](2026-12-12-generic-inbox-outbox-design.md) §2 («Reclamos del inbox» y
«Rebanadas siguientes», punto 9). Esfuerzo S.

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> Qué: Dos copias más del reclamo del inbox, sin consumidor reclamado: Notifications `Persistence/InboxClaims.cs` (sentencia de
> curva; la base copió justo ésta). Buyers `BuyersInboxClaims`, que calcula el lease fijo en C# (now.Add(lease)) en vez de en SQL.
> Arreglo: Reemplazar ambas por `InboxClaims` de BuildingBlocks.Infrastructure.Messaging (un lease fijo es una curva de un solo
> elemento). Entidades del inbox → IInboxEntry. Borrar las copias. En Buyers, comprobar con prueba que now + interval en SQL da lo
> mismo que now.Add(lease) para leases en segundos o minutos.

**Criterios de aceptación (de «Hecho cuando», copiados de la tarjeta):**

1. Sin cambio de comportamiento ni de esquema (sin migración).
2. `InboxClaimsTests` de Notifications sigue en verde (o pasa a la base).
3. Se actualizan `InboxOutboxConsolidationTests` y `MultiReplicaInventory`.
4. Integración de Notifications y Buyers filtrada a sus consumidores, en verde.
5. (Del arreglo) En Buyers, una prueba comprueba que `now + interval` en SQL da lo mismo que `now.Add(lease)` para leases en segundos
   o minutos.

- **Prototipo:** no aplica
- **Necesidad:** https://trello.com/c/CmzpFA0e
- **Evidencia:** ninguna (refactor interno: no cambia pantalla, endpoint, contrato de evento ni esquema).

**Lo que dice el código (verificado; gana sobre la tarjeta):**

- `src/Modules/Notifications/Modules.Notifications.Infrastructure/Persistence/InboxClaims.cs` (`internal static class InboxClaims`)
  tiene dos sobrecargas: lease fijo (`TimeSpan lease`, delega en la curva con `[lease]`) y curva (`IReadOnlyList<TimeSpan>`). La
  sentencia es idéntica a la de `BuildingBlocks.Infrastructure.Messaging.InboxClaims.TryClaimAsync<TInbox>` salvo el alias de tabla y
  el literal `notifications.inbox_messages`. Sus usuarios en `src/`: `Messaging/OutboxDeliveryWorker.cs:250` (curva `Leases` = 2, 5 y
  15 min) e `InApp/InAppOutboxConsumer.cs:139` (fijo `Lease` = 2 min). En `tests/`: `InboxClaimsTests` (las dos sobrecargas) e
  `InAppExportsTests.APartiallyDuplicatedBatchKeepsTheNewEntriesAndFinishes` (línea 310, sobrecarga fija).
- `src/Modules/Buyers/Modules.Buyers.Infrastructure/Signup/BuyersInboxClaims.cs` calcula `leaseUntil = now.Add(lease)` en C# y lo usa
  en el `INSERT` y en el `DO UPDATE` (siempre el mismo lease, sin curva). Su único usuario es
  `BuyerSignupRequestedWorker.ProcessAsync` (línea 137, `Lease` = 2 min, `MaxAttempts = 3`). Las pruebas del worker
  (`BuyerSignupRequestedWorkerTests`, 12 casos) y `Modules.Store.IntegrationTests/PublicOrderBuyerAccountApiTests` (drena el worker a
  mano) no llaman al reclamo directo.
- Las dos sentencias de hoy y la de la base son equivalentes fila por fila: `INSERT … attempts = 1`; en conflicto, sólo si
  `processed_at IS NULL AND claimed_until < now`, `attempts + 1`; `RETURNING attempts`; `null` si no gana. Con curva de un elemento,
  `leases[LEAST(n, 1)] = leases[1]`, que es el lease fijo. La única diferencia real es Buyers: suma en C# (`DateTimeOffset` en ticks de
  100 ns, que Npgsql trunca a microsegundos al escribir) contra suma en Postgres (`now` truncado a microsegundos + `interval`). Para un
  lease que es un número entero de microsegundos (todo lease en segundos o minutos) el resultado es el mismo; eso es lo que amarra la
  prueba del paso 1.
- `NotificationInboxMessage` y `BuyerInboxMessage` ya tienen las propiedades de `IInboxEntry`, y `ConfigureInbox` de
  `NotificationsDbContext` (línea 209) y de `BuyersDbContext` (línea 153) mapea la clave `(Consumer, MessageId)` y las columnas
  `consumer`, `message_id`, `processed_at`, `claimed_until`, `attempts` que valida `InboxTable`. Implementar la interfaz no cambia el
  modelo.
- **No está en la tarjeta:** ni `Modules.Notifications.Infrastructure.csproj` ni `Modules.Buyers.Infrastructure.csproj` referencian
  `BuildingBlocks.Infrastructure`. Ganan la referencia de proyecto (como Storage en el piloto, commit `bcb194ad5`), y con ella cambian los
  `packages.lock.json` de esos dos proyectos y de los que dependen de ellos.
- **No está en la tarjeta:** ninguno de los dos módulos tiene la prueba de «modelo sin cambios pendientes»
  (`TheModelHasNoChangesPendingAMigration`); se agrega en cada uno antes de migrar (criterio 1), como hizo Purchases (commit `1c85c9986`).
- `InboxOutboxConsolidationTests.FilesKeepingTheirInboxClaim` lista los dos archivos; `ModulesKeepingTheirConsumer` no los lista
  (ninguno de los dos tiene un tipo `*ClaimedOutboxConsumer`) y no cambia. En `MultiReplicaInventory` citan las copias la entrada de
  `BuyerSignupRequestedWorker` (línea 122) y la constante `OutboxDelivery` (línea 395, que además está vieja: dice «lease de 2 min» y
  la curva ya es 2, 5 y 15 min).
- **BuildingBlocks no cambia.** No hay decisión abierta.

## 2. Diseño

- **Capa y módulo:** `Modules.Notifications.Infrastructure` (`Messaging/`, `InApp/`, `Persistence/`) y `Modules.Buyers.Infrastructure`
  (`Signup/`, `Persistence/`). La base `BuildingBlocks.Infrastructure.Messaging` se usa y **no se toca**. Pruebas en
  `Modules.Notifications.IntegrationTests`, `Modules.Notifications.UnitTests`, `Modules.Buyers.IntegrationTests`,
  `Modules.Buyers.UnitTests`, `ArchitectureTests` y (sólo se corre) `Modules.Store.IntegrationTests`.
- **Patrón:** outbox/inbox transaccional del repo (README § «Outbox e Inbox (ADR 0009)») con el reclamo por consumidor de la base
  genérica: `InboxClaims.TryClaimAsync<TInbox>` resuelve la tabla del modelo de EF del `DbContext` del módulo. Sólo el reclamo: los dos
  módulos conservan su lote, su marca de terminado (entidad adjuntada con `ProcessedAt`, guardada en el `SaveChanges` del efecto) y su
  ciclo de vida. El glosario (`docs/glosario.md`) no define términos de mensajería; se usan los del README y del spec base (reclamo,
  lease, curva, inbox).
- **Piezas:**
  - `NotificationInboxMessage : IInboxEntry` y `BuyerInboxMessage : IInboxEntry`, sin tocar propiedades.
  - `OutboxDeliveryWorker.ProcessAsync`:
    `InboxClaims.TryClaimAsync<NotificationInboxMessage>(dbContext, Consumer, record.Id, context.Clock.UtcNow, Leases, stoppingToken)`.
  - `InAppOutboxConsumer`: `InboxClaims.TryClaimAsync<NotificationInboxMessage>(dbContext, Consumer, record.Id, now, [Lease], cancellationToken)`
    (el lease fijo como curva de un elemento).
  - `BuyerSignupRequestedWorker.ProcessAsync`:
    `InboxClaims.TryClaimAsync<BuyerInboxMessage>(dbContext, Consumer, record.Id, clock.UtcNow, [Lease], stoppingToken)`.
  - Se borran `Notifications/.../Persistence/InboxClaims.cs` y `Buyers/.../Signup/BuyersInboxClaims.cs`.
  - Los dos `.csproj` de Infrastructure ganan
    `<ProjectReference Include="..\..\..\BuildingBlocks\BuildingBlocks.Infrastructure\BuildingBlocks.Infrastructure.csproj" />`; los lock
    files se regeneran con `dotnet restore` y van en el mismo commit.
- **Prueba de equivalencia de Buyers:** clase nueva `BuyerInboxClaimTests` con valores esperados **literales**, escrita y en verde
  contra `BuyersInboxClaims` (hoy) y luego, cambiando sólo la llamada, en verde contra `InboxClaims` (base). La misma tabla de literales
  pasando por los dos caminos es la comprobación que pide la tarjeta.
- **`InboxClaimsTests` se queda en Notifications** (criterio 2, primera opción): sigue probando la curva real de `OutboxDeliveryWorker`
  y la carrera de dos réplicas sobre `notifications.inbox_messages`. Sólo cambia la llamada de sus dos ayudantes; ninguna afirmación.

**Alternativas descartadas:**

- **Camino corto: dejar `InboxClaims`/`BuyersInboxClaims` como envoltorios de una línea que delegan en la base.** Sigue habiendo un
  tipo de reclamo por módulo (otra copia, con otro nombre) y la tarjeta pide borrarlas; el trinquete no lo vería porque no tendría el
  literal. Descartado.
- **Agregar a la base una sobrecarga `TryClaimAsync<TInbox>(…, TimeSpan lease, …)`.** Toca BuildingBlocks (y a las rebanadas en
  paralelo) para ahorrar dos corchetes; `[Lease]` ya es el lease fijo. Descartado.
- **Pasar los dos módulos al `ClaimedOutboxConsumer` genérico.** La tarjeta dice «sin consumidor reclamado»: el lote de Notifications
  (trece definiciones drenadas por un bucle, edad máxima, tenant borrado) y el de Buyers (alta con `PK_processed_signups`) no son el
  lote común, y cambiaría el comportamiento. Fuera de alcance.
- **Mover `InboxClaimsTests` a la base y borrarlo de Notifications.** La base ya tiene `GenericInboxClaimsTests` (Storage); borrarlo
  perdería la prueba de la curva real de Notifications. Descartado.
- **Probar la equivalencia sólo con las pruebas del worker de Buyers.** No miran `claimed_until` (vencen el reclamo con
  `now() - interval '1 minute'`), así que no distinguen una suma de otra. Descartado.
- **Esperado calculado con `now.Add(lease)` en la prueba.** Tautológico: compara el camino de hoy consigo mismo. Literales.

## 3. Código a imitar

| Pieza | Imitar |
|---|---|
| Entidad de inbox que implementa `IInboxEntry` | `src/Modules/Purchases/Modules.Purchases.Infrastructure/Persistence/PurchasesInbox.cs` (`PurchasesInboxMessage`) y `src/Modules/Storage/Modules.Storage.Infrastructure/Persistence/StorageInboxMessage.cs` |
| Llamada directa a `InboxClaims.TryClaimAsync<TInbox>` con el `DbContext` del módulo | `src/BuildingBlocks/BuildingBlocks.Infrastructure/Messaging/ClaimedOutboxConsumer.cs:75` |
| Referencia de proyecto a `BuildingBlocks.Infrastructure` + lock files | commit `bcb194ad5` (`Modules.Storage.Infrastructure.csproj` y los `packages.lock.json` que arrastró) |
| Prueba del reclamo contra Postgres de verdad (sin fila en el outbox, sembrar con SQL crudo, leer la fila) | `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/InboxClaimsTests.cs` y `tests/Modules/Storage/Modules.Storage.IntegrationTests/GenericInboxClaimsTests.cs` |
| Host y ayudantes SQL de Buyers en la prueba nueva | `tests/Modules/Buyers/Modules.Buyers.IntegrationTests/BuyerSignupRequestedWorkerTests.cs` (`BuyersApiHarness.OpenAsync`, `api.ScalarAsync`) |
| Prueba «modelo sin cambios pendientes» | `tests/Modules/Purchases/Modules.Purchases.UnitTests/PurchasesDbContextMappingTests.cs` |
| Evidencia en `MultiReplicaInventory` | la entrada de `QuotationEventsWorker` en `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` (formato `InboxClaims.cs:64, ON CONFLICT (consumer, message_id)`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; el código manda; commits convencionales con `Session:` y
  `Co-Authored-By:`; comprobar la rama antes de cada commit; el `Up` nunca borra datos (aquí **no hay migración**: si
  `HasPendingModelChanges` da `true`, se para y se avisa, no se genera migración); specs y avisos del gate no piden aprobación, se
  registran en el cierre.
- `CLAUDE.md` § Convenciones del backend: auditoría y outbox en la misma transacción (la marca del inbox sigue en el `SaveChanges` del
  efecto, en los dos módulos; el reclamo sigue fuera de toda transacción explícita).
- `CLAUDE.md` § Gotchas generales: `Api.exe` bloquea el build; `dotnet build … | tail` miente el exit code; `dotnet format` no es gate;
  editar `.cs` con la herramienta de edición (tildes en comentarios); rutas absolutas del worktree y `Set-Location` en cada llamada de
  PowerShell; `git status --short` también en el checkout principal al terminar.
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador no corre el gate; integración filtrada por nombre; un bloque.
  Workspace `CLAUDE.md` § Presupuesto de pruebas: el RED de compilación no levanta contenedores; nunca dos corridas de integración a la
  vez (`Get-Process testhost, dotnet`); Kiri con `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `.claude/rules/build-y-despliegue.md`: los `packages.lock.json` se commitean junto con el cambio que los mueve (el `Dockerfile` corre
  `--locked-mode`); la clasificación `Claimed` de `BuyerSignupRequestedWorker` y `NotificationsDeliveryWorker` en `MultiReplicaInventory`
  no cambia, sólo su evidencia, en el mismo commit; tocar `tests/ArchitectureTests/` dispara el aviso «Requiere autorización del owner»
  del gate, que se registra y no frena.
- `.claude/rules/buyers-store.md`: el contrato `store.buyer-signup-requested.v1`, `BuyerParityTests` y `buyers.consents` no se tocan;
  los logs del worker siguen sin email, hash ni token.
- `.claude/rules/pruebas-y-entorno-local.md`: host de Buyers por `BuyersApiHarness`; no se deriva con `WithWebHostBuilder`.
- `.claude/rules/sql-entre-modulos.md`: no aplica — cada módulo escribe su propio `<esquema>.inbox_messages` con su `DbContext`.

## 5. Archivos

**Crear:**

| Archivo | Responsabilidad |
|---|---|
| `tests/Modules/Buyers/Modules.Buyers.IntegrationTests/BuyerInboxClaimTests.cs` | El reclamo de `buyers.inbox_messages` con valores literales: lease fijo en segundos y minutos, retoma, reclamo vivo (paso 1) |
| `tests/Modules/Buyers/Modules.Buyers.UnitTests/BuyersDbContextMappingTests.cs` | `TheModelHasNoChangesPendingAMigration` de Buyers (paso 2) |

**Modificar:**

| Archivo | Cambio |
|---|---|
| `src/Modules/Notifications/Modules.Notifications.Infrastructure/Modules.Notifications.Infrastructure.csproj` | Referencia a `BuildingBlocks.Infrastructure` |
| `src/Modules/Notifications/Modules.Notifications.Infrastructure/Persistence/NotificationInboxMessage.cs` | `NotificationInboxMessage : IInboxEntry`; el comentario nombra `InboxClaims` de BuildingBlocks |
| `src/Modules/Notifications/Modules.Notifications.Infrastructure/Messaging/OutboxDeliveryWorker.cs` | Reclamo con `InboxClaims.TryClaimAsync<NotificationInboxMessage>` y `Leases`; `cref` del resumen resuelve a la base |
| `src/Modules/Notifications/Modules.Notifications.Infrastructure/InApp/InAppOutboxConsumer.cs` | Reclamo con `InboxClaims.TryClaimAsync<NotificationInboxMessage>` y `[Lease]`; `cref` del resumen resuelve a la base |
| `src/Modules/Notifications/Modules.Notifications.Infrastructure/Persistence/NotificationsDbContext.cs` | Sólo si hace falta el `using` o el comentario de `ConfigureInbox` (el modelo no cambia) |
| `src/Modules/Buyers/Modules.Buyers.Infrastructure/Modules.Buyers.Infrastructure.csproj` | Referencia a `BuildingBlocks.Infrastructure` |
| `src/Modules/Buyers/Modules.Buyers.Infrastructure/Persistence/BuyerInboxMessage.cs` | `BuyerInboxMessage : IInboxEntry`; quita «copia de la de Notifications» |
| `src/Modules/Buyers/Modules.Buyers.Infrastructure/Persistence/BuyersDbContext.cs` | Comentario de `ConfigureInbox`: `BuyersInboxClaims` → `InboxClaims` de BuildingBlocks (el modelo no cambia) |
| `src/Modules/Buyers/Modules.Buyers.Infrastructure/Signup/BuyerSignupRequestedWorker.cs` | Reclamo con `InboxClaims.TryClaimAsync<BuyerInboxMessage>` y `[Lease]` |
| `packages.lock.json` de `Modules.Notifications.Infrastructure`, `Modules.Buyers.Infrastructure` y de cada proyecto que dependa de ellos (los que mueva `dotnet restore`) | Grafo con `BuildingBlocks.Infrastructure`; sin editar a mano |
| `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/InboxClaimsTests.cs` | Los ayudantes `ClaimAsync` y `ClaimWithCurveAsync` llaman a `InboxClaims.TryClaimAsync<NotificationInboxMessage>` (`[Lease]` y `OutboxDeliveryWorker.Leases`); ninguna afirmación cambia |
| `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/InAppExportsTests.cs` | La línea 310 llama a `InboxClaims.TryClaimAsync<NotificationInboxMessage>(…, [TimeSpan.FromMinutes(2)], …)`; nada más |
| `tests/Modules/Notifications/Modules.Notifications.UnitTests/NotificationsDbContextMappingTests.cs` | Nuevo caso `TheModelHasNoChangesPendingAMigration` (paso 2) |
| `tests/ArchitectureTests/ArchitectureTests/InboxOutboxConsolidationTests.cs` | Salen los dos archivos de `FilesKeepingTheirInboxClaim`; el comentario de esa lista suma «Notifications y Buyers (sólo el reclamo)». Nada más |
| `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` | Evidencia de `BuyerSignupRequestedWorker` y la constante `OutboxDelivery` apuntan a la base; clasificaciones iguales. Nada más |
| `README.md` | § reclamo por consumidor (tras la tabla de modos, ~línea 3409): una frase, «Notifications y Buyers usan sólo `InboxClaims.TryClaimAsync` (lease fijo = curva de un elemento), sin el consumidor genérico» |

**Borrar:**

| Archivo | Motivo |
|---|---|
| `src/Modules/Notifications/Modules.Notifications.Infrastructure/Persistence/InboxClaims.cs` | Reemplazado por `InboxClaims` de BuildingBlocks |
| `src/Modules/Buyers/Modules.Buyers.Infrastructure/Signup/BuyersInboxClaims.cs` | Reemplazado por `InboxClaims` de BuildingBlocks |

**No cambian:** nada en `src/BuildingBlocks/`, ninguna migración, ninguna afirmación de las pruebas existentes (los 12 casos de
`BuyerSignupRequestedWorkerTests`, `OutboxDeliveryWorkerTests`, `InboxClaimsTests`), `PublicOrderBuyerAccountApiTests`, los valores
`Lease`, `Leases`, `MaxAttempts`, `BatchSize` y los consumidores.

## 6. Pasos

Un solo bloque, un commit por paso. Los pasos 1 y 2 son caracterización: se escriben **antes** de migrar y pasan contra el código de
hoy (su salida literal es el «antes» del criterio 1). Si alguno de los dos sale rojo contra `develop`, se para y se avisa: es una
deriva previa, no de esta rama.

**Paso 1 — Equivalencia del lease de Buyers, contra la copia de hoy (criterios 1 y 5).**
- Prueba nueva `BuyerInboxClaimTests` (en `Modules.Buyers.IntegrationTests`, `BuyersApiHarness.OpenAsync()`), con un solo ayudante
  `ClaimAsync(api, messageId, now, lease)` que hoy llama a `BuyersInboxClaims.TryClaimAsync(dbContext, Consumer, messageId, now, lease, ct)`
  con el `BuyersDbContext` de un scope de `api.Factory.Services`. `Consumer = "buyers.test-consumer"`;
  `Now = new DateTimeOffset(2026, 12, 13, 15, 0, 0, TimeSpan.Zero).AddTicks(1_234_567)` (una fracción por debajo del microsegundo, a
  propósito). Sin fila en el outbox: el inbox no tiene FK.
  - `[Theory] TheFirstClaimLastsTheFixedLeaseFromNow(int leaseSeconds, string expectedClaimedUntil)` con, al menos,
    `(5, "2026-12-13T15:00:05.123456+00:00")`, `(30, "2026-12-13T15:00:30.123456+00:00")`, `(120, "2026-12-13T15:02:00.123456+00:00")`,
    `(900, "2026-12-13T15:15:00.123456+00:00")` y `(3540, "2026-12-13T15:59:00.123456+00:00")`. Afirma: devuelve `1`; la fila tiene
    `processed_at` nulo, `attempts = 1` y `claimed_until` **igual** (sin margen) al literal parseado con `CultureInfo.InvariantCulture`.
  - `[Theory] ARetakenClaimKeepsTheFixedLeaseAndCountsTheAttempt(int seededAttempts)` con `1` y `3`: siembra con SQL la fila
    (`processed_at` nulo, `claimed_until = Now - 1 min`, `attempts = seededAttempts`); reclama con 120 s. Afirma: devuelve
    `seededAttempts + 1` y `claimed_until` igual a `"2026-12-13T15:02:00.123456+00:00"` (el lease no crece con el intento).
  - `[Fact] WhileTheLeaseIsAliveTheClaimGetsNothing`: reclama en `Now` con 120 s y otra vez en `Now + 1 min`. Afirma: la segunda
    devuelve `null` y la fila sigue con `attempts = 1` y el mismo `claimed_until`.
- Corre en verde contra el código de hoy:
  `dotnet test tests/Modules/Buyers/Modules.Buyers.IntegrationTests --filter "FullyQualifiedName~BuyerInboxClaimTests" -e DOCKER_HOST=npipe://./pipe/kiri`.

**Paso 2 — El modelo de EF no tiene cambios pendientes en los dos módulos (criterio 1).**
- `NotificationsDbContextMappingTests.TheModelHasNoChangesPendingAMigration` y `BuyersDbContextMappingTests.TheModelHasNoChangesPendingAMigration`:
  el factory de diseño (`new NotificationsDbContextFactory().CreateDbContext([])`, `new BuyersDbContextFactory().CreateDbContext([])`) y
  `Assert.False(context.Database.HasPendingModelChanges())`. Sin base.
- Corre en verde contra el código de hoy (filtrado por `FullyQualifiedName~DbContextMappingTests` en cada proyecto de unitarias).

**Paso 3 — Notifications usa la base (criterios 1, 2, 3 y 4).**
- RED:
  - `InboxOutboxConsolidationTests`: sacar `"src/Modules/Notifications/Modules.Notifications.Infrastructure/Persistence/InboxClaims.cs"`
    de `FilesKeepingTheirInboxClaim`. `OnlyFilesNotYetMigratedKeepTheirOwnInboxClaim` falla porque el archivo sigue (salida de
    `dotnet test tests/ArchitectureTests/ArchitectureTests --filter "FullyQualifiedName~InboxOutboxConsolidationTests"`).
  - `InboxClaimsTests` (sus dos ayudantes) e `InAppExportsTests` (línea 310) llaman a
    `InboxClaims.TryClaimAsync<NotificationInboxMessage>(…, [Lease] | OutboxDeliveryWorker.Leases | [TimeSpan.FromMinutes(2)], …)` con
    `using BuildingBlocks.Infrastructure.Messaging;`. El build de `Modules.Notifications.IntegrationTests` falla (`CS0246`/`CS0311`:
    sin referencia a la base, `NotificationInboxMessage` no es `IInboxEntry`). Evidencia: salida del build, sin contenedores.
- GREEN:
  - Referencia de proyecto en `Modules.Notifications.Infrastructure.csproj`; `NotificationInboxMessage : IInboxEntry`.
  - `OutboxDeliveryWorker` e `InAppOutboxConsumer` llaman a la base como en §2; los `cref` a `InboxClaims` resuelven al tipo de la base
    (sin `CS1574`).
  - Borrar `Persistence/InboxClaims.cs`. Ningún comentario de `src/` conserva el literal `ON CONFLICT (consumer, message_id)`.
  - `dotnet restore Backend.slnx` y después `dotnet restore Backend.slnx --locked-mode` con exit 0; los lock files movidos van en este
    commit.
  - En el mismo commit, la constante `OutboxDelivery` de `MultiReplicaInventory.cs`: archivo y línea del reclamo en
    `OutboxDeliveryWorker.cs`, «reclamo en el inbox con la curva 2, 5 y 15 min (InboxClaims de BuildingBlocks, InboxClaims.cs:64, ON
    CONFLICT (consumer, message_id), spec 2026-12-12)».
- Verde:
  - `ArchitectureTests` filtrado a `FullyQualifiedName~InboxOutboxConsolidationTests|FullyQualifiedName~MultiReplicaInventoryTests`.
  - `Modules.Notifications.UnitTests` filtrado a `FullyQualifiedName~NotificationsDbContextMappingTests|FullyQualifiedName~OutboxDeliveryWorkerTests`.
  - Integración de Notifications filtrada a sus consumidores (criterios 2 y 4):
    `--filter "FullyQualifiedName~InboxClaimsTests|FullyQualifiedName~OutboxDeliveryWorkerTests|FullyQualifiedName~InAppExportsTests|FullyQualifiedName~InAppBillingTests.ARetakenClaimDoesNotDuplicateTheEntry|FullyQualifiedName~InAppSupportTaskTests.ARetriedMessageAddsNoEntryNorEscalation|FullyQualifiedName~DeliveryWorkersCharacterizationTests"`,
    con `-e DOCKER_HOST=npipe://./pipe/kiri`, una sola corrida.

**Paso 4 — Buyers usa la base (criterios 1, 3, 4 y 5).**
- RED:
  - `InboxOutboxConsolidationTests`: sacar `"src/Modules/Buyers/Modules.Buyers.Infrastructure/Signup/BuyersInboxClaims.cs"`; la misma
    prueba falla porque el archivo sigue.
  - El ayudante `ClaimAsync` de `BuyerInboxClaimTests` pasa a
    `InboxClaims.TryClaimAsync<BuyerInboxMessage>(dbContext, Consumer, messageId, now, [lease], ct)`. **Es la única línea que cambia en
    la clase:** los literales del paso 1 se quedan. El build de `Modules.Buyers.IntegrationTests` falla (`CS0246`/`CS0311`).
- GREEN:
  - Referencia de proyecto en `Modules.Buyers.Infrastructure.csproj`; `BuyerInboxMessage : IInboxEntry`.
  - `BuyerSignupRequestedWorker.ProcessAsync` llama a la base con `[Lease]`. Borrar `Signup/BuyersInboxClaims.cs`; ajustar los
    comentarios de `BuyerInboxMessage.cs` y `BuyersDbContext.ConfigureInbox`.
  - `dotnet restore Backend.slnx` y `--locked-mode` con exit 0; lock files en este commit.
  - En el mismo commit, la evidencia de `BuyerSignupRequestedWorker` en `MultiReplicaInventory.cs`: archivo y línea del reclamo en
    `BuyerSignupRequestedWorker.cs`, «reclamo en el inbox con claimed_until, lease fijo de 2 min como curva de un elemento (InboxClaims de
    BuildingBlocks, InboxClaims.cs:64, ON CONFLICT (consumer, message_id), spec 2026-12-12); alta idempotente por PK_processed_signups».
- Verde:
  - `BuyerInboxClaimTests` con los **mismos literales** del paso 1 (criterio 5: la suma en Postgres da lo que daba `now.Add(lease)`).
  - Integración de Buyers filtrada a su consumidor:
    `--filter "FullyQualifiedName~BuyerInboxClaimTests|FullyQualifiedName~BuyerSignupRequestedWorkerTests"`; y la de Store que drena el
    worker: `--filter "FullyQualifiedName~PublicOrderBuyerAccountApiTests"` (criterio 4). Una corrida a la vez.
  - `Modules.Buyers.UnitTests` filtrado a `FullyQualifiedName~BuyersDbContextMappingTests`; `ArchitectureTests` filtrado como en el paso 3.

**Paso 5 — Cierre.**
- `dotnet build Backend.slnx` sin pipe (exit 0; cualquier `CS****` es real).
- `ArchitectureTests` completo (incluidos `NotificationsLayerTests`, `BuyersLayerTests` e `ImageSharpReferenceTests`),
  `Modules.Notifications.UnitTests` y `Modules.Buyers.UnitTests` completos (no levantan contenedores).
- `git diff develop --stat -- '**/Migrations/**'` vacío y ningún archivo de `src/BuildingBlocks/` en el diff (criterio 1).
- README (la frase de §5), en un commit `docs:`.
- `git status --short` en el worktree y en el checkout principal.

**Choques con rebanadas en paralelo:** Identity, Quotations y Wms editan las mismas listas y el mismo comentario de
`InboxOutboxConsolidationTests`, y entradas vecinas de `MultiReplicaInventory`. No es una decisión: la rama que mergee después
resuelve conservando todas las salidas. Los lock files sólo chocan si otra rama cambia el grafo de los mismos proyectos; se resuelve
regenerando con `dotnet restore`, nunca a mano.

## 7. Atajos prohibidos

Además de los de `qcode-dev-ai/docs/atajos.md`:

- Dejar `InboxClaims` de Notifications o `BuyersInboxClaims` como envoltorio que delega en la base, renombrado, o marcado `[Obsolete]`.
- Agregar a `BuildingBlocks.Infrastructure.Messaging` una sobrecarga de lease fijo o cualquier otro cambio de la base.
- Pasar Notifications o Buyers al `ClaimedOutboxConsumer` genérico, o cambiar su lote, su marca de terminado o su transacción.
- Calcular el esperado de `BuyerInboxClaimTests` con `now.Add(lease)`, `InboxClaims.LeaseFor` o `BuyerSignupRequestedWorker.Lease`:
  literales. Afirmar `claimed_until` con margen en vez de igualdad (el margen esconde justo la diferencia que se prueba).
- Cambiar los literales de `BuyerInboxClaimTests` entre el paso 1 y el paso 4, o cualquier afirmación de `InboxClaimsTests`,
  `InAppExportsTests`, `OutboxDeliveryWorkerTests` o `BuyerSignupRequestedWorkerTests` para que pasen.
- Borrar `InboxClaimsTests` de Notifications.
- Editar `packages.lock.json` a mano, o commitear el `.csproj` sin los lock files que mueve.
- Cambiar `Lease`, `Leases`, `MaxAttempts`, `BatchSize` o el nombre de un consumidor.
- Generar una migración (ni vacía) o renombrar entidades, propiedades o columnas.
- Quitar un `cref` o silenciar `CS1574` en vez de hacerlo resolver a la base.
- Tocar en `InboxOutboxConsolidationTests` o `MultiReplicaInventory` entradas de otros módulos.
- Editar `.cs` con `Set-Content`/`Out-File`.

## 8. Lo que queda al criterio del implementador

- Si `InAppOutboxConsumer` pasa `[Lease]` en la llamada o declara un `Leases = [Lease]` junto a `Lease` (el valor no cambia).
- Casos adicionales en las teorías del paso 1, siempre que queden al menos uno en segundos y uno en minutos, con `Now` fuera del
  microsegundo exacto.
- Cómo lee y siembra la fila del inbox `BuyerInboxClaimTests` (`api.ScalarAsync` o `NpgsqlCommand`, como las pruebas vecinas).
- Si el `using BuildingBlocks.Infrastructure.Messaging;` va en cada archivo o el `cref` se escribe con el nombre completo.
- El texto de los comentarios, de la evidencia y de la frase del README (en español, tuteando).
