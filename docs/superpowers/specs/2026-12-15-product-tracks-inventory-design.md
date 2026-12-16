# Producto: opción «maneja inventario»

Tarjeta: Trello 521, «[backend] Producto: opción «maneja inventario»» (<https://trello.com/c/sh96N4rl>). Rama:
`feature/product-tracks-inventory`, desde `develop` `cc392ecd6`. Migraciones: **una**, aditiva, en Catalog
(`AddProductTracksInventory`). Al cerrar se crea la tarjeta `[frontend]` (fuera de este spec).

## 1. Qué y por qué

El owner aprobó (chat, 2026-12-15) que cada producto diga si maneja inventario. Hoy todo producto físico mueve stock: uno fabricado
bajo pedido, digital o que no se quiere contar queda con saldo negativo para siempre (las ventas no tienen freno) y ensucia el stock.
El inventario básico ya está desplegado, así que puede haber saldos de productos físicos.

Verificado en `develop` (`cc392ecd6`):

- `Product.Kind` (`ProductKind`, `Physical | Service`, `src/BuildingBlocks/BuildingBlocks.Domain/Catalog/ProductKind.cs`) es lo único
  que decide hoy. `InventoryLineFilter.Split` (`src/Modules/Wms/Modules.Wms.Application/Inventory/InventoryLineFilter.cs`) aparta, en
  este orden, sin variante (`NoVariant`), servicio (`Service`), desconocida (`UnknownVariant`), lote o serie (`LotOrSerial`) y
  precisión (`Precision`).
- El tipo llega en la línea del evento (`productKind`, congelado en pedidos) o, si no viene (POS y compras), del catálogo por
  `WmsVariantSnapshot.Kind`, que arma `WmsCatalogReader.GetVariantsAsync` (`src/Bootstrapper/WmsCatalogReader.cs`) desde el agregado
  `Product`.
- `InventoryEventApplier` (`src/Modules/Wms/Modules.Wms.Application/Inventory/InventoryEventApplier.cs`) filtra sólo al **entrar** las
  líneas (`ReserveAsync`, `ReplaceReservationAsync`, `PostFromPrincipalAsync` = recibir compra y vender en POS) y anota las apartadas
  (`DocumentStockState.SetSkippedLines`). `TakeOutAsync` no vuelve a filtrar (descuenta lo que no quedó apartado) y `CompensateAsync`
  revierte los movimientos del lote guardado. Eso ya cumple la recomendación 2 sin tocar las reversas.
- No existe ningún campo equivalente a «maneja inventario» en `catalog.products` ni en el agregado.
- **No existe importación de productos por Excel** en el backend: sólo exportación (`ExportProductsHandler`,
  `ClosedXmlProductExportBuilder`). Los únicos creadores de productos son `CreateProductHandler` (consola), `ExternalProductWriter`
  (Shopify y Compras/Mayorista, por `ShopifyCatalogWriter` y `PurchasesCatalogWriter`) y `CatalogSeeder`. No hay «duplicar producto».

Contrato (rutas existentes, sin permisos ni rutas nuevas; `catalog.product.read` / `catalog.product.manage` como hoy):

- `POST /api/v1/tenants/{tenantId}/catalog/products`: acepta `tracksInventory: boolean` opcional. Ausente = `true`.
- `PUT /api/v1/tenants/{tenantId}/catalog/products/{productId}`: acepta `tracksInventory` opcional. Ausente conserva el guardado.
- `GET /products/{productId}`, la respuesta de `POST`/`PUT`/`activate`/`deactivate`/`price-scales/copy` (`ProductResponse`) y cada fila
  de `GET /products` (`ProductListItemDto`) traen `tracksInventory: boolean`, siempre presente.
- Un servicio (`kind: "Service"`) responde siempre `tracksInventory: false`, mande lo que mande el cliente, sin error nuevo.

Criterios de aceptación (de la tarjeta):

- **(a)** Campo `tracksInventory: boolean` por producto (no por variante) en crear, editar, detalle y lista de productos.
- **(b)** Por defecto `true`; la migración deja los existentes en `true`. Omitirlo en el `PUT` conserva el valor; en el `POST`, `true`.
- **(c)** Un servicio responde siempre `false`, mande lo que mande el cliente (sin error nuevo).
- **(d)** WMS: una línea de un producto con `false` se omite con un `SkipReason` nuevo, igual que un servicio.
- **(e)** Sin permisos ni rutas nuevas.
- **(f)** Importación y exportación de productos por Excel: columna opcional; vacía = conserva o `true`.
- Recomendaciones tomadas: **(r1)** apagarlo no borra saldos ni movimientos; **(r2)** lo ya reservado o descontado se deshace aunque
  el producto se apague después; **(r3)** el valor se lee del catálogo al aplicar el evento, no se congela en el pedido; **(r4)**
  recepción y demás operaciones WMS no cambian: sólo inventario básico (compras, pedidos, POS).

Prototipo: ninguno
Necesidad: ninguna
Evidencia: API

## 2. Diseño

### Lo verificado que fija el diseño

- **`Product` ya tiene el precedente exacto: `VisibleInStore`.** Es un `bool` del producto, fuera de `ProductDetails`, que `Create`
  recibe con valor por defecto y `Update` recibe como `bool?` donde `null` conserva («un cliente viejo que no la manda no debe ocultar
  el producto»). `Kind` y `SalesUnit` siguen la misma semántica en el handler (`command.Kind ?? product.Kind`).
- **`ProductDetails` no sirve para un campo que se conserva:** `Product.Apply` asigna todos sus campos siempre, incluidos los `null`
  (CA-CAT-04-03), y el handler del `PUT` arma los detalles completos.
- **Un `bool` con default `true` en la base pierde el `false` al insertar** si sólo lleva `HasDefaultValue(true)`: regla de
  `.claude/rules/quotations-pos-catalog.md` («Un `bool` con default `true` en la base lleva `ValueGeneratedNever`»), precedente
  `OrdersExportLayout.IncludePhoneDialCode` en `QuotationsDbContext`.
- **El filtro de WMS ya tiene el lugar y el orden:** una razón nueva entre `Service` y `UnknownVariant`. El snapshot ya viaja desde el
  catálogo en todos los caminos (`SplitAsync` siempre llama `GetVariantsAsync`), así que leer el valor ahí cumple r3 sin tocar eventos ni
  Quotations, POS o Compras. La telemetría (`IInventoryEventTelemetry.LineSkipped`, `WmsMetrics.RecordLineSkipped(reason.ToString())`)
  toma el valor nuevo sola.
- **Servicios existentes:** la columna nueva nace en `true` para todas las filas. Para que (c) valga también en los servicios ya
  guardados, el `Up` pone `false` en la columna **recién creada** de las filas `kind = 'Service'`. No pisa ningún valor guardado: el
  valor anterior no existía antes de este `Up` (ver § Reglas, regla dura de migraciones); se nombra igual en el comentario de cierre.

### Piezas por capa

**Domain** (`Modules.Catalog.Domain`, agregado `Product`; término del glosario nuevo: **Maneja inventario**, `TracksInventory`)

- `Product.TracksInventory { get; private set; }`, documentado como «si las compras, los pedidos y el POS mueven el stock del producto
  (inventario básico). Un servicio nunca». En el constructor privado de creación: `TracksInventory = Kind != ProductKind.Service`
  (deja el `Create` sin opciones, el de `CatalogSeeder`, en `true` para un físico).
- `Product.Create(ProductId id, Guid tenantId, string name, ProductDetails details, IReadOnlyList<Guid> optionIds,
  IReadOnlyList<ProductVariantInput> variants, IReadOnlyList<Guid> galleryFileIds, DateTimeOffset occurredAt, bool visibleInStore =
  false, string? externalSource = null, bool tracksInventory = true)`: `TracksInventory = Kind != ProductKind.Service &&
  tracksInventory`.
- `Product.Update(..., IReadOnlyCollection<Guid>? deletedVariantIds = null, bool? visibleInStore = null, bool? tracksInventory = null)`:
  guarda `previousKind = Kind` **antes** de `Apply(details)` y, en el mismo incremento de `Version`:
  `TracksInventory = Kind == ProductKind.Service ? false : tracksInventory ?? (previousKind == ProductKind.Service || TracksInventory)`.
  Un servicio que vuelve a producto sin mandar el valor toma el de un producto nuevo (`true`): su `false` lo forzó el tipo, no lo eligió
  nadie.
- Sin excepción ni código nuevo: el servicio se corrige en silencio (c).

**Infrastructure** (`Modules.Catalog.Infrastructure`)

- `CatalogDbContext`: `product.Property(value => value.TracksInventory).HasColumnName("tracks_inventory").HasDefaultValue(true)
  .ValueGeneratedNever();` con el comentario del precedente.
- Migración `AddProductTracksInventory` (EF, `dotnet ef migrations add AddProductTracksInventory --project
  src/Modules/Catalog/Modules.Catalog.Infrastructure --context CatalogDbContext -o Persistence/Migrations`):
  - `Up`: `AddColumn<bool>("tracks_inventory", schema: "catalog", table: "products", type: "boolean", nullable: false, defaultValue:
    true)` y `migrationBuilder.Sql("UPDATE catalog.products SET tracks_inventory = false WHERE kind = 'Service';")`.
  - `Down`: `DropColumn` (permitido en el `Down`).
  - Aditiva para expand/contract: un pod viejo no conoce la columna y su `INSERT` toma el default de la base.
- `ProductRepository.SearchSummariesAsync`: proyecta `product.TracksInventory` y lo pasa a `ProductSummary`.

**Application** (`Modules.Catalog.Application`)

- `CreateProductCommand` y `UpdateProductCommand`: `bool? TracksInventory = null` al final. `CreateProductHandler` pasa
  `tracksInventory: command.TracksInventory ?? true`; `UpdateProductHandler` pasa `tracksInventory: command.TracksInventory`.
  `ExternallyManagedProducts` no cambia: el valor es de QEP, como `Kind`, y se edita aunque el producto sea de Shopify.
- DTOs (`CatalogDtos.cs`): `bool TracksInventory` justo después de `SalesUnit` en `ProductDto`, `ProductResponse` y
  `ProductListItemDto`; en `CreateProductRequest` y `UpdateProductRequest`, `bool? TracksInventory = null` al final. Nota BFF en
  `ProductResponse`: «`false` en todo servicio: la pantalla no repite la regla del tipo». Extender el comentario de requests («Kind y
  SalesUnit … como VisibleInStore») con `TracksInventory`.
- `ProductSummary` (`IProductRepository.cs`): `bool TracksInventory` después de `SalesUnit`.
- `ProductMapping.ToDto` y `ListProductsHandler` mapean el campo.
- `ExternalProductWriter`: `CreateAsync` no pasa nada (default `true`: Shopify y Compras crean productos que manejan inventario);
  `UpdateAsync` pasa `tracksInventory: null` **explícito** con el comentario «no lo manda la tienda: se conserva», junto a
  `visibleInStore: null`.
- Exportación: `ProductExportRow` gana `bool TracksInventory = true` al final; `ExportProductsHandler.ToRows` pasa
  `product.TracksInventory`.

**Api** (`Modules.Catalog.Api/ProductEndpoints.cs`): `CreateProductAsync` y `UpdateProductAsync` pasan `request.TracksInventory`;
`ToResponse` copia `product.TracksInventory`. Sin rutas, políticas ni permisos nuevos (e).

**Excel** (`Modules.Catalog.Infrastructure/Excel/ClosedXmlProductExportBuilder.cs`): columna fija nueva **«Maneja inventario»** después
de «Tasa de impuesto», con `Sí` / `No` por fila (como «Estado» escribe `Activo` / `Inactivo`). Las columnas de precio y escala corren
una posición.

**Wms.Application** (inventario básico)

- `WmsVariantSnapshot`: `bool TracksInventory = true` al final, con el mismo comentario que `Kind` y `SalesUnit` («al final y con
  default para no romper a quien ya construye el snapshot»).
- `SkipReason.UntrackedProduct`, entre `Service` y `UnknownVariant`: «El producto no maneja inventario (`Product.TracksInventory`): se
  lee del catálogo al aplicar el evento, no viaja congelado».
- `InventoryLineFilter.Reason`: tras la comprobación de servicio, `if (snapshot is { TracksInventory: false }) return
  SkipReason.UntrackedProduct;`. Sin snapshot (variante borrada con perfil) se mantiene lo de hoy.

**Bootstrapper** (`WmsCatalogReader.GetVariantsAsync`): pasa `TracksInventory: pair.Product.TracksInventory`. Es lectura por
repositorio, no SQL crudo: `SearchVariantsAsync` y `FindVariantsByCodesAsync` sólo leen ids y no cambian.

**Docs:** entrada nueva en `docs/glosario.md` (**Maneja inventario** (`TracksInventory`)) y un bullet en `.claude/rules/wms.md` (el
valor se lee al aplicar, la reversa y el descuento no re-filtran).

### Comportamiento que resulta (r1–r4)

- **r1:** nada toca `stock_balances` ni `stock_movements` al apagar; sólo dejan de entrar movimientos nuevos.
- **r2:** una línea reservada antes de apagar se descuenta igual al preparar (`TakeOutAsync` no filtra); un asiento previo se compensa
  igual al anular o `unprepare` (`CompensateAsync` revierte el lote). Simétrico: una línea apartada como `UntrackedProduct` al reservar
  queda en `SkippedLineIds` y no se descuenta aunque el producto se prenda antes de preparar.
- **Edición del pedido después de apagar:** `ReplaceReservationAsync` vuelve a filtrar (es una entrada nueva de las líneas), así que la
  reserva de esa línea se cierra y no se reabre. Es la consecuencia directa de «el filtro actúa al entrar la línea».
- **r3:** el pedido no congela el valor; el evento no cambia.
- **r4, decidido y registrado:** no cambian `ReceivingCountRules` (recepción WMS, sigue rechazando sólo servicios),
  `OutboundAutoRelease` ni `WmsOrderReader` (pedido de salida de WMS completo, sigue tomando las líneas físicas del evento, igual que
  hoy con las apartadas por lote o serie), ajustes, conteos, tareas ni la carga inicial de saldos.

### Desviaciones del contrato propuesto (se registran en el cierre)

1. **(f) importación:** no aplica. No hay importación de productos por Excel en el backend (verificado: ningún handler ni ruta de
   importación en `Modules.Catalog`); sólo se agrega la columna de la exportación. Si el owner quiere importación, es otra tarjeta.
2. **(b) «la migración deja los existentes en `true`»:** los existentes quedan en `true` **salvo los servicios**, que quedan en `false`
   para cumplir (c). El `UPDATE` sólo escribe la columna creada en el mismo `Up`; no pisa datos guardados.

### Decisiones abiertas

Ninguna.

### Alternativas descartadas

- **Guardarlo en `ProductDetails`:** `Apply` asigna todo siempre (CA-CAT-04-03); un `bool?` ahí rompe esa regla y un `bool` haría que el
  `PUT` sin el campo lo vuelva `true`.
- **Por variante:** la tarjeta lo pide por producto, como `Kind` («una talla no cambia la naturaleza»).
- **Congelarlo en la línea del pedido (como `productKind`):** contradice r3 y obliga a tocar Quotations, POS, Compras y sus eventos.
- **Un tercer valor de `ProductKind` (`PhysicalUntracked`):** cambia un enum que Quotations, Projects, impuestos (`WithholdingScope`) y
  WMS leen por nombre, y mezcla «qué es» con «si se cuenta».
- **Rechazar con 422 a un servicio que manda `true`:** la tarjeta pide responder `false` sin error nuevo.
- **No tocar los servicios en el `Up` y enmascarar al leer (`Kind == Service ? false : …` en el mapeo y la proyección):** dos lugares
  repiten la regla y la columna queda contradiciendo al dominio. Camino corto descartado.
- **Filtrar también en `OutboundAutoRelease` y la recepción WMS:** fuera de alcance por r4; el pedido de salida no lee el catálogo hoy.
- **Columna nueva al final de la planilla, después de las escalas, para no correr índices de pruebas:** la planilla agrupa los datos del
  producto antes de los precios; correr los índices de las pruebas es un ajuste mecánico.

## 3. Código a imitar

| Pieza | Imitar |
| --- | --- |
| `TracksInventory` en `Create` (por defecto) y `Update` (`bool?`, `null` conserva) | `VisibleInStore` en `src/Modules/Catalog/Modules.Catalog.Domain/Product.cs` |
| Mapeo EF del `bool` con default `true` | `layout.Property(value => value.IncludePhoneDialCode)…ValueGeneratedNever()` en `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsDbContext.cs` |
| Migración que agrega la columna | `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/Migrations/20261104002551_AddProductVisibleInStore.cs` |
| Prueba de migración | `ExistingRatesBecomeIvaColombia` en `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/TaxRateTypeMigrationTests.cs` |
| Campo opcional en comando, request, endpoint y DTO | `Kind` / `SalesUnit` / `VisibleInStore` en `CreateProduct.cs`, `UpdateProduct.cs`, `CatalogDtos.cs`, `ProductEndpoints.cs` |
| Proyección del listado | `product.Kind` / `product.SalesUnit` en `ProductRepository.SearchSummariesAsync` y `ListProductsHandler` |
| Pruebas de dominio | `tests/Modules/Catalog/Modules.Catalog.UnitTests/ProductStoreVisibilityTests.cs` |
| Pruebas de API | `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductKindApiTests.cs` (`SharedCatalogHost`, `ProductBodies`) |
| Evidencia | `ApiEvidence.WriteAsync(...)` con `HttpRequestMessage`, como `ProductExportDownloadTests` |
| Columna Sí/No del Excel | la columna «Estado» de `ClosedXmlProductExportBuilder` y `WritesOneRowPerVariantRepeatingTheProductAndLeavingTheDefaultVariantNameEmpty` |
| Exportación de punta a punta | `ExportFiltersByKindLikeTheList` en `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductExportApiTests.cs` |
| El escritor de sistema conserva lo del asesor | `Kind = product.Kind` y `visibleInStore: null` en `ExternalProductWriter.UpdateAsync`; pruebas en `tests/Modules/Catalog/Modules.Catalog.UnitTests/ExternalProductWriterTests.cs` |
| Campo nuevo del snapshot | `Kind` / `SalesUnit` de `WmsVariantSnapshot` (`WmsPorts.cs`) y su paso en `WmsCatalogReader` |
| Razón nueva del filtro | `SkipReason.Service` y `AServiceLineByTheCatalogKindIsSkippedWhenTheEventHasNoKind` en `tests/Modules/Wms/Modules.Wms.UnitTests/Inventory/InventoryLineFilterTests.cs` |
| Lector del catálogo para WMS | `AnInactiveProductGivesIsActiveFalse` en `tests/Bootstrapper/Bootstrapper.UnitTests/WmsCatalogReaderTests.cs` (`VariantWorld`) |
| Punta a punta del inventario básico | `AServiceLineMovesNothing`, `APosSaleTakesOutAndVoidReturns` y `AReservedLineIsShippedEvenIfTheFilterWouldNowSkipIt` en `tests/Modules/Wms/Modules.Wms.IntegrationTests/BasicInventoryEndToEndTests.cs` (`CreateVariantAsync` de `WmsApiHarness`) |

## 4. Reglas del repo que aplican

- **Regla dura (`CLAUDE.md`): el `Up` de una migración nunca borra ni pisa datos.** Este `Up` agrega una columna y escribe `false` sólo
  en esa columna nueva, para las filas `kind = 'Service'`: no hay `DELETE`, `TRUNCATE`, columna quitada ni conversión con pérdida, y el
  `UPDATE` no pisa ningún valor que existiera antes del `Up`. Igual se revisa antes del merge y se le informa al owner en el comentario
  de cierre. El `Down` hace `DropColumn` (permitido).
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (sin códigos de error, permisos ni rutas nuevas); la autoridad
  es el código; commits convencionales con `Session:` y `Co-Authored-By:`; nada de `main`, push ni `docs/estado.md` en la rama.
- `CLAUDE.md` § Convenciones del backend: BFF (el `false` del servicio viaja calculado, con nota en el DTO; el campo viaja siempre);
  doble capa de tenant y permiso sin cambios (`CatalogAuthorization.EnsureAuthorized`); ningún status armado a mano.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición (nunca `Set-Content`); rutas absolutas del worktree;
  `dotnet build` sin `| tail`; `Api.exe` corriendo bloquea las pruebas que referencian `src/Api`.
- `.claude/rules/quotations-pos-catalog.md`: «Un `bool` con default `true` en la base lleva `ValueGeneratedNever`»; «La variante por
  defecto lleva el id del producto» (las pruebas de WMS usan el id del producto como id de variante).
- `.claude/rules/build-y-despliegue.md`: toda migración es expand/contract (ésta es aditiva); se genera con el factory de diseño
  (`dotnet ef migrations add … --context CatalogDbContext -o Persistence/Migrations`), no con `--startup-project`.
- `.claude/rules/sql-entre-modulos.md`: `WmsCatalogReader` vive en Bootstrapper; el cambio es en `GetVariantsAsync` (agregado), y el SQL
  crudo de `SearchVariantsAsync` / `FindVariantsByCodesAsync` no lee la columna nueva. Ningún SQL crudo inserta en `catalog.products`
  (verificado), así que nadie depende de la columna por nombre.
- `.claude/rules/wms.md`: inventario básico (orden de bloqueos y filtro antes del ledger) sin cambios de flujo; se suma un bullet.
- `.claude/rules/pruebas-y-entorno-local.md` y `CLAUDE.md` § Verificación: integración filtrada por nombre mientras se itera, motor Kiri
  (`-e DOCKER_HOST=npipe://./pipe/kiri`), sin correr el gate (lo corre quien cierra la rama), nunca dos corridas de integración a la vez.
- `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.36.0/docs/atajos.md` y `docs/evidencia.md` del mismo plugin.

## 5. Archivos

| Archivo | Acción | Responsabilidad |
| --- | --- | --- |
| `src/Modules/Catalog/Modules.Catalog.Domain/Product.cs` | modificar | `TracksInventory` y su regla en el constructor, `Create` y `Update` |
| `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/CatalogDbContext.cs` | modificar | mapeo `tracks_inventory` con `HasDefaultValue(true).ValueGeneratedNever()` |
| `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/Migrations/<ts>_AddProductTracksInventory.cs` | crear | columna `NOT NULL DEFAULT true` y `false` para los servicios; `Down` la quita |
| `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/ProductRepository.cs` | modificar | proyectar `TracksInventory` en `SearchSummariesAsync` |
| `src/Modules/Catalog/Modules.Catalog.Application/IProductRepository.cs` | modificar | `ProductSummary.TracksInventory` |
| `src/Modules/Catalog/Modules.Catalog.Application/CatalogDtos.cs` | modificar | campo en `ProductDto`, `ProductResponse`, `ProductListItemDto`, `CreateProductRequest`, `UpdateProductRequest` y sus notas |
| `src/Modules/Catalog/Modules.Catalog.Application/CreateProduct.cs` | modificar | `CreateProductCommand.TracksInventory`, `?? true` al crear |
| `src/Modules/Catalog/Modules.Catalog.Application/UpdateProduct.cs` | modificar | `UpdateProductCommand.TracksInventory`, pasarlo a `Update` |
| `src/Modules/Catalog/Modules.Catalog.Application/ProductMapping.cs` | modificar | mapear al `ProductDto` |
| `src/Modules/Catalog/Modules.Catalog.Application/ListProducts.cs` | modificar | mapear al `ProductListItemDto` |
| `src/Modules/Catalog/Modules.Catalog.Application/ExternalProductWriter.cs` | modificar | `tracksInventory: null` explícito en `UpdateAsync` |
| `src/Modules/Catalog/Modules.Catalog.Application/IProductExportWorkbookBuilder.cs` | modificar | `ProductExportRow.TracksInventory = true` |
| `src/Modules/Catalog/Modules.Catalog.Application/ExportProducts.cs` | modificar | pasar `product.TracksInventory` a la fila |
| `src/Modules/Catalog/Modules.Catalog.Infrastructure/Excel/ClosedXmlProductExportBuilder.cs` | modificar | columna «Maneja inventario» (`Sí` / `No`) |
| `src/Modules/Catalog/Modules.Catalog.Api/ProductEndpoints.cs` | modificar | pasar el campo al comando y copiarlo en `ToResponse` |
| `src/Modules/Wms/Modules.Wms.Application/WmsPorts.cs` | modificar | `WmsVariantSnapshot.TracksInventory = true` |
| `src/Modules/Wms/Modules.Wms.Application/Inventory/InventoryLineFilter.cs` | modificar | `SkipReason.UntrackedProduct` y su comprobación |
| `src/Bootstrapper/WmsCatalogReader.cs` | modificar | llenar `TracksInventory` desde el producto |
| `tests/Modules/Catalog/Modules.Catalog.UnitTests/ProductTracksInventoryTests.cs` | crear | reglas de dominio (paso 1) |
| `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductTracksInventoryMigrationTests.cs` | crear | migración (paso 2) |
| `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductTracksInventoryApiTests.cs` | crear | contrato HTTP y evidencia (paso 3) |
| `tests/Modules/Catalog/Modules.Catalog.UnitTests/ExternalProductWriterTests.cs` | modificar | el escritor de sistema conserva y crea en `true` (paso 4) |
| `tests/Modules/Catalog/Modules.Catalog.UnitTests/ClosedXmlProductExportBuilderTests.cs` | modificar | columna nueva; índices existentes corridos una posición (paso 5) |
| `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductExportApiTests.cs` | modificar | prueba de punta a punta de la columna; índices existentes corridos (paso 5) |
| `tests/Modules/Wms/Modules.Wms.UnitTests/Inventory/InventoryLineFilterTests.cs` | modificar | razón nueva (paso 6) |
| `tests/Bootstrapper/Bootstrapper.UnitTests/WmsCatalogReaderTests.cs` | modificar | el snapshot trae el valor (paso 7) |
| `tests/Bootstrapper/Bootstrapper.UnitTests/CatalogVariantTestDoubles.cs` | modificar | `VariantWorld.Create(..., bool tracksInventory = true)` |
| `tests/Modules/Wms/Modules.Wms.IntegrationTests/WmsApiHarness.cs` | modificar | `CreateVariantAsync(..., bool? tracksInventory = null)` y `SetTracksInventoryAsync` |
| `tests/Modules/Wms/Modules.Wms.IntegrationTests/BasicInventoryEndToEndTests.cs` | modificar | punta a punta del inventario básico (paso 8) |
| `docs/glosario.md` | modificar | término **Maneja inventario** (`TracksInventory`) |
| `.claude/rules/wms.md` | modificar | bullet del inventario básico (paso 9) |

## 6. Pasos

Tres bloques, un implementador por bloque, en orden (B y C dependen de A). Cada paso: RED (la prueba falla por la razón esperada; si es
de compilación, la evidencia es la salida del build), GREEN y commit propio (`feat(catalog): …`, `feat(wms): …`, `test: …`,
`docs: …`). La integración se corre filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`); la clase completa, una vez al
final del bloque.

### Bloque A: Catalog (dominio, persistencia y contrato HTTP)

1. **Dominio.** Archivo nuevo `ProductTracksInventoryTests` (patrón de `ProductStoreVisibilityTests`). Pruebas:
   - `ANewProductTracksInventoryByDefault`: `Product.Create` sin opciones con `ProductDetails.Empty` → `TracksInventory == true`.
   - `AProductCanBeCreatedWithoutTrackingInventory`: `Create` con opciones vacías y `tracksInventory: false` → `false`.
   - `AServiceNeverTracksInventory`: `Create` con `Kind = Service` y `tracksInventory: true` → `false`, sin excepción.
   - `UpdateWithoutTheValueKeepsIt`: creado en `false`; `Update(..., tracksInventory: null)` → sigue `false` y `Version == 2`.
   - `UpdateChangesItInTheSameVersionBump`: creado en `true`; `Update(..., tracksInventory: false)` → `false` y `Version == 2` (una sola
     subida).
   - `TurningAProductIntoAServiceTurnsItOff`: físico en `true`; `Update` con `Kind = Service` y `tracksInventory: true` → `false`.
   - `AServiceTurnedIntoAProductWithoutTheValueTracksInventory`: servicio; `Update` con `Kind = Physical` y `tracksInventory: null` →
     `true`.
   - `AServiceTurnedIntoAProductKeepsAnExplicitFalse`: servicio; `Update` con `Kind = Physical` y `tracksInventory: false` → `false`.
   RED: compilación (el parámetro y la propiedad no existen). GREEN: § Diseño, Domain.
2. **Persistencia y migración.** Archivo nuevo `ProductTracksInventoryMigrationTests` (patrón `TaxRateTypeMigrationTests`, sufijo
   `_AddProductTracksInventory`):
   - `ExistingProductsTrackInventoryAndServicesDoNot`: migra hasta la anterior, inserta por SQL un producto `kind = 'Physical'` y otro
     `kind = 'Service'` (sólo las columnas `NOT NULL` sin default del esquema de esa migración, con ids `01900000-…` de prueba), migra
     al final; afirma `tracks_inventory` `true` y `false`.
   - `ARowInsertedWithoutTheColumnTracksInventory`: con el esquema al día, un `INSERT` que omite `tracks_inventory` (lo que hace un
     pod viejo) queda en `true`.
   RED: la migración no existe (`Single` no encuentra el sufijo). GREEN: mapeo en `CatalogDbContext` y migración generada con el comando
   de § Diseño; revisar a mano que el `Up` tenga sólo `AddColumn` y el `UPDATE … WHERE kind = 'Service'`.
3. **Contrato HTTP.** Archivo nuevo `ProductTracksInventoryApiTests` (patrón `ProductKindApiTests`, `SharedCatalogHost`,
   `ProductBodies`). Cada evidencia se escribe con `ApiEvidence.WriteAsync("<nombre>.json", request, body, response)` sobre un
   `HttpRequestMessage`, con datos de seed (nombres y códigos inventados como `Vela`, `V-1`):
   - `CreateWithoutTheFieldTracksInventory`: `POST` de `ProductBodies.Create` → `201` con `tracksInventory: true` (criterio b).
   - `CreateWithoutTrackingRoundTripsToTheDetail`: `POST` con `tracksInventory = false` → `201` con `false` (evidencia
     **`Catalogo_producto_crear_sin_inventario_201.json`**); `GET` del detalle en otra petición → `false` (evidencia
     **`Catalogo_producto_detalle_maneja_inventario_200.json`**). Es también la prueba del `ValueGeneratedNever`: sin él la base guarda
     `true` y el `GET` lo muestra.
   - `UpdateWithoutTheFieldKeepsItAndWithTheFieldChangesIt`: producto en `false`; `PUT` con `ProductBodies.Update` (sin el campo) →
     `200` con `false` (evidencia **`Catalogo_producto_put_sin_campo_conserva_200.json`**); `PUT` con `tracksInventory = true` → `true`.
   - `AServiceAlwaysAnswersFalse`: `POST` de un servicio con `tracksInventory = true` → `201` con `false` (evidencia
     **`Catalogo_servicio_nunca_maneja_inventario_201.json`**); un físico en `true` pasado a `Service` por `PUT` con
     `tracksInventory = true` → `200` con `false` (criterio c).
   - `ListCarriesTracksInventory`: un producto en `true` y otro en `false`; `GET /products` → cada fila con su valor (evidencia
     **`Catalogo_productos_lista_maneja_inventario_200.json`**).
   - `ManagingWithoutPermissionIsStillForbidden`: cliente sólo con `catalog.product.read` → `POST` con `tracksInventory` responde `403`
     (criterio e: mismas políticas).
   RED: las afirmaciones del campo fallan (el JSON no lo trae; `ProductResponse` no compila con la propiedad). GREEN: comandos,
   requests, DTOs, `ProductSummary`, proyección del repositorio, mapeos y endpoints (§ Diseño, Application y Api).
4. **Escritores de sistema.** En `ExternalProductWriterTests`: `CreateTracksInventory` (un borrador de Shopify o de Compras crea el
   producto en `true`) y `AnUpdateFromTheStoreKeepsTracksInventory` (producto en `false`, `UpdateAsync` con un borrador que cambia el
   precio → sigue en `false`). RED: compilación del arreglo de la prueba (el producto en `false` necesita el parámetro de `Create`) o,
   si el bloque A ya lo trae, la prueba pasa sin el cambio: en ese caso se deja como regresión y el cambio del paso es sólo el
   `tracksInventory: null` explícito con su comentario (sin código nuevo que necesite RED; se dice así en el commit).

### Bloque B: Exportación por Excel

5. **Columna «Maneja inventario».**
   - En `ClosedXmlProductExportBuilderTests`, `WritesWhetherEachRowTracksInventory`: dos `ProductExportRow`, una con
     `TracksInventory: true` y otra con `false`; afirma el encabezado `"Maneja inventario"` en la columna 8 y `Sí` / `No` en las filas.
     Las dos pruebas existentes corren sus índices de precio y escala una posición y suman el encabezado a la lista esperada (sólo
     para seguir pasando).
   - En `ProductExportApiTests`, `ExportWritesWhetherTheProductTracksInventory`: crea por la API un producto en `true` y otro en `false`
     (`tracksInventory` en el cuerpo), exporta y lee el libro capturado: columna 8 `Sí` y `No` en la fila de cada código. Las pruebas
     existentes del archivo corren sus índices una posición.
   RED: el encabezado no existe. GREEN: `ProductExportRow.TracksInventory`, `ExportProductsHandler.ToRows` y el builder.
   Criterio (f): la exportación lleva la columna; la importación no aplica (§ Desviaciones 1).

### Bloque C: WMS (inventario básico) y documentación

6. **Filtro.** En `InventoryLineFilterTests` (el ayudante `Snapshot` suma `bool tracksInventory = true`):
   - `AnUntrackedProductLineIsSkipped`: línea sin tipo y snapshot `TracksInventory: false` → `Movable` vacío y razón
     `SkipReason.UntrackedProduct`.
   - `TheCatalogDecidesEvenWhenTheEventSaysPhysical`: línea con `ProductKind.Physical` y snapshot en `false` → `UntrackedProduct` (r3).
   - `AServiceIsReportedAsServiceEvenIfUntracked`: línea `Service` y snapshot en `false` → `Service` (orden de razones).
   - `AnUntrackedLotTrackedVariantIsReportedAsUntracked`: snapshot en `false` y perfil `Lot` → `UntrackedProduct`.
   RED: compilación (`SkipReason.UntrackedProduct` y el parámetro del snapshot no existen). GREEN: `WmsVariantSnapshot.TracksInventory`,
   el valor del enum y la comprobación del filtro.
7. **Lector del catálogo.** `VariantWorld.Create` suma `bool tracksInventory = true` (lo pasa a `Product.Create`). En
   `WmsCatalogReaderTests`: `AProductThatDoesNotTrackInventoryGivesTracksInventoryFalse` (mundo con `tracksInventory: false` →
   `variant.TracksInventory == false`) y, en `AVariantWithOptionsGivesItsDisplayNameCodeBarcodeAndPackagings`, sumar
   `Assert.True(variant.TracksInventory)`. RED: la prueba nueva falla (el lector deja el default `true`). GREEN: el argumento en
   `WmsCatalogReader.GetVariantsAsync`.
8. **Punta a punta.** `WmsApiHarness.CreateVariantAsync` suma `bool? tracksInventory = null` (va en el cuerpo sólo si no es `null`) y
   se agrega `SetTracksInventoryAsync(QepApiFactory factory, Guid productId, bool tracksInventory, string tenantId = TenantId)`: `GET`
   del detalle y `PUT` con `expectedVersion`, `name`, `salesUnit`, la variante (`id`, `code`, sin `pricing`) y `tracksInventory`;
   afirma `200`. En `BasicInventoryEndToEndTests`:
   - `AnUntrackedProductMovesNothingInPurchasesOrdersOrPos`: variante con `tracksInventory: false`; compra recibida de 5, pedido
     `created` + `prepared` de 2 (`origin: "Manual"`) y venta POS de 1; afirma `OnHand == 0`, cero filas en `wms.stock_movements`,
     reservas del pedido vacías y estados `Received`, `TakenOutByPrepare` y `Shipped` (criterio d).
   - `TurningTrackingOffKeepsTheBalanceAndAVoidStillReturns`: compra de 10 y venta POS de 4 → `OnHand == 6`; `SetTracksInventoryAsync(…,
     false)`; afirma `OnHand == 6` (r1); otra compra de 5 → sigue `6`; anular la venta (`PosVoidedAsync`) → `10` (r2).
   - `AReservationMadeBeforeTurningTrackingOffIsStillTakenOut`: pedido `created` de 2 → `Open:2`; apagar; `prepared` →
     `OnHand == -2` y `Consumed:2` (r2, r3: el valor de hoy no re-filtra lo reservado).
   RED: las dos primeras fallan (las líneas se mueven). La tercera puede pasar ya en RED (el flujo de hoy no re-filtra): se deja como
   regresión de r2 y se dice en el commit. GREEN: lo de los pasos 6 y 7, sin código nuevo.
9. **Documentación.** `docs/glosario.md`: «**Maneja inventario** (`TracksInventory`): si las compras, los pedidos y el POS mueven el
   stock de un producto. Un servicio nunca maneja inventario.» `.claude/rules/wms.md`, en la zona del inventario básico: «`SkipReason
   .UntrackedProduct` sale de `WmsVariantSnapshot.TracksInventory`, que se lee del catálogo al aplicar el evento (no viaja en la línea
   como `productKind`); como toda razón del filtro, actúa al entrar las líneas (reservar, reemplazar la reserva, recibir, vender) y no en
   el descuento ni en la reversa. Recepción WMS y pedido de salida no lo miran.» Commit `docs:` aparte.

Cobertura: (a) pasos 1, 3; (b) pasos 1, 2, 3; (c) pasos 1, 2, 3; (d) pasos 6, 7, 8; (e) paso 3; (f) paso 5 (exportación; importación no
aplica); r1 y r2 paso 8; r3 pasos 6 y 8; r4 por no tocar recepción ni salida (§ Diseño).

Evidencia esperada en `TestResults/evidencia/` del worktree, toda del paso 3 (`ProductTracksInventoryApiTests`), contrato de
`docs/evidencia.md` del plugin (`{ prueba, peticion, respuesta }`, vía `ApiEvidence`):

| Archivo | Prueba |
| --- | --- |
| `Catalogo_producto_crear_sin_inventario_201.json` | `CreateWithoutTrackingRoundTripsToTheDetail` |
| `Catalogo_producto_detalle_maneja_inventario_200.json` | `CreateWithoutTrackingRoundTripsToTheDetail` |
| `Catalogo_producto_put_sin_campo_conserva_200.json` | `UpdateWithoutTheFieldKeepsItAndWithTheFieldChangesIt` |
| `Catalogo_servicio_nunca_maneja_inventario_201.json` | `AServiceAlwaysAnswersFalse` |
| `Catalogo_productos_lista_maneja_inventario_200.json` | `ListCarriesTracksInventory` |

## 7. Atajos prohibidos

- Evidencia tomada a mano (un `curl` o una captura del agente): sólo la que dejan las pruebas por `ApiEvidence`.
- Datos reales en una captura o un `.json`: sólo datos de seed.
- Poner el campo en `ProductDetails` o volver `Apply` condicional para conservarlo.
- `HasDefaultValue(true)` sin `ValueGeneratedNever()` (el `false` del `POST` se pierde en silencio).
- Enmascarar el servicio al leer (`Kind == Service ? false : …` en mapeos o proyecciones) en vez de normalizar en el agregado.
- Un `UPDATE` en el `Up` que toque algo más que la columna nueva de los servicios, o cualquier `DELETE` en el `Up`.
- Un 422 o un código de error nuevo para el servicio que manda `true`.
- Leer el valor en Quotations, POS o Compras, o agregarlo a los eventos de inventario: el WMS lo lee del catálogo.
- Re-filtrar en `TakeOutAsync` o `CompensateAsync`, o tocar saldos o movimientos al apagar.
- Filtrar también en `OutboundAutoRelease`, `ReceivingCountRules` o ajustes (r4).
- Afirmar el estado de WMS mirando `document_stock_states.skipped_line_ids` cuando el saldo y los movimientos ya lo muestran; afirmar la
  columna `tracks_inventory` por SQL en las pruebas de API (el `GET` es la interfaz).
- Pruebas acopladas (contar llamadas a `IWmsCatalogReader`, simular `Product`); el filtro se prueba por su entrada y salida.
- Correr el gate o la clase completa en cada iteración.

## 8. Lo que queda al criterio del implementador

- El texto de los `<summary>` y comentarios, y el nombre de la variable local de `Update` (`previousKind` u otro equivalente).
- Si la regla de `Create` y `Update` se expresa con un ayudante privado estático del agregado o en línea, siempre que viva en `Product`.
- Las columnas exactas del `INSERT` de la prueba de migración (las que el esquema anterior exija).
- Cómo arma `SetTracksInventoryAsync` el cuerpo del `PUT` (anónimo o tipado), siempre por la API pública.
- Si `ManagingWithoutPermissionIsStillForbidden` usa el cliente sin `catalog.product.manage` de otra prueba del módulo.
- El orden de los asserts y de los commits dentro de cada bloque.
