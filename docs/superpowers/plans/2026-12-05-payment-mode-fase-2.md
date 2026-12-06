# Plan: quitar `shipping.cashOnDelivery` del contrato (fase 2)

Spec: `docs/superpowers/specs/2026-12-05-payment-mode-fase-2.md`. Tarjeta: <https://trello.com/c/WgV0XqIX>.
Rama `feature/payment-mode-fase-2`. Dos bloques, un implementador, un commit por tarea.

## Bloque 1 — contrato y Application

1. **RED** — `PaymentModeChoiceTests` con la firma nueva `Resolve(paymentMode, current, isStorePickup)` y
   `ErrorFieldKey == "PaymentMode"` siempre que no sea `Keep`; `ShippingResolverTests` con el error de transportadora sin
   recaudo y medio conservado, que lleva `errors.PaymentMode`; `PaymentModeApiTests`: `shipping.cashOnDelivery` ignorado
   (crear ⇒ `Prepaid`, editar ⇒ conserva), y `shipping` del detalle, la fila y la vista previa sin `cashOnDelivery`.
   Evidencia: el build de las pruebas falla (firma) y, en integración filtrada, las nuevas fallan.
2. **GREEN** — quitar `CashOnDelivery` de `ShippingRequest`, `ShippingDto`, `ShippingResponse` y
   `OrderShippingResponse`; simplificar `PaymentModeChoice`; ajustar `OrderMapping`, `QuotationMapping`,
   `QuotationPdfDocumentMapper` (lee el medio del documento) y `CopilotDocumentTools` (`paymentMode` a nivel del
   documento). Corregir los comentarios «mientras dure la fase 1». Commit `feat(quotations): …`.

## Bloque 2 — pruebas de otros módulos y documentación

3. Pasar a `paymentMode` toda prueba que fabrica una contraentrega con `shipping.cashOnDelivery` o con el cuarto argumento
   de `ShippingRequest` (Siigo, Reporting, Coordinadora, Shopify, proyectos, Bootstrapper). Cada una sigue probando lo
   que probaba. Commit `test: …`.
4. `README.md` y `docs/integracion-cotizaciones-y-pedidos.md` sin `shipping.cashOnDelivery`. Commit `docs: …`.

## Verificación del implementador

Build de la solución; unitarias de Quotations, Bootstrapper, Shopify y Coordinadora; integración filtrada
(`PaymentMode`, `OrderShipping`, `QuotationShipping`, `OrderList`, y las de Siigo/Reporting tocadas). El gate lo corre la
sesión.
