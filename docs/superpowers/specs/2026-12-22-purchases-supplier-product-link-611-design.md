# Compras: vincular el producto del proveedor con uno propio (tarjeta 611) — diseño

Tarjeta: 611 - [backend] Compras: vincular el producto del proveedor con uno propio (<https://trello.com/c/hjOWWB4h>). Rebanada 1 de 5.
Rama: `feature/purchases-supplier-product-link-611`.

## 1. Qué y por qué

Guardar a qué producto propio corresponde cada producto de un proveedor, y usar ese vínculo cuando el mayorista confirma, para que dos
productos con el mismo código no compartan stock.

Criterios de aceptación (copiados de la tarjeta; el número es de este spec):

- **CA-1.** Dos productos con código `001` de dos mayoristas, vinculados a productos distintos, al confirmarse quedan en dos variantes y al
  recibirse suman a stocks separados.
- **CA-2.** Un producto nuevo se crea con el código propio elegido cuando el mayorista confirma, no antes.
- **CA-3.** Un producto del proveedor tiene un solo vínculo por tenant; dos altas a la vez dejan una y la otra responde 409.
- **CA-4.** `link-candidates` nunca elige por código: sólo marca `sameCode`. Con el código en uso, `suggestedCode` es uno libre.
- **CA-5.** La migración siembra los vínculos sin duda: la variante propia que creó una compra y que sólo ha venido de un mayorista. No
  siembra las demás ni borra datos.
- **CA-6.** Sin vínculo, la confirmación sigue como hoy (lo cambia la rebanada 2); si creó el producto, deja el vínculo.
- **CA-7.** Otro tenant o sin permiso: 403.

Prototipo: <https://claude.ai/artifact/TMAMbXA2zghG496hGHe34H>, mesas `1-orden`, `2-vincular`, `2b-codigo-en-uso`.
Necesidad: <https://trello.com/c/Q0NadTgn>
Evidencia: API

De la necesidad se cumple además su regla cerrada: «un vínculo no impide borrar el producto ni el proveedor, se borra con ellos».

Fuera de esta rebanada: bloquear la recepción (2), ficha del producto y externos (3), comparar (4), revisar cruces anteriores (5).

Decisiones pendientes del owner: ninguna.

## 2. Diseño

### 2.1 Términos

- **Producto del proveedor** (`SupplierProduct`): vínculo entre un producto propio y el que vende un **Proveedor**, con su código y su
  costo. Evitar: equivalencia, homologación. (nuevo)
- **Proveedor** (`Supplier`): a quien se le compra, sea un mayorista en QEP o externo. Evitar: vendedor. (nuevo)
- Ya en `docs/glosario.md`: **Espacio de trabajo** (`Tenant`), **Maneja inventario** (`TracksInventory`).

El glosario lo escribe `cerrar-rama`, no el implementador.

### 2.2 Dominio y tabla (módulo Purchases)

Agregado nuevo `SupplierProduct` en `Modules.Purchases.Domain`, con id `SupplierProductId`. Tiene dos estados y nunca una mezcla:

- **vinculado:** `VariantId` con valor; `NewProductName` y `NewProductCode` nulos;
- **pendiente** (`IsPending`): `VariantId` nulo; nombre y código propios elegidos, para crear el producto cuando el mayorista confirme.

Métodos: `Create(tenantId, supplierId, supplierVariantId, supplierCode, now)` privado, expuesto por `LinkedTo(..., variantId, now)` y
`ForNewProduct(..., name, code, now)`; y `LinkTo(variantId, now)` / `LinkToNewProduct(name, code, now)`, que cambian el destino. Recorta textos.
Constantes `NewProductNameMaxLength = 200` y `NewProductCodeMaxLength = 60`: las de `Product.NameMaxLength` y `Product.CodeMaxLength`, que
Purchases no puede ver; las amarra una prueba en `Bootstrapper.UnitTests`.

Tabla `purchases.supplier_products`:

| Columna | Tipo | Nota |
|---|---|---|
| `id` | uuid, PK | |
| `tenant_id` | uuid | |
| `supplier_id` | uuid | sin FK, como `purchase_orders.supplier_id` |
| `supplier_variant_id` | uuid | la variante del mayorista |
| `supplier_code` | varchar(64) | foto de su código al vincular; mismo largo que `purchase_order_lines.code` |
| `variant_id` | uuid nulo | la propia; sin FK (otro esquema) |
| `new_product_name` | varchar(200) nulo | |
| `new_product_code` | varchar(60) nulo | |
| `created_at`, `updated_at` | timestamptz | |

- `CK_supplier_products_target`: `variant_id` con valor y los dos `new_product_*` nulos, o al revés.
- `IX_supplier_products_tenant_supplier_variant`, único `(tenant_id, supplier_id, supplier_variant_id)`: CA-3. Lleva `supplier_id` porque
  un mayorista eliminado e invitado de nuevo con otro documento es otro proveedor, y su vínculo no debe chocar con el del anterior.
- `IX_supplier_products_tenant_new_code`, único `(tenant_id, new_product_code)` con filtro `variant_id IS NULL`: dos pendientes no eligen
  el mismo código.
- `IX_supplier_products_tenant_variant` `(tenant_id, variant_id)`: a quién se le compra, y la limpieza al borrar un producto.

El **costo** de la definición no se guarda: con un mayorista sale de su lista (la necesidad lo confirma con
`cost_from_wholesaler`, rebanada 3). La columna llega con los externos.

### 2.3 Persistencia

- `ISupplierProductRepository` (Application, `Ports.cs`) y `SupplierProductRepository` (Infrastructure), siempre con `tenantId`:
  - `FindManyAsync(tenantId, supplierId, supplierVariantIds)`, sin rastreo;
  - `FindManyForUpdateAsync(...)`, con rastreo y `FOR UPDATE`, **ordenado por `id`** para que dos transacciones tomen los candados igual;
  - `ListByVariantsAsync(tenantId, variantIds)`, sin rastreo;
  - `FindPendingCodesAsync(tenantId, codes)`;
  - `Add`.
- `PurchasesUnitOfWork`:
  - suma `SupplierProduct.SupplierId` a las fuentes de `SupplierReferenceLock` (lo exige `mayorista-compras.md`);
  - traduce por **nombre de índice**: el del vínculo → `ResourceConflictException` 409 `purchases.supplier_product.already_linked`; el del
    código pendiente → `OwnCodeTakenException` (2.5).
- `PurchasesTenantDataPurger` declara y borra `supplier_products`. Los vínculos de **otros** tenants con un mayorista eliminado se
  conservan: son del distribuidor.

### 2.4 Lecturas

**Un solo lugar resuelve `ownProduct`:** `OwnProductResolver` (Application) recibe vínculos y devuelve
`OwnProductDto(Guid? VariantId, string Code, string Name, bool Pending)` por `SupplierVariantId`. Un pendiente usa el nombre y el código
elegidos; uno vinculado, los actuales del catálogo (`IPurchasesCatalogLookup.FindVariantsAsync`).

**Vínculo huérfano.** Si la variante propia ya no existe, `ownProduct` es nulo: se lee como «sin vincular» y el próximo `POST` reutiliza la
fila. Pasa cuando un `PUT` de producto o la sincronización de Shopify borran **una variante** (no llaman a `IProductDeletionCleanup`), cuando
borra un pod viejo durante el despliegue, y en la carrera entre un `POST` y un borrado. Por eso no hace falta un candado nuevo ni una FK.

**`GET /suppliers/{supplierId}/catalog`:** cada ítem suma `ownProduct`, siempre presente y nulo si está sin vincular. Lo demás no cambia. No
es un monto, así que viaja también con la lista de precios oculta.

**`GET /suppliers/{supplierId}/link-candidates?supplierVariantId=&search=`** (nuevo), con `ListLinkCandidatesHandler`:

```json
{ "suggestedCode": "001-2",
  "items": [ { "variantId": "…", "code": "SEG-008", "name": "Guante nitrilo M (par)", "thumbnailUrl": null,
               "stock": 34, "supplierNames": ["Mayorista Andina"], "sameCode": false } ] }
```

- El código del mayorista sale de `IWholesaleCatalog.PriceAsync`, que ya valida relación y visibilidad.
- `items`: hasta 20 variantes propias en cualquier estado (D-6 de Compras), por nombre. `search` busca en nombre, código o código de barras
  exacto; vacío trae las primeras 20.
- La variante con **el mismo código** viene siempre, aunque no coincida con `search`; si no estaba, va de última. Así lo muestra la mesa
  `2-vincular` (busca «guante» y aparece «Interruptor sencillo blanco · Mismo código: revisa») y de ahí saca `2b` el nombre de quien usa el
  código. No hay ningún campo que la proponga como elegida (CA-4).
- `sameCode`: igualdad exacta con mayúsculas, como el índice único de Catalog.
- `stock`: `on_hand` del dueño propio (`wms.owners.kind = 'Self'`) sumado entre bodegas. Nulo si el módulo `wms` está apagado, el producto
  no maneja inventario **o quien consulta no tiene `wms.stock.read`** (desviación revisada: `purchases.order.manage` sola no abre lo que el WMS
  protege, y la pantalla no distingue los motivos); **0** si maneja y no hay saldo.
- `supplierNames`: proveedores con un `SupplierProduct` hacia esa variante, sin repetir y por nombre. Los externos aparecen con la rebanada 3.
- `suggestedCode` (`OwnCodeSuggester`, Application): el del mayorista si está libre; si no, `001-2`, `001-3`… hasta el primero libre, recortando
  la base para no pasar de 60. Libre = no lo usa una variante propia ni otro vínculo pendiente. Prueba candidatos por lotes.

Adaptadores en Bootstrapper:

- `PurchasesCatalogLookup` suma `SearchVariantsAsync`, `FindVariantByCodeAsync` y `FindExistingCodesAsync`; `PurchasesVariantRef` suma
  `TracksInventory` (por defecto `true`).
- La búsqueda por variante **se extrae** de `WmsCatalogReader.SearchVariantsAsync` a `CatalogVariantSearch`, que usan los dos. No se copia el SQL.
- `PurchasesStockReader` (puerto `IPurchasesStockReader`) lee `wms.v_stock_summary` y `wms.owners` por nombre sobre la conexión de Purchases.
  Devuelve nulo con el módulo `wms` apagado.

### 2.5 Alta: `POST /supplier-products`

`LinkSupplierProductCommand` y su handler. Cuerpo: `supplierId`, `supplierVariantId` y uno solo de `variantId` o `newProduct { name, code }`.
Responde **201** con `{ id, supplierId, supplierVariantId, ownProduct }`, sin `Location` (no hay `GET` del recurso). Orden de las guardas:

1. 403 `authorization.denied` (`PurchasesAuthorization`, `purchases.order.manage`).
2. 422 `validation.failed` con `errors`: `supplierId`, `supplierVariantId`, `variantId` (ninguno o los dos destinos), `newProduct.name`,
   `newProduct.code`.
3. 404 `suppliers.supplier.not_found`; 422 `purchases.order.supplier_not_linked`; 403 `wholesale.relationship.inactive`;
   422 `wholesale.product.not_visible`. Todos existen.
4. En transacción, con `FindManyForUpdateAsync`: si ya hay vínculo **no huérfano**, 409 `purchases.supplier_product.already_linked` con
   `ownProduct` en el cuerpo del problema (`SupplierProductAlreadyLinkedException`, con `IHasProblemExtensions`).
5. `variantId` que no es del tenant: 422 `validation.failed` en `variantId`. No se crea un código nuevo.
6. `newProduct.code` en uso por una variante propia u otro pendiente: **409** `catalog.product.code_taken` con `errors["newProduct.code"]`
   (`OwnCodeTakenException : ResourceConflictException, IHasFieldErrors`).
7. Guarda (o cambia el destino de la fila huérfana) y audita `purchases.supplier_product.linked`, en el mismo guardado.

**Dos altas a la vez (CA-3):** sin fila que bloquear, las dos insertan y el índice único decide. El handler atrapa el conflicto del unit of
work ya fuera de la transacción, relee el vínculo ganador y responde el mismo 409 del punto 4, con su `ownProduct`.

La resolución «proveedor → mayorista vinculado» está hoy repetida en los dos handlers de catálogo. Se extrae a `LinkedSupplierGuard` y la usan
los cuatro.

### 2.6 Confirmación del mayorista

`WholesaleOrderEventApplier.LinkCatalogAsync`, dentro de la transacción del procesador:

1. Carga con `FindManyForUpdateAsync` los vínculos de `(order.SupplierId, SupplierVariantId)` de las líneas que necesitan catálogo. El
   bloqueo evita que dos órdenes confirmadas a la vez creen dos veces el mismo producto pendiente: la segunda espera y ve la variante ya puesta.
2. Descarta los huérfanos (`FindVariantsAsync`).
3. **Líneas con vínculo**, primero y agrupadas por `SupplierVariantId`:
   - vinculado: `order.LinkLineToCatalog(line, variantId, created: false)`; el código no se mira;
   - pendiente: `IPurchasesCatalogWriter.CreateVariantAsync` crea el producto con el nombre y el código elegidos y el costo confirmado,
     `link.LinkTo(variantId)`, la primera línea queda `created: true` y se anota la foto como hoy.
4. **Líneas sin vínculo**: igual que hoy, por código (`EnsureVariantAsync`). Si **creó** el producto, agrega el `SupplierProduct` de la primera
   línea (o cambia el destino del huérfano). Si lo **encontró** por código, no deja vínculo: ese es el cruce dudoso de la rebanada 5.

`CreateVariantAsync` nunca reutiliza: comparte el cuerpo de `PurchasesCatalogWriter.WriteAsync` sin la búsqueda por código, con el mismo punto
de guardado. Reutilizar ahí sería el cruce que esta tarjeta evita.

**El código elegido lo tomó otro producto entre el vínculo y la confirmación.** `CreateVariantAsync` falla con `catalog.product.code_taken`
(`DomainException`); el aplicador pide otro a `OwnCodeSuggester` y reintenta **una vez**. El producto queda con un código libre, editable en
el catálogo, y se registra en el log. Si vuelve a fallar, o falla por otra razón, rige el ruling X2: la confirmación se guarda, la línea queda sin
variante y el vínculo sigue pendiente.

**Un `POST` inserta el mismo vínculo mientras se confirma.** El índice único hace fallar el guardado, la transacción se deshace y el
procesador reintenta con su curva (5 s); la segunda vez encuentra el vínculo. No se traga el error.

Los vínculos que escribe la confirmación no llevan auditoría propia: los cubre `purchases.order.confirmed`, como hoy `LinkLineToCatalog`.

### 2.7 Borrados

- **Producto propio:** `CatalogProductDeletionCleanup` borra los `supplier_products` de sus variantes, en la transacción de Catalog.
- **Proveedor:** `DeleteSupplierHandler` llama a un puerto nuevo de Suppliers, `ISupplierDeletionCleanup`, ya con el candado exclusivo y antes de
  `Remove`. Uno vinculado no se borra, pero uno al que le quitaron el vínculo y no tiene órdenes sí, y dejaría sus vínculos colgando. No
  entra en `SupplierPurchaseOrders`: eso lo frenaría, y la necesidad dice que no lo impide.

### 2.8 Migración `AddSupplierProducts`

Crea la tabla y sus índices, y siembra con un `INSERT … SELECT`. **El `Up` no tiene `DELETE`, `UPDATE`, `DROP` ni `ALTER`.** Con
`to_regclass('catalog.product_variants')` como guarda (Catalog migra antes en `Program.cs`), siembra a partir de las líneas con `variant_id` y
`supplier_variant_id`, cuya variante propia todavía existe en ese tenant. Un par es «sin duda» si cumple todo:

1. alguna línea de esa variante propia tiene `created_in_catalog = true`;
2. la variante propia viene de **un solo** `supplier_id` y **un solo** `supplier_variant_id`;
3. ese `supplier_variant_id` del proveedor apunta a **una sola** variante propia viva.

```sql
WITH bought AS (
    SELECT o.tenant_id, o.supplier_id, l.supplier_variant_id, l.variant_id, l.code, l.created_in_catalog,
           o.created_at, o.id AS order_id, l.ordinal
    FROM purchases.purchase_order_lines l
    JOIN purchases.purchase_orders o ON o.id = l.order_id
    WHERE l.variant_id IS NOT NULL AND l.supplier_variant_id IS NOT NULL
      AND EXISTS (SELECT 1 FROM catalog.product_variants v WHERE v.tenant_id = o.tenant_id AND v.id = l.variant_id)
), sure AS (
    SELECT tenant_id, variant_id,
           (array_agg(supplier_id))[1] AS supplier_id,
           (array_agg(supplier_variant_id))[1] AS supplier_variant_id,
           (array_agg(code ORDER BY created_at DESC, order_id DESC, ordinal DESC))[1] AS supplier_code
    FROM bought
    GROUP BY tenant_id, variant_id
    HAVING bool_or(created_in_catalog)
       AND count(DISTINCT supplier_id) = 1
       AND count(DISTINCT supplier_variant_id) = 1
)
INSERT INTO purchases.supplier_products
    (id, tenant_id, supplier_id, supplier_variant_id, supplier_code, variant_id, created_at, updated_at)
SELECT gen_random_uuid(), s.tenant_id, s.supplier_id, s.supplier_variant_id, s.supplier_code, s.variant_id, now(), now()
FROM sure s
WHERE NOT EXISTS (
    SELECT 1 FROM bought b
    WHERE b.tenant_id = s.tenant_id AND b.supplier_id = s.supplier_id
      AND b.supplier_variant_id = s.supplier_variant_id AND b.variant_id <> s.variant_id)
ON CONFLICT DO NOTHING;
```

Comprar la misma variante a un proveedor **externo** no quita la certeza: ahí el usuario la eligió a mano y no hubo cruce por código. El
`Down` borra la tabla (permitido: sólo corre en un rollback manual).

### 2.9 Alternativas descartadas

- **Camino corto: guardar el vínculo en `catalog.product_variants`** (columna `supplier_variant_id`): Catalog conocería a Compras y un producto
  sólo tendría un proveedor.
- **Camino corto: crear el producto en el `POST`**: contradice CA-2 y deja productos de órdenes que nunca se confirman.
- **Camino corto: que `EnsureVariantAsync` reciba el código elegido**: si otro producto lo tomó, lo reutiliza y vuelve el cruce.
- Copiar el SQL de `WmsCatalogReader`: dos búsquedas que se desalinean.
- `IStockReadQueries.SummarizeAsync` por variante: una consulta por cada candidato, y el puerto no filtra por dueño propio.
- Candado `ReferenceLock` por variante: hasta 2.048 candados por producto, y no cubre a los pods viejos; leer el huérfano como «sin vincular» sí.
- FK a `catalog.product_variants`: Compras no lleva FK a otros esquemas (`PurchasesDbContext`).

### 2.10 Para registrar

**Contrato, respecto al aprobado** (rutas, permiso, códigos y campos no cambian):

- `catalog.product.code_taken` **hoy es 422**, no 409: sale de `CatalogDomainException` en el alta y la edición de producto. En
  `POST /supplier-products` responde 409, como aprobó el owner; en Catalog sigue siendo 422. El frontend no puede asumir un solo status.
- Lo que el contrato no decía y este spec fija: la respuesta 201; `ownProduct` como nombre del dato en el 409; `errors["newProduct.code"]`; el
  422 `validation.failed` en `variantId`; el tope de 20; que el mismo código venga siempre en `items`; `stock` = `on_hand` del dueño propio;
  `supplierNames` sólo con vínculos.
- Desviación posible de CA-2: si otro producto tomó el código elegido antes de la confirmación, se crea con el siguiente libre (2.6).

**Acoplamientos nuevos.** Ninguna `ProjectReference` nueva. SQL por nombre nuevo, que va a `sql-entre-modulos.md`:

- Bootstrapper: `wms.v_stock_summary` y `wms.owners` (`PurchasesStockReader`); `purchases.supplier_products` desde Catalog y desde Suppliers.
- Migración de Purchases: `catalog.product_variants (tenant_id, id)`.

**Aviso del gate esperado:** `Requiere autorización del owner: cambió una prueba de arquitectura`, por `ValidationErrorKeys.snapshot.txt` (el
validador nuevo suma claves). No afloja ninguna regla. También el aviso de cambio transversal, por tocar Bootstrapper.

**Despliegue.** La migración es aditiva (expand): los pods viejos no conocen la tabla.

- Backend antes que frontend. Mientras quede un pod viejo consumiendo eventos, **confirma por código e ignora los vínculos**. Al desplegar sólo
  hay vínculos sembrados, que apuntan a la misma variante salvo que alguien le haya cambiado el código. El frontend (612) sale cuando no quede
  ningún pod viejo.
- Un pod viejo que crea un producto al confirmar no deja vínculo: la pantalla preguntará una vez.
- **Rollback del código:** vuelve el cruce por código al confirmar; los vínculos quedan guardados y sirven al volver a subir. Los borrados
  hechos entretanto dejan huérfanos, que se leen como sin vincular. No hace falta bajar la migración.

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
|---|---|
| `SupplierProduct`, `SupplierProductId` | `src/Modules/Purchases/Modules.Purchases.Domain/PurchasesSettings.cs`, `PurchaseOrderId.cs` |
| `SupplierProductRepository` (`FOR UPDATE`) | `src/Modules/Purchases/Modules.Purchases.Infrastructure/Persistence/PurchasesSettingsRepository.cs` |
| Traducción por nombre de índice | `src/Modules/Purchases/Modules.Purchases.Infrastructure/Persistence/PurchasesUnitOfWork.cs` |
| Migración con siembra y guarda `to_regclass` | `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/Migrations/20261221232006_AddBasePriceListsForWholesaleTenants.cs` |
| Prueba de la migración | `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/BasePriceListBackfillMigrationTests.cs` |
| `ListLinkCandidatesHandler` | `src/Modules/Purchases/Modules.Purchases.Application/ListSupplierCatalog.cs` |
| `LinkSupplierProduct` (comando, validador, handler, transacción, auditoría) | `src/Modules/Purchases/Modules.Purchases.Application/PurchasesSettingsHandlers.cs` |
| `SupplierProductAlreadyLinkedException` | `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingOpenInvoicesException.cs` |
| `OwnCodeTakenException` (`IHasFieldErrors`) | `src/Modules/Catalog/Modules.Catalog.Domain/CatalogDomainException.cs` |
| `PurchasesStockReader` | `src/Bootstrapper/PurchasesReceivingModeReader.cs` |
| `CatalogVariantSearch` | `src/Bootstrapper/CatalogVariantReads.cs` (forma) y `WmsCatalogReader.SearchVariantsAsync` (SQL) |
| `CreateVariantAsync` | `src/Bootstrapper/PurchasesCatalogWriter.cs` (`EnsureVariantAsync`) |
| `ISupplierDeletionCleanup` y su adaptador | `src/Modules/Catalog/Modules.Catalog.Application/IProductDeletionCleanup.cs`, `src/Bootstrapper/SupplierPurchaseOrders.cs` |
| Pruebas de alta concurrente | `PurchasesSettingsApiTests.TwoCreatesAtTheSameTimeLeaveOneWinnerAnd412NotA500` |
| Evidencia | `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductTracksInventoryApiTests.cs` con `tests/Shared/ApiEvidence.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: el `Up` nunca borra datos; TDD con evidencia literal de RED y GREEN; 403 y nunca 404 para otro tenant; doble capa (política y
  handler); validador con texto libre; errores de base en Infrastructure y por nombre de índice; auditoría en la misma transacción; API como
  backend for frontend, con el motivo escrito en el DTO; `.cs` con la herramienta de edición; línea `Session:` en cada commit; el implementador no
  corre el gate.
- `.claude/rules/mayorista-compras.md`: todo escritor de `supplier_id` guarda por `PurchasesUnitOfWork`; la creación de productos va en la
  transacción del inbox con un punto de guardado por producto (X2); producto creado sin precio ni origen externo; la foto se copia después del
  commit y sólo a lo creado.
- `.claude/rules/sql-entre-modulos.md`: cada lectura o escritura por nombre se anota ahí con la prueba que la amarra contra el esquema migrado.
- `.claude/rules/build-y-despliegue.md`: expand/contract; `dotnet ef migrations add` con el factory de diseño, sin `--startup-project`.
- `.claude/rules/quotations-pos-catalog.md`: la variante por defecto lleva el id del producto, así que no se confunden al vincular; borrar una
  variante es explícito.
- `.claude/rules/pruebas-y-entorno-local.md`: lo que no toca base ni HTTP va en `*.UnitTests`; los permisos se piden por `X-Permissions`.

## 5. Archivos

Prefijos: `P/` = `src/Modules/Purchases/Modules.Purchases.`, `B/` = `src/Bootstrapper/`, `TU/` =
`tests/Modules/Purchases/Modules.Purchases.UnitTests/`, `TI/` = `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/`.

**Crear (producción)**

| Archivo | Responsabilidad |
|---|---|
| `P/Domain/SupplierProduct.cs` | El agregado del vínculo y sus dos estados |
| `P/Domain/SupplierProductId.cs` | Id tipado |
| `P/Application/SupplierProductDtos.cs` | `OwnProductDto`, `SupplierProductDto`, `LinkCandidatesDto`, `LinkCandidateDto` y el cuerpo del `POST` |
| `P/Application/OwnProductResolver.cs` | Vínculos → `ownProduct`; decide qué es huérfano |
| `P/Application/OwnCodeSuggester.cs` | Primer código propio libre |
| `P/Application/LinkedSupplierGuard.cs` | Proveedor → mayorista vinculado, con sus 404 y 422 |
| `P/Application/ListLinkCandidates.cs` | Consulta y handler de `link-candidates` |
| `P/Application/LinkSupplierProduct.cs` | Comando, validador y handler del alta |
| `P/Application/SupplierProductExceptions.cs` | Los dos 409 con sus datos |
| `P/Infrastructure/Persistence/SupplierProductRepository.cs` | Lecturas, `FOR UPDATE` y alta |
| `P/Infrastructure/Persistence/Migrations/<fecha>_AddSupplierProducts.cs` (y `.Designer.cs`) | Tabla, índices y siembra |
| `P/Api/SupplierProductEndpoints.cs` | `POST /supplier-products` y `GET …/link-candidates` |
| `B/CatalogVariantSearch.cs` | Búsqueda por variante compartida con WMS |
| `B/PurchasesStockReader.cs` | Stock propio por variante |
| `B/SupplierDeletionCleanup.cs` | Borra los vínculos del proveedor |
| `src/Modules/Suppliers/Modules.Suppliers.Application/ISupplierDeletionCleanup.cs` | El puerto de esa limpieza |

**Modificar (producción)**

| Archivo | Cambio |
|---|---|
| `P/Domain/PurchasesErrorCodes.cs` | `SupplierProductAlreadyLinked` y `OwnCodeTaken` |
| `P/Application/Ports.cs` | `ISupplierProductRepository`, `IPurchasesStockReader`, métodos nuevos de `IPurchasesCatalogLookup`, `TracksInventory` |
| `P/Application/WholesalePorts.cs` | `IPurchasesCatalogWriter.CreateVariantAsync` |
| `P/Application/ListSupplierCatalog.cs` | `ownProduct` por ítem y uso de `LinkedSupplierGuard` |
| `P/Application/ListSupplierCatalogCategories.cs` | Uso de `LinkedSupplierGuard` |
| `P/Application/WholesaleOrderEventApplier.cs` | Vínculo primero, código después |
| `P/Application/PurchasesAuditActions.cs` | Acción `purchases.supplier_product.linked` y recurso `supplier_product` |
| `P/Infrastructure/Persistence/PurchasesDbContext.cs` | Mapeo e índices |
| `P/Infrastructure/Persistence/PurchasesUnitOfWork.cs` | Candado del proveedor y dos traducciones |
| `P/Infrastructure/Persistence/PurchasesTenantDataPurger.cs` | La tabla nueva |
| `P/Infrastructure/Persistence/Migrations/PurchasesDbContextModelSnapshot.cs` | Generado |
| `P/Infrastructure/PurchasesInfrastructureExtensions.cs` | Registro del repositorio |
| `src/Api/Program.cs` | `MapSupplierProductEndpoints()`, junto a `MapPurchaseOrderEndpoints()` |
| `B/PurchasesCatalogLookup.cs`, `B/PurchasesCatalogWriter.cs`, `B/WmsCatalogReader.cs` | Métodos nuevos y delegación en `CatalogVariantSearch` |
| `B/CatalogProductDeletionCleanup.cs` | Borra los vínculos del producto |
| `B/Registration/PurchasesRegistration.cs`, `B/Registration/SuppliersRegistration.cs` | Handlers, servicios y adaptadores |
| `src/Modules/Suppliers/Modules.Suppliers.Application/DeleteSupplier.cs` | Llama la limpieza bajo el candado |

**Pruebas**

| Archivo | Qué cubre |
|---|---|
| `TU/SupplierProductTests.cs` (nuevo) | Estados del agregado |
| `TU/OwnCodeSuggesterTests.cs` (nuevo) | Sugerencia de código |
| `TU/LinkSupplierProductHandlerTests.cs` (nuevo) | Guardas y resultado del alta |
| `TU/ListLinkCandidatesHandlerTests.cs` (nuevo) | Candidatos |
| `TU/SupplierCatalogTests.cs` | `ownProduct` en el catálogo |
| `TU/WholesaleOrderEventApplierTests.cs` | Confirmación con y sin vínculo |
| `TU/PurchasesFakes.cs`, `TU/LinkedPurchasesFakes.cs` | Dobles de los puertos nuevos |
| `TI/SupplierProductsMigrationTests.cs` (nuevo) | La siembra |
| `TI/Linked/SupplierProductApiTests.cs` (nuevo) | HTTP, concurrencia, stock y evidencia |
| `TI/Linked/SupplierProductConfirmationTests.cs` (nuevo) | Confirmar y recibir con dos mayoristas |
| `TI/Linked/SupplierProductCleanupTests.cs` (nuevo) | Borrar producto y proveedor |
| `TI/Linked/LinkedPurchasesHarness.cs` | Segundo mayorista para el mismo distribuidor (`AddWholesalerAsync`) |
| `TI/PurchasesTenantDataPurgerTests.cs` | Siembra y borra la tabla nueva |
| `tests/Bootstrapper/Bootstrapper.UnitTests/SupplierProductLimitsTests.cs` (nuevo) | Largos iguales a los de Catalog |
| `tests/Bootstrapper/Bootstrapper.UnitTests/PurchasesCatalogLookupTests.cs` | Constructor nuevo y `TracksInventory` |
| `tests/Modules/Suppliers/Modules.Suppliers.UnitTests/DeleteSupplierHandlerTests.cs` | Orden: candado, limpieza, borrado |
| `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` | Claves del validador nuevo |

**Documentación:** `README.md` (tabla de rutas y § Mayorista: órdenes de compra vinculadas), `.claude/rules/mayorista-compras.md` y
`.claude/rules/sql-entre-modulos.md`. `docs/estado.md` y `docs/glosario.md` no se tocan en la rama.

## 6. Pasos

Cada paso es un commit. RED de compilación: la salida del build basta, sin contenedores. La integración se filtra por nombre de prueba.

### Bloque A — El vínculo guardado

**A1. Agregado.** Primero `SupplierProductTests`: `ALinkedProductHasAVariantAndNoNewProduct`, `APendingProductKeepsTheChosenNameAndCodeTrimmed`,
`LinkingAPendingProductClearsTheChosenNameAndCode`; y `SupplierProductLimitsTests.TheLimitsAreTheOnesOfTheCatalog`. Cambio: `SupplierProduct` y su id.

**A2. Tabla y siembra (CA-5).** Primero `SupplierProductsMigrationTests`, desde la migración anterior y con una réplica a mano de
`catalog.product_variants`:

- `TheMigrationLinksAVariantCreatedByAPurchaseFromASingleWholesaler`: siembra el par, con el código de la orden más reciente;
- `TheMigrationSkipsTheDoubtfulOnes`: la encontrada por código (`created_in_catalog = false` en todas), la que vino de dos mayoristas, la del
  mismo mayorista con dos variantes suyas, la variante del mayorista con dos propias y la propia ya borrada;
- `BuyingTheSameVariantFromAnExternalSupplierDoesNotCreateDoubt`;
- `TheMigrationLeavesOrdersAndLinesUntouched`: las filas de órdenes y líneas quedan idénticas;
- `TheMigrationRunsWithoutTheCatalogSchema`.

Cambio: mapeo, migración y snapshot. `PurchasesDbContextMappingTests` debe seguir verde.

**A3. Repositorio, unit of work y purga.** Primero `PurchasesTenantDataPurgerTests` con `supplier_products.tenant_id` entre las sembradas (RED: sin
declarar). Cambio: repositorio, `PurchasesUnitOfWork` y purgador. `TenantDeletionCoverageTests.EveryTenantColumnIsPurgedPendingOrKept` debe pasar.

**A4. Borrar con ellos.** Primero `DeleteSupplierHandlerTests.TheLinksAreRemovedUnderTheLockAndBeforeTheSupplier`, y en `SupplierProductCleanupTests`:
`DeletingTheOwnProductRemovesItsLinksAndKeepsTheOthers` y `DeletingAnUnlinkedSupplierRemovesItsLinks` (el mayorista elimina al distribuidor sin
pedidos y después se borra el proveedor). Cambio: `CatalogProductDeletionCleanup`, `ISupplierDeletionCleanup`, su adaptador y `DeleteSupplierHandler`.

### Bloque B — Contrato HTTP

**B1. Catálogo con `ownProduct`.** Primero, en `SupplierCatalogTests`: `ALinkedItemCarriesTheOwnProduct`, `APendingItemHasNoVariantAndIsPending`,
`AnUnlinkedItemHasNullOwnProduct`, `ALinkToAVariantThatNoLongerExistsReadsAsUnlinked`. Cambio: `OwnProductResolver`, `LinkedSupplierGuard` y los dos
handlers de catálogo.

**B2. Código sugerido (CA-4).** Primero `OwnCodeSuggesterTests`: `AFreeCodeIsSuggestedAsIs`, `ATakenCodeGetsTheFirstFreeSuffix` (`001` y `001-2` en
uso → `001-3`), `ACodeChosenByAPendingLinkIsNotFree`, `ALongCodeIsTrimmedToFitTheSuffix` (60 caracteres). Cambio: `OwnCodeSuggester` y los métodos de
código del puerto.

**B3. Candidatos (CA-4, CA-7).** Primero `ListLinkCandidatesHandlerTests`:

- `TheSameCodeIsMarkedAndNeverChosen`;
- `TheVariantWithTheSameCodeComesEvenIfTheSearchDoesNotMatchIt`;
- `StockIsNullWithoutInventoryAndZeroWithoutBalance`;
- `SupplierNamesComeFromTheLinks`;
- `ItNeedsOrderManageInTheActiveTenant`.

Y en `SupplierProductApiTests`: `CandidatesMarkTheSameCodeAndSuggestAFreeOne`, que recorre los adaptadores reales de Catalog y WMS y deja
`SupplierProduct_candidatos_mismo_codigo_200.json`. Cambio: handler, `CatalogVariantSearch`, `PurchasesCatalogLookup`, `PurchasesStockReader` y endpoint.
`VariantSearchApiTests` y `WarehouseLayoutProductsApiTests` (WMS) deben seguir verdes por la extracción.

**B4. Alta (CA-2, CA-3, CA-7).** Primero `LinkSupplierProductHandlerTests`:

- `LinkingToAnOwnVariantSavesTheLinkAndAudits`;
- `ANewProductIsSavedPendingAndNothingIsCreatedInTheCatalog`;
- `ALinkedSupplierProductIs409WithItsOwnProduct`;
- `AnOrphanLinkIsReused`;
- `ACodeInUseIs409OnTheCodeField`, con variante propia y con otro pendiente;
- `AVariantOfAnotherTenantIsAValidationErrorOnVariantId`;
- `ExactlyOneTargetIsRequired`.

Y en `SupplierProductApiTests`, por HTTP:

| Prueba | Afirma | Evidencia en `TestResults/evidencia` |
|---|---|---|
| `LinkingToAnOwnProductShowsItInTheCatalog` | 201, y el catálogo trae `ownProduct` | `SupplierProduct_vincular_producto_propio_201.json`, `SupplierProduct_catalogo_con_producto_propio_200.json` |
| `ANewProductIsPendingUntilTheWholesalerConfirms` | 201 con `pending` y ningún producto con ese código en el catálogo | `SupplierProduct_vincular_producto_nuevo_201.json` |
| `LinkingTwiceIs409WithTheLinkedProduct` | 409 `already_linked` con `ownProduct` | `SupplierProduct_ya_vinculado_409.json` |
| `ACodeInUseIs409OnNewProductCode` | 409 `catalog.product.code_taken` y `errors["newProduct.code"]` | `SupplierProduct_codigo_en_uso_409.json` |
| `TwoLinksAtTheSameTimeLeaveOneAndTheOtherIs409` | un 201, un 409 con el ganador y una sola fila | — |
| `AnotherTenantOrAReaderIs403` | 403 en las tres rutas, nunca 404 | `SupplierProduct_otro_tenant_403.json` |

Cambio: comando, validador, handler, excepciones, endpoint, registro y `ValidationErrorKeys.snapshot.txt`.

Contrato de la evidencia: cada `.json` lleva `prueba`, `peticion { metodo, ruta, cabeceras, cuerpo }` y
`respuesta { status, cabeceras, cuerpo }`. Lo escribe `ApiEvidence.WriteAsync("<archivo>.json", request, body, response)`, con datos del harness.

### Bloque C — La confirmación usa el vínculo

**C1. Vínculo antes que código (CA-1, CA-2, CA-6).** Primero, en `WholesaleOrderEventApplierTests`:

- `ALinkedLineUsesItsOwnVariantEvenIfAnotherHasTheSameCode`;
- `APendingLinkCreatesTheProductWithTheChosenNameAndCodeAndCompletesTheLink`, con la foto pendiente de copiar;
- `ARejectedLineDoesNotCreateItsPendingProduct`;
- `AChosenCodeTakenMeanwhileGetsAFreeOne` y `ASecondFailureLeavesTheLineWithoutVariantAndConfirmsAnyway`;
- `WithoutALinkACreatedProductLeavesTheLink` y `WithoutALinkAProductFoundByCodeLeavesNoLink`.

Las pruebas que ya existen en esa clase siguen verdes sin cambiar lo que afirman. Cambio: `WholesaleOrderEventApplier` y `CreateVariantAsync`.

**C2. De punta a punta (CA-1, CA-2, CA-6).** Primero, en `SupplierProductConfirmationTests`:

- `TwoWholesalersWithTheSameCodeEndInTwoVariantsAndSeparateStocks`: dos mayoristas venden `001`; uno se vincula a un producto propio y el otro a uno
  nuevo con código `001-2`. Tras aprobar y procesar, las líneas tienen variantes distintas. Tras recibir 5 y 3, `purchases.order.received.v1`
  lleva cada variante con su cantidad y `link-candidates` da stock 5 y 3. El stock lo aplica el worker de WMS del host, que espera 30 s al arrancar (`WorkerStartupSeconds`): se
  sondea con un tope de 90 s o más;
- `ThePendingProductIsBornWithTheChosenCodeOnApproval`: no existe antes de aprobar y después sí, sin precio y con costo;
- `AnUnlinkedApprovalStillWorksByCodeAndLeavesTheLink`.

Cambio: `LinkedPurchasesHarness.AddWholesalerAsync` y lo que la prueba destape.

**C3. Documentación.** README y las dos reglas, con la prueba que amarra cada SQL por nombre. Sin prueba: no hay comportamiento.

Cobertura: CA-1 → C1, C2 · CA-2 → B4, C1, C2 · CA-3 → A2, B4 · CA-4 → B2, B3 · CA-5 → A2 · CA-6 → C1, C2 · CA-7 → B3, B4.

Al terminar cada bloque: sus clases completas una vez. Al final, `.\scripts\test-feature.ps1 -DryRun`; el gate lo corre la sesión que cierra.

## 7. Atajos prohibidos

- Evidencia tomada a mano: sólo vale la que dejan las pruebas.
- Datos reales en un `.json`: sólo datos de seed.
- Reutilizar por código cuando el vínculo es pendiente, o elegir en `link-candidates` la variante del mismo código.
- Crear el producto en el `POST`.
- Resolver las dos altas a la vez con una consulta previa y sin el índice único, o dejar salir un 500.
- Traducir la violación de unicidad por `23505` sin mirar el nombre del índice.
- Copiar el SQL de búsqueda de `WmsCatalogReader`, o repetir otra vez la guarda del proveedor vinculado.
- Sembrar también los pares dudosos, o meter un `DELETE` o `UPDATE` en el `Up`.
- Un `catch` que trague el choque del vínculo al confirmar.
- Regenerar `ValidationErrorKeys.snapshot.txt` sin leer que sólo suma las claves del validador nuevo.
- Cambiar lo que afirman las pruebas de `WholesaleOrderEventApplierTests` para que pasen.

## 8. Lo que queda al criterio del implementador

- Nombres privados, y cómo se parte `LinkCatalogAsync` en métodos.
- Tamaño del lote de `OwnCodeSuggester` y texto de los mensajes en inglés.
- Si `OwnProductResolver`, `OwnCodeSuggester` y `LinkedSupplierGuard` son servicios registrados o ayudantes `internal`, según lo que ya hace el módulo.
- Una o dos consultas en `PurchasesStockReader`, sin una por variante.
- La forma de la réplica en `SupplierProductsMigrationTests` y el tope del sondeo de C2.

No queda a su criterio: rutas, códigos, status, nombres de campos, la regla de la siembra, ni qué pasa con un vínculo pendiente cuyo código se ocupó.
