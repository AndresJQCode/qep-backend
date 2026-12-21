# El PDF de una cotización de proyecto no imprime las líneas cuando la vista oculta el precio de las fases (2026-12-18)

Tarjeta 554, «[backend] PDF de cotización de proyecto: ocultar las líneas cuando no se muestran los precios por fase». Viene
de https://trello.com/c/UcgviCx7 (pendiente 3). Antecedente:
[`2026-12-15-proyectos-cotizacion-precio-design.md`](2026-12-15-proyectos-cotizacion-precio-design.md) (CA-6, D-10).

## 1. Qué y por qué

### Pedido (copia literal de la descripción de la tarjeta)

> **Qué y por qué.** Cuando una cotización de proyecto tiene `ShowPhasePrices=false`, el PDF esconde el precio de cada fase
> en el alcance, pero sigue imprimiendo la tabla estándar de líneas (una por variante, `data.items`). Si cada fase usa una
> variante distinta, de esa tabla se deduce el precio de cada fase, que es justo lo que la vista quiere ocultar. Decisión del
> owner (2026-12-18, literal): «Ocultar las líneas». Viene de https://trello.com/c/UcgviCx7 (pendiente 3). Necesidad:
> https://trello.com/c/UvP1xZpE.
>
> **Estado: por construir.** Spec: por escribir.
>
> **Lo verificado en el código:**
> - `src/Modules/Quotations/Modules.Quotations.Infrastructure/Pdf/quotation.typ:416`: la tabla de ítems recorre `data.items`
>   sin mirar si la cotización tiene plan ni `showPhasePrices`.
> - `quotation.typ:470` ya oculta el precio de la fase con `alcance.showPhasePrices`; el plan del proyecto va en
>   `data.projectPlan` (`quotation.typ:485`).
> - `QuotationPdfDocument.cs:126-129` (`ShowPhasePrices`, «Sólo con precio por fase: con precio global, el único precio es
>   el de la línea») y `ProjectClientViewSettings` en `Modules.Quotations.Domain/ProjectPricing.cs:64` (por defecto
>   `ShowPhasePrices: true`).
> - Las líneas salen de `Quotation.RebuildProjectPlanLines`.
>
> **Contrato:** sin cambio de rutas, cuerpos ni errores. Sólo cambia lo que imprime `POST …/projects/quotations/{id}/pdf` (y
> el PDF del enlace del cliente, si usa la misma plantilla).
> - Lo que no cambia: los totales del documento (subtotal, IVA, total) y el plan de pagos siguen impresos; con
>   `ShowPhasePrices=true` o con precio global la tabla sigue igual; las cotizaciones sin plan (noviembre y comunes) no se
>   tocan; las líneas siguen existiendo en la cotización (las usa la conversión, Siigo y los informes), sólo no se imprimen.
>
> **Requisitos:**
> - Cotización con plan y `ShowPhasePrices=false`: el PDF no imprime la tabla de líneas por variante (ni precios unitarios
>   ni subtotales por línea). Quedan el alcance sin precios por fase, los totales y el plan de pagos.
> - Una fase **opcional** sigue mostrando su precio (hoy `ProjectClientView.cs:43` lo hace:
>   `settings.ShowPhasePrices || entry.Optional`); la tabla no debe reintroducir por otro lado el precio de las fases no
>   opcionales.
> - Los PDF ya guardados: la huella no mira la plantilla, así que se regeneran sólo al cambiar la cotización; decidir en el
>   spec si se fuerza la regeneración de los de proyecto (recomendación: invalidar la huella de los PDF de cotizaciones con
>   plan, porque el dato que filtran es el que el líder pidió ocultar).
> - Prueba: PDF de una cotización con plan, dos fases con variantes distintas y `ShowPhasePrices=false` no contiene los
>   precios de las líneas; con `true` sí.
>
> **Frontend:** no necesita cambios.
>
> **Decisiones pendientes del owner:** ninguna (la regeneración de los PDF ya guardados lleva recomendación arriba).

### Lo que el código dice hoy (verificado el 2026-12-18 sobre `develop` 8bf1d3959)

- La tarjeta cita `QuotationPdfDocument.cs:126-129`, pero ese `ShowPhasePrices` es el de `QuotationPdfScope`, el alcance de
  **noviembre** (`ScopeFor`, `PricingMode == PerPhase`). Una cotización **con plan** viaja en `QuotationPdfProjectPlan`
  (`PlanFor`), que no trae bandera de precios: la fase llega con `Price` nulo cuando la vista lo oculta, porque
  `ProjectClientView.Build` (línea 43) aplica `settings.ShowPhasePrices || entry.Optional`. La regla de esta tarjeta mira la
  vista del plan (`ProjectPricing.ClientView`), no la de noviembre.
- En `ProjectPricingMode.Global` la fase no tiene precio (`ProjectPlanPricer`, `Price = perPhase ? … : null`): el único precio
  que fija el líder es el global, y `ShowPhasePrices` no oculta nada. Por eso «con precio global la tabla sigue igual»
  se traduce en: se ocultan las líneas sólo con `Mode == PerPhase` **y** `ClientView.ShowPhasePrices == false`.
- Todo PDF de cotización (exportar, enviar, marcar enviada y `POST …/projects/quotations/{id}/pdf`) sale por
  `QuotationPdfProvider.EnsureCurrentAsync`. El enlace público del cliente (`PublicProjectApproval`) **no** produce PDF:
  sirve `ProjectClientViewDto` en JSON. No hay un segundo camino que tocar.
- La caché: `QuotationPdf.IsStaleFor(version, logo, numberFormat, contentFingerprint)` compara la huella con `!=`. La huella
  la calcula `QuotationPdfSectionsBuilder.Fingerprint(content, kind, language)` en cada export, **antes** de decidir, y el
  idioma entra en ella sólo cuando no es el por defecto, «así la huella de los PDF ya guardados no cambia y el despliegue no
  regenera ninguno» (spec 2026-11-22, i18n; `QuotationPdfLanguageTests`). Ese es el precedente que usa esta tarjeta.

### Criterios de aceptación

- **CA-1.** Cotización con plan, `Mode == PerPhase` y `ShowPhasePrices == false`: el documento que viaja a `qcode-pdf` lleva
  `data.items` vacío y `data.showItems == false`, y la plantilla no dibuja la tabla de líneas. Ningún `unitPrice`,
  `discountedUnitPrice` ni `lineTotal` viaja en `data`. Siguen el alcance (sin precio en las fases no opcionales), los
  totales (`subtotal`, `taxAmount`, `total`) y el plan de pagos.
- **CA-2.** La fase opcional conserva su precio en `data.projectPlan.phases[i].price`; nada más en `data` reintroduce el
  precio de una fase no opcional.
- **CA-3.** Con `ShowPhasePrices == true`, con `Mode == Global`, en una cotización sin plan (común o de noviembre) y en el
  PDF de un pedido, `data.items` y la tabla salen como hoy y `data.showItems == true`.
- **CA-4.** Un PDF guardado antes del despliegue de una cotización de CA-1 se regenera en el siguiente export aunque la
  `Version` no haya cambiado; el de cualquier otra cotización (CA-3) no se regenera por este cambio.
- **CA-5.** Las líneas de la cotización no cambian: `Quotation.Items` sigue igual (conversión, Siigo, informes); sólo no se
  imprimen.

Prototipo: ninguno

Necesidad: https://trello.com/c/UvP1xZpE

Evidencia: ninguna — no se crea ni cambia un endpoint ni su contrato (`POST …/projects/quotations/{id}/pdf` sigue
respondiendo `{ url, generatedAt }`), y un PDF no es una pantalla de la UI: lo que cambia es el `data` que va al servicio
de render, que lo afirman las pruebas de integración leyendo el request capturado.

Risk: bajo. Toca la plantilla que imprimen todas las cotizaciones y pedidos (una condición alrededor de la tabla, con
`showItems` en `true` por defecto) y la huella de la caché (un sufijo condicional, como el del idioma). El riesgo real es
regenerar de más: lo frena la prueba de que la huella sin la marca es idéntica a la de hoy. El plan de pagos con hito «Al
entregar <fase>» sigue mostrando montos que pueden acercarse al precio de esa fase: el owner pidió que el plan de pagos se
imprima, así que no se toca.

## 2. Diseño

| Pieza | Capa / módulo | Patrón | Qué hace |
|---|---|---|---|
| `ProjectPricing.HidesPhasePrices` | `Modules.Quotations.Domain` (`ProjectPricing.cs`) | Propiedad calculada `[JsonIgnore]` sobre un record que vive en `jsonb` (como `ProjectPlanScope.ItemCount`) | `Mode == ProjectPricingMode.PerPhase && !ClientView.ShowPhasePrices`. Única copia de la regla. |
| `QuotationPdfDocument.ShowItems` | `Modules.Quotations.Application` (`QuotationPdfDocument.cs`) | Parámetro opcional al final del record, `true` por defecto (como `Kind`, `Scope`, `ProjectPlan`) | Dice a la plantilla si dibuja la tabla. Con `false`, `Items` va vacío: precedente `IsStorePickup` + `Shipping` vacía. |
| `QuotationPdfDocumentMapper.From(…, bool hideItems = false)` | Application | El mapeo es «lo único que decide la forma de las líneas» | Con `hideItems`, `Items = []` y `ShowItems = false`. `FromOrder` no cambia. |
| `QuotationPdfSectionsBuilder.Fingerprint(…, bool itemsHidden = false)` | Application (`QuotationPdfSections.cs`) | Sufijo condicional en la huella, como `language` | Con `itemsHidden`, agrega `"\nitems|hidden"` antes del hash; sin él, la huella es la de hoy byte a byte. |
| `QuotationPdfProvider.EnsureCurrentAsync` | Application | El proveedor ya calcula la huella antes de decidir y arma el documento | Calcula una vez `hidesItems = quotation.HasProjectPlan && quotation.ProjectPricing is { HidesPhasePrices: true }`, lo pasa a la huella y al mapeo. |
| `quotation.typ` | `Modules.Quotations.Infrastructure/Pdf` | Bloque condicional por un booleano del documento (como `#if data.isStorePickup`) | `#if data.showItems [ #table(…) #v(14pt) ]`. |
| Regla `.claude/rules/quotations-pos-catalog.md` | Docs del repo | Lección en la regla del módulo | Anota que la huella también lleva la marca de líneas ocultas y que es el camino para regenerar un subconjunto sin migración. |

**Regeneración de los PDF ya guardados (decisión del spec, sin migración).** Se sigue la recomendación de la tarjeta, pero
sin tocar filas: la huella **calculada** de una cotización de CA-1 incorpora la marca, así que deja de coincidir con la
`content_fingerprint` guardada y `IsStaleFor` la da vencida en el siguiente export; al regenerar, `Regenerate` guarda la
huella nueva y el export siguiente ya no regenera. Ningún `Up` escribe nada (regla dura de `CLAUDE.md`), y como la marca
sólo se agrega en CA-1, ningún otro PDF del despliegue se regenera (mismo criterio que el idioma, owner 2026-11-16: «el
despliegue no regenera ningún PDF», que aquí se rompe sólo para el subconjunto que filtra el dato). Cambiar
`ShowPhasePrices` ya regeneraba por sí solo: `SetProjectClientView` llama `Touch` y sube la `Version`.

**Alternativas descartadas**

- *Ocultar la tabla sólo en la plantilla* (`#if plan == none or …`) dejando `data.items` lleno: el precio por variante seguiría
  viajando a `qcode-pdf` y quedaría en su request; además la plantilla tendría que reconstruir la regla (modo y vista), que
  no conoce. Atajo prohibido (§7).
- *Que la plantilla omita la tabla cuando `data.items` está vacío*, sin bandera: cambia el PDF de una cotización común sin
  líneas (hoy imprime el encabezado de la tabla), y la tarjeta dice que las cotizaciones sin plan no se tocan.
- *`Items` nulo en vez de bandera*: obliga a tocar todos los lectores de `Items` (el pedido, `hay-descuento` de la plantilla,
  las pruebas) por una sola cotización; la bandera con lista vacía tiene precedente (`IsStorePickup`).
- *Regenerar con una migración que ponga `content_fingerprint = NULL` o pise la huella de las cotizaciones con plan*: es un
  `UPDATE` que pisa un valor guardado en un `Up`, prohibido sin el owner (regla dura).
- *Versión de plantilla en la clave de caché* (columna y migración, la deuda que anota la regla del módulo): regenera
  **todos** los PDF guardados en el despliegue, contra la decisión del owner del 2026-11-16, y es un cambio mayor que esta
  tarjeta no pide.
- *Calcular la regla en el mapeo desde `ProjectClientViewDto`* (`PricingMode` y `Settings.ShowPhasePrices`): sería una
  segunda copia de la regla, porque la huella se calcula antes de armar la vista (que exige la composición, lo caro que la
  caché evita). Una sola copia en el dominio, leída una vez por el proveedor.
- *Agregar `hidesItems` a `ProjectClientViewDto`*: es la respuesta de `GET/PUT …/client-view`, cambiaría un contrato HTTP sin
  necesidad.

## 3. Código a imitar

- `ProjectPricing.HidesPhasePrices` → `ProjectPlanScope.ItemCount` en
  `src/Modules/Quotations/Modules.Quotations.Domain/ProjectPlan.cs` (propiedad calculada con `[JsonIgnore]` en un record
  serializado a `jsonb` por `QuotationsDbContext.Jsonb`).
- `QuotationPdfDocument.ShowItems` y `Items` vacío → `IsStorePickup` con `Shipping` vacía en
  `src/Modules/Quotations/Modules.Quotations.Application/QuotationPdfDocument.cs` y su `ShippingFor` en
  `QuotationPdfDocumentMapper.cs`.
- Sufijo condicional de la huella → el bloque de `language` en `QuotationPdfSectionsBuilder.Fingerprint`
  (`src/Modules/Quotations/Modules.Quotations.Application/QuotationPdfSections.cs`) y sus pruebas
  `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationPdfLanguageTests.cs`.
- Bloque condicional de la plantilla → `#if data.isStorePickup or …` de `quotation.typ` (sección de partes) y
  `#if plan != none and plan.milestones.len() > 0 [ … ]`.
- Prueba de regeneración en el proveedor → `ChangingTheTenantLanguageRegeneratesAndRenamesTheDownload` y
  `ChangingThePdfContentRegeneratesTheCachedPdf` en `tests/Modules/Quotations/Modules.Quotations.UnitTests/ExportQuotationPdfHandlerTests.cs`.
- Prueba de integración que lee el request a `qcode-pdf` → `APlanPrintsPhasesMilestonesSupportAndAssumptions` en
  `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectClientViewApiTests.cs`
  (`QuotationPdfExportApiTests.WithRealQCodePdf`, `QCodePdfStubHandler`, `handler.Last.Json()`).
- Prueba de plantilla → `TheTemplatePrintsTheProjectPlanAndItsPaymentPlan` en
  `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationTemplateTests.cs`.

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD obligatorio con RED y GREEN literales; «el `Up` de una migración nunca borra datos» (por eso
  la regeneración va por la huella calculada y no por un `UPDATE`); no inventar campos; commits con `Session:` y
  `Co-Authored-By:`.
- `CLAUDE.md` § Convenciones del backend: BFF — el motivo de `ShowItems` se escribe en el `<summary>` del record (la pantalla
  que lo obliga no se ve desde el backend).
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición (UTF-8 sin BOM, sin mojibake en las tildes
  de los comentarios); rutas absolutas del worktree.
- `.claude/rules/quotations-pos-catalog.md`:
  - «`quotation.typ` nunca hace `eval` de datos del tenant» — la condición nueva lee un booleano, no texto;
    `TheTemplateNeverEvaluatesData` tiene que seguir verde.
  - «un dato nuevo que el PDF imprima desde la configuración … entra en el fingerprint de
    `QuotationPdfSectionsBuilder.Fingerprint`, o el PDF cacheado … no se regenera» — base de CA-4.
  - «Cambiar `quotation.typ` no regenera ningún PDF ya emitido … la plantilla no está en la clave de caché» — por eso la marca
    en la huella; esta regla se amplía en el paso 6.
  - «`qcode-pdf` es genérico … Renderiza a PNG y **míralo**» — `QuotationTemplateTests` con `TYPST_BIN`.
  - «Un handler nuevo de `/quotations/{id}` llama `ProjectPlanGuard.EnsureNone`…» — no aplica: no hay handler nuevo.

## 5. Archivos

Producción:

- `src/Modules/Quotations/Modules.Quotations.Domain/ProjectPricing.cs` — `ProjectPricing.HidesPhasePrices` (`[JsonIgnore]`),
  la única copia de la regla.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationPdfDocument.cs` — parámetro `bool ShowItems = true` al final
  de `QuotationPdfDocument`, con `<summary>` del motivo.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationPdfDocumentMapper.cs` — `From(…, bool hideItems = false)`:
  `Items` vacío y `ShowItems = false` cuando se ocultan.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationPdfSections.cs` — `Fingerprint(…, bool itemsHidden = false)`
  con el sufijo condicional y su `<summary>` actualizado.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationPdfProvider.cs` — calcula `hidesItems` una vez, lo pasa a la
  huella y al mapeo; corrige el comentario «La huella no cambia» (líneas 76-78).
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Pdf/quotation.typ` — `#if data.showItems [ … ]` alrededor de la
  tabla de ítems y su `#v(14pt)`, con comentario del motivo.
- `.claude/rules/quotations-pos-catalog.md` — amplía el punto «Cambiar `quotation.typ` no regenera…» con la marca de líneas
  ocultas.

Pruebas:

- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectPricingHidesPhasePricesTests.cs` (nuevo) — la regla del
  dominio en sus tres casos.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationPdfLanguageTests.cs` o un archivo nuevo
  `QuotationPdfHiddenItemsFingerprintTests.cs` (criterio del implementador) — la huella sin la marca es la de hoy y con la
  marca cambia.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationPdfDocumentMapperTests.cs` — el mapeo vacía las líneas y
  apaga `ShowItems` sólo con `hideItems`.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ExportQuotationPdfHandlerTests.cs` (o una clase hermana
  `ProjectQuotationPdfProviderTests.cs` si el `NewHandler` de la clase no se deja extender) — el proveedor decide, y regenera
  el PDF guardado sólo en CA-1.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationTemplateTests.cs` — la plantilla compila y no dibuja la
  tabla con `showItems: false`; la dibuja como hoy con `true`.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectClientViewApiTests.cs` — por HTTP contra Postgres real:
  con `showPhasePrices: false` no viaja ninguna línea; con `true`, viajan las dos líneas del prototipo con sus importes.

## 6. Pasos

Cada paso: primero la prueba (RED, con la salida literal), después el cambio (GREEN). El implementador corre sólo las
pruebas de su módulo, filtradas por nombre; nunca el gate.

**Paso 1 — la regla en el dominio.**
- Prueba (`Modules.Quotations.UnitTests`, clase nueva `ProjectPricingHidesPhasePricesTests`):
  - `PerPhaseWithPhasePricesHiddenHidesThem`: `ProjectPricing.Initial with { Mode = PerPhase, ClientView = new(ShowPhasePrices: false, ShowHours: false) }`
    → `HidesPhasePrices` es `true`.
  - `PerPhaseShowingPhasePricesHidesNothing`: mismo con `ShowPhasePrices: true` → `false`.
  - `AGlobalPriceHidesNothingEvenWithPhasePricesOff`: `Mode = Global`, `ShowPhasePrices: false` → `false`.
  - `HidesPhasePricesIsNotStored`: `JsonSerializer.Serialize(pricing)` con las mismas opciones que usa la persistencia no
    contiene `hidesPhasePrices` (si las opciones `ProjectJson` no son accesibles desde la prueba, basta con las web por
    defecto de `System.Text.Json`, que serializan las propiedades públicas de lectura: el `[JsonIgnore]` es lo que se prueba).
- Cambio: en `ProjectPricing`, `[JsonIgnore] public bool HidesPhasePrices => Mode == ProjectPricingMode.PerPhase && !ClientView.ShowPhasePrices;`
  con `<summary>` que nombre la tarjeta y el motivo («en Global la fase no tiene precio que ocultar»). No toca `Equals` ni
  `GetHashCode`.

**Paso 2 — la huella con la marca (CA-4, sin regenerar de más).**
- Prueba (`Modules.Quotations.UnitTests`, en `QuotationPdfLanguageTests` o la clase nueva):
  - `WithoutHiddenItemsTheFingerprintIsAsItWas`: `Fingerprint(content, Quotation, null, itemsHidden: false)` es igual a
    `Fingerprint(content, Quotation)`, y `Fingerprint(PdfContent.Empty, Quotation, null, itemsHidden: false)` es el literal
    `"e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"` (el SHA-256 de la cadena vacía, valor independiente).
  - `HiddenItemsChangeTheFingerprintSoTheStoredPdfIsRegenerated`: con `itemsHidden: true` la huella es distinta de la de
    `false`, para `PdfContent.Empty` y para un contenido con sección, y sigue siendo `^[0-9a-f]{64}$`; con `"es-ES"` y
    `itemsHidden: true` es distinta de `"es-ES"` sola.
- Cambio: `public static string Fingerprint(PdfContent content, QuotationPdfKind kind, string? language = null, bool itemsHidden = false)`;
  después del bloque del idioma, `if (itemsHidden) { text += "\nitems|hidden"; }`. Actualiza el `<summary>`: entra sólo
  cuando se ocultan, para que la huella de los PDF ya guardados no cambie.

**Paso 3 — el documento y el mapeo (CA-1, CA-3, CA-5).**
- Prueba (`QuotationPdfDocumentMapperTests`):
  - `APlanThatHidesPhasePricesCarriesNoLines`: con `prices.PricedQuotation(new ProjectClientViewSettings(ShowPhasePrices: false, ShowHours: false))`,
    `ProjectPricingFixtures.ClientViewOf(quotation)` y `Response()` (que trae líneas), `From(Response(), Calendar, logo: null, projectView: view, hideItems: true)`
    → `document.Items` vacío, `document.ShowItems` es `false`, `document.ProjectPlan!.Phases.Select(p => p.Price)` es
    `[null, null, null, null, 9_500_000m]` (la opcional conserva su precio, CA-2) y `Subtotal`, `TaxAmount` y `Total` son los
    de `Response()` (CA-1: los totales siguen).
  - `WithoutHidingTheDocumentKeepsItsLines`: el mismo `From` sin `hideItems` → `Items` tiene las líneas de `Response()` con sus
    importes (literales del `Response()` de la clase) y `ShowItems` es `true`. Y `Map(Response())` (sin plan) → `ShowItems`
    `true` y las mismas líneas (CA-3).
  - En `OrderPdfDocumentMapperTests`, una aserción en una prueba existente o `AnOrderAlwaysShowsItsLines`: `FromOrder(…)` →
    `ShowItems` `true` (CA-3).
- Cambio: `QuotationPdfDocument` suma `bool ShowItems = true` al final, con `<summary>`: «false sólo en una cotización con
  plan cuya vista oculta el precio de las fases (tarjeta 554): con una variante por fase, la tabla de líneas deja deducir ese
  precio. Con false, `Items` va vacío, como `Shipping` con `IsStorePickup`: los precios de línea no viajan a `qcode-pdf`».
  `QuotationPdfDocumentMapper.From` suma `bool hideItems = false` y pasa `hideItems ? [] : LinesFor(quotation.Items)` y
  `ShowItems: !hideItems`. `FromOrder` no cambia.

**Paso 4 — el proveedor decide y vence el PDF guardado (CA-1, CA-3, CA-4).**
- Prueba (`ExportQuotationPdfHandlerTests` o clase hermana con un `NewProvider` propio; el proveedor real
  `QuotationPdfProvider` con los dobles que ya usa la clase: `StubQuotationRepository`, `StubQuotationResponseComposer`,
  `CountingPdfRenderer`, `RecordingPdfStorage`, `StubPdfContentStore`, `StubTenantDirectory`):
  - `APlanHidingPhasePricesRendersWithoutLines`: cotización de `ProjectPricingFixtures.PricedQuotation(new(ShowPhasePrices: false, ShowHours: false))`
    → `EnsureCurrentAsync` deja `renderer.Last!.ShowItems` en `false` y `renderer.Last.Items` vacío, y `quotation.Items`
    conserva las líneas que tenía antes del export (mismas variantes y precios; el fixture pasa por
    `RebuildProjectPlanLines`, así que hay más de una) — CA-5. (El `StubQuotationResponseComposer` devuelve las líneas
    vacías: aquí se afirma la bandera; que no viajen precios con líneas reales lo afirma el paso 6.)
  - `APlanShowingPhasePricesRendersItsLines`: con `ShowPhasePrices: true` → `renderer.Last!.ShowItems` es `true`.
  - `AStoredPdfOfAPlanHidingPhasePricesIsRegenerated`: el repositorio arranca con
    `QuotationPdf.Generate(quotation.Id, quotation.TenantId, "clave-vieja", quotation.Version, null, "1.234,56", QuotationPdfSectionsBuilder.Fingerprint(PdfContent.Empty, QuotationPdfKind.Quotation), Now)`
    (la fila que dejó la versión de hoy: misma `Version`, huella sin marca; el formato es el que resuelve el doble del
    directorio, el implementador lo confirma) → `EnsureCurrentAsync` renderiza (`renderer.Calls == 1`), y un segundo
    `EnsureCurrentAsync` no vuelve a renderizar (`Calls` sigue en 1).
  - `AStoredPdfOfAPlanShowingPhasePricesIsReused`: la misma fila con `ShowPhasePrices: true` → `renderer.Calls == 0`.
  - `AStoredPdfOfAPlainQuotationIsReused` ya lo cubre `ExportingTwiceWithoutChangesDoesNotRegenerate`; no se duplica.
- Cambio: en `EnsureCurrentAsync`, antes de la huella:
  `var hidesItems = quotation.HasProjectPlan && quotation.ProjectPricing is { HidesPhasePrices: true };`
  la huella pasa a `QuotationPdfSectionsBuilder.Fingerprint(pdfContent, QuotationPdfKind.Quotation, language, hidesItems)` y
  el mapeo a `QuotationPdfDocumentMapper.From(response, calendar, pdfLogo, numberFormat, language, projectView, hidesItems)`.
  Reescribe el comentario de las líneas 76-78: el plan lo cubre la `Version`, y la marca de líneas ocultas entra a la huella
  para vencer los PDF guardados antes de la tarjeta 554.

**Paso 5 — la plantilla (CA-1, CA-3).**
- Prueba (`QuotationTemplateTests`; corre con `typst` en `PATH` o `TYPST_BIN`, sin él se salta en local y falla en CI, como
  sus vecinas):
  - `TheTemplateCompilesWithoutLines`: `AssertCompilesAsync(Complete() with { ProjectPlan = SamplePlan(showHours: false), Items = [], ShowItems = false })`.
  - `TheTemplateLeavesOutTheLinesWhenTheyAreHidden`: `RenderedTextAsync` del documento anterior **no** contiene el nombre del
    producto de la línea de `Complete()` ni los títulos `"Valor unitario"` / `"Valor público"`, y **sí** contiene
    `"Plan de pagos"`, `"Total inversión"` y el total de `Complete()`; el mismo documento con `Items` de `Complete()` y
    `ShowItems = true` sí contiene el nombre del producto (la tabla de hoy).
  - `EveryFieldTheTemplateReadsExistsInThePayload` y `TheTemplateNeverEvaluatesData` siguen verdes sin tocarlas (el campo
    `showItems` viaja en el JSON porque es parte del record).
- Cambio: en `quotation.typ`, envuelve el `#table(…)` de ítems y el `#v(14pt)` que lo sigue en `#if data.showItems [ … ]`
  (o la forma equivalente en código Typst), con un comentario: sin la tabla, en una cotización con plan cuya vista oculta el
  precio de las fases, porque una línea por variante lo deja deducir (tarjeta 554). `hay-descuento`, `columnas` y `titulos`
  se quedan donde están. Renderiza a PNG un documento con y sin tabla y míralo (regla del módulo).

**Paso 6 — por HTTP contra Postgres real (CA-1, CA-2, CA-3, CA-5).**
- Prueba (`Modules.Quotations.IntegrationTests`, `ProjectClientViewApiTests`, mismo andamiaje que
  `APlanPrintsPhasesMilestonesSupportAndAssumptions`: `WithRealQCodePdf`, `QCodePdfStubHandler`, prototipo con
  `FortyThirtyThirty()`, que reparte en dos variantes —Desarrollo e Implantación— entre fases):
  - `APlanThatHidesPhasePricesSendsNoLinesToThePdf`: precio → `PUT …/client-view` `{ showPhasePrices: false, showHours: false }`
    con `If-Match` → `POST …/ready` → `POST …/pdf`. En `handler.Last.Json().GetProperty("data")`: `items` es un arreglo vacío,
    `showItems` es `false`; un recorrido recursivo del JSON no encuentra ninguna propiedad `unitPrice`,
    `discountedUnitPrice` ni `lineTotal`; `projectPlan.phases[*].price` es nulo en las cuatro no opcionales y `9500000` en
    «App móvil»; `total` y `projectPlan.milestones` siguen presentes. (El detalle de Proyectos, `ProjectQuotationDto`, no
    expone las líneas del documento: CA-5 lo amarra la prueba del proveedor del paso 4.)
  - `APlanThatShowsPhasePricesSendsItsLinesToThePdf`: el mismo camino con `{ showPhasePrices: true, … }` (o sin `PUT`, que deja
    el por defecto `true`) → `showItems` es `true` y `items` trae dos líneas cuyos `lineTotal` son los importes calculados a
    mano desde el prototipo (Implantación: 4.000.000 + 3.000.000 de base con su tasa; Desarrollo: el resto con la suya). El
    implementador escribe los literales en el RED a partir del reparto del prototipo; si el prototipo no reparte
    como dice este paso, lo corrige en el spec y lo nombra en su reporte.
  - Las dos pruebas filtradas por nombre; contenedor de Postgres propio de la clase (regla de Verificación).
- Cambio: ninguno nuevo; es la prueba de punta a punta de los pasos 3 a 5. Si sale roja, el defecto está en uno de ellos.

**Paso 7 — la lección en la regla del módulo.**
- Sin prueba (documentación). En `.claude/rules/quotations-pos-catalog.md`, al final del punto «Cambiar `quotation.typ` no
  regenera ningún PDF ya emitido», una frase: la huella también lleva la marca de líneas ocultas de una cotización con plan
  que oculta el precio de las fases (tarjeta 554), y un sufijo condicional en `QuotationPdfSectionsBuilder.Fingerprint`
  es el camino para regenerar un subconjunto de PDF sin migración; la prueba que lo amarra es
  `WithoutHiddenItemsTheFingerprintIsAsItWas`.

Cubrimiento: CA-1 (pasos 3, 4, 5, 6), CA-2 (3, 6), CA-3 (3, 4, 5, 6), CA-4 (2, 4), CA-5 (4).

## 7. Atajos prohibidos

- Ocultar la tabla sólo en la plantilla dejando `data.items` con los precios en el JSON que viaja al renderizador.
- Decidir en la plantilla con la lógica del modo y la vista (Typst no conoce `ProjectPricingMode`), o copiar la regla en el
  mapeo, el proveedor y la plantilla en vez de leer `ProjectPricing.HidesPhasePrices`.
- Forzar la regeneración con una migración que ponga en `NULL` o pise `quotation_pdfs.content_fingerprint` (un `UPDATE` en un
  `Up`), o borrando filas de `quotation_pdfs`.
- Meter la marca en la huella siempre (por ejemplo `"\nitems|shown"` para el resto): regeneraría todos los PDF guardados en el
  despliegue.
- Vaciar o no reconstruir `Quotation.Items` (o tocar `RebuildProjectPlanLines` / `ProjectPlanLines`) para que la tabla salga
  vacía: las líneas las usan la conversión, Siigo y los informes.
- Agregar el dato a `ProjectClientViewDto` (contrato de `GET/PUT …/client-view`).
- Una prueba de mapeo que sólo afirme que el documento copia el flag que recibió, sin la prueba del proveedor y la de
  integración que afirman qué decide y qué viaja.

## 8. Lo que queda al criterio del implementador

- Si la prueba de la huella va en `QuotationPdfLanguageTests` (renombrando su `<summary>` para que hable de la huella) o en
  una clase nueva.
- Si las pruebas del proveedor van en `ExportQuotationPdfHandlerTests` (extendiendo `NewHandler` para recibir una cotización)
  o en una clase hermana con su propio armado.
- Si `QuotationPdfDocumentMapper.From` lanza `ArgumentException` cuando `hideItems` llega sin `projectView` (invariante
  defensiva) o lo deja documentado.
- La forma exacta del bloque condicional en Typst (`#if data.showItems [ … ]` o `#if data.showItems { … }`), siempre que no
  evalúe datos del tenant.
- Los nombres exactos de las pruebas, si dicen qué pasa y no cómo.

**Fuera de alcance (no es decisión pendiente):** el PDF de un **pedido** que viene de una cotización con plan sigue
imprimiendo sus líneas (la tarjeta sólo pide la cotización, y `FromOrder` no lleva vista del cliente); los montos del plan de
pagos por hito se imprimen como pidió el owner.
