# Pool de host y base en Customers.IntegrationTests — plan de implementación

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** que `Modules.Customers.IntegrationTests` pase de 1 h 47 min a menos de 15 min prestando a cada prueba un par base + host ya arrancado, limpio y sin workers.

**Architecture:** un pool estático en el ensamblado de pruebas presta `PooledLease` (base clonada una vez + `QepApiFactory` arrancado sin `IHostedService`). Al devolverlo se vacían las tablas, se reinician las secuencias y se invalidan las cachés del proceso. Las 363 pruebas con la forma estándar pasan a pedir un préstamo con un cambio mecánico. Antes de todo, una medición por fase decide si seguir.

**Tech Stack:** .NET 10, xUnit v3, Testcontainers.PostgreSql 4.14, EF Core, Npgsql, Respawn (paquete nuevo, sólo en el proyecto de pruebas).

**Spec:** `docs/superpowers/specs/2026-11-29-pruebas-pool-de-host-y-base-design.md` (aprobado por el owner el 2026-11-29, tarjeta https://trello.com/c/EnVoTFea).

## Global Constraints

- Sólo `tests/`. Nada en `src/`. `tests/ArchitectureTests/` no cambia.
- TDD con RED antes que GREEN y evidencia literal de ambos.
- Meta: el proyecto completo en **< 15 min**, **563/563 en verde tres corridas seguidas**, **cero `499`** y **cero `TaskCanceledException`**.
- Punto de decisión: si clon + arranque del host + cierre **no suman al menos la mitad** del tiempo por prueba, se para tras la Tarea 1.
- La medición de antes y la de después se hacen con turno (`turno.ps1` del plugin), sin otra corrida de integración ni la suite completa en la máquina.
- `MaxParallelThreads = 16` (`CustomersApiHarness.cs:16`) no cambia: el pool crece hasta 16 pares.
- Los `.cs` se editan con la herramienta de edición. Un cambio por script escribe UTF-8 sin BOM nuevo, conserva el BOM y el CRLF que tenga cada archivo, y se revisa `git diff --cached` sin mojibake.
- Commits: conventional commits, con `Session:` y `Co-Authored-By:` al final (CLAUDE.md del repo). Un commit por tarea.
- Worktree: `C:\Users\andre\OneDrive\Documentos2\repositories\QCode\templates\qep\qep-backend-worktrees\pool-host-customers`, rama `perf/pool-host-customers` desde `docs/spec-pruebas-pool-host` (trae el spec y este plan). Rutas absolutas y `Set-Location` en cada llamada.

## Review Focus

1. **Secuencias de Postgres:** borrar filas no reinicia una `SEQUENCE`. Una prueba que espera el primer consecutivo (`CreateEmitsASequentialCucPerTenant`) tiene que seguir viéndolo después de otra que creó clientes. Lo cubre `ASecondLeaseStartsTheSequencesAgain` (Tarea 2).
2. **Una prueba que falla a mitad de un request** y deja conexiones del pool de Npgsql abiertas: la limpieza tiene que funcionar igual, y el par volver al pool. Lo cubre `ALeaseReturnedAfterAThrowingTestIsCleanForTheNext` (Tarea 2).
3. **Filas sembradas por la migración** (geografía, catálogos, `__ef_migrations_history`): se conservan, o `EnsureCityAsync` deja de encontrar ciudades. Lo cubre `TheSeededRowsSurviveTheCleanup` (Tarea 2).
4. **Estado del tenant cambiado por SQL** (`SetTenantPersonTypeRequirementAsync` actualiza `tenancy.tenants`) y luego cacheado por el host: la prueba siguiente no puede ver el ajuste de la anterior. Lo cubre `ATenantSettingFromOneLeaseIsNotSeenByTheNext` (Tarea 2).
5. **El pool lleno** (16 préstamos activos): la prueba 17 espera a que vuelva uno y no crea un par 17. Lo cubre `TheSeventeenthRentWaitsForAReturn` (Tarea 2).

---

### Tarea 1: medición por fase (punto de decisión)

**Files:**
- Create: `tests/Modules/Customers/Modules.Customers.IntegrationTests/TestPhaseTiming.cs`
- Modify: `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomersApiHarness.cs` (`StartDatabaseAsync`, `TestDatabase.DisposeAsync`, `QepApiFactory`)

**Interfaces:**
- Produces: `internal static class TestPhaseTiming { static IDisposable Measure(string phase); }`. Escribe `fase=<phase> ms=<n>` en `TestContext.Current.SendDiagnosticMessage` sólo si `QEP_TEST_PHASE_TIMING=1`. Sin la variable no hace nada.

- [ ] **Paso 1:** envolver con `TestPhaseTiming.Measure` cuatro fases:
  - `clone`: el `CREATE DATABASE … TEMPLATE`, **incluida la espera en `CloneGate`**, que se mide por separado como `clone-wait`;
  - `host-start`: la primera resolución de `factory.Services` o `CreateClient`;
  - `host-dispose`: el `Dispose` del factory;
  - `drop`: el `DROP DATABASE`.
- [ ] **Paso 2:** con turno y sin otra corrida en la máquina, correr `CustomerWriteApiTests` completa (54 pruebas):
  `$env:QEP_TEST_PHASE_TIMING = "1"`, luego
  `dotnet test tests/Modules/Customers/Modules.Customers.IntegrationTests --filter "FullyQualifiedName~CustomerWriteApiTests" --logger "console;verbosity=detailed"`.
  Para el cuerpo de la prueba se usa la duración del `.trx` menos las fases.
- [ ] **Paso 3:** calcular por prueba la mediana de cada fase y la proporción `(clone-wait + clone + host-start + host-dispose + drop) / duración`.
- [ ] **Paso 4 — decisión:**
  - Si la proporción es **≥ 0,5**, se sigue con la Tarea 2.
  - Si es **< 0,5**, se para: se comentan los números en la tarjeta y no se hacen las Tareas 2 a 4.
- [ ] **Paso 5:** comentar los números en https://trello.com/c/EnVoTFea y hacer commit `test(customers): time the phases of an integration test`. El código de medición se queda: la Tarea 4 lo reusa.

### Tarea 2: el pool y su limpieza

**Files:**
- Create: `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomersTestPool.cs`
- Create: `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomersTestPoolTests.cs`
- Modify: `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomersApiHarness.cs` (`QepApiFactory`)
- Modify: `tests/Modules/Customers/Modules.Customers.IntegrationTests/Modules.Customers.IntegrationTests.csproj` (paquete `Respawn`, última versión estable compatible con .NET 10, con su versión en el lock file)

**Interfaces:**
- Consumes: `CustomersApiHarness.StartDatabaseAsync()`, `TestDatabase`, `QepApiFactory` y `TestPhaseTiming` (Tarea 1).
- Produces:
  - `QepApiFactory(string connectionString, Action<IServiceCollection>? configureServices = null, bool hostedServices = true)`. Con `false`, `ConfigureTestServices` quita todos los `IHostedService`.
  - `internal static class CustomersTestPool { public static Task<PooledLease> RentAsync(); }`.
  - `internal sealed class PooledLease : IAsyncDisposable { public CustomersApiHarness.TestDatabase Database { get; } public CustomersApiHarness.QepApiFactory Factory { get; } }`. `DisposeAsync` limpia y devuelve el par, o lo descarta.
  - `CustomersApiHarness.RentAsync()`: un atajo a `CustomersTestPool.RentAsync()`, para que las pruebas lo llamen como hoy llaman a `StartDatabaseAsync()`.

Pruebas, todas en `CustomersTestPoolTests`:

- [ ] **Paso 1 — pruebas RED:**
  - `ALeaseDoesNotSeeTheCustomersOfThePrevious`: crea un cliente con `CreateCustomerAsync` en un préstamo y lo devuelve. Un préstamo nuevo ve `GET customers` con `total == 0`.
  - `ASecondLeaseStartsTheSequencesAgain`: crea dos clientes y anota el CUC del primero. En un préstamo nuevo, el primer cliente recibe **el mismo CUC**.
  - `TheSeededRowsSurviveTheCleanup`: después de devolver un préstamo, `EnsureCityAsync` sigue devolviendo una ciudad.
  - `ATenantSettingFromOneLeaseIsNotSeenByTheNext`: siembra el tenant y llama `SetTenantPersonTypeRequirementAsync(..., documentOnSave: true, ...)`. En el préstamo siguiente, un alta sin documento **no** responde el 422 de documento requerido.
  - `ALeaseReturnedAfterAThrowingTestIsCleanForTheNext`: escribe un cliente, lanza dentro de `await using` y captura afuera. El préstamo siguiente ve `total == 0`.
  - `TheSeventeenthRentWaitsForAReturn`: con 16 préstamos activos, `RentAsync()` no completa en 2 s y completa al devolver uno. Los pares creados siguen siendo 16; exponer `internal static int CreatedPairs` para la prueba.
  - `APooledHostRunsNoHostedService`: `lease.Factory.Services.GetServices<IHostedService>()` está vacío.
  - `ALeaseWhoseCleanupFailsIsNotReturned`: con un hook interno de prueba que hace fallar la limpieza, el par se descarta y `CreatedPairs` sube al pedir otro.
- [ ] **Paso 2:** correr `--filter "FullyQualifiedName~CustomersTestPoolTests"` y comprobar que **no compila** porque falta `RentAsync`. Esa salida es la evidencia del RED; no se levantan contenedores.
- [ ] **Paso 3 — implementar.** Las decisiones fijadas son:
  - El pool es un `Channel<Pair>` acotado a 16 con un contador de creados. Se crea un par si hay menos de 16 y ninguno libre; si no, se espera uno libre.
  - El par se arma con `StartDatabaseAsync()` más `new QepApiFactory(cs, hostedServices: false)`, y se calienta el host con `CreateClient()`.
  - La limpieza al devolver va en este orden:
    1. `NpgsqlConnection.ClearPool` de la base;
    2. Respawn con `DbAdapter.Postgres`, todos los esquemas, `TablesToIgnore` = inventario de tablas con filas en `qep_template_customers` (se arma consultando la plantilla una vez al iniciar el pool) más `__ef_migrations_history` de cada esquema;
    3. `ALTER SEQUENCE … RESTART` de todas las secuencias de la base (`information_schema.sequences`);
    4. invalidar las cachés del host. Mínimo: `ITenantAccessVersion.BumpAsync` para `TenantId` y `OtherTenantId`. Para el resto se aplica el inventario del Paso 4.
  - Al prestar se verifica la línea base: las tablas no ignoradas tienen 0 filas. Si alguna no, se lanza `InvalidOperationException` con el nombre de la tabla.
  - Si la limpieza lanza, el par se descarta: se dispone el host y se borra la base.
- [ ] **Paso 4 — inventario de cachés:**
  - Buscar los singletons con estado que cambian una respuesta: `IMemoryCache`, `MemoryCache`, `ConcurrentDictionary` en singletons, `MemoryPermissionCache`, `MemorySessionCache`, presencia de tiempo real.
  - Por cada uno: si la limpieza no lo invalida, documentar por qué no afecta a Customers o agregar su invalidación.
  - La lista va como comentario `///` en `CustomersTestPool`.
- [ ] **Paso 5:** `--filter "FullyQualifiedName~CustomersTestPoolTests"` con las 8 en verde.
- [ ] **Paso 6:** commit `test(customers): pool rented databases and hosts for integration tests`.

### Tarea 3: las pruebas pasan a pedir un préstamo

**Files:**
- Modify: los `.cs` de `tests/Modules/Customers/Modules.Customers.IntegrationTests/` que tienen la forma estándar (363 ocurrencias).
- Modify: `SharedCustomersHost.cs` (usa un préstamo en vez de base y host propios).

**Interfaces:**
- Consumes: `CustomersApiHarness.RentAsync()`, `PooledLease` y `QepApiFactory(..., hostedServices)` (Tarea 2).

- [ ] **Paso 1:** el reemplazo mecánico de las dos líneas consecutivas
  `await using var database = await StartDatabaseAsync();` + `using var factory = new QepApiFactory(database.GetConnectionString());` por
  `await using var lease = await RentAsync();` + `var database = lease.Database;` + `var factory = lease.Factory;`.
  - Se conserva la indentación de cada archivo.
  - **No** se toca ninguna otra forma: con `configureServices`, `connectionString` local, `StartEmptyDatabaseAsync`, `StartOwnServerAsync` ni los fixtures de clase con campos `_database`.
- [ ] **Paso 2:** sacar del reemplazo las pruebas que dependen de un worker.
  - Buscar en el proyecto `GetServices<IHostedService>`, `BackgroundService`, `Worker`, la espera de outbox (`outbox_messages`), la proyección de auditoría y el backfill.
  - Cada prueba que espere el efecto de un worker vuelve a su forma original, con un comentario de una línea con el motivo.
  - Hoy se sabe de una: `CustomerPhoneDirectoryTests`, que usa `CustomerPhoneBackfillWorker`.
- [ ] **Paso 3:** compilar el proyecto: 0 errores. Revisar `git diff --cached` sin mojibake y con el fin de línea original.
- [ ] **Paso 4:** con turno, correr el proyecto completo una vez. Una roja nueva respecto de la suite del 2026-11-29 es de esta tarea:
  - si la prueba depende del orden o del estado de otra, se corrige la prueba y se explica en el commit;
  - si depende de un worker, vuelve a su forma original (Paso 2).
- [ ] **Paso 5:** commit `test(customers): rent pooled hosts in the integration tests`.

### Tarea 4: verificación de la meta y documentación

**Files:**
- Modify: `.claude/rules/pruebas-y-entorno-local.md` (una viñeta: el pool, qué limpia y cuándo una prueba se queda con host propio)
- Modify: `docs/superpowers/specs/2026-11-29-pruebas-pool-de-host-y-base-design.md` (resultado medido al final)

- [ ] **Paso 1:** con turno y la máquina libre, correr `Modules.Customers.IntegrationTests` completo **tres veces seguidas**. Anotar la duración de cada corrida y el total pasan/fallan de su `.trx`.
- [ ] **Paso 2 — verificar:**
  - las tres en verde, 563/563;
  - cero `499` y cero `TaskCanceledException` en los `output.log`;
  - cada corrida en menos de 15 min.

  Si alguna condición falla, no se cierra: se vuelve a la tarjeta con los números.
- [ ] **Paso 3:** repetir la medición por fase de la Tarea 1 con `QEP_TEST_PHASE_TIMING=1` y anotar la comparación antes → después.
- [ ] **Paso 4:** escribir la viñeta de la regla y el resultado en el spec. Commit `docs(tests): document the pooled hosts in Customers`.
- [ ] **Paso 5:** cerrar con `qcode-dev-ai:cerrar-rama` (gate, merge a `develop`, estado). En la tarjeta: los números y la propuesta de las tarjetas para Quotations, Messaging, Catalog y Tenancy.
