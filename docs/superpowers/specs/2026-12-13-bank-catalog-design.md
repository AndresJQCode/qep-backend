# Catálogo de bancos y tipo de cuenta en las cuentas de la compañía

Tarjeta: Trello `JXBqljVd` (<https://trello.com/c/JXBqljVd>), «[backend] Catálogo de bancos y tipo de cuenta en las cuentas
de la compañía». Rebanada 1 de 3. Rama: `feature/bank-catalog` (desde `develop` `a74967335`). Contrato aprobado por el owner
el 2026-12-13 (en la tarjeta). Habilita `[frontend]` <https://trello.com/c/q1IPzSJy>. Migración: **aditiva** (dos columnas
nulas en `companies.company_bank_accounts` y un `UPDATE` que sólo llena la columna nueva).

## 1. Qué y por qué

Pedido literal de la tarjeta:

> Catálogo fijo de bancos (BuildingBlocks) y, en las cuentas bancarias de la compañía, bankCode y accountType. Sin eso no se
> puede armar el archivo plano de Bancolombia.

Contrato aprobado (copia de la tarjeta):

- **Ruta nueva:** `GET /api/v1/tenants/{tenantId}/banks` → `[{ code, name }]`, cualquier usuario del tenant.
- **Campos:** cada cuenta de la compañía (`CompanyBankAccountPayload`) suma `bankCode` (string, `null` = sin enlazar) y
  `accountType` (`Savings` | `Checking`, `null` = sin definir). Con `bankCode`, el `bankName` lo pone el catálogo.
- **Errores:** `422 companies.company.bank_code_unknown` (campo `bankAccounts[i].bankCode`), `422
  companies.company.account_type_invalid` (campo `accountType`; ver nota abajo).
- **Lo que no cambia:** sin `bankCode` se sigue aceptando `bankName` (frontend actual); `CompanyListBankAccount`; no se borra
  ningún dato.
- **Migración:** columnas nuevas nulas; `bankCode` se llena sólo donde el nombre coincide exacto (sin distinguir mayúsculas
  ni espacios de borde) con el catálogo. El `Up` nunca borra datos.

Nota sobre el campo de `account_type_invalid`: `accountType` es un campo **de cada cuenta**, igual que `bankCode`, así que la
clave del mapa `errors` es `bankAccounts[i].accountType` (indexada, como `bankAccounts[1].currency` hoy). El contrato dice
«campo `accountType`» como abreviatura; marcar la fila equivocada de un campo repetido es lo mismo que no marcar ninguna
(`CompanyWriteRules`, comentario de `RuleForEach`). Se registra en el comentario de cierre.

Criterios de aceptación (de la tarjeta):

- **CA-1.** La ruta devuelve el catálogo a un usuario del tenant.
- **CA-2.** Crear o editar una compañía con `bankCode` y `accountType` los guarda y devuelve; un código desconocido responde
  422 en su campo.
- **CA-3.** Una petición sin los campos nuevos sigue funcionando.
- **CA-4.** Tras la migración, una cuenta «bancolombia» queda con `1007` y una con nombre no reconocido queda con `bankCode`
  nulo y su texto intacto.

Prototipo: ninguno.
Necesidad: <https://trello.com/c/lzGwUQTe>.
Evidencia: API

### Verificación de los códigos del catálogo

Fuente: Banco de la República, «CENIT — Entidades autorizadas»,
<https://www.banrep.gov.co/es/sistemas-pago/cenit/entidades-autorizadas> (página con «Última modificación: viernes, 27 de
noviembre de 2026»), leída el 2026-12-13. La página dice «Total de participantes en CENIT: 51» y lista 48; los tres que
faltan no son ninguno de los 31 de la tarjeta (los 31 aparecen). El PDF enlazado
(`https://www.banrep.gov.co/sites/default/files/codigos-compensacion-cenit.pdf`) se descargó pero **no se pudo leer** (sin
capa de texto legible desde la herramienta): no se cotejó contra él.

Resultado: **los 31 códigos de la tarjeta coinciden con la lista oficial; ninguno difiere.** El nombre de cada banco es el de
Banrep, tal cual (decisión de este spec: es la fuente verificada; los nombres cortos de la tarjeta eran un resumen).

| Código | Nombre (Banrep) | En la tarjeta |
| --- | --- | --- |
| 1040 | Banco Agrario de Colombia | Agrario 1040 |
| 1052 | Banco AV Villas | AV Villas 1052 |
| 1059 | Bancamía | Bancamía 1059 |
| 1061 | Banco Bancoomeva | Bancoomeva 1061 |
| 1013 | Banco BBVA | BBVA 1013 |
| 1032 | Banco BCSC | BCSC 1032 |
| 1001 | Banco de Bogotá | Bogotá 1001 |
| 1023 | Banco de Occidente | Occidente 1023 |
| 1051 | Banco Davivienda | Davivienda 1051 |
| 1062 | Banco Falabella | Falabella 1062 |
| 1063 | Banco Finandina | Finandina 1063 |
| 1012 | Banco GNB Sudameris | GNB Sudameris 1012 |
| 1006 | Banco Itaú | Itaú 1006 |
| 1070 | Banco Lulo Bank | Lulo Bank 1070 |
| 1047 | Banco Mundo Mujer | Mundo Mujer 1047 |
| 1060 | Banco Pichincha | Pichincha 1060 |
| 1002 | Banco Popular | Popular 1002 |
| 1069 | Banco Serfinanza | Serfinanza 1069 |
| 1007 | Bancolombia | Bancolombia 1007 (confirmado además con un archivo aceptado) |
| 1009 | Banco Citibank | Citibank 1009 |
| 1066 | Banco Coopcentral | Coopcentral 1066 |
| 1019 | Scotiabank - Colpatria | Scotiabank Colpatria 1019 |
| 1058 | BAN100 S.A | Ban100 1058 |
| 1067 | Mibanco | Mibanco 1067 |
| 1370 | Coltefinanciera | Coltefinanciera 1370 |
| 1292 | Confiar Cooperativa Financiera | Confiar 1292 |
| 1283 | Cooperativa Financiera de Antioquia | CFA 1283 |
| 1289 | Cotrafa | Cotrafa 1289 |
| 1286 | JFK Cooperativa Financiera | JFK 1286 |
| 1121 | Financiera JURISCOOP | Juriscoop 1121 |
| 1809 | NU COLOMBIA COMPAÑÍA DE FINANCIAMIENTO S.A. | Nu 1809 |

Sin verificar: que cada código sea el que espera el archivo plano de Bancolombia (sólo `1007` está probado con un archivo
aceptado); eso es de la rebanada 3. Entidades de la lista oficial que la tarjeta no pide (JP Morgan, Santander de Negocios,
DALE, MOVII, RappiPay, etc.) no entran: no se inventa alcance.

## 2. Diseño

Términos (de la tarjeta; mandan sobre `docs/glosario.md`, que se pone al día al cerrar la rama):

- **Catálogo de bancos** (`BankCatalog`): Lista de bancos con su código de compensación. nuevo
- **Compañía** (`Company`): Persona jurídica que factura y paga dentro de una Empresa. nuevo

Piezas:

| Pieza | Capa / módulo | Patrón | Término → nombre en código |
| --- | --- | --- | --- |
| Catálogo fijo de bancos | `BuildingBlocks.Domain`, carpeta `Banking` | catálogo estático compartido (`static class` con `All`, `Find`, `IsKnown`), como `TaxCountries` y `DocumentTypesByCountry` | Catálogo de bancos → `BankCatalog`; cada entrada `Bank(string Code, string Name)` |
| Tipo de cuenta | `BuildingBlocks.Domain/Banking` | enum compartido; viaja por nombre (`Savings`, `Checking`) | `BankAccountType` (se **mueve** desde `Modules.Hr.Domain`, mismo nombre y miembros) más `BankAccountTypes.TryParse` (sólo nombre exacto, como `HrEnums.TryParse`) |
| Ruta `GET /tenants/{tenantId}/banks` | raíz de composición `src/Api` | endpoint mínimo con `RequireAuthorization()` y el claim de tenant comparado con la ruta → `403 authorization.denied`, como `TenantModulesEndpoints` | `BankCatalogEndpoints.MapBankCatalogEndpoints` |
| Cuenta de la compañía con código y tipo | `Modules.Companies.Domain` | value object owned (`CompanyBankAccount`): suma `BankCode` (`string?`) y `AccountType` (`BankAccountType?`); `Normalized` recorta el código, lo exige en el catálogo y, con código, pone `BankName` = nombre del catálogo | Compañía → `Company`, `CompanyBankAccount` |
| Error con campo | `Modules.Companies.Domain` | `CompaniesDomainException` pasa a implementar `IHasFieldErrors` (constructor con `fieldErrors` opcional), como `CustomersDomainException` | — |
| Contrato HTTP | `Modules.Companies.Application` | `CompanyBankAccountPayload` suma `string? BankCode = null, string? AccountType = null` al final (posicional con default, para no tocar las construcciones existentes, como `CompanyWithholdingTaxRateDto.AppliesTo`) | — |
| Mapeo payload → dominio | `Modules.Companies.Application` (`CompanyMapping.ToDomain`) | parsea `AccountType` con `BankAccountTypes.TryParse`; uno que no es `Savings`/`Checking` lanza `CompaniesDomainException("companies.company.account_type_invalid", …, { "BankAccounts[i].AccountType": […] })` | — |
| Validador | `CompanyWriteRules` | `BankName` `NotEmpty` sólo cuando no viene `BankCode`; el duplicado usa como banco el nombre del catálogo cuando hay código conocido (misma clave que `DeduplicationKey`) | — |
| Persistencia | `Modules.Companies.Infrastructure` | columnas `bank_code varchar(4) NULL` y `account_type varchar(16) NULL` (`HasConversion<string>()`, como `HrDbContext.bank_account_type`) en `company_bank_accounts`; migración EF con `UPDATE` de llenado escrito a mano | — |

Reglas que fija este diseño:

- **Dónde se valida el código.** En el dominio (`CompanyBankAccount.Normalized`), porque `Companies.Domain` ya ve
  `BuildingBlocks.Domain` y «con código, el nombre lo pone el catálogo» es un invariante de la cuenta. `Company.NormalizeBankAccounts`
  pasa el índice de la fila para que el error salga con `BankAccounts[i].BankCode` (`ApiExceptionHandler` lo baja a camelCase).
  El código y el campo salen juntos: es el único 422 que el formulario lee y además lleva el código del contrato.
- **El validador no comprueba `bankCode` ni `accountType`.** Si lo hiciera, el 422 saldría con `validation.failed` y no con
  los códigos del contrato (`ApiExceptionHandler.MapException`: `ValidationException` gana).
- **Sin `bankCode`, nada cambia:** `BankName` libre y obligatorio, como hoy (CA-3). Con `bankCode` y un `bankName` distinto,
  gana el catálogo, sin error.
- **Respuesta:** `bankCode` y `accountType` viajan siempre en el detalle (`null` cuando no hay); `CompanyListBankAccount` y
  `AccountNumbers` no cambian.
- **Orden de `GET /banks`:** el de `BankCatalog.All`, alfabético por nombre (`StringComparer.OrdinalIgnoreCase` sobre el
  nombre de Banrep; con `Ordinal`, «Banco de Bogotá» caía después de «Banco Serfinanza»), fijo. Respuesta: `Results.Ok(BankCatalog.All)`, como `CurrencyEndpoints` devuelve `Currencies.All`.
- **Migración:** el `UPDATE` lleva la lista **congelada como literales** en la migración (no lee `BankCatalog`, que puede
  cambiar después y reescribir el pasado), con `WHERE bank_code IS NULL AND lower(btrim(bank_name)) = lower(v.name)`. Sólo
  escribe la columna nueva, que nace nula: no pisa ningún valor guardado y no toca `bank_name`.

Alternativas descartadas:

- *Catálogo como tabla con semilla:* el catálogo es fijo y global; una tabla obliga a migrar por cada banco y el repo ya
  resuelve los catálogos fijos en código (`Currencies`, `TaxCountries`).
- *Catálogo en `Tenancy.Application` (donde vive `Currencies`):* la tarjeta lo pide en BuildingBlocks y el dominio de
  Companies (y el de Hr en la rebanada 2) tiene que verlo; `Tenancy.Application` no es visible desde un dominio.
- *Ruta en `Modules.Companies.Api`:* el catálogo no es de Companies; la rebanada 2 (empleados) lo usa igual. Las rutas sin
  permiso de módulo que sirve cualquier miembro viven en `src/Api` (`TenantModulesEndpoints`).
- *Ruta sin tenant (`/api/v1/banks`, como `/currencies`):* el contrato aprobado fija `/tenants/{tenantId}/banks`.
- *Un `CompanyBankAccountType` propio en Companies:* duplicaría el enum de Hr; dos definiciones del mismo concepto divergen.
- *Dejar el enum de Hr y crear otro en BuildingBlocks hasta la rebanada 2:* duplicación temporal sin dueño; el movimiento es
  mecánico (un `using`) y el valor guardado (`Savings`/`Checking`) no cambia, así que no hay migración en Hr.
- *Validar `bankCode` en el validador con un código propio:* el manejador central responde `validation.failed` a toda
  `ValidationException`; cambiarlo es tocar el contrato de todos los 422.
- *Llenar `bank_code` con coincidencia aproximada (contiene, sin tildes):* el contrato pide coincidencia exacta; lo aproximado
  enlazaría mal «Banco de Bogotá» con «Bogotá Seguros».

## 3. Código a imitar

| Pieza nueva | Imitar |
| --- | --- |
| `BankCatalog`, `Bank` | `src/BuildingBlocks/BuildingBlocks.Domain/Taxes/TaxCountries.cs` (`All`, `Find` recortando) y `src/BuildingBlocks/BuildingBlocks.Domain/Identification/DocumentTypesByCountry.cs` (`IsKnown`) |
| `BankAccountType`, `BankAccountTypes.TryParse` | `src/Modules/Hr/Modules.Hr.Domain/BankAccountType.cs` (se mueve) y `src/Modules/Hr/Modules.Hr.Application/HrEnums.cs` (sólo nombre exacto) |
| `BankCatalogEndpoints` | `src/Api/TenantModulesEndpoints.cs` (claim de tenant → `RequestForbiddenException`) y `src/Modules/Tenancy/Modules.Tenancy.Api/CurrencyEndpoints.cs` (devolver el catálogo) |
| `CompaniesDomainException` con campos | `src/Modules/Customers/Modules.Customers.Domain/CustomersDomainException.cs` |
| Campos nuevos en el payload | `src/Modules/Companies/Modules.Companies.Application/CompaniesDtos.cs` (`CompanyWithholdingTaxRateDto.AppliesTo`, parámetro final con default) |
| Columna enum como texto | `src/Modules/Hr/Modules.Hr.Infrastructure/Persistence/HrDbContext.cs` (`bank_account_type`, `HasConversion<string>().HasMaxLength(32)`) |
| Migración con SQL a mano | `src/Modules/Companies/Modules.Companies.Infrastructure/Persistence/Migrations/20260819165638_CompanyBankAccounts.cs` (constantes y `migrationBuilder.Sql`) |
| Prueba de migración | `tests/Modules/Companies/Modules.Companies.IntegrationTests/CompanyChargesVatMigrationTests.cs` |
| Prueba de API con evidencia | `tests/Modules/Companies/Modules.Companies.IntegrationTests/CompanyWriteApiTests.cs` (`ApiEvidence.WriteAsync`) |
| Pruebas unitarias del catálogo | `tests/Modules/Companies/Modules.Companies.UnitTests/DocumentTypesByCountryTests.cs` |
| Pruebas unitarias de la cuenta | `tests/Modules/Companies/Modules.Companies.UnitTests/CompanyBankAccountTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: **el `Up` de una migración nunca borra datos** (aquí sólo `ADD COLUMN` nulas y un `UPDATE` que
  llena la columna nueva); antes del merge se revisa el `Up` y se informa al owner. TDD con RED y GREEN literales. No inventar.
- `CLAUDE.md` § Convenciones: BFF (los dos campos viajan siempre en el detalle, `null` explícito, enum por nombre; el motivo
  en el DTO); aislamiento de tenant con **403, nunca 404**; ningún status armado a mano (mapeo central en
  `src/Api/ApiExceptionHandler.cs`); el 422 que marca un campo lleva el mapa `errors`.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición (nunca `Set-Content`); `dotnet build` sin pipe;
  `Api.exe` corriendo bloquea; subagente con rutas absolutas del worktree.
- `.claude/rules/companies.md`: no aplica al fondo (no hay tabla nueva que nombre una compañía); se carga al tocar el módulo.
- `.claude/rules/sql-entre-modulos.md`: ningún adaptador de Bootstrapper lee `companies.company_bank_accounts` por nombre
  (verificado con búsqueda); la columna nueva no crea esa dependencia.
- `.claude/rules/rrhh.md`: se carga al mover `BankAccountType`; el movimiento no cambia columnas ni valores.
- `tests/ArchitectureTests/`: `CompaniesLayerTests`, `HrLayerTests` y `ValidationErrorKeyTests` (snapshot
  `ValidationErrorKeys.snapshot.txt`) deben seguir en verde; ninguna clave de validación nueva.
- `docs/evidencia.md` del plugin: evidencia sólo de pruebas automáticas, en `TestResults/evidencia/`, con datos de seed.

## 5. Archivos

Crear:

- `src/BuildingBlocks/BuildingBlocks.Domain/Banking/BankCatalog.cs` — `Bank(Code, Name)` y `BankCatalog` (`All` con los 31
  de la tabla, `Find(string?)` recortando, `IsKnown`, `BankCodeMaxLength = 4`).
- `src/BuildingBlocks/BuildingBlocks.Domain/Banking/BankAccountType.cs` — el enum movido (`Savings`, `Checking`) y
  `BankAccountTypes.TryParse` (nombre exacto).
- `src/Api/BankCatalogEndpoints.cs` — `GET /api/v1/tenants/{tenantId:guid}/banks`.
- `src/Modules/Companies/Modules.Companies.Infrastructure/Persistence/Migrations/<timestamp>_AddCompanyBankCodeAndAccountType.cs`
  (+ `.Designer.cs`) — columnas y `UPDATE` de llenado con la lista congelada.
- `tests/Modules/Companies/Modules.Companies.UnitTests/BankCatalogTests.cs` — catálogo y `TryParse`.
- `tests/Modules/Companies/Modules.Companies.IntegrationTests/BankCatalogApiTests.cs` — la ruta (200 y 403).
- `tests/Modules/Companies/Modules.Companies.IntegrationTests/CompanyBankCodeApiTests.cs` — crear/editar con los campos, 422
  y compatibilidad.
- `tests/Modules/Companies/Modules.Companies.IntegrationTests/CompanyBankCodeMigrationTests.cs` — CA-4.

Modificar:

- `src/Modules/Hr/Modules.Hr.Domain/BankAccountType.cs` — se borra (se movió).
- Archivos de Hr que usan `BankAccountType` — sólo el `using BuildingBlocks.Domain.Banking;`:
  `Modules.Hr.Domain/Employee.cs`, `Modules.Hr.Domain/PaymentDetails.cs`, `Modules.Hr.Application/{ActivityChanges,
  EmployeeDetailComposer, EmployeeImportRowParser, EmployeeRules, HrDtos, HrImportColumns, HrLabels, HrRequests,
  HrRequestValidators}.cs`, `Modules.Hr.Infrastructure/Excel/ClosedXmlEmployeeImportTemplateBuilder.cs`,
  `Modules.Hr.Infrastructure/Persistence/HrDbContext.cs`, y las pruebas `tests/Modules/Hr/Modules.Hr.IntegrationTests/
  EmployeeImportApiTests.cs`, `tests/Modules/Hr/Modules.Hr.UnitTests/{ActivityChangesTests, EmployeeImportRowParserTests,
  HrLabelsTests}.cs` (los que lo necesiten para compilar).
- `src/Api/Program.cs` — `app.MapBankCatalogEndpoints();` junto a `MapTenantModulesEndpoints`.
- `src/Modules/Companies/Modules.Companies.Domain/CompaniesDomainException.cs` — `IHasFieldErrors`.
- `src/Modules/Companies/Modules.Companies.Domain/CompanyBankAccount.cs` — `BankCode`, `AccountType`, `Normalized(int index)`
  con el catálogo, `BankCodeMaxLength`.
- `src/Modules/Companies/Modules.Companies.Domain/Company.cs` — `NormalizeBankAccounts` pasa el índice.
- `src/Modules/Companies/Modules.Companies.Application/CompaniesDtos.cs` — `CompanyBankAccountPayload` con los dos campos y
  la nota BFF.
- `src/Modules/Companies/Modules.Companies.Application/CompanyMapping.cs` — `ToDto` devuelve los campos; `ToDomain` parsea
  `AccountType` con índice.
- `src/Modules/Companies/Modules.Companies.Application/CompanyWriteRules.cs` — `BankName` condicional y duplicado con nombre
  del catálogo.
- `src/Modules/Companies/Modules.Companies.Infrastructure/Persistence/CompaniesDbContext.cs` — mapeo de `bank_code` y
  `account_type`.
- `src/Modules/Companies/Modules.Companies.Infrastructure/Persistence/Migrations/CompaniesDbContextModelSnapshot.cs` —
  regenerado por EF.
- `tests/Modules/Companies/Modules.Companies.UnitTests/CompanyBankAccountTests.cs` — casos del dominio.
- `tests/Modules/Companies/Modules.Companies.UnitTests/CompanyWriteRulesTests.cs` — `BankName` vacío con `BankCode`.

## 6. Pasos

Dos bloques; cada paso es un commit. Las integraciones se corren filtradas por nombre de prueba (`--filter
"FullyQualifiedName~<Prueba>"`, `-e DOCKER_HOST=npipe://./pipe/kiri`); el gate lo corre quien cierra la rama.

### Bloque 1 — catálogo, tipo de cuenta y ruta (CA-1)

1. **Catálogo.** RED: `BankCatalogTests.TheCatalogHasTheThirtyOneBanksWithTheirCenitCodes` afirma, con la tabla de §1 escrita
   como literales en la prueba, que `BankCatalog.All` tiene exactamente esos 31 pares código-nombre; `FindTrimsTheCode`
   (`" 1007 "` → Bancolombia); `AnUnknownCodeIsNotFound` (`"9999"`, `""`, `null` → `null`); `TheCatalogIsSortedByName`. El
   RED es el fallo de compilación. GREEN: `BankCatalog.cs`.
2. **Tipo de cuenta movido.** RED: `BankCatalogTests.AccountTypeParsesOnlyTheExactMemberName` (`"Savings"`, `"Checking"` →
   sí; `"savings"`, `"0"`, `"1"`, `""`, `null` → no). GREEN: `BuildingBlocks.Domain/Banking/BankAccountType.cs`, borrar el de
   Hr y ajustar los `using` de Hr; `dotnet build` de la solución y las unitarias de Hr en verde (sin cambio de
   comportamiento).
3. **Ruta.** RED: `BankCatalogApiTests.ListReturnsTheCatalogToATenantUser` — un cliente del stub con `TenantId` y **sin
   permisos de companies** pide `GET /api/v1/tenants/{TenantId}/banks` y recibe `200` con 31 elementos, el de `code` `"1007"`
   con `name` `"Bancolombia"`; deja `Banks_get_devuelve_catalogo.json`. `ListForAnotherTenantIsForbidden` — mismo cliente con
   la ruta de `OtherTenantId` → `403` con `code` `authorization.denied`. GREEN: `BankCatalogEndpoints.cs` y su línea en
   `Program.cs`.

### Bloque 2 — cuentas de la compañía y migración (CA-2, CA-3, CA-4)

4. **Dominio.** RED en `CompanyBankAccountTests`: `CreateWithAKnownBankCodeTakesTheCatalogName` (código `"1007"`, `BankName`
   `"lo que sea"` → `BankName` `"Bancolombia"`, `BankCode` `"1007"`); `CreateWithAnUnknownBankCodeIsRejectedOnItsRow` (la
   segunda cuenta con `"9999"` → `CompaniesDomainException` con `Code` `companies.company.bank_code_unknown` y `FieldErrors`
   con la clave `BankAccounts[1].BankCode`); `CreateWithoutBankCodeKeepsTheFreeBankName` (sin código, `BankName` recortado y
   `BankCode`/`AccountType` en `null`); `CreateKeepsTheAccountType`. GREEN: `CompaniesDomainException` con `IHasFieldErrors`,
   `CompanyBankAccount` y `Company.NormalizeBankAccounts`.
5. **Validador.** RED en `CompanyWriteRulesTests`: `ABlankBankNameIsAllowedWithABankCode` (sin error en
   `BankAccounts[0].BankName`) y `ABlankBankNameIsStillRejectedWithoutABankCode`; `TheSameCatalogBankTwiceIsADuplicate` (dos
   cuentas con `1007`, mismo número y moneda, una con `bankName` distinto → error de duplicado). GREEN: `CompanyWriteRules`.
6. **Contrato, mapeo y persistencia.** RED en `CompanyBankCodeApiTests` (datos del harness: `CompaniesApiHarness`, ciudad
   sembrada):
   - `CreateWithBankCodeAndAccountTypeStoresAndReturnsThem` — `POST` con una cuenta `{ bankCode: "1007", accountType:
     "Savings", accountNumber: "CTA-000123", currency: "COP" }` sin `bankName` → `201`, la cuenta vuelve con `bankCode`
     `"1007"`, `accountType` `"Savings"` y `bankName` `"Bancolombia"`, y un `GET` del detalle devuelve lo mismo. Deja
     `Companies_post_con_bank_code_devuelve_201.json`.
   - `UpdateWithBankCodeAndAccountTypeStoresAndReturnsThem` — `PUT` con `If-Match` cambiando a `bankCode` `"1051"` y
     `accountType` `"Checking"` → `200` y el `GET` posterior los trae. Deja `Companies_put_con_bank_code_devuelve_200.json`.
   - `CreateWithAnUnknownBankCodeReturns422OnItsField` — segunda cuenta con `bankCode` `"9999"` → `422`, `code`
     `companies.company.bank_code_unknown`, `errors` con `bankAccounts[1].bankCode`. Deja
     `Companies_post_bank_code_desconocido_devuelve_422.json`.
   - `CreateWithAnInvalidAccountTypeReturns422OnItsField` — `accountType` `"Ahorros"` → `422`, `code`
     `companies.company.account_type_invalid`, `errors` con `bankAccounts[0].accountType`. Deja
     `Companies_post_account_type_invalido_devuelve_422.json`.
   - `CreateWithoutTheNewFieldsStillWorks` — el cuerpo de hoy (`BankAccount("CTA-000123")`, sin `bankCode` ni
     `accountType`) → `201`, `bankName` `"Bancolombia"` tal cual, `bankCode` y `accountType` `null`; y el listado sigue
     trayendo `bankAccounts[{ bankName, accountNumber }]`. Deja `Companies_post_sin_campos_nuevos_devuelve_201.json`.
   GREEN: `CompanyBankAccountPayload`, `CompanyMapping` (`ToDto` y `ToDomain` con el parseo indexado), mapeo en
   `CompaniesDbContext` y migración `AddCompanyBankCodeAndAccountType` generada con `dotnet ef migrations add` (columnas
   nulas).
7. **Llenado en la migración.** RED: `CompanyBankCodeMigrationTests.TheMigrationLinksTheAccountsWhoseNameMatchesTheCatalog`
   — migra hasta `20261128120258_AddCostaRicaCompanyDocumentTypes`, inserta una compañía con tres cuentas: `"bancolombia"`,
   `"  BANCO DE BOGOTÁ  "` y `"(banco sin especificar)"`; migra al final y afirma con SQL: la primera con `bank_code`
   `1007`, la segunda con `1001`, la tercera con `bank_code` nulo, y las tres con `bank_name` **idéntico** al insertado y
   `account_type` nulo. GREEN: el `migrationBuilder.Sql` del `Up` con la lista congelada; el `Down` suelta las dos columnas.

Cobertura: CA-1 → paso 3; CA-2 → pasos 4 y 6 (crear, editar, 422 en su campo); CA-3 → pasos 5 y 6
(`CreateWithoutTheNewFieldsStillWorks`); CA-4 → paso 7.

Evidencia (cada archivo lo deja la prueba nombrada con `ApiEvidence.WriteAsync`, en `TestResults/evidencia/`, contrato `{
prueba, peticion, respuesta }` de `docs/evidencia.md`, sólo con datos del harness):

| Archivo | Prueba |
| --- | --- |
| `Banks_get_devuelve_catalogo.json` | `BankCatalogApiTests.ListReturnsTheCatalogToATenantUser` |
| `Companies_post_con_bank_code_devuelve_201.json` | `CompanyBankCodeApiTests.CreateWithBankCodeAndAccountTypeStoresAndReturnsThem` |
| `Companies_put_con_bank_code_devuelve_200.json` | `CompanyBankCodeApiTests.UpdateWithBankCodeAndAccountTypeStoresAndReturnsThem` |
| `Companies_post_bank_code_desconocido_devuelve_422.json` | `CompanyBankCodeApiTests.CreateWithAnUnknownBankCodeReturns422OnItsField` |
| `Companies_post_account_type_invalido_devuelve_422.json` | `CompanyBankCodeApiTests.CreateWithAnInvalidAccountTypeReturns422OnItsField` |
| `Companies_post_sin_campos_nuevos_devuelve_201.json` | `CompanyBankCodeApiTests.CreateWithoutTheNewFieldsStillWorks` |

Al final del bloque 2: `ValidationErrorKeyTests`, `CompaniesLayerTests` y `HrLayerTests` filtradas, y las clases
`CompanyWriteApiTests` y `CompanyBankCodeApiTests` completas una vez.

## 7. Atajos prohibidos

- Evidencia tomada a mano (un `curl` o una captura del agente): sólo la que dejan las pruebas.
- Datos reales en una captura o `.json`: sólo datos de seed del harness.
- Validar `bankCode` o `accountType` en el validador (el 422 saldría `validation.failed` y no con el código del contrato).
- Un `CompanyBankAccountType` o una copia del catálogo dentro de Companies, o dejar el enum duplicado en Hr.
- Leer `BankCatalog` desde la migración, o un `UPDATE` que toque `bank_name` o filas con `bank_code` ya lleno.
- `Set-Content`/`Out-File` sobre un `.cs`; prueba del catálogo que compare `BankCatalog.All` consigo mismo (los valores
  esperados son los literales de §1).
- Un 404 o un 200 vacío para otro tenant en `/banks`: es 403.
- Simular `ICompanyGeographyLookup` u otra pieza propia en las pruebas de API: base real con Testcontainers, como las vecinas.

## 8. Lo que queda al criterio del implementador

- El texto de los mensajes de los dos errores nuevos (en inglés, como el resto del módulo, sin el valor enviado).
- El timestamp de la migración y la forma del `VALUES` congelado (mismo resultado: coincidencia por `lower(btrim())`).
- Si `Normalized` recibe el índice como parámetro o `NormalizeBankAccounts` reenvuelve la excepción con el campo, mientras la
  clave sea `BankAccounts[i].BankCode`.
- La redacción de la nota BFF del payload y de los comentarios.
- Si `BankCatalogApiTests` reutiliza `CompaniesApiHarness.CreateClient` sin permisos o arma su cliente; debe ser sin permisos
  de companies.
