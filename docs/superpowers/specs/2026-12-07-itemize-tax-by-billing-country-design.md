# Discriminar el IVA en la moneda del país de la empresa facturadora

- **Tarjeta:** [backend] «Discriminar el IVA en la moneda del país de la empresa facturadora»,
  <https://trello.com/c/8Ufz08p0>. Rebanada 7 de 7.
- **Rama:** `feature/itemize-tax-by-billing-country`, desde `develop` `58db3124f` (ya trae España en `TaxCountries`,
  merge `58db3124f`, y el mínimo de compra compartido, `5d56d5ab7`).
- **Habilita:** <https://trello.com/c/qrWZyVkE> (la regla espejo del frontend).
- **Contrato HTTP:** sin cambios de rutas ni de campos. Cambia sólo el valor de `taxPercentage`, `taxAmount`, `subtotal`,
  `freightTaxPercentage`, `freightSubtotal`, `freightTaxAmount` y los totales para los documentos descritos abajo. No hay
  migración.

## 1. Qué y por qué

### Pedido (copia literal)

> Qué y por qué: `QuotationItem.ItemizesTaxIn(currency) => currency == "COP"` (Modules.Quotations.Domain/QuotationItem.cs:382) hace que una cotización en EUR de una empresa española salga sin IVA. Decisión del owner («Si»): el IVA se discrimina cuando la moneda del documento es la `TaxCurrency` del país de la empresa facturadora; sin empresa facturadora, la regla de hoy (COP). Necesidad: https://trello.com/c/KQ8sv9Sn. Rebanada 7 de 7.
> Contrato aprobado por el owner (2026-12-07):
> - Regla nueva, en un solo lugar del dominio (junto a `TaxCountries`), usada por todos los que hoy llaman `ItemizesTaxIn`: Quotation.cs:1005,1029, Order.cs:268,283, OrderItem.cs:283, QuotationItem.cs:316, ShippingDetails.cs:38. Entrada: moneda del documento y país de la empresa facturadora (`QuotationBillingAccount.Country`).
> - Sin cambios de rutas ni de campos: las respuestas siguen trayendo taxAmount/subtotal por línea y envío; cambia sólo el valor para documentos no COP de una empresa cuyo país discrimina en esa moneda.
> - Al cambiar la empresa facturadora de un documento editable se recalcula como hoy se recalcula al cambiar la moneda.
> - Lo que no cambia (owner: «no se puede dañar los IVA y configuraciones existentes»): todo documento en COP de empresa colombiana o sin empresa calcula idéntico; un documento en USD (o cualquier moneda que no sea la del país de su empresa) sigue sin IVA; documentos cerrados no se recalculan; Siigo y exportes.
> Criterios de aceptación:
> - Cotización y pedido en EUR con empresa ES e IVA 21 % separan el IVA en línea, envío y totales.
> - Las pruebas existentes de cálculo (COP, USD, retail, proyecto, mayorista, envío) pasan sin cambios.
> - Cotización en EUR de empresa CO: sin IVA (igual que hoy).
> - Convertir una cotización ES a pedido conserva los montos.
> Fuera de esta rebanada: la regla espejo del frontend.
> Habilita: https://trello.com/c/qrWZyVkE
> Prototipo: no aplica. Atajos aprobados por el owner: ninguno.

Prototipo: no aplica.

Necesidad: https://trello.com/c/KQ8sv9Sn

### Criterios de aceptación (numerados para los pasos)

- **CA1.** Una cotización y un pedido en EUR de una empresa `ES` que cobra IVA, con un producto al 21 %, separan el IVA en
  la línea (`TaxPercentage` 21, `TaxAmount` > 0, `Subtotal` sin IVA), en el envío cobrado (`FreightTaxPercentage` 21,
  `FreightTaxAmount` > 0) y en los totales (`TaxAmount`, `FreightTaxAmount`; `Total` igual a lo cobrado).
- **CA2.** Las pruebas existentes de cálculo (COP, USD, retail, proyecto, mayorista, envío) pasan sin cambiar lo que
  afirman. Sólo se tocan, si hace falta, las llamadas a firmas que ganan el parámetro del país (§5, «Pruebas que cambian
  por la firma»).
- **CA3.** Una cotización (y un pedido) en EUR de una empresa `CO`: sin IVA, igual que hoy.
- **CA4.** Convertir a pedido una cotización EUR de empresa `ES` conserva líneas, envío y totales.
- **CA5** (del contrato). Cambiar la empresa facturadora de un documento editable recalcula líneas y envío cuando la
  regla cambia de veredicto, como hoy lo hace el cambio de IVA de la empresa (R2 del spec 2026-11-17); si eso vuelve a
  gravar un envío cobrado, se pide la tasa del envío del tenant como hoy (`quotation.quotation.freight_tax_rate_missing` /
  `order.order.freight_tax_rate_missing`).

### Verificación de la tarjeta contra el código (gana el código)

- `QuotationItem.ItemizesTaxIn` está en `QuotationItem.cs:382` y sus siete llamadores son exactamente los que lista el
  contrato (verificado con grep: `Quotation.cs:1005,1029`, `Order.cs:268,283`, `OrderItem.cs:283`,
  `QuotationItem.cs:316`, `ShippingDetails.cs:38`).
- **Hay dos copias de la regla que el contrato no nombra y que esta rebanada también reemplaza** (si no, el envío de un
  documento ES quedaría sin IVA aunque las líneas lo tengan):
  - `Modules.Quotations.Domain/FreightAmounts.cs:23` — `string.Equals(currency, "COP", …)` al descomponer el envío en los
    totales.
  - `Modules.Quotations.Application/ShippingResolver.cs:182` — `ItemizesTax(currency)` decide si se lee la tasa del envío
    del tenant.
- `ShippingDetails.Validated` (`ShippingDetails.cs:38-44`) usa el mismo `itemizesTax` para **dos** cosas: la tasa del envío
  y la exigencia de pesos enteros (`freight_amount_invalid`, «in COP it must be whole pesos»). La segunda es una regla de
  la moneda COP, no del IVA: con la regla nueva, un envío en EUR de empresa ES (`60,50`) sería rechazado. Se separan
  (§2.4).
- `QuotationBillingAccount.Country` (`QuotationBillingAccount.cs:43`) es nullable: «Null en una cuenta armada sin él».
  Los documentos guardados antes del plan P1 tienen empresa y `Country` null. `Company.Country` (Companies) es obligatorio
  y acepta cualquier ISO alfa-2 (`Company.NormalizeCountry`), así que también hay empresas de países fuera de
  `TaxCountries.All` (`US`, `MX`, …).
- Toda cuenta de cobro pasa por `QuotationBillingAccountResolver` → `QuotationBillingAccountVerifier` (cotización, pedido
  manual, tienda, Shopify, mayorista, IA), que copia `Country` de la empresa (`QuotationBillingAccountResolver.cs:74`). No
  hay otro constructor de `QuotationBillingAccount` en `src/` salvo `Normalized()`.
- `Order.FromQuotation` (`Order.cs:558-583`) copia `quotation.BillingAccount` (con `Country`), copia el envío tal cual
  (`AssignShipping(quotation.ShippingDetails)`) y rehace cada línea con `order.ChargesVat` y `order.Currency`: con el país
  en la regla, el pedido recalcula con el mismo veredicto que la cotización.
- `WithholdingCandidates.Gate` (`WithholdingCandidates.cs:60-85`) ya compara `country.TaxCurrency` con la moneda (paso 2):
  las retenciones no cambian de regla. Sí cambia su base en un documento ES-EUR, porque el subtotal sin IVA ahora es
  menor: es la consecuencia esperada de discriminar el IVA.
- Los montos se guardan (`TaxAmount`, `FreightTaxAmount`, …) y `RecalculateTotals` sólo corre en caminos de edición que
  exigen documento editable: un documento cerrado no se recalcula al leerse.
- PDF (`QuotationPdfDocumentMapper`), Excel de pedidos y Siigo leen los montos guardados; no repiten la regla
  (`SiigoInvoiceSupport.SupportedCurrency = "COP"` es otra regla, de qué factura Siigo, y no se toca).

## 2. Diseño

### 2.1 La regla, una sola vez (`BuildingBlocks.Domain/Taxes/TaxCountries.cs`)

```csharp
/// <summary>Si un documento en <paramref name="currency"/> de una empresa de <paramref name="billingCountry"/>
/// discrimina el IVA: sólo en la moneda en que su país lo discrimina (<see cref="TaxCountryDefinition.TaxCurrency"/>).
/// Sin país, o con un país fuera de la tabla, vale la regla de antes de este spec, la de Colombia (sólo COP): un documento
/// sin empresa, una cuenta guardada sin país y una empresa de un país sin definición calculan idéntico a hoy.</summary>
public static bool ItemizesTaxIn(string currency, string? billingCountry) =>
    string.Equals(currency, (Find(billingCountry) ?? Colombia).TaxCurrency, StringComparison.OrdinalIgnoreCase);
```

- Va en `TaxCountries` porque ahí vive `TaxCurrency` y el contrato pide «junto a `TaxCountries`». Quotations ya lo usa
  desde el dominio (`WithholdingCandidates`) y Application puede verlo (referencia a BuildingBlocks.Domain por el dominio).
- **Respaldo «sin país conocido = Colombia»**: el contrato dice «sin empresa facturadora, la regla de hoy». Se extiende a
  «cuenta sin país» y «país fuera de la tabla» porque, si no, un documento COP con empresa guardada sin país (anterior a
  P1) o de una empresa `US` perdería el IVA al recalcularse, y el owner pidió que nada en COP cambie. Se registra en el
  comentario de cierre.
- `OrdinalIgnoreCase`, como `WithholdingCandidates` al comparar la misma `TaxCurrency`; la moneda de los documentos ya
  viene en mayúsculas.
- Se borran `QuotationItem.ItemizesTaxIn` y `QuotationItem.TaxItemizedCurrency`, y el comentario de
  `TaxCountryDefinition.TaxCurrency` deja de apuntar a `QuotationItem.cs:305-307` y apunta a `ItemizesTaxIn`.

Tabla de verdad (es la prueba del Paso A1):

| moneda | país | resultado | hoy |
| --- | --- | --- | --- |
| COP | CO / null / `US` / `" co "` | sí | sí |
| EUR | ES / `" es "` | **sí** | no |
| EUR | CO / null / `PT` | no | no |
| USD | CO / ES / null | no | no |
| COP | ES | **no** | sí |

La última fila es la regla literal del owner (la moneda no es la `TaxCurrency` de ES). Ver riesgo R3 en §2.6.

### 2.2 Las líneas (`QuotationItem`, `OrderItem`)

Los métodos de línea que hoy reciben `string currency` para decidir la tasa efectiva reciben además
`string? billingCountry`, inmediatamente después de `currency`, y `Apply` calcula:

```csharp
var effective = chargesVat && TaxCountries.ItemizesTaxIn(currency, billingCountry) ? productTaxPercentage : 0;
```

Métodos que cambian de firma (todos `internal`):

- `QuotationItem`: `Create`, constructor privado, `UpdateQuantity`, `ApplyChargesVat`, `ChangeUnitPrice`, `Reprice`,
  `Apply` (privado).
- `OrderItem`: `Create`, constructor privado, `UpdateQuantity`, `ApplyChargesVat`,
  `ChangeUnitPrice`, `ApplyExternal`, `Apply` (privado).
- `ApplyDiscount` (las dos líneas) **no** cambia: conserva la tasa efectiva guardada y no decide IVA.

El parámetro es obligatorio (sin default): un llamador olvidado no compila, que es justo lo que se quiere evitar (un
default `null` caería en la regla COP y repetiría el bug en silencio).

### 2.3 Los agregados (`Quotation`, `Order`)

El país sale **siempre** de `BillingAccount?.Country` del propio agregado, en el momento de calcular. Cada llamada a un
método de línea de §2.2 pasa `BillingAccount?.Country` (en `Quotation.ApplyBillingAccount` y en las fábricas de `Order`,
`BillingAccount` ya es la nueva cuando se rehacen las líneas: verificado en `Quotation.cs:1048-1086`, `Order.cs:105`).

Dos helpers privados nuevos en cada agregado (mismo nombre en los dos):

```csharp
// La regla de una línea (spec 2026-12-07): la empresa cobra IVA y la moneda del documento es la de su país.
private bool ItemizesVat => ItemizesVatWith(BillingAccount);

private bool ItemizesVatWith(QuotationBillingAccount? account) =>
    (account?.ChargesVat ?? true) && TaxCountries.ItemizesTaxIn(Currency, account?.Country);
```

`(account?.ChargesVat ?? true)` es la misma lectura de `ChargesVat` de hoy (`Quotation.cs:987`, `Order.cs:253`).

**Cuándo se recalcula al cambiar la empresa (CA5).** Hoy `ApplyChargesVat` corre si cambió `ChargesVat`. Pasa a correr
si cambió `ChargesVat` **o** cambió `ItemizesVat`:

- `Quotation.ApplyBillingAccount` (rama «misma moneda», `Quotation.cs:1047-1058`): se guardan `chargedVat` e
  `itemized = ItemizesVat` antes de asignar la cuenta; después, `if (chargedVat != ChargesVat || itemized != ItemizesVat)
  ApplyChargesVat(...)`. La rama «otra moneda» ya rehace todo con `Reprice`/`ChangeUnitPrice` y limpia el envío: sólo gana
  el país.
- `Order.ApplyBillingContext` (`Order.cs:1147-1177`): igual, con `itemized` tomado antes de la asignación.
- Conservar el disparo por `ChargesVat` aunque `ItemizesVat` no cambie mantiene idéntico lo de hoy (p. ej. USD que pasa
  a empresa sin IVA sigue rehaciendo las líneas, sin efecto en los montos).

`ApplyChargesVat` de los dos agregados generaliza la rama del envío:

```csharp
if (!ItemizesVat) FreightTaxPercentage = 0;
else if (FreightChargeMode == Charged && FreightAmount > 0) FreightTaxPercentage = freightTaxPercentageWithVat ?? throw …;
```

Hoy es `!ChargesVat → 0; ChargesVat && Charged && >0 && COP → tasa`. Para COP con país CO/null/fuera de la tabla,
`ItemizesVat == ChargesVat`, así que es idéntico; un documento USD con `ChargesVat` deja la tasa como estaba (ya era 0 por
`Validated`) y ahora la fija en 0: mismo valor.

**`NeedsFreightTaxRateFor` debe decir «sí» exactamente cuando `ApplyChargesVat` va a pedir la tasa**, o el handler no la
lee y el agregado lanza `InvalidOperationException`:

- `Quotation`: `!ItemizesVat && ItemizesVatWith(FrozenVat(billingAccount)) && Charged && FreightAmount > 0 &&
  CurrencyFor(billingAccount) == Currency`. Reemplaza `!ChargesVat && (FrozenVat(…)?.ChargesVat ?? true) && … &&
  ItemizesTaxIn(Currency)`; para COP y país CO/null es la misma expresión.
- `Order`: se extrae `private QuotationBillingAccount FrozenVat(QuotationBillingAccount account)` con la regla que hoy está
  en línea en `ApplyBillingContext` (`Order.cs:1155-1158`: misma empresa conserva su `ChargesVat`), y
  `NeedsFreightTaxRateFor(account) = account is not null && !ItemizesVat && ItemizesVatWith(FrozenVat(account)) && Charged
  && FreightAmount > 0`. La guarda `account.CompanyId != BillingAccount?.CompanyId` de hoy se cae: con `FrozenVat` la
  misma empresa no puede cambiar `ChargesVat`, y el único caso nuevo en que la misma empresa cambia de veredicto (la cuenta
  vieja sin país que se completa con `ES` en un documento EUR) sí necesita la tasa. `ApplyBillingContext` usa el mismo
  `FrozenVat`.

`ShippingDetails.Validated` y `FreightAmounts.For` reciben el país (§2.4); los agregados pasan `BillingAccount?.Country`
en `Quotation.cs:689,1701` y `Order.cs:847,1472,2460,2723`.

### 2.4 El envío (`ShippingDetails`, `FreightAmounts`, `ShippingResolver`)

- `ShippingDetails.Validated(bool isStorePickup, string currency, string? billingCountry, string errorPrefix)`:
  - La tasa: `TaxCountries.ItemizesTaxIn(currency, billingCountry) ? this : this with { FreightTaxPercentage = 0 }`.
  - Los pesos enteros siguen atados a COP, como hoy: `private const string WholeAmountCurrency = "COP";` y
    `FreightAmount != decimal.Truncate(FreightAmount)` sólo si `currency == WholeAmountCurrency`. Para todo documento el
    veredicto es el de hoy (hoy se exigía sólo en COP); un EUR de empresa ES acepta céntimos, como cualquier EUR hoy. El
    mensaje y el código (`freight_amount_invalid`) no cambian.
- `FreightAmounts.For(FreightChargeMode? mode, decimal amount, int taxPercentage, string currency, string? billingCountry,
  PriceRounding rounding)`: `itemizesTax = TaxCountries.ItemizesTaxIn(currency, billingCountry)`.
- `ShippingResolver.ResolveAsync(..., bool isStorePickup, string currency, string? billingCountry, bool chargesVat, string
  errorPrefix, CancellationToken)`: la condición del paso 6 usa `TaxCountries.ItemizesTaxIn(currency, billingCountry)` y
  se borra el `ItemizesTax` privado. Sus cuatro llamadores pasan el país de la cuenta ya aplicada (el resolver corre
  «después de aplicar partes y cuenta de cobro», `ShippingResolver.cs:13-14`):
  - `QuotationEditsApplication.cs:187` → `quotation.BillingAccount?.Country`
  - `SaveOrderEdits.cs:290` y `PreviewOrderEdits.cs:168` → `order.BillingAccount?.Country`
  - `OrderDraftBuilder.cs:122` → `account?.Country` (se agrega el parámetro a `ResolveShippingAsync`, que hoy recibe
    `currency` y `chargesVat` de `account`, `OrderDraftBuilder.cs:96-101,120`).
  - Los demás usuarios de `ShippingResolver` (`QuotationDraftBuilder`, `PreviewQuotation`, `SaveQuotation`) llegan por
    `QuotationEditsApplication` o no llaman `ResolveAsync`; el compilador confirma la lista.

### 2.5 De dónde sale el país en cada camino (revisión pedida)

| Camino | País | Resultado |
| --- | --- | --- |
| Cotización sin empresa (borrador) | `null` | regla COP, idéntico a hoy; al elegir empresa se recalcula (§2.3) |
| Cotización / pedido con cuenta anterior a P1 (`Country` null) | `null` | regla COP, idéntico |
| Empresa de país fuera de la tabla (`US`, `MX`) | no está en `All` | regla COP, idéntico |
| Conversión a pedido | `quotation.BillingAccount` copiada | mismo veredicto, mismos montos (CA4) |
| Pedido manual, mayorista (`IWholesaleOrderGateway`), tienda (`IStoreOrderGateway.CreateAsync`), Shopify (`IExternalOrderWriter`) | cuenta resuelta por `QuotationBillingAccountVerifier` | la regla nueva, desde el agregado |
| Vista previa de pedido sin empresa (`Order.Preview` con `null`) | `null` | regla COP, idéntico |
| Cotización de carrito de la tienda (`Order.QuoteForStore`, sin cuenta) | `null` | regla COP: ver riesgo R2 |
| POS | no usa `ItemizesTaxIn` (módulo `Pos`, moneda propia) | no aplica |
| Retenciones (`WithholdingCandidates`) | ya usa `country.TaxCurrency` | sin cambio de regla |
| PDF, Excel de pedidos, Siigo | leen montos guardados | sin cambio de código |
| SQL / Bootstrapper | ningún SQL ni adaptador repite la regla (grep de `'COP'` y `"COP"` en `src/`) | no aplica |

### 2.6 Riesgos que quedan a la vista (no se arreglan acá; van en el comentario de cierre)

- **R1. Shopify repite la regla en su módulo** (`Modules.Shopify.Application/ShopifyPricing.cs:16,28`,
  `ShopifyShippingResolver.cs:20`, `ShopifyShippingMapper.cs:57`, `ShopifyProductMapper.cs:82`; D-S27): suma el IVA a un
  precio sin impuestos sólo en COP y pide la tasa del envío sólo en COP. Un pedido Shopify en EUR de una empresa ES
  quedaría con IVA en las líneas (lo decide el agregado) sobre un precio que Shopify no subió, y con el envío sin tasa.
  Shopify no está en la lista del contrato y no ve el dominio de Quotations. Decisión abierta del owner (§ reporte).
- **R2. La cotización del carrito de la tienda** (`StoreOrderGateway.QuoteAsync` → `Order.QuoteForStore`) no tiene
  empresa y calcula con la regla COP: en una tienda EUR de empresa ES el carrito muestra `taxAmount` 0 y el pedido creado
  lo separa. El total es el mismo (el IVA va adentro del precio); cambia sólo el desglose. Darle la empresa de la tienda
  al cálculo del carrito es otro contrato.
- **R3. Documento en COP de una empresa ES** pasa de discriminar IVA a no discriminarlo cuando se edite (regla literal del
  owner; §2.1, última fila). Cerrado no cambia.
- **R4. README** describe «sólo COP discrimina IVA» en tres lugares; se corrige en esta rama (§5).

### 2.7 Alternativas descartadas

- **Camino corto: `ItemizesTaxIn(currency) => currency is "COP" or "EUR"`** (o leer el país desde `Currency`). No: un
  documento EUR de empresa CO pasaría a discriminar, que el contrato prohíbe (CA3), y la regla quedaría fuera de
  `TaxCountries`.
- **Dejar la regla en `QuotationItem` y sólo agregarle el país.** No: el contrato la pide junto a `TaxCountries`, y
  `ShippingResolver` (Application) y `FreightAmounts` seguirían con sus copias.
- **Reemplazar `(bool chargesVat, string currency)` de las líneas por un único `bool itemizesVat` calculado en el
  agregado.** Menos parámetros, pero cambia el significado de un argumento que hoy dice «moneda» en ~20 llamadas y saca la
  regla de la línea, que el contrato nombra como llamador (`QuotationItem.cs:316`, `OrderItem.cs:283`). Se prefiere agregar
  el país.
- **Parámetro `billingCountry` opcional (`= null`) para no tocar llamadores.** No: un llamador olvidado cae en la regla COP
  sin error, que es exactamente el bug de la tarjeta.
- **Recalcular al leer** (que la respuesta aplique la regla sobre montos guardados). No: un documento cerrado cambiaría de
  montos, que el owner prohíbe.
- **Respaldo «país fuera de la tabla = sin IVA».** No: una empresa `US` facturando en COP perdería el IVA de hoy.
- **Prueba de integración nueva con una empresa ES por la API.** No se agrega: la regla es de dominio y la cubren pruebas
  unitarias del agregado; el país ya viaja de Companies a la cuenta en las pruebas existentes del verificador. Las de
  integración de IVA por empresa y EUR corren filtradas en GREEN como regresión.

## 3. Código a imitar

| Pieza | Archivo a imitar |
| --- | --- |
| `TaxCountries.ItemizesTaxIn` (consulta estática sobre la tabla) | `src/BuildingBlocks/BuildingBlocks.Domain/Taxes/TaxCountries.cs` → `IsMunicipal`, `MunicipalTypes` |
| Pasar el país de la cuenta desde el agregado | `src/Modules/Quotations/Modules.Quotations.Domain/Order.cs:1179` (`MunicipalReResolver.HasMunicipalTypes(BillingAccount?.Country)`) y `WithholdingCandidates.For(..., BillingAccount, Currency, ...)` en `Quotation.RecalculateTotals` |
| Recalcular al cambiar la empresa + `NeedsFreightTaxRateFor` | `Quotation.ApplyChargesVat` / `Quotation.NeedsFreightTaxRateFor` (`Quotation.cs:999-1035`) y sus gemelos en `Order.cs:261-289` (spec 2026-11-17, R2) |
| `Order.FrozenVat` | `Quotation.FrozenVat` (`Quotation.cs:1009-1012`) |
| Pruebas del agregado | `tests/Modules/Quotations/Modules.Quotations.UnitTests/CompanyVatTests.cs` (cuentas, `ChangeCompany`, `Order.CreateManual`, `Order.FromQuotation`) y `QuotationUsdTaxNotItemizedTests.cs` |
| Prueba de la regla | `tests/Modules/Catalog/Modules.Catalog.UnitTests/TaxCountriesTests.cs` (BuildingBlocks no tiene proyecto de pruebas: su comentario lo dice) |
| Prueba del resolver | `ShippingResolverTests.ChargedInUsdNeedsNoTaxRate` y `ACompanyWithoutVatChargesFreightAtZeroWithoutReadingTheTenantRate` (`taxRateMustNotBeRead`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con evidencia literal de RED y GREEN; no inventar (rutas, campos y códigos salen del
  código: no se crea ningún código de error); la autoridad es el código; commits convencionales con `Session:` y
  `Co-Authored-By:`; comprobar la rama antes de commitear; el `Up` de una migración no borra datos (no hay migración).
- `CLAUDE.md` § Convenciones del backend: APIs como BFF — no se agrega campo, el valor cambia; dominio en `Domain`,
  resolución contra el tenant en `Application` (`ShippingResolver`); `ArchitectureTests` sin cambios (Domain y Application
  ya referencian `BuildingBlocks.Domain`).
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición (nunca `Set-Content`), revisar mojibake
  en `git diff --cached`; `dotnet build … | tail` no sirve como señal; `dotnet format --verify-no-changes` no es gate; un
  subagente en worktree usa rutas absolutas y `git status --short` también en el checkout principal.
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador corre build, unitarias e integración filtrada por
  nombre; nunca el gate (`.\scripts\test-feature.ps1`), que corre la sesión que cierra la rama.
- `.claude/rules/quotations-pos-catalog.md`: «La regla de redondeo de un documento … `null` es `PriceRounding.LegacyFor`»
  — `LegacyFor` tiene su propio literal `"COP"` (decimales) y **no** se toca; el recálculo al cambiar la empresa usa la
  regla guardada del documento, como `ApplyChargesVat` hoy. «Un pedido tiene datos propios»: convertir copia, no relee la
  empresa (CA4).
- `.claude/rules/pruebas-y-entorno-local.md`: harness y hosts compartidos de las pruebas de integración que corren
  filtradas en GREEN.
- `.claude/rules/sql-entre-modulos.md`: no aplica: ningún SQL ni adaptador de Bootstrapper lee o repite la regla.
- `.claude/rules/shopify.md`: no aplica a esta rama (R1 queda fuera, ver §2.6).
- Workspace `CLAUDE.md` § Presupuesto de pruebas: nunca dos corridas de integración a la vez (mirar
  `Get-Process testhost, dotnet` antes).
- `C:\Users\andre\.claude\plugins\cache\qcode-dev-ai\qcode-dev-ai\0.23.0\docs\atajos.md`: §7.

## 5. Archivos

### Producción

| Archivo | Responsabilidad |
| --- | --- |
| `src/BuildingBlocks/BuildingBlocks.Domain/Taxes/TaxCountries.cs` | `ItemizesTaxIn(currency, billingCountry)` con respaldo Colombia; comentario de `TaxCurrency` |
| `src/Modules/Quotations/Modules.Quotations.Domain/QuotationItem.cs` | `billingCountry` en los métodos de §2.2; `Apply` usa `TaxCountries.ItemizesTaxIn`; borra `ItemizesTaxIn` y `TaxItemizedCurrency`; comentarios «sólo COP» |
| `src/Modules/Quotations/Modules.Quotations.Domain/OrderItem.cs` | ídem §2.2 |
| `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs` | `ItemizesVat`, `ItemizesVatWith`; país en cada llamada a línea, `Validated` y `FreightAmounts.For`; disparo de recálculo en `ApplyBillingAccount`; `ApplyChargesVat` y `NeedsFreightTaxRateFor` (§2.3) |
| `src/Modules/Quotations/Modules.Quotations.Domain/Order.cs` | ídem, más `FrozenVat` extraído y usado en `ApplyBillingContext` y `NeedsFreightTaxRateFor` |
| `src/Modules/Quotations/Modules.Quotations.Domain/ShippingDetails.cs` | `Validated` con país; pesos enteros atados a `WholeAmountCurrency` |
| `src/Modules/Quotations/Modules.Quotations.Domain/FreightAmounts.cs` | `For` con país |
| `src/Modules/Quotations/Modules.Quotations.Application/ShippingResolver.cs` | `ResolveAsync` con país; borra `ItemizesTax` |
| `src/Modules/Quotations/Modules.Quotations.Application/QuotationEditsApplication.cs` | pasa `quotation.BillingAccount?.Country` |
| `src/Modules/Quotations/Modules.Quotations.Application/SaveOrderEdits.cs` | pasa `order.BillingAccount?.Country` |
| `src/Modules/Quotations/Modules.Quotations.Application/PreviewOrderEdits.cs` | pasa `order.BillingAccount?.Country` |
| `src/Modules/Quotations/Modules.Quotations.Application/OrderDraftBuilder.cs` | pasa `account?.Country` a `ResolveShippingAsync` → `ResolveAsync` |
| `README.md` | líneas ~944 («sólo COP discrimina IVA»), ~2481 («Fuera de COP el IVA no se discrimina») y ~2538 (Excel en USD): la regla por país de la empresa |

### Pruebas nuevas o ampliadas

| Archivo | Qué cubre |
| --- | --- |
| `tests/Modules/Catalog/Modules.Catalog.UnitTests/TaxCountriesTests.cs` | tabla de verdad de `ItemizesTaxIn` (Paso A1) |
| `tests/Modules/Quotations/Modules.Quotations.UnitTests/BillingCountryVatTests.cs` (nuevo) | CA1, CA3, CA4, CA5 en cotización y pedido |
| `tests/Modules/Quotations/Modules.Quotations.UnitTests/ShippingResolverTests.cs` | tasa del envío leída en EUR de empresa ES, no leída en EUR de empresa CO |

### Pruebas que cambian por la firma (lo que afirman no cambia)

- `tests/Modules/Quotations/Modules.Quotations.UnitTests/DocumentTotalsTests.cs`: las llamadas a `FreightAmounts.For`
  pasan `billingCountry: null` (regla COP = la de hoy).
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ShippingResolverTests.cs`: el helper `ResolveAsync` gana
  `string? billingCountry = null` y lo pasa; ningún caso existente cambia.
- Cualquier otro error de compilación en pruebas por estas firmas se arregla igual: sólo la llamada, nunca un `Assert`.

## 6. Pasos

Números de referencia (redondeo de EUR = `LegacyFor("EUR")` = 2 decimales, `Nearest`): línea 1 × 121,00 al 21 % →
`TaxAmount` 21,00, `Subtotal` 100,00; envío cobrado 60,50 al 21 % → `FreightSubtotal` 50,00, `FreightTaxAmount` 10,50;
`TaxAmount` del encabezado 21,00 (sólo líneas, `DocumentTotals.Compute`), `Total` 181,50.

Cuentas de las pruebas nuevas (como `CompanyVatTests.Company`): `Spanish(bool chargesVat = true)` = `BankName "CaixaBank"`,
`AccountNumber "ES7621000418401234567891"` (≤ 32), `Currency "EUR"`, `Country "ES"`; `ColombianEuro()` = la de
`CompanyVatTests` con `Currency "EUR"`, `Country "CO"`; `SpanishWithoutAccount()` = `BankName`/`AccountNumber` null,
`Currency "EUR"`, `Country "ES"`.

### Bloque A — la regla (CA2, base de todo)

**A1.** RED: en `TaxCountriesTests`, `[Theory] ItemizesTaxInTheCurrencyOfTheBillingCountry(string currency, string?
country, bool expected)` con las filas de la tabla de §2.1 (incluye `" es "`, `" co "`, `null`, `"US"`, `"PT"`, `"COP"/"ES"`
→ false). Falla por compilación (`ItemizesTaxIn` no existe): la evidencia es la salida del build.
GREEN: `TaxCountries.ItemizesTaxIn` de §2.1. Corre `Modules.Catalog.UnitTests` filtrado por `TaxCountriesTests`.

Commit: `feat(taxes): itemize VAT in the billing country's tax currency`.

### Bloque B — dominio de Quotations (CA1, CA3, CA4, CA5)

**B1.** RED (fallan por aserción, no compilación: usan la API pública del agregado), en `BillingCountryVatTests`:
- `AnEuroQuotationOfASpanishCompanyItemizesVatInTheLine`: `Quotation.Create(..., Spanish(), "EUR", ...)` + `AddItem(1, 121m,
  0m, 21)` → línea `TaxPercentage` 21, `TaxAmount` 21,00, `Subtotal` 100,00, `ProductTaxPercentage` 21; encabezado
  `TaxAmount` 21,00, `Total` 121,00.
- `AnEuroQuotationOfASpanishCompanyItemizesVatInTheFreight`: la anterior + `SetShipping(new(null, null, Charged, 60.50m,
  21))` → no lanza (céntimos válidos), `FreightTaxPercentage` 21, `FreightTaxAmount` 10,50, `Total` 181,50.
- `AnEuroQuotationOfAColombianCompanyHasNoVat` (CA3): `ColombianEuro()` → línea 0 / 0 / `Subtotal` 121,00; con el mismo
  envío, `FreightTaxPercentage` 0.
- `AnUsdQuotationOfASpanishCompanyHasNoVat`: `Spanish() with { Currency = "USD" }`, documento USD → línea 0.
- `AnEuroQuotationWithoutCompanyHasNoVat`: cuenta `null`, moneda `"EUR"` → línea 0.
- `ACopQuotationOfAnAccountWithoutCountryKeepsItsVat`: cuenta CO-COP con `Country = null`, 1 × 119.000 al 19 % → 19 %,
  `TaxAmount` 19.000.
- `ASpanishCompanyThatDoesNotChargeVatHasNoVatInEuros`: `Spanish(chargesVat: false)` → línea 0, `Total` 121,00.
GREEN: §2.1 cableado en §2.2 y §2.3 (país en cada llamada a línea), §2.4 (`Validated` y `FreightAmounts.For`).

**B2.** RED (CA5, cotización):
- `ChoosingASpanishCompanyRecalculatesAnEuroQuotation`: `Create(..., null, "EUR", ...)` con la línea (0 %), luego
  `ChangeCompany(quotation, SpanishWithoutAccount())` (la moneda se queda en EUR) → línea 21 %, `TaxAmount` 21,00, `Total`
  121,00 sin cambio.
- `ChangingFromASpanishToAColombianCompanyInEurosRemovesTheVat`: `Spanish()` → `ChangeCompany(ColombianEuro())` → línea 0,
  `Total` igual al de antes.
- `ChoosingASpanishCompanyWithChargedFreightNeedsTheFreightRate`: `ColombianEuro()` + envío cobrado 60,50 →
  `Assert.True(quotation.NeedsFreightTaxRateFor(Spanish()))`; `ChangeCompany(..., Spanish(), freightRate: 21)` →
  `FreightTaxPercentage` 21, `FreightTaxAmount` 10,50.
- `ChoosingASpanishCompanyWithChargedFreightWithoutARateIsABug`: igual sin tasa →
  `Assert.Throws<InvalidOperationException>`.
- `NeedsFreightTaxRateForIsFalseWhenTheVerdictDoesNotChange`: `ColombianEuro()` con envío → `NeedsFreightTaxRateFor(
  ColombianEuro() with { CompanyId = otra })` es `false`.
GREEN: disparo `chargedVat != ChargesVat || itemized != ItemizesVat`, `ApplyChargesVat` y `NeedsFreightTaxRateFor` de
§2.3 en `Quotation`.

**B3.** RED (pedido, CA1, CA3, CA4, CA5):
- `AManualEuroOrderOfASpanishCompanyItemizesVat`: `Order.CreateManual(..., new OrderHeader(ClientId, Advisor, "EUR", null,
  false, null, false, []), QuotationParties.Empty, Spanish(), new ShippingDetails(null, null, Charged, 60.50m, 21),
  [new OrderLineInput(variant, product, 1m, 121m, 0m, 21, null)], null, Advisor, [], Now, Today)` → línea 21 / 21,00 /
  100,00; `FreightTaxAmount` 10,50; `TaxAmount` 21,00; `Total` 181,50.
- `AManualEuroOrderOfAColombianCompanyHasNoVat`: igual con `ColombianEuro()` → línea 0, `FreightTaxPercentage` 0,
  `Total` 181,50.
- `ConvertingASpanishQuotationKeepsItsAmounts` (CA4): la cotización de B1 con envío → `Order.FromQuotation(...)` →
  `order.Subtotal`, `TaxAmount`, `FreightSubtotal`, `FreightTaxAmount`, `Total` iguales a los de la cotización; línea 21 %.
- `AnEuroOrderChangingToASpanishCompanyTakesTheFreightRate`: pedido `ColombianEuro()` con envío cobrado →
  `NeedsFreightTaxRateFor(Spanish())` true → `ApplyBillingContext(Spanish(), MunicipalContext.None, Advisor, Now,
  freightTaxPercentageWithVat: 21)` → línea 21 %, `FreightTaxPercentage` 21.
- `ResendingTheSameSpanishCompanyKeepsTheOrderAsIs`: pedido `Spanish()` → `NeedsFreightTaxRateFor(Spanish() with { … misma
  CompanyId })` false y `ApplyBillingContext` con la misma cuenta no cambia montos.
GREEN: §2.3 en `Order` (`ItemizesVat`, `ItemizesVatWith`, `FrozenVat`, disparo, `ApplyChargesVat`,
`NeedsFreightTaxRateFor`).

**B4.** Regresión del bloque (CA2): `Modules.Quotations.UnitTests` completo (sin contenedores) y `Modules.Catalog.UnitTests`
filtrado por `TaxCountriesTests`; deben pasar `CompanyVatTests`, `QuotationUsdTaxNotItemizedTests`,
`QuotationShippingTests` (incluido `freight_amount_invalid` en COP), `DocumentTotalsTests`, `QuotationWholePesoUnitPriceTests`,
`ProjectScopeContractTests`, `WholesaleOrderGatewayTests`, `OrderPricingRecalculationTests`,
`QuotationPricingRecalculationTests` sin tocar aserciones.

Commits: `feat(quotations): itemize line and freight VAT by billing country` (B1-B3; pueden ser dos commits, cotización y
pedido) y, si hizo falta, `test(quotations): pass the billing country to freight helpers` sólo con los cambios de firma.

### Bloque C — Application, documentación y regresión de integración (CA1, CA2, CA5)

**C1.** RED en `ShippingResolverTests` (helper con `billingCountry`):
- `ChargedInEurosOfASpanishCompanyReadsTheTenantRate`: `Resolver(rate: 21 %)`, `currency: "EUR"`, `billingCountry: "ES"`,
  `Charged` 60,50 → `FreightTaxPercentage` 21.
- `ChargedInEurosOfAColombianCompanyNeedsNoTaxRate`: `taxRateMustNotBeRead: true`, `"EUR"`, `"CO"` →
  `FreightTaxPercentage` 0.
Falla por compilación (el parámetro no existe en `ResolveAsync`): evidencia del build.
GREEN: §2.4 en `ShippingResolver` y sus cuatro llamadores.

**C2.** README (§5) y comentarios que dicen «sólo COP» / «fuera de COP» en los archivos tocados
(`QuotationItem.cs:120-121,140-141,308-315,379-381`, `ShippingDetails.cs:26-27`, `FreightAmounts.cs:7-8,21-22`,
`Order.cs:255-258`, `ShippingResolver.cs:25-26,181`, `TaxCountries.cs:34-35`). Sin prueba: es texto.

**C3.** Integración filtrada, una corrida al final del bloque, en fila (mirar procesos antes):
`--filter "FullyQualifiedName~CompanyVatApiTests|FullyQualifiedName~QuotationItemApiTests|FullyQualifiedName~QuotationShippingApiTests|FullyQualifiedName~OrderShippingApiTests"`
en `Modules.Quotations.IntegrationTests`, con `-- xUnit.MaxParallelThreads=4`. Deben pasar sin cambios.

Commits: `feat(quotations): resolve freight VAT by billing country` (C1) y `docs: describe VAT itemization by billing
country` (C2).

## 7. Atajos prohibidos

- Comparar la moneda con `"EUR"` (o cualquier literal nuevo) en vez de usar `TaxCountries.ItemizesTaxIn`.
- Dejar viva cualquiera de las copias de la regla (`QuotationItem.ItemizesTaxIn`, `FreightAmounts`, `ShippingResolver`) o
  crear una nueva en Application.
- Parámetro `billingCountry` opcional en producción (default `null`) para no tocar llamadores.
- Tomar el país de otro lado que no sea `BillingAccount?.Country` del agregado (p. ej. leer Companies, el país del
  cliente o de la parte de facturación).
- Recalcular montos de documentos no editables, o aplicar la regla al leer.
- Tocar `PriceRounding.LegacyFor`, `Order.cs:2693` (redondeo por moneda) o `SiigoInvoiceSupport.SupportedCurrency`: son
  otras reglas con el literal `"COP"`.
- Tocar Shopify (`ShopifyPricing`, `ShopifyShippingResolver`, `ShopifyShippingMapper`, `ShopifyProductMapper`) o
  `Order.QuoteForStore`: quedan como riesgos R1 y R2.
- Cambiar aserciones de pruebas existentes para que pasen; sólo se tocan llamadas por firma.
- Agregar o renombrar campos de DTO, rutas o códigos de error.
- Editar `.cs` con `Set-Content`/`Out-File`.
- La lista base de `atajos.md`.

## 8. Lo que queda al criterio del implementador

- Si `ApplyChargesVat` se renombra (p. ej. `ApplyItemizedVat`) ahora que también responde al país; si se renombra, en los
  dos agregados y en las dos líneas a la vez.
- El orden exacto del parámetro `billingCountry` en los métodos `private` (en los `internal`/`public` va justo después de
  `currency`, §2.2-§2.4).
- Partir B1-B3 en uno o dos commits; los nombres de los helpers de prueba (`Spanish`, `ColombianEuro`, …) y si
  `BillingCountryVatTests` se parte en una clase de cotización y otra de pedido.
- El texto de los comentarios y del README, en español colombiano y tuteando, siempre que digan la regla de §2.1 y el
  respaldo a Colombia.
- Sumar al filtro de C3 otra clase de integración que el compilador o la revisión muestren afectada por las firmas.
