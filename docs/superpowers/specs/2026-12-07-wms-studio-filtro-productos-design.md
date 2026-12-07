# WMS Studio: variantes con existencias paginadas y filtro de ubicaciones por varias variantes

Tarjeta: <https://trello.com/c/UCJnsFz9> (`[backend]`). La espera la tarjeta `[frontend]` <https://trello.com/c/uHLopjFb>, cuyo spec
es `qep-frontend/docs/superpowers/specs/2026-12-07-wms-studio-product-multiselect-design.md` (en `develop`, merge `c478c23b`).
Rama: `feature/wms-studio-filtro-productos`.

Pedido literal de la tarjeta:

> El filtro «Producto» de Warehouse Studio pinta un chip por variante, armado con una sola página de 200 filas de GET /stock. Hay
> clientes con más de mil productos: no sirve y se pierden productos sin aviso. Se reemplaza por una lista de selección múltiple
> paginada en el servidor, sólo con productos que tienen existencias en la bodega (owner, 2026-12-07).

## 1. Qué y por qué

El frontend necesita dos cosas del backend: una lista paginada y con búsqueda de las variantes que hay en el plano de una bodega, y que
`GET …/layout/bins` resalte las ubicaciones que tengan **cualquiera** de varias variantes marcadas. Verificado en el código: hoy
`LayoutEndpoints.ListBinsAsync` recibe `Guid? variantId` y `LayoutBinProjector.Filter` compara con `leaf.VariantIds`; `GET /wms/variants`
(`SearchWmsVariantsHandler`) pagina, pero recorre todo el catálogo y sólo variantes activas.

Prototipo: no aplica: la tarjeta no la trae.
Necesidad: no aplica: la tarjeta no la trae.

Criterios de aceptación:

1. Existe `GET /api/v1/tenants/{tenantId}/wms/warehouses/{warehouseId}/layout/products`, con permiso `wms.stock.read`. Sin el permiso,
   403. Una bodega ajena o inexistente es 403 `authorization.denied`, nunca 404, como `layout/bins`.
2. Query: `search` (opcional, recortado, vacío es «todas»), `page` y `pageSize`, normalizados con `WmsPaging` (`page < 1` → 1;
   `pageSize < 1` → 50; `> 200` → 200). `search` busca, sin distinguir mayúsculas, por contenido en el nombre del producto y en el código
   de la variante, y por código de barras **exacto**: la misma búsqueda de `GET /wms/variants`.
3. Respuesta: `{ items: [{ variantId, productName, variantName, code, barcode }], page, pageSize, totalCount }`; `barcode` puede ser
   `null`; `totalCount` cuenta todas las variantes que coinciden, no sólo la página.
4. Orden: nombre del producto, luego el orden de la variante dentro de su producto en el catálogo (`position`) y luego el id. **Desviación
   registrada** frente a «nombre del producto, nombre de variante, código» de la tarjeta: ver §2, «Orden».
5. Una variante aparece **si y sólo si** alguna hoja dibujable del plano la tiene (la misma regla de `leaf.VariantIds`: ubicación `Bin` o
   `Dock` no virtual, con elemento propio o de un ancestro, y saldo `on_hand <> 0`), una sola vez aunque esté en varias ubicaciones, y
   aunque la variante o su producto estén inactivos.
6. `search` de más de 100 caracteres es 422 `validation.failed` con la clave `Search` en `errors`.
7. `GET …/layout/bins` acepta `variantId` repetido (`?variantId=a&variantId=b`), como `zoneId`: coincide la ubicación que tenga
   cualquiera; los demás filtros siguen sumando (Y).
8. Más de 100 valores de `variantId` es 422 `validation.failed` con la clave `VariantId`.
9. Lo que no cambia: una sola `variantId` sigue funcionando igual; la forma de la respuesta de `layout/bins` y sus totales (de toda la
   bodega, sin filtros); `GET /wms/variants` y `GET /variant-profiles/list` responden lo mismo que hoy.

Cambios de contrato (no piden aprobación, regla del 2026-12-06; se repiten en el comentario de cierre):

- Ruta nueva `GET …/layout/products` (criterios 1 a 6).
- `variantId` de `GET …/layout/bins` pasa de un valor a lista (criterios 7 y 8); compatible hacia atrás.
- Orden de `layout/products` distinto del propuesto en la tarjeta (criterio 4).
- El permiso de `layout/products` es `wms.stock.read` y no `wms.document.read` como las otras lecturas del plano: lo pide la tarjeta y
  tiene sentido, porque la lista revela qué hay en la bodega (lo mismo que `GET /stock`).

## 2. Diseño

| Pieza | Capa / módulo | Patrón del repo |
| ----- | ------------- | --------------- |
| `LayoutEndpoints`: `MapGet("/products", ListProductsAsync)` y `variantId` como `[FromQuery] Guid[]?` | `Modules.Wms.Api` | Minimal API de grupo, `RequireAuthorization` + `Produces`/`ProducesProblem`; listas con la clave repetida (comentario de `ListBinsAsync`) |
| `ListLayoutProductsQuery`, `ListLayoutProductsValidator`, `ListLayoutProductsHandler`, `LayoutProductDto`, `LayoutProductPageDto` | `Modules.Wms.Application` (`Warehousing/Layout/`) | CQ propio (`IQuery`/`IQueryHandler`), validador de FluentValidation (texto libre → 422 con el campo), aislamiento doble (`WmsAuthorization.EnsureAsync` con `warehouseId` + `WmsWarehouseFilter.EnsureOwnedAsync`) |
| `LayoutBinProjector.VariantsOf(leaves)` | `Modules.Wms.Application` | El proyector en memoria es la única fuente de «qué hay en el plano» (regla `wms.md`, `OperatingProfileLayoutSummarizer` desde `LayoutBinProjector`) |
| `LayoutBinFilter.VariantIds`, `ListLayoutBinsQuery.VariantIds`, regla de tope en `ListLayoutBinsValidator` | `Modules.Wms.Application` | Conjunto vacío = sin filtro; O dentro del conjunto, Y entre filtros; `RuleFor` sobre la lista entera con `OverridePropertyName` en singular |
| `IWmsCatalogReader.SearchVariantsAsync` con un parámetro `onlyVariantIds` | Puerto en `Modules.Wms.Application` (`WmsPorts.cs`), adaptador en `Bootstrapper` (`WmsCatalogReader`) | Puerto de lectura Catalog → Wms; SQL crudo acotado por tenant en el composition root (`sql-entre-modulos.md`) |
| Registro del handler | `Bootstrapper` (`QepServiceCollectionExtensions`) | `AddScoped<IQueryHandler<…>, …>` a mano; el validador entra solo con `AddValidatorsFromAssemblyContaining` |

Flujo de `ListLayoutProductsHandler.HandleAsync`:

1. `authorization.EnsureAsync(executionContext, query.TenantId, WmsPermissions.StockRead, warehouseId: query.WarehouseId, ct: …)`.
2. `validator.ValidateAndThrowAsync(query, …)`.
3. `WmsWarehouseFilter.EnsureOwnedAsync(warehouses, …)` (403, nunca 404).
4. `LayoutLeaves.LoadAsync(store, …)` (las mismas tres consultas de `layout/bins`) y `LayoutBinProjector.VariantsOf(view.Leaves)`.
5. Sin variantes: página vacía con `totalCount = 0` y **sin** llamar a Catalog.
6. `catalog.SearchVariantsAsync(tenantId, search, activeOnly: false, onlyVariantIds: ids, page, pageSize, ct)` y mapeo de cada
   `WmsVariantSnapshot` a `LayoutProductDto(VariantId, ProductName, VariantName, Code, Barcode)`.

El adaptador agrega a las dos consultas de `SearchVariantsAsync` (conteo e ids) la condición
`AND (NOT {restrict} OR v.id = ANY({onlyVariantIds}))`, con `restrict = onlyVariantIds is not null` y un `Guid[]` vacío cuando no hay
restricción (mismo truco que `hasSearch`/`pattern`). Los dos llamadores de hoy pasan `null` y responden lo mismo.

**Orden.** El nombre de una variante (`WmsVariantSnapshot.VariantName`) no es una columna: lo arma `CatalogVariantReads.DisplayNameOf`
con los valores de opción, en memoria. Ordenar por él obliga a cargar los agregados de **todas** las variantes de la bodega en cada
página (más de mil, el caso que motiva la tarjeta) y a buscar en memoria, duplicando el SQL. Se queda el orden de `/wms/variants`
(`p.name, v.position, v.id`), que dentro de un producto es el orden del catálogo (S, M, L y no L, M, S). Es una desviación del contrato
propuesto; se registra en el cierre y en la tarjeta `[frontend]`, que sólo pinta la lista en el orden recibido.

Alternativas descartadas:

- **SQL que cruce `wms.stock_balances` con `catalog.*` en una consulta** (el camino corto): duplica en SQL la regla de «hoja dibujable»
  (elemento propio o de un ancestro, que hoy se resuelve recorriendo el árbol en memoria) y puede divergir de `layout/bins?variantId=`.
- **Cargar todos los snapshots y buscar, ordenar y paginar en memoria**: duplica la búsqueda de `WmsCatalogReader` y carga más de mil
  agregados por página.
- **Un método nuevo en `IWmsCatalogReader` con su propio SQL**: copia la consulta de búsqueda con un cambio menor en vez de parametrizarla.
- **Paginar `GET /stock` o reusar `GET /wms/variants`**: el primero devuelve saldos, no variantes; el segundo es todo el catálogo y sólo
  activas (descartadas también en el spec del frontend).
- **Una sola variante por llamada desde el frontend**: N llamadas a `layout/bins` y unión en el navegador; la tarjeta pide la lista.

## 3. Código a imitar

| Pieza nueva | Archivo que hace lo mismo |
| ----------- | ------------------------- |
| Ruta `GET /products` en el grupo del plano | `src/Modules/Wms/Modules.Wms.Api/LayoutEndpoints.cs` (`ListBinsAsync`) y `src/Modules/Wms/Modules.Wms.Api/VariantProfileEndpoints.cs` (`search`, `page ?? 1`, `pageSize ?? WmsPaging.DefaultPageSize`) |
| Query, validador y DTO de página | `src/Modules/Wms/Modules.Wms.Application/Warehousing/SearchWmsVariants.cs` (`SearchWmsVariantsValidator.SearchMaxLength`, `WmsVariantPageDto`) |
| Handler con bodega y plano | `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/LayoutQueries.cs` (`ListLayoutBinsHandler`) |
| `VariantsOf` y el filtro por lista | `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/LayoutBinProjector.cs` (`Filter` con `ZoneIds.Any(...)`) |
| Tope de cantidad en una lista | `src/Modules/Automations/Modules.Automations.Application/Chatbots.cs` (`.Must(ids => ids.Count <= ChatbotLimits.MaxConnections)`) con la clave en singular de `ListLayoutBinsValidator` |
| Restricción por ids en SQL crudo | `src/Bootstrapper/WmsCatalogReader.cs` (`FindVariantsByCodesAsync`, `= ANY({upperCodes})`) |
| Pruebas unitarias del proyector y del validador | `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/LayoutBinProjectorTests.cs`, `…/ListLayoutBinsValidatorTests.cs` |
| Pruebas HTTP del plano | `tests/Modules/Wms/Modules.Wms.IntegrationTests/WarehouseLayoutApiTests.cs` (`LayoutTestSupport.ArrangePlanAsync`, `StockAsync`) |
| Pruebas HTTP de búsqueda e inactivas | `tests/Modules/Wms/Modules.Wms.IntegrationTests/VariantSearchApiTests.cs` (`UPDATE catalog.products SET is_active = false`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: backend for frontend (el motivo de la forma va en el DTO), aislamiento de tenant en doble capa
  con 403 y nunca 404, validador de FluentValidation para texto libre con la clave del campo, mapeo central de errores en
  `src/Api/ApiExceptionHandler.cs` (nada de status a mano).
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; commits con `Session:` y `Co-Authored-By:`; editar `.cs` con la
  herramienta de edición, nunca con `Set-Content`.
- `CLAUDE.md` § Verificación y § Ejecución de planes: integración filtrada por nombre mientras se itera; el implementador no corre el gate.
- `.claude/rules/wms.md`: «El `layout` del perfil operativo lo arma sólo `OperatingProfileLayoutSummarizer`, desde `LayoutBinProjector`»
  (estar en el plano es `IsDrawableLeaf` más un elemento propio o de un ancestro); la lista de productos sale del mismo proyector.
- `.claude/rules/sql-entre-modulos.md`: `WmsCatalogReader.SearchVariantsAsync` lee `catalog.product_variants` y `catalog.products` por
  nombre de columna, con ILIKE escapado y los dos `tenant_id` filtrados; se agrega `v.id` a esa lista.
- `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.23.0/docs/atajos.md`: la lista base de atajos (§7).

## 5. Archivos

Modificar:

- `src/Modules/Wms/Modules.Wms.Api/LayoutEndpoints.cs`: ruta `/products` con `wms.stock.read`; `variantId` de `/bins` como lista.
- `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/LayoutQueries.cs`: `ListLayoutBinsQuery.VariantIds`, tope en
  `ListLayoutBinsValidator`, el handler pasa la lista al filtro.
- `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/LayoutBinProjector.cs`: `LayoutBinFilter.VariantIds` (reemplaza
  `VariantId`), condición O en `Filter` y `VariantsOf`.
- `src/Modules/Wms/Modules.Wms.Application/WmsPorts.cs`: parámetro `onlyVariantIds` en `IWmsCatalogReader.SearchVariantsAsync`.
- `src/Modules/Wms/Modules.Wms.Application/Warehousing/SearchWmsVariants.cs`: pasa `onlyVariantIds: null`.
- `src/Modules/Wms/Modules.Wms.Application/Warehousing/ListVariantProfiles.cs`: pasa `onlyVariantIds: null`.
- `src/Bootstrapper/WmsCatalogReader.cs`: la condición `v.id = ANY(...)` en el conteo y en los ids.
- `src/Bootstrapper/QepServiceCollectionExtensions.cs`: registra `ListLayoutProductsHandler` junto a los otros handlers del plano.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Tasks/TaskWorld.Reads.cs`, `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/IntelligenceAiWorld.cs`,
  `tests/Modules/Wms/Modules.Wms.IntegrationTests/InventoryLedgerPostingTests.cs`: los dobles de `IWmsCatalogReader` con la firma nueva
  (el de `TaskWorld` registra también `onlyVariantIds`).
- `tests/Modules/Wms/Modules.Wms.UnitTests/VariantSearchTests.cs`: afirma que `/wms/variants` y el listado de perfiles pasan `null`.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/LayoutBinProjectorTests.cs`: filtro por varias variantes y `VariantsOf`.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/ListLayoutBinsValidatorTests.cs`: tope de 100 y `Query(...)` con la lista.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/WarehouseLayoutApiTests.cs`: `variantId` repetido y el 422 de `VariantId`.
- `.claude/rules/wms.md`: una línea: `layout/products` y `layout/bins?variantId=` comparten la regla por `LayoutBinProjector`.
- `.claude/rules/sql-entre-modulos.md`: `v.id` en la lista de columnas que lee `SearchVariantsAsync`.

Crear:

- `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/ListLayoutProducts.cs`: query, validador, DTO y handler de la lista.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/ListLayoutProductsValidatorTests.cs`: la clave `Search` y el tope de 100.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/WarehouseLayoutProductsApiTests.cs`: la ruta nueva por HTTP contra el catálogo real.

## 6. Pasos

Dos bloques, un implementador cada uno; cada paso es un commit. Integración filtrada por nombre de prueba mientras se itera; la clase
completa una vez al final de cada bloque.

### Bloque A: `layout/bins` con varias variantes (criterios 7, 8 y 9)

**A1. Filtro O por varias variantes.**
- RED (unitaria, falla de compilación: no existe `VariantIds`): en `LayoutBinProjectorTests`,
  `TheVariantFilterMatchesABinHoldingAnyOfTheVariantsAndStillAddsUpWithTheOtherFilters`: v1 en el bin A (rol `Storage`), v2 en el bin B
  (rol `Picking`), v3 en ninguna. Afirma que `VariantIds = [v1, v2]` da A y B; `[v3]` no da nada; `[v1, v2]` con `Roles = [Picking]` da
  sólo B; `VariantIds = []` no filtra. Cambia la prueba existente (línea ~479) de `VariantId = variant` a `VariantIds = [variant]`.
- GREEN: `LayoutBinFilter.VariantIds { get; init; } = []` en lugar de `VariantId`, y en `Filter`
  `(filter.VariantIds.Count == 0 || filter.VariantIds.Any(leaf.VariantIds.Contains))`.

**A2. Query, validador y ruta.**
- RED (unitaria, compilación): en `ListLayoutBinsValidatorTests`, `AHundredVariantsAreValidAndOneMoreIsAnErrorOnVariantId`: 100 ids
  válidos; 101 da un error cuya `PropertyName` es `"VariantId"`. El helper `Query(...)` gana `IReadOnlyList<Guid>? variantIds = null`.
- GREEN: `ListLayoutBinsQuery(…, IReadOnlyList<Guid> VariantIds, …)` en lugar de `Guid? VariantId`; en el validador
  `public const int MaxVariantIds = 100;` y
  `RuleFor(query => query.VariantIds).Must(ids => ids.Count <= MaxVariantIds).OverridePropertyName("VariantId").WithMessage(…)`;
  el handler pasa `VariantIds = query.VariantIds`; el endpoint recibe `[FromQuery] Guid[]? variantId` y pasa `variantId ?? []`.
- RED → GREEN de integración (en `WarehouseLayoutApiTests`, corre en GREEN):
  - `RepeatedVariantIdsKeepTheBinsHoldingAnyAndAddUpWithTheOtherFilters`: v1 en `Bin1A`, v2 en `Bin1B`, v3 en `Bin2A`;
    `?variantId=v1&variantId=v2` da `Bin1A` y `Bin1B`; sumando `&level=2` no da nada; `totals.all` es el mismo que sin filtros.
  - `MoreThanAHundredVariantIdsIs422OnVariantId`: 101 `variantId` dan 422 `validation.failed` con `errors.VariantId`; 100 dan 200.
  - `TheVariantFilterKeepsOnlyTheBinsHoldingIt` (existente, sin cambios) sigue en verde: una sola `variantId` (criterio 9).

### Bloque B: `layout/products` (criterios 1 a 6 y 9)

**B1. Las variantes del plano.**
- RED (unitaria, compilación): en `LayoutBinProjectorTests`, `VariantsOfAreTheDistinctVariantsOfTheDrawableLeaves`: v1 en dos bins con
  elemento, v2 en un bin con elemento, v3 en un bin **sin** elemento propio ni de ancestro, v4 en una ubicación virtual. Afirma que
  `VariantsOf(Project(...))` es exactamente `{v1, v2}`, sin repetidos.
- GREEN: `internal static IReadOnlyList<Guid> VariantsOf(IEnumerable<LayoutLeaf> leaves)`:
  `[.. leaves.SelectMany(leaf => leaf.VariantIds).Distinct()]`.

**B2. El puerto restringe por ids.**
- RED (compilación): en `VariantSearchTests`, `SearchAndTheProfilesListDoNotRestrictTheVariants`: `SearchWmsVariantsHandler` y
  `ListVariantProfilesHandler` llaman al catálogo con `onlyVariantIds` nulo (el `FakeCatalog` de `TaskWorld` lo registra en
  `CatalogSearches`). Ajusta las afirmaciones existentes sobre la tupla.
- GREEN: firma
  `Task<WmsVariantPage> SearchVariantsAsync(Guid tenantId, string? search, bool activeOnly, IReadOnlyCollection<Guid>? onlyVariantIds, int page, int pageSize, CancellationToken ct)`;
  los dos handlers pasan `null`; los cuatro dobles con la firma nueva; en `WmsCatalogReader` las dos consultas suman
  `AND (NOT {restrict} OR v.id = ANY({ids}))` con `var restrict = onlyVariantIds is not null;` y
  `var ids = onlyVariantIds?.ToArray() ?? [];`. Comentario en el adaptador con el motivo.
- Verificación: `VariantSearchApiTests` (clase completa, al final del bloque) sigue en verde: `/wms/variants` no cambia (criterio 9).

**B3. Validador de la búsqueda.**
- RED (compilación): `ListLayoutProductsValidatorTests`: `ASearchOfAHundredCharactersIsValidAndOneMoreIsAnErrorOnSearch` (la
  `PropertyName` es `"Search"`) y `NoSearchIsValid`.
- GREEN: en `ListLayoutProducts.cs`,
  `public sealed record ListLayoutProductsQuery(Guid TenantId, Guid WarehouseId, string? Search, int Page, int PageSize) : IQuery<LayoutProductPageDto>;`
  y `ListLayoutProductsValidator` con `RuleFor(query => query.Search).MaximumLength(SearchWmsVariantsValidator.SearchMaxLength)`.

**B4. Handler, DTO, ruta y registro.**
- GREEN de código:
  `public sealed record LayoutProductDto(Guid VariantId, string ProductName, string VariantName, string Code, string? Barcode);`
  `public sealed record LayoutProductPageDto(IReadOnlyList<LayoutProductDto> Items, int Page, int PageSize, int TotalCount);`
  (comentario BFF en el DTO: la lista sólo trae lo que el plano puede resaltar, para que marcar una variante siempre pinte algo);
  `ListLayoutProductsHandler(IExecutionContext, WmsAuthorization, IWarehouseRepository, IWarehouseLayoutReadStore, IWmsCatalogReader, IValidator<ListLayoutProductsQuery>)`
  con el flujo de §2; `layout.MapGet("/products", ListProductsAsync).RequireAuthorization(WmsPermissions.StockRead).Produces<LayoutProductPageDto>().ProducesProblem(403).ProducesProblem(422)`;
  `ListProductsAsync(Guid tenantId, Guid warehouseId, string? search, int? page, int? pageSize, IRequestDispatcher, CancellationToken)`
  con `page ?? 1` y `pageSize ?? WmsPaging.DefaultPageSize`; registro en `QepServiceCollectionExtensions` junto a `ListLayoutBinsHandler`.
- RED primero (la clase nueva `WarehouseLayoutProductsApiTests` compila contra la URL y falla con 404 antes de la ruta; la evidencia del
  RED es esa corrida filtrada) y GREEN después, caso por caso:
  - `OnlyTheVariantsOfTheDrawableBinsAreListedOnceInCatalogOrder` (criterios 3, 4, 5): v1 («Camiseta», con barcode) en `Bin1A` y
    `Bin1B`, v2 («Arroz», sin barcode) en `Bin2A`, v3 en un bin creado sin elemento, v4 sin existencias. Afirma
    `items = [v2, v1]`, `totalCount = 2`, los cinco campos de cada ítem y `barcode` nulo en v2.
  - `AnInactiveVariantOrProductWithStockIsStillListed` (criterio 5): con `UPDATE catalog.product_variants SET is_active = false` y
    `UPDATE catalog.products SET is_active = false`, las dos siguen en la lista.
  - `AVariantWhoseStockLeftTheWarehouseIsNoLongerListed` (criterio 5, el «sólo si»): se saca todo su saldo del bin y deja de aparecer.
  - `TheSearchFindsByProductNameCodeAndExactBarcodeOnlyAmongTheWarehouseVariants` (criterio 2): por parte del nombre, por parte del código
    y por barcode completo encuentra la variante; parte del barcode no; una variante del catálogo que coincide pero no está en la bodega
    no aparece.
  - `ThePageSplitsTheListAndTheTotalCountsEveryMatch` (criterio 2): `pageSize=1&page=2` trae la segunda, `page`/`pageSize` del cuerpo
    son 2 y 1, `totalCount` es el total; `pageSize=5000` responde `pageSize = 200`.
  - `AWarehouseWithoutStockAnswersAnEmptyPage` (criterio 5): `items` vacío y `totalCount = 0`.
  - `ALongSearchIs422OnSearch` (criterio 6): 101 caracteres dan 422 `validation.failed` con `errors.Search`.
  - `AStrangerWarehouseIsForbiddenAndOnlyTheStockReaderCanList` (criterio 1): bodega ajena → 403 `authorization.denied`; cliente sólo con
    `wms.document.read` (`CreateReader`) → 403; cliente sólo con `wms.stock.read` → 200.
- Cierre del bloque: líneas en `.claude/rules/wms.md` y `.claude/rules/sql-entre-modulos.md`; clases completas
  `WarehouseLayoutProductsApiTests`, `WarehouseLayoutApiTests` y `VariantSearchApiTests`, una vez, en fila.

Cobertura: criterio 1 → B4 (permisos); 2 → B3, B4 (búsqueda y página); 3 → B4; 4 → B4; 5 → B1, B4; 6 → B3, B4; 7 → A1, A2; 8 → A2;
9 → A2 (una sola `variantId`, totales), B2 (`/wms/variants`).

## 7. Atajos prohibidos

Ningún atajo tiene aprobación del owner en la tarjeta. No se toma ninguno de estos:

- Calcular «qué variantes hay en el plano» con SQL propio en vez de `LayoutBinProjector` (duplica `IsDrawableLeaf` y el recorrido de
  ancestros).
- Leer `catalog.*` desde `Modules.Wms.*` o referenciar Catalog desde Wms: el cruce vive sólo en `Bootstrapper` (`WmsLayerTests`).
- Copiar la consulta de `SearchVariantsAsync` en un método nuevo en vez de parametrizarla.
- Buscar, ordenar o paginar en memoria sobre todos los snapshots.
- Dejar `Guid? VariantId` junto a la lista nueva «por compatibilidad»: la clave repetida ya acepta un solo valor.
- `RuleForEach` sobre `VariantIds` (la clave sería `VariantIds[100]`) o armar el 422 a mano en el handler o el endpoint.
- Devolver 404 por una bodega ajena, o saltarse `EnsureAsync`/`EnsureOwnedAsync` en el handler confiando en la política de la ruta.
- Una prueba que sólo mira el status HTTP sin afirmar ítems, orden y `totalCount`.
- Los de la lista base de `atajos.md`: `catch` vacío, desactivar avisos, valores fijos que el repo ya tiene en una constante
  (`SearchMaxLength`, `WmsPaging`).

## 8. Lo que queda al criterio del implementador

- Los nombres finales de las pruebas, si dicen lo mismo, y cómo arma los datos (helpers de `LayoutTestSupport` o `WmsLedgerSeeding`).
- Cómo saca el saldo del bin en `AVariantWhoseStockLeftTheWarehouseIsNoLongerListed` (un movimiento con los helpers existentes, nunca SQL
  sobre `wms.stock_movements`).
- El texto de los `WithMessage` y de los comentarios, en español tuteando.
- Si `ListLayoutProducts.cs` queda como archivo propio o dentro de `LayoutQueries.cs` (se recomienda propio: `LayoutQueries.cs` ya tiene
  tres handlers).
- Si conviene un helper compartido para las URL del plano entre las dos clases de integración, sin tocar el comportamiento de las
  pruebas existentes.
