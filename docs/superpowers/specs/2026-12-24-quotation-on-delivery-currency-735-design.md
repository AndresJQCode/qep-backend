# Cotización: conservar «Lo paga al recibir» al cambiar de moneda (735)

Tarjeta: https://trello.com/c/ioI4Jwao. Modifica D-F15 y R15 de `2026-10-17-flete-design.md`.

## 1. Qué y por qué

Pedido del owner (2026-12-24, por chat, en https://trello.com/c/NOBkBfRK): «dejalo paga al recibir»; precisó «Sólo si ya
estaba elegida». Quién paga al recibir no depende de la moneda; el valor sí.

Criterios de aceptación:

- CA-1. COP → USD con `OnDelivery` y valor 15000 en el cuerpo queda en `OnDelivery` y 0, en el guardado y en la vista previa.
- CA-2. Con `Charged` o `Free` queda en `null` y 0, como hoy.
- CA-3. Sin `shipping` en el cuerpo y con `OnDelivery` guardado, se conserva `OnDelivery` y el valor queda en 0.
- CA-4. Un `OnDelivery` ya guardado que el tenant apagó después no responde `freight_charge_mode_disabled`; uno elegido en
  ese mismo guardado sí.
- CA-5. La transportadora y la contraentrega se conservan, como hoy.

Necesidad: ninguna. Prototipo: no aplica, sin pantalla. Evidencia: ninguna.

## 2. Diseño

- **Domain** (`Quotation.ApplyBillingAccount`): en la rama que cambia la moneda, el modo se limpia sólo si no es
  `OnDelivery`. El valor y la tasa quedan siempre en 0. Con eso `ShippingResolver` compara contra el modo guardado y CA-3 y
  CA-4 salen sin tocarlo.
- **Application** (`QuotationEditsApplication.ApplyAsync`): con cambio de moneda, del `shipping` del cuerpo se conserva el
  modo sólo si es `OnDelivery`; el valor va siempre en 0.
- Contrato: mismas rutas, campos, permisos y códigos. Cambia el resultado de `PUT` y `preview` de una edición. Sin migración.
- Un cuerpo con `freightChargeMode: null` sobre un `OnDelivery` guardado lo quita: es lo que mandó la persona, y también lo
  que hace el frontend de hoy hasta la 736.

Descartado: resolver el modo sólo en Application, porque sin `shipping` en el cuerpo el dominio ya lo habría borrado (CA-3)
y un modo apagado parecería recién elegido (CA-4). Descartado: cambiar `ShippingResolver`, que comparten los pedidos.

Decisión tomada: sin `shipping` en el cuerpo se conserva `OnDelivery`; alternativa: limpiarlo; se deshace con: un commit.

Términos: ninguno nuevo.

## 3. Código a imitar

No hay piezas nuevas. Pruebas: `ChangingCurrencyClearsTheFreightAmountAndMode` (`QuotationShippingTests.cs`) y
`ChangingCurrencyClearsTheFreightEvenIfTheBodyResendsIt` y `PreviewComputesTheFreight` (`QuotationShippingApiTests.cs`).

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con RED y GREEN literales, `.cs` sólo con la herramienta de edición, commits con `Session:`.
- `.claude/rules/quotations-pos-catalog.md`: el envío se resuelve después del encabezado.
- `docs/estado.md` y el registro no se tocan en la rama.

## 5. Archivos

- `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs`: conservar `OnDelivery` al cambiar de moneda.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationEditsApplication.cs`: conservar `OnDelivery` del cuerpo.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationShippingTests.cs`: pruebas del dominio.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationShippingApiTests.cs`: guardado y vista previa.
- `docs/superpowers/specs/2026-10-17-flete-design.md`: § «Cambio de moneda», fila D-F15 y nota de cambios (R15).
- `README.md`: la viñeta de `shipping` en un guardado dice qué pasa al cambiar de moneda.

## 6. Pasos

1. Unitaria `ChangingCurrencyKeepsOnDeliveryAndClearsItsAmount`: `OnDelivery`, 15.000, con transportadora y contraentrega;
   tras COP → USD queda `OnDelivery`, 0, tasa 0, y transportadora y contraentrega iguales. RED; cambio en `Quotation.cs`;
   GREEN (CA-3, CA-5). La prueba de `Charged` pasa a `[Theory]` con `Free` (valor 0) (CA-2).
2. Integración `ChangingCurrencyKeepsOnDeliveryWithoutItsAmount`: el cuerpo reenvía `OnDelivery` y 15000. La vista previa y
   el guardado responden `OnDelivery` y 0, y el `GET` posterior lo confirma. RED; cambio en `QuotationEditsApplication.cs`;
   GREEN (CA-1).
3. Integración `ChangingCurrencyWithoutShippingKeepsOnDelivery`: cuerpo sin `shipping` (CA-3).
4. Integración `ADisabledOnDeliveryIsKeptOnACurrencyChangeOnlyIfItWasStored`: guardado antes de apagarlo, 200 y
   `OnDelivery`; en una cotización con `Charged`, elegir `OnDelivery` apagado junto con el cambio de moneda responde 422
   `quotation.quotation.freight_charge_mode_disabled` (CA-4).
5. Integración de `Free` con cambio de moneda: `null` y 0 (CA-2).
6. Documentos de la sección 5.

## 7. Atajos prohibidos

- Copiar a la moneda nueva el valor del cuerpo o convertirlo.
- Capturar u omitir `freight_charge_mode_disabled` para que pase CA-4.
- Cambiar `ShippingResolver` o el camino de los pedidos.

## 8. Lo que queda al criterio del implementador

Los ayudantes privados de las pruebas y la redacción de los comentarios.
