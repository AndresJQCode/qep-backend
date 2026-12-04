# Plan: WMS T3b, bloque 1 (R1 a R3: placas de recepción)

Spec: `docs/superpowers/specs/2026-12-04-wms-t3b-recepcion-unidades-design.md`, aprobado por el owner el 2026-12-04 con D-1 a D-11 tal como
se recomiendan. Tarjeta: <https://trello.com/c/JzxQJud5>. Rama: `feature/wms-t3b-recepcion-unidades`.

Alcance de este bloque: R1 a R3 (placas). Las series (R4 a R6) no entran: D-1 las manda a otra tarjeta. `ReceiptKeyDto.serials` y
`receipt_counts.serial` son de R4 y tampoco entran.

Un solo implementador, una migración aditiva (`AddReceivingHandlingUnits`) en R1 con todo lo de R1 a R3, TDD por rebanada, un commit por
rebanada. El gate (`test-feature.ps1`) lo corre la sesión al cerrar la rama.

## R1. Palet y placa de recepción

- Dominio: `HandlingUnitKind.Pallet`; `HandlingUnit.OpenForReceipt(...)` (nace `Building` en el muelle, `source_type = Receipt`,
  `source_id` = la recepción); `HandlingUnit.SealAfterReceipt(hasStock, now)` (exige `Building`: con saldo `Active`, sin saldo `Closed`).
- Migración: `CK_handling_units_kind` a `('Box','Pallet')`; `receipt_counts.handling_unit_id` e `incidents.handling_unit_id` con FK
  RESTRICT e índice. El `Down` quita lo agregado y devuelve el `CHECK` a `('Box')` sólo si ninguna fila usa `Pallet`.
- `POST /receipts/{id}/handling-units { kind }` (IK, `wms.receipt.perform`, compuerta): candado de la fila de la recepción, `Counting`,
  orden recibible, muelle; 201 `HandlingUnitDto`; auditoría `wms.handling_unit.opened`.
- Descartar la recepción cierra sus placas `Building`.
- `HandlingUnitDto` gana `sourceType`, `receiptId?`, `inboundDocumentId?`, `purchaseOrderNumber?`; `HandlingUnitContentDto` gana `status`.
- Pruebas: unitarias del agregado; integración: abrir caja y palet, recepción no `Counting`, otro tenant 403, descartar cierra, ruta y
  política en `InboundRoutesTests`.

## R2. Contar dentro de la placa y confirmar

- `ReceiptCountKey` y `ReceiptCount` ganan la placa; la suma no negativa es por clave con placa.
- Conteo: placa ajena, inexistente o que no es `Building` de esa recepción → 422 `wms.receipt.handling_unit_invalid`; `Damaged` con placa
  → 422 `wms.receipt.handling_unit_damaged`.
- Reparto: `ReceiptAllocation` lleva la placa (desempate: suelto antes que placa); el asiento escribe la clave del muelle con la placa; lo
  de una placa no genera `Putaway` ni se cruza (D-4).
- Confirmar: después del ledger, `SealAfterReceipt` por placa de la recepción. `ReceiptConfirmationDto.handlingUnits`,
  `ReceiptDto.handlingUnits`, `ReceiptKeyDto.handlingUnitId?/handlingUnitCode?`, `ReceiptSummaryDto.handlingUnitCount`.
- Pruebas: dos operarios en el mismo palet, deshacer en placa no resta lo suelto, sobrante en placa queda `Quarantine` en la placa, placa
  vacía se cierra, confirmar dos veces (SK), saldo con `handling_unit_id` en el muelle, sin `Putaway` ni cruce de lo de la placa, códigos
  nuevos.

## R3. Novedades con placa y etiqueta

- `IncidentSubject.HandlingUnitId` / `incidents.handling_unit_id`: `OverReceipt`, `UnexpectedItem`, `LotMissing` y `LateCount` nacidos de
  una clave con placa la guardan; la resolución (`AcceptIntoStock`, `ReturnToSupplier`) mueve desde la clave de la placa; aceptar desde
  una placa no genera `Putaway` (D-4).
- `LateCount` y `LotMissing` guardan la placa en el payload; al aceptar o completar entran en la placa si sigue `Active`, si no, sueltos
  (D-11).
- Etiqueta: `kind` («Caja» / «Palet»), y para una placa de recepción la orden de compra y el proveedor. Ruta
  `POST /receipts/{id}/handling-units/labels` (`wms.receipt.perform`, D-8): sólo placas de esa recepción, si no 422
  `wms.receipt.handling_unit_invalid`.
- Pruebas: devolver el sobrante de un palet lo vacía y lo cierra; aceptar el sobrante de un palet lo deja `Received` en el palet; conteo
  tardío con placa cerrada entra suelto; etiqueta de placa ajena 422; etiqueta de la recepción con kind y orden.
