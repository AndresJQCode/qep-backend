# Tienda: recoger en tienda con puntos de recogida, pago en tienda y copia del punto en el pedido

Tarjeta: Trello `yKlXtBZp` (<https://trello.com/c/yKlXtBZp>), «[backend] Tienda: recoger en tienda con puntos de recogida, pago en
tienda y copia del punto en el pedido». Rebanada 3 de 3 (la última). Rama: `feature/store-pickup-points` (desde `develop`
`a147f710c`, que ya trae la rebanada 1, `docs/superpowers/specs/2026-12-13-store-payment-methods-design.md`, y la 2,
`docs/superpowers/specs/2026-12-13-store-shipping-price-design.md`, merge `78b298d4b`). Contrato aprobado por el owner el 2026-12-13
(en la tarjeta y en <https://trello.com/c/uKhvkAqo>). Habilita <https://trello.com/c/lKAwgXlq> y <https://trello.com/c/UZBaNe73>.
Migraciones: **dos, aditivas** (Store: tres columnas en `store.stores` y la tabla nueva `store.store_pickup_points`; Quotations:
cuatro columnas nulas en `quotations.orders`), sin corte.

## 1. Qué y por qué

Pedido literal de la tarjeta:

> El tenant prende o apaga los métodos de envío (envío a domicilio, recoger en tienda), arma su lista de puntos de recogida y
> prende pago en tienda. El comprador elige recoger en un punto; el pedido queda como recogida, sin flete, con una copia del
> punto.

Contrato aprobado (copia de la tarjeta):

- `GET`/`PUT /api/v1/tenants/{tenantId}/store/settings` (ya existe, cambia): `deliveryMethods`, `paymentMethods.payInStore`,
  `pickupPoints`, dentro del mismo `PUT` e `If-Match` (P16).
  - `StoreSettingsRequest.deliveryMethods: { homeDelivery: bool, storePickup: bool } | null`: ausente o `null` conserva; inicial
    `homeDelivery: true`, `storePickup: false`. DTO siempre.
  - `paymentMethods.payInStore: bool` (se suma a los de la rebanada 1); inicial `false`.
  - `StoreSettingsRequest.pickupPoints: [{ id: Guid | null, name: string (≤120), address: string (≤200), country: string,
    departmentId: Guid?, cityId: Guid?, cityName: string?, schedule: string (≤200), isActive: bool }] | null`: ausente o `null`
    conserva la lista; si viene, reemplaza la lista entera (`id: null` = punto nuevo; un id que no viene se borra). Ciudad con el
    carril de siempre: CO con ids DIVIPOLA, otro país con `cityName`. DTO: la lista con `id`, `departmentName` y `cityName`
    resueltos.
- `GET /api/v1/public/stores/{host}/` (ya existe, cambia): `homeDelivery` pasa a ser `null` con el método apagado; agrega
  `storePickup: { points: [{ id, name, address, cityName, schedule }] } | null` (sólo puntos activos; `null` con el método apagado);
  `paymentMethods` puede traer `PayInStore`.
- `POST /api/v1/public/stores/{host}/cart/quote` (ya existe, cambia): `deliveryMethod: StorePickup` ⇒ `shippingAmount: 0`.
- `POST /api/v1/public/stores/{host}/order-requests` (ya existe, cambia): `PublicOrderRequestBody.deliveryMethod: string`
  (`HomeDelivery` | `StorePickup`; ausente = `HomeDelivery` mientras el storefront viejo esté en producción) y
  `pickupPointId: Guid | null` (obligatorio con `StorePickup`). Con `StorePickup`: `shipping` debe ser `null`, el pedido queda con
  `IsStorePickup = true`, `ShippingDetails.None` y copia del punto; `PayInStore` ⇒ `Prepaid` con `PaymentMethod = "Pago en tienda"`
  (P18). Recibo: con `PayInStore`, `transfer: null`; agrega `pickupPoint` (la copia) para la confirmación.
- `OrderDetail` (consola) y detalle del pedido en la cuenta del comprador (ya existen, cambian): agregan
  `pickupPoint: { name, address, cityName, schedule } | null` (módulo Quotations, columnas nuevas). `SetDelivery` a envío desde
  «Editar pedido» la borra; pasar a recogida desde «Editar pedido» la deja `null` (el asesor no elige punto).
- Errores: 422 `store.settings.delivery_method_required` → `deliveryMethods` (los dos apagados); 422
  `store.settings.pickup_point_required` → `pickupPoints` (recoger en tienda prendido sin puntos activos); 422
  `store.settings.payment_method_required` → `paymentMethods` (un método de envío prendido sin un pago compatible: envío ⇒ contra
  entrega o transferencia; recogida ⇒ pago en tienda o transferencia); 422 `validation.failed` con
  `pickupPoints[i].name|address|schedule|cityId|cityName` → el campo de ese punto; 422 `store.order.delivery_method_unavailable` →
  `deliveryMethod` (apagado); 422 `store.order.pickup_point_unavailable` → `pickupPointId` (no existe o inactivo); 422
  `store.order.payment_method_not_allowed` → `paymentMethod` (contra entrega con recogida, o pago en tienda con envío).
- No cambia: «Contacto» de la tienda, «Editar pedido» (ya maneja recogida y envío; sólo se suma borrar la copia),
  `PaymentModeErrors.NotOnPickup`.

Criterios de aceptación (copiados de la tarjeta):

- **CA-1.** `PUT` con `storePickup: true` y sin puntos activos responde 422 `pickup_point_required`; con un punto activo guarda y
  devuelve la lista con ids.
- **CA-2.** `PUT` con los dos métodos de envío apagados responde 422 `delivery_method_required`; con recogida prendida sin pago en
  tienda ni transferencia, 422 `payment_method_required`.
- **CA-3.** `GET` público trae `storePickup.points` sólo con los activos, y `homeDelivery: null` con ese método apagado.
- **CA-4.** Un pedido con `StorePickup` + punto activo + `PayInStore` queda con `IsStorePickup = true`, sin flete, `Prepaid`,
  `PaymentMethod = "Pago en tienda"` y la copia del punto; editar o desactivar el punto después no cambia el pedido.
- **CA-5.** Contra entrega con recogida o pago en tienda con envío responde 422 `payment_method_not_allowed`; punto inactivo, 422
  `pickup_point_unavailable`.
- **CA-6.** Pasar el pedido a envío desde «Editar pedido» borra `pickupPoint`.
- **CA-7.** Puntos de recogida en el módulo Store; la copia en Quotations; `ArchitectureTests` en verde.

Fuera de esta rebanada: nada; es la última.

Prototipo: https://claude.ai/artifact/CkCPgp1sUfBUrfCBJCmPpx, mesas `2-checkout-recogida`, `3-confirmacion-transferencia` (variante
pago en tienda), `4-configuracion-tienda` (tarjetas «Envío», «Pago», «Puntos de recogida»), `4e-error-sin-puntos`,
`5-pedido-backoffice`.
Necesidad: https://trello.com/c/uKhvkAqo
Evidencia: API

## 2. Diseño

Términos de la tarjeta (mandan; `docs/glosario.md` todavía no los tiene y los suma el commit `docs:` del cierre en `develop`):

- **Método de envío**: cómo recibe el comprador un pedido de la tienda: **Envío a domicilio** o **Recoger en tienda**. nuevo
- **Recoger en tienda** (`StorePickup`, `IsStorePickup`): método de envío en que el comprador recoge en un **Punto de recogida**,
  sin flete. nuevo
- **Punto de recogida** (`pickupPoint`): lugar de la tienda donde se recoge un pedido (nombre, dirección, ciudad, horario, activo).
  El pedido guarda una copia. No es una sede de Agenda, un centro de trabajo de RR. HH. ni una bodega de WMS. nuevo
- **Pago en tienda** (`PayInStore`): método de pago en que se paga al recoger; sólo con recoger en tienda. nuevo
- **Método de pago**: cómo paga el comprador un pedido de la tienda: **Contra entrega**, **Transferencia** o **Pago en tienda**.
  nuevo

En código:

| Término | Nombre en código | Capa / módulo |
| --- | --- | --- |
| Método de envío | `StoreDeliveryMethod` (enum, el que elige el comprador: `HomeDelivery`, `StorePickup`) y `StoreDeliveryMethods` (los que prende el tenant) | Store.Domain |
| Recoger en tienda | `StoreDeliveryMethod.StorePickup`; en el pedido, `Order.IsStorePickup` (ya existe) | Store.Domain / Quotations.Domain |
| Punto de recogida | `StorePickupPoint` (entidad owned de `OnlineStore`, tabla `store.store_pickup_points`) | Store.Domain + Infrastructure |
| Copia del punto en el pedido | `OrderPickupPoint` (value object owned de `Order`, columnas `quotations.orders.pickup_point_*`) | Quotations.Domain + Infrastructure |
| Pago en tienda | `StorePaymentMethod.PayInStore`, `StorePaymentMethods.PayInStore`, `StoreOrderPaymentTerms.PayInStoreOrderPaymentMethod = "Pago en tienda"` | Store.Domain |
| Método de pago compatible con el de envío | `StoreDeliveryPaymentRules.Allows(StoreDeliveryMethod, StorePaymentMethod)` (static, una sola tabla de la regla) | Store.Domain |

Patrones del repo que se usan: agregado `OnlineStore` con colección owned en tabla propia y `position` sombra (como
`StoreCurrency`), value object owned con default en la base (como `StorePaymentMethods`), validación pura estática en el dominio
llamada desde el handler y repetida en `Configure` (como `ValidatePaymentMethods`), `StoreDomainException` con `IHasFieldErrors`
para los 422 con campo, BFF (colecciones de tamaño fijo, enums por nombre, motivo en el DTO), puerto de Store hacia Quotations con
adaptador en Bootstrapper (`IStoreOrders` → `StoreOrdersAdapter` → `IStoreOrderGateway`), owned opcional en el agregado de
Quotations (como `Quotation.BillingAccount`, `IsRequired(false)`).

### Lo verificado en el código

- **Ajustes.** `UpdateStoreSettingsHandler` (`src/Modules/Store/Modules.Store.Application/UpdateStoreSettings.cs`) ya resuelve
  `paymentMethods` contra lo guardado después de la comprobación de versión y llama `OnlineStore.ValidatePaymentMethods`;
  `Configure` repite la validación y compara con `StateKey()` (el `ToString` de los records). `StoreSettingsInput.PaymentMethods`
  `null` = conservar. Las monedas son `OwnsMany` en `store.store_currencies` con `position` sombra que escribe
  `StoreDbContext.SyncDerivedColumns` y restituye `OnlineStoreRepository.RestoreCurrencyOrder`: los puntos van igual.
- **Ciudad por carril.** `StorePlace` (Store.Domain) ya codifica las dos carriles (CO con departamento y ciudad DIVIPOLA y nombres
  congelados; otro país con `cityName`), y `SubmitOrderRequestHandler.BuildPlaceAsync` resuelve la ciudad con
  `IStoreGeography.FindCityAsync`. Pero los errores de `StorePlace` son `store.order_request.city_invalid` (código del checkout);
  el contrato de los ajustes pide `validation.failed` con `pickupPoints[i].cityId|cityName`. Por eso la forma del carril va en
  `UpdateStoreSettingsValidator` y la ciudad de otro departamento la detecta el handler antes de armar el punto.
- **Métodos de pago.** `StorePaymentMethods(bool CashOnDelivery, bool Transfer)` con `Default`, `Enabled()` y `Accepts()`;
  `StoreOrderPaymentTerms.For` / `TryRecognize` traducen al pedido. El recibo sale del pedido (`ReceiptAsync`), en los tres caminos
  (reintento, carrera, creado). Agregar `PayInStore` es un valor más del enum y del record, y un literal más en
  `StoreOrderPaymentTerms`.
- **El pedido ya sabe ser recogida.** `QuotationParties.IsStorePickup` gana sobre `Shipping` (`Order.AssignParties` descarta la
  parte de entrega); `Order.Build` rechaza contra entrega con recogida (`PaymentModeErrors.NotOnPickup`, no cambia) y valida el
  envío contra `IsStorePickup`. Hoy `StoreOrderGateway.CreateAsync` fija `IsStorePickup: false` en `QuotationPartiesRequest`: pasa a
  `draft.IsStorePickup`. `StoreOrderGateway.ShippingFor(null)` ya da `ShippingDetails.None` (rebanada 2: «`null` = sin envío, que
  usará la recogida»). `StoreCheckoutParties.ShippingParty(billing, null)` devuelve la facturación; con recogida el dominio la
  descarta.
- **`SetDelivery`** (`Order.cs:1074`) es el único camino que cambia `IsStorePickup` de un pedido; devuelve `false` sin tocar nada si
  la entrega no cambió. Ahí se borra la copia al pasar a envío.
- **Detalle de la consola:** `OrderDto` (`OrderMapping.ToDto`) → `OrderResponse` (`OrderResponseComposer`, línea 260). Los campos
  que también deben salir de `/approve`, `/cancel`… van en `OrderResponse` con default al final (precedente `PaymentMode`,
  `ItemizesTax`). **Detalle del comprador:** `BuyerOrderDetail` (`IBuyerOrderGateway.cs`, `ToDetail`) → `BuyerOrdersAdapter` →
  `BuyerOrderDetailDto` (Buyers), como `PaymentMethodLabel` en la rebanada 1.
- **Purga:** `StoreTenantDataPurger` lista y borra cada tabla de `store`: la tabla nueva entra ahí, antes de `stores`.
- **SQL crudo:** `quotations.orders` tiene lectores que listan columnas (`.claude/rules/sql-entre-modulos.md`,
  `.claude/rules/quotations-pos-catalog.md`); cuatro columnas nulas no los rompen y un `INSERT` a mano no necesita llenarlas.
  `store.store_pickup_points` no tiene lectores fuera de Store.
- **Rollout:** un pod viejo no mapea `store_pickup_points` ni las columnas nuevas: al guardar ajustes no las toca (el `UPDATE` de
  EF sólo lleva lo que cambió) y al insertar una tienda nueva la base pone los defaults. Un storefront viejo no manda
  `deliveryMethod` y sigue como envío a domicilio. `PublicStoreDto.homeDelivery` pasa a anulable: el storefront viejo lo recibe
  siempre mientras el tenant no apague el envío.
- 11 pruebas de `StorePersistenceTests` ya fallan en `develop` («Company was not found in this tenant»): la ida y vuelta de las
  columnas y la tabla se prueba por la API, no ahí (mismo criterio de la rebanada 2).

### Piezas por capa

**Store.Domain**

- `StoreDeliveryMethod`: suma `StorePickup`.
- `StoreDeliveryMethods(bool HomeDelivery, bool StorePickup)` (record nuevo, owned como `StorePaymentMethods`): `static Default =
  new(true, false)`, `IReadOnlyList<StoreDeliveryMethod> Enabled()`, `bool Accepts(StoreDeliveryMethod method)`.
- `StorePaymentMethod`: suma `PayInStore` (al final). `StorePaymentMethods(bool CashOnDelivery, bool Transfer, bool PayInStore =
  false)`; `Default = new(true, false, false)`; `Accepts` con el caso nuevo.
- `StoreDeliveryPaymentRules.Allows(StoreDeliveryMethod delivery, StorePaymentMethod payment)` (static nueva): `HomeDelivery` ⇒
  `CashOnDelivery` o `Transfer`; `StorePickup` ⇒ `PayInStore` o `Transfer`. La usan los ajustes y el checkout.
- `StoreOrderPaymentTerms`: `const string PayInStoreOrderPaymentMethod = "Pago en tienda"`; `For(PayInStore)` = `(false,
  "Pago en tienda")`; `TryRecognize` reconoce `!cashOnDelivery && paymentMethod == "Pago en tienda"` como `PayInStore`.
- `StorePickupPoint` (record nuevo, owned): `(Guid Id, string Name, string Address, string Country, Guid? DepartmentId, string?
  DepartmentName, Guid? CityId, string CityName, string Schedule, bool IsActive)`, con `NameMaxLength = 120`,
  `AddressMaxLength = 200`, `ScheduleMaxLength = 200`; fábrica `static StorePickupPoint Create(Guid id, string name, string address,
  StorePlace place, string schedule, bool isActive)` (recorta y toma el carril ya validado de `StorePlace`).
- `OnlineStore`: `DeliveryMethods { get; private set; }` (`Default` al nacer y en el constructor de EF), `IReadOnlyList<
  StorePickupPoint> PickupPoints`, `ActivePickupPoint(Guid id)` → `StorePickupPoint?` (activo o `null`); `Configure` asigna
  `input.DeliveryMethods ?? DeliveryMethods` y `input.PickupPoints ?? PickupPoints`, corre `ValidateDeliveryMethods` (defensa) y los
  suma a `StateKey()`.
- `OnlineStore.ValidateDeliveryMethods(StoreDeliveryMethods delivery, StorePaymentMethods payment, IReadOnlyList<StorePickupPoint>
  points)` (estática y pura, como `ValidatePaymentMethods`), en este orden: ninguno prendido →
  `StoreErrorCodes.DeliveryMethodRequired` con `errors.deliveryMethods`; recogida prendida sin puntos activos →
  `PickupPointRequired` con `errors.pickupPoints`; algún método de envío prendido sin un pago prendido que
  `StoreDeliveryPaymentRules.Allows` → `PaymentMethodRequired` con `errors.paymentMethods`.
- `StoreSettingsInput` suma `StoreDeliveryMethods? DeliveryMethods = null` y `IReadOnlyList<StorePickupPoint>? PickupPoints = null`
  (`null` = conservar).
- `StoreErrorCodes`: `DeliveryMethodRequired = "store.settings.delivery_method_required"`, `PickupPointRequired =
  "store.settings.pickup_point_required"`, `DeliveryMethodUnavailable = "store.order.delivery_method_unavailable"`,
  `PickupPointUnavailable = "store.order.pickup_point_unavailable"`, `PaymentMethodNotAllowed =
  "store.order.payment_method_not_allowed"` (literales del contrato, prefijo `store.order.*` como `PaymentMethodUnavailable`).

**Store.Application**

- `StoreDtos.cs`: `StoreDeliveryMethodsRequest(bool? HomeDelivery, bool? StorePickup)`; `StorePaymentMethodsRequest` suma
  `bool? PayInStore = null` (ausente conserva lo guardado: el backoffice de la rebanada 1 no lo manda); `StorePickupPointRequest(
  Guid? Id, string? Name, string? Address, string? Country, Guid? DepartmentId, Guid? CityId, string? CityName, string? Schedule,
  bool? IsActive)`; `StoreSettingsRequest` suma `StoreDeliveryMethodsRequest? DeliveryMethods = null` e
  `IReadOnlyList<StorePickupPointRequest?>? PickupPoints = null` (comentario BFF: ausente conserva, por el backoffice desplegado).
  `StoreDeliveryMethodsDto(bool HomeDelivery, bool StorePickup)`; `StorePaymentMethodsDto` suma `bool PayInStore`;
  `StorePickupPointDto(Guid Id, string Name, string Address, string Country, Guid? DepartmentId, string? DepartmentName, Guid? CityId,
  string CityName, string Schedule, bool IsActive)`; `StoreSettingsDto` suma `DeliveryMethods` y `PickupPoints` (siempre, en el
  orden guardado, activos e inactivos; comentario BFF).
- `UpdateStoreSettingsValidator` (forma, `validation.failed`): con `deliveryMethods` presente, los dos interruptores no nulos
  (`deliveryMethods.homeDelivery`, `deliveryMethods.storePickup`); con `pickupPoints` presente: cada entrada no nula; `name`,
  `address` y `schedule` no vacíos y con su tope (`pickupPoints[i].name|address|schedule`); `country` de 2 letras
  (`pickupPoints[i].country`, ver § 8, decisiones abiertas); CO ⇒ `departmentId` y `cityId` presentes y no vacíos y sin `cityName`
  (`pickupPoints[i].cityId`); otro país ⇒ `cityName` no vacío, ≤120 y sin ids (`pickupPoints[i].cityName`); `isActive` no nulo
  (`pickupPoints[i].isActive`); ids no repetidos (`pickupPoints[i].id`); tope de la lista `MaxPickupPoints` (`pickupPoints`).
- `UpdateStoreSettingsHandler` (dependencia nueva `IStoreGeography`), tras la comprobación de versión:
  - `deliveryMethods = body.DeliveryMethods is { } d ? new(d.HomeDelivery!.Value, d.StorePickup!.Value) : store.DeliveryMethods`;
    `paymentMethods` suma `requested.PayInStore ?? store.PaymentMethods.PayInStore`.
  - `pickupPoints = body.PickupPoints is null ? store.PickupPoints : await ResolvePickupPointsAsync(store, body.PickupPoints,
    cancellationToken)`. `ResolvePickupPointsAsync(OnlineStore store, IReadOnlyList<StorePickupPointRequest?> requested,
    CancellationToken)` → `List<StorePickupPoint>`: `id: null` ⇒ `Guid.NewGuid()`; un id que no es de la tienda ⇒
    `validation.failed` con `pickupPoints[i].id`; país desconocido (`countries.IsKnown`) ⇒ `pickupPoints[i].country`; CO ⇒
    `geography.FindCityAsync(cityId)`, ciudad inexistente o de otro departamento ⇒ `pickupPoints[i].cityId`; arma `StorePlace` y
    `StorePickupPoint.Create`. Los `validation.failed` salen como `StoreDomainException(StoreErrorCodes.ValidationFailed, ...,
    fieldErrors)` (precedente: el tope de monedas de `ValidateCurrencies`).
  - `OnlineStore.ValidateDeliveryMethods(deliveryMethods, paymentMethods, pickupPoints)` antes de `ValidatePaymentMethods`.
  - `StoreSettingsInput` con los dos campos nuevos; `Snapshot` suma `["deliveryMethods"]` y `["pickupPoints"]` (sólo el nombre del
    campo sale a auditoría).
- `StoreSettingsComposer`: `DeliveryMethods`, `PayInStore` y `PickupPoints`.
- `PublicStoreDtos.cs`: `PublicStoreDto.HomeDelivery` pasa a `PublicHomeDeliveryDto?` (null con el método apagado) y suma
  `PublicStorePickupDto? StorePickup` al final; `PublicStorePickupDto(IReadOnlyList<PublicPickupPointDto> Points)`;
  `PublicPickupPointDto(Guid Id, string Name, string Address, string CityName, string Schedule)` (comentario BFF: sólo activos, en el
  orden guardado; sin país ni ids de ciudad, que el checkout no usa). `GetPublicStoreHandler` los llena con
  `store.DeliveryMethods.Accepts(...)`.
- `QuotePublicCartHandler`: `StoreDeliveryMethod` del cuerpo (ausente = `HomeDelivery`); con `StorePickup` el flete es `null`
  (`shippingAmount` 0 sale del motor y del camino sin líneas). El validador ya acepta cualquier nombre del enum.
- `SubmitOrderRequest.cs`:
  - `PublicOrderRequestBody` suma `string? DeliveryMethod = null, Guid? PickupPointId = null` al final (los `new` posicionales de
    `BuyerParityTests` siguen compilando). Ninguno entra a las reglas de forma salvo una: `Shipping` debe ser `null` cuando
    `DeliveryMethod` es `StorePickup` (`validation.failed` con la clave `Shipping`, la que ya usa FluentValidation en este cuerpo).
  - `PublicReceiptPickupPointDto(string Name, string Address, string CityName, string Schedule)`;
    `PublicOrderRequestReceiptDto` suma `PublicReceiptPickupPointDto? PickupPoint = null` al final.
  - `SubmitOrderRequestHandler`: `RequireDeliveryMethod(OnlineStore store, string? deliveryMethod)` → `StoreDeliveryMethod`
    (ausente ⇒ `HomeDelivery`; desconocido o apagado ⇒ `DeliveryMethodUnavailable` con `errors.deliveryMethod`) y
    `EnsurePaymentFitsDelivery(StoreDeliveryMethod delivery, StorePaymentMethod payment)` (`!StoreDeliveryPaymentRules.Allows` ⇒
    `PaymentMethodNotAllowed` con `errors.paymentMethod`), los dos junto a `RequirePaymentMethod`, **antes** de `FindExistingAsync`.
    `RequirePickupPoint(OnlineStore store, Guid? pickupPointId)` → `StorePickupPoint` (`null`, inexistente o inactivo ⇒
    `PickupPointUnavailable` con `errors.pickupPointId`), sólo con `StorePickup` y **después** de `FindExistingAsync` (el reintento
    devuelve el pedido aunque el punto se haya desactivado, como el flete de la rebanada 2). Con `StorePickup` no se llama
    `RequireFreightAsync`: flete `null`. El borrador lleva `IsStorePickup` y `PickupPoint` (copia `StoreOrderPickupPoint`). El
    recibo suma `PickupPoint` desde `order.PickupPoint` (el del pedido, no el de los ajustes).
- `IStoreOrders.cs`: `StoreOrderPickupPoint(string Name, string Address, string CityName, string Schedule)` (record nuevo);
  `StoreOrderDraft` suma `bool IsStorePickup = false, StoreOrderPickupPoint? PickupPoint = null`; `StoreOrderCreated` suma
  `StoreOrderPickupPoint? PickupPoint = null`.

**Store.Infrastructure**

- `StoreDbContext`: `OwnsOne(DeliveryMethods)` en `store.stores`, columnas `delivery_home` (default `true`) y
  `delivery_store_pickup` (default `false`), las dos `ValueGeneratedNever()`, `Navigation(...).IsRequired()` (mismo motivo escrito
  que `PaymentMethods`); `payment_pay_in_store` (default `false`, `ValueGeneratedNever()`) dentro del owned de pagos.
  `ConfigurePickupPoints`: `OwnsMany(PickupPoints)` en `store.store_pickup_points`, FK `tenant_id`, clave `id`
  (`ValueGeneratedNever`), `position` sombra, columnas `name` (120), `address` (200), `country` (2), `department_id`,
  `department_name` (120), `city_id`, `city_name` (120), `schedule` (200), `is_active`; índice `IX_store_pickup_points_tenant`;
  `UsePropertyAccessMode(Field)`. `SyncDerivedColumns` escribe también la posición de los puntos.
- `OnlineStoreRepository.FindAsync` restituye también el orden de los puntos (generalizar `RestoreCurrencyOrder` a la colección).
- Migración `AddStorePickupPoints` (`dotnet ef migrations add AddStorePickupPoints --project
  src/Modules/Store/Modules.Store.Infrastructure --context StoreDbContext -o Persistence/Migrations`): `Up` = tres `AddColumn`
  boolean `NOT NULL` con default (`delivery_home` true, `delivery_store_pickup` false, `payment_pay_in_store` false) + `CreateTable`
  `store.store_pickup_points` con su FK (cascade a `stores`) e índice. `Down` = `DropTable` + tres `DropColumn`. Nada de `UPDATE`
  ni `DELETE` en el `Up`.
- `StoreTenantDataPurger`: `store_pickup_points` en `Tables` y su `DELETE` antes del de `stores`.

**Quotations**

- `OrderPickupPoint(string Name, string Address, string CityName, string Schedule)` (record nuevo en Quotations.Domain; recorta y
  exige texto no vacío con los topes 120/200/120/200, `ArgumentException` si no: los datos llegan ya validados por la tienda).
- `Order.PickupPoint { get; private set; }` (`OrderPickupPoint?`). `Order.CreateFromStore(..., ShippingDetails? shipping = null,
  OrderPickupPoint? pickupPoint = null)`: con punto y `parties.IsStorePickup == false` ⇒ `ArgumentException` (invariante del
  llamador); asigna la copia. El comentario deja de decir «nunca recogida».
- `Order.SetDelivery`: cuando cambia y `isStorePickup == false`, `PickupPoint = null` (pasar a recogida ya la deja `null`: un pedido
  con envío no tiene copia).
- `QuotationsDbContext`: `order.OwnsOne(value => value.PickupPoint, ...)` con `pickup_point_name` (120), `pickup_point_address`
  (200), `pickup_point_city_name` (120), `pickup_point_schedule` (200); `order.Navigation(value => value.PickupPoint)
  .IsRequired(false)` (precedente `Quotation.BillingAccount`).
- Migración `AddOrderPickupPoint` (`--project src/Modules/Quotations/Modules.Quotations.Infrastructure --context
  QuotationsDbContext -o Persistence/Migrations`): `Up` = cuatro `AddColumn` nulas en `quotations.orders`; `Down` = cuatro
  `DropColumn`.
- `IStoreOrderGateway.cs`: `StoreOrderPickupPoint(string Name, string Address, string CityName, string Schedule)` (record nuevo);
  `StoreOrderDraft` suma `bool IsStorePickup = false, StoreOrderPickupPoint? PickupPoint = null`; `StoreOrderResult` suma
  `StoreOrderPickupPoint? PickupPoint = null`. `CreateAsync`: `IsStorePickup: draft.IsStorePickup` en `QuotationPartiesRequest` y
  `pickupPoint` a `CreateFromStore`; `ToResult` copia `order.PickupPoint`.
- `OrdersDtos.cs`: `OrderPickupPointDto(string Name, string Address, string CityName, string Schedule)`; `OrderDto` y
  `OrderResponse` suman `OrderPickupPointDto? PickupPoint = null` al final (comentario BFF: la pantalla pinta el punto sin buscarlo
  en la tienda; viaja en `OrderResponse` para que también lo traigan `/approve`, `/cancel`…). `OrderMapping.ToDto` y
  `OrderResponseComposer` lo llenan.
- `IBuyerOrderGateway.cs`: `BuyerOrderPickupPoint(string Name, string Address, string CityName, string Schedule)`;
  `BuyerOrderDetail` suma `BuyerOrderPickupPoint? PickupPoint = null`; `ToDetail` lo copia.

**Buyers**

- `BuyerOrders.cs`: `BuyerOrderPickupPointDto(string Name, string Address, string CityName, string Schedule)`;
  `BuyerOrderDetailDto` suma `BuyerOrderPickupPointDto? PickupPoint` (comentario BFF).

**Bootstrapper**

- `StoreOrdersAdapter`: `ToGatewayDraft` mapea `IsStorePickup` y `PickupPoint` (alias, como `StoreOrderFreight`), y el resultado
  devuelve `PickupPoint` a `StoreOrderCreated`.
- `BuyerOrdersAdapter.ToDetail` copia `PickupPoint`.

### Alternativas descartadas

- **Leer el punto vigente de los ajustes para el detalle o el recibo** (camino corto, sin columnas en Quotations): editar o
  desactivar el punto cambiaría pedidos ya hechos (CA-4 lo prohíbe) y Quotations tendría que leer Store.
- **Guardar sólo el id del punto en el pedido:** mismo problema y un dato de Store por id en Quotations.
- **Puntos como JSON en una columna de `store.stores`:** rompe el patrón de colección owned con tabla propia (`store_currencies`) y
  deja la posición, los topes y la purga sin el mismo trato.
- **Reutilizar `StorePlace` como owned anidado dentro del punto:** su constructor valida y lanza `city_invalid` (código del checkout);
  el punto guarda los mismos campos planos y usa `StorePlace` sólo para armar el carril.
- **Validar el carril de ciudad del punto con `StorePlace` y dejar salir `store.order_request.city_invalid`:** el contrato pide
  `validation.failed` con `pickupPoints[i].cityId|cityName`.
- **Reglas de compatibilidad envío/pago en dos lugares (ajustes y checkout):** una sola tabla, `StoreDeliveryPaymentRules`.
- **Dejar que `Order.Build` rechace contra entrega con recogida (`order.order.shipping_not_allowed_on_pickup`):** el contrato pide
  `store.order.payment_method_not_allowed` antes de crear nada; el adaptador lo traduciría a `line_unavailable`.
- **Pedir el punto también en «Editar pedido»:** el contrato dice que el asesor no elige punto.
- **`payInStore` obligatorio dentro de `paymentMethods`:** el backoffice de la rebanada 1 manda el objeto sin él y cada guardado
  sería 422.
- **Validar `deliveryMethod`/`pickupPointId` en `PublicOrderRequestBodyValidator`:** daría `validation.failed` en vez de los códigos
  del contrato y movería el validador que amarra `BuyerParityTests` (sólo la regla «`shipping` nulo con recogida» va ahí, porque el
  contrato no le da código propio).

## 3. Código a imitar

| Pieza nueva | Imitar |
| --- | --- |
| `StoreDeliveryMethods` owned con defaults y `ValueGeneratedNever` | `StorePaymentMethods` + `store.OwnsOne(value => value.PaymentMethods, ...)` en `src/Modules/Store/Modules.Store.Infrastructure/Persistence/StoreDbContext.cs` |
| `StorePickupPoint` en tabla propia con `position` | `ConfigureCurrencies` en el mismo `StoreDbContext.cs`, `SyncDerivedColumns` y `OnlineStoreRepository.RestoreCurrencyOrder` (`src/Modules/Store/Modules.Store.Infrastructure/Persistence/OnlineStoreRepository.cs`) |
| `ValidateDeliveryMethods` estática y pura con claves | `OnlineStore.ValidatePaymentMethods` en `src/Modules/Store/Modules.Store.Domain/OnlineStore.cs` |
| `StoreDeliveryPaymentRules` y `PayInStore` en los términos | `src/Modules/Store/Modules.Store.Domain/StoreOrderPaymentTerms.cs` |
| Interruptores opcionales que conservan lo guardado | `StorePaymentMethodsRequest` y su bloque `When(...)` en `UpdateStoreSettings.cs` |
| Reglas de carril de ciudad en un validador | `PublicOrderRequestBodyValidator.HasCity` / `ColombianIdsComplete` en `src/Modules/Store/Modules.Store.Application/SubmitOrderRequest.cs` |
| Resolver la ciudad DIVIPOLA y congelar nombres | `SubmitOrderRequestHandler.BuildPlaceAsync` (mismo archivo) |
| `validation.failed` desde el dominio de Store | el tope de monedas en `OnlineStore.ValidateCurrencies` |
| `RequireDeliveryMethod` / `RequirePickupPoint` | `RequirePaymentMethod` y `PaymentMethodUnavailable()` en `SubmitOrderRequest.cs` |
| Migración aditiva de Store | `src/Modules/Store/Modules.Store.Infrastructure/Persistence/Migrations/20261213152951_AddStorePaymentMethods.cs` |
| Owned opcional en un agregado de Quotations | `quotation.OwnsOne(value => value.BillingAccount, ...)` + `IsRequired(false)` en `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsDbContext.cs` (línea 216) |
| Migración aditiva de Quotations (columnas nulas) | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/Migrations/20261111044329_AddOrderBuyerNotes.cs` |
| Parámetro opcional al final de `CreateFromStore` y de los borradores | `ShippingDetails? shipping` de la rebanada 2 en `Order.CreateFromStore` y `StoreOrderDraft.Freight` en `IStoreOrderGateway.cs` |
| Campo nuevo en `OrderResponse` con default | `PaymentMode` / `ItemizesTax` en `OrdersDtos.cs` + `OrderResponseComposer.cs` |
| Campo nuevo en el detalle del comprador | `PaymentMethodLabel`: `IBuyerOrderGateway.ToDetail` → `src/Bootstrapper/BuyerOrdersAdapter.cs` → `BuyerOrderDetailDto` |
| Tabla nueva en la purga | `src/Modules/Store/Modules.Store.Infrastructure/Persistence/StoreTenantDataPurger.cs` y `tests/Modules/Store/Modules.Store.IntegrationTests/StoreTenantDataPurgerTests.cs` |
| `PUT /orders/{id}` con `delivery` en integración | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderEditsApiTests.cs` |
| Evidencia de API | `tests/Shared/ApiEvidence.cs`; uso en `StoreSettingsApiTests.PutWithEvidenceAsync` y `PublicCatalogApiTests` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: BFF (colecciones de tamaño fijo, enums por nombre, motivo escrito en el DTO); un 422 de
  dominio con campo lleva el mapa `errors` (`StoreDomainException` con `IHasFieldErrors`); ningún status armado a mano; Application
  no referencia EF; un caso de uso con texto libre lleva validador (los textos del punto).
- `CLAUDE.md` § Reglas duras: el `Up` de una migración nunca borra ni pisa datos (sólo `AddColumn` y `CreateTable`), y antes del
  merge se revisan los dos `Up` y se le informa al owner; TDD con RED y GREEN literales; no inventar; commits con `Session:` y
  `Co-Authored-By:`.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición; `dotnet build ... | tail` esconde el exit code;
  rutas absolutas del worktree; `Api.exe` corriendo bloquea las de integración.
- `.claude/rules/build-y-despliegue.md`: expand/contract (las dos migraciones sólo agregan) y el comando `dotnet ef migrations add`
  con el factory de diseño.
- `.claude/rules/buyers-store.md`: `BuyerParityTests` (los campos nuevos del cuerpo van al final con default y no tocan las reglas de
  facturación ni de envío); la nota del comprador sigue en `BuyerNotes`.
- `.claude/rules/quotations-pos-catalog.md`: la entrega se edita con `Order.SetDelivery` (ahí se borra la copia); `INSERT` a mano en
  `quotations.orders` (columnas nuevas nulas, nada que llenar).
- `.claude/rules/sql-entre-modulos.md`: columnas nuevas en `quotations.orders` (lectores crudos listan columnas: no se rompen) y
  tabla nueva en `store` sin lectores de afuera.
- `.claude/rules/companies.md`: `StoreUnitOfWork` toma el candado por `Currencies[].BillingAccount`; los puntos no referencian
  compañías.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre mientras se itera, Kiri en Windows
  (`-e DOCKER_HOST=npipe://./pipe/kiri`), nunca dos corridas de integración a la vez.

## 5. Archivos

Producción, Store:

- `src/Modules/Store/Modules.Store.Domain/StoreDeliveryMethod.cs`: suma `StorePickup`.
- `src/Modules/Store/Modules.Store.Domain/StoreDeliveryMethods.cs` (nuevo): métodos de envío prendidos, `Default`, `Enabled()`, `Accepts()`.
- `src/Modules/Store/Modules.Store.Domain/StoreDeliveryPaymentRules.cs` (nuevo): qué pago admite cada método de envío.
- `src/Modules/Store/Modules.Store.Domain/StorePaymentMethod.cs`: suma `PayInStore`.
- `src/Modules/Store/Modules.Store.Domain/StorePaymentMethods.cs`: `PayInStore`, `Default`, `Accepts`.
- `src/Modules/Store/Modules.Store.Domain/StoreOrderPaymentTerms.cs`: literal «Pago en tienda», `For`, `TryRecognize`.
- `src/Modules/Store/Modules.Store.Domain/StorePickupPoint.cs` (nuevo): el punto de recogida y su fábrica.
- `src/Modules/Store/Modules.Store.Domain/OnlineStore.cs`: `DeliveryMethods`, `PickupPoints`, `ActivePickupPoint`, `ValidateDeliveryMethods`, `Configure`, `StateKey`.
- `src/Modules/Store/Modules.Store.Domain/StoreSettingsInput.cs`: `DeliveryMethods` y `PickupPoints`.
- `src/Modules/Store/Modules.Store.Domain/StoreErrorCodes.cs`: cinco códigos.
- `src/Modules/Store/Modules.Store.Application/StoreDtos.cs`: requests y DTO de envío, pago en tienda y puntos.
- `src/Modules/Store/Modules.Store.Application/UpdateStoreSettings.cs`: validador, `ResolvePickupPointsAsync`, validaciones, `Snapshot`.
- `src/Modules/Store/Modules.Store.Application/StoreSettingsComposer.cs`: llena los campos nuevos.
- `src/Modules/Store/Modules.Store.Application/PublicStoreDtos.cs`: `HomeDelivery` anulable, `StorePickup`, `PublicPickupPointDto`.
- `src/Modules/Store/Modules.Store.Application/GetPublicStore.cs`: `homeDelivery`/`storePickup` según los métodos prendidos.
- `src/Modules/Store/Modules.Store.Application/QuotePublicCart.cs`: sin flete con `StorePickup`.
- `src/Modules/Store/Modules.Store.Application/SubmitOrderRequest.cs`: cuerpo, regla de `Shipping`, recibo, `RequireDeliveryMethod`, `EnsurePaymentFitsDelivery`, `RequirePickupPoint`, borrador.
- `src/Modules/Store/Modules.Store.Application/IStoreOrders.cs`: `StoreOrderPickupPoint`, borrador y resultado con recogida.
- `src/Modules/Store/Modules.Store.Infrastructure/Persistence/StoreDbContext.cs`: owned de envío, `payment_pay_in_store`, tabla de puntos, posición.
- `src/Modules/Store/Modules.Store.Infrastructure/Persistence/OnlineStoreRepository.cs`: orden de los puntos al cargar.
- `src/Modules/Store/Modules.Store.Infrastructure/Persistence/StoreTenantDataPurger.cs`: purga la tabla nueva.
- `src/Modules/Store/Modules.Store.Infrastructure/Persistence/Migrations/<ts>_AddStorePickupPoints.cs` (+ `.Designer.cs`, `StoreDbContextModelSnapshot.cs`): migración aditiva.

Producción, Quotations, Buyers y Bootstrapper:

- `src/Modules/Quotations/Modules.Quotations.Domain/OrderPickupPoint.cs` (nuevo): copia del punto en el pedido.
- `src/Modules/Quotations/Modules.Quotations.Domain/Order.cs`: `PickupPoint`, `CreateFromStore` con punto, `SetDelivery` borra la copia.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsDbContext.cs`: owned opcional `pickup_point_*`.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/Migrations/<ts>_AddOrderPickupPoint.cs` (+ `.Designer.cs`, `QuotationsDbContextModelSnapshot.cs`): migración aditiva.
- `src/Modules/Quotations/Modules.Quotations.Application/IStoreOrderGateway.cs`: recogida y copia en borrador, `CreateAsync` y resultado.
- `src/Modules/Quotations/Modules.Quotations.Application/OrdersDtos.cs`: `OrderPickupPointDto` en `OrderDto` y `OrderResponse`.
- `src/Modules/Quotations/Modules.Quotations.Application/OrderMapping.cs`: llena `PickupPoint`.
- `src/Modules/Quotations/Modules.Quotations.Application/OrderResponseComposer.cs`: llena `PickupPoint`.
- `src/Modules/Quotations/Modules.Quotations.Application/IBuyerOrderGateway.cs`: `BuyerOrderPickupPoint` en el detalle.
- `src/Modules/Buyers/Modules.Buyers.Application/BuyerOrders.cs`: `BuyerOrderPickupPointDto` en `BuyerOrderDetailDto`.
- `src/Bootstrapper/StoreOrdersAdapter.cs`: recogida y copia de ida y vuelta.
- `src/Bootstrapper/BuyerOrdersAdapter.cs`: copia `PickupPoint`.

Pruebas:

- `tests/Modules/Store/Modules.Store.UnitTests/OnlineStoreTests.cs`: valores iniciales, `ValidateDeliveryMethods`, `Configure`, `StoreDeliveryPaymentRules`, `StoreOrderPaymentTerms`.
- `tests/Modules/Store/Modules.Store.UnitTests/UpdateStoreSettingsValidatorTests.cs`: forma de `deliveryMethods` y de cada punto.
- `tests/Modules/Store/Modules.Store.UnitTests/StoreSettingsHandlerTests.cs` (+ `StoreSettingsTestDoubles.cs`: geografía falsa): ids, ciudad, conservar.
- `tests/Modules/Store/Modules.Store.UnitTests/SubmitOrderRequestHandlerTests.cs` (+ `CheckoutRig.cs`: `FakeOrders` guarda recogida y copia): envío, compatibilidad, punto, recibo, reintento; validador de `Shipping`.
- `tests/Modules/Store/Modules.Store.IntegrationTests/StoreSettingsApiTests.cs`: CA-1, CA-2 y campos del punto, con evidencia.
- `tests/Modules/Store/Modules.Store.IntegrationTests/PublicCatalogApiTests.cs`: CA-3 con evidencia.
- `tests/Modules/Store/Modules.Store.IntegrationTests/PublicCartQuoteApiTests.cs`: `StorePickup` sin envío, con evidencia; el caso «desconocido» deja de usar `StorePickup`.
- `tests/Modules/Store/Modules.Store.IntegrationTests/PublicOrderRequestApiTests.cs`: CA-4, CA-5 con evidencia.
- `tests/Modules/Store/Modules.Store.IntegrationTests/StoreOrderDetailApiTests.cs`: detalle de la consola con la copia y CA-6, con evidencia.
- `tests/Modules/Store/Modules.Store.IntegrationTests/PublicBuyerOrdersApiTests.cs`: detalle del comprador con la copia, con evidencia.
- `tests/Modules/Store/Modules.Store.IntegrationTests/StoreTenantDataPurgerTests.cs`: la purga borra los puntos.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrderStoreFactoryTests.cs`: `CreateFromStore` de recogida con copia.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrderDeliveryTests.cs`: `SetDelivery` borra o conserva la copia.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/BuyerOrderGatewayTests.cs`: `PickupPoint` en el detalle.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/StoreOrderGatewayTests.cs`: el gateway guarda y devuelve la copia.
- `tests/Bootstrapper/Bootstrapper.UnitTests/StoreOrdersAdapterTests.cs`: recogida y copia de ida y vuelta.
- `tests/Bootstrapper/Bootstrapper.UnitTests/BuyerOrdersAdapterTests.cs`: copia `PickupPoint`.

## 6. Pasos

Tres bloques, un implementador cada uno; cada tarea es un commit. El bloque 2 no depende del 1 (otro módulo) y puede correr en
paralelo; el 3 necesita los dos. RED de compilación con la salida del build; integración filtrada por nombre
(`--filter "FullyQualifiedName~<Prueba>"`, Kiri). La evidencia la escribe cada prueba nombrada con
`ApiEvidence.WriteAsync("<archivo>.json", request, body, response)`, con datos de seed de los fixtures (`StoreSettingsFixture`,
`PublicStoreFixture`, `BuyerOrdersRig`) y textos de prueba inventados (p. ej. punto «Bodega Centro», «Calle 10 # 5-20», «Lunes a
viernes 8:00 a 17:00»), al contrato de `docs/evidencia.md` del plugin (`{ prueba, peticion: { metodo, ruta, cabeceras, cuerpo },
respuesta: { status, cabeceras, cuerpo } }` en `TestResults/evidencia/` de la raíz del worktree). En una `[Theory]` la evidencia se
escribe sólo en el caso nombrado.

Datos de las pruebas: la tienda del fixture vende COP (cuenta «Bancolombia» `A-COP-1`) a `CO`; `CAM-001` cuesta 50 000 COP. Los
ids DIVIPOLA de un punto en Colombia salen de la geografía que ya usan `PublicOrderRequestApiTests` / `PublicGeographyApiTests`
(no se suponen); un punto fuera de Colombia usa `country: "US"`, `cityName: "Miami"`.

### Bloque 1: dominio de Store, ajustes y `GET` público (CA-1, CA-2, CA-3, CA-7)

**Tarea 1.1: dominio de envío, pago en tienda y puntos.** Primero, en `OnlineStoreTests`:

- `ANewStoreDeliversHomeOnlyWithoutPointsNorPayInStore`: `CreateEmpty(...)` → `DeliveryMethods == new(true, false)`,
  `PickupPoints` vacía, `PaymentMethods == new(true, false, false)`.
- `BothDeliveryMethodsOffFailsWithDeliveryMethodRequired`: `ValidateDeliveryMethods(new(false, false), Default pagos, [])` →
  `Code == "store.settings.delivery_method_required"`, `FieldErrors` exactamente `{"deliveryMethods"}`.
- `StorePickupWithoutAnActivePointFailsWithPickupPointRequired`: `new(true, true)`, pagos `(true, false, true)`, un punto inactivo →
  `store.settings.pickup_point_required`, `FieldErrors` `{"pickupPoints"}`.
- `ADeliveryMethodWithoutACompatiblePaymentFailsWithPaymentMethodRequired` (`[Theory]`): envío `(false, true)` + pagos
  `(true, false, false)` y envío `(true, false)` + pagos `(false, false, true)` → `store.settings.payment_method_required`,
  `FieldErrors` `{"paymentMethods"}`.
- `CompatiblePaymentsAreValid` (`[Theory]`): `(false, true)` + `(false, true, false)`; `(true, true)` + `(true, false, true)` → no
  lanzan.
- `PaymentFitsDeliveryOnlyAsTheContractSays` (`[Theory]` sobre los 6 pares de `StoreDeliveryPaymentRules.Allows`):
  `HomeDelivery`/`CashOnDelivery` true, `HomeDelivery`/`Transfer` true, `HomeDelivery`/`PayInStore` false, `StorePickup`/`CashOnDelivery`
  false, `StorePickup`/`Transfer` true, `StorePickup`/`PayInStore` true.
- `PayInStoreGoesToTheOrderAsPagoEnTienda`: `StoreOrderPaymentTerms.For(PayInStore) == (false, "Pago en tienda")` y
  `TryRecognize(false, "Pago en tienda", out m)` es `true` con `m == PayInStore`.
- `ConfigureReplacesThePointsInOrderAndAChangeBumpsTheVersion`: `Configure` con dos puntos (A activo, B inactivo) y recogida
  prendida deja `PickupPoints` = [A, B] y devuelve `true`; repetido, `false`; con B renombrado, `true`.
- `ConfigureWithNullDeliveryAndPointsKeepsTheSaved`: input con `DeliveryMethods = null` y `PickupPoints = null` conserva los
  guardados.
- `ActivePickupPointIgnoresInactiveAndUnknown`: `ActivePickupPoint(A.Id) == A`, `ActivePickupPoint(B.Id) == null`,
  `ActivePickupPoint(Guid.NewGuid()) == null`.

Cambio: `StoreDeliveryMethod.StorePickup`, `StoreDeliveryMethods`, `StoreDeliveryPaymentRules`, `StorePaymentMethod.PayInStore`,
`StorePaymentMethods.PayInStore`, `StoreOrderPaymentTerms`, `StorePickupPoint`, `StoreErrorCodes` (cinco códigos),
`StoreSettingsInput`, `OnlineStore` (`ValidateDeliveryMethods(StoreDeliveryMethods delivery, StorePaymentMethods payment,
IReadOnlyList<StorePickupPoint> points)`, `ActivePickupPoint(Guid id)`, `Configure`, `StateKey`).

**Tarea 1.2: `PUT`/`GET` de los ajustes y persistencia.** Primero:

- `UpdateStoreSettingsValidatorTests.APickupPointFieldOutOfShapeIsAValidationErrorOnThatPoint` (`[Theory]`): `name` vacío →
  `pickupPoints[0].name`; `name` de 121 → `pickupPoints[0].name`; `address` de 201 → `pickupPoints[0].address`; `schedule` vacío →
  `pickupPoints[0].schedule`; CO sin `cityId` → `pickupPoints[0].cityId`; `US` sin `cityName` → `pickupPoints[0].cityName`;
  `isActive` null → `pickupPoints[0].isActive`; `pickupPoints = null` no falla.
- `UpdateStoreSettingsValidatorTests.ADeliveryMethodsObjectWithAMissingFlagIsAValidationError`: `new(true, null)` falla
  `deliveryMethods.storePickup`; `null` no falla.
- `StoreSettingsHandlerTests.ANewPointGetsAnIdAndAnUnknownIdIsRejected`: punto con `id: null` → respuesta con un id no vacío; con
  un id que la tienda no tiene → `validation.failed` con `FieldErrors` `{"pickupPoints[0].id"}` y la unidad de trabajo no guarda.
- `StoreSettingsHandlerTests.AColombianPointFreezesTheNamesAndACityOfAnotherDepartmentIsRejected`: geografía falsa con la ciudad →
  `DepartmentName` y `CityName` de la geografía; ciudad de otro departamento → `FieldErrors` `{"pickupPoints[0].cityId"}`.
- `StoreSettingsHandlerTests.AbsentDeliveryMethodsPointsAndPayInStoreKeepTheSaved`: tienda guardada con `(false, true)`, un punto y
  `PayInStore` prendido; `PUT` con `paymentMethods { cashOnDelivery, transfer }` sin `payInStore` y sin `deliveryMethods` ni
  `pickupPoints` → los tres se conservan.
- `StoreSettingsApiTests.StorePickupWithoutAnActivePointIs422PickupPointRequired` (**CA-1**): `deliveryMethods { true, true }`,
  `payInStore: true`, `pickupPoints` con un punto inactivo → 422 `store.settings.pickup_point_required`, `errors.pickupPoints`, y el
  `GET` sigue con lo anterior. Evidencia: `store_settings_pickup_point_required.json`.
- `StoreSettingsApiTests.StorePickupWithAnActivePointSavesAndReturnsTheListWithIds` (**CA-1**): el `GET` de una tienda nunca guardada
  trae `deliveryMethods { homeDelivery: true, storePickup: false }`, `paymentMethods.payInStore: false` y `pickupPoints: []`; `PUT`
  con `{ true, true }`, `payInStore: true` y dos puntos nuevos (CO activo con ids DIVIPOLA; `US` inactivo con `cityName`) → 200 con
  los dos en ese orden, ids no vacíos, `departmentName`/`cityName` resueltos; el `GET` los relee igual; un `PUT` sin `pickupPoints`
  los conserva; un `PUT` con sólo el primero (su id) borra el segundo. Evidencia (el primer `PUT`):
  `store_settings_pickup_points_saved.json`.
- `StoreSettingsApiTests.BothDeliveryMethodsOffIs422DeliveryMethodRequired` (**CA-2**): `{ false, false }` → 422
  `store.settings.delivery_method_required`, `errors.deliveryMethods`. Evidencia: `store_settings_delivery_method_required.json`.
- `StoreSettingsApiTests.StorePickupWithoutPayInStoreNorTransferIs422PaymentMethodRequired` (**CA-2**): `{ false, true }`, un punto
  activo, `paymentMethods { true, false, false }` → 422 `store.settings.payment_method_required`, `errors.paymentMethods`.
  Evidencia: `store_settings_pickup_payment_method_required.json`.
- `StoreSettingsApiTests.AnInvalidPickupPointFieldIs422WithThatPointKey` (`[Theory]`): `name` vacío → `errors["pickupPoints[0].name"]`;
  CO con una ciudad de otro departamento → `errors["pickupPoints[0].cityId"]`; los dos con `validation.failed`. Evidencia (el de
  `name`): `store_settings_pickup_point_field_invalid.json`.
- `StoreTenantDataPurgerTests`: la purga de un tenant con puntos deja `store.store_pickup_points` sin sus filas (sumarlo al caso
  existente de la clase).

Cambio: `StoreDtos.cs`, `UpdateStoreSettingsValidator` (`MaxPickupPoints`), `UpdateStoreSettingsHandler` (`IStoreGeography`,
`ResolvePickupPointsAsync(OnlineStore store, IReadOnlyList<StorePickupPointRequest?> requested, CancellationToken
cancellationToken)`, `ValidateDeliveryMethods`, `PayInStore ?? lo guardado`, `StoreSettingsInput`, `Snapshot`),
`StoreSettingsComposer`, `StoreDbContext`, `OnlineStoreRepository`, `StoreTenantDataPurger` y la migración `AddStorePickupPoints`
(revisar que el `Up` sólo tenga los tres `AddColumn`, el `CreateTable` y su índice).

**Tarea 1.3: `GET` público.** Primero `PublicCatalogApiTests.ThePublicStoreListsOnlyActivePointsAndHidesTheOffMethods` (**CA-3**):
con los valores iniciales, `homeDelivery` no es `null` y `storePickup` es `null`; abierta con `deliveryMethods { false, true }`,
`paymentMethods { false, true, true }` (cuenta con banco y número) y dos puntos (A activo, B inactivo) → `homeDelivery == null`,
`storePickup.points` = sólo A con `id`, `name`, `address`, `cityName`, `schedule`, y `paymentMethods == ["Transfer", "PayInStore"]`.
Evidencia (el segundo `GET`): `public_store_pickup_points_active_only.json`. Cambio: `PublicStoreDto`, `PublicStorePickupDto`,
`PublicPickupPointDto` y `GetPublicStoreHandler`.

Al cerrar el bloque: clases completas `StoreSettingsApiTests`, `PublicCatalogApiTests`, `StoreTenantDataPurgerTests`, las unitarias de
Store y `ArchitectureTests`.

### Bloque 2: la copia del punto en Quotations (CA-4 y CA-6 del lado del pedido, CA-7)

**Tarea 2.1: el pedido guarda la copia.** Primero:

- `OrderStoreFactoryTests.CreateFromStoreForPickupKeepsThePointCopyWithoutShipping`: partes con `IsStorePickup: true` y
  `pickupPoint: new("Bodega Centro", "Calle 10 # 5-20", "Medellín", "Lunes a viernes 8:00 a 17:00")`, `paymentMode: Prepaid` →
  `IsStorePickup`, `PickupPoint` igual a la copia, `Shipping == null` (parte), `ShippingDetails == ShippingDetails.None`.
- `OrderStoreFactoryTests.APickupPointWithoutStorePickupIsRejected`: punto con `IsStorePickup: false` → `ArgumentException`.
- `OrderStoreFactoryTests.CreateFromStoreWithoutPickupHasNoPoint`: sin el argumento → `PickupPoint == null`.
- `OrderDeliveryTests.MovingAPickupOrderToDeliveryClearsThePickupPoint`: pedido de la tienda con copia, `SetDelivery(false, null,
  ...)` → `true`, `IsStorePickup == false`, `PickupPoint == null`.
- `OrderDeliveryTests.AnUnchangedPickupKeepsThePickupPoint`: `SetDelivery(true, null, ...)` sobre el mismo pedido → `false` y la
  copia sigue.
- `StoreOrderGatewayTests.CreateSavesAPickupOrderWithThePointCopy` (integración Quotations): borrador con `IsStorePickup = true`,
  `PickupPoint`, `Freight = null`, `PaymentMethod = "Pago en tienda"` → el pedido releído tiene `IsStorePickup`, la copia, sin parte de
  entrega, `FreightChargeMode` de `ShippingDetails.None`, `Prepaid` y `"Pago en tienda"`; `StoreOrderResult.PickupPoint` trae la
  copia, también por `FindExistingAsync`.

Cambio: `OrderPickupPoint`, `Order.PickupPoint`, `Order.CreateFromStore(..., ShippingDetails? shipping = null, OrderPickupPoint?
pickupPoint = null)`, `Order.SetDelivery`, `QuotationsDbContext`, migración `AddOrderPickupPoint` (revisar que el `Up` sólo tenga los
cuatro `AddColumn` nulos), `IStoreOrderGateway.cs` (`StoreOrderPickupPoint`, borrador, `IsStorePickup` en las partes, resultado).

**Tarea 2.2: la copia en los detalles.** Primero:

- `BuyerOrderGatewayTests.TheDetailCarriesThePickupPointCopy`: pedido de recogida con copia → `PickupPoint` con los cuatro campos;
  pedido con envío → `null`.
- `BuyerOrdersAdapterTests.TheDetailCopiesThePickupPoint`: el `BuyerOrderDetail` con copia llega a `BuyerOrderDetailDto.PickupPoint`.
- `OrderStoreFactoryTests` o la prueba de mapeo vecina de `OrderMapping` (la que ya cubra `OrderDto`, si existe; si no, en el
  integración de la tarea 3.3): `OrderDto.PickupPoint` y `OrderResponse.PickupPoint` con la copia.

Cambio: `OrderPickupPointDto`, `OrderDto.PickupPoint`, `OrderResponse.PickupPoint`, `OrderMapping.ToDto`, `OrderResponseComposer`,
`BuyerOrderPickupPoint` + `ToDetail`, `BuyerOrderPickupPointDto`, `BuyerOrdersAdapter.ToDetail`.

Al cerrar el bloque: clase completa `StoreOrderGatewayTests` (integración Quotations), las unitarias de Quotations, Buyers y
`Bootstrapper.UnitTests`, y `ArchitectureTests`.

### Bloque 3: `cart/quote`, checkout y detalles de punta a punta (CA-4, CA-5, CA-6)

**Tarea 3.1: `cart/quote` de recogida.** Primero:

- `PublicCartQuoteApiTests.AStorePickupQuoteHasNoShipping`: tienda con precio de envío COP 12000; un `CAM-001` con `deliveryMethod:
  "StorePickup"` → `shippingAmount == 0` y `total == 50000`; sin `deliveryMethod`, `shippingAmount == 12000`. Evidencia (el de
  recogida): `cart_quote_store_pickup_without_shipping.json`.
- `PublicCartQuoteApiTests.AnAbsentDeliveryMethodIsHomeDeliveryAndAnUnknownOneIs422`: el caso desconocido pasa de `"StorePickup"` a
  `"Teleport"` (sigue 422 `validation.failed` con `deliveryMethod`).

Cambio: `QuotePublicCartHandler` (flete `null` con `StorePickup`).

**Tarea 3.2: el checkout de recogida.** Primero:

- `StoreOrdersAdapterTests.CreateHandsThePickupToTheGatewayAndReturnsTheCopy`: borrador de Store con `IsStorePickup = true` y
  `PickupPoint` llega al gateway igual; el `PickupPoint` del resultado vuelve en `StoreOrderCreated`.
- `SubmitOrderRequestHandlerTests` (con `CheckoutRig`):
  - `AnUnknownOrDisabledDeliveryMethodIs422AndWritesNothing` (`[Theory]`: `"Teleport"`; `"StorePickup"` con la recogida apagada;
    `"HomeDelivery"` con el envío apagado) → `store.order.delivery_method_unavailable`, `FieldErrors` `{"deliveryMethod"}`, sin pedido.
  - `APaymentThatDoesNotFitTheDeliveryIs422PaymentMethodNotAllowed` (`[Theory]`: `CashOnDelivery` + `StorePickup`; `PayInStore` +
    `HomeDelivery`, con todo prendido) → `store.order.payment_method_not_allowed`, `FieldErrors` `{"paymentMethod"}`, sin pedido.
  - `AMissingUnknownOrInactivePickupPointIs422PickupPointUnavailable` (`[Theory]`: `null`, id ajeno, id de un punto inactivo) →
    `store.order.pickup_point_unavailable`, `FieldErrors` `{"pickupPointId"}`, sin pedido ni cliente creado.
  - `AStorePickupOrderGoesWithoutFreightWithTheCopyAndPagoEnTienda`: con precio de envío 12000 y la tasa del flete en `null` (la
    recogida no la necesita) → se crea; el borrador trae `IsStorePickup == true`, `Freight == null`, `PickupPoint` igual al punto
    activo, `CashOnDelivery == false`, `PaymentMethod == "Pago en tienda"`.
  - `APayInStoreReceiptHasNoTransferAndCarriesThePickupPoint`: recibo `paymentMethod == "PayInStore"`, `transfer == null`,
    `pickupPoint` = la copia del pedido.
  - `ARetryReturnsThePickupOrderEvenIfThePointWasDeactivated`: `FindExistingAsync` devuelve un pedido de recogida con su copia y el
    punto ya está inactivo → recibo con la copia del pedido, sin 422.
  - `AnAbsentDeliveryMethodIsHomeDelivery`: sin `deliveryMethod` el borrador trae `IsStorePickup == false` y el flete de la tienda.
- `PublicOrderRequestBodyValidatorTests` o el archivo de validador vecino (si no existe, en `SubmitOrderRequestHandlerTests`):
  `AStorePickupWithAShippingBlockIsAValidationError` → `validation.failed` con la clave `Shipping`; con `HomeDelivery` el mismo bloque
  pasa.
- `PublicOrderRequestApiTests` (integración; tienda con `deliveryMethods { true, true }`, `paymentMethods { true, true, true }` y un
  punto activo «Bodega Centro»):
  - `AStorePickupPayInStoreOrderIsPrepaidPagoEnTiendaWithoutFreightAndKeepsTheCopy` (**CA-4**): precio de envío 12000; cuerpo con
    `deliveryMethod: "StorePickup"`, `pickupPointId`, `paymentMethod: "PayInStore"`, `shipping: null` → 201; el pedido cargado
    (`LoadOrderAsync`) tiene `IsStorePickup`, `ShippingDetails.None` (flete 0), `PaymentMode.Prepaid`, `PaymentMethod == "Pago en
    tienda"` y la copia; recibo `total == 50000`, `paymentMethod == "PayInStore"`, `transfer == null`, `pickupPoint` = la copia.
    Después se renombra el punto y se desactiva (con otro activo) por `PUT /store/settings`, y el pedido releído conserva la copia
    original. Evidencia (el `POST`): `order_request_store_pickup_pay_in_store_receipt.json`.
  - `APaymentThatDoesNotFitTheDeliveryIs422AndWritesNothing` (**CA-5**): `CashOnDelivery` con recogida y `PayInStore` con envío → 422
    `store.order.payment_method_not_allowed`, `errors.paymentMethod`, `OrderRowsAsync` sin cambio. Evidencia (el de contra entrega):
    `order_request_payment_method_not_allowed.json`.
  - `AnInactivePickupPointIs422PickupPointUnavailableAndWritesNothing` (**CA-5**): punto inactivo → 422
    `store.order.pickup_point_unavailable`, `errors.pickupPointId`, sin filas de pedido ni de cliente nuevas. Evidencia:
    `order_request_pickup_point_unavailable.json`.
  - `ADisabledDeliveryMethodIs422DeliveryMethodUnavailable`: recogida apagada y `deliveryMethod: "StorePickup"` → 422
    `store.order.delivery_method_unavailable`, `errors.deliveryMethod`. Evidencia: `order_request_delivery_method_unavailable.json`.

Cambio: `PublicOrderRequestBody.DeliveryMethod` / `PickupPointId`, regla de `Shipping` en `PublicOrderRequestBodyValidator`,
`PublicReceiptPickupPointDto`, `PublicOrderRequestReceiptDto.PickupPoint`, `RequireDeliveryMethod(OnlineStore store, string?
deliveryMethod)`, `EnsurePaymentFitsDelivery(StoreDeliveryMethod delivery, StorePaymentMethod payment)`,
`RequirePickupPoint(OnlineStore store, Guid? pickupPointId)`, flete sólo con envío, borrador y `ReceiptAsync` con la copia,
`IStoreOrders.cs` (`StoreOrderPickupPoint`, borrador, `StoreOrderCreated.PickupPoint`) y `StoreOrdersAdapter`.

**Tarea 3.3: los detalles de punta a punta.** Primero:

- `StoreOrderDetailApiTests.TheStoreOrderDetailCarriesThePickupPointCopy`: un pedido de recogida creado por el checkout → el detalle
  de la consola (`GET /api/v1/tenants/{tenantId}/orders/{id}`) trae `order.isStorePickup == true` y `order.pickupPoint` con
  `name`, `address`, `cityName`, `schedule`; un pedido con envío trae `order.pickupPoint == null`. Evidencia (el de recogida):
  `store_order_detail_pickup_point.json`.
- `StoreOrderDetailApiTests.TurningAPickupStoreOrderToDeliveryClearsThePickupPoint` (**CA-6**): sobre ese pedido, `PUT
  /api/v1/tenants/{tenantId}/orders/{id}` con `If-Match` y `delivery { isStorePickup: false, shipping: null }` (como
  `OrderEditsApiTests`) → 200 con `order.isStorePickup == false` y `order.pickupPoint == null`, y el `GET` siguiente igual.
  Evidencia: `order_edit_to_delivery_clears_pickup_point.json`.
- `PublicBuyerOrdersApiTests.TheDetailCarriesThePickupPointCopy`: un pedido de recogida del comprador del rig → `pickupPoint` con la
  copia y `paymentMethodLabel == "Pago en tienda"`; uno con envío → `pickupPoint == null`. Evidencia (el de recogida):
  `buyer_order_detail_pickup_point.json`.

Cambio: ninguno nuevo si los bloques 2 y 3.2 están completos; lo que falle se corrige en la pieza que corresponda.

Al cerrar el bloque: clases completas `PublicCartQuoteApiTests`, `PublicOrderRequestApiTests`, `StoreOrderDetailApiTests`,
`PublicBuyerOrdersApiTests`, las unitarias de Store, Quotations, Buyers y `Bootstrapper.UnitTests` (incluida `BuyerParityTests`) y
`ArchitectureTests` (**CA-7**).

Cobertura: CA-1 → 1.1/1.2; CA-2 → 1.1/1.2; CA-3 → 1.3; CA-4 → 2.1/3.2/3.3; CA-5 → 1.1/3.2; CA-6 → 2.1/3.3; CA-7 → cierre de cada
bloque (`ArchitectureTests`; puntos en Store, copia en Quotations). Evidencia esperada (14):
`store_settings_pickup_point_required.json`, `store_settings_pickup_points_saved.json`,
`store_settings_delivery_method_required.json`, `store_settings_pickup_payment_method_required.json`,
`store_settings_pickup_point_field_invalid.json`, `public_store_pickup_points_active_only.json`,
`cart_quote_store_pickup_without_shipping.json`, `order_request_store_pickup_pay_in_store_receipt.json`,
`order_request_payment_method_not_allowed.json`, `order_request_pickup_point_unavailable.json`,
`order_request_delivery_method_unavailable.json`, `store_order_detail_pickup_point.json`,
`order_edit_to_delivery_clears_pickup_point.json`, `buyer_order_detail_pickup_point.json`.

## 7. Atajos prohibidos

- Leer el punto vigente de los ajustes para el recibo, el detalle de la consola o el del comprador, en vez de la copia del pedido.
- Guardar en el pedido sólo el id del punto, o leer `store.*` desde Quotations (SQL crudo o referencia de módulo).
- Validar la compatibilidad envío/pago en dos tablas distintas: sólo `StoreDeliveryPaymentRules.Allows`.
- Validar los métodos sólo en el handler o sólo en el validador de FluentValidation: la regla vive en
  `OnlineStore.ValidateDeliveryMethods` y `Configure` la repite.
- Dejar que `Order.Build` rechace contra entrega con recogida y traducir su código en `StoreOrdersAdapter`: Store lanza
  `payment_method_not_allowed` antes de crear.
- Armar un 422 con su campo a mano en el handler o en el endpoint, en vez de `StoreDomainException` con `fieldErrors`.
- Dejar salir `store.order_request.city_invalid` de `StorePlace` en los ajustes: el contrato pide `validation.failed` con
  `pickupPoints[i].cityId|cityName`.
- Escribir `"Pago en tienda"` suelto fuera de `StoreOrderPaymentTerms.PayInStoreOrderPaymentMethod`.
- Puntos como JSON en una columna, o mapear los puntos sin `position` (el orden guardado se perdería al releer).
- Mapear las columnas de default `true` sin `ValueGeneratedNever` (el `false` nuevo no se guardaría).
- Olvidar la tabla nueva en `StoreTenantDataPurger`.
- Pedir o adivinar un punto en «Editar pedido».
- Un `Up` con `UPDATE`, `DELETE` o `DROP`.
- Agregar la prueba de las columnas a `StorePersistenceTests` (ya falla en `develop` por otro motivo) en vez de la ida y vuelta por la
  API.
- Dobles de clases propias en las pruebas de integración (sólo el captcha y lo que ya simulan los fixtures).
- Evidencia tomada a mano.
- Datos reales en una captura o `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- El orden de los parámetros nuevos en los records posicionales, manteniendo valores por defecto donde un `new` existente dejaría
  de compilar, y el alias del `StoreOrderPickupPoint` de cada módulo en el adaptador.
- Los textos de los mensajes de los errores nuevos (en español, tuteando, sin el valor enviado).
- Si el orden de posición de monedas y puntos se restituye con un helper genérico en el repositorio o con dos métodos.
- Cómo arma cada prueba de integración el `HttpRequestMessage` para `ApiEvidence` y de dónde lee los ids DIVIPOLA del seed.
- El generador del id de un punto nuevo (`Guid.NewGuid()` o el que use el módulo).
- Dónde va la prueba de mapeo de `OrderDto.PickupPoint` si no hay una prueba de `OrderMapping` vecina (puede quedar cubierta por la
  integración de la tarea 3.3).
- **Decisiones abiertas del owner** (el contrato no las fija; se implementan como se proponen aquí y se nombran en el comentario de
  cierre, sin bloquear): (1) claves de `validation.failed` fuera de la lista del contrato: `pickupPoints[i].country` (país ausente,
  sin forma o desconocido), `pickupPoints[i].isActive` (ausente), `pickupPoints[i].id` (repetido o que no es de la tienda) y
  `pickupPoints` (lista sobre el tope); (2) el tope `MaxPickupPoints = 50` (mismo valor que `MaxSalesCountries`); (3) un id que no es
  de la tienda se rechaza en vez de tratarse como punto nuevo; (4) `pickupPoint` del detalle de la consola viaja dentro de `order`
  (`OrderResponse`, como `paymentMode`), no en la raíz de `OrderDetailResponse`.
- Notas para el cierre (se registran en el comentario de cierre y en el handoff, no son desviaciones): `payInStore` ausente conserva
  lo guardado (BFF, por el backoffice de la rebanada 1); un `deliveryMethod` desconocido en `order-requests` responde
  `delivery_method_unavailable`, y un `pickupPointId` ausente con recogida, `pickup_point_unavailable`; `cart/quote` no rechaza un
  método apagado (sólo precia); con recogida, un `shipping` no nulo es `validation.failed` con la clave `Shipping` (el contrato no le
  da código); un storefront viejo sigue creando pedidos de envío mientras el envío esté prendido. Los términos nuevos van a
  `docs/glosario.md` en el commit `docs:` del cierre en `develop`.
