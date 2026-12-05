# Contraentrega como medio de pago: quitar `shipping.cashOnDelivery` del contrato (fase 2)

Tarjeta: <https://trello.com/c/WgV0XqIX>. Serie: fase 1 <https://trello.com/c/J9aRScRK> (merge `a56fbf163`) →
`[frontend]` <https://trello.com/c/LQVSACtj> → esta.

## Pedido literal

> Cierre de la deuda: con la fase 1 el contrato ya trae `paymentMode` a nivel del documento […]. Esta tarjeta lo quita
> del contrato para que la contraentrega viva en un solo lugar (owner, 2026-12-05: «no quiero dejar esta deuda para
> después»).

Decisiones del owner que aplican: D-1 a D-4 de la fase 1 (`APROBADO`, 2026-12-05). D-1 es justo esta serie de tres pasos,
así que el contrato de esta tarjeta ya está aprobado y este spec lo sigue sin desviarse.

Respuesta del owner por chat (2026-12-05), copiada a la tarjeta: «Sí, trabájala», aunque la tarjeta `[frontend]` siga en
«Por hacer». **Consecuencia aceptada:** un `develop` con esta fase no se despliega antes que el frontend de LQVSACtj. Con el
frontend de hoy, que todavía manda `shipping.cashOnDelivery`, un pedido nuevo nacería `Prepaid` y una edición conservaría
el medio guardado.

## Estado verificado en el código (`develop` `d4d710cd9`)

- `ShippingRequest(Guid? CarrierId, string? FreightChargeMode, decimal FreightAmount, bool CashOnDelivery)`
  (`QuotationsDtos.cs:541`).
- `ShippingDto` (`QuotationsDtos.cs:560`), `ShippingResponse` (`:576`) y `OrderShippingResponse` (`OrdersDtos.cs:439`)
  traen `CashOnDelivery`. La fila de la lista usa `OrderShippingResponse`.
- `PaymentModeChoice.Resolve(paymentMode, shipping, current, isStorePickup)` lee `shipping.CashOnDelivery` cuando no
  llega `paymentMode`, y `FromPaymentMode` decide si los errores llevan `errors.PaymentMode`.
- Leen `ShippingDto.CashOnDelivery`: `QuotationPdfDocumentMapper.cs:73,138` y `CopilotDocumentTools.cs:51`. Lo escriben
  `OrderMapping.cs:117` y `QuotationMapping.cs:125`.
- ASP.NET Core no tiene `UnmappedMemberHandling.Disallow` en los requests (sólo lo usa el catálogo de plantillas de IA):
  una propiedad desconocida en el JSON se ignora sin error.

## Contrato (fase 2)

### Requests

- `ShippingRequest` pierde `CashOnDelivery`: `{ carrierId, freightChargeMode, freightAmount }`.
- Un `shipping.cashOnDelivery` que llegue **se ignora** (no 400, no 422): no castiga a una pestaña vieja.
- El medio de pago llega sólo por `paymentMode`:

| `paymentMode` | Resultado |
|---|---|
| presente | manda |
| ausente, al crear | `Prepaid` (D-4) |
| ausente, al editar | se conserva el guardado, venga o no `shipping` |
| cualquiera, con recogida | `Prepaid` |

Los documentos de proyecto siguen ignorando el medio (`PaymentModeChoice.Keep`), y un valor inválido sigue dando
`422 validation.failed` con `errors.PaymentMode`.

### Respuestas

`ShippingResponse` (`shipping` del detalle de cotización y de las vistas previas) y `OrderShippingResponse` (`shipping` del
detalle de pedido, de la fila de la lista y de las vistas previas) pierden `cashOnDelivery`. `paymentMode` a nivel del
documento no cambia.

### Errores

Los códigos no cambian. `{prefix}.cash_on_delivery_not_supported` y `order.order.cash_on_delivery_pending_only` llevan
**siempre** `errors.PaymentMode`, también cuando el error sale de elegir una transportadora que no recauda con la
contraentrega ya guardada: el único control de la pantalla que la deshace es el selector «Cobro».

### Lo que no cambia

Reglas de negocio, `Carrier.SupportsCashOnDelivery`, rutas, permisos, eventos, la columna `cash_on_delivery` y el
`Order.CashOnDelivery` / `Quotation.CashOnDelivery` del dominio, y los puertos internos (Coordinadora, Siigo, Shopify,
`IExternalOrderInvoicing`, `IExternalOrderShipping`, el Excel de pedidos), que leen el agregado. Sin migración.

## Application

- `PaymentModeChoice.Resolve(string? paymentMode, PaymentMode? current, bool isStorePickup)`: sin el parámetro de envío.
  `FromPaymentMode` desaparece y `ErrorFieldKey` vale siempre `PaymentMode` salvo en `Keep` (proyectos), que nunca
  dispara errores de contraentrega.
- `ShippingDto` pierde `CashOnDelivery`. El PDF de la cotización y del pedido leen el medio del documento
  (`QuotationDto.PaymentMode`, el del pedido), con la misma salida que hoy.
- El copiloto (`CopilotDocumentTools.Shipping`) deja de proyectar `cashOnDelivery` dentro del envío; `get_order` y
  `get_quotation` proyectan `paymentMode` a nivel del documento.
- Los motivos BFF de los DTO que dicen «mientras dure la fase 1» se corrigen.

## Pruebas (TDD)

- Unitarias de `PaymentModeChoice`: la tabla de arriba, con recogida, `Keep` y el valor inválido.
- Unitarias de `ShippingResolver`: el error de transportadora sin recaudo lleva `errors.PaymentMode` también con el medio
  conservado.
- Integración (`PaymentModeApiTests` y las de envío), con pedido y cotización:
  - `shipping.cashOnDelivery: true` sin `paymentMode` se ignora: al crear queda `Prepaid`; al editar, el medio guardado;
  - el JSON de `shipping` del detalle, de la fila y de la vista previa no trae `cashOnDelivery`;
  - `cash_on_delivery_*` lleva `errors.PaymentMode`.
- Las pruebas de otros módulos que hoy fabrican un pedido contraentrega con `shipping.cashOnDelivery` (Siigo, Reporting,
  Coordinadora, Shopify, proyectos) pasan a mandar `paymentMode`, o dejarían de probar la contraentrega en silencio.

## Documentación

`README.md` y `docs/integracion-cotizaciones-y-pedidos.md` dejan de nombrar `shipping.cashOnDelivery`. Los specs y planes
viejos no se tocan: son historia.

## Fuera de alcance

Quitar la columna o renombrar `Order.CashOnDelivery`; los puertos internos y el Excel de pedidos.
