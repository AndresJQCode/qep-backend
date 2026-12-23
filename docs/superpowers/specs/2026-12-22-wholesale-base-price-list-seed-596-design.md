# «Lista base» para los tenants de semilla y para el que prendió un pod viejo

- **Tarjeta:** 596 `[backend]` (Trello, Lulo CRM). Viene de <https://trello.com/c/0LPFl7hX> (merge `6fc21d077`).
- **Rama:** `fix/wholesale-base-price-list-seed-596`, desde `develop` `aa47d5778`.
- **Contrato HTTP:** no cambia. **Migración:** una, aditiva; su `Up` sólo crea una tabla.

## 1. Qué y por qué

Copia literal de la tarjeta:

> **Deuda.** Viene de https://trello.com/c/0LPFl7hX. Pendientes: (1) El sembrador de base (`TenancySeeder`) inserta todos los módulos (`foreach (var key in TenantModuleKeys.All)`) sin llamar a `ITenantModulesActivated`: en una base nueva, un tenant de semilla con `wholesale` queda sin «Lista base». — src/Modules/Tenancy/Modules.Tenancy.Infrastructure (TenancySeeder). (2) Si durante un despliegue un pod viejo prende `wholesale` después de que corrió la migración `AddBasePriceListsForWholesaleTenants`, ese tenant queda sin lista y nada lo repara (a diferencia de los roles, que se reparan en el siguiente arranque). — src/Bootstrapper/WholesaleBasePriceListActivation.cs. No se hizo porque un reparador al arrancar revivía una lista que el tenant borró a propósito (cambia el diseño). Criterios de aceptación: (A) Un tenant de semilla con `wholesale` activo queda con al menos una lista de precios, con prueba. (B) El caso del pod viejo queda resuelto o escrito como riesgo aceptado en `.claude/rules/mayorista-compras.md`. Decisiones pendientes del owner: ninguna.

Criterios de aceptación:

- **(A)** Un tenant de semilla con `wholesale` activo queda con al menos una lista de precios, con prueba.
- **(B)** El caso del pod viejo queda resuelto o escrito como riesgo aceptado en `.claude/rules/mayorista-compras.md`.

Sin ninguna lista, el alta de un distribuidor no tiene lista que elegir. Este spec **resuelve** (B), no lo deja como riesgo.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: ninguna

## 2. Diseño

**Decisión:** un reparador al arrancar con una **marca por tenant**. Con marca no hace nada, así que no revive una lista borrada a
propósito. Es el patrón de los roles (`TenantRoleSeeder` con `authorization.role_seeds`) y el que Catalog ya usa para sus opciones
(`catalog.option_library_provisions`). Como corre después de la semilla, cubre los dos pendientes con una sola pieza.

El spec 2026-12-18 descartó la tabla de marcas como «una pieza nueva sin necesidad», porque la migración cubría a los tenants que
ya existían. Los dos huecos de esta tarjeta son esa necesidad.

### Piezas

1. **La marca (Catalog.Infrastructure).** Tabla `catalog.base_price_list_seeds (tenant_id uuid PK, seeded_at timestamptz)`, llave
   `PK_base_price_list_seeds`, sin FK. Entidad interna `BasePriceListSeed`, sólo de persistencia. Migración
   `AddBasePriceListSeeds`: el `Up` es un `CreateTable` y no toca filas; el `Down` quita la tabla. No hace falta llenarla: el
   primer arranque marca, bajo el mismo candado, a todo tenant con `wholesale` activo.

2. **El puerto (Catalog.Application), `IBasePriceListSeedStore`,** implementado en Infrastructure:
   - `Task<bool> IsSeededAsync(Guid tenantId, CancellationToken)`
   - `Task<IReadOnlySet<Guid>> SeededTenantIdsAsync(CancellationToken)`: de toda la base, como `ITenantRoleSeedStore`. Evita abrir una
     transacción por tenant en cada arranque.
   - `void Add(Guid tenantId, DateTimeOffset seededAt)`: la rastrea en el `CatalogDbContext`; la guarda la unidad de trabajo.

3. **La provisión (Catalog.Application, `BasePriceListProvisioning`).** Las dos entradas comparten un método privado, bajo el candado
   por tenant que ya existe:

   | Estado leído con el candado tomado | `EnsureBaseListAsync` (se prende el módulo) | `SeedBaseListOnceAsync` (arranque, nueva) |
   | --- | --- | --- |
   | Sin listas y sin marca | crea y marca | crea y marca |
   | Con listas y sin marca | sólo marca | sólo marca |
   | Sin listas y con marca | **crea** (como hoy) | **nada: la borró** |
   | Con listas y con marca | nada | nada |

   Las dos devuelven el id creado o `null`. La lista, su auditoría y la marca van en el mismo guardado; marcar sin crear no audita.
   Prender el módulo conserva lo que hace hoy: es una acción explícita del operador, y un tenant sin listas vuelve a recibir una.

4. **El reparador (Bootstrapper), `WholesaleBasePriceListStartupSeeding.SeedBasePriceListsAsync(this IServiceProvider, CancellationToken)`.**
   - Pide los tenants con `wholesale` activo a `IRoleSeedTenantSource.ListTenantIdsWithModuleAsync(TenantModuleKeys.Wholesale, …)`.
     Esa consulta ya existe y ya excluye al tenant que se está eliminando; se reutiliza en vez de copiarla.
   - Descarta los de `SeededTenantIdsAsync` y, por cada uno que quede, llama `SeedBaseListOnceAsync` en un scope propio.
   - **El fallo de un tenant se registra como `Error` con su id y sigue con los demás:** no queda marca, así que el próximo arranque
     lo reintenta. No tumba el arranque, a diferencia de los roles: sin roles hay miembros sin permisos; sin esta lista, sólo falta
     algo que se puede crear a mano. La cancelación pedida por quien llama sí sube, igual que un fallo al listar los tenants.
   - Al terminar registra un `Information` con cuántas listas creó.

5. **`Program.cs`:** la llamada va dentro del lambda de `RunUnderStartupLockAsync`, después de `RunQepSeedAsync` (crea tenants) y de
   `SeedTenantRolesAsync`.

6. **`WholesaleBasePriceListActivation`:** cambia sólo el texto del log y su comentario: ahora el siguiente arranque repara el fallo.

7. **Borrado de una empresa:** la tabla nueva tiene `tenant_id`, así que entra en `CatalogTenantDataPurger`.

### Cómo queda cada caso

- **(A) Semilla.** Origen botánico y QCode nacen con todos los módulos y reciben «Lista base» en ese mismo arranque. Una base ya
  sembrada y sin lista la recibe en el siguiente.
- **(B) Pod viejo.** El tenant queda sin lista y sin marca; el siguiente arranque de cualquier pod nuevo se la crea, como los roles.
- **Fallo del gancho de activación.** Hoy sólo deja un log; con esto también se repara.
- **Carga de exportación (`carga-export`).** Se siembra después del arranque, así que recibe la lista en el siguiente. No se llama
  a la provisión desde `ExportLoadSeeder`: escribiría auditoría en el outbox, y
  `TheSeedFillsItsOwnTenantWithConsistentRowsAndNoSideEffects` exige que la carga no lo haga. `ops/export-load-cleanup.sql` sí
  debe borrar esa lista y su marca.

### Límite conocido

La marca sólo sabe lo ocurrido desde que existe. Un tenant con `wholesale` activo que quede sin listas **antes** de recibirla
obtiene una «Lista base» una única vez; si la borra, no vuelve. Pasa en dos casos: borró todas sus listas entre
la migración de la tarjeta 0LPFl7hX y ésta, o cayó en el hueco del pod viejo, creó una lista a mano y la borró antes del siguiente
arranque. Al 2026-12-21, `6fc21d077` está en `origin/develop` y no en `origin/main`: si las dos migraciones llegan juntas a
producción, el primer caso no se da allá. Se escribe en la regla.

### Despliegue

Aditivo: el código viejo no conoce la tabla. No necesita corte ni variables nuevas.

### Alternativas descartadas

- **Camino corto: dejar (B) como riesgo aceptado y llamar a la provisión sólo desde la semilla.** Cumple la letra de la tarjeta, pero
  deja al tenant sin reparación, que es la deuda que se quiere cerrar.
- **Reparador sin marca (crear si no hay listas).** Revive en cada despliegue la lista borrada a propósito.
- **Deducir el borrado de la auditoría (`catalog.price_list.deleted`).** Catalog dependería de tablas de Audit para una regla de
  negocio.
- **Otra migración como `AddBasePriceListsForWholesaleTenants`.** Corre una sola vez: tiene el mismo hueco, y corre antes de la semilla.
- **Que `TenancySeeder` llame a `ITenantModulesActivated`.** Dispararía también los ganchos de roles y WMS en plena semilla, y no
  resuelve (B).
- **Poner el recorrido en Catalog.Application.** Catalog tendría que saber que `wholesale` necesita una lista; esa regla cruza módulos y
  ya vive en Bootstrapper.

## 3. Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
| --- | --- |
| `BasePriceListSeed` | `src/Modules/Authorization/Modules.Authorization.Infrastructure/Persistence/RoleSeed.cs` |
| Mapeo con nombre de llave fijo | `src/Modules/Authorization/Modules.Authorization.Infrastructure/Persistence/AuthorizationDbContext.cs` |
| `IBasePriceListSeedStore` | `ITenantRoleSeedStore`, en `src/Modules/Authorization/Modules.Authorization.Application/TenantRoleSeeder.cs` |
| `BasePriceListSeedStore` (lecturas) | `src/Modules/Authorization/Modules.Authorization.Infrastructure/Persistence/TenantRoleSeedStore.cs` |
| `BasePriceListSeedStore.Add` (rastrea, no guarda) | `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/PriceListRepository.cs` |
| Migración que sólo crea la tabla | `src/Modules/Authorization/Modules.Authorization.Infrastructure/Persistence/Migrations/20261126000605_AddRoleSeeds.cs` |
| `SeedBaseListOnceAsync` | `EnsureBaseListAsync`, en `src/Modules/Catalog/Modules.Catalog.Application/BasePriceListProvisioning.cs` |
| `WholesaleBasePriceListStartupSeeding` | `src/Bootstrapper/TenantRoleStartupSeeding.cs`; scope propio y `catch`: `src/Bootstrapper/WholesaleBasePriceListActivation.cs` |
| Prueba del orden en `Program.cs` | `TheTenantRoleSeedRunsUnderTheLockAfterTheQepSeed`, en `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventoryTests.cs` |
| Prueba con dos arranques | `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantRoleSeedingTests.cs` |
| Unitarias del reparador | `tests/Bootstrapper/Bootstrapper.UnitTests/WholesaleBasePriceListActivationTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: el `Up` nunca borra datos (éste sólo crea una tabla; igual se le informa al owner antes del merge);
  TDD con evidencia literal de RED y GREEN; commits con la línea `Session:`.
- `CLAUDE.md` § Convenciones del backend: capas (nada de EF ni Npgsql en `Modules.Catalog.Application`); auditoría en la misma
  transacción.
- `CLAUDE.md` § Specs, planes y contratos: tocar `tests/ArchitectureTests/` hace que el gate avise «Requiere autorización del owner».
  No frena el merge, pero se nombra en el comentario de cierre. Es una prueba que se amplía, no una regla que se afloja.
- `.claude/rules/build-y-despliegue.md`: una inicialización de arranque va dentro de `RunUnderStartupLockAsync`; migraciones
  expand/contract, generadas con el factory de diseño.
- `.claude/rules/tenancy-y-servicios.md`: la marca impide revivir lo borrado; una tabla nueva con `tenant_id` va en el purgador de su
  módulo (`TenantDeletionCoverageTests`).
- `.claude/rules/mayorista-compras.md`: «Prender `wholesale` siembra «Lista base»…» se actualiza en esta rama.
- `.claude/rules/pruebas-y-entorno-local.md`: una prueba de semilla o de arranque usa base y hosts propios, no el compartido;
  `Seed__Enabled = "false"` en la máquina si los user-secrets traen `Seed:*`.
- `.claude/rules/sql-entre-modulos.md`: no suma entradas; los tenants se leen por un puerto, no con SQL.
- `docs/glosario.md`: **Espacio de trabajo** en los textos, `Tenant` en el código.

## 5. Archivos

**Crear**

- `src/Modules/Catalog/Modules.Catalog.Application/IBasePriceListSeedStore.cs` — el puerto de la marca.
- `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/BasePriceListSeed.cs` — la fila de la marca.
- `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/BasePriceListSeedStore.cs` — el puerto sobre `CatalogDbContext`.
- `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/Migrations/<timestamp>_AddBasePriceListSeeds.cs` y su
  `.Designer.cs` — crea la tabla.
- `src/Bootstrapper/WholesaleBasePriceListStartupSeeding.cs` — el reparador del arranque.
- `tests/Bootstrapper/Bootstrapper.UnitTests/WholesaleBasePriceListStartupSeedingTests.cs` — a quién repara y qué hace ante un fallo.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/BasePriceListStartupRepairTests.cs` — dos arranques sobre la misma base.

**Modificar**

- `src/Modules/Catalog/Modules.Catalog.Application/BasePriceListProvisioning.cs` — `SeedBaseListOnceAsync` y la marca en las dos entradas.
- `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/CatalogDbContext.cs` — `DbSet` interno y mapeo.
- `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/Migrations/CatalogDbContextModelSnapshot.cs` — generado.
- `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/CatalogTenantDataPurger.cs` — declara y borra la marca.
- `src/Modules/Catalog/Modules.Catalog.Infrastructure/CatalogInfrastructureExtensions.cs` — registra `IBasePriceListSeedStore`.
- `src/Bootstrapper/WholesaleBasePriceListActivation.cs` — texto del log y comentario.
- `src/Api/Program.cs` — la llamada, después de `SeedTenantRolesAsync`.
- `ops/export-load-cleanup.sql` — borra las listas y la marca de `carga-export`, y sólo de ese tenant.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventoryTests.cs` — la llamada nueva va bajo el candado y en orden.
- `tests/Modules/Catalog/Modules.Catalog.UnitTests/BasePriceListProvisioningTests.cs` — la tabla de casos de § 2.
- `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/CatalogTenantDataPurgerTests.cs` — siembra la marca y exige su borrado.
- `tests/Bootstrapper/Bootstrapper.UnitTests/WholesaleBasePriceListActivationTests.cs` — su doble implementa el método nuevo.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/SeedStartupTests.cs` — la prueba del criterio (A).
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/RoleTemplateTestSupport.cs` — recibe el helper que lista las listas de precios.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/BasePriceListOnWholesaleActivationTests.cs` — usa ese helper en vez del suyo.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ExportLoadSeedTests.cs` — la limpieza se lleva la lista y la marca.
- `.claude/rules/mayorista-compras.md` — la reparación, la marca y el límite conocido.
- `README.md` § Semilla de arranque — una frase: los tenants sembrados reciben «Lista base».

`docs/estado.md` y su registro no se tocan en la rama: se actualizan en `develop` al mergear (sale «la semilla y el pod viejo» de los
faltantes de «Lista de precios base al activar mayorista»).

## 6. Pasos

Un commit por paso, salvo el 1 y el 2, que van en uno solo: sin el registro del puerto, el contenedor no resuelve la provisión. Las
pruebas de integración se corren filtradas por nombre.

1. **La regla de la provisión (A y B).**
   - Prueba, en `BasePriceListProvisioningTests`, con un doble en memoria de `IBasePriceListSeedStore`:
     - `SeedingOnceCreatesTheBaseListAndMarksTheTenant`: sin listas ni marca, queda «Lista base» con ajuste 0, su auditoría y la marca.
     - `SeedingOnceDoesNotReviveADeletedList`: con marca y sin listas, devuelve `null` y no hay lista, auditoría ni guardado.
     - `SeedingOnceMarksATenantThatAlreadyHasAList`: con «Mayoristas» y sin marca, sigue sólo «Mayoristas», sin auditoría, y queda la
       marca.
     - `TurningOnWholesaleAgainCreatesTheListEvenWhenMarked`: `EnsureBaseListAsync` con marca y sin listas crea la lista.
     - `DoesNothingWhenTheTenantAlreadyHasAList` pasa a llamarse `ATenantWithAListOnlyGetsTheMark`: ahora hay un guardado, el de la
       marca. Lo demás que afirma no cambia.
   - Cambio: el puerto, `SeedBaseListOnceAsync` y el método privado común. El doble de `WholesaleBasePriceListActivationTests` se
     completa para que compile.

2. **La tabla y su purga (B).**
   - Prueba: `CatalogTenantDataPurgerTests.ThePurgeLeavesNoCatalogRowOfTheTenantAndKeepsTheOtherOne` llama `EnsureBaseListAsync` al
     sembrar cada tenant y agrega `base_price_list_seeds` a las tablas que deben tener filas antes. Afirma cero filas del tenant
     purgado y las mismas del testigo. RED: la tabla y el registro del puerto no existen.
   - Cambio: entidad, mapeo, store, registro, migración y purgador. Se comprueba que el `Up` generado trae sólo `CreateTable`, y se
     corren `TenantDeletionCoverageTests`, `BasePriceListProvisioningLockTests` y `BasePriceListBackfillMigrationTests`.

3. **El reparador (A y B).**
   - Prueba, en `WholesaleBasePriceListStartupSeedingTests`:
     - `SeedsOnlyTheWholesaleTenantsWithoutTheMark`: de dos tenants con `wholesale`, uno marcado, sólo se provisiona el otro.
     - `AFailingTenantIsLoggedAndDoesNotStopTheOthers`: el primero falla; hay un `Error` con su id y la excepción, y el segundo se
       provisiona.
     - `ACancellationRequestedByTheCallerPropagates`.
   - Cambio: `WholesaleBasePriceListStartupSeeding`, y el texto del log de `WholesaleBasePriceListActivation`.

4. **El arranque: semilla (A) y pod viejo (B).**
   - Prueba:
     - `SeedStartupTests.TheSeededTenantsHaveTheBasePriceList`: con la semilla prendida, `GET …/catalog/price-lists` de Origen botánico
       y de QCode devuelve exactamente «Lista base» con ajuste 0. Es la prueba del criterio (A).
     - `BasePriceListStartupRepairTests.ATenantTurnedOnByAnOldPodGetsTheBaseListAtTheNextStartup`: con el primer host arriba se inserta
       un tenant con `catalog` y `wholesale` directo en la base (`InsertTenantAsync`, sin gancho), y otro sólo con `catalog`. Al
       arrancar el segundo host, el primero tiene «Lista base» y el otro ninguna. Es la prueba del criterio (B).
     - `BasePriceListStartupRepairTests.ABaseListDeletedByTheTenantIsNotRevivedAtTheNextStartup`: se prende `wholesale` por la consola,
       se borra la lista por la API con `If-Match` y, tras un segundo arranque, sigue sin listas. **Nace en verde**, porque hoy no hay
       reparador: su RED se demuestra quitando por un momento las dos comprobaciones de la marca (el filtro del reparador y la de
       `SeedBaseListOnceAsync`), y se registra esa salida.
     - `MultiReplicaInventoryTests.TheBasePriceListSeedRunsUnderTheLockAfterTheQepSeed`: `SeedBasePriceListsAsync` está dentro del
       lambda y después de `RunQepSeedAsync`. La expresión de `StartupWorkAgainstTheLock` suma el nombre nuevo.
   - Cambio: la llamada en `Program.cs`. El helper de listar pasa a `RoleTemplateTestSupport`.

5. **La limpieza de la carga de exportación (consecuencia de A).**
   - Prueba: `ExportLoadSeedTests.TheCleanupScriptRemovesOnlyTheLoadTenant` crea antes la lista de la carga y la de otro tenant con
     `IBasePriceListProvisioning`. Suma `catalog.price_lists` y `catalog.base_price_list_seeds` a las tablas que deben quedar en cero, y
     afirma que el otro tenant conserva su lista.
   - Cambio: dos `DELETE` en `ops/export-load-cleanup.sql`, con el id fijo de `carga-export`.

6. **Documentación (B).** Sin prueba: es texto. `mayorista-compras.md` dice que el arranque repara a los tenants con `wholesale` y sin
   marca, que la marca impide revivir la lista borrada, que prender el módulo sí la vuelve a crear, y el límite conocido de § 2. Más la
   frase del README. Al final, `.\scripts\test-feature.ps1 -DryRun`.

## 7. Atajos prohibidos

Aplica la lista de `docs/atajos.md` del plugin `qcode-dev-ai` (0.37.0). No hay ningún atajo aprobado en la tarjeta. En concreto:

- No reparar sin la marca, ni cerrar (B) sólo con un texto.
- No sembrar la lista con SQL desde `TenancySeeder` ni desde Bootstrapper: la crea la provisión de Catalog.
- No copiar la consulta de tenants con módulo activo: se usa `IRoleSeedTenantSource`.
- No poner EF ni Npgsql en `Modules.Catalog.Application`, ni la regla de Mayorista en Catalog.
- No tragarse el fallo de un tenant: siempre `Error`, con su id y la excepción.
- No llamar al reparador fuera del candado de arranque.
- No editar `AddBasePriceListsForWholesaleTenants`, que ya está mergeada, ni agregar escrituras de datos a la migración nueva.
- No aflojar `TheSeedFillsItsOwnTenantWithConsistentRowsAndNoSideEffects` ni otra prueba existente. El único caso que cambia es el del
  paso 1.
- No probar la integración mirando la tabla cuando la API ya muestra la lista. Las pruebas de purga y limpieza sí miran la base.

## 8. Lo que queda al criterio del implementador

- El nombre del método privado común y cómo recibe la diferencia entre las dos entradas.
- El texto exacto de los logs, en inglés y con el id del tenant, y si llevan `EventId`.
- La forma de los dobles de prueba y el nombre del helper que se mueve a `RoleTemplateTestSupport`.
- La redacción de la regla y de la frase del README, si dicen todo lo del paso 6.

Decisiones abiertas: ninguna. Todo lo demás está cerrado; si el código contradice este spec, se avisa antes de desviarse.
