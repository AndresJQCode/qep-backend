# España en tasas de impuesto: tipos, IVA precargado y valor de la UVT en las opciones

- **Tarjeta:** [backend] «España en tasas de impuesto: tipos, IVA precargado y valor de la UVT en las opciones»,
  <https://trello.com/c/DKqZvgfL>. Rebanada 6 de 7.
- **Rama:** `feature/spain-tax-rates`, desde `develop` `9400fbd8e`.
- **Consumidor:** `qep-frontend` (pantalla `/settings/tax-rates`). El formulario es de otra tarjeta.
- **Despliegue:** el backend sale antes que el frontend. El campo nuevo de las opciones es aditivo. No hay migración.

## 1. Qué y por qué

### Pedido (copia literal)

> Qué y por qué. En /settings/tax-rates no aparece «Nueva tasa» para un tenant con empresa española: TaxCountries.All = [Colombia] y GetTaxRateOptions sólo ofrece países de la tabla ∩ países de las empresas. El owner quiere tasas en España (y más países a futuro, agregándolos a la tabla), con IVA precargado y el valor de la UVT a modo informativo. Necesidad: https://trello.com/c/KQ8sv9Sn. Rebanada 6 de 7.
> Prototipo: https://claude.ai/artifact/QkhAM4iWGkLePb5FfA9SAH, mesas Main, CoRetencion, EsIva, EsRetencion. (No lo abras: es backend.)
> Contrato aprobado por el owner (2026-12-07):
> - TaxCountries suma ES: TaxUnitName = null, TaxCurrency = "EUR", tipos IVA (Adds, sin decimales, sin base mínima, National) y Retencion (Withholds, con decimales, sin base mínima, National) — tipo Retencion propuesto.
> - GET /api/v1/tenants/{tenantId}/catalog/tax-rate-options (catalog.tax_rate.read): cada país suma taxUnitValue: { year: number, value: number, isCurrentYear: boolean } | null. Lo elige el backend: el valor del año en curso según el calendario del tenant (isCurrentYear = true); si no hay, el del año más reciente anterior (false); null si el país no tiene unidad o no hay ningún valor cargado (lo carga el operador en /operator/tax-units). Así el navegador no calcula fechas.
> - POST /catalog/tax-rates sigue igual: «Efecto» del formulario sólo filtra los tipos por behavior.
> - IVA precargado: al crear una empresa que cobra IVA (mismo disparo que hoy CompanyDefaultTaxRateSeeding.Applies), si su país tiene defaults en la tabla y el tenant no tiene IVA activo de ese país: España → «IVA 21 %» 21, «IVA 10 %» 10, «IVA 4 %» 4, «Exento» 0; Colombia sigue «IVA 19 %», «IVA 5 %», «Exento». Generaliza EnsureColombianVatAsync sin cambiar el comportamiento colombiano. La tasa del envío sólo se fija si está vacía (como hoy), con la general del país (19 / 21).
> - Lo que no cambia (owner: «no se puede dañar los IVA y configuraciones existentes»): tasas guardadas, sus tipos y municipios; ReteICA por empresa y por municipio; WithholdingCandidates (ya filtra por país y moneda de la empresa); Siigo y exportes; los errores de hoy (catalog.tax_rate.*, incluido tax_unit_value_missing).
> Criterios de aceptación:
> - Un tenant con una empresa ES ve ES en las opciones con IVA y Retencion y puede crear las dos; una Retencion con municipio o base mínima responde el 422 que hoy da un tipo nacional sin base.
> - Crear una empresa ES que cobra IVA crea las 4 tasas una sola vez (crear otra empresa ES no duplica; nombres repetidos se saltan como hoy).
> - taxUnitValue de CO trae el valor del año en curso, o el anterior con isCurrentYear = false, o null sin valores.
> - Las pruebas existentes de tasas, empresas, retenciones y Siigo pasan sin cambios.
> Fuera de esta rebanada: discriminar el IVA en EUR (rebanada 7); el formulario (frontend).
> Decisiones pendientes del owner: ninguna.

Prototipo: https://claude.ai/artifact/QkhAM4iWGkLePb5FfA9SAH, mesas Main, CoRetencion, EsIva, EsRetencion.

Necesidad: https://trello.com/c/KQ8sv9Sn

### Criterios de aceptación (numerados para los pasos)

- **CA1.** Un tenant con una empresa ES ve ES en las opciones con `IVA` y `Retencion`, y puede crear las dos.
- **CA2.** Una `Retencion` con municipio responde 422 `catalog.tax_rate.city_not_allowed`, y con base mínima 422
  `catalog.tax_rate.minimum_base_not_allowed`: los mismos códigos que hoy da el IVA de CO (nacional y sin base).
- **CA3.** Crear una empresa ES que cobra IVA crea «IVA 21 %», «IVA 10 %», «IVA 4 %» y «Exento» una sola vez; otra empresa ES no
  duplica; un nombre + porcentaje que ya existe se salta, como hoy. La del envío se fija sólo si está vacía, con la de 21.
- **CA4.** `taxUnitValue` de CO trae el valor del año en curso del calendario del tenant (`isCurrentYear = true`), o el del año más
  reciente anterior (`false`), o `null` sin valores. ES (sin unidad) trae siempre `null`.
- **CA5.** El comportamiento colombiano de la siembra no cambia (mismas tres tasas, misma del envío, mismo disparo).
- **CA6.** Las pruebas existentes de tasas, empresas, retenciones y Siigo pasan. **Excepción verificada en el código** (§5,
  «Pruebas que cambian»): siete pruebas usan hoy `ES` como ejemplo de «país fuera de la tabla» o de «empresa extranjera que no
  siembra». Con ES en la tabla su premisa deja de ser cierta; se cambian a un país que sigue fuera (`PT`) sin tocar lo que afirman.

### Verificación de la tarjeta contra el código (gana el código)

- `TaxCountries.All = [Colombia]` (`src/BuildingBlocks/BuildingBlocks.Domain/Taxes/TaxCountries.cs:53`) y
  `GetTaxRateOptionsHandler` filtra `TaxCountries.All` por los países de las empresas
  (`src/Modules/Catalog/Modules.Catalog.Application/GetTaxRateOptions.cs:24-25`): coincide.
- `CompanyDefaultTaxRateSeeding.Applies` es `chargesVat && country == Company.ColombiaCountryCode`
  (`src/Modules/Companies/Modules.Companies.Application/CompanyDefaultTaxRateSeeding.cs:13-14`). Se llama en
  `CompanyCreation.SeedDefaultsAsync` (`CompanyCreation.cs:106-113`, usado por `CreateCompanyHandler` y por `CompanyProvisioning`)
  y en `UpdateCompanyHandler` (`UpdateCompany.cs:91` y `:128-132`), que siembra cuando la empresa **pasa** a necesitarlo.
- `CompanyDefaultTaxRates.EnsureColombianVatAsync` (`src/Bootstrapper/CompanyDefaultTaxRates.cs:49-98`) tiene fijos `"CO"`, `19m` y
  el arreglo de nombres: el país no sale de la tabla.
- **El índice único `IX_tax_rates_tenant_name_percentage_base` no incluye el país**
  (`CatalogDbContext.cs:549-552`: tenant, nombre, porcentaje, base, alcance). Consecuencia: en un tenant que ya tiene «Exento» 0 de
  CO, la siembra de ES salta su «Exento» (y al revés). Es el «nombres repetidos se saltan como hoy» del pedido; la prueba
  `AColombianAndASpanishCompanyShareTheExemptName` lo deja escrito.
- El calendario del tenant es `ITenantClock.GetAsync(tenantId)` → `TenantCalendar.Today`
  (`src/Modules/Tenancy/Modules.Tenancy.Application/ITenantClock.cs`, `TenantCalendar.cs:16`). `TenantClock` responde
  `tenancy.tenant.not_found` (404) si el tenant no tiene fila en `tenancy.tenants` (`TenantClock.cs`). Las pruebas de
  `TaxRateApiTests` usan un tenant **sin** fila; por eso el handler lee el calendario sólo si hace falta (§2.2) y las pruebas
  nuevas que lo necesitan siembran el tenant.
- `TaxUnitValues.Resolve(values, country, year)` ya devuelve el valor del año pedido o del mayor anterior, con su año
  (`TaxUnitValues.cs:19-27`). Un valor sólo de un año **futuro** no cuenta: `null`. Es lo que el pedido llama «no hay ningún valor».

### Consumidores de `TaxCountries` revisados (ninguno asume «todo país es CO» ni `All.Count == 1`)

| Consumidor | Qué hace con ES en la tabla |
| --- | --- |
| `TaxRate.Create`/`Definition` (Catalog.Domain) | Valida por `FindType`: ES `IVA` y `Retencion` pasan; `Retefuente`/`ReteICA` de ES siguen en `type_invalid`. |
| `CreateTaxRateHandler` (`CreateTaxRate.cs:103-110,130-140`) | `tax_unit_value_missing` sólo si el país tiene unidad: ES no la tiene, pero su tipo tampoco admite base (sale antes `minimum_base_not_allowed`). `country_not_available` igual. |
| `TaxRateEndpoints.CreateTaxRateAsync:133-134` | Sin `country` sigue siendo CO implícito sin verificar. No cambia. |
| `TaxRateMapping:22`, `WithholdingRate:59` | Unidad `null` para ES: la base (nunca llega, el tipo no la admite) se lee como dinero. Igual que un país sin unidad. |
| `TaxUnitOperator` (`ListTaxUnitsHandler:45-47`, `SetTaxUnitValueHandler:82`) | Filtra por `TaxUnitName is not null`: ES no aparece; cargarle valor sigue en `country_without_unit`. |
| `TaxUnitValues.Resolve`/`NextYearMissing` | ES sin unidad: `NextYearMissing` false, `Resolve` sin valores. |
| `WithholdingCandidates.Gate:60-89` (Quotations.Domain) | Con empresa ES, antes `country is null` → todas las tasas «sin empresa»; ahora filtra a las de ES y la moneda decide (`EUR`). Es el filtro por país y moneda que el pedido da por bueno. Un documento ES en COP: `CurrencyWithoutTax`. |
| `MunicipalTypes`/`IsMunicipal` (Quotations, Customers, Companies) | ES no tiene tipos municipales: vacío, como hoy. |
| `CompanyWithholdingRules.Validate` | Una empresa sólo guarda municipales: una `Retencion` de ES (nacional) sigue rechazada. No cambia. |
| `QuotationWithholdingLookup`, `QuotationCustomerLookup:118-120` | Por país canónico; `HoldsRetefuente` mira el tipo `Retefuente`: una `Retencion` no prende el `withRetention` viejo. |
| `SiigoTaxRateDirectory`, `SiigoWithholdingPlacement` | `Retencion` es `Unsupported` en Siigo. No se toca (ver §2.5, riesgos). |
| `OrdersExportProcessor:408-412` | Columnas por `RetefuenteType`/`ReteIcaType`: una `Retencion` no sale en esas columnas. No se toca. |
| `ExternalProductWriter.FindDefaultTaxRatesAsync:306-323` | IVA 19 y 0 de cualquier país. No se toca (ver §2.5, riesgos). |
| `CatalogSeeder:47` | Siembra de desarrollo, CO fijo. No cambia. |

## 2. Diseño

### 2.1 La tabla de países (`BuildingBlocks.Domain/Taxes/TaxCountries.cs`)

- Constante `RetencionType = "Retencion"` junto a `IvaType`, `RetefuenteType`, `ReteIcaType` (cabe en `TaxRate.TypeMaxLength = 32`).
- Dos records nuevos, en el mismo archivo:
  - `public sealed record TaxDefaultRate(string Name, decimal Percentage);`
  - `public sealed record TaxVatDefaults(IReadOnlyList<TaxDefaultRate> Rates, decimal GeneralPercentage);` — `GeneralPercentage` es
    la del envío y debe estar en `Rates` (lo amarra una prueba de la tabla, no un `throw`: la tabla es código).
- `TaxCountryDefinition` suma **una propiedad `init`**, no un parámetro posicional: `public TaxVatDefaults? VatDefaults { get; init; }`.
  Así el constructor no cambia y nada que lo construya se rompe. `null` = el país no tiene IVA precargado.
- `Colombia` gana `VatDefaults = new([new("IVA 19 %", 19m), new("IVA 5 %", 5m), new("Exento", 0m)], 19m)` (el orden de hoy,
  `CompanyDefaultTaxRates.cs:42-47`).
- `Spain = new("ES", null, "EUR", [IVA: Adds, sin fracción, sin base, National; Retencion: Withholds, con fracción, sin base,
  National]) { VatDefaults = new([IVA 21 % 21, IVA 10 % 10, IVA 4 % 4, Exento 0], 21m) }`.
- `All = [Colombia, Spain]`. El orden de `All` es el de las opciones (comentario de `GetTaxRateOptions.cs:23`): CO, ES.
- Se corrige el comentario de `TaxScope` («Regional … entra con el spec de España»): este spec no trae alcance regional; el texto
  queda como «entra cuando un país lo necesite».

### 2.2 Opciones de la pantalla (Catalog.Application)

- `CatalogDtos.cs`: `TaxRateCountryOptionDto` suma al final `TaxRateTaxUnitValueDto? TaxUnitValue`, y nace
  `public sealed record TaxRateTaxUnitValueDto(int Year, decimal Value, bool IsCurrentYear);`. JSON: `taxUnitValue: { year, value,
  isCurrentYear } | null`. **Nota BFF en el XML doc** (regla de `CLAUDE.md`): el año en curso depende del huso del tenant, que el
  navegador no conoce; por eso lo elige el backend y `isCurrentYear` le dice a la pantalla si avisar «valor de un año anterior».
- `GetTaxRateOptionsHandler` recibe además `ITaxUnitValueRepository taxUnitValues` y `ITenantClock tenantClock`. Orden:
  1. `CatalogAuthorization.EnsureAuthorized` (primero, como hoy).
  2. Países ofrecidos = `TaxCountries.All ∩ companyCountries` (como hoy).
  3. Si ningún ofrecido tiene `TaxUnitName`, no lee valores. Si no, `taxUnitValues.ListAsync(null, ct)` (una sola lectura, como
     `QuotationWithholdingLookup.TaxUnitsAsync:76`).
  4. Si ningún ofrecido con unidad tiene al menos un valor, no lee el calendario. Si no, `tenantClock.GetAsync(query.TenantId, ct)`
     y `year = calendar.Today.Year`.
  5. Por país: `TaxUnitName is null` → `null`; si no, `TaxUnitValues.Resolve(values, country, year)` → `null` o
     `new TaxRateTaxUnitValueDto(r.Year, r.Value, r.Year == year)`.
  Los pasos 3 y 4 evitan una consulta inútil y el 404 de `TenantClock` donde no hace falta el calendario.
- Sin ruta, permiso ni registro DI nuevos: `ITaxUnitValueRepository` (lo usa `CreateTaxRateHandler`) e `ITenantClock` (lo usa
  `ListTaxUnitsHandler`) ya están registrados, y el handler se registra por tipo (`QepServiceCollectionExtensions.cs:329-330`).

### 2.3 IVA precargado (Companies.Application + Bootstrapper)

- Puerto `ICompanyDefaultTaxRates`: `EnsureColombianVatAsync(tenantId, actorId, ct)` pasa a
  `Task EnsureDefaultVatAsync(Guid tenantId, string country, Guid? actorId, CancellationToken cancellationToken)`.
- `CompanyDefaultTaxRateSeeding`:
  - `Applies(bool chargesVat, string country) => chargesVat && TaxCountries.Find(country)?.VatDefaults is not null`.
    Para CO es lo mismo de hoy; ES pasa a aplicar; un país sin defaults (o fuera de la tabla) no.
  - `TryEnsureAsync(defaultTaxRates, logger, tenantId, country, actorId, ct)`. El log generaliza el texto: «The default VAT rates of
    country {Country} for tenant {TenantId} could not be seeded ({ExceptionType}); the company was saved.» Sigue logueando sólo el tipo.
- `CompanyCreation.SeedDefaultsAsync` (`CompanyCreation.cs:106-113`) pasa `company.Country`.
- `UpdateCompanyHandler` (`UpdateCompany.cs:89-132`): hoy «siembra si antes no aplicaba y ahora sí». Con un solo país eso equivalía a
  «pasó a ser CO con IVA». Con dos, una empresa CO con IVA que se muda a ES no sembraría ES. Se generaliza a: **siembra si ahora
  aplica y antes no aplicaba para ese mismo país** — `Applies(after) && !(neededBefore && countryBefore == company.Country)`, con
  `countryBefore` leído antes de `company.Update`. Para CO da exactamente lo de hoy (CO→CO con IVA no siembra; prender IVA o mudarse a
  CO sí). Se registra como precisión del «mismo disparo» del pedido.
- `CompanyDefaultTaxRates` (Bootstrapper) implementa `EnsureDefaultVatAsync`:
  - `var definition = TaxCountries.Find(country); if (definition?.VatDefaults is not { } defaults) return;` — defensivo: `Applies`
    ya filtra; sin transacción ni candado para un país sin defaults.
  - Mismo candado (`LockNamespace`, por tenant: dos empresas de países distintos a la vez también se ordenan) y misma transacción
    compartida con `QuotationsDbContext`.
  - `IsActiveVatOf(rate, code) => rate.IsActive && rate.Type == TaxCountries.IvaType && rate.Country == code`.
  - Itera `defaults.Rates` con el mismo salto por nombre + porcentaje + sin base + `All` de hoy, y crea con `definition.Country`.
  - Del envío: igual que hoy, pero con `defaults.GeneralPercentage` y `IsActiveVatOf(rate, definition.Country)`.
  - Desaparecen `ColombiaCountryCode`, `FreightPercentage` y `Defaults`. El XML doc deja de decir «seis tasas» y «colombiana».

### 2.4 Lo que no cambia

Sin migración (no cambia ninguna tabla; el `Up` no borra nada porque no hay `Up`). `POST`/`PUT` de tasas, códigos `catalog.tax_rate.*`,
ReteICA por empresa y municipio, `WithholdingCandidates`, Siigo, exportes, `TaxUnitOperator`, la siembra de desarrollo. Las tasas
guardadas no se tocan: la siembra sólo inserta.

### 2.5 Riesgos que quedan a la vista (no se arreglan acá; van en el comentario de cierre)

- **Siigo:** `SiigoTaxRateDirectory.ListWithholdingRatesAsync` ofrece toda retención **nacional** activa del tenant, de cualquier
  país. Si un tenant con Siigo crea una `Retencion` de ES, el asistente la ofrece para vincular (y `ListVatPercentagesInUseAsync`
  sumaría 21/10/4 si un producto usa un IVA de ES). Filtrar por el país de la empresa es cambio de Siigo, que el pedido deja fuera.
- **Shopify/importación:** `ExternalProductWriter.FindDefaultTaxRatesAsync` toma la «Exento» 0 más antigua de cualquier país. En un
  tenant nuevo cuya primera empresa sea ES, el 0 por defecto de la importación sería el de ES. Igual para «Exento» compartida (§1).
- **Nombre compartido:** por el índice sin país, ES y CO no pueden tener las dos «Exento» 0 en el mismo tenant (siembra ni a mano:
  `catalog.tax_rate.name_taken`). Cambiar el índice es cambio de datos y queda fuera.

### 2.6 Alternativas descartadas

- **Camino corto: `if (country == "ES")` en `Applies` y un segundo arreglo de nombres en `CompanyDefaultTaxRates`.** Duplica el
  conocimiento del país fuera de la tabla que el pedido nombra («si su país tiene defaults en la tabla»); el tercer país sería otro `if`.
- **Defaults en una tabla de base (`catalog.tax_rate_defaults`).** Migración y pantalla de administración para un dato que cambia
  con la ley, no con el tenant; la tabla de código ya es «la única definición» (`TaxCountries.cs:35-36`).
- **`VatDefaults` como parámetro posicional de `TaxCountryDefinition`.** Rompe el constructor sin ganar nada; `init` basta.
- **Calcular `isCurrentYear` con `IClock`/UTC.** El 31 de diciembre a las 19:00 en Bogotá ya es 1 de enero en UTC: daría el año
  equivocado. Por eso `ITenantClock`, como `ListTaxUnitsHandler`.
- **Endpoint aparte para el valor de la UVT.** Otra ida y vuelta y otra autorización para un dato que la pantalla pinta junto al país.
- **Lanzar en `EnsureDefaultVatAsync` con un país sin defaults.** El fallo se loguea y se traga en `TryEnsureAsync`: un `throw`
  ensuciaría el log sin motivo; `return` es el no-op honesto.
- **Dejar `UpdateCompany` con `!neededBefore && Applies(after)`.** Una empresa CO con IVA mudada a ES quedaría sin el IVA de ES.

## 3. Código a imitar

| Pieza nueva | Archivo que hace lo mismo |
| --- | --- |
| País nuevo en la tabla | `src/BuildingBlocks/BuildingBlocks.Domain/Taxes/TaxCountries.cs:46-51` (`Colombia`) |
| Leer valores de UVT y resolver el año | `src/Bootstrapper/QuotationWithholdingLookup.cs:65-86` (`TaxUnitsAsync`) |
| «Hoy» del tenant en un handler de Catalog | `src/Modules/Catalog/Modules.Catalog.Application/TaxUnitOperator.cs:29-59` (`ListTaxUnitsHandler`) |
| DTO con nota BFF | `src/Modules/Catalog/Modules.Catalog.Application/CatalogDtos.cs:479-496` |
| Siembra con candado y transacción compartida | `src/Bootstrapper/CompanyDefaultTaxRates.cs` (el mismo archivo, generalizado) |
| Fake de `ITenantClock` en pruebas unitarias | `tests/Modules/Catalog/Modules.Catalog.UnitTests/TaxUnitOperatorHandlerTests.cs:145-154` (`FixedClock`) |
| Fake de `ITaxUnitValueRepository` | `tests/Modules/Catalog/Modules.Catalog.UnitTests/TaxUnitOperatorHandlerTests.cs:182-` (`InMemoryRepository`) |
| Tenant con fila en `tenancy.tenants` para `TenantClock` | `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductExportApiTests.cs:394-420` (`SeedTenantAsync`) |
| Prueba de siembra contra la base | `tests/Modules/Companies/Modules.Companies.IntegrationTests/CompanyDefaultTaxRatesApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § «Convenciones del backend»: APIs como BFF, **el motivo se escribe en el DTO**; aislamiento de tenant (autorizar antes
  de tocar el repositorio); el mapeo de errores es central (`ApiExceptionHandler`), ningún status a mano.
- `CLAUDE.md` § «Reglas duras»: TDD con RED y GREEN literales; no inventar (todo nombre de §2 sale del pedido o del código); el `Up`
  no borra datos (no hay migración); commits con `Session:` y `Co-Authored-By:`; edita los `.cs` con la herramienta de edición, nunca
  con `Set-Content` (tildes de «Exento» no, pero sí de comentarios).
- `CLAUDE.md` § «Verificación» y § «Ejecución de planes: por bloques»: el implementador corre unitarias e integración **filtrada por
  nombre**; el gate (`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama.
- `CLAUDE.md` § «Gotchas generales»: un subagente en worktree usa rutas absolutas y `Set-Location` al worktree.
- `.claude/rules/pruebas-y-entorno-local.md` (stub por headers: los permisos de Catalog van en `X-Permissions`; Testcontainers en fila).
- `.claude/rules/quotations-pos-catalog.md`: se carga con Catalog; no tiene regla de tasas que choque con esto.
- `.claude/rules/siigo.md` § «Las retenciones no van todas en el mismo lugar»: una `Retencion` es `Unsupported`
  (`SiigoWithholdingPlacement.cs:14-30`); este spec no la manda a Siigo.
- `.claude/rules/sql-entre-modulos.md`: `CompanyDefaultTaxRates` escribe Catalog y Quotations desde Bootstrapper por sus `DbContext`
  y repositorios, no por SQL crudo: no suma columnas leídas por nombre.
- `docs/atajos.md` del plugin `qcode-dev-ai` (§7).

## 5. Archivos

### Producción

| Archivo | Responsabilidad |
| --- | --- |
| `src/BuildingBlocks/BuildingBlocks.Domain/Taxes/TaxCountries.cs` | `RetencionType`, `TaxDefaultRate`, `TaxVatDefaults`, `VatDefaults`, `Spain`, `All = [Colombia, Spain]`. |
| `src/Modules/Catalog/Modules.Catalog.Application/CatalogDtos.cs` | `TaxRateTaxUnitValueDto` y el campo `TaxUnitValue` de `TaxRateCountryOptionDto`, con nota BFF. |
| `src/Modules/Catalog/Modules.Catalog.Application/GetTaxRateOptions.cs` | Lee valores y calendario sólo si hace falta y arma `taxUnitValue`. |
| `src/Modules/Companies/Modules.Companies.Application/ICompanyDefaultTaxRates.cs` | `EnsureDefaultVatAsync(tenantId, country, actorId, ct)` y su doc. |
| `src/Modules/Companies/Modules.Companies.Application/CompanyDefaultTaxRateSeeding.cs` | `Applies` por la tabla; `TryEnsureAsync` con país; log generalizado. |
| `src/Modules/Companies/Modules.Companies.Application/CompanyCreation.cs` | `SeedDefaultsAsync` pasa `company.Country`. |
| `src/Modules/Companies/Modules.Companies.Application/UpdateCompany.cs` | Disparo «antes no aplicaba para ese país» y país en la llamada. |
| `src/Bootstrapper/CompanyDefaultTaxRates.cs` | Siembra por país desde la tabla; envío con la general del país. |

### Pruebas nuevas o ampliadas

| Archivo | Responsabilidad |
| --- | --- |
| `tests/Modules/Catalog/Modules.Catalog.UnitTests/TaxCountriesTests.cs` | ES y sus tipos; defaults de CO y ES; invariantes de la tabla. |
| `tests/Modules/Catalog/Modules.Catalog.UnitTests/TaxRateTests.cs` | Reglas de `Retencion` e `IVA` de ES en el dominio. |
| `tests/Modules/Catalog/Modules.Catalog.UnitTests/GetTaxRateOptionsHandlerTests.cs` (nuevo) | Elección de `taxUnitValue`, calendario del tenant, lecturas perezosas, ES ofrecido. |
| `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/TaxRateApiTests.cs` | Opciones con ES y `taxUnitValue` por HTTP; crear IVA y Retencion de ES; 422 de Retencion. |
| `tests/Modules/Companies/Modules.Companies.UnitTests/CreateCompanyDefaultTaxRatesTests.cs` | Disparo por país en alta y edición; fake con la firma nueva. |
| `tests/Modules/Companies/Modules.Companies.UnitTests/CompanyProvisioningTests.cs` | Fake con la firma nueva; provisión ES siembra ES. |
| `tests/Modules/Companies/Modules.Companies.IntegrationTests/CompanyDefaultTaxRatesApiTests.cs` | Siembra ES contra la base: cuatro tasas, sin duplicar, envío 21, «Exento» compartida. |

### Pruebas que cambian por la premisa (lo que afirman no cambia)

| Prueba | Por qué cambia | Cambio |
| --- | --- | --- |
| `TaxCountriesTests.UnknownCountryIsNull` | `Find("ES")` deja de ser null. | `"ES"` → `"PT"`. |
| `TaxCountriesTests.TypeOfAnotherCountryIsNull` | `FindType("ES","IVA")` existe. | `FindType("ES", "Retefuente")` y `FindType("PT", "IVA")`. |
| `TaxRateTests.TypeOfAnotherCountryIsRejected` `[InlineData("IVA","ES")]` | Ahora es válido. | `[InlineData("Retefuente","ES")]` y `[InlineData("IVA","PT")]`; `("Retencion","CO")` se queda. |
| `TaxRateApiTests.OptionsListOnlyCountriesOfTheTenantCompanies` | Con empresas CO y ES ahora salen las dos. | Afirma `[CO, ES]`; el caso «empresa fuera de la tabla» pasa a una empresa `PT` (el helper `AddCompanyAsync` elige el tipo de documento por país: CO `Nit`, ES `Nif`, otro `TaxId`). |
| `CreateCompanyDefaultTaxRatesTests.AForeignCompanyDoesNotAskForThem` | Una ES con IVA ahora siembra. | País `PT`, `TAX_ID`, `cityName` «Lisboa»; renombrada `ACompanyOfACountryWithoutDefaultsDoesNotAskForThem`. |
| `CompanyProvisioningTests.DoesNotSeedRatesForACompanyOutsideColombia` | Ídem. | `Data("PT", "TAX_ID", …, cityName: "Lisboa")`; renombrada `DoesNotSeedRatesForACountryWithoutDefaults`. |
| `RecordingDefaultTaxRates` y `RecordingRates` (fakes de las dos clases de arriba) | Implementan el puerto. | Firma `EnsureDefaultVatAsync` y registran el país. |

Se revisaron y **no** cambian (premisa intacta con ES en la tabla): `TaxUnitValueTests` (`ES` sin unidad),
`TaxUnitOperatorHandlerTests.ACountryWithoutUnitIsRejectedAndNothingIsWritten`, `TaxUnitValuePersistenceTests`,
`TaxRateApiTests.ExplicitCountryWithoutCompanyIs422` (sigue sin empresa ES), `TaxRateApiTests.UpdateIgnoresTypeAndCountry…`,
`CompanyWithholdingRulesTests` («spain» sigue inválida: no es municipal ni del país), `CompanyWithholdingTaxRatesApiTests`,
`QuotationWithholdingLookupTests`, `MunicipalSelectionMarkerTests`, `MunicipalContextsTests`, `OrderMunicipalWithholdingsTests`,
`QuotationMunicipalWithholdingsTests` (ES sin tipos municipales), `OrderWithholdingsTests.ChangingCompanyCountryStopsApplyingTheOldRate`
(la tasa CO queda fuera igual, ahora por país en vez de por «sin empresa»), `WithholdingSelectionTests` y `QuotationWithholdingsTests`
(`Retefuente` de ES sigue fuera de la tabla). Si al correr las seis unitarias de §6 paso 0 aparece otra roja por ES, se trata igual:
cambiar sólo la premisa, nombrarla en el comentario de cierre.

## 6. Pasos

Dos bloques. Cada paso es un commit (`test:` + `feat:`/`refactor:` o uno solo si el implementador prefiere RED y GREEN en el mismo
commit con la evidencia en el mensaje del bloque). Integración filtrada por nombre de prueba.

**Paso 0 (línea base).** `dotnet test` de `Modules.Catalog.UnitTests` (451 verdes en `9400fbd8e`), `Modules.Companies.UnitTests`,
`Modules.Quotations.UnitTests`, `Modules.Customers.UnitTests`, `Modules.Siigo.UnitTests` y `Bootstrapper.UnitTests`. Anotar los totales.

### Bloque A — tabla y opciones (CA1, CA2, CA4, CA6)

1. **Tabla: ES y sus tipos.** RED: `TaxCountriesTests.SpainHasIvaAndRetencion` — `TaxCountries.Find("es")` es `TaxCountries.Spain`;
   `Country == "ES"`, `TaxUnitName == null`, `TaxCurrency == "EUR"`, tipos `["IVA", "Retencion"]`; IVA `Adds`, sin fracción, sin base,
   `National`; Retencion `Withholds`, con fracción, sin base, `National`. Más `RetencionTypeIsTheWireValue`
   (`TaxCountries.RetencionType == "Retencion"`) y `CountriesComeInTableOrder` (`All` = `[Colombia, Spain]`). Ajustar las dos pruebas
   de premisa de §5. GREEN: `RetencionType`, `Spain`, `All`.
2. **Tabla: defaults.** RED: `ColombiaVatDefaultsAreTodays` (`[("IVA 19 %",19),("IVA 5 %",5),("Exento",0)]`, general 19),
   `SpainVatDefaults` (`[("IVA 21 %",21),("IVA 10 %",10),("IVA 4 %",4),("Exento",0)]`, general 21) y la teoría
   `EveryCountryWithDefaultsIsConsistent` sobre `All` con `VatDefaults` no nulo: la general está en `Rates`, el país tiene el tipo
   `IvaType` con `Adds`, ningún porcentaje tiene fracción, nombres únicos. GREEN: `TaxDefaultRate`, `TaxVatDefaults`, `VatDefaults`.
3. **Dominio de la tasa ES.** RED en `TaxRateTests`: `SpanishIvaTwentyOneIsAccepted` (`Create(…, 21m, "IVA", "ES", null, null, …)`
   da `Country == "ES"`, `Behavior == Adds`); `SpanishRetencionAdmitsThreeDecimals` (`15.125m`, `"Retencion"`, `"ES"` pasa);
   `SpanishRetencionWithMinimumBaseIsRejected` → `catalog.tax_rate.minimum_base_not_allowed`; `SpanishRetencionWithCityIsRejected` →
   `catalog.tax_rate.city_not_allowed`; `SpanishIvaWithFractionIsRejected` (`21.5m`) → `catalog.tax_rate.percentage_not_integer`;
   ajuste de `TypeOfAnotherCountryIsRejected`. Pasan con el paso 1 (es la prueba de que el dominio no necesita cambios); si alguna
   falla, se corrige en el dominio.
4. **Opciones: `taxUnitValue`.** RED en `GetTaxRateOptionsHandlerTests` (nuevo; fakes: `ITaxRateCountrySource` con un set fijo,
   `ITaxUnitValueRepository` en memoria que cuenta `ListAsync`, `ITenantClock` fijo que cuenta `GetAsync`, `IExecutionContext` con
   `catalog.tax_rate.read`):
   - `CurrentYearValueIsMarkedCurrent`: empresa CO; valores CO 2025 = 47 065 y 2026 = 49 799; hoy 2026-03-01 Bogotá →
     `{ Year: 2026, Value: 49799, IsCurrentYear: true }`.
   - `FallsBackToTheLatestEarlierYear`: valores 2024 y 2025; hoy 2026 → `{ 2025, 47065, false }`.
   - `OnlyAFutureYearIsNull`: sólo 2027; hoy 2026 → `null`.
   - `UsesTheTenantCalendarNotUtc`: `utcNow = 2027-01-01T03:00Z`, huso `America/Bogota` (local 2026-12-31); valores 2026 y 2027 →
     `{ 2026, …, true }`.
   - `WithoutValuesIsNullAndTheCalendarIsNotRead`: CO sin valores → `null`; `GetAsync` llamado 0 veces.
   - `ACountryWithoutUnitIsNullAndNothingIsRead`: sólo empresa ES → ES con `TaxUnitValue == null`, `TaxUnit == null`, `Currency ==
     "EUR"`, tipos `[IVA, Retencion]`; `ListAsync` y `GetAsync` 0 veces.
   - `BothCountriesComeInTableOrder`: empresas `{ES, CO}` → `[CO, ES]`, CO con su valor y ES con `null`.
   - `AnotherTenantIsDeniedBeforeReading`: contexto de otro tenant → la excepción de `CatalogAuthorization` de hoy; nada leído.
   GREEN: `TaxRateTaxUnitValueDto`, campo en `TaxRateCountryOptionDto`, handler de §2.2. Firma del handler:
   `GetTaxRateOptionsHandler(ITaxRateCountrySource countrySource, ITaxUnitValueRepository taxUnitValues, ITenantClock tenantClock,
   IExecutionContext executionContext)`.
5. **Opciones y creación por HTTP.** RED en `TaxRateApiTests` (integración, filtrada):
   - Ajuste de `OptionsListOnlyCountriesOfTheTenantCompanies` (§5): CO + ES + PT → `[CO, ES]`; ES con `["IVA","Retencion"]`,
     `Retencion` `Withholds`, `AllowsFraction`, sin base, `National`; CO con `taxUnitValue == null` (no hay valores; el tenant no
     tiene fila y la respuesta sigue en 200, que prueba la lectura perezosa).
   - `OptionsCarryTheTaxUnitValueOfTheCurrentYear`: siembra el tenant (`America/Bogota`, como `ProductExportApiTests.SeedTenantAsync`),
     empresa CO, valor CO del año en curso de Bogotá → `{ year, value, isCurrentYear: true }`.
   - `OptionsFallBackToThePreviousYear`: igual, con el valor del año anterior → `isCurrentYear: false`.
   - `ASpanishCompanyEnablesIvaAndRetencion`: empresa ES; `POST {name:"IVA 21 %", percentage:21, type:"IVA", country:"ES"}` → 201
     con `country "ES"`; `POST {name:"Retención IRPF 15 %", percentage:15, type:"Retencion", country:"ES"}` → 201 con
     `type "Retencion"`, `minimumBaseUnit null`.
   - `ASpanishRetencionWithACityIs422` → `catalog.tax_rate.city_not_allowed`, y `ASpanishRetencionWithAMinimumBaseIs422` →
     `catalog.tax_rate.minimum_base_not_allowed`; cada una compara con el mismo POST para `IVA` de CO (mismo código).
   GREEN: ya debería pasar con 1–4; si no, el arreglo va en la capa que falle. Al cerrar el bloque: la clase `TaxRateApiTests` completa
   una vez, y las seis unitarias del paso 0.

### Bloque B — IVA precargado (CA3, CA5, CA6)

6. **Disparo por país.** RED en `CreateCompanyDefaultTaxRatesTests` (fake registra `(TenantId, Country, ActorId)`):
   - `AColombianCompanyWithVatAsksForTheDefaultRates` ahora además afirma `Country == "CO"`.
   - `ASpanishCompanyWithVatAsksForTheSpanishRates`: `Country "ES"`, `NIF`, `Madrid`, `chargesVat: true` → una llamada con `"ES"`.
   - `ASpanishCompanyWithoutVatDoesNotAsk`: `chargesVat: false` → ninguna.
   - `ACompanyOfACountryWithoutDefaultsDoesNotAskForThem` (la de premisa, con `PT`).
   - `MovingAVatCompanyFromColombiaToSpainAsksForSpain`: guardada CO con IVA; `PUT` a ES/NIF/Madrid → una llamada con `"ES"`.
   - `MovingAVatCompanyFromSpainToColombiaAsksForColombia`: guardada ES con IVA → CO → una llamada con `"CO"`.
   - `TurningVatOnAsksForTheRates` y `AnUpdateThatAlreadyChargedVatDoesNotAskAgain` siguen iguales (más `Country == "CO"` en la primera).
   En `CompanyProvisioningTests`: fake con la firma nueva; `SeedsRatesForASpanishCompany` (`Data("ES","NIF","B12345678",
   cityName:"Madrid")` → una llamada `"ES"`, después del commit como la colombiana) y la de premisa con `PT`.
   RED por compilación (firma del puerto). GREEN: puerto, `Applies`, `TryEnsureAsync`, `SeedDefaultsAsync`, `UpdateCompany` (§2.3), y
   `CompanyDefaultTaxRates` con la firma nueva (todavía puede sembrar CO fijo; el paso 7 lo generaliza).
7. **Siembra por país contra la base.** RED en `CompanyDefaultTaxRatesApiTests` (integración; helper `PostCompanyAsync` gana el país:
   CO con NIT y ciudad DIVIPOLA, ES con NIF `B12345678` y `cityName` «Madrid»):
   - `ASpanishCompanyWithVatSeedsTheFourSpanishRates`: cuatro tasas, todas `IVA`, `ES`, activas, nombres y porcentajes exactos; la del
     envío es «IVA 21 %».
   - `TwoSpanishCompaniesCreateFourRatesNotEight`.
   - `ConcurrentSpanishCompaniesStillCreateFourRates` (dos POST a la vez, como `ConcurrentCompaniesStillCreateThreeRates`).
   - `AColombianAndASpanishCompanyShareTheExemptName`: primero CO con IVA, después ES con IVA → 6 tasas (3 CO + «IVA 21 %», «IVA 10 %»,
     «IVA 4 %» de ES; la «Exento» 0 de ES se salta por el índice); la del envío sigue siendo «IVA 19 %» de CO.
   - `ASpanishCompanyDoesNotCountColombianVat`: tenant con IVA CO activo (empresa CO) → una empresa ES igual siembra ES (el «no tiene
     IVA activo» es **de ese país**). Cubierto por la anterior; si el implementador las une, se dice en el cierre.
   - Las cinco pruebas colombianas existentes pasan sin cambios (CA5).
   GREEN: `CompanyDefaultTaxRates` de §2.3. Al cerrar el bloque: `CompanyDefaultTaxRatesApiTests` completa una vez, `Companies` y
   `Catalog` unitarias, y `dotnet build src/Api`.

Cobertura: CA1 → 1, 4, 5. CA2 → 3, 5. CA3 → 6, 7. CA4 → 4, 5. CA5 → 6, 7. CA6 → 0, 1, 3, 5, 6 (pruebas de premisa) y las
corridas de cierre de bloque.

## 7. Atajos prohibidos

Además de la lista base (`docs/atajos.md` del plugin `qcode-dev-ai`):

- Preguntar por el código de país (`== "ES"`, `== "CO"`, `switch`) en `Applies`, `CompanyDefaultTaxRates` o el handler de opciones:
  todo sale de `TaxCountries`.
- Dejar los nombres o porcentajes en `CompanyDefaultTaxRates` (o duplicarlos en otro arreglo) en vez de leerlos de `VatDefaults`.
- `19m`/`21m` fijos para el envío: es `GeneralPercentage`.
- El año con `DateTime.UtcNow`, `IClock` o `DateOnly.FromDateTime(DateTime.Now)` en vez de `ITenantClock`.
- Calcular `taxUnitValue` en `TaxRateEndpoints` (Api) o en un endpoint nuevo.
- Resolver el año a mano en vez de `TaxUnitValues.Resolve`.
- Escribir `"Retencion"` suelto fuera de la tabla y de las pruebas: es `TaxCountries.RetencionType`.
- Cambiar lo que afirma una prueba existente para que pase; sólo se cambia la premisa de las de §5, con el motivo en el cierre.
- Tocar Siigo, exportes, `WithholdingCandidates`, `ExternalProductWriter` o el índice único «de paso» (§2.5).
- Una migración: este spec no cambia tablas.
- Un `catch` nuevo alrededor de la siembra: ya está el de `TryEnsureAsync`.

## 8. Lo que queda al criterio del implementador

- Los nombres de `TaxDefaultRate`, `TaxVatDefaults`, `TaxRateTaxUnitValueDto` y de las pruebas, si se mantiene lo que afirman.
- Si el XML doc del DTO y de la tabla lleva más contexto que el mínimo de §2.
- La forma de los fakes del handler de opciones (contadores, clases privadas) y si comparte el `FixedClock` de
  `TaxUnitOperatorHandlerTests` extrayéndolo o lo copia en la clase nueva (las pruebas de este repo los suelen copiar).
- Cómo calcula la prueba de integración el año en curso de Bogotá (con `TimeZoneInfo` sobre `DateTimeOffset.UtcNow`) y cómo evita la
  carrera del cambio de año (p. ej. leer el año antes y después y descartar si difieren).
- Cómo cambia `AddCompanyAsync`/`PostCompanyAsync` para recibir el país.
- Si une `ASpanishCompanyDoesNotCountColombianVat` con `AColombianAndASpanishCompanyShareTheExemptName`.
- El texto exacto del mensaje de log de `TryEnsureAsync`, siempre sin valores de la fila.
