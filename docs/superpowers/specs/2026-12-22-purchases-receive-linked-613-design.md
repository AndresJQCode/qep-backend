# Compras: recibir sólo con todas las líneas vinculadas (tarjeta 613) — diseño

Tarjeta: 613 - [backend] Compras: recibir sólo con todas las líneas vinculadas (<https://trello.com/c/uOE6cKxa>). Rebanada 2 de 5.
Rama: `feature/purchases-receive-linked-613`, desde `develop` `93f8ff25b` (con la 611 mergeada).
Spec anterior: [`2026-12-22-purchases-supplier-product-link-611-design.md`](2026-12-22-purchases-supplier-product-link-611-design.md).

## 1. Qué y por qué

Dejar de emparejar por código al confirmar y no permitir recibir una orden con líneas sin vincular, por ejemplo las que agregó el
mayorista. Así ninguna compra suma al stock de un producto que sólo comparte el código.

Criterios de aceptación (copiados de la tarjeta; el número es de este spec):

- **CA-1.** Al confirmar, una línea sin vínculo queda por vincular aunque exista un producto propio con su código.
- **CA-2.** Recibir con líneas por vincular responde 422 y la orden sigue confirmada; al vincular la última, se puede recibir.
- **CA-3.** Una línea rechazada no cuenta como pendiente ni bloquea.
- **CA-4.** Vincular una línea guarda el vínculo para las próximas compras y resuelve las demás líneas de la orden con el mismo producto del
  proveedor.
- **CA-5.** Con el WMS recibiendo, una línea sin vincular tampoco suma stock.
- **CA-6.** Las órdenes externas se reciben como hoy.

Prototipo: <https://claude.ai/artifact/TMAMbXA2zghG496hGHe34H>, mesas `4-confirmada`, `4e-ya-vinculado`.
Necesidad: <https://trello.com/c/Q0NadTgn>
Evidencia: API

Habilita: <https://trello.com/c/83HWJiF8> (614, frontend).
Fuera de esta rebanada: ficha del producto y externos (3), comparar (4), corregir emparejamientos anteriores (5).

## 2. Diseño

### 2.1 Términos

- **Producto del proveedor** (`SupplierProduct`): vínculo entre un producto propio y el que vende un **Proveedor**, con su código y su
  costo. _Evitar:_ equivalencia, homologación. Ya está en `docs/glosario.md`, igual que **Proveedor** (`Supplier`).
- **Línea por vincular:** línea de una orden vinculada (`IsLinked`) y `Confirmed`, con cantidad confirmada mayor que 0, sin producto propio:
  `VariantId` nulo, o de una variante que ya no existe. Se deriva; no se guarda ni es término nuevo del glosario.

### 2.2 Dominio (`Modules.Purchases.Domain`)

`PurchaseOrder`:

- `UnlinkedLines(IReadOnlySet<Guid> ownVariantIds)`: las líneas por vincular. Recibe qué variantes propias existen porque el dominio no ve el
  catálogo. Es la **única** definición; la usan el detalle, el recibir y el vincular. Las rechazadas (cantidad 0) no entran (CA-3) y en una
  externa viene vacía (CA-6).
- `LinkSupplierProduct(Guid lineId, Guid variantId, bool created, IReadOnlySet<Guid> ownVariantIds, DateTimeOffset now)`: enlaza la línea y
  las demás por vincular con su mismo `SupplierVariantId` (CA-4), y sube `Version` **una vez**. `created` marca sólo la línea pedida: es un
  producto, no uno por línea. No escribe historial, porque el estado no cambia. No toca una línea que ya tiene producto.
- `Receive` (manual) suma una última red: con `LinesNeedingCatalog()` no vacío lanza `PurchasesDomainException`
  `purchases.order.lines_unlinked`. El handler ya respondió antes con la comprobación completa.
- `ReceiveFromWarehouse(Guid memberId, DateTimeOffset now)`: la recepción que llega del cierre en el WMS, sin esa red (2.6).
- `LinkLineToCatalog` y `LinesNeedingCatalog` quedan igual: los usa la confirmación, que no debe subir la versión dos veces.

`PurchaseOrderReceiveBlockedReason`: enum nuevo con `UnlinkedLines`. Viaja por su nombre.

`PurchasesErrorCodes`: `LinesUnlinked = "purchases.order.lines_unlinked"` y `LineNotFound = "purchases.order.line_not_found"`.

**No hay migración:** no cambia ninguna tabla.

### 2.3 Confirmación del mayorista (CA-1)

`WholesaleOrderEventApplier.LinkCatalogAsync` conserva sólo el camino del vínculo:

- vínculo vigente: usa su variante, como hoy;
- vínculo pendiente: crea el producto con el nombre y el código elegidos, con el reintento de código de la 611;
- **sin vínculo, o con vínculo huérfano: no hace nada.** La línea queda por vincular, aunque haya un producto propio con su código.

Se borra `LinkByCodeAsync`. `IPurchasesCatalogWriter.EnsureVariantAsync` queda sin quien la llame, y con ella la rama `reuseByCode` de
`PurchasesCatalogWriter` y `IExternalProductWriter.FindVariantIdByCodeAsync`: se quitan, para que nadie vuelva a emparejar por código.

El ruling X2 sigue: si un producto pendiente no se puede crear, la confirmación se guarda y la línea queda por vincular. Antes se podía recibir
así; ahora hay que vincularla.

### 2.4 Detalle: `GET /orders/{orderId}`

`PurchaseOrderComposer.DetailAsync` lee las variantes propias de las líneas en **una** llamada a `IPurchasesCatalogLookup.FindVariantsAsync` y suma:

| Campo | Dónde | Valor |
|---|---|---|
| `ownProduct` | cada línea | `{ variantId, code, name }` actuales del catálogo, o nulo si no tiene o ya no existe |
| `unlinkedLineCount` | orden | cuántas líneas por vincular; 0 si no hay o si no aplica |
| `receiveBlockedReason` | orden | `UnlinkedLines` o nulo |

- Con `UnlinkedLines`, `allowedActions` no trae `receive`. Lo filtra el composer, como ya hace con el WMS, y no
  `PurchaseOrder.AllowedActions()`: si saliera de ahí, recibir respondería 409 `invalid_transition` y no el 422 del contrato.
- El motivo y el conteo se ven también sin `purchases.order.manage`: la pantalla muestra el estado sin botones.
- Los dos valores dependen sólo de las líneas. Con el WMS recibiendo y todo vinculado, `receiveBlockedReason` es nulo y `receive` sigue sin
  ofrecerse, como hoy.
- `ownProduct` usa un DTO propio, `PurchaseOrderLineOwnProductDto`, y no `OwnProductDto`: una línea nunca está pendiente de crear y el contrato
  no trae `pending`.
- Los campos van al final de los records y con valor por defecto. El motivo BFF se escribe en el DTO: **`ownProduct` nulo sólo se lee como «por
  vincular» en una orden confirmada y en una línea no rechazada**; en un borrador o una enviada todavía no hay nada que vincular en la orden.
- Todas las rutas que responden el detalle traen los campos. PDF y correo no cambian.

### 2.5 Recibir: `POST /orders/{orderId}/receive` (CA-2)

`TransitionPurchaseOrderHandler`, en este orden: 403, 404, 412 de versión, 409 de estado, 422 `purchases.order.receive_by_wms` y, nuevo, 422
`purchases.order.lines_unlinked`. El código sale de `PurchasesDomainException`, que `ApiExceptionHandler` ya mapea a 422. Nada se guarda ni se
publica. El 428 sin `If-Match` sigue en el endpoint.

### 2.6 Con el WMS recibiendo (CA-5)

Hoy el WMS ya no deja contar una línea sin variante (`wms.inbound.line_without_variant`), y el inventario básico aparta las líneas con `variantId` nulo.
Una línea sin vincular no suma stock y **no se cambia nada en el WMS**.

`WmsInboundClosedApplier` pasa a `order.ReceiveFromWarehouse(...)`. Si usara `Receive`, el cierre de una orden con una línea por vincular
lanzaría, y el evento se reintentaría sin fin con la mercancía ya contada. La orden queda `Received` y el evento lleva `variantId` nulo en esa línea.

Límite conocido, que no cambia: el WMS toma la variante de una línea al **empezar** la recepción (`StartReceipt`, `RefreshVariants`). Vincular con
el conteo ya abierto no llega a ese conteo.

### 2.7 Vincular: `POST /orders/{orderId}/lines/{lineId}/link`

`LinkPurchaseOrderLineCommand`, validador y handler. `purchases.order.manage`, `If-Match` y uno solo de `variantId` o `newProduct { name, code }`.
Responde **200** con el detalle. El permiso y su política ya existen.

No llama a `LinkedSupplierGuard` ni a `IWholesaleCatalog.PriceAsync`: la orden ya está confirmada, y la línea trae el código y el costo. Si se
exigiera la relación activa, bloquear al distribuidor dejaría la orden sin poder recibirse.

Guardas:

1. 428 sin `If-Match` (endpoint). 403 `authorization.denied`.
2. 422 `validation.failed` con `errors`: `variantId` (ninguno o los dos), `newProduct.name`, `newProduct.code`.
3. 404 `purchases.order.not_found`; 404 `purchases.order.line_not_found`.
4. 422 `purchases.order.supplier_not_linked` si es externa; 409 `purchases.order.invalid_transition` si no está `Confirmed` o la línea está
   rechazada.
5. En transacción, con `FindManyForUpdateAsync` sobre `(order.SupplierId, line.SupplierVariantId)`, según lo que ya haya:

   | La línea o su producto del proveedor | Se pide ese mismo `variantId` | Se pide otra cosa |
   |---|---|---|
   | La línea ya tiene producto propio vivo | 200, sin cambios ni versión nueva | 409 `already_linked` con el producto de la línea |
   | Vínculo vigente | aplica el vínculo a la línea («Usar ese vínculo») | 409 `already_linked` con el producto del vínculo |
   | Vínculo pendiente, huérfano o ninguno | lo guarda | lo guarda |

6. **412 `concurrency.conflict` después del 409 y antes de escribir**, también en los casos de 200. La mesa `4e-ya-vinculado` es justo «otra
   persona la vinculó hace un momento»: esa persona subió la versión, y con el 412 primero nunca se vería el producto ya vinculado.
7. `variantId` que no es del tenant: 422 en `variantId`.
8. `newProduct.code` en uso por una variante propia o por **otro** vínculo pendiente: 409 `catalog.product.code_taken` con
   `errors["newProduct.code"]` (`OwnCodeTakenException`). El código que eligió el propio vínculo pendiente no cuenta como ocupado.
9. Con `newProduct`, `IPurchasesCatalogWriter.CreateVariantAsync` crea el producto **en el momento**, en la transacción de Compras, con el costo
   confirmado y la moneda de la orden. Su `DomainException` `catalog.product.code_taken` (422 en Catalog) se convierte en
   `OwnCodeTakenException`. Aquí no se busca un código libre: hay una persona que lo corrige.
10. Guarda el vínculo (`SupplierProduct.LinkedTo`, o `LinkTo` sobre la fila que había), llama `order.LinkSupplierProduct` y audita, todo en el
    mismo guardado:
    - `purchases.supplier_product.linked` si el vínculo nació o cambió;
    - `purchases.order.line_linked` (acción nueva, recurso `purchase_order`), siempre que la orden cambie.
11. Después del commit, si se creó el producto, copia la foto del mayorista. Una falla se registra y no cambia la respuesta.

**Un vínculo pendiente no responde 409:** todavía no hay un producto propio, sólo un nombre y un código. Aparece si X2 dejó la línea sin
producto o si alguien lo eligió después de confirmar. Si respondiera 409 y su código ya lo usa otro producto, la línea no se podría resolver
nunca.

**Dos personas a la vez.** La versión de la orden y el índice único del vínculo deciden quién gana. La que pierde puede fallar con
`RequestConcurrencyException`, `SupplierProductLinkConflictException` u `OwnCodeTakenException`. El handler las atrapa fuera de la transacción, relee
el vínculo y responde 409 `already_linked` con su producto si es otro del que pidió; si es el mismo, 412. Si no hay vínculo vigente, relanza
la original. Como todo va en una transacción, la perdedora no deja un producto creado.

### 2.8 Piezas compartidas

- `SupplierProductTargetRules` (Application, `internal`): las reglas de `newProduct.name` y `newProduct.code`, que hoy están en
  `LinkSupplierProductValidator`. Las usan los dos validadores.
- `CreatedProductImageCopier` (Application): copia las fotos, registra las fallas y nunca lanza. Sale de
  `WholesaleOrderEventApplier.CopyPendingImagesAsync`; lo usan el aplicador y el handler nuevo.

### 2.9 Alternativas descartadas

- **Camino corto: que el frontend llame `POST /supplier-products` y el detalle resuelva `ownProduct` por el vínculo.** La línea quedaría sin
  variante y el evento de recepción no sumaría stock.
- **Camino corto: enviar el comando de `POST /supplier-products` desde el handler nuevo.** Exige la relación activa, no crea el producto en el
  momento y deja el vínculo y la línea en dos transacciones.
- **Camino corto: cambiar sólo `allowedActions` y no el `receive`.** Una llamada directa recibiría igual.
- **Camino corto: dejar el emparejamiento por código si «parece» el mismo producto.** Es el cruce que la necesidad elimina.
- Que `LinkLineToCatalog` suba la versión: la confirmación la subiría una vez por línea.
- Bloquear también el cierre del WMS: el contrato no lo pide y dejaría sin cerrar un conteo ya hecho.
- Usar el siguiente código libre al crear desde la orden: cambia lo que la persona escribió sin avisarle.

### 2.10 Para registrar al cerrar

**Desviaciones y precisiones del contrato aprobado** (las rutas, los permisos y los códigos aprobados no cambian):

1. La tarjeta dice que `PurchaseOrder.LinkLineToCatalog` ya enlaza una línea confirmada. Es cierto, pero no sube la versión ni resuelve las demás
   líneas, así que la ruta usa un método nuevo, `LinkSupplierProduct`.
2. Un vínculo **pendiente** no responde 409: se completa con lo que se pide (2.7).
3. En `link`, el 409 `already_linked` va antes que el 412. Para «Usar ese vínculo», el frontend recarga el detalle y envía la versión nueva.
4. Códigos que el contrato no nombraba en `link`: 404 `purchases.order.line_not_found` (nuevo), 409 `purchases.order.invalid_transition`, 422
   `purchases.order.supplier_not_linked`, 409 `catalog.product.code_taken` y 422 `validation.failed`.
5. El `ownProduct` del 409 es el mismo de la 611 y trae además `pending`, siempre `false` aquí.
6. Una línea cuyo producto propio se borró cuenta como por vincular.
7. `unlinkedLineCount` cuenta **líneas**, no productos: dos líneas del mismo producto suman 2 y se resuelven juntas.

**Cambio de comportamiento:** el aviso «productos creados» (`changes.createdProducts`) ya sólo cuenta los que nacen de un vínculo.

**Si el mayorista se elimina** (`ReleaseSupplierTenant`), la orden pasa a externa y se recibe como tal, aunque tuviera líneas por vincular. Es la
regla de hoy.

**Despliegue.** Sin migración y sin acoplamientos nuevos entre módulos.

- El frontend 614 va **enseguida después**: con el viejo no hay cómo vincular una línea pendiente, y esas órdenes no se pueden recibir.
- Las órdenes ya confirmadas conservan sus variantes. Las que tengan una línea sin variante quedan bloqueadas hasta vincularla.
- Mientras quede un pod viejo, confirma por código y deja recibir. Lo que cruce en ese rato lo revisa la rebanada 5.
- Rollback del código: vuelve lo anterior, sin tocar datos.

**Aviso esperado del gate:** `Requiere autorización del owner: cambió una prueba de arquitectura`, por `ValidationErrorKeys.snapshot.txt` (sólo
suma las claves del validador nuevo). También el de cambio transversal, por Bootstrapper y Catalog.

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
|---|---|
| `LinkPurchaseOrderLine` (transacción, `FOR UPDATE`, relectura del ganador, auditoría) | `src/Modules/Purchases/Modules.Purchases.Application/LinkSupplierProduct.cs` |
| Versión y estado de la orden | `src/Modules/Purchases/Modules.Purchases.Application/ConfirmPurchaseOrder.cs`, `PurchasesConflicts.cs` |
| `PurchaseOrder.LinkSupplierProduct`, `UnlinkedLines` | `src/Modules/Purchases/Modules.Purchases.Domain/PurchaseOrder.cs` (`ReleaseSupplierTenant`, `LinesNeedingCatalog`) |
| 422 al recibir y filtro de `allowedActions` | `TransitionPurchaseOrder.cs` y `PurchaseOrderComposer.cs` (`receive_by_wms`, `receivesWithWms`) |
| `SupplierProductTargetRules` | `src/Modules/Purchases/Modules.Purchases.Application/PurchaseOrderWriteRules.cs` |
| `CreatedProductImageCopier` | `WholesaleOrderEventApplier.CopyPendingImagesAsync` |
| Ruta con `If-Match` y cuerpo | `src/Modules/Purchases/Modules.Purchases.Api/PurchaseOrderEndpoints.cs` (`ConfirmOrderAsync`) |
| Pruebas HTTP, de concurrencia y evidencia | `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/SupplierProductApiTests.cs` |
| Prueba del cierre del WMS | `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/WmsInboundClosedConsumerTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal de RED y GREEN; 403 y nunca 404 para otro tenant; doble capa (política y handler); validador con texto
  libre; ningún status armado en un handler, el mapeo es de `src/Api/ApiExceptionHandler.cs`; errores de base en Infrastructure y por nombre de
  índice; auditoría en la misma transacción; API como backend for frontend con el motivo en el DTO; enums por su nombre; `.cs` con la
  herramienta de edición; línea `Session:` en cada commit; el implementador no corre el gate; `docs/estado.md` no se toca en la rama.
- `.claude/rules/mayorista-compras.md`: el vínculo va antes que el código; `CreateVariantAsync` nunca reutiliza; un choque del vínculo no se
  atrapa **en el aplicador**; la creación va en la transacción de Compras con un punto de guardado (X2); la foto se copia después del commit;
  todo escritor de `supplier_id` guarda por `PurchasesUnitOfWork`. Dos de sus reglas cambian aquí (paso C4).
- `.claude/rules/sql-entre-modulos.md`: no hay SQL nuevo por nombre.
- `.claude/rules/wms.md`: el WMS no se toca; encender la recepción cierra el «Recibir» manual.
- `.claude/rules/quotations-pos-catalog.md`: la variante por defecto lleva el id del producto; no los confundas al comparar.
- `.claude/rules/pruebas-y-entorno-local.md`: sin base ni HTTP va en `*.UnitTests`; permisos por `X-Permissions`.

## 5. Archivos

Prefijos: `P/` = `src/Modules/Purchases/Modules.Purchases.`, `B/` = `src/Bootstrapper/`, `TU/` =
`tests/Modules/Purchases/Modules.Purchases.UnitTests/`, `TI/` = `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/`.

**Crear (producción)**

| Archivo | Responsabilidad |
|---|---|
| `P/Domain/PurchaseOrderReceiveBlockedReason.cs` | El motivo del bloqueo |
| `P/Application/LinkPurchaseOrderLine.cs` | Comando, validador y handler de `link` |
| `P/Application/SupplierProductTargetRules.cs` | Reglas compartidas de `newProduct` |
| `P/Application/CreatedProductImageCopier.cs` | Copia de fotos después del commit |

**Modificar (producción)**

| Archivo | Cambio |
|---|---|
| `P/Domain/PurchaseOrder.cs` | `UnlinkedLines`, `LinkSupplierProduct`, `ReceiveFromWarehouse` y la red de `Receive` |
| `P/Domain/PurchaseOrderLine.cs` | Comentario de `VariantId`: ya no se encuentra por código |
| `P/Domain/PurchasesErrorCodes.cs` | `LinesUnlinked`, `LineNotFound` |
| `P/Application/PurchasesDtos.cs` | `PurchaseOrderLineOwnProductDto`, los tres campos y `LinkPurchaseOrderLineRequest` |
| `P/Application/PurchaseOrderComposer.cs` | Campos nuevos y filtro de `receive` |
| `P/Application/PurchasesConflicts.cs` | `LineNotFound`, `LinesUnlinked` |
| `P/Application/TransitionPurchaseOrder.cs` | 422 `lines_unlinked` |
| `P/Application/WmsInboundClosedApplier.cs` | `ReceiveFromWarehouse` |
| `P/Application/WholesaleOrderEventApplier.cs` | Sin el camino por código; usa el copiador |
| `P/Application/WholesalePorts.cs` | Sale `EnsureVariantAsync`; comentarios del puerto |
| `P/Application/LinkSupplierProduct.cs` | Usa `SupplierProductTargetRules`; no cambia lo que responde |
| `P/Application/PurchasesAuditActions.cs` | `purchases.order.line_linked` |
| `P/Api/PurchaseOrderEndpoints.cs` | La ruta `link` |
| `B/PurchasesCatalogWriter.cs` | Sale `EnsureVariantAsync` y `reuseByCode` |
| `B/Registration/PurchasesRegistration.cs` | Handler y copiador |
| `src/Modules/Catalog/Modules.Catalog.Application/IExternalProductWriter.cs`, `ExternalProductWriter.cs` | Sale `FindVariantIdByCodeAsync` |

**Pruebas**

| Archivo | Qué cubre |
|---|---|
| `TU/PurchaseOrderLinkingTests.cs` (nuevo) | Dominio: por vincular, vincular y recibir |
| `TU/LinkPurchaseOrderLineHandlerTests.cs` (nuevo) | Guardas y resultado de `link` |
| `TU/WholesaleOrderEventApplierTests.cs` | Confirmar sin emparejar por código |
| `TU/PurchaseOrderComposerTests.cs` | Campos del detalle |
| `TU/LinkedPurchaseOrderHandlersTests.cs` | 422 al recibir |
| `TU/WmsInboundClosedApplierTests.cs` | Cierre del WMS con una línea por vincular |
| `TU/PurchaseOrderReceivedEventTests.cs`, `TU/LinkedPurchaseOrderTests.cs`, `TU/WholesaleReconciliationTests.cs` | Casos que reciben sin vincular |
| `TU/TransitionPurchaseOrderAutoConfirmTests.cs`, `TU/TransitionPurchaseOrderEmailTests.cs` | Constructor nuevo del handler |
| `TU/LinkedPurchasesFakes.cs` | El doble del escritor pierde `EnsureVariantAsync` |
| `TI/Linked/PurchaseOrderLinkApiTests.cs` (nuevo) | HTTP, concurrencia y evidencia |
| `TI/Linked/SupplierProductConfirmationTests.cs`, `TI/Linked/WholesaleOrderEventsTests.cs` | De punta a punta sin emparejar por código |
| `TI/Linked/LinkedPurchasesHarness.cs` | Ayudas para vincular antes o después de confirmar |
| `TI/WmsInboundClosedConsumerTests.cs` | Cierre del WMS sobre el esquema real |
| `tests/Modules/Catalog/Modules.Catalog.UnitTests/ExternalProductWriterTests.cs` | Sale el caso de `FindVariantIdByCodeAsync` |
| `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` | Claves de `LinkPurchaseOrderLineValidator` |

**Documentación:** `README.md` (tabla de rutas y § Mayorista: órdenes de compra vinculadas) y `.claude/rules/mayorista-compras.md`.

## 6. Pasos

Cada paso es un commit y deja verdes las unitarias. RED de compilación: basta la salida del build, sin contenedores. La integración se filtra por
nombre de prueba.

### Bloque A — Dominio y confirmación

**A1. La orden sabe qué le falta (CA-2, CA-3, CA-4, CA-6).** Primero `PurchaseOrderLinkingTests`:

- `ALineWithoutOwnProductIsUnlinkedAndARejectedOneIsNot`;
- `ALineWhoseOwnVariantNoLongerExistsIsUnlinked`;
- `AnExternalOrderHasNoUnlinkedLines`;
- `LinkingALineResolvesItsSiblingsAndBumpsTheVersionOnce`: dos líneas del mismo producto del proveedor y una de otro; quedan resueltas las dos
  primeras, sólo la pedida como creada, y la versión sube 1;
- `LinkingDoesNotTouchASiblingThatAlreadyHasAProduct`;
- `ReceivingWithUnlinkedLinesIsLinesUnlinkedAndChangesNothing`;
- `TheWarehouseReceivesAnOrderWithUnlinkedLines`.

Cambio: dominio, enum y códigos; `WmsInboundClosedApplier` pasa a `ReceiveFromWarehouse`. Primero también
`WmsInboundClosedApplierTests.ClosingReceivesAnOrderWithAnUnlinkedLine`. Tres pruebas que recibían sin vincular vinculan antes, sin cambiar lo que
afirman: `ALinkedConfirmedOrderOnlyAllowsReceive`, `CancellationAfterReceivedIsIgnored` y, por el camino del WMS,
`ALinkedLineWithoutVariantTravelsWithNullVariant`.

**A2. Confirmar no empareja por código (CA-1).** Primero, en `WholesaleOrderEventApplierTests`:

- `AnUnlinkedLineStaysUnlinkedEvenIfAnOwnProductHasItsCode`: confirma, la línea queda sin variante, no se crea nada y no nace vínculo;
- `ALineAddedByTheWholesalerStaysUnlinked`;
- `AnOrphanLinkLeavesTheLineUnlinked`.

Cambio: `LinkCatalogAsync`, `CreatedProductImageCopier` y el retiro de `EnsureVariantAsync` y `FindVariantIdByCodeAsync`. Pruebas de esa clase cuyo caso
cambia por el criterio:

- se retiran, porque describen el emparejamiento por código: `WithoutALinkACreatedProductLeavesTheLink`,
  `WithoutALinkAProductFoundByCodeLeavesNoLink`, `AnOrphanLinkIsCompletedWhenTheProductIsCreatedByCode`,
  `AnInactiveVariantWithTheCodeIsReusedUntouched`, `RepeatedCodesInOneApprovalCreateOneProduct`, `ABlankCodeIsNotCreated` y
  `AProductThatAlreadyExistedGetsNoImage` (ya lo cubre `ALinkedLineUsesItsOwnVariantEvenIfAnotherHasTheSameCode`);
- siguen, con un vínculo pendiente en vez del código: `ApprovalConfirmsAndCreatesMissingProducts`, la de la orden sin precio, las de la foto,
  `RejectedLinesDoNotTouchTheCatalog`, `RedeliveredApprovalCreatesProductsOnce` y `AFailedProductCreationLeavesTheLineUnlinkedAndStillConfirms`.

**A3. De punta a punta (CA-1).** Primero, en `SupplierProductConfirmationTests`,
`AnUnlinkedApprovalLeavesTheLineUnlinkedEvenIfAnOwnProductHasItsCode`: el producto propio conserva su fila y su versión, no nace otro y no hay
vínculo. Reemplaza a `AnUnlinkedApprovalStillWorksByCodeAndLeavesTheLink` y `AnUnlinkedApprovalThatFindsTheProductByCodeLeavesNoLink`. En
`WholesaleOrderEventsTests`: `MissingProductsAreCreatedWithCostAndNoPrice` parte de un vínculo pendiente; `ExistingProductsStayByteForByte`, de uno
con producto propio; `ApprovedWithChangesComesBackAsConfirmedWithChanges` espera 0 productos creados; y
`WholesalerCancelAfterApprovalCancelsUnlessReceived` vincula antes de recibir. Cambio: ayudas del harness.

### Bloque B — Leer y recibir

**B1. El detalle dice qué falta (CA-2, CA-3, CA-6).** Primero, en `PurchaseOrderComposerTests`:

- `AConfirmedOrderTellsItsUnlinkedLinesAndDoesNotOfferReceive`: conteo, `UnlinkedLines` y sin `receive`;
- `ALinkedLineCarriesItsOwnProductWithTheCurrentCodeAndName`;
- `AFullyLinkedOrderHasNoBlockAndOffersReceive`;
- `ARejectedLineDoesNotCountAsUnlinked`;
- `ALineWhoseProductWasDeletedCountsAsUnlinked`;
- `AnExternalOrderIsNeverBlocked`;
- `AReaderSeesTheBlockWithoutActions`;
- `WithTheWarehouseReceivingTheBlockIsStillTold`.

Cambio: DTO y composer.

**B2. Recibir se frena (CA-2, CA-3, CA-6).** Primero, en `LinkedPurchaseOrderHandlersTests`:

- `ReceivingWithUnlinkedLinesIs422AndNothingIsPublished`: sin guardado, evento ni auditoría;
- `ReceivingALineWhoseProductWasDeletedIs422`;
- `ReceivingWithOnlyARejectedLineUnlinkedWorks`;
- `ReceivingByWarehouseWinsOverUnlinkedLines`: `receive_by_wms`.

Las pruebas de recibir una orden externa siguen verdes sin tocarlas (`PurchaseOrderTransitionApiTests`). Cambio: `TransitionPurchaseOrderHandler`.

**B3. Por HTTP (CA-1, CA-2, CA-5).** Primero:

| Prueba | Afirma | Evidencia en `TestResults/evidencia` |
|---|---|---|
| `PurchaseOrderLinkApiTests.TheDetailTellsWhichLinesAreUnlinked` | 200 con una línea vinculada y otra que agregó el mayorista: `ownProduct` con valor y nulo, conteo 1, motivo y sin `receive` | `PurchaseOrderLink_detalle_por_vincular_200.json` |
| `PurchaseOrderLinkApiTests.ReceivingWithUnlinkedLinesIs422AndTheOrderStaysConfirmed` | 422 `purchases.order.lines_unlinked`; misma versión, `Confirmed` y sin evento | `PurchaseOrderLink_recibir_sin_vincular_422.json` |
| `WmsInboundClosedConsumerTests.AClosedDocumentReceivesAnUnlinkedOrderWithoutVariant` | la orden queda `Received` y la línea viaja con `variantId` nulo | — |

`ReceiptCountApiTests.ALineWithoutVariantCannotBeCounted` (WMS) cierra CA-5 y debe seguir verde. Cambio: el que destape la prueba.

### Bloque C — Vincular

**C1. Reglas compartidas.** Refactor sin comportamiento nuevo: `SupplierProductTargetRules`. Lo cubren `LinkSupplierProductHandlerTests` y
`ValidationErrorKeyTests`, verdes antes y después y **sin** cambiar las claves de `LinkSupplierProductValidator`.

**C2. El handler (CA-4).** Primero `LinkPurchaseOrderLineHandlerTests`:

- `LinkingToAnOwnProductSavesTheLinkResolvesTheSiblingsAndAudits`;
- `ANewProductIsCreatedNowWithTheConfirmedCostAndItsPhotoIsCopiedAfterTheCommit`;
- `AFailedPhotoDoesNotFailTheLink`;
- `ALinkedSupplierProductIs409WithItsProductEvenWithAnOldVersion`;
- `RepeatingWithTheLinkedProductAppliesItToTheLine`: no cambia el vínculo y sólo audita la orden;
- `ALineThatAlreadyHasThatProductChangesNothing` y `ALineWithAnotherProductIs409WithItsProduct`;
- `APendingLinkIsCompletedWithTheChosenProduct` y `APendingLinkCanReuseItsOwnChosenCode`;
- `AnOrphanLinkIsReused`;
- `ACodeInUseIs409OnTheCodeField`: con variante propia y con otro pendiente;
- `AVariantOfAnotherTenantIsAValidationErrorOnVariantId` y `ExactlyOneTargetIsRequired`;
- `AnOldVersionIs412`;
- `AnUnknownLineIs404`, `AnExternalOrderIs422`, `AnOrderThatIsNotConfirmedOrARejectedLineIs409`;
- `AnInactiveRelationshipDoesNotPreventLinking`;
- `ItNeedsOrderManageInTheActiveTenant`.

Cambio: comando, validador, handler, auditoría y `ValidationErrorKeys.snapshot.txt`.

**C3. Por HTTP (CA-2, CA-4).** Primero, en `PurchaseOrderLinkApiTests`:

| Prueba | Afirma | Evidencia en `TestResults/evidencia` |
|---|---|---|
| `LinkingTheLastLineLetsTheOrderBeReceived` | 200 con conteo 0, sin motivo y con `receive`; al recibir, el evento lleva la variante | `PurchaseOrderLink_vincular_producto_propio_200.json`, `PurchaseOrderLink_recibir_vinculada_200.json` |
| `ANewProductIsCreatedAtOnceAndLinked` | 200; el producto existe con el código elegido, sin precio y con costo | `PurchaseOrderLink_vincular_producto_nuevo_200.json` |
| `TheLinkIsUsedByTheNextOrder` | otra orden con ese producto se confirma ya vinculada | — |
| `AnAlreadyLinkedProductIs409AndCanBeApplied` | 409 con `ownProduct`; repetir con ese `variantId` y la versión nueva resuelve la línea | `PurchaseOrderLink_ya_vinculado_409.json` |
| `ACodeInUseIs409OnNewProductCode` | 409, `errors["newProduct.code"]` y la línea sigue por vincular | `PurchaseOrderLink_codigo_en_uso_409.json` |
| `TwoPeopleLinkingAtTheSameTimeLeaveOneLink` | dos `newProduct` a la vez: un 200 y un 409 con el ganador, un solo vínculo y un solo producto creado | — |
| `TheVersionIsRequiredAndChecked` | 428 sin `If-Match`, 412 con una vieja | `PurchaseOrderLink_version_vieja_412.json` |
| `AnotherTenantOrAReaderIs403` | 403, nunca 404, y nada cambia | `PurchaseOrderLink_otro_tenant_403.json` |

Cambio: endpoint y registro.

Contrato de la evidencia: cada `.json` lleva `prueba`, `peticion { metodo, ruta, cabeceras, cuerpo }` y
`respuesta { status, cabeceras, cuerpo }`. Lo escribe `ApiEvidence.WriteAsync("<archivo>.json", request, body, response)`, con datos del harness.

**C4. Documentación.** README: la ruta, los campos, los códigos y la confirmación. En `mayorista-compras.md`, la regla del vínculo deja de decir que
«sin vínculo» sigue por código, y se suman tres: recibir exige todo vinculado, el cierre del WMS no pasa por esa guarda, y en `link` el 409 va
antes que el 412. Sin prueba: no hay comportamiento.

Cobertura: CA-1 → A2, A3, B3 · CA-2 → A1, B1, B2, B3, C3 · CA-3 → A1, B1, B2 · CA-4 → A1, C2, C3 · CA-5 → A1, B3 · CA-6 → A1, B1, B2.

Al terminar cada bloque: build, unitarias de Compras y la integración de sus clases, una vez. El gate lo corre la sesión que cierra, no el
implementador.

## 7. Atajos prohibidos

- Evidencia tomada a mano: sólo vale la que dejan las pruebas.
- Datos reales en un `.json`: sólo datos de seed.
- Dejar algún emparejamiento por código, aunque sea «si sólo hay uno», o conservar `EnsureVariantAsync` sin uso.
- Quitar `receive` en `PurchaseOrder.AllowedActions()` y responder 409 en vez del 422 del contrato.
- Repetir en el composer, el handler y el dominio la condición de «por vincular».
- Una consulta al catálogo por línea.
- Que el cierre del WMS falle por una línea sin vincular, o un `catch` que lo tape.
- Crear el producto fuera de la transacción del vínculo, o copiar la foto dentro de ella.
- Resolver la carrera sólo con una consulta previa, o dejar salir un 500 o un 422 de Catalog por el código en uso.
- Copiar en el validador nuevo las reglas de `newProduct`.
- Regenerar `ValidationErrorKeys.snapshot.txt` sin leer que sólo suma las claves del validador nuevo.
- Retirar o debilitar una prueba que no esté nombrada en A1, A2 o A3.

## 8. Lo que queda al criterio del implementador

- Nombres privados, y cómo se parte el handler en métodos.
- Textos de los mensajes, en el idioma que ya usa cada archivo.
- Si las variantes propias de la orden se leen con un ayudante `internal` o un servicio registrado, mientras sea uno solo.
- La forma de las ayudas del harness y de los dobles.
- Si `CreatedProductImageCopier` recibe una foto o una lista.

No queda a su criterio: rutas, códigos, status, nombres de campos, que el 409 vaya antes que el 412, qué pasa con un vínculo pendiente, ni que el
cierre del WMS no se bloquee.

## Decisiones pendientes del owner

Ninguna.
