# Claves del mapa `errors` del 422 en camelCase: diseño

Tarjeta: `[backend] Normalizar a camelCase las claves del mapa errors del 422 en ApiExceptionHandler` (tablero Lulo CRM) ·
Rama: `fix/errors-map-camelcase` · Base: `develop` `ed2a2dbc8` · Frontend leído en `qep-frontend` `develop` `3ebf2039`.

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta, sección «Qué y por qué»):**

> Origen: revisión global de duplicación, 2026-12-11. Valor alto, esfuerzo M.
> Qué pasa: Las claves de `problem.Extensions["errors"]` salen como las arma FluentValidation: Hr, Scheduling y Payroll
> copian la misma clase base (`HrValidator`); hay unos 300 `OverridePropertyName` a mano para forzar camelCase; Catalog y
> ServiceContracts emiten PascalCase. El frontend lo compensa con `lowerFirst` en al menos 7 features.
> Evidencia: `src/Api/ApiExceptionHandler.cs:70-76` (el `GroupBy(error => error.PropertyName)` sin normalizar).
> Arreglo propuesto: Normalizar cada segmento de la ruta a camelCase en el manejador (`Variants[0].Pricing` →
> `variants[0].pricing`). Después quitar los `OverridePropertyName` redundantes y la base copiada.
> Contrato: Para las pantallas que ya usan `lowerFirst` no cambia nada. Para Catalog y ServiceContracts las claves pasan
> de PascalCase a camelCase. Hay que verificar en `qep-frontend` cómo las leen y, si hace falta, crear la tarjeta
> `[frontend]`. El cambio de contrato se registra en el cierre.

**Lo verificado en el código (corrige el pedido donde el pedido se queda corto):**

- El mapa se arma en `src/Api/ApiExceptionHandler.cs:89-103` (las líneas 70-76 del pedido se movieron): `ValidationException`
  agrupa por `error.PropertyName` sin tocarlo, e `IHasFieldErrors` publica `FieldErrors` tal cual. **Los dos caminos** salen
  sin normalizar, y el segundo también trae PascalCase: `ExternallyManagedProducts` (`Variants[i].Code` con `nameof`),
  `ProductVariantReferences.ThrowIfAny` y `OperatingProfileDraftValidator` agrupan `PropertyName` crudo en un
  `*DomainException : IHasFieldErrors`.
- La base copiada son **tres** clases idénticas: `HrValidator<T>`, `PayrollValidator<T>` y `SchedulingValidator<T>`
  (`ToCamelCasePath` = bajar la primera letra de cada segmento separado por punto, en `RaiseValidationException`). Las usan
  23 + 9 + 14 = 46 validadores en 16 archivos (Grep `: HrValidator<` y sus pares).
- `OverridePropertyName`: **347 apariciones en 90 archivos** de `src/` (Grep, `count`). No son todos redundantes: muchos
  renombran (`command.Data.DisplayName` → `DisplayName`, `Body.X` → `x`, prefijos `export.`, `template.`) y 17 fuerzan
  **PascalCase** a propósito (`CustomerRegionRules` `RegionName`, `CreateMemberWorkspace` `DisplayName`/`TimeZone`/`Language`,
  `UpdateMemberProfile` `Phone`, `ProjectScopeContract` `Kind`/`Project`, `CreateTicket` `Email`, `EquipmentRules`
  `MaxWeightKg`…, `LayoutQueries` `VariantId`/`Role`/`DisplayState`), más `RackBlockHandlers` con `nameof(…ZoneId)`. Además hay claves escritas a mano en
  `new ValidationFailure("…")` en PascalCase (`TermsVersion`, `Samples`, `Phone`, `Requester.CityId`, `Project.Phases`,
  `Project.GlobalPrice`, `Project`).
- **PascalCase no es sólo Catalog y ServiceContracts:** todo validador sin base ni override sale en PascalCase. Las pruebas
  de integración lo confirman en Ai, Catalog, Identity, Pos, Quotations, Reporting, ServiceContracts, Siigo, Store, Tenancy,
  Wholesale y Wms: **79 líneas en 43 archivos** de `tests/` leen una clave PascalCase del mapa (Grep heurístico, ver Paso 2.1).
- **Segmentos que son datos, no propiedades:** `CurrencyAmountRules.Check` (`src/Modules/Tenancy/.../CurrencyAmountRules.cs:20`)
  y `ProductWriteRules` (líneas 206 y 216) agregan el código de moneda en mayúsculas como segmento
  (`Variants[0].Pricing.Prices.COP`, `Variants[0].Costs.USD`, `MinimumTotals.EUR` de `UpdateQuotationSettings`).
  `ConnectionInputRules` agrega la clave de un campo de integración (`secrets.apiToken`, forma `^[a-zA-Z][a-zA-Z0-9]{1,39}$`).
- Consumidores fuera de HTTP de `PropertyName`: `AiScheduling.FieldOf` (`src/Bootstrapper/AiScheduling.cs:273`) compara con
  `OrdinalIgnoreCase`, así que no depende de la base de Scheduling. Las importaciones (`ImportCustomers`,
  `ServiceContractsImportAnalyzer`) copian `PropertyName` a su propio DTO de filas, no al mapa `errors`: **fuera de alcance**.

**Frontend (`qep-frontend`, `develop` `3ebf2039`, sólo lectura):** el cambio **rompe pantallas**. Leen claves PascalCase
exactas (mapa literal o regex anclada):

| Archivo | Qué espera |
| --- | --- |
| `src/features/catalog/utils/product-field-errors.ts` | `VARIANT_KEY` `^Variants\[`, `TOP_LEVEL_FIELDS` (`Name`, `TaxRateId`…), `Pricing.`, `DeletedVariantIds[` |
| `src/features/catalog/services/options.api.ts` | `IsActive`, `^Values\[(\d+)\](\.Name\|\.IsActive)?$` |
| `src/features/companies/services/companies.api.ts` | `FIELD_BY_BACKEND_NAME` (`Name`, `TaxId`…) y `BankAccounts[i].Currency` |
| `src/features/customers/services/classifications.api.ts`, `customers.api.ts:1552` | `FIELD_BY_BACKEND_NAME` |
| `src/features/memberships/services/memberships.api.ts` | `FIELD_BY_BACKEND_NAME` (`DisplayName`, `AdvisorCode`…) |
| `src/features/auth/services/auth.api.ts:313` | `FIELD_BY_BACKEND_NAME` (`DisplayName`, `OwnerName`) del registro |
| `src/features/orders/services/orders.api.ts`, `quotes/services/quotes.api.ts` | `EXPORT_RANGE_FIELDS`, `FIELD_BY_BACKEND_NAME`, `^Items\[(\d+)\]\.VariantId$` |
| `src/features/purchases/services/purchases.api.ts` | `^Lines\[\d+\]\.VariantId$` |
| `src/features/price-lists/utils/price-list-failures.ts` | `^Exclusions\[(\d+)\]$` |
| `src/features/suppliers/services/suppliers.api.ts` | `FIELD_BY_BACKEND_NAME` |
| `src/features/tenant-settings/services/` `orders-export-layout.api.ts`, `pdf-content.api.ts`, `price-rounding.api.ts`, `quotation-settings.api.ts` | `^Columns\[…\]\.(Header\|Value)$`, `SheetName`, `Terms.ContentHtml`, `^Currencies\[…\]`, `^MinimumTotals\.` |
| `src/features/ai-agents/utils/describe-ai-failure.ts` | `^Config\.` |

Ya toleran las dos formas (no cambian): `service-contracts` (`toFieldName`, `lowerFirst` del último segmento), `pipeline`
(compara en minúsculas), `auth.credentialFieldErrors`, `support` (`toFieldPath`), `loans`, `scheduling`, `shopify`,
`operator`, `developers/api-keys`, `whatsapp-channel-setting`, `copilot`, y Hr/Payroll/Scheduling, que ya reciben camelCase.
Fuera de `qep-frontend`: `qep-storefront` (`src/features/checkout/field-errors.ts`) baja la primera letra de cada segmento y
`qep-android` lee claves que ya son camelCase: ninguno se rompe.

**Criterios de aceptación:**

1. `ApiExceptionHandler` emite cada clave de `errors` en camelCase **por segmento**, para cualquier validador y también para
   `IHasFieldErrors`: `Variants[0].Pricing` → `variants[0].pricing`, `Parties.Billing.PersonType` →
   `parties.billing.personType`, `[0].Name` → `[0].name`. Una clave ya camelCase sale igual (idempotente), una vacía sale
   vacía, el índice entre corchetes se conserva, un segmento sin minúsculas (código de moneda `COP`) se conserva, y dos
   fallas que normalizan a la misma clave se juntan en una entrada.
2. Catalog y ServiceContracts (y todo módulo que hoy sale en PascalCase) responden camelCase; las pruebas de integración
   que leían PascalCase leen camelCase, y la evidencia de API lo muestra.
3. Las respuestas que ya salían en camelCase (Hr, Payroll, Scheduling, los `OverridePropertyName` en camelCase, las claves
   escritas a mano en camelCase) no cambian: sus pruebas existentes pasan sin tocarlas.
4. Se quitan las tres bases copiadas (`HrValidator`, `PayrollValidator`, `SchedulingValidator`) y sus validadores heredan
   de `AbstractValidator<T>`, con las pruebas del módulo en verde. Los 347 `OverridePropertyName` **no** se tocan en esta
   tarjeta: se van a una tarjeta `[backend]` aparte (ver Paso 3.3). Motivo con conteo: son 90 archivos y distinguir el
   redundante del que renombra exige leer regla por regla; los 18 en PascalCase ya quedan resueltos por el manejador.
5. El contrato escrito acompaña al código: README (línea 1325 y las 14 menciones `errors.<Pascal>`), `.claude/rules/`
   (`quotations-pos-catalog.md:80-83`, `wms.md:469`) y los `<summary>` que citan la forma de la clave.

Prototipo: no aplica (sin pantalla).
Necesidad: no aplica (tarjeta de revisión técnica).
Evidencia: API

**Cambio de contrato HTTP (no pide aprobación, decisión del owner 2026-12-06; se registra aquí y en el cierre):** toda clave
del mapa `errors` de un 422 (`validation.failed` y los códigos de dominio con `errors`) pasa a camelCase por segmento. Motivo:
una sola forma para el único 422 que el formulario sabe leer, igual a los nombres del cuerpo JSON que el cliente mandó
(`JsonSerializerDefaults.Web`), en vez de 347 overrides y tres bases copiadas. Rompe las 17 lecturas del frontend de la
tabla: **requiere la tarjeta `[frontend]`** (sección 2, «Orden de entrega»).

## 2. Diseño

**Pieza 1 — normalizador de claves (capa `Api`, mapeo central de errores).** Clase `internal static class ErrorKeyCasing`
en `src/Api/ErrorKeyCasing.cs`, con `string ToCamelCasePath(string key)`:

- parte la clave por `.`; en cada segmento, si el segmento **no tiene ninguna letra minúscula** lo deja igual (es un dato:
  `COP`, `USD`); si no, aplica `JsonNamingPolicy.CamelCase.ConvertName(segment)`.
- `ConvertName` sólo baja el tramo inicial de mayúsculas y para antes del corchete, así que `Items[0]` → `items[0]`,
  `[0]` queda igual, `IpcExtraPoints` → `ipcExtraPoints`, `ETag` → `eTag`, `URLValue` → `urlValue`, y lo ya camelCase
  no cambia (devuelve el mismo string si la primera letra no es mayúscula).

**Decisión sobre acrónimos (`ID`, `URL`):** se sigue a System.Text.Json (`JsonNamingPolicy.CamelCase`), no a «bajar la
primera letra»: `IDNumber` → `idNumber`, no `iDNumber`. Motivo: la clave debe ser el nombre JSON que el cliente usó para
esa propiedad, y ese nombre lo produce exactamente esa política (`JsonSerializerDefaults.Web` de Minimal APIs). Hoy no hay
ninguna propiedad validada que empiece con dos mayúsculas salvo `ETag` (Grep en `Modules.*.Application` y `*.Api`), y para
ella las dos reglas dan `eTag`, así que el resultado es idéntico al `lowerFirst` del frontend en todo lo que existe.
**Excepción del segmento sin minúsculas:** un segmento como `COP` es una clave de diccionario que el cliente mandó tal cual
(la política Web no toca las claves de diccionario); `ConvertName` lo bajaría a `cop`, que no es lo que el cliente envió. El
costo: una propiedad CLR toda en mayúsculas (`ID` sola) quedaría `ID`; no existe ninguna hoy y la prueba de la pieza lo deja
escrito.

**Pieza 2 — `ApiExceptionHandler.TryHandleAsync`.** Los dos caminos pasan por la misma función, y el agrupado va **después**
de normalizar: `validationException.Errors.GroupBy(error => ErrorKeyCasing.ToCamelCasePath(error.PropertyName),
StringComparer.Ordinal)`; `FieldErrors` se re-agrupa igual (concatenando mensajes si dos claves colapsan). Nada más cambia:
`code`, `traceId`, el status y el `TryAdd` de `IHasProblemExtensions` siguen como están.

**Pieza 3 — quitar las bases copiadas.** Los 46 validadores de Hr, Payroll y Scheduling pasan a `AbstractValidator<T>` y se
borran `HrValidator.cs`, `PayrollValidator.cs` y `SchedulingValidator.cs`. La respuesta HTTP no cambia (el manejador hace lo
mismo); sí cambia el `PropertyName` de la `ValidationException` antes de llegar al manejador, que vuelve a ser el de
FluentValidation. Lo leen sus pruebas unitarias (se ajustan) y `AiScheduling.FieldOf`, que compara sin mayúsculas.

**Orden de entrega (cruza repos).** La tarjeta `[frontend]` se crea **al empezar** (Paso 0), no al cerrar, porque es lo que
deja desplegar sin romper. Pide hacer **tolerantes a las dos formas** las 17 lecturas de la tabla: normalizar la clave
entrante con la misma regla (bajar el tramo inicial de mayúsculas de cada segmento que tenga minúsculas) antes de comparar, y
pasar los mapas y regex a camelCase. Tolerante primero significa que el frontend se puede desplegar antes que el backend. La
rama del backend se mergea a `develop` cuando esa tarjeta esté en «Code Review» o más adelante (mismo criterio que
«Bloqueo»); el despliegue de `develop` a producción, que es del owner, va después del despliegue del frontend.

**Alternativas descartadas:**

- *Camino corto: normalizar sólo en Catalog y ServiceContracts* (overrides o una cuarta base). Copia la duplicación que la
  tarjeta quita y deja PascalCase en los otros diez módulos.
- *Una base común `CamelCaseValidator<T>` en BuildingBlocks.* Sigue dependiendo de que cada validador herede de ella, no
  cubre `new ValidationException([...])` escrito a mano ni `IHasFieldErrors`, y obliga a tocar cientos de clases.
- *`ValidatorOptions.Global.PropertyNameResolver`.* Global y estático: cambia también `PropertyName` para los consumidores
  fuera de HTTP (importaciones, `AiScheduling`) y no cubre las claves escritas a mano ni `FieldErrors`.
- *Bajar sólo la primera letra (`lowerFirst`, lo que hace hoy la base copiada).* Da `iD` y `cOP`; ninguna de las dos es el
  nombre JSON que mandó el cliente.
- *Regex sobre la clave completa.* Frágil con corchetes y datos; partir por `.` y usar la política de STJ es explícito.
- *Emitir las dos formas a la vez (expand/contract).* El frontend pintaría cada error dos veces o lo mandaría a «general»
  (`orders-export-layout` denuncia toda clave `Columns[i].*` que no reconoce).
- *Corregir sólo en el cliente.* Es lo que hay hoy: 17 mapas a mano que se desalinean con cada validador nuevo.

Glosario: `docs/glosario.md` no tiene entrada para el mapa de errores; se usa el término del repo, «mapa `errors`».

## 3. Código a imitar

- `ErrorKeyCasing` (partir por segmento): `src/Modules/Hr/Modules.Hr.Application/HrValidator.cs` (`ToCamelCasePath`); usar una
  política de nombres de STJ como en `src/Modules/Automations/Modules.Automations.Infrastructure/Http/NetworkFailure.cs:93`
  (`JsonNamingPolicy.SnakeCaseLower.ConvertName`).
- Prueba del manejador sin contenedores: `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/ApiExceptionDetailTests.cs`
  (`HandleAsync` con `CapturingProblemDetailsService` de `ApiExceptionHandlerDoubles.cs`); es el único proyecto con
  `InternalsVisibleTo` de `Api` (`src/Api/Api.csproj:9`).
- Evidencia de API: `tests/Shared/ApiEvidence.cs`, uso en
  `tests/Modules/Wms/Modules.Wms.IntegrationTests/ProductDeletionWmsGuardApiTests.cs:85`.
- Validador sin base: cualquier `AbstractValidator<T>` de Catalog, p. ej.
  `src/Modules/Catalog/Modules.Catalog.Application/CreateProduct.cs:25`.

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones: el 422 de validación lleva el mapa `errors` y es el único que el formulario sabe leer; ningún
  status se arma en un handler, el mapeo es central en `src/Api/ApiExceptionHandler.cs`.
- `CLAUDE.md` § «Specs, planes y contratos no piden aprobación»: el cambio de contrato se registra (sección 1 y cierre).
- `CLAUDE.md` § «Cada agente trabaja en su repo» y skill `qcode-dev-ai:entregar-al-otro-repo`: la tarjeta `[frontend]` se crea,
  no se escribe en `qep-frontend`.
- `CLAUDE.md` § Gotchas: editar `.cs` con la herramienta de edición, nunca con `Set-Content` de PowerShell 5.1 (mojibake);
  revisar `git diff --cached` sin tildes rotas. El cwd del subagente arranca en el checkout principal: rutas absolutas del
  worktree.
- `CLAUDE.md` § Verificación: TDD filtrado por nombre, el implementador nunca corre el gate; RED por compilación sin contenedores.
- `.claude/rules/pruebas-y-entorno-local.md`: motor Kiri en Windows (`-e DOCKER_HOST=npipe://./pipe/kiri`) para las
  corridas filtradas de integración.
- `.claude/rules/quotations-pos-catalog.md` (líneas 80-83) y `.claude/rules/wms.md` (línea 469): citan claves PascalCase;
  se corrigen en el Bloque 2.
- No hay migración: el `Up` no aplica.

## 5. Archivos

Producción:

- `src/Api/ErrorKeyCasing.cs` (nuevo): convierte una clave del mapa `errors` a camelCase por segmento.
- `src/Api/ApiExceptionHandler.cs`: normaliza y agrupa las claves de `ValidationException` y de `IHasFieldErrors`.
- `src/Modules/Hr/Modules.Hr.Application/HrValidator.cs`, `src/Modules/Payroll/Modules.Payroll.Application/PayrollValidator.cs`,
  `src/Modules/Scheduling/Modules.Scheduling.Application/SchedulingValidator.cs`: se borran.
- Los 16 archivos de `src/` que declaran `: HrValidator<`, `: PayrollValidator<` o `: SchedulingValidator<` (Grep): heredan de
  `AbstractValidator<T>`.

Pruebas:

- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/ApiExceptionErrorKeysTests.cs` (nuevo): el manejador emite
  camelCase por segmento para `ValidationException` e `IHasFieldErrors`, sin contenedores.
- `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductVariantsApiTests.cs`: lee camelCase y deja la evidencia
  `catalog_product_variant_errors_camelcase.json`.
- `tests/Modules/ServiceContracts/Modules.ServiceContracts.IntegrationTests/ServiceContractsPriceReviewApiTests.cs`: lee
  camelCase y deja la evidencia `service_contracts_price_review_errors_camelcase.json`.
- Los otros 41 archivos de pruebas de integración que leen una clave PascalCase del mapa (lista en el Paso 2.1): cambian la
  clave esperada.
- Unitarias de Hr, Payroll y Scheduling que afirman `PropertyName` en camelCase sobre la excepción del validador
  (`HrRequestValidatorsTests`, `HrSettingsValidatorsTests`, `BirthdayNoticeValidatorTests`, `EmployeeCountryTests`,
  `AbsenceValidatorsTests`, `EmployeeInputsRequestValidatorTests`, `PayrollRequestValidatorsTests`, `VacationValidatorsTests`,
  `ListSessionsRequestValidatorTests`, `SchedulingAvailabilityQueryValidatorsTests`, `SchedulingAvailabilityValidatorsTests`,
  `SchedulingBookingValidatorsTests`) y `SchedulingChannelServiceTests` (integración, 3 afirmaciones): pasan al nombre de
  FluentValidation.
- `tests/Modules/Hr/Modules.Hr.UnitTests/HrValidatorTests.cs`, `tests/Modules/Payroll/Modules.Payroll.UnitTests/PayrollValidatorTests.cs`:
  se borran (prueban la base que desaparece; su caso lo cubre `ApiExceptionErrorKeysTests`).

Documentación:

- `README.md`: línea 1325 (contrato general) y las 14 menciones `errors.<Pascal>`.
- `.claude/rules/quotations-pos-catalog.md`, `.claude/rules/wms.md`: claves citadas en camelCase.
- `docs/integracion-cotizaciones-y-pedidos.md`: sus menciones `errors.<Pascal>` (Grep `errors\.[A-Z]`).
- `docs/estado.md` **no** se toca en la rama (se actualiza en `develop` al mergear).

## 6. Pasos

Tres bloques, un implementador por bloque, un commit por tarea. El implementador filtra las pruebas por nombre
(`--filter "FullyQualifiedName~<Prueba>"`) y nunca corre `.\scripts\test-feature.ps1`. Commits con las líneas `Session:` y
`Co-Authored-By:` que le pase quien lo lanza.

**Paso 0 (la sesión que coordina, antes del Bloque 1).** Crear con `qcode-dev-ai:entregar-al-otro-repo` la tarjeta
`[frontend] Leer en camelCase las claves del mapa errors del 422 (tolerar ambas formas)`, en «Por hacer», con la tabla de la
sección 1, la regla de normalización de la sección 2, `Estado: rama` y el enlace a esta tarjeta; comentar en ésta
`Bloqueada por <url>` para el merge.

### Bloque 1 — el manejador (criterios 1 y 2, la parte de producción)

1.1. **RED:** `ApiExceptionErrorKeysTests` con un `[Theory]` `AValidationKeyIsCamelCasedPerSegment` que lanza una
`ValidationException` con una falla por clave y afirma la clave publicada en `problem.Extensions["errors"]`, con valores
literales: `Name`→`name`, `Variants[0].Pricing`→`variants[0].pricing`, `Parties.Billing.PersonType`→`parties.billing.personType`,
`Variants[1].OptionValueIds[0]`→`variants[1].optionValueIds[0]`, `[0].Name`→`[0].name`, `Variants[0].Pricing.Prices.COP`→
`variants[0].pricing.prices.COP`, `contract.endDate`→`contract.endDate` (idempotente), `""`→`""`, `IDNumber`→`idNumber`,
`ETag`→`eTag`, `secrets.apiToken`→`secrets.apiToken`. Más `TwoFailuresThatCollapseShareOneKey` (`Name` y `name` → una
entrada `name` con los dos mensajes en orden) y `FieldErrorsAreCamelCasedToo` (un `MessagingDomainException` con
`fieldErrors: {"Variants[1].Code": [...]}`, que ya está al alcance del proyecto, publica `variants[1].code`). RED por compilación si se referencia
`ErrorKeyCasing`; si no, por aserción (corre sin contenedores). Commit `test(api): …`.
1.2. **GREEN:** `ErrorKeyCasing.ToCamelCasePath` y su uso en los dos caminos de `ApiExceptionHandler`. Correr
`ApiExceptionErrorKeysTests` y `ApiExceptionDetailTests`. Commit `fix(api): camelCase the keys of the 422 errors map`.
1.3. **Evidencia (criterio 2):** en `ProductVariantsApiTests.AValueOfAnotherOptionIsRejectedOnItsPosition` la clave pasa a
`variants[1].optionValueIds[0]` y la prueba arma el `HttpRequestMessage` y llama
`ApiEvidence.WriteAsync("catalog_product_variant_errors_camelcase.json", …)`; en
`ServiceContractsPriceReviewApiTests.AFarReviewOrEffectiveDateIsValidationFailed` las claves pasan a `nextReviewDate` y
`effectiveFrom` y deja `service_contracts_price_review_errors_camelcase.json`. Correr las dos filtradas por nombre (Kiri).
Commit `test(catalog,service-contracts): …`.

Revisión del bloque (una).

### Bloque 2 — el contrato en pruebas y documentos (criterios 2, 3 y 5)

2.1. **Barrido de pruebas.** Partir de este Grep (79 líneas en 43 archivos el 2026-12-11) y completarlo con una segunda pasada
por `EnumerateObject` y por comparaciones de listas de claves cerca de `errors`:

```
grep -rnE '(TryGetProperty|GetProperty|ContainsKey)\("[A-Z][A-Za-z0-9]*(\[[0-9]+\])?(\.[A-Za-z0-9]+(\[[0-9]+\])?)*"' tests | grep -iE 'error|problem'
```

Módulos y archivos: Ai (`AgentPlaygroundApiTests`), Catalog (`CopyPriceScalesApiTests`, `ProductManagedExternallyApiTests`,
`ProductPricingApiTests`, `ProductVariantCostsApiTests`, `ProductVariantsApiTests`, `TaxRateApiTests`), Identity
(`InvitationPasswordApiTests`, `PasswordAuthApiTests`), Pos (`PosCustomerApiTests`), Quotations (`CarrierApiTests`,
`ManualOrderApiTests`, `OrderGiftApiTests`, `OrderSettingsApiTests`, `PartyPostalCodeApiTests`, `PaymentModeApiTests`,
`PdfContentApiTests`, `QuotationApiTests`, `QuotationEditsApiTests`, `QuotationOneStepCreationApiTests`,
`QuotationSettingsApiTests`, `QuotationShippingApiTests`), Reporting (`OrdersReportSummaryApiTests`,
`PriceChangeReportApiTests`), ServiceContracts (`ServiceContractsPriceReviewApiTests`), Siigo (`SiigoInvoiceBatchApiTests`),
Store (`PublicBuyerOrdersApiTests`), Tenancy (`MembershipLifecycleApiTests`), Wholesale
(`DistributorBillingCompanyEmailApiTests`, `PriceListExclusionsApiTests`), Wms (`EquipmentApiTests`, `EquipmentTypeApiTests`,
`ReceivingSerialApiTests`, `LocationApiTests`, `OwnerApiTests`, `StockQueryTests`, `HandlingUnitPutawayRescueTests`,
`TaskSupervisorApiTests`, `UomApiTests`, `VariantProfileApiTests`, `WarehouseApiTests`, `WarehouseLayoutApiTests`,
`WarehouseLayoutProductsApiTests`). Cada clave esperada se reescribe a mano con la regla (no con el helper: sería
tautológica). Estas pruebas ya están en RED desde 1.2; cada una se corre filtrada por su nombre. Un commit por módulo
(`test(<modulo>): expect camelCase keys in the errors map`). Una prueba camelCase que ya existía (Hr, Payroll, Scheduling,
Messaging, Integrations) **no** se toca: es la evidencia del criterio 3; corre filtrada una por módulo para confirmarlo.
2.2. **Documentos:** README línea 1325 («claves camelCase por segmento, como el cuerpo JSON; un segmento sin minúsculas,
como un código de moneda, va tal cual») y las 14 `errors.<Pascal>`; `.claude/rules/quotations-pos-catalog.md:80-83` y
`.claude/rules/wms.md:469`; `docs/integracion-cotizaciones-y-pedidos.md`. Commit `docs: …`.

Revisión del bloque (una).

### Bloque 3 — quitar la base copiada (criterio 4)

3.1. **RED:** ajustar primero las unitarias de Hr, Payroll y Scheduling listadas en la sección 5 y
`SchedulingChannelServiceTests` al nombre de FluentValidation (`FirstName`, `Contract.EndDate`, `Overtime[0].Hours`,
`ServiceId`…), y borrar `HrValidatorTests` y `PayrollValidatorTests`. Correrlas filtradas: fallan porque la base todavía
renombra. Commit `test(hr,payroll,scheduling): …`.
3.2. **GREEN:** los 46 validadores heredan de `AbstractValidator<T>`; borrar las tres bases. Build de la solución y las
unitarias de los tres módulos; de integración, una prueba HTTP de `errors` por módulo filtrada por nombre (camelCase sin
cambio, criterio 3). Commit `refactor(hr,payroll,scheduling): drop the copied camelCase validator bases`.
3.3. **Tarjeta aparte (la sesión que coordina, al cerrar):** crear `[backend] Quitar los OverridePropertyName redundantes
tras normalizar el mapa errors` con el conteo (347 en 90 archivos, archivos por módulo: Messaging 22, Siigo 13, Wms 11,
Shopify 8, Tenancy 6, Integrations 5, Notifications 4, y 1 a 3 en otros doce), el criterio de «redundante» (el override es igual a la ruta de FluentValidation
normalizada) y la red (las pruebas de `errors` del módulo).

**Cobertura:** criterio 1 → 1.1, 1.2; criterio 2 → 1.3, 2.1; criterio 3 → 2.1 (pruebas camelCase sin tocar), 3.2;
criterio 4 → 3.1, 3.2, 3.3; criterio 5 → 2.2. Evidencia: `catalog_product_variant_errors_camelcase.json` (1.3) y
`service_contracts_price_review_errors_camelcase.json` (1.3).

**Al cerrar (sesión que cierra):** el gate sólo corre las pruebas de los archivos de prueba cambiados; una lectura PascalCase
que el barrido no encontró sólo saldría en la suite completa. Por eso el comentario de cierre nombra el Grep usado, y
`docs/estado.md` registra el cambio de contrato y el orden de despliegue (frontend primero).

## 7. Atajos prohibidos

- Normalizar sólo en Catalog o ServiceContracts, o con una cuarta base copiada.
- Normalizar sólo `ValidationException` y dejar `IHasFieldErrors` en PascalCase.
- Dejar las bases de Hr, Payroll y Scheduling «por si acaso», o quitar `OverridePropertyName` en esta rama (va en su tarjeta).
- Cambiar la clave en el cliente o escribir en `qep-frontend` desde esta sesión.
- Una regex sobre la clave entera, o bajar sólo la primera letra (`iD`, `cOP`).
- `ValidatorOptions.Global.PropertyNameResolver` o tocar `PropertyName` en otro lugar que el manejador.
- Calcular el valor esperado de una prueba con `ErrorKeyCasing` (tautológica) o comparar claves sin mayúsculas en la prueba
  para que pase con las dos formas: la prueba fija la forma exacta.
- Borrar o saltar una prueba de integración que leía PascalCase en vez de actualizar su clave.
- Mergear a `develop` antes de que la tarjeta `[frontend]` llegue a «Code Review».

## 8. Lo que queda al criterio del implementador

- El nombre de la clase y del método del normalizador, siempre que viva en `src/Api` y sea interno.
- Si `FieldErrors` se re-agrupa con LINQ o con un diccionario acumulado, con `StringComparer.Ordinal` y sin perder el orden
  de los mensajes.
- Cómo arma el `HttpRequestMessage` de las dos pruebas de evidencia (imitar `ProductDeletionWmsGuardApiTests`).
- El agrupado de commits del Paso 2.1 por módulo (uno por módulo o varios módulos chicos juntos).
- Ajustar comentarios y `<summary>` que citen la forma vieja de la clave al pasar por esos archivos.
