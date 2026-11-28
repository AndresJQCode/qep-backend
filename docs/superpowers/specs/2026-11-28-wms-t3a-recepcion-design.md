# WMS T3a: recepción contra la orden de compra

Fecha: 2026-11-28. Repo: `qep-backend`. Tarjeta: https://trello.com/c/3Ft6shos. Estado: **aprobada por el owner el 2026-11-28**, con la revisión de Fable (§12), que manda sobre lo anterior.

Fuentes: diseño del WMS `docs/superpowers/specs/2026-11-26-wms-tareas-y-operaciones-design.md` (§7.1, §8, §9.1, §13.1 O-1),
inventario básico `docs/superpowers/specs/2026-11-27-inventario-basico-design.md` (§5.7), spec de recepción del frontend
`qep-frontend/docs/superpowers/specs/2026-10-31-wms-recepcion-design.md` (lectura; su §3 se equivoca: el código de barras es único
por tenant, no por producto). Ante discrepancia gana el código.

## 1. Intención

Que la mercancía de una orden de compra entre al WMS contándola en el muelle desde el celular, con varios operarios a la vez, en vez
del «Recibir» manual de Compras que suma de una sola vez y sin contar. Lo esperado queda en el muelle como `Received`; lo de más, lo
dañado o lo que no venía, en cuarentena con su novedad para que el supervisor decida. Al cerrar el documento, Compras marca la orden
`Received` sola (O-1, owner 2026-11-26).

## 2. Metas, no-metas, anti-metas

**Metas**
- Ver las órdenes recibibles, abrir su documento de entrada en una bodega, contar por deltas desde varios celulares, confirmar,
  descartar y cerrar.
- Lo confirmado entra al ledger: lo esperado `SUPPLIER → (REC, Received)`, lo de más o no esperado `SUPPLIER → (REC, Quarantine)`,
  lo dañado `SUPPLIER → (REC, Damaged)`.
- Novedades de recepción sobre el modelo de T2, con su resolución por el supervisor.
- `expected` del resumen de stock deja de ser 0.
- Al cerrar el documento, Compras marca la orden `Received` con `origin = WmsReceipt`, sin doble conteo con el inventario básico.
- Un ajuste por tenant, «recibe con el WMS», que bloquea el «Recibir» manual.

**No-metas (decisiones del owner, 2026-11-28)**
- **T3 sale apagado.** El ajuste existe pero no hay ruta para encenderlo: llega con T4 (almacenamiento dirigido). Sin T4, lo recibido
  se quedaría en el muelle mientras las ventas descuentan de la ubicación general.
- **El ajuste es por tenant**, no por bodega.
- Cajas y palets con etiqueta (`HandlingUnit`, D-12): **T3b**.
- Tareas `Putaway`: **T4** (ver §6.6). Mercancía de otro dueño (`WRONG_OWNER`, 3PL), cross-docking (T8), traslados entre bodegas.
- Vida útil mínima al recibir: no existe en el perfil.

**Anti-metas**
- Que una orden sume stock dos veces (WMS más «Recibir» manual, o dos confirmaciones del mismo conteo).
- Que un conteo sin conexión se pierda o se aplique dos veces.
- Recibir «B como A»: nunca se cambia la variante de lo escaneado.

## 3. Lo que existe hoy (verificado en `develop`, `f38236bc1`)

- **Compras.** `PurchaseOrderStatus { Draft, Sent, Confirmed, Received, Cancelled }`. `PurchaseOrder.Receive(memberId, now)` sólo desde
  `Confirmed` (`AllowedActions`, también en órdenes vinculadas al mayorista). El manual es `POST /purchases/orders/{orderId}/receive`
  (`purchases.order.manage`, `TransitionPurchaseOrderHandler`), que publica `purchases.order.received.v1` con
  `origin = Manual`. Ya existen `PurchaseOrderEventOrigins.WmsReceipt` y el payload con líneas confirmadas. Líneas:
  `VariantId?`, `Quantity?`, `ConfirmedQuantity?`. Patrón de consumidor: `WholesaleOrderEventsProcessor` + `PurchasesInbox`.
- **WMS.** `StockStatus { Available, Received, Quarantine, Blocked, Damaged, InTransit }`; `MovementReason` incluye `Receipt`,
  `ReturnToSupplier`, `WriteOff`, `StatusChange`. La bodega trae `ReceivingZoneId` y `ReceivingDockId` (se buscan por id, no por
  código, G-11) y la virtual `SUPPLIER` (admite negativo). Idempotencia: `IdempotencyKeyFilter` (IK por header, SK por servidor con
  `ServerIdempotencyKeys.For`), `IOperationReceipts`, `TryLockDocumentAsync`. Lotes: `Lot.Create` (como `ProposeAdjustment`),
  `VariantLogisticsProfile.Tracking { None, Lot, Serial }` y `TracksExpiry`. Permisos ya declarados sin uso: `wms.receipt.perform`,
  `wms.purchase_order.manage`; en uso: `wms.discrepancy.resolve`, `wms.document.read`.
- **Novedades (T2).** `IncidentType { ShortMove, LocationMismatch, UnreadableLabel, CountVariance, SyncConflict }`,
  `IncidentResolution { Accept, AcceptIntoStock }`, `IncidentCatalog`, `Incident.Report(...)`, rutas `/incidents` (lista, ficha,
  crear, `review`, `resolve`, `reject`).
- **Tareas.** `WarehouseTaskType { Move, Count }`: no hay `Putaway`.
- **Resumen.** `StockSummaryDto.Expected` está fijo en `0m` (`GetStockSummary.cs:24`); `StockTotalsDto` y `StockRowDto` no lo tienen.
- **Inventario básico.** `DocumentStockStatus.ReceivedByWms` está reservado. El consumidor ya ignora `received` con origen
  `WmsReceipt`. **No existe** la regla de §5.7 del inventario básico («apartar un `received` Manual si la orden tiene documento de
  recepción»): la construye este corte.
- **Ajustes por tenant en el WMS:** no hay. Patrón de otros módulos: una fila por tenant con `Version`
  (`ServiceContractsSettings`, `SchedulingSettings`).

## 4. Enfoques

- **A (elegido): recepción en el WMS, Compras se entera por evento.** El WMS lee la orden por un puerto de lectura (adaptador en
  Bootstrapper), lleva su documento y su conteo, y al cerrar publica `wms.inbound.closed.v1`; un consumidor en Compras marca
  `Received`. Respeta los límites que verifican las pruebas de arquitectura y una falla de Compras no deshace la recepción.
- **B: el WMS llama a Compras en la misma petición.** Descartado: cruza módulos que no comparten base ni transacción.
- **C: orden de compra propia del WMS.** Descartado en DA-03: duplicaría el maestro de compras.

## 5. Modelo

### 5.1 Ajuste por tenant

`WmsSettings` (tabla `wms.settings`, clave `tenant_id`, `version`): `receiving_enabled bool` (falso por defecto; sin fila = falso).
**T3a no expone ruta para cambiarlo.** T4 trae `PUT /wms/settings` con el permiso `wms.warehouse.manage`, que no puede apagar la
recepción mientras haya documentos de entrada abiertos (decisión del owner, 2026-11-28). Las pruebas lo encienden escribiendo la fila. El puerto de Compras lo lee (§5.6).

### 5.2 `InboundDocument` (área `Inbound`)

La foto de la orden de compra en una bodega, creada al abrirla por primera vez.

- `id`, `tenant_id`, `owner_id` (`Self`), `warehouse_id`, `source_type` (`PurchaseOrder`), `source_id`, `source_number`,
  `supplier_name`, `status Open | Closed`, `opened_by`, `opened_at`, `closed_by`, `closed_at`, `version`.
- Líneas: `source_line_id`, `variant_id?`, `code`, `name`, `expected_qty`, `received_qty` (sólo lo que entró `Received`),
  `quarantined_qty`, `damaged_qty`, `position`.
- `expected_qty = ConfirmedQuantity ?? Quantity` de Compras al abrir. Una línea **sin variante** se copia con `variant_id` nulo y no
  se puede contar (`wms.inbound.line_without_variant`): lo que llegue de ella entra como «no esperado» (§6.3).
- **Un documento abierto por orden de compra**, en cualquier bodega del tenant (índice único parcial
  `(tenant_id, source_type, source_id) WHERE status = 'Open'`). Abrir otra vez devuelve el abierto. Reabrir uno cerrado: no.
- Recibible = orden `Confirmed` en Compras, tenant con el módulo `wms`, sin documento `Closed` para esa orden. Una orden `Received`
  o `Cancelled` no se abre (422 `wms.inbound.source_not_receivable`); si se cancela con el documento abierto, lo recibido se queda,
  los conteos nuevos y las confirmaciones dan ese mismo 422, y cerrar sigue permitido.

### 5.3 `Receipt` (la sesión de conteo)

- `id`, `inbound_document_id`, `status Counting | Confirmed | Discarded`, `started_by`, `started_at`, `confirmed_by`,
  `confirmed_at`, `version`. **A lo sumo una `Counting` por documento** (índice único parcial). Un documento admite varias
  recepciones confirmadas en el tiempo (llegadas parciales).
- Conteos (`receipt_counts`, sólo inserción): `id`, `receipt_id`, `variant_id`, `source_line_id?` (nulo si no está en la orden),
  `lot_code?`, `expires_on?`, `condition Good | Damaged`, `delta` (positivo o negativo, distinto de 0), `raw_code?`,
  `photo_file_ids` (hasta 5, sólo `Damaged`), `counted_by`, `device_id?`, `counted_at` (del celular, acotado a la ventana del ledger),
  `operation_key` (la IK).
- La cantidad contada de una clave `(variante, línea, lote, vencimiento, condición)` es la suma de sus deltas; una suma negativa
  se rechaza (422 `wms.receipt.count_negative`). Dos operarios que cuentan la misma línea suman.
- Nada toca el ledger hasta confirmar.

### 5.4 Novedades de recepción (amplía T2)

Tipos nuevos en `IncidentType` (agregados al final; el catálogo vive en código):

| Tipo | Nace | Stock mientras está abierta | Resoluciones |
| --- | --- | --- | --- |
| `OverReceipt` | Al confirmar, lo contado `Good` por encima de lo que falta de la línea (tolerancia 0 %, DA-19) | `(REC, Quarantine)` | `AcceptIntoStock` (pasa a `(REC, Received)` y suma `received_qty`), `ReturnToSupplier` (`→ SUPPLIER`) |
| `UnexpectedItem` | Al confirmar, lo contado de una variante que no está en la orden (o de una línea sin variante) | `(REC, Quarantine)` | `AcceptIntoStock` (pasa a `(REC, Received)`, sin línea), `ReturnToSupplier` |
| `DamagedOnReceipt` | Al confirmar, lo contado `Damaged` (con fotos) | `(REC, Damaged)` | `ReturnToSupplier`, `WriteOff` (`→ ADJUSTMENT`, motivo `WriteOff`), `Accept` (queda dañado en el muelle; T4 lo reubica) |
| `ShortReceipt` | Al cerrar el documento, por línea con `received_qty < expected_qty` | Ninguno | Nace `Resolved` con `Accept` del sistema (informativa, alimenta el reporte por proveedor) |
| `LotMissing` | Al contar una variante con lote o vencimiento sin poder darlos: «No sé el lote» | Ninguno | `CompleteLot` (cuerpo con `lotCode` y `expiresOn`): asienta esa cantidad con ese lote (§6.4) |
| `LateCount` | Un conteo que llega con la recepción ya `Confirmed` o `Discarded` | Ninguno | `AcceptIntoStock` (se aplica como una confirmación de esa sola línea, §6.5), `Reject` |
| `UnreadableLabel` (existe) | El operario eligió la variante a mano | — | `Accept` (como hoy) |

- `IncidentResolution` gana `ReturnToSupplier`, `WriteOff`, `CompleteLot`. `Reject` ya existe como acción (`/reject`); el catálogo
  amplía `CanBeRejected` a `LateCount`.
- Todas guardan `inbound_document_id` y `receipt_id` en su sujeto y la cantidad en `actual_qty` (`expected_qty` = lo que faltaba).
- Las reglas de T2 siguen: nadie resuelve su propia novedad (`wms.incident.self_resolution`), `version` en `resolve`, candado de
  documento al resolver, auditoría.

### 5.5 Eventos

- **Publica el WMS** `wms.inbound.closed.v1 { tenantId, inboundDocumentId, purchaseOrderId, warehouseId, closedAt, closedBy,
  closedWithShortfall, lines: [{ sourceLineId, expectedQty, receivedQty }] }` al cerrar el documento. (El diseño general nombraba `wms.receipt.confirmed.v1` por cada
  confirmación; T3a sólo necesita el cierre, y Compras no tiene recepción parcial.)
- **Consume Compras** `wms.inbound.closed.v1`: si la orden está `Confirmed`, llama a `Receive` con el sistema como actor
  (`memberId = Guid.Empty`) y publica `purchases.order.received.v1` con `origin = WmsReceipt`. Si ya está `Received` o `Cancelled`,
  no hace nada y lo deja en el log. Idempotente por mensaje (inbox de Compras).
- El inventario básico ya ignora `origin = WmsReceipt`: el stock lo puso la confirmación del WMS.
- **Trampa conocida:** `purchases.order.received.v1` arma sus líneas con `ConfirmedQuantity` (`PurchaseOrderReceivedEvent.From`), no
  con lo recibido. Con `origin = WmsReceipt` la verdad de lo recibido es el `InboundDocument`; el comentario del record lo dice, para
  que un consumidor futuro no lo tome como cantidad recibida.
- **Queda para después (decisiones pendientes del owner):** `received_quantity` en la línea de la orden, estado `PartiallyReceived`,
  backorder automático, tolerancia configurable por tenant y avisarle al mayorista del faltante en órdenes vinculadas.

### 5.6 Contra el doble conteo con el inventario básico

1. **Compras, «Recibir» manual:** si `receiving_enabled` está encendido para el tenant, 422 `purchases.order.receive_by_wms`. Puerto
   nuevo de Compras `IReceivingModeReader.IsReceivingEnabledAsync(tenantId)`, adaptador en Bootstrapper que lee `wms.settings` por
   nombre de columna (regla `sql-entre-modulos`). Sin el módulo `wms`, falso.
2. **WMS, consumidor del inventario básico (revisión de Fable, B4):** un `received` con origen `Manual` se aparta **sólo si la fila
   de la orden ya está `ReceivedByWms`**, que es lo que `DocumentStockMachine` ya hace (`(None, PurchaseReceived) when IsManual`); no
   se mira si existe documento. Así un manual que llegó con el documento abierto pero sin confirmar sí suma.
3. **WMS, abrir y confirmar:** si la fila de la orden en `document_stock_states` está `Received` (la sumó el inventario básico), 422
   `wms.inbound.already_received`, al abrir y también al confirmar. `confirm` toma el candado del aplicador
   `inventory-document:PurchaseOrder:{id}` (después del candado del documento y antes de los saldos), relee la fila, y al confirmar
   la primera recepción la pasa a `ReceivedByWms` (la crea si no existe).

## 6. Flujos

### 6.1 Abrir

`POST …/wms/inbound-documents { sourceType: "PurchaseOrder", sourceId, warehouseId }` (IK). Valida tenant y permiso, bodega activa,
orden recibible (§5.2), no `already_received` (§5.6). Crea el documento o devuelve el abierto (aunque sea de otra bodega: la
respuesta trae su `warehouseId` y la pantalla lo muestra).
Una bodega inactiva responde 422 `wms.warehouse.inactive` (decisión del owner, 2026-11-28); una que no existe sigue siendo 404 `wms.warehouse.not_found`.

### 6.2 Contar

`POST …/inbound-documents/{id}/receipts` (IK) arranca la recepción `Counting` o
devuelve la que ya está. `POST …/receipts/{id}/counts` (IK, uno por escaneo o por cantidad tecleada):
`{ variantId, sourceLineId?, delta, lotCode?, expiresOn?, condition, photoFileIds?, rawCode?, deviceId?, countedAt, unreadableLabel?, lotUnknown? }`.

- Variante desconocida: 422 `wms.profile.variant_unknown`. Servicio: 422 `wms.inbound.not_physical`.
- Variante con lote o vencimiento: exige `lotCode` / `expiresOn` (`wms.lot.required`), salvo `lotUnknown = true`, que no suma al
  conteo y crea `LotMissing` con la cantidad. Serial: 422 `wms.serial.required` (no hay captura de series en T3a).
- `unreadableLabel = true` crea `UnreadableLabel` informativa además del conteo.
- Recepción ya `Confirmed`/`Discarded`: el conteo se guarda aparte y crea `LateCount` (200, no 409: el celular sin señal no debe
  reintentar para siempre).
- Fotos: hasta 5, por Storage, con las reglas de evidencia de T2 (`wms.incident.evidence_invalid`).

### 6.3 Confirmar

`POST …/receipts/{id}/confirm { version }` (SK, exige conexión), con candado del documento. En una transacción:

1. Suma los conteos por clave. Por línea de la orden: lo `Good` hasta lo que falta (`expected_qty − received_qty`; lo que está en
   cuarentena no cuenta como recibido) entra `Received`; el resto `Good`, `Quarantine` con `OverReceipt`. Lo que no tiene línea,
   `Quarantine` con `UnexpectedItem`. Lo `Damaged`, `Damaged` con `DamagedOnReceipt`.
2. Crea los lotes que falten (`Lot.Create`, dueño `Self`).
3. Asienta en el ledger un lote de movimientos desde `SUPPLIER` a la ubicación `ReceivingDockId` de la bodega del documento, motivo
   `Receipt`, `LedgerDocument` de tipo `InboundDocument` (nuevo en `InventoryDocumentTypes`), clave de idempotencia la SK.
4. Suma `received_qty`, `quarantined_qty`, `damaged_qty`; crea las novedades; pasa la fila de la orden a `ReceivedByWms`.
5. Recepción `Confirmed`. Recepción sin conteos: 422 `wms.receipt.empty`.

### 6.4 `LotMissing`

`resolve { version, resolution: "CompleteLot", lotCode, expiresOn? }`: crea el lote si falta y asienta `SUPPLIER → (REC, Received |
Quarantine)` con la misma regla del paso 1 de §6.3 para esa cantidad, como movimiento propio del documento. El cuerpo de `resolve`
gana `lotCode` y `expiresOn` opcionales (T2, decisión 19, los había dejado fuera).

### 6.5 `LateCount`

`AcceptIntoStock` aplica ese conteo con la regla de §6.3 (puede generar a su vez `OverReceipt`/`DamagedOnReceipt`). `Reject` no
mueve nada. Si el documento ya está `Closed`, sólo se puede rechazar.

### 6.6 Sin tareas `Putaway` en T3a

El diseño general generaba las tareas al confirmar. `Putaway` no existe como tipo de tarea, y T3 sale apagado hasta T4, así que
**no hay recepciones confirmadas en producción antes de T4**. T4 agrega el tipo y su generación en la confirmación. (Decisión del
agente; cambia lo que se le propuso al owner el 2026-11-28, que incluía generar las tareas.)

### 6.7 Descartar y cerrar

- `POST …/receipts/{id}/discard { version }`: la recepción `Counting` pasa a `Discarded`; sus conteos quedan para la historia.
- `POST …/inbound-documents/{id}/close { version, acceptShortfall }` (SK). **Decisión del owner, 2026-11-28 (recomendación de
  Fable):** cerrar con faltantes se permite como decisión explícita; la orden pasa a `Received` y lo que falte se pide en una orden
  de compra nueva, a mano.
  - Exige no tener recepción `Counting` (422 `wms.inbound.receipt_in_progress`). Las novedades abiertas no bloquean.
  - Sin nada recibido (`received_qty`, `quarantined_qty` y `damaged_qty` en 0 en todas las líneas): 422
    `wms.inbound.nothing_received`. Esa orden se cancela en Compras.
  - Con líneas cortas y `acceptShortfall = false`: 422 `wms.inbound.shortfall_not_acknowledged`, con las líneas y su faltante en
    el cuerpo del problema.
  - Crea un `ShortReceipt` por línea corta (`Resolved`, informativo, con esperado, recibido y faltante; tolerancia 0 %, DA-19),
    pasa el documento a `Closed` y publica `wms.inbound.closed.v1`.
  - Lo que llegue después se recibe contra una orden nueva: el documento no se reabre y un `LateCount` sólo se rechaza (§6.5).

## 7. Contrato HTTP nuevo (todo bajo `/api/v1/tenants/{tenantId}/wms`)

| Ruta | Permiso | Notas |
| --- | --- | --- |
| `GET /inbound/receivable-orders?search&page` | `wms.receipt.perform` | Órdenes recibibles con proveedor, número, líneas y si ya tienen documento abierto |
| `POST /inbound-documents` | `wms.receipt.perform` | IK |
| `GET /inbound-documents?status&warehouseId&page`, `GET /inbound-documents/{id}` | `wms.document.read` | La ficha trae líneas con esperado, recibido, en cuarentena, dañado, contado en la recepción en curso (suma de deltas por línea) y faltante; y las recepciones |
| `POST /inbound-documents/{id}/receipts` | `wms.receipt.perform` | IK; devuelve la `Counting` si existe |
| `GET /receipts/{id}` | `wms.document.read` | Conteos sumados por clave y los deltas de cada operario |
| `POST /receipts/{id}/counts` | `wms.receipt.perform` | IK |
| `POST /receipts/{id}/confirm` | `wms.receipt.perform` | SK, `{ version }` |
| `POST /receipts/{id}/discard` | `wms.receipt.perform` | `{ version }` |
| `POST /inbound-documents/{id}/close` | `wms.discrepancy.resolve` | SK, `{ version, acceptShortfall }`: cerrar con faltantes es decisión del supervisor |

Más: `resolve` de `/incidents/{id}` gana `lotCode?` y `expiresOn?`; `StockSummaryDto.expected` deja de ser 0 (la regla de §10b.12, por bodega y variante);
`StockTotalsDto` y `StockRowDto` no cambian. En Compras, el 422 nuevo `purchases.order.receive_by_wms`.

Códigos nuevos: `wms.inbound.source_not_receivable`, `wms.inbound.already_received`, `wms.inbound.line_without_variant`,
`wms.inbound.not_physical`, `wms.inbound.receipt_in_progress`, `wms.inbound.nothing_received`,
`wms.inbound.shortfall_not_acknowledged`, `wms.inbound.not_found` (404), `wms.receipt.not_found` (404),
`wms.receipt.empty`, `wms.receipt.count_negative`, `wms.receipt.not_counting`, `wms.warehouse.inactive` (422, al abrir un documento),
`purchases.order.receive_by_wms`. Reusados:
`wms.lot.required`, `wms.serial.required`, `wms.profile.variant_unknown`, `wms.incident.evidence_invalid`, `concurrency.conflict`.

Las respuestas son BFF: la ficha del documento trae todo lo que la pantalla A2 dibuja en una llamada (líneas completas, incluso las
de cero; los enums por nombre).

## 8. Restricciones

- Capas y áreas del dominio verificadas por `WmsLayerTests`: el área `Inbound` ya está declarada (`WmsLayerTests.cs:122`) y esa
  prueba no cambia. Lo que sí necesita autorización del owner antes del merge son las referencias nuevas entre módulos (puerto de
  Compras hacia el WMS y consumidor del evento) y el cambio de `allowedActions` de Compras (§12, I10).
- Doble capa de tenant (403, nunca 404) y revalidación en el handler. Cada permiso con su política en `AddAuthorization`.
- Migraciones sólo aditivas (expand), con los CHECK de enum ampliados como en T2 y compatibilidad hacia adelante en lecturas.
- Una falla de Compras al consumir el cierre no deshace nada en el WMS.
- Auditoría en la misma transacción: `wms.inbound.opened`, `wms.receipt.confirmed`, `wms.receipt.discarded`, `wms.inbound.closed`.

## 9. Pruebas

TDD. Unitarias: reparto de §6.3 (esperado, de más, sin línea, dañado, lote), suma de deltas y negativo, catálogo de novedades
nuevas. Integración: abrir dos veces y desde dos bodegas; contar desde dos «celulares» con IK repetida; confirmar dos veces (SK);
confirmar con la orden cancelada; conteo tardío; `LotMissing` completado; cerrar con faltantes y el evento; consumidor de Compras
(`Confirmed`, ya `Received`, `Cancelled`, mensaje repetido); el manual con el ajuste encendido; el `received` Manual apartado
(§5.6.2); `already_received`; `expected` del resumen; 403 de otro tenant en cada ruta.

## 10. Decisiones del agente (por confirmar)

1. Evento único al cerrar (`wms.inbound.closed.v1`) en vez de uno por confirmación (§5.5).
2. Sin `Putaway` en T3a (§6.6).
3. El ajuste no tiene ruta en T3a (§5.1).
4. Un documento abierto por orden en todo el tenant, no por bodega.
5. Cerrar el documento exige `wms.discrepancy.resolve`; contar y confirmar, `wms.receipt.perform`.
6. Un conteo tardío responde 200 y crea `LateCount`.
7. `LotMissing` se resuelve con `CompleteLot` en `resolve`, que gana `lotCode`/`expiresOn`.
8. Sin captura de series en T3a: una variante con serial no se puede recibir hasta T3b.

## 10b. Precisiones tras la revisión del constructor (decisiones del agente)

9. **Actor en Compras.** `wms.inbound.closed.v1` lleva `closedBy` (membresía de quien cerró) y Compras llama a `Receive` con ese
   id, no con `Guid.Empty`: en órdenes vinculadas `Guid.Empty` se dibuja como el mayorista (`PurchaseOrderComposer.cs:59`).
10. **Unidad.** Las cantidades de Compras y los deltas del conteo están en la unidad base del perfil, la misma suposición del
    inventario básico (que asienta la cantidad confirmada tal cual). Sin conversión por presentaciones en T3a.
11. **Puerto de lectura** `IWmsPurchaseOrderReader` (Application del WMS, adaptador en Bootstrapper sobre el repositorio de Compras):
    `ListReceivableAsync(tenantId, search, page, pageSize)` → `{ id, number, supplierName, confirmedAt, lineCount }`, sólo
    `Confirmed`, incluidas las vinculadas al mayorista, orden por `confirmedAt` descendente; `GetAsync(tenantId, id)` →
    `{ id, number, status, supplierName, lines: [{ lineId, variantId?, code, name, quantity }] }`. El WMS le agrega a la lista
    `openDocumentId?`. El módulo `wms` se revisa con `TenantModuleGuard` (Tenancy), como el consumidor del inventario básico.
12. **Cantidades del documento.** Una recepción `Counting` no mueve ninguna cantidad del documento; la ficha la muestra aparte
    («contado en curso»). `expected` del resumen = `max(0, expected_qty − received_qty)` por línea, de documentos `Open`.
    `AcceptIntoStock` de un `OverReceipt` o `UnexpectedItem` resta de `quarantined_qty` y suma a `received_qty`; `ReturnToSupplier`
    resta de `quarantined_qty` (o `damaged_qty`); `WriteOff` resta de `damaged_qty`.
13. **Resoluciones nuevas.** Por la ruta `resolve` existente, con `wms.discrepancy.resolve`. `WriteOff` y `ReturnToSupplier` exigen
    `note`. Los movimientos llevan `LedgerDocument` `InboundDocument` y motivos `StatusChange` (aceptar), `ReturnToSupplier` y
    `WriteOff`. Lo dañado aceptado se queda en el muelle hasta T4; como T3 sale apagado, no hay caso en producción.
14. **Después de cerrar.** `CompleteLot` de un `LotMissing` y `AcceptIntoStock` de un `LateCount` recalculan lo que falta con
    `expected_qty − received_qty` en ese momento, bajo el candado del documento; con el documento `Closed`, todo entra a
    `Quarantine` con `OverReceipt`, y `LateCount` sólo se rechaza (§6.5).
15. **Orden cancelada.** Una recepción `Counting` se puede leer y descartar; contar y confirmar dan 422
    `wms.inbound.source_not_receivable`.
16. **Líneas de la orden.** Una orden `Confirmed` ya no se edita (`AllowedActions` sólo da `Receive` y `Cancel`,
    `PurchaseOrder.cs:328`), así que la foto de `expected_qty` al abrir no queda vieja.

## 12. Revisión de Fable (2026-11-28), aceptada por el owner

El owner aceptó todas las recomendaciones («Acepta las recomendaciones de fable y continúa»). Donde chocan con lo anterior, manda
esta sección.

**Bloqueantes**

- **B1. La compuerta del apagado.** Toda escritura de recepción (`POST /inbound-documents`, `…/receipts`, `…/counts`, `confirm`,
  `discard`, `close` y `resolve` de novedades de recepción) responde 422 `wms.inbound.receiving_disabled` si `receiving_enabled` está
  apagado. Las lecturas responden listas vacías o 404. Las pruebas encienden el ajuste escribiendo la fila.
- **B2. Conteo contra confirmación.** Cada conteo toma un candado **bloqueante** sobre la fila de la recepción (`SELECT … FOR UPDATE`,
  no `TryLockDocumentAsync`, que le daría `wms.document.busy` a dos celulares a la vez), relee su estado y recién ahí inserta o
  manda a `LateCount`. `confirm` y `discard` toman el mismo candado antes de sumar. La regla de suma no negativa se revisa bajo ese
  candado. Índice único `(tenant_id, operation_key)` en `receipt_counts`; `LateCount` también guarda `operation_key`.
- **B3. `LotMissing`.** El delta `lotUnknown` se guarda en `receipt_counts` como un conteo más (con su condición). La novedad nace al
  **confirmar**, y si la recepción se descarta, muere con ella. `LotMissing` se puede rechazar. `close` se bloquea con `LotMissing` o
  `LateCount` abiertos: 422 `wms.inbound.pending_incidents`. Así no aparece un falso `ShortReceipt`, y la parte de §10b.14 sobre lotes
  después de cerrar desaparece.
- **B4.** Ver §5.6.2 y §5.6.3, ya corregidos.

**Importantes**

1. **Muelle.** `receiving_dock_id` admite nulo y no tuvo relleno (`20261128042741_AddWarehouseReceivingLocationIds.cs:14-19`). La
   migración de T3a lo rellena con la ubicación de rol `Receiving` y tipo `Dock` de cada bodega. Si sigue nulo, abrir y confirmar
   dan 422 `wms.inbound.warehouse_without_dock`. `confirm` también puede dar `wms.location.blocked` y `wms.location.counting`, que
   se agregan a §7.
2. **Órdenes vinculadas.** §10b.16 no vale para ellas: una línea `Confirmed` gana variante después (`PurchaseOrder.cs:258`,
   `WholesaleOrderEventApplier.cs:152`). Al iniciar cada recepción se refresca `variant_id` de las líneas que lo tengan nulo, y una
   línea refrescada se puede contar desde ahí. Una línea con `ConfirmedQuantity = 0` (rechazada) no se copia; si `ConfirmedQuantity`
   y `Quantity` son nulas, tampoco.
3. **Reversa manual.** `ReverseMovementHandler` rechaza también los movimientos de documento `InboundDocument`
   (`wms.movement.reverse_from_document`), sin agregarlo a `InventoryDocumentTypes.All` ni tocar `CK_document_stock_states_type`.
4. **Separación de funciones.** Ver la respuesta a la pregunta 2, abajo.
5. **Fotos.** Un `DamagedOnReceipt` por cada conteo `Damaged` (no uno por clave), así cada uno respeta `Incident.MaxEvidence = 5`.
6. **Hora del conteo.** `counted_at` se guarda tal cual; el asiento usa la hora de `confirm`. Un conteo con `countedAt` fuera de la
   ventana ya no da 422. Con la orden cancelada, un conteo va a `LateCount` (200), no a 422: la cola sin conexión no queda trabada.
7. **`version` de la recepción.** Contar **no** sube la `version`; sólo la suben `confirm` y `discard`. `confirm` suma bajo el
   candado de B2, así que confirma lo que esté guardado en ese momento, aunque la pantalla no lo haya visto.
8. `expected` usa sólo la regla de §10b.12 (§7 corregido).
9. **Módulo.** Se usa `ITenantModules` con `?.IsEnabled(TenantModule.Wms) == true`, como el consumidor del inventario básico, no
   `TenantModuleGuard`, que deja pasar a un tenant sin fila (`TenantModuleGuard.cs:23`).
10. **Compras.** Con el ajuste encendido, `PurchaseOrderComposer` deja de ofrecer `Receive` en `allowedActions`. Es un cambio de
    contrato de Compras.
11. **GET de la recepción para la app (A2).** Por línea: códigos de barras de la variante, `tracking`, `tracksExpiry`, unidad base y
    su precisión. La recepción trae su `version` y, por cada clave, el total y los deltas del operario que pregunta.

**Menores**

- **Despliegue.** `Incident.Type` se guarda como texto sin filtro, y `CK_incidents_type`/`CK_incidents_resolution` están cerrados
  (`IncidentModel.cs:33, 36`). La migración los amplía. Un pod viejo que lea `OverReceipt` rompería la lista; con B1 no pasa en T3a,
  pero T4 debe filtrar los tipos que el build no conoce, como hace T2 con las tareas.
- `lotCode`/`expiresOn` en el cuerpo de `resolve` cambian el `request_hash` de reintentos en vuelo durante el despliegue: aceptado.
- Un lote existente con otro vencimiento: 422 `wms.lot.expiry_mismatch` al contar.
- Si el consumidor de Compras falla, la orden queda `Confirmed` con el documento `Closed`: reintento del inbox y métrica
  `qep.purchases.inbound_closed.failures`.
- Para T4: el movimiento lleva `receipt_id` en su `LedgerDocument` y `source_line_id` en la línea.
- **Módulo apagado con un documento a medias (decisión del owner, 2026-11-28: «Aceptarlo»).** Si se apaga el módulo `wms` del
  tenant con una recepción ya confirmada y el documento abierto, un «Recibir» manual posterior de esa orden se aparta entero
  (la fila está `ReceivedByWms`) y lo que faltaba no entra. Se acepta: se corrige con un ajuste.

**Preguntas de negocio, respondidas con la recomendación de Fable (el owner la aceptó por adelantado)**

1. **Lo dañado cuenta como «llegó».** El faltante de una línea es `max(0, expected_qty − received_qty − damaged_qty)`; con eso se
   calculan `wms.inbound.shortfall_not_acknowledged`, `ShortReceipt.actual_qty` y `closedWithShortfall`. `quarantined_qty` no
   cuenta (es sobrante o no esperado). `wms.inbound.closed.v1` gana `damagedQty` por línea.
2. **Quien confirmó puede resolver; quien contó eso mismo, no.** Las novedades que nacen al confirmar o al cerrar llevan
   `ReportedBy = Guid.Empty` (sistema). `LotMissing` y `LateCount` llevan `ReportedBy = counted_by`, y ese miembro no las resuelve
   con `AcceptIntoStock` ni `CompleteLot` (422 `wms.incident.self_resolution`). `ReturnToSupplier` y `WriteOff` exigen `note` y se
   auditan, sin regla de segunda persona. Endurecerlo queda para T4.
3. **Orden cancelada con mercancía recibida: el stock se queda.** Lo confirmado no se toca; no se abren recepciones ni se confirma
   (422 `wms.inbound.source_not_receivable`); los conteos que lleguen crean `LateCount`, que sólo se rechaza. El documento se cierra
   sin `acceptShortfall` y sin `ShortReceipt`, y el consumidor de Compras no hace nada. Para devolver, el supervisor usa
   `ReturnToSupplier` sobre las novedades o un ajuste.
4. **Las fotos no son obligatorias.** `photoFileIds` de 0 a 5, sólo con `condition = Damaged` (con `Good`, 422
   `wms.incident.evidence_invalid`). La ficha de `DamagedOnReceipt` trae `hasEvidence`.

## 11. Al criterio del constructor

Nombres de tablas e índices, forma exacta de los records, orden de candados (documento antes que saldos, como el ajuste), paginación
de las listas, métrica del consumidor de Compras.
