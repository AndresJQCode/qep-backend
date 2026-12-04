# Plan: WMS serie de punta a punta

Spec aprobado: [`2026-12-04-wms-serie-punta-a-punta-design.md`](../specs/2026-12-04-wms-serie-punta-a-punta-design.md) (D-1 a D-8 con las
recomendaciones). Tarjeta: <https://trello.com/c/0tXQT3jO>. Rama `feature/wms-serie-punta-a-punta`.

TDD estricto por tarea: RED (si es de compilación, la evidencia es el build) y GREEN con las pruebas filtradas por nombre. Un commit por
tarea. El gate (`test-feature.ps1`) lo corre la sesión que cierra la rama.

## Verificación de lo «sin verificar» del spec (§14)

- **Perfil `Serial` con vencimiento o decimales:** `VariantLogisticsProfile` y su validador **no** lo impiden hoy (`VariantLogisticsProfile.cs`,
  sin regla de `Tracking`). T1 agrega la regla al validador de `PUT /variant-profiles/{variantId}` (422 `validation.failed` con el mapa
  `errors`), como pide el spec.
- **Demanda de una línea por serie:** la regla de `wms.md` dice que una línea que el inventario básico apartó por lote o serie «no tiene reserva
  de demanda y se asigna igual, desde la foto del pedido». T5 lo comprueba con `SerialVariantIsAllocatedFromLooseStock` (liberar y asignar).

## Bloque 1 — núcleo y entrada

- **T1. Dominio de la serie.** `LedgerEntry.SerialUnitIds` (el `serialUnitId` de hoy se normaliza a una lista), `EnsureTracking`
  (`count_mismatch`, `duplicate`, `not_allowed`, `required` salvo origen en placa), `ValidateShift` aparta la serie como sin lote,
  `SerialUnit.Register`, `HandlingUnitId`, `MoveTo(…, placa)`, `Reenter(dueño)`, códigos nuevos y `SerialException` con la extensión `serials`
  (D-6). Regla del perfil. Unitarias de `LedgerEntryRules`. La migración `AddSerialTracking` va acá (columna, FK, índice de clave; columna
  `receipt_counts.serial`, `CHECK` e índice), porque la prueba del modelo sin migración pendiente exige el esquema junto con las propiedades.
- **T2. Ledger por serie y candado (R1).** `InventoryLedger`: bloqueo de series por id después de las placas, verificación del origen, re-entrada desde ubicación virtual
  (`Receipt`/`Adjustment`), expansión de placa entera, un movimiento por serie, duplicadas en el lote, `23505` por nombre de índice.
  Integración: `SerialMovesOnlyFromWhereItIs`, `TwoBatchesWithTheSameSerialSerialize`, `WholePlacaMovesItsSerialsWithoutScanning`,
  `PartialPlacaWithoutSerialsIsRejected`, `ReturnedSerialReentersByReceipt`, `BatchWithoutSerialsTakesNoSerialLock`.
- **T3. Recepción con serie (R2).** `RecordReceiptCountRequest.serial`, reglas de T3b §5.4 al contar, `ReceiptKeyDto.serials`, series al
  confirmar (T3b §6.4), `ISerialUnitRepository`. Integración de T3b R4–R5 y `SerialReceivedInPlacaKnowsItsPlaca`.
- **T4. Movimientos de un paso (R3).** `serials` en `confirm` y `short`, resolución de textos (`SerialResolver`), `TaskLineDto.tracking`.
  Integración: `PutawayOfSerialsMovesEachSerial`, `UnknownSerialIs422WithTheSerial`, `SerialFromAnotherBinIsNotAtLocation`,
  `ReplenishCarriesSerials`.

## Bloque 2 — salida

- **T5. Asignación y picking (R4).** Alocador, `take`/`short` con series, entrega de lo que hay en la mano, `serialsInHand`.
- **T6. Empaque, `Stage` y despacho (R5).** `pack`/`unpack` con series, `HandlingUnitContentDto.serials`, `shippedSerials`.

## Bloque 3 — control y lectura

- **T7. Ajuste por serie y consulta (R6).** `AdjustmentLineRequest.serials`, `GET /serials`, regla en `.claude/rules/wms.md`.
