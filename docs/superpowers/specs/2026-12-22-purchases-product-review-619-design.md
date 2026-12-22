# Compras: revisar y separar productos emparejados sólo por código (tarjeta 619) — diseño

Tarjeta: 619 de Lulo CRM. Rebanada 5 de 5. Contrato aprobado por el owner el 2026-12-21.
Rama: `feature/purchases-review-matched-products-619`, desde `develop` `cf54be3a9` (con la 611, la 613, la 615, la 617, la 627, la 628 y la 657 mergeadas).
Spec anterior: [`617`](2026-12-22-purchases-compare-suppliers-617-design.md).

## 1. Qué y por qué

Las compras anteriores emparejaron productos sólo por código y pueden haber cruzado inventario. Se listan para que una persona confirme si son el mismo
producto o los separe.

Criterios de aceptación (copiados de la tarjeta):

- **CA-1.** Entra un producto propio que recibió líneas de más de un mayorista, y también uno que ya existía y se emparejó por código con un solo
  mayorista. No entra lo que ya tiene vínculo.
- **CA-2.** `confirm` crea los vínculos de todos sus orígenes y el producto sale de la lista.
- **CA-3.** `split` vincula cada origen con su producto y crea los nuevos en el mismo guardado: o se aplica todo o nada.
- **CA-4.** Separar no mueve stock.
- **CA-5.** Separar corrige las líneas de órdenes confirmadas cuya recepción no ha empezado (tampoco en el WMS); las recibidas no cambian.
- **CA-6.** Dos personas a la vez: una lo resuelve y la otra recibe 409.
- **CA-7.** Otro tenant o sin permiso: 403.

Prototipo: <https://claude.ai/artifact/TMAMbXA2zghG496hGHe34H>, mesas `6-revisar`, `6d-distintos`, `6v-vacio`.
Necesidad: https://trello.com/c/Q0NadTgn
Evidencia: API

Habilita: <https://trello.com/c/5F2Cjwgl> (frontend).
Fuera de esta rebanada: repartir el stock existente (se hace con un ajuste en Bodega, que ya existe).
Decisiones pendientes del owner: ninguna.

## 2. Diseño

### 2.1 Términos

- **Producto del proveedor** (`SupplierProduct`): vínculo entre un producto propio y el que vende un **Proveedor**, con su código y su costo.
  _Evitar:_ equivalencia, homologación. Ya está en `docs/glosario.md`.
- *Origen* (sólo de este spec; `source` en el contrato): un producto de un mayorista, `(supplierId, supplierVariantId)`, que llegó en líneas de órdenes a un
  producto propio.

### 2.2 Lo verificado en el código

- `PurchaseOrderLine` guarda `VariantId`, `SupplierVariantId`, `Code`, `Name` y `CreatedInCatalog`, como dice la tarjeta. La lista se calcula de ahí, sin
  otro estado.
- **Hoy ya nadie empareja por código** (tarjeta 613, `WholesaleOrderEventApplier`): lo que hay que revisar son filas viejas.
- La migración `AddSupplierProducts` ya sembró los vínculos sin duda (producto que creó una compra, con un solo origen). Lo dudoso quedó sin vínculo.
- Sólo una línea de mayorista trae `SupplierVariantId`: una orden externa se arma con la variante propia elegida por una persona y nunca entra.
- **El WMS no reserva ni espera nada por línea mientras la orden está sólo confirmada.** `OpenInboundDocumentHandler` copia las líneas de la orden, con su
  variante, a `wms.inbound_documents` al abrir el documento. Después sólo llena variantes nulas (`InboundDocument.RefreshVariants`): una variante ya copiada no
  cambia. Sin WMS, el stock lo mueve el evento `purchases.order.received.v1`, con las variantes que tenga la orden al recibirse.

### 2.3 Contrato

Bajo `/api/v1/tenants/{tenantId}/purchases`. Sin permisos nuevos: las dos mitades de cada uno (constante en `PurchasesPermissions`, política en
`PurchasesRegistration.AddPurchasesModulePolicies`) ya existen.

| Ruta | Permiso | Éxito |
|---|---|---|
| `GET /product-reviews?page&pageSize` | `purchases.order.read` | 200 `ProductReviewsResponse` |
| `POST /product-reviews/{variantId}/confirm` (sin cuerpo) | `purchases.order.manage` | 204 |
| `POST /product-reviews/{variantId}/split` | `purchases.order.manage` | 204 |

```json
{ "items": [ { "variantId": "…", "code": "001", "name": "Guante nitrilo M", "stock": 14,
    "sources": [ { "supplierId": "…", "supplierName": "Mayorista Andina", "supplierVariantId": "…", "supplierCode": "001",
                   "supplierProductName": "Guante nitrilo L", "receivedQuantity": 8, "suggestedCode": "001-2" } ] } ],
  "total": 1, "page": 1, "pageSize": 50 }
```

```json
{ "moves": [ { "supplierId": "…", "supplierVariantId": "…", "variantId": null, "newProduct": { "name": "Guante nitrilo L", "code": "001-2" } } ] }
```

Errores de `confirm` y `split`, en orden (van sin `If-Match`: el 409 cumple ese papel):

| # | Respuesta | Cuándo |
|---|---|---|
| 1 | 403 `authorization.denied` | Otro tenant o sin permiso; nunca 404 |
| 2 | 422 `validation.failed` (sólo `split`) | La forma del cuerpo (2.7) |
| 3 | 404 `catalog.product.not_found` | `variantId` de la ruta no es una variante del tenant |
| 4 | 409 `purchases.product_review.resolved` | El producto no tiene revisión pendiente, o un `move` nombra un origen que ya no está pendiente en él |
| 5 | 422 `validation.failed` en `moves[i].variantId` | La variante elegida no es del tenant |
| 6 | 409 `catalog.product.code_taken` con `errors["moves[i].newProduct.code"]` | El código del producto nuevo está en uso |

### 2.4 Qué entra en la lista (CA-1)

**Una sola regla, en un solo lugar: `ProductReviewReader`** (Application). La usan la lista, `confirm` y `split`.

- *Origen pendiente* de un producto propio: tiene alguna línea con ese `variant_id`, confirmada con cantidad mayor que 0, en una orden `Confirmed` o
  `Received`; y no tiene vínculo. Un vínculo **huérfano** (su variante propia ya no existe) cuenta como sin vínculo, la regla de la 611. Uno pendiente de
  crear (`IsPending`) sí cuenta como vínculo: una persona ya decidió.
- *Se emparejó por código*: ninguna línea de ese origen con ese producto, en una orden de cualquier estado, tiene `CreatedInCatalog`.
- **El producto entra si existe en el catálogo y al menos un origen pendiente se emparejó por código.** Eso cubre las dos frases de CA-1: con dos mayoristas,
  a lo sumo uno creó el producto y el otro se emparejó; y uno que ya existía no lo creó nadie. `sources` trae **todos** los orígenes pendientes, también el
  que lo creó.

**`IPurchaseOrderRepository.ListUnlinkedSourcesAsync(tenantId, variantId?, ct)`** (Infrastructure) hace una sola consulta agrupada, sin rastreo, sobre tablas
propias del módulo:

```sql
SELECT l.variant_id, o.supplier_id, l.supplier_variant_id, p.variant_id AS link_variant_id,
       bool_or(l.created_in_catalog) AS created, min(o.created_at) AS first_ordered_at,
       -- código, nombre, moneda y costo confirmado de la línea comprada más reciente (created_at, order_id, ordinal)
FROM purchases.purchase_order_lines l
JOIN purchases.purchase_orders o ON o.id = l.order_id
LEFT JOIN purchases.supplier_products p
  ON p.tenant_id = o.tenant_id AND p.supplier_id = o.supplier_id AND p.supplier_variant_id = l.supplier_variant_id
WHERE o.tenant_id = {tenantId} AND l.variant_id IS NOT NULL AND l.supplier_variant_id IS NOT NULL
  AND (p.id IS NULL OR (p.variant_id IS NOT NULL AND p.variant_id <> l.variant_id))
GROUP BY l.variant_id, o.supplier_id, l.supplier_variant_id, p.variant_id
HAVING bool_or(o.status IN ('Confirmed', 'Received') AND l.confirmed_quantity > 0)
```

Las filas con `link_variant_id` son de un vínculo hacia **otra** variante. El lector las descarta si esa variante existe y las conserva si es huérfano; el
filtro del `WHERE` deja fuera las compras normales, así que el resultado es chico y no crece con las compras nuevas.

**Paginación.** `PurchaseOrderPaging` (50 por defecto, tope 200, recorte silencioso). Se pagina en memoria: qué variantes existen y su nombre viven en
Catalog, que Compras lee por `IPurchasesCatalogLookup.FindVariantsAsync` en un lote. `total` se cuenta después de descartar, así que el contador es exacto.
Orden: nombre, código e id.

### 2.5 Armar la página

`ListProductReviewsHandler` lee por lotes, **sólo para la página**, nunca por producto:

- `supplierName`: `IPurchasesSupplierLookup.FindManyAsync`; ausente, `PurchaseOrderComposer.UnknownName`.
- `stock`: `VisibleStockReader`, el único que decide quién ve el existente.
- `receivedQuantity`: **`ReceivedQuantityReader`** (Application, nuevo), extraído de `ProductSuppliersReader`: del ledger del WMS si está prendido y la
  variante maneja inventario; si no, lo confirmado en órdenes recibidas. `ProductSuppliersReader` pasa a usarlo y su salida no cambia.
- `suggestedCode`: **`OwnCodeSuggester.SuggestManyAsync`**, nuevo: un código libre por origen, **sin repetir** en la página, con una consulta por ronda de
  candidatos. Dos orígenes con código `001` reciben `001-2` y `001-3`. `SuggestAsync` pasa a usarlo.

`sources` va en este orden: el que creó el producto, luego por `first_ordered_at`, luego por ids.

### 2.6 Resolver (CA-2 a CA-6)

`confirm` es un `split` sin movimientos. Los dos handlers autorizan (y `split` valida) y llaman a **`ProductReviewResolver`** (Application, nuevo):

1. El producto existe (404) y tiene revisión pendiente (409).
2. Abre **una** transacción de `IPurchasesUnitOfWork`.
3. `FindManyForUpdateAsync` de los orígenes, por proveedor en orden de id: bloquea las filas huérfanas que se van a reutilizar.
4. `LockVariantsAsync` del producto revisado y de las variantes elegidas, **en una sola llamada** (la llamada ordena por id).
5. **Vuelve a leer la revisión.** Si ya no está pendiente, o falta un origen de `moves`: 409. Aquí pierde la segunda persona (CA-6).
6. Comprueba las variantes elegidas (422) y los códigos nuevos con `OwnCodeSuggester.TakenAsync` (409). Van después del paso 5: si fueran antes, quien
   pierde la carrera recibiría `code_taken` por el producto que acaba de crear quien ganó.
7. Crea los productos nuevos con `IPurchasesCatalogWriter.CreateVariantAsync`, que ya enrola Catalog en la transacción de Compras. Costo y moneda, los de la
   línea más reciente del origen; sin precio de venta.
8. Vincula **cada** origen pendiente con su destino, el del `move` o el producto revisado: `SupplierProduct.LinkedTo`, o `LinkTo` sobre la fila huérfana.
9. Marca los preferidos (abajo).
10. Con movimientos, corrige las órdenes (2.8).
11. Audita, guarda y confirma.
12. Ya confirmada, copia la foto de los productos creados con `CreatedProductImageCopier`, si el proveedor sigue vinculado.

Una falla en cualquier paso deshace todo, incluidos los productos creados (CA-3).

**Traducción de errores.** No hay ninguna nueva en la base. El código repetido lo traduce `CatalogUnitOfWork` por nombre de índice a
`catalog.product.code_taken`; el resolutor lo convierte en `OwnCodeTakenException`, que gana un constructor con el campo. Si otra persona vinculó un origen por
otra ruta (`POST /supplier-products`, `…/lines/{lineId}/link`), choca `IX_supplier_products_tenant_supplier_variant`; `PurchasesUnitOfWork` ya lo traduce a
`SupplierProductLinkConflictException` y el resolutor, fuera de la transacción, responde 409 `purchases.product_review.resolved`.

**Preferido.** `SupplierProductPreference` sigue siendo el único que decide. Suma `MarkFirstAsync(links, now, ct)`: toma los candados, lee una vez los vínculos
que ya hay y marca, por variante sin vínculo previo, **el primero** de la lista. Llamar `MarkIfFirstAsync` por cada uno marcaría varios: lee de la base y no ve
los que aún no se guardan. `MarkIfFirstAsync` queda como la llamada de uno.

**Auditoría**, en la misma transacción y con acciones que ya existen: `purchases.supplier_product.linked` por vínculo (campos `supplierId`,
`supplierVariantId` y `variantId` o `newProduct`) y `purchases.order.line_linked` por orden corregida (`["lines"]`). El actor es la persona.

**Orden de candados:** filas de vínculos, variantes, filas de órdenes, `inbound-source` del WMS, proveedor (`SupplierReferenceLock`, al guardar). Es el
orden de vincular una línea y de confirmar una orden.

### 2.7 Validador de `split`

`SplitProductReviewValidator` (FluentValidation: nombre y código son texto libre) da el campo:

- `moves`: al menos uno, ninguno nulo y ningún origen repetido;
- `moves[i].supplierId` y `moves[i].supplierVariantId`: no vacíos;
- destino: `SupplierProductTargetRules`, que ya dice «uno solo de `variantId` o `newProduct`» y los topes de nombre y código. El `move` implementa
  `ISupplierProductTarget` y su validador se aplica con `RuleForEach(…).SetValidator(…)`;
- `moves[i].variantId`: distinta de la variante de la ruta (lo que se queda no va en `moves`).

### 2.8 Corregir órdenes sin mover stock (CA-4, CA-5)

- **`IPurchaseOrderRepository.ListConfirmedByVariantForUpdateAsync(tenantId, variantId, ct)`**: exige transacción; bloquea `FOR UPDATE OF o`, en orden de id, las
  órdenes `Confirmed` con una línea de mayorista en esa variante; las carga con sus líneas **en otra sentencia**. Con la fila bloqueada, quien reciba o edite
  esa orden a la vez espera y recibe su 412 de siempre; si la recepción ganó, la orden ya no es `Confirmed` y no sale. `split` no responde 412 por eso.
- **`IStartedReceptions.LockAndFindAsync(tenantId, orderIds, ct)`** (puerto de Compras; adaptador `PurchasesStartedReceptions` en Bootstrapper): por cada orden,
  en orden de id, toma el candado que toma `OpenInboundDocumentHandler` (`AdvisoryLockNamespaces.Wms`, `inbound-source:PurchaseOrder:{id:N}`) y después lee
  cuáles tienen una fila en `wms.inbound_documents`, abierta o cerrada. Sin el candado, el WMS podría copiar la variante vieja mientras se separa. La clave
  sale a `InboundSourceLock.KeyFor` en `Modules.Wms.Application`, y la usan los dos.
- **`PurchaseOrder.MoveLinesToVariants(fromVariantId, targets, now)`** (Domain; `targets` es `supplierVariantId` → variante propia): sólo en `Confirmed`;
  cambia `VariantId` de las líneas que coinciden en las dos variantes, deja `CreatedInCatalog` en `false` y sube `Version` una vez. No toca cantidades, costos
  ni las demás líneas. Devuelve si cambió algo.

**Por qué no mueve stock:** una orden sin recepción no ha sumado inventario, y Compras no escribe en `wms`. Lo ya recibido se queda en el producto actual.

### 2.9 Precisiones del contrato

Ninguna cambia una ruta, un campo, un código ni un permiso aprobados. Van también en el comentario de cierre.

- **D-1. `confirm` y `split` responden 204.** La tarjeta no dice el cuerpo; el producto sale de la lista y la pantalla la vuelve a pedir.
- **D-2. `sources` trae sólo los orígenes sin vínculo.** Si uno de dos mayoristas ya está vinculado, la lista muestra el otro.
- **D-3. Cuentan órdenes `Confirmed` y `Received`,** líneas con cantidad confirmada mayor que 0. Una cancelada no metió nada al inventario.
- **D-4. `stock` también es nulo sin `wms.stock.read`,** no sólo sin inventario (como en la 611 y la 617). Con inventario y sin saldo es 0.
- **D-5. `receivedQuantity` es del proveedor y del producto propio,** la regla de la 615: si dos productos de un mayorista llegaron al mismo propio, el
  número se repite; con el WMS prendido, lo recibido antes de prenderlo no cuenta.
- **D-6. El 409 `resolved` responde también** a un producto que nunca tuvo revisión y a un `move` cuyo origen no está pendiente en él.
- **D-7. Errores que la tarjeta no nombra,** todos existentes: 404 `catalog.product.not_found` y 422 `validation.failed`.
- **D-8. «La recepción empezó en el WMS» es que la orden tiene documento de entrada,** aunque nadie haya contado: ahí quedó copiada la variante.
- **D-9. `code_taken` marca `moves[i].newProduct.code`,** con el índice del movimiento. Dos `move` con el mismo código nuevo: el segundo lo recibe.
- **D-10. Un proveedor inactivo, bloqueado o que dejó de ser mayorista también se revisa:** el cruce ya pasó y no se pide nada nuevo.

**Límites conocidos.** (1) La lista se deriva: si alguien borra después un vínculo, el producto puede volver a salir. (2) Para llevar dos orígenes a un mismo
producto nuevo hay que crearlo antes en Catálogo y moverlos con su `variantId`. (3) Un origen repartido entre dos productos propios tiene un solo vínculo:
resolver uno lo quita del otro. (4) Una orden con documento de entrada abierto entra al producto actual y se corrige con un ajuste en Bodega. (5) Una línea
que hoy está por vincular no se resuelve aquí: al vincularla, la pantalla ofrece el vínculo que quedó.

### 2.10 Alternativas descartadas

- **Camino corto: que la pantalla encadene `POST /products` y `POST /supplier-products`.** Son varias transacciones: rompe CA-3 y CA-5.
- **Camino corto: una migración que vincule todo con el producto actual.** Da por bueno el cruce que una persona debe revisar.
- **Camino corto: mirar sólo `status = 'Confirmed'`,** sin preguntar al WMS. El conteo abierto quedaría con otra variante que la orden: rompe CA-5.
- **Leer `wms.inbound_documents` sin su candado.** Deja la carrera con quien abre el documento en ese instante.
- **Tabla o columna de «revisado».** Otro estado que se separa de los vínculos; la tarjeta pide calcularlo.
- **Paginar en SQL con `JOIN` a `catalog`.** Otro SQL entre módulos por un conjunto chico.
- **Un candado nuevo por revisión.** El de la variante ya serializa y lo toman las otras rutas que la vinculan.
- **`If-Match` con una versión de la revisión.** No hay fila que versionar.

### 2.11 Avisos esperados del gate y despliegue

Cambia `ValidationErrorKeys.snapshot.txt` (sólo claves de `SplitProductReviewValidator`). **Sin migración,** sin permiso, sin `ProjectReference` y sin namespace
de candado nuevos. En el WMS sólo cambia de dónde sale la clave del candado, no su texto: un pod viejo y uno nuevo se excluyen. Un pod viejo responde 404 en
las rutas nuevas.

## 3. Código a imitar

`P/` = `src/Modules/Purchases/Modules.Purchases.`

| Pieza nueva | Archivo del repo que hace lo mismo |
|---|---|
| `ProductReviewReader` | `P/Application/SupplierOffersReader.cs` |
| `ListProductReviews.cs` (consulta, handler) | `P/Application/ListPurchaseOrders.cs` (página) y `P/Application/ListVariantOffers.cs` (stock) |
| `ProductReviewDtos.cs` (motivo BFF en el DTO) | `P/Application/VariantOfferDtos.cs` |
| `ReceivedQuantityReader` | `P/Application/ProductSuppliersReader.cs` (se mueve) |
| `OwnCodeSuggester.SuggestManyAsync` | `P/Application/OwnCodeSuggester.cs` (`SuggestAsync`) |
| `ProductReviewResolver`, `ConfirmProductReview.cs`, `SplitProductReview.cs` | `P/Application/LinkPurchaseOrderLine.cs` |
| `SupplierProductPreference.MarkFirstAsync` | `P/Application/SupplierProductPreference.cs` (`MarkIfFirstAsync`) |
| `ListUnlinkedSourcesAsync` | `P/Infrastructure/Persistence/PurchaseOrderRepository.cs` (`SummarizePurchasesAsync`; `SqlQuery` como en `FindLatestDraftForUpdateAsync`) |
| `ListConfirmedByVariantForUpdateAsync` | `P/Infrastructure/Persistence/PurchaseOrderRepository.cs` (`FindLatestDraftForUpdateAsync`) |
| `PurchaseOrder.MoveLinesToVariants` | `P/Domain/PurchaseOrder.cs` (`LinkSupplierProduct`) |
| `PurchasesStartedReceptions` | `src/Bootstrapper/PurchasesReceiptsReader.cs` |
| `InboundSourceLock` | `src/Modules/Wms/Modules.Wms.Application/Inbound/ReceivingGate.cs` (`ToggleLockKey`) |
| `ProductReviewEndpoints` | `P/Api/SupplierProductEndpoints.cs` |
| Pruebas HTTP, carrera y evidencia | `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/SupplierOffersApiTests.cs` con `tests/Shared/ApiEvidence.cs` |
| Prueba del adaptador contra el WMS real | `tests/Modules/Wms/Modules.Wms.IntegrationTests/Inbound/PurchasesReceiptsReaderTests.cs` y `ReceivingToggleRaceTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`:
  - 403 y nunca 404 para otro tenant, con doble capa (política y `PurchasesAuthorization.EnsureAuthorized`); todo método de repositorio recibe `tenantId`;
  - un permiso son dos mitades: aquí ya existen;
  - validador de FluentValidation aunque el dominio valide; ningún status a mano, el mapeo es de `ApiExceptionHandler`;
  - los errores de base se traducen en Infrastructure, por nombre de índice; auditoría en la misma transacción;
  - API como BFF, con el motivo en el DTO; colecciones completas;
  - el `Up` nunca borra: aquí no hay migración; si el implementador ve que hace falta una, se detiene y avisa;
  - TDD con evidencia literal; `.cs` con la herramienta de edición; línea `Session:` en cada commit; el implementador no corre el gate.
- `.claude/rules/mayorista-compras.md`: nunca emparejar por código ni reutilizar un producto por su código; el preferido lo decide sólo
  `SupplierProductPreference`; un huérfano se lee como sin vincular; `receivedQuantity` del ledger o de las órdenes; `stock` sólo por `VisibleStockReader`; la
  foto se copia después del commit; todo escritor de `supplier_id` guarda por `PurchasesUnitOfWork`; las líneas del `FOR UPDATE` se cargan aparte.
- `.claude/rules/sql-entre-modulos.md`: el SQL de `PurchasesStartedReceptions` lee columnas del WMS por nombre: se anota ahí, con la prueba que lo amarra.
- `.claude/rules/wms.md`: el WMS no referencia Compras; el ledger es inmutable y aquí no se escribe.
- `.claude/rules/quotations-pos-catalog.md`: no aplica: Catalog se usa sólo por el puerto que ya existe.
- `.claude/rules/pruebas-y-entorno-local.md`: lo que no toca base ni HTTP va en `*.UnitTests`; permisos por `X-Permissions`.

## 5. Archivos

`TU/` = `tests/Modules/Purchases/Modules.Purchases.UnitTests/`, `TI/` = `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/`,
`TW/` = `tests/Modules/Wms/Modules.Wms.IntegrationTests/`.

**Crear (producción)**

| Archivo | Responsabilidad |
|---|---|
| `P/Application/ProductReviewReader.cs` | Qué producto está por revisar y con qué orígenes |
| `P/Application/ProductReviewDtos.cs` | Respuesta de la lista y cuerpo de `split` |
| `P/Application/ListProductReviews.cs` | Consulta y handler de la lista |
| `P/Application/ReceivedQuantityReader.cs` | Lo recibido por proveedor y variante, del ledger o de las órdenes |
| `P/Application/ProductReviewResolver.cs` | La transacción que comparten `confirm` y `split` |
| `P/Application/ConfirmProductReview.cs` | Comando y handler |
| `P/Application/SplitProductReview.cs` | Comando, validador y handler |
| `P/Api/ProductReviewEndpoints.cs` | Las tres rutas |
| `src/Bootstrapper/PurchasesStartedReceptions.cs` | Qué órdenes ya tienen documento de entrada, con el candado del WMS |
| `src/Modules/Wms/Modules.Wms.Application/Inbound/InboundSourceLock.cs` | La clave del candado del origen |

**Modificar (producción)**

| Archivo | Cambio |
|---|---|
| `P/Domain/PurchaseOrder.cs` | `MoveLinesToVariants` |
| `P/Domain/PurchasesErrorCodes.cs` | `ProductReviewResolved = "purchases.product_review.resolved"` |
| `P/Application/Ports.cs` | Los dos métodos de `IPurchaseOrderRepository`, su fila `UnlinkedSource` e `IStartedReceptions` |
| `P/Application/OwnCodeSuggester.cs` | `SuggestManyAsync` |
| `P/Application/ProductSuppliersReader.cs` | Usa `ReceivedQuantityReader` |
| `P/Application/SupplierProductPreference.cs` | `MarkFirstAsync` |
| `P/Application/SupplierProductExceptions.cs` | `OwnCodeTakenException` con el campo |
| `P/Application/PurchasesConflicts.cs` | El 409 de la revisión resuelta |
| `P/Infrastructure/Persistence/PurchaseOrderRepository.cs` | Los dos métodos |
| `src/Modules/Wms/Modules.Wms.Application/Inbound/OpenInboundDocument.cs` | Usa `InboundSourceLock.KeyFor` |
| `src/Bootstrapper/Registration/PurchasesRegistration.cs` | Handlers, lectores, resolutor y adaptador, a mano |
| `src/Api/Program.cs` | `app.MapProductReviewEndpoints()`, junto a `MapSupplierProductEndpoints` |
| `README.md` | Las tres rutas |
| `.claude/rules/mayorista-compras.md` | La regla de qué se revisa, el orden de candados y `MarkFirstAsync` |
| `.claude/rules/sql-entre-modulos.md` | `PurchasesStartedReceptions`: columnas, candado y prueba |

**Pruebas**

| Archivo | Qué cubre |
|---|---|
| `TU/ProductReviewReaderTests.cs` (crear) | Qué entra y qué no |
| `TU/ListProductReviewsHandlerTests.cs` (crear) | Página, orden, lotes y guardas |
| `TU/OwnCodeSuggesterTests.cs` (modificar) | Sugerencias sin repetir |
| `TU/SupplierProductPreferenceTests.cs` (crear) | Un solo preferido por variante |
| `TU/ConfirmProductReviewHandlerTests.cs`, `TU/SplitProductReviewHandlerTests.cs` (crear) | Guardas, vínculos, productos, órdenes y auditoría |
| `TU/PurchaseOrderMoveLinesTests.cs` (crear) | El agregado |
| `TU/PurchasesFakes.cs`, `TU/LinkedPurchasesFakes.cs` (modificar) | Los métodos y el puerto nuevos |
| `TU/` que construyen `ProductSuppliersReader` (modificar) | Sólo cómo se construye; no cambia lo que afirman |
| `TI/ProductReviewPersistenceTests.cs` (crear) | Las dos consultas y su bloqueo |
| `TI/Linked/ProductReviewApiTests.cs` (crear) | Las tres rutas, con evidencia |
| `TI/Linked/LinkedPurchasesHarness.cs` (modificar) | Sembrar una línea emparejada por código (`UPDATE` de `variant_id` y `created_in_catalog`: ese camino ya no existe) |
| `TW/Inbound/PurchasesStartedReceptionsTests.cs` (crear) | El adaptador contra un documento real y su candado |
| `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` (modificar) | Claves de `SplitProductReviewValidator` |

## 6. Pasos

Tres bloques, un implementador por bloque y un commit por paso. Cada paso: prueba primero (RED), cambio (GREEN), commit. Si el RED es de compilación, la
evidencia es la salida del build y no se levantan contenedores. La integración se filtra por nombre (`--filter "FullyQualifiedName~<prueba>"`); la clase
completa corre una vez al final del bloque.

**Contrato de la evidencia** (`docs/evidencia.md` del plugin): cada `.json` queda en `TestResults/evidencia/`, bajo la raíz del worktree, con `prueba`,
`peticion { metodo, ruta, cabeceras, cuerpo }` y `respuesta { status, cabeceras, cuerpo }`. Lo escribe la prueba con
`ApiEvidence.WriteAsync("<archivo>.json", request, body, response)` y datos del harness.

### Bloque A — La lista

**A1. Extraer lo recibido.** Refactor sin comportamiento nuevo: no hay RED y el commit lo dice. La red son `ReceivedQuantityUsesTheLedgerWithInventory`,
`ReceivedQuantityUsesTheOrdersWithoutInventory` y `EverythingIsReadInBatches` de `ProductSuppliersReaderTests`, en verde antes y después. Cambio:
`ReceivedQuantityReader`.

**A2. Sugerencias.** Primero, en `OwnCodeSuggesterTests`: `TwoSourcesWithTheSameCodeGetDifferentSuggestions` (con `001` en uso: `001-2` y `001-3`) y
`ManySuggestionsAreReadInBatches`. Cambio: `SuggestManyAsync`.

**A3. La consulta (CA-1).** Primero, en `ProductReviewPersistenceTests`:

- `SourcesWithoutALinkAreGroupedByProductAndSupplierVariant`: con el código, el nombre, la moneda y el costo de la compra más reciente;
- `ALinkToTheSameProductOrAPendingLinkIsNotASource`, y uno hacia otra variante viene con su `link_variant_id`;
- `CancelledOrRejectedLinesAreNotPurchasesButStillTellWhoCreatedTheProduct`;
- `ExternalOrdersAndOtherTenantsAreLeftOut`.

Cambio: `ListUnlinkedSourcesAsync`.

**A4. La regla (CA-1).** Primero, en `ProductReviewReaderTests`:

- `AProductBoughtFromTwoWholesalersIsReviewedWithBothSources`: también el que lo creó, de primero;
- `AProductThatAlreadyExistedIsReviewedWithASingleWholesaler`;
- `AProductCreatedByItsOnlySourceIsNotReviewed`, aunque una compra posterior de ese origen no lo haya creado;
- `ALinkedSourceIsNotShownAndAnOrphanLinkCountsAsUnlinked`;
- `ADeletedProductIsNotReviewed`.

Cambio: `ProductReviewReader`.

**A5. Handler (CA-1, CA-7).** Primero, en `ListProductReviewsHandlerTests`: `ThePageIsOrderedByNameAndTheTotalCountsEveryPendingProduct`,
`StockIsNullWithoutPermissionModuleOrInventory`, `OnlyThePageIsEnrichedAndInBatches`, `ReadingNeedsOrderReadInTheActiveTenant`. Cambio: DTO y handler.

**A6. Por HTTP (CA-1, CA-7).** Primero, en `ProductReviewApiTests`:

| Prueba | Afirma | Evidencia |
|---|---|---|
| `TheListShowsTheProductsMatchedByCode` | Uno de dos mayoristas y uno que ya existía, con todos los campos, `suggestedCode` libre y `total: 2` | `ProductReviews_lista_200.json` |
| `WithoutPendingProductsTheListIsEmpty` | 200, `items: []`, `total: 0` | `ProductReviews_vacia_200.json` |
| `ThePageSizeIsCappedAndTheTotalIsWhole` | `pageSize=1` trae uno y `total: 2` | — |
| `AnotherTenantCannotReadTheReviews` | 403, nunca 404; sin permiso también | `ProductReviews_otro_tenant_403.json` |

Cambio: endpoint y registro.

### Bloque B — Son el mismo

**B1. Preferido.** Primero, en `SupplierProductPreferenceTests`: `OnlyTheFirstOfSeveralNewLinksIsPreferred`, `AVariantThatAlreadyHasALinkKeepsItsPreferred`,
`EachVariantGetsItsOwn`. Cambio: `MarkFirstAsync`.

**B2. Handler (CA-2, CA-6, CA-7).** Primero, en `ConfirmProductReviewHandlerTests`:

- `EverySourceIsLinkedToTheProductAndAudited`;
- `AnOrphanLinkIsReused`;
- `AProductWithoutAPendingReviewIs409` y `AnUnknownVariantIs404`;
- `AReviewResolvedWhileWaitingIs409AndSavesNothing`;
- `ASourceLinkedByAnotherRouteIs409Resolved`;
- `ConfirmingNeedsOrderManageInTheActiveTenant`.

Cambio: `ProductReviewResolver` (sin movimientos), `ConfirmProductReview.cs`, código de error y conflicto.

**B3. Por HTTP (CA-2, CA-6, CA-7).** Primero, en `ProductReviewApiTests`:

| Prueba | Afirma | Evidencia |
|---|---|---|
| `ConfirmingLinksEverySourceAndLeavesTheList` | 204; `GET /products/{id}/suppliers` trae los dos, uno solo preferido; la lista queda en 0 | `ProductReviews_confirmar_204.json` |
| `ConfirmingTwiceIs409` | `purchases.product_review.resolved` | `ProductReviews_ya_revisado_409.json` |
| `TwoPeopleAtTheSameTimeResolveItOnce` | `confirm` y `split` a la vez: un 204, un 409, y los vínculos y productos de una sola decisión | — |
| `AnotherTenantOrAReaderCannotResolve` | 403 en `confirm`; nada cambia | `ProductReviews_confirmar_sin_permiso_403.json` |

`TwoPeopleAtTheSameTimeResolveItOnce` nace aquí con dos `confirm` y el bloque C le cambia uno por `split`. Cambio: endpoint y registro.

### Bloque C — Son distintos

**C1. El agregado (CA-5).** Primero, en `PurchaseOrderMoveLinesTests`: `OnlyTheLinesOfThatSupplierProductAndVariantMove` (la versión sube 1; cantidades y
costos iguales), `AnOrderThatIsNotConfirmedDoesNotChange`, `WithoutMatchingLinesTheVersionStays`. Cambio: `MoveLinesToVariants`.

**C2. Bloquear las órdenes (CA-5).** Primero, en `ProductReviewPersistenceTests`: `OnlyConfirmedOrdersWithThatVariantAreLocked`,
`AnOrderReceivedWhileWaitingIsLeftOut` (la espera se detecta sondeando `pg_locks`, no con una pausa fija) y `WithoutATransactionItThrows`. Cambio:
`ListConfirmedByVariantForUpdateAsync`.

**C3. Recepción en el WMS (CA-5).** Primero, en `PurchasesStartedReceptionsTests` del WMS: `AnOpenOrClosedDocumentMeansTheReceptionStarted`,
`AnOrderWithoutADocumentOrOfAnotherTenantHasNotStarted` y `OpeningADocumentWaitsForTheSplit` (con el candado tomado por el adaptador, el `POST` que abre el
documento espera). Cambio: `InboundSourceLock`, puerto y adaptador.

**C4. Handler y validador (CA-3, CA-5, CA-7).** Primero, en `SplitProductReviewHandlerTests`:

- `EachSourceGoesToItsProductAndTheRestStays`: uno a uno existente, otro a uno nuevo (con el costo y la moneda de su compra), otro se queda;
- `ConfirmedOrdersNotYetReceivedAreCorrectedAndAudited` y `AnOrderWithAStartedReceptionIsNotTouched`;
- `ExactlyOneTargetPerMove`, `EmptyRepeatedOrSameProductMovesAreFieldErrors`: afirman la clave `moves[i]…`;
- `AVariantOfAnotherTenantIsAFieldErrorOfItsMove`;
- `ATakenCodeIs409OnItsMove`: también el segundo de dos iguales;
- `AMoveOfASourceThatIsNotPendingIs409`;
- `ThePhotoIsCopiedAfterTheCommitAndItsFailureChangesNothing`;
- `SplittingNeedsOrderManageInTheActiveTenant`.

Cambio: movimientos en `ProductReviewResolver`, `SplitProductReview.cs`, `OwnCodeTakenException`, `ValidationErrorKeys.snapshot.txt`.

**C5. Por HTTP (CA-3 a CA-7).** Primero, en `ProductReviewApiTests`:

| Prueba | Afirma | Evidencia |
|---|---|---|
| `SplittingCreatesTheNewProductAndLeavesTheList` | 204; el producto nuevo existe sin precio, cada mayorista está en su producto y la lista queda en 0 | `ProductReviews_separar_204.json` |
| `ATakenCodeRollsEverythingBack` | Dos `move`, el segundo con código en uso: 409 con `errors["moves[1].newProduct.code"]`; ni producto, ni vínculos, y sigue en la lista | `ProductReviews_separar_codigo_en_uso_409.json` |
| `SplittingDoesNotMoveStock` | Con stock real: el existente de los dos productos y el número de filas de `wms.stock_movements` del tenant, iguales antes y después | — |
| `OnlyOrdersNotYetReceivedAreCorrected` | Una `Confirmed` queda con el producto nuevo y `version` + 1; una `Received` y una con documento de entrada abierto, iguales | — |
| `AnInvalidMoveIs422OnItsField` | Los dos destinos a la vez: `errors["moves[0].variantId"]` | `ProductReviews_separar_invalido_422.json` |
| `AnotherTenantOrAReaderCannotSplit` | 403, nunca 404; nada cambia | `ProductReviews_separar_otro_tenant_403.json` |

Además, `TwoPeopleAtTheSameTimeResolveItOnce` pasa a `confirm` contra `split`. Cambio: endpoint y registro.

**C6. Documentación.** README, `.claude/rules/mayorista-compras.md` y `.claude/rules/sql-entre-modulos.md`. Sin prueba: no hay comportamiento. Al terminar, el
implementador corre `.\scripts\test-feature.ps1 -DryRun`; el gate lo corre la sesión que cierra.

Cobertura: CA-1 → A3, A4, A5, A6 · CA-2 → B1, B2, B3 · CA-3 → C4, C5 · CA-4 → C5 · CA-5 → C1, C2, C3, C4, C5 · CA-6 → B2, B3, C5 · CA-7 → A5, A6, B2, B3,
C4, C5.

## 7. Atajos prohibidos

- Evidencia tomada a mano: sólo vale la que dejan las pruebas.
- Datos reales en un `.json`: sólo datos de seed.
- Repetir la regla de qué se revisa fuera de `ProductReviewReader`, o la transacción fuera de `ProductReviewResolver`.
- Crear el producto en otra transacción, o antes de saber que la revisión sigue pendiente.
- Resolver sin volver a leer la revisión con el candado tomado.
- Reutilizar un producto propio porque tiene el mismo código, o cambiar en silencio el código que escribió la persona.
- Marcar el preferido fuera de `SupplierProductPreference`, o llamar `MarkIfFirstAsync` en un ciclo sobre vínculos sin guardar.
- Decidir que la recepción no empezó sólo por el estado de la orden, o leer el WMS sin su candado.
- Escribir en `wms`, publicar un evento de inventario o hacer un ajuste automático para «repartir» el stock.
- Cambiar una orden recibida.
- Copiar el cálculo de `receivedQuantity` o de `stock`, o leer proveedores, stock o códigos uno por uno.
- Escribir el texto de la clave `inbound-source` en Bootstrapper en vez de usar `InboundSourceLock`.
- Atrapar un 412 o un 23505 genérico y reintentar a ciegas.
- Responder 404 a otro tenant, o dejar la autorización sólo en la política.
- Una pausa fija en las pruebas de concurrencia.
- Cambiar lo que afirman las pruebas de la 611 a la 628 para que pasen.
- Regenerar `ValidationErrorKeys.snapshot.txt` sin leer que sólo cambian las claves de `SplitProductReviewValidator`.

## 8. Lo que queda al criterio del implementador

- Nombres privados y la forma interna del lector y del resolutor.
- Cómo escribe en SQL «la línea más reciente» (`array_agg` ordenado o función de ventana), en una sola consulta.
- Textos de los mensajes en inglés.
- Cómo siembra el documento de entrada en `OnlyOrdersNotYetReceivedAreCorrected`: por la API del WMS o con el `INSERT` que ya usa
  `BasicInventoryEndToEndTests`. En `PurchasesStartedReceptionsTests` va por la API.

No queda a su criterio: rutas, status, códigos, nombres de campos, el orden de las guardas y de los candados, qué producto entra en la lista ni cuándo se
corrige una orden.
