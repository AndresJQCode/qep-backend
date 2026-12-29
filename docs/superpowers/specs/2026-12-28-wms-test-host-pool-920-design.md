# Pruebas de integración de Wms con el pool de host y base

Fecha: 2026-12-28 · Tarjeta: https://trello.com/c/ODo1mzRY · Precedente: `2026-11-29-pruebas-pool-de-host-y-base-design.md`

## Pedido (copia literal)

> «Acelera Wms. Creo la tarjeta y paso Wms a hosts reutilizables; las 5 frágiles quedan para después»

## Lo medido

Suite completa del 2026-12-28 sobre `a4a52310e`, en el Mac del owner (8 núcleos, 16 GB):

- `Modules.Wms.IntegrationTests` tardó 9.694 s (2 h 41 min) de 9 h 57 min, con 1.818 pruebas y 4 hilos.
- Mediana por prueba: 21,5 s; percentil 90: 25,1 s. El rango angosto dice que casi todo es arranque, no la prueba.
- CPU de la suite: 39 % (3 de 8 núcleos). RAM: 9 %.
- Customers bajó la mediana por prueba a 0,26 s con el mismo cambio (spec del 2026-11-29).

Hoy `WmsApiHarness.OpenAsync` arranca por prueba un contenedor de `MigratedPostgres` y un `QepApiFactory` con sus workers. 1.099
pruebas repiten las mismas tres líneas:

```csharp
var (database, factory) = await OpenAsync();
await using var _ = database;
using var __ = factory;
```

## Objetivos

1. `Modules.Wms.IntegrationTests` completo en menos de 60 min en este Mac, con la misma carga de fondo.
2. Todas las pruebas en verde, y como máximo 3 descartes del pool (`TestHostPoolSentinelTests`).
3. Ninguna prueba se borra ni cambia lo que afirma. El número de casos sólo sube, por las pruebas del pool.

## No objetivos

`src/`, los demás proyectos sin pool, la mecánica de `TestHostPool.cs` salvo que Wms muestre un defecto suyo (se anota), y las 5 pruebas
de Quotations y Messaging que cayeron por tiempo.

## Diseño

Se copia la forma de Tenancy (`TenancyTestDatabase.cs`, `TenancyTestPool.cs`, `TenancyTestPoolTests.cs`):

- **csproj:** `<UsesTestHostPool>true</UsesTestHostPool>`. Agrega `Respawn`: se regenera el `packages.lock.json` del proyecto.
- **`OwnHostSlots`** pasa de Tenancy a `tests/Shared/TestHostPool/` (una sola copia); sus pruebas se quedan en Tenancy.
- **`WmsTestDatabase.cs`:** un servidor de Postgres por ensamblado (`SharedServerStart`, `DockerTransientRetry`), con
  `max_connections` dimensionado, una plantilla migrada por un arranque del host y clones por prueba. Declara
  `MaxParallelThreads = 16` y `OwnHostCapacity` (4, salvo que lo medido diga otra cosa). El tipo `TestDatabase` reemplaza a
  `PostgreSqlContainer` en los ayudantes; sólo usan `GetConnectionString()`.
- **`WmsTestPool.cs`:** el pool, con `TenantId` y `OtherTenantId` como tenants fijos (son los únicos constantes repetidos). `QepApiFactory` recibe `hostedServices: false` para los pares.
- **`RentAsync()` en `WmsApiHarness`:** toma un par y siembra el tenant con todos los módulos, como hace `OpenAsync()`. La
  conversión de las 1.099 pruebas cambia sólo el arranque:

  ```csharp
  await using var lease = await RentAsync();
  var (database, factory) = lease;
  ```

  La forma exacta la decide el implementador, si es mecánica y no toca el cuerpo. `lease.Factory` nunca se dispone en la prueba.
  `WmsApiHarness.CreateClient` usa `CreateUntrackedClient()`: la fábrica guarda los clientes de `CreateClient()` hasta cerrarse.
- **Cinco ayudantes disponen la fábrica a mano** y el reemplazo de tres líneas no los toca: `BasicInventoryEndToEndTests.cs:50`,
  `Tasks/TaskCandidateQueryTests.cs:47`, `IntelligenceAiApiTests.cs:53`, `Inbound/ReceivingTestSupport.cs:432` y
  `Outbound/OutboundTestSupport.cs:389`. Los que pasan al pool guardan el `lease` y disponen sólo el `lease`.
- **Lectores de Quotations y Purchases por préstamo.** Unos 590 casos (casi todo `Inbound/` y `Outbound/`) sólo cambian
  `IWmsOrderReader` o `IWmsPurchaseOrderReader` por un doble; con host propio se comerían la ganancia. La fábrica del pool registra
  para esos dos puertos un delegante: usa el adaptador real si el préstamo no puso un doble, y el doble si lo puso. Se limpia al devolver
  con `invalidateCaches`. Precedente aceptado: `CurrentSiigoHandler` (Siigo). Un `CreateAsync(configure)` con otro cambio sigue con host
  propio. Una prueba confirma que el doble de un préstamo no llega al siguiente.
- **Esperas de candados acotadas a su base.** Con un servidor compartido, una consulta a `pg_locks` o `pg_stat_activity` sin filtro ve los
  bloqueos de otras pruebas y suelta la espera antes de tiempo: la carrera pasaría sin comprobarse. Se agrega
  `datname = current_database()` (o el `database` equivalente) en `InventoryLedgerPostingTests.cs:404` y `:488`,
  `Inbound/ReceivingToggleRaceTests.cs:62`, `Inbound/PurchasesStartedReceptionsTests.cs:88` y `Outbound/CrossDockWithdrawalTests.cs:399`
  si no lo tiene. Es el ayudante, no una afirmación.
- **Workers llamados a mano:** los de Wms son singletons registrados también por su tipo (`WmsInfrastructureExtensions.cs`), así que
  `GetServices<IHostedService>().OfType<X>().Single()` pasa a `GetRequiredService<X>()`, que da la misma instancia, y la prueba puede ir
  al pool.
- **`OpenAsync(...)` queda como host propio:** un clon del servidor compartido, con cupo (`OwnHostSlots`), y con workers.
- **`StartEmptyDatabaseAsync`** da una base vacía del servidor compartido.

### Qué conserva host propio, con el motivo en un comentario de una línea

| Caso | Dónde se vio |
| --- | --- |
| Cambia servicios (`configureServices`), salvo los dos lectores de arriba | las demás llamadas a `OpenAsync` con `configureServices` |
| Deja DDL (`CREATE TRIGGER`, `ALTER TABLE`, particiones) | `BalanceReconciliationTests`, `TaskForwardCompatibilityTests`, `IncidentForwardCompatibilityTests`, `PartitionMaintenanceTests`, `AssignmentSettingsApiTests`, `OperatorAvailabilityPersistenceTests`, `ReceiptConfirmPutawayTests`, `TaskClaimByHubApiTests`, `WmsTenantDataPurgerTests`, `TeamProductivityApiTests` |
| Espera a un worker que corre solo (de cualquier módulo) | la revisión no encontró ninguna fuera de las del hub |
| Usa el hub (`HubConnection`) o la presencia | las de `Realtime/` que conectan (`WmsTaskNoticeOutboxTests` no), `Tasks/PutawayRealtimeTests`, `Tasks/TaskClaimByHubApiTests`, `Availability/OperatorSignalApiTests` (las que conectan), `Outbound/OutboundReplenishApiTests.cs:395` |
| Usa `IMigrator`/`MigrateAsync`, propio o por `WmsMigrationRewind` (deja esquema e historial cambiados y haría fallar a la prueba siguiente) | `InventoryLedgerMigrationTests`, `LedgerImmutabilityTests` (las dos de `Down`), `DeleteExistingWarehousesMigrationTests`, `IntelligenceAiMigrationTests`, `OperatingProfileMigrationTests`, `PickingEquipmentMigrationTests`, `RelocationMigrationTests`, `Tasks/TaskEventRecordedAtMigrationTests`, `Inbound/InboundReceivingMigrationTests`, `Shifts/OperatorShiftApiTests` |

Es por prueba, no por clase: en una clase mixta, las demás pasan al pool. `OpenAsync(modules)` sin `configureServices` sí puede ir al
pool, porque los módulos del tenant son filas: `RentAsync(modules)`.

### Riesgos y cómo se cubren

- **Verde por ausencia.** Una prueba que afirma que algo **no** pasó («no se mandó nada», «no hay filas») pasaría vacía en un host sin
  workers si lo que vigila lo haría un worker. Quien convierte las busca (`Assert.Empty`, conteos en 0 sobre outbox,
  notificaciones, auditoría o push) y deja con host propio las que dependan de uno.
- **Estado en memoria del host:** revisado. Ningún singleton de Wms cambia respuestas entre préstamos (`WmsMetrics` y las marcas de
  `BalanceReconciliationWorker` no salen por HTTP; `WmsWarehouseNoticeCoalescer` va por id de bodega). Lo demás ya lo vacía el pool.
- **Límites de tasa:** ninguna ruta usada por estas pruebas tiene uno.
- **Límites de reloj con 16 hilos:** `RelocationProposalApiTests.cs:330` y `WarehouseLayoutApiTests.cs:800` (10 s),
  `WarehouseLayoutWriteApiTests.cs:1297` (60 s) y `OperatingProfileSimulationApiTests.cs:245` (120 s). Se vigilan; no se sube uno sin medir.
- **Ledger inmutable:** el pool ya limpia con `session_replication_role = replica`; una prueba del pool lo confirma con un movimiento real.
- **Conexiones:** `TheSharedServerFitsTheWorstCaseOfTheAssembly` cubre 16 hilos.

## Pruebas del pool (`WmsTestPoolTests`)

Como las de Tenancy, sólo lo de este harness: el servidor aguanta el peor caso; un préstamo no ve bodegas, movimientos del ledger ni
saldos del anterior; las secuencias vuelven a empezar; un permiso resuelto en un préstamo no se sirve en el siguiente; el host del pool
no corre `IHostedService`. Más la centinela de descartes. RED antes que GREEN donde aplique (por ejemplo, sin limpiar, la segunda ve la
bodega de la primera).

## Bloques

1. Servidor compartido, pool, sus pruebas y la conversión de `WarehouseLayoutWriteApiTests` como piloto, medida antes y después.
2. Esperas de candados acotadas, lectores por préstamo, conversión del resto por script, excepciones con su motivo y corrida por carpetas.

La corrida completa del proyecto, el gate y la medición final los hace la sesión que coordina, con turno.

## Criterios de aceptación

- CA-1: las pruebas con la configuración por defecto usan un par prestado; las demás conservan host propio con su motivo.
- CA-2: los nombres de las pruebas de antes siguen todos, con las mismas afirmaciones.
- CA-3: el proyecto completo en verde en el Mac con ≤ 3 descartes; se anota el tiempo frente a 2 h 41 min.
- CA-4: `.claude/rules/pruebas-y-entorno-local.md` nombra a Wms entre los harness con pool.

Evidencia: ninguna.

## Resultado (2026-12-29)

- Proyecto completo en el Mac: 25 min 17 s (1.827 pruebas) y 23 min 41 s con el código final (1.829), contra 2 h 41 min. Todo en verde.
- Mediana por prueba: de 21,5 s a 1,8 s. Unos 215 casos conservan host propio.
- La revisión del código encontró que una preparación que lanzaba no devolvía su cupo ni su par: lo cubre `DisposeOnFailureAsync`, con dos
  pruebas que fallan sin él.
- `TaskClaimByHubApiTests`: tres pruebas esperaban un sello de conexión con una condición que ya se cumplía antes de conectar. Ahora se
  acorta el arriendo antes de conectar.
