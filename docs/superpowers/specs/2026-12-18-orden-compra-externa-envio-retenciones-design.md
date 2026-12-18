# La orden de compra externa registra envío y retenciones escritos a mano (2026-12-18)

**Rama 2 de 2.** La rama 1 ([`2026-12-17-orden-compra-envio-retenciones-mayorista-design.md`](2026-12-17-orden-compra-envio-retenciones-mayorista-design.md),
merge `2ac4fcef6`) hizo que la orden **vinculada** reciba del mayorista envío, excedente de IVA y retenciones, guardados en
`purchases.purchase_orders` (`freight_subtotal`, `freight_tax_amount`, `retention_amount`, `vat_surplus`) y en
`purchases.purchase_order_withholdings`. Ésta extiende lo mismo a la orden **externa** (proveedor sin mayorista), con montos
escritos por el usuario.

## Pedido y decisiones del owner (literal)

- Formulario del 2026-12-17, «Órdenes a proveedores externos (sin mayorista)»: «La externa también debe poder registrar envío
  y retenciones a mano».
- «En una orden a un proveedor externo, ¿cómo se registran el envío y las retenciones?»: «A mano, montos escritos» (opción
  descrita: «Valor del envío (y su IVA) y cada retención con nombre, base y % que el usuario escribe; el sistema sólo suma»).
- «¿Cómo lo entrego?»: «Dos ramas: vinculada primero».
- Retenciones: «El desglose por tasa (nombre, base, %, monto) en detalle, PDF y correo» (vale para las dos ramas).

## Requisitos

- **R1. Cuerpo de alta y edición.** `POST …/purchases/orders` y `PUT …/purchases/orders/{id}` (sólo `Draft`, como hoy)
  aceptan dos campos **opcionales**: `freight` `{ subtotal, tax }` (envío sin IVA y su IVA, escritos) y `withholdings[]`
  `{ name, ratePercent, base, amount }`. Ausentes = sin envío ni retenciones (comportamiento actual). En `PUT`, ausentes
  **borran** lo que había, igual que las líneas: el cuerpo es la orden entera.
- **R2. El sistema sólo suma.** No calcula IVA del envío ni el monto de la retención: guarda lo escrito. Retención total =
  Σ `amount`; total = subtotal + IVA + `freight.subtotal` + `freight.tax`; neto a pagar = total − retención. Sin excedente de
  IVA en la orden externa (`vatSurplus` siempre `false`).
- **R3. Validación con FluentValidation** (mapa `errors`, 422 `validation.failed`, regla del repo): `freight.subtotal` y
  `freight.tax` ≥ 0; cada retención con `name` no vacío de hasta 120 caracteres, `ratePercent` entre 0 y 100 con hasta 3
  decimales, `base` ≥ 0 y `amount` ≥ 0; importes con hasta 2 decimales. Rutas de error como las de las líneas
  (`Freight.Subtotal`, `Withholdings[0].Amount`).
- **R4. Sólo la externa.** Una orden **vinculada** con `freight` o `withholdings` en el cuerpo responde 422 con el mapa
  `errors` en esos campos (los datos de la vinculada vienen sólo de la aprobación del mayorista, rama 1). Se registra el
  mensaje exacto en «Decisiones de implementación».
- **R5. Mismo almacenamiento y misma presentación que la rama 1.** Sin migración nueva salvo que haga falta (se justifica).
  El detalle (`totals` con `freightSubtotal`, `freightTax`, `retentionAmount`, `netTotal`, `withholdings[]`), la vista previa
  (`preview`), el PDF y el correo muestran envío, desglose y neto a pagar exactamente como en la vinculada. La vista previa sí
  los lleva en la externa, porque son del borrador.
- **R6. Detalle para editar.** El detalle de una orden externa devuelve `freight` y `withholdings` tal como se escribieron,
  para que el formulario los repinte en la edición.
- **R7. Auditoría.** El alta y la edición auditan los campos nuevos como hoy auditan el resto del cuerpo (ver cómo lo hacen los
  manejadores de Purchases).
- **R8. TDD.** RED antes que GREEN con evidencia literal: dominio (sumas), validador (cada regla de R3), manejadores (alta,
  edición que conserva y que borra, rechazo en vinculada), composer/DTO, PDF (`PurchaseOrderTemplateTests` con `typst`) y una
  prueba de integración filtrada de alta + detalle. Una orden externa sin los campos sigue igual (prueba de regresión).

## No objetivos

- No cambia la orden vinculada (rama 1) ni el pedido del mayorista.
- Sin catálogo de retenciones ni cálculo automático: los montos los escribe el usuario.
- Confirmar o recibir la orden no cambia envío ni retenciones.
- La rama no toca `docs/estado.md`.

## Riesgo

`Risk: item 3`: cambia el contrato de `POST`/`PUT`/detalle/vista previa de la orden de compra (campos opcionales nuevos) y
los importes que imprimen el PDF y el correo de la orden externa.

## Tareas

- **T1 (R1, R2, R3, R4):** comandos, validador, dominio y manejadores, con pruebas.
- **T2 (R5, R6, R7):** detalle, vista previa, PDF y correo, con pruebas de plantilla.
- **T3:** README y `.claude/rules/mayorista-compras.md`.

## Decisiones de implementación

- **Sin migración.** El envío (`freight_subtotal`, `freight_tax_amount`), `retention_amount` y `purchases.purchase_order_withholdings` ya
  existen por la rama 1; la externa los escribe tal cual los recibe (`vat_surplus` siempre `false`). Retención total = Σ `amount`.
- **Dominio:** `ManualCharges(FreightSubtotal, FreightTax, Withholdings)` (reutiliza `WholesalerWithholding`) entra como parámetro
  opcional de `PurchaseOrder.Create`/`Replace`; nulo borra lo que hubiera. Una vinculada con `ManualCharges` lanza `ArgumentException`
  (error de programación: Application ya respondió 422). `PurchaseOrderMath.Sum(líneas, charges)` es la suma de la vista previa.
- **R4, mensajes exactos del 422** (`ValidationException` del armado de líneas → `validation.failed` con el mapa `errors`, claves
  `freight` y/o `withholdings`; corre en alta, edición y vista previa, después de proveedor y de que `lines` no esté vacío, y antes de
  consultar el catálogo del mayorista):
  - `freight`: «Freight is only written on an order to an external supplier; a linked order receives it from the wholesaler's approval.»
  - `withholdings`: «Withholdings are only written on an order to an external supplier; a linked order receives them from the wholesaler's approval.»
  // DECISIÓN: en una vinculada, `freight` presente (aunque sea en ceros) o `withholdings` con elementos es 422; `withholdings: []`
  se trata como ausente.
- **Validador (R3):** además de lo del spec, los importes caben en `numeric(14,2)` (más de 14 dígitos o de 2 decimales es 422, no un 500
  de Postgres) y la tasa en `numeric(6,3)`. // DECISIÓN: sin tope al número de retenciones (el spec no lo pide) y el nombre se guarda
  recortado (`Trim`).
- **R6, detalle:** `freight` (`{ subtotal, tax }`) y `withholdings[]` en la raíz del detalle, `null` en una vinculada y en una externa
  que no escribió envío (ambos montos en 0) o retenciones. // DECISIÓN: no se distingue «envío escrito en ceros» de «sin envío»; el
  formulario pinta lo mismo.
- **`requestedTotal` de una externa incluye el envío escrito** (no lo cambia la confirmación): así un borrador sin confirmar sigue
  teniendo `requestedTotal == totals.total`. En una vinculada sigue sin incluirlo (llega con la aprobación). // DECISIÓN: el spec no
  lo trata; menos sorpresa para la pantalla que compara pedido y confirmado.
- **R7, auditoría:** el alta y la edición listan siempre `freight` y `withholdings` entre los campos escritos (como `lines`), sin valores.
- **PDF y correo (R5):** no cambiaron: `PurchaseOrderPdfMapper` y el remitente ya imprimen lo que trae `totals`; se agregaron pruebas
  del mapper y de la plantilla con `typst` para una externa. El correo consume el mismo documento.
- **Cubre:** R1–R8 y T1–T3.
