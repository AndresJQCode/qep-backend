# Compras: comparar proveedores de un producto y llevarlo al borrador de otro (tarjeta 617) — diseño

Tarjeta: <https://trello.com/c/Agz1aGtA>. Rebanada 4 de 5. Contrato aprobado por el owner el 2026-12-21.
Rama: `feature/purchases-compare-suppliers-617`, desde `develop` `53702edd9` (con la 611, la 613, la 615 y la 627 mergeadas).
Spec anterior: [`615`](2026-12-22-purchases-product-suppliers-615-design.md).

## 1. Qué y por qué

Al armar una orden, saber quién más vende el producto y a qué costo, y pasarlo a una orden para otro proveedor sin perder la que está en curso.

Criterios de aceptación (copiados de la tarjeta; el número es de este spec):

- **CA-1.** El preferido va primero y los demás por costo ascendente; los que no tienen precio, o usan otra moneda, al final. Nunca se convierten
  monedas.
- **CA-2.** Todos los costos son sin IVA, también los de un mayorista.
- **CA-3.** `draft-lines` usa el borrador más reciente que creó quien llama para ese proveedor, o crea uno; nunca el de otra persona.
- **CA-4.** Si el producto ya está en el borrador, suma la cantidad a su línea.
- **CA-5.** Con un mayorista, la línea lleva la variante de él, según el vínculo; con un externo, el costo del vínculo.
- **CA-6.** Dos llamadas a la vez no crean dos borradores ni pierden cantidad.
- **CA-7.** El conteo se resuelve en lote para la página del catálogo, no una consulta por producto.
- **CA-8.** Otro tenant o sin permiso: 403.

Prototipo: <https://claude.ai/artifact/TMAMbXA2zghG496hGHe34H>, mesas `3-comparar`, `1-orden`.
Necesidad: https://trello.com/c/Q0NadTgn
Evidencia: API

Habilita: <https://trello.com/c/i3pXHp5U> (frontend).
Fuera de esta rebanada: repartir un carrito entre varios proveedores.
Decisiones pendientes del owner: ninguna.

## 2. Diseño

### 2.1 Términos

- **Producto del proveedor** (`SupplierProduct`): vínculo entre un producto propio y el que vende un **Proveedor**, con su código y su costo.
  _Evitar:_ equivalencia, homologación.
- **Proveedor preferido** (`IsPreferred`): **Proveedor** que se sugiere primero para un producto. _Evitar:_ principal.

Los dos ya están en `docs/glosario.md`. *Costo de lista* y *costo guardado* son los de la 615 (§2.1 de su spec): el primero se lee de la lista
vigente del mayorista, el segundo es el de la fila del vínculo.

### 2.2 Contrato

Bajo `/api/v1/tenants/{tenantId}/purchases`, las tres con `purchases.order.manage`. No hay permiso nuevo: constante y política ya existen
(`PurchasesPermissions.OrderManage`, `PurchasesRegistration.AddPurchasesModulePolicies`).

| Ruta | Éxito |
|---|---|
| `GET /suppliers/{supplierId}/catalog` (cambia) | 200 `SupplierCatalogPageDto`; cada ítem suma `otherSupplierCount` |
| `GET /variants/{variantId}/offers` | 200 `VariantOffersDto` |
| `POST /orders/draft-lines` | 200 `DraftLineDto` |

```json
{ "product": { "variantId": "…", "code": "ELE-014", "name": "Cinta aislante negra 20 m", "stock": 52 },
  "items": [ { "supplier": { "id": "…", "name": "Mayorista Andina", "isLinked": true },
               "supplierCode": "CA-20N", "unitCost": 3900.00, "currency": "COP", "isPreferred": true,
               "lastPurchasedAt": "2026-12-02T15:00:00Z" } ] }
```

`POST /orders/draft-lines`: cuerpo `{ supplierId, variantId, quantity }` (`variantId` es la **propia**); respuesta `{ orderId, number, created }`.
Va sin `If-Match`: quien llama no ha visto ese borrador, así que no hay versión que mandar.

**`GET …/offers`**, en orden: 403; 404 `catalog.product.not_found` si la variante no es del tenant. Un producto sin proveedores es 200 con `items: []`. Un
mayorista con precios ocultos o la relación inactiva llega con costo y moneda nulos; la lectura no falla.

**`POST …/draft-lines`**, en orden. Todo menos los dos últimos va antes de abrir la transacción, como en `CreatePurchaseOrderHandler`:

| # | Respuesta | Cuándo |
|---|---|---|
| 1 | 403 `authorization.denied` | Otro tenant o sin permiso |
| 2 | 422 `validation.failed` | `supplierId` o `variantId` vacíos; `quantity` ≤ 0 o que no cabe en `numeric(10,2)` |
| 3 | 403 `authorization.denied` | Quien llama no tiene membresía activa |
| 4 | 404 `suppliers.supplier.not_found` | El proveedor no es del tenant |
| 5 | 422 `purchases.order.supplier_inactive` | Proveedor inactivo |
| 6 | 422 `purchases.order.line_not_in_catalog` | La variante propia no es del tenant o ya no existe |
| 7 | 404 `purchases.supplier_product.not_found` | Ese proveedor no tiene vínculo con la variante |
| 8 | 422 `validation.failed` en `variantId` | Costo guardado nulo: una línea externa exige costo |
| 9 | 403 `wholesale.relationship.inactive`, 422 `wholesale.product.not_visible` | Los del catálogo del mayorista |
| 10 | 422 `validation.failed` en `quantity` | La suma con la línea que ya estaba no cabe en `numeric(10,2)` |
| 11 | 422 `validation.failed` en `variantId` | El borrador ya tiene `PurchaseOrder.MaxLines` líneas y el producto no está |

### 2.3 Conteo en el catálogo (CA-7)

`ListSupplierCatalogHandler` ya carga los vínculos de la página (`FindManyAsync`) y resuelve los productos propios (`OwnProductResolver`). Suma **una** lectura,
`ISupplierProductRepository.ListByVariantsAsync`, con las variantes propias resueltas de toda la página, y cuenta por variante los `SupplierId` distintos
que no son el del catálogo. Sin vínculo, pendiente o huérfano (`ownProduct` nulo o sin `variantId`): 0. Si la página no tiene vínculos, no lee.

### 2.4 Ofertas (CA-1, CA-2)

- **`SupplierProductCostReader`** (Application, nuevo): el costo de cada vínculo, de lista o guardado, con una llamada por mayorista a
  `FindVisiblePricesAsync`. Es el código que hoy es privado en `ProductSuppliersReader` (`ListCostsAsync` y `StoredCost`), extraído para que la ficha del
  producto y la comparación no lo calculen distinto. `ProductSuppliersReader` pasa a usarlo y su salida no cambia.
- **`SupplierOffersReader`** (Application, nuevo): las ofertas de una variante, **una por proveedor** (D-1), ordenadas. Lee los vínculos con
  `ListByVariantsAsync`, los proveedores con `FindManyAsync`, los costos con el anterior y la moneda de referencia con `ITenantDefaultCurrency` (D-2). Es
  el único lugar que elige el vínculo de un proveedor: lo usan el `GET` y `draft-lines`, así que se pide el mismo que se mostró.
- **`ListVariantOffersHandler`**: autoriza, carga el producto (`FindVariantsAsync`), las ofertas, `lastPurchasedAt` (`SummarizePurchasesAsync`) y el stock
  (`IPurchasesStockReader`, con la regla de `ListLinkCandidatesHandler`).

**Orden de `items`:** preferido; luego con costo en la moneda de referencia, por costo ascendente; luego con costo en otra moneda, por moneda y costo;
luego sin precio. Desempate: nombre del proveedor e `id`. El preferido va primero aunque no tenga precio.

### 2.5 Agregar al borrador (CA-3 a CA-6)

`AddDraftLineHandler` (Application):

1. Guardas 1 a 8. El vínculo sale de `SupplierOffersReader`.
2. Arma la línea con **`PurchaseOrderLineBuilder.BuildAsync`**, el mismo del alta, con un `CreatePurchaseOrderCommand` de una línea. Vinculado: la variante del
   mayorista (`SupplierVariantId`), sin costo; el precio, la moneda y `ShowPrices` salen de su lista. Externo: la variante propia, el costo y la moneda del
   vínculo. De ahí salen los errores del paso 9.
3. Abre la transacción y pide `IPurchaseOrderRepository.FindLatestDraftForUpdateAsync(tenantId, memberId, supplierId, supplierTenantId, currency)`.
4. Con borrador: `PurchaseOrder.AddOrIncreaseLine(line, now, withPrices)` y auditoría `purchases.order.updated` con `["lines"]`. Sin borrador: lo crea.
5. Guarda por `IPurchasesUnitOfWork` y confirma.

**Crear la orden** (número, `PurchaseOrder.Create`, `Add` y auditoría `purchases.order.created`) se extrae de `CreatePurchaseOrderHandler` a
**`PurchaseOrderCreator`** y lo usan los dos.

**Dominio.** `PurchaseOrder` suma:

- `LineOf(PurchaseOrderLineDraft)`: la línea del mismo producto, por `SupplierVariantId` en una vinculada y por `VariantId` en una externa; nulo si no está;
- `AddOrIncreaseLine(line, now, withPrices = true)`: sólo en `Draft`; exige que la línea sea del modo de la orden (la guarda que ya tiene `Apply`, extraída);
  suma la cantidad a la línea que está o agrega una al final. Sube `Version` una vez. No toca notas, envío, retenciones ni las demás líneas, que conservan
  sus ids. **No usa `Replace`**: ese camino rehace las líneas con ids nuevos y las vuelve a preciar.

**`FindLatestDraftForUpdateAsync`** (Infrastructure). Exige transacción abierta (`InvalidOperationException` si no, como `LockVariantsAsync`) y hace tres
sentencias:

1. Candado `pg_advisory_xact_lock(PurchaseOrderDraft, hashtext(tenantId:memberId:supplierId))`, con el namespace nuevo
   `AdvisoryLockNamespaces.PurchaseOrderDraft = 20261137`. Sin él, dos llamadas sin borrador crean dos: no hay fila que bloquear.
2. `SELECT id, created_at … FOR UPDATE` de **todos** los borradores que sirven, en orden de `id` y **sin `LIMIT`**; el más reciente (`created_at`, `id`) se
   elige en memoria. Con `LIMIT 1`, si la fila cambia de estado mientras se espera, PostgreSQL la descarta y devuelve cero filas aunque haya otro borrador.
3. `GetAsync` de ese id, en sentencia aparte. Traer las líneas en la misma del `FOR UPDATE` leería las de antes de la espera.

```sql
SELECT o.id AS "Id", o.created_at AS "CreatedAt"
FROM purchases.purchase_orders o
WHERE o.tenant_id = {tenantId} AND o.created_by_member_id = {memberId} AND o.supplier_id = {supplierId}
  AND o.status = 'Draft' AND o.currency = {currency}
  AND o.supplier_tenant_id IS NOT DISTINCT FROM {supplierTenantId}::uuid
  AND (o.supplier_tenant_id IS NOT NULL
       OR NOT EXISTS (SELECT 1 FROM purchases.purchase_order_lines l WHERE l.order_id = o.id AND l.variant_id IS NULL))
ORDER BY o.id
FOR UPDATE OF o
```

La fila bloqueada resuelve el choque con quien edita, envía o borra el mismo borrador: el que espera su `UPDATE` encuentra otra versión y recibe el 412 de
siempre, y `draft-lines` lee la versión ya confirmada. **`draft-lines` nunca responde 412.** Un borrador que se envió mientras tanto deja de servir y se
usa otro o se crea. La consulta usa `IX_purchase_orders_tenant_supplier`. **Sin migración.**

Orden de candados: borrador, filas, contador de número, proveedor (`SupplierReferenceLock`, al guardar). `POST /orders` toma los dos últimos en el mismo
orden, así que no se abrazan.

### 2.6 Desviaciones y precisiones del contrato

No piden aprobación; van también en el comentario de cierre.

- **D-1. Una oferta por proveedor.** Dos productos de un mayorista pueden apuntar a la misma variante propia, y ni la respuesta ni el cuerpo de
  `draft-lines` dicen cuál. Gana, en orden: el que se puede pedir (con el proveedor vinculado, el que tiene `SupplierVariantId`), el preferido, y luego la
  regla de costo de 2.4. `isPreferred` es verdadero si cualquiera de los vínculos del proveedor lo es.
- **D-2. «Otra moneda» es otra que la moneda por defecto del tenant** (`ITenantDefaultCurrency`). La tarjeta no dice contra cuál se compara.
- **D-3. El borrador tiene que admitir la línea:** misma moneda y mismo modo (vinculado con ese mayorista, o externo). Uno en otra moneda obligaría a
  convertir, y uno de antes de vincular al proveedor mezclaría modos. Se usa el más reciente **de los que sirven**; si ninguno, se crea.
- **D-4. `currency` puede ser nula**, junto con `unitCost` (mismo criterio que la 615).
- **D-5. `stock` también es nulo sin `wms.stock.read`**, no sólo sin inventario (mismo criterio que `link-candidates`). Con inventario y sin saldo es 0.
- **D-6. Errores que la tarjeta no nombra,** todos existentes: `purchases.supplier_product.not_found`, `purchases.order.line_not_in_catalog`,
  `suppliers.supplier.not_found`, `catalog.product.not_found` y `validation.failed`.
- **D-7. `draft-lines` responde 200 siempre;** `created` dice si la orden nació ahí. Se agrega una línea, no siempre se crea un recurso.
- **D-8. Sumar cantidad no vuelve a preciar.** La línea conserva su costo, aunque el del vínculo o la lista haya cambiado: puede haberlo escrito una persona.
  Editar el borrador lo vuelve a preciar, como hoy.
- **D-9. Un proveedor inactivo cuenta y aparece** en `offers`: la tarjeta no lo excluye y el error `supplier_inactive` es del contrato. La respuesta no trae
  `isActive`, así que la pantalla lo sabe al elegirlo.
- **D-10. Un vínculo externo cuyo proveedor hoy es mayorista** muestra su costo guardado (regla de la 615), pero no se puede pedir por su catálogo:
  `draft-lines` responde 422 `wholesale.product.not_visible`.

**Límites conocidos.** Repetir la llamada suma otra vez: no hay clave de idempotencia y la pantalla deshabilita el botón. Si un envío al mayorista creó el
pedido y no alcanzó a guardarse (`WholesaleIntakeResult.AlreadyExisted`), reenviar adopta las líneas del pedido y pierde lo agregado después; hoy
pasa igual al editar ese borrador.

### 2.7 Alternativas descartadas

- **Camino corto: que la pantalla encadene `GET /orders`, `PUT` o `POST`.** Dos clics a la vez crean dos borradores, y la lista no filtra por creador.
- **Camino corto: `UpdatePurchaseOrderHandler` por dentro, con todas las líneas.** Rehace ids y precios del resto del borrador, y un producto que el mayorista
  ocultó después tumbaría el agregado de otro.
- **Camino corto: contar o preciar por producto.** N consultas por página; contradice CA-7.
- **Camino corto: copiar en el lector nuevo la regla del costo, y en el handler nuevo la creación de la orden.** Dos copias que se separan; se extraen.
- **Reintentar tras un choque, sin candado.** No hay índice único que choque: serían dos borradores sin error.
- **Índice único de un borrador por persona y proveedor:** prohíbe tener dos, que hoy se puede, y fallaría con los datos existentes.
- **Reusar `GET /products/{productId}/suppliers`:** es por producto y por vínculo, con otro orden y otro permiso.

### 2.8 Avisos esperados del gate y despliegue

Cambia `ValidationErrorKeys.snapshot.txt` (claves de `AddDraftLineValidator`) y `AdvisoryLockNamespaces` en BuildingBlocks. Ninguna `ProjectReference` nueva:
`Modules.Purchases.Application` ya referencia `Modules.Tenancy.Application`. Los cambios de contrato sólo agregan; un pod viejo responde 404 en las rutas nuevas y el
catálogo sin el campo, así que el frontend sale cuando no quede ninguno.

## 3. Código a imitar

`P/` = `src/Modules/Purchases/Modules.Purchases.`

| Pieza nueva | Archivo del repo que hace lo mismo |
|---|---|
| `SupplierProductCostReader` | `P/Application/ProductSuppliersReader.cs` (`ListCostsAsync`, se mueve) |
| `SupplierOffersReader` | `P/Application/ProductSuppliersReader.cs` |
| `ListVariantOffers.cs` (consulta, handler, stock) | `P/Application/ListLinkCandidates.cs` |
| `VariantOfferDtos.cs` (motivo BFF en el DTO) | `P/Application/ProductSupplierDtos.cs` |
| `AddDraftLine.cs` (comando, validador, handler) | `P/Application/CreatePurchaseOrder.cs` y las reglas de `P/Application/PurchaseOrderWriteRules.cs` |
| `PurchaseOrderCreator` | `P/Application/CreatePurchaseOrder.cs` (se mueve) |
| `PurchaseOrder.AddOrIncreaseLine`, `LineOf` | `P/Domain/PurchaseOrder.cs` (`LinkSupplierProduct`, `Apply`) |
| `PurchaseOrderDraftLock` | `P/Infrastructure/Persistence/SupplierProductVariantLock.cs` |
| `FindLatestDraftForUpdateAsync` | `P/Infrastructure/Persistence/SupplierProductRepository.cs` (`LockVariantsAsync`, `FindForUpdateAsync`) |
| Rutas | `P/Api/SupplierProductEndpoints.cs` y `P/Api/PurchaseOrderEndpoints.cs` (`/preview`) |
| Doble de la moneda del tenant | `tests/Modules/Wholesale/Modules.Wholesale.UnitTests/WholesaleFakes.cs` (`FakeTenantDefaultCurrency`) |
| Pruebas HTTP, concurrencia y evidencia | `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/ProductSuppliersApiTests.cs` con `tests/Shared/ApiEvidence.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`:
  - permiso en dos mitades, constante y política (ya existen: no se agrega ninguna); 403 y nunca 404 para otro tenant, con doble capa (política y handler);
  - todo método de repositorio recibe `tenantId`;
  - validador de FluentValidation aunque el dominio valide; ningún status armado a mano, el mapeo es de `ApiExceptionHandler`;
  - auditoría en la misma transacción; concurrencia optimista por `Version`;
  - API como BFF, con el motivo en el DTO;
  - el `Up` de una migración nunca borra: aquí no hay migración, y si el implementador ve que hace falta una, se detiene y avisa;
  - TDD con evidencia literal de RED y GREEN; `.cs` con la herramienta de edición; línea `Session:` en cada commit; el implementador no corre el gate.
- `.claude/rules/mayorista-compras.md`: costo de lista o guardado, sin mezclarlos y sin atrapar el 403 o el 422 de `PriceAsync`; el preferido lo decide sólo
  `SupplierProductPreference` (aquí sólo se lee); nunca emparejar por código; todo escritor de `supplier_id` guarda por `PurchasesUnitOfWork`; `lastPurchasedAt`
  es la confirmación; `stock` nulo sin `wms.stock.read`; la orden vinculada guarda costo sin IVA y congela la lista.
- `.claude/rules/sql-entre-modulos.md`: el SQL nuevo es sobre tablas del propio módulo, así que no se anota ahí.
- `.claude/rules/quotations-pos-catalog.md`: no aplica: no se tocan pedidos, POS ni Catalog.
- `.claude/rules/pruebas-y-entorno-local.md`: lo que no toca base ni HTTP va en `*.UnitTests`; permisos por `X-Permissions`.
- `src/BuildingBlocks/BuildingBlocks.Application/AdvisoryLockNamespaces.cs`: todo namespace de dos claves se declara ahí (`AdvisoryLockNamespaceTests`).

## 5. Archivos

`TU/` = `tests/Modules/Purchases/Modules.Purchases.UnitTests/`, `TI/` = `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/`.

**Crear (producción)**

| Archivo | Responsabilidad |
|---|---|
| `P/Application/SupplierProductCostReader.cs` | El costo de cada vínculo, de lista o guardado |
| `P/Application/SupplierOffersReader.cs` | Una oferta por proveedor, elegida y ordenada |
| `P/Application/VariantOfferDtos.cs` | `VariantOffersDto`, `VariantOfferProductDto`, `VariantOfferDto`, `VariantOfferSupplierDto` |
| `P/Application/ListVariantOffers.cs` | Consulta y handler de `offers` |
| `P/Application/AddDraftLine.cs` | `AddDraftLineRequest`, `DraftLineDto`, comando, validador y handler |
| `P/Application/PurchaseOrderCreator.cs` | Crea la orden con su número y su auditoría |
| `P/Infrastructure/Persistence/PurchaseOrderDraftLock.cs` | Namespace y clave del candado |

**Modificar (producción)**

| Archivo | Cambio |
|---|---|
| `P/Domain/PurchaseOrder.cs` | `LineOf`, `AddOrIncreaseLine` y la guarda del modo extraída |
| `P/Domain/PurchaseOrderLine.cs` | Sumar cantidad (interno) |
| `P/Application/ListSupplierCatalog.cs` | `OtherSupplierCount` y su lectura en lote |
| `P/Application/ProductSuppliersReader.cs` | Usa `SupplierProductCostReader` |
| `P/Application/CreatePurchaseOrder.cs` | Usa `PurchaseOrderCreator` |
| `P/Application/Ports.cs` | `FindLatestDraftForUpdateAsync` |
| `P/Application/PurchasesConflicts.cs` | El 404 del vínculo por proveedor y variante |
| `P/Infrastructure/Persistence/PurchaseOrderRepository.cs` | `FindLatestDraftForUpdateAsync` |
| `P/Api/SupplierProductEndpoints.cs` | `GET /variants/{variantId:guid}/offers` |
| `P/Api/PurchaseOrderEndpoints.cs` | `POST /draft-lines`, literal antes de `/{orderId:guid}` |
| `src/Bootstrapper/Registration/PurchasesRegistration.cs` | Los dos handlers, los dos lectores y `PurchaseOrderCreator`, a mano |
| `src/BuildingBlocks/BuildingBlocks.Application/AdvisoryLockNamespaces.cs` | `PurchaseOrderDraft` |
| `README.md` | Las dos rutas y el campo del catálogo |
| `.claude/rules/mayorista-compras.md` | Dónde vive ahora el costo, un solo decisor de la oferta y cómo se elige y se bloquea el borrador |

**Pruebas**

| Archivo | Qué cubre |
|---|---|
| `TU/SupplierCatalogTests.cs` (modificar) | El conteo y su lote |
| `TU/SupplierOffersReaderTests.cs` (crear) | Costo, elección y orden |
| `TU/ListVariantOffersHandlerTests.cs` (crear) | Producto, stock, última compra y guardas |
| `TU/PurchaseOrderDraftLineTests.cs` (crear) | El agregado |
| `TU/AddDraftLineHandlerTests.cs` (crear) | Guardas, armado de la línea y auditoría |
| `TU/PurchasesFakes.cs`, `TU/LinkedPurchasesFakes.cs` (modificar) | El método nuevo, las lecturas anotadas y la moneda del tenant |
| `TU/ProductSuppliersReaderTests.cs`, `TU/UpdateSupplierProductHandlerTests.cs`, `TU/SetPreferredSupplierProductHandlerTests.cs`, `TU/ExternalPurchaseOrderChargesTests.cs`, `TU/LinkedPurchaseOrderHandlersTests.cs` (modificar) | Sólo cómo se construye lo extraído; no cambia lo que afirman |
| `TI/PurchaseOrderDraftPersistenceTests.cs` (crear) | Qué borrador se elige y su bloqueo |
| `TI/Linked/SupplierOffersApiTests.cs` (crear) | Las tres rutas, con evidencia |
| `TI/PurchasesApiHarness.cs` (modificar) | Una segunda persona del mismo tenant |
| `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` (modificar) | Claves de `AddDraftLineValidator` |

## 6. Pasos

Tres bloques. Cada paso: prueba primero (RED), cambio (GREEN), commit. Si el RED es de compilación, la evidencia es la salida del build y no se levantan
contenedores. La integración se filtra por nombre (`--filter "FullyQualifiedName~<prueba>"`); la clase completa corre una vez al final del bloque.

**Contrato de la evidencia** (`docs/evidencia.md` del plugin): cada `.json` queda en `TestResults/evidencia/`, bajo la raíz del worktree, con `prueba`,
`peticion { metodo, ruta, cabeceras, cuerpo }` y `respuesta { status, cabeceras, cuerpo }`. Lo escribe la prueba con
`ApiEvidence.WriteAsync("<archivo>.json", request, body, response)` y datos del harness.

### Bloque A — Comparar

**A1. Extraer el costo (CA-2).** Refactor sin comportamiento nuevo: no hay RED y el commit lo dice. La red son las pruebas que ya existen en
`ProductSuppliersReaderTests` (`AWholesalerCostComesFromItsListWithoutVat`, `HiddenPricesOrAnInactiveRelationshipLeaveTheCostNull`,
`EverythingIsReadInBatches`), en verde antes y después. Cambio: `SupplierProductCostReader`.

**A2. Conteo (CA-7).** Primero, en `SupplierCatalogTests`:

- `ALinkedItemCountsItsOtherSuppliers`: con otros dos proveedores en la variante, uno de ellos con dos vínculos, da 2;
- `AnUnlinkedPendingOrOrphanItemCountsZero`;
- `TheCountIsReadOnceForTheWholePage`: tres productos vinculados, una sola lectura con las tres variantes; sin vínculos, ninguna.

Cambio: `ListSupplierCatalog.cs`.

**A3. Elegir y ordenar (CA-1, CA-2).** Primero, en `SupplierOffersReaderTests`:

- `ThePreferredGoesFirstAndTheRestByCost`: preferido a 12.500, otros a 9.000 y 6.000: salen 12.500, 6.000, 9.000;
- `OtherCurrenciesAndNoPriceGoLast`: tenant en COP; 5 USD va después de 9.000 COP, sin convertir, y el sin precio de último;
- `ThePreferredWithoutPriceStillGoesFirst`;
- `AWholesalerCostIsNetOfVat`: lista 11.900 con IVA del 19 % da 10.000;
- `ASupplierWithTwoLinksIsOneOffer`: gana el preferido y, sin él, el más barato;
- `ALinkedSupplierPrefersTheLinkItCanOrder`: el que tiene variante del mayorista gana al externo, y `isPreferred` sigue siendo del proveedor.

Cambio: `SupplierOffersReader`.

**A4. Handler de `offers` (CA-1, CA-8).** Primero, en `ListVariantOffersHandlerTests`: `StockIsNullWithoutPermissionModuleOrInventory`,
`StockIsZeroWithInventoryAndNoBalance`, `LastPurchasedAtIsTheOneOfThatSupplier`, `AVariantOfAnotherTenantIsProductNotFound`, `OffersNeedOrderManage`.
Cambio: DTO, `ListVariantOffers.cs`.

**A5. Por HTTP (CA-1, CA-2, CA-7, CA-8).** Primero, en `SupplierOffersApiTests`:

| Prueba | Afirma | Evidencia |
|---|---|---|
| `TheCatalogCountsTheOtherSuppliers` | 1 en el producto vinculado que también vende un externo, 0 en los demás | `SupplierCatalog_otros_proveedores_200.json` |
| `TheOffersOfAProductComeInOrder` | Mayorista a 7.142,86 y dos externos (12.500 preferido y 6.000): 12.500, 6.000, 7.142,86, con todos los campos y los nulos explícitos | `VariantOffers_lista_200.json` |
| `HiddenPricesComeWithoutCostAtTheEnd` | `SetShowPricesAsync(false)`: 200, costo y moneda nulos, al final | `VariantOffers_sin_precio_200.json` |
| `AVariantWithoutSuppliersIsAnEmptyList` | 200 con `items: []` | — |
| `AnotherTenantOrAReaderCannotCompare` | 403 en `offers` y en el catálogo, nunca 404 | `VariantOffers_otro_tenant_403.json` |

Cambio: endpoint y registro.

### Bloque B — Llevar al borrador

**B1. El agregado (CA-4, CA-5).** Primero, en `PurchaseOrderDraftLineTests`:

- `ANewProductIsAddedAtTheEndAndKeepsTheOthers`: mismos ids, notas, envío y retenciones; la versión sube 1;
- `TheSameProductAddsItsQuantityAndKeepsItsCost`: 2 más 3 da 5, con el costo que tenía;
- `ALinkedOrderMatchesByTheWholesalerVariant`;
- `ALineWithoutPriceIsAddedToALinkedDraft`;
- `ALineOfTheOtherModeOrOutsideDraftIsRejected`: nada cambia.

Cambio: `PurchaseOrder`, `PurchaseOrderLine`.

**B2. Elegir y bloquear el borrador (CA-3, CA-6).** Primero, en `PurchaseOrderDraftPersistenceTests`:

- `TheLatestOwnDraftOfTheSupplierIsChosen`: ignora el más viejo, el de otra persona, el de otro proveedor, el de otro tenant y una orden enviada;
- `ADraftInAnotherCurrencyOrModeIsNotChosen`: tampoco uno externo con una línea sin variante propia;
- `ADraftSentWhileWaitingIsNotChosen`: otra transacción tiene la fila y la envía; al confirmar, sale el borrador anterior. La espera se detecta sondeando
  `pg_locks`, no con una pausa fija;
- `AChangeCommittedWhileWaitingIsRead`: la otra transacción agrega una línea; la orden cargada la trae;
- `WithoutATransactionItThrows`.

Cambio: `PurchaseOrderDraftLock`, `AdvisoryLockNamespaces`, puerto y repositorio.

**B3. Handler (CA-3, CA-4, CA-5, CA-8).** Primero, en `AddDraftLineHandlerTests`:

- `WithoutADraftItCreatesOneAndAuditsIt` y `WithADraftItAddsTheLineAndAuditsTheUpdate`;
- `AWholesalerLineCarriesItsOwnVariantAndListPrice` y `AnExternalLineCarriesTheCostAndCurrencyOfTheLink`;
- `TheGuardsRunInTheContractOrder`: pasos 1 a 9, sin abrir transacción;
- `AnUnlinkedSupplierWithoutCostIsAFieldErrorOnVariantId`;
- `AnExternalLinkOfAWholesalerIsNotVisible` (D-10);
- `AQuantityThatDoesNotFitIsAFieldError` y `AFullDraftIsAFieldError`: con 200 líneas y el producto adentro sí suma.

Cambio: `PurchaseOrderCreator`, `AddDraftLine.cs`, `PurchasesConflicts`, `ValidationErrorKeys.snapshot.txt`.

**B4. Por HTTP (CA-3 a CA-6, CA-8).** Primero, en `SupplierOffersApiTests`:

| Prueba | Afirma | Evidencia |
|---|---|---|
| `AnExternalProductCreatesItsDraft` | 200 con `created: true`; la orden trae la variante propia y el costo del vínculo | `DraftLines_crea_borrador_200.json` |
| `TheSameProductAddsToItsLine` | La segunda llamada: `created: false`, misma orden, una línea con la suma | `DraftLines_suma_cantidad_200.json` |
| `AWholesalerProductCarriesHisVariant` | La línea trae `supplierVariantId` del vínculo y costo 7.142,86 | `DraftLines_mayorista_200.json` |
| `AnotherPersonsDraftIsNotTouched` | Con un borrador de otra persona, crea uno propio y el ajeno queda igual, con su versión | — |
| `CallsAtTheSameTimeLeaveOneDraftWithTheWholeQuantity` | Seis llamadas a la vez sin borrador, de dos productos: seis 200, una sola orden, un solo `created`, dos líneas con la suma completa | — |
| `AnEditLoadedBeforeTheNewLineIs412` | Un `PUT` con la versión anterior es 412 y la línea agregada sigue | — |
| `AnInactiveSupplierIs422` | `purchases.order.supplier_inactive`, sin orden ni número gastado | `DraftLines_proveedor_inactivo_422.json` |
| `ABlockedRelationshipIs403AndAHiddenProductIs422` | `wholesale.relationship.inactive` y `wholesale.product.not_visible` | `DraftLines_no_visible_422.json` (la del producto oculto) |
| `ASupplierWithoutALinkIs404` | `purchases.supplier_product.not_found` | — |
| `AnotherTenantOrAReaderCannotAddLines` | 403, nunca 404, y no se crea nada | `DraftLines_otro_tenant_403.json` |

Cambio: endpoint y registro.

### Bloque C — Documentación

README y `.claude/rules/mayorista-compras.md`. Sin prueba: no hay comportamiento. Al terminar, el implementador corre `.\scripts\test-feature.ps1 -DryRun`; el gate
lo corre la sesión que cierra.

Cobertura: CA-1 → A3, A5 · CA-2 → A1, A3, A5 · CA-3 → B2, B3, B4 · CA-4 → B1, B4 · CA-5 → B1, B3, B4 · CA-6 → B2, B4 · CA-7 → A2, A5 · CA-8 → A4, A5, B3, B4.

## 7. Atajos prohibidos

- Evidencia tomada a mano: sólo vale la que dejan las pruebas.
- Datos reales en un `.json`: sólo datos de seed.
- Contar los otros proveedores, o leer su precio, uno por uno.
- Copiar la regla del costo en vez de usar `SupplierProductCostReader`, o la creación de la orden en vez de `PurchaseOrderCreator`.
- Elegir el vínculo de un proveedor en el handler y no en `SupplierOffersReader`.
- Convertir una moneda, o comparar montos de monedas distintas.
- Atrapar el 403 o el 422 de `PriceAsync` para agregar la línea igual.
- Agregar la línea con `Replace`, o armarla sin `PurchaseOrderLineBuilder`.
- Buscar el borrador sin el candado, con `LIMIT 1` en el `FOR UPDATE`, o cargar las líneas en esa misma sentencia.
- Atrapar el 412 y reintentar a ciegas.
- Usar o revelar el borrador de otra persona.
- Responder 404 a otro tenant, o dejar la autorización sólo en la política.
- Una pausa fija en las pruebas de concurrencia, o bajar sus llamadas simultáneas para que pasen.
- Cambiar lo que afirman las pruebas de la 611, la 613 o la 615 para que pasen.
- Regenerar `ValidationErrorKeys.snapshot.txt` sin leer que sólo cambian las claves de `AddDraftLineValidator`.

## 8. Lo que queda al criterio del implementador

- Nombres privados y la forma interna de `SupplierOffersReader` (una lista filtrada por proveedor o dos métodos), con una sola regla de elección.
- Si `PurchaseOrderCreator` recibe el `PurchaseOrderLineBuild` o sus partes.
- Textos de los mensajes en inglés.
- Cómo siembra `PurchasesApiHarness` a la segunda persona y qué ayudantes comparten las pruebas nuevas.

No queda a su criterio: rutas, status, códigos, nombres de campos, el orden de las ofertas y de las guardas, qué borrador sirve ni el candado.
