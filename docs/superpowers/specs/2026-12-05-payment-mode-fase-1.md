# Contraentrega como medio de pago: `paymentMode` en cotización y pedido (fase 1, aditiva)

Tarjeta: <https://trello.com/c/J9aRScRK>. Viene de <https://trello.com/c/P1y9FUqO>. Serie: esta → `[frontend]`
<https://trello.com/c/LQVSACtj> → `[backend]` fase 2 <https://trello.com/c/WgV0XqIX>.

## Pedido literal

> La contraentrega (COD) es un **medio de pago**, no un dato del envío (owner, 2026-12-05). […] El owner pidió sacarla de
> ahí sin dejar deuda. […] «crea las tarjetas, no quiero dejar esta deuda para después».

Decisiones del owner (2026-12-05, `APROBADO` en la tarjeta y por chat), con la recomendación de cada una:

- **D-1.** Despliegue en tres pasos: esta fase (aditiva), después el frontend, al final la fase 2 quita el campo viejo.
- **D-2.** Cotizaciones también, no sólo pedidos.
- **D-3.** Se conserva la columna booleana `cash_on_delivery` y se mapea a `paymentMode`. Sin migración de datos.
- **D-4.** Un request sin `paymentMode` ni `shipping.cashOnDelivery` se lee como `Prepaid`.

## Estado verificado en el código (`develop` `5f141c5dd`)

- `ShippingRequest(Guid? CarrierId, string? FreightChargeMode, decimal FreightAmount, bool CashOnDelivery)`
  (`QuotationsDtos.cs:526`) entra por crear, guardar y previsualizar cotización y pedido, y por la conversión. Las
  interfaces que lo comparten son `CreateOrder.cs:42`, `OrderEdits.cs:51` y `QuotationEdits.cs:64`.
- Las respuestas `ShippingResponse` (`QuotationsDtos.cs:561`) y `OrderShippingResponse` (`OrdersDtos.cs:402`) traen
  `cashOnDelivery`. La fila de la lista (`OrderListItemResponse`) usa `ShippingResponse`.
- Dominio: `ShippingDetails(…, bool CashOnDelivery)` (`ShippingDetails.cs:12`). `Order.CashOnDelivery` (`Order.cs:360`) y
  `Quotation.CashOnDelivery` (`Quotation.cs:243`) se asignan desde `ShippingDetails` en `AssignShipping`.
- **El merge `02a6e3197` (fila de pedidos, tarjeta `2rzvUhDq`) sí existía, en el `develop` del Mac**, no en el de este PC.
  Ya agregaba `paymentMode` a la fila y al detalle, derivado del bool, y este spec se escribió sin verlo. Al juntar los dos
  `develop` (merge `da0e9cb98`) quedó una sola propiedad por record, leída de `Order.PaymentMode`. El frontend
  (`order-table.tsx:88-93`) ya lee `paymentMode` de la fila y, si no viene, cae a `shipping.cashOnDelivery`.
- Los errores de dominio llevan el mapa `errors` sólo si traen `FieldErrors` (`ApiExceptionHandler.cs:78`). Las claves
  van en PascalCase, con ruta (`Shipping.FreightAmount`, `{prefix}.PostalCode`). Hay precedente de que el dominio reciba
  la clave del campo: `QuotationPartyDetails.cs:116-119`.

## Contrato (fase 1)

### Requests

Todo request de cotización y pedido que hoy lleva `shipping` acepta además `paymentMode`, **a nivel del documento** (al
lado de `shipping`, no adentro):

- Crear y previsualizar una cotización nueva.
- Guardar y previsualizar las ediciones de una cotización.
- Crear y previsualizar un pedido nuevo.
- Guardar y previsualizar las ediciones de un pedido.

`paymentMode: "Prepaid" | "CashOnDelivery" | null`. Si llega otro valor, responde `422 validation.failed` con
`errors.PaymentMode`.

Cómo se elige el medio de pago efectivo:

| `paymentMode` | `shipping` | Resultado |
|---|---|---|
| presente | cualquiera | manda `paymentMode`; `shipping.cashOnDelivery` se ignora |
| ausente | presente | `shipping.cashOnDelivery`, como hoy |
| ausente | ausente | al crear: `Prepaid` (D-4). Al editar: se conserva el que tenía el documento, como hoy pasa con el envío |

**La conversión no está en la lista** (corregido el 2026-12-05, al revisar la rama). La tarjeta la nombraba, pero
`ConvertQuotationToOrderRequest(Notes, PaymentProofs)` no lleva `shipping`, así que la regla del contrato aprobado no la
alcanza: el pedido copia el medio de la cotización (`Order.FromQuotation`), como hoy copia la contraentrega.

**Documentos de proyecto:** ignoran `paymentMode` y conservan su medio, igual que ignoran `shipping`
(`ProjectIgnoredShipping`). Lo que no hacen es aceptar un valor inválido: ese sí responde `422` con `errors.PaymentMode`.

Con recogida en tienda el medio queda en `Prepaid`, venga lo que venga en el cuerpo. Es lo que hace hoy
`ShippingResolver` (paso 1), que con recogida devuelve `ShippingDetails.None` sin mirar el cuerpo.

### Respuestas

El detalle de cotización (`QuotationResponse`), el detalle de pedido (`OrderResponse`) y la fila de la lista
(`OrderListItemResponse`) agregan `paymentMode: "Prepaid" | "CashOnDelivery"`, **nunca null**, a nivel del documento. Las
vistas previas devuelven la misma forma. `shipping.cashOnDelivery` se sigue mandando igual hasta la fase 2.

Motivo BFF, que va en el DTO: el enum viaja con su nombre y el diccionario lo tiene el frontend. Nunca es null para que
la pantalla no tenga que deducir el valor por defecto.

### Errores

Los códigos no cambian: `{prefix}.cash_on_delivery_not_supported`, `{prefix}.cash_on_delivery_pending_only` (sólo en el
pedido), `{prefix}.carrier_not_available` y `{prefix}.shipping_not_allowed_on_pickup`, con `{prefix}` igual a
`quotation.quotation` u `order.order`. **Cuando la contraentrega llegó por `paymentMode`**, los dos `cash_on_delivery_*`
llevan además `errors.PaymentMode`. Cuando llegó por `shipping.cashOnDelivery`, la respuesta es la de hoy, sin `errors`.

La clave va en PascalCase (`PaymentMode`), como todas las del repo (`Shipping.FreightAmount`) y como la que produce
FluentValidation. La tarjeta escribe `paymentMode` para nombrar el campo: es la misma clave, con la convención del repo.

### Lo que no cambia

- Reglas de negocio: la transportadora tiene que recaudar, el pedido contraentrega queda pendiente y sin comprobantes,
  la recogida limpia el envío y la contraentrega, y `SetDelivery` sigue igual.
- `Carrier.SupportsCashOnDelivery`, rutas, permisos y eventos.
- Los puertos internos que hoy reciben `bool CashOnDelivery` (Coordinadora, Siigo, `IExternalOrderInvoicing`,
  `IExternalOrderShipping`, el Excel de pedidos). Siguen leyendo el dato del agregado.

## Dominio

- `enum PaymentMode { Prepaid, CashOnDelivery }` en `Modules.Quotations.Domain`. La columna guarda el booleano (D-3),
  así que el orden del enum no se persiste.
- `ShippingDetails` pierde `CashOnDelivery`. `ShippingDetails.None` y `Validated` dejan de mencionarla.
- `Order` y `Quotation` conservan `bool CashOnDelivery` mapeado a `cash_on_delivery`, sin cambios en EF ni migración.
  Exponen `PaymentMode PaymentMode` calculado (EF no lo mapea: sin setter, o con `Ignore` explícito).
- La contraentrega entra al agregado por su propio camino, no dentro de `ShippingDetails`:
  - **Al crear**, `Order.Build`, `Order.CreateManual`, `Order.CreateExternal`, `Order.Preview` y los equivalentes de
    `Quotation` reciben `PaymentMode`.
  - **Al editar**, un `SetPaymentMode(PaymentMode, string? fieldKey, MemberId, DateTimeOffset)` mantiene las reglas
    que hoy viven en `SetShipping` y en `Order.cs:2392`:
    - Prender la contraentrega en un pedido con comprobantes o con un estado distinto de `PaymentPending` lanza
      `cash_on_delivery_pending_only`.
    - Prenderla con recogida lanza `shipping_not_allowed_on_pickup`, como defensa: Application ya lo resuelve antes.
    - Con `fieldKey` distinto de null, la excepción lleva `FieldErrors { [fieldKey] = [mensaje] }`, igual que en
      `QuotationPartyDetails`.
- La conversión copia la contraentrega de la cotización al pedido, como hoy.

## Application

- Un solo lugar decide el medio efectivo según la tabla del contrato, por ejemplo
  `PaymentModeChoice.Resolve(paymentMode, shipping, current, isStorePickup)`. Devuelve el medio, o null para conservarlo,
  y si llegó por `paymentMode`. Lo usan los mismos handlers que hoy llaman a `ShippingResolver`.
- `ShippingResolver.ResolveAsync` deja de leer `request.CashOnDelivery`. El chequeo «la transportadora recauda» (paso 4)
  recibe el medio efectivo y el anterior, y se hace en el mismo momento que hoy: al elegir la transportadora o al prender
  la contraentrega. Si llegó por `paymentMode`, el error lleva `errors.PaymentMode`.
- Los validadores de los requests validan `PaymentMode` contra `Enum.GetNames<PaymentMode>()`.
- Los DTO (`QuotationDto`, `OrderDto`, `OrderListItemDto`) y sus `*Response` agregan `PaymentMode`.
- Los demás lectores leen el agregado o `PaymentMode`, y su salida no cambia:
  - `QuotationChangeSummary`, que conserva el texto «contraentrega» / «quitó la contraentrega».
  - El PDF de la cotización.
  - `CopilotDocumentTools`, que al escribir manda `paymentMode`.
  - `ShopifyOrderWriter` y `IExternalOrderWriter`, que pasan `PaymentMode` aparte del envío.
  - La tienda o comprador, que pasa `Prepaid` donde hoy pasa `false`.

## Pruebas (TDD)

- Unitarias del dominio: `SetPaymentMode` con las reglas de pendiente, recogida y `fieldKey`, y crear con
  `PaymentMode`. Las pruebas de envío que hoy prueban la contraentrega pasan a probarla por el camino nuevo, sin perder
  ningún caso.
- Unitarias de `PaymentModeChoice`: las cuatro filas de la tabla, más la recogida.
- Integración, con pedido y cotización:
  - sólo `paymentMode`;
  - sólo `shipping.cashOnDelivery`;
  - los dos con valores distintos, donde gana `paymentMode`;
  - ninguno, que crea `Prepaid` y en la edición conserva el medio;
  - `paymentMode` inválido, que da `422` con `errors.PaymentMode`;
  - `cash_on_delivery_not_supported` y `pending_only` llegados por `paymentMode`, con `errors.PaymentMode`, y llegados
    por `shipping`, sin `errors`;
  - el detalle, la fila de la lista y la vista previa traen `paymentMode`.
- La conversión de cotización a pedido copia el medio.

## Fuera de alcance

- Quitar `shipping.cashOnDelivery` de requests y respuestas: es la fase 2.
- Cambiar la columna, los puertos de otros módulos o el Excel de pedidos.
