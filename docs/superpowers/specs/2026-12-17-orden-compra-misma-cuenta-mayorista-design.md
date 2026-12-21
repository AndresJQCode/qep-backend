# La orden de compra del distribuidor calcula con la misma cuenta de impuestos que la orden del mayorista (2026-12-17)

## Pedido (literal del owner)

- «revisa por que la generación del pdf del pedido al mayorista no está haciendo bien los cálculos»
- «calculos mal realizados, pdf del distribuidores diferente calculo y total al del mayorista»
- «La orden de compra del distribuidor no da el mismo total que el del mayorista la del mayorista tiene bien los calculos, los de las ordens de compra no»

Decisión del owner: **la cuenta de la orden del mayorista es la correcta**; la orden de compra del
distribuidor debe alinearse a ella para que los totales cuadren.

## Problema

Los dos documentos calculan el impuesto con fórmulas distintas:

- **Orden del mayorista** (`Order` con `Source = Wholesale`, motor de Quotations — la fuente de verdad
  según el owner): precio unitario **con IVA** de la lista; total de línea = `Round(cantidad × precio
  con IVA)`; impuesto **extraído** = `Round(total × tasa / (100 + tasa))`; subtotal sin IVA = total −
  impuesto (`BuildingBlocks.Domain/Pricing/VatIncludedLine.cs`).
- **Orden de compra del distribuidor** (módulo Purchases): costo **sin IVA** =
  `NetOfVat(precio con IVA)` = `Round(bruto × 100 / (100 + tasa))`
  (`Modules.Purchases.Domain/PurchaseOrderTotals.cs:24`); subtotal = `Round(cantidad × costo)`;
  IVA = `Round(subtotal × tasa / 100)` (se **suma encima** del neto); total = Σ subtotal + Σ IVA.

Las dos cuentas difieren en centavos por línea (redondeos en orden distinto), y el owner decidió que
la diferencia no es aceptable para las órdenes vinculadas: los totales deben ser iguales.

Ejemplo (precio con IVA $10.000, tasa 19 %, cantidad 7):

| Documento | Total de línea | IVA | Subtotal sin IVA |
|---|---|---|---|
| Orden del mayorista (correcta) | 70.000,00 | 11.176,47 (extraído) | 58.823,53 |
| Orden de compra hoy | **69.999,99** ❌ | 11.176,47 | 58.823,52 |
| Orden de compra objetivo | 70.000,00 ✓ | 11.176,47 | 58.823,53 |

Hoy `.claude/rules/mayorista-compras.md` acepta que «pueden diferir en centavos»; esa cláusula queda
reemplazada para las órdenes vinculadas.

## Requisitos

- **R1. Misma cuenta en las líneas vinculadas.** Para una línea de una orden vinculada al mayorista,
  con `precioConIva` el precio unitario con IVA que corresponde a la línea y `tasa` su tasa:
  - `totalLinea = Round(cantidad × precioConIva)` (2 decimales, `AwayFromZero`, como hoy);
  - `iva = Round(totalLinea × tasa / (100 + tasa))`;
  - `subtotal = totalLinea − iva` (queda sin IVA, para la columna y el total de subtotal).
  El `precioConIva` es `ListUnitPrice` (lista con descuento, ya guardada en la línea) en el estado
  pedido, y el precio con IVA confirmado en el estado confirmado.
- **R2. Totales iguales.** `PurchaseOrder.Totals()` debe dar el mismo `Total` (y mismo `Tax` y
  `Subtotal`) que la orden del mayorista para los mismos precios, cantidades y tasa. Los totales de la
  orden son la suma de los totales de línea (ya redondeados), como hoy.
- **R3. Los tres puntos de entrada quedan alineados**, cada uno con su test:
  1. creación/edición de la línea (`PurchaseOrderLineBuilder.cs`, hoy `NetOfVat` en `:127`);
  2. envío al mayorista / intake (`Bootstrapper/PurchasesWholesaleOrderIntake.cs`, hoy copia el costo
     sin IVA en `:158`);
  3. aprobación del mayorista (`Modules.Purchases.Application/WholesaleOrderEventApplier.cs`, hoy
     `NetOfVat` en `:78`), incluidas las líneas agregadas por el mayorista (`PurchaseOrderLine.Added`).
  Verificar qué trae el evento de aprobación (¿precio con IVA?) y qué guarda la orden del mayorista;
  el distribuidor debe poder calcular el total de línea confirmado con la misma cuenta. Si para ello
  hace falta guardar el precio con IVA confirmado en la línea, se agrega la columna (migración aditiva;
  el `Up` no borra datos).
- **R4. El PDF y el detalle dejan de contradecirse.** En el PDF de la orden (`GET …/orders/{id}/pdf`)
  los números de una línea vinculada deben ser consistentes entre sí y con los totales, a la
  precisión impresa: el precio unitario mostrado × la cantidad debe dar el importe de línea
  mostrado, y `subtotal + IVA = total` en los totales. La presentación exacta (qué precio unitario se
  imprime en la columna «Costo» para líneas vinculadas) la decide quien implementa, alineándola a lo
  que imprime el pedido del mayorista; la decisión se registra en el comentario de cierre. El
  comportamiento externo de las órdenes **no** vinculadas (costo como lo pactó el proveedor) no cambia.
- **R5. TDD.** RED antes que GREEN con evidencia literal de ambos (build + pruebas filtradas por
  nombre). Los tests nuevos fijan los números del ejemplo de arriba (precio con IVA con y sin centavos,
  tasa 19 %, varias líneas para acumular redondeos) y comprueban que subtotal + IVA = total en los
  totales de la orden. Un test por punto de entrada de R3.
- **R6. Documentación al día.** `.claude/rules/mayorista-compras.md`: reemplazar la cláusula
  «pueden diferir en centavos» por la cuenta alineada (las órdenes vinculadas cuadran con la orden del
  mayorista). El README solo si describe la aritmética de compras (verificar; si no la describe, no se
  toca).
- **R7. No inventar paridad.** Si tras implementar queda alguna diferencia imposible de cerrar desde
  el lado del distribuidor (p. ej. la orden del mayorista redondea el total de línea con la regla de
  redondeo del tenant del mayorista y el distribuidor no la conoce), **no** se disfraza: se verifica
  contra el código (`OrderPricingRecalculation.cs`, `VatIncludedLine.cs`) y se reporta como decisión
  pendiente del owner con el ejemplo numérico.

## No objetivos

- No se toca el motor de precios del mayorista (`Modules.Quotations`, `OrderPricingRecalculation`,
  `VatIncludedLine`): es la fuente de verdad según el owner.
- No cambian las órdenes externas (directas, sin mayorista): su costo sigue siendo el pactado y el IVA
  se suma encima (D-19 de `PurchaseOrderMath`).
- No cambia el PDF de cotización/pedido de Quotations.
- La rama **no** toca `docs/estado.md` (se actualiza en `develop`, al mergear).

## Riesgo

`Risk: item 3` — cambia el significado de los importes que ya consumen el PDF, el DTO de detalle
(`PurchaseOrderDetailDto`) y posiblemente el frontend: los totales de las órdenes vinculadas pasan de
«neto + IVA encima» a «total sobre bruto con IVA extraído». Los datos guardados de órdenes existentes
no se migran ni se recalculan: la cuenta nueva aplica a lo que se calcule después de este cambio; si
una orden vieja debe recalcularse, es decisión del owner.

## Verificación

- Unitarias del módulo (`Modules.Purchases.UnitTests`): aritmética nueva (R1, R2), mapper del PDF
  (R4), los tres puntos de entrada (R3).
- Integración filtrada por nombre de prueba (`Modules.Purchases.IntegrationTests`:
  `PurchaseOrderPdfApiTests`, `Linked/LinkedPurchaseOrderApiTests`) para el flujo vinculado completo
  si hay cobertura de totales; nunca dos corridas de integración a la vez en la máquina.
- Gate de merge: `.\scripts\test-feature.ps1` en verde (lo corre la sesión que cierra la rama).
- Revisión final por subagente de solo lectura antes del merge (cambio de contrato de importes).

## Tareas

- **T1 (R1, R2, R5):** aritmética de líneas y totales en el dominio (nueva cuenta de línea vinculada;
  `PurchaseOrderMath`/`PurchaseOrderLine`/`PurchaseOrderTotals`), con tests RED→GREEN del ejemplo.
- **T2 (R3):** alineación de los tres puntos de entrada (builder, intake, aprobación/`Added`), con sus
  tests; migración aditiva si hace falta guardar el precio con IVA confirmado.
- **T3 (R4):** PDF y detalle consistentes para líneas vinculadas; tests del mapper con valores que
  tengan centavos y comprueban consistencia impresa.
- **T4 (R6, R7):** regla `mayorista-compras.md` actualizada; verificación de redondeo contra el motor
  del mayorista y reporte de cualquier diferencia residual.

## Decisiones de implementación (2026-12-17)

- **Una sola cuenta por línea:** `PurchaseOrderMath.Line(cantidad, costo, precioConIva?, tasa)`. Con precio con IVA usa
  `VatIncluded` (R1); sin él, `TaxOnTop` (orden externa, sin cambio). La usan la línea (`PurchaseOrderLine.Amounts` y
  `RequestedAmounts`) y la vista previa, así que el builder y el intake no cambian su forma de guardar: ya guardaban el precio
  con IVA en `ListUnitPrice`. `UnitCost` sin IVA se sigue guardando (estado `Changed`/`Unchanged` y costo del producto creado).
- **Precio con IVA confirmado (R3.3):** columna nueva `purchase_order_lines.confirmed_list_unit_price` (migración
  `AddConfirmedListUnitPrice`, `Up` sólo `AddColumn` nullable). La llena la aprobación (`WholesalerFinalLine.UnitPrice`, el
  `UnitPrice` con IVA del evento) en las líneas confirmadas y en las agregadas por el mayorista.
- **Filas confirmadas antes de este cambio** (sin `confirmed_list_unit_price`): si el costo confirmado es el pedido, se usa
  `list_unit_price`; si cambió, queda la cuenta del neto. Los datos no se migran (ver Riesgo).
- **PDF (R4):** una línea vinculada imprime en la columna de unitario el precio con IVA (confirmado si existe) y en la de
  importe el total de la línea con IVA, como el pedido del mayorista («Vr. unitario» / «Vr. total»); la plantilla cambia los
  títulos con `pricesIncludeTax` y aclara que el subtotal de abajo es sin IVA. El detalle (`PurchaseOrderLineDto`) suma
  `unitPriceWithTax` y `total` (aditivo; null en la externa). La orden externa se imprime igual que antes.
- **Diferencias residuales (R7), verificadas en el código del mayorista:** la línea cuadra al centavo porque
  `OrderItem.UnitPrice` ya está redondeado con la regla del tenant mayorista (`ChargedListPrice`) y el pedido mayorista va
  siempre con descuento 0 (`OrderPricingRecalculation`), así que el `UnitPrice` del pedido y del evento es el unitario cobrado.
  No cuadra el **total del pedido** cuando `DocumentTotals` le suma envío cobrado, le pone IVA 0 por excedente de IVA
  (`AppliesVatSurplus`) o le resta retenciones (`NetTotal`): la orden de compra no recibe esos datos. Decisión pendiente del
  owner. En el borrador (antes de enviar) el precio sale de la oferta de la lista; si no estuviera en la grilla de redondeo del
  mayorista, el pedido lo redondearía y la orden lo adopta al enviar.