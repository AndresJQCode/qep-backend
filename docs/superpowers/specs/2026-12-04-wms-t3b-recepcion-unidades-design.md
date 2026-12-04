# WMS T3b: recepción por cajas y palets (`HandlingUnit`) y de productos por serie

Fecha: 2026-12-04. Repo: `qep-backend`. Tarjeta: <https://trello.com/c/JzxQJud5>. Rama: `feature/wms-t3b-recepcion-unidades` (desde
`develop` `f9ad08506`). Estado: **aprobado por el owner** (D-1 a D-11 tal como se recomiendan, §12). Las series (§5.4, §6.4, R4–R6) pasaron a otra tarjeta, «WMS:
serie de punta a punta» (D-1): esta rama implementa sólo las placas (R1–R3).

Fuentes: T3a `docs/superpowers/specs/2026-11-28-wms-t3a-recepcion-design.md` (§2, §5.3, §6, §10 punto 8, §12), T7
`2026-12-02-wms-t7-empaque-despacho-design.md` (§5.3, D-9), T4 `2026-11-28-wms-t4-almacenamiento-dirigido-design.md` (D-1), arquitectura
`2026-10-31-wms-arquitectura-design.md` (§16.2 D-12, §23.3, §24.4 «Unidades logísticas», §25), las reglas `.claude/rules/wms.md` y
`build-y-despliegue.md`, y el código de `develop` `f9ad08506`. Ante discrepancia gana el código.

Vocabulario (decisión del owner, 2026-11-26, T7 §0): la `HandlingUnit` se llama **Placa** en todo texto que vea una persona; el código y el
contrato dicen `HandlingUnit` / `handlingUnitId`. Acá «caja», «palet» y «placa» nombran una `HandlingUnit` de tipo `Box` o `Pallet`.

## 1. Pedido literal

Descripción de la tarjeta, copiada tal cual:

> ## Qué y por qué
> `docs/estado.md` (fila «WMS: recepción contra la orden de compra (T3a)») lo da como pendiente: «**Falta:** T3b (cajas y palets)». El spec de
> T3a lo sacó de alcance: «Cajas y palets con etiqueta (`HandlingUnit`, D-12): **T3b**» y «una variante con serial no se puede recibir hasta
> T3b» (`docs/superpowers/specs/2026-11-28-wms-t3a-recepcion-design.md` §2 y punto 8).
>
> ## Verificado en el código (develop, 2026-12-03)
> - `HandlingUnit` existe desde T7, pero sólo como `Box`: `HandlingUnitKind` dice «`Pallet` llega con T3b»
>   (`Modules.Wms.Domain/Inventory/HandlingUnit.cs:3`). La placa sólo nace de un pedido de salida (`source_type` `OutboundOrder`; el spec de T7
>   deja `Receipt` para T3b).
> - Recibir una variante por serie responde `WmsErrorCodes.SerialRequired`: «todavía no se puede recibir con el WMS»
>   (`Modules.Wms.Application/Inbound/ReceivingCountRules.cs:31-34`).
> - `.claude/rules/wms.md`: `InventoryLedger.PostAsync` rechaza toda entrada con unidad que no sea un reverso mientras la recepción no maneje
>   unidades.
>
> ## Alcance a definir en el spec
> Unidad `Pallet`, recepción con placa (`source_type = Receipt`), etiqueta y si se usa SSCC (el spec de T7 lo deja para T3b con
> `gs1_company_prefix`), y captura de series en la recepción.
>
> ## Decisiones pendientes del owner
> Las que salgan del spec: cambia contrato y migración, así que el spec se aprueba antes de implementar.
>
> **Desbloquea:** T4b (almacenamiento de la unidad logística entera).
>
> TDD. Spec y plan antes de implementar.

## 2. Intención

Que el operario, al recibir una orden de compra desde el celular, **arme cajas o palets en el muelle**: abre la placa (sale su etiqueta),
cuenta la mercancía **dentro** de ella y, al confirmar, lo recibido queda en el ledger como saldo de esa placa. Así el almacenamiento (T4b)
podrá llevar la placa entera al bin con un escaneo. Y que una variante controlada **por serie** se pueda recibir capturando cada número de
serie, de modo que cada unidad quede identificada desde que entra.

## 3. Metas, no-metas, anti-metas

**Metas**
- `HandlingUnitKind.Pallet` y la placa de recepción: nace `Building` en el muelle con `source_type = Receipt` y `source_id` = la recepción
  (§5.1).
- Los conteos pueden nombrar una placa de su recepción; la confirmación escribe lo contado con `handling_unit_id` en el saldo y la placa
  pasa a `Active` (con saldo) o `Closed` (sin conteos) (§5.2, §6.3).
- Etiqueta de la placa de recepción, imprimible por quien recibe (§5.3).
- Captura de series en el conteo y alta de `serial_units` al confirmar, con un movimiento de cantidad 1 por serie (§5.4, §6.4), **sujeto a
  D-1**.
- La placa y su contenido se leen como hoy (`GET /handling-units/{id}`, `by-code`), con lo que la pantalla de recepción necesita (§7).

**No-metas** (aprobadas; cada una tiene su decisión en §12)
- Almacenar la placa entera (`Putaway` por unidad): **T4b** (<https://trello.com/c/WIx94cLf>). Lo de una placa espera en el muelle (D-4).
- Placas anidadas (cajas dentro de un palet): regla 2 de §16.2 de la arquitectura, «fuera del primer corte» (D-5).
- SSCC y `gs1_company_prefix`: no existen en el código (D-6).
- Registrar el `HU:` en `wms.identifiers` (D-7).
- La serie en el resto del WMS: asignación, picking, empaque, despacho, conteos y movimientos manuales siguen rechazando la serie (D-1).
- Parser GS1 (AI `21`, serie leída de un código GS1-128): fase 5 de la arquitectura (§23.3).

**Anti-metas**
- Una placa con saldo en dos ubicaciones, o `Closed` con saldo (reglas de T7, ya en el ledger).
- Dos fuentes de verdad del contenido de una placa: el contenido son los saldos con su `handling_unit_id` (D-12 de la arquitectura); no se
  crea una tabla de contenido.
- La misma serie en stock dos veces, o una serie contada dos veces en la misma recepción.
- Mercancía recibida con el WMS que ya no puede salir por ningún camino sin que el owner lo haya decidido (D-1, D-4).

## 4. Lo que existe hoy (verificado en `develop` `f9ad08506`)

| Qué | Dónde | Hecho |
| --- | --- | --- |
| Tipo de placa | `Domain/Inventory/HandlingUnit.cs:3-7` | `enum HandlingUnitKind { Box }`; el comentario dice «`Pallet` llega con T3b». |
| `CHECK` del tipo | `Infrastructure/Persistence/HandlingUnitModel.cs:20`; migración `20261202054000_AddHandlingUnitsAndPacking.cs:94` | `kind IN ('Box')`. |
| Origen de la placa | `HandlingUnit.cs:52-55`, `HandlingUnitModel.cs:33-34`, `HandlingUnitDtos.cs:85-89` | `source_type varchar(32)` **sin `CHECK`**; la única constante es `HandlingUnitSources.OutboundOrder`. Índice `IX_handling_units_source (tenant_id, source_type, source_id)` (`HandlingUnitModel.cs:45`). |
| Única fábrica | `HandlingUnit.cs:66-99` | `OpenBox(...)`: siempre `Box`, `Building`. `CloseBox(hasStock)` (`:116-127`) exige `Building` (`EnsureCanTakeForPacking`, `:105-113`). `CloseWhenEmpty` (`:130-136`), `MoveTo` (`:139-149`). Código `HU:` + 12 hex (`:102`), único por tenant (`HandlingUnitModel.cs:41`). |
| Placa en el ledger | `Infrastructure/Persistence/InventoryLedger.cs:65-91, 140-202` | Ya **no hay guarda**: el ledger bloquea las placas del lote por id ascendente antes de los saldos, rechaza la que no existe (`wms.handling_unit.invalid`) o está `Closed` como destino (`wms.handling_unit.closed`), verifica «una placa, una ubicación» al final (`wms.handling_unit.split_location`) y cierra la `Active` que quedó sin saldo. Una placa recién creada en la transacción se envía antes del `FOR UPDATE` (`:154-158`). |
| Regla desactualizada | `.claude/rules/wms.md:16` | Todavía dice que `PostAsync` rechaza con `InvalidOperationException` toda entrada con unidad; esa guarda (`EnsureNoHandlingUnits`) la retiró T7. **El texto de la tarjeta repite la regla vieja**; se corrige la regla al cerrar este corte (§10). |
| Clave del saldo | `Domain/Inventory/StockKey.cs:9-15`; comentario de `LedgerEntry.cs:13-15` | `HandlingUnitId` al final de la clave, `null` = suelto. El comentario ya prevé «recibir dentro de un palet». |
| Rutas de la placa | `Api/HandlingUnitEndpoints.cs:14-31` | `GET /handling-units/by-code` y `GET /handling-units/{id}` (`wms.document.read`); `POST /handling-units/labels` (`wms.pack.perform`, también revalidado en `HandlingUnitQueries.cs:107, 116-117`). |
| DTO de la placa | `Application/Inventory/HandlingUnitDtos.cs:7, 14-26` | `HandlingUnitDto { id, code, kind, status, warehouseId, locationId, locationCode, ownerId, outboundOrderId?, orderNumber?, contents[], version }`; `HandlingUnitContentDto { variantId, code, name, lotId?, lotCode?, quantity }` **sin estado**. |
| Etiqueta | `Infrastructure/Pdf/HandlingUnitLabelRenderer.cs:21` | Plantilla `handling-unit-label.typ` con `code`, `orderNumber`, `customerName`. |
| Conteo de recepción | `Domain/Inbound/ReceiptCount.cs:5-11, 40-125` | Clave `(variante, línea, lote, vencimiento, condición, lotUnknown)`; sin placa ni serie. |
| Petición del conteo | `Application/Inbound/ReceiptDtos.cs:5-17` | `RecordReceiptCountRequest` sin `handlingUnitId` ni `serial`. `ReceiptKeyDto` (`:26-27`) y `ReceiptDto` (`:31-41`) tampoco. |
| Reglas del conteo | `Application/Inbound/ReceivingCountRules.cs:31-35` | `TrackingPolicy.Serial` → 422 `wms.serial.required`, «todavía no se puede recibir con el WMS». |
| Asiento de la recepción | `Application/Inbound/ReceivingStockPoster.cs:279-329` | Un lote `SUPPLIER(estado) → muelle(estado)`, siempre suelto (`StockKey` sin unidad, `:320-327`), documento `InboundDocument`/recepción/línea. |
| `Putaway` | `Application/Inbound/PutawayLines.cs:15-31`; `ReceivingStockPoster.cs:99-111` | Una tarea por `(variante, lote)` de lo `Received`, sin unidad. La línea de tarea no tiene `handling_unit_id` (T7 §4). |
| Cross-docking | `ReceivingStockPoster.cs:74-80, 304-306`; `Domain/Outbound/CrossDockPlanner.cs:83` | Cruza lo `Received` suelto; `TrackingPolicy.Serial => false`. |
| Resolución de novedades | `Application/Inbound/ReceivingIncidentResolver.cs:177-178`; `Domain/Control/IncidentSubject.cs:8-19` | Mueve desde la clave suelta del muelle; el sujeto de la novedad **no** tiene placa ni serie. `Incident.RawPayload` existe (`Incident.cs:65`; lo usan `LotMissing` y `LateCount`). |
| Series | `Domain/Inventory/SerialUnit.cs:4-31`; `InventoryLedgerModel.cs:136-155`; migración `20261102064652_AddInventoryLedger.cs:158-175` | Tabla `wms.serial_units (id, tenant_id, owner_id, variant_id, serial varchar(128), current_location_id, status, lot_id)`, único `IX_serial_units_variant_serial (tenant_id, variant_id, serial)`. **No hay fábrica**: nadie crea filas. Las series viven sólo en el WMS: Catalog y Quotations no tienen serie (búsqueda en `src/` fuera de `Wms`: sin resultados). |
| Serie en el ledger | `Domain/Inventory/LedgerEntryRules.cs:84-85, 112-113`; `InventoryLedger.cs:57, 97-100, 297-314` | Una variante por serie exige `SerialUnitId` y cantidad 1 por movimiento; no se aparta por ubicación. El ledger carga la serie (`wms.serial.required` si no existe) y la mueve (`MoveTo`) **sin verificar** que esté en el origen. |
| Serie en el resto | `Outbound/OutboundAllocator.cs:177`, `CrossDockPlanner.cs:83`, `Tasks/CountTaskLine.cs:111`, `Incidents/TaskIncidentRecorder.cs:74`, `Inventory/InventoryLineFilter.cs:85-87` | La asignación no aparta nada por serie, el cross-dock no cruza, el conteo y las novedades de tarea la rechazan, y el inventario básico **salta** las líneas de variantes con lote o serie (`SkipReason.LotOrSerial`). |
| SSCC | — | No existe `gs1_company_prefix` ni `tenant_settings` en el código (búsqueda en `src/Modules/Wms`); `wms.settings` es una fila por empresa (`Domain/Inbound/WmsSettings.cs`). |
| Identificadores | `Domain/Warehousing/Identifier.cs`, `IdentifierKind.cs:10`; `WmsDbContext.cs:373-375` | `LogisticUnit` existe en el enum y en `CK_identifiers_kind`; T7 no registra el `HU:` ahí (D-9 de T7): `by-code` busca en `handling_units.code`. |
| Permisos | `Application/WmsPermissions.cs:22, 46, 49, 52, 75` | `wms.document.read`, `wms.receipt.perform`, `wms.putaway.perform`, `wms.discrepancy.resolve`, `wms.pack.perform`. |
| Códigos de error de la placa | `Domain/WmsErrorCodes.cs:89, 159-163` | `wms.serial.required`, `wms.handling_unit.not_found`, `.invalid`, `.closed`, `.not_building`, `.split_location`. |

## 5. Modelo

### 5.1 Placa de recepción

- `HandlingUnitKind` gana `Pallet` (al final; se persiste por nombre). `CK_handling_units_kind` pasa a `kind IN ('Box','Pallet')`.
- `HandlingUnitSources.Receipt = "Receipt"`: `source_type = 'Receipt'`, `source_id` = id de la `Receipt` (la sesión de conteo), no del
  documento: la placa nace y muere con esa sesión (descartar la recepción la cierra). La ficha llega al documento por la recepción.
- Fábrica nueva `HandlingUnit.OpenForReceipt(tenantId, warehouseId, ownerId, dockLocationId, kind, receiptId, createdBy, now)`: nace
  `Building`, vacía, en el muelle de la bodega del documento (`ReceivingDockId`; sin muelle, 422 `wms.inbound.warehouse_without_dock`, que
  ya existe). Mismo código `HU:` (D-9 de T7).
- Al confirmar: `Building` con saldo → `Active`; sin saldo → `Closed` (como «Una `Building` que llega a la confirmación sin conteos se
  cierra», §16.2 de la arquitectura). Método nuevo `HandlingUnit.SealAfterReceipt(bool hasStock, now)` (no se reusa `CloseBox`, cuyo
  nombre y mensaje son del empaque).
- Al descartar la recepción: toda placa `Building` de esa recepción → `Closed` (no tiene saldo: nada tocó el ledger).
- Mientras la recepción está `Counting`, la placa es `Building` y **no tiene saldo**: lo contado vive en `receipt_counts`, como en T3a.
- Una placa mezcla variantes y lotes (regla 1 de §16.2), con un solo dueño: el del documento.
- Sin anidamiento: una placa no contiene placas (D-5).

### 5.2 Conteo dentro de una placa

- `receipt_counts.handling_unit_id uuid NULL` (FK RESTRICT a `handling_units`). La clave de suma de T3a gana la placa:
  `ReceiptCountKey(variante, línea, lote, vencimiento, condición, lotUnknown, placa)`. La regla de suma no negativa (`wms.receipt.count_negative`)
  se aplica por clave con placa: deshacer «3 en el palet P1» no puede restar lo contado suelto.
- La placa del conteo tiene que ser `Building` y de **esa** recepción. Otra placa (de otra recepción, de salida o que no existe en el tenant)
  → 422 `wms.receipt.handling_unit_invalid` ; una de esta recepción que ya no es `Building` no ocurre mientras la recepción
  esté `Counting` (sólo confirmar y descartar la sacan de `Building`), y si llega tarde va a `LateCount` como cualquier conteo (§6.6).
- **Lo dañado no va en placa** (D-3): un conteo `Damaged` con `handlingUnitId` → 422 `wms.receipt.handling_unit_damaged`.
- El reparto de T3a (`ReceiptAllocator`) no cambia de regla: reparte por línea contra lo que falta. Lo que en una clave con placa sobra o no
  venía queda **en la misma placa** con estado `Quarantine` (es donde está físicamente), y su novedad guarda la placa (§5.5).

### 5.3 Etiqueta

- La misma plantilla `handling-unit-label.typ`, con dos campos nuevos opcionales: `kind` («Caja» / «Palet») y, para una placa de recepción,
  el número de la orden de compra y el proveedor en lugar del pedido y el cliente. El código `HU:` en Code 128 no cambia.
- Se imprime al **abrir** la placa (el operario la pega mientras la arma) y se reimprime cuando haga falta. La ruta de hoy exige
  `wms.pack.perform`; quien recibe tiene `wms.receipt.perform`. Propuesta (D-8): ruta propia
  `POST /receipts/{id}/handling-units/labels` con `wms.receipt.perform`, que sólo acepta placas de esa recepción.
- Sin SSCC (D-6).

### 5.4 Series (sujeto a D-1)

- Las series viven en `wms.serial_units` (ya existe). Fábrica nueva `SerialUnit.Register(tenantId, ownerId, variantId, serial,
  locationId, status)` (la tabla exige `current_location_id`: nace en la `SUPPLIER` de la bodega con el estado de destino, y el ledger la
  mueve al muelle en el mismo lote, `InventoryLedger.cs:97-100`).
- `receipt_counts.serial varchar(128) NULL`. Un conteo de una variante `Serial` trae **una** serie y `delta` `+1` (la contó) o `-1` (la
  deshace). `CHECK (serial IS NULL OR delta IN (1, -1))`.
- Por recepción, la suma de una `(variante, serie)` sólo puede ser 0 o 1: `+1` sobre una ya contada → 422 `wms.receipt.serial_duplicate`
  (**propuesto**); `-1` sobre una no contada → `wms.receipt.count_negative` (existe).
- Variante `Serial` sin serie → `wms.serial.required` (existe, cambia el mensaje). Variante sin serie con `serial` → 422
  `wms.serial.not_allowed` (**propuesto**). Una serie vacía o de más de 128 caracteres → `validation.failed` con el mapa `errors`
  (FluentValidation).
- Una serie que ya está en stock del tenant (fila de `serial_units` de esa variante en una ubicación **no virtual**) → 422
  `wms.serial.already_in_stock` (**propuesto**): al contar (aviso temprano) y al confirmar (autoridad). Una que existe en una ubicación
  virtual (`SUPPLIER`, `CUSTOMER`, `ADJUSTMENT`: devuelta o dada de baja) se **reutiliza**: el ledger la mueve. Dos confirmaciones que crean
  la misma serie a la vez chocan en `IX_serial_units_variant_serial`; `WmsUnitOfWork` traduce el `23505` **por nombre de índice** al mismo
  `wms.serial.already_in_stock` (regla de Infrastructure del `CLAUDE.md`).
- Serie y lote no se combinan: `TrackingPolicy` es uno solo (`None | Lot | Serial`), así que una variante por serie no lleva lote ni
  vencimiento (`lot_id` de `serial_units` queda nulo).
- Una serie puede ir dentro de una placa (la placa está en la clave del saldo y en el movimiento). `serial_units` **no** gana columna de
  placa en T3b (D-9).
- «No sé la serie» no existe: un producto por serie sin serie legible se aparta y no se cuenta (no hay `SerialMissing`; D-10).

### 5.5 Novedades

No hay tipos nuevos (no cambia `CK_incidents_type` ni `KnownIncidentValues`). Cambia el sujeto:

- `incidents.handling_unit_id uuid NULL` (`IncidentSubject.HandlingUnitId`): `OverReceipt`, `UnexpectedItem`, `LotMissing` y `LateCount`
  nacidos de un conteo con placa la guardan, y `ReceivingIncidentResolver` arma la clave del muelle **con esa placa**
  (`ReceivingIncidentResolver.cs:177-178`). Sin esto, aceptar un sobrante de un palet buscaría la clave suelta y el ledger respondería
  `wms.stock.insufficient`.
- Series: las novedades de un reparto con series (`OverReceipt`, `UnexpectedItem`, `DamagedOnReceipt`) llevan la lista de series en
  `raw_payload` (precedente: `LotMissing` y `LateCount`), y resolverlas mueve cada serie con un movimiento de cantidad 1. `LateCount` guarda la
  serie y la placa en su payload como guarda hoy el resto del conteo.

### 5.6 Ledger y saldos

No cambia `InventoryLedger` ni la clave: la placa y la serie ya están soportadas (§4). Cambia lo que la recepción le manda:

- Confirmar: por cada parte del reparto, `SUPPLIER(estado, suelto) → muelle(estado, placa?)`, motivo `Receipt`, mismo documento. Las placas
  del lote las bloquea el ledger por id antes de los saldos; quien confirma ya tiene la fila de la recepción, así que el orden queda:
  **documento → fila de la recepción → `inventory-document:PurchaseOrder` → `incident-seq` → `task-seq` → placas (ledger) → saldos**.
  Después del ledger, `SealAfterReceipt` por placa de la recepción, en la misma transacción.
- Series: un movimiento por serie (cantidad 1, `SerialUnitId`). Las filas nuevas de `serial_units` se envían (`FlushAsync`) antes del ledger
  por la FK `FK_stock_movements_serial_unit`.
- `stock_balances` recibe claves con `handling_unit_id` (columna y FK ya existen desde T7). La vista de saldos y `GET /stock` ya distinguen la
  placa por clave.
- Lo de una placa **no** genera `Putaway` (T4 mueve sólo suelto) ni se cruza (T8 aparta sólo suelto): espera en el muelle a T4b (D-4).

## 6. Flujos

### 6.1 Abrir una placa

`POST …/receipts/{id}/handling-units { kind: "Box" | "Pallet" }` (IK, `wms.receipt.perform`, compuerta `wms.inbound.receiving_disabled`).
Toma la fila de la recepción (`SELECT … FOR UPDATE`, el candado de T3a B2), exige `Counting` (`wms.receipt.not_counting`, existe) y la orden
recibible (`wms.inbound.source_not_receivable`, existe), crea la placa (§5.1) y responde 201 con el `HandlingUnitDto`. Auditoría
`wms.handling_unit.opened`. Sin ledger.

### 6.2 Contar

`POST …/receipts/{id}/counts` gana `handlingUnitId?` y `serial?`; el resto igual que T3a (IK, `RecordReceiptCountRequest`). Las
validaciones de §5.2 y §5.4 corren bajo el candado de la fila de la recepción, como la suma no negativa. `ReceiptCountResultDto.keyTotal`
es el total de la clave con placa (y, para una serie, cuántas series netas tiene la clave).

### 6.3 Confirmar

`POST …/receipts/{id}/confirm { version }` (SK) igual que T3a, con lo de §5.6. La respuesta gana
`handlingUnits: [{ id, code, kind, status }]` (las de la recepción, ya `Active` o `Closed`), para que la app sepa qué etiquetas siguen
vigentes. Recepción sin conteos y sólo con placas vacías: `wms.receipt.empty` (existe); las placas se cierran igual al descartar.

### 6.4 Series al confirmar (sujeto a D-1)

1. Por clave, las series netas (suma 1) en orden de `counted_at` (y de `id` para desempatar).
2. El reparto da cantidades por clave; las primeras series llenan lo `Received`, las siguientes `Quarantine` (`OverReceipt`/`UnexpectedItem`);
   las `Damaged` van a `DamagedOnReceipt` (una novedad por conteo, como hoy).
3. Por serie: fila existente en ubicación virtual → se reutiliza; existente en ubicación física → 422 `wms.serial.already_in_stock`; nueva →
   `SerialUnit.Register`.
4. Un movimiento por serie al ledger, en el mismo lote que el resto.

### 6.5 Descartar

`POST …/receipts/{id}/discard` igual que T3a; además cierra las placas `Building` de la recepción (§5.1).

### 6.6 Conteo tardío, lote desconocido y cierre

- `LateCount` guarda placa y serie en su payload. Al aceptarlo (`AcceptIntoStock`): si su placa sigue `Active`, entra en ella; si quedó
  `Closed` (se vació), entra **suelto** en el muelle (decisión del agente: el ledger rechazaría una `Closed` y el conteo no debe quedar
  imposible de aceptar). Una serie pasa por §6.4 paso 3.
- `LotMissing` con placa: `CompleteLot` asienta en la placa, con la misma regla.
- Cerrar el documento no cambia: las placas no bloquean el cierre.

## 7. Contrato HTTP (todo bajo `/api/v1/tenants/{tenantId}/wms`)

| Ruta | Permiso | Cambio |
| --- | --- | --- |
| `POST /receipts/{id}/handling-units` | `wms.receipt.perform` (existe) | **Nueva.** IK. `{ kind }` → 201 `HandlingUnitDto` |
| `POST /receipts/{id}/handling-units/labels` | `wms.receipt.perform` (existe) | **Nueva** (D-8). `{ handlingUnitIds: [] }` → 200 `application/pdf`; sólo placas de esa recepción |
| `POST /receipts/{id}/counts` | `wms.receipt.perform` | `RecordReceiptCountRequest` gana `handlingUnitId?: guid` y `serial?: string` (cambian el `request_hash` de reintentos en vuelo durante el despliegue: aceptado como en T3a §12) |
| `GET /receipts/{id}` | `wms.document.read` | `ReceiptDto` gana `handlingUnits: [{ id, code, kind, status }]`; `ReceiptKeyDto` gana `handlingUnitId?`, `handlingUnitCode?` y `serials: string[]` (series netas de la clave, vacío si la variante no es por serie; `total` sigue siendo la cantidad) |
| `POST /receipts/{id}/confirm` | `wms.receipt.perform` | `ReceiptConfirmationDto` gana `handlingUnits: [{ id, code, kind, status }]` |
| `GET /inbound-documents/{id}` | `wms.document.read` | `ReceiptSummaryDto` (`InboundDtos.cs:79`) gana `handlingUnitCount` (BFF: la consola lo muestra sin abrir la recepción) |
| `GET /handling-units/{id}`, `GET /handling-units/by-code` | `wms.document.read` | `HandlingUnitDto` gana `sourceType` (`OutboundOrder`/`Receipt`), `receiptId?`, `inboundDocumentId?`, `purchaseOrderNumber?`; `HandlingUnitContentDto` gana `status` (una placa de recepción puede tener `Received` y `Quarantine`). Campos aditivos: los de hoy no cambian |
| `POST /handling-units/labels` | `wms.pack.perform` | Sin cambio de contrato; la plantilla dibuja `kind` y, si es de recepción, orden y proveedor |
| `POST /tasks/{id}/lines/{lineId}/confirm` | el del tipo de tarea | Sólo si D-1 elige la opción completa: gana `serials?: string[]` para un `Putaway` de una variante por serie (§9, R6) |

Los enums viajan por nombre (`Box`, `Pallet`, `Receipt`, `Received`, `Quarantine`), como el resto del WMS. La forma de `ReceiptKeyDto` con
`serials` agrupados (y no una clave por serie) evita mandar cientos de filas a la app en una recepción de 500 celulares.

**Códigos existentes que se reusan tal cual:** `wms.receipt.not_counting`, `wms.receipt.count_negative`, `wms.receipt.empty`,
`wms.inbound.receiving_disabled`, `wms.inbound.source_not_receivable`, `wms.inbound.warehouse_without_dock`, `wms.serial.required`,
`wms.handling_unit.not_found` (404), `wms.handling_unit.closed`, `wms.handling_unit.split_location`, `concurrency.conflict`,
`validation.failed`.

**Códigos nuevos** (los de series viajan con su tarjeta, D-1):

| Código | HTTP | Cuándo |
| --- | --- | --- |
| `wms.receipt.handling_unit_invalid` | 422 | El conteo o la etiqueta nombran una placa que no es de esa recepción (o no existe en el tenant) |
| `wms.receipt.handling_unit_damaged` | 422 | Conteo `Damaged` dentro de una placa (D-3) |
| `wms.receipt.serial_duplicate` | 422 | La serie ya está contada en esa recepción |
| `wms.serial.not_allowed` | 422 | Serie en una variante que no se controla por serie |
| `wms.serial.already_in_stock` | 422 | La serie ya está en una ubicación física del tenant (también el `23505` de `IX_serial_units_variant_serial`) |

Todos se mapean en `ApiExceptionHandler` como `WmsDomainException` → 422, sin status armado a mano. Sin permisos nuevos.

## 8. Migración (sólo aditiva: el `Up` no borra datos)

Una migración `AddReceivingHandlingUnitsAndSerials`:

- `CK_handling_units_kind`: `DROP` + `ADD` con `kind IN ('Box','Pallet')`. Amplía; ninguna fila deja de cumplir. (Quitar y volver a poner el
  `CHECK` no toca datos.)
- `receipt_counts`: `handling_unit_id uuid NULL` con `FK_receipt_counts_handling_unit` RESTRICT; `serial varchar(128) NULL`;
  `CK_receipt_counts_serial (serial IS NULL OR delta IN (1, -1))`; índice `(tenant_id, receipt_id, variant_id, serial) WHERE serial IS NOT NULL`
  (no único: la tabla es de deltas y la regla «0 o 1» se revisa bajo el candado de la recepción).
- `incidents`: `handling_unit_id uuid NULL` con FK RESTRICT.
- Sin `UPDATE`, `DELETE`, `TRUNCATE` ni columnas quitadas. El `Down` quita lo agregado y, si ninguna fila usa `Pallet`, devuelve el `CHECK`
  a `('Box')` (precedente: el `Down` condicional de T7).

**Despliegue:** un pod viejo que lea una placa `Pallet` (por ejemplo, el ledger al bloquear placas, `InventoryLedger.cs:165-167`) falla al
convertir el enum y responde 500. Con la recepción encendida en algún tenant, se despliega **con corte** (`Recreate` o cero réplicas), como
T6 y T7 (`build-y-despliegue.md:21`). Sin la recepción encendida no hay placas de recepción posibles y el despliegue normal sirve.

## 9. Rebanadas verticales

Cada rebanada termina con pruebas de integración filtradas por nombre y su commit; el gate (`test-feature.ps1`) lo corre la sesión al cerrar
la rama.

- **R1. Palet y placa de recepción.** `Pallet`, `CHECK`, `OpenForReceipt`, `SealAfterReceipt`, `POST /receipts/{id}/handling-units`,
  cierre al descartar, `HandlingUnitDto` con origen. Pruebas: abrir caja y palet; recepción no `Counting`; otro tenant (403); descartar cierra.
- **R2. Contar dentro de la placa y confirmar.** Columna `handling_unit_id`, clave con placa, `wms.receipt.handling_unit_invalid`,
  `wms.receipt.handling_unit_damaged`, asiento con placa, `Active`/`Closed` al confirmar, `ReceiptDto` y `ReceiptConfirmationDto`. Pruebas:
  dos operarios en el mismo palet; deshacer en placa no resta lo suelto; sobrante en placa queda `Quarantine` en la placa; placa vacía se
  cierra; confirmar dos veces (SK); el saldo tiene `handling_unit_id` y la placa está en el muelle; ningún `Putaway` ni cruce de lo de la placa.
- **R3. Novedades con placa y etiqueta.** `incidents.handling_unit_id`, resolución con la clave de la placa (`AcceptIntoStock`,
  `ReturnToSupplier`), `LateCount` y `CompleteLot` con placa (y placa `Closed` → suelto), etiqueta con `kind` y orden, ruta de etiquetas de
  la recepción. Pruebas: devolver el sobrante de un palet lo vacía y lo cierra (regla 3); etiqueta de placa ajena → 422.
- **R4. Serie en el conteo** (D-1). `receipt_counts.serial`, reglas de §5.4, `ReceiptKeyDto.serials`. Pruebas: serie requerida, no permitida,
  duplicada, deshacer, ya en stock.
- **R5. Serie al confirmar** (D-1). `SerialUnit.Register`, reutilización desde ubicación virtual, un movimiento por serie, novedades con
  series en el payload y su resolución, `23505` traducido. Pruebas: 3 esperadas y 4 contadas (la cuarta en cuarentena con su serie);
  dos recepciones con la misma serie a la vez.
- **R6. `Putaway` por serie** (sólo con la opción completa de D-1). El `Putaway` de una variante por serie confirma con `serials[]`; el
  ledger mueve cada serie.

Agrupación sugerida (regla de bloques del `CLAUDE.md`): bloque 1 = R1–R3; bloque 2 = R4–R6 si D-1 lo admite.

## 10. Impacto en otros repos y en la documentación

- **App Android (`qep-android`, pantalla de recepción A2).** «Abrir caja / palet» (elige tipo), imprimir o compartir la etiqueta, elegir la
  placa activa al escanear (o escanear su `HU:`, que `by-code` ya resuelve), ver lo contado por placa, y —con D-1— capturar la serie por
  escaneo con deshacer. Tarjeta `[android]` con el contrato al llegar a «Code Review».
- **Consola (`qep-frontend`).** Ficha del documento y de la recepción: placas con su código, tipo y estado; contenido con estado; reimpresión
  de etiquetas. Tarjeta `[frontend]` con el contrato.
- **T4b** (<https://trello.com/c/WIx94cLf>) se desbloquea al llegar esto a «Code Review»; el comentario de desbloqueo lleva el contrato final
  y avisa que debe **recoger las placas `Active` de recepción que ya estén en el muelle** sin tarea (las de antes de T4b).
- **`.claude/rules/wms.md:16`** se corrige en el cierre: la guarda de unidades ya no existe (la retiró T7); se agrega la regla de la placa de
  recepción (orden de bloqueos, `SealAfterReceipt`, lo de la placa no genera `Putaway` hasta T4b).

## 11. Riesgos

1. **Lo de una placa espera en el muelle hasta T4b** (D-4). Si T3b sale antes que T4b y alguien recibe en placas, esa mercancía no se
   almacena ni se asigna (el alocador filtra `handling_unit_id IS NULL`, `wms.md` regla de T5d) hasta que T4b la recoja. Mitigación: la app no
   ofrece «Abrir caja / palet» hasta que T4b esté en producción.
2. **Serie sin salida** (D-1). Hoy ningún camino del WMS saca una variante por serie (asignación, picking, empaque, despacho, conteos), y el
   inventario básico las salta (`InventoryLineFilter.cs:85-87`). Recibirlas con el WMS deja stock que no se vende por ningún lado.
3. **Despliegue con placas `Pallet`** y pods viejos (§8).
4. **`SerialUnit.MoveTo` no verifica el origen** (`InventoryLedger.cs:97-100`): reutilizar una serie desde una ubicación virtual confía en la
   comprobación de §6.4 paso 3, que corre bajo el candado del documento. Dos documentos distintos con la misma serie reutilizada a la vez no
   chocan en ningún índice (la fila ya existe). Mitigación propuesta: `SELECT … FOR UPDATE` de las filas de `serial_units` reutilizadas, por id,
   antes de los saldos (después de las placas).
5. **El `request_hash` de los conteos** cambia con los campos nuevos: un reintento en vuelo durante el despliegue responde como clave
   reutilizada con otro cuerpo. Aceptado (precedente T3a §12).

## 12. Decisiones pendientes del owner

1. **D-1. ¿Series en T3b?** Recomiendo **especificarlas aquí (R4–R5) pero implementarlas junto con la salida por serie**, en una tarjeta
   nueva «WMS: serie de punta a punta» (recepción, almacenamiento, asignación, picking, empaque, despacho). Por qué: hoy el 422
   `wms.serial.required` es honesto; recibir series sin poder almacenarlas ni sacarlas deja stock varado (riesgo 2), y el inventario básico
   tampoco las mueve. Alternativas: (a) R4–R6 ya, aceptando que lo recibido por serie se almacena pero no sale hasta la otra tarjeta; (b)
   R4–R5 ya, y lo recibido se queda en el muelle.
2. **D-2. Origen de la placa: la recepción (`Receipt` + id de la sesión) y no el documento.** Recomiendo **la recepción**: la placa nace en
   una sesión de conteo y descartarla la cierra; el documento se alcanza por la recepción. Alternativa: el documento, que obligaría a decidir
   qué pasa con placas `Building` entre sesiones.
3. **D-3. Lo dañado no entra en placa.** Recomiendo **sí, rechazarlo** (`wms.receipt.handling_unit_damaged`): lo dañado se aparta físicamente
   y espera la decisión del supervisor; dentro de un palet, el `Putaway` de la unidad entera (T4b) llevaría al bin mercancía dañada.
   Alternativa: permitirlo con estado `Damaged` dentro de la placa y que T4b bloquee mover una placa que no esté toda `Received`.
4. **D-4. Lo de una placa no genera `Putaway` hasta T4b y espera en el muelle.** Recomiendo **sí**, con la app sin «Abrir caja / palet» hasta
   que T4b llegue a producción. Por qué: la línea de tarea no tiene placa y T4 mueve sólo suelto; generar un `Putaway` suelto desde una placa
   la rompería (regla 3) y contradice el propósito. Alternativa: unir T3b y T4b en un solo despliegue.
5. **D-5. Sin anidamiento (palet de cajas).** Recomiendo **dejarlo fuera**, como dice la regla 2 de §16.2: el palet es una placa más grande
   que contiene mercancía suelta. Si llega, entra con `parent_id` sin tocar la clave del saldo.
6. **D-6. Sin SSCC.** Recomiendo **dejarlo fuera**: no existe `gs1_company_prefix` en el código, nadie lo pidió con un caso, y la numeración
   de la referencia serial quedó pendiente en la arquitectura (§23.3). Si un cliente lo exige, va en su tarjeta con el ajuste por empresa en
   `wms.settings`.
7. **D-7. El `HU:` no se registra en `wms.identifiers`.** Recomiendo **no registrarlo**, como T7 (D-9): `by-code` ya busca en
   `handling_units.code` y una segunda copia sería otra fuente de verdad. Se revisa cuando llegue el SSCC.
8. **D-8. Ruta de etiquetas de la recepción.** Recomiendo **una ruta propia** (`POST /receipts/{id}/handling-units/labels`,
   `wms.receipt.perform`) en vez de abrir la de empaque a dos permisos: cada ruta tiene una política, como el resto del WMS. Alternativa:
   cambiar la política de `POST /handling-units/labels` a `wms.document.read`.
9. **D-9. `serial_units` sin columna de placa.** Recomiendo **sin columna en T3b**: la placa de una serie ya está en su saldo y en su último
   movimiento; la columna sólo sirve para listar series por placa, que ninguna pantalla pide todavía. Entra con la tarjeta de D-1 si la pide.
10. **D-10. Sin «no sé la serie».** Recomiendo **no crear `SerialMissing`**: un producto por serie sin serie legible se aparta y no se cuenta;
    una novedad nueva necesita tipo, catálogo, `CHECK` y su resolución, para un caso que nadie ha reportado.
11. **D-11. Placa `Closed` en un conteo tardío aceptado: entra suelto.** Recomiendo **sí** (§6.6): reabrir una placa cerrada rompe «su código
    no se reutiliza», y rechazar el conteo lo dejaría imposible de aceptar.

## 13. Al criterio del constructor

Nombres de índices y FKs, forma exacta de los records, tope de placas `Building` por recepción si hace falta, la métrica de placas abiertas,
y el texto de la etiqueta («Caja» / «Palet»).
