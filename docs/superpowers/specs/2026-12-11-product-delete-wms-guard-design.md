# Borrar un producto que el WMS usa: 409 `catalog.product.in_use` — diseño

Tarjeta: <https://trello.com/c/7BHQIfpl> · Rama: `feature/product-delete-wms-guard` · Base: `develop` `f729bc801`

## 1. Qué y por qué

**Pedido (copia literal de lo esencial de la tarjeta):**

> `DeleteProductHandler` (`src/Modules/Catalog/Modules.Catalog.Application/DeleteProduct.cs`) borra el producto aunque esté
> en uso. Para Cotizaciones/pedidos/POS es intencional (spec 2026-11-08 D-5: las líneas se congelan con código y nombre vía
> `IProductDeletionCleanup` / `src/Bootstrapper/CatalogProductDeletionCleanup.cs`). Pero en WMS el kárdex
> (`wms.stock_movements`), saldos (`wms.stock_balances`), lotes, ajustes Proposed/Approved, tareas abiertas y novedades
> abiertas quedan apuntando a una variante inexistente (sin FK entre esquemas). El ledger de WMS es inmutable.

**Decisión del owner (2026-12-11), literal «aprobado: 1»**, registrada así en la tarjeta: «opción 1, bloquear.
DeleteProductHandler consulta IVariantUsageChecker antes de borrar. Si alguna variante tiene uso en WMS, responde 409 con
`catalog.product.in_use` y no borra nada. El uso en Cotizaciones sigue sin bloquear (spec 2026-11-08 D-5): sus líneas se
congelan como hoy. Es un código de error nuevo y la pantalla de productos tiene que mostrarlo y ofrecer «desactivar». Al
cerrar la tarjeta se crea la tarjeta [frontend] con el contrato.»

**Hallazgo verificado que obliga a separar el uso de WMS:** `CatalogVariantUsageChecker` (`src/Bootstrapper/`), la única
implementación de `IVariantUsageChecker`, cuenta como uso **también** `quotations.quotation_items`, `quotations.order_items` y
`pos.sale_lines`. Llamarlo tal cual desde el borrado bloquearía por Cotizaciones y POS, contra D-5 y contra la propia decisión
del owner. La decisión dice «consulta IVariantUsageChecker»; este plan cumple su intención (bloquear sólo por WMS) con un puerto
hermano que reutiliza el mismo SQL de WMS del checker (§2, D-1). Se registra como desviación en el cierre.

**Criterios de aceptación:**

1. `DELETE /api/v1/tenants/{tenantId}/catalog/products/{productId}` de un producto con **alguna** variante (activa o inactiva)
   con uso en WMS —cualquiera de las tablas de WMS que hoy cuenta `CatalogVariantUsageChecker`: `wms.stock_movements`,
   `wms.stock_balances`, `wms.adjustment_lines` de un ajuste `Proposed`/`Approved`, `wms.lots`, `wms.task_lines` abiertas de
   una tarea viva, `wms.incidents` `Open`/`InReview` y `wms.outbound_order_lines` vivas— responde **409** con
   `code = catalog.product.in_use` y no borra nada: el producto sigue (GET 200), la limpieza de Cotizaciones/Store no corre, no
   se escribe `catalog.product.images-released.v1` ni la auditoría `catalog.product.deleted`.
2. `DELETE` de un producto cuyas variantes sólo están en Cotizaciones, pedidos o POS sigue borrando como hoy: 204 y líneas
   congeladas.
3. `DELETE` de un producto sin uso sigue respondiendo 204.
4. El orden de chequeos respeta lo existente: 403 (política y `CatalogAuthorization`), 428 (sin `If-Match`, en el endpoint),
   404, 412 y **después** el 409 de uso (justificado en §2, D-3).
5. El 409 sale por el mapeo central (`src/Api/ApiExceptionHandler.cs`) con `ResourceConflictException`, el tipo que ya usa
   `catalog.option.in_use` (`OptionInUse.Create()`), no armado a mano en el handler.
6. El contrato nuevo queda documentado donde el repo documenta el endpoint: comentario y `.ProducesProblem(409)` en
   `ProductEndpoints.cs`, fila del `DELETE /products/{productId}` y fila del código en la tabla de errores de Catalog del
   `README.md`.

Prototipo: no aplica
Necesidad: no aplica (tarjeta de la revisión del backend 2026-12-11)
Evidencia: API (cambia el contrato del endpoint `DELETE /catalog/products/{productId}`: nuevo 409 `catalog.product.in_use`)

**Contrato HTTP (único cambio):**

| Status | Cuándo | Código |
| --- | --- | --- |
| 204 | Borrado (también si sólo lo usan cotizaciones, pedidos o POS) | — |
| 403 | Sin `catalog.product.manage`, o ruta de otro tenant | existente |
| 404 | El producto no existe en ese tenant | `catalog.product.not_found` (existente) |
| **409** | **Alguna variante del producto, activa o no, tiene uso en WMS** | **`catalog.product.in_use` (nuevo)** |
| 412 | `If-Match` con versión vieja | `concurrency.conflict` (existente) |
| 428 | Sin `If-Match` válido | `precondition.if_match_required` (existente) |

El cuerpo del 409 es el `ProblemDetails` estándar del mapeo central (`code`, `title`, `status`); no trae lista de variantes
ni campos nuevos (no se inventan). La salida para el usuario es `POST /catalog/products/{productId}/deactivate`, que ya existe
y no consulta uso de WMS para bloquear.

## 2. Diseño

**D-1. Puerto nuevo de Catalog, `IVariantWmsUsageChecker` (capa Application, puerto de sólo lectura).**
`src/Modules/Catalog/Modules.Catalog.Application/IVariantWmsUsageChecker.cs`:

```csharp
public interface IVariantWmsUsageChecker
{
    /// Los ids de variantIds con uso en WMS en el tenant (las mismas tablas de WMS que IVariantUsageChecker).
    /// Con una colección vacía devuelve vacío sin consultar.
    Task<IReadOnlySet<Guid>> FindUsedByWmsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> variantIds,
        CancellationToken cancellationToken);
}
```

Un puerto por pregunta, como `IProductDeletionCleanup` o `ICurrenciesInUse`: el borrado pregunta otra cosa que el `PUT`
(«¿lo usa WMS?» frente a «¿lo usa alguien?»). `IVariantUsageChecker` y sus consumidores (`UpdateProduct`, `GetProduct`,
`ActivateProduct`, `DeactivateProduct`, `CopyPriceScales`, `ExternalProductWriter`) **no cambian**.

**D-2. Un solo adaptador, un solo SQL de WMS.** `CatalogVariantUsageChecker` (Bootstrapper) implementa **los dos** puertos,
con el precedente de `StorePhoneNormalizer : IStoreCountries, IStorePhoneNormalizer` (registrado dos veces en
`QepServiceCollectionExtensions.cs:3375-3376`). El SQL se parte en dos constantes privadas, con el precedente de
`OrdersReportSource.ReportRowsSql` (fragmento SQL compartido + `SqlQueryRaw` + `NpgsqlParameter` tipados):

- `SalesLinesUsageSql`: las tres tablas de líneas (Quotations y Pos), tal cual hoy.
- `WmsUsageSql`: las siete tablas de WMS, tal cual hoy (mismos filtros de estado, incluido `NeedsRecovery` y la exclusión de
  `Cancelled` en salidas). Su primer `SELECT` lleva `AS "Value"` para poder correr solo.

`FindUsedAsync` corre `SalesLinesUsageSql + UNION + WmsUsageSql` (**una** ida a la base, como hoy) y `FindUsedByWmsAsync`
corre sólo `WmsUsageSql`. Parámetros `@tenant_id` (`NpgsqlDbType.Uuid`) y `@variant_ids`
(`NpgsqlDbType.Array | NpgsqlDbType.Uuid`, como `ranked_ids` en `OrdersReportSource.cs:357`). Así la lista de WMS vive en un
solo lugar: un estado de tarea nuevo (regla de `wms.md`) entra una vez y vale para el `PUT` y para el borrado. Los dos corren
sobre el `CatalogDbContext` de la petición, dentro de la transacción del handler si hay una abierta.

**D-3. Dónde va el chequeo en `DeleteProductHandler`.** Orden final: autorizar (403) → cargar (404) → versión (412) → abrir la
transacción → **`FindUsedByWmsAsync` con todos los ids de variante (activas e inactivas)** → si devuelve alguno,
`throw ProductInUse.Create()` → limpieza, `Remove`, outbox, auditoría, guardar, confirmar.

- **Después de la versión:** quien tiene una versión vieja primero recarga (412). El 409 habla del estado actual del producto,
  y sólo tiene sentido contra la versión que el usuario está viendo. Es el mismo orden del `PUT`, que valida versión antes de
  mirar uso (`UpdateProduct.cs`).
- **Dentro de la transacción y antes de la limpieza:** es el lugar de la «segunda comprobación» del `PUT`
  (`UpdateProduct.cs:108-119`, Enfoque de revisión 3): el adaptador corre en la conexión de Catalog, así que la consulta queda
  dentro de la misma transacción que el borrado. Como no se escribió nada antes, el `throw` sólo deshace una transacción vacía
  (el `await using` la descarta). Una sola comprobación basta: no hay un «antes» que calcular, como sí lo tiene el `PUT`.
- **Riesgo aceptado, el mismo del `PUT`:** un movimiento de WMS que se confirma después de la consulta y antes del commit del
  borrado queda huérfano. Es el riesgo ya aceptado en `docs/superpowers/plans/2026-10-20-variantes-handoff.md` §11.4; no se
  agrega bloqueo.

**D-4. La excepción.** `ProductInUse.Create()` devuelve
`new ResourceConflictException("catalog.product.in_use", "The product has at least one variant used by the warehouse: deactivate it instead.")`,
una clase estática `internal` con el patrón de `OptionInUse` (`OptionLibraryContracts.cs:98-104`). `ApiExceptionHandler` ya
mapea `ResourceConflictException` a 409 con su `Code`: no se toca.

**D-5. Documentación del contrato.** `ProductEndpoints.cs`: el comentario de `MapDelete("/products/{productId:guid}")` deja de
decir «aunque esté en uso» sin matiz y suma `.ProducesProblem(StatusCodes.Status409Conflict)`. `README.md` (sección de Catalog):
fila nueva `DELETE /products/{productId}` en la tabla de rutas (hoy no tiene) y fila `catalog.product.in_use | 409` en la tabla
de códigos «Contra la base», junto a `catalog.option.in_use`. `DeleteProduct.cs`: el `<summary>` del handler y
`IVariantUsageChecker.cs`: su `<summary>` dice que su lista de WMS es la misma de `IVariantWmsUsageChecker`. La regla
`.claude/rules/sql-entre-modulos.md` (entrada `CatalogVariantUsageChecker`) suma que el `DELETE` de producto también lee esas
tablas y responde 500 (`42703`) si se renombran. El spec 2026-11-08 recibe una nota de una línea bajo D-5 que apunta a este.

**Alternativas descartadas:**

- **Camino corto: llamar `IVariantUsageChecker.FindUsedAsync` tal cual.** Bloquea por cotizaciones, pedidos y POS: rompe D-5 y la
  decisión del owner, y el criterio 2.
- **Un método nuevo `FindUsedByWmsAsync` en `IVariantUsageChecker`.** Obliga a tocar todos sus dobles
  (`ScriptedUsageChecker` en `ProductVariantDeletionApiTests`, `WriterUsageChecker` en `ExternalProductWriterTests` unitarias e
  integración, `CatalogVariantTestDoubles`) sin que ninguno lo use, y mezcla dos preguntas en un puerto.
- **Un parámetro `includeSales`/`scope` en `FindUsedAsync`.** Cambia la firma para seis consumidores que no lo necesitan y deja
  un booleano de control en un puerto.
- **Un adaptador aparte `CatalogVariantWmsUsageChecker` con su propio SQL.** Duplica la lista de siete tablas en dos SQL que
  divergen al primer estado nuevo (precisamente lo que `sql-entre-modulos.md` advierte).
- **Dos consultas en `FindUsedAsync` (líneas por un lado, WMS por otro, unión en memoria)** manteniendo `FormattableString`.
  Una sola lista de WMS también, pero duplica las idas a la base en cada `GET` y `PUT` de producto; el fragmento compartido con
  `SqlQueryRaw` tiene precedente y conserva una ida.
- **422 de dominio (`CatalogDomainException`, como `catalog.tax_rate.in_use`).** El owner pidió 409, y el `*.in_use` con 409 del
  catálogo es `catalog.option.in_use` (`ResourceConflictException`).
- **Bloquear también la desactivación o el `PUT`.** Fuera de alcance: la desactivación es la salida que la pantalla ofrece.

## 3. Código a imitar

| Pieza nueva o cambiada | Modelo |
| --- | --- |
| `IVariantWmsUsageChecker` | `src/Modules/Catalog/Modules.Catalog.Application/IVariantUsageChecker.cs` |
| Adaptador con dos puertos y su registro | `src/Bootstrapper/StorePhoneNormalizer.cs` y `QepServiceCollectionExtensions.cs:3375-3376` |
| Fragmento SQL compartido con `SqlQueryRaw` y `NpgsqlParameter` | `src/Bootstrapper/OrdersReportSource.cs` (`ReportRowsSql`, `:82-108`, `:357`) |
| `ProductInUse.Create()` | `OptionInUse` en `src/Modules/Catalog/Modules.Catalog.Application/OptionLibraryContracts.cs:98-104` |
| Chequeo dentro de la transacción | `src/Modules/Catalog/Modules.Catalog.Application/UpdateProduct.cs:108-119` |
| Chequeo de uso que corta antes de borrar | `src/Modules/Catalog/Modules.Catalog.Application/OptionLibraryDelete.cs:38-42` |
| `.ProducesProblem(409)` y comentario del endpoint | `src/Modules/Catalog/Modules.Catalog.Api/OptionEndpoints.cs:34-50` |
| Unitarias del handler con dobles a mano | `tests/Modules/Catalog/Modules.Catalog.UnitTests/ExternalProductWriterTests.cs` (dobles `Writer*` al final) |
| Prueba del SQL con réplicas mínimas | `tests/Bootstrapper/Bootstrapper.UnitTests/CatalogVariantUsageCheckerTests.cs` |
| Adaptador real contra el esquema migrado | `tests/Modules/Wms/Modules.Wms.IntegrationTests/StockProbeTests.cs` (`TheRealCheckerSees…`) |
| `DELETE` por la API con `If-Match` y aserciones de outbox | `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductDeletionApiTests.cs` (`DeleteAsync`, `ReadEventPayloadsAsync`, `DeleteIsAudited`) |
| Raíz del repo desde una prueba | `tests/ArchitectureTests/ArchitectureTests/IntegrationTestSeedPinTests.cs:44-55` (`RepositoryRoot()` sube hasta `Backend.slnx`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones: «Ningún status HTTP se arma a mano en un handler: el mapeo es central en
  `src/Api/ApiExceptionHandler.cs`»; aislamiento de tenant (403, nunca 404; todo método que toca otro esquema recibe
  `tenantId`); las APIs son BFF (el motivo de la forma de la respuesta se escribe en el código).
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (el 409 no trae campos que no existen); commits con
  `Session:` y `Co-Authored-By:`.
- `.claude/rules/sql-entre-modulos.md`, entrada `CatalogVariantUsageChecker`: el SQL lee Quotations, Pos y Wms por nombre; se
  cambia junto con `CatalogVariantUsageCheckerTests` (réplicas a mano) y las `StockProbeTests.TheRealCheckerSees…`; un estado de
  tarea nuevo entra en esa lista.
- `.claude/rules/wms.md`: el ledger es inmutable; «Un estado nuevo entra en `CK_tasks_status`; si todavía puede confirmar,
  también en la lista de `CatalogVariantUsageChecker`» (con D-2 esa lista sirve a los dos puertos).
- `.claude/rules/quotations-pos-catalog.md`: borrar una variante por el `PUT` sigue siendo explícito y se desactiva si está en
  uso; este cambio no lo toca.
- `.claude/rules/pruebas-y-entorno-local.md`: un handler con puertos dobles va en `*.UnitTests`; la integración, sólo para lo que
  toca la base o el HTTP; una prueba que siembra WMS con workers/estado propio levanta su host (`OpenAsync`, como
  `StockProbeTests`); mientras se itera, integración filtrada por nombre.
- Spec `docs/superpowers/specs/2026-11-08-delete-product-design.md` D-5 y D-6: el uso en cotizaciones, pedidos y POS no bloquea;
  la limpieza va en una transacción.
- Plugin `qcode-dev-ai` `docs/evidencia.md`: el `.json` lo deja una prueba automática en `TestResults/evidencia/` bajo la raíz
  del worktree (perfil `.claude/flujo.md`, valor por defecto), con datos de seed.

## 5. Archivos

Producción:

- `src/Modules/Catalog/Modules.Catalog.Application/IVariantWmsUsageChecker.cs` (nuevo): el puerto de D-1, con su `<summary>`.
- `src/Modules/Catalog/Modules.Catalog.Application/ProductInUse.cs` (nuevo): `ProductInUse.Create()` (D-4).
- `src/Modules/Catalog/Modules.Catalog.Application/DeleteProduct.cs`: inyecta `IVariantWmsUsageChecker`; chequeo de D-3;
  `<summary>` actualizado.
- `src/Modules/Catalog/Modules.Catalog.Application/IVariantUsageChecker.cs`: `<summary>` (la lista de WMS es compartida).
- `src/Bootstrapper/CatalogVariantUsageChecker.cs`: implementa también `IVariantWmsUsageChecker`; SQL partido en
  `SalesLinesUsageSql` y `WmsUsageSql`; `FindUsedByWmsAsync`; comentario de clase.
- `src/Bootstrapper/QepServiceCollectionExtensions.cs` (`:2937`): `services.AddScoped<IVariantWmsUsageChecker, CatalogVariantUsageChecker>();`.
- `src/Modules/Catalog/Modules.Catalog.Api/ProductEndpoints.cs`: comentario del `MapDelete` y `.ProducesProblem(409)`.

Documentación:

- `README.md`: fila `DELETE /products/{productId}` en la tabla de rutas de Catalog y fila `catalog.product.in_use | 409`.
- `.claude/rules/sql-entre-modulos.md`: entrada `CatalogVariantUsageChecker` (el `DELETE` también la usa; nueva prueba gemela).
- `docs/superpowers/specs/2026-11-08-delete-product-design.md`: una línea bajo D-5 que apunta a este spec.

Pruebas:

- `tests/Modules/Catalog/Modules.Catalog.UnitTests/DeleteProductHandlerTests.cs` (nuevo): el handler con dobles a mano.
- `tests/Bootstrapper/Bootstrapper.UnitTests/CatalogVariantUsageCheckerTests.cs`: casos de `FindUsedByWmsAsync` con las réplicas
  que ya arma `CreateLineTablesAsync`.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/StockProbeTests.cs`: gemela del adaptador real contra el esquema migrado.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/ProductDeletionWmsGuardApiTests.cs` (nuevo): el `DELETE` de punta a punta con
  uso real de WMS; escribe la evidencia.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/ApiEvidence.cs` (nuevo): helper que serializa petición y respuesta al contrato
  de `evidencia.md` y lo deja en `<raíz>/TestResults/evidencia/<nombre>.json`.
- Sin cambios, deben seguir verdes (criterio 2 con el adaptador real): `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProductDeletionApiTests.cs`
  (`DeletingAProductFreezesOldSentLinesAndRepricesDrafts`), `tests/Modules/Pos/Modules.Pos.IntegrationTests/PosProductDeletionApiTests.cs`,
  `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductDeletionApiTests.cs` (criterio 3 y 404/412/428/403) y
  `ProductVariantDeletionApiTests.cs` (sigue doblando sólo `IVariantUsageChecker`; el puerto nuevo corre real).

## 6. Pasos

Dos bloques, un implementador. Cada paso es un commit. RED de compilación con la salida del build; la integración corre en GREEN,
filtrada por nombre.

**Bloque 1 — puerto, adaptador y handler**

1. **Puerto y SQL compartido (adaptador).**
   - RED: en `CatalogVariantUsageCheckerTests`, tres pruebas nuevas que llaman `new CatalogVariantUsageChecker(catalog).FindUsedByWmsAsync(...)`
     (no compila: el método no existe).
     - `WmsCheckIgnoresQuotationOrderAndSaleLines`: una variante con línea de cotización, otra con línea de pedido, otra con
       línea de venta y una con un movimiento → devuelve **sólo** la del movimiento.
     - `WmsCheckFindsEveryWmsTable`: una variante por caso, cada una con **una sola** fila: sólo un saldo; sólo un lote; sólo
       una línea de ajuste `Proposed`; sólo una de ajuste `Approved`; sólo una línea `Open` de tarea `NeedsRecovery`; sólo una
       novedad `InReview`; sólo una línea viva de salida. Más controles que **no** cuentan: línea de ajuste `Rejected`, línea de
       tarea de tarea `Cancelled`, novedad `Resolved`, salida `Cancelled`, y la misma variante con movimiento en **otro** tenant.
       Devuelve exactamente las siete primeras.
     - `WmsCheckWithNoVariantsGivesNothingWithoutQuerying`: colección vacía sin crear tablas → vacío.
   - GREEN: crear `IVariantWmsUsageChecker`; partir el SQL en `SalesLinesUsageSql` y `WmsUsageSql` (D-2); `FindUsedAsync` corre la
     unión y `FindUsedByWmsAsync` sólo WMS; registrar el puerto en `QepServiceCollectionExtensions`. Las pruebas existentes de la
     clase (`CheckerFinds…`, `TheCheckRunsInsideTheCatalogTransaction`, etc.) siguen verdes sin cambios: es la prueba de que
     `FindUsedAsync` no cambió de comportamiento.
2. **Gemela contra el esquema migrado.**
   - RED/GREEN en `StockProbeTests`: `TheRealWmsCheckerSeesWmsUseButNotQuotationLinesAgainstTheMigratedSchema`: resuelve
     `IVariantWmsUsageChecker` del contenedor; con `PostedAsync` sobre `s.VariantId` y una variante sin uso → devuelve
     `{ s.VariantId }`; desde otro tenant → vacío. (Compila sólo después del paso 1; si se escribe junto con él, el RED es el del
     build del paso 1.)
3. **El handler bloquea.**
   - RED: `DeleteProductHandlerTests` (no compila: el constructor de `DeleteProductHandler` no recibe el puerto). Dobles a mano
     (sin librería de mocking, como `ExternalProductWriterTests`): repositorio que devuelve un `Product` sembrado y anota
     `Remove`; limpieza, publicador de imágenes, publicador de auditoría y unidad de trabajo que anotan sus llamadas; doble de
     `IVariantWmsUsageChecker` que devuelve los ids que se le guionan y anota los ids recibidos y si había transacción abierta;
     contexto de ejecución con `catalog.product.manage`; reloj fijo.
     - `AProductWithAVariantUsedByWmsIsRejectedWithProductInUseAndNothingIsWritten`: producto con dos variantes, el doble marca la
       segunda → `ResourceConflictException` con `Code == "catalog.product.in_use"`; ni `cleanup.ApplyAsync`, ni `Remove`, ni
       `imageReleasePublisher.Publish`, ni `auditPublisher.Publish`, ni `SaveChangesAsync`, ni `CommitAsync`.
     - `AnInactiveVariantUsedByWmsAlsoBlocks`: la variante marcada está inactiva → mismo 409.
     - `TheWmsCheckReceivesEveryVariantInsideTheTransaction`: el doble recibió **todos** los ids (activos e inactivos) y había
       una transacción abierta al llamarlo.
     - `AProductWithoutWmsUseIsDeleted`: el doble no marca nada → `Deleted == true`, limpieza llamada con los ids, `Remove`,
       auditoría `catalog.product.deleted`, guardado y commit (criterios 2 y 3 a nivel de handler: la limpieza de Cotizaciones
       sigue corriendo).
     - `AStaleVersionIs412BeforeAskingWms`: versión distinta → `RequestConcurrencyException` y el doble **no** fue llamado
       (criterio 4).
     - `AnUnknownProductIs404BeforeAskingWms` y `WithoutPermissionIs403BeforeAskingWms`: el doble no fue llamado.
   - GREEN: `ProductInUse.Create()`; inyectar `IVariantWmsUsageChecker` en `DeleteProductHandler`; tras abrir la transacción y
     antes de `cleanup.ApplyAsync`, `FindUsedByWmsAsync(command.TenantId, variantIds, ct)` y, si no está vacío,
     `throw ProductInUse.Create()`. Actualizar el `<summary>`.

**Bloque 2 — punta a punta, evidencia y documentación**

4. **El endpoint responde 409 con uso real de WMS y deja la evidencia.**
   - RED: `ProductDeletionWmsGuardApiTests` (host propio con `OpenAsync` + `ArrangeAsync`, como `StockProbeTests`; datos de
     seed del harness: `WmsApiHarness.TenantId`, códigos `V1`…). Contra `develop` sin el bloque 1 responde 204; con el bloque 1
     ya hecho, el RED es la compilación de `ApiEvidence` (no existe). Pide la versión con `GET /catalog/products/{id}` (la
     variante por defecto comparte el Guid del producto, `WmsApiHarness.CreateVariantAsync`) y borra con `If-Match` y
     `X-Qep-Client: web`.
     - `DeletingAProductWithAWmsMovementIs409AndTouchesNothing`: `PostedAsync(s.Manager, s, s.BinA, 2m)` sobre `s.VariantId` →
       409, `code == "catalog.product.in_use"`; `GET` del producto sigue 200 con la misma versión; en `platform.outbox_messages`
       no hay `catalog.product.images-released.v1` ni auditoría `catalog.product.deleted` con ese `resourceId` (consulta como
       `ReadEventPayloadsAsync`). **Escribe la evidencia** `delete_product_in_wms_returns_409.json` con `ApiEvidence`.
     - `DeletingAProductWhoseOnlyWmsUseIsAnOpenAdjustmentIs409`: variante nueva (`CreateVariantAsync(factory, "V-PROPOSED", null, [12])`)
       con sólo un ajuste `Proposed` (`ProposeAsync`) → 409.
     - `DeletingAProductWhoseOnlyWmsUseIsALotIs409`: variante con sólo un lote (`CreateLotAsync`) → 409.
     - `DeletingAProductWithARejectedAdjustmentOnlyIs204`: el ajuste rechazado no cuenta → 204 y `GET` 404 (criterio 3 con
       datos de WMS que no bloquean).
   - GREEN: `ApiEvidence.Write(string nombre, HttpRequestMessage peticion, object? cuerpoPeticion, HttpResponseMessage respuesta)`
     que arma `{ prueba, peticion: { metodo, ruta, cabeceras, cuerpo }, respuesta: { status, cabeceras, cuerpo } }` (contrato de
     `evidencia.md`), con `cabeceras` de la petición limitadas a `If-Match` y `X-Qep-Client` (nunca las de autenticación del
     stub), y lo escribe en `Path.Combine(RepositoryRoot(), "TestResults", "evidencia", nombre)`, con `RepositoryRoot()` como
     en `IntegrationTestSeedPinTests` (sube hasta `Backend.slnx`, que está en la raíz del worktree). Crea la carpeta si falta.
   - **Archivo de evidencia:** `TestResults/evidencia/delete_product_in_wms_returns_409.json`, lo deja
     `ProductDeletionWmsGuardApiTests.DeletingAProductWithAWmsMovementIs409AndTouchesNothing` al correr el gate.
5. **Criterio 2 con el adaptador real (sin código nuevo).** Correr filtradas, ya en GREEN:
   `ProductDeletionApiTests.DeletingAProductFreezesOldSentLinesAndRepricesDrafts` (Quotations), `PosProductDeletionApiTests`
   (Pos) y `ProductDeletionApiTests` (Catalog). Siguen en 204 con líneas congeladas: el puerto nuevo corre real contra el esquema
   migrado y no ve cotizaciones ni ventas. Pegar la salida literal en el comentario de avance.
6. **Contrato documentado.** `ProductEndpoints.cs` (comentario + `.ProducesProblem(StatusCodes.Status409Conflict)`), `README.md`
   (dos filas), `IVariantUsageChecker.cs` (`<summary>`), `.claude/rules/sql-entre-modulos.md` (entrada del checker: el `DELETE`
   también responde 500 con `42703` si se renombra una columna; suma la gemela del paso 2) y la línea bajo D-5 del spec
   2026-11-08. Sin prueba propia: es documentación; el build verifica que compila.

Cobertura: criterio 1 → pasos 1, 2, 3, 4; criterio 2 → pasos 1 (`FindUsedAsync` intacto, `WmsCheckIgnores…`), 3
(`AProductWithoutWmsUseIsDeleted`), 5; criterio 3 → pasos 3, 4 (`…RejectedAdjustmentOnlyIs204`), 5; criterio 4 → paso 3; criterio
5 → pasos 3 (tipo de excepción) y 4 (409 por HTTP); criterio 6 → paso 6.

## 7. Atajos prohibidos

- Llamar `IVariantUsageChecker.FindUsedAsync` en el borrado: bloquea por cotizaciones, pedidos y POS (rompe D-5 y la decisión).
- Copiar la lista de tablas de WMS en un segundo SQL o en el handler, en vez de compartir `WmsUsageSql`.
- Armar el 409 a mano en el handler o en el endpoint (`Results.Problem`, `Results.Conflict`), o usar `CatalogDomainException`
  (daría 422).
- Chequear sólo las variantes activas, o sólo la variante por defecto.
- Chequear fuera de la transacción o después de `cleanup.ApplyAsync`/`Remove` y confiar en el rollback.
- Agregar al 409 campos que el contrato no tiene (lista de variantes, tablas).
- Cambiar la firma de `IVariantUsageChecker` o el comportamiento de `FindUsedAsync`; tocar los dobles de los otros consumidores.
- Doblar `IVariantWmsUsageChecker` en las pruebas de integración: ahí corre el adaptador real contra el esquema migrado.
- Sembrar el uso de WMS con `INSERT` crudo en la prueba de punta a punta cuando el harness ya postea por la API (`PostedAsync`,
  `ProposeAsync`, `CreateLotAsync`).
- Evidencia tomada a mano (un `curl`, una captura o un `.json` escrito fuera de la prueba).
- Datos reales en el `.json`: sólo datos de seed del harness; sin cabeceras de autenticación.
- Correr la clase completa de integración en cada iteración o lanzar el gate (lo corre la sesión que cierra la rama).

## 8. Lo que queda al criterio del implementador

- El texto exacto del mensaje en inglés de `ProductInUse.Create()` (el `code` es fijo).
- Si `ProductInUse` va en su propio archivo o junto a otro tipo del handler, mientras sea `internal` y con el patrón `OptionInUse`.
- Los nombres de las constantes SQL y el formato del `UNION` entre ellas, mientras haya una sola copia de la lista de WMS y
  `FindUsedAsync` siga siendo una ida.
- Si los dobles de `DeleteProductHandlerTests` reutilizan los `Writer*` de `ExternalProductWriterTests` o van en el archivo
  nuevo.
- Agrupar las pruebas del paso 4 que comparten arranque en menos `[Fact]` si el costo de host lo pide, mientras cada caso
  (movimiento, ajuste `Proposed`, lote, rechazado) quede afirmado.
- La firma exacta de `ApiEvidence`, mientras el archivo cumpla el contrato de `evidencia.md` y caiga en
  `<raíz del worktree>/TestResults/evidencia/`.

## Para el cierre

- **Desviación registrada:** la decisión decía «consulta IVariantUsageChecker»; se usa el puerto hermano
  `IVariantWmsUsageChecker` sobre el mismo adaptador y el mismo SQL de WMS (D-1, D-2), porque el checker existente también cuenta
  Cotizaciones y POS. Se nombra en el comentario de cierre.
- **Patrón sin ejemplo en el repo:** `ApiEvidence` es el primer helper que escribe evidencia (`TestResults/evidencia`); no
  había ningún mecanismo. Se nombra en el cierre.
- **Tarjeta `[frontend]`** (skill `entregar-al-otro-repo`): `DELETE /api/v1/tenants/{tenantId}/catalog/products/{productId}`
  puede responder `409` con `code = catalog.product.in_use` cuando alguna variante tiene uso en la bodega; la pantalla de
  productos muestra el mensaje y ofrece «desactivar» (`POST …/catalog/products/{productId}/deactivate`, existente). El uso sólo
  en cotizaciones, pedidos o POS sigue respondiendo 204.
- Sin migraciones.
