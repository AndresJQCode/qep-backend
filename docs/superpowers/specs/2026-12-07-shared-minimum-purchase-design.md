# Mínimo de compra compartido con Pedidos y montos por defecto que no se borran

Tarjeta `[backend]` de Lulo CRM «Mínimo de compra compartido con Pedidos y montos por defecto que no se borran». Rama
`feature/shared-minimum-purchase`, desde `develop` `40912724f`. Rebanada 4 de 7 de la necesidad. Habilita
<https://trello.com/c/ilfXdG1P>.

## 1. Qué y por qué

Pedido literal de la tarjeta:

> **Qué y por qué.** Dos problemas verificados en `develop`:
> 1. Un tenant sólo con el módulo Pedidos no puede leer ni guardar el mínimo de compra (`GET/PUT /quotations/settings` exigen
>    el módulo `quotations`: `GetQuotationSettings.cs:19-20`, `UpdateQuotationSettings.cs:54-55`), aunque sus pedidos sí lo
>    aplican (`OrderPricingRecalculation.cs:75`). El owner quiere una sola configuración que por base actualice las dos.
> 2. Bug: `QuotationSettingsStore.LockRowAsync` (`Infrastructure/Persistence/QuotationSettingsStore.cs:161-167`) crea la fila
>    con `minimum_units = 6` pero **sin** filas en `tenant_minimum_totals`. Un tenant sin fila leía `QuotationSettings.Default`
>    (6, COP 500000, USD 200); tras guardar Pedidos (`SetOrderSettingsAsync`), la tarifa de envío (`SetFreightTaxRateIdAsync`,
>    también desde `CompanyDefaultTaxRates`) o los modos de cobro del envío (`SetFreightChargeModesAsync`), queda (6, {}) y
>    pierde los montos en silencio.
>
> **Contrato aprobado por el owner (2026-12-07, https://trello.com/c/KQ8sv9Sn):**
> - Rutas: `GET/PUT /api/v1/tenants/{tenantId}/quotations/settings` (`tenancy.settings.read` / `tenancy.settings.update`) — ya
>   existen, cambian: exigen `QuotationsModuleSets.QuotationsOrOrders` en vez de sólo `quotations`. Mismo cuerpo y respuesta.
> - La fila de configuración nace con los mismos valores que se leían sin ella (`QuotationSettings.Default`, montos incluidos),
>   sea cual sea el guardado que la crea.
> - Lo que no cambia: las reglas del mínimo (`QuotationMinimumPurchase.IsMet`), las validaciones (unidades ≥ 1), los defaults
>   de tenants nuevos `(1, {})`, `GET/PUT /orders-settings`.
>
> **Fuera de esta rebanada:** dónde se ve la card (frontend, misma rebanada).

**Criterios de aceptación** (copiados de la tarjeta):

- Un tenant con `orders` y sin `quotations` lee y guarda `/quotations/settings`; uno sin ninguno de los dos recibe 403
  `tenancy.module_not_enabled`.
- En un tenant sin fila, guardar `/orders-settings`, `/carriers/freight-tax-rate` o `/carriers/freight-charge-modes` deja
  `GET /quotations/settings` con COP 500000 y USD 200 (prueba de integración por cada camino).
- Un tenant con fila existente no cambia.

**Lo verificado en el código para esta rebanada:**

- Los defaults de tenants nuevos `(1, {})` los siembra `src/Bootstrapper/QuotationsNewTenantProvisioning.cs` llamando a
  `IQuotationSettingsStore.SaveAsync` con `new QuotationSettings(QuotationSettings.NewTenantMinimumUnits, {})`, dentro de su
  transacción. Ese camino pasa por `LockRowAsync`, así que el cambio **no** debe sembrar montos cuando quien crea la fila es
  `SaveAsync` (ver §2.2).
- Escritores de `quotations.tenant_quotation_settings` / `tenant_minimum_totals` fuera de las migraciones: sólo
  `QuotationSettingsStore` (los cuatro `Set*/SaveAsync`). Lo llaman `UpdateQuotationSettingsHandler`, `UpdateOrderSettingsHandler`,
  `SetFreightTaxRateHandler`, `SetFreightChargeModesHandler`, `QuotationsNewTenantProvisioning` y `CompanyDefaultTaxRates`
  (Bootstrapper, `SetFreightTaxRateIdAsync` con el `QuotationsDbContext` enrolado en la transacción de Catalog). Ningún
  adaptador de Bootstrapper ni Store escribe esas tablas con SQL propio (`ShopifyShippingLookup` sólo lee la tasa).
- `TenantModuleGuard.EnsureAnyEnabledAsync` + `QuotationsModuleSets.QuotationsOrOrders` ya es el patrón de la configuración
  compartida (transportadoras, fletes, PDF, canales de WhatsApp) y ya responde 403 `tenancy.module_not_enabled` sin ninguno
  de los dos (`TenantModulesQuotationsApiTests.ShippingOptionsAreForbiddenWithoutQuotationsNorOrders`).
- Prueba existente que cambia por el contrato: `QuotationSettingsApiTests.WithTheQuotationsModuleOffGetAndPutAreModuleNotEnabled`
  apaga sólo `quotations` y espera 403; con el contrato nuevo ese tenant (que conserva `orders`) recibe 200. Se reescribe para
  apagar los dos (§6, paso 1). Ninguna prueba existente afirma la fila sin montos tras un guardado de pedidos o de envío
  (barrido de `MinimumPurchase.(Met|MissingTotal|MinimumTotal)` y de `quotations/settings` en `tests/`).

**Límite: no hay migración de datos.** Las filas que el bug ya dejó en `(6, {})` en producción **no** se reparan: la tarjeta no
lo pide, y reponer montos en una fila existente no distingue un tenant afectado por el bug de uno que borró sus montos a
propósito desde el formulario. Este cambio sólo evita que pase de nuevo. Ninguna migración nueva: ningún `Up` borra ni pisa
datos (regla dura de `CLAUDE.md`). Si el owner quiere reparar las afectadas, es otra tarjeta con su decisión.

Prototipo: la tarjeta no trae.

Necesidad: https://trello.com/c/KQ8sv9Sn

## 2. Diseño

Todo vive en el módulo `Quotations`. No hay ruta, permiso, puerto, tabla, columna ni capa nueva; la interfaz
`IQuotationSettingsStore` no cambia (los fakes que la implementan no se tocan).

### 2.1 Guarda de módulo (`Application`, `GetQuotationSettings.cs` y `UpdateQuotationSettings.cs`)

En los dos handlers, `TenantModuleGuard.EnsureEnabledAsync(…, TenantModuleKeys.Quotations, …)` pasa a
`TenantModuleGuard.EnsureAnyEnabledAsync(tenantModules, tenantId, QuotationsModuleSets.QuotationsOrOrders, cancellationToken)`,
en el mismo lugar (después de autorizar, antes de validar en el `PUT`). Es la copia exacta de `SetFreightTaxRateHandler`. El
comentario de `QuotationsModuleSets` suma «el mínimo de compra» a la lista de configuración compartida, con el motivo: los
pedidos lo aplican (`OrderPricingRecalculation`).

### 2.2 La fila nace con sus montos (`Infrastructure`, `QuotationSettingsStore.LockRowAsync`)

Firma nueva del método privado:

```csharp
private async Task<TenantQuotationSettingsRow> LockRowAsync(
    Guid tenantId, QuotationSettings seedIfMissing, string caller, CancellationToken cancellationToken)
```

Cuerpo, en este orden y dentro de la transacción del llamador (la comprobación de `CurrentTransaction` se queda igual):

1. `var created = await dbContext.Database.ExecuteSqlAsync($"INSERT INTO quotations.tenant_quotation_settings (tenant_id, minimum_units) VALUES ({tenantId}, {seedIfMissing.MinimumUnits}) ON CONFLICT (tenant_id) DO NOTHING", ct) == 1;`
   — `ExecuteSqlAsync` devuelve las filas afectadas: 1 si esta transacción creó la fila, 0 si ya existía o si otra transacción
   concurrente la creó (el `ON CONFLICT` espera su commit y cede).
2. Sólo si `created`: por cada `(currency, amount)` de `seedIfMissing.MinimumTotals`, un
   `ExecuteSqlAsync($"INSERT INTO quotations.tenant_minimum_totals (tenant_id, currency, amount) VALUES ({tenantId}, {currency}, {amount})", ct)`.
   SQL crudo y no `dbContext.TenantMinimumTotals.Add`: `SaveAsync` lee los hijos de la base justo después y un `Add` pendiente
   no se vería, se duplicaría en el `ChangeTracker`.
3. El `SELECT … FOR UPDATE` de hoy, sin cambios (mismas columnas: regla de `quotations-pos-catalog`).

Llamadores:

| Método | `seedIfMissing` | Por qué |
| --- | --- | --- |
| `SetFreightTaxRateIdAsync` | `QuotationSettings.Default` | La fila nace con lo que se leía sin ella (contrato). |
| `SetFreightChargeModesAsync` | `QuotationSettings.Default` | Ídem. |
| `SetOrderSettingsAsync` | `QuotationSettings.Default` | Ídem. |
| `SaveAsync` | `new QuotationSettings(settings.MinimumUnits, NoTotals)` | El documento recibido reemplaza todo: sembrar montos para que el diff los borre en la misma transacción no aporta. Con el sembrado vacío, `SaveAsync` hace exactamente lo de hoy y su resultado sigue siendo el cuerpo recibido; el alta de tenant (`(1, {})`) queda igual. |

`NoTotals` es un `private static readonly IReadOnlyDictionary<string, decimal>` vacío de la clase (`StringComparer.Ordinal`).

**Atomicidad y concurrencia.** Fila y montos se insertan en la misma transacción del llamador, así que quedan juntos o no
quedan. Dos primeros guardados a la vez: el segundo `INSERT … ON CONFLICT` espera el commit del primero, recibe 0 y no siembra;
nunca hay dos inserciones de los mismos montos (sin `23505` en `PK_tenant_minimum_totals`). Una fila que ya existe nunca recibe
montos: un tenant que borró los suyos (o una fila que quedó en `(6, {})` por el bug) se queda como está.

`CompanyDefaultTaxRates` no cambia: su `SetFreightTaxRateIdAsync` corre en la conexión y transacción de Catalog
(`UseTransactionAsync`), así que el `INSERT` de los montos entra en esa misma transacción.

### 2.3 Alternativas descartadas

- **Camino corto: sembrar los montos en `GetAsync` cuando la fila no tiene hijos** (o leer `Default` si no hay montos). Descartado:
  confunde «el tenant borró sus montos» con «nunca los tuvo», y un `GET` no escribe. Además es un atajo no aprobado.
- **Un solo `INSERT` con CTE (`WITH created AS (INSERT … RETURNING) INSERT INTO tenant_minimum_totals SELECT …`).** Válido en
  Postgres, pero mete la lista de monedas en un `unnest` de arreglos y es más difícil de leer; dos sentencias en la misma
  transacción dan la misma atomicidad.
- **`ON CONFLICT DO NOTHING` también en los montos, sin mirar si se creó la fila.** Descartado: reviviría montos que el tenant
  borró en una fila existente.
- **Migración que repare las filas `(6, {})` ya afectadas.** Fuera de la tarjeta y, en un `Up`, un `INSERT` sobre filas
  existentes que no distingue el bug de una decisión del tenant (ver §1, «Límite»).
- **Mover los montos por defecto a la migración (`DEFAULT` de columna o trigger).** Un trigger es lógica nueva en la base, fuera
  del patrón del store; y el `(1, {})` del alta tendría que borrarlos.
- **Un guard de módulo distinto para el `GET` (leer con `orders`, guardar sólo con `quotations`).** El contrato aprobado pide
  `QuotationsOrOrders` en los dos.

## 3. Código a imitar

| Pieza | Imitar |
| --- | --- |
| Guarda `EnsureAnyEnabledAsync` en los dos handlers | `src/Modules/Quotations/Modules.Quotations.Application/SetFreightTaxRate.cs` (líneas 31-33) |
| SQL crudo dentro de la transacción del store | el propio `LockRowAsync` de `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationSettingsStore.cs` |
| Pruebas unitarias de la guarda | `tests/Modules/Quotations/Modules.Quotations.UnitTests/SharedShippingModuleGuardTests.cs` |
| Prueba de integración de «sólo pedidos» / «ninguno de los dos» | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/TenantModulesQuotationsApiTests.cs` (`OrdersAndShippingOptionsSurviveHidingQuotations`, `ShippingOptionsAreForbiddenWithoutQuotationsNorOrders`) |
| Carrera determinista con otra transacción abierta | `QuotationSettingsApiTests.APutRacingAnotherFirstSaveWaitsAndReplacesItsWholeDocument` (mismo archivo, `RentAsync` + `WaitUntilABackendWaitsOnALockAsync`) |
| Llamadas a `/carriers/freight-tax-rate` y `/freight-charge-modes` | `CarrierApiTests.SavingMinimumPurchaseKeepsTheFreightTaxRate` y `PutFreightChargeModesAsync` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con evidencia literal de RED y GREEN; no inventar; **el `Up` de una migración nunca borra
  datos** (esta rebanada no trae migración); commits con `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Convenciones: aislamiento de tenant en doble capa (la autorización del handler no se toca; el guard de módulo
  sigue después de `QuotationsAuthorization.EnsureAuthorized`); ningún status HTTP a mano (403 sale de `TenantModuleGuard`).
- `.claude/rules/quotations-pos-catalog.md`: un `FromSql` crudo lista todas las columnas mapeadas (el `SELECT … FOR UPDATE` no
  cambia de columnas).
- `.claude/rules/pruebas-y-entorno-local.md`: lógica con puertos dobles va en `*.UnitTests` (la guarda); una prueba compartida
  (`sharedHost.StartTestAsync()`) sólo con configuración por defecto y sin SQL sin tenant; la que abre otra conexión y espera
  locks usa `RentAsync()` como la carrera existente; `$env:Seed__Enabled = "false"` en esta máquina; integración filtrada por
  nombre mientras se itera.
- `.claude/rules/tenancy-y-servicios.md`: el alta de tenant (`INewTenantProvisioning`) deja `(1, {})`; no se toca.
- `.claude/rules/sql-entre-modulos.md` y `buyers-store.md`: revisados; ningún adaptador de Bootstrapper ni de Store lee o
  escribe `tenant_minimum_totals` por nombre, así que no hay amarre nuevo.
- Workspace `CLAUDE.md` § Presupuesto de pruebas: un solo bloque; el gate (`.\scripts\test-feature.ps1`) lo corre quien cierra
  la rama, no el implementador.

## 5. Archivos

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Quotations/Modules.Quotations.Application/GetQuotationSettings.cs` | Modificar: guard `EnsureAnyEnabledAsync(QuotationsOrOrders)`. |
| `src/Modules/Quotations/Modules.Quotations.Application/UpdateQuotationSettings.cs` | Modificar: ídem, antes de validar. |
| `src/Modules/Quotations/Modules.Quotations.Application/QuotationsModuleSets.cs` | Modificar: comentario, el mínimo de compra entra en la configuración compartida. |
| `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationSettingsStore.cs` | Modificar: `LockRowAsync(tenantId, seedIfMissing, …)` siembra los montos sólo si crea la fila; los cuatro llamadores pasan su semilla; `NoTotals`. |
| `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationSettingsModuleGuardTests.cs` | Crear: la guarda de los dos handlers con dobles (sólo pedidos, sólo cotizaciones, ninguno). |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationSettingsApiTests.cs` | Modificar: reescribir la prueba del módulo apagado (los dos apagados); sumar las de sólo pedidos, los tres caminos que crean la fila, la fila existente, el primer guardado sin montos y la carrera. |

No cambia: `IQuotationSettingsStore`, `FixedQuotationSettingsStore` (`QuotationsTestDoubles.cs`),
`FakeQuotationSettingsStore` (`ShopifyAdaptersTestDoubles.cs`), `RecordingStore` (`QuotationsNewTenantProvisioningTests.cs`),
`QuotationsNewTenantProvisioning`, `CompanyDefaultTaxRates`, endpoints, DTOs, `docs/estado.md` (se actualiza en `develop` al
mergear).

## 6. Pasos

Un solo bloque, un implementador. Cada paso: prueba primero (RED con la salida literal), cambio, GREEN. Integración filtrada:
`dotnet test tests/Modules/Quotations/Modules.Quotations.IntegrationTests --filter "FullyQualifiedName~QuotationSettingsApiTests.<Nombre>"`.
Al final del bloque, la clase `QuotationSettingsApiTests` completa una vez, más `QuotationSettingsPersistenceTests`,
`CarrierApiTests` y `OrderSettingsApiTests` filtradas por clase (tocan la misma fila), y `Bootstrapper.UnitTests` filtrada por
`QuotationsNewTenantProvisioningTests`.

### Paso 1 — Guarda de módulo compartida (criterio 1)

Pruebas primero, en `QuotationSettingsModuleGuardTests.cs` (unitarias; construyen los handlers con `FixedQuotationSettingsStore`,
`StubExecutionContext(Guid.CreateVersion7(), TenantId)`, `NoOpQuotationsUnitOfWork`, `NoOpQuotationAuditPublisher`,
`new FixedClock(…)` y `new UpdateQuotationSettingsValidator()`):

- `TheMinimumPurchaseIsReadableWithOnlyOrdersOn` — `GetQuotationSettingsHandler` con `FixedTenantModules.WithoutQuotations`
  devuelve el documento de `QuotationSettings.Default` (6, COP 500000, USD 200). RED hoy: `RequestForbiddenException`.
- `TheMinimumPurchaseIsSavableWithOnlyOrdersOn` — `UpdateQuotationSettingsHandler` con `WithoutQuotations` y cuerpo
  `(3, {COP: 100})` devuelve `(3, {COP: 100})` y el store guardó eso. RED hoy: `RequestForbiddenException`.
- `TheMinimumPurchaseIsReadableWithOnlyQuotationsOn` — con `FixedTenantModules.WithoutOrders`, el `GET` responde (verde ya hoy:
  amarra que no se rompe la otra cara).
- `TheMinimumPurchaseIsForbiddenWithNeitherModuleOn` — `GET` y `PUT` con `WithoutQuotationsNorOrders` lanzan
  `RequestForbiddenException` con `TenantModuleGuard.ModuleNotEnabledCode`.

Integración, en `QuotationSettingsApiTests` (`sharedHost.StartTestAsync()`):

- `AnOrdersOnlyTenantReadsAndSavesTheMinimumPurchase` — `DisableModuleAsync(…, TenantModuleKeys.Quotations)`; `GET` 200 con
  el por defecto; `PUT {minimumUnits: 4, minimumTotals: {COP: 1000}}` 200; `GET` devuelve `(4, {COP: 1000})`. RED hoy: 403.
- Reescribir `WithTheQuotationsModuleOffGetAndPutAreModuleNotEnabled` como
  `WithoutQuotationsNorOrdersGetAndPutAreModuleNotEnabled`: apaga `Quotations` **y** `Orders`; mismo 403
  `tenancy.module_not_enabled` en `GET` y `PUT`. (Con sólo `quotations` apagado pasaría a 200: la prueba vieja queda roja con el
  cambio, y es el contrato aprobado.)

Cambio: §2.1 en los dos handlers y el comentario de `QuotationsModuleSets`. Commit `feat(quotations): share the minimum purchase settings with the orders module`.

### Paso 2 — La fila nace con los montos por defecto (criterios 2 y 3)

Pruebas primero, en `QuotationSettingsApiTests`. Todas parten de `RegisterTenantAsync` (que deja al tenant **sin** fila) y
terminan con `GET /quotations/settings`:

- `SavingOrderSettingsOnATenantWithoutRowKeepsTheDefaultTotals` — `PUT /orders-settings` con los tres booleanos; después
  `(6, {COP: 500000, USD: 200})`. RED hoy: `(6, {})`.
- `SavingTheFreightTaxRateOnATenantWithoutRowKeepsTheDefaultTotals` — con `catalog.tax_rate.read`/`.manage`,
  `CreateTaxRateAsync(client, tenantId, "IVA 19", 19)` y `PUT /carriers/freight-tax-rate {taxRateId}` (una tasa real: `null`
  sobre `null` no escribe); después `(6, {COP: 500000, USD: 200})`. RED hoy: `(6, {})`.
- `SavingFreightChargeModesOnATenantWithoutRowKeepsTheDefaultTotals` — `PUT /carriers/freight-charge-modes
  {enabledModes: ["Charged"]}`; después `(6, {COP: 500000, USD: 200})`. RED hoy: `(6, {})`.
- `AnExistingRowWithoutTotalsIsNotRefilled` — `PUT /quotations/settings {6, {}}` (crea la fila sin montos, como un tenant que
  los borró), luego `PUT /orders-settings`, `/carriers/freight-charge-modes` y `/carriers/freight-tax-rate`; después sigue
  `(6, {})`. Verde hoy y verde después: amarra «nunca revivir» y «un tenant con fila existente no cambia».
- `AFirstSaveWithoutTotalsStoresExactlyThatBody` — tenant sin fila, `PUT /quotations/settings {1, {}}` (el mismo cuerpo que
  siembra el alta de tenant); después `(1, {})`. Verde hoy y después: amarra que `SaveAsync` no siembra y que el `(1, {})` de
  los tenants nuevos no cambia. `PutReplacesTheWholeDocument` y las dos carreras existentes siguen cubriendo «el resultado es
  exactamente el cuerpo».
- `AFirstOrderSettingsSaveRacingAnotherFirstSaveDoesNotSeedTotals` — con `RentAsync()` (abre otra conexión y espera locks,
  como `APutRacingAnotherFirstSaveWaitsAndReplacesItsWholeDocument`): otra transacción inserta la fila `(tenant, 9)` **sin**
  montos y no confirma; se lanza `PUT /orders-settings`; `WaitUntilABackendWaitsOnALockAsync`; se confirma la otra. El `PUT`
  responde 200 y el `GET` da `(9, {})`: quien no creó la fila no siembra. Verde hoy (no siembra nadie) y debe seguir verde: es
  la prueba de que el sembrado depende del `INSERT` propio.
- `TwoConcurrentFirstSavesOfDifferentDocumentsNeverFailNorDuplicateTotals` — tenant sin fila, `Task.WhenAll` de
  `PUT /orders-settings` y `PUT /carriers/freight-charge-modes`; los dos 200 (o 412, nunca 500) y el `GET` da exactamente
  `(6, {COP: 500000, USD: 200})`.

Cambio: §2.2 en `QuotationSettingsStore`. Commit `fix(quotations): seed the default minimum totals when a settings save creates the row`.

## 7. Atajos prohibidos

Lista base: `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.23.0/docs/atajos.md`. En esta tarjeta, en concreto:

- Arreglar la lectura en vez de la escritura (devolver `Default` en `GetAsync` cuando la fila no tiene montos).
- Sembrar los montos con `ON CONFLICT DO NOTHING` sin condicionar a que esta transacción creó la fila, o en un camino fuera de
  la transacción del llamador.
- Copiar el `INSERT` de los montos en cada `Set*` en vez de dejarlo en `LockRowAsync`.
- Escribir `6`, `500000` o `200` a mano: la semilla es `QuotationSettings.Default`.
- Una migración (de datos o de esquema): no la pide la tarjeta y un `Up` no pisa datos.
- Quitar o debilitar las pruebas existentes de carrera o de documento completo; borrar la prueba del módulo apagado en vez de
  reescribirla para los dos módulos.
- Editar los `.cs` con `Set-Content`/`Out-File` de PowerShell (mojibake): sólo con la herramienta de edición.

## 8. Lo que queda al criterio del implementador

- Un `INSERT` por moneda o uno solo con varias tuplas `VALUES` (con la interpolación de `ExecuteSqlAsync`, parametrizado).
- El texto de los comentarios de `LockRowAsync` y `QuotationsModuleSets` (en español, tuteando, con el motivo).
- Si las pruebas nuevas de integración comparten un ayudante local (`GetSettingsAsync`, `PutOrderSettingsAsync`) dentro de
  `QuotationSettingsApiTests`; no se suben al harness.
- El valor del `FixedClock` y los nombres de constantes de las pruebas unitarias.
