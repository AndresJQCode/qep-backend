# Cierre de las pruebas antes de llevar `develop` a `main` (tarjeta 578) — diseño

Repo: `qep-backend` · Rama: `chore/pre-main-test-closure-578` · Base: `develop` `08027a3c1` ·
Tarjeta: <https://trello.com/c/kLvog6Y2> (578 - [backend] Deuda: cierre de las pruebas antes de llevar develop a main)

## 1. Qué y por qué

**Pedido (copia literal de los dos pendientes de la tarjeta):**

> 1. Decidir `Modules.Quotations.IntegrationTests.RequestQueryBudgetApiTests.GettingAnOrderStaysWithinItsQueryBudget`
>    (`tests/Modules/Quotations/Modules.Quotations.IntegrationTests/RequestQueryBudgetApiTests.cs:27`): el detalle de un pedido
>    hace 28 sentencias y el tope es 25. No se tocó porque hay que decidir si sobran consultas (un N+1 nuevo) o si el tope sube.
> 2. Posible código duplicado: la siembra de una empresa por SQL (`INSERT INTO companies.companies ...`) está igual en
>    `tests/Modules/Store/Modules.Store.IntegrationTests/StorePersistenceTests.cs:102` y
>    `tests/Modules/Shopify/Modules.Shopify.IntegrationTests/ShopifyPersistenceTests.cs:162`. Un helper compartido en
>    `tests/Shared`. No se hizo porque exige un proyecto de apoyo nuevo que ambos referencien.

Ya hecho y fuera de este spec: la revisión de los `Up` de las migraciones (decisión del owner P9) y la prueba de Payroll
(merge `f61a459b1`).

**Criterios de aceptación vivos (de la tarjeta):**

1. «La prueba de Payroll y la del tope de consultas pasan, o están reescritas o borradas con el motivo escrito en esta
   tarjeta.» (Payroll ya está; queda la del tope.)
2. «Store y Shopify siembran la empresa por el mismo helper, y sus pruebas siguen en verde.»
3. «La suite completa sobre develop queda con el reporte completo en verde, o cada roja que queda tiene su tarjeta.» —
   **no aplica a esta rama:** la suite completa la corre el owner a mano en su Mac sobre `develop` (CLAUDE.md
   § Verificación); esta rama no la cubre ni la lanza.

Decisión pendiente del owner según la tarjeta: «el tope de consultas de Quotations». Este spec la deja en § Decisiones
abiertas, con la medición y una recomendación; **el plan no sube el tope**.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: ninguna — ningún endpoint ni contrato cambia: `GET quotations/{id}` y `GET orders/{id}` responden lo mismo, con
menos viajes a la base; lo demás son pruebas.

## 2. Diseño

### 2.1 La medición (2026-12-19, en este worktree)

`dotnet test tests/Modules/Quotations/Modules.Quotations.IntegrationTests --filter "FullyQualifiedName~RequestQueryBudgetApiTests"`
(Docker Desktop, Mac): `GettingAQuotationStaysWithinItsQueryBudget` verde con **24**; `GettingAnOrderStaysWithinItsQueryBudget`
rojo con **28** (tope 25). El `<remarks>` del archivo dice 24 y 24 el 2026-11-17.

Las 28 sentencias de `GET orders/{id}`, en orden:

| # | Lee | Quién la pide |
| --- | --- | --- |
| 1–2 | `tenancy.tenants` (estado) y `tenancy.tenant_modules` | stub de auth (transversal, ya contadas en el tope) |
| 3 | `quotations.orders` | `OrderRepository.FindUntrackedByIdAsync` |
| 4–7 | `order_withholdings`, `order_payment_proofs`, `order_items`, `order_parties` | **las cuatro del `AsSplitQuery`** del mismo `WithAggregate` |
| 8 | `quotations.quotations` (+ withholdings, items, parties en JOIN) | `OrderDetails.LoadAsync` (número y fecha de la cotización) |
| 9 | `quotations.order_history` | `OrderDetails.LoadAsync` |
| 10 | `customers.customers` (agregado) | `QuotationCustomerLookup.FindAsync` |
| 11–12 | `geography.cities`, `geography.departments` | ciudades del cliente (`ICustomerGeographyLookup`) |
| 13–14 | `tenancy.memberships`, `identity.users` | `IQuotationAdvisorLookup` |
| 15 | `companies.companies` (agregado) | `QuotationCompanyLookup.FindAsync` |
| 16–23 | `catalog.products` y sus 7 colecciones | `IQuotationProductLookup.FindManyAsync` |
| 24 | `customers.customers` por `company_id` | contactos del cliente (`ClientContactsAsync`) |
| 25–26 | `geography.cities`, `geography.departments` | `MunicipalWithholdingExplanation` (municipio de operación y de la empresa) |
| 27 | `companies.companies` (agregado) **otra vez** | `QuotationWithholdingLookup.ForCompanyMunicipalAsync` |
| 28 | `customers.customers` (agregado) **otra vez** | `QuotationWithholdingLookup.IsWithholdingAgentAsync` |

**Causa de las sentencias de más (24 → 28):** las filas 4–7. Las trajo `3e1595485`
(`perf(quotations): load the order aggregate with split queries`, 2026-12-11, mergeado en `6ec1a18d9`,
spec `docs/superpowers/specs/2026-12-11-quotations-worker-robustness-design.md` D-4): `OrderRepository.WithAggregate` pasó de
una consulta con el producto cartesiano líneas × partes × comprobantes × retenciones a cinco comandos. Su propia prueba,
`OrderRepositorySplitQueryTests.FindByIdLoadsTheWholeAggregateWithOneQueryPerCollection`, afirma los cinco. No es un N+1 ni
una lectura por línea: es un cambio pedido por una tarjeta, con su costo en viajes. La cotización no cambió (24 → 24) porque
su agregado no usa split.

**Lo que sí sobra, y ya estaba el 2026-11-17:** filas 27 y 28. El cliente y la empresa se leen dos veces enteros en el mismo
request: una por su adaptador (`QuotationCustomerLookup`, `QuotationCompanyLookup`) y otra por `QuotationWithholdingLookup`,
que tiene su propio memo por request (su `<summary>` lo dice: «memoiza el cliente y la empresa que lee … cada lectura en serie
paga la red hasta la base») pero no lo comparte. El detalle de la cotización tiene las mismas dos repetidas (sus sentencias
23 y 24 de 24: empresa y cliente otra vez, después de las de `MunicipalWithholdingExplanation`). Las filas 11–12 y 25–26 **no** son repetidas: piden ciudades distintas (las del cliente y las del
municipio de operación y la empresa) por dos puertos distintos.

### 2.2 Qué hace el plan

**A. Quitar las dos lecturas repetidas (código de producción, sin decisión del owner).** En `src/Bootstrapper` (el
composition root, donde viven los tres adaptadores), el memo por request de `QuotationWithholdingLookup` sale a una clase
scoped propia, `QuotationRequestMemo`, que la comparten los tres adaptadores:

- `QuotationRequestMemo(ICustomerRepository customers, ICompanyRepository companies)`, `internal sealed`, registrada
  `AddScoped` en `QuotationsRegistration.cs`. Mismas reglas que el memo de hoy: guarda la instancia que devolvió el
  repositorio (no una copia), memoiza también el «no existe», vive lo que el scope.
- `QuotationWithholdingLookup` lee cliente y empresa por el memo (deja de recibir los dos repositorios).
- `QuotationCustomerLookup.FindAsync` lee el cliente por el memo; `FindManyAsync` sigue por el repositorio (lote).
- `QuotationCompanyLookup.FindAsync` lee la empresa por el memo.

Ataca la causa: la misma fila se pedía dos veces porque dos adaptadores del mismo request tenían memos separados. Medido el
efecto esperado: pedido 28 → **26**, cotización 24 → **22**. La respuesta no cambia: `ICustomerRepository.FindAsync` ya es con
tracking (`CustomerRepository.cs:345`), así que la segunda lectura devolvía la misma instancia del change tracker; ahora no
viaja.

**B. Tope del pedido: no se toca.** Aun sin las repetidas, el pedido queda en 26 > 25 por el split. Subir el tope cambia lo
que la prueba vigila, así que queda en § Decisiones abiertas. El plan actualiza el `<remarks>` con la medición nueva y deja
`OrderDetailBudget = 25`: la prueba sigue roja hasta que el owner decida, y el comentario de cierre lo dice.

**C. Helper compartido para sembrar una empresa (pruebas).** `tests/Shared` ya comparte archivos sueltos **enlazados**, no
proyectos: `tests/Directory.Build.props` los compila dentro de todo `*.IntegrationTests` con
`<Compile Include="$(MSBuildThisFileDirectory)Shared/<archivo>.cs" Link="Shared/<archivo>.cs" />` (el comentario dice por qué:
«un archivo enlazado y no un proyecto, para no sumar referencias entre proyectos de pruebas»). El «proyecto de apoyo nuevo»
que temía la tarjeta no hace falta. Pieza nueva: `tests/Shared/CompanySeed.cs`, `internal static class CompanySeed` en el
namespace `Qep.Testing`, con Npgsql directo sobre la cadena de conexión (como `TenantDataPurgerRows`), y su línea en el
`ItemGroup` de `*.IntegrationTests` de `tests/Directory.Build.props`. Store y Shopify la llaman en vez de su `INSERT`.

La fila es la de Store, que es la más general: `tax_id` derivado del id (dos empresas del mismo tenant no chocan; no hay índice
único sobre `tax_id`, pero así no depende de eso), `ON CONFLICT (id) DO NOTHING` (Store siembra la empresa de cada moneda y
puede repetir), ciudad = la primera de `geography.cities`. Shopify pierde su `tax_id` fijo `'900123456'`, que ninguna
aserción lee.

**Qué `INSERT INTO companies.companies` no entran, y por qué:**

- `tests/Modules/Companies/Modules.Companies.IntegrationTests/CompanyCountryMigrationTests.cs`, `CompanyBankCodeMigrationTests.cs`
  y `CompanyChargesVatMigrationTests.cs`: insertan con el esquema de una **migración vieja** (sin `country`, con `city_name`,
  con `region_id`…), que es justo lo que prueban; un helper con las columnas de hoy no les sirve.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/CustomerReferenceReplica.cs`: inserta `(id, tenant_id)` en una
  **réplica** de dos columnas que la misma clase crea, porque esas pruebas migran sólo el esquema de Quotations.
- `tests/Bootstrapper/Bootstrapper.UnitTests/CompanyReferenceLockTests.cs` y `ReferenceLockOwnedSourcesTests.cs`: arman su
  propio esquema mínimo, y no son `*.IntegrationTests` (el enlace no les llega).

### 2.3 Alternativas descartadas

- **Subir `OrderDetailBudget` a 30 por la regla del archivo** (el camino corto): cambia lo que se vigila y la tarjeta lo deja
  al owner; va como opción en § Decisiones abiertas, no en el plan.
- **Quitar el `AsSplitQuery` del camino de lectura** (`FindUntrackedByIdAsync`): revierte un criterio de la tarjeta del
  2026-12-11 sin que el owner lo pida; va como opción en § Decisiones abiertas.
- **Memoizar dentro de `ICustomerRepository`/`ICompanyRepository`:** cambia el repositorio de otros dos módulos para todos sus
  llamadores, incluidos los de escritura que releen después de guardar.
- **Memo de ciudades por request en el adaptador de Geography:** sólo ahorraría sentencias en esta prueba, donde las ciudades
  del cliente y de la empresa coinciden; en producción piden ids distintos. Sería ajustar el código a la prueba.
- **Proyecto `Qep.Testing` referenciado por Store y Shopify:** el repo ya resolvió compartir con archivos enlazados desde
  `tests/Directory.Build.props`; un proyecto nuevo suma referencias entre proyectos de pruebas, lo que ese archivo evita.
- **Helper en el harness de Store y una copia en Shopify / `Compile Include` de un archivo de Store desde Shopify** (como
  `ExportWorkbookReader.cs`): deja la siembra dueña de un módulo que no es el suyo; `tests/Shared` es el lugar de lo común.
- **Leer número y fecha de la cotización con una proyección** en `OrderDetails.LoadAsync` (fila 8): quita un JOIN cartesiano
  pero sigue siendo una sentencia; no mueve el conteo. Fuera de alcance; se nombra en el cierre por si el owner quiere su
  tarjeta.

## 3. Código a imitar

| Pieza | Imitar |
| --- | --- |
| Memo scoped por request de cliente y empresa | `src/Bootstrapper/QuotationWithholdingLookup.cs` (`customerMemo`, `companyMemo`, `FindCustomerAsync`, `FindCompanyAsync`): se mueve tal cual, con su `<para>` |
| Registro scoped de un adaptador en el composition root | `src/Bootstrapper/Registration/QuotationsRegistration.cs:408` (`AddScoped<IQuotationWithholdingLookup, …>`) |
| Prueba unitaria de «se lee una vez» con dobles de repositorio | `tests/Bootstrapper/Bootstrapper.UnitTests/QuotationWithholdingLookupTests.cs:237` (`TheCustomerIsReadOnceAcrossAgentCheckAndCustomerRates`) y `:271`, con `FakeCustomerRepository`/`FakeCompanyRepository` de `ShopifyAdaptersTestDoubles.cs` (`FindCalls`) |
| Construir `QuotationCustomerLookup` en una unitaria | `tests/Bootstrapper/Bootstrapper.UnitTests/QuotationCustomerLookupRegionTests.cs:50` |
| Contar sentencias de un request por la traza | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationsApiHarness.cs:79` (`StatementsOfAsync`) y la propia `RequestQueryBudgetApiTests` |
| Archivo compartido enlazado en todo `*.IntegrationTests` | `tests/Directory.Build.props` (líneas de `TenantDataPurgerRows.cs`, `StubPermissions.cs`) |
| Helper estático de `tests/Shared` con Npgsql y `TestContext.Current.CancellationToken` | `tests/Shared/TenantDataPurgerRows.cs` (namespace `Qep.Testing`, `internal static class`, `<summary>` que dice desde dónde se compila) |
| Obtener la cadena de conexión desde la fábrica de Store | `tests/Modules/Store/Modules.Store.IntegrationTests/StoreApiHarness.cs:113-115` (`IConfiguration.GetConnectionString("QepDatabase")`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con evidencia literal de RED y GREEN; «No inventar»; «La autoridad es el código» (el
  `<remarks>` se corrige con la medición nueva); commits con la línea `Session:`; nunca `main` ni push.
- `CLAUDE.md` § Verificación: el implementador corre build, unitarias e integración **filtrada por el nombre de sus pruebas**;
  nunca el gate ni la suite completa; una sola corrida de integración a la vez.
- `CLAUDE.md` § Convenciones del backend: los adaptadores entre módulos viven en el composition root (Bootstrapper); ningún
  módulo de negocio referencia a otro (`QuotationsLayerTests`).
- `CLAUDE.md` § Gotchas generales: `.cs` editados con la herramienta de edición (sin BOM ni mojibake); `dotnet format` no es
  gate; un build con pipe esconde el exit code.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica nueva se prueba con unitarias (el memo compartido va en
  `Bootstrapper.UnitTests`); `RequestQueryBudgetApiTests` usa el host compartido de su clase (`SharedQuotationsHost`), y las
  pruebas nuevas ahí corren con la configuración por defecto sin tocar nada global; `ShopifyPersistenceTests` presta par del
  pool (`RentAsync`) y la siembra deja filas nuevas de un tenant de prueba, que Respawn limpia (no edita filas sembradas);
  en Windows `$env:Seed__Enabled = "false"`.
- `.claude/rules/quotations-pos-catalog.md`: se carga al tocar `tests/Modules/Quotations/**`; ninguna de sus reglas cambia
  aquí (no hay contrato, redondeo ni PDF en juego).
- `.claude/rules/companies.md`: `CompanyReferenceLock` exige que la empresa exista en el tenant antes de guardar una cuenta de
  cobro; es el motivo de la siembra y su `<summary>` lo cita.
- `.claude/rules/sql-entre-modulos.md` (paths `src/Bootstrapper/**`, `tests/Bootstrapper/**`): no se agrega SQL crudo entre
  módulos; el memo usa los repositorios. `CompanySeed` sí nombra columnas de `companies.companies`: ahora en un solo lugar.
- `.claude/rules/infra-valkey-sesiones.md`: el precedente de `RequestQueryBudgetTests` (Tenancy): la métrica es la cantidad de
  viajes por request, no el tiempo.

## 5. Archivos

| Archivo | Responsabilidad |
| --- | --- |
| `src/Bootstrapper/QuotationRequestMemo.cs` (nuevo) | Memo scoped del agregado del cliente y de la empresa que leen los adaptadores de Quotations en un request |
| `src/Bootstrapper/QuotationWithholdingLookup.cs` | Lee cliente y empresa por el memo compartido; se le quitan sus diccionarios y los dos repositorios; el `<para>` del memo pasa a `QuotationRequestMemo` y aquí queda una línea que lo nombra |
| `src/Bootstrapper/QuotationCustomerLookup.cs` | `FindAsync` lee el cliente por el memo; `FindManyAsync` sin cambio |
| `src/Bootstrapper/QuotationCompanyLookup.cs` | `FindAsync` lee la empresa por el memo |
| `src/Bootstrapper/Registration/QuotationsRegistration.cs` | `services.AddScoped<QuotationRequestMemo>();` junto a los lookups, con una línea de por qué |
| `tests/Bootstrapper/Bootstrapper.UnitTests/QuotationRequestMemoTests.cs` (nuevo) | Unitarias: el cliente y la empresa se leen una vez entre los tres adaptadores de un mismo scope |
| `tests/Bootstrapper/Bootstrapper.UnitTests/QuotationWithholdingLookupTests.cs` | Sólo compila con el constructor nuevo (los casos no cambian) |
| `tests/Bootstrapper/Bootstrapper.UnitTests/QuotationCustomerBillingProfileRefTests.cs`, `QuotationCustomerLookupRegionTests.cs`, `QuotationCustomerWithRetentionTests.cs` | Sólo compilan con el constructor nuevo de `QuotationCustomerLookup` |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/RequestQueryBudgetApiTests.cs` | Dos pruebas nuevas (el cliente y la empresa se leen una vez al abrir cotización y pedido); `<remarks>` con la medición del 2026-12-19 y la nueva; topes sin cambio |
| `tests/Shared/CompanySeed.cs` (nuevo) | Inserta la fila mínima de `companies.companies` que `CompanyReferenceLock` exige, idempotente |
| `tests/Directory.Build.props` | Enlaza `Shared/CompanySeed.cs` en todo `*.IntegrationTests`, con su comentario de una línea |
| `tests/Modules/Store/Modules.Store.IntegrationTests/StorePersistenceTests.cs` | `SeedCompaniesOfAsync` llama a `CompanySeed.InsertAsync` por cada empresa; sin `INSERT` propio |
| `tests/Modules/Shopify/Modules.Shopify.IntegrationTests/ShopifyPersistenceTests.cs` | `ConfiguredStoreRoundTrips` llama a `CompanySeed.InsertAsync`; sin `INSERT` propio |

## 6. Pasos

Todos los comandos desde el worktree, con rutas absolutas. Integración: `Seed__Enabled=false` y Docker Desktop en el Mac
(`-e DOCKER_HOST=npipe://./pipe/kiri` en Windows). Una corrida de integración a la vez.

**Bloque 1 — lecturas repetidas del cliente y la empresa (pendiente 1, criterio 1).**

1. **RED de comportamiento (integración).** En `RequestQueryBudgetApiTests`, dos pruebas nuevas en el host compartido:
   - `OpeningAQuotationReadsItsCustomerAndItsCompanyOnce`
   - `OpeningAnOrderReadsItsCustomerAndItsCompanyOnce`

   Mismo arrange que las de tope (extrae a privados `OpenQuotationStatementsAsync()` / `OpenOrderStatementsAsync()` que
   devuelvan las sentencias del segundo GET, después del calentamiento, y úsalos también desde las dos pruebas de tope).
   Afirman que exactamente **una** sentencia lee el agregado del cliente y **una** el de la empresa, con un predicado privado
   sobre el texto (sugerido: `FROM customers.customers` + `customer_billing_profiles`, y `FROM companies.companies` +
   `company_bank_accounts`, que sólo traen las lecturas del agregado; no por el nombre del parámetro EF). El mensaje de la
   aserción es `Describe(statements)`. Corre
   `--filter "FullyQualifiedName~RequestQueryBudgetApiTests"`: las dos nuevas **rojas con 2 y 2**; la de cotización verde con
   24; la de pedido roja con 28. Guarda la salida literal.
2. **RED unitario.** `tests/Bootstrapper/Bootstrapper.UnitTests/QuotationRequestMemoTests.cs`, con un solo
   `QuotationRequestMemo` para los tres adaptadores, como en un mismo scope:
   - `TheCustomerLookupAndTheWithholdingLookupReadTheCustomerOnce`: `QuotationCustomerLookup.FindAsync` y después
     `QuotationWithholdingLookup.IsWithholdingAgentAsync` del mismo cliente → `FakeCustomerRepository.FindCalls == 1`, y
     `FindAsync` devuelve el cliente (no null).
   - `TheCompanyLookupAndTheWithholdingLookupReadTheCompanyOnce`: `QuotationCompanyLookup.FindAsync` y después
     `QuotationWithholdingLookup.ForCompanyMunicipalAsync` de la misma empresa → `FakeCompanyRepository.FindCalls == 1`.
   - `AnUnknownCustomerIsAskedOnceAcrossLookups`: un id que no existe da null en los dos y `FindCalls == 1` (el memo guarda
     también el «no existe», como hoy).

   RED: no compila (`CS0246` por `QuotationRequestMemo`). Guarda la salida.
3. **GREEN.** Crea `QuotationRequestMemo`:

   ```csharp
   internal sealed class QuotationRequestMemo(ICustomerRepository customers, ICompanyRepository companies)
   {
       public Task<Customer?> FindCustomerAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken);
       public Task<Company?> FindCompanyAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken);
   }
   ```

   con los dos diccionarios y el cuerpo de `FindCustomerAsync`/`FindCompanyAsync` que hoy están en
   `QuotationWithholdingLookup`. Constructores nuevos:
   `QuotationWithholdingLookup(QuotationRequestMemo memo, ITaxRateRepository taxRates, ITaxUnitValueRepository taxUnitValues)`,
   `QuotationCustomerLookup(ICustomerRepository repository, QuotationRequestMemo memo, ICustomerGeographyLookup geographyLookup, ICustomerTaxRateLookup taxRateLookup, ICustomerCompanyDirectory companies)`,
   `QuotationCompanyLookup(QuotationRequestMemo memo)`. Registra `services.AddScoped<QuotationRequestMemo>();` en
   `QuotationsRegistration.cs`. Ajusta los constructores de las cuatro unitarias existentes que los arman (sólo para que
   compilen). Antes de dar por bueno, revisa los llamadores de `IQuotationCustomerLookup.FindAsync` e
   `IQuotationCompanyLookup.FindAsync` (Quotations Application, `ProjectsQuotationSource`, `StoreBillingAccounts`,
   `WmsOrderReader`): si alguno crea o borra ese cliente o esa empresa en el mismo scope entre dos lecturas, el memo le
   cambiaría la respuesta; anótalo en el commit (no se espera ninguno: Quotations no escribe clientes ni empresas).
   GREEN: `dotnet test tests/Bootstrapper/Bootstrapper.UnitTests --filter "FullyQualifiedName~QuotationRequestMemoTests|FullyQualifiedName~QuotationWithholdingLookupTests|FullyQualifiedName~QuotationCustomer"`
   verde; luego `--filter "FullyQualifiedName~RequestQueryBudgetApiTests"`: las dos nuevas verdes; cotización verde con
   **22**; pedido rojo con **26** (esperado, § Decisiones abiertas). Guarda las dos salidas literales.
4. **`<remarks>` del tope.** Reescríbelo con la medición nueva y su fecha, sin borrar la del 2026-11-17:
   «Medido el 2026-12-19: `GET quotations/{id}` = 22, `GET orders/{id}` = 26. El pedido sumó 4 el 2026-12-11 (`3e1595485`,
   `AsSplitQuery` en `OrderRepository.WithAggregate`: el pedido y una sentencia por colección) y los dos bajaron 2 al compartir
   el memo del cliente y la empresa (`QuotationRequestMemo`). El tope del pedido espera la decisión del owner (tarjeta 578).»
   `QuotationDetailBudget` y `OrderDetailBudget` quedan en 25. Para cerrar el bloque, el build de `src/Api` sin errores `CS`.

**Bloque 2 — siembra compartida de la empresa (pendiente 2, criterio 2).** Refactor de pruebas sin comportamiento nuevo: el
«rojo» es la prueba existente corrida antes y después.

5. **Antes.** Corre y guarda: `dotnet test tests/Modules/Store/Modules.Store.IntegrationTests --filter "FullyQualifiedName~StorePersistenceTests"`
   (29 casos, verdes) y, aparte, `dotnet test tests/Modules/Shopify/Modules.Shopify.IntegrationTests --filter "FullyQualifiedName~ShopifyPersistenceTests.ConfiguredStoreRoundTrips"`
   (verde).
6. **Cambio.** Crea `tests/Shared/CompanySeed.cs`:

   ```csharp
   namespace Qep.Testing;

   internal static class CompanySeed
   {
       /// La fila mínima de companies.companies que CompanyReferenceLock exige para guardar una cuenta de cobro: activa, CO/NIT,
       /// tax_id derivado del id, la primera ciudad de geography.cities. Idempotente (ON CONFLICT (id) DO NOTHING).
       public static Task InsertAsync(string connectionString, Guid tenantId, Guid companyId);
   }
   ```

   con Npgsql y `TestContext.Current.CancellationToken`, parámetros nombrados (sin interpolar en el SQL), el mismo `INSERT` de
   Store. Enlázalo en el primer `ItemGroup` de `tests/Directory.Build.props` con una línea de comentario. En Store,
   `SeedCompaniesOfAsync` toma la cadena como en `StoreApiHarness.cs:113-115` y llama `CompanySeed.InsertAsync` por cada
   empresa distinta; en Shopify, `ConfiguredStoreRoundTrips` llama `CompanySeed.InsertAsync(database.GetConnectionString(), store.TenantId, company)`
   en lugar del `ExecuteAsync` con el `INSERT`; conserva su comentario del candado. Quita los `using` que queden sin uso.
7. **Después.** Las mismas dos corridas del paso 5, verdes con el mismo número de casos. Comprueba que no queda ningún
   `INSERT INTO companies.companies` en `tests/Modules/Store` ni en `tests/Modules/Shopify` (`grep -rn`), y que
   `git diff --cached` no trae mojibake. Build de `src/Api` (los dos proyectos de prueba compilan el enlace).

**Cobertura:** criterio 1 → pasos 1–4 (la del tope queda roja con 26 y su motivo, a la espera de § Decisiones abiertas);
criterio 2 → pasos 5–7; criterio 3 → no aplica a la rama (§ 1).

Commits sugeridos: `test(quotations): …` (paso 1), `perf(bootstrapper): share the customer and company memo across quotation lookups`
(pasos 2–3, con la unitaria), `test(quotations): record the 2026-12-19 query budget measurement` (paso 4),
`test: share the company seed of the Store and Shopify persistence tests` (pasos 5–7). Cada uno con la línea `Session:` que
pase quien lo lanza.

## 7. Atajos prohibidos

- **Subir `OrderDetailBudget` (o los dos topes) sin la decisión del owner**, aunque la regla del propio archivo
  («redondeado hacia arriba al múltiplo de 5») dé 30.
- **Filtrar sentencias del contador** (excluir las del split, las del stub de auth o las de un esquema) para que el conteo
  quepa: el contador mide lo mismo que Tempo.
- **Saltar, borrar o marcar `Skip` la prueba del tope**, o moverla a otra clase o categoría que el gate no corra.
- **Quitar el `AsSplitQuery`** o cambiar `OrderRepositorySplitQueryTests` sin la decisión del owner.
- **Memo de ciudades o de cualquier lectura que sólo coincide por los datos de la prueba:** ajustar el código al dato de
  prueba no ahorra nada en producción.
- **Cachear cliente o empresa más allá del request** (singleton, `IMemoryCache`, Valkey): cambia la frescura de lo que la
  pantalla ve; el memo es scoped.
- **Copiar el helper en cada módulo** o dejar una copia del `INSERT` en Store o Shopify; o crear un proyecto de apoyo cuando
  el repo enlaza archivos desde `tests/Directory.Build.props`.
- **Interpolar valores en el SQL del helper** en vez de parámetros.
- **Tocar las pruebas de migración de Companies o la réplica de Quotations** para usar el helper: prueban esquemas distintos
  al de hoy (§ 2.2 C).
- **Correr el gate o la suite completa** desde el implementador.

## 8. Lo que queda al criterio del implementador

- El nombre exacto de los privados de arrange en `RequestQueryBudgetApiTests` y del predicado que reconoce la lectura de un
  agregado, mientras no dependa del nombre del parámetro EF.
- Si `QuotationRequestMemo` expone los métodos como `async` con los diccionarios o con otro mapa equivalente, mientras guarde
  la instancia del repositorio y memoice el «no existe».
- El texto de los `<summary>` (en español colombiano, tuteando si se dirige al lector) y del comentario en
  `tests/Directory.Build.props`.
- Si `CompanySeed.InsertAsync` recibe además un nombre opcional; ninguna prueba de hoy lo necesita, así que lo esperable es
  que no.
- El orden de los commits dentro de cada bloque, mientras RED quede antes que GREEN con evidencia literal.

## Decisiones abiertas

**El tope de consultas del detalle de un pedido** (la decisión que la tarjeta ya le reserva al owner). Con el plan aplicado, el
pedido queda en 26 sentencias contra un tope de 25; la diferencia es el `AsSplitQuery` que pidió la tarjeta del 2026-12-11
(4 sentencias). La cotización queda en 22, dentro de su tope.

- **A. Recomendada: subir sólo `OrderDetailBudget` a 30**, que es lo que da la regla escrita del archivo (conteo medido
  redondeado hacia arriba al múltiplo de 5), con el `<remarks>` que dice que 4 de las 26 son el split y que se aceptan por
  el producto cartesiano que evita. `QuotationDetailBudget` sigue en 25. Por qué: respeta una decisión que ya está en el código
  por tarjeta, mantiene la prueba como techo contra regresiones con la misma regla que tienen hoy los dos topes, y no obliga a
  rediseñar otro módulo para pagar un costo que se eligió. Costo: un cambio de una constante y su comentario. Lo que deja:
  4 sentencias de holgura en el pedido, que es la misma holgura relativa que la regla le da a cualquier tope.
- **B. Mantener 25 y quitar una sentencia más en otro lado**: una sola lectura ciudades + departamentos (JOIN) en Geography,
  usada por `QuotationGeographyLookup` y `CustomerGeographyLookup` (pedido 26 → 24). Ahorra viajes reales, pero exige un
  método nuevo en el repositorio de otro módulo y tocar dos adaptadores para compensar un costo que no causó la regresión, y
  deja el tope sin holgura: el próximo cambio legítimo lo vuelve a poner rojo.
- **C. Quitar el `AsSplitQuery` sólo en `FindUntrackedByIdAsync`** (la lectura del detalle): pedido 26 → 22. Contradice el
  criterio 2 de la tarjeta del 2026-12-11 («`WithAggregate` usa `AsSplitQuery`») y trae de vuelta el producto cartesiano
  líneas × partes × comprobantes × retenciones en la lectura más frecuente del pedido. Sólo tiene sentido si el owner decide
  que con Postgres en otro nodo los viajes pesan más que las filas repetidas, el mismo criterio por el que
  `CustomerRepository.FindAsync` usa `AsSingleQuery` a propósito; en ese caso conviene medirlo con un pedido grande antes.

Si el owner elige A o C, es un paso más sobre esta misma rama (la constante y el `<remarks>`, o el `WithAggregate` y su
prueba), con la prueba del tope como RED/GREEN.

## Desviaciones registradas al implementar (2026-12-20)

- (a) Por la decisión del owner (APROBADO 2026-12-19, opción A), `OrderDetailBudget` sube a 30 y `QuotationDetailBudget` queda en 25, con el pedido en 26 y la cotización en 22; el spec decía «el plan no sube el tope».
- (b) `QuotationCustomerLookupContactsTests.cs` también se tocó, sólo por el constructor nuevo, para que compile.
- (c) Store tiene 31 casos: el spec contó 29 atributos, pero hay un `Theory` con 3 `InlineData`.
- (d) Revisión de llamadores de Quotations Application: Quotations no referencia Customers ni Companies y no crea ni borra clientes ni empresas, así que el memo no le cambia ninguna respuesta.
