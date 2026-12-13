# Tienda: métodos de pago en los ajustes y en el checkout (contra entrega y transferencia)

Tarjeta: Trello `qTZ99K0I` (<https://trello.com/c/qTZ99K0I>), «[backend] Tienda: métodos de pago en ajustes y en el checkout
(contra entrega y transferencia)». Rebanada 1 de 3. Rama: `feature/store-payment-methods` (desde `develop` `28fba6ddf`).
Contrato aprobado por el owner el 2026-12-13 (en la tarjeta). Habilita `[frontend]` <https://trello.com/c/02ZwOEch> y
storefront <https://trello.com/c/OXFuTMIG>. Migración: **aditiva** (dos columnas nuevas en `store.stores`, sin corte).

## 1. Qué y por qué

Pedido literal de la tarjeta:

> Hoy el comprador de la tienda no elige cómo paga y el pedido llega sin decirlo. El tenant prende métodos de pago (contra
> entrega y transferencia) en los ajustes de la tienda, el checkout manda el elegido y el pedido queda con él. Con
> transferencia, el recibo trae la cuenta para pagar.

Contrato aprobado (copia de la tarjeta):

- `GET/PUT /api/v1/tenants/{tenantId}/store/settings` (`store.settings.manage`, `If-Match`): agrega `paymentMethods`.
  `StoreSettingsRequest.paymentMethods: { cashOnDelivery: bool, transfer: bool } | null`; ausente o `null` conserva lo
  guardado (mismo patrón que `ShowPrices`). `StoreSettingsDto.paymentMethods` viaja siempre. Valor inicial: `cashOnDelivery
  true`, `transfer false`.
- `GET /api/v1/public/stores/{host}/`: agrega `PublicStoreDto.paymentMethods: string[]` con los prendidos, de
  `CashOnDelivery | Transfer`.
- `POST /api/v1/public/stores/{host}/order-requests`: `PublicOrderRequestBody.paymentMethod: string`, obligatorio,
  `CashOnDelivery | Transfer`. `CashOnDelivery` deja el pedido con `PaymentMode = CashOnDelivery`; `Transfer` con `Prepaid` y
  `Order.PaymentMethod = "Transferencia"` (P18 de la necesidad). El recibo (`PublicOrderRequestReceiptDto`) suma
  `paymentMethod: string` (el usado) y `transfer: { bankName, accountNumber, holderName, amount: decimal, currency } | null`:
  `null` salvo con `Transfer`; banco y cuenta de `StoreCurrency.BillingAccount` de la moneda del pedido, titular = nombre de la
  empresa de esa cuenta, `amount` = total del pedido.
- Detalle del pedido en la cuenta del comprador (el que hoy trae `isStorePickup`): agrega `paymentMethodLabel: string | null`:
  «Contra entrega» si `PaymentMode = CashOnDelivery`, si no `Order.PaymentMethod`; `null` sin ninguno (pedidos viejos).
- Errores: `422 store.settings.payment_method_required` → `paymentMethods`; `422 store.settings.transfer_account_missing` →
  `currencies[i].billingAccount`; `422 store.order.payment_method_unavailable` → `paymentMethod` (ausente, desconocido o
  apagado).
- No cambia: «Editar pedido» (el asesor sigue editando `PaymentMode` y `PaymentMethod`), `IsStorePickup` (sigue `false`), el
  flete (sin flete), «Contacto» de la tienda.

Criterios de aceptación:

- **CA-1.** Con `transfer: true` y una moneda sin banco o número, el `PUT` responde `422 store.settings.transfer_account_missing`
  con la clave de esa moneda (`errors["currencies[i].billingAccount"]`).
- **CA-2.** Con los dos métodos apagados, el `PUT` responde `422 store.settings.payment_method_required` (`errors.paymentMethods`).
- **CA-3.** El `GET` público lista sólo los métodos prendidos.
- **CA-4.** Un pedido con `CashOnDelivery` queda con `PaymentMode = CashOnDelivery`; con `Transfer`, `Prepaid` y
  `PaymentMethod = "Transferencia"`, y el recibo trae `transfer` con banco, cuenta, titular y total.
- **CA-5.** Un `paymentMethod` apagado o ausente responde `422 store.order.payment_method_unavailable`.
- **CA-6** (lo exige el contrato). El detalle del pedido del comprador trae `paymentMethodLabel`: «Contra entrega»,
  «Transferencia» o `null` en un pedido sin medio.

Fuera de esta rebanada: precio fijo del envío y `cart/quote`; recoger en tienda, pago en tienda y puntos de recogida
(rebanadas 2 y 3). El diseño no les cierra la puerta (enum de métodos extensible, `IsStorePickup` ya frena la contraentrega en
el dominio), pero no las construye.

Prototipo: https://claude.ai/artifact/CkCPgp1sUfBUrfCBJCmPpx (mesas `1-checkout-envio`, `3-confirmacion-transferencia`,
`4-configuracion-tienda` tarjeta «Pago», `4e-error-sin-puntos`, `5-pedido-backoffice`)
Necesidad: https://trello.com/c/uKhvkAqo
Evidencia: API

## 2. Diseño

Términos vigentes (de la tarjeta; el glosario `docs/glosario.md` no los tiene todavía y mandan éstos):

- **Método de pago:** cómo paga el comprador un pedido de la tienda: Contra entrega, Transferencia o Pago en tienda. *nuevo*
- **Contra entrega** (`CashOnDelivery`): método de pago en que se paga al recibir; sólo con envío a domicilio. Es un método de
  pago, no de envío. *nuevo*
- **Transferencia** (`Transfer`): método de pago en que el comprador paga a la cuenta de la moneda del pedido
  (`StoreCurrency.BillingAccount`). *nuevo*

En código: `StorePaymentMethod` (enum, el método que elige el comprador) y `StorePaymentMethods` (los métodos que el tenant
prende en la tienda). «Pago en tienda» no entra al enum en esta rebanada: llega con la 2/3 como un valor más.

### Lo verificado en el código

- `order-requests` **siempre crea un pedido, nunca una cotización**: `SubmitOrderRequestHandler` → `IStoreOrders.CreateAsync`
  (`src/Modules/Store/Modules.Store.Application/IStoreOrders.cs`) → `StoreOrdersAdapter` (`src/Bootstrapper/StoreOrdersAdapter.cs`,
  scope propio) → `IStoreOrderGateway.CreateAsync` (`src/Modules/Quotations/Modules.Quotations.Application/IStoreOrderGateway.cs`)
  → `Order.CreateFromStore` (`Modules.Quotations.Domain/Order.cs:775`). Hoy el gateway arma `OrderHeader` con
  `PaymentMethod: null` (4.º argumento) y `CreateFromStore` llama a `Build` sin `paymentMode`, así que todo pedido de la tienda
  nace `Prepaid` y sin medio. Los pedidos de la tienda no se aprueban (sólo `ApproveWholesale` existe) y el detalle del
  backoffice ya muestra `PaymentMode` y `PaymentMethod` (`OrdersDtos.cs`): la mesa `5-pedido-backoffice` no pide cambio.
- **Guardas de la contraentrega:** `Build` (`Order.cs:896-903`) aplica al nacer las mismas reglas que `SetPaymentMode` /
  `EnsureCashOnDeliveryCanBeTurnedOn`: con `IsStorePickup` lanza `order.order.shipping_not_allowed_on_pickup`, y
  `EnsureCashOnDeliveryIsPending` exige `PaymentPending` sin comprobantes. `CreateFromStore` nace `PaymentPending`, sin
  comprobantes y con `IsStorePickup: false`: pasar `paymentMode` a `Build` basta y no hace falta guarda nueva. Cuando la rebanada
  2 traiga recoger en tienda, el dominio ya rechaza contra entrega + recogida.
- **Idempotencia por `clientRequestId`:** el reintento sale por `orders.FindExistingAsync` antes del captcha y arma el recibo con
  `Receipt(StoreOrderCreated)` (`SubmitOrderRequest.cs:235-238, 608-609`), y la carrera de la clave por `order.AlreadyExisted`
  (línea 317). Hoy `StoreOrderCreated` no trae nada del pago: el recibo del reintento no podría decir el método ni la cuenta.
- **Paridad Store/Buyers:** `BuyerParityTests` (`tests/Bootstrapper/Bootstrapper.UnitTests/BuyerParityTests.cs`) arma
  `PublicOrderRequestBody` posicionalmente y compara `PublicOrderRequestBodyValidator` contra `BuyerProfileValidator` sólo en
  facturación, envío y contraseña. `paymentMethod` no es dato de perfil ni pasa por el validador (ver abajo): la paridad no
  cambia, y el campo va al final con valor por defecto para que el `new` posicional siga compilando.
- `StoreDomainException` **no** implementa `IHasFieldErrors` (`BuildingBlocks.Domain/IHasFieldErrors.cs`); los tres códigos
  nuevos marcan campo, así que se le agrega como en `HrDomainException` / `CatalogDomainException`.
- Nadie lee `store.stores` con SQL crudo fuera de Store salvo el `DELETE` de `StoreTenantDataPurger`: dos columnas nuevas no
  rompen lectores (`.claude/rules/sql-entre-modulos.md`).

### Piezas por capa

**Store.Domain**

- `StorePaymentMethod` (enum nuevo): `CashOnDelivery`, `Transfer`. Viaja por nombre.
- `StorePaymentMethods` (record nuevo, value object owned como `StoreContact`): `(bool CashOnDelivery, bool Transfer)`, con
  `static Default = new(true, false)`, `IReadOnlyList<StorePaymentMethod> Enabled()` (orden fijo del enum) y
  `bool Accepts(StorePaymentMethod method)`.
- `OnlineStore.PaymentMethods { get; private set; }`: `CreateEmpty` lo deja en `Default`; `Configure` lo asigna desde
  `StoreSettingsInput.PaymentMethods` y lo suma a `StateKey()`.
- `OnlineStore.ValidatePaymentMethods(StorePaymentMethods methods, IReadOnlyList<StoreCurrency> currencies)` (estática y pura,
  como `ValidateCurrencies`): ninguno prendido → `StoreErrorCodes.PaymentMethodRequired` con `errors.paymentMethods`;
  `Transfer` prendido y monedas sin banco o sin número → `StoreErrorCodes.TransferAccountMissing` con una clave
  `currencies[i].billingAccount` **por cada** moneda que falte, `i` en el orden de la lista. `Configure` la vuelve a correr sobre
  las monedas normalizadas (defensa, igual que `ValidateCurrencies`).
- `StoreOrderPaymentTerms` (static nueva): la traducción entre el método de la tienda y los datos del pedido, en un solo lugar.
  `const string TransferOrderPaymentMethod = "Transferencia"`; `(bool CashOnDelivery, string? PaymentMethod) For(StorePaymentMethod)`;
  `bool TryRecognize(bool cashOnDelivery, string? paymentMethod, out StorePaymentMethod method)` (contra entrega gana; si no,
  `Transfer` sólo con el texto exacto).
- `StoreErrorCodes`: `PaymentMethodRequired = "store.settings.payment_method_required"`,
  `TransferAccountMissing = "store.settings.transfer_account_missing"`,
  `PaymentMethodUnavailable = "store.order.payment_method_unavailable"` (literal del contrato aprobado; ver § 8 sobre el prefijo).
- `StoreDomainException : DomainException, IHasFieldErrors`, con `fieldErrors` opcional en el constructor de `(code, message)`
  y conservando el de `innerException`.

**Store.Application**

- `StoreDtos.cs`: `StorePaymentMethodsRequest(bool? CashOnDelivery, bool? Transfer)`; `StoreSettingsRequest` suma
  `StorePaymentMethodsRequest? PaymentMethods = null` al final (comentario BFF: ausente conserva, como `ShowPrices`, por el
  backoffice desplegado); `StorePaymentMethodsDto(bool CashOnDelivery, bool Transfer)` y `StoreSettingsDto.PaymentMethods`
  (siempre, comentario BFF).
- `UpdateStoreSettingsValidator`: con `paymentMethods` presente, `cashOnDelivery` y `transfer` no nulos → `validation.failed`
  con `paymentMethods.cashOnDelivery` / `paymentMethods.transfer` (regla del archivo: un campo ausente es 422 de forma, no 400).
- `UpdateStoreSettingsHandler`: tras la comprobación de versión resuelve `body.PaymentMethods` contra `store.PaymentMethods`
  (ausente conserva), llama `OnlineStore.ValidatePaymentMethods(paymentMethods, entries)` y lo pasa en `StoreSettingsInput`.
  `Snapshot` suma `["paymentMethods"]` (sólo el nombre del campo viaja a auditoría).
- `StoreSettingsComposer` llena `PaymentMethods`; `GetPublicStoreHandler` llena `PublicStoreDto.PaymentMethods` con
  `store.PaymentMethods.Enabled()` por nombre.
- `StorePaymentMethodNames.TryParse(string?, out StorePaymentMethod)` (internal, calco de `StorePricingModeNames`: rechaza
  dígitos y valores no definidos).
- `PublicOrderRequestBody` suma `string? PaymentMethod = null` al final. **No** entra al validador: ausente, desconocido o
  apagado es el código de la tienda (contrato), no `validation.failed`, como ya pasa con `Currency`.
- `SubmitOrderRequestHandler`:
  - `RequirePaymentMethod(store, body.PaymentMethod)` junto a `RequireCurrency` y la política, **antes** de `FindExistingAsync`
    (mismo lugar que la moneda: lo que la tienda rechaza del cuerpo va primero) → `PaymentMethodUnavailable` con
    `errors.paymentMethod`.
  - Defensa junto a la guarda de la cuenta (línea 281): con `Transfer`, la cuenta de la moneda sin banco o sin número →
    `PaymentMethodUnavailable` (los ajustes ya lo impiden).
  - `StoreOrderDraft` recibe `CashOnDelivery` y `PaymentMethod` de `StoreOrderPaymentTerms.For(method)`.
  - El recibo sale de `ReceiptAsync(StoreOrderCreated order, StorePaymentMethod requested)` en los **tres** caminos (reintento,
    carrera perdida, creado). El método sale **del pedido** (`TryRecognize` sobre `order.Payment`), como la moneda («en su propia
    moneda aunque éste nombre otra»); sólo si el pedido no se reconoce (anterior a esta rebanada o editado por el asesor entre
    envío y reenvío) cae al `requested` ya validado. `transfer` va sólo con `Transfer` y con banco y número en
    `order.Payment`: banco, número y moneda **de la cuenta congelada en el pedido** (que es la `StoreCurrency.BillingAccount` de
    la moneda al crear, y no cambia si el tenant edita los ajustes después: así el reenvío devuelve el mismo recibo),
    `amount = order.Total`, `currency = order.Currency`, `holderName` por `IStoreBillingAccounts.FindCompanyNameAsync` (`""` si
    la empresa ya no resuelve, precedente `QuotationPdfDocumentMapper.BillingAccountFor`).
  - Dependencia nueva: `IStoreBillingAccounts`.
- `IStoreBillingAccounts.FindCompanyNameAsync(Guid tenantId, Guid companyId, CancellationToken)` → `string?`.
- `IStoreOrders.cs`: `StoreOrderDraft` suma `bool CashOnDelivery = false, string? PaymentMethod = null`; `StoreOrderCreated`
  suma `StoreOrderPayment Payment`; `StoreOrderPayment(bool CashOnDelivery, string? PaymentMethod, Guid? BillingCompanyId,
  string? BankName, string? AccountNumber)` (record nuevo, los hechos del pedido que el recibo necesita).
- `PublicStoreDtos.cs` / `SubmitOrderRequest.cs`: `PublicTransferDto(string BankName, string AccountNumber, string HolderName,
  decimal Amount, string Currency)`; `PublicOrderRequestReceiptDto` suma `string PaymentMethod` y `PublicTransferDto? Transfer`.

**Store.Infrastructure**

- `StoreDbContext`: `OwnsOne(PaymentMethods)` en `store.stores`, columnas `payment_cash_on_delivery`
  (`HasDefaultValue(true).HasSentinel(true)`, mismo motivo que `show_prices`) y `payment_transfer` (default `false`);
  `Navigation(...).IsRequired()` como `Contact`.
- Migración `AddStorePaymentMethods` (`dotnet ef migrations add` con el factory de diseño): `Up` = dos `AddColumn` boolean
  `NOT NULL` con default `true` / `false`; `Down` = dos `DropColumn`. Toda tienda existente queda con contra entrega prendida y
  transferencia apagada (el valor inicial del contrato). Un pod viejo no conoce las columnas e inserta con los defaults.

**Quotations**

- `Order.CreateFromStore` suma `PaymentMode paymentMode = PaymentMode.Prepaid` y lo pasa a `Build` (las guardas ya están ahí).
- `IStoreOrderGateway.cs`: `StoreOrderDraft` suma `PaymentMode PaymentMode = PaymentMode.Prepaid, string? PaymentMethod = null`;
  `StoreOrderGateway.CreateAsync` pone `draft.PaymentMethod` en `OrderHeader` (hoy `null`) y `paymentMode: draft.PaymentMode` en
  `CreateFromStore`; `StoreOrderResult` suma `StoreOrderPayment Payment` (record nuevo, mismos campos que el de Store) que
  `ToResult` llena desde `order.PaymentMode`, `order.PaymentMethod` y `order.BillingAccount`.
- `IBuyerOrderGateway.cs`: `BuyerOrderDetail` suma `string? PaymentMethodLabel`; `ToDetail` lo calcula con
  `order.PaymentMode == PaymentMode.CashOnDelivery ? CashOnDeliveryLabel : order.PaymentMethod` (`const CashOnDeliveryLabel =
  "Contra entrega"`). Vale para `FindAsync` y `CancelAsync`, que comparten `ToDetail`.

**Buyers**

- `BuyerOrderDetailDto` suma `string? PaymentMethodLabel` (comentario BFF: el storefront lo pinta sin conocer el enum).

**Bootstrapper**

- `StoreOrdersAdapter`: mapea `CashOnDelivery` → `PaymentMode.CashOnDelivery` / `Prepaid` y `PaymentMethod` al borrador de
  Quotations, y `StoreOrderResult.Payment` → `StoreOrderCreated.Payment` (alias como el de `StoreOrderDraft`).
- `StoreBillingAccounts.FindCompanyNameAsync`: `IQuotationCompanyLookup.FindAsync(...)?.Name` (trae también inactivas: el
  titular de un pedido no depende de que la empresa siga activa).
- `BuyerOrdersAdapter.ToDetail` copia `PaymentMethodLabel`.

### Alternativas descartadas

- **Leer banco y cuenta de los ajustes vigentes de la tienda al armar el recibo** (camino corto, `store.BillingAccountFor`): el
  reenvío daría otra cuenta si el tenant la editó entre los dos envíos; la cuenta congelada en el pedido es la misma
  `StoreCurrency.BillingAccount` del momento de crear y no se mueve.
- **Una columna nueva en `quotations.orders` con el método de la tienda**: dato duplicado de `cash_on_delivery` + `payment_method`
  y una migración en otro módulo para cubrir un caso de borde (reenvío de un pedido editado en segundos).
- **Validar `paymentMethod` en `PublicOrderRequestBodyValidator`**: daría `validation.failed` en vez del código del contrato y
  movería el validador que amarra `BuyerParityTests`.
- **Dos `bool` sueltos en `OnlineStore` en vez de `StorePaymentMethods`**: el owned con `Enabled()` / `Accepts()` es donde la
  rebanada 2/3 agrega «Pago en tienda» sin tocar cada lector.
- **Resolver el titular en el gateway de Quotations**: mete en Quotations un dato que sólo la tienda muestra; Store ya tiene el
  puerto de empresas (`IStoreBillingAccounts`).
- **`paymentMethod` obligatorio en el binding (record no anulable)**: un ausente sería 400 del deserializador y no el 422 del
  contrato.

## 3. Código a imitar

| Pieza nueva | Imitar |
| --- | --- |
| `StorePaymentMethods` owned en `store.stores` | `StoreContact` + `store.OwnsOne(value => value.Contact)` en `src/Modules/Store/Modules.Store.Infrastructure/Persistence/StoreDbContext.cs` |
| Bool con default `true` y centinela | `ShowPrices` en el mismo `StoreDbContext.cs` (línea 120) |
| Migración aditiva de Store | `src/Modules/Store/Modules.Store.Infrastructure/Persistence/Migrations/20261111033717_AddStoreShowPrices.cs` |
| `ValidatePaymentMethods` estática y pura, llamada desde handler y `Configure` | `OnlineStore.ValidateCurrencies` en `src/Modules/Store/Modules.Store.Domain/OnlineStore.cs` |
| Excepción de dominio con campos | `src/Modules/Hr/Modules.Hr.Domain/HrDomainException.cs` |
| Campo opcional que conserva lo guardado | `ShowPrices` en `StoreDtos.cs` y `body.ShowPrices ?? store.ShowPrices` en `UpdateStoreSettings.cs` |
| `StorePaymentMethodNames.TryParse` | `StorePricingModeNames` en `src/Modules/Store/Modules.Store.Application/UpdateStoreSettings.cs` |
| `RequirePaymentMethod` del checkout | `StorefrontResolver.RequireCurrency` en `src/Modules/Store/Modules.Store.Application/StorefrontResolver.cs` |
| Parámetro de medio de pago al crear un pedido | `Order.CreateManual(..., paymentMode, paymentModeFieldKey)` en `src/Modules/Quotations/Modules.Quotations.Domain/Order.cs` |
| Campo nuevo en el detalle del comprador | `BuyerNotes` de `BuyerOrderDetail` (Quotations) → `BuyerOrdersAdapter` → `BuyerOrderDetailDto` (Buyers) |
| Nombre de empresa por id (adaptador) | `src/Bootstrapper/StoreBillingAccounts.cs` y `QuotationPdfDocumentMapper.BillingAccountFor` (empresa borrada → `""`) |
| Evidencia de API | `tests/Shared/ApiEvidence.cs`, uso en `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/HireFrozenPayrollGuardApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones: BFF (colecciones de tamaño fijo, enums por nombre, motivo escrito en el DTO), un 422 de dominio que
  marca campo lleva el mapa `errors`, ningún status armado a mano en el handler.
- `CLAUDE.md` § Reglas duras: el `Up` de una migración nunca borra datos; TDD con RED y GREEN literales; no inventar; commits con
  `Session:` y `Co-Authored-By:`.
- `.claude/rules/build-y-despliegue.md`: migración expand/contract (ésta sólo agrega), `dotnet ef migrations add ... --context
  StoreDbContext -o Persistence/Migrations` con el factory de diseño.
- `.claude/rules/buyers-store.md`: `BuyerParityTests` (Store y Buyers no se ven; no tocar las reglas de perfil); la nota del
  comprador sigue en `BuyerNotes`; rutas de Buyers con `ReadBodyAsync`.
- `.claude/rules/quotations-pos-catalog.md`: un `bool` con default `true` en la base necesita que EF no omita el `false` al
  insertar (en Store se resuelve con `HasSentinel(true)`, precedente `show_prices`); `INSERT` a mano en `quotations.orders`
  llena las columnas propias.
- `.claude/rules/companies.md`: `StoreUnitOfWork` toma el candado de `CompanyReferenceLock` por `Currencies[].BillingAccount`;
  este cambio no agrega referencias a compañías (el titular sólo se lee).
- `.claude/rules/sql-entre-modulos.md`: columnas nuevas de `store.stores` sin lectores crudos fuera de Store.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre mientras se itera; Kiri en Windows.

## 5. Archivos

Producción:

- `src/Modules/Store/Modules.Store.Domain/StorePaymentMethod.cs` (nuevo): enum de métodos de pago de la tienda.
- `src/Modules/Store/Modules.Store.Domain/StorePaymentMethods.cs` (nuevo): métodos prendidos, `Default`, `Enabled()`, `Accepts()`.
- `src/Modules/Store/Modules.Store.Domain/StoreOrderPaymentTerms.cs` (nuevo): método ↔ (`CashOnDelivery`, `PaymentMethod`) del pedido.
- `src/Modules/Store/Modules.Store.Domain/OnlineStore.cs`: propiedad, `CreateEmpty`, `Configure`, `StateKey`, `ValidatePaymentMethods`.
- `src/Modules/Store/Modules.Store.Domain/StoreSettingsInput.cs`: suma `PaymentMethods`.
- `src/Modules/Store/Modules.Store.Domain/StoreErrorCodes.cs`: tres códigos nuevos.
- `src/Modules/Store/Modules.Store.Domain/StoreDomainException.cs`: implementa `IHasFieldErrors`.
- `src/Modules/Store/Modules.Store.Application/StoreDtos.cs`: request y DTO de `paymentMethods`.
- `src/Modules/Store/Modules.Store.Application/UpdateStoreSettings.cs`: validador, handler (resolver, validar, auditar), `StorePaymentMethodNames`.
- `src/Modules/Store/Modules.Store.Application/StoreSettingsComposer.cs`: llena `PaymentMethods`.
- `src/Modules/Store/Modules.Store.Application/PublicStoreDtos.cs`: `PublicStoreDto.PaymentMethods`, `PublicTransferDto`.
- `src/Modules/Store/Modules.Store.Application/GetPublicStore.cs`: lista los prendidos.
- `src/Modules/Store/Modules.Store.Application/SubmitOrderRequest.cs`: cuerpo, recibo, `RequirePaymentMethod`, defensa, borrador, `ReceiptAsync`.
- `src/Modules/Store/Modules.Store.Application/IStoreOrders.cs`: borrador con pago, `StoreOrderCreated.Payment`, `StoreOrderPayment`.
- `src/Modules/Store/Modules.Store.Application/IStoreBillingAccounts.cs`: `FindCompanyNameAsync`.
- `src/Modules/Store/Modules.Store.Infrastructure/Persistence/StoreDbContext.cs`: mapeo owned de las dos columnas.
- `src/Modules/Store/Modules.Store.Infrastructure/Persistence/Migrations/<ts>_AddStorePaymentMethods.cs` (+ `.Designer.cs`, `StoreDbContextModelSnapshot.cs`): migración aditiva.
- `src/Modules/Quotations/Modules.Quotations.Domain/Order.cs`: `CreateFromStore` con `paymentMode`.
- `src/Modules/Quotations/Modules.Quotations.Application/IStoreOrderGateway.cs`: borrador con pago, header y `CreateFromStore`, `StoreOrderResult.Payment`.
- `src/Modules/Quotations/Modules.Quotations.Application/IBuyerOrderGateway.cs`: `PaymentMethodLabel` en `BuyerOrderDetail` y `ToDetail`.
- `src/Modules/Buyers/Modules.Buyers.Application/BuyerOrders.cs`: `BuyerOrderDetailDto.PaymentMethodLabel`.
- `src/Bootstrapper/StoreOrdersAdapter.cs`: mapeo de pago ida y vuelta.
- `src/Bootstrapper/StoreBillingAccounts.cs`: `FindCompanyNameAsync`.
- `src/Bootstrapper/BuyerOrdersAdapter.cs`: copia `PaymentMethodLabel`.

Pruebas:

- `tests/Modules/Store/Modules.Store.UnitTests/OnlineStoreTests.cs`: valor inicial y `ValidatePaymentMethods`.
- `tests/Modules/Store/Modules.Store.UnitTests/UpdateStoreSettingsValidatorTests.cs`: `paymentMethods` a medias.
- `tests/Modules/Store/Modules.Store.UnitTests/StoreSettingsHandlerTests.cs` (+ `StoreSettingsTestDoubles.cs` si hace falta): conservar y validar.
- `tests/Modules/Store/Modules.Store.UnitTests/SubmitOrderRequestHandlerTests.cs` (+ `CheckoutRig.cs`): método requerido, borrador, recibo, reintento.
- `tests/Modules/Store/Modules.Store.IntegrationTests/StoreSettingsApiTests.cs`: CA-1, CA-2 con evidencia, ida y vuelta.
- `tests/Modules/Store/Modules.Store.IntegrationTests/StorePersistenceTests.cs`: ida y vuelta de las columnas, `false` en tienda nueva.
- `tests/Modules/Store/Modules.Store.IntegrationTests/PublicCatalogApiTests.cs`: CA-3 con evidencia.
- `tests/Modules/Store/Modules.Store.IntegrationTests/PublicOrderRequestApiTests.cs`: CA-4, CA-5 con evidencia, reenvío; `Body` suma `paymentMethod`.
- `tests/Modules/Store/Modules.Store.IntegrationTests/PublicBuyerOrdersApiTests.cs`: CA-6 con evidencia.
- Cuerpos de `order-requests` de `BuyerOrdersRig.cs`, `PublicOrderBuyerAccountApiTests.cs`, `StoreAccessApiTests.cs`,
  `StoreErrorMappingApiTests.cs`, `StoreOrderDetailApiTests.cs` (Store.IntegrationTests): suman `paymentMethod = "CashOnDelivery"`
  para seguir creando pedidos.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrderStoreFactoryTests.cs`: `CreateFromStore` con medio.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/BuyerOrderGatewayTests.cs`: `PaymentMethodLabel`.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/StoreOrderGatewayTests.cs`: el gateway guarda el medio y lo devuelve.
- `tests/Bootstrapper/Bootstrapper.UnitTests/StoreOrdersAdapterTests.cs`: el adaptador pasa y devuelve el pago.

## 6. Pasos

Dos bloques, un implementador cada uno; cada tarea es un commit. RED de compilación con la salida del build; integración
filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`, Kiri: `-e DOCKER_HOST=npipe://./pipe/kiri`). La evidencia la
escribe cada prueba nombrada con `ApiEvidence.WriteAsync("<archivo>.json", request, body, response)`, con datos de seed de los
fixtures (`PublicStoreFixture`, `StoreSettingsFixture`), al contrato de `docs/evidencia.md` del plugin
(`{ prueba, peticion: { metodo, ruta, cabeceras, cuerpo }, respuesta: { status, cabeceras, cuerpo } }` en
`TestResults/evidencia/`).

### Bloque 1: ajustes de la tienda y `GET` público (CA-1, CA-2, CA-3)

**Tarea 1.1: dominio de los métodos de pago.** Primero, en `OnlineStoreTests`:

- `ANewStoreAcceptsCashOnDeliveryAndNotTransfer`: `OnlineStore.CreateEmpty(...).PaymentMethods` es `(true, false)` y
  `Enabled()` es `[CashOnDelivery]`.
- `WithBothMethodsOffValidationFailsWithPaymentMethodRequired`: `ValidatePaymentMethods(new(false, false), [Cop])` lanza
  `StoreDomainException` con `Code == "store.settings.payment_method_required"` y `FieldErrors` con la clave `paymentMethods`.
- `TransferWithACurrencyWithoutAccountFailsNamingThatCurrency`: monedas `[COP con cuenta, EUR sin banco ni número]` y
  `new(true, true)` → `store.settings.transfer_account_missing` con `FieldErrors` exactamente `{"currencies[1].billingAccount"}`.
- `TransferWithEveryCurrencyAccountedIsValid` y `CashOnDeliveryAloneIgnoresMissingAccounts`: no lanzan.
- `ConfigureStoresThePaymentMethodsAndAChangeBumpsTheVersion`: `Configure` con `new(false, true)` (monedas con cuenta) deja
  `PaymentMethods == new(false, true)` y devuelve `true`; repetido devuelve `false`.

Cambio: `StorePaymentMethod`, `StorePaymentMethods`, `StoreErrorCodes` (los tres códigos), `StoreDomainException` con
`IHasFieldErrors`, `OnlineStore` (propiedad, `CreateEmpty`, `ValidatePaymentMethods(StorePaymentMethods methods,
IReadOnlyList<StoreCurrency> currencies)`, `Configure`, `StateKey`) y `StoreSettingsInput.PaymentMethods`. El build rojo inicial es
la evidencia del RED.

**Tarea 1.2: `PUT`/`GET` de los ajustes y persistencia.** Primero:

- `UpdateStoreSettingsValidatorTests.APaymentMethodsObjectWithAMissingFlagIsAValidationError`: `paymentMethods = new(true, null)`
  → falla `paymentMethods.transfer`; `paymentMethods = null` no falla.
- `StoreSettingsHandlerTests.AnAbsentPaymentMethodsKeepsTheSavedOnes`: tienda guardada con `(false, true)`, `PUT` sin el campo →
  respuesta con `(false, true)`.
- `StoreSettingsHandlerTests.TurningTransferOnWithoutAnAccountIsRejectedBeforeSaving`: el fake de unidad de trabajo no guarda y
  sale `transfer_account_missing`.
- `StorePersistenceTests.PaymentMethodsRoundTripAndANewStoreSavesFalse`: una tienda nueva guardada con `(false, true)` se relee
  `(false, true)` (el `false` de contra entrega no lo pisa el default de la base).
- `StoreSettingsApiTests.PaymentMethodsRoundTripAndAnAbsentValueKeepsThem`: `GET` de una tienda nunca guardada trae
  `paymentMethods = { cashOnDelivery: true, transfer: false }`; `PUT` con `{ cashOnDelivery: true, transfer: true }` (monedas con
  cuenta) responde 200 con eso; un `PUT` sin el campo lo conserva.
- `StoreSettingsApiTests.TransferWithACurrencyWithoutAccountIs422WithThatCurrencyKey` (**CA-1**): COP con cuenta y EUR con
  empresa sin cuenta, `transfer: true` → 422 `store.settings.transfer_account_missing`, `errors` con
  `currencies[1].billingAccount`, y el `GET` sigue con lo anterior. Evidencia: `store_settings_transfer_account_missing.json`.
- `StoreSettingsApiTests.BothPaymentMethodsOffIs422PaymentMethodRequired` (**CA-2**): `{ false, false }` → 422
  `store.settings.payment_method_required`, `errors.paymentMethods`. Evidencia: `store_settings_payment_method_required.json`.

Cambio: `StoreDtos.cs`, `UpdateStoreSettingsValidator`, `UpdateStoreSettingsHandler` (resolver contra lo guardado tras la
versión, `ValidatePaymentMethods`, `StoreSettingsInput`, `Snapshot`), `StoreSettingsComposer`, `StoreDbContext` (owned, centinela)
y la migración `AddStorePaymentMethods` (revisar que el `Up` sólo tenga los dos `AddColumn`).

**Tarea 1.3: `GET` público.** Primero `PublicCatalogApiTests.ThePublicStoreListsOnlyTheEnabledPaymentMethods` (**CA-3**): una tienda
abierta con los valores iniciales trae `paymentMethods == ["CashOnDelivery"]`; abierta con `paymentMethods = { cashOnDelivery:
false, transfer: true }` trae `["Transfer"]`. Evidencia (el segundo `GET`): `public_store_lists_enabled_payment_methods.json`.
Cambio: `PublicStoreDto.PaymentMethods` y `GetPublicStoreHandler`.

Al cerrar el bloque: clases completas `StoreSettingsApiTests`, `StorePersistenceTests`, `PublicCatalogApiTests` y las unitarias de
Store.

### Bloque 2: checkout, pedido y detalle del comprador (CA-4, CA-5, CA-6)

**Tarea 2.1: Quotations guarda el medio del pedido de la tienda.** Primero:

- `OrderStoreFactoryTests.CreateFromStoreWithCashOnDeliveryIsPendingCashOnDelivery`: `CreateFromStore(..., paymentMode:
  PaymentMode.CashOnDelivery)` → `PaymentMode == CashOnDelivery`, `PaymentStatus == PaymentPending`, `PaymentMethod == null`.
- `OrderStoreFactoryTests.CreateFromStoreWithoutPaymentModeStaysPrepaid`: sin el argumento → `Prepaid`.
- `StoreOrderGatewayTests.CreateSavesTheTransferPaymentAndReturnsItsAccount`: borrador con `PaymentMode.Prepaid` y
  `PaymentMethod = "Transferencia"` → el pedido releído tiene `Prepaid` y `"Transferencia"`, y `StoreOrderResult.Payment` trae
  `CashOnDelivery == false`, el método, la empresa, el banco y el número de la cuenta del borrador. Igual con `FindExistingAsync`.
- `StoreOrderGatewayTests.CreateSavesCashOnDelivery`: borrador con `CashOnDelivery` → pedido `CashOnDelivery`.

Cambio: `Order.CreateFromStore(..., Guid? buyerAccountId = null, PaymentMode paymentMode = PaymentMode.Prepaid)` → `Build(...,
paymentMode: paymentMode)`; `StoreOrderDraft` (Quotations) con `PaymentMode` y `PaymentMethod`; `CreateAsync` los usa en
`OrderHeader` y `CreateFromStore`; `StoreOrderPayment` y `ToResult`.

**Tarea 2.2: el checkout pide el método y el recibo lo devuelve.** Primero:

- `StoreOrdersAdapterTests.CreateHandsThePaymentToTheGatewayAndReturnsIt`: un borrador de Store con `CashOnDelivery = true` llega
  al gateway con `PaymentMode.CashOnDelivery`, y el `Payment` del resultado vuelve a `StoreOrderCreated.Payment`.
- `SubmitOrderRequestHandlerTests` (con `CheckoutRig`):
  - `AnAbsentOrUnknownOrDisabledPaymentMethodIs422AndWritesNothing` (`[Theory]`: `null`, `"Cash"`, `"1"`, `"Transfer"` con la
    transferencia apagada) → `store.order.payment_method_unavailable` con `FieldErrors` `paymentMethod`, sin pedido creado.
  - `TransferGoesToTheOrderAsPrepaidTransferencia`: el borrador que recibe el fake trae `CashOnDelivery == false` y
    `PaymentMethod == "Transferencia"`; con `CashOnDelivery`, `true` y `null`.
  - `ATransferReceiptCarriesTheOrderAccountHolderAndTotal`: `paymentMethod == "Transfer"` y `transfer` con banco y número del
    `Payment` del pedido, `holderName` del fake de `IStoreBillingAccounts`, `amount == Total`, `currency == Currency`.
  - `ACashOnDeliveryReceiptHasNoTransfer`: `paymentMethod == "CashOnDelivery"`, `transfer == null`.
  - `ARetryReturnsTheSameReceiptFromTheOrderEvenIfTheStoreAccountChanged`: `FindExistingAsync` devuelve un pedido `Transfer` con
    la cuenta A mientras la tienda ya tiene la cuenta B → el recibo trae la A.
- `PublicOrderRequestApiTests` (integración; `Body` suma `["paymentMethod"] = "CashOnDelivery"`, y los demás cuerpos de
  `order-requests` listados en § 5 también):
  - `ACashOnDeliverySubmissionCreatesACashOnDeliveryOrder` (**CA-4**): 201, recibo `paymentMethod == "CashOnDelivery"`,
    `transfer == null`; el pedido cargado tiene `PaymentMode.CashOnDelivery` y `PaymentMethod == null`. Evidencia:
    `order_request_cash_on_delivery_receipt.json`.
  - `ATransferSubmissionCreatesAPrepaidTransferenciaOrderAndTheReceiptCarriesTheAccount` (**CA-4**): tienda con `transfer: true`;
    201, el pedido tiene `Prepaid` y `"Transferencia"`, y `transfer` trae el banco y el número de la moneda COP del fixture, el
    nombre de la empresa del fixture como `holderName` y `amount == total`. Evidencia: `order_request_transfer_receipt.json`.
  - `ADisabledOrMissingPaymentMethodIs422AndWritesNothing` (**CA-5**): `Transfer` con la transferencia apagada y el campo ausente
    → 422 `store.order.payment_method_unavailable`, `errors.paymentMethod`, sin filas nuevas de pedido. Evidencia (el apagado):
    `order_request_payment_method_unavailable.json`.
  - `ATransferRetryReturnsTheSameReceipt`: dos envíos con el mismo `clientRequestId` → mismo `id`, mismo `paymentMethod` y mismo
    `transfer`; el segundo responde 200.

Cambio: `PublicOrderRequestBody.PaymentMethod`, `StorePaymentMethodNames`, `StoreOrderPaymentTerms`, `RequirePaymentMethod`,
defensa de la cuenta, borrador, `PublicTransferDto`, recibo, `ReceiptAsync(StoreOrderCreated order, StorePaymentMethod requested)`,
`IStoreBillingAccounts.FindCompanyNameAsync` (puerto y adaptador), `StoreOrderCreated.Payment` y `StoreOrdersAdapter`.

**Tarea 2.3: `paymentMethodLabel` en el detalle del comprador.** Primero:

- `BuyerOrderGatewayTests.TheDetailLabelsThePaymentMethod` (`[Theory]`): pedido `CashOnDelivery` → `"Contra entrega"`;
  `Prepaid` con `"Transferencia"` → `"Transferencia"`; `Prepaid` sin medio → `null`.
- `PublicBuyerOrdersApiTests.TheDetailCarriesThePaymentMethodLabel` (**CA-6**): un pedido de la tienda creado con `Transfer` por el
  checkout del rig → `paymentMethodLabel == "Transferencia"`; uno con `CashOnDelivery` → `"Contra entrega"`. Evidencia (el de
  transferencia): `buyer_order_detail_payment_method_label.json`.

Cambio: `BuyerOrderDetail.PaymentMethodLabel` y `ToDetail` (Quotations), `BuyerOrderDetailDto.PaymentMethodLabel` (Buyers),
`BuyerOrdersAdapter.ToDetail`.

Al cerrar el bloque: clases completas `PublicOrderRequestApiTests`, `PublicBuyerOrdersApiTests`, `StoreOrderGatewayTests`, y las
unitarias de Store, Quotations, Buyers y `Bootstrapper.UnitTests` (incluida `BuyerParityTests`).

Cobertura: CA-1 y CA-2 → 1.1/1.2; CA-3 → 1.3; CA-4 → 2.1/2.2; CA-5 → 2.2; CA-6 → 2.3. Evidencia esperada (7):
`store_settings_transfer_account_missing.json`, `store_settings_payment_method_required.json`,
`public_store_lists_enabled_payment_methods.json`, `order_request_cash_on_delivery_receipt.json`,
`order_request_transfer_receipt.json`, `order_request_payment_method_unavailable.json`,
`buyer_order_detail_payment_method_label.json`.

## 7. Atajos prohibidos

- Validar los métodos sólo en el handler o sólo en el validador de FluentValidation: la regla vive en
  `OnlineStore.ValidatePaymentMethods` y `Configure` la repite.
- Armar el 422 con su campo a mano en el handler o en el endpoint, en vez de `StoreDomainException` con `IHasFieldErrors`.
- Leer banco y cuenta del recibo de los ajustes vigentes (`store.BillingAccountFor`) en vez de la cuenta congelada en el pedido.
- Escribir `"Transferencia"` o `"Contra entrega"` sueltos en más de un lugar: cada literal tiene su constante
  (`StoreOrderPaymentTerms.TransferOrderPaymentMethod`, `BuyerOrderGateway.CashOnDeliveryLabel`).
- Poner `paymentMethod` en `PublicOrderRequestBodyValidator` o hacerlo no anulable en el binding.
- Una guarda nueva de contra entrega fuera de `Order.Build` / `EnsureCashOnDeliveryCanBeTurnedOn`.
- Mapear `payment_cash_on_delivery` sin el centinela `true` (el `false` de una tienda nueva se perdería).
- Un `Up` con `UPDATE`, `DELETE` o `DROP`.
- Dobles de clases propias en las pruebas de integración (sólo el captcha y lo que ya simulan los fixtures).
- Evidencia tomada a mano, o datos reales en un `.json`: sólo lo que dejan las pruebas nombradas, con seed de los fixtures.

## 8. Lo que queda al criterio del implementador

- El orden de los parámetros nuevos dentro de los records posicionales (manteniendo los valores por defecto donde un `new`
  existente dejaría de compilar) y si `StoreOrderPayment` de Quotations y el de Store llevan el mismo nombre con alias en el
  adaptador o nombres distintos.
- Los textos de los mensajes de los tres errores (en español, tuteando, sin el valor enviado).
- Cómo obtiene cada prueba de integración el `HttpRequestMessage` y la respuesta para `ApiEvidence` (helper local o del fixture).
- Si `TryRecognize` y `For` quedan en `StoreOrderPaymentTerms` o como miembros de `StorePaymentMethods`, sin repetir el literal.
- Nota para el cierre (no es desviación): `store.order.payment_method_unavailable` es el literal aprobado aunque el resto del
  checkout use el prefijo `store.order_request.*` (comentario en `StoreErrorCodes`); se implementa tal cual y se menciona en el
  comentario de cierre. Despliegue: con `paymentMethod` obligatorio, un storefront que no lo mande no crea pedidos; el contrato
  dice que no hay tiendas reales, así que no pide corte, pero el handoff lo anota.
