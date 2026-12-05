# Plan: `paymentMode` fase 1

Spec: [`2026-12-05-payment-mode-fase-1.md`](../specs/2026-12-05-payment-mode-fase-1.md). Tarjeta <https://trello.com/c/J9aRScRK>.
Se ejecuta en dos bloques encadenados sobre los mismos archivos, con un solo implementador. Cada bloque cierra con un
commit.

## Bloque 1: dominio y Application, sin tocar el contrato HTTP

1. Crea `PaymentMode` en el dominio. Agrega `Order.PaymentMode` y `Quotation.PaymentMode`, calculados sobre
   `CashOnDelivery` (RED: pruebas del dominio que no compilan).
2. Saca `CashOnDelivery` de `ShippingDetails`. Las fábricas de `Order` y `Quotation` reciben `PaymentMode`, y se agrega
   `SetPaymentMode(PaymentMode, string? fieldKey, …)` con las reglas de pendiente y recogida que hoy están en
   `SetShipping` y en `Order.cs:2392`.
3. Crea `PaymentModeChoice` en Application. `ShippingResolver` deja de leer `CashOnDelivery`, y el chequeo de recaudo
   usa el medio efectivo.
4. Ajusta los llamadores: handlers de crear, guardar, previsualizar y convertir; `ShopifyOrderWriter` e
   `IExternalOrderWriter`; la tienda; `QuotationChangeSummary`; el PDF; el copiloto. En este bloque todos siguen leyendo
   `shipping.cashOnDelivery` del request, así que el contrato no cambia.
5. Ajusta las pruebas que construyen `ShippingDetails`, sin perder casos. Verde: `dotnet build src/Api/Api.csproj`,
   las unitarias de Quotations y Shopify, y las de arquitectura.

## Bloque 2: contrato HTTP

1. RED: pruebas de integración de pedido y cotización con los casos de la sección «Pruebas» del spec.
2. Agrega `PaymentMode` a los requests y a sus interfaces (`CreateOrder.cs:42`, `OrderEdits.cs:51`,
   `QuotationEdits.cs:64`) y a los validadores. La conversión no lo recibe: su request no lleva `shipping` (ver el spec).
3. Agrega `PaymentMode` a `QuotationDto`, `OrderDto`, `OrderListItemDto` y sus `*Response`, con el motivo BFF escrito
   en el DTO.
4. Pon `errors.PaymentMode` en los errores `cash_on_delivery_*` que llegan por `paymentMode`.
5. Verde: integración filtrada por el nombre de las pruebas nuevas, más las de envío ya existentes
   (`OrderShippingApiTests` y su equivalente de cotización).
