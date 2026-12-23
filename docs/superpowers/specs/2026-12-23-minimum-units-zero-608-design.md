# Unidades mínimas en 0: apagar el criterio por unidades (608)

Tarjeta 608 (Trello, `[backend]`), rebanada 3 de 3 de <https://trello.com/c/0hGXUt9w>. Va en la rama de la 606. Habilita <https://trello.com/c/yQGliGwZ>.

Risk: bajo. Lo que puede salir mal es que 0 prenda siempre el descuento (`units >= 0`) en vez de apagarlo.

## Pedido literal

> Permitir guardar 0 en las unidades mínimas de la compra mínima, para dejar apagado el criterio por unidades del descuento por volumen. Hoy el
> mínimo es 1.
>
> Regla: 0 apaga solo el criterio por unidades. Si hay montos mínimos (`minimumTotals`), el descuento por escala se habilita al alcanzar el monto de
> la moneda. Con 0 unidades y sin montos, el descuento por escala queda totalmente apagado. Con 1 o más, igual que hoy. Un tenant nuevo nace con 1
> unidad. Sin campos nuevos ni errores nuevos. No cambia: la lectura de la configuración, los montos por moneda y las cotizaciones ya guardadas.

Criterios: **CA-1** guardar 0 responde 200 y se lee 0. **CA-2** con 0 y sin montos, muchas unidades no dan descuento. **CA-3** con 0 y un monto
mínimo, el descuento se habilita al alcanzar el monto de la moneda. **CA-4** con 1 o más, como hoy. **CA-5** un negativo sigue en 422
`validation.failed` con el mapa `errors` (`minimumUnits`).

## Diseño

- `UpdateQuotationSettingsValidator`: `GreaterThanOrEqualTo(0)`. `QuotationSettings.Create`: rechaza `< 0`, con el mismo código
  `quotations.settings.minimum_units.invalid`.
- `QuotationMinimumPurchase.IsMet`: la rama de unidades exige `MinimumUnits > 0`. La usan la cotización y el pedido (`OrderPricingRecalculation`), así
  que la regla queda en un solo lugar.
- `DescribeFor`: con `MinimumUnits` en 0 y sin cumplir, `MissingUnits` es 0 y no `0 - units`, que saldría negativo. `minimumUnits: 0` le dice a la
  pantalla que ese criterio está apagado; se documenta en `QuotationMinimumPurchaseDto`.
- **La tarjeta no lo nombra: la base tiene `CK_tenant_quotation_settings_minimum_units`, que exige `>= 1`.** Sin cambiarlo, guardar 0 sale como 500.
  Migración `AllowZeroMinimumUnits`: quita ese CHECK y lo vuelve a crear con `>= 0`. No toca filas ni columnas; relajar el CHECK no invalida ningún
  dato. El `Down` vuelve a `>= 1`: si ya hay ceros, los sube a 1 antes, para que el rollback no falle.
- Convivencia de versiones: un pod viejo que lea un 0 calcula `units >= 0` y da el descuento. Dura lo que dure el despliegue, y nadie guarda 0
  antes de que salga la pantalla. Se registra en el cierre.

## Pasos (un commit)

1. RED unitario en `QuotationMinimumPurchaseTests`: 0 sin montos no cumple con 1.000 unidades y `MissingUnits` es 0; 0 con monto cumple justo en el
   monto y no un peso antes; 1 unidad, como hoy. Y una prueba de pedido que muestre que 0 también apaga el descuento allí.
2. RED de API en `QuotationSettingsApiTests`: 0 responde 200 y se lee 0; el caso `InlineData(0, …)` que hoy espera 422 pasa a `-1`. Una prueba de
   migración: con el esquema anterior y una fila sembrada, el `Up` deja la fila idéntica y acepta 0.
3. GREEN, `has-pending-model-changes` limpio, README y `docs/integracion-cotizaciones-y-pedidos.md` si dicen «mínimo 1».

## Atajos prohibidos

Guardar 0 como 1 o `null`; un campo `enabled` nuevo; duplicar la regla en el pedido; atrapar la violación del CHECK en vez de cambiarlo.
