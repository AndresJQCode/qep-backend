# Al editar, todas las líneas y el envío usan el impuesto vigente

Tarjeta: <https://trello.com/c/bIwnUllU> — `[backend] Cotizaciones y pedidos: al editar, todas las líneas y el envío usan el
impuesto vigente (sin IVA mezclado)`. Rama: `feature/current-tax-on-edit` (desde `develop` `073251c99`).
Habilita: <https://trello.com/c/GQ6KRzry> (los textos del aviso dependen de esta regla).

## 1. Qué y por qué

Pedido del owner, literal (2026-12-08):

> «al editar una cotización o pedido todo producto o envío debe usar el valor actual de la tasa de impuesto»

Hoy cada línea guarda su porcentaje y sólo algunas ediciones lo vuelven a leer, así que tras cambiar una tasa un mismo
documento puede quedar con dos porcentajes de IVA.

Comportamiento pedido (de la tarjeta):

- Cualquier edición de una cotización (`Draft` o `Sent`) o de un pedido editable (`Order.IsEditable`) vuelve a leer el
  impuesto de **todas** las líneas, no sólo de la tocada.
- «Vigente» = la tasa que el producto tiene **hoy**: cubre el porcentaje editado y el producto al que le asignaron otra tasa.
  Sin tasa, 0 %, como hoy. No necesita migración.
- El envío toma el porcentaje vigente de la tasa de envío del tenant, aunque no cambien el modo ni el valor.
- Se mantienen las reglas de hoy sobre cuándo hay IVA (empresa que cobra IVA y moneda que lo discrimina).
- Cambia sólo el impuesto: precio unitario, descuento y cantidad quedan como los deje la edición. El total de la línea no
  cambia; cambian base e IVA, y las retenciones se recalculan sobre la base nueva **con su porcentaje congelado**.
- Las previsualizaciones (cotización y ediciones de pedido) dan lo mismo que el guardado.

No cambia: documentos no editables; ver, PDF y exportar; guardar una tasa (no recalcula en masa); porcentajes de retención;
convertir cotización en pedido (copia); sincronización de integraciones (Shopify); rutas, campos y permisos.

Criterios de aceptación (copiados de la tarjeta):

1. Tasa 19 → 20 y se edita sólo la nota de una cotización: todas las líneas de ese producto y el envío quedan en 20 %.
2. Lo mismo en un pedido editable; en uno facturado o preparado no cambia nada.
3. Producto reasignado a otra tasa: la línea toma la nueva al editar.
4. Preview y guardado coinciden.

Prototipo: no aplica.

Necesidad: no aplica.

## 2. Diseño

### Lo verificado en el código (`develop` `073251c99`)

Lo que dice la tarjeta se confirma, con tres hallazgos más (ninguno cambia contrato):

- `QuotationItemEdits.ApplyAsync` y `OrderItemEdits.ApplyAsync` sólo leen el catálogo para altas y cambios de cantidad; la
  rama mayorista (`OrderItemEdits.ApplyWholesaleChanges`) y `OrderGiftEdits` reutilizan la tasa guardada
  (`item.ProductTaxPercentage ?? item.TaxPercentage`). Confirmado.
- `UpdateQuotationItemHandler`, `BatchUpdateQuotationItemsHandler`, `AddQuotationItemHandler` y `AddOrderItemsHandler`
  releen sólo las líneas que tocan. Confirmado.
- `QuotationItem.ApplyDiscount`/`ApplyChargesVat` y sus pares de `OrderItem` usan la tasa guardada (`TaxPercentage`,
  `ProductTaxRate`). Confirmado.
- `ShippingResolver.ResolveAsync`, paso 6, conserva `current.FreightTaxPercentage` si no cambiaron modo ni valor. Confirmado.
- **Hallazgo A.** Con `shipping` ausente en el cuerpo, el paso 2 del resolver devuelve `null` y el envío no se toca: cambiar
  sólo el paso 6 no basta. Y `ChangeQuotationClientHandler` y las rutas de una línea ni siquiera llaman al resolver.
- **Hallazgo B.** El puerto ya entrega la tasa vigente: `QuotationProductPricingLookup` (Bootstrapper) arma
  `QuotationVariantPricingRef.TaxPercentage` con `CatalogVariantReads.LoadTaxPercentagesAsync` desde el `TaxRateId` que el
  producto tiene hoy. No hace falta puerto ni SQL nuevo.
- **Hallazgo C.** `README.md` (§ envío, «cambiarla después no re-precia documentos ya cotizados») y
  `docs/integracion-cotizaciones-y-pedidos.md` (`freightTaxPercentage: // foto de la tasa`) describen la regla vieja: se
  corrigen en esta rama.

### Piezas

| Pieza | Capa / módulo | Patrón y nombre en el repo |
|---|---|---|
| `QuotationItem.RefreshProductTax(...)` y `OrderItem.RefreshProductTax(...)` | Domain, Quotations | Método `internal` de la entidad hija que rehace la línea con `Apply(Quantity, UnitPrice, DiscountPercentage, <tasa nueva>, …)`, gemelo de `ApplyChargesVat`: cantidad, precio, descuento y origen quedan; la tasa efectiva sigue la regla R1 (`chargesVat && TaxCountries.ItemizesTaxIn`). |
| `Quotation.RefreshTaxPercentages(...)`, `Quotation.FreightCarriesVat` | Domain, Quotations | Igual que `Quotation.RefreshTaxUnits`: `EnsureEditable()`, muta, `RecalculateTotals()`, **no** es edición del asesor (no `Touch`, no sube `Version`, no cambia `UpdatedBy`). Las retenciones se reliquidan en `RecalculateTotals` con su porcentaje guardado. |
| `Order.RefreshTaxPercentages(...)`, `Order.FreightCarriesVat` | Domain, Quotations | Igual que `Order.RefreshTaxUnits`: `EnsureEditable("…")`, `RecalculateTotals()`, sin `Touch`. En `Kind == Project` no toca la línea (P4 del spec 2026-11-26, `EnsureLinesEditable`). |
| `ShippingResolver.CurrentFreightTaxPercentageAsync(...)` | Application, Quotations | Extrae de `FreightTaxPercentageAsync` la lectura de la tasa del envío del tenant devolviendo `null` si no hay una activa; `FreightTaxPercentageAsync` pasa a ser `?? throw` (mismo código `{prefix}.freight_tax_rate_missing`). |
| `CurrentTaxRefresh` (nuevo) | Application, Quotations | Clase estática gemela de `TaxUnitRefresh`: una sola lectura del catálogo para todas las líneas (`QuotationProductPricingResolver.FindVariantsAsync`), la tasa del envío sólo si el documento la lleva (perezosa), y baja al agregado. Devuelve si algo cambió. La comparten guardado y preview. |
| Cableado | Application, Quotations | Se llama en cada camino de edición (tabla de abajo) en el mismo lugar que `TaxUnitRefresh` cuando existe, y después del recálculo de precios en los que no lo tienen. |

Firmas:

```csharp
// QuotationItem y OrderItem (Domain)
internal void RefreshProductTax(
    int productTaxPercentage, bool chargesVat, string currency, string? billingCountry, PriceRounding rounding,
    DateTimeOffset occurredAt);

// Quotation y Order (Domain)
public bool FreightCarriesVat { get; }   // ItemizesVat && FreightChargeMode == Charged && FreightAmount > 0
/// <returns>true si cambió la tasa de alguna línea o la del envío.</returns>
public bool RefreshTaxPercentages(
    IReadOnlyDictionary<Guid, int> productTaxByVariant, int? freightTaxPercentage, DateTimeOffset occurredAt);

// ShippingResolver (Application)
public async Task<int?> CurrentFreightTaxPercentageAsync(Guid tenantId, CancellationToken cancellationToken);

// CurrentTaxRefresh (Application, internal static)
public static Task<bool> RefreshAsync(
    Quotation quotation, IQuotationProductPricingLookup pricingLookup, ShippingResolver shippingResolver,
    Guid tenantId, DateTimeOffset occurredAt, CancellationToken cancellationToken);
public static Task<bool> RefreshAsync(
    Order order, IQuotationProductPricingLookup pricingLookup, ShippingResolver shippingResolver,
    Guid tenantId, DateTimeOffset occurredAt, CancellationToken cancellationToken);
```

Reglas de `RefreshTaxPercentages` (las dos):

- `productTaxByVariant` trae sólo las variantes que el catálogo devolvió en el tenant, con `TaxPercentage ?? 0`. Una línea
  cuya variante no está **conserva** su porcentaje (caso borde 1: producto o variante que ya no existe; mismo criterio que
  `QuotationPricingRecalculation`/`OrderPricingRecalculation` con las escalas, D-8 del spec 2026-11-08).
- Se rehace sólo la línea cuya `ProductTaxRate` difiere de la vigente, para no mover el `UpdatedAt` de las que no cambian.
  Incluye regalos (`IsGift`) y la línea de una cotización de proyecto (el servicio también es un producto).
- Envío: si `freightTaxPercentage` trae valor, `FreightCarriesVat` y difiere, se asigna. `null` lo conserva (caso borde 2:
  sin tasa de envío activa y envío sin cambios no se bloquea el guardado con `freight_tax_rate_missing`).
- Siempre `RecalculateTotals()` al final si algo cambió.

Reglas de `CurrentTaxRefresh.RefreshAsync`:

- Sin líneas no lee el catálogo. Pedido de proyecto: devuelve `false` sin leer nada (mismo corte que
  `OrderPricingRecalculation`).
- Una lectura: `FindVariantsAsync(pricingLookup, tenantId, items.Select(VariantId), ct)` con el canal por defecto: la tasa es
  del producto y no depende de la lista de precios; del resultado sólo se usa `TaxPercentage` (nunca el precio).
- Filtra `product.TenantId == tenantId` (misma frontera que `QuotationProductPricingResolver.Resolve`).
- Lee `shippingResolver.CurrentFreightTaxPercentageAsync` sólo si `FreightCarriesVat`.
- No escribe historial ni auditoría: es parte del recálculo, como `TaxUnitRefresh`.

### Caminos de edición y cuáles releen

«Hoy relee» = qué líneas toman la tasa vigente hoy. «Después» = con este cambio.

**Cotización**

| Camino | Handler | Hoy relee | Después |
|---|---|---|---|
| Guardar (`PUT /quotations/{id}`): notas, partes, **empresa facturadora**, moneda, detal, piso, envío, retenciones, líneas | `SaveQuotationHandler` → `QuotationEditsApplication` | altas y cambios de cantidad; todas si cambia la moneda (`ResolveManyAsync`); envío sólo si cambió modo/valor | todas las líneas y el envío |
| Preview de guardado | `PreviewQuotationHandler` → `QuotationEditsApplication` | igual que guardar | igual que guardar (mismo paso) |
| Proyecto (bloque `project` en guardar/preview) | `ProjectScopeApplication` dentro de `QuotationEditsApplication` | sólo si cambia el servicio | la línea del servicio también |
| Crear y preview de cotización nueva | `QuotationDraftBuilder` → `QuotationEditsApplication` (incluye `IExternalQuotationWriter`) | todas (son nuevas) | sin efecto (ya vigentes); el paso corre por ser compartido |
| Agregar una línea | `AddQuotationItemHandler` | la nueva | todas y el envío |
| Cambiar cantidad | `UpdateQuotationItemHandler` | la tocada | todas y el envío |
| Lote | `BatchUpdateQuotationItemsHandler` | las altas | todas y el envío |
| Quitar una línea | `RemoveQuotationItemHandler` | ninguna | todas y el envío |
| **Cambio de cliente** | `ChangeQuotationClientHandler` | ninguna | todas y el envío |
| Enviar / marcar enviada / anular / vencer | `SendQuotationHandler`, `MarkQuotationSentHandler`, `VoidQuotationHandler`, job | — | no aplica: transiciones, no ediciones |
| Convertir a pedido (y su preview) | `ConvertQuotationToOrderHandler`, `PreviewQuotationConversionHandler` | copia | copia, como hoy (tarjeta) |
| Borrado de una variante del catálogo | `QuotationVariantDeletion` | — | no aplica: lo dispara el sistema, no una edición |

**Pedido**

| Camino | Handler | Hoy relee | Después |
|---|---|---|---|
| Guardar edición (`PUT /orders/{id}`): líneas, **regalos**, comprobantes, notas, fecha, detal, piso, entrega, facturación, **empresa facturadora**, municipio, retenciones, envío, medio de pago | `SaveOrderEditsHandler` | altas y cambios de cantidad (no mayorista); regalos nuevos; envío sólo si cambió modo/valor | todas las líneas (pagadas y regalos) y el envío |
| **Mayorista** (rama `ApplyWholesaleChanges` del mismo guardado) | `SaveOrderEditsHandler` | ninguna (reutiliza la guardada) | todas: precio y cantidad no se tocan |
| Preview de edición | `PreviewOrderEditsHandler` | igual que guardar | igual que guardar |
| Agregar líneas | `AddOrderItemsHandler` | las nuevas | todas y el envío |
| Pedido de **proyecto** (cualquiera de los anteriores) | — | ninguna | ninguna: la línea está bloqueada (P4, `EnsureLinesEditable`); sin envío |
| Reconocer transportadora (Shopify) | `RecognizeOrderCarrierHandler` | — | no se toca: su contrato es «conservando modo, valor, tasa y contraentrega —lo que cobró la tienda no se toca» |
| Comprobantes, pagado, cuenta del comprador, nota del comprador, preparar, facturar, anular, archivar | `AddOrderPaymentProofs`, `RemoveOrderPaymentProof`, `MarkOrderPaid`, `SetOrderBuyerAccount`, `PrepareOrder`, `InvoiceOrder`, … | — | no aplica: no editan productos ni envío |
| Ediciones que entran desde la integración (Shopify) | `IExternalOrderWriter`, `ExternalOrderEdit` | — | como hoy (tarjeta: «sincronización como hoy») |
| Crear (manual, tienda, mayorista) y sus previews | `OrderDraftBuilder`, `StoreOrderGateway`, `WholesaleOrderGateway` | todas (son nuevas) | sin cambio: no son ediciones |

### Orden dentro de cada camino

- `QuotationEditsApplication.ApplyAsync`: después de `ApplyPercentages` y justo antes de `TaxUnitRefresh.RefreshAsync`. El
  envío ya quedó fijado (`SetShipping`) y las líneas ya pasaron por `QuotationPricingRecalculation` (que aplica la regla de
  redondeo vigente con `UsePriceRounding`), así que el refresco usa la regla definitiva.
- `SaveOrderEditsHandler` y `PreviewOrderEditsHandler`: en el mismo punto que `TaxUnitRefresh.RefreshAsync` (después del
  envío y del medio de pago, antes del recálculo de precios y de `RecalculatePaymentStatus`). En el guardado, el resultado
  entra en la condición «nada cambió» junto a `taxUnitsChanged`: un guardado cuyo único efecto es la tasa vigente se
  persiste, igual que la UVT («si no, el pedido seguiría con la UVT vieja después de guardar»).
- Rutas de una línea de cotización y `AddOrderItemsHandler`: después de `QuotationPricingRecalculation`/
  `OrderPricingRecalculation` y, en el pedido, antes de `RecalculatePaymentStatus`.
- `ChangeQuotationClientHandler`: después de `quotation.ChangeClient(...)`, antes de `SaveChangesAsync`.
- `ShippingResolver.ResolveAsync` paso 6 **no cambia de lógica**: sigue sin leer la tasa si modo y valor no cambiaron; se
  corrige su comentario para decir que la tasa vigente la baja después `CurrentTaxRefresh`. Así hay una sola pieza que
  aplica la regla, también cuando `shipping` no viene en el cuerpo (hallazgo A).

### Alternativas descartadas

- **Camino corto: leer la tasa en el paso 6 del resolver y en cada `Resolve` de las líneas tocadas.** No cubre el cuerpo sin
  `shipping`, ni el cambio de cliente, ni las líneas no tocadas; deja la regla repartida en seis handlers.
- **Meter el refresco en `QuotationPricingRecalculation`/`OrderPricingRecalculation`** (ya leen el catálogo de todas las
  líneas): ahorraría una lectura, pero esas clases corren también al crear, en la cotización del carrito de la tienda, en el
  pedido mayorista y en el borrado de variantes; cortan antes de leer en detal y en proyecto; y necesitarían el
  `ShippingResolver` en sus 12 llamadores. Mezcla dos responsabilidades.
- **Refrescar desde Catalog al guardar una tasa** (recálculo en masa): la tarjeta lo excluye.
- **Un puerto nuevo de tasas por producto:** innecesario, `IQuotationProductPricingLookup` ya entrega la vigente (hallazgo B).
- **Atrapar `freight_tax_rate_missing` para el caso borde 2:** silenciar un error; se resuelve con
  `CurrentFreightTaxPercentageAsync` que devuelve `null`.

### Lo que cuesta

Una lectura agrupada más del catálogo por edición (no por línea) y, con envío cobrado con IVA, una de la configuración del
envío y una de la tasa. `QuotationPreviewStatementCountApiTests` sigue valiendo (no crece con las líneas).

## 3. Código a imitar

| Pieza nueva | Archivo a imitar |
|---|---|
| `CurrentTaxRefresh` | `src/Modules/Quotations/Modules.Quotations.Application/TaxUnitRefresh.cs` |
| `Quotation.RefreshTaxPercentages`, `Order.RefreshTaxPercentages` | `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs` (`RefreshTaxUnits`, `ApplyChargesVat`) y `Order.cs` (`RefreshTaxUnits`) |
| `QuotationItem.RefreshProductTax`, `OrderItem.RefreshProductTax` | `src/Modules/Quotations/Modules.Quotations.Domain/QuotationItem.cs` (`ApplyChargesVat`) y `OrderItem.cs` (`ApplyChargesVat`) |
| `ShippingResolver.CurrentFreightTaxPercentageAsync` | `src/Modules/Quotations/Modules.Quotations.Application/ShippingResolver.cs` (`FreightTaxPercentageAsync`) |
| Pruebas de dominio | `tests/Modules/Quotations/Modules.Quotations.UnitTests/TaxUnitRefreshTests.cs` |
| Pruebas de `CurrentTaxRefresh` | `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrderPricingRecalculationTests.cs` (dobles `StubPricingLookup`/`UnreachablePricingLookup`) y `ShippingResolverTests.cs` (armado del resolver) |
| Pruebas de handlers con dobles | `tests/Modules/Quotations/Modules.Quotations.UnitTests/BatchUpdateQuotationItemsHandlerTests.cs`, `SaveOrderEditsGiftTests.cs`, `OrderStockEventsTests.cs` |
| Pruebas de integración | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/CompanyVatApiTests.cs` y los helpers de `QuotationsApiHarness.cs` (`ChangeTaxRateAsync`, `ClearFreightTaxRateAsync`, `CreateTaxRateAsync`, `CreateProductWithScalesAsync`) |
| Helper `AssignProductTaxRateAsync` | `QuotationsApiHarness.ChangeTaxRateAsync` (SQL, «como lo haría su pantalla») |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED/GREEN literal; no inventar; la autoridad es el código (se corrigen README y
  `docs/integracion-cotizaciones-y-pedidos.md`); commits con `Session:`/`Co-Authored-By:`; sin migración (nada que revisar en
  un `Up`).
- `CLAUDE.md` § Convenciones: el mapeo de errores es central (`ApiExceptionHandler`); ningún código nuevo de error; los
  handlers ya revalidan tenant y permiso (sin cambio).
- `CLAUDE.md` § Gotchas: editar los `.cs` con la herramienta de edición (nunca `Set-Content`); subagente en worktree con rutas
  absolutas y `git status --short` también en el checkout principal; `dotnet build | tail` no sirve como verde.
- `CLAUDE.md` § Verificación y `CLAUDE.md` del workspace § Presupuesto de pruebas: el implementador corre unitarias y la
  integración filtrada por nombre (`--filter "FullyQualifiedName~CurrentTaxOnEdit"`), nunca el gate; una corrida de
  integración a la vez.
- `.claude/rules/quotations-pos-catalog.md`: «La regla de redondeo sólo baja al documento en
  `QuotationPricingRecalculation`/`OrderPricingRecalculation`; un camino nuevo que rehaga líneas sin pasar por ahí calcula
  con la regla guardada» — por eso el refresco usa `PriceRounding` del documento y corre después del recálculo en
  cotizaciones; en pedidos el recálculo posterior rehace con la tasa ya refrescada. «Un precio de venta se lee por
  `IPriceListPricing`»: este cambio no lee precios, sólo `TaxPercentage`. «Un pedido tiene datos propios»: editar un pedido
  edita `order_items`, nunca `quotation_items`.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica nueva va en `*.UnitTests`; un host con Postgres sólo para lo que toca
  la base (aquí, los criterios de aceptación de punta a punta con el adaptador real del catálogo); el harness de Quotations
  presta host (`sharedHost.StartTestAsync()`).
- `.claude/rules/sql-entre-modulos.md`: no aplica al código de producción (no hay SQL crudo nuevo entre módulos); el helper de
  prueba `AssignProductTaxRateAsync` escribe `catalog.products` por nombre, como `ChangeTaxRateAsync` ya escribe
  `catalog.tax_rates`.
- `atajos.md` del plugin (`qcode-dev-ai` 0.29.0): ver § 7.

## 5. Archivos

Producción:

- `src/Modules/Quotations/Modules.Quotations.Domain/QuotationItem.cs` — `RefreshProductTax`.
- `src/Modules/Quotations/Modules.Quotations.Domain/OrderItem.cs` — `RefreshProductTax`.
- `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs` — `FreightCarriesVat`, `RefreshTaxPercentages`; comentario de
  `QuotationItem.TaxPercentage`/`FreightTaxPercentage` que hoy dice «no sigue la tasa del producto si cambia».
- `src/Modules/Quotations/Modules.Quotations.Domain/Order.cs` — `FreightCarriesVat`, `RefreshTaxPercentages`.
- `src/Modules/Quotations/Modules.Quotations.Application/ShippingResolver.cs` — `CurrentFreightTaxPercentageAsync`;
  `FreightTaxPercentageAsync` la usa; comentario del paso 6.
- `src/Modules/Quotations/Modules.Quotations.Application/CurrentTaxRefresh.cs` (nuevo) — el refresco compartido.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationEditsApplication.cs` — llama al refresco antes de
  `TaxUnitRefresh`.
- `src/Modules/Quotations/Modules.Quotations.Application/AddQuotationItem.cs`, `UpdateQuotationItem.cs`,
  `BatchUpdateQuotationItems.cs`, `RemoveQuotationItem.cs` — reciben `ShippingResolver` y llaman al refresco.
- `src/Modules/Quotations/Modules.Quotations.Application/ChangeQuotationClient.cs` — recibe `IQuotationProductPricingLookup`
  y `ShippingResolver` y llama al refresco.
- `src/Modules/Quotations/Modules.Quotations.Application/SaveOrderEdits.cs` — llama al refresco junto a `TaxUnitRefresh` y lo
  suma a «nada cambió».
- `src/Modules/Quotations/Modules.Quotations.Application/PreviewOrderEdits.cs` — mismo punto que el guardado.
- `src/Modules/Quotations/Modules.Quotations.Application/AddOrderItems.cs` — recibe `ShippingResolver` y llama al refresco.

Documentación:

- `README.md` (§ envío, líneas ~2491-2492) — la tasa del envío y la de cada producto siguen a la vigente al editar un documento
  editable; un documento no editable conserva la foto.
- `docs/integracion-cotizaciones-y-pedidos.md` (línea ~131) — el comentario de `freightTaxPercentage`.

Pruebas:

- `tests/Modules/Quotations/Modules.Quotations.UnitTests/TaxPercentagesRefreshTests.cs` (nuevo) — dominio de cotización y
  pedido.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/CurrentTaxRefreshTests.cs` (nuevo) — lecturas y reglas del refresco.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ShippingResolverTests.cs` — casos de
  `CurrentFreightTaxPercentageAsync`; comentario de `SavingWithUnchangedFreightDoesNotRereadTheTaxRate`.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/CurrentTaxOnQuotationRoutesTests.cs` (nuevo) — rutas de una línea y
  cambio de cliente.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/CurrentTaxOnOrderRoutesTests.cs` (nuevo) — guardado de edición
  (pagadas, regalos, mayorista, «nada cambió») y agregar líneas.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/BatchUpdateQuotationItemsHandlerTests.cs` — constructor y conteo de
  lecturas (una más: la del refresco).
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrderStockEventsTests.cs`, `OrderProofBatchingTests.cs`,
  `SaveOrderEditsGiftTests.cs` y cualquier otra que construya los handlers tocados — sólo el parámetro nuevo.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/CurrentTaxOnEditApiTests.cs` (nuevo) — los cuatro criterios de
  punta a punta.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationsApiHarness.cs` — `AssignProductTaxRateAsync`.

## 6. Pasos

Cifras de referencia (fórmula de `VatIncludedLine`, dos decimales): línea de 120.000 COP con IVA incluido → al 19 % IVA
19.159,66 y base 100.840,34; al 20 % IVA 20.000 y base 100.000; al 5 % IVA 5.714,29. Envío cobrado de 12.000 → al 19 % IVA
1.915,97; al 20 % IVA 2.000. Retefuente 2,5 % sin base mínima → 2.521,01 sobre 100.840,34 y 2.500,00 sobre 100.000.

### Bloque 1 — Dominio, resolver y `CurrentTaxRefresh` (sin cablear)

1. **RED** `TaxPercentagesRefreshTests` (cotización COP, empresa CO con IVA, dos líneas de 120.000 al 19 % en variantes
   distintas):
   - `ARefreshMovesEveryLineToTheCurrentRate`: `RefreshTaxPercentages({v1: 20, v2: 20}, null, now)` devuelve `true`; cada línea
     `TaxPercentage` 20, `ProductTaxPercentage` 20, `TaxAmount` 20.000, `Subtotal` 100.000; `Total` sigue en 240.000; `Version`
     y `UpdatedBy` no cambian.
   - `ARefreshKeepsPriceDiscountAndQuantity`: línea de 2 × 120.000 con 10 % de descuento; tras refrescar a 20, `UnitPrice`,
     `Quantity`, `DiscountPercentage`, `DiscountOrigin` y `Subtotal + TaxAmount` son los de antes.
   - `ARefreshKeepsALineWhoseVariantIsMissing`: diccionario sin `v2` → `v2` sigue en 19 y 19.159,66.
   - `ACompanyWithoutVatKeepsZeroEffectiveTax`: empresa con `ChargesVat = false` → `TaxPercentage` 0, `ProductTaxPercentage` 20.
   - `AForeignCurrencyKeepsZeroEffectiveTax`: documento USD de empresa CO → `TaxPercentage` 0.
   - `ARefreshMovesTheChargedFreightToTheCurrentRate`: envío `Charged` 12.000 al 19 % (`FreightTaxAmount` 1.915,97);
     `RefreshTaxPercentages({}, 20, now)` → `FreightTaxPercentage` 20, `FreightTaxAmount` 2.000.
   - `WithoutTenantFreightRateTheStoredOneStays`: `freightTaxPercentage: null` → sigue en 19.
   - `AFreeFreightIsNotTouched`: envío `Free` → `FreightTaxPercentage` 0 aunque llegue 20.
   - `WithholdingsAreSettledOnTheNewBaseWithTheirFrozenPercentage`: retención del cliente Retefuente 2,5 % sin base mínima →
     `RetentionAmount` de 2.521,01 a 2.500,00; el porcentaje de la fila sigue en 2,5.
   - `ARefreshThatChangesNothingReturnsFalse`.
   - `AConvertedQuotationCannotBeRefreshed`: `quotation.quotation.not_editable`.
   - Pedido (`Order.CreateManual`, como en `TaxUnitRefreshTests.NewOrder`): `AnOrderRefreshMovesPaidLinesGiftsAndFreight`
     (una pagada, un regalo y envío cobrado → los tres al 20 %; el regalo sigue con total 0), `APreparedOrderCannotBeRefreshed`
     (`order.order.not_editable`), `AProjectOrderKeepsItsLine` (pedido de proyecto: la línea sigue en 19, devuelve `false`).
   RED: no compila (los métodos no existen); la evidencia es la salida del build.
   **GREEN**: `RefreshProductTax` en las dos entidades; `FreightCarriesVat` y `RefreshTaxPercentages` en los dos agregados.
2. **RED** en `ShippingResolverTests`: `TheCurrentFreightRateIsTheTenantPercentage` (tasa activa 19 → 19),
   `TheCurrentFreightRateIsNullWithoutAConfiguredRate` (`configureRate: false` → `null`),
   `TheCurrentFreightRateIsNullWhenTheRateIsInactive` (`IsActive: false` → `null`). `ChargedWithoutTaxRateIsRejected` sigue
   verde sin tocarla. **GREEN**: `CurrentFreightTaxPercentageAsync` y `FreightTaxPercentageAsync` como `?? throw`.
3. **RED** `CurrentTaxRefreshTests` (doble del puerto que cuenta lecturas, como `CountingPricingCatalog`; resolver armado como
   en `ShippingResolverTests`):
   - `OneCatalogReadCoversEveryLine`: cotización de tres líneas → una sola llamada `FindManyAsync` con las tres variantes; cero
     `FindVariantAsync`.
   - `AProductWithoutRateTakesZero`: `TaxPercentage: null` → la línea queda en 0.
   - `AVariantOfAnotherTenantIsIgnored`: la ref trae otro `TenantId` → la línea conserva su tasa.
   - `TheFreightRateIsNotReadWithoutChargedFreight`: sin envío, `StubQuotationTaxRateLookup(failIfCalled: true)` no se llama.
   - `TheFreightKeepsItsRateWhenTheTenantHasNoActiveOne`: envío cobrado al 19 %, sin tasa configurada → sigue en 19 y no lanza.
   - `AnEmptyDocumentDoesNotReadTheCatalog`.
   - `AProjectOrderReadsNothing`: con `UnreachablePricingLookup` → devuelve `false`.
   - `ReturnsTrueOnlyWhenSomethingChanged`.
   **GREEN**: `CurrentTaxRefresh.cs`.

### Bloque 2 — Cotizaciones

4. **RED** `CurrentTaxOnEditApiTests` (integración, cotización):
   - `EditingOnlyTheNotesOfAQuotationMovesEveryLineAndTheFreightToTheCurrentRate` (criterio 1): tasa «IVA 19», dos productos de
     120.000 con ella, empresa CO (`CreateCompanyWithBankAccountAsync`, que fija la tasa del envío de 19 %), envío `Charged`
     12.000; `ChangeTaxRateAsync` a 20 para la tasa de los productos y para la del envío (su id sale de
     `GET /quotations/settings`); `PUT` con las mismas líneas y el mismo envío y sólo `notes` distinto → 200; cada ítem
     `taxPercentage` 20 y `taxAmount` 20.000; `freightTaxAmount` 2.000; `total` igual al de antes (252.000).
   - `ThePreviewOfAQuotationEditGivesWhatTheSaveLeaves` (criterio 4): tras el cambio de tasa, el preview del mismo cuerpo y el
     guardado dan iguales `subtotal`, `taxAmount`, `freightTaxAmount`, `retentionAmount`, `netTotal`, `total` y `taxPercentage`
     de cada ítem.
   - `AProductReassignedToAnotherRateTakesItOnEdit` (criterio 3): tasas 19 y 5; `AssignProductTaxRateAsync(producto, iva5)`;
     guardado de sólo notas → el ítem queda en 5 y 5.714,29.
   - `AnUnchangedFreightSavesWithoutAnActiveFreightRate` (caso borde 2): `ClearFreightTaxRateAsync`; guardado de sólo notas → 200,
     la línea en 20 y el envío sigue en 19 (`freightTaxAmount` 1.915,97).
   RED: falla por aserción (las líneas siguen en 19). **GREEN**: llamada en `QuotationEditsApplication.ApplyAsync` antes de
   `TaxUnitRefresh`; helper `AssignProductTaxRateAsync` en el harness (verifica el nombre de la columna en la configuración EF
   de Catalog).
5. **RED** `CurrentTaxOnQuotationRoutesTests` (unitarias, dobles de `QuotationsTestDoubles`; cotización con dos líneas al 19 % y
   catálogo que dice 20):
   - `ChangingTheQuantityOfOneLineMovesTheOtherToo` (`UpdateQuotationItemHandler`).
   - `AddingALineMovesTheExistingOnes` (`AddQuotationItemHandler`).
   - `RemovingALineMovesTheRest` (`RemoveQuotationItemHandler`).
   - `ABatchMovesEveryLine` (`BatchUpdateQuotationItemsHandler`).
   - `ChangingTheClientMovesEveryLineAndTheFreight` (`ChangeQuotationClientHandler`, con envío cobrado y tasa del envío 20).
   RED: no compila (constructores sin `ShippingResolver`). **GREEN**: parámetro nuevo y llamada en los cinco handlers; en
   `BatchUpdateQuotationItemsHandlerTests` el conteo pasa de 2 a 3 lecturas y de 1 a 2 (la última, del refresco, con todas las
   líneas que quedan), con el comentario corregido.

### Bloque 3 — Pedidos y documentación

6. **RED** `CurrentTaxOnEditApiTests` (integración, pedido):
   - `EditingOnlyTheNotesOfAnEditableOrderMovesEveryLineAndTheFreightToTheCurrentRate` (criterio 2): pedido manual con los dos
     productos y envío cobrado; tasas a 20; `PUT /orders/{id}` con las mismas líneas y sólo `notes` → ítems al 20 % y
     `freightTaxAmount` 2.000; `total` igual.
   - `ThePreviewOfAnOrderEditGivesWhatTheSaveLeaves` (criterio 4).
   - `APreparedOrderKeepsItsRate` (criterio 2): pedido preparado (`PrepareOrder`); tasas a 20; el `PUT` responde 422
     `order.order.not_editable` y el `GET` sigue mostrando 19 en ítems y envío.
   RED: falla por aserción. **GREEN**: llamada en `SaveOrderEditsHandler` (con `taxesChanged` en «nada cambió») y en
   `PreviewOrderEditsHandler`, en el punto de `TaxUnitRefresh`.
7. **RED** `CurrentTaxOnOrderRoutesTests` (unitarias):
   - `SavingOnlyTheNotesMovesPaidLinesAndGifts` (`SaveOrderEditsHandler`).
   - `ASaveWhoseOnlyEffectIsTheCurrentRateIsPersisted`: cuerpo idéntico al pedido; el doble de unit of work registra el guardado.
   - `AWholesaleOrderTakesTheCurrentRateWithoutRepricing`: pedido mayorista (fixture de `WholesaleOrderEditsTests`); el precio
     unitario manual y la cantidad quedan, la tasa pasa a 20.
   - `AddingItemsMovesTheExistingLines` (`AddOrderItemsHandler`).
   RED: no compila (`AddOrderItemsHandler` sin `ShippingResolver`). **GREEN**: parámetro y llamada en `AddOrderItemsHandler`;
   constructores en `OrderStockEventsTests`, `OrderProofBatchingTests` y demás.
8. Documentación (sin prueba): comentario del paso 6 de `ShippingResolver` y de `SavingWithUnchangedFreightDoesNotRereadTheTaxRate`;
   `README.md` § envío; `docs/integracion-cotizaciones-y-pedidos.md`; comentario de `QuotationItem.TaxPercentage`.

Cobertura de criterios: 1 → paso 4; 2 → pasos 6 y 1 (`APreparedOrderCannotBeRefreshed`); 3 → paso 4; 4 → pasos 4 y 6.
Casos borde: variante inexistente → pasos 1 y 3; sin tasa de envío activa → pasos 1, 3 y 4.

## 7. Atajos prohibidos

- Leer la tasa línea por línea (`FindVariantAsync` en un bucle): una lectura agrupada por edición.
- Repetir la lógica en cada handler en vez de llamar a `CurrentTaxRefresh`; o duplicarla entre el paso 6 del resolver y el
  refresco.
- Atrapar `freight_tax_rate_missing` para el caso borde 2 en vez de usar `CurrentFreightTaxPercentageAsync`.
- Leer `catalog.tax_rates`/`catalog.products` con SQL desde Quotations o un puerto nuevo: el adaptador actual ya lo entrega.
- Subir `Version`, cambiar `UpdatedBy` o escribir historial/auditoría por el refresco.
- Tocar `UnitPrice`, descuento o cantidad, o volver a leer el precio del catálogo para rehacer la línea.
- Refrescar documentos no editables, la conversión, el PDF, la exportación o las ediciones de la integración.
- Pruebas tautológicas (esperado calculado con la misma fórmula): los esperados son los literales del § 6.
- Simular el agregado o `CurrentTaxRefresh` en las pruebas de handlers: sólo se simulan los puertos, como las vecinas.
- Silenciar avisos o usar `!`/casts para que compile.

## 8. Lo que queda al criterio del implementador

- Nombres de variables y orden interno de los métodos privados; si `RefreshTaxPercentages` arma el «cambió» comparando antes y
  después o marcando en el bucle.
- Si los dos `RefreshAsync` de `CurrentTaxRefresh` comparten un método privado para armar el diccionario.
- Cómo se arma en las pruebas la retención de 2,5 % sin base mínima, el pedido preparado y el pedido de proyecto (con los
  fixtures que ya existan).
- El texto exacto de los comentarios y de los dos documentos corregidos.
- Si el helper de prueba reasigna la tasa del producto por SQL o por el `PUT` de Catalog (como `RenameProductAsync`).
