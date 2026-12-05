# WMS: serie de punta a punta (recepción, almacenamiento, asignación, picking, empaque y despacho por serie)

Fecha: 2026-12-04. Repo: `qep-backend`. Rama: `feature/wms-serie-punta-a-punta` (desde `develop` `5a3508c65`). Estado: **aprobado por el owner**
(2026-12-04, en la tarjeta `0tXQT3jO`, con las recomendaciones D-1 a D-8; D-9 y D-10 aprobadas después). Cambia contrato y migración.

Fuentes: T3b `docs/superpowers/specs/2026-12-04-wms-t3b-recepcion-unidades-design.md` (§5.4, §5.5, §6.4, §7, §8, R4–R6, D-1, D-9, D-10,
riesgos 2 y 4), T4 `2026-11-28-wms-t4-almacenamiento-dirigido-design.md`, T5 `2026-11-28-wms-t5-pedidos-de-salida-design.md`, T6
`2026-11-29-wms-t6-picking-design.md`, T7 `2026-12-02-wms-t7-empaque-despacho-design.md` (§5.7, §6, §7), T8 `2026-12-02-wms-t8-crossdock-design.md`,
el spec de T4b **sin aprobar** de la rama `feature/wms-t4b-putaway-placa` (`2026-12-04-wms-t4b-putaway-placa-design.md`, §5.4 y D-1), las reglas
`.claude/rules/wms.md` y el código de `develop` `5a3508c65`. Ante discrepancia gana el código.

Vocabulario: «Placa» es la `HandlingUnit` (T7 §0); «serie» es una fila de `wms.serial_units`; «variante por serie» es la de
`TrackingPolicy.Serial`.

Risk: alto. Toca el núcleo de `InventoryLedger` (validación, orden de bloqueos y escritura de movimientos) y todas las rutas del operario que
mueven mercancía; la migración es aditiva y no agrega valores de enum (`TaskEventKind`, `MovementReason`, tipos de novedad), pero los pods viejos
no conocen la columna de placa de la serie (§10).

## 1. Pedido literal

Texto de la tarjeta «[backend] WMS: serie de punta a punta (recepción, almacenamiento, asignación, picking, empaque y despacho por serie)»,
copiado tal cual:

> Decisión del owner D-1 de T3b («aprobado» el 2026-12-04, con la recomendación): las series se especifican en T3b (R4–R5), pero se implementan
> junto con la salida por serie, en una tarjeta aparte. Motivo: hoy ningún camino del WMS saca una serie (asignación, cross-dock, conteo y
> novedades de tarea), y el inventario básico salta esas líneas. Recibir series sin poder almacenarlas ni sacarlas dejaría stock varado. Mientras
> tanto, el 422 `wms.serial.required` al recibir sigue siendo honesto. … `wms.serial_units` existe, pero no tiene fábrica. El spec de T3b (R4–R6)
> ya define: en la recepción el conteo gana `serial?` con delta ±1, y al confirmar va un movimiento de cantidad 1 por serie;
> `ReceiptKeyDto.serials[]`; D-9: sin columna de placa en `serial_units`; D-10: sin novedad «no sé la serie». Alcance a definir en el spec: serie
> en la recepción (lo de R4–R6 de T3b), en el almacenamiento, en la asignación, en el picking, en el empaque, en el despacho y en el conteo.
> Además, el candado contra reutilizar una serie (riesgo 3 del spec de T3b). Decisiones pendientes del owner: las que salgan del spec: cambia
> contrato y migración, así que el spec se aprueba antes de implementar.

Nota: en el spec de T3b el candado contra reutilizar una serie es el **riesgo 4** de §11 («`SerialUnit.MoveTo` no verifica el origen»); el riesgo
3 es el despliegue con placas `Pallet`. Este spec trata el riesgo 4 (§5.3).

## 2. Intención

Que un producto controlado por serie (celulares, equipos) entre, se guarde, se aparte, se recoja, se empaque y salga del WMS **con cada número
de serie identificado en cada paso**, sin que una serie pueda estar en dos lugares a la vez ni salir de un lugar en el que no está. El operario
escanea la serie sólo donde la elige (al recibir, al sacarla de un bin o de la estación); lo que se mueve como placa entera viaja con sus series
sin volver a escanearlas.

## 3. Metas, no-metas, anti-metas

**Metas**
- Ledger por serie: una entrada puede llevar varias series y el ledger escribe **un movimiento de cantidad 1 por serie**; bloquea las series y
  verifica que cada una esté en el origen (el candado, §5.3).
- Recepción con serie: lo especificado en T3b §5.4, §5.5 y §6.4 (R4–R5 de T3b), con el candado de §5.3 como autoridad (§6.1).
- Movimientos de un paso con serie: `Putaway`, `Replenish`, `Move` y `Exchange` confirman y declaran faltante con la lista de series (§6.2).
- Asignación de variantes por serie: se apartan por cantidad sobre stock suelto, como una variante sin lote (§6.3).
- Picking: la serie se escanea al tomar del bin; entregar mueve las series que la tarea tiene en la mano (§6.4).
- Empaque: se escanea la serie al meterla en la placa y al sacarla (§6.5).
- `Stage` y despacho: la placa entera viaja con sus series sin escanear (§6.6).
- Ajuste manual por serie (alta y baja), para corregir lo que un faltante deje (§6.7, sujeto a D-1).
- Lectura: la placa, la tarea, el pedido y una consulta de series dicen qué series hay y dónde (§7).

**No-metas** (cada una con su decisión o su tarjeta)
- **Conteo por serie** (`Count`, conteo ciego del muelle), novedad «producto equivocado» (`wrong-item`) con serie, cross-dock de variantes por serie
  y carga inicial (`InitialBalanceRowRules`) por serie: tarjeta B propuesta en D-1. Hasta entonces siguen rechazando la serie como hoy
  (`CountTaskLine.cs:111-115`, `TaskIncidentRecorder.cs:75-78`, `CrossDockPlanner.cs:112`, `InitialBalanceRowRules.cs:192-194`).
- El inventario básico (tenants sin WMS completo) sigue saltando lote y serie (`InventoryLineFilter.cs:85-87`, `SkipReason.LotOrSerial`): no
  conoce ubicaciones ni series, y el pedido no trae serie.
- La serie no sale del WMS: Quotations, Catalog, Siigo y Coordinadora no la conocen (T3b §4) y esta tarjeta no la manda.
- Series dentro de placas que se almacenan intactas en un bin: dependen de la D-1 de T4b (§11).
- Parser GS1 (AI `21`) y «no sé la serie» (T3b D-10).

**Anti-metas**
- Una serie en dos ubicaciones, o movida desde un lugar en el que no está.
- Una serie «suelta» en el ledger: todo movimiento de una variante por serie lleva su serie (la regla de hoy, `LedgerEntryRules.cs:112-113`).
- Dos fuentes de verdad de dónde está una serie: la autoridad es `serial_units` (ubicación, estado, placa), movida sólo por el ledger.
- Pedirle al operario que escanee la misma serie en cada paso cuando la placa ya la contiene.

## 4. Lo que existe hoy (verificado en `develop` `5a3508c65`)

| Qué | Dónde | Hecho |
| --- | --- | --- |
| Tabla de series | `Domain/Inventory/SerialUnit.cs`; `Infrastructure/Persistence/InventoryLedgerModel.cs:136-155`; `WmsDbContext.cs:42` | `serial_units (id, tenant_id, owner_id, variant_id, serial varchar(128), current_location_id, status, lot_id)`, único `IX_serial_units_variant_serial (tenant_id, variant_id, serial)` (constante `WmsDbContext.SerialUnitIndex`), índice `IX_serial_units_location`. **Sin fábrica ni columna de placa.** `MoveTo(locationId, status)` es `internal`. |
| Serie en el ledger | `Domain/Inventory/LedgerEntry.cs:65, 90`; `LedgerEntryRules.cs:84-85, 112-113`; `Infrastructure/Persistence/InventoryLedger.cs:57, 97-100, 297-314` | `LedgerEntry.SerialUnitId` (una). Una variante por serie exige serie y cantidad 1 por entrada, y **no se aparta** (`ValidateShift` lanza `wms.serial.required`). El ledger carga las series sin bloquearlas y las mueve con `MoveTo` **sin verificar el origen**. |
| Orden de bloqueos del ledger | `InventoryLedger.cs:55-90` | placas por id (`LockHandlingUnitsAsync`) → reservas llevadas (`LockAndRevalidateCarriedAsync`) → saldos en el orden de `StockKeyComparer` → la cola la encola la unidad de trabajo. |
| Reservas llevadas | `InventoryLedger.cs:592-610` | `MoveCarriedReservations` parte la fila por entrada: dos entradas que llevan la **misma** fila en un lote la parten mal. Por eso una entrada por fila, no una por serie (§5.1). |
| Movimientos devueltos | `Application/Inventory/IInventoryLedger.cs:6-11`; `ReverseMovement.cs:102` | `LedgerPosting.MovementIds` «en el orden de las entradas»; el reverso usa `.Single()`. |
| Clave del saldo | `Domain/Inventory/StockKey.cs` | `(dueño, ubicación, variante, lote, estado, placa)`; **la serie no está en la clave**: el saldo de una variante por serie es la cantidad, y `serial_units` dice cuáles. |
| Recepción | `Application/Inbound/ReceivingCountRules.cs:31-35`; `ReceiptDtos.cs:5-38` | 422 `wms.serial.required` «todavía no se puede recibir». `RecordReceiptCountRequest` y `ReceiptKeyDto` ya tienen la placa (T3b R1–R3 mergeado, migración `20261204030406_AddReceivingHandlingUnits`), **sin serie**. |
| Asignación | `Application/Outbound/OutboundAllocator.cs:170-180` | `TrackingPolicy.Serial => []`: nada elegible, la línea queda `Short`. |
| Cross-dock | `Domain/Outbound/CrossDockPlanner.cs:108-115` | `TrackingPolicy.Serial => false`. |
| Conteo y novedades de tarea | `Application/Tasks/CountTaskLine.cs:108-115`; `Incidents/TaskIncidentRecorder.cs:62-78` | El `Count` de una variante por serie no se genera (DA-44) y, si llega, 422 `wms.serial.required`. `LockCountTargetAsync` devuelve `null`: el faltante de una variante por serie no genera `Count`. |
| Rutas del operario | `Api/TaskEndpoints.cs:96-148` | `confirm`, `short`, `location-full`, `count`, `take`, `deliver`, `boxes`, `pack`, `unpack`, `boxes/{id}/close`, `finish`, `wrong-item`; todas IK con `wms.document.read` y el permiso del tipo revalidado en el handler (`TaskTypePermissions.For`). |
| Cuerpos | `Application/Tasks/TaskDtos.cs:311-374`; `PackTask.cs:15-20` | `ConfirmTaskLineRequest`, `TakeTaskLineRequest`, `DeliverTaskRequest`, `ShortTaskLineRequest`, `CountTaskLineRequest`, `PackTaskLineRequest`, `UnpackTaskLineRequest`: ninguno trae serie. |
| Documento de los movimientos de tarea | `TakeTaskLine.cs:128`, `DeliverTask.cs:148, 230`, `PackTask.cs:232`, `ConfirmTaskLine.cs:136, 209` | `LedgerDocument("Task", task.Id, line.Id)`; índice `IX_stock_movements_tenant_document (tenant_id, document_type, document_id)` (`InventoryLedgerSql.cs:31`). |
| `Stage` | `ConfirmTaskLine.cs:111-114, 170-188`; T7 §5.7 | Una línea por placa (`variant_id` nulo); mueve la placa entera, fila por fila, con su reserva. |
| Despacho | `Application/Outbound/DispatchOutboundOrder.cs:170-232` | Una entrada `Ship` por fila de asignación de cada placa, de `(estación o carril, placa)` a `CUSTOMER` suelto. |
| Línea de tarea | `TaskDtos.cs:86-110` | `TaskLineDto` sin la política de seguimiento de la variante. La línea de la orden de compra sí la trae (`InboundDtos.cs:39`, `Tracking`). |
| Contenido de la placa | `Application/Inventory/HandlingUnitDtos.cs:8-9` | `HandlingUnitContentDto { variantId, code, name, lotId?, lotCode?, quantity, status }`. |
| Historia | `Application/Inventory/ListStockMovements.cs:8-20`; `InventoryDtos.cs:69-90` | `GET /stock/movements` ya filtra por `serial` y `MovementDto` ya trae `serial`. |
| Ajuste manual | `Application/Control/AdjustmentDtos.cs:11-30` | `AdjustmentLineRequest` sin serie; el ledger rechaza la variante por serie. |
| Extensión de error con datos | `wms.md` (regla de dos pasos), `TaskStockInHandException` | Precedente: un 422 con extensión (`quantityInHand`) mapeado en `ApiExceptionHandler`. |
| Permisos | `Application/WmsPermissions.cs` | `wms.stock.read`, `wms.receipt.perform`, `wms.putaway.perform`, `wms.pick.perform`, `wms.pack.perform`, `wms.shipment.dispatch`, `wms.adjustment.propose`, `wms.adjustment.approve`. |

## 5. Modelo

### 5.1 La entrada del ledger lleva una lista de series

- `LedgerEntry` gana `SerialUnitIds: IReadOnlyList<Guid>` (al final, por defecto vacía). El parámetro de hoy `serialUnitId` se conserva y se
  normaliza a una lista de uno, para no tocar `ReverseMovement` ni `InventoryEventApplier`.
- **Una entrada por fila de reserva, no una por serie:** los caminos que llevan una reserva (`carriesReservation`) mandan una entrada con
  cantidad N y N series. Las cuentas del ledger (deltas, reservas llevadas, partición de filas) siguen por entrada; sólo la escritura de
  movimientos se abre: **un `stock_movement` de cantidad 1 por serie**, con el mismo motivo, documento y lote. La regla «cada movimiento mueve
  exactamente una unidad con su serie» queda intacta en la tabla.
- `LedgerPosting.MovementIds` sigue «en el orden de las entradas», con las de cada entrada contiguas en el orden de sus series.
- `LedgerEntryRules.EnsureTracking` para una variante por serie: `Quantity` entero y `SerialUnitIds.Count == Quantity`, sin repetidas en el lote
  (`wms.serial.count_mismatch`, `wms.serial.duplicate`); sin series sólo si se aplica la expansión de §5.4; con series en una variante que no es
  por serie, `wms.serial.not_allowed`.
- `LedgerEntryRules.ValidateShift` deja de rechazar la variante por serie: se aparta como una sin lote (lote nulo, si no `wms.lot.not_allowed`
  como hoy).

### 5.2 La serie sabe en qué placa está (sujeto a D-2)

- `serial_units.handling_unit_id uuid NULL`, FK RESTRICT a `handling_units`. `SerialUnit.HandlingUnitId`.
- `SerialUnit.MoveTo(locationId, status, handlingUnitId)` lo actualiza con el destino de la entrada. Revierte T3b D-9, que lo dejaba para
  esta tarjeta «si la pide»: la piden la verificación del origen dentro de una placa (§5.3) y mover la placa entera sin escanear (§5.4).
- Fábrica `SerialUnit.Register(tenantId, ownerId, variantId, serial, locationId, status)` (T3b §5.4): nace en la ubicación virtual de origen
  (`SUPPLIER` en la recepción, `ADJUSTMENT` en el alta manual) y el ledger la mueve al destino en el mismo lote. `lot_id` queda nulo (serie y lote
  no se combinan: `TrackingPolicy` es una sola).
- Dueño: no cambia en ningún movimiento, salvo la re-entrada de §5.3 (una serie devuelta que entra por otra orden de compra de otro dueño).

### 5.3 El candado: bloquear y verificar el origen

En `InventoryLedger.PostAsync`, después de las placas y antes de las reservas llevadas:

1. Las filas de `serial_units` del lote se envían si son nuevas (`FlushAsync`, como los lotes, `InventoryLedger.cs:60-63`) y se bloquean con
   `SELECT … FOR UPDATE` **por id ascendente**. Reemplaza la carga sin bloqueo de `LoadSerialUnitsAsync`.
2. Por entrada y serie: la serie es de la variante de la entrada y su `(dueño, ubicación, estado, placa)` actual es el `From` de la entrada. Si
   no, 422 `wms.serial.not_at_location`.
3. **Excepción de re-entrada:** una entrada `Receipt` desde una `SUPPLIER` acepta una serie cuya ubicación actual es **virtual** (`SUPPLIER`,
   `CUSTOMER`, `ADJUSTMENT` de cualquier bodega del tenant): es una serie devuelta o dada de baja que vuelve a entrar (T3b §5.4). Toma el dueño de
   la entrada. Una serie en una ubicación física con una entrada `Receipt` es 422 `wms.serial.already_in_stock` (código de T3b).
4. Una serie nueva que choca en `IX_serial_units_variant_serial` (dos recepciones a la vez) responde `wms.serial.already_in_stock`:
   `WmsUnitOfWork` traduce el `23505` **por nombre de índice** (`WmsDbContext.SerialUnitIndex`), en Infrastructure.

Orden de bloqueos del ledger, nuevo: **placas (id) → series (id) → reservas llevadas → saldos (`StockKeyComparer`) → cola**. Sólo el ledger
bloquea series, así que ningún camino las toma en otro orden. Los órdenes por documento no cambian (la serie queda dentro del paso «saldos» de
cada regla de `wms.md`).

Con esto el riesgo 4 de T3b queda cerrado: dos documentos con la misma serie a la vez se serializan en su fila y el segundo ve la ubicación
nueva y responde `wms.serial.not_at_location` (o `already_in_stock` si es una recepción).

### 5.4 La placa entera viaja con sus series (sujeto a D-3)

Una entrada de una variante por serie **sin series** se acepta sólo si su `From` es una placa (`From.HandlingUnitId` no nulo) y las entradas sin
series del lote con ese mismo `From` suman **todas** las series que `serial_units` tiene en esa clave (dueño, ubicación, variante, estado, placa).
Entonces el ledger les asigna esas series (por id) y escribe un movimiento por serie. Si no suman exacto, 422 `wms.serial.required`.

Así funcionan sin escanear y sin código propio: el `Stage` (placa → carril), el despacho (placa → `CUSTOMER`), la devolución de placas de un pedido
cancelado (T7 §5.9) y, si se aprueba, el almacenamiento de la placa entera de T4b (`(muelle, Received, placa) → (bin, Available, suelto)` y el
desarme en el muelle, T4b §5.4 y §5.6). Lo suelto nunca se expande: quien mueve una parte escanea.

### 5.5 Resolución de las series que manda la app

- La app manda los **textos** escaneados (`serials: string[]`), no ids. Application los resuelve con `ISerialUnitRepository.FindAsync(tenantId,
  variantId, serials)` (lectura sin bloqueo) para responder temprano y con el texto: desconocida (`wms.serial.unknown`), fuera del origen de la
  línea (`wms.serial.not_at_location`), repetida (`wms.serial.duplicate`), cantidad distinta (`wms.serial.count_mismatch`), variante sin serie
  (`wms.serial.not_allowed`), variante por serie sin series (`wms.serial.required`). La autoridad sigue siendo el ledger bajo el candado.
- Cada texto se recorta; vacío o de más de 128 caracteres es `validation.failed` con el mapa `errors` (FluentValidation), a lo sumo 500 series por
  petición (al criterio del constructor ajustar el tope).
- Una serie de otro tenant no se encuentra: es `wms.serial.unknown`. No hay id de serie en ninguna ruta, así que no aplica el 403/404.
- Los 422 de serie llevan la extensión `serials: string[]` con los textos que fallaron (D-6), para que la app marque cuál de los 20 escaneos
  sobra. El mapeo va en `ApiExceptionHandler`, como `TaskStockInHandException`.

## 6. Flujos

### 6.1 Recepción

Se implementa T3b §5.4, §5.5 y §6.4 tal cual (R4–R5 de T3b), con estos ajustes:

- §6.4 paso 3 de T3b (reutilizar o rechazar) lo decide el ledger bajo el candado (§5.3); el handler lo revisa antes sin bloquear, para el aviso
  temprano al contar.
- La serie recibida dentro de una placa queda con `handling_unit_id` (§5.2).
- `ReceivingCountRules` cambia el mensaje de `wms.serial.required` («este producto se controla por serie: escanea la serie»).
- Lo recibido suelto genera su `Putaway` como hoy (`PutawayLines`, una línea por variante); lo recibido en placa espera a T4b (T3b D-4).
- Sin cross-dock de series (no-meta).

### 6.2 Movimientos de un paso: `Putaway`, `Replenish`, `Move`, `Exchange`

- `POST …/tasks/{id}/lines/{lineId}/confirm` gana `serials?: string[]`: obligatoria en una variante por serie, con `serials.length == quantity`;
  cada serie en `(dueño, fromLocationId, estado de origen de la línea, suelta)`. El ledger recibe una entrada con esas series.
- `POST …/short` gana `serials?: string[]`: las de `quantityFound` (lo encontrado se mueve como hoy). Lo que falta genera su novedad como hoy y
  **sin `Count`** (`LockCountTargetAsync` devuelve `null` para la serie): la diferencia la corrige el supervisor con el ajuste por serie (§6.7)
  hasta que llegue el conteo por serie (tarjeta B).
- `location-full` no mueve stock: sin cambio.

### 6.3 Asignación

- `OutboundAllocator`: `TrackingPolicy.Serial` elige como `None` (candidatos sin lote). La reserva es por cantidad sobre la clave del bin; la
  serie no se elige al asignar.
- `ValidateShift` acepta la serie (§5.1). `PickCandidateReader` no cambia (sólo stock suelto, `handling_unit_id IS NULL`).
- Un faltante en picking (`Replenish`) se genera como hoy; su confirmación lleva las series (§6.2).

### 6.4 Picking de dos pasos

- `POST …/take` gana `serials?: string[]`: cada serie en el bin de la línea, `Available`, suelta, del dueño. Las series se reparten en orden entre
  las entradas de la toma (una por fila de asignación que viaja).
- `POST …/short` de un `Pick`: `serials` son las de lo encontrado, que va a `HANDLING` como hoy; el resto se suelta y se re-asigna (T6 §5.8).
- **En la mano:** las series de una tarea en `HANDLING` son las filas de `serial_units` en `HANDLING` cuyo movimiento de entrada es un `Pick` con
  documento `("Task", task.Id)` (consulta sobre `IX_stock_movements_tenant_document`). Ninguna otra tarea saca de `HANDLING` lo que esta tomó, así
  que el conjunto es exacto sin tabla nueva.
- `POST …/deliver` **sin cambio de cuerpo**: mueve las series en la mano, repartidas por variante entre las filas que entrega. Si las series en la
  mano no cuadran con `QuantityInHand`, es un defecto (`InvalidOperationException`), no un 422.
- Pedido cancelado con mercancía en la mano (`DeliveryKind = Storage`, T6 §5.9): igual, al bin de destino.

### 6.5 Empaque

- `POST …/pack` gana `serials?: string[]`: cada serie en la estación de la línea, `Available`, **suelta**. Hay que escanearlas porque la estación
  es compartida y lo suelto de varios pedidos se mezcla (D-5). Las series quedan con la placa (`handling_unit_id`).
- `POST …/unpack` gana `serials?: string[]`: cada serie dentro de esa placa.
- `boxes/{id}/close` y `finish`: sin cambio (no mueven stock).
- El faltante de empaque (`PackShort`, T7 §5.4) suelta y genera el `Count` de la estación como hoy; para la serie, sin `Count` (§6.2).

### 6.6 `Stage`, despacho y devolución

- `Stage` (`confirm` de una línea de placa): sin cambio de cuerpo; la placa viaja con sus series (§5.4).
- `POST …/outbound-orders/{id}/dispatch`: sin cambio de cuerpo; cada placa sale con sus series a `CUSTOMER` (§5.4). La serie queda en `CUSTOMER`,
  `Available`, sin placa: es la ubicación virtual de donde una devolución futura la re-recibe (§5.3).
- Cancelación con devolución (T7 §5.9): los `Putaway` de placas viajan solos (§5.4); los de lo suelto en estaciones confirman con series (§6.2).
- Reversar un movimiento (`POST /stock/movements/{id}/reverse`): el movimiento de una serie es de cantidad 1 y su reverso exige que la serie siga en
  el destino original (§5.3); si se movió después, 422 `wms.serial.not_at_location`.

### 6.7 Ajuste manual por serie (sujeto a D-1)

- `AdjustmentLineRequest` gana `serials?: string[]`, obligatoria en una variante por serie con `serials.length == |quantityDelta|`.
- Baja (`quantityDelta < 0`): cada serie en `(ubicación, estado, suelta)` de la línea; al contabilizar, una entrada hacia `ADJUSTMENT` con esas
  series.
- Alta (`quantityDelta > 0`): cada serie desconocida (se registra en `ADJUSTMENT`, `SerialUnit.Register`) o en una ubicación virtual (vuelve a
  entrar desde `ADJUSTMENT`, misma excepción de §5.3 extendida al motivo `Adjustment`). Una serie en una ubicación física es 422
  `wms.serial.already_in_stock`: si está en otro bin, se mueve con un `Move`, no se ajusta.
- La validación corre al proponer (aviso) y al contabilizar (autoridad, en el ledger). El flujo de aprobación no cambia.

## 7. Contrato HTTP (todo bajo `/api/v1/tenants/{tenantId}/wms`)

| Ruta | Permiso | Cambio |
| --- | --- | --- |
| `POST /receipts/{id}/counts` | `wms.receipt.perform` | `RecordReceiptCountRequest` gana `serial?: string` (T3b §7) |
| `GET /receipts/{id}` | `wms.document.read` | `ReceiptKeyDto` gana `serials: string[]` (series netas de la clave; vacío si no es por serie) (T3b §7) |
| `POST /tasks/{id}/lines/{lineId}/confirm` | `wms.document.read` + permiso del tipo | `ConfirmTaskLineRequest` gana `serials?: string[]` |
| `POST /tasks/{id}/lines/{lineId}/short` | igual | `ShortTaskLineRequest` gana `serials?: string[]` (las de lo encontrado) |
| `POST /tasks/{id}/lines/{lineId}/take` | igual | `TakeTaskLineRequest` gana `serials?: string[]` |
| `POST /tasks/{id}/lines/{lineId}/pack` | igual | `PackTaskLineRequest` gana `serials?: string[]` |
| `POST /tasks/{id}/lines/{lineId}/unpack` | igual | `UnpackTaskLineRequest` gana `serials?: string[]` |
| `POST /tasks/{id}/deliver`, `…/count`, `…/location-full`, `…/wrong-item`, `boxes`, `finish` | igual | Sin cambio de cuerpo. `count` y `wrong-item` siguen rechazando la serie (tarjeta B) |
| `GET /tasks/{id}`, `/tasks/mine`, `POST /tasks/next` y toda respuesta `TaskDto` | igual | `TaskLineDto` gana `tracking: "None" \| "Lot" \| "Serial"` y `serialsInHand: string[]` |
| `GET /handling-units/{id}`, `GET /handling-units/by-code` | `wms.document.read` | `HandlingUnitContentDto` gana `serials: string[]` |
| `GET /outbound-orders/{id}` | `wms.document.read` (el de hoy) | `OutboundOrderLineDto` gana `shippedSerials: string[]` |
| `POST /adjustments` | `wms.adjustment.propose` | `AdjustmentLineRequest` gana `serials?: string[]` (D-1); `AdjustmentLineDto` gana `serials: string[]` |
| `GET /serials` | `wms.stock.read` (existe) | **Nueva.** Consulta de series (abajo) |

Todos los campos nuevos van **al final** del record, opcionales en las peticiones y siempre presentes (vacíos, nunca nulos) en las respuestas. Los
enums viajan por nombre. Los campos nuevos cambian el `request_hash` de un reintento en vuelo durante el despliegue: aceptado (precedente T3a §12,
T3b riesgo 5).

**Por qué cada campo de respuesta (BFF, el motivo va en el comentario del DTO):**
- `TaskLineDto.tracking`: la app sabe si debe pedir series sin conocer el perfil de la variante (la recepción ya lo recibe en `InboundDtos.cs:39`).
- `TaskLineDto.serialsInHand`: en un `Pick` la app dibuja qué lleva y lo muestra al entregar; vacío fuera de un `Pick`. Sale de la consulta de §6.4.
- `HandlingUnitContentDto.serials`: la pantalla de empaque, la de despacho y la etiqueta dibujan qué series lleva la caja sin otra lectura.
- `OutboundOrderLineDto.shippedSerials`: la consola muestra qué series salieron con el pedido (garantías), desde los movimientos `Ship` del pedido.
- `ReceiptKeyDto.serials` agrupado por clave (T3b §7): evita mandar 500 filas en una recepción de 500 celulares.

**`GET /serials`**

```
GET /serials?warehouseId=&variantId=&locationId=&handlingUnitId=&serial=&page=1&pageSize=50
→ 200 SerialUnitPageDto { items: SerialUnitDto[], page, pageSize, totalCount }
SerialUnitDto { id, serial, variantId, variantCode, productName, ownerId, locationId, locationCode, locationRole, status,
                handlingUnitId?, handlingUnitCode? }
```

Al menos uno de `variantId`, `locationId`, `handlingUnitId` o `serial` (si no, `validation.failed` con el mapa `errors`); `serial` es igualdad
exacta; `pageSize` hasta 200. `locationRole` permite a la consola decir «despachada» (`Customer`) o «dada de baja» (`Adjustment`) sin conocer las
ubicaciones virtuales. La historia de una serie ya existe: `GET /stock/movements?serial=`.

**Códigos de error**

Existentes que se reusan: `wms.serial.required` (cambia el mensaje), `wms.lot.not_allowed`, `wms.receipt.count_negative`, `wms.task.*` de hoy,
`concurrency.conflict`, `validation.failed`.

| Código | HTTP | Cuándo | Origen |
| --- | --- | --- | --- |
| `wms.receipt.serial_duplicate` | 422 | La serie ya está contada en esa recepción | T3b §7 (nuevo en el código) |
| `wms.serial.not_allowed` | 422 | Series en una variante que no es por serie | T3b §7 (nuevo en el código) |
| `wms.serial.already_in_stock` | 422 | Recepción o alta de una serie que está en una ubicación física; también el `23505` de `IX_serial_units_variant_serial` | T3b §7 (nuevo en el código) |
| `wms.serial.unknown` | 422 | La serie no existe para esa variante en el tenant (fuera de recepción y alta) | **nuevo** |
| `wms.serial.not_at_location` | 422 | La serie existe pero no está en el origen (ubicación, estado, placa o dueño); también el reverso de un movimiento cuya serie ya se movió | **nuevo** |
| `wms.serial.count_mismatch` | 422 | El número de series no es la cantidad | **nuevo** |
| `wms.serial.duplicate` | 422 | La misma serie dos veces en la petición o en el lote | **nuevo** |

Todos son `WmsDomainException` (o una subclase con la extensión `serials`, D-6) → 422 en `ApiExceptionHandler`, sin status armado a mano. **Sin
permisos nuevos.**

## 8. Migración (sólo aditiva: el `Up` no borra datos)

Una migración `AddSerialTracking`:

- `serial_units`: `handling_unit_id uuid NULL` con `FK_serial_units_handling_unit` RESTRICT; índice `IX_serial_units_key (tenant_id,
  current_location_id, variant_id, status, handling_unit_id)` para la verificación, la expansión y la consulta. La columna nace nula; la tabla
  no tiene filas hoy (no hay fábrica), así que no hay relleno.
- `receipt_counts` (T3b §8): `serial varchar(128) NULL`; `CK_receipt_counts_serial (serial IS NULL OR delta IN (1, -1))`; índice no único
  `(tenant_id, receipt_id, variant_id, serial) WHERE serial IS NOT NULL`.
- Sin `UPDATE`, `DELETE`, `TRUNCATE`, columnas quitadas ni conversiones. El `Down` quita lo agregado.
- Sin valores nuevos en `CK_incidents_type`, `CK_tasks_type` ni `MovementReason` (que se guarda por nombre sin `CHECK`).

## 9. Capas, aislamiento, auditoría e idempotencia

- **Capas:** `SerialUnit.Register`/`MoveTo` y las reglas en Domain (`LedgerEntryRules`); resolución de textos y armado de entradas en Application
  (`ISerialUnitRepository` nuevo en `Application/Inventory`); bloqueo, verificación, expansión y traducción del `23505` en Infrastructure
  (`InventoryLedger`, `WmsUnitOfWork`). Sin referencias nuevas entre módulos: `WmsLayerTests` no cambia.
- **Tenant:** toda consulta de series filtra por `tenant_id`; las rutas con id (tarea, placa, pedido, recepción) conservan su 403 de hoy, nunca
  404.
- **Auditoría y outbox:** los movimientos del ledger son el rastro de cada serie y se escriben en la misma transacción; los eventos de
  auditoría de cada acción (`wms.outbound.dispatched`, recepción, ajuste) no cambian. Sin eventos nuevos.
- **IK:** las rutas del operario ya son IK (`IIdempotentRequest`) y el despacho SK; la respuesta guardada no cambia de forma.
- **Sin `TaskEventKind` nuevo:** la toma, el empaque y la entrega siguen registrando sus hechos de hoy (`LineTaken`, `LineConfirmed`,
  `LineUnpacked`…) con cantidad; las series están en los movimientos.

## 10. Despliegue

- **Pods viejos:** no conocen `serial_units.handling_unit_id`. Mientras convivan, un pod viejo no genera series (su asignación devuelve `[]` y su
  recepción responde 422), pero sí podría **reversar** un movimiento de serie creado por un pod nuevo y dejar la serie con la placa vieja. Con la
  recepción encendida en algún tenant se despliega **con corte** (`Recreate` o cero réplicas), como T3b, T6 y T7 (D-7).
- **App vieja:** no manda `serials`; en una variante por serie recibe 422 `wms.serial.required`, que es honesto. La app nueva lee
  `TaskLineDto.tracking`.
- **Enums por nombre:** no se agrega ninguno; `tracking` reusa los nombres de `TrackingPolicy`.
- **Orden con T4b:** si T4b se mergea antes, su movimiento de placa entera ya funciona con series en cuanto llegue §5.4; si se mergea después, no
  tiene que filtrar las variantes por serie. Lo que T4b no debe hacer es armar entradas sueltas por serie.

## 11. Dependencias y riesgos

1. **T4b sin aprobar (D-1 de T4b).** Con la opción C (desarmar al llegar), las series de una placa llegan sueltas al bin y se asignan como todo.
   Con la opción A (placa intacta en el bin), quedan en una placa que la asignación no ve (`handling_unit_id IS NULL`), como cualquier mercancía
   de esa placa: no es un problema propio de la serie.
2. **Faltantes sin conteo.** Hasta la tarjeta B, una diferencia en una variante por serie se corrige sólo con el ajuste por serie (§6.7). Sin
   §6.7 (si D-1 lo saca), quedaría stock fantasma hasta B.
3. **El núcleo del ledger.** La expansión (§5.4) y el bloqueo (§5.3) corren en cada lote; un error ahí afecta a todo el WMS. Mitigación: la
   expansión sólo actúa con una variante por serie y `From` en placa; el bloqueo sólo con series en el lote (costo cero para el resto), y las
   pruebas de R1 cubren lotes sin series.
4. **Reparto de series entre entradas que llevan reservas.** Una entrada por fila (§5.1); si alguien arma una por serie con la misma fila, la
   partición de `MoveCarriedReservations` se rompe. Mitigación: `EnsureTracking` rechaza dos entradas que llevan la misma fila en un lote
   (`InvalidOperationException`, defecto).
5. **`request_hash`** de los cuerpos con campos nuevos (§7).

## 12. Rebanadas verticales (TDD: RED antes que GREEN, con evidencia literal)

Cada rebanada termina con sus pruebas filtradas por nombre y su commit; el gate lo corre la sesión que cierra la rama. RED por compilación se
evidencia con el build.

**Bloque 1 — núcleo y entrada**

- **R1. Ledger por serie y candado.** `LedgerEntry.SerialUnitIds`, un movimiento por serie, `SerialUnit.Register`, `serial_units.handling_unit_id`,
  bloqueo por id, verificación del origen, re-entrada, expansión de placa entera, `ValidateShift` con serie, `23505` traducido, migración.
  Pruebas: unitarias de `LedgerEntryRules` (cantidad ≠ series, repetida, serie en variante sin serie, sin series fuera de placa); integración
  `SerialMovesOnlyFromWhereItIs`, `TwoBatchesWithTheSameSerialSerialize`, `WholePlacaMovesItsSerialsWithoutScanning`,
  `PartialPlacaWithoutSerialsIsRejected`, `ReturnedSerialReentersByReceipt`, `BatchWithoutSerialsTakesNoSerialLock` (sin regresión).
- **R2. Recepción con serie** (T3b R4–R5). Pruebas de T3b §9 R4–R5 más `SerialReceivedInPlacaKnowsItsPlaca`.
- **R3. Movimientos de un paso con serie.** `serials` en `confirm` y `short`, resolución de textos, extensión `serials`, `TaskLineDto.tracking`.
  Pruebas: `PutawayOfSerialsMovesEachSerial`, `UnknownSerialIs422WithTheSerial`, `SerialFromAnotherBinIsNotAtLocation`, `ReplenishCarriesSerials`.

**Bloque 2 — salida**

- **R4. Asignación y picking.** Alocador, `take`/`short` con series, entrega de lo que hay en la mano, `serialsInHand`. Pruebas:
  `SerialVariantIsAllocatedFromLooseStock`, `TakeMovesTheScannedSerialsToHandling`, `DeliverMovesExactlyTheSerialsInHand`,
  `TwoPicksInHandlingKeepTheirOwnSerials`, `CancelledOrderDeliversSerialsToStorage`.
- **R5. Empaque, `Stage` y despacho.** `pack`/`unpack` con series, `HandlingUnitContentDto.serials`, `Stage` y despacho por expansión,
  `shippedSerials`, devolución de un pedido cancelado. Pruebas: `PackPutsTheScannedSerialsInThePlaca`, `UnpackRequiresSerialsFromThatPlaca`,
  `StageMovesThePlacaWithItsSerials`, `DispatchSendsEverySerialToCustomer`, `ShippedSerialsAppearOnTheOrder`.

**Bloque 3 — control y lectura**

- **R6. Ajuste por serie y consulta.** `AdjustmentLineRequest.serials` (D-1), `GET /serials`, regla en `.claude/rules/wms.md` (orden de bloqueos con
  series, expansión, una entrada por fila). Pruebas: `WriteOffSerialMovesItToAdjustment`, `AddUnknownSerialRegistersIt`,
  `AddSerialInStockIsRejected`, `SerialsQueryRequiresAFilter`, `SerialsQueryIsTenantScoped`.

## 13. Decisiones pendientes del owner

1. **D-1. Partir el alcance en dos tarjetas.** Recomiendo **esta tarjeta = recepción, movimientos de un paso, asignación, picking, empaque,
   `Stage`, despacho, candado, ajuste manual por serie y consulta (R1–R6)**, y una tarjeta B «[backend] WMS: conteo por serie» con el `Count` y el
   conteo ciego del muelle por serie, `wrong-item` con serie, cross-dock por serie y carga inicial por serie. Por qué: el conteo por serie es su
   propio diseño (comparar series esperadas contra escaneadas, proponer bajas y reubicaciones) y sumarlo dobla una rama que ya toca el núcleo del
   ledger; el ajuste por serie (§6.7) es lo mínimo para que esta tarjeta no deje stock fantasma tras un faltante. Alternativa: todo en una tarjeta
   (4 bloques), o esta sin el ajuste y desplegada a `main` sólo junto con B.
2. **D-2. `serial_units` gana `handling_unit_id`** (revierte T3b D-9). Recomiendo **sí**: sin ella el ledger no puede verificar que una serie está
   en la placa de la que sale ni mover una placa entera sin que el operario reescanee todo. Alternativa: deducir la placa del último movimiento de
   cada serie (una consulta por lote sobre la tabla particionada de movimientos, y otra fuente de verdad).
3. **D-3. La placa entera viaja con sus series sin escanear, y lo resuelve el ledger.** Recomiendo **sí, en el ledger** (§5.4): `Stage`,
   despacho, devolución y T4b funcionan sin código propio y ningún camino nuevo de placa puede olvidarlo. Alternativa: que cada camino arme sus
   series (cuatro sitios hoy, más los que vengan), con el riesgo de que uno se olvide y deje un pedido trabado con 422.
4. **D-4. La serie se escanea al tomar del bin (`take`), no al empacar ni al despachar.** Recomiendo **en la toma**: el ledger sabe desde el
   primer movimiento qué serie salió de qué bin, y una serie equivocada se detecta frente al bin. Alternativa: picking por cantidad y serie al
   empacar, que exige aceptar movimientos sueltos sin serie (rompe la regla de hoy, `LedgerEntryRules.cs:112-113`) y deja series sin ubicación
   mientras están en `HANDLING`.
5. **D-5. Al empacar se vuelve a escanear cada serie.** Recomiendo **sí**: la estación es compartida y lo suelto de varios pedidos se mezcla; el
   escaneo es además la verificación del empaque. Alternativa: deducir las series de lo que entregó el `Pick` del pedido, que no distingue dos
   pedidos con la misma variante en la misma estación.
6. **D-6. Los 422 de serie llevan la extensión `serials: string[]`.** Recomiendo **sí**: con 20 escaneos, la app necesita saber cuál falló sin
   leer el mensaje. Precedente: `quantityInHand` de `TaskStockInHandException`. Alternativa: sólo el texto del mensaje.
7. **D-7. Despliegue con corte** si algún tenant tiene la recepción encendida (§10). Recomiendo **sí**, como T3b, T6 y T7.
8. **D-8. Re-entrada de una serie devuelta.** Recomiendo **que una serie en una ubicación virtual pueda volver a entrar por una recepción (o un
   alta manual) y tome el dueño del documento** (§5.3). Alternativa: rechazarla si el dueño cambia, que obliga a un ajuste para cada devolución de
   un cliente de otro dueño.

## 14. Lo que no pude verificar

- Que una línea de pedido por serie recorra la demanda (`IDemandReservations`, `document_stock_states`) igual que una de lote, que hoy sí se
  asigna (`OutboundAllocator.cs:178`). El plan lo comprueba con una prueba de liberación y asignación de una variante por serie antes de R4.
- Si el perfil de la variante impide hoy `Tracking = Serial` con `TracksExpiry = true` o con `BaseUomPrecision > 0`. Si no, R1 agrega la regla al
  perfil (`PUT /variant-profiles/{variantId}`, 422 con el mapa `errors`), porque una serie no tiene lote ni fracción.

## 15. Al criterio del constructor

Nombres de índices, FKs y records; tope de series por petición; forma exacta de la consulta de «en la mano»; texto de los mensajes en español
colombiano, tuteando.
