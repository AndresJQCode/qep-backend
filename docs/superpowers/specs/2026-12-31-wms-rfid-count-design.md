# 974 - WMS: comparar y registrar el conteo por RFID de una estantería

- **Tarjeta:** 974 (`[backend]`), https://trello.com/c/7ePJTLfK · **Clase:** compleja
- **Rama:** `feature/wms-rfid-count-974` (sale de `develop`)
- **Habilita:** https://trello.com/c/erEeuMLA (`[android]`). **Le sigue:** https://trello.com/c/e9i9e8GO (rebanada 2, no se hace aquí)

## Qué y por qué

La app de bodega va a leer con RFID todas las etiquetas de una estantería. Se pide comparar esa lectura con las existencias y, con la
diferencia confirmada, proponer el ajuste. Hoy el conteo (`Count`) sólo nace de una novedad y revisa una ubicación y un producto.

Pedido literal del owner (respuestas en la necesidad, 2026-12-31):

> P0 «¿El conteo por RFID va por estantería o total de bodega?» → Por estantería
>
> P5 «¿Tu inventario está separado por niveles, o cada estantería es una sola ubicación?» → si  cada estanteria tiene niveles y cada nivel tiene 4 slot
>
> APROBADO.

Criterios de aceptación (texto de la tarjeta; la numeración es de este spec):

- **CA-1.** Una etiqueta vale 1 unidad del inventario; repetida en el cuerpo cuenta una vez.
- **CA-2.** Lo esperado suma las existencias del producto en todo lo que cuelga de la estantería, y la respuesta nunca lo dice: sólo si
  cuadra.
- **CA-3.** Producto con diferencia, en un solo slot, un lote y un estado: queda un ajuste propuesto, y las existencias no cambian hasta
  aprobarlo.
- **CA-4.** Producto con diferencia en varios slots, lotes o estados: se informa y no se propone ajuste.
- **CA-5.** Un producto sin etiquetas registradas sale sin etiquetar y no propone faltante, salvo que venga en `quantities`.
- **CA-6.** Un producto con etiquetas registradas y ninguna leída sí es una diferencia.
- **CA-7.** Un producto por serie o no esperado se informa y no propone ajuste.
- **CA-8.** Repetir el envío con la misma llave no duplica el conteo ni el ajuste.
- **CA-9.** Cada conteo queda guardado con quién, qué estantería, cuándo y su resultado. Migración sólo aditiva.
- **CA-10.** Otro tenant no ve ni afecta etiquetas, estanterías ni conteos.

Fuera de esta rebanada: crear tareas «Contar» por slot y ubicar un producto no esperado (rebanada 2). Conteos asignados o programados.

Prototipo: no hay; ver el Recorrido de la necesidad, `2-lectura`, `3-resultado` y `4-enviado`.

Necesidad: https://trello.com/c/wGTCYyvJ. Rebanada 1 de 2.

Evidencia: ninguna

## Diseño

**Términos** (de la tarjeta; `docs/glosario.md` se pone al día al cerrar la rama, no en ella):

- **Conteo por RFID** (`RfidCount`): Lectura de las etiquetas de una **Estantería** para comparar lo que hay con las existencias. nuevo
- **Estantería** (`Rack`): Mueble de la bodega con niveles, y cada nivel con **Slots**. nuevo
- **Slot** (`Bin`): Puesto de un nivel de la **Estantería** donde se guarda la mercancía. nuevo

En prosa, «etiqueta RFID»: el glosario ya usa **Etiqueta** para la marca de los clientes. En el código, `Rack` y `Bin` son los valores
que ya existen en `LocationKind`.

### Piezas

| Capa | Pieza | Patrón |
| --- | --- | --- |
| Domain, `Warehousing` | `Warehouse.PhysicalSubtreeOf` | Consulta del agregado sobre su árbol |
| Domain, `Inventory` | `StockOnHand` | Record: una clave de saldo y su cantidad |
| Domain, `Control` | `RfidCountRules`, `RfidCountStatus` | Regla pura, como `BlindCount` |
| Domain, `Control` | `RfidCount`, `RfidCountLine` | Agregado inmutable con fábrica, como `IntelligenceAiRequest` |
| Application, `Control` | `CountVarianceProposer` | Servicio que se **extrae** de `CountVerificationHook` y que usan los dos conteos |
| Application, `Control` | `PreviewRfidCount`, `SubmitRfidCount` | Query y command propios con validador de FluentValidation |
| Application, `Control` | `RfidCountReader`, `RfidCountVariants`, `RfidCountLock`, `RfidCountDtos`, `IRfidCountRepository` | Lectura compartida, memo de Catalog, clave del candado, contrato y puerto |
| Infrastructure | `RfidCountModel`, `RfidCountRepository`, migración `AddRfidCounts` | Modelo EF por archivo |
| Api | `RfidCountEndpoints` | Cuelga del grupo `/wms`; `RequireIdempotencyKey()` en el envío |
| Bootstrapper | `WmsRegistration` | Los dos handlers. Sin permiso ni política nuevos: `wms.count.perform` ya existe |

`Control` puede ver `Inventory` y `Warehousing` (`WmsLayerTests.DomainAreasOnlyDependDownwards`). No hay SQL nuevo entre módulos: Catalog
se lee por `IWmsCatalogReader`.

### Contrato HTTP

Bajo `/api/v1/tenants/{tenantId}/wms/warehouses/{warehouseId}`, permiso `wms.count.perform`. Las dos rutas responden 200.

`POST /rfid-counts/preview`. No escribe y no pide `Idempotency-Key`:

```json
{ "locationId": "…", "epcs": ["E28011700000021902C74370"] }
{ "items": [{ "variantId": "…", "productName": "Cuido X", "variantName": "20 kg", "code": "CX-20", "tagsRead": 18, "status": "Differs" }], "unknownTags": 2 }
```

`POST /rfid-counts`, con `Idempotency-Key` (UUID):

```json
{ "locationId": "…", "epcs": ["…"], "quantities": [{ "variantId": "…", "quantity": 12 }], "occurredAt": "2026-12-31T15:00:00Z", "deviceId": "c72-01" }
{ "items": [{ "variantId": "…", "productName": "…", "variantName": "…", "code": "…", "tagsRead": 18, "status": "Differs", "adjustmentNumber": "ADJ-20261231-0001" }], "unknownTags": 2 }
```

| Campo | Tipo | Regla |
| --- | --- | --- |
| `locationId` | uuid | Ausente llega como `Guid.Empty`: 404 `wms.location.not_found` |
| `epcs` | string[] | **Obligatorio**, de 0 a 2.000 medidos antes de quitar repetidos; el formato de `/rfid-tags`. `[]` vale: nada leído |
| `quantities` | objeto[] | Ausente o `null` es `[]`. Hasta 500, sin `variantId` repetido |
| `quantities[].variantId` | uuid | Tiene que existir en el catálogo de la empresa |
| `quantities[].quantity` | decimal | **Obligatorio**, de 0 a menos de 10^12 (en la revisión: 10^12 desborda `numeric(18,6)`), con los decimales del perfil (`BaseUomPrecision`; sin perfil, `VariantLogisticsProfile.DefaultPrecisionFor(SalesUnit)`) |
| `occurredAt` | fecha con zona | **Obligatorio** |
| `deviceId` | string | **Obligatorio**, hasta 64 (`MustBeADeviceId`) |
| `items[].tagsRead` | int | Etiquetas RFID distintas leídas de ese producto. No cambia aunque venga en `quantities` |
| `items[].adjustmentNumber` | string o `null` | Sólo en el envío |
| `unknownTags` | int | EPC distintos sin registrar, o de una variante que ya no está en Catalog |

`items` va por `productName`, `variantName` y `code`, sin distinguir mayúsculas, y luego por `variantId`.

`status`, por nombre:

| Valor | En la app | Cuándo |
| --- | --- | --- |
| `Matches` | Cuadra | Lo contado es igual a lo esperado |
| `Differs` | No cuadra | Lo contado es distinto de lo esperado |
| `Untagged` | Sin etiquetar | Tiene existencias en la estantería, ninguna etiqueta RFID registrada en la empresa y no viene en `quantities` |
| `Unexpected` | No debería estar aquí | Se leyó, o se escribió una cantidad mayor que 0, y no tiene existencias en la estantería |
| `SerialTracked` | Por serie | El perfil de la variante controla por serie. Gana a los demás |

**Errores, en el orden en que se comprueban:**

1. 403 sin cuerpo: la política (sin permiso, o módulo apagado).
2. 413 sin cuerpo: Kestrel, al leer el cuerpo.
3. Sólo el envío: 403 `authorization.denied` si el tenant de la ruta no es el activo; 428 `wms.idempotency_key_required`; 409
   `wms.idempotency_key_reused` si la llave se repite con otro cuerpo; o la respuesta guardada.
4. 403 `authorization.denied`: el handler revalida tenant y permiso.
5. 422 `validation.failed`, con `errors`: `epcs`, `epcs[3]`, `quantities`, `quantities[0]`, `quantities[0].quantity`, `occurredAt`, `deviceId`.
6. Sólo el envío: 403 sin membresía activa; 422 `wms.movement.occurred_at_out_of_range` fuera de `[ahora − 30 días, ahora + 5 min]`.
7. 404 `wms.warehouse.not_found`; 404 `wms.location.not_found` (no existe, es de otra bodega o de otra empresa: la misma respuesta).
8. 422 `wms.rfid_count.location_not_rack`: la ubicación no es `Rack`.
9. Sólo el envío: 422 `validation.failed` con `errors["quantities[0].variantId"]` si Catalog no conoce la variante (la de otra empresa
   responde igual), o `errors["quantities[0].quantity"]` si trae más decimales de los que admite.

Ningún mensaje de error lleva cantidades del sistema.

**Lo que el contrato aprobado no nombraba:** `wms.warehouse.not_found`, `wms.movement.occurred_at_out_of_range` y
`wms.idempotency_key_reused`. Los tres ya existen y son los que dan las rutas vecinas. No se cambia ni se quita nada aprobado.

**Topes.** Cuerpo: 512 KB en las dos rutas (`RequestSizeLimitAttribute`). El envío válido más grande pesa unos 300 KB: 2.000 EPC de 124
caracteres son 254 KB y 500 cantidades, unos 45 KB. Tasa: ninguno propio, como el resto de `/wms`.

### Qué es «lo esperado»

- **Ubicaciones:** `Warehouse.PhysicalSubtreeOf(rack)`: la estantería misma (puede guardar mercancía si se configuró así) y todos sus
  descendientes, en cualquier estado (`Active`, `Blocked` y `Counting`): la mercancía está ahí físicamente. Se excluyen las virtuales; hoy
  ninguna puede colgar de una estantería (nacen en la raíz), pero el filtro va explícito. `HANDLING` y la general también viven en la raíz.
- **Cantidad:** `on_hand`, la física. Lo reservado **cuenta**: apartado no es retirado. Suma todos los dueños, estados de saldo y lotes, y
  tanto lo suelto como lo que está en placas.
- **Saldos en 0:** se leen sólo las filas con `on_hand <> 0`. Un producto con fila en 0 no tiene existencias: si no se leyó ni vino en
  `quantities`, no sale; si se leyó, es `Unexpected`.
- **Universo de productos:** los que tienen existencias en la estantería, más los de las etiquetas RFID leídas, más los de `quantities`.

### La regla (`RfidCountRules.Evaluate`)

Pura, un producto a la vez, en este orden:

1. Por serie → `SerialTracked`.
2. Sin existencias → `Unexpected` si `tagsRead > 0` o la cantidad escrita es mayor que 0; si no, `Matches` (escribieron 0 y hay 0).
3. Sin cantidad escrita y sin ninguna etiqueta RFID registrada → `Untagged`.
4. `contado = cantidad escrita ?? tagsRead`. Igual a lo esperado → `Matches`; distinto → `Differs`.

La cantidad escrita **reemplaza** a lo leído, no se suma. Se comparan decimales: con 2,5 en el sistema y 3 etiquetas RFID leídas es
`Differs`, porque cada etiqueta RFID vale 1.

**Clave ajustable.** Sólo en `Differs` y sólo si las existencias del producto en la estantería son **una** fila de saldo y es suelta: un
dueño, un slot, un lote, un estado y sin placa. En cualquier otro caso `AdjustableKey` es `null` y no se propone nada.

| Caso | Resultado |
| --- | --- |
| `quantities` de un producto sin etiquetar | Se compara; puede proponer ajuste |
| `quantities` de uno por serie | `SerialTracked`; la cantidad se guarda y no propone |
| `quantities` de uno sin existencias ahí | `Unexpected` si es mayor que 0; no propone |
| `quantities` de una variante desconocida o de otra empresa | 422, no se guarda nada |
| Etiqueta RFID de una variante borrada | Cuenta en `unknownTags`, como en `lookup` |
| Existencias de una variante que Catalog ya no conoce | No sale. No debería pasar: `CatalogVariantUsageChecker` impide borrarla con saldo |
| Etiquetas RFID registradas sólo para algunos bultos | `Differs`: el operario corrige con `quantities` |

### El ajuste

**Uno por producto.** `CountVarianceFreshness`, `approve`, `post` y `reject` buscan **una** `CountVariance` por ajuste
(`FindByAdjustmentAsync`) y ésta guarda **una** clave con su `ExpectedQty`. Un ajuste por conteo dejaría sin revisar todas las claves menos
una.

**`CountVarianceProposer`** es lo que hoy hace `CountVerificationHook.EvaluateAsync` desde que hay diferencia: numerar el ajuste, armarlo con
`BlindCount.Split`, auditar `wms.adjustment.proposed`, numerar la novedad `CountVariance`, enlazarla con `AttachAdjustment` y agregar los dos.
Se extrae, y el gancho lo llama con una sola diferencia. El comportamiento del `Count` no cambia: mismos textos, auditoría y orden de números.

El conteo por RFID lo llama con:

- `Key` = la clave ajustable y `OnHand` = su saldo. Si el slot es un muelle de recepción (`warehouse.IsReceiving`), `OnHand` lleva también el
  otro estado de `BlindCount.StatusesCountedWith` en 0: es lo que la frescura sumará después.
- Nota del ajuste `Conteo por RFID de {rack.Code}`; nota de la novedad `Conteo por RFID de {rack.Code}: contó {n} y el sistema tenía {m}.`
- `SourceTaskId` y `SourceTaskLineId` nulos, `DeviceId` el del envío y **`OperationKey` nulo**: `wms.incidents` tiene un índice único por
  `(tenant_id, operation_key)`, y un conteo deja varias novedades con la misma llave. La repetición ya la cubre el recibo.
- Auditoría: los campos de siempre, con `source = rfid_count`, `rfidCountId` y `rackCode` en vez de `taskNumber`.

**Quien contó no aprueba, tampoco quien reutilizó el ajuste.** `EnsureNotInvolvedInApproval` compara `ReportedBy`, que es quien propuso.
`ApproveAdjustmentHandler` suma además los `counted_by` de todo `RfidCount` del tenant con una línea que apunte a ese ajuste
(`IRfidCountRepository.ListCountersOfAdjustmentAsync`). Cambiado en la revisión: el conteo que repite la diferencia de otro recibe su
ajuste, y sin esto su autor lo aprobaba (DA-17, DA-47). Contradice «la aprobación de ajustes no cambia» del contrato: se tocó porque la
reutilización, que el contrato sí pide, abre ese hueco; el código de error y el resto de la aprobación quedan igual.

Lo que ya funciona sin tocarlo, con `SourceTaskId` nulo:
`post` resuelve la novedad y `reject` la rechaza; y si el saldo de la clave cambió, la frescura rechaza el ajuste y abre un `Count` de ese
slot, con el texto «desde el conteo anterior».

**Ajuste ya abierto para la misma clave.** Antes de proponer se leen las `CountVariance` abiertas (`Open` o `InReview`) de esas variantes:

- Misma clave, mismo `ExpectedQty` y mismo `ActualQty` → es la misma diferencia: no se crea otro y `adjustmentNumber` es el del que ya
  existe, venga de un `Count` o de otro conteo por RFID, esté `Proposed` o `Approved`. Si hubiera varios, el de número menor.
- Sólo se reutiliza si el `OccurredAt` de ese ajuste sigue en la ventana de `LedgerEntryRules`; si ya salió, se propone uno nuevo (cambiado
  en la revisión: el viejo no se puede contabilizar y contar otra vez no dejaba salida).
- Cualquier otra → se propone uno nuevo y el viejo no se toca. No se pueden contabilizar los dos: al contabilizar el primero cambia el
  saldo y la frescura rechaza el otro.

### Tablas

`wms.rfid_counts`:

| Columna | Tipo | Nota |
| --- | --- | --- |
| `id` | `uuid`, PK | `Guid.CreateVersion7()`, `ValueGeneratedNever` |
| `tenant_id` | `uuid` | |
| `warehouse_id` | `uuid` | `FK_rfid_counts_warehouse`, `RESTRICT` |
| `rack_id` | `uuid` | `FK_rfid_counts_rack` a `wms.locations`, `RESTRICT` |
| `counted_by` | `uuid` | **Membresía** (`WmsCaller`) |
| `device_id` | `varchar(64)` | |
| `occurred_at`, `recorded_at` | `timestamptz` | La hora del celular y la del servidor |
| `unknown_tags` | `integer` | |

`wms.rfid_count_lines`, sin `tenant_id`, como `adjustment_lines`:

| Columna | Tipo | Nota |
| --- | --- | --- |
| `id` | `uuid`, PK | |
| `rfid_count_id` | `uuid` | `FK_rfid_count_lines_count`, `CASCADE` |
| `variant_id` | `uuid` | Referencia blanda a Catalog, sin FK |
| `tags_read` | `integer` | |
| `manual_qty` | `numeric(18,6)`, nula | La de `quantities` |
| `expected_qty` | `numeric(18,6)` | Lo que el sistema tenía. **Ningún DTO lo lleva** |
| `status` | `varchar(32)` | `CK_rfid_count_lines_status` con los cinco valores |
| `adjustment_id` | `uuid`, nula | El propuesto o el reutilizado; sin FK, como `incidents.adjustment_id` |

- Índices: `IX_rfid_counts_tenant_occurred` (`tenant_id, occurred_at`), `IX_rfid_counts_warehouse` (`warehouse_id`), `IX_rfid_counts_rack`
  (`rack_id`), `IX_rfid_count_lines_count_variant` único (`rfid_count_id, variant_id`), e **`IX_rfid_tags_tenant_variant`**
  (`tenant_id, variant_id`) sobre `wms.rfid_tags`: «¿la variante tiene alguna etiqueta RFID?» hoy recorrería todas las de la empresa. Y,
  agregado en la revisión, `IX_rfid_count_lines_adjustment` (`adjustment_id`, parcial `adjustment_id IS NOT NULL`): la aprobación busca
  quién contó por ese ajuste.
- Migración `AddRfidCounts`: el `Up` sólo trae `CreateTable` y `CreateIndex`. **Aditiva**: un pod viejo no conoce las tablas. No borra ni
  transforma datos. El índice sobre `rfid_tags` frena sus escrituras mientras se crea; la tabla es nueva y chica.
- Los EPC no se guardan: la tarjeta pide el resultado.
- `FK_rfid_counts_rack` entra en `WmsDbContext.LocationReferenceForeignKeys` y `rfid_counts` en `LayoutElementUsageProbe`: una estantería
  con conteos no se borra, y responde el código que ya dan las demás referencias.
- `rfid_counts` entra en `WmsTenantDataPurger` antes de `locations`, y `counted_by` en `WmsUserReferenceProbe`.

**Aislamiento.** El módulo no usa RLS: política, handler (`WmsAuthorization.EnsureAsync`) y `tenant_id` en cada consulta. La estantería se
busca dentro de la bodega del tenant, así que la de otra empresa no existe.

### Flujo del envío (`SubmitRfidCountHandler`)

1. `EnsureAsync` con `CountPerform` y `warehouseId`; validador; `WmsCaller.RequireAsync`; `now = clock.UtcNow`;
   `LedgerEntryRules.EnsureOccurredAtInWindow(occurredAt, now)`.
2. Bodega con su árbol, estantería y `Kind == Rack` (lo comparten los dos handlers en `RfidCountRack.ResolveAsync`).
3. `day = numberingDay.OfAsync(...)`: se pide **antes** del candado porque abre la conexión de Tenancy.
4. Primera lectura con `RfidCountReader.ReadAsync`, sin candado. Trae de Catalog las variantes que hacen falta y valida `quantities`.
5. `await using` de `BeginTransactionAsync` y, como **primera** sentencia, `LockAsync(RfidCountLock.KeyFor(tenantId, rackId))`.
6. Segunda lectura: la única que decide. Catalog sólo se consulta si apareció una variante que no se había pedido (`RfidCountVariants`
   recuerda las pedidas, como `OtherVariants` en `AssignRfidTagsHandler`).
7. `Evaluate` por producto. Con las que tienen clave ajustable: se buscan las `CountVariance` abiertas, se separan las reutilizadas y el
   resto va en **una** llamada a `CountVarianceProposer.ProposeAsync`.
8. `RfidCount.Create` con todas las líneas, `IOperationReceipts.Record(dto)` y `SaveChangesAsync`. Todo en la misma transacción. Un
   conteo sin productos también se guarda.

El preview hace 1 (sin membresía ni fecha), 2, 4 y `Evaluate`: sin transacción, candado, recibo ni `SaveChangesAsync`. No crea perfiles
(`IVariantProfileRepository.ListAsync`, no `GetOrCreateDefaultAsync`); sin perfil, la variante no se controla por serie y la precisión sale de `DefaultPrecisionFor`, como en `VariantProfileRepository`.

`RfidCountReader` hace a lo sumo cinco consultas, sin importar cuántos productos haya: etiquetas RFID leídas, saldos del subárbol, variantes
con etiqueta registrada, perfiles y Catalog.

### Concurrencia

- **Dos envíos de la misma estantería:** el candado `rfid-count:{tenantId:N}:{rackId:N}` los pone en fila. El segundo lee después de que el
  primero confirmó, encuentra la misma diferencia y reutiliza su ajuste. Con la **misma llave**, el segundo choca con la PK del recibo,
  `await using` deshace lo suyo y el filtro devuelve la respuesta del primero.
- **Con el candado puesto no se abre otra conexión** (regla de las etiquetas RFID): por eso los pasos 3 y 4 van antes.
- **Orden de candados:** `rfid-count` → `adj-seq` → `incident-seq`. No se toman filas de tareas, `count-key` ni saldos. La rebanada 2 agrega
  `count-key` y el `Count` abierto entre `rfid-count` y las numeraciones, y `task-seq` al final: es el orden que ya pide `wms.md`.
- **Entre calcular y proponer:** un picking puede mover el saldo. No se bloquean saldos: `ExpectedQty` guarda el que se usó, y la frescura
  rechaza el ajuste al aprobar o contabilizar si ya no es el mismo.
- **Entre leer con el lector y enviar:** se compara con el saldo **del momento del envío**, no con el de `occurredAt`, igual que el `Count`.
  Un movimiento en ese intervalo puede dar una diferencia falsa; por eso la app ofrece repetir la lectura y el ajuste lo aprueba otra persona.
- **Contra un `Count` que cierra a la vez:** pueden quedar dos ajustes de la misma clave. Sólo uno se puede contabilizar.
- **Numeración:** `NextNumberAsync` cuenta filas de la base, así que dos llamadas sin guardar en medio dan el **mismo** número. Se agrega
  `NextNumbersAsync(tenantId, today, count)` a los dos repositorios, con un solo candado, como `IWarehouseTaskRepository.NextNumbersAsync`.

### Idempotencia, auditoría y outbox

- `RequireIdempotencyKey()`, cuerpo con `IIdempotentRequest` y `IOperationReceipts.Record`. El recibo vive 45 días y `occurredAt` admite 30:
  un reintento más viejo que el recibo lo frena la fecha.
- Contar no se audita: la historia es la fila de `rfid_counts`, como `receipt_counts`. El ajuste propuesto sí, desde `CountVarianceProposer`.
- Outbox y tiempo real: no aplica. Proponer un ajuste no publica nada hoy, y ningún módulo reacciona a un conteo.

### Que la respuesta no diga lo esperado

`expected_qty` no está en ningún DTO, tampoco en el recibo. Tampoco viajan la diferencia, su signo, el número de slots ni el motivo de no
haber propuesto ajuste. Los mensajes de error no llevan cantidades y no se escribe ningún log con ellas. Los DTO del envío y del preview se
arman desde `RfidCountResult` con un mapeo explícito, y una prueba compara el conjunto exacto de propiedades del JSON. Lo que se ve con
`wms.document.read` en `/adjustments` y `/incidents` no cambia: es igual con el `Count` de hoy.

### Lo que un criterio no alcanza

CA-3 pide el ajuste con «un solo slot, un lote y un estado». Hay dos casos que lo cumplen y **no** lo proponen, porque el camino de ajustes no
los representa: mercancía **dentro de una placa** (`AdjustmentLine` y la frescura sólo conocen saldo suelto) y el mismo producto de **dos
dueños** (un ajuste es de un dueño). Salen `Differs` sin `adjustmentNumber`.

Tampoco lo propone una fila con **saldo negativo**, que el inventario básico puede dejar en una ubicación de la estantería (cambiado en la
revisión): la novedad no admite cantidades negativas y un solo producto tumbaba el conteo entero. Sale `Differs` sin `adjustmentNumber`.

### Decisiones

- Decisión tomada: lo esperado es `on_hand` de todos los estados, reservado y placas incluidos; alternativa: sólo `Available` sin reservar; se deshace con: cambiar la consulta de saldos; fuente: `StockReadQueries.FindOnHandAsync` (el `Count` compara con lo físico) y CA-2.
- Decisión tomada: cuentan las ubicaciones bloqueadas y en conteo, y la estantería misma; alternativa: sólo `Bin` activos; se deshace con: un filtro en `PhysicalSubtreeOf`; fuente: `Location.cs`, `LocationStatus.cs` y el árbol de `Warehouse.cs`.
- Decisión tomada: un ajuste y una `CountVariance` por producto; alternativa: un ajuste por conteo con una línea por producto; se deshace con: rehacer la frescura para varias claves; fuente: `CountVarianceFreshness.CountedKeyOf` e `IIncidentRepository.FindByAdjustmentAsync`.
- Decisión tomada: extraer `CountVarianceProposer` del gancho del `Count`; alternativa: copiar ese bloque en el handler; se deshace con: volver a ponerlo en el gancho; fuente: `CountVerificationHook.cs` y `docs/atajos.md` del plugin (duplicar es un atajo).
- Decisión tomada: reutilizar el ajuste abierto sólo si clave, esperado y contado son iguales, y si no proponer otro; alternativa: rechazar el viejo y reemplazarlo; se deshace con: cambiar esa rama del handler; fuente: `Adjustment.cs` (el viejo puede estar `Approved`), `PostAdjustment.ReturnWhatSurvivesTheCountAsync` (cuelga de la novedad vieja) y `CountVarianceFreshness`.
- Decisión tomada: con mercancía en placa o de varios dueños se informa y no se propone; alternativa: agregar placa a la línea de ajuste; se deshace con: esa columna, el posteo y la frescura; fuente: `AdjustmentLine.cs`, `AdjustmentPosting.cs` y `handling_unit_id IS NULL` en `StockReadQueries.cs`.
- Decisión tomada: `SerialTracked` gana a los demás estados; alternativa: que gane `Unexpected`; se deshace con: invertir dos ramas de `RfidCountRules`; fuente: la tarjeta de la rebanada 2, donde uno no esperado admite slot y uno por serie nunca crea nada.
- Decisión tomada: la cantidad escrita reemplaza a lo leído; alternativa: sumarla; se deshace con: cambiar una línea de la regla; fuente: el contrato («las corregidas a mano»).
- Decisión tomada: una cantidad escrita en 0 de un producto sin existencias ni lecturas es `Matches`; alternativa: `Unexpected`; se deshace con: quitar esa condición; fuente: la tarjeta define «no esperado» como «se leyó y no tiene existencias ahí».
- Decisión tomada: `epcs` vacío vale y `epcs` ausente es 422; alternativa: exigir al menos uno, como `/rfid-tags`; se deshace con: el mínimo del validador; fuente: CA-6 y el riesgo de que un cuerpo mal armado se lea como «no hay nada».
- Decisión tomada: `quantity` ausente es 422; alternativa: tomarla como 0; se deshace con: quitar el `NotNull`; fuente: un `decimal` no nulo llegaría en 0 y propondría dar de baja todo.
- Decisión tomada: una variante desconocida en `quantities` es 422 `validation.failed` con su campo; alternativa: `wms.profile.variant_unknown`; se deshace con: cambiar la excepción; fuente: los errores aprobados en la tarjeta y `WarehouseShiftSchedules.cs` (el handler lanza `ValidationException`).
- Decisión tomada: hasta 500 cantidades por envío; alternativa: 2.000; se deshace con: la constante; fuente: `Adjustment.MaxLines` y `RfidEpcRules.MaxPerRequest`.
- Decisión tomada: tope de 512 KB en las dos rutas; alternativa: 256 KB en el preview; se deshace con: la constante; fuente: `RfidTagEndpoints.cs`, que deja el doble del lote más grande.
- Decisión tomada: guardar `expected_qty` en la línea sin devolverlo nunca; alternativa: no guardarlo, como la línea del `Count`; se deshace con: dejar de escribirlo; fuente: `incidents.expected_qty`, que ya lo guarda, y CA-9: sin él, una diferencia sin ajuste no se puede explicar después.
- Decisión tomada: `rack_id` con FK `RESTRICT`; alternativa: referencia blanda con copia del código; se deshace con: una migración que quite la FK; fuente: `FK_incidents_location` y `WmsDbContext.LocationReferenceForeignKeys`.
- Decisión tomada: un candado por estantería; alternativa: `count-key` por cada clave; se deshace con: cambiar el handler, sin tocar el esquema; fuente: `RfidTagLock.cs` y el orden de candados de `wms.md`.
- Decisión tomada: comparar con el saldo del envío; alternativa: reconstruir el saldo a `occurredAt` desde el ledger; se deshace con: otra lectura en `RfidCountReader`; fuente: `CountVerificationHook.EvaluateAsync` y el supuesto «Contar exige señal».
- Decisión tomada: no guardar los EPC leídos; alternativa: un `jsonb` por conteo; se deshace con: una columna nueva; fuente: CA-9 pide el resultado y la necesidad aplaza guardar el slot de cada etiqueta.
- Decisión tomada: el envío responde 200, sin id del conteo; alternativa: 201 con `Location`; se deshace con: cambiar el `Results`; fuente: `RfidTagEndpoints.cs` y que no hay ruta para leer un conteo.

### Alternativas descartadas

- **Camino corto: que el handler arme `Adjustment` por su cuenta, sin `CountVariance`.** Compila y cumple CA-3 a la vista, pero sin la novedad
  no hay frescura ni separación de funciones: quien contó aprobaría un ajuste viejo.
- **Crear un `Count` con todas las líneas y cerrarlo en el acto:** ensucia la cola de tareas y la productividad con trabajo que nadie tomó, y
  un `Count` cuenta slot por slot, que es justo lo que el lector no sabe.
- **Llamar `NextNumberAsync` y `FlushAsync` por producto:** funciona, con tres idas a la base por cada diferencia.
- **Calcular lo esperado con `/stock`:** la vista pagina y mezcla reservas de demanda.
- **`GET` para el preview:** 2.000 EPC no caben en una URL.

## Código a imitar

`W/` es `src/Modules/Wms/`, `U/` es `tests/Modules/Wms/Modules.Wms.UnitTests/` e `I/` es `tests/Modules/Wms/Modules.Wms.IntegrationTests/`.

| Pieza nueva | Archivo |
| --- | --- |
| `PhysicalSubtreeOf` | `W/Modules.Wms.Domain/Warehousing/Warehouse.cs` (`RebuildPaths`) |
| `RfidCountRules` | `W/Modules.Wms.Domain/Control/BlindCount.cs` |
| `RfidCount` y sus líneas | `W/Modules.Wms.Domain/Control/Adjustment.cs` y `AdjustmentLine.cs` |
| `CountVarianceProposer` | `W/Modules.Wms.Application/Incidents/CountVerificationHook.cs` (de ahí sale) |
| `NextNumbersAsync` | `W/Modules.Wms.Infrastructure/Persistence/WarehouseTaskRepository.cs` (`NumbersAsync`) |
| `PreviewRfidCount.cs` | `W/Modules.Wms.Application/Warehousing/LookupRfidTags.cs` |
| `SubmitRfidCount.cs` y `RfidCountVariants` | `W/Modules.Wms.Application/Warehousing/AssignRfidTags.cs` |
| `occurredAt` y `deviceId` | `W/Modules.Wms.Application/Tasks/CountTaskLine.cs` |
| Error de campo desde el handler | `W/Modules.Wms.Application/Shifts/WarehouseShiftSchedules.cs` |
| `RfidCountLock` | `W/Modules.Wms.Application/Warehousing/RfidTagLock.cs` |
| Saldos de un subárbol | `W/Modules.Wms.Infrastructure/Persistence/WarehouseLayoutReadStore.cs` (`ListBalancesAsync`) |
| `RfidCountModel` | `W/Modules.Wms.Infrastructure/Persistence/IncidentModel.cs` |
| `RfidCountRepository` | `W/Modules.Wms.Infrastructure/Persistence/RfidTagRepository.cs` |
| `RfidCountEndpoints` | `W/Modules.Wms.Api/RfidTagEndpoints.cs` |
| Rutas y validadores | `U/Warehousing/RfidTagRoutesTests.cs` y `RfidTagValidatorTests.cs` |
| Dobles de los puertos | `U/Warehousing/RfidTagWorld.cs` |
| API, idempotencia y carrera | `I/RfidTagApiTests.cs` |
| Árbol con estantería | `I/LayoutTestSupport.cs` (`ArrangePlanAsync`) |
| Aprobar y contabilizar | `I/Incidents/CountVarianceAdjustmentTests.cs` y `CountVarianceStaleApiTests.cs` |
| 413 y pool chico | `I/RfidTagKestrelTests.cs` e `I/RfidTagPoolTests.cs` |

## Reglas del repo que aplican

- `CLAUDE.md`: aislamiento en doble capa; validador aunque el dominio valide; el `Up` nunca borra datos; TDD con evidencia; auditoría en la
  misma transacción; BFF; español tuteando en lo que lee una persona.
- `.claude/rules/wms.md`: el `Count` es a ciegas y ningún DTO del operario lleva lo esperado; `CountVariance` la cierra su ajuste; se comparan
  membresías; orden de candados; recibo antes de `SaveChangesAsync`; `await using` de la transacción; con el candado puesto no se abre otra
  conexión; ventana de `occurredAt`; nada escribe `stock_balances` fuera del ledger.
- `.claude/rules/build-y-despliegue.md`: expand/contract; migración con el factory de diseño, sin `--startup-project`.
- `.claude/rules/pruebas-y-entorno-local.md`: lo que no toca base ni HTTP va en `UnitTests`; en integración, `RentAsync()`; host propio sólo con
  su motivo escrito.
- `.claude/rules/sql-entre-modulos.md`: se leyó y no se activa: no hay SQL entre módulos nuevo.
- `tests/ArchitectureTests/ArchitectureTests/WmsLayerTests.cs`: capas y áreas del dominio. No se modifica.

## Archivos

Crear:

- `W/Modules.Wms.Domain/Inventory/StockOnHand.cs`: `StockKey` y su cantidad.
- `W/Modules.Wms.Domain/Control/RfidCountStatus.cs`: los cinco estados.
- `W/Modules.Wms.Domain/Control/RfidCountRules.cs`: `RfidCountFacts`, `RfidCountResult` y la regla pura.
- `W/Modules.Wms.Domain/Control/RfidCount.cs` y `RfidCountLine.cs`: el conteo guardado.
- `W/Modules.Wms.Application/Control/CountVarianceProposer.cs`: `CountVarianceDraft`, `ProposedCountVariance` y el servicio extraído.
- `W/Modules.Wms.Application/Control/RfidCountDtos.cs`: cuerpos, respuestas y mapeo.
- `W/Modules.Wms.Application/Control/RfidCountRack.cs`: resolver bodega, estantería y subárbol.
- `W/Modules.Wms.Application/Control/RfidCountReader.cs`: la lectura compartida y `RfidCountVariants`.
- `W/Modules.Wms.Application/Control/RfidCountLock.cs`: la clave del candado.
- `W/Modules.Wms.Application/Control/IRfidCountRepository.cs`: el puerto (`void Add(RfidCount count)` y, desde la revisión,
  `ListCountersOfAdjustmentAsync(tenantId, adjustmentId, ct)`).
- `W/Modules.Wms.Application/Control/PreviewRfidCount.cs` y `SubmitRfidCount.cs`: query o command, validador y handler.
- `W/Modules.Wms.Infrastructure/Persistence/RfidCountModel.cs` y `RfidCountRepository.cs`: mapeo e implementación.
- `W/Modules.Wms.Infrastructure/Persistence/Migrations/<fecha>_AddRfidCounts.cs` y su `.Designer.cs`: generados con `dotnet ef`.
- `W/Modules.Wms.Api/RfidCountEndpoints.cs`: las dos rutas y el tope de cuerpo.
- `U/Control/RfidCountRulesTests.cs`, `RfidCountTests.cs`, `RfidCountValidatorTests.cs`, `RfidCountReaderTests.cs`, `RfidCountWorld.cs` y
  `RfidCountRoutesTests.cs`: regla, entidad, validadores, lectura, dobles y rutas.
- `I/RfidCountTestSupport.cs`: estantería con etiquetas RFID y saldo, y las dos llamadas.
- `I/RfidCountApiTests.cs`: contrato, idempotencia, candado y tenant.
- `I/RfidCountAdjustmentTests.cs`: el ajuste propuesto, de aprobar a contabilizar.
- `I/RfidCountKestrelTests.cs` e `I/RfidCountPoolTests.cs`: 413, envío más grande y pool chico.

Modificar:

- `W/Modules.Wms.Domain/Warehousing/Warehouse.cs`: `PhysicalSubtreeOf`.
- `W/Modules.Wms.Domain/WmsErrorCodes.cs`: `RfidCountLocationNotRack = "wms.rfid_count.location_not_rack"`.
- `W/Modules.Wms.Application/Warehousing/RfidEpcRules.cs`: el mínimo y el máximo pasan a parámetros; `/rfid-tags` sigue en 1 a 500.
- `W/Modules.Wms.Application/WmsPorts.cs`: `IRfidTagRepository.FindTaggedVariantsAsync`.
- `W/Modules.Wms.Application/Inventory/IStockReadQueries.cs`: `ListByLocationsAsync`.
- `W/Modules.Wms.Application/Control/IAdjustmentRepository.cs` e `IIncidentRepository.cs`: `NextNumbersAsync`, y en el segundo
  `ListOpenCountVariancesAsync`.
- `W/Modules.Wms.Application/Incidents/CountVerificationHook.cs`: llama a `CountVarianceProposer`.
- `W/Modules.Wms.Application/Control/ApproveAdjustment.cs`: quien contó por RFID no aprueba (agregado en la revisión).
- `W/Modules.Wms.Domain/Inventory/LedgerEntryRules.cs`: `IsOccurredAtInWindow`, la ventana como pregunta, para no reutilizar un ajuste
  vencido (agregado en la revisión).
- `W/Modules.Wms.Infrastructure/Persistence/AdjustmentRepository.cs`, `IncidentRepository.cs`, `RfidTagRepository.cs` y
  `StockReadQueries.cs`: las implementaciones.
- `W/Modules.Wms.Infrastructure/Persistence/RfidTagModel.cs`: `IX_rfid_tags_tenant_variant`.
- `W/Modules.Wms.Infrastructure/Persistence/WmsDbContext.cs`: `DbSet<RfidCount> RfidCounts`, `RfidCountModel.Configure` y la FK en
  `LocationReferenceForeignKeys`.
- `W/Modules.Wms.Infrastructure/Persistence/Migrations/WmsDbContextModelSnapshot.cs`: lo regenera `dotnet ef`.
- `W/Modules.Wms.Infrastructure/Persistence/LayoutElementUsageProbe.cs`, `WmsTenantDataPurger.cs` y `WmsUserReferenceProbe.cs`: la tabla nueva.
- `W/Modules.Wms.Infrastructure/WmsInfrastructureExtensions.cs`: `IRfidCountRepository`, `RfidCountReader` y `CountVarianceProposer`.
- `W/Modules.Wms.Api/WmsEndpoints.cs`: `RfidCountEndpoints.Map(group)`.
- `src/Bootstrapper/Registration/WmsRegistration.cs`: los dos handlers. Los validadores entran solos por ensamblado.
- `U/WarehouseTests.cs`: el subárbol.
- `U/WmsDbContextMappingTests.cs`: tablas, índices y operaciones de la migración.
- `U/Warehousing/RfidTagWorld.cs`, `U/Control/IncidentReferenceReaderTests.cs` y `U/Tasks/TaskWorld.Writes.cs`: los métodos nuevos de sus dobles.
- `I/RfidTagTestSupport.cs` e `I/RfidTagKestrelTests.cs`: `Padded`, `PostAsync` y `UnsizedContent` pasan al primero para compartirlos.
- `I/WmsUserReferenceProbeTests.cs` e `I/WmsTenantDataPurgerTests.cs`: retención y purga.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: las claves de los dos validadores nuevos.
- `README.md`, § «Módulo Wms (bodegas)»: subsección «Conteo por RFID» (contrato, estados, errores, topes, qué no propone ajuste y migración) y
  la frase de permisos.
- `.claude/rules/wms.md`: una entrada: lo esperado se guarda en la línea y nunca sale en un DTO; `OperationKey` nulo en sus novedades;
  `NextNumbersAsync` para varias a la vez; candado por estantería y nada de otra conexión con él puesto; placa y varios dueños no proponen.

`docs/estado.md`, su registro y `docs/glosario.md` no van en la rama.

## Pasos

Cada paso es RED y luego GREEN, con evidencia literal, y cierra con su commit. Un RED de compilación se prueba con el build, sin levantar
contenedores. La integración se filtra por nombre de prueba. Al terminar cada bloque, un revisor.

### Bloque 1: dominio, tablas y camino del ajuste

**1. El subárbol de la estantería** (CA-2). Primero, en `WarehouseTests`:

- `TheSubtreeOfARackIsItselfItsLevelsAndItsBins`: con dos niveles, tres bins (uno `Blocked`) y otra estantería al lado, devuelve la
  estantería, sus dos niveles y sus tres bins, y nada de la vecina.

Cambio: `IReadOnlyList<Location> PhysicalSubtreeOf(LocationId root)`, con un `ToLookup` por `ParentId` (una pasada, no una por nodo), sin
virtuales; lista vacía si `root` no es de la bodega.

**2. La regla** (CA-1 a CA-7). Primero `RfidCountRulesTests`:

- `AsManyTagsAsStockMatches`: 20 leídas y 20 en un slot → `Matches`, sin clave ajustable.
- `AShortageInOneSlotDiffersAndNamesItsKey`: 18 de 20 → `Differs`, `CountedQty` 18, `ExpectedQty` 20 y la clave del slot.
- `ASurplusInOneSlotDiffersAndNamesItsKey`: 22 de 20.
- `StockInTwoSlotsAddsUp`: 12 y 8 con 20 leídas → `Matches`; con 18 → `Differs` sin clave.
- `TwoLotsTwoStatusesTwoOwnersOrAHandlingUnitHaveNoKey` (Theory de cuatro casos): `Differs` sin clave.
- `AProductWithoutTagsIsUntagged`: 5 en saldo, sin etiquetas registradas → `Untagged`; con 4 escritas → `Differs` con clave; con 5 → `Matches`.
- `ATaggedProductWithNothingReadDiffers`: 0 leídas de 20 → `Differs` con clave.
- `AProductWithoutStockIsUnexpected`: 1 leída → `Unexpected`; sin leer y 3 escritas → `Unexpected`; sin leer y 0 escritas → `Matches`.
- `ASerialProductIsOnlyReported`: con diferencia, sin existencias o con cantidad escrita → siempre `SerialTracked` sin clave.
- `ATypedQuantityReplacesTheTags`: 18 leídas, 20 escritas y 20 en saldo → `Matches`, con `TagsRead` en 18.
- `AFractionalStockNeverMatchesWholeTags`: 2,5 en saldo y 3 leídas → `Differs`.

Cambio: `StockOnHand(StockKey Key, decimal OnHand)`; `enum RfidCountStatus { Matches, Differs, Untagged, Unexpected, SerialTracked }`;
`RfidCountFacts(Guid VariantId, int TagsRead, bool HasTags, bool IsSerial, decimal? ManualQty, IReadOnlyList<StockOnHand> Balances)`;
`RfidCountResult(Guid VariantId, int TagsRead, decimal? ManualQty, decimal CountedQty, decimal ExpectedQty, RfidCountStatus Status, StockKey? AdjustableKey)`;
`static RfidCountResult RfidCountRules.Evaluate(RfidCountFacts facts)`.

**3. El conteo y sus tablas** (CA-9). Primero:

- `RfidCountTests.ACountKeepsWhoWhereWhenAndItsResult`: las líneas conservan cantidades, estado y ajuste; `OccurredAt` queda en UTC.
- `WmsDbContextMappingTests.ARfidCountKeepsOneLinePerVariant`: el índice único, el `CHECK` con los cinco estados y las FK `RESTRICT` y
  `CASCADE`.
- `WmsDbContextMappingTests.AddRfidCountsOnlyAddsTablesAndIndexes`: todas las `UpOperations` son `CreateTableOperation` o
  `CreateIndexOperation`; las tablas son `rfid_counts` y `rfid_count_lines`, y entre los índices está `IX_rfid_tags_tenant_variant`.

Cambio: `RfidCount.Create(Guid id, Guid tenantId, WarehouseId warehouse, LocationId rack, Guid countedBy, string deviceId, DateTimeOffset occurredAt,
DateTimeOffset recordedAt, int unknownTags, IReadOnlyList<RfidCountLine> lines)`; `RfidCountLine.Create(RfidCountResult result, Guid? adjustmentId)`
(el `id` lo pone quien cuenta: la auditoría de los ajustes ya nombra `rfidCountId` antes de que existan las líneas);
modelo, `DbSet`, repositorio, su registro y la migración:

```powershell
dotnet ef migrations add AddRfidCounts --project src/Modules/Wms/Modules.Wms.Infrastructure --context WmsDbContext -o Persistence/Migrations
```

`TheModelHasNoChangesPendingAMigration` tiene que quedar en verde.

**4. Purga, retención y borrado de la estantería** (CA-9, CA-10). Primero:

- `WmsUserReferenceProbeTests.ARfidCountByTheUserRetainsIt`: sin conteo es `false`; con uno a nombre de su membresía, `true`.
- `WmsTenantDataPurgerTests`: `SeedEverythingAsync` y `SeedWitnessAsync` insertan un conteo con una línea, por SQL.
  `ThePurgeLeavesNoWmsRowOfTheTenantAndKeepsTheOtherOne` falla mientras falte el `DELETE`. No se agrega a `NotSeeded`.
- `RfidCountApiTests.ARackWithCountsIsNotDeleted`: con un conteo insertado por SQL y la estantería sin hijos, `DELETE …/locations/{id}`
  responde 422 `wms.location.has_stock` y no 500.

Cambio: las tres piezas de «Tablas». Córrele también `TenantDeletionCoverageTests` (Tenancy) por nombre.

**5. Numerar varios** (CA-3). Primero, en `RfidCountAdjustmentTests`, contra los repositorios reales:

- `SeveralNumbersInOneTransactionAreConsecutive`: tras un ajuste ya guardado, `NextNumbersAsync(tenant, day, 3)` da `-0002`, `-0003` y `-0004`;
  lo mismo con las novedades.

Cambio: `Task<IReadOnlyList<string>> NextNumbersAsync(Guid tenantId, DateOnly today, int count, CancellationToken ct)` en los dos
repositorios; `NextNumberAsync` delega en él.

**6. Extraer `CountVarianceProposer`** (CA-3). Refactor protegido por lo que existe: `CountVarianceAdjustmentTests`,
`CountVarianceStaleApiTests`, `TaskCountRecordingApiTests` y `CrossDockClosingTests` se corren **antes** (verde) y **después** (verde), sin
editarlas.

Cambio:

```csharp
public sealed record CountVarianceDraft(
    WarehouseId WarehouseId, StockKey Key, IReadOnlyDictionary<StockStatus, decimal> OnHand, bool AtReceivingDock, decimal Counted,
    string AdjustmentNote, string CountName, Guid? SourceTaskId, Guid? SourceTaskLineId, Guid CountedBy, string? DeviceId,
    string? OperationKey, DateTimeOffset OccurredAt, IReadOnlyDictionary<string, string?> AuditSource);
public sealed record ProposedCountVariance(Adjustment Adjustment, Incident Variance);
Task<IReadOnlyList<ProposedCountVariance>> ProposeAsync(
    Guid tenantId, DateOnly numberingDay, IReadOnlyList<CountVarianceDraft> drafts, DateTimeOffset now, CancellationToken ct);
```

Devuelve en el orden recibido; vacío no numera. Toma `adj-seq` y luego `incident-seq`. Lo esperado es la suma de `OnHand`. El gancho pasa
`AdjustmentNote = task.Number`, `CountName = $"Conteo {task.Number}"` y `AuditSource` con `source = count` y `taskNumber`, y conserva lo suyo:
el caso sin diferencia, los `CrossDock` y resolver las novedades verificadas con la `Variance` devuelta.

### Bloque 2: casos de uso

**7. Validadores** (CA-1). Primero `RfidCountValidatorTests`:

- `UpToTwoThousandEpcsAndNoneIsValid`: 0 y 2.000 pasan; 2.001 da **un** error en `Epcs`; `null` falla en `Epcs`. En los dos validadores.
- `AMalformedEpcNamesItsPosition`: `["ABCD", "XYZ"]` falla en `Epcs[1]`.
- `AQuantityIsRequiredAndNeverNegative`: `null`, `-1` y 10^12 fallan en `Quantities[0].Quantity`; 0 y 2,5 pasan.
- `ARepeatedVariantOrMoreThanFiveHundredQuantitiesFail`: fallan en `Quantities`; un elemento `null` falla en `Quantities[0]`, sin excepción.
- `OccurredAtAndDeviceIdAreRequired`: fallan en su campo; 65 caracteres de `deviceId` también.

`RfidTagValidatorTests` sigue en verde sin editarse. Cambio: `RfidEpcRules.HasValidCount(epcs, min, max)` y `EpcCount(min, max)`, con
`min = 1` y `max = 500` por defecto (así los validadores de etiquetas no se tocan) y `MaxPerCount = 2000`; y

- `PreviewRfidCountRequest(Guid LocationId, IReadOnlyList<string>? Epcs)`
- `SubmitRfidCountRequest(Guid LocationId, IReadOnlyList<string>? Epcs, IReadOnlyList<RfidCountQuantityRequest?>? Quantities, DateTimeOffset? OccurredAt, string? DeviceId) : IIdempotentRequest`
- `RfidCountQuantityRequest(Guid VariantId, decimal? Quantity)`
- `PreviewRfidCountQuery` y `SubmitRfidCountCommand`, con `TenantId`, `WarehouseId` y `From`. `Epcs` nulo **se conserva** nulo; `Quantities`
  nulo pasa a `[]`; `DeviceId` nulo, a cadena vacía.

**8. La lectura** (CA-1, CA-2, CA-5, CA-7). Primero `RfidCountReaderTests`, con `RfidCountWorld`:

- `ARepeatedTagCountsOnce`: `["aaaa", "AAAA"]` da `TagsRead = 1`.
- `UnregisteredTagsAndTagsOfADeletedVariantAreUnknown`: una sin registrar y una de variante fuera de Catalog dan `UnknownTags = 2` y ningún
  producto.
- `TheProductsAreTheOnesStockedReadOrTyped`: uno de cada fuente; salen los tres, una vez cada uno y ordenados por nombre.
- `AnUnknownTypedVariantNamesItsPosition`: `ValidationException` en `quantities[1].variantId`.
- `TooManyDecimalsForTheUnitNameTheirPosition`: 1,5 de un producto con precisión 0, en `quantities[0].quantity`.
- `ASecondReadAsksTheCatalogOnlyForNewVariants`: la segunda llamada con el mismo `RfidCountVariants` pide sólo la variante que apareció.

Cambio:

- `IStockReadQueries.ListByLocationsAsync(Guid tenantId, IReadOnlyCollection<Guid> locationIds, CancellationToken ct)` →
  `IReadOnlyList<StockOnHand>`: `on_hand <> 0`, con dueño, lote, estado y placa, sin agrupar.
- `IRfidTagRepository.FindTaggedVariantsAsync(Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken ct)` → `IReadOnlySet<Guid>`.
- `RfidCountReader.ReadAsync(Guid tenantId, IReadOnlyCollection<Guid> locationIds, IReadOnlyList<string> epcs, IReadOnlyList<RfidCountQuantity> quantities, RfidCountVariants variants, CancellationToken ct)`
  → `RfidCountReading(IReadOnlyList<RfidCountProduct> Products, int UnknownTags)`, con `RfidCountProduct(WmsVariantSnapshot Variant, RfidCountResult Result)`
  ya evaluado y ordenado, y `RfidCountQuantity(Guid VariantId, decimal Quantity)`.

**9. Preview y envío.** Los handlers se prueban por HTTP en el bloque 3: casi todo lo suyo es candado, transacción y base.

Cambio: `RfidCountRack.ResolveAsync(IWarehouseRepository warehouses, Guid tenantId, Guid warehouseId, Guid locationId, CancellationToken ct)`,
que devuelve bodega, estantería e ids del subárbol o lanza los errores 7 y 8; `RfidCountLock.KeyFor(Guid tenantId, Guid rackId)`;
`RfidCountPreviewDto(IReadOnlyList<RfidCountPreviewItemDto> Items, int UnknownTags)`; `RfidCountDto(IReadOnlyList<RfidCountItemDto> Items, int UnknownTags)`;
`IIncidentRepository.ListOpenCountVariancesAsync(Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken ct)` →
`IReadOnlyList<OpenCountVariance>`, con `OpenCountVariance(StockKey Key, decimal ExpectedQty, decimal ActualQty, Guid AdjustmentId, string AdjustmentNumber)`
(join con `adjustments`, sin rastreo); y los dos handlers según «Flujo del envío».

**10. Rutas.** Primero `RfidCountRoutesTests`:

- `BothRoutesAskForCountPerform`: las dos, bajo `/warehouses/{warehouseId:guid}`, con `wms.count.perform`.
- `BothRoutesCapTheirBody`: `524_288` en las dos.

Cambio: `RfidCountEndpoints.Map`, con `Accepts`, `Produces` y `ProducesProblem` (403, 404 y 422 en las dos; 409, 412 y 428 en el envío); su
llamada en `WmsEndpoints`; y los handlers en `WmsRegistration`.

### Bloque 3: contrato real

Con `RentAsync()`, salvo lo indicado. La estantería sale de `ArrangePlanAsync` (`RK-1`, dos niveles y tres bins). Si una prueba nace en
verde, demuestra el RED quitando un momento la pieza que protege y restáurala con Edit.

**11. El preview** (CA-1, CA-2, CA-4 a CA-7, CA-10), en `RfidCountApiTests`:

- `ThePreviewSaysWhetherEachProductMatchesAndWritesNothing`: un producto por cada estado y dos etiquetas desconocidas; estados,
  `tagsRead` y `unknownTags` exactos; `rfid_counts`, `adjustments`, `incidents`, `operation_receipts` y `variant_profiles` quedan igual.
- `NeitherAnswerCarriesTheExpectedQuantity`: en preview y envío, con 18 leídas de 20 y con 7 de 19 en dos slots, las propiedades de cada
  elemento y de la raíz son **exactamente** las del contrato, y también las del JSON guardado en el recibo.
- `ReservedStockAndEveryPlaceUnderTheRackCount`: saldo en dos niveles, uno en un bin `Blocked`, y 5 reservadas; leer el total da `Matches`.
  Lo que hay en `A-01-02`, fuera de la estantería, no suma.
- `BadRequestsAnswerTheirCode`: 2.001 EPC, EPC mal formado, sin `epcs`, variante inventada en `quantities`, un `Bin` en vez de estantería
  (`wms.rfid_count.location_not_rack`), ubicación inventada y de otra bodega (404 `wms.location.not_found`), fecha de hace 31 días
  (`wms.movement.occurred_at_out_of_range`) y sin llave (428).
- `OnlyCountPerformOpensTheRoutes`: 403 con `wms.document.read`.
- `AnotherTenantNeitherSeesNorTouchesTheRack`: con su propia ruta y la estantería ajena, 404; con la ruta ajena, 403; el mismo EPC registrado
  en las dos empresas cuenta para la variante de cada una; una variante ajena en `quantities` es 422.

**12. El envío y su ajuste** (CA-3 a CA-7, CA-9), en `RfidCountAdjustmentTests`:

- `AShortageInOneSlotProposesAnAdjustmentAndMovesNothing`: 18 de 20 → `Differs` con número; el ajuste es `Proposed`, `CountVariance`, una línea
  de −2 en ese slot; el saldo sigue en 20 y no hay movimientos nuevos.
- `TheProductsOfOneCountGetTheirOwnAdjustments`: dos productos con diferencia y uno que cuadra → dos números distintos y consecutivos, dos
  novedades y una sola fila en `rfid_counts` con tres líneas.
- `SeveralSlotsLotsOrStatusesAreOnlyReported` (Theory; incluye placa con `SeedHandlingUnitAsync`): `Differs`, `adjustmentNumber` nulo, cero
  ajustes.
- `SerialUnexpectedAndUntaggedProductsProposeNothing`; y `ATypedQuantityOfAnUntaggedProductProposes`: 4 escritas de 5 → ajuste de −1.
- `ATaggedProductWithNothingReadProposesTheWholeShortage`: `epcs: []` → −20.
- `TheCountKeepsWhoWhereWhenAndItsResult`: la fila trae membresía, estantería, `occurred_at`, equipo, estado, esperado y ajuste por línea.
- `AnotherPersonApprovesAndPostsAndTheCounterCannot`: quien contó recibe 422 `wms.incident.self_resolution`; otro aprueba y contabiliza, el
  saldo queda en 18 y la novedad `Resolved`.
- `IfTheStockChangedTheAdjustmentIsRejectedAndASlotCountOpens`: se mueve 1 unidad y `approve` responde 422 `wms.adjustment.count_stale`; queda
  un `Count` abierto de ese slot.

**13. Repetir y competir** (CA-8), en `RfidCountApiTests`:

- `TheSameKeyRepliesTheSameAndWritesNothingMore`: misma respuesta, un conteo y un ajuste; con otro cuerpo, 409.
- `ReadingAgainTheSameDifferenceReusesItsAdjustment`: otra llave, misma diferencia → el mismo número, dos conteos y un ajuste. Con 17 leídas,
  un ajuste nuevo.
- `ASecondCountOfTheRackWaitsForTheFirst`: un scope toma `RfidCountLock.KeyFor`; el envío no ha terminado tras 500 ms y no hay filas; al
  soltarlo, responde 200. Es la que manda: `Task.WhenAll` solo puede pasar sin candado.
- `TwoSimultaneousCountsLeaveOneAdjustment`: con llaves distintas, dos 200, dos conteos y un ajuste; con la misma llave, un conteo.

**14. Servidor real y pool** (host propio, con su motivo escrito):

- `RfidCountKestrelTests.ABodyOverTheLimitIs413`: las dos rutas, con `Content-Length` y por trozos; con 524.288 bytes exactos, 200.
- `RfidCountKestrelTests.TheLargestValidCountPasses`: 2.000 EPC de 124 caracteres, sin registrar, en las dos rutas; 200 con
  `unknownTags = 2000`, y el tiempo va a la salida, sin umbral.
- `RfidCountPoolTests.CountsWaitingForTheRackDoNotStarveItsHolder`: `MaxPoolSize` 8 y 24 envíos de la misma estantería con el candado tomado
  por una conexión ajena; al soltarlo, los 24 dan 200. RED: mover `numberingDay` o la primera lectura después del candado.

**15. Documentación.** `README.md` y `.claude/rules/wms.md`, en un commit `docs(wms):`. Sin prueba: no hay comportamiento.

**16. Cierre.** Build de `src/Api`, `Modules.Wms.UnitTests` completo, `WmsLayerTests` y `ValidationErrorKeyTests`, las clases de integración
tocadas, filtradas, y `.\scripts\test-feature.ps1 -DryRun` leyendo sus avisos.

Cobertura:

| Criterio | Pasos |
| --- | --- |
| CA-1 | 2, 7, 8, 11 |
| CA-2 | 1, 2, 8, 11 |
| CA-3 | 2, 5, 6, 12 |
| CA-4 | 2, 12 |
| CA-5 | 2, 8, 11, 12 |
| CA-6 | 2, 12 |
| CA-7 | 2, 8, 11, 12 |
| CA-8 | 13 |
| CA-9 | 3, 4, 12 |
| CA-10 | 4, 11 |

## Atajos prohibidos

- Copiar el bloque del ajuste y la novedad en el handler en vez de extraerlo del gancho.
- Proponer el ajuste sin su `CountVariance`, o uno solo con todas las diferencias del conteo.
- Editar las pruebas del `Count` para que la extracción pase.
- Llamar `NextNumberAsync` en un ciclo sin guardar: repite el número y choca en el índice único.
- Poner la llave del envío en `OperationKey` de varias novedades.
- Decidir con la primera lectura, la que va sin candado; o consultar Catalog o Tenancy con el candado puesto.
- Leer saldos, etiquetas RFID, perfiles o Catalog una vez por producto.
- Poner la regla de estados en el handler, en el DTO o en el SQL en vez de `RfidCountRules`.
- Devolver lo esperado, la diferencia o el motivo de no proponer, ni «para depurar», ni en un log o un mensaje de error.
- Tratar `epcs` o `quantity` ausentes como vacío o cero.
- Subir a 2.000 el tope de `/rfid-tags`, o su límite de cuerpo.
- Atrapar la violación de unicidad y reintentar en vez de tomar el candado.
- Escribir la migración a mano, o agregar `rfid_counts` a `NotSeeded`.
- Adelantar la rebanada 2: ni `placements`, ni `taskNumbers`, ni tareas `Count` al enviar.

## Lo que queda al criterio del implementador

- La forma interna de `RfidCountReader`, `RfidCountVariants` y `RfidCountWorld`, y usar LINQ o ciclos.
- Los textos de validación, en inglés como los vecinos. Las notas del ajuste y de la novedad **no**: están fijadas arriba.
- Los EPC, nombres y cantidades de las pruebas, mientras cubran los casos nombrados.
- Partir `RfidCountApiTests` en archivos parciales si crece.
- La redacción de `README.md` y de `.claude/rules/wms.md`, con el contenido que pide «Archivos».

Cualquier otro cambio de contrato, tabla, permiso o código de error no es criterio: se detiene y se informa.
