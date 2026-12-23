# Tienda: documento opcional en el checkout y exigido antes de facturar

Tarjeta: «479 - [backend] Tienda: documento opcional en el checkout y exigido antes de facturar». Necesidad:
<https://trello.com/c/IeFgU8Oz>. Rebanada 2 de 2 (la 1, correo opcional, ya está en `develop`: merge `698f04210`, spec
`2026-12-14-store-optional-checkout-email-design.md`). Habilita <https://trello.com/c/RavLAUNg> y <https://trello.com/c/TenHhKFw>.
Rama: `feature/store-optional-document`. Contrato aprobado por el owner el 2026-12-14 (en <https://trello.com/c/IeFgU8Oz>).
Migraciones: **una, aditiva** (Store: una columna `boolean NOT NULL DEFAULT true` en `store.stores`), sin corte.

## 1. Qué y por qué

Pedido literal de la tarjeta:

> El tenant decide si el documento (tipo y número) del checkout es obligatorio u opcional; hoy es obligatorio fijo. Con documento
> opcional, la exigencia de documento al facturar debe cubrir también los pedidos de la tienda.

Contrato aprobado (copia de la tarjeta):

- `PUT` y `GET …/store/settings` y `GET /api/v1/public/stores/{host}`, cambian: `checkoutFields` suma `documentRequired: bool`, por
  defecto `true`; ausente en el PUT conserva lo guardado.
- `POST …/order-requests`, cambia: `billing.identificationType` y `billing.identificationNumber` pueden ir nulos o vacíos, los dos
  juntos.
- Perfil de «Mi cuenta» del comprador, cambia: acepta documento vacío cuando es opcional. El correo sigue obligatorio ahí.
- Marcar pagado y facturar, cambia el alcance: `order.order.billed_document_required` aplica también a pedidos de la tienda cuando el
  tenant exige documento al facturar.
- Errores: `422 validation.failed` en `billing.identificationType` o `billing.identificationNumber` (el que falte), ya existe, no
  cambia.
- Lo que no cambia: pedidos manuales y de Shopify, `CustomerFieldPolicy`.

Criterios de aceptación (copia de la tarjeta):

- **CA-1.** Con el documento opcional, un pedido sin documento entra y crea un cliente incompleto, sin buscarlo por correo ni
  teléfono.
- **CA-2.** Sólo tipo o sólo número responde `422` en el que falta.
- **CA-3.** Si el tenant exige documento al facturar, marcar pagado o facturar un pedido de la tienda sin documento responde
  `order.order.billed_document_required`; al completar el documento en la facturación del pedido, pasa.
- **CA-4.** Los pedidos manuales y de Shopify se comportan como hoy.
- **CA-5.** Con documento opcional, «Mi cuenta» guarda el perfil sin documento.

Fuera de esta rebanada: correo opcional (rebanada 1, ya mergeada). Términos: ninguno (la tarjeta lo dice; `docs/glosario.md` no
define «campos del checkout»).

Prototipo: no (la tarjeta no trae prototipo).

Necesidad: <https://trello.com/c/IeFgU8Oz>

Evidencia: API

## 2. Diseño

### Lo verificado en el código

Rutas del worktree. Lo que hoy depende de que el documento exista, de punta a punta:

| Dónde | Qué hace con el documento | Qué pasa sin documento |
| --- | --- | --- |
| `src/Modules/Store/Modules.Store.Application/SubmitOrderRequest.cs`, `PublicOrderRequestBodyValidator.BillingValidator` (líneas 163-178) | `IdentificationType`: `NotEmpty().Must(type is null \|\| IsKnown)`; `IdentificationNumber`: `NotEmpty().MaximumLength(32)`; forma numérica y tipo por país sólo con tipo conocido | 422 `validation.failed` en `billing.identificationType`/`billing.identificationNumber`. El validador ya recibe el contexto de la tienda por `PublicOrderRequestValidation.ValidateAsync` (rebanada 1, clave `EmailOptionalKey` en `RootContextData`). |
| `PublicBillingInput.IdentificationType`/`IdentificationNumber` | `string`, no anulables | El JSON `null` se enlaza igual (hoy cae en `NotEmpty`). |
| `src/Modules/Store/Modules.Store.Domain/StoreRequestBilling.cs` | `StoreText.Required` para tipo y número, más tipo conocido, tipo por país y forma numérica | Lanza `StoreDomainException(validation.failed)`. No se persiste (no está en `StoreDbContext`). |
| `SubmitOrderRequestHandler.ResolveCustomerAsync` | Busca por documento (`FindByDocumentAsync`), si no hay crea completo (`CreateAsync`), y si no se puede cae a `CreateIncompleteAsync(name, phone, email, country)` | Sin documento no hay a quién buscar. `CreateIncompleteAsync` ya existe y **no busca** por correo ni por teléfono: `CustomerProvisioning.CreateIncompleteAsync` → `Customer.CreateIncompleteFromExternalSale` solo crea la ficha (comentario: «Dos pedidos del mismo comprador sin datos crean dos fichas»). Es justo lo que pide CA-1. |
| `StoreCheckoutParties.BillingData` → `StoreNewCustomer` | Tipo y número `string` | Sólo se usa para crear o completar por documento; sin documento no se llama. |
| `StoreCheckoutParties.BillingParty` → `StoreOrderPartyInput` / `StoreOrderParty` (Quotations) / `StoreOrdersAdapter.ToParty` | `string?` en las tres | Ya viaja `null`. |
| Quotations: `Order.EnsureBillingRules` (`src/Modules/Quotations/Modules.Quotations.Domain/Order.cs`, líneas 978-1008) | Con nombre propio en la parte de facturación exige número y tipo: `order.billing.identification_required` | **El pedido de la tienda no entra**: la parte de facturación siempre trae nombre. Lo llaman `EnsureCreatable` (alta) y `SetBilling` (edición). Un rechazo del motor sale al visitante como `store.order_request.line_unavailable` (`StoreOrdersAdapter.CreateAsync`). Ver D1. |
| Quotations: `OrderEditsValidator.AddBillingRules` (`OrderEdits.cs`, líneas 651-667) | Con parte propia con nombre exige número, tipo y país al guardar | Aplica a todo pedido. El frontend sólo manda `billing` cuando cambió (`qep-frontend` en `develop`, `src/features/orders/utils/order-edit-draft.ts` línea 1295: `if (!draft.billing \|\| !billingChanged(draft)) return {}`): editar líneas o notas de un pedido de la tienda sin documento no pasa por aquí. Ver D1. |
| Quotations: `BilledCustomerFieldsRequired.EnsureSatisfiedAsync` (`src/Modules/Quotations/Modules.Quotations.Application/BilledCustomerFieldsRequired.cs`) | Sólo revisa con `OrderBilledParty.SourceFor(...) == Customer`; lee la ficha del cliente según `CustomerFieldPolicy.Document.OnBilling` | El pedido de la tienda tiene parte de facturación con nombre → `BillingParty` → hoy no se revisa (la nota de la tarjeta, confirmada). Lo llaman `MarkOrderPaid` (línea 46), `InvoiceOrder` (línea 70) y `ExternalOrderInvoicingService` (línea 41, la facturación con Siigo). |
| `BilledCustomerFieldRequiredException` | `missingOn = "Customer"` fijo | Para un pedido de la tienda lo que falta está en la parte de facturación del pedido, no en la ficha. El repo ya usa `missingOn = "BillingParty"` (`BilledPersonTypeRequiredException`, `BilledPersonTypeRequired.cs`; `MarkOrderPaidHandlerTests` línea 105). Ver D2. |
| Columnas | `quotations.order_parties.identification_number` e `identification_type` nulables (`QuotationsDbContext`, líneas 1072-1084); `customers.customers` del incompleto sin documento; `buyers.profiles.data` es `jsonb` serializado con `JsonSerializer` (`BuyersDbContext`, líneas 71-76) | **Ninguna columna nueva salvo la del ajuste.** Buyers no necesita migración: el `jsonb` acepta `null`. |
| Siigo: `ExternalOrderInvoicingService.ToParty` (líneas 329-342) | `billing?.IdentificationType ?? customerIdentificationType`, `FirstNonBlank(billing?.IdentificationNumber, customer?.IdentificationNumber) ?? ""` | Sin documento en la parte ni en el incompleto, viaja vacío y Siigo lo reporta en `error_detail` como `customer_identification_missing` (`SiigoMissing.cs`). Camino que ya existe para un cliente sin documento con la política apagada. Sin cambio. |
| Exportación (`OrdersExportProcessor`, líneas 492-534) | `billing!.IdentificationNumber ?? string.Empty` y tipo `?.ToWireValue() ?? string.Empty` | Celda vacía. Sin cambio. |
| PDF (`QuotationPdfDocumentMapper`, línea 241), detalle (`OrderResponseComposer`, línea 216), Coordinadora (`IExternalOrderShipping.Recipient`, línea 106), comprador (`BuyerOrdersAdapter` → `BuyerOrderBillingDto`, ya `string?`) | Todos leen `string?` | Sin cambio. |
| Buyers: `BuyerProfileValidator.BillingValidator` (líneas 58-73) | Copia de las reglas de Store; `BuyerParityTests` las ata sin contexto | Sin contexto sigue exigiendo el documento, igual que Store sin contexto. |
| Buyers: `BuyerBillingDto`/`BuyerBillingData` (`BuyerDtos.cs`, `BuyerProfile.cs`) | Tipo y número `string`; `WithNormalizedCodes` hace `IdentificationType.Trim()` | Con `null` lanza `NullReferenceException`: `ProfileUpdateRejectedAsync` la traga y el perfil no se actualiza. |
| Buyers: `BuyerProfile.AcceptsDocument` / `EnsureDocumentAllowed` | `DocumentTypesByCountry.IsAllowed(type, country)` | Sin tipo da `false` → `store.buyer.document_type_not_allowed`; el alta desde el pedido (`BuyerSignup.DropProfileTheCountryDoesNotAllow`) **descarta** el perfil. |
| Buyers: `UpdateBuyerProfileHandler` | Resuelve la tienda (`IBuyerStorefronts`) antes de validar; `BuyerStorefront(Host, Name, TenantId)` no dice nada del checkout | El validador no sabe si la tienda tiene el documento opcional. El adaptador `src/Bootstrapper/BuyerStorefronts.cs` ya tiene `OnlineStore` en la mano. |
| `store.buyer-signup-requested.v1` (`StoreBuyerSignupRequestedPayload` ↔ `BuyerSignupRequestedMessage`) | `Billing` es `PublicBillingInput` ↔ `BuyerBillingDto` | Con los dos lados anulables los nombres no cambian; `BuyerParityTests.TheSignupEventContractMatches` compara nombres. |
| Ajustes: `StoreCheckoutFields`, `StoreCheckoutFieldsRequest`, `StoreCheckoutFieldsDto`, `UpdateStoreSettingsHandler` (líneas 266-268), `Snapshot` (línea 540), `OnlineStore.StateKey` (línea 214) | La rebanada 1 los dejó listos para un segundo campo | El `record` entra entero en `StateKey` y en `Snapshot`: un campo nuevo sube la versión y se audita bajo `checkoutFields` sin tocar esas dos líneas. |

### Piezas por capa

**Store, dominio** (`Modules.Store.Domain`)

- `StoreCheckoutFields`: `public sealed record StoreCheckoutFields(bool EmailRequired, bool DocumentRequired = true)`;
  `Default => new(EmailRequired: true, DocumentRequired: true)`. Lo previó la rebanada 1 («Pensado para la rebanada 2»).
- `StoreRequestBilling`: `IdentificationType` e `IdentificationNumber` pasan a `string?`. El constructor usa `StoreText.Optional`
  para los dos; si viene uno sin el otro lanza `StoreDomainException(StoreErrorCodes.ValidationFailed, "El tipo y el número de
  documento van juntos.")`; con los dos aplica las tres reglas de hoy (tipo conocido, tipo por país, forma numérica). Suma
  `[MemberNotNullWhen(true, nameof(IdentificationType), nameof(IdentificationNumber))] public bool HasDocument =>
  IdentificationNumber is not null;` para que el compilador sepa que con documento los dos son no nulos, sin `!`.

**Store, infraestructura** (`Modules.Store.Infrastructure`)

- `StoreDbContext`, dentro del `OwnsOne(value => value.CheckoutFields, …)` que ya existe:
  `fields.Property(value => value.DocumentRequired).HasColumnName("checkout_document_required").HasDefaultValue(true).ValueGeneratedNever();`
  (mismo motivo que `checkout_email_required`: el `DEFAULT` para las filas viejas y que el `false` nuevo sí se guarde).
- Migración `AddStoreCheckoutDocumentRequired`: un solo `AddColumn<bool>("checkout_document_required", schema: "store", table:
  "stores", type: "boolean", nullable: false, defaultValue: true)`; el `Down`, su `DropColumn`. Las tiendas existentes quedan con
  `true` (CA-4).

**Store, aplicación** (`Modules.Store.Application`)

- `StoreCheckoutFieldsRequest(bool? EmailRequired, bool? DocumentRequired = null)`: cada campo `null` conserva lo guardado (ya lo
  dice el `<param>` del record).
- `StoreCheckoutFieldsDto(bool EmailRequired, bool DocumentRequired)`: viaja siempre (BFF), en ajustes y tienda pública; el
  comentario del DTO suma el documento.
- `UpdateStoreSettingsHandler`: `new StoreCheckoutFields(fields.EmailRequired ?? store.CheckoutFields.EmailRequired,
  fields.DocumentRequired ?? store.CheckoutFields.DocumentRequired)`.
- `StoreSettingsComposer` y `GetPublicStoreHandler`: el DTO con los dos campos.
- `PublicBillingInput.IdentificationType`/`IdentificationNumber` pasan a `string?`, con su `<param>`.
- `PublicOrderRequestValidation`: `public const string DocumentOptionalKey = "CheckoutDocumentOptional";`; `ValidateAsync` la pone
  cuando `!fields.DocumentRequired`. Suma
  `internal static bool DocumentDemanded(string? type, string? number, IValidationContext context) =>
  !context.RootContextData.ContainsKey(DocumentOptionalKey) || !string.IsNullOrWhiteSpace(type) || !string.IsNullOrWhiteSpace(number);`
  (sin contexto, o con una mitad presente, el par se exige: así sale el 422 en la mitad que falta, CA-2).
- `PublicOrderRequestBodyValidator.BillingValidator`:
  - `RuleFor(b => b.IdentificationType).NotEmpty().When((b, context) => DocumentDemanded(b.IdentificationType, b.IdentificationNumber, context))`;
  - en cadena aparte, `RuleFor(b => b.IdentificationType).Must(DocumentTypesByCountry.IsKnown).WithMessage("El tipo de documento no es
    válido.").When(b => !string.IsNullOrWhiteSpace(b.IdentificationType))` (la regla de tipo por país se queda como está);
  - `RuleFor(b => b.IdentificationNumber).NotEmpty().When(…DocumentDemanded…)` y, aparte, `MaximumLength(32)` (la forma numérica se
    queda como está).
  - **Sin contexto, todo igual que hoy en claves:** `BuyerParityTests`, `ABillingBlockWithoutDocumentIsInvalid` y toda tienda que no
    tocó el ajuste (CA-4).
- `SubmitOrderRequestHandler.ResolveCustomerAsync`: primero
  `if (!billing.HasDocument) { LogCustomerCreatedWithoutDocument(logger, tenantId); return await customers.CreateIncompleteAsync(tenantId, billing.Name, billing.Phone, billing.Email, billing.Place.Country, cancellationToken); }`;
  el resto (por documento) no cambia. Log `Information`, sin datos personales:
  «Store checkout created an incomplete customer in tenant {TenantId}: the order has no document.». El correo (si vino) y el teléfono
  se copian a la ficha, **no se buscan** (CA-1). Con la rebanada 1: sin correo y sin documento, el incompleto queda con nombre,
  teléfono y país.
- `StoreCheckoutParties.BillingData`: guarda explícita `if (!billing.HasDocument) throw new InvalidOperationException("A billing
  block without document has no customer to create or complete.");` (sólo se llama con documento).

**Quotations** (`Modules.Quotations.Domain` y `.Application`) — decisiones D1 y D2

- `Order.EnsureBillingRules(OrderParty? billing, bool? partyVatSurplus, OrderSource source, bool requireIdentification)`: con nombre
  propio, `requireIdentification` exige número y tipo (hoy); sin él sólo rechaza **la mitad** del par (número sin tipo o tipo sin
  número), con el mismo `order.billing.identification_required`. `EnsureCreatable` pasa `requireIdentification: Source !=
  OrderSource.Store`; `SetBilling` pasa `true`. Se corrige el comentario de `CreateFromStore` y el de `EnsureBillingRules`.
- `BilledCustomerFieldsRequired.EnsureSatisfiedAsync`: con `source == BilledPartySource.BillingParty`, si `order.Source ==
  OrderSource.Store` y la parte no tiene número o tipo, lee la política y con `policy.Document.OnBilling` lanza
  `BilledCustomerFieldRequiredException(DocumentCode, "The tenant requires the document of the billed party before marking the order
  paid or invoicing it.", missingOn: "BillingParty")`; cualquier otro caso con parte propia vuelve sin leer nada (hoy). La rama
  `Customer` no cambia. La ciudad no se mira con parte propia (hoy tampoco).
- `BilledCustomerFieldRequiredException(string code, string message, string missingOn = "Customer")`: el valor por defecto deja
  iguales a los dos lanzadores de hoy.
- `IStoreOrderGateway.StoreOrderParty`: el comentario dice que la identificación también puede ir `null` en facturación cuando la
  tienda tiene el documento opcional.

**Buyers** (`Modules.Buyers.Domain` y `.Application`) — decisiones D4 y D5

- `BuyerBillingData` y `BuyerBillingDto`: `IdentificationType` e `IdentificationNumber` pasan a `string?`. `WithNormalizedCodes`:
  vacío o en blanco → `null`; si no, recorta y pasa el tipo a mayúsculas.
- `BuyerProfile.AcceptsDocument`: `true` sin documento (los dos en blanco); si no, la regla de hoy. `EnsureDocumentAllowed` salta la
  forma numérica sin documento. El dominio no conoce la tienda: la exigencia es del validador (igual que Store).
- `BuyerProfileValidation` (nuevo, `Modules.Buyers.Application`, junto a `BuyerProfileValidator`):
  `public const string DocumentOptionalKey = "CheckoutDocumentOptional";` y
  `public static Task ValidateAsync(IValidator<BuyerProfileDto> validator, BuyerProfileDto profile, bool documentRequired, CancellationToken cancellationToken)`
  (contexto con `ThrowOnFailures`, la clave cuando `!documentRequired`), más `DocumentDemanded` igual al de Store.
- `BuyerProfileValidator.BillingValidator`: las mismas cuatro cadenas del documento que Store, con su `DocumentDemanded`. El correo
  no cambia (sigue obligatorio, contrato).
- `BuyerStorefront(string Host, string Name, Guid TenantId, bool DocumentRequired = true)` (`Ports.cs`): con su `<param>`.
- `UpdateBuyerProfileHandler`: `await validator.ValidateAndThrowAsync(command.Body, …)` pasa a
  `await BuyerProfileValidation.ValidateAsync(validator, command.Body, storefront.DocumentRequired, cancellationToken)`, en el mismo
  lugar (host → sesión → cuerpo).
- `BuyerSignup.LogProfileDropped`: parámetro `string? identificationType`.

**Bootstrapper**

- `BuyerStorefronts.ResolveAsync`: `new BuyerStorefront(…, store.TenantId, store.CheckoutFields.DocumentRequired)`.
- `StoreBuyerAccounts.ReplaceProfileAsync`: compila con los tipos nuevos; el documento viaja como llega.

### Decisiones tomadas (2026-12-14, por quien escribe el spec; no cambian el contrato, no bloquean)

- **D1. El alta del pedido de la tienda acepta la parte de facturación sin documento; editar la facturación lo sigue exigiendo.**
  Motivo: CA-3 dice que el documento se completa «en la facturación del pedido», y ése es el momento de pedirlo. El frontend sólo
  manda `billing` cuando cambió (verificado arriba), así que editar líneas, notas o entrega de un pedido sin documento no se traba.
  Se acota por origen (`OrderSource.Store`) y sólo en `EnsureCreatable`: manual, cotización, Shopify y mayorista no cambian (CA-4).
  Se descartó relajar también `SetBilling` y `AddBillingRules`: es un cambio de la edición que el contrato no trae y que necesitaría
  otra clave en `OrderEditsValidation` y leer el pedido antes de validar.
- **D2. El 422 de un pedido de la tienda sin documento lleva `missingOn = "BillingParty"`.** Motivo: lo que falta está en la parte de
  facturación del pedido, no en la ficha del cliente (un incompleto creado sin documento). El valor ya existe en el repo
  (`BilledPersonTypeRequiredException`), y el código del error es el del contrato. La tarjeta del frontend
  (<https://trello.com/c/TenHhKFw>) debe saberlo: va en el comentario de cierre.
- **D3. Sin documento, el checkout no llama a `FindByDocumentAsync` ni a `CreateAsync`: va directo a `CreateIncompleteAsync`.** Es la
  caída que ya existe y no busca por correo ni por teléfono (CA-1). Cada pedido sin documento crea su ficha; el asesor las fusiona.
- **D4. En «Mi cuenta» el documento vacío se guarda como `null`, y `GET /buyer/session` lo devuelve `null`.** Mismo criterio que el
  pedido («nulos o vacíos, los dos juntos») y que `StoreText.Optional`. Va en el comentario de cierre para la tarjeta del storefront.
- **D5. `updateProfile` desde un pedido sin documento reemplaza el perfil tal cual, sin documento; el alta desde el pedido
  (`createAccount`) guarda el perfil sin documento en vez de descartarlo.** A diferencia del correo (D2 de la rebanada 1), el perfil
  sí admite documento vacío con la tienda en opcional, y el comprador pidió guardar esos bloques. El pedido ya pasó el validador de la
  tienda, así que un documento vacío ahí sólo llega con la tienda en opcional.
- **`POST /buyer/register` no cambia:** su `profile` sigue validándose sin contexto (exige documento). El contrato nombra sólo el
  perfil de «Mi cuenta». Si el owner lo quiere igual, es otra tarjeta.

**Registro para el cierre (no bloquea):** `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` cambia (paso
16): `.\scripts\test-feature.ps1` avisará «Requiere autorización del owner»; se nombra en el comentario de cierre con este motivo:
las reglas nuevas del documento responden en las claves que ya existían (`billing.identificationType`, `billing.identificationNumber`).

### Alternativas descartadas

- **Camino corto: validar el par a mano en el handler** (`StoreDomainException` con `errors["billing.identificationNumber"]`) y dejar
  el validador sin `NotEmpty`. Rompe la paridad sin contexto (`BuyerParityTests`), deja dos lugares para una regla de forma y
  contradice «el validador da el campo» (`CLAUDE.md`).
- **Leer la tienda dentro de los validadores** (Store o Buyers). Validador con I/O y segunda lectura; el repo pasa el dato por
  `RootContextData` (`OrderEditsValidation`, `PublicOrderRequestValidation`).
- **Que Buyers lea el ajuste de Store** (referencia o SQL). Buyers no ve Store (`BuyersLayerTests`); el dato viaja en el puerto que ya
  resuelve la tienda (`IBuyerStorefronts`).
- **Mandar a Quotations un documento de relleno** (`222222222222`, `0`) o facturar a consumidor final cuando falta. Inventa un dato del
  comprador o cambia a quién se factura, y viaja a Siigo.
- **Relajar `identification_required` para todos los orígenes.** El manual con parte propia sin documento dejaría de rechazarse (CA-4).
- **Revisar el documento de la parte propia en todos los orígenes en `BilledCustomerFieldsRequired`.** Un pedido de Shopify con parte
  propia sin documento cambiaría de comportamiento (CA-4).
- **Dejar `missingOn = "Customer"`.** Mandaría a la pantalla a la ficha del cliente, que no es donde se completa (D2).
- **Buscar el cliente por correo o teléfono cuando no hay documento.** Lo prohíbe CA-1.
- **Ponerlo en `CustomerFieldPolicy` (Tenancy).** Lo descarta el contrato.
- **Conservar el documento guardado del perfil cuando el pedido no trae** (como el correo de la rebanada 1). El perfil admite
  documento vacío; conservarlo contradice «reemplaza el perfil con los bloques del pedido» (D5).

## 3. Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
| --- | --- |
| Segundo campo de `StoreCheckoutFields`, request, DTO, handler | Lo de la rebanada 1: `src/Modules/Store/Modules.Store.Domain/StoreCheckoutFields.cs`, `StoreDtos.cs` (`StoreCheckoutFieldsRequest`, `StoreCheckoutFieldsDto`), `UpdateStoreSettings.cs` líneas 266-268 |
| Columna owned con `HasDefaultValue(true).ValueGeneratedNever()` | `src/Modules/Store/Modules.Store.Infrastructure/Persistence/StoreDbContext.cs` (bloque `CheckoutFields`) |
| Migración aditiva de un booleano con default | `src/Modules/Store/Modules.Store.Infrastructure/Persistence/Migrations/20261214223116_AddStoreCheckoutFields.cs` |
| Clave de contexto en el validador del checkout | `PublicOrderRequestValidation.EmailOptionalKey` y la regla del correo en `SubmitOrderRequest.cs` (líneas 180-188, 235-256) |
| `BuyerProfileValidation` | `PublicOrderRequestValidation` (mismo archivo de arriba) y `OrderEditsValidation` (`src/Modules/Quotations/Modules.Quotations.Application/OrderEdits.cs`, líneas 546-569) |
| Texto opcional del bloque congelado | `StoreText.Optional` (`src/Modules/Store/Modules.Store.Domain/StoreText.cs`), ya usado por `StoreRequestBilling.Email` |
| Cliente incompleto desde el checkout | `SubmitOrderRequestHandler.ResolveCustomerAsync`, rama `default` (`customers.CreateIncompleteAsync`) |
| Regla del dominio por origen | `Order.IsPartyComplete(OrderParty, OrderSource)` (`Order.cs`, líneas 971-974, rebanada 1) |
| `missingOn` en la parte de facturación | `src/Modules/Quotations/Modules.Quotations.Application/BilledPersonTypeRequired.cs` |
| Dato de la tienda en un puerto de Buyers | `BuyerStorefront.TenantId` (`Ports.cs`) y `src/Bootstrapper/BuyerStorefronts.cs` |
| Pruebas de dominio de la tienda | `tests/Modules/Store/Modules.Store.UnitTests/OnlineStoreTests.cs` (`ANewStoreRequiresTheCheckoutEmail`, `ChangingOnlyTheCheckoutEmailBumpsTheVersion`) |
| Pruebas del handler de ajustes | `StoreSettingsHandlerTests.cs` (`TheSettingsCarryTheCheckoutFields`, `CheckoutFieldsWithoutEmailRequiredKeepsTheSavedValue`, `ChangingTheCheckoutEmailAuditsTheField`) |
| Persistencia | `tests/Modules/Store/Modules.Store.IntegrationTests/StorePersistenceTests.cs` (`CheckoutFieldsRoundTripAndANewStoreSavesFalse`, `APreExistingStoreRowRequiresTheEmail`) |
| API de ajustes con evidencia | `StoreSettingsApiTests.CheckoutFieldsRoundTripAndAnAbsentValueKeepsThem` con `PutWithEvidenceAsync` |
| `GET` público con evidencia | `PublicCatalogApiTests.ThePublicStoreSaysWhetherTheCheckoutEmailIsRequired` |
| Validador con contexto | `SubmitOrderRequestValidatorTests.cs` (`FailuresAsync`, `ErrorsWithAsync`, `WithTheEmailOptional…`) |
| Bloque congelado | `tests/Modules/Store/Modules.Store.UnitTests/StoreCheckoutBlocksTests.cs` (`ABillingBlockWithoutEmailIsBuiltWithoutEmail`) |
| Handler del checkout | `SubmitOrderRequestHandlerTests.cs` (`StoreWithOptionalEmail`, `ADocumentOfAnInactiveCustomerCreatesANewIncompleteWithoutDocument`) con `CheckoutRig.cs` (`FakeCustomers.IncompleteCalls`, `CreateCalls`) |
| Pedido de la tienda en el dominio | `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrderStoreFactoryTests.cs` (`AStoreOrderWithoutAPartyEmailIsCreated`) y `OrderTests.cs` (`EditingTheBillingOfAStoreOrderWithoutEmailIsSaved`) |
| Regla al marcar pagado y facturar | `tests/Modules/Quotations/Modules.Quotations.UnitTests/BilledCustomerFieldsRequiredTests.cs` (`ACustomerWithoutDocumentIsRejectedWhenRequired`, `ABillingRowIsNotChecked`) |
| Checkout de punta a punta con evidencia, edición, pagado y facturado | `PublicOrderRequestApiTests` (`SubmitWithEvidenceAsync`, `AnOrderWithoutEmailEntersWhenTheStoreMakesItOptional`, `AStoreOrderWithoutEmailIsEditedMarkedPaidAndInvoiced`, política del tenant por SQL en `AnIncompleteCustomerWithTheDocumentIsCompletedUnderAnyFieldPolicy`) |
| Perfil del comprador | `tests/Modules/Buyers/Modules.Buyers.UnitTests/BuyerProfileTests.cs`, `BuyerProfileValidatorTests.cs`; `tests/Modules/Buyers/Modules.Buyers.IntegrationTests/BuyerAccountApiTests.cs` (`UpdateProfileReturnsTheBuyerWithTheProfile`) con `BuyersApiHarness.FakeBuyerStorefronts` |
| Perfil con el adaptador real | `tests/Modules/Store/Modules.Store.IntegrationTests/PublicOrderBuyerAccountApiTests.cs` (`OpenRigWithOptionalEmailAsync`, `UpdateProfileWithoutEmailKeepsTheSavedProfileEmail`, `DrainBuyerSignupsAsync`) |
| Paridad | `tests/Bootstrapper/Bootstrapper.UnitTests/BuyerParityTests.cs` (`TheProfileRulesMatchTheOrderRulesForBilling`, `AssertSameVerdict`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: **el `Up` de una migración nunca borra datos**: `AddStoreCheckoutDocumentRequired` sólo agrega una
  columna con default; antes del merge se revisa y se le informa al owner aunque no borre. TDD con RED y GREEN literales; no inventar
  rutas, campos ni códigos (`missingOn = "BillingParty"` ya existe); conventional commits con `Session:` y `Co-Authored-By:`; los `.cs`
  se editan con la herramienta de edición, nunca con `Set-Content`.
- `CLAUDE.md` § Convenciones del backend: **BFF** (`checkoutFields` viaja siempre, con el motivo en el DTO); **el 422 de validación sale
  del validador de FluentValidation con el mapa `errors`**, nunca armado en un handler; el aislamiento de tenant de ajustes y pedidos ya
  existe y no se toca; el mapeo de errores es central (`ApiExceptionHandler`, sin cambios).
- `CLAUDE.md` § Specs, planes y contratos no piden aprobación: la prueba de `tests/ArchitectureTests/` modificada (snapshot) y las
  decisiones D1-D5 se registran en el comentario de cierre, no bloquean.
- `CLAUDE.md` § Verificación y § Ejecución de planes: TDD filtrado por nombre, **el implementador no corre el gate**, bloques con un
  implementador y una revisión por bloque.
- `.claude/rules/buyers-store.md`: **`BuyerParityTests` ata `PublicOrderRequestBodyValidator` con `BuyerProfileValidator`** (sin
  contexto siguen exigiendo el documento; el caso con documento opcional se suma con su contexto en cada lado); **el payload de
  `store.buyer-signup-requested.v1` se lee por nombre** (sólo cambia la nulabilidad, no los nombres); el enlace pedido-cuenta lo sigue
  decidiendo el correo, sin cambio.
- `.claude/rules/customers.md`: un incompleto no tiene documento; no se toca Customers ni `FindExistingIdentificationsAsync`.
- `.claude/rules/quotations-pos-catalog.md` (se carga por `src/Modules/Quotations/**`): aplica por ruta al tocar `Order.cs` y
  `BilledCustomerFieldsRequired.cs`; no trae regla sobre partes.
- `.claude/rules/siigo.md`: Siigo es contrato externo; el documento vacío sale como `customer_identification_missing` en
  `error_detail`, camino que ya existe. No se prueba contra el Siigo real.
- `.claude/rules/build-y-despliegue.md`: migración **expand/contract**, aditiva, sin corte (un pod viejo no mapea la columna y sus
  inserciones toman el `DEFAULT true`); se genera con el factory de diseño:
  `dotnet ef migrations add AddStoreCheckoutDocumentRequired --project src/Modules/Store/Modules.Store.Infrastructure --context StoreDbContext -o Persistence/Migrations`.
- `.claude/rules/sql-entre-modulos.md` (se carga por `**/Migrations/**` y `src/Bootstrapper/**`): no se agrega SQL crudo entre
  módulos. `StoreTenantDataPurger` borra la fila entera de `store.stores`: la columna nueva no lo afecta.
- `.claude/rules/pruebas-y-entorno-local.md`: integración con Kiri en Windows (`-e DOCKER_HOST=npipe://./pipe/kiri`), filtrada por
  nombre; nunca dos corridas de integración a la vez.

## 5. Archivos

Producción:

- `src/Modules/Store/Modules.Store.Domain/StoreCheckoutFields.cs`: `DocumentRequired` y su `Default`.
- `src/Modules/Store/Modules.Store.Domain/StoreRequestBilling.cs`: documento opcional en par, `HasDocument`.
- `src/Modules/Store/Modules.Store.Infrastructure/Persistence/StoreDbContext.cs`: columna `checkout_document_required`.
- `src/Modules/Store/Modules.Store.Infrastructure/Persistence/Migrations/<timestamp>_AddStoreCheckoutDocumentRequired.cs` y `.Designer.cs` (nuevos) y `StoreDbContextModelSnapshot.cs`: la columna.
- `src/Modules/Store/Modules.Store.Application/StoreDtos.cs`: `StoreCheckoutFieldsRequest.DocumentRequired`, `StoreCheckoutFieldsDto.DocumentRequired` y sus comentarios.
- `src/Modules/Store/Modules.Store.Application/UpdateStoreSettings.cs`: resolver `DocumentRequired`.
- `src/Modules/Store/Modules.Store.Application/StoreSettingsComposer.cs` y `GetPublicStore.cs`: el DTO con los dos campos.
- `src/Modules/Store/Modules.Store.Application/SubmitOrderRequest.cs`: `PublicBillingInput` con documento anulable, reglas del documento por contexto, `PublicOrderRequestValidation.DocumentOptionalKey` y `DocumentDemanded`, rama sin documento en `ResolveCustomerAsync` y su log.
- `src/Modules/Store/Modules.Store.Application/StoreCheckoutParties.cs`: guarda de `BillingData` con `HasDocument`.
- `src/Modules/Quotations/Modules.Quotations.Domain/Order.cs`: `EnsureBillingRules` con `requireIdentification`; `EnsureCreatable` y `SetBilling`; comentarios.
- `src/Modules/Quotations/Modules.Quotations.Application/BilledCustomerFieldsRequired.cs`: rama de la parte propia de un pedido de la tienda; `missingOn` como parámetro de la excepción.
- `src/Modules/Quotations/Modules.Quotations.Application/IStoreOrderGateway.cs`: comentario de `StoreOrderParty`.
- `src/Modules/Buyers/Modules.Buyers.Domain/BuyerProfile.cs`: `BuyerBillingData` anulable, `AcceptsDocument` y `EnsureDocumentAllowed` sin documento.
- `src/Modules/Buyers/Modules.Buyers.Application/BuyerDtos.cs`: `BuyerBillingDto` anulable, `WithNormalizedCodes` con vacío → `null`.
- `src/Modules/Buyers/Modules.Buyers.Application/BuyerProfileValidator.cs`: reglas del documento por contexto y `BuyerProfileValidation` (o archivo propio).
- `src/Modules/Buyers/Modules.Buyers.Application/Ports.cs`: `BuyerStorefront.DocumentRequired`.
- `src/Modules/Buyers/Modules.Buyers.Application/UpdateBuyerProfile.cs`: valida con `BuyerProfileValidation`.
- `src/Modules/Buyers/Modules.Buyers.Application/BuyerSignup.cs`: `LogProfileDropped` con tipo anulable.
- `src/Bootstrapper/BuyerStorefronts.cs`: pasa `store.CheckoutFields.DocumentRequired`.
- `src/Bootstrapper/StoreBuyerAccounts.cs`: compila con los tipos nuevos (sin lógica).

Pruebas:

- `tests/Modules/Store/Modules.Store.UnitTests/OnlineStoreTests.cs`: valor inicial, conservar, versión.
- `tests/Modules/Store/Modules.Store.UnitTests/StoreSettingsHandlerTests.cs`: `GET`, conservar por campo, auditoría.
- `tests/Modules/Store/Modules.Store.IntegrationTests/StorePersistenceTests.cs`: ida y vuelta y fila previa con `true`.
- `tests/Modules/Store/Modules.Store.IntegrationTests/StoreSettingsApiTests.cs`: ida y vuelta por HTTP, con evidencia.
- `tests/Modules/Store/Modules.Store.IntegrationTests/PublicCatalogApiTests.cs`: el `GET` público, con evidencia.
- `tests/Modules/Store/Modules.Store.UnitTests/SubmitOrderRequestValidatorTests.cs`: reglas del par con y sin contexto.
- `tests/Modules/Store/Modules.Store.UnitTests/StoreCheckoutBlocksTests.cs`: bloque sin documento y con medio par.
- `tests/Modules/Store/Modules.Store.UnitTests/SubmitOrderRequestHandlerTests.cs` (y `CheckoutRig.cs` si hace falta): incompleto sin buscar, 422 con el documento obligatorio.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrderStoreFactoryTests.cs`: alta sin documento, medio par rechazado.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrderTests.cs`: edición pide el documento, completarlo guarda, manual igual.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/BilledCustomerFieldsRequiredTests.cs`: la regla nueva y sus guardas.
- `tests/Modules/Store/Modules.Store.IntegrationTests/PublicOrderRequestApiTests.cs`: CA-1, CA-2, CA-3 y guardas de punta a punta, con evidencia.
- `tests/Modules/Buyers/Modules.Buyers.UnitTests/BuyerProfileTests.cs`: perfil sin documento en el dominio y en la normalización.
- `tests/Modules/Buyers/Modules.Buyers.UnitTests/BuyerProfileValidatorTests.cs`: reglas del par con y sin contexto; correo sigue obligatorio.
- `tests/Modules/Buyers/Modules.Buyers.UnitTests/BuyerSignupTests.cs`: el alta desde el pedido conserva el perfil sin documento.
- `tests/Modules/Buyers/Modules.Buyers.IntegrationTests/BuyersApiHarness.cs`: `FakeBuyerStorefronts.DocumentRequired` (propiedad `init`, `true` por defecto).
- `tests/Modules/Buyers/Modules.Buyers.IntegrationTests/BuyerAccountApiTests.cs`: `PUT /buyer/profile` con y sin documento opcional.
- `tests/Modules/Store/Modules.Store.IntegrationTests/PublicOrderBuyerAccountApiTests.cs`: «Mi cuenta» con el adaptador real (con evidencia), `updateProfile` y `createAccount` sin documento.
- `tests/Bootstrapper/Bootstrapper.UnitTests/BuyerParityTests.cs`: paridad con el documento opcional.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: filas nuevas de las reglas del documento (Store y Buyers).

## 6. Pasos

Tres bloques, un implementador por bloque, un commit por paso (conventional commits en inglés, con `Session:` y `Co-Authored-By:`).
Cada paso: la prueba primero (RED con su salida literal; si el fallo esperado es de compilación, la evidencia es la salida del build,
sin contenedores), luego el cambio (GREEN). Unitarias con `dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>"`; integración
igual más `-e DOCKER_HOST=npipe://./pipe/kiri`. La clase completa de cada prueba tocada corre una vez al final de su bloque.

### Bloque 1: el ajuste de la tienda (contrato de `PUT`/`GET …/store/settings` y `GET` público)

1. **Dominio.** En `OnlineStoreTests`:
   - `ANewStoreRequiresTheCheckoutDocument`: `Empty().CheckoutFields.DocumentRequired` es `true`.
   - `ConfigureWithoutCheckoutFieldsKeepsTheSavedDocumentSetting`: `Configure` con `CheckoutFields = new StoreCheckoutFields(true,
     DocumentRequired: false)` y después con `CheckoutFields = null` → sigue `false`.
   - `ChangingOnlyTheCheckoutDocumentBumpsTheVersion`: tienda guardada (versión 1); `Configure` igual salvo
     `new StoreCheckoutFields(true, false)` devuelve `true` y la versión queda en 2; repetirlo devuelve `false` y no se mueve.

   RED: no compila (`DocumentRequired` no existe). GREEN: el parámetro del record y `Default`.

2. **Persistencia.** En `StorePersistenceTests`:
   - `CheckoutDocumentRoundTripsAndANewStoreSavesFalse`: tienda nueva guardada con `DocumentRequired = false` se relee `false`;
     cambiarla a `true` y releer da `true`; `EmailRequired` no se mueve.
   - `APreExistingStoreRowRequiresTheDocument`: fila insertada sin la columna (`InsertBareStoreAsync`) se lee con
     `DocumentRequired == true`.

   RED: la propiedad no se guarda / la columna no existe. GREEN: mapeo en `StoreDbContext` y la migración generada con el factory de
   diseño. Revisar el `Up` a mano: un `AddColumn` y nada más.

3. **Ajustes, aplicación.** En `StoreSettingsHandlerTests`:
   - `TheSettingsCarryTheCheckoutDocument`: el `GET` de una tienda nunca guardada trae `CheckoutFields.DocumentRequired == true`.
   - `CheckoutFieldsWithoutDocumentRequiredKeepsTheSavedValue`: guardada con `documentRequired: false`; un `PUT` con
     `new StoreCheckoutFieldsRequest(EmailRequired: false, DocumentRequired: null)` responde `DocumentRequired == false` y
     `EmailRequired == false`.
   - `CheckoutFieldsWithOnlyTheDocumentKeepTheSavedEmail`: guardada con `emailRequired: false`; un `PUT` con
     `new StoreCheckoutFieldsRequest(EmailRequired: null, DocumentRequired: false)` responde `EmailRequired == false` y
     `DocumentRequired == false`.
   - `ChangingTheCheckoutDocumentAuditsTheField`: `changedFields` contiene `"checkoutFields"` y no el valor.

   RED: no compila (`StoreCheckoutFieldsRequest.DocumentRequired`, `StoreCheckoutFieldsDto.DocumentRequired`). GREEN: request, DTO,
   handler, composer, `GetPublicStoreHandler`.

4. **Ajustes, HTTP.** En `StoreSettingsApiTests`, `CheckoutDocumentRoundTripsAndAnAbsentValueKeepsIt`:
   - `GET` nunca guardada → `checkoutFields.documentRequired == true` (CA-4).
   - `PUT` con `checkoutFields = new { documentRequired = false }`, con
     `PutWithEvidenceAsync(…, "store_settings_checkout_document_optional.json")` → 200, `documentRequired == false` y
     `emailRequired == true`.
   - `PUT` sin `checkoutFields` (con el `If-Match` vigente) → 200 y sigue `false`; `PUT` con `checkoutFields = new { emailRequired =
     false }` → `documentRequired` sigue `false`.

   RED: la clave no existe en el JSON. GREEN: lo del paso 3; si falla, el binding o el composer.

5. **`GET` público.** En `PublicCatalogApiTests`, `ThePublicStoreSaysWhetherTheCheckoutDocumentIsRequired`:
   - Fixture por defecto → `checkoutFields.documentRequired == true`.
   - Fixture con `(_, body) => body["checkoutFields"] = new { documentRequired = false }`, `GET` de `Url("/")` con un
     `HttpRequestMessage` y `ApiEvidence.WriteAsync("public_store_checkout_document_optional.json", request, null, response)` → 200 y
     `documentRequired == false`.

   RED: la clave no existe. GREEN: `GetPublicStoreHandler` (paso 3).

### Bloque 2: el checkout sin documento y la exigencia al facturar (CA-1, CA-2, CA-3, CA-4)

6. **Validador del checkout.** En `SubmitOrderRequestValidatorTests` (los helpers `FailuresAsync`/`ErrorsWithAsync` pasan a recibir
   un `StoreCheckoutFields`; los casos del correo quedan con `new StoreCheckoutFields(emailRequired)`):
   - `ABillingBlockWithoutDocumentIsInvalid` (ya existe, sin contexto) sigue en verde: guarda de CA-4 y de la paridad.
   - `WithTheDocumentRequiredABillingBlockWithoutDocumentIsInvalidOnBoth`: `new(true, true)`, tipo y número `null` → contiene
     `Billing.IdentificationType` y `Billing.IdentificationNumber`.
   - `WithTheDocumentOptionalABillingBlockWithoutDocumentIsValid` (`[Theory]`: `(null, null)`, `("", "")`, `("  ", " ")`) con
     `new(true, false)` → sin errores.
   - `WithTheDocumentOptionalATypeWithoutNumberIsInvalidOnTheNumber`: `("CC", null)` → exactamente `["Billing.IdentificationNumber"]`
     (CA-2).
   - `WithTheDocumentOptionalANumberWithoutTypeIsInvalidOnTheType`: `(null, "123456")` → exactamente `["Billing.IdentificationType"]`
     (CA-2).
   - `WithTheDocumentOptionalAnUnknownTypeIsStillInvalid`: `("RUT", "123456")` → `["Billing.IdentificationType"]`.
   - `WithTheDocumentOptionalLettersInACcAreStillInvalid`: `("CC", "12A45")` → `["Billing.IdentificationNumber"]`.
   - `WithEmailAndDocumentOptionalABlockWithNeitherIsValid`: `new(false, false)`, sin correo ni documento → sin errores.

   RED: los casos opcionales fallan con errores en las dos claves (aserción, no compilación: el record ya tiene el campo). GREEN:
   `PublicBillingInput` anulable, `DocumentOptionalKey`, `DocumentDemanded` y las cuatro cadenas del § 2. Correr también
   `BuyerParityTests`, `AnUnknownIdentificationTypeIsInvalid` y la prueba del mensaje único de `"XX"`: siguen en verde sin tocarlas.

7. **Bloque congelado.** En `StoreCheckoutBlocksTests`:
   - `ABillingBlockWithoutDocumentIsBuiltWithoutDocument` (`[Theory]` con `(null, null)` y `("", " ")`) → `IdentificationType` e
     `IdentificationNumber` `null` y `HasDocument == false`.
   - `ABillingBlockWithHalfADocumentIsRejected` (`[Theory]` con `("CC", null)` y `(null, "123456")`) → `StoreDomainException` con
     `validation.failed`.
   - Las de tipo por país y forma numérica (`ABillingDocumentMustBeAllowedForItsCountry`, `ABillingNumericDocumentWithLettersIsRejected`)
     siguen en verde.

   RED: lanza por `StoreText.Required`. GREEN: el constructor y `HasDocument`.

8. **Handler del checkout.** En `SubmitOrderRequestHandlerTests`, con
   `StoreWithOptionalDocument() => new(ConfiguredStore(Input() with { CheckoutFields = new StoreCheckoutFields(true, DocumentRequired: false) }))`:
   - `WithTheDocumentOptionalAnOrderWithoutDocumentCreatesAnIncompleteCustomerWithoutLookingItUp` (CA-1): cuerpo con tipo y número
     `null` → `Created == true`; `Customers.IncompleteCalls` tiene una sola llamada `("Ana Pérez", "300 123 4567", "ana@test.co",
     "CO")`; `CreateCalls` y `CompleteCalls` vacías y el `CallLog` no registra `FindByDocumentAsync`; el borrador lleva
     `ClientId == FakeCustomers.IncompleteId` y `Billing.IdentificationType`/`IdentificationNumber` `null`.
   - `WithEmailAndDocumentOptionalAnOrderWithNeitherCreatesAnIncompleteCustomerWithoutEmail`: tienda con `new(false, false)`, sin
     correo ni documento → la llamada a `CreateIncompleteAsync` lleva `Email == null`.
   - `WithTheDocumentRequiredAnOrderWithoutDocumentIs422AndCallsNoCaptcha` (CA-4): tienda por defecto → `ValidationException` con
     `Billing.IdentificationType` y `Billing.IdentificationNumber`; `Captcha.Calls == 0`; sin borradores.
   - `WithTheDocumentOptionalATypeWithoutNumberIs422OnTheNumber` (CA-2) → `ValidationException` sólo en `Billing.IdentificationNumber`.

   RED: 422 en el documento (el contexto no lleva la clave) y, al construir el bloque, `StoreDomainException`. GREEN:
   `PublicOrderRequestValidation.ValidateAsync` pone `DocumentOptionalKey`; rama sin documento en `ResolveCustomerAsync` con su log;
   guarda de `BillingData`.

9. **Quotations: el alta del pedido de la tienda sin documento (D1).** En `OrderStoreFactoryTests`:
   - `AStoreOrderWithoutABillingDocumentIsCreated`: `Billing() with { IdentificationNumber = null, IdentificationType = null }` → se
     crea; `Billing.IdentificationNumber` e `IdentificationType` `null`.
   - `AStoreOrderWithoutEmailNorDocumentIsCreated`: además `Email = null` en las dos partes → se crea.
   - `AStoreOrderWithHalfABillingDocumentIsRejected`: `IdentificationNumber = null` con tipo `Cc` → `order.billing.identification_required`.

   En `OrderTests`:
   - `EditingTheBillingOfAStoreOrderWithoutDocumentStillAsksForIt` (D1): pedido de la tienda creado sin documento; `SetBilling` con
     la parte sin documento y `enforceCompleteness: true` → `order.billing.identification_required`.
   - `CompletingTheDocumentOfAStoreOrderIsSaved` (CA-3): mismo pedido; `SetBilling` con `IdentificationType = Cc`,
     `IdentificationNumber = "1020304050"` → `true` y `Billing.IdentificationNumber == "1020304050"`.
   - `AManualOrderWithANamedBillingWithoutDocumentIsStillRejected` (CA-4): `Order.CreateManual` con parte propia con nombre sin
     documento → `order.billing.identification_required`. Guarda: pasa desde el principio y se deja escrita como tal.

   RED: `AStoreOrderWithoutABillingDocumentIsCreated` lanza `identification_required`. GREEN: `EnsureBillingRules` con
   `requireIdentification`; `EnsureCreatable` (`Source != OrderSource.Store`) y `SetBilling` (`true`); comentarios.

10. **Quotations: exigirlo al marcar pagado y facturar.** En `BilledCustomerFieldsRequiredTests` (un helper `StoreOrder(QuotationPartyDetails
    billing)` que llama a `Order.CreateFromStore`, como `OrderStoreFactoryTests.NewStoreOrder`):
    - `AStoreOrderWithoutBillingDocumentIsRejectedWhenRequired` (CA-3): `Directory(OnBilling, NotOnBilling)` → `DocumentCode`,
      `ProblemExtensions["missingOn"] == "BillingParty"`, `lookup.FindCalls == 0`.
    - `AStoreOrderWithoutBillingDocumentPassesWhenNotRequired`: `Directory(NotOnBilling, NotOnBilling)` → no lanza.
    - `AStoreOrderWithBillingDocumentIsNotChecked`: con la política exigiendo → no lanza y `directory.RegionalCalls == 0`.
    - `ABillingRowIsNotChecked` y `ACustomerWithoutDocumentIsRejectedWhenRequired` (ya existen) siguen en verde (CA-4; la segunda
      sigue con `missingOn == "Customer"`).

    RED: no lanza. GREEN: la rama de la parte propia de un pedido de la tienda y `missingOn` como parámetro.

11. **Punta a punta.** En `PublicOrderRequestApiTests`, con
    `OpenRigWithOptionalDocumentAsync() => OpenRigAsync((_, body) => body["checkoutFields"] = new { documentRequired = false })` y un
    `BodyWithDocument(rig, string? type, string? number)`:
    - `AnOrderWithoutDocumentEntersAsAnIncompleteCustomer` (CA-1): antes, `StoreApiHarness.SeedCustomerAsync(…, "Ana Pérez",
      phoneE164: "+573001234567", email: "ana@test.co")`; cuerpo sin documento con
      `SubmitWithEvidenceAsync(rig, "order_request_without_document_when_optional.json", …)` → 201; el pedido
      (`LoadOrderAsync`) tiene `Billing.IdentificationNumber == null`; `ClientId` distinto del sembrado; clientes `+1`; el cliente del
      pedido tiene `completeness = 'Incomplete'` e `identification_number IS NULL`.
    - `AnOrderWithoutEmailNorDocumentEntersAsAnIncompleteCustomerWithoutEmail`: tienda con `new { emailRequired = false,
      documentRequired = false }`, sin correo ni documento → 201; el cliente del pedido tiene `email IS NULL` e
      `identification_number IS NULL`.
    - `ADocumentTypeWithoutNumberIs422OnTheNumber` (CA-2): `("CC", null)` →
      `"order_request_document_type_without_number.json"`; 422 `validation.failed` con `errors["billing.identificationNumber"]`;
      `Captcha.Calls == 0`; cero pedidos.
    - `ADocumentNumberWithoutTypeIs422OnTheType` (CA-2): `(null, "123456")` → `"order_request_document_number_without_type.json"`;
      422 con `errors["billing.identificationType"]`; cero pedidos.
    - `AnOrderWithoutDocumentIs422WhenTheStoreRequiresIt` (CA-4): tienda por defecto, sin documento → 422 con las dos claves; cero
      pedidos. Sin evidencia.
    - `AStoreOrderWithoutDocumentIsNotMarkedPaidUntilTheDocumentIsCompleted` (CA-3): `UPDATE tenancy.tenants SET
      customer_document_required_on_billing = true WHERE id = @id` (como `AnIncompleteCustomerWithTheDocumentIsCompletedUnderAnyFieldPolicy`);
      pedido sin documento; asesor con `OrderRead`, `OrderManage`, `OrderApprove`, `OrderInvoice` (como
      `AStoreOrderWithoutEmailIsEditedMarkedPaidAndInvoiced`); `POST …/mark-paid` armado como `HttpRequestMessage` con
      `ApiEvidence.WriteAsync("order_mark_paid_store_order_without_document.json", …)` → 422, `code ==
      "order.order.billed_document_required"`, `missingOn == "BillingParty"`; `PUT …/orders/{id}` con `If-Match` y `billing.party`
      completo con `CC`/`1020304050` → 200; `POST …/mark-paid` → 200; `POST …/invoice` → 200.
    - `AStoreOrderPaidWithoutDocumentIsNotInvoicedWhileTheTenantRequiresIt` (CA-3, facturar): política apagada; pedido sin documento;
      `mark-paid` → 200; `UPDATE … customer_document_required_on_billing = true`; `POST …/invoice` con
      `ApiEvidence.WriteAsync("order_invoice_store_order_without_document.json", …)` → 422 `order.order.billed_document_required`.
    - `AStoreOrderWithoutDocumentIsMarkedPaidWhenTheTenantDoesNotRequireIt`: política apagada → `mark-paid` 200. Guarda, sin evidencia.
    - CA-4: `ASubmissionWithoutEmailIs422WithTheField` y el resto de la clase quedan sin tocar.

    RED: el 201 falla con 422 o con `line_unavailable` si se corre antes de 6-9; el `mark-paid` da 200 antes del paso 10. Corrido en
    orden, cada prueba se escribe y se ve fallar antes de su paso. GREEN: pasos 6-10. Al final del bloque, además de las clases tocadas,
    `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/BilledCustomerFieldsApiTests` (CA-4: el manual sigue con
    `missingOn == "Customer"`).

### Bloque 3: «Mi cuenta», el perfil del comprador y el cierre (CA-5)

12. **Buyers, dominio y DTO.** En `BuyerProfileTests`:
    - `CreateAcceptsAProfileWithoutDocument`: `BuyerBillingData` con tipo y número `null` → se crea; `Data.Billing.IdentificationType`
      `null`.
    - `ReplaceAcceptsAProfileWithoutDocument`: un perfil con documento se reemplaza por uno sin documento.
    - `WithNormalizedCodesTurnsABlankDocumentIntoNull`: `BuyerProfileDto` con `("", "  ")` → `WithNormalizedCodes()` deja los dos
      `null`; con `(" cc ", "123")` deja `"CC"`.
    - `ALegacyStoredPairStillDeserializes` y `CreateRejectsATypeTheCountryDoesNotAllow` siguen en verde.

    En `BuyerSignupTests`, `ANewEmailWithAProfileWithoutDocumentStoresIt`: alta con perfil sin documento → el perfil se guarda (no se
    descarta) y sin documento.

    RED: no compila (`BuyerBillingDto` no anulable) y luego `document_type_not_allowed` / perfil descartado. GREEN: nulabilidad,
    `WithNormalizedCodes`, `AcceptsDocument`, `EnsureDocumentAllowed`, `LogProfileDropped`.

13. **Buyers, validador.** En `BuyerProfileValidatorTests` (un helper `ErrorsWithAsync(BuyerBillingDto billing, bool documentRequired)`
    sobre `BuyerProfileValidation.ValidateAsync`):
    - `AProfileWithoutDocumentIsInvalidWithoutTheStoreSetting` (sin contexto) → `Billing.IdentificationType` y
      `Billing.IdentificationNumber`.
    - `WithTheDocumentOptionalAProfileWithoutDocumentIsValid` (`[Theory]` `(null, null)`, `("", "")`) → sin errores.
    - `WithTheDocumentOptionalATypeWithoutNumberFailsOnTheNumber` y `WithTheDocumentOptionalANumberWithoutTypeFailsOnTheType`.
    - `WithTheDocumentOptionalTheEmailIsStillRequired`: sin documento y sin correo → exactamente `["Billing.Email"]`.

    En `BuyerParityTests`, `TheProfileRulesMatchTheOrderRulesWithTheDocumentOptional` (`[Theory]` con `"no document"` válido, `"type
    only"` inválido, `"number only"` inválido, `"full"` válido): valida el perfil con la clave de `BuyerProfileValidation` y el pedido
    con la de `PublicOrderRequestValidation` en `RootContextData` y compara con `AssertSameVerdict`.

    RED: no compila (`BuyerProfileValidation`). GREEN: `BuyerProfileValidation` y las cadenas del documento de `BuyerProfileValidator`.

14. **Buyers, handler y puerto.** En `BuyersApiHarness`, `FakeBuyerStorefronts` suma `public bool DocumentRequired { get; init; } =
    true;` y lo pasa a `BuyerStorefront`. En `BuyerAccountApiTests` (con `OpenAsync(configure: services => { services.RemoveAll<IBuyerStorefronts>();
    services.AddSingleton<IBuyerStorefronts>(new FakeBuyerStorefronts { DocumentRequired = false }); })`):
    - `UpdateProfileWithoutDocumentIsSavedWhenTheStoreMakesItOptional`: `PUT /profile` con tipo y número `null` → 200;
      `GET /session` trae `profile.billing.identificationType` y `identificationNumber` `null`.
    - `UpdateProfileWithoutDocumentIs422WhenTheStoreRequiresIt` (harness por defecto) → 422 `validation.failed` con
      `errors["billing.identificationType"]` y `errors["billing.identificationNumber"]`.
    - `UpdateProfileWithoutEmailIsStill422WhenTheDocumentIsOptional` → 422 con `errors["billing.email"]`.

    RED: no compila (`BuyerStorefront.DocumentRequired`) y luego 422. GREEN: el parámetro del record y `UpdateBuyerProfileHandler` con
    `BuyerProfileValidation`.

15. **«Mi cuenta» con el adaptador real.** En `PublicOrderBuyerAccountApiTests`, con
    `OpenRigWithOptionalDocumentAsync() => OpenRigAsync(settings: body => body["checkoutFields"] = new { documentRequired = false })` y
    un `PutBuyerAsync(string path, object body, string session)` que arma el `HttpRequestMessage` (como `PostBuyerAsync`):
    - `TheAccountProfileSavesWithoutDocumentWhenTheStoreMakesItOptional` (CA-5): cuenta verificada y sesión; `PUT /buyer/profile` sin
      documento y con correo, con `ApiEvidence.WriteAsync("buyer_profile_without_document_when_optional.json", request, body,
      response)` → 200; `BuyerAsync` trae el perfil con documento `null` y el correo enviado.
    - `TheAccountProfileWithoutDocumentIs422WhenTheStoreRequiresIt` (rig por defecto) → 422 con `errors["billing.identificationNumber"]`.
    - `UpdateProfileFromAnOrderWithoutDocumentSavesItWithoutDocument` (D5): tienda opcional, sesión, pedido con `updateProfile: true`
      sin documento → 201, `buyerSessionRejected == false`, perfil con documento `null`.
    - `CreateAccountFromAnOrderWithoutDocumentKeepsTheProfile` (D5): tienda opcional, `createAccount` con correo y sin documento → 201;
      `DrainBuyerSignupsAsync()`; `buyers.profiles` tiene la fila de la cuenta y `data->'billing'->>'identificationType' IS NULL`.

    RED: `TheAccountProfileSaves…` da 422 (el adaptador no pasa el ajuste). GREEN: `BuyerStorefronts` pasa
    `store.CheckoutFields.DocumentRequired`. Las dos de `updateProfile`/`createAccount` pueden pasar ya por el paso 12: si es así se
    dejan como guardas y el commit lo dice.

16. **Claves de validación.** `ValidationErrorKeyTests` (`tests/ArchitectureTests`) se pone en rojo con las filas nuevas de
    `PublicOrderRequestBodyValidator | billing BillingValidator | identificationType/identificationNumber` y las de
    `BuyerProfileValidator`. RED: la salida literal del diff. GREEN: actualizar `ValidationErrorKeys.snapshot.txt` sólo con esas filas,
    en su propio commit `test:` (como `8a98ec8a5`). Las claves ya existían: no hay clave nueva en el mapa `errors`.

17. **Cierre del bloque.** Correr una vez las clases completas tocadas: unitarias `OnlineStoreTests`, `StoreSettingsHandlerTests`,
    `SubmitOrderRequestValidatorTests`, `StoreCheckoutBlocksTests`, `SubmitOrderRequestHandlerTests`, `OrderStoreFactoryTests`,
    `OrderTests`, `BilledCustomerFieldsRequiredTests`, `BuyerProfileTests`, `BuyerProfileValidatorTests`, `BuyerSignupTests`,
    `BuyerParityTests`, `StoreOrdersAdapterTests`, `ValidationErrorKeyTests`; integración, una por una, `StorePersistenceTests`,
    `StoreSettingsApiTests`, `PublicCatalogApiTests`, `PublicOrderRequestApiTests`, `PublicOrderBuyerAccountApiTests`,
    `BuyerAccountApiTests`, `BuyerSignupRequestedWorkerTests`, `BilledCustomerFieldsApiTests`. `dotnet build src/Api` sin pipe. El gate
    (`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama.

Archivos de evidencia esperados en `TestResults/evidencia/` (contrato de `docs/evidencia.md` del plugin: `{ prueba, peticion,
respuesta }`, escritos por `ApiEvidence.WriteAsync` de `tests/Shared/ApiEvidence.cs`, sólo con datos de seed del harness):

| Archivo | Prueba que lo deja | Muestra |
| --- | --- | --- |
| `store_settings_checkout_document_optional.json` | `StoreSettingsApiTests.CheckoutDocumentRoundTripsAndAnAbsentValueKeepsIt` | `PUT /store/settings` con `checkoutFields.documentRequired: false` → 200 |
| `public_store_checkout_document_optional.json` | `PublicCatalogApiTests.ThePublicStoreSaysWhetherTheCheckoutDocumentIsRequired` | `GET` público con `checkoutFields.documentRequired: false` |
| `order_request_without_document_when_optional.json` | `PublicOrderRequestApiTests.AnOrderWithoutDocumentEntersAsAnIncompleteCustomer` | `POST /order-requests` sin documento → 201 (CA-1) |
| `order_request_document_type_without_number.json` | `PublicOrderRequestApiTests.ADocumentTypeWithoutNumberIs422OnTheNumber` | 422 `validation.failed` en `billing.identificationNumber` (CA-2) |
| `order_request_document_number_without_type.json` | `PublicOrderRequestApiTests.ADocumentNumberWithoutTypeIs422OnTheType` | 422 `validation.failed` en `billing.identificationType` (CA-2) |
| `order_mark_paid_store_order_without_document.json` | `PublicOrderRequestApiTests.AStoreOrderWithoutDocumentIsNotMarkedPaidUntilTheDocumentIsCompleted` | `POST …/mark-paid` → 422 `order.order.billed_document_required`, `missingOn: BillingParty` (CA-3) |
| `order_invoice_store_order_without_document.json` | `PublicOrderRequestApiTests.AStoreOrderPaidWithoutDocumentIsNotInvoicedWhileTheTenantRequiresIt` | `POST …/invoice` → 422 `order.order.billed_document_required` (CA-3) |
| `buyer_profile_without_document_when_optional.json` | `PublicOrderBuyerAccountApiTests.TheAccountProfileSavesWithoutDocumentWhenTheStoreMakesItOptional` | `PUT /buyer/profile` sin documento → 200 (CA-5) |

Cobertura: contrato de ajustes → pasos 1-5; CA-1 → 6, 7, 8, 9, 11; CA-2 → 6, 7, 8, 9, 11; CA-3 → 9 (completar), 10, 11; CA-4 → 1, 2,
4, 5 (valor por defecto), 6 y 13 (sin contexto), 8, 9, 10, 11, `BilledCustomerFieldsApiTests`; CA-5 → 12, 13, 14, 15. D1 → 9 y 11;
D2 → 10 y 11; D3 → 8 y 11; D4 → 12, 14 y 15; D5 → 12 y 15.

## 7. Atajos prohibidos

- **Evidencia tomada a mano**: un `curl`, Postman o una captura. Los ocho `.json` los deja `ApiEvidence.WriteAsync` desde las pruebas
  nombradas.
- **Datos reales en un `.json`: sólo datos de seed** del harness (`ana@test.co`, `Ana Pérez`, `123456`, `1020304050`, el tenant del
  fixture).
- Mandar a Quotations, a Siigo o al perfil un **documento de relleno** (`222222222222`, `0`, el NIT de la empresa) o pasar el pedido a
  consumidor final para esquivar `identification_required` o `billed_document_required`.
- **Relajar `identification_required` para todos los orígenes** o quitarlo de `SetBilling`, o revisar la parte propia en
  `BilledCustomerFieldsRequired` sin mirar `OrderSource.Store`: cambia manuales y Shopify (CA-4).
- **Validar el par a mano en el handler** con un `StoreDomainException` armado, o dejar el validador sin `NotEmpty` cuando no hay
  contexto: rompe `BuyerParityTests` y CA-4.
- **Leer la tienda dentro de un validador**, o que Buyers lea `store.stores` o referencie Store: el dato llega por `RootContextData` y por
  `BuyerStorefront`.
- **Buscar el cliente por correo o por teléfono** cuando no hay documento, o llamar a `FindByDocumentAsync`/`CreateAsync` con el
  documento vacío.
- Callar la nulabilidad del documento con `!` o `?? string.Empty` en el camino del pedido y del perfil: el `null` viaja como `null`
  (`HasDocument` con `MemberNotNullWhen` en Store).
- Dejar `missingOn = "Customer"` en el 422 del pedido de la tienda sin documento (D2).
- Mover el ajuste a `CustomerFieldPolicy` o a Tenancy, o tocar las reglas de completitud de Customers.
- **Una migración que haga `UPDATE` de filas**, sin `DEFAULT true` o anulable.
- Leer `documentRequired` ausente, o `null` dentro de `checkoutFields`, como `false`.
- **Borrar o reescribir** `ABillingBlockWithoutDocumentIsInvalid`, `ABillingRowIsNotChecked`, `ACustomerWithoutDocumentIsRejectedWhenRequired`
  o los casos existentes de `BuyerParityTests`: son las guardas de CA-4.
- Actualizar `ValidationErrorKeys.snapshot.txt` con filas que no salgan de las reglas del documento, o regenerarlo entero.
- Escribir la prueba de RED después del cambio, o reportar «verde» con un `dotnet build | tail` (el exit code es el de `tail`).

## 8. Lo que queda al criterio del implementador

- Los nombres de las claves de `RootContextData` y de `DocumentDemanded`, y si `BuyerProfileValidation` va en `BuyerProfileValidator.cs`
  o en su propio archivo.
- Cómo se parten las cadenas del documento en los dos validadores, siempre que sin contexto las claves con error sean las de hoy y el
  mensaje único de un tipo desconocido no cambie.
- El texto del log nuevo de `SubmitOrderRequestHandler` (en inglés, sin datos personales) y los mensajes de validación (en español,
  tuteando).
- La forma exacta en que el compilador sabe que el par existe (`MemberNotNullWhen` u otro mecanismo sin `!`).
- Cómo se organizan los casos (`[Theory]` o pruebas separadas), los helpers nuevos de las pruebas y cómo se siembra la tienda con el
  documento opcional en `CheckoutRig`.
- La posición de los parámetros nuevos en los records y cómo se ajustan las pruebas que los construyen.
- El timestamp de la migración (lo pone `dotnet ef`).
