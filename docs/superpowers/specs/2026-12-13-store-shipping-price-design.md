# Tienda: precio fijo del envío por moneda, en `cart/quote` y en el pedido

Tarjeta: Trello `bWtp1KYN` (<https://trello.com/c/bWtp1KYN>), «[backend] Tienda: precio fijo del envío por moneda, en
cart/quote y en el pedido». Rebanada 2 de 3. Rama: `feature/store-shipping-price` (desde `develop` `4511b07a3`, que ya trae la
rebanada 1: `docs/superpowers/specs/2026-12-13-store-payment-methods-design.md`). Contrato aprobado por el owner el 2026-12-13 (en
la tarjeta). Habilita <https://trello.com/c/eiLHe3Rl> y <https://trello.com/c/sAcIzVWN>. Migración: **aditiva** (una columna
nueva en `store.store_currencies`, con su `CHECK`, sin corte).

## 1. Qué y por qué

Pedido literal de la tarjeta:

> El tenant pone un precio fijo del envío a domicilio por cada moneda de la tienda (0 = gratis). El backend lo suma en
> `cart/quote` (nada se calcula en el navegador) y lo deja como flete del pedido con la tasa de IVA del flete del tenant.

Contrato aprobado (copia de la tarjeta):

- `GET`/`PUT /api/v1/tenants/{tenantId}/store/settings` (ya existe, cambia): `StoreCurrencyRequest.shippingPrice: decimal | null`
  (`null` o ausente conserva lo guardado; inicial 0); `StoreCurrencyDto.shippingPrice: decimal` siempre;
  `StoreSettingsDto.freightTaxRateConfigured: bool` (si el tenant tiene tasa de IVA del flete activa).
- `GET /api/v1/public/stores/{host}/` (ya existe, cambia): `PublicStoreDto.homeDelivery: { prices: [{ currency, price }] }`.
- `POST /api/v1/public/stores/{host}/cart/quote` (ya existe, cambia): `PublicCartRequest.deliveryMethod: string | null`
  (`HomeDelivery`, único valor; ausente = `HomeDelivery`); `PublicCartQuoteDto.shippingAmount: decimal` (el precio de la moneda
  del carrito) y `total` = lo de hoy + `shippingAmount`.
- `POST /api/v1/public/stores/{host}/order-requests` (ya existe, cambia): el pedido lleva el flete; el `total` del recibo lo
  incluye. Pedido: `ShippingDetails(CarrierId: null, CarrierName: null, ChargeMode: Charged, FreightAmount: precio,
  FreightTaxPercentage: tasa del tenant)`; con precio 0, `ChargeMode: Free`, `FreightAmount: 0`. Transportadora vacía: la elige
  el asesor.
- Errores: `422 store.settings.shipping_price_invalid` → `currencies[i].shippingPrice` (negativo, o con centavos en COP; misma
  regla que `ShippingDetails.Validated`); `422 store.settings.freight_tax_rate_missing` → `currencies[i].shippingPrice` (precio > 0
  sin tasa de IVA del flete activa, P17); `422 store.order.shipping_unavailable` (sin campo): la tasa se desactivó después de
  guardar; el pedido no se crea.
- No cambia: «Editar pedido» (el asesor sigue cambiando flete, modo y transportadora), la configuración de la tasa de IVA del
  flete, `paymentMethods` (rebanada 1).

Criterios de aceptación (de la tarjeta):

- **CA-1.** `PUT` con `shippingPrice` 12000 en COP guarda; con -1 o 12000.5 en COP responde 422 `shipping_price_invalid` en esa
  moneda.
- **CA-2.** Sin tasa de IVA del flete activa, `shippingPrice` > 0 responde 422 `freight_tax_rate_missing`; 0 guarda.
- **CA-3.** `cart/quote` devuelve `shippingAmount` de la moneda del carrito y el `total` lo incluye.
- **CA-4.** El pedido creado tiene flete `Charged` con ese valor y la tasa del tenant (o `Free` con 0), y el recibo trae el total
  con envío.
- **CA-5.** Con la tasa desactivada después de guardar, `order-requests` responde 422 `store.order.shipping_unavailable`.

Fuera de esta rebanada: métodos de pago (1, hecha); recoger en tienda, puntos de recogida y pago en tienda (3). El diseño deja
la puerta abierta (`StoreDeliveryMethod` extensible, flete `null` = sin envío), pero no los construye.

Prototipo: https://claude.ai/artifact/CkCPgp1sUfBUrfCBJCmPpx (mesas `1-checkout-envio` resumen, `4-configuracion-tienda` tarjeta
«Envío», `4e-error-sin-puntos`, `5-pedido-backoffice`)
Necesidad: https://trello.com/c/uKhvkAqo
Evidencia: API

Recorrido que cubre esta rebanada (de la tarjeta de la necesidad): en `1-checkout-envio` el resumen muestra envío y total que
calcula el backend (`cart/quote`); en `4-configuracion-tienda` la tarjeta «Envío» trae el precio fijo por moneda y el aviso del IVA
del flete (`freightTaxRateConfigured`); `4e-error-sin-puntos` marca «precio faltante o inválido» en su campo
(`currencies[i].shippingPrice`); `5-pedido-backoffice` muestra el flete con IVA y sin transportadora (ya lo pinta el detalle:
`OrdersDtos.cs` trae `ChargeMode`, `FreightAmount`, `FreightTaxPercentage`; no cambia).

## 2. Diseño

Términos de la tarjeta (mandan; `docs/glosario.md` todavía no los tiene):

- **Envío a domicilio** (`HomeDelivery`): método de envío en que el pedido va a la dirección del comprador y cobra el **Precio
  fijo del envío**. *nuevo*
- **Precio fijo del envío** (`shippingPrice`): valor por moneda de la tienda que suma el envío a domicilio, IVA incluido con la
  tasa de IVA del flete del tenant; 0 es envío gratis. *nuevo*

En código: `StoreDeliveryMethod.HomeDelivery` (enum de Store.Domain), `StoreCurrency.ShippingPrice` (decimal, columna
`store.store_currencies.shipping_price`), `StoreOrderFreight` (el flete que la tienda le entrega al motor de pedidos), y del lado
de Quotations el `ShippingDetails` que ya existe. «Empresa» del glosario es el tenant.

### Lo verificado en el código

- **El precio vive por moneda.** `StoreCurrency(string Currency, StoreBillingAccount BillingAccount)`
  (`src/Modules/Store/Modules.Store.Domain/StoreCurrency.cs`) es una colección owned en tabla propia `store.store_currencies`
  (`StoreDbContext.ConfigureCurrencies`), y `UpdateStoreSettingsHandler` la reemplaza entera en cada `PUT`. El precio va como
  propiedad del record: no hace falta tabla nueva, y `OnlineStore.StateKey()` y `Configure` lo comparan solos porque el
  `ToString` del record incluye todos sus campos. Hay **dos** lugares que rearman la moneda con `new StoreCurrency(...)` y
  perderían el precio: `OnlineStore.NormalizeCurrency` y `UpdateStoreSettingsHandler.ResolveCurrenciesAsync` (pasan a `with`).
- **La regla del flete ya existe en el dominio de Quotations:** `ShippingDetails.Validated`
  (`src/Modules/Quotations/Modules.Quotations.Domain/ShippingDetails.cs`) rechaza negativo y centavos en COP
  (`WholeAmountCurrency = "COP"`), y `ShippingRequestValidator` (`ShippingResolver.cs`) limita a dos decimales porque
  `freight_amount` es `numeric(14,2)`. Store no ve Quotations, así que la regla se repite en `OnlineStore` con un comentario que
  apunta a `ShippingDetails.Validated` (mismo criterio que `BuyerParityTests` con las copias de Buyers: la copia se nombra).
- **La tasa activa:** `ShippingResolver.FreightTaxPercentageAsync` lee `IQuotationSettingsStore.GetFreightTaxRateIdAsync` y
  `IQuotationTaxRateLookup.FindAsync`, y cuenta como faltante una tasa nula o inactiva (lanza `freight_tax_rate_missing`).
  `ShopifyShippingLookup.GetFreightTaxPercentageAsync` (Bootstrapper) repite esa regla devolviendo `int?`. Para no hacer una
  tercera copia, la regla «tasa activa o `null`» se extrae a un helper público de Quotations.Application que `ShippingResolver`
  reutiliza y que el adaptador nuevo de Store llama.
- **El flete entra al pedido por `Build`:** `Order.CreateFromStore` (`Order.cs:775`) pasa hoy `ShippingDetails.None`;
  `Build` corre `shipping.Validated(order.IsStorePickup, order.Currency, order.BillingAccount?.Country, "order.order")`, que además
  deja la tasa en 0 cuando el documento no discrimina IVA (`TaxCountries.ItemizesTaxIn`). `CreateExternal` (Shopify) ya recibe un
  `ShippingDetails` armado afuera sin pasar por `ShippingResolver` (D-F18: sin validar transportadora ni modos habilitados): el
  pedido de la tienda hace lo mismo. La transportadora es opcional (decisión 11 de `ShippingDetails`).
- **El total del pedido ya incluye el flete:** `DocumentTotals.Compute` suma `freight.Subtotal + freightTax`, y
  `FreightAmounts.For` pasa el valor por `VatIncludedLine.Compute` con la `PriceRounding` del tenant (`ChargedListPrice`): el
  valor cobrado puede no ser idéntico al escrito si el redondeo del tenant lo mueve. Por eso `shippingAmount` y `total` de
  `cart/quote` **salen del motor** (`Order.QuoteForStore` con el mismo flete) y no de sumar en Store: así el total de la
  cotización es el mismo que el del recibo. `Subtotal` y `TaxAmount` de la cotización siguen siendo sólo de productos (en el
  pedido, el flete vive en `FreightSubtotal`/`FreightTaxAmount`).
- **El recibo no cambia de forma:** `PublicOrderRequestReceiptDto.Total` es `StoreOrderCreated.Total` = `order.Total`, que ya
  trae el flete. El reintento por `clientRequestId` devuelve el total del pedido guardado.
- **El checkout no recibe `deliveryMethod`:** el contrato sólo lo agrega a `cart/quote`; en esta rebanada todo pedido de la
  tienda es envío a domicilio (`IsStorePickup: false` fijo en `StoreOrderGateway.CreateAsync`).
- **Persistencia:** `store.store_currencies` sólo la leen con SQL crudo fuera de Store `CompanyUsageChecker` (por
  `billing_company_id`) y el `DELETE` de `StoreTenantDataPurger`: la columna nueva no rompe lectores
  (`.claude/rules/sql-entre-modulos.md`). El fixture de integración crea la empresa por la API, y `CompanyDefaultTaxRates` le fija
  al tenant la tasa general de CO como tasa del flete: las pruebas arrancan **con** tasa activa.
- **Rollout:** durante el despliegue un pod viejo que guarde los ajustes reinserta las monedas sin la columna y la base pone 0
  (default): el precio de esa tienda vuelve a 0 hasta el siguiente guardado. No hay tiendas de clientes reales (P15 de la
  necesidad), así que no pide corte; el handoff lo anota.
- 11 pruebas de `StorePersistenceTests` ya fallan en `develop` («Company was not found in this tenant»): la ida y vuelta de la
  columna se prueba por la API (`StoreSettingsApiTests`), no en esa clase.

### Piezas por capa

**Store.Domain**

- `StoreCurrency(string Currency, StoreBillingAccount BillingAccount, decimal ShippingPrice = 0m)`; el constructor privado de EF
  pasa `0m`.
- `StoreDeliveryMethod` (enum nuevo): `HomeDelivery`. Viaja por nombre.
- `OnlineStore.ShippingPriceFor(string currency)` → `decimal?` (calco de `BillingAccountFor`: `null` si no la vende).
- `OnlineStore.ValidateShippingPrices(IReadOnlyList<StoreCurrency> currencies)` (estática y pura, como `ValidatePaymentMethods`):
  por cada moneda con precio negativo, con centavos en COP o con más de dos decimales, una clave `currencies[i].shippingPrice`;
  si hay alguna, `StoreDomainException(StoreErrorCodes.ShippingPriceInvalid, ..., fieldErrors)`. `Configure` la vuelve a correr
  sobre las monedas normalizadas (defensa, como `ValidatePaymentMethods`). Comentario: copia de `ShippingDetails.Validated` y del
  tope de `ShippingRequestValidator`.
- `OnlineStore.EnsureFreightTaxRateFor(IReadOnlyList<StoreCurrency> currencies, bool hasActiveFreightTaxRate)` (estática y pura):
  sin tasa activa, una clave `currencies[i].shippingPrice` por cada moneda con precio > 0 →
  `StoreErrorCodes.FreightTaxRateMissing`. Sin precios > 0 no lanza aunque no haya tasa.
- `NormalizeCurrency` conserva `ShippingPrice` (`entry with { Currency = ..., BillingAccount = ... }`).
- `StoreErrorCodes`: `ShippingPriceInvalid = "store.settings.shipping_price_invalid"`,
  `FreightTaxRateMissing = "store.settings.freight_tax_rate_missing"`, `ShippingUnavailable = "store.order.shipping_unavailable"`
  (literal del contrato, mismo prefijo `store.order.*` que `PaymentMethodUnavailable` de la rebanada 1).

**Store.Application**

- `StoreDtos.cs`: `StoreCurrencyRequest(string? Currency, StoreBillingAccountRequest? BillingAccount, decimal? ShippingPrice =
  null)` (comentario BFF: ausente conserva, por el backoffice desplegado, como `ShowPrices`); `StoreCurrencyDto(string Currency,
  StoreBillingAccountDto BillingAccount, decimal ShippingPrice)`; `StoreSettingsDto` suma `bool FreightTaxRateConfigured`
  (comentario BFF: la pantalla pinta el aviso del IVA del flete sin consultar Quotations).
- `IStoreFreightTaxRate` (puerto nuevo): `Task<int?> FindActivePercentageAsync(Guid tenantId, CancellationToken
  cancellationToken)` — el porcentaje de la tasa de IVA del flete del tenant si está activa; `null` sin tasa o inactiva.
- `UpdateStoreSettingsHandler`: arma cada entrada con su precio (`ShippingPrice ?? lo guardado de esa moneda ?? 0m`, buscando en
  `store.Currencies` por código sin distinguir mayúsculas, **después** de cargar la tienda y comprobar la versión);
  `OnlineStore.ValidateShippingPrices(entries)` entre las puras; si alguna entrada tiene precio > 0, consulta el puerto y llama
  `OnlineStore.EnsureFreightTaxRateFor(entries, rate is not null)` junto a `ValidatePaymentMethods`. `ResolveCurrenciesAsync`
  usa `entry with { BillingAccount = validated }`. `Snapshot["currencies"]` suma `:{ShippingPrice}` a cada moneda (sigue saliendo
  sólo el nombre del campo).
- `StoreSettingsComposer`: dependencia `IStoreFreightTaxRate`; llena `ShippingPrice` de cada moneda y
  `FreightTaxRateConfigured = await freightTaxRate.FindActivePercentageAsync(...) is not null`.
- `PublicStoreDtos.cs`: `PublicShippingPriceDto(string Currency, decimal Price)`, `PublicHomeDeliveryDto(IReadOnlyList<
  PublicShippingPriceDto> Prices)`; `PublicStoreDto` suma `PublicHomeDeliveryDto HomeDelivery` (comentario BFF: los precios de
  todas las monedas, en el orden guardado, para que el checkout pinte el envío de la moneda elegida sin otra llamada).
  `PublicCartRequest` suma `string? DeliveryMethod = null`; `PublicCartQuoteDto` suma `decimal ShippingAmount` (comentario BFF:
  el resumen lo muestra aparte; `Total` ya lo incluye).
- `GetPublicStoreHandler`: `HomeDelivery = new(store.Currencies.Select(c => new PublicShippingPriceDto(c.Currency,
  c.ShippingPrice)).ToList())`.
- `StoreDeliveryMethodNames.TryParse(string?, out StoreDeliveryMethod)` (internal, calco de `StorePaymentMethodNames`).
- `QuotePublicCartQuery(string Host, string? Currency, IReadOnlyList<PublicCartLineRequest> Lines, string? DeliveryMethod =
  null)`; `QuotePublicCartValidator`: `DeliveryMethod` nulo o un nombre de `StoreDeliveryMethod` (si no, `validation.failed` con
  ese campo).
- `QuotePublicCartHandler`: con `HomeDelivery` (único valor) pasa a `pricing.PriceAsync` el flete
  `new StoreOrderFreight(store.ShippingPriceFor(currency)!.Value, TaxPercentage: 0)` (comentario: el total no depende de la tasa
  porque el precio lleva el IVA adentro, y la cotización no muestra el IVA del flete; la tasa se resuelve al crear el pedido).
- `PublicCartPricing.PriceAsync` / `PriceWithOriginsAsync` suman `StoreOrderFreight? freight = null` y lo pasan a
  `orders.QuoteAsync`; el DTO toma `ShippingAmount` y `Total` de la vista del motor. Sin líneas vendibles (no se llama al motor)
  la cotización vuelve con `ShippingAmount = freight?.Amount ?? 0` y `Total = ShippingAmount` (literal del contrato: «`total` = lo
  de hoy + `shippingAmount`», y lo de hoy es 0). El checkout no pasa flete: sólo usa la cotización para saber si sigue.
- `IStoreOrders.cs`: `QuoteAsync(..., StoreOrderFreight? freight = null, ...)` (antes del `CancellationToken`, o como el
  implementador prefiera sin romper llamadores); `StoreQuoteView` suma `decimal ShippingAmount = 0m`; `StoreOrderDraft` suma
  `StoreOrderFreight? Freight = null` al final; `StoreOrderFreight(decimal Amount, int TaxPercentage)` (record nuevo: `null` =
  sin envío, que usará la recogida de la rebanada 3).
- `SubmitOrderRequestHandler` (dependencia nueva `IStoreFreightTaxRate`): `RequireFreightAsync(OnlineStore store, string currency,
  CancellationToken)` → `StoreOrderFreight`, llamado junto a la guarda defensiva de la cuenta (después de `FindExistingAsync`,
  del captcha y del tope; antes de preciar y de tocar al cliente): precio 0 → `new(0m, 0)` sin consultar la tasa; precio > 0 →
  la tasa del puerto, o `StoreDomainException(StoreErrorCodes.ShippingUnavailable, ...)` sin `fieldErrors` si es `null`. El
  borrador lleva `Freight`.

**Store.Infrastructure**

- `StoreDbContext.ConfigureCurrencies`: `currency.Property(value => value.ShippingPrice).HasColumnName("shipping_price")
  .HasPrecision(14, 2).HasDefaultValue(0m)` y el `CHECK` `CK_store_currencies_shipping_price` = `shipping_price >= 0` (los CHECK
  repiten lo que el dominio valida, comentario del archivo). Default igual al centinela del CLR: EF omite el 0 en el `INSERT` y la
  base pone 0, el mismo valor (no es el caso de `show_prices`).
- Migración `AddStoreShippingPrice` (`dotnet ef migrations add AddStoreShippingPrice --project
  src/Modules/Store/Modules.Store.Infrastructure --context StoreDbContext -o Persistence/Migrations`): `Up` = `AddColumn<decimal>`
  `shipping_price numeric(14,2) NOT NULL DEFAULT 0` en `store.store_currencies` + `AddCheckConstraint`; `Down` = `DropCheckConstraint`
  + `DropColumn`. Toda moneda existente queda en 0 (el valor inicial del contrato). Nada de `UPDATE`.

**Quotations**

- `FreightTaxRates.FindActivePercentageAsync(IQuotationSettingsStore settingsStore, IQuotationTaxRateLookup taxRates, Guid
  tenantId, CancellationToken cancellationToken)` → `Task<int?>` (static nueva en Quotations.Application): la regla de
  `ShippingResolver.FreightTaxPercentageAsync` sin lanzar. `FreightTaxPercentageAsync` pasa a usarla y lanza igual que hoy.
- `Order.CreateFromStore(..., PaymentMode paymentMode = PaymentMode.Prepaid, ShippingDetails? shipping = null)` →
  `Build(..., shipping ?? ShippingDetails.None, ...)`; el comentario deja de decir «sin envío».
- `Order.QuoteForStore(..., ShippingDetails? shipping = null)`, igual.
- `IStoreOrderGateway.cs`: `StoreOrderFreight(decimal Amount, int TaxPercentage)` (record nuevo); `StoreQuoteRequest` suma
  `StoreOrderFreight? Freight = null`; `StoreOrderDraft` suma `StoreOrderFreight? Freight = null`; `StoreQuote` suma
  `decimal FreightAmount = 0m` (= `order.FreightSubtotal + order.FreightTaxAmount` de la cotización en memoria).
  `StoreOrderGateway.ShippingFor(StoreOrderFreight? freight)` (privado, un solo lugar):
  `null` → `ShippingDetails.None`; `Amount == 0` → `new(null, null, FreightChargeMode.Free, 0m, 0)`; si no →
  `new(null, null, FreightChargeMode.Charged, Amount, TaxPercentage)`. Lo usan `QuoteAsync` y `CreateAsync`.

**Bootstrapper**

- `StoreFreightTaxRate(IQuotationSettingsStore settings, IQuotationTaxRateLookup taxRates) : IStoreFreightTaxRate` →
  `FreightTaxRates.FindActivePercentageAsync(...)`; registro en `StoreRegistration` junto a `IStoreBillingAccounts`.
- `StoreOrdersAdapter`: `QuoteAsync` pasa el flete a `StoreQuoteRequest` y devuelve `ShippingAmount = quote.FreightAmount`;
  `ToGatewayDraft` mapea `Freight` (alias como `StoreOrderPayment`, porque los dos módulos tienen un `StoreOrderFreight`). Los
  errores del motor siguen saliendo como `line_unavailable` (sin cambio).

### Alternativas descartadas

- **Sumar `shippingAmount` al `total` en Store** (camino corto): el motor pasa el flete por la `PriceRounding` del tenant, y el
  total de la cotización podría no ser el del recibo; además rompe «los totales salen siempre del motor» (`IStoreOrders`).
- **Resolver la tasa en el gateway de Quotations con `ShippingResolver.FreightTaxPercentageAsync`:** su
  `order.order.freight_tax_rate_missing` lo traduce `StoreOrdersAdapter` a `line_unavailable` (todo rechazo del motor), y
  distinguirlo obliga a filtrar por código en el adaptador; además Store necesita la misma lectura para los ajustes
  (`freightTaxRateConfigured`, P17). Un puerto de Store con su adaptador es el patrón de los otros datos de Quotations/Catalog.
- **Agregar el método a `IStoreOrders`:** el composer de ajustes y el handler de guardado quedarían atados al motor de pedidos
  (que abre un scope por llamada) para leer una configuración.
- **Copiar la regla de la tasa activa en el adaptador nuevo** (como `ShopifyShippingLookup`): sería la tercera copia; se extrae
  `FreightTaxRates`.
- **Tabla aparte para los precios de envío:** el precio es un dato de la moneda de la tienda y la colección ya se reemplaza
  entera; otra tabla duplicaría la clave `(tenant, moneda)`.
- **Validar el precio en `UpdateStoreSettingsValidator`:** daría `validation.failed` en vez del código del contrato y sin la regla
  de COP; la regla vive en el dominio, como `ValidateCurrencies`.
- **`deliveryMethod` en `order-requests`:** el contrato no lo pide en esta rebanada.

## 3. Código a imitar

| Pieza nueva | Imitar |
| --- | --- |
| `ValidateShippingPrices` / `EnsureFreightTaxRateFor` puras, con claves por posición | `OnlineStore.ValidatePaymentMethods` en `src/Modules/Store/Modules.Store.Domain/OnlineStore.cs` |
| `ShippingPriceFor` | `OnlineStore.BillingAccountFor` (mismo archivo) |
| Precio opcional que conserva lo guardado | `ShowPrices` en `src/Modules/Store/Modules.Store.Application/StoreDtos.cs` y `body.ShowPrices ?? store.ShowPrices` en `UpdateStoreSettings.cs` |
| `StoreDeliveryMethod` y `StoreDeliveryMethodNames.TryParse` | `StorePaymentMethod.cs` y `StorePaymentMethodNames` en `UpdateStoreSettings.cs` |
| Puerto `IStoreFreightTaxRate` + adaptador | `src/Modules/Store/Modules.Store.Application/IStoreBillingAccounts.cs` + `src/Bootstrapper/StoreBillingAccounts.cs`; la lectura, `src/Bootstrapper/ShopifyShippingLookup.cs` (`GetFreightTaxPercentageAsync`) |
| `FreightTaxRates.FindActivePercentageAsync` | `CarrierMapping.FreightTaxRateAsync` en `src/Modules/Quotations/Modules.Quotations.Application/CarriersDtos.cs` (static con los dos puertos) |
| Columna de dinero `numeric(14,2)` con default | `FreightAmount` en `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsDbContext.cs` (línea 369) |
| Migración aditiva de Store | `src/Modules/Store/Modules.Store.Infrastructure/Persistence/Migrations/20261213152951_AddStorePaymentMethods.cs` |
| Flete armado afuera y pasado al alta del pedido | `Order.CreateExternal(..., ShippingDetails shipping, ...)` en `Order.cs` y `ShopifyShippingResolver` |
| Parámetro opcional al final de `CreateFromStore` y de los borradores | `PaymentMode paymentMode` de la rebanada 1 en `Order.CreateFromStore` y `IStoreOrderGateway.StoreOrderDraft` |
| Evidencia de API | `tests/Shared/ApiEvidence.cs`; uso en `StoreSettingsApiTests.PutWithEvidenceAsync` y `PublicCatalogApiTests` (línea 90) |
| Quitar o desactivar la tasa del flete en una prueba | `QuotationsApiHarness.ClearFreightTaxRateAsync` (SQL); desactivar por la API de Catalog `POST /api/v1/tenants/{tenantId}/catalog/tax-rates/{id}/deactivate` (`TaxRateEndpoints.cs`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones: BFF (colección de tamaño fijo `homeDelivery.prices`, motivo escrito en el DTO); un 422 de dominio
  que marca campo lleva el mapa `errors` (`StoreDomainException` con `IHasFieldErrors`, ya hecho en la rebanada 1); ningún status
  armado a mano; Application no referencia EF.
- `CLAUDE.md` § Reglas duras: el `Up` de una migración nunca borra ni pisa datos (sólo `AddColumn` y `AddCheckConstraint`), y
  antes del merge se revisa el `Up` y se le informa al owner; TDD con RED y GREEN literales; no inventar; commits con `Session:` y
  `Co-Authored-By:`.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición (no `Set-Content`); `dotnet build ... | tail`
  esconde el exit code; rutas absolutas del worktree.
- `.claude/rules/build-y-despliegue.md`: expand/contract (esta migración sólo agrega; un pod viejo inserta con el default) y el
  comando `dotnet ef migrations add ... --context StoreDbContext -o Persistence/Migrations`.
- `.claude/rules/quotations-pos-catalog.md`: pedidos propios y contratos con Pipeline (el pedido de la tienda sigue por
  `KeyedOrderCommit`); un `INSERT` a mano en `quotations.orders` llena las columnas propias (ninguna prueba nueva lo hace).
- `.claude/rules/buyers-store.md`: `BuyerParityTests` no cambia (el precio no es dato de perfil); la nota del comprador sigue en
  `BuyerNotes`.
- `.claude/rules/companies.md`: `StoreUnitOfWork` toma el candado de `CompanyReferenceLock` por `Currencies[].BillingAccount`;
  el precio no agrega referencias.
- `.claude/rules/sql-entre-modulos.md`: columna nueva en `store.store_currencies`; `CompanyUsageChecker` sólo lee
  `billing_company_id`.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre mientras se itera, Kiri en Windows
  (`-e DOCKER_HOST=npipe://./pipe/kiri`), nunca dos corridas de integración a la vez.

## 5. Archivos

Producción:

- `src/Modules/Store/Modules.Store.Domain/StoreCurrency.cs`: `ShippingPrice`.
- `src/Modules/Store/Modules.Store.Domain/StoreDeliveryMethod.cs` (nuevo): enum de métodos de envío.
- `src/Modules/Store/Modules.Store.Domain/OnlineStore.cs`: `ShippingPriceFor`, `ValidateShippingPrices`, `EnsureFreightTaxRateFor`,
  `Configure` (defensa) y `NormalizeCurrency`.
- `src/Modules/Store/Modules.Store.Domain/StoreErrorCodes.cs`: tres códigos.
- `src/Modules/Store/Modules.Store.Application/StoreDtos.cs`: `shippingPrice` en request y DTO, `FreightTaxRateConfigured`.
- `src/Modules/Store/Modules.Store.Application/IStoreFreightTaxRate.cs` (nuevo): puerto de la tasa activa del flete.
- `src/Modules/Store/Modules.Store.Application/UpdateStoreSettings.cs`: precio por moneda, validaciones, `Snapshot`,
  `StoreDeliveryMethodNames`.
- `src/Modules/Store/Modules.Store.Application/StoreSettingsComposer.cs`: precio y `FreightTaxRateConfigured`.
- `src/Modules/Store/Modules.Store.Application/PublicStoreDtos.cs`: `HomeDelivery`, `DeliveryMethod`, `ShippingAmount`.
- `src/Modules/Store/Modules.Store.Application/GetPublicStore.cs`: llena `HomeDelivery`.
- `src/Modules/Store/Modules.Store.Application/QuotePublicCart.cs`: query, validador, handler y `PublicCartPricing` con flete.
- `src/Modules/Store/Modules.Store.Application/IStoreOrders.cs`: `StoreOrderFreight`, `QuoteAsync` con flete,
  `StoreQuoteView.ShippingAmount`, `StoreOrderDraft.Freight`.
- `src/Modules/Store/Modules.Store.Application/SubmitOrderRequest.cs`: `RequireFreightAsync` y borrador con flete.
- `src/Modules/Store/Modules.Store.Api/PublicStoreEndpoints.cs`: `QuoteCartAsync` pasa `request.DeliveryMethod`.
- `src/Modules/Store/Modules.Store.Infrastructure/Persistence/StoreDbContext.cs`: columna y `CHECK`.
- `src/Modules/Store/Modules.Store.Infrastructure/Persistence/Migrations/<ts>_AddStoreShippingPrice.cs` (+ `.Designer.cs`,
  `StoreDbContextModelSnapshot.cs`): migración aditiva.
- `src/Modules/Quotations/Modules.Quotations.Application/FreightTaxRates.cs` (nuevo): la tasa activa del flete o `null`.
- `src/Modules/Quotations/Modules.Quotations.Application/ShippingResolver.cs`: `FreightTaxPercentageAsync` usa `FreightTaxRates`.
- `src/Modules/Quotations/Modules.Quotations.Domain/Order.cs`: `CreateFromStore` y `QuoteForStore` con `shipping`.
- `src/Modules/Quotations/Modules.Quotations.Application/IStoreOrderGateway.cs`: `StoreOrderFreight`, request, borrador,
  `StoreQuote.FreightAmount`, `ShippingFor`.
- `src/Bootstrapper/StoreFreightTaxRate.cs` (nuevo): adaptador del puerto.
- `src/Bootstrapper/Registration/StoreRegistration.cs`: registro del adaptador.
- `src/Bootstrapper/StoreOrdersAdapter.cs`: flete en cotización y borrador.

Pruebas:

- `tests/Modules/Store/Modules.Store.UnitTests/OnlineStoreTests.cs`: reglas del precio, la tasa, `ShippingPriceFor`, `Configure`.
- `tests/Modules/Store/Modules.Store.UnitTests/StoreSettingsHandlerTests.cs` (+ `StoreSettingsTestDoubles.cs`: `FakeFreightTaxRate`,
  composer con el puerto): conservar el precio, tasa faltante, composer.
- `tests/Modules/Store/Modules.Store.UnitTests/SubmitOrderRequestHandlerTests.cs` (+ `CheckoutRig.cs`: `FakeFreightTaxRate`,
  `FakeOrders` guarda el flete del borrador y de la cotización): flete al borrador, gratis, 422, reintento.
- `tests/Modules/Store/Modules.Store.IntegrationTests/StoreSettingsApiTests.cs`: CA-1, CA-2 con evidencia.
- `tests/Modules/Store/Modules.Store.IntegrationTests/PublicCatalogApiTests.cs`: `homeDelivery` con evidencia.
- `tests/Modules/Store/Modules.Store.IntegrationTests/PublicCartQuoteApiTests.cs`: CA-3 con evidencia, `deliveryMethod`.
- `tests/Modules/Store/Modules.Store.IntegrationTests/PublicOrderRequestApiTests.cs`: CA-4, CA-5 con evidencia.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrderStoreFactoryTests.cs`: `CreateFromStore` y `QuoteForStore` con flete.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ShippingResolverTests.cs`: sin cambios de casos (debe seguir verde tras
  la extracción).
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/StoreOrderGatewayTests.cs`: el gateway guarda el flete y la
  cotización lo suma.
- `tests/Bootstrapper/Bootstrapper.UnitTests/StoreOrdersAdapterTests.cs`: el adaptador pasa el flete y devuelve `ShippingAmount`.
- `tests/Bootstrapper/Bootstrapper.UnitTests/StoreFreightTaxRateTests.cs` (nuevo): la tasa activa o `null`.

## 6. Pasos

Dos bloques, un implementador cada uno; cada tarea es un commit. RED de compilación con la salida del build; integración
filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`, Kiri). La evidencia la escribe cada prueba nombrada con
`ApiEvidence.WriteAsync("<archivo>.json", request, body, response)`, con los datos de seed de los fixtures (`StoreSettingsFixture`,
`PublicStoreFixture`), al contrato de `docs/evidencia.md` del plugin (`{ prueba, peticion: { metodo, ruta, cabeceras, cuerpo },
respuesta: { status, cabeceras, cuerpo } }` en `TestResults/evidencia/` de la raíz del worktree). En una `[Theory]`, la evidencia
se escribe sólo en el caso que se nombra.

Datos de las pruebas: la tienda del fixture vende COP (cuenta «Bancolombia» `A-COP-1`) y puede sumar EUR (`B-EUR-1`); el producto
`CAM-001` cuesta 50 000 COP y 12 EUR (precio de lista con IVA incluido). El tenant arranca con la tasa del flete que fija
`CompanyDefaultTaxRates` para CO: las pruebas leen su porcentaje de la base (`ScalarAsync`), no lo suponen.

### Bloque 1: ajustes de la tienda y `GET` público (CA-1, CA-2)

**Tarea 1.1: dominio del precio.** Primero, en `OnlineStoreTests`:

- `AShippingPriceIsValidatedLikeTheOrderFreight` (`[Theory]`): `("COP", -1)`, `("COP", 12000.5)` y `("EUR", 5.555)` lanzan
  `StoreDomainException` con `Code == "store.settings.shipping_price_invalid"`; `("COP", 0)`, `("COP", 12000)` y `("EUR", 5.5)`
  no lanzan.
- `AnInvalidShippingPriceNamesItsCurrencyPosition`: monedas `[COP 12000, EUR -1]` → `FieldErrors` exactamente
  `{"currencies[1].shippingPrice"}`.
- `APricedShippingWithoutAnActiveFreightTaxRateFails`: `EnsureFreightTaxRateFor([COP 12000, EUR 0], false)` →
  `store.settings.freight_tax_rate_missing` con `FieldErrors` exactamente `{"currencies[0].shippingPrice"}`;
  `EnsureFreightTaxRateFor([COP 0, EUR 0], false)` y `EnsureFreightTaxRateFor([COP 12000], true)` no lanzan.
- `ConfigureKeepsTheShippingPriceAndAChangeBumpsTheVersion`: `Configure` con COP 12000 deja `Currencies[0].ShippingPrice == 12000`
  y devuelve `true`; repetido devuelve `false`; con 15000 vuelve a `true`.
- `ShippingPriceForReadsTheCurrencyIgnoringCase`: `ShippingPriceFor("cop") == 12000`; `ShippingPriceFor("USD") == null`.

Cambio: `StoreCurrency.ShippingPrice`, `StoreDeliveryMethod`, `StoreErrorCodes` (tres códigos), `OnlineStore`
(`ShippingPriceFor`, `ValidateShippingPrices(IReadOnlyList<StoreCurrency> currencies)`,
`EnsureFreightTaxRateFor(IReadOnlyList<StoreCurrency> currencies, bool hasActiveFreightTaxRate)`, defensa en `Configure`,
`NormalizeCurrency` con `with`).

**Tarea 1.2: la tasa activa del flete, de Quotations a Store.** Primero:

- `StoreFreightTaxRateTests` (Bootstrapper.UnitTests, dobles de `IQuotationSettingsStore` y `IQuotationTaxRateLookup` como
  `ShopifyAdaptersTestDoubles.cs`): `WithoutAFreightRateItIsNull`, `AnInactiveRateIsNull`, `AnActiveRateGivesItsPercentage` (19).
- `ShippingResolverTests` existentes siguen verdes (la tasa faltante o inactiva sigue lanzando `freight_tax_rate_missing`).

Cambio: `FreightTaxRates.FindActivePercentageAsync(IQuotationSettingsStore settingsStore, IQuotationTaxRateLookup taxRates, Guid
tenantId, CancellationToken cancellationToken)`, `ShippingResolver.FreightTaxPercentageAsync` reutilizándola,
`IStoreFreightTaxRate`, `StoreFreightTaxRate` y su registro.

**Tarea 1.3: `PUT`/`GET` de los ajustes y persistencia.** Primero:

- `StoreSettingsHandlerTests.AnAbsentShippingPriceKeepsTheSavedOneAndANewCurrencyStartsAtZero`: tienda guardada con COP 12000;
  `PUT` con COP sin `shippingPrice` y EUR nuevo sin precio → respuesta COP 12000, EUR 0.
- `StoreSettingsHandlerTests.APricedShippingWithoutAnActiveRateIsRejectedBeforeSaving`: `FakeFreightTaxRate` devuelve `null`,
  `PUT` con COP 12000 → `freight_tax_rate_missing` y el fake de unidad de trabajo no guarda.
- `StoreSettingsHandlerTests.ZeroPricesSaveWithoutAnActiveRate`: mismo fake, COP 0 → guarda.
- `StoreSettingsHandlerTests.TheSettingsSayWhetherTheFreightTaxRateIsConfigured`: con el fake en 19, `FreightTaxRateConfigured`
  es `true`; en `null`, `false`.
- `StoreSettingsApiTests.ShippingPricesRoundTripAndAnAbsentPriceKeepsThem` (**CA-1**, válido): el `GET` de una tienda nunca
  guardada trae `freightTaxRateConfigured: true`; `PUT` con COP `shippingPrice: 12000` → 200 con `currencies[0].shippingPrice ==
  12000`; un `PUT` siguiente sin el campo lo conserva; el `GET` lo relee (la columna hace ida y vuelta). Evidencia (el primer
  `PUT`): `store_settings_shipping_price_saved.json`.
- `StoreSettingsApiTests.AnInvalidShippingPriceIs422InThatCurrency` (**CA-1**, `[Theory]` -1 y 12000.5 en COP) → 422
  `store.settings.shipping_price_invalid`, `errors` con la clave `currencies[0].shippingPrice`, y el `GET` sigue con lo anterior.
  Evidencia (12000.5): `store_settings_shipping_price_invalid.json`.
- `StoreSettingsApiTests.WithoutAnActiveFreightTaxRateAPricedShippingIs422AndZeroSaves` (**CA-2**): se quita la tasa del flete del
  tenant (SQL como `ClearFreightTaxRateAsync`); el `GET` trae `freightTaxRateConfigured: false`; `PUT` con COP 12000 → 422
  `store.settings.freight_tax_rate_missing`, `errors` con `currencies[0].shippingPrice`; `PUT` con 0 → 200. Evidencia (el 422):
  `store_settings_freight_tax_rate_missing.json`.

Cambio: `StoreDtos.cs`, `UpdateStoreSettingsHandler` (precio por moneda contra lo guardado tras la versión,
`ValidateShippingPrices`, puerto + `EnsureFreightTaxRateFor` sólo con algún precio > 0, `ResolveCurrenciesAsync` con `with`,
`Snapshot`), `StoreSettingsComposer` (puerto y precio), `StoreDbContext` (columna `numeric(14,2)` default 0 y `CHECK`) y la
migración `AddStoreShippingPrice` (revisar que el `Up` sólo tenga el `AddColumn` y el `AddCheckConstraint`).

**Tarea 1.4: `GET` público.** Primero `PublicCatalogApiTests.ThePublicStoreListsTheHomeDeliveryPricePerCurrency`: tienda abierta
con COP 12000 y EUR 5.5 → `homeDelivery.prices == [{ currency: "COP", price: 12000 }, { currency: "EUR", price: 5.5 }]` en el
orden guardado; con los valores iniciales, `[{ "COP", 0 }]`. Evidencia (el primero): `public_store_home_delivery_prices.json`.
Cambio: `PublicShippingPriceDto`, `PublicHomeDeliveryDto`, `PublicStoreDto.HomeDelivery` y `GetPublicStoreHandler`.

Al cerrar el bloque: clases completas `StoreSettingsApiTests` y `PublicCatalogApiTests`, las unitarias de Store, Quotations
(`ShippingResolverTests`) y `Bootstrapper.UnitTests`.

### Bloque 2: `cart/quote` y el pedido (CA-3, CA-4, CA-5)

**Tarea 2.1: Quotations recibe el flete de la tienda.** Primero:

- `OrderStoreFactoryTests.CreateFromStoreWithAChargedFreightAddsItToTheTotal`: COP, empresa de CO, `ShippingDetails(null, null,
  Charged, 12000, 19)` → `FreightChargeMode == Charged`, `FreightAmount == 12000`, `FreightTaxPercentage == 19`, `CarrierId ==
  null`, `FreightTaxAmount > 0` y `Total == lo que da el mismo pedido sin flete + 12000` (dos pedidos, no la fórmula).
- `OrderStoreFactoryTests.CreateFromStoreWithAFreeFreightIsFreeWithZero`: `Free`, 0 → `Free`, `FreightAmount == 0`, mismo total
  que sin flete.
- `OrderStoreFactoryTests.CreateFromStoreWithoutShippingHasNone`: sin el argumento → `ShippingDetails == ShippingDetails.None`.
- `OrderStoreFactoryTests.QuoteForStoreWithAFreightAddsItToTheTotal`: `QuoteForStore(..., shipping: Charged 12000, 0)` → `Total ==`
  el de sin flete `+ 12000`.
- `StoreOrderGatewayTests.CreateSavesTheStoreFreightWithoutCarrier` (integración Quotations): borrador con
  `Freight = new(12000, 19)` → el pedido releído tiene `Charged`, 12000, 19, sin transportadora, y `StoreOrderResult.Total`
  incluye los 12000; con `new(0, 0)` → `Free`, 0.
- `StoreOrderGatewayTests.TheQuoteAddsTheFreight`: `QuoteAsync` con `Freight = new(12000, 0)` → `FreightAmount == 12000` y
  `Total ==` la cotización sin flete `+ 12000`.

Cambio: `Order.CreateFromStore(..., PaymentMode paymentMode = PaymentMode.Prepaid, ShippingDetails? shipping = null)`,
`Order.QuoteForStore(..., ShippingDetails? shipping = null)`, `StoreOrderFreight`, `StoreQuoteRequest.Freight`,
`StoreOrderDraft.Freight`, `StoreQuote.FreightAmount`, `StoreOrderGateway.ShippingFor(StoreOrderFreight? freight)` en `QuoteAsync`
y `CreateAsync`.

**Tarea 2.2: `cart/quote` suma el envío.** Primero:

- `StoreOrdersAdapterTests.TheQuoteHandsTheFreightToTheGatewayAndReturnsTheShippingAmount`: `QuoteAsync(..., freight: new(12000,
  0))` llega al gateway con ese flete y la vista trae `ShippingAmount` del `FreightAmount` del gateway.
- `PublicCartQuoteApiTests.TheQuoteAddsTheShippingPriceOfTheCartCurrency` (**CA-3**): tienda con COP 12000 y EUR 5.5; un
  `CAM-001` en COP → `shippingAmount == 12000` y `total == 62000`; en EUR → `shippingAmount == 5.5` y `total == 17.5`; con
  precio 0, `shippingAmount == 0` y `total == 50000`. Evidencia (el de COP): `cart_quote_includes_shipping_amount.json`.
- `PublicCartQuoteApiTests.AnAbsentDeliveryMethodIsHomeDeliveryAndAnUnknownOneIs422`: sin `deliveryMethod` y con
  `"HomeDelivery"` dan el mismo `shippingAmount`; con `"StorePickup"` → 422 `validation.failed` con el campo `DeliveryMethod`.
- `PublicCartQuoteApiTests.ACartWithNoSellableLineStillShowsTheShipping`: todas las líneas no disponibles → `lines` vacío,
  `shippingAmount == 12000`, `total == 12000`.

Cambio: `PublicCartRequest.DeliveryMethod`, `QuotePublicCartQuery.DeliveryMethod`, `QuotePublicCartValidator`,
`StoreDeliveryMethodNames`, `QuotePublicCartHandler`, `PublicCartPricing` (flete opcional), `PublicCartQuoteDto.ShippingAmount`,
`IStoreOrders.QuoteAsync` con flete, `StoreQuoteView.ShippingAmount`, `StoreOrdersAdapter.QuoteAsync` y `PublicStoreEndpoints`.

**Tarea 2.3: el pedido lleva el flete.** Primero:

- `StoreOrdersAdapterTests.CreateHandsTheFreightToTheGateway`: un borrador de Store con `Freight = new(12000, 19)` llega al
  gateway con el mismo flete; sin flete, `null`.
- `SubmitOrderRequestHandlerTests` (con `CheckoutRig`):
  - `AHomeDeliveryOrderCarriesTheShippingPriceAndTheTenantRate`: tienda COP 12000, `FakeFreightTaxRate` en 19 → el borrador que
    recibe `FakeOrders` trae `Freight == new(12000, 19)`.
  - `AZeroShippingPriceGoesFreeWithoutAskingTheRate`: precio 0 y el fake en `null` → se crea el pedido con `Freight == new(0, 0)`.
  - `WithoutAnActiveRateAPricedShippingIs422AndWritesNothing`: precio 12000 y el fake en `null` →
    `store.order.shipping_unavailable` sin `FieldErrors`, sin pedido, sin cliente creado ni consentimiento.
  - `ARetryReturnsTheExistingOrderEvenIfTheRateIsGone`: `FindExistingAsync` devuelve un pedido y el fake en `null` → recibo, sin 422.
- `PublicOrderRequestApiTests` (integración):
  - `AHomeDeliveryOrderCarriesTheChargedFreightAndTheReceiptTotalIncludesIt` (**CA-4**): tienda COP 12000; 201; el pedido cargado
    (`LoadOrderAsync`) tiene `FreightChargeMode.Charged`, `FreightAmount == 12000`, `FreightTaxPercentage ==` el de la tasa del
    flete del tenant, `CarrierId == null`; `total` del recibo `== 62000 == order.Total`. Evidencia:
    `order_request_charged_freight_receipt.json`.
  - `AZeroShippingPriceOrderIsFree` (**CA-4**): precio 0 → `Free`, 0, `total == 50000`.
  - `ADeactivatedFreightTaxRateIs422ShippingUnavailableAndWritesNothing` (**CA-5**): se guarda COP 12000 con la tasa activa, se
    desactiva la tasa por la API de Catalog (`POST .../catalog/tax-rates/{id}/deactivate`, id leído de
    `quotations.tenant_quotation_settings`) y se envía el pedido → 422 `store.order.shipping_unavailable`, sin `errors`, y
    `OrderRowsAsync` y `CustomerRowsAsync` no cambian. Evidencia: `order_request_shipping_unavailable.json`.

Cambio: `StoreOrderFreight` en el borrador de Store, `IStoreFreightTaxRate` en `SubmitOrderRequestHandler`,
`RequireFreightAsync(OnlineStore store, string currency, CancellationToken cancellationToken)`, `StoreOrdersAdapter.ToGatewayDraft`.

Al cerrar el bloque: clases completas `PublicCartQuoteApiTests`, `PublicOrderRequestApiTests`, `StoreOrderGatewayTests`
(integración Quotations), y las unitarias de Store, Quotations y `Bootstrapper.UnitTests` (incluida `BuyerParityTests`).

Cobertura: CA-1 → 1.1/1.3; CA-2 → 1.1/1.3; CA-3 → 2.1/2.2; CA-4 → 2.1/2.3; CA-5 → 2.3. Evidencia esperada (7):
`store_settings_shipping_price_saved.json`, `store_settings_shipping_price_invalid.json`,
`store_settings_freight_tax_rate_missing.json`, `public_store_home_delivery_prices.json`,
`cart_quote_includes_shipping_amount.json`, `order_request_charged_freight_receipt.json`,
`order_request_shipping_unavailable.json`.

## 7. Atajos prohibidos

- Sumar `shippingAmount` al `total` en Store en vez de pedirle el total al motor (`Order.QuoteForStore` con el flete).
- Validar el precio sólo en el handler o en el validador de FluentValidation: la regla vive en `OnlineStore.ValidateShippingPrices`
  y `Configure` la repite.
- Armar el 422 con su campo a mano en el handler o en el endpoint, en vez de `StoreDomainException` con `fieldErrors`.
- Copiar otra vez la regla «tasa activa» en el adaptador nuevo: se usa `FreightTaxRates`.
- Leer la tasa con SQL crudo desde Store, o referenciar Quotations desde Store.Application.
- Armar `ShippingDetails` (modo `Charged`/`Free`) en Store o en el adaptador: sólo `StoreOrderGateway.ShippingFor`.
- Filtrar en `StoreOrdersAdapter` por código de Quotations para sacar `shipping_unavailable`: el 422 lo lanza Store antes de crear.
- Rearmar `StoreCurrency` con `new` sin el precio (lo pierde en silencio): `with`.
- Un `Up` con `UPDATE`, `DELETE` o `DROP`.
- Agregar la prueba de la columna a `StorePersistenceTests` (ya falla en `develop` por otro motivo) en vez de la ida y vuelta por
  la API.
- Dobles de clases propias en las pruebas de integración (sólo el captcha y lo que ya simulan los fixtures); quitar o desactivar
  la tasa con otro camino que el SQL de `ClearFreightTaxRateAsync` o la API de Catalog.
- Evidencia tomada a mano, o datos reales en un `.json`: sólo seed, y sólo lo que dejan las pruebas nombradas.

## 8. Lo que queda al criterio del implementador

- El orden de los parámetros nuevos en los records posicionales y en `QuoteAsync`, manteniendo valores por defecto donde un `new`
  o una llamada existente dejaría de compilar, y el alias del `StoreOrderFreight` de cada módulo en el adaptador.
- Los textos de los mensajes de los tres errores (en español, tuteando, sin el valor enviado).
- Si `ShippingFor` queda privado en el gateway o como fábrica estática pública de Quotations.Application (nunca en Domain si
  necesita `StoreOrderFreight`).
- Cómo obtiene cada prueba de integración el `HttpRequestMessage` para `ApiEvidence` (helper local o del fixture) y cómo lee el id
  y el porcentaje de la tasa del flete (`ScalarAsync`).
- Notas para el cierre (no son desviaciones, se mencionan en el comentario de cierre y en el handoff): `shipping_price_invalid`
  también rechaza más de dos decimales fuera de COP (tope de `numeric(14,2)`, precedente `ShippingRequestValidator`); un
  `deliveryMethod` desconocido es `422 validation.failed` (código existente) con el campo `DeliveryMethod`; `freight_tax_rate_missing`
  aplica a cualquier moneda con precio > 0, aunque en una moneda que no discrimina IVA el pedido guarde la tasa en 0
  (`ShippingDetails.Validated`), porque P17 lo pide así; con excedente de IVA del cliente (`BillingVatSurplus`) el total del pedido
  descuenta el IVA del flete y de las líneas, igual que hoy con las líneas, así que puede quedar por debajo de la cotización;
  durante el rollout un pod viejo puede devolver un precio a 0 al guardar. El glosario (`docs/glosario.md`) suma los dos términos
  en el commit `docs:` del cierre en `develop`, como en la rebanada 1.
