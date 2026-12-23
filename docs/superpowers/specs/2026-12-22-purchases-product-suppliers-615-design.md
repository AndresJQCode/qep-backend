# Compras: proveedores de un producto (tarjeta 615) — diseño

Tarjeta: 615 - [backend] Compras: proveedores de un producto. Rebanada 3 de 5. Contrato aprobado por el owner el 2026-12-21.
Rama: `feature/purchases-product-suppliers-615`, desde `develop` `03d169e92` (con la 611, la 613 y la 627 mergeadas).
Specs anteriores: [`611`](2026-12-22-purchases-supplier-product-link-611-design.md), [`613`](2026-12-22-purchases-receive-linked-613-design.md),
[`627`](2026-12-22-supplier-product-link-cleanup-627-design.md).

## 1. Qué y por qué

Ver y mantener, por producto, a quién se le compra, a qué costo, cuál es el preferido y cuánto ha entrado de cada uno; también para
proveedores externos.

Criterios de aceptación (copiados de la tarjeta; el número es de este spec):

- **CA-1.** El costo de un mayorista sale de su lista vigente, sin IVA; con precios ocultos o la relación inactiva llega nulo y la lectura no
  falla.
- **CA-2.** Hay como máximo un preferido por variante, y el primer vínculo lo es solo; cambiarlo desmarca el anterior en el mismo guardado.
- **CA-3.** Confirmar una orden externa actualiza el costo del vínculo con el confirmado, y lo crea si no existía. El costo del producto no
  cambia.
- **CA-4.** `receivedQuantity` sale de las entradas reales de inventario ligadas a órdenes de ese proveedor; sin inventario activo, de lo
  confirmado en órdenes recibidas.
- **CA-5.** Quitar un vínculo no toca stock ni órdenes; la próxima compra vuelve a preguntar.
- **CA-6.** Un vínculo no impide borrar el producto ni el proveedor: se borra con ellos.
- **CA-7.** Otro tenant o sin permiso: 403.

Prototipo: <https://claude.ai/artifact/TMAMbXA2zghG496hGHe34H>, mesas `5-proveedores`, `5v-vacio`, `5a-agregar` (sin recorrido de texto: el
contrato manda).
Necesidad: <https://trello.com/c/Q0NadTgn>
Evidencia: API

Habilita: <https://trello.com/c/nGFz92jY> (frontend).
Fuera de esta rebanada: comparar al armar la orden (rebanada 4) y el stock restante por proveedor.
Decisiones pendientes del owner: ninguna.

## 2. Diseño

### 2.1 Términos

- **Producto del proveedor** (`SupplierProduct`): vínculo entre un producto propio y el que vende un **Proveedor**, con su código y su costo.
  _Evitar:_ equivalencia, homologación. (ya en `docs/glosario.md`)
- **Proveedor** (`Supplier`): a quien se le compra, mayorista en QEP o externo. _Evitar:_ vendedor. (ya en el glosario)
- **Proveedor preferido** (`IsPreferred`): **Proveedor** que se sugiere primero para un producto. _Evitar:_ principal. (nuevo; lo agrega al
  glosario `cerrar-rama`, no el implementador)

Dos distinciones que usa el resto del spec:

- **Costo de lista:** el vínculo tiene `SupplierVariantId` **y** su proveedor está hoy vinculado (`PurchasesSupplierRef.LinkedTenantId` con
  valor). El costo se lee de la lista del mayorista y nunca de la fila.
- **Costo guardado:** cualquier otro vínculo: un externo, o el de un mayorista que se desvinculó. El costo es el de la fila (`UnitCost`,
  `Currency`). Uno recién desvinculado llega nulo hasta que alguien lo edita o confirma una orden.

### 2.2 Contrato

Bajo `/api/v1/tenants/{tenantId}/purchases`. No hay permisos nuevos: `purchases.order.read` y `purchases.order.manage` ya tienen constante y
política en `PurchasesRegistration`.

| Ruta | Permiso | Éxito |
|---|---|---|
| `GET /products/{productId}/suppliers` | `purchases.order.read` | 200 `ProductSuppliersDto` |
| `POST /supplier-products` (cambia) | `purchases.order.manage` | 201 `SupplierProductDto` |
| `PUT /supplier-products/{id}` | `purchases.order.manage`, `If-Match` | 200 `ProductSuppliersDto` |
| `PUT /supplier-products/{id}/preferred` (sin cuerpo) | `purchases.order.manage`, `If-Match` | 200 `ProductSuppliersDto` |
| `DELETE /supplier-products/{id}` | `purchases.order.manage`, `If-Match` | 204 |

```json
{ "items": [ { "id": "…", "variantId": "…", "variantName": "M / Azul",
               "supplier": { "id": "…", "name": "Textiles Andinos", "isLinked": false, "isActive": true },
               "supplierCode": "TA-10", "unitCost": 12500.00, "currency": "COP", "isPreferred": true,
               "receivedQuantity": 40, "lastPurchasedAt": "2026-12-20T15:00:00Z", "version": 3 } ] }
```

- `PUT` y `preferred` devuelven **toda la lista del producto**: marcar uno cambia también la `version` del anterior, y con una sola fila la
  pantalla guardaría una versión vieja y recibiría 412 en el siguiente clic. El motivo se escribe en el DTO (regla BFF de `CLAUDE.md`).
- Orden de `items`: posición de la variante, preferido primero, nombre del proveedor, `id`.
- Cuerpo del `PUT`: `{ supplierCode, unitCost, currency }`, el recurso editable completo. `supplierCode` ausente o vacío queda nulo. Con costo de
  lista, `unitCost` y `currency` van ausentes o nulos; con cualquiera de los dos, 422 `purchases.supplier_product.cost_from_wholesaler`, aunque
  el valor sea igual al de la lista. Con costo guardado los dos son obligatorios.
- Cuerpo del `POST`, dos formas que distingue `supplierVariantId`:
  - **mayorista** (con valor): igual que hoy. `unitCost` o `currency` presentes: 422 `cost_from_wholesaler`. `supplierCode` presente: 422
    `validation.failed` en `supplierCode` (el código sale de su catálogo);
  - **externo** (ausente): `supplierId`, `variantId`, `supplierCode` opcional, `unitCost`, `currency`. Sin `newProduct`.
- La respuesta del `POST` conserva su forma; `supplierVariantId` es nulo en un externo.

Errores y orden de las guardas en las tres rutas con `{id}` (el de `ConfirmPurchaseOrderHandler`): 428 sin `If-Match` (endpoint), 403,
404 `purchases.supplier_product.not_found`, 412 `concurrency.conflict`, 422. En el `GET`: 403, 404 `catalog.product.not_found` (código que ya
existe en Catalog) si el producto no es del tenant.

Un vínculo **pendiente** (sin variante) o **huérfano** (su variante ya no existe) no aparece en el `GET`, porque no pertenece a ningún producto.
`PUT` y `preferred` sobre uno responden 404; `DELETE` sí lo quita.

### 2.3 Dominio (`Modules.Purchases.Domain`)

`SupplierProduct` cambia:

- `SupplierVariantId` pasa a `Guid?` (nulo = externo) y `SupplierCode` a `string?`.
- Nuevos: `decimal? UnitCost` (sin IVA), `string? Currency`, `bool IsPreferred`, `long Version` (nace en 1).
- `ForExternal(tenantId, supplierId, variantId, supplierCode, unitCost, currency, now)`: crea un externo, siempre con variante.
- `Edit(supplierCode, unitCost, currency, now)`, `RecordCost(unitCost, currency, now)` y `SetPreferred(bool, now)`: devuelven `false` sin tocar
  nada si no hay cambio (precedente `PurchasesSettings.SetAutoConfirmOnSend`). `SetPreferred(true)` sobre un pendiente es
  `InvalidOperationException`: el handler ya respondió 404.
- `LinkTo` y `LinkToNewProduct` **apagan `IsPreferred`**: cambió el destino, y la preferencia era de la otra variante. Quien llama decide después.
- Toda mutación con cambio sube `Version` y `UpdatedAt`.

`LinkedTo`, `ForNewProduct`, `LinkTo` y `LinkToNewProduct` conservan su firma: las pruebas de la 611 y la 613 no cambian lo que afirman.

`PurchasesErrorCodes` suma `SupplierProductNotFound` y `SupplierProductCostFromWholesaler`.

### 2.4 Tabla y migración `AddProductSuppliers`

Sobre `purchases.supplier_products`:

| Cambio | Detalle |
|---|---|
| `supplier_variant_id`, `supplier_code` | pasan a admitir nulo |
| `unit_cost numeric(14,2)` nulo, `currency char(3)` nulo | misma precisión que `purchase_order_lines.unit_cost` |
| `is_preferred boolean NOT NULL DEFAULT false` | |
| `version bigint NOT NULL DEFAULT 1` | token de concurrencia |
| `CK_supplier_products_cost` | `(unit_cost IS NULL) = (currency IS NULL) AND (unit_cost IS NULL OR unit_cost > 0)` |
| `CK_supplier_products_preferred` | `NOT is_preferred OR variant_id IS NOT NULL` |
| `CK_supplier_products_external` | `supplier_variant_id IS NOT NULL OR variant_id IS NOT NULL` |
| `IX_supplier_products_tenant_preferred` | único `(tenant_id, variant_id)` con filtro `is_preferred` (CA-2) |
| `IX_supplier_products_tenant_supplier_own_variant` | único `(tenant_id, supplier_id, variant_id)` con filtro `supplier_variant_id IS NULL` |

El índice único del vínculo que ya existe no estorba a los externos: en PostgreSQL dos nulos no chocan.

**Siembra:** un `UPDATE` marca como preferido el vínculo más antiguo (`created_at`, `id`) de cada `(tenant_id, variant_id)`. No pisa un valor
guardado: la columna nace en esa misma migración. **El `Up` no tiene `DELETE`, `DROP COLUMN`, `DROP TABLE` ni conversión con pérdida.** El
`Down` borra las filas externas antes de volver a `NOT NULL` (permitido: sólo corre en un rollback manual).

No se siembran vínculos de órdenes externas ya confirmadas: la tarjeta sólo pide crearlos al confirmar.

### 2.5 Preferido (CA-2)

`SupplierProductPreference` (Application) es el **único** lugar que decide el preferido automático: `MarkIfFirstAsync(link)` toma el candado de
la variante, cuenta los demás vínculos con `ListByVariantsAsync` y marca si no hay otro. Lo llaman todos los que dejan un vínculo con variante:
`LinkSupplierProductHandler` (las dos formas), `LinkPurchaseOrderLineHandler`, `WholesaleOrderEventApplier` (al completar un pendiente) y
`SupplierCostRecorder` (2.7).

**Candado:** `ISupplierProductRepository.LockVariantsAsync(tenantId, variantIds)`, `pg_advisory_xact_lock` de dos claves con el namespace nuevo
`AdvisoryLockNamespaces.SupplierProductVariant = 20261136` y `hashtext(tenantId:variantId)`, en orden de id. Va **antes** de bloquear las filas de
esa variante. Sin él, dos primeros vínculos a la vez se creen los dos el primero. El índice único es la última red: `PurchasesUnitOfWork` lo
traduce por nombre a `RequestConcurrencyException` (412).

**`PUT …/preferred`** (`SetPreferredSupplierProductHandler`), en una transacción: lee el vínculo, toma el candado de su variante, carga los de la
variante con `FOR UPDATE` ordenados por `id`, compara la versión, **desmarca el anterior y guarda, marca el nuevo y guarda**, audita y confirma.
Son dos `SaveChangesAsync` porque el índice único parcial se comprueba fila a fila y EF no sabe ordenar esos dos `UPDATE`; una sola transacción,
así que nadie ve cero ni dos. Marcar el que ya lo es: 200 sin cambios ni auditoría.

Quitar el preferido **no** promueve a otro: «como máximo uno», y el siguiente lo elige una persona. Un vínculo nuevo tampoco lo toma si ya había
otros.

### 2.6 Lectura (CA-1, CA-4)

`ProductSuppliersReader` (Application) arma `ProductSuppliersDto`; lo usan `ListProductSuppliersHandler`, el `PUT` y `preferred`. Todo por lotes:

1. **Variantes:** `IPurchasesCatalogLookup.FindProductVariantsAsync(tenantId, productId)`, nuevo; nulo si el producto no es del tenant. Devuelve
   `PurchasesProductVariant(VariantId, OptionsName, TracksInventory)` por posición. `OptionsName` son los valores de opción unidos con ` / `, nulo
   sin opciones. `PurchasesVariantRef` suma `ProductId`, que el `PUT` necesita para saber de qué producto responder.
2. **Vínculos:** `ListByVariantsAsync`, que ya existe.
3. **Proveedores:** `IPurchasesSupplierLookup.FindManyAsync`. `isLinked` = `LinkedTenantId` con valor.
4. **Costo de lista:** `IWholesaleCatalog.FindVisiblePricesAsync(buyer, wholesaler, variantIds)`, nuevo, **una llamada por mayorista**. No lanza: sin
   relación activa, con precios ocultos (`ShowPrices = false`) o con el producto fuera de la visibilidad, no viene. El adaptador llama a
   `WholesaleOffers.PricesVisibleAsync`, hermana de `ImagesVisibleAsync`. `unitCost` = `PurchaseOrderMath.NetOfVat(ListPrice, TaxRatePercent)`.
5. **Compras:** `IPurchaseOrderRepository.SummarizePurchasesAsync(tenantId, variantIds)`, nuevo, por `(supplierId, variantId)`:
   `ConfirmedReceivedQuantity` (suma de `confirmed_quantity` de órdenes `Received`) y `LastPurchasedAt` (la entrada `Confirmed` más reciente del
   historial entre órdenes `Confirmed` o `Received`, con cantidad confirmada mayor que 0).
6. **Entradas reales:** puerto nuevo `IPurchasesReceiptsReader.SumReceivedAsync(tenantId, variantIds)`, por `(supplierId, variantId)`; nulo con el módulo
   `wms` apagado.

`receivedQuantity` = lo del punto 6 si hay módulo y la variante maneja inventario (`TracksInventory`), 0 si no hay entradas; si no, lo
confirmado del punto 5. Un producto que no maneja inventario nunca entra al ledger: con el punto 6 daría siempre 0.

**`PurchasesReceiptsReader`** (Bootstrapper) es SQL por nombre sobre la conexión del `PurchasesDbContext`, como `PurchasesStockReader`. No va por
contrato de servicio porque Compras no referencia al WMS ni el WMS a Compras (`WmsLayerTests`), y el dato cruza los dos esquemas en una suma. El
ledger guarda la orden de dos formas y las dos cuentan:

- inventario básico: `document_type = 'PurchaseOrder'`, `document_id` = la orden;
- recepción del WMS: `document_type = 'InboundDocument'`, `document_id` = `wms.receipts.id`, que llega a la orden por
  `wms.inbound_documents.source_id`.

```sql
SELECT o.supplier_id AS "SupplierId", m.variant_id AS "VariantId",
       sum(CASE m.reason WHEN 'Receipt' THEN m.quantity ELSE -m.quantity END) AS "Quantity"
FROM wms.stock_movements m
LEFT JOIN wms.receipts r
       ON m.document_type = 'InboundDocument' AND r.id = m.document_id AND r.tenant_id = m.tenant_id
LEFT JOIN wms.inbound_documents d
       ON d.id = r.inbound_document_id AND d.tenant_id = m.tenant_id AND d.source_type = 'PurchaseOrder'
JOIN purchases.purchase_orders o
       ON o.tenant_id = m.tenant_id
      AND o.id = CASE m.document_type WHEN 'PurchaseOrder' THEN m.document_id ELSE d.source_id END
WHERE m.tenant_id = {tenantId} AND m.variant_id = ANY({variantIds})
  AND m.reason IN ('Receipt', 'ReturnToSupplier')
  AND m.document_type IN ('PurchaseOrder', 'InboundDocument')
GROUP BY o.supplier_id, m.variant_id
```

Lo devuelto al proveedor (`ReturnToSupplier`) resta. Lo dañado o dado de baja no: entró, y el WMS ya lo cuenta como llegado. El filtro por
`(tenant_id, variant_id)` usa `IX_stock_movements_tenant_variant_occurred`; recorre las particiones porque el acumulado es histórico.

### 2.7 Confirmar una orden externa (CA-3)

`SupplierCostRecorder` (Application), `RecordAsync(order, now)`, dentro de la transacción del llamador:

1. Con la orden vinculada no hace nada. Toma las líneas con `ConfirmedQuantity > 0`, `VariantId` y `ConfirmedUnitCost`; una rechazada no cuenta.
2. Descarta las variantes que ya no existen (`FindVariantsAsync`): no se crea un huérfano.
3. Toma `LockVariantsAsync` de todas y carga con `FOR UPDATE` los vínculos de `(supplierId, variantIds)`.
4. Con vínculo, `RecordCost(confirmado, order.Currency)`; si hay varios del mismo proveedor hacia esa variante, en todos. Sin vínculo,
   `ForExternal` sin código, más `MarkIfFirstAsync`. El código queda nulo porque la línea guarda el propio, no el del proveedor.

Hay **dos** caminos que confirman una externa y los dos lo llaman: `ConfirmPurchaseOrderHandler` y `TransitionPurchaseOrderHandler` cuando
`SendAutoConfirmed` devuelve `true` (ajuste `AutoConfirmOnSend`). Los dos abren ahora una transacción (`IPurchasesUnitOfWork.BeginTransactionAsync`);
el correo al proveedor sigue saliendo después de confirmarla.

No toca Catalog: ni `product_variant_costs` ni el margen. Tampoco emite auditoría propia del vínculo: rige la decisión de la 627 (esa acción
registra sólo lo que hace una persona) y la cubre `purchases.order.confirmed`.

### 2.8 Alta, edición y borrado

- **`LinkSupplierProductHandler`** se parte por forma. El camino del mayorista no cambia, salvo `MarkIfFirstAsync`. El externo: proveedor del tenant
  (404 `suppliers.supplier.not_found`); si está vinculado, 422 `validation.failed` en `supplierVariantId`; en transacción, candado de la variante, 422 en
  `variantId` si no es del tenant, 409 `purchases.supplier_product.already_linked` con `ownProduct` si ese proveedor ya tiene un vínculo con ella;
  guarda y audita `purchases.supplier_product.linked`. El índice de los externos se traduce al mismo `SupplierProductLinkConflictException`, y el
  handler relee el ganador por `(supplierId, variantId)`.
- **`UpdateSupplierProductHandler`**: `FindForUpdateAsync(tenantId, id)`, versión, regla del costo, `Edit`, auditoría
  `purchases.supplier_product.updated` con los nombres de los campos cambiados. Sin cambios: 200 sin auditar.
- **`DeleteSupplierProductHandler`**: igual, con `Remove` y `purchases.supplier_product.deleted`. No mira órdenes ni stock (CA-5): las líneas guardan su
  propia `variant_id`. Después el catálogo del mayorista trae `ownProduct: null` y la confirmación deja la línea por vincular, sin código nuevo.
- La acción del preferido es `purchases.supplier_product.preferred_changed`, sobre el vínculo que queda marcado.
- Validador: `supplierCode` hasta `SupplierProduct.SupplierCodeMaxLength`; `unitCost > 0` con `PurchaseOrderWriteRules.CostPrecision` y `Scale`;
  `currency` con `Currencies.IsSupported`. Las tres reglas viven una sola vez en `SupplierProductCostRules` y las usan el alta y la edición.

`OwnProductResolver` indexa por `SupplierVariantId`: su versión por lote sólo recibe vínculos de mayorista, y la de un vínculo deja de pasar por ese
diccionario para servir a un externo.

### 2.9 Borrados del producto y del proveedor (CA-6)

Sin código nuevo: `CatalogProductDeletionCleanup` borra por `(tenant_id, variant_id)` y `SupplierDeletionCleanup` por `(tenant_id, supplier_id)`, y las dos
alcanzan a los externos. Lo mismo `PurchasesTenantDataPurger`. Se prueba con filas externas. Un proveedor **con órdenes** sigue sin poderse
borrar: lo frenan las órdenes, no el vínculo.

### 2.10 Alternativas descartadas

- **Camino corto: leer el costo del mayorista con `PriceAsync` y atrapar el 403 y el 422.** Es todo o nada: un solo producto oculto dejaría sin
  costo a los demás de ese mayorista, y el `catch` taparía errores reales.
- **Camino corto: guardar el costo del mayorista en la fila.** Quedaría viejo al cambiar la lista, y CA-1 pide la vigente.
- **Camino corto: `receivedQuantity` siempre desde las órdenes.** Contradice CA-4: el WMS recibe con faltantes y sobrantes.
- **Camino corto: sumar `inbound_document_lines.received_qty`.** Pierde el inventario básico y lo aceptado que no venía en la orden.
- **Camino corto: actualizar el costo sólo en `ConfirmPurchaseOrderHandler`.** Deja por fuera a los tenants que confirman al enviar.
- **Tabla aparte para externos:** dos tablas para el mismo término del glosario, y dos índices que no podrían garantizar un solo preferido.
- **Preferido como columna en Catalog:** Catalog conocería a Compras.
- **Índice único diferible en vez de dos guardados:** PostgreSQL no admite diferir un índice parcial.

### 2.11 Para registrar

**Desviaciones y precisiones del contrato** (no piden aprobación; van también en el comentario de cierre):

1. **`currency` puede ser nula.** El contrato sólo marca nulo `unitCost`. Sin costo no hay moneda que mostrar: con la relación inactiva no se conoce.
   Regla: los dos vienen o ninguno.
2. **Código nuevo `purchases.supplier_product.not_found` (404)** para `PUT`, `DELETE` y `preferred`. El contrato no lo nombraba.
3. **`PUT` y `preferred` devuelven la lista del producto**, y `DELETE` 204. El contrato no decía la respuesta.
4. **«Sin inventario activo»** incluye al producto que no maneja inventario, además del módulo `wms` apagado.
5. **Cantidad y última compra son del proveedor, no del vínculo.** Si dos productos del mismo mayorista apuntan a la misma variante propia, las dos
   filas repiten el número. Es lo que dice CA-4 («de ese proveedor»); la pantalla no debe sumarlas.
6. **Con `wms` prendido, lo recibido antes de prenderlo no cuenta:** no hay entrada en el ledger.
7. **`receivedQuantity` no exige `wms.stock.read`**, a diferencia de `stock` en `link-candidates`: el contrato no lo admite nulo y es lo comprado, no
   la existencia.
8. **Un lector (`purchases.order.read`) ve el costo del mayorista**, que en su catálogo exige `purchases.order.manage`. Lo pide el contrato.
9. **`lastPurchasedAt`** es la fecha de confirmación más reciente, no la de recepción.

**Avisos esperados del gate:** cambia `ValidationErrorKeys.snapshot.txt` (claves del alta y de los validadores nuevos) y se toca Bootstrapper y
BuildingBlocks. Ninguna `ProjectReference` nueva.

**Despliegue.** La migración agrega y relaja; es compatible con un pod viejo que **escribe**. Uno viejo que **lee** una fila externa en `link-candidates`
falla con 500 (`supplier_variant_id` nulo en un `Guid`). La tabla nació en la 611, que no está en `main` a la fecha del spec: si las dos llegan
juntas no hay pod viejo que la lea. Si la 611 llega antes, el frontend de ésta sale cuando no quede ninguno. **Rollback del código:** con filas
externas guardadas aplica el mismo 500; se resuelve volviendo a subir.

## 3. Código a imitar

`P/` = `src/Modules/Purchases/Modules.Purchases.`, `B/` = `src/Bootstrapper/`.

| Pieza nueva | Archivo del repo que hace lo mismo |
|---|---|
| Métodos con versión y «sin cambio» de `SupplierProduct` | `P/Domain/PurchasesSettings.cs` |
| `ListProductSuppliers.cs` (consulta y handler) | `P/Application/ListLinkCandidates.cs` |
| `ProductSuppliersReader` | `P/Application/PurchaseOrderComposer.cs` |
| `UpdateSupplierProduct.cs` (comando, validador, transacción, auditoría) | `P/Application/PurchasesSettingsHandlers.cs` |
| `DeleteSupplierProduct.cs` | `P/Application/DeletePurchaseOrder.cs` |
| `SetPreferredSupplierProduct.cs`, `SupplierCostRecorder` | `P/Application/LinkPurchaseOrderLine.cs` |
| `SupplierProductCostRules` | `P/Application/SupplierProductTargetRules.cs` |
| `If-Match` en `SupplierProductEndpoints` | `P/Api/PurchaseOrderEndpoints.cs` (`RequireVersion`) |
| `SupplierProductVariantLock` | `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoiceLock.cs` |
| `SummarizePurchasesAsync` | `P/Infrastructure/Persistence/PurchaseOrderRepository.cs` (`CountByStatusAsync`) |
| `PurchasesReceiptsReader` | `B/PurchasesStockReader.cs` |
| `PricesVisibleAsync` | `src/Modules/Wholesale/Modules.Wholesale.Application/WholesaleOffers.cs` (`ImagesVisibleAsync`) |
| `FindVisiblePricesAsync` | `B/PurchasesWholesaleCatalog.cs` (`FindVisibleImagesAsync`) |
| `FindProductVariantsAsync` | `B/PurchasesCatalogLookup.cs` (`RefsOfAsync`) y `B/CatalogVariantReads.cs` |
| Migración y su prueba | `P/Infrastructure/Persistence/Migrations/20261222092438_AddSupplierProducts.cs`, `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/SupplierProductsMigrationTests.cs` |
| Pruebas HTTP y evidencia | `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/SupplierProductApiTests.cs` con `tests/Shared/ApiEvidence.cs` |
| Entrada real por la recepción del WMS | `tests/Modules/Wms/Modules.Wms.IntegrationTests/Inbound/ReceivingIncidentResolutionApiTests.cs` con `ReceivingTestSupport.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: el `Up` nunca borra datos; TDD con evidencia literal de RED y GREEN; 403 y nunca 404 para otro tenant, con doble capa (política y
  handler); validador aunque el dominio valide; errores de base en Infrastructure y por nombre de índice; auditoría en la misma transacción; API
  como BFF con el motivo en el DTO; `.cs` con la herramienta de edición; línea `Session:` en cada commit; el implementador no corre el gate.
- `.claude/rules/mayorista-compras.md`: todo escritor de `supplier_id` guarda por `PurchasesUnitOfWork`; nunca emparejar por código; lo que
  completa la confirmación no emite `purchases.supplier_product.linked`; no atrapar el choque del vínculo en el aplicador; el vínculo se borra
  con el producto y con el proveedor.
- `.claude/rules/sql-entre-modulos.md`: cada lectura por nombre se anota ahí con la prueba que la amarra contra el esquema migrado.
- `.claude/rules/wms.md`: el ledger es inmutable y está particionado; `document_type` no se renombra.
- `.claude/rules/build-y-despliegue.md`: expand/contract; `dotnet ef migrations add` con el factory de diseño, sin `--startup-project`.
- `.claude/rules/pruebas-y-entorno-local.md`: lo que no toca base ni HTTP va en `*.UnitTests`; permisos por `X-Permissions`.
- `src/BuildingBlocks/BuildingBlocks.Application/AdvisoryLockNamespaces.cs`: todo namespace de dos claves se declara ahí
  (`AdvisoryLockNamespaceTests`).

## 5. Archivos

`TU/` = `tests/Modules/Purchases/Modules.Purchases.UnitTests/`, `TI/` = `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/`.

**Crear (producción)**

| Archivo | Responsabilidad |
|---|---|
| `P/Application/ProductSupplierDtos.cs` | `ProductSuppliersDto`, `ProductSupplierDto`, `ProductSupplierRefDto`, `UpdateSupplierProductRequest` |
| `P/Application/ListProductSuppliers.cs` | Consulta y handler del `GET` |
| `P/Application/ProductSuppliersReader.cs` | Arma la lista del producto, por lotes |
| `P/Application/UpdateSupplierProduct.cs` | Comando, validador y handler del `PUT` |
| `P/Application/DeleteSupplierProduct.cs` | Comando y handler del `DELETE` |
| `P/Application/SetPreferredSupplierProduct.cs` | Comando y handler de `preferred` |
| `P/Application/SupplierProductPreference.cs` | El primer vínculo es el preferido |
| `P/Application/SupplierCostRecorder.cs` | El costo confirmado de una externa va al vínculo |
| `P/Application/SupplierProductCostRules.cs` | Reglas de código, costo y moneda, compartidas |
| `P/Infrastructure/Persistence/SupplierProductVariantLock.cs` | Namespace y clave del candado |
| `P/Infrastructure/Persistence/Migrations/<fecha>_AddProductSuppliers.cs` (y `.Designer.cs`) | Columnas, restricciones, índices y siembra |
| `B/PurchasesReceiptsReader.cs` | Entradas reales por proveedor y variante |

**Modificar (producción)**

| Archivo | Cambio |
|---|---|
| `P/Domain/SupplierProduct.cs` | Externo, costo, preferido y versión |
| `P/Domain/PurchasesErrorCodes.cs` | Dos códigos nuevos |
| `P/Application/Ports.cs` | Métodos nuevos de los tres repositorios y lectores, `IPurchasesReceiptsReader`, `PurchasesProductVariant`, `ProductId` |
| `P/Application/WholesalePorts.cs` | `IWholesaleCatalog.FindVisiblePricesAsync` |
| `P/Application/SupplierProductDtos.cs` | Cuerpo y respuesta del `POST` con `supplierVariantId` opcional |
| `P/Application/LinkSupplierProduct.cs` | Forma externa, validador y preferido |
| `P/Application/LinkPurchaseOrderLine.cs` | Preferido al vincular |
| `P/Application/WholesaleOrderEventApplier.cs` | Preferido al completar un pendiente; clave no nula |
| `P/Application/OwnProductResolver.cs` | Un vínculo externo también se resuelve |
| `P/Application/ConfirmPurchaseOrder.cs` | Transacción y `SupplierCostRecorder` |
| `P/Application/TransitionPurchaseOrder.cs` | Lo mismo al confirmar al enviar |
| `P/Application/PurchasesAuditActions.cs` | Tres acciones nuevas |
| `P/Application/PurchasesConflicts.cs` | El 404 del vínculo y su 412 |
| `P/Infrastructure/Persistence/PurchasesDbContext.cs` | Mapeo, restricciones e índices |
| `P/Infrastructure/Persistence/PurchasesUnitOfWork.cs` | Traducción de los dos índices nuevos |
| `P/Infrastructure/Persistence/SupplierProductRepository.cs` | Candado, `FOR UPDATE` por id y por variante, `Remove` |
| `P/Infrastructure/Persistence/PurchaseOrderRepository.cs` | `SummarizePurchasesAsync` |
| `P/Infrastructure/Persistence/Migrations/PurchasesDbContextModelSnapshot.cs` | Generado |
| `P/Api/SupplierProductEndpoints.cs` | Cuatro rutas nuevas y el 422 del `POST` |
| `src/Modules/Wholesale/Modules.Wholesale.Application/WholesaleOffers.cs` | `PricesVisibleAsync` |
| `B/PurchasesWholesaleCatalog.cs`, `B/PurchasesCatalogLookup.cs` | Los métodos nuevos de sus puertos |
| `B/Registration/PurchasesRegistration.cs` | Handlers, servicios y `IPurchasesReceiptsReader`, a mano |
| `src/BuildingBlocks/BuildingBlocks.Application/AdvisoryLockNamespaces.cs` | `SupplierProductVariant` |
| `README.md` | Las rutas, el modelo y el costo |
| `.claude/rules/mayorista-compras.md` | Costo de lista o guardado, un solo decisor del preferido, los dos caminos que confirman |
| `.claude/rules/sql-entre-modulos.md` | `PurchasesReceiptsReader` y sus pruebas |

**Pruebas**

| Archivo | Qué cubre |
|---|---|
| `TU/SupplierProductTests.cs` (modificar) | Externo, versión, costo y preferido |
| `TU/ProductSuppliersReaderTests.cs` (crear) | Costo, cantidad, orden y huérfanos |
| `TU/LinkSupplierProductHandlerTests.cs` (modificar) | Forma externa y preferido |
| `TU/UpdateSupplierProductHandlerTests.cs`, `TU/DeleteSupplierProductHandlerTests.cs`, `TU/SetPreferredSupplierProductHandlerTests.cs` (crear) | Guardas y auditoría |
| `TU/SupplierCostRecorderTests.cs` (crear) | Costo al confirmar |
| `TU/TransitionPurchaseOrderAutoConfirmTests.cs`, `TU/WholesaleOrderEventApplierTests.cs`, `TU/LinkPurchaseOrderLineHandlerTests.cs` (modificar) | Los llamadores |
| `TU/PurchasesFakes.cs`, `TU/LinkedPurchasesFakes.cs` (modificar) | Los puertos nuevos |
| `tests/Modules/Wholesale/Modules.Wholesale.UnitTests/WholesaleOffersTests.cs` (modificar) | `PricesVisibleAsync` |
| `TI/ProductSuppliersMigrationTests.cs` (crear) | Migración y siembra |
| `TI/SupplierProductPersistenceTests.cs` (modificar) | Índices, traducción y resumen de compras |
| `TI/Linked/ProductSuppliersApiTests.cs` (crear) | Las rutas, con evidencia |
| `TI/Linked/SupplierProductCleanupTests.cs` (modificar) | Borrados con externos |
| `tests/Modules/Wms/Modules.Wms.IntegrationTests/Inbound/PurchasesReceiptsReaderTests.cs` (crear) | El SQL contra una recepción real |
| `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` (modificar) | Claves de los validadores |

## 6. Pasos

Cuatro bloques. Cada paso: prueba primero (RED), cambio (GREEN), commit. Si el RED es de compilación, la evidencia es la salida del build y no se
levantan contenedores. La integración se filtra por nombre de prueba; la clase completa corre una vez al final del bloque.

**Contrato de la evidencia** (`docs/evidencia.md` del plugin): cada `.json` queda en `TestResults/evidencia/` con `prueba`,
`peticion { metodo, ruta, cabeceras, cuerpo }` y `respuesta { status, cabeceras, cuerpo }`. Lo escribe
`ApiEvidence.WriteAsync("<archivo>.json", request, body, response)` con datos del harness.

### Bloque A — Dominio y tabla

**A1. Dominio (CA-2, CA-3).** Primero, en `SupplierProductTests`:

- `AnExternalLinkKeepsItsCodeCostAndCurrency`: nace con versión 1, sin variante del proveedor y sin preferencia;
- `EditingWithTheSameValuesChangesNothing` y `EditingRaisesTheVersion`;
- `RecordingACostReplacesTheCostAndKeepsTheSupplierCode`;
- `ChangingTheTargetDropsThePreference`.

Cambio: `SupplierProduct`, `PurchasesErrorCodes` y los sitios que leían `SupplierVariantId` como no nulo.

**A2. Migración (CA-2).** Primero, en `ProductSuppliersMigrationTests`:

- `TheOldestLinkOfEachVariantBecomesPreferred`: con dos vínculos de una variante y uno pendiente, queda marcado sólo el más antiguo;
- `ExistingLinksKeepTheirData`: las columnas de antes quedan byte por byte iguales, con versión 1 y sin costo.

Cambio: `PurchasesDbContext` y la migración.

**A3. Persistencia (CA-2).** Primero, en `SupplierProductPersistenceTests`:

- `TwoPreferredLinksOfAVariantAreAConcurrencyConflict`: `RequestConcurrencyException`, no un 500;
- `TheSameExternalSupplierAndVariantTwiceIsALinkConflict`, y otro proveedor con la misma variante sí entra;
- `PurchasesAreSummarizedBySupplierAndVariant`: suma sólo lo confirmado de órdenes `Received`, la fecha es la de confirmación, y no entran una
  línea rechazada, una orden cancelada ni otro tenant.

Cambio: repositorios, `SupplierProductVariantLock`, `AdvisoryLockNamespaces` y `PurchasesUnitOfWork`.

### Bloque B — Leer

**B1. Precios que no lanzan (CA-1).** Primero, en `WholesaleOffersTests`:

- `VisiblePricesWithoutRelationshipAreEmpty`, `VisiblePricesOfAHiddenListAreEmpty`;
- `VisiblePricesSkipWhatIsNotVisibleAndKeepTheRest`: con un producto oculto y otro visible, viene el visible.

Cambio: `PricesVisibleAsync` y `FindVisiblePricesAsync`.

**B2. Armar la lista (CA-1, CA-4).** Primero, en `ProductSuppliersReaderTests`:

- `AWholesalerCostComesFromItsListWithoutVat`: lista 11.900 con IVA 19 % da 10.000 y la moneda del mayorista;
- `HiddenPricesOrAnInactiveRelationshipLeaveTheCostNull`: costo y moneda nulos, y los demás proveedores conservan el suyo;
- `AnExternalCostAndThatOfAnUnlinkedWholesalerAreTheStoredOnes`;
- `ReceivedQuantityUsesTheLedgerWithInventory`: con 8 en el ledger y 10 confirmadas, da 8; sin entradas, 0;
- `ReceivedQuantityUsesTheOrdersWithoutInventory`: con el módulo apagado, y con el producto que no maneja inventario, da 10;
- `RowsComeByVariantPreferredFirstAndThenByName`.

Cambio: `ProductSuppliersReader`, DTOs, `ListProductSuppliersHandler` y los métodos nuevos de los puertos.

**B3. El SQL de las entradas (CA-4).** Primero, en `PurchasesReceiptsReaderTests` (Wms), con el adaptador real, una recepción confirmada por HTTP y la
fila de `purchases.purchase_orders` de esa orden:

- `AWarehouseReceiptCountsForTheSupplierOfItsOrder`;
- `WhatIsReturnedToTheSupplierIsSubtracted`: llegan 12 de 10, se devuelven 2 y da 10;
- `AnAdjustmentOrAnotherTenantDoesNotCount`;
- `WithTheWmsModuleOffThereIsNoReading`: nulo.

Cambio: `PurchasesReceiptsReader` y su registro.

**B4. `GET` por HTTP (CA-1, CA-4, CA-7).** Primero, en `ProductSuppliersApiTests`:

| Prueba | Afirma | Evidencia |
|---|---|---|
| `TheProductListsItsWholesalerAndItsExternalSupplier` | Los dos vínculos con todos los campos; `variantName` nulo sin opciones | `ProductSuppliers_lista_200.json` |
| `AVariantWithOptionsShowsItsName` | `variantName` con los valores | — |
| `HiddenPricesAnswer200WithoutCost` | `SetShowPricesAsync(false)`: 200 y costo nulo | `ProductSuppliers_precios_ocultos_200.json` |
| `ABlockedRelationshipAnswers200WithoutCost` | `BlockRelationshipAsync`: 200 y costo nulo | — |
| `AProductWithoutSuppliersIsAnEmptyList` | 200 con `items: []` | — |
| `ReceivingAnOrderAddsToItsSupplier` | Inventario básico: tras recibir 5, sondea hasta `receivedQuantity` 5, con `lastPurchasedAt` | `ProductSuppliers_recibido_200.json` |
| `AnUnknownProductIs404` | `catalog.product.not_found` | — |
| `AnotherTenantOrWithoutPermissionIs403OnRead` | 403, nunca 404 | `ProductSuppliers_otro_tenant_403.json` |

El stock lo aplica el worker del host, que espera 30 s al arrancar: el sondeo usa el tope de `SupplierProductConfirmationTests` (`StockTimeout`).
Cambio: endpoint y registro.

### Bloque C — Mantener

**C1. Preferido automático (CA-2).** Primero: `TheFirstLinkIsPreferredAndTheSecondIsNot` (`LinkSupplierProductHandlerTests`),
`LinkingALineMakesTheFirstLinkPreferred` (`LinkPurchaseOrderLineHandlerTests`) y `CompletingAPendingLinkMakesItPreferred`
(`WholesaleOrderEventApplierTests`). Cambio: `SupplierProductPreference` y sus tres llamadores.

**C2. Alta de un externo (CA-2, CA-7).** Primero, en `LinkSupplierProductHandlerTests`: `AnExternalSupplierIsLinkedWithItsCodeAndCost`,
`AnExternalWithoutCostOrCurrencyIsAFieldError`, `ALinkedSupplierWithoutItsVariantIsAFieldError`, `ACostOnAWholesalerIsRejected`. Y por HTTP, en
`ProductSuppliersApiTests`:

| Prueba | Afirma | Evidencia |
|---|---|---|
| `AnExternalSupplierIsAdded` | 201, sin `supplierVariantId`, y sale en el `GET` como preferido | `SupplierProduct_externo_201.json` |
| `TheSameExternalSupplierTwiceIs409` | `already_linked` con `ownProduct` | `SupplierProduct_externo_repetido_409.json` |
| `TwoFirstLinksAtTheSameTimeLeaveOnePreferred` | Dos proveedores a la vez: dos 201 y un solo preferido | — |

Cambio: `LinkSupplierProduct.cs`, `SupplierProductCostRules`, DTO y `ValidationErrorKeys.snapshot.txt`.

**C3. Editar, preferir y quitar (CA-1, CA-2, CA-5, CA-7).** Primero, las unitarias de cada handler: orden de guardas, pendiente y huérfano 404, sin
cambios no audita, y la acción auditada. Y por HTTP:

| Prueba | Afirma | Evidencia |
|---|---|---|
| `EditingAnExternalReturnsTheWholeList` | 200 con código, costo y versión nuevos | `SupplierProduct_editar_200.json` |
| `EditingTheCostOfAWholesalerIs422` | `cost_from_wholesaler`, y la fila igual; sólo con `supplierCode` es 200 | `SupplierProduct_costo_mayorista_422.json` |
| `ChangingThePreferredUnmarksThePrevious` | 200, uno solo marcado, y las dos versiones nuevas | `SupplierProduct_preferido_200.json` |
| `TwoPreferredAtTheSameTimeLeaveOne` | Nunca 500 y un solo marcado | — |
| `AStaleVersionIs412AndAMissingOneIs428` | En las tres rutas, sin cambios | `SupplierProduct_version_vieja_412.json` |
| `RemovingALinkKeepsOrdersAndStock` | 204; la orden, sus líneas y el saldo iguales; el catálogo del mayorista con `ownProduct` nulo | `SupplierProduct_quitar_204.json` |
| `AfterRemovingTheNextPurchaseAsksAgain` | La siguiente orden aprobada deja la línea por vincular | — |
| `AnotherTenantOrAReaderCannotWrite` | 403 en `POST`, `PUT`, `preferred` y `DELETE`, nunca 404 | `SupplierProduct_escribir_otro_tenant_403.json` |

Cambio: los tres handlers, `OwnProductResolver`, auditoría, endpoints y registro.

**C4. Borrados (CA-6).** Primero, en `SupplierProductCleanupTests`: `DeletingTheProductRemovesItsExternalLinks` y
`DeletingAnExternalSupplierWithoutOrdersRemovesItsLinks`, sembrados por el `POST`. Se espera que pasen sin cambio de producción: son la red de que
la columna nula no los deja fuera. Se declara así en el commit, sin fingir un RED.

### Bloque D — Confirmar y documentar

**D1. Costo al confirmar (CA-3).** Primero, en `SupplierCostRecorderTests`:

- `ConfirmingUpdatesTheCostOfTheLink` y `ConfirmingCreatesTheMissingLinkAsPreferred`;
- `ARejectedLineDoesNotTouchTheLink`, `ALinkedOrderIsIgnored`, `ADeletedVariantDoesNotLeaveALink`.

En `TransitionPurchaseOrderAutoConfirmTests`: `ConfirmingOnSendAlsoRecordsTheCost`. Y por HTTP, en `ProductSuppliersApiTests`:

| Prueba | Afirma | Evidencia |
|---|---|---|
| `ConfirmingAnExternalOrderUpdatesTheLinkAndNotTheProduct` | El `GET` trae el costo confirmado; `catalog.product_variant_costs` queda igual | `ProductSuppliers_costo_confirmado_200.json` |
| `ConfirmingOnSendCreatesTheLink` | Con el ajuste prendido, enviar crea el vínculo | — |

Cambio: `SupplierCostRecorder`, los dos handlers y su registro.

**D2. Documentación.** README y las dos reglas, con la prueba que amarra el SQL por nombre. Sin prueba: no hay comportamiento.

Cobertura: CA-1 → B1, B2, B4, C3 · CA-2 → A1, A2, A3, C1, C2, C3 · CA-3 → A1, D1 · CA-4 → A3, B2, B3, B4 · CA-5 → C3 · CA-6 → C4 ·
CA-7 → B4, C3.

Al terminar, el implementador corre `.\scripts\test-feature.ps1 -DryRun`; el gate lo corre la sesión que cierra.

## 7. Atajos prohibidos

- Evidencia tomada a mano: sólo vale la que dejan las pruebas.
- Datos reales en un `.json`: sólo datos de seed.
- Atrapar el 403 o el 422 de `PriceAsync` para dejar el costo nulo, o pedir el precio vínculo por vínculo.
- Guardar en la fila el costo del mayorista, o devolver el guardado cuando la lista está oculta.
- Sacar `receivedQuantity` de las órdenes con el inventario activo, o contar sólo una de las dos formas del ledger.
- Decidir el preferido fuera de `SupplierProductPreference`, o sin el candado de la variante.
- Atrapar el choque del índice del preferido y reintentar a ciegas, o quitar el índice para que un solo guardado pase.
- Llamar a `SupplierCostRecorder` sólo desde uno de los dos caminos que confirman.
- Tocar el costo o el margen en Catalog al confirmar.
- Traducir `23505` sin mirar el nombre del índice.
- Responder 404 a otro tenant, o dejar la autorización sólo en la política.
- Un `DELETE` o un `DROP` en el `Up`, o sembrar vínculos externos que la tarjeta no pidió.
- Cambiar lo que afirman las pruebas de la 611, la 613 o la 627 para que pasen.
- Regenerar `ValidationErrorKeys.snapshot.txt` sin leer que sólo cambian las claves de los validadores de este spec.

## 8. Lo que queda al criterio del implementador

- Nombres privados, y cómo se parte `LinkSupplierProductHandler` entre sus dos formas.
- Si `SummarizePurchasesAsync` es una o dos consultas, sin una por variante ni por proveedor.
- Textos de los mensajes en inglés.
- La réplica de `ProductSuppliersMigrationTests` y cómo siembra la orden `PurchasesReceiptsReaderTests`.
- Qué ayudantes comparten las pruebas nuevas en `PurchasesApiHarness` y `LinkedPurchasesHarness`.

No queda a su criterio: rutas, status, códigos, nombres de campos, cuándo el costo es de lista o guardado, qué movimientos suman, ni qué pasa con el
preferido al quitarlo.
