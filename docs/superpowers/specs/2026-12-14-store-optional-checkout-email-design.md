# Tienda: correo opcional en el checkout

Tarjeta: «476 - [backend] Tienda: correo opcional en el checkout». Necesidad: <https://trello.com/c/IeFgU8Oz>. Rebanada 1 de 2
(la 2, documento opcional, es <https://trello.com/c/3kLoaDWq>). Habilita <https://trello.com/c/FKeRipNH> y
<https://trello.com/c/6uMc7VXL>. Rama: `feature/store-optional-email`. Contrato aprobado por el owner el 2026-12-14 (en
<https://trello.com/c/IeFgU8Oz>). Migraciones: **una, aditiva** (Store: una columna `boolean NOT NULL DEFAULT true` en
`store.stores`), sin corte.

## 1. Qué y por qué

Pedido literal de la tarjeta:

> El tenant decide si el correo del checkout es obligatorio u opcional; hoy es obligatorio fijo.

Contrato aprobado (copia de la tarjeta):

- `PUT /api/v1/tenants/{tenantId}/store/settings` (`SettingsManage`), ya existe, cambia: el cuerpo suma
  `checkoutFields?: { emailRequired: bool }`; ausente conserva lo guardado.
- `GET /api/v1/tenants/{tenantId}/store/settings` y `GET /api/v1/public/stores/{host}`, ya existen, cambian: la respuesta suma
  `checkoutFields.emailRequired`, no nulo, por defecto `true`.
- `POST …/order-requests`, ya existe, cambia: `billing.email` puede ir nulo o vacío cuando es opcional.
- Errores: 422 `validation.failed` en `billing.email` (correo faltante si es obligatorio, mal escrito siempre, o `createAccount`
  sin correo), ya existe, no cambia.
- Lo que no cambia: documento, los demás campos, el perfil de «Mi cuenta» (la cuenta siempre tiene correo).

Criterios de aceptación (copia de la tarjeta):

- **CA-1.** Con el correo opcional, un pedido sin correo entra, y el cliente queda completo si trae documento.
- **CA-2.** Un correo mal escrito responde 422 en `billing.email` aunque sea opcional.
- **CA-3.** Pedir cuenta (`createAccount`) sin correo responde 422 en `billing.email`.
- **CA-4.** Una tienda que no cambió nada se comporta como hoy.

Fuera de esta rebanada: documento opcional (rebanada 2). Su contrato sumará `documentRequired` al mismo objeto
`checkoutFields`; este diseño lo deja entrar sin rehacer nada (ver § 2, «Pensado para la rebanada 2»).

Prototipo: no, decisión del owner.

Necesidad: ninguna (sin módulos ni dependencias nuevas). El ajuste es propio de la tienda, no `CustomerFieldPolicy`, para que
relajar el checkout no relaje la facturación.

Evidencia: API

## 2. Diseño

### Lo verificado en el código

Lo que depende hoy de que el correo exista, recorrido de punta a punta (rutas del worktree):

| Dónde | Qué hace con el correo | Qué pasa sin correo |
| --- | --- | --- |
| `src/Modules/Store/Modules.Store.Application/SubmitOrderRequest.cs`, `PublicOrderRequestBodyValidator.BillingValidator` (línea 171) | `RuleFor(b => b.Email).NotEmpty().MaximumLength(254).EmailAddress()` | 422 `validation.failed` en `billing.email` (la clave la arma el mapeo central desde `Billing.Email`, lo prueba `PublicOrderRequestApiTests.ASubmissionWithoutEmailIs422WithTheField`). El validador **no conoce la tienda**: corre en `SubmitOrderRequestHandler.HandleAsync` justo después de `resolver.ResolveAsync`. |
| `PublicBillingInput.Email` (misma clase) | `string`, no anulable | El JSON `null` igual se enlaza (hoy cae en el `NotEmpty`). |
| `src/Modules/Store/Modules.Store.Domain/StoreRequestBilling.cs` | `Email = StoreText.Required(email, 254, "El correo")` | Lanza `StoreDomainException(validation.failed)` sin mapa `errors`. |
| `StoreCheckoutParties.BillingData` / `BillingParty` / `ShippingParty` | Pasan `billing.Email` a `StoreNewCustomer.Email` (Customers) y a `StoreOrderPartyInput.Email` de las dos partes (Quotations) | Tipos `string`, no anulables. |
| Customers: `CustomerProvisioning.CreateCompleteAsync` y `CompleteFromStoreAsync` (`src/Modules/Customers/Modules.Customers.Application/CustomerProvisioning.cs`) | `CompleteCustomerData.Email` es `string?`; `CustomerWriteRules` valida el correo sólo si viene (`.When(!IsNullOrWhiteSpace)`); `CustomerFieldPolicy` (`src/Modules/Tenancy/Modules.Tenancy.Domain/CustomerFieldPolicy.cs`) sólo cubre `Document` y `City` | **Un cliente sin correo y con documento ya queda `Complete`.** CA-1 del lado del cliente no pide cambios en Customers. `MergeForStore` usa `Keep(customer.Email, data.Email)`: un `null` no pisa nada. |
| Quotations: `OrderParty.IsComplete` (`src/Modules/Quotations/Modules.Quotations.Domain/OrderParty.cs`, línea 66) | Exige `Email` no vacío | `Order.CreateFromStore` → `Build` → `EnsureCreatable` → `EnsureBillingRules` lanza `order.billing.party_incomplete` (y la de envío `ExternalOrderErrors.ShippingPartyIncomplete`). **El pedido no entra.** El comentario de `CreateFromStore` lo dice: «el correo de la tienda es obligatorio, así que la regla completa de partes aplica tal cual». `OrderStoreFactoryTests.AStoreOrderWithoutAPartyEmailIsRejected` lo fija. Lo mismo exigen `SetBilling` (vía `EnsureBillingRules`) y `SetDelivery` (`candidate is { IsComplete: false }`) al guardar una edición del asesor. Los usos en `Order.cs` líneas ~2401, ~2442 y ~2541 son sólo de pedidos externos (`IsExternal`; un pedido `Store` no lo es, `OrderStoreFactoryTests.AStoreOrderIsNotExternal`). Ver «Decisión D1». |
| Quotations: validadores de la edición (`OrderEditsValidator.AddBillingRules` en `OrderEdits.cs`) y normalización (`QuotationPartyDetails.Normalized`) | `AddBillingRules` valida documento, tipo y país, **no el correo**; `Normalized` sólo recorta el correo a 254 (`quotation.party.email_too_long`) | Ningún validador de la edición exige el correo: la única exigencia es la de `OrderParty.IsComplete` en el dominio. |
| Quotations: marcar pagado (`MarkOrderPaid` → `Order.EnsureCanMarkPaid`/`MarkPaid`) y facturar (`InvoiceOrder` → `Order.EnsureCanInvoice`/`Invoice`) | Las dos pasan por `BilledCustomerFieldsRequired.EnsureSatisfiedAsync`, que mira **documento y ciudad** de la ficha del cliente según `CustomerFieldPolicy`; el agregado mira abierto, pagado, comprobante | **No miran el correo**: un pedido sin correo se marca pagado y se factura igual. Sin cambio. |
| Siigo: `ExternalOrderInvoicingService.ToParty` (línea ~339, `FirstNonBlank(billing?.Email, customer?.Email)`) → `SiigoOrderSource` → `SiigoCustomerMapper.Map` (`Clean(party.Email)`) → `SiigoJson` (`contacts[].email`) | El correo es `string?` en toda la cadena | Ya viaja `null` hoy, con cualquier cliente sin correo (Customers no lo exige): el pedido de la tienda sin correo no abre un camino nuevo. El rechazo de Siigo, si lo hubiera, sale en `error_detail` del lote, no en silencio. No se probó contra el Siigo real (regla `siigo.md`: contrato externo). |
| Exportación de pedidos (`OrdersExportProcessor`, líneas 390-606) | `billing.Email ?? string.Empty`, `shipping.Email ?? string.Empty`, `customer?.Email ?? string.Empty` | Celda vacía. Sin cambio. |
| Notificaciones | `Modules.Notifications` no tiene plantilla de pedido al comprador; el evento `order created` (`QuotationLifecycleEventPublisher`) no lleva correos; Coordinadora no usa correo | Sin cambio. |
| `StoreOrderParty.Email` (`src/Modules/Quotations/Modules.Quotations.Application/IStoreOrderGateway.cs`) y `StoreOrdersAdapter.ToParty` (`src/Bootstrapper/StoreOrdersAdapter.cs`) | `string` | `QuotationPartyRequest.Email` ya es `string?`; la columna `quotations.order_parties.email` es nula (`QuotationsDbContext`, sin `IsRequired`). |
| `SubmitOrderRequestHandler.ResolveBuyerAccountAsync` → `IStoreBuyerAccounts.FindVerifiedAccountIdAsync(string email)` (`src/Bootstrapper/StoreBuyerAccounts.cs`) | Sin sesión, enlaza el pedido a la cuenta verificada del correo de facturación | Con `null` el adaptador ya devuelve `null` (`BuyerEmail.TryNormalize` falla), pero el puerto es `string`: se corta antes, en Store. |
| `PrepareSignup` (`createAccount`) | `StoreBuyerSignup.TryNormalizeEmail(body.Billing.Email)`; si no normaliza, **registra y sigue sin alta** | Por eso CA-3 tiene que ser una regla del validador: si no, un `createAccount` sin correo crearía el pedido en silencio sin cuenta. |
| `ProfileUpdateRejectedAsync` → `StoreBuyerAccounts.ReplaceProfileAsync` → `ReplaceBuyerProfileFromOrder` → `BuyerProfileWriter.UpsertAsync` (Buyers) | Copia `billing.Email` al perfil guardado; `BuyerBillingDto.Email` es `string`, y `BuyerProfileWriter` no valida | Con `updateProfile` y sin correo, el perfil de «Mi cuenta» quedaría con correo vacío, que su `PUT /profile` rechaza (`BuyerProfileValidator`, `NotEmpty`). El contrato dice que el perfil no cambia. Ver «Decisión D2». |
| `Quotations.OrderRepository.LinkStoreOrdersByBillingEmailAsync` (SQL, `lower(trim(p.email)) = {normalizedEmail}`) | Enlaza pedidos `Store` a la cuenta al iniciar sesión | Un `email` nulo nunca coincide: el pedido sin correo sólo se enlaza por sesión. Correcto, sin cambio. |
| `BuyerOrdersAdapter` (detalle del pedido del comprador) | `BuyerOrderBillingDto.Email` ya es `string?` | Sin cambio. |
| Siigo: `SiigoCustomerMapper` | `Clean(party.Email)`, opcional | Sin cambio. |
| Outbox: `store.buyer-signup-requested.v1` | Sólo se emite con `createAccount`, que exige correo (CA-3) | Sin cambio. `QuotationLifecycleEventPublisher.PublishOrderCreated` no lleva correos. |
| Tope diario e idempotencia (`CountCreatedSinceAsync`, `ClientRequestId`) | No usan el correo | Sin cambio. |
| `BuyerParityTests` (`tests/Bootstrapper/Bootstrapper.UnitTests`) | Valida el mismo bloque con `BuyerProfileValidator` y con `new PublicOrderRequestBodyValidator().Validate(order)`, **sin contexto** | Si el validador de la tienda se valida sin contexto y sigue exigiendo el correo, la paridad no cambia. Por eso el valor por defecto (sin contexto) es «obligatorio». |
| Ajustes: `OnlineStore.Configure` / `StateKey` / `UpdateStoreSettingsHandler.Snapshot` | `StateKey` decide si sube la versión; `Snapshot` arma `changedFields` de la auditoría | Un campo nuevo que no entre en `StateKey` no sube la versión ni se guarda en un `PUT` que sólo cambie ese campo. |

### Piezas por capa

No hay término del glosario para estas piezas (la tarjeta dice «Términos: ninguno»; `docs/glosario.md` no define «campos del
checkout»). Se nombran con el nombre del contrato.

**Store, dominio** (`Modules.Store.Domain`)

- `StoreCheckoutFields` (nuevo): `public sealed record StoreCheckoutFields(bool EmailRequired)` con
  `public static StoreCheckoutFields Default => new(EmailRequired: true);`. Objeto de valor como `StorePaymentMethods` y
  `StoreDeliveryMethods`.
- `OnlineStore.CheckoutFields` (nuevo): `public StoreCheckoutFields CheckoutFields { get; private set; }`, inicializado en el
  constructor privado con `StoreCheckoutFields.Default`. `Configure` toma `input.CheckoutFields ?? CheckoutFields` y lo asigna;
  entra en `StateKey`.
- `StoreSettingsInput.CheckoutFields` (nuevo, último parámetro): `StoreCheckoutFields? CheckoutFields = null` (null = conservar,
  como `PaymentMethods`).
- `StoreRequestBilling.Email` pasa a `string?`: `Email = StoreText.Optional(email, EmailMaxLength, "El correo")`. El dominio deja
  de exigirlo; lo exige (o no) el validador con el ajuste de la tienda. El constructor privado de EF pone `Email = null`.

**Store, infraestructura** (`Modules.Store.Infrastructure`)

- `StoreDbContext`: `store.OwnsOne(value => value.CheckoutFields, fields => fields.Property(value => value.EmailRequired)
  .HasColumnName("checkout_email_required").HasDefaultValue(true).ValueGeneratedNever());` y
  `store.Navigation(value => value.CheckoutFields).IsRequired();`. Mismo patrón y mismo motivo que `PaymentMethods` (el centinela y
  el `DEFAULT` para las filas viejas).
- Migración `AddStoreCheckoutFields`: un solo `AddColumn<bool>("checkout_email_required", schema: "store", table: "stores",
  nullable: false, defaultValue: true)`; el `Down`, su `DropColumn`. Las tiendas existentes quedan con `true` (CA-4).

**Store, aplicación** (`Modules.Store.Application`)

- `StoreCheckoutFieldsRequest` (nuevo, `StoreDtos.cs`): `public sealed record StoreCheckoutFieldsRequest(bool? EmailRequired);`.
- `StoreSettingsRequest.CheckoutFields` (nuevo, último parámetro): `StoreCheckoutFieldsRequest? CheckoutFields = null`. Ausente o
  `null` conserva lo guardado (contrato), con el comentario BFF de sus vecinos (el backoffice desplegado no conoce el campo).
  **Dentro del objeto, cada campo `null` también conserva lo guardado**, como `StorePaymentMethodsRequest.PayInStore`: así la
  rebanada 2 suma `DocumentRequired` igual, sin que el backoffice que sólo manda `emailRequired` reciba un 422. No se agrega
  regla de validador ni código de error.
- `UpdateStoreSettingsHandler`: arma
  `var checkoutFields = body.CheckoutFields is { } fields ? new StoreCheckoutFields(fields.EmailRequired ?? store.CheckoutFields.EmailRequired) : store.CheckoutFields;`
  junto a `paymentMethods`, lo pasa en `StoreSettingsInput` y suma `["checkoutFields"] = store.CheckoutFields.ToString()` a
  `Snapshot` (sólo el nombre viaja a la auditoría).
- `StoreCheckoutFieldsDto` (nuevo, `StoreDtos.cs`): `public sealed record StoreCheckoutFieldsDto(bool EmailRequired);`. Viaja
  siempre (BFF: colección de tamaño fijo, «incluso en `true`»), en `StoreSettingsDto.CheckoutFields` y en
  `PublicStoreDto.CheckoutFields`. Comentario en el DTO: el formulario de ajustes pinta el interruptor y el checkout decide si
  marca el correo como obligatorio sin conocer el valor inicial de una tienda.
- `StoreSettingsComposer` y `GetPublicStoreHandler`: `new StoreCheckoutFieldsDto(store.CheckoutFields.EmailRequired)`.
- `PublicBillingInput.Email` pasa a `string?`.
- `PublicOrderRequestBodyValidator`: las reglas del correo dependen del contexto de validación (patrón de
  `OrderEditsValidation` en Quotations, que pasa «pedido de proyecto» por `RootContextData`):
  - `BillingValidator`: `RuleFor(b => b.Email).NotEmpty().When((_, context) => !EmailOptional(context))` en una cadena, y en
    otra `MaximumLength(StoreRequestBilling.EmailMaxLength).EmailAddress().When(b => !string.IsNullOrWhiteSpace(b.Email))`
    (CA-2: mal escrito siempre; `"   "` cuenta como vacío). FluentValidation comparte `RootContextData` con el validador hijo de
    `SetValidator`.
  - Cuerpo: con `createAccount` y el correo opcional, `RuleFor(body => body.Billing!.Email).NotEmpty()
    .When((body, context) => body.Billing is not null && body.CreateAccount is not null && EmailOptional(context))
    .OverridePropertyName("Billing.Email")` (CA-3). Con el correo obligatorio la regla del bloque ya lo dice: se evita el mensaje
    doble en la misma clave.
  - **Sin contexto, el correo es obligatorio**: así siguen iguales `BuyerParityTests`, las pruebas del validador y toda tienda
    que no tocó el ajuste (CA-4).
- `PublicOrderRequestValidation` (nuevo, en `SubmitOrderRequest.cs` o archivo propio): clase estática con
  `public const string EmailOptionalKey = "CheckoutEmailOptional";` y
  `public static Task ValidateAsync(IValidator<PublicOrderRequestBody> validator, PublicOrderRequestBody body, StoreCheckoutFields fields, CancellationToken cancellationToken)`,
  que crea `ValidationContext<PublicOrderRequestBody>.CreateWithOptions(body, options => options.ThrowOnFailures())`, pone la
  clave cuando `!fields.EmailRequired` y valida. Lanza la misma `ValidationException` de hoy → 422 `validation.failed` con
  `errors["billing.email"]`.
- `SubmitOrderRequestHandler.HandleAsync`: `await validator.ValidateAndThrowAsync(body, …)` pasa a
  `await PublicOrderRequestValidation.ValidateAsync(validator, body, store.CheckoutFields, cancellationToken)`, en el mismo
  lugar (antes de la moneda, del reintento y del captcha: el orden de los rechazos no cambia).
  `ResolveBuyerAccountAsync(string storeHost, string? sessionToken, string? billingEmail, …)`: sin correo no pregunta por la
  cuenta verificada (`FindVerifiedAccountAsync` sólo con correo no vacío). `CreateIncompleteAsync` ya acepta `email` nulo.
- `StoreNewCustomer.Email` y `StoreOrderPartyInput.Email` pasan a `string?`; `StoreCheckoutParties` no cambia de lógica.

**Quotations** (`Modules.Quotations.Domain` y `.Application`) — decisión D1 (abajo)

- `OrderParty.IsCompleteWithoutEmail` (nuevo): todo lo de `IsComplete` menos el correo; `IsComplete` pasa a ser
  `IsCompleteWithoutEmail && !string.IsNullOrWhiteSpace(Email)`. Ningún llamador de `IsComplete` cambia.
- `Order`: una sola regla privada para «parte completa» según el origen del pedido,
  `private static bool IsPartyComplete(OrderParty party, OrderSource source) => source == OrderSource.Store ? party.IsCompleteWithoutEmail : party.IsComplete;`
  (o un método de instancia que lea `Source`). La usan los tres puntos que hoy exigen la parte completa en un pedido `Store`:
  `EnsureCreatable` (la entrega), `EnsureBillingRules` (que recibe el origen: la llaman el alta y `SetBilling`) y `SetDelivery`
  (`enforceCompleteness && candidate is not null && !IsPartyComplete(candidate, Source)`). Así el alta (`CreateFromStore`) y la
  edición del asesor (`SetBilling`/`SetDelivery`) de un pedido de la tienda aceptan partes sin correo; **manual, cotización,
  Shopify y mayorista quedan exactamente igual**. Los chequeos de pedidos externos (líneas ~2401, ~2442, ~2541) no se tocan:
  nunca corren sobre un pedido `Store`. El comentario de `CreateFromStore` se corrige.
- Los validadores de la edición no cambian: ninguno exige el correo (verificado arriba). Marcar pagado y facturar no cambian.
- `StoreOrderParty.Email` pasa a `string?` (comentario: «null cuando la tienda tiene el correo opcional y el comprador no lo dio»).

**Bootstrapper**

- `StoreOrdersAdapter.ToParty`: sólo compila con el tipo nuevo.
- `StoreBuyerAccounts.ReplaceProfileAsync`: `BuyerBillingDto` lleva `billing.Email ?? string.Empty`; el completado lo hace Buyers
  (abajo).

**Buyers** — decisión D2 (abajo)

- `ReplaceBuyerProfileFromOrder.ReplaceAsync`: si `profile.Billing.Email` viene vacío, el perfil conserva el correo de
  facturación guardado y, sin perfil guardado, toma el correo de ingreso de la cuenta (`account.Email`, siempre presente). Así el
  perfil de «Mi cuenta» nunca queda sin correo (contrato: «la cuenta siempre tiene correo»). El resto del bloque se reemplaza
  como hoy.

### Decisiones tomadas (2026-12-14, por quien coordina; no bloquean)

- **D1. El correo es opcional en todo pedido de origen `Store`: al crearlo y al editar su facturación o su entrega.** Motivo: la
  necesidad aprobada (<https://trello.com/c/IeFgU8Oz>) dice que el asesor completa el documento en la facturación del pedido de la
  tienda; si `SetBilling` siguiera exigiendo el correo, lo obligaría a inventar uno para guardar el documento. Se acota por origen
  (`OrderSource.Store`): manuales, cotizaciones, Shopify y mayorista no cambian. Se descartó relajarlo sólo en el alta (era la
  recomendación inicial de este spec).
- **D2. Con `updateProfile` y sin correo, el perfil de «Mi cuenta» conserva su correo de facturación guardado o, sin perfil, toma
  el correo de ingreso de la cuenta.** Motivo: el contrato dice que el perfil no cambia y que la cuenta siempre tiene correo;
  un 422 sería un error que el contrato no trae y saltarse la actualización perdería los otros datos que el comprador pidió
  guardar.

**Desviación registrada:** la prueba existente `OrderStoreFactoryTests.AStoreOrderWithoutAPartyEmailIsRejected`
(`tests/Modules/Quotations/Modules.Quotations.UnitTests/OrderStoreFactoryTests.cs`) fijaba el comportamiento viejo y **se
reemplaza** por `AStoreOrderWithoutAPartyEmailIsCreated` (paso 9). Va nombrada, con su archivo y este motivo (D1), en el
comentario de cierre de la tarjeta.

### Pensado para la rebanada 2

`documentRequired` entra como segundo campo de `StoreCheckoutFields` (`bool DocumentRequired = true` en el record, otra columna
`checkout_document_required DEFAULT true`), de `StoreCheckoutFieldsRequest` (`bool? DocumentRequired`, null conserva) y de
`StoreCheckoutFieldsDto`; en el validador, otra clave en `PublicOrderRequestValidation` que lee el mismo `StoreCheckoutFields`.
Nada de esta rebanada se rehace.

### Alternativas descartadas

- **Camino corto: validar el correo obligatorio a mano en el handler** (un `StoreDomainException(validation.failed, …,
  errors["billing.email"])` después de resolver la tienda, con el validador ya sin `NotEmpty`). Rompe la paridad sin contexto con
  `BuyerParityTests`, deja dos lugares para una misma regla de forma y contradice «el validador da el campo» (`CLAUDE.md`).
- **Inyectar el repositorio de la tienda en el validador** (`MustAsync` que relee la tienda). Segunda lectura de la tienda por
  pedido y un validador con I/O; el repo pasa ese dato por `RootContextData` (`OrderEditsValidation`).
- **Un validador por modo (dos clases registradas)**. El escaneo de validadores registra `IValidator<PublicOrderRequestBody>`
  una vez; dos concretas obligan a resolverlas a mano y duplican las reglas.
- **Ponerlo en `CustomerFieldPolicy` (Tenancy)**. Descartado por la tarjeta: relajaría el correo del cliente en todos los
  canales y en la facturación.
- **Relajar `OrderParty.IsComplete` para todos los orígenes**. Un pedido manual o de cotización sin correo dejaría de
  rechazarse; el cambio se acota al origen `Store`.
- **Relajarlo sólo en el alta (`CreateFromStore`) y seguir exigiéndolo al editar.** Obligaría al asesor a inventar un correo
  para completar el documento (D1).
- **Un flag `partyEmailOptional` pasado desde `CreateFromStore`**. Sólo cubre el alta; la edición necesita la misma regla, y el
  origen ya está en el agregado (`Source`), así que la regla se decide por él.
- **Mandar a Quotations un correo de relleno** (p. ej. el de la tienda) para pasar `IsComplete`. Inventa un dato del comprador y
  lo deja en el pedido, en Siigo y en el enlace por correo.
- **Que `emailRequired` ausente dentro del objeto sea 422** (como `paymentMethods.cashOnDelivery`). Sería un error nuevo que el
  contrato no trae, y en la rebanada 2 obligaría a escoger entre romper al backoffice desplegado o tratar los dos campos
  distinto.
- **Saltarse la actualización del perfil cuando no hay correo**. Perdería el resto de los datos que el comprador pidió guardar.

## 3. Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
| --- | --- |
| `StoreCheckoutFields` (objeto de valor con `Default`) | `src/Modules/Store/Modules.Store.Domain/StorePaymentMethods.cs`, `StoreDeliveryMethods.cs` |
| `OnlineStore.CheckoutFields` en constructor, `Configure` y `StateKey` | `src/Modules/Store/Modules.Store.Domain/OnlineStore.cs` (`PaymentMethods`, `DeliveryMethods`) |
| Mapeo owned con `HasDefaultValue(true).ValueGeneratedNever()` | `src/Modules/Store/Modules.Store.Infrastructure/Persistence/StoreDbContext.cs` (bloque `PaymentMethods`) |
| Migración aditiva de una columna booleana con default | `src/Modules/Store/Modules.Store.Infrastructure/Persistence/Migrations/20261213152951_AddStorePaymentMethods.cs` |
| Request «ausente conserva», campo interno «null conserva» | `src/Modules/Store/Modules.Store.Application/StoreDtos.cs` (`StorePaymentMethodsRequest.PayInStore`) y `UpdateStoreSettings.cs` líneas 256-265 |
| DTO que viaja siempre | `StoreDtos.cs` (`StorePaymentMethodsDto`), `StoreSettingsComposer.cs`, `PublicStoreDtos.cs` / `GetPublicStore.cs` |
| Validación con dato externo por `RootContextData` | `src/Modules/Quotations/Modules.Quotations.Application/OrderEdits.cs` (`OrderEditsValidation.ValidateAsync`, `ProjectOrderKey`) |
| Texto opcional del bloque congelado | `src/Modules/Store/Modules.Store.Domain/StoreText.cs` (`Optional`) |
| Regla del dominio de Quotations que cambia por origen | `Order.CreateExternal` (rechaza `OrderSource.Store` por origen) y `Build(…, allowNoClient: true)` de `CreateFromWholesale` (`src/Modules/Quotations/Modules.Quotations.Domain/Order.cs`) |
| Edición, pagado y facturación por HTTP | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderApiTests.cs` y `BilledCustomerFieldsApiTests.cs` (rutas `PUT …/orders/{id}`, `mark-paid`, `invoice`) |
| Pruebas de dominio de la tienda | `tests/Modules/Store/Modules.Store.UnitTests/OnlineStoreTests.cs` (`ANewStoreAcceptsCashOnDeliveryAndNotTransfer`) |
| Pruebas del handler de ajustes | `tests/Modules/Store/Modules.Store.UnitTests/StoreSettingsHandlerTests.cs` (`AnAbsentPaymentMethodsKeepsTheSavedOnes`, `ChangingThePaymentMethodsAuditsTheField`) |
| Pruebas de persistencia | `tests/Modules/Store/Modules.Store.IntegrationTests/StorePersistenceTests.cs` (`PaymentMethodsRoundTripAndANewStoreSavesFalse`, `APreExistingStoreRowAcceptsCashOnDeliveryOnly`) |
| Prueba de API de ajustes con evidencia | `StoreSettingsApiTests.PaymentMethodsRoundTripAndAnAbsentValueKeepsThem` y `PutWithEvidenceAsync` |
| Prueba del `GET` público con evidencia | `PublicCatalogApiTests.ThePublicStoreListsOnlyTheEnabledPaymentMethods` |
| Pruebas del validador | `tests/Modules/Store/Modules.Store.UnitTests/SubmitOrderRequestValidatorTests.cs` |
| Pruebas del handler del checkout | `tests/Modules/Store/Modules.Store.UnitTests/SubmitOrderRequestHandlerTests.cs` (`WithoutASessionTheBuyerAccountsAreNotAsked`, `TheOrderDraftCarriesTheKeyAndTheParties`) con `CheckoutRig.cs` |
| Checkout de punta a punta | `PublicOrderRequestApiTests.ASubmissionWithoutEmailIs422WithTheField`, `AnIncompleteCustomerWithTheDocumentIsCompletedUnderAnyFieldPolicy`; evidencia como `PublicCartQuoteApiTests.TheQuoteAddsTheShippingPriceOfTheCartCurrency` |
| Pedido de la tienda en el dominio de Quotations | `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrderStoreFactoryTests.cs` |
| Perfil desde el pedido | `tests/Modules/Store/Modules.Store.IntegrationTests/PublicOrderBuyerAccountApiTests.cs` (`UpdateProfileReplacesTheProfileWithTheOrderBlocks`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: **el `Up` de una migración nunca borra datos**. `AddStoreCheckoutFields` sólo agrega una columna
  con default; antes del merge se revisa y se le informa al owner (aunque no borre). TDD con RED y GREEN literales; no inventar
  campos ni códigos; conventional commits con `Session:` y `Co-Authored-By:`; editar `.cs` con la herramienta de edición, nunca
  con `Set-Content`.
- `CLAUDE.md` § Convenciones del backend: **BFF** (el DTO `checkoutFields` viaja siempre, con el motivo escrito en el DTO);
  **el 422 de validación lleva el mapa `errors`** y sale del validador de FluentValidation, nunca armado a mano en el handler;
  aislamiento de tenant en el `PUT`/`GET` de ajustes (ya existe en `StoreAuthorization.EnsureAsync`, no se toca).
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador hace TDD filtrado por nombre de prueba y **no corre el
  gate**; el plan se ejecuta en bloques (§ 6), una revisión por bloque.
- `.claude/rules/build-y-despliegue.md`: migración **expand/contract**, ésta es aditiva y sin corte (un pod viejo no mapea la
  columna y sus inserciones toman el `DEFAULT true`); se genera con el factory de diseño:
  `dotnet ef migrations add AddStoreCheckoutFields --project src/Modules/Store/Modules.Store.Infrastructure --context StoreDbContext -o Persistence/Migrations`.
- `.claude/rules/buyers-store.md`: **`BuyerParityTests` ata `PublicOrderRequestBodyValidator` con `BuyerProfileValidator`** —
  por eso el validador sin contexto sigue exigiendo el correo; **el enlace pedido-cuenta lo decide el correo de facturación**
  (sólo verificado): un pedido sin correo no se enlaza por correo, sólo por sesión, y no se agrega otro camino automático.
- `.claude/rules/customers.md`: `MergeForStore` completa sólo lo que está en blanco; un correo nulo de la tienda no pisa el del
  cliente. No se toca Customers.
- `.claude/rules/sql-entre-modulos.md` (se carga por `**/Migrations/**` y `src/Bootstrapper/**`): no se agrega SQL crudo entre
  módulos. Lo verificado: `StoreTenantDataPurger` borra la fila entera de `store.stores` (la columna nueva no lo afecta) y
  `LinkStoreOrdersByBillingEmailAsync` compara por `email` con `=` (un `NULL` nunca enlaza).
- `.claude/rules/quotations-pos-catalog.md` (se carga por `src/Modules/Quotations/**`): no trae regla sobre las partes del
  pedido; aplica por ruta al tocar `Order.cs` y `OrderParty.cs`.

## 5. Archivos

Producción:

- `src/Modules/Store/Modules.Store.Domain/StoreCheckoutFields.cs` (nuevo): el objeto de valor y su `Default`.
- `src/Modules/Store/Modules.Store.Domain/OnlineStore.cs`: propiedad `CheckoutFields`, inicial en el constructor, `Configure` y `StateKey`.
- `src/Modules/Store/Modules.Store.Domain/StoreSettingsInput.cs`: parámetro `CheckoutFields` (null conserva).
- `src/Modules/Store/Modules.Store.Domain/StoreRequestBilling.cs`: `Email` opcional (`string?`, `StoreText.Optional`).
- `src/Modules/Store/Modules.Store.Infrastructure/Persistence/StoreDbContext.cs`: mapeo owned `checkout_email_required`.
- `src/Modules/Store/Modules.Store.Infrastructure/Persistence/Migrations/<timestamp>_AddStoreCheckoutFields.cs` y `.Designer.cs` (nuevos) y `StoreDbContextModelSnapshot.cs`: la columna.
- `src/Modules/Store/Modules.Store.Application/StoreDtos.cs`: `StoreCheckoutFieldsRequest`, `StoreSettingsRequest.CheckoutFields`, `StoreCheckoutFieldsDto`, `StoreSettingsDto.CheckoutFields`.
- `src/Modules/Store/Modules.Store.Application/UpdateStoreSettings.cs`: resolver `checkoutFields`, pasarlo al input, `Snapshot`.
- `src/Modules/Store/Modules.Store.Application/StoreSettingsComposer.cs`: el DTO en `GET`/`PUT`.
- `src/Modules/Store/Modules.Store.Application/PublicStoreDtos.cs` y `GetPublicStore.cs`: `PublicStoreDto.CheckoutFields`.
- `src/Modules/Store/Modules.Store.Application/SubmitOrderRequest.cs`: `PublicBillingInput.Email` anulable, reglas del correo por contexto, `PublicOrderRequestValidation`, handler con el contexto y la búsqueda de cuenta sin correo.
- `src/Modules/Store/Modules.Store.Application/IStoreCustomerDirectory.cs`: `StoreNewCustomer.Email` anulable.
- `src/Modules/Store/Modules.Store.Application/IStoreOrders.cs`: `StoreOrderPartyInput.Email` anulable.
- `src/Modules/Quotations/Modules.Quotations.Domain/OrderParty.cs`: `IsCompleteWithoutEmail`.
- `src/Modules/Quotations/Modules.Quotations.Domain/Order.cs`: `IsPartyComplete` por origen en `EnsureCreatable`, `EnsureBillingRules` (alta y `SetBilling`) y `SetDelivery`; comentario de `CreateFromStore`, `SetBilling` y `SetDelivery`.
- `src/Modules/Quotations/Modules.Quotations.Application/IStoreOrderGateway.cs`: `StoreOrderParty.Email` anulable y su comentario.
- `src/Bootstrapper/StoreOrdersAdapter.cs`: compila con los tipos nuevos (sin lógica).
- `src/Bootstrapper/StoreBuyerAccounts.cs`: `billing.Email ?? string.Empty` hacia `BuyerBillingDto`.
- `src/Modules/Buyers/Modules.Buyers.Application/ReplaceBuyerProfileFromOrder.cs`: completa el correo vacío con el guardado o el de la cuenta (D2).

Pruebas:

- `tests/Modules/Store/Modules.Store.UnitTests/OnlineStoreTests.cs`: inicial, conservar, versión.
- `tests/Modules/Store/Modules.Store.UnitTests/StoreSettingsHandlerTests.cs` (y `StoreSettingsTestDoubles.cs` si hace falta): `PUT` conserva y audita, `GET` trae el valor.
- `tests/Modules/Store/Modules.Store.IntegrationTests/StorePersistenceTests.cs`: ida y vuelta de la columna y fila previa con `true`.
- `tests/Modules/Store/Modules.Store.IntegrationTests/StoreSettingsApiTests.cs`: ida y vuelta por HTTP, con evidencia.
- `tests/Modules/Store/Modules.Store.IntegrationTests/PublicCatalogApiTests.cs`: el `GET` público, con evidencia.
- `tests/Modules/Store/Modules.Store.UnitTests/SubmitOrderRequestValidatorTests.cs`: reglas del correo con y sin contexto.
- `tests/Modules/Store/Modules.Store.UnitTests/SubmitOrderRequestHandlerTests.cs` (y `CheckoutRig.cs`): pedido sin correo, sin búsqueda de cuenta.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrderStoreFactoryTests.cs`: el caso `AStoreOrderWithoutAPartyEmailIsRejected` **cambia** a aceptado (desviación registrada, D1).
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrderTests.cs`: el manual sin correo sigue rechazado al crear y al editar; la facturación y la entrega de un pedido de la tienda se editan sin correo; pagado y facturado sin correo.
- `tests/Modules/Store/Modules.Store.IntegrationTests/PublicOrderRequestApiTests.cs`: CA-1, CA-2, CA-3 de punta a punta, con evidencia; el pedido sin correo se edita (documento), se marca pagado y se factura por HTTP; `ASubmissionWithoutEmailIs422WithTheField` queda intacta (CA-4).
- `tests/Modules/Store/Modules.Store.IntegrationTests/PublicOrderBuyerAccountApiTests.cs`: `updateProfile` sin correo conserva el del perfil (D2).
- `tests/Bootstrapper/Bootstrapper.UnitTests/BuyerParityTests.cs` y `StoreOrdersAdapterTests.cs`: sin cambios de caso; sólo lo que haga falta para compilar.

## 6. Pasos

Tres bloques, un implementador por bloque. Cada paso: la prueba primero (RED con su salida literal; si el fallo esperado es de
compilación, la evidencia es la salida del build), luego el cambio (GREEN). La integración se filtra por nombre
(`--filter "FullyQualifiedName~<Prueba>"`, motor Kiri en Windows: `-e DOCKER_HOST=npipe://./pipe/kiri`). La clase completa
corre una vez al final de cada bloque.

### Bloque 1: el ajuste de la tienda (CA-4 del lado de los ajustes; contrato de `PUT`/`GET`)

1. **Dominio.** En `OnlineStoreTests`:
   - `ANewStoreRequiresTheCheckoutEmail`: `OnlineStore.CreateEmpty(...)` tiene `CheckoutFields.EmailRequired == true`.
   - `ConfigureWithoutCheckoutFieldsKeepsTheSavedOnes`: `Configure` con `CheckoutFields = new StoreCheckoutFields(false)` y
     después con el mismo input y `CheckoutFields = null` → sigue `false`.
   - `ChangingOnlyTheCheckoutEmailBumpsTheVersion`: tienda ya guardada (versión 1); `Configure` con el mismo input salvo
     `CheckoutFields = new(false)` devuelve `true` y la versión queda en 2; repetirlo devuelve `false` y la versión no se mueve.

   RED: no compila (`StoreCheckoutFields` no existe). GREEN: `StoreCheckoutFields`, `OnlineStore.CheckoutFields` (constructor,
   `Configure`, `StateKey`), `StoreSettingsInput.CheckoutFields = null`.

2. **Persistencia.** En `StorePersistenceTests`:
   - `CheckoutFieldsRoundTripAndANewStoreSavesFalse`: una tienda nueva guardada con `EmailRequired = false` se relee `false`
     (el centinela no se come el `false`); cambiarla a `true` y releer da `true`.
   - `APreExistingStoreRowRequiresTheEmail`: una fila insertada sin la columna (como `APreExistingStoreRowAcceptsCashOnDeliveryOnly`)
     se lee con `EmailRequired == true`.

   RED: falla (sin mapeo la propiedad no se guarda / la columna no existe). GREEN: mapeo owned en `StoreDbContext` y la
   migración `AddStoreCheckoutFields` generada con el factory de diseño. Revisar el `Up` a mano: un `AddColumn` y nada más.

3. **`PUT` y `GET` de ajustes, aplicación.** En `StoreSettingsHandlerTests`:
   - `TheSettingsCarryTheCheckoutFields`: el `GET` de una tienda nunca guardada trae `CheckoutFields.EmailRequired == true`.
   - `AnAbsentCheckoutFieldsKeepsTheSavedValue`: guardada con `emailRequired: false`, un `PUT` sin `CheckoutFields` responde
     `false`.
   - `CheckoutFieldsWithoutEmailRequiredKeepsTheSavedValue`: guardada con `false`, un `PUT` con
     `new StoreCheckoutFieldsRequest(EmailRequired: null)` responde `false`.
   - `ChangingTheCheckoutEmailAuditsTheField`: `changedFields` de la auditoría contiene `"checkoutFields"` y no el valor.

   RED: no compila (`StoreCheckoutFieldsRequest`, `StoreSettingsDto.CheckoutFields`). GREEN: request, DTO, handler
   (`checkoutFields` junto a `paymentMethods`), `Snapshot`, `StoreSettingsComposer`.

4. **`PUT` y `GET` de ajustes, HTTP.** En `StoreSettingsApiTests`, `CheckoutFieldsRoundTripAndAnAbsentValueKeepsThem`:
   - `GET` nunca guardada → `checkoutFields.emailRequired == true` (CA-4).
   - `PUT` con `checkoutFields = new { emailRequired = false }` hecho con `PutWithEvidenceAsync(..., "store_settings_checkout_email_optional.json")`
     → 200 y `checkoutFields.emailRequired == false`.
   - `PUT` sin `checkoutFields` (con el `If-Match` de la versión guardada) → 200 y sigue `false`; el `GET` también.

   RED: falla la aserción del JSON (o compila en rojo si se corre antes del paso 3). GREEN: lo del paso 3 ya lo cubre; si falla,
   es el binding o el composer.

5. **`GET` público.** En `PublicCatalogApiTests`, `ThePublicStoreSaysWhetherTheCheckoutEmailIsRequired`:
   - Fixture por defecto → `checkoutFields.emailRequired == true`.
   - Fixture con `(_, body) => body["checkoutFields"] = new { emailRequired = false }`, `GET` de `Url("/")` con un
     `HttpRequestMessage` y `ApiEvidence.WriteAsync("public_store_checkout_email_optional.json", request, null, response)` → 200 y
     `checkoutFields.emailRequired == false`.

   RED: la clave no existe en el JSON. GREEN: `PublicStoreDto.CheckoutFields` y `GetPublicStoreHandler`.

### Bloque 2: el checkout sin correo (CA-1, CA-2, CA-3; CA-4 del lado del pedido)

6. **Validador.** En `SubmitOrderRequestValidatorTests` (un helper `Errors(body, StoreCheckoutFields fields)` que valida con el
   contexto de `PublicOrderRequestValidation`, sin `ThrowOnFailures` o capturando la `ValidationException`):
   - `ABillingBlockWithoutEmailIsInvalid` (ya existe, sin contexto) sigue en verde: es la guarda de CA-4 y de la paridad.
   - `WithTheEmailRequiredABillingBlockWithoutEmailIsInvalid`: contexto con `EmailRequired = true` → `Billing.Email`.
   - `WithTheEmailOptionalABillingBlockWithoutEmailIsValid` (`[Theory]` con `null`, `""` y `"   "`) → sin errores.
   - `WithTheEmailOptionalAMalformedEmailIsStillInvalid`: `"no-es-un-correo"` → `Billing.Email` (CA-2).
   - `WithTheEmailOptionalAnEmailOver254IsInvalid` → `Billing.Email`.
   - `WithTheEmailOptionalCreateAccountWithoutEmailIsInvalidOnTheEmail`: `createAccount` válido y correo `null` →
     exactamente una falla con `PropertyName == "Billing.Email"` (CA-3).
   - `WithTheEmailRequiredCreateAccountWithoutEmailReportsTheEmailOnce`: sin correo y con `createAccount` → una sola falla en
     `Billing.Email`.

   RED: no compila (`PublicOrderRequestValidation`, `PublicBillingInput.Email` anulable). GREEN: `PublicBillingInput.Email` a
   `string?`, `PublicOrderRequestValidation` con la clave y las reglas del § 2. Correr también
   `BuyerParityTests` (unitaria, `tests/Bootstrapper/Bootstrapper.UnitTests`): sigue en verde sin tocarla.

7. **Dominio del bloque congelado.** En `StoreCheckoutBlocksTests`:
   - `ABillingBlockWithoutEmailIsBuiltWithoutEmail`: `new StoreRequestBilling(..., email: null, ...)` y con `"  "` dejan
     `Email == null`.
   - `ABillingEmailIsTrimmed`: `" ana@test.co "` → `"ana@test.co"`.

   RED: lanza `StoreDomainException`. GREEN: `StoreRequestBilling.Email` con `StoreText.Optional`.

8. **Handler del checkout.** En `SubmitOrderRequestHandlerTests` (con `CheckoutRig` sembrando la tienda con
   `CheckoutFields = new(false)` vía `StoreSettingsInput`):
   - `WithTheEmailOptionalAnOrderWithoutEmailIsCreatedWithoutEmail`: cuerpo con `Billing.Email = null` → `Created == true`;
     el borrador que recibe `IStoreOrders.CreateAsync` lleva `Billing.Email == null` y `Shipping.Email == null`; el
     `StoreNewCustomer` que recibe `IStoreCustomerDirectory.CreateAsync` lleva `Email == null`.
   - `WithTheEmailRequiredAnOrderWithoutEmailIs422AndCallsNoCaptcha`: tienda por defecto, correo `null` →
     `ValidationException` con `Billing.Email`; el captcha no se llamó y no se escribió nada (CA-4).
   - `WithoutAnEmailTheVerifiedAccountIsNotAsked`: sin sesión y sin correo, el borrador lleva `BuyerAccountId == null` y el doble
     de `IStoreBuyerAccounts` no recibió `FindVerifiedAccountIdAsync` (como `WithoutASessionTheBuyerAccountsAreNotAsked`).
   - `WithTheEmailOptionalAMalformedEmailIs422`: correo `"x@"` → `ValidationException` en `Billing.Email` (CA-2).

   RED: no compila (`StoreNewCustomer.Email`, `StoreOrderPartyInput.Email`) o falla la validación sin contexto. GREEN: el
   handler llama a `PublicOrderRequestValidation.ValidateAsync(validator, body, store.CheckoutFields, …)`;
   `ResolveBuyerAccountAsync` con `string? billingEmail` y sin búsqueda si está vacío; `StoreNewCustomer.Email` y
   `StoreOrderPartyInput.Email` a `string?`.

9. **Quotations: el pedido de la tienda vive sin correo (D1).** En `OrderStoreFactoryTests`:
   - `AStoreOrderWithoutAPartyEmailIsRejected` **se reemplaza** por `AStoreOrderWithoutAPartyEmailIsCreated`: facturación y
     entrega con `Email = null` → el pedido se crea y las dos partes quedan con `Email == null` (desviación registrada en § 2).
   - `AStoreOrderStillRequiresTheShippingAddress` y `AStoreOrderStillRequiresTheBillingTaxProfile` siguen en verde: sólo el
     correo se vuelve opcional.

   En `OrderTests`:
   - `EditingTheBillingOfAStoreOrderWithoutEmailIsSaved`: pedido de la tienda creado sin correo; `SetBilling` con la parte sin
     correo y con documento nuevo (`IdentificationType = Cc`, `IdentificationNumber = "1020304050"`), `enforceCompleteness: true`
     → devuelve `true` y `Billing.IdentificationNumber == "1020304050"`, `Billing.Email == null`.
   - `EditingTheDeliveryOfAStoreOrderWithoutEmailIsSaved`: `SetDelivery(false, parte de entrega sin correo con otra dirección,
     …, enforceCompleteness: true)` → `true`, `Shipping.Email == null`.
   - `AStoreOrderStillRequiresTheBillingNameAndPhoneWhenEdited`: `SetBilling` sin teléfono → `order.billing.party_incomplete`.
   - `AManualOrderWithoutABillingEmailIsStillRejected`: `Order.CreateManual` con facturación sin correo →
     `order.billing.party_incomplete`.
   - `EditingTheBillingOfAManualOrderStillAsksForTheEmail`: pedido manual; `SetBilling` sin correo → `order.billing.party_incomplete`.
   - `EditingTheDeliveryOfAManualOrderStillAsksForTheEmail`: pedido manual; `SetDelivery` con entrega sin correo →
     `ExternalOrderErrors.ShippingPartyIncomplete`.
   - `AStoreOrderWithoutEmailIsMarkedPaidAndInvoiced`: pedido de la tienda sin correo; `MarkPaid(...)` y luego
     `Invoice(...)` no lanzan y dejan `PaymentStatus == FullPaymentReceived` e `InvoicedAt` puesto (guarda: el agregado no mira el
     correo).

   RED: `AStoreOrderWithoutAPartyEmailIsCreated` lanza `ShippingPartyIncomplete` y las dos `…WithoutEmailIsSaved` lanzan
   `party_incomplete`. GREEN: `OrderParty.IsCompleteWithoutEmail`, `IsPartyComplete` por origen en `EnsureCreatable`,
   `EnsureBillingRules` y `SetDelivery`, comentarios, `StoreOrderParty.Email` a `string?`; `StoreOrdersAdapter` compila. Las de
   pedido manual y la de pagado/facturado son guardas: pasan desde el principio y se dejan escritas como tales (no son RED).

10. **Perfil de «Mi cuenta» (D2).** En `PublicOrderBuyerAccountApiTests`, `UpdateProfileWithoutEmailKeepsTheSavedProfileEmail`:
    tienda con `checkoutFields.emailRequired = false`, comprador con sesión y perfil guardado (correo de seed del harness); pedido
    con `updateProfile: true` y `billing.email = null` → 201, `buyerSessionRejected == false`, y el `GET` del perfil trae los
    datos nuevos del bloque con el **mismo correo de facturación** que tenía. Segundo caso en la misma prueba o aparte
    (`UpdateProfileWithoutEmailAndWithoutProfileUsesTheAccountEmail`): sin perfil guardado, el correo del perfil es el de la
    cuenta.

    RED: el perfil queda con correo vacío. GREEN: `StoreBuyerAccounts` manda `billing.Email ?? string.Empty`;
    `ReplaceBuyerProfileFromOrder.ReplaceAsync` completa el correo vacío con el guardado o con `account.Email`.

11. **Punta a punta.** En `PublicOrderRequestApiTests` (con `OpenRigAsync((_, body) => body["checkoutFields"] = new { emailRequired = false })`
    y el `SubmitAsync` de la clase, armando el `HttpRequestMessage` para la evidencia como `PublicCartQuoteApiTests`):
    - `AnOrderWithoutEmailEntersWhenTheStoreMakesItOptional` (CA-1): `billing.email = null` →
      `ApiEvidence.WriteAsync("order_request_without_email_when_optional.json", …)`; 201; el pedido (`LoadOrderAsync`) tiene
      `Billing.Email == null`; en `customers.customers` el cliente del pedido tiene `completeness = 'Complete'`,
      `identification_number = '123456'` y `email IS NULL`. Repetir con `billing.email = ""` en un `[Theory]` o en otra prueba
      (`AnEmptyEmailAlsoEntersWhenOptional`), sin evidencia.
    - `AMalformedEmailIs422EvenWhenOptional` (CA-2): `billing.email = "no-es-un-correo"` →
      `ApiEvidence.WriteAsync("order_request_malformed_email_when_optional.json", …)`; 422, `code == "validation.failed"`,
      `errors["billing.email"]` presente; captcha sin llamadas; cero pedidos.
    - `CreateAccountWithoutEmailIs422OnTheEmail` (CA-3): correo opcional, `billing.email = null` y
      `createAccount = new { password = "una-contrasena-larga", acceptsDataPolicy = true }` →
      `ApiEvidence.WriteAsync("order_request_create_account_without_email.json", …)`; 422, `validation.failed`,
      `errors["billing.email"]`; cero pedidos; ningún `store.buyer-signup-requested.v1` en `platform.outbox_messages`.
    - `AStoreOrderWithoutEmailIsEditedMarkedPaidAndInvoiced` (D1): con el pedido creado sin correo, un cliente del tenant con
      los permisos de pedidos que piden las rutas (`rig.Fixture.Settings.ClientFor(Tenant, …)`; los permisos exactos se leen en
      `src/Modules/Quotations/Modules.Quotations.Api/OrderEndpoints.cs`, sin inventar) hace: `PUT …/orders/{id}` con
      `If-Match` y sólo el bloque `billing` cambiando el documento, con `party.email = null` → 200 y el detalle trae el documento
      nuevo y `email` nulo; `POST …/orders/{id}/mark-paid` → 200; `POST …/orders/{id}/invoice` → 200 (facturación manual, sin
      Siigo). Sin evidencia: es guarda, no contrato nuevo.
    - CA-4: `ASubmissionWithoutEmailIs422WithTheField` (ya existe, tienda por defecto) queda **sin tocar** y en verde; el resto
      de la clase corre al final del bloque.

    RED: el 201 falla con 422 (Quotations o validador) si se corre antes de los pasos 6-9; corrido en orden, cada prueba
    nueva se escribe y se ve fallar antes de su paso. GREEN: los pasos 6-10.

### Bloque 3: cierre

12. Correr las clases completas tocadas, una vez: `OrderStoreFactoryTests`, `OrderTests`, `SubmitOrderRequestValidatorTests`,
    `SubmitOrderRequestHandlerTests`, `BuyerParityTests`, `StoreOrdersAdapterTests` (unitarias) y, de integración, una por una,
    `StorePersistenceTests`, `StoreSettingsApiTests`, `PublicCatalogApiTests`, `PublicOrderRequestApiTests`,
    `PublicOrderBuyerAccountApiTests`, más `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/StoreOrderGatewayTests`.
    `dotnet build` de `src/Api` sin pipe. El gate (`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama.

Archivos de evidencia esperados en `TestResults/evidencia/` (contrato de `docs/evidencia.md` del plugin: `{ prueba, peticion,
respuesta }`, escritos por `ApiEvidence.WriteAsync` de `tests/Shared/ApiEvidence.cs`, sólo con datos de seed del harness):

| Archivo | Prueba que lo deja | Muestra |
| --- | --- | --- |
| `store_settings_checkout_email_optional.json` | `StoreSettingsApiTests.CheckoutFieldsRoundTripAndAnAbsentValueKeepsThem` | `PUT /store/settings` con `checkoutFields.emailRequired: false` → 200 |
| `public_store_checkout_email_optional.json` | `PublicCatalogApiTests.ThePublicStoreSaysWhetherTheCheckoutEmailIsRequired` | `GET` público con `checkoutFields.emailRequired: false` |
| `order_request_without_email_when_optional.json` | `PublicOrderRequestApiTests.AnOrderWithoutEmailEntersWhenTheStoreMakesItOptional` | `POST /order-requests` sin correo → 201 (CA-1) |
| `order_request_malformed_email_when_optional.json` | `PublicOrderRequestApiTests.AMalformedEmailIs422EvenWhenOptional` | 422 `validation.failed` en `billing.email` (CA-2) |
| `order_request_create_account_without_email.json` | `PublicOrderRequestApiTests.CreateAccountWithoutEmailIs422OnTheEmail` | 422 `validation.failed` en `billing.email` (CA-3) |

Cobertura de criterios: CA-1 → pasos 6, 7, 8, 9, 11; CA-2 → pasos 6, 8, 11; CA-3 → pasos 6, 11; CA-4 → pasos 1, 2, 4, 5, 6
(guarda sin contexto), 8 y `ASubmissionWithoutEmailIs422WithTheField`. D1 (edición, pagado y facturado) → pasos 9 y 11;
D2 → paso 10.

D1 y D2 están tomadas (§ 2, «Decisiones tomadas»): los pasos 9, 10 y 11 las implementan.

## 7. Atajos prohibidos

- **Evidencia tomada a mano**: un `curl`, Postman o una captura. Los cinco `.json` los deja `ApiEvidence.WriteAsync` desde las
  pruebas nombradas.
- **Datos reales en una captura o un `.json`: sólo datos de seed** del harness (`ana@test.co`, documento `123456`, el tenant del
  fixture).
- Mandar a Quotations o al perfil un **correo de relleno** (el de la tienda, `sin-correo@…`, el del asesor) para pasar
  `OrderParty.IsComplete` o el perfil.
- **Relajar `OrderParty.IsComplete` para todos los orígenes**, o cambiar `EnsureBillingRules`/`SetDelivery` sin mirar el origen:
  el pedido manual, el de cotización y el de Shopify dejarían de exigir correo.
- **Saltarse la regla en la edición pasando `enforceCompleteness: false`** desde `OrderEdits` para los pedidos `Store`: apagaría
  también el nombre, el teléfono, la dirección y la ciudad.
- **Validar «correo obligatorio» a mano en el handler** con un `StoreDomainException` armado, o dejar el validador sin
  `NotEmpty` cuando no hay contexto: rompe `BuyerParityTests` y CA-4.
- **Leer la tienda dentro del validador** (inyectar `IOnlineStoreRepository` o `StorefrontResolver`): el dato llega por
  `RootContextData`.
- **Borrar o reescribir `ASubmissionWithoutEmailIs422WithTheField`** o `ABillingBlockWithoutEmailIsInvalid`: son la guarda de
  CA-4.
- **Mover el ajuste a `CustomerFieldPolicy` o a Tenancy**, o tocar las reglas de completitud de Customers.
- Callar la nulabilidad con `!` o `?? string.Empty` en el camino del pedido (`StoreRequestBilling`, partes, cliente): el `null`
  viaja como `null`. La única excepción es `BuyerBillingDto`, que Buyers completa en el paso 10.
- **Una migración que haga `UPDATE` de filas**, que agregue la columna sin `DEFAULT true` o que la deje anulable: las tiendas
  existentes tienen que quedar con el correo obligatorio sin escribir datos.
- Leer `checkoutFields` ausente, o `emailRequired: null` dentro del objeto, como `false`.
- Escribir la prueba de RED después del cambio, o reportar «verde» con un `dotnet build | tail` (el exit code es el de `tail`).

## 8. Lo que queda al criterio del implementador

- El nombre de la clave de `RootContextData` y si `PublicOrderRequestValidation` va en `SubmitOrderRequest.cs` o en su propio
  archivo; `internal` o `public` según lo pidan las pruebas (`Modules.Store.UnitTests` ya tiene `InternalsVisibleTo`).
- Si `PublicStoreDto` reutiliza `StoreCheckoutFieldsDto` o lleva un record público propio con el mismo campo (el contrato es el
  mismo JSON).
- La posición del parámetro nuevo en los records posicionales (`StoreSettingsDto`, `PublicStoreDto`) y cómo se ajustan las
  pruebas que los construyen.
- Los textos de los mensajes de validación (en español, tuteando), siempre que la clave sea `billing.email` y el código
  `validation.failed`.
- El nombre de la regla por origen en `Order` (`IsPartyComplete` u otro claro) y si es estática con el origen como parámetro o
  de instancia leyendo `Source`.
- Cómo se siembra la tienda con el correo opcional en `CheckoutRig` y cómo se organizan los casos en `[Theory]` o en pruebas
  separadas.
- El timestamp de la migración (lo pone `dotnet ef`).
