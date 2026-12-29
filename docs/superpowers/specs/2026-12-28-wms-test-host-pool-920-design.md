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

`src/`, los demás proyectos sin pool, `tests/Shared/TestHostPool` salvo que Wms muestre un defecto suyo (se anota), y las 5 pruebas
de Quotations y Messaging que cayeron por tiempo.

## Diseño

Se copia la forma de Tenancy (`TenancyTestDatabase.cs`, `TenancyTestPool.cs`, `TenancyTestPoolTests.cs`):

- **csproj:** `<UsesTestHostPool>true</UsesTestHostPool>`.
- **`WmsTestDatabase.cs`:** un servidor de Postgres por ensamblado (`SharedServerStart`, `DockerTransientRetry`), con
  `max_connections` dimensionado, una plantilla migrada por un arranque del host y clones por prueba. Declara
  `MaxParallelThreads = 16` y `OwnHostCapacity` (4, salvo que lo medido diga otra cosa). El tipo `TestDatabase` reemplaza a
  `PostgreSqlContainer` en los ayudantes; sólo usan `GetConnectionString()`.
- **`WmsTestPool.cs`:** el pool, con `TenantId` y `OtherTenantId` como tenants fijos, más los otros ids constantes que se repitan
  entre pruebas del pool. `QepApiFactory` recibe `hostedServices: false` para los pares.
- **`RentAsync()` en `WmsApiHarness`:** toma un par y siembra el tenant con todos los módulos, como hace `OpenAsync()`. La
  conversión de las 1.099 pruebas cambia sólo el arranque:

  ```csharp
  await using var lease = await RentAsync();
  var (database, factory) = lease;
  ```

  La forma exacta la decide el implementador, si es mecánica y no toca el cuerpo. `lease.Factory` nunca se dispone en la prueba.
- **`OpenAsync(...)` queda como host propio:** un clon del servidor compartido, con cupo (`OwnHostSlots`), y con workers.
- **`StartEmptyDatabaseAsync`** da una base vacía del servidor compartido.

### Qué conserva host propio, con el motivo en un comentario de una línea

| Caso | Dónde se vio |
| --- | --- |
| Cambia servicios (`configureServices`) o los módulos del host | todas las llamadas a `OpenAsync` con `configureServices` |
| Deja DDL (`CREATE TRIGGER`, `ALTER TABLE`, particiones) | `BalanceReconciliationTests`, `TaskForwardCompatibilityTests`, `IncidentForwardCompatibilityTests`, `LedgerPartitionTests`, `PartitionMaintenanceTests`, `AssignmentSettingsApiTests`, `OperatorAvailabilityPersistenceTests`, `ReceiptConfirmPutawayTests`, `TaskClaimByHubApiTests`, `WmsTenantDataPurgerTests`, `TeamProductivityApiTests` |
| Resuelve un `IHostedService` o espera a un worker de cualquier módulo (outbox, proyección de auditoría, push) | las 18 clases que nombran `IHostedService`, y las que espere quien convierta |
| Usa el hub (`HubConnection`) o la presencia | `Realtime/*`, `Tasks/PutawayRealtimeTests`, `Tasks/TaskClaimByHubApiTests` |
| Migra desde cero | `InventoryLedgerMigrationTests` |

Es por prueba, no por clase: en una clase mixta, las demás pasan al pool. `OpenAsync(modules)` sin `configureServices` sí puede ir al
pool, porque los módulos del tenant son filas: `RentAsync(modules)`.

### Riesgos y cómo se cubren

- **Verde por ausencia.** Una prueba que afirma que algo **no** pasó («no se mandó nada», «no hay filas») pasaría vacía en un host sin
  workers si lo que vigila lo haría un worker. Quien convierte las busca (`Assert.Empty`, conteos en 0 sobre outbox,
  notificaciones, auditoría o push) y deja con host propio las que dependan de uno.
- **Estado en memoria del host.** Se inventarían los singletons con estado de Wms (`src/Modules/Wms`, `src/Bootstrapper/Wms*`) y se
  decide por cada uno: se vacía con `invalidateCaches`, no cambia respuestas o la prueba conserva host propio.
- **Limitadores por IP** compartidos entre préstamos: se revisa si alguna ruta de Wms tiene uno.
- **Ledger inmutable:** el pool ya limpia con `session_replication_role = replica`; una prueba del pool lo confirma con un movimiento real.
- **Conexiones:** `TheSharedServerFitsTheWorstCaseOfTheAssembly` cubre 16 hilos.

## Pruebas del pool (`WmsTestPoolTests`)

Como las de Tenancy, sólo lo de este harness: el servidor aguanta el peor caso; un préstamo no ve bodegas, movimientos del ledger ni
saldos del anterior; las secuencias vuelven a empezar; un permiso resuelto en un préstamo no se sirve en el siguiente; el host del pool
no corre `IHostedService`. Más la centinela de descartes. RED antes que GREEN donde aplique (por ejemplo, sin limpiar, la segunda ve la
bodega de la primera).

## Bloques

1. Servidor compartido, pool, sus pruebas y la conversión de `WarehouseLayoutWriteApiTests` como piloto, medida antes y después.
2. Conversión del resto por script, excepciones con su motivo y corrida por carpetas.

La corrida completa del proyecto, el gate y la medición final los hace la sesión que coordina, con turno.

## Criterios de aceptación

- CA-1: las pruebas con la configuración por defecto usan un par prestado; las demás conservan host propio con su motivo.
- CA-2: los nombres de las pruebas de antes siguen todos, con las mismas afirmaciones.
- CA-3: el proyecto completo en verde en el Mac con ≤ 3 descartes; se anota el tiempo frente a 2 h 41 min.
- CA-4: `.claude/rules/pruebas-y-entorno-local.md` nombra a Wms entre los harness con pool.

Evidencia: ninguna.
