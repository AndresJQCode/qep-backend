# Pool de host y base en los demás harness — plan de implementación

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** llevar el pool que bajó Customers.IntegrationTests de 1 h 47 min a 7,7 min a los nueve harness con plantilla compartida, y correr después la suite completa.

**Architecture:** la mecánica del pool sale de Customers a `tests/Shared/`, enlazada por opt-in. Cada harness aporta su fábrica del par, sus tenants fijos y su gancho de cachés. Después, harness por harness, las pruebas pasan a pedir un préstamo, igual que en Customers.

**Tech Stack:** .NET 10, xUnit v3, Testcontainers.PostgreSql, Respawn, Npgsql.

**Spec:** `docs/superpowers/specs/2026-11-29-pruebas-pool-de-host-y-base-design.md`. Está aprobado y su «Siguiente paso tras el piloto» pide repetir el patrón por harness. Hay además una instrucción del owner (2026-11-30, por chat): «implementas la misma estrategia en todos los módulos y luego hace. Una corrida complet».

## Global Constraints

- Sólo `tests/` y `Directory.Packages.props`. Nada en `src/`. `tests/ArchitectureTests/` no cambia.
- Cada harness, al terminar su tarea: su proyecto de integración completo **en verde**, **sin `499`** ni `TaskCanceledException`, y **no más lento** que en la corrida del 28-29 nov. La corrida completa la hace el controlador, con turno.
- Los 20 harness de contenedor por prueba (rama `perf/postgres-migrada-harness`, del Despachador) **no se tocan** en este plan.
- Las pruebas que esperan un worker, dejan DDL o pasan `configureServices` se quedan con host propio, con un comentario de una línea del motivo.
- UTF-8: se conservan el BOM y el CRLF de cada archivo. Sin mojibake. Un reemplazo por script lee y escribe bytes.
- Commits: conventional commits, con `Session:` y `Co-Authored-By:` juntos al final. Un commit por tarea.

## Review Focus

1. **Triggers de inmutabilidad** (`wms.stock_movements`, `BEFORE UPDATE OR DELETE`): el `DELETE` de la limpieza falla, cada par se descarta y el pool se degrada sin aviso. Lo cubre `ACleanupThroughAnImmutableTableKeepsThePair` (Task 1).
2. **Descartes silenciosos:** el total de descartes tiene que verse sin `DiagnosticMessages`. Al terminar el ensamblado, si hubo más de 3, falla una prueba centinela. Lo cubre `TheAssemblyEndsWithFewDiscards` (Task 1).
3. **Filas sembradas modificadas** (parámetros, roles): la línea base compara un hash por tabla sembrada, no sólo la cuenta. Lo cubre `AnUpdatedSeededRowFailsTheNextRent` (Task 1).
4. **Clientes HTTP que se acumulan** en un host de vida larga: el préstamo entrega clientes que no quedan en `_clients`. Lo cubre `ALeaseClientIsNotTrackedByTheFactory` (Task 1).
5. **Tenants fijos distintos por harness:** cada harness declara los suyos. Uno que falte deja la caché de permisos sin invalidar, y lo cubre la prueba de permisos de cada harness.

---

### Task 1: el pool en `tests/Shared` (Customers lo usa)

**Files:**
- Create: `tests/Shared/TestHostPool/` (`TestHostPool.cs`, `PooledLease.cs`, `PoolSchema.cs`, `DockerTransientRetry.cs`, `TestPhaseTiming.cs`)
- Modify: `tests/Directory.Build.props`: enlaza `Shared/TestHostPool/*.cs` y el `PackageReference` de Respawn sólo si el proyecto declara `<UsesTestHostPool>true</UsesTestHostPool>`
- Modify: `Directory.Packages.props`: la versión de Respawn, quitando el `VersionOverride`
- Modify: el csproj y los archivos del pool de Customers, que pasan a usar el compartido (sin duplicar)

**Interfaces:**
- Produces:
  - `TestHostPool<TFactory>`, que recibe:
    - `Func<CancellationToken, Task<(string ConnectionString, TFactory Factory)>> createPair`
    - `IReadOnlyList<Guid> fixedTenants`
    - `Func<TFactory, Task>? invalidateCaches`
    - `int capacity`
    - `TimeSpan waitLimit`
  - Expone `RentAsync()`, `RentForClassAsync()`, `CreatedPairs` y `DiscardedPairs`.
  - `PooledLease<TFactory> : IAsyncDisposable`, con `ConnectionString`, `Factory` y `CreateClient()`, que no registra el cliente en la fábrica.
  - `DockerTransientRetry.StartAsync(...)`, igual que en Customers.

- [ ] **Paso 1:** pruebas RED nuevas en Customers (las cuatro de Review Focus 1-4). Compilan con el pool de Customers y fallan.
- [ ] **Paso 2:** mover la mecánica a `tests/Shared/TestHostPool/`, sin cambiar su comportamiento. Las 13 pruebas actuales del pool siguen en verde.
- [ ] **Paso 3:** implementar Review Focus 1 a 4:
  - limpieza con `SET session_replication_role = replica` en la conexión de limpieza;
  - prueba centinela de descartes;
  - hash de las tablas sembradas en la línea base;
  - `CreateClient` sin registro (`Server.CreateHandler()`).
- [ ] **Paso 4:** filtradas `CustomersTestPoolTests` en verde. Commit `test(shared): extract the test host pool for every integration harness`.

### Task 2 a Task 10: un harness cada una

Mismo formato en las nueve. Cada harness es una tarea: **Task 2 Quotations**, **Task 3 Messaging**, **Task 4 Catalog**, **Task 5 Tenancy**, **Task 6 Automations**, **Task 7 Integrations**, **Task 8 Pipeline**, **Task 9 Shopify**, **Task 10 Siigo**.

**Files:** `tests/Modules/<M>/Modules.<M>.IntegrationTests/` (harness, csproj con `<UsesTestHostPool>`, pruebas).

- [ ] **Paso 1:** leer el harness y la forma de las llamadas. Inventariar las formas de `StartDatabaseAsync` y de la fábrica, los fixtures de clase, los tenants fijos, las pruebas que dependen de un worker y las que dejan DDL.
- [ ] **Paso 2:** escribir `<M>TestPool` sobre `TestHostPool<TFactory>`, con la fábrica del par de ese harness (servidor compartido y plantilla, como hoy) y sus tenants fijos. Agregar las pruebas del pool de ese harness: aislamiento de datos, secuencias, permisos (si usa auth real), host sin workers y fixture fuera del cupo. Hacer RED, implementar y llegar a GREEN filtrado.
- [ ] **Paso 3:** reemplazo mecánico de las formas estándar por `RentAsync()`, bytes seguros. Las excepciones vuelven a su forma original con su comentario.
- [ ] **Paso 4:** build con 0 errores, y una muestra filtrada de 3 clases en verde. Commit `test(<m>): rent pooled hosts in the integration tests`.
- [ ] **Paso 5 (controlador):** con turno, correr el proyecto completo. Una roja nueva respecto a la corrida del 28-29 nov es de la tarea: se corrige y se vuelve a correr.

### Task 11: suite completa

- [ ] **Paso 1 (controlador):** con turno, `.\scripts\run-all-tests.ps1` sobre `develop` con todo mergeado. El avance se escribe en https://trello.com/c/Z2ITgmYe comparado con la corrida anterior.
- [ ] **Paso 2:** registrar en `docs/estado.md` y en el registro, en un commit `docs:` aparte, con la duración total.
