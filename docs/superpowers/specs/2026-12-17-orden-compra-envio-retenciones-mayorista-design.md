# La orden de compra vinculada recibe del mayorista el envío, el excedente de IVA y las retenciones (2026-12-17)

Sigue a [`2026-12-17-orden-compra-misma-cuenta-mayorista-design.md`](2026-12-17-orden-compra-misma-cuenta-mayorista-design.md),
que alineó las líneas al centavo y dejó en su R7 tres diferencias de total. Esta es la **rama 1 de 2**: la orden vinculada.
La rama 2 (orden externa con envío y retenciones escritos a mano) lleva su propio spec.

## Pedido y decisiones del owner (literal)

- A «Decidir si se traen a la orden de compra» (envío cobrado, excedente de IVA, retenciones): «si».
- Formulario del 2026-12-17:
  - Total: «que me recomiendas» → recomendación aceptada («Sí, las dos»): **se muestran el total facturado y el neto a pagar
    después de retenciones**.
  - Excedente de IVA: «que me recomiendas» → recomendación aceptada: **igual que el pedido del mayorista: las líneas conservan
    su IVA y el encabezado pone el IVA en 0**.
  - Retenciones: «El desglose por tasa (nombre, base, %, monto) en detalle, PDF y correo».
  - Lista de precios oculta: «Sí, igual que los precios» (se esconden hasta la aprobación).
  - Órdenes ya aprobadas antes del cambio: «Dejarlas sin estos datos (envío y retenciones en 0)».
  - Orden externa: «La externa también debe poder registrar envío y retenciones a mano» → «A mano, montos escritos», en la
    rama 2 («Dos ramas: vinculada primero»).

## Hechos verificados (exploración del 2026-12-17)

- El pedido del mayorista (`Order` con `Source = Wholesale`) compone su total en
  `Modules.Quotations.Domain/DocumentTotals.cs:52-71`: `total = subtotal + tax + freight.Subtotal + freightTax`;
  `NetTotal = total − retention`. Con excedente de IVA, el IVA del encabezado y el del envío son 0 (`:63-65`); el IVA de cada
  línea no se toca (`:18-20`). Las retenciones salen de `WithholdingBases`, sin el envío, y restan del neto (`:22-27`);
  desglose `AppliedWithholding(Rate, Base, Amount)` (`WithholdingRate.cs:65`). Se guardan en `Order.cs:357-400`.
- Nace con envío 0 (`CreateFromWholesale`, `Order.cs:851-854`); el mayorista edita envío, retenciones y facturación antes de
  aprobar (`EnsureEditable`). `ApproveWholesale` (`Order.cs:1913-1933`) no recalcula y desde ahí el pedido no es editable
  (`:442-446`): **la foto de la aprobación es la final**.
- El evento `quotations.order.wholesale-approved.v1` (`QuotationLifecycleEventPublisher.cs:21,71-82,223-227`) sólo trae
  líneas y moneda. El lector de Purchases (`WholesaleOrderEventPayloads.cs:15-56`) lee por nombre de propiedad e ignora
  campos extra: **agregar campos opcionales al `.v1` es compatible**.
- Purchases no tiene ningún concepto de envío, retención ni excedente.

## Requisitos

- **R1. El evento lleva la foto de los totales.** `quotations.order.wholesale-approved.v1` suma campos **opcionales** (sin
  `.v2`): `freightSubtotal`, `freightTaxAmount`, `vatSurplus` (bool: el encabezado ignora el IVA), `taxAmount` (IVA del
  encabezado, ya en 0 con excedente), `total`, `retentionAmount`, `netTotal` y `withholdings[]` con `name`, `ratePercent`,
  `base` y `amount` por tasa aplicada. Salen del `Order` aprobado, ya calculados; Purchases no recalcula retenciones ni reglas
  de excedente. Un evento sin los campos (publicado antes del cambio) se aplica como hoy: envío, retenciones y excedente en
  0/ausentes.
- **R2. Purchases guarda la foto en la aprobación.** `PurchaseOrder.ApplyWholesalerApproval` guarda envío (subtotal e IVA),
  excedente, monto de retención y el desglose. Migración **sólo aditiva** en `purchases.purchase_orders` (columnas nullable)
  y, para el desglose, el mismo patrón con que Quotations persiste `AppliedWithholdings` (tabla hija o colección propia; se
  registra la decisión). El `Up` no borra ni actualiza datos.
- **R3. Totales iguales a los del pedido.** `PurchaseOrder.Totals()` de una orden vinculada aprobada da: subtotal (Σ líneas
  sin IVA), IVA del encabezado (Σ IVA de líneas, o 0 con excedente), envío (subtotal e IVA), **total facturado** = subtotal +
  IVA del encabezado + envío + IVA del envío, retenciones (monto y desglose) y **neto a pagar** = total − retenciones. Deben
  coincidir con `Total` y `NetTotal` del pedido para los mismos datos. Para no derivar del dato del mayorista, la orden
  guarda lo que llegó y las pruebas comparan contra `DocumentTotals` con los mismos insumos.
- **R4. Excedente como en el pedido.** Con excedente, cada línea conserva su IVA (columna y `unitPriceWithTax`/`total` de la
  línea, como hoy), y el encabezado muestra IVA 0 y el total sin IVA.
- **R5. Lista oculta.** Mientras la orden vinculada no tiene precios (lista oculta, antes de la aprobación), envío,
  retenciones y neto también son nulos. Como llegan sólo con la aprobación, ninguna escritura del distribuidor los trae.
- **R6. Órdenes viejas.** Una orden aprobada antes del cambio queda sin estos datos: envío y retenciones en 0, sin excedente,
  neto = total. Sin backfill.
- **R7. Detalle, PDF y correo.** `totals` del detalle suma, como campos **opcionales**, `freightSubtotal`, `freightTax`,
  `vatSurplus`, `retentionAmount`, `netTotal` y `withholdings[]` (`name`, `ratePercent`, `base`, `amount`); el listado sigue
  mostrando el total facturado. El PDF (`purchase-order.typ`) y el correo imprimen el envío si es mayor que 0, la nota de
  excedente si aplica, el desglose de retenciones por tasa y el neto a pagar; una orden sin estos datos imprime como hoy.
  Las pruebas de `PurchaseOrderTemplateTests` (compilan la plantilla con `typst`) cubren los casos nuevos.
- **R8. TDD.** RED antes que GREEN con evidencia literal. Pruebas con el ejemplo: 7 × $10.000 al 19 % (líneas 70.000,00),
  envío $10.000 cobrado con IVA del 19 %, retención del 2,5 % → los totales de la orden igualan los de `DocumentTotals`; con
  excedente, el encabezado da IVA 0. Una prueba del publicador (Quotations) que fija los campos nuevos del evento y una del
  aplicador (Purchases) que los guarda; una con un evento sin campos nuevos (compatibilidad).
- **R9. Verificar el supuesto de la foto final.** Confirmar con evidencia que ningún mutador recalcula un pedido mayorista ya
  aprobado sin pasar por `EnsureEditable` (p. ej. redondeo). Si existe, se reporta: no se disfraza.

## No objetivos

- Orden externa con envío y retenciones a mano: rama 2.
- No cambian el cálculo de retenciones ni de excedente del pedido del mayorista.
- El intake del envío (`WholesaleIntakeResult`) no trae estos datos: sólo llegan con la aprobación (R5).
- La rama no toca `docs/estado.md`.

## Riesgo

`Risk: item 3`: cambia el contrato del evento `quotations.order.wholesale-approved.v1` (campos opcionales, compatibles) y los
importes que consumen el detalle, el PDF y el correo de la orden de compra. Migración aditiva.

## Tareas

- **T1 (R1, R9):** campos nuevos del evento en Quotations, con prueba del publicador; verificación de la foto final.
- **T2 (R2, R3, R4, R5, R6):** lector, aplicador, dominio y migración en Purchases, con pruebas contra `DocumentTotals`.
- **T3 (R7):** DTO, composer, PDF, correo y pruebas de plantilla.
- **T4:** README y `.claude/rules/mayorista-compras.md` (las diferencias de R7 del spec anterior quedan resueltas).

## Decisiones de implementación

- **R9 verificada:** ningún mutador recalcula un pedido mayorista aprobado sin pasar por `EnsureEditable`/`IsEditable`
  (`Order.cs:442-444`); los llamadores de `RecalculateTotals` son fábricas de creación o están guardados, y `ApproveWholesale` no
  recalcula. La foto de la aprobación es la final.
- **Columnas `NOT NULL DEFAULT 0`, no nullable** (el spec decía «nullable»). La migración `AddWholesalerFreightAndWithholdings`
  agrega `freight_subtotal`, `freight_tax_amount`, `retention_amount` (`numeric(14,2)`, default 0) y `vat_surplus` (`boolean`,
  default `false`) a `purchases.purchase_orders`, y crea `purchases.purchase_order_withholdings`. Es aditiva (Postgres no reescribe
  filas ni pierde datos) y R6 pide justo 0/`false` para las órdenes viejas, así el dominio no tiene un tercer estado «nulo».
- **Desglose en tabla hija propia, owned por la orden** (`PurchaseOrderWithholding`, PK `order_id + sequence`, FK en cascada,
  como el historial). Columnas planas (`name` 120, `tax_rate_percent` 6,3, `base`, `amount`): Purchases no tiene la entidad de tasa a la
  que apuntar y lo guardado es la foto que reportó el pedido.
- **El desglose del evento sale de `Order.AppliedWithholdings`** (lo guardado, la misma foto de `RetentionAmount`), no de
  `WithholdingVerdicts`, que se recalcula con el estado actual del pedido.
- **Lector tolerante:** un evento sin los campos nuevos (o con uno de tipo equivocado) se lee con la foto vacía y la orden queda en
  0 (R6). `taxAmount`, `total` y `netTotal` viajan pero Purchases no los usa: `Totals()` suma las líneas y el envío, y las
  pruebas los comparan contra `DocumentTotals`. Con excedente, `Totals()` pone el IVA del encabezado y el del envío en 0 aunque
  el evento ya lo traiga en 0.
- **`PurchaseOrderTotals` compara por cifras:** el desglose (`Withholdings`) no entra en `Equals`; sin eso, dos totales iguales
  con listas distintas dejarían de serlo y se rompería la igualdad que usan las pruebas existentes.
- **Detalle (`totals`):** los campos opcionales sólo se llenan si la aprobación trajo algo (envío, retención, desglose o
  excedente). Una orden externa, una aprobada antes del cambio o una sin precios salen exactamente como hoy (campos ausentes).
  La vista previa (`preview`) no los lleva.
- **PDF y correo:** el envío se imprime si es mayor que 0 (y «IVA del envío» si el suyo lo es), la nota «Excedente de IVA: el IVA
  de las líneas no se cobra en el total.» si aplica, el desglose por tasa (nombre, tasa, base, monto) con «Total retenciones» y
  «Neto a pagar» sólo si hay retenciones; «Total» sigue siendo lo facturado.
- **Pruebas:** `Modules.Purchases.UnitTests` referencia `Modules.Quotations.Domain` (sólo pruebas) para comparar contra
  `DocumentTotals`; `ArchitectureTests` sigue en verde. Los alias de `using` en `PurchaseOrderTotalsTests` evitan el choque de
  `MemberId` con el de Quotations.
