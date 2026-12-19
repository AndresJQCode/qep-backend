# La regla de si el PDF de una cotización oculta sus líneas, entera en `Quotation` (2026-12-19)

Deuda técnica de la tarjeta 554 ([`2026-12-18-project-pdf-hide-lines-without-phase-prices-design.md`](2026-12-18-project-pdf-hide-lines-without-phase-prices-design.md)).
Verificado sobre `develop` 5fcf0a17b.

## 1. Qué y por qué

Prototipo: ninguno
Necesidad: https://trello.com/c/UvP1xZpE
Evidencia: ninguna

Pedido (copia literal de la tarjeta):

> Deuda. La regla que decide si el PDF de una cotización oculta sus líneas está partida: `ProjectPricing.HidesPhasePrices` (src/Modules/Quotations/Modules.Quotations.Domain/ProjectPricing.cs, su doc dice «única copia de la regla») cubre el modo y la vista, pero la otra mitad (`quotation.HasProjectPlan`) la arma el proveedor navegando los datos de `Quotation`: `var hidesItems = quotation.HasProjectPlan && quotation.ProjectPricing is { HidesPhasePrices: true };` en src/Modules/Quotations/Modules.Quotations.Application/QuotationPdfProvider.cs:54. Llevar la regla entera a una propiedad calculada de `Quotation` (por ejemplo `PdfHidesItems`, sin persistir) que lea el proveedor, y ajustar el doc de `HidesPhasePrices`.
> Criterios de aceptación:
> - `QuotationPdfProvider` ya no combina `HasProjectPlan` con `ProjectPricing`: lee una sola propiedad de `Quotation`, cubierta por una prueba de dominio (con plan y PerPhase + ShowPhasePrices=false → verdadero; sin plan, Global o ShowPhasePrices=true → falso).
> - La propiedad no se guarda (ni columna ni jsonb) y las pruebas de `ProjectQuotationPdfProviderTests`, `QuotationPdfHiddenItemsFingerprintTests` y `ProjectClientViewApiTests` siguen en verde sin cambiar lo que afirman.

Lo verificado: `Quotation.HasProjectPlan` (`Quotation.cs:186`, `ProjectPlan is not null`) es el nombre real y ya se ignora en EF
(`QuotationsDbContext.cs:472`). El único sitio que combina plan con `HidesPhasePrices` es `QuotationPdfProvider.cs:54` (grep de
`HidesPhasePrices|hidesItems` en `src/`). Sin cambio de contrato HTTP, de arquitectura ni de migración.

- **CA-1:** el proveedor lee sólo `quotation.PdfHidesItems`; la prueba de dominio cubre los cinco casos de la tarjeta.
- **CA-2:** `PdfHidesItems` no está en el modelo de EF y las tres clases de prueba citadas siguen en verde sin tocarse.

## 2. Diseño

- **Dominio de Quotations** (`Modules.Quotations.Domain`), en el agregado: `public bool PdfHidesItems => HasProjectPlan &&
  ProjectPricing is { HidesPhasePrices: true };`, junto a `HasProjectPlan`, con `<summary>` que diga que es la regla entera del
  PDF (tarjeta 554) y que no se guarda. Mismo patrón que `IsProjectPdfAvailable` o `HasProjectPlan`: propiedad calculada sin setter.
- `ProjectPricing.HidesPhasePrices` sigue igual (la usa la vista y su prueba propia); su doc deja de decir «única copia de la
  regla» y remite a `Quotation.PdfHidesItems` como la regla del PDF.
- **EF:** `quotation.Ignore(value => value.PdfHidesItems);` al lado del de `HasProjectPlan` (`QuotationsDbContext.cs:472`). EF no
  mapea una propiedad sin setter por convención; el `Ignore` explícito sigue el precedente y la prueba de mapeo lo amarra.
- **Aplicación:** `QuotationPdfProvider` reemplaza la línea 54 por `var hidesItems = quotation.PdfHidesItems;` y ajusta el
  comentario; el doc de `QuotationPdfDocumentMapper.From` (línea 32) cita `Quotation.PdfHidesItems`.
- Descartado: **dejar el `&&` y sólo corregir el comentario** (camino corto: la regla sigue partida en Application);
  **método de extensión o helper en Application** (lógica de dominio fuera del agregado); **mover `HasProjectPlan` dentro de
  `ProjectPricing`** (el precio no sabe del plan; es un valor congelado en `jsonb`).

## 3. Código a imitar

- `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs:186` (`HasProjectPlan`) y `:1120` (`IsProjectPdfAvailable`):
  propiedad calculada del agregado.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsDbContext.cs:472`: el `Ignore`.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationsDbContextMappingTests.cs`,
  `TheDiscountedUnitPriceIsDerivedAndNeverPersisted`: afirmar `FindProperty(...)` nulo sobre el modelo de diseño.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectPricingHidesPhasePricesTests.cs`: forma de las pruebas de la regla.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectPricingFixtures.cs` (`PricedQuotation(view)`) para armar la
  cotización con plan; `ProjectPlanQuotationTests.SeedPlan` como precedente de sembrar por reflexión un estado que el dominio no
  alcanza por sus métodos.

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; «La autoridad es el código»; commits con `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición (sin mojibake ni BOM nuevo); `dotnet build`
  sin pipe.
- `.claude/rules/quotations-pos-catalog.md` (excepción tarjeta 554 de «Cambiar `quotation.typ` no regenera ningún PDF»): la huella
  lleva la marca de líneas ocultas; esa línea cita `ProjectPricing.HidesPhasePrices` y pasa a citar `Quotation.PdfHidesItems`.
  La huella no cambia: el valor que entra a `Fingerprint` es el mismo.
- `/Users/andresjaramillo/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.37.0/docs/atajos.md`: lógica en la capa correcta;
  pruebas no tautológicas (los esperados son literales `true`/`false` de la tarjeta).

## 5. Archivos

- `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs`: propiedad calculada `PdfHidesItems` con su `<summary>`.
- `src/Modules/Quotations/Modules.Quotations.Domain/ProjectPricing.cs`: doc de `HidesPhasePrices` (sin «única copia», remite a `PdfHidesItems`).
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsDbContext.cs`: `Ignore` de `PdfHidesItems`.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationPdfProvider.cs`: lee `quotation.PdfHidesItems`; comentario ajustado.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationPdfDocumentMapper.cs`: doc de `hideItems` cita `Quotation.PdfHidesItems`.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationPdfHidesItemsTests.cs` (nuevo): la regla sobre `Quotation`.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationsDbContextMappingTests.cs`: prueba de que no se persiste.
- `.claude/rules/quotations-pos-catalog.md`: la línea de la excepción 554 cita `Quotation.PdfHidesItems`.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Pdf/quotation.typ`: el comentario de `data.showItems` (líneas 403-405) cita `Quotation.PdfHidesItems`; sólo comentario (la revisión lo halló; el spec no lo vio).
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectPricingFixtures.cs`: `GlobalEdit()`, `UnpricedQuotation()` y el parámetro `edit` de `PricedQuotation`, para sembrar los estados por la API pública del dominio.

## 6. Pasos

1. **Regla en el dominio (CA-1).** Primero `QuotationPdfHidesItemsTests` (no compila: RED por `CS1061`, se guarda el literal):
   - `APlanPricedPerPhaseHidingPhasePricesHidesItems`: `PricedQuotation(new(ShowPhasePrices: false, ShowHours: false))` → `True`.
   - `APlanShowingPhasePricesShowsItems`: lo mismo con `ShowPhasePrices: true` → `False`.
   - `AGlobalPlanShowsItemsEvenWithPhasePricesOff`: plan con `ProjectPricing.Initial with { Mode = Global, ClientView = (false, false) }`
     sembrado → `False`.
   - `AQuotationWithoutAPlanShowsItems`: el mismo precio que oculta, sin plan (`ProjectPlan` nulo) → `False`; y una con plan sin
     precio guardado (`ProjectPricing` nulo) → `False`.
   GREEN: la propiedad `PdfHidesItems` en `Quotation.cs`.
   `dotnet test tests/Modules/Quotations/Modules.Quotations.UnitTests/Modules.Quotations.UnitTests.csproj --filter "FullyQualifiedName~QuotationPdfHidesItemsTests"`
2. **No se persiste (CA-2).** Primero `PdfHidesItemsIsDerivedAndNeverPersisted` en `QuotationsDbContextMappingTests`: sobre el
   modelo de diseño, `FindEntityType(typeof(Quotation))!.FindProperty(nameof(Quotation.PdfHidesItems))` es nulo. Si pasa en verde
   de entrada (EF ya no la mapea sin setter), se deja constancia y se demuestra que muerde quitando el `Ignore` y añadiendo un
   `private set` temporal (RED literal), luego se revierte. Cambio: `quotation.Ignore(value => value.PdfHidesItems);`.
   `dotnet test tests/Modules/Quotations/Modules.Quotations.UnitTests/Modules.Quotations.UnitTests.csproj --filter "FullyQualifiedName~QuotationsDbContextMappingTests"`
3. **El proveedor lee una sola propiedad (CA-1, CA-2).** Refactor sin prueba nueva: la red son las pruebas existentes, que no se
   editan. Cambio en `QuotationPdfProvider.cs:54` y docs de `ProjectPricing.HidesPhasePrices`, `QuotationPdfDocumentMapper.From`
   y la regla en `.claude/rules/quotations-pos-catalog.md`. Verde de:
   `dotnet test tests/Modules/Quotations/Modules.Quotations.UnitTests/Modules.Quotations.UnitTests.csproj --filter "FullyQualifiedName~ProjectQuotationPdfProviderTests|FullyQualifiedName~QuotationPdfHiddenItemsFingerprintTests|FullyQualifiedName~ProjectPricingHidesPhasePricesTests"`
   `dotnet test tests/Modules/Quotations/Modules.Quotations.IntegrationTests/Modules.Quotations.IntegrationTests.csproj --filter "FullyQualifiedName~ProjectClientViewApiTests"`
   y `grep -n "HasProjectPlan && " src/Modules/Quotations/Modules.Quotations.Application/QuotationPdfProvider.cs` sin resultados.

## 7. Atajos prohibidos

- Dejar el `&&` en el proveedor y sólo mover o corregir el comentario.
- Persistir la propiedad (setter, columna, migración) o meterla en el `jsonb` de `ProjectPricing`.
- Duplicar la regla: copiar `Mode == PerPhase && !ShowPhasePrices` en `Quotation` en vez de leer `ProjectPricing.HidesPhasePrices`.
- Editar lo que afirman `ProjectQuotationPdfProviderTests`, `QuotationPdfHiddenItemsFingerprintTests` o `ProjectClientViewApiTests`.
- Probar el caso «sin plan» sólo con `ProjectPricing` nulo: no falla si la propiedad olvida `HasProjectPlan`.
- Cambiar la firma de `QuotationPdfSectionsBuilder.Fingerprint` o del mapper (fuera de alcance; la huella debe quedar igual).

## 8. Lo que queda al criterio del implementador

- Cómo siembra los estados que el dominio no alcanza (precio global sobre el alcance del fixture, precio sin plan): reflexión al
  estilo de `SeedPlan` o un armado por métodos del agregado si encuentra uno que no cambie lo que la prueba afirma.
- Si las pruebas de dominio van en la clase nueva o en `ProjectPlanQuotationTests`, y sus nombres exactos, si dicen qué pasa.
- La redacción de los `<summary>` y comentarios, en español colombiano tuteando.
