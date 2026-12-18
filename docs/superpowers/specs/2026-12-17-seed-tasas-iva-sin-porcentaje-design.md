# Nombres de las tasas de IVA sembradas, sin el porcentaje

- **Tarjeta:** [backend] «error en seed de tasas de impuesto», <https://trello.com/c/YmZrolnM>.
- **Rama:** `feature/seed-tasas-iva-sin-porcentaje`, desde `develop` `8e1252ad9`.
- **Despliegue:** sin migración ni cambio de contrato. Sólo cambia el nombre con que nacen las tasas nuevas.

## 1. Qué y por qué

### Pedido (copia literal)

> [backend] error en seed de tasas de impuesto
> cuando se crea un tenant de españa por ejemplo se le crean las tasas de impuestos, pero el nombre está mal el nombre de los ivas no debe contener el porcentaje

Prototipo: ninguno

Necesidad: ninguna

Evidencia: ninguna

Motivo de `ninguna`: ningún endpoint crea ni cambia su contrato. Lo que se ve en `GET .../catalog/tax-rates` es un dato
distinto (el nombre), no un campo nuevo; las pruebas son unitarias y de integración del flujo de creación de empresa.

### Verificación contra el código (gana el código)

- Los nombres salen de `TaxCountries.Colombia.VatDefaults` y `TaxCountries.Spain.VatDefaults`
  (`src/BuildingBlocks/BuildingBlocks.Domain/Taxes/TaxCountries.cs:66` y `:75-77`): «IVA 19 %», «IVA 5 %», «Exento» y
  «IVA 21 %», «IVA 10 %», «IVA 4 %», «Exento».
- Los siembra `CompanyDefaultTaxRates.EnsureDefaultVatAsync` (`src/Bootstrapper/CompanyDefaultTaxRates.cs:38-95`) al crear o
  actualizar una empresa que cobra IVA (`CompanyDefaultTaxRateSeeding.Applies`). La siembra no se dispara al crear el tenant
  sino la empresa: el «tenant de España» de la tarjeta es un tenant cuya empresa es ES.
- Colombia tiene la misma falla en la misma tabla, así que entra.
- **Nadie en `src/` busca una tasa sembrada por su nombre.** El único `rate.Name == …` de producción es el salto de
  idempotencia del propio seeder (`CompanyDefaultTaxRates.cs:61`), que compara contra el nombre de la tabla. La tasa del envío
  se elige por porcentaje (`:84-86`); retenciones, Shopify y Siigo resuelven por id, tipo, país o porcentaje (grep de
  `"IVA 19 %"`, `"IVA 21 %"`, `.Name ==` sobre `src/`: sin otros resultados). Los literales viven sólo en pruebas.
- **Índice único** `IX_tax_rates_tenant_name_percentage_base` = (tenant, nombre, porcentaje, base, alcance), sin país. Con los
  nombres nuevos, CO y ES comparten «IVA general» y «IVA reducido» pero con porcentajes distintos (19/21 y 5/10): no chocan.
  Sólo «Exento» 0 coincide, igual que hoy, y se salta como hoy.
- **`CatalogSeeder` / `catalog-products.json` («IVA 19%») no entra.** Es la semilla de desarrollo de arranque
  (`QepSeedRunner.cs:120`, `ExportLoadSeeder.cs:67`), no la de crear empresa; y es idempotente **por nombre**
  (`CatalogSeeder.cs:41-43`): renombrarla crearía una segunda tasa de 19 en cada base local ya sembrada y dejaría los productos
  demo colgados de la nueva. Si el owner la quiere sin porcentaje, es otra tarjeta.

### Criterios de aceptación

- **CA1.** Al crear una empresa ES que cobra IVA, se siembran «IVA general» 21, «IVA reducido» 10, «IVA superreducido» 4 y
  «Exento» 0, con tipo `IVA` y país `ES`.
- **CA2.** Al crear una empresa CO que cobra IVA, se siembran «IVA general» 19, «IVA reducido» 5 y «Exento» 0, con tipo `IVA`
  y país `CO`.
- **CA3.** Ningún nombre de IVA precargado, de ningún país de `TaxCountries.All`, contiene su porcentaje ni el signo `%`.
  «Exento» no cambia.
- **CA4.** La tasa del envío se sigue fijando sólo si está vacía, con la general del país (19 CO, 21 ES).
- **CA5.** La idempotencia se mantiene: otra empresa del mismo país no duplica; una tasa con el mismo nombre y porcentaje,
  activa o no, se salta; un tenant con IVA de CO y otra empresa ES siembra las de ES y salta «Exento» (6 tasas).
- **CA6.** Ninguna tasa ya guardada se toca: no hay migración ni `UPDATE`. **Decisión registrada:** los tenants que ya
  tienen «IVA 19 %», «IVA 21 %», etc. los conservan; renombrarlos es del tenant (editar tasa) o de otra tarjeta con permiso del
  owner (regla dura del `Up`).

### Decisión del agente, a revisar por el owner en Code Review

Los nombres no los da la tarjeta. Se eligen los de la clasificación legal de cada país:
ES → «IVA general» 21, «IVA reducido» 10, «IVA superreducido» 4, «Exento» 0;
CO → «IVA general» 19, «IVA reducido» 5, «Exento» 0.
Consecuencia: un tenant con empresas de los dos países ve dos «IVA general» y dos «IVA reducido», distinguibles por país y
porcentaje (la fila ya trae los dos).

## 2. Diseño

- **`BuildingBlocks.Domain` (`TaxCountries`)**: cambian sólo los literales de `VatDefaults`. La tabla sigue siendo la única
  fuente de los defaults por país; el comentario de `TaxDefaultRate` gana la regla «el nombre no lleva el porcentaje: el
  porcentaje ya es su propio campo».
- **`Bootstrapper` (`CompanyDefaultTaxRates`)**: no cambia. Lee nombre y porcentaje de la tabla; el salto por nombre y
  porcentaje y la del envío por porcentaje siguen valiendo.
- Descartadas:
  - **Quitar el porcentaje al guardar** (`Replace`/regex en el seeder o en `TaxRate.Create`): arregla el síntoma, esconde la
    tabla mala y le cambiaría el nombre a lo que un usuario escribe a mano.
  - **Migración que renombre las tasas existentes:** es un `UPDATE` que pisa un valor guardado; lo prohíbe la regla dura del
    `Up` y la tarjeta no lo pide.
  - **Renombrar también `catalog-products.json`:** rompe la idempotencia por nombre de `CatalogSeeder` (§1).

## 3. Código a imitar

- Literales de la tabla: `src/BuildingBlocks/BuildingBlocks.Domain/Taxes/TaxCountries.cs` (forma actual de `VatDefaults`).
- Prueba unitaria de la tabla: `tests/Modules/Catalog/Modules.Catalog.UnitTests/TaxCountriesTests.cs`
  (`SpainVatDefaults`, `EveryCountryWithDefaultsIsConsistent`).
- Prueba de integración de la siembra:
  `tests/Modules/Companies/Modules.Companies.IntegrationTests/CompanyDefaultTaxRatesApiTests.cs`
  (`ASpanishCompanyWithVatSeedsTheFourSpanishRates`).

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: «el `Up` de una migración nunca borra datos» (un `UPDATE` que pise un valor cuenta): por eso no
  hay migración (CA6). TDD obligatorio. «No inventar»: los nombres quedan como decisión registrada.
- `CLAUDE.md` § Gotchas: editar `.cs` con la herramienta de edición, no con `Set-Content` (literales con tildes no hay, pero
  el archivo trae comentarios acentuados).
- `.claude/rules/quotations-pos-catalog.md` y `.claude/rules/companies.md`: ninguna regla toca `TaxCountries` ni
  `CompanyDefaultTaxRates` (grep sin resultados); se leen por si el implementador toca algo más.
- `docs/superpowers/specs/2026-12-07-spain-tax-rates-design.md` §1: el índice único sin país y el salto de «Exento»,
  que este cambio conserva.

## 5. Archivos

- `src/BuildingBlocks/BuildingBlocks.Domain/Taxes/TaxCountries.cs` — modificar: nombres de `VatDefaults` de CO y ES; nota
  en `TaxDefaultRate` de que el nombre no lleva el porcentaje.
- `tests/Modules/Catalog/Modules.Catalog.UnitTests/TaxCountriesTests.cs` — modificar: `ColombiaVatDefaultsAreTodays` y
  `SpainVatDefaults` con los nombres nuevos; `EveryCountryWithDefaultsIsConsistent` suma la propiedad de CA3.
- `tests/Modules/Companies/Modules.Companies.IntegrationTests/CompanyDefaultTaxRatesApiTests.cs` — modificar: los conjuntos
  esperados y las búsquedas `rate.Name == "IVA 19 %"`/`"IVA 21 %"` de las pruebas de siembra. Donde el nombre deja de ser
  único (`AColombianAndASpanishCompanyShareTheExemptName`), la búsqueda pasa a nombre **y** país. El comentario de las líneas
  176-177 se ajusta: con los nombres nuevos también se comparten «IVA general» y «IVA reducido», sin chocar.
  `SeedingSkipsAnExistingRateWithTheSameNameAndPercentage` crea a mano la tasa con el nombre sembrado («IVA general» 19) y
  afirma «IVA reducido» 5, para seguir probando el salto.
- **No se tocan:** las pruebas que crean «IVA 19 %» o «IVA 21 %» a mano por la API (`TaxRateApiTests`, `ProjectsApiHarness`,
  `QuotationsApiHarness`, `WithholdingSelectionTests`, `QuotationWithholdingLookupTests`, `TaxRateTests`, etc.): ese nombre lo
  escribe un usuario, no la siembra, y sigue siendo válido. Tampoco `CatalogSeeder` ni `catalog-products.json` (§1).

## 6. Pasos

1. **RED unitario (CA1, CA2, CA3).** En `TaxCountriesTests.cs`:
   - `SpainVatDefaults` afirma `[("IVA general", 21), ("IVA reducido", 10), ("IVA superreducido", 4), ("Exento", 0)]` y
     general 21.
   - `ColombiaVatDefaultsAreTodays` afirma `[("IVA general", 19), ("IVA reducido", 5), ("Exento", 0)]` y general 19.
   - `EveryCountryWithDefaultsIsConsistent` suma: ningún `rate.Name` contiene `"%"` ni
     `rate.Percentage.ToString(CultureInfo.InvariantCulture)` cuando el porcentaje es distinto de 0.
   Correr y ver fallar por aserción:
   `dotnet test tests/Modules/Catalog/Modules.Catalog.UnitTests --filter "FullyQualifiedName~TaxCountriesTests"`.
2. **RED de integración (CA1, CA2, CA4, CA5).** Todavía con los literales viejos en `TaxCountries.cs`, en
   `CompanyDefaultTaxRatesApiTests.cs` pasar a los nombres nuevos los esperados de `TwoColombianCompaniesCreateThreeRatesNotSix`,
   `TheFreightRateIsTheNineteenPercentOne`, `SeedingSkipsAnExistingRateWithTheSameNameAndPercentage`,
   `ASpanishCompanyWithVatSeedsTheFourSpanishRates` y `AColombianAndASpanishCompanyShareTheExemptName`; la del envío se
   afirma con la «IVA general» del país (nombre y país en la mixta). Correr las cinco y verlas fallar por los conjuntos
   esperados:
   `dotnet test tests/Modules/Companies/Modules.Companies.IntegrationTests --filter "FullyQualifiedName~CompanyDefaultTaxRatesApiTests"`
   (clase chica, sólo de siembra; antes, mirar que no haya otra corrida de integración en la máquina).
3. **GREEN (todos los CA).** Cambiar los literales de `VatDefaults` en `TaxCountries.cs` y la nota de `TaxDefaultRate`.
   Volver a correr los dos comandos: verdes, incluidas las de idempotencia y envío que no cambian
   (`TwoSpanishCompaniesCreateFourRatesNotEight`, `ConcurrentSpanishCompaniesStillCreateFourRates`,
   `ConcurrentCompaniesStillCreateThreeRates`, `AnExistingFreightRateIsNotReplaced`), que cubren CA4 y CA5.
4. **CA6.** No se agrega migración: `git diff --stat develop` no muestra archivos bajo `Migrations/`. Se nombra en el
   comentario de cierre como decisión registrada.
5. Build de `src/Api` sin errores `CS****`. Commit `fix(taxes): seed VAT rate names without the percentage`, con sus pruebas.

## 7. Atajos prohibidos

- Quitar el porcentaje con un `Replace`/regex sobre el nombre al sembrar o en `TaxRate.Create`, en vez de corregir la tabla.
- Una migración o un script que haga `UPDATE` de las tasas ya guardadas de los tenants.
- Ajustar las pruebas a los nombres nuevos sin ver antes el RED contra los literales viejos, o borrar la aserción de
  idempotencia/envío en lugar de actualizarla.
- Cambiar `rate.Name == …` por `.First(...)` sin país en la prueba mixta CO+ES: con dos «IVA general» el `Single` debe
  discriminar por país, no por suerte del orden.
- Renombrar «IVA 19%» de `catalog-products.json` «de paso».

## 8. Lo que queda al criterio del implementador

- Redacción exacta de la nota en `TaxDefaultRate` y del comentario ajustado de la prueba mixta.
- Cómo expresar la propiedad de CA3 (un `Assert.All` con dos `DoesNotContain`, o similar), siempre que falle con los nombres
  viejos.
- Si agrupa el cambio en uno o dos commits.
