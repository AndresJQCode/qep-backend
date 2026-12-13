# Robustez de workers y consultas (resto): Ai, WMS, Customers/Companies, Shopify y POS

Tarjeta: Trello `gXTzsqKn` (<https://trello.com/c/gXTzsqKn>), «[backend] Robustez de workers y consultas (resto): Ai en serie,
WMS deadlock/purga, importación de clientes sin tope, conciliación Shopify». Rama: `fix/workers-robustness-rest`, desde
`develop` (`9fd07b518`). Una migración aditiva (Shopify, sólo `CreateTable` en el `Up`). Contratos HTTP que cambian: dos PUT
con `If-Match` (428/412), `version` en las respuestas de cliente y empresa, y un 422 nuevo en la importación de clientes.

## 1. Qué y por qué

Pedido literal de la tarjeta:

> **Origen:** resto de https://trello.com/c/mMMCm4MN (partida por módulo al tomarla, 2026-12-11). **Severidad: media. Reportado por los revisores; la mayoría es plausible.**
>
> La parte de Quotations (workers sin `ITenantDeletionState` y `AsSplitQuery` en `OrderRepository.WithAggregate`) la trabaja la tarjeta original.
>
> ## Casos
> 1. **Ai:** `AiModelWorker.DrainAsync` (`AiModelWorker.cs:89-137`) y `AiInboxWorker` procesan en serie. Una llamada de 120 s al modelo frena a todos los tenants de la réplica.
> 2. **WMS:** `WmsHousekeepingWorker.cs:86` hace `DELETE FROM wms.stock_balances WHERE on_hand=0 AND reserved=0` sin lotes ni `SKIP LOCKED`, y puede trabarse con el ledger (deadlock). `WmsTenantDataPurger.cs:106-250` borra en lotes sólo el ledger: los demás `DELETE` son una sola sentencia con timeout de 30 s, así que un tenant grande nunca termina de borrarse.
> 3. **Customers:** la importación no tiene tope de filas, sólo los 10 MB del zip, lo que da un DoS de memoria y tiempo (`ImportCustomers.cs:242,257`, `ClosedXmlCustomerImporter.cs:65`). Los PUT de cliente y de empresa no llevan If-Match, así que gana la última escritura.
> 4. **Shopify:** un pedido que siempre falla en `ReconcileStore` impide que avance `last_reconciled_at`, y cada corrida repite toda la ventana.
> 5. **Rendimiento (POS):** la búsqueda del POS carga el agregado completo de hasta 60 productos.
>
> Partir por módulo al tomarla.

Quotations queda fuera (la trabaja la tarjeta original `mMMCm4MN`).

Criterios de aceptación:

- **CA-1 (Ai).** `AiModelWorker` corre `Ai:Workers:ModelParallelism` carriles independientes (por defecto 4, mínimo 1). Con un
  trabajo esperando al modelo, otro trabajo pendiente (de otro tenant) se procesa en la misma réplica sin esperar a que el
  primero termine. Nunca corren más de `ModelParallelism` trabajos a la vez. Cada trabajo se sigue reclamando justo antes de
  correrlo (lease entero), y un trabajo que lanza no detiene a su carril ni a los demás.
- **CA-2 (Ai).** `AiInboxWorker` no cambia (ver Diseño, caso 1: no llama al modelo).
- **CA-3 (WMS).** La poda de saldos en cero de `WmsHousekeepingWorker` borra por lotes de `Wms:Workers:HousekeepingBalanceBatchSize`
  (por defecto 1 000) tomados con `FOR UPDATE SKIP LOCKED`, cada lote en su propia sentencia corta, hasta que un lote viene
  incompleto. Un saldo en cero que otra transacción tiene bloqueado no se espera ni se borra en esa pasada; queda para la
  siguiente. El resultado (`HousekeepingResult.Balances`) sigue contando todo lo borrado.
- **CA-4 (WMS).** `WmsTenantDataPurger.PurgeAsync` borra **cada** tabla de la empresa por lotes de tamaño acotado (ninguna
  sentencia borra más de un lote de su tabla), conserva el orden actual de las FK, y las dos tablas autorreferenciadas
  (`wms.locations.parent_id`, `wms.incidents.parent_incident_id`) se borran hojas primero, sin violar la FK. Un purgado
  cortado a mitad (cancelación o error entre lotes) termina en la siguiente llamada sin dejar filas de la empresa. La otra
  empresa no pierde ninguna fila. El ledger sigue con su excepción sólo dentro de su transacción.
- **CA-5 (Customers).** La importación de clientes rechaza con 422 `customers.import.too_many_rows` un archivo con más filas de
  datos que `Customers:Import:MaxRows` (por defecto 10 000), sin leer el resto de la hoja, antes de cualquier consulta a la
  base. Las filas vacías no cuentan.
- **CA-6 (Customers).** Antes de abrir el libro con ClosedXML, la importación rechaza con 422 `customers.import.file_too_large`
  (código que ya existe) un .xlsx cuyo contenido descomprimido supere el tope (declarado y real) o que traiga más entradas de
  zip que el tope, con la misma guardia que hoy usa la carga inicial de WMS, extraída a `BuildingBlocks.Infrastructure` y
  usada por los dos.
- **CA-7 (Customers).** `PUT /api/v1/tenants/{tenantId}/customers/{customerId}` exige `If-Match` con la versión del cliente:
  sin él, 428 `precondition.if_match_required`; con una versión vieja, 412 `concurrency.conflict` sin cambiar nada; con la
  vigente, 200 con el cliente, que ahora trae `version` en el cuerpo y el header `ETag: "<version>"`. Toda respuesta
  `CustomerResponse` (GET, POST, PUT y sub-recursos) trae `version`.
- **CA-8 (Companies).** `PUT /api/v1/tenants/{tenantId}/companies/{companyId}` cumple lo mismo que CA-7 (428/412/200, `version`
  en `CompanyResponse` y `ETag`).
- **CA-9 (Shopify).** Si una corrida de `ReconcileStore` falla en pedidos traídos de la ventana, `last_reconciled_at` avanza
  hasta el `updated_at` más viejo de esos pedidos fallidos (nunca hacia atrás y nunca más allá del inicio de la corrida); la
  siguiente corrida sólo vuelve a traer desde ahí (menos el solape). Una falla sin `updated_at` conocido (guardar el
  `last_error` de un pedido ilegible) no deja avanzar, como hoy. Una falla al reintentar un `Waiting` no frena la ventana
  (el `Waiting` se reintenta igual en la próxima corrida).
- **CA-10 (Shopify).** Un pedido que falla de forma transitoria en `Shopify:Reconcile:MaxTransientFailuresPerOrder` corridas
  seguidas (por defecto 5) con el mismo `updated_at` se aparta: se cuenta como `Skipped`, queda en el log (`LogSkipped`), su
  fila del espejo (si existe) recibe `last_error` y deja de frenar la ventana. Si Shopify lo actualiza (otro `updated_at`) o
  se aplica bien, el contador se reinicia. El contador vive en `shopify.reconcile_order_failures`, tiene `tenant_id` y lo
  purga `ShopifyTenantDataPurger`.
- **CA-11 (POS).** La búsqueda del POS (`GET …/pos/products`) lee los productos con un método de lectura propio de Catalog que
  no trae las escalas de precio ni las variantes inactivas; la respuesta es idéntica a la de hoy (mismos productos, mismas
  variantes vendibles, precios, imagen y miniatura, mismo `total`).
- **CA-12.** Ningún `Up` de migración borra datos; la revisión de los `Up` nuevos queda escrita para el owner en el comentario
  de cierre.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: API

## 2. Diseño

### Hallazgos verificados

| Caso | Veredicto | Dónde |
| --- | --- | --- |
| 1a. `AiModelWorker` en serie | **Confirmado.** `DrainAsync` (`AiModelWorker.cs:89-134`; el archivo tiene 136 líneas) reclama y corre un trabajo tras otro dentro de un solo `ExecuteAsync` (`:62-86`); un trabajo de 120 s retiene el tick y la cola de toda la réplica. | `src/Modules/Ai/Modules.Ai.Infrastructure/AiModelWorker.cs` |
| 1b. `AiInboxWorker` en serie | **Ajustado / descartado.** Sí procesa en serie (`AiInboxWorker.cs:87-113`), pero cada unidad es corta y de base: `AiInboxProcessor` «Nunca llama al modelo» (`AiInboxProcessor.cs:33-36`), sólo encola en `ai.model_jobs`. El bloqueo de 120 s no ocurre ahí. No se toca. | `src/Modules/Ai/Modules.Ai.Application/AiInboxProcessor.cs` |
| 2a. Poda de saldos | **Confirmado.** `WmsHousekeepingWorker.cs:85-86`: un `DELETE` sobre todas las empresas, sin orden ni `SKIP LOCKED`; toma candados de fila en orden de heap, distinto del orden de `StockKeyComparer` del ledger (`.claude/rules/wms.md` línea 47), y puede formar un ciclo con una transacción del ledger. | `src/Modules/Wms/Modules.Wms.Infrastructure/Workers/WmsHousekeepingWorker.cs` |
| 2b. Purga WMS | **Confirmado.** Sólo `PurgeLedgerAsync` (`WmsTenantDataPurger.cs:225-249`) va por lotes; las 45 sentencias de `:106-216` son una por tabla, con el timeout por defecto de Npgsql (30 s: ningún `CommandTimeout` en el módulo). | `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WmsTenantDataPurger.cs` |
| 3a. Importación sin tope | **Confirmado.** `ImportCustomers.cs:242` sólo topa 10 MB comprimidos; `:257` abre el libro entero; `ClosedXmlCustomerImporter.cs:19` carga el `XLWorkbook` sin medir lo descomprimido y `:65-120` recorre hasta `LastRowUsed` sin tope. Todo el archivo se procesa en una unidad de trabajo (`ImportCustomers.cs:339`). | `src/Modules/Customers/…` |
| 3b. PUT sin If-Match | **Confirmado** para `PUT /customers/{id}` (`CustomerEndpoints.cs:93`) y `PUT /companies/{id}` (`CompanyEndpoints.cs:39`). Los agregados ya tienen `Version` como token de concurrencia (`CustomersDbContext.cs:233-235`, `CompaniesDbContext.cs:81`), pero `CustomerResponse` y `CompanyResponse` no la exponen y el frontend (`qep-frontend` en `develop`) no manda `If-Match` en esos PUT. **Descartado** `PUT /customers/{id}/company` (vínculo de empresa): es «sin If-Match» por decisión escrita (ruling P10, `CustomerEndpoints.cs:169-170`). | |
| 4. Conciliación Shopify | **Ajustado.** Los fallos permanentes (`ShopifyPayloadException`) ya no frenan (`ReconcileStore.cs:270-278`). Lo que frena es el `catch (Exception)` transitorio (`:279-286`): un pedido cuyo fallo «transitorio» es en realidad determinista deja `run.Failed > 0` y `:158-161` nunca mueve `last_reconciled_at`; cada corrida vuelve a traer desde el mismo punto y la ventana crece sin fin. También frena hoy una falla al reintentar un `Waiting` (`:139-156`), que no tiene que ver con la ventana. | `src/Modules/Shopify/Modules.Shopify.Application/ReconcileStore.cs` |
| 5. Búsqueda del POS | **Confirmado.** `PosProductLookup.SearchAsync` (`src/Bootstrapper/PosProductLookup.cs:38-39`) usa `IProductRepository.SearchAsync`, que trae `Aggregates()` (`ProductRepository.cs:31-35`: variantes **con escalas** y galería). El POS no usa las escalas (ninguna referencia en `PosProductLookup`/`CatalogVariantReads`) y descarta las variantes no vendibles en memoria (`PosProductLookup.cs:42-46`). Con hasta 2 048 variantes por producto (`ProductRepository.cs:183-186`), una página de 60 son cientos de miles de filas. La galería sí se usa (`CatalogVariantReads.ImageFileIdOf`, `:90-94`). | |

### Bloque A — Ai y Shopify

**A1. Carriles en `AiModelWorker` (Infrastructure de Ai).** `ExecuteAsync` lanza `ModelParallelism` carriles con
`Parallel.ForEachAsync(Enumerable.Range(0, n), new ParallelOptions { MaxDegreeOfParallelism = n, CancellationToken = stoppingToken }, …)`,
el mismo primitivo acotado de `ScheduledMessageWorker` y `CampaignDispatchWorker`. Cada carril tiene su `PeriodicTimer` y
llama a `DrainAsync` (que no cambia de semántica: un carril, hasta `BatchSize`, reclamo justo antes de correr). Todo lo del
carril va dentro de un `try` que sólo deja subir la cancelación del host, como `ScheduledMessageWorker.ExecuteOneAsync`
(«`Parallel.ForEachAsync` deja de programar iteraciones ante una excepción»). Es seguro correr trabajos a la vez: ya corren a
la vez entre réplicas, el reclamo es `FOR UPDATE SKIP LOCKED` (`AiRunPersistence.cs:64-79`) y hay un solo trabajo abierto por
sesión (`IX_model_jobs_session_open`, `AiRunModel.cs:94-95`). `AiWorkerOptions.ModelParallelism` (default 4), leído con
`Math.Max(1, …)` como el resto de esa clase.

- Descartado: un solo `Parallel.ForEachAsync` por tick sobre `BatchSize` trabajos. El tick espera al más lento y la réplica
  vuelve a quedar detrás del trabajo de 120 s en cuanto se agota el lote.
- Descartado (camino corto): `Task.WhenAll` sobre los trabajos reclamados sin tope; reclamar el lote entero de una vez
  (los últimos empezarían con el lease gastado, D-A20).
- Descartado: un tope de trabajos por tenant (equidad entre tenants). Es una mejora aparte; con carriles ya no hay bloqueo de
  cabeza de fila. Queda como decisión abierta.

**A2. Ventana con marca de agua en `ReconcileStore` (Application de Shopify).** `Run` guarda `LowWaterMark` (el menor
`snapshot.UpdatedAt` de los pedidos **traídos de la ventana** que fallaron transitoriamente) y `BlocksWindow` (una falla sin
`updated_at` conocido: la de `RecordPermanentFailureAsync` al guardar). Al final:

- sin fallas que cuenten: `RecordReconciledAsync(startedAt)` como hoy;
- con `LowWaterMark` y sin `BlocksWindow`: `RecordReconciledAsync(min(LowWaterMark, startedAt))`;
- con `BlocksWindow`: no se mueve (hoy).

`IShopifyReconcileLeases.RecordReconciledAsync` pasa a no retroceder nunca:
`UPDATE … SET last_reconciled_at = {at} WHERE tenant_id = … AND connection_id = … AND (last_reconciled_at IS NULL OR last_reconciled_at < {at})`.
Una corrida `Manual` con días de historial trae desde más atrás y su marca puede ser más vieja que la guardada: no la pisa.
La falla al reintentar un `Waiting` deja de contar para la ventana (sigue contando en `Failed` del log).

**A3. Pedidos apartados (Application + Infrastructure de Shopify, migración aditiva).** Puerto nuevo en Application
`IShopifyReconcileFailures`, todo método con `tenantId`:

- `RecordAsync(tenantId, connectionId, shopifyOrderId, updatedAt, errorType)` → devuelve las fallas seguidas para ese
  `updatedAt` (reinicia a 1 si el `updatedAt` cambió);
- `ClearAsync(tenantId, connectionId, shopifyOrderId)` al aplicar bien;
- `ListParkedAsync(tenantId, connectionId, threshold)` → los `(orderId, updatedAt)` con `failures >= threshold`.

En `ApplyAsync`, un pedido apartado cuyo `updatedAt` coincide con el registrado se trata como permanente: no se aplica, va
por `RecordPermanentFailureAsync` con el motivo `reconcile_parked: <tipo de la excepción>` (texto libre; `ShopifyLastErrorCodes`
lo normaliza a `shopify.order.sync_failed`, que el frontend ya traduce: sin contrato nuevo) y no frena la ventana. Al llegar
al umbral en esta corrida, igual. La tabla `shopify.reconcile_order_failures (tenant_id, connection_id, shopify_order_id, shopify_updated_at, failures, last_error_type, first_failed_at, last_failed_at)`,
PK `(tenant_id, connection_id, shopify_order_id)`, se escribe con SQL directo como `ShopifyRepositories.RecordReconciledAsync`
(un `INSERT … ON CONFLICT DO UPDATE`), fuera de la unidad de trabajo del pedido (que se descarta al fallar). Migración
`AddReconcileOrderFailures`: el `Up` sólo crea la tabla; el `Down` la quita (admitido). `ShopifyTenantDataPurger` la lista en
`Tables` y la borra antes de `stores`. `ShopifyReconcileOptions.MaxTransientFailuresPerOrder` (default 5).

- Descartado (camino corto): mover `last_reconciled_at` a `startedAt` aunque haya fallas. Pierde para siempre el pedido que
  falló si nadie lo vuelve a tocar.
- Descartado: contar las fallas en `ShopifyOrderMirror.Attempts`. Un pedido nuevo que falla no tiene fila (la unidad se
  descarta), y `Attempts` ya significa otra cosa (intentos de importación).
- Descartado: contador en memoria. Se pierde al reiniciar y no se comparte entre réplicas.

### Bloque B — WMS

**B1. `WmsEmptyBalancePruner` (Infrastructure de WMS, `Persistence/`).** La poda sale del worker a una clase de persistencia
interna (como `BalanceChangeQueue`), que repite hasta que un lote viene incompleto:

```sql
DELETE FROM wms.stock_balances b
 USING (SELECT id FROM wms.stock_balances
         WHERE on_hand = 0 AND reserved = 0
         ORDER BY id
         LIMIT {batch}
         FOR UPDATE SKIP LOCKED) taken
 WHERE b.id = taken.id AND b.on_hand = 0 AND b.reserved = 0
```

Nunca espera un candado del ledger, así que no puede cerrar un ciclo; lo que el ledger tiene tomado queda para la próxima
pasada. La repetición del filtro en el `DELETE` es defensiva (la fila ya está bloqueada por esta sentencia). Es un barrido de
sistema sobre todas las empresas, como `OperationReceipts.PurgeOlderThanAsync`: no recibe `tenantId` porque no es un
método de repositorio de un caso de uso, sino mantenimiento global (precedente: el `DELETE` actual y la purga de recibos).
No escribe saldos en el sentido del ledger: los borra en cero, como hoy (`WmsLayerTests` vigila el `DbSet`, que sigue sin
existir). `WmsWorkerOptions.HousekeepingBalanceBatchSize` con `[Range(1, 50_000)]`, default 1 000.

- Descartado (camino corto): subir el timeout o tomar los candados en orden de `StockKeyComparer` para un borrado global
  (seguiría esperando al ledger y reteniendo miles de filas).

**B2. Purga por lotes en `WmsTenantDataPurger`.** Un helper privado `DeleteInBatchesAsync(table, tenantId, keyColumns)` repite
`DELETE FROM wms.<t> WHERE (<clave>) IN (SELECT <clave> FROM wms.<t> WHERE tenant_id = {tenantId} LIMIT {batch})` hasta 0 filas,
cada lote en su propia sentencia (fuera de transacción, como hoy cada tabla), con el mismo orden de tablas del archivo. Para
`locations` e `incidents`, el subselect toma sólo hojas
(`… AND NOT EXISTS (SELECT 1 FROM wms.locations c WHERE c.parent_id = l.id)`), así cada lote respeta la FK `RESTRICT` del
padre. Las tablas con cascada (tareas → líneas, documentos → líneas) también van por lotes: el tamaño del lote acota lo que
arrastra la cascada. `LedgerBatchSize` y el lote del resto (`TableBatchSize`, 5 000) quedan como constantes internas del
purgador, y las pruebas los achican por un constructor interno (como lo hacen los demás purgadores con su tamaño fijo, el
repo no saca estos topes de configuración). La clave de cada tabla se lee del modelo (`id`, o la compuesta donde la haya);
el implementador la verifica tabla por tabla en `WmsDbContext`/migraciones.

- Descartado (camino corto): `TRUNCATE` o soltar particiones (mezclan empresas; `.claude/rules/wms.md` línea 15), subir
  `CommandTimeout`, o `DELETE … CASCADE`.
- Descartado: diferir las FK autorreferenciadas (`SET CONSTRAINTS … DEFERRED`): exige cambiar la FK a `DEFERRABLE` con una
  migración, y no hace falta.

### Bloque C — Customers, Companies y POS

**C1. Guardia del .xlsx compartida (BuildingBlocks.Infrastructure, carpeta `Excel/`).** Se extrae de
`ClosedXmlInitialBalanceSheetReader` (`:16-120`) a `SpreadsheetUploadGuard`: `Buffer(content, maxCompressed)` y
`EnsureWithinUncompressedLimit(buffer, maxUncompressed, maxEntries)`, que devuelven un veredicto
(`Ok | TooLarge | TooLargeUncompressed | NotASpreadsheet`) y no lanzan excepciones de módulo. WMS traduce el veredicto a su
`WmsDomainException` con los mismos textos de hoy (sus pruebas `ClosedXmlInitialBalanceSheetReaderTests` no cambian) y
Customers a `CustomersDomainException` (`customers.import.file_too_large`, `customers.import.file_invalid`). Topes de
Customers: 10 MB comprimido (el de hoy), 40 MB descomprimido, 100 entradas.

- Descartado (camino corto): copiar la guardia de WMS en Customers. Es el atajo «duplicar en vez de extraer».

**C2. Tope de filas (Application e Infrastructure de Customers).** `CustomerImportLimits(int MaxRows)` en Application,
registrado por Infrastructure desde la sección `Customers:Import` (`CustomerImportOptions`, `ValidateOnStart`, `MaxRows`
entre 1 y 100 000, default 10 000), igual que `AiWorkerOptions.ToTimings()` → `AiSessionTimings`
(`AiInfrastructureExtensions.cs:86-92`). `IExcelCustomerImporter.Parse` recibe el tope y deja de leer al pasar
`MaxRows` filas con datos (`ExcelCustomerImportFile.ExceedsRowLimit = true`, sin filas); el handler lanza
`CustomersDomainException("customers.import.too_many_rows", …)` antes de validar filas, como
`EmployeeImportAnalyzer.cs:71-75`.

- Descartado: constante fija como Hr (`HrImportColumns.MaxRows`): la tarjeta pide un valor por defecto que el owner pueda
  ajustar sin desplegar código; queda registrado como desviación del precedente de Hr.
- Descartado (camino corto): ocultar el límite sólo en el cliente.

**C3. `If-Match` en los PUT de cliente y de empresa (Api + Application).** Mismo contrato que el resto del repo: el endpoint
lee la versión con `RequireVersion` (428 sin header), el comando lleva `ExpectedVersion`, el handler compara
`entity.Version != command.ExpectedVersion` → `RequestConcurrencyException("concurrency.conflict", …)` (412 en
`ApiExceptionHandler.cs:201-202`), y la carrera entre lectura y guardado la cierra el token de concurrencia que ya existe
(`CustomersUnitOfWork.cs:57-62`, `CompaniesUnitOfWork.cs:31`). Customers usa el `RequireVersion` privado que ya tiene
`CustomerEndpoints.cs:741-765`; Companies.Api estrena `CompaniesIfMatch` (copia literal, como `CatalogIfMatch`,
`PurchasesIfMatch` y `WholesaleIfMatch`: Companies.Api no referencia Tenancy.Api, ruling B5). La respuesta del PUT escribe
`ETag: "<version>"` (como `CarrierEndpoints.CarrierResult`). `CustomerDto`/`CustomerResponse` y
`CompanyDto`/`CompanyResponse` suman `Version` (BFF: la pantalla necesita la versión que manda de vuelta sin pedir otra
cosa; el motivo va en el comentario del DTO).

- Descartado: `expectedVersion` en el cuerpo (como `PUT /products/{id}` de Catalog). La tarjeta nombra `If-Match`, el mismo
  archivo de Customers ya lo usa en la fusión, y el header es lo que el repo usa en los PUT recientes (Carrier, Tenancy).
- Descartado (camino corto): `If-Match` opcional. Dejaría la última escritura ganando para todo cliente que no lo mande, que
  es exactamente el defecto. **Consecuencia registrada:** el SPA actual no manda el header, así que tras desplegar este
  backend sin el frontend nuevo los dos PUT responden 428. Va la tarjeta `[frontend]` (ver Pasos C6) y el owner despliega
  los dos juntos.

**C4. Búsqueda del POS con lectura propia (Catalog + Bootstrapper).** `IProductRepository.SearchForSaleAsync(tenantId, search, categoryIds, page, pageSize)`:
mismo filtro y orden que `SearchAsync` con `isActive: true` (reusa `SearchQueryAsync`), `AsNoTracking`, `AsSplitQuery`, con
`Include(product => product.Variants.Where(variant => variant.IsActive))` y `Include(product => product.Gallery)`, **sin**
`PriceScales`. Es un grafo parcial de sólo lectura, como la consulta del Excel (`ProductRepository.cs:47-59`, «el Excel no
pinta la galería»); el comentario del método dice que el resultado no se guarda. `PosProductLookup.SearchAsync` lo usa; el
resto del adaptador no cambia.

- Descartado: proyectar a un tipo de lectura nuevo. `CatalogVariantReads` (compartido con Quotations) trabaja sobre
  `Product`/`ProductVariant`; reescribir el mapeo cambia más de lo que ahorra (mismo argumento de `ProductRepository.cs:50-52`).
- Descartado: topar las variantes por producto en la cuadrícula. Cambia lo que ve el cajero: decisión de producto abierta.

### Contratos HTTP que cambian (registrados, sin aprobación)

| Ruta | Cambio | Motivo |
| --- | --- | --- |
| `PUT /api/v1/tenants/{tenantId}/customers/{customerId}` | `If-Match` obligatorio: 428 `precondition.if_match_required` sin él, 412 `concurrency.conflict` si es viejo; `ETag` en la respuesta | Caso 3b: sin él gana la última escritura |
| `PUT /api/v1/tenants/{tenantId}/companies/{companyId}` | ídem | ídem |
| Toda respuesta `CustomerResponse` y `CompanyResponse` | campo nuevo `version` (entero) | la pantalla lo necesita para el `If-Match` |
| `POST /api/v1/tenants/{tenantId}/customers/import` | 422 nuevo `customers.import.too_many_rows`; 422 `customers.import.file_too_large` también por tamaño descomprimido | Caso 3a: DoS de memoria y tiempo |

### Decisiones abiertas del owner (con recomendación, no bloquean)

1. **Tope de filas de la importación:** recomiendo 10 000 (configurable en `Customers:Import:MaxRows`). La exportación topa en
   50 000 (`ExportCustomers.cs:62`), así que una empresa con más de 10 000 clientes no puede reimportar su exportación entera
   de una vez; subirlo alarga la petición (todo va en una unidad de trabajo).
2. **Umbral de pedidos apartados en la conciliación:** recomiendo 5 corridas seguidas (configurable).
3. **Paralelismo del modelo:** recomiendo 4 carriles por réplica (configurable); equidad por tenant queda para otra tarjeta.
4. **Tope de variantes por producto en la cuadrícula del POS:** recomiendo no toparlas ahora.

## 3. Código a imitar

| Pieza nueva | Imita |
| --- | --- |
| Carriles de `AiModelWorker` | `src/Modules/Messaging/Modules.Messaging.Infrastructure/ScheduledMessages/ScheduledMessageWorker.cs` (`Parallel.ForEachAsync` con `MaxDegreeOfParallelism`, `ExecuteOneAsync` con todo dentro del `try`) |
| `ModelParallelism` en opciones | `src/Modules/Ai/Modules.Ai.Infrastructure/AiModelWorker.cs` (`AiWorkerOptions`, `Math.Max(1, …)`) |
| `WmsEmptyBalancePruner` | `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/BalanceChangeQueue.cs` (`FOR UPDATE SKIP LOCKED` + `DELETE … USING taken`) |
| `HousekeepingBalanceBatchSize` | `src/Modules/Wms/Modules.Wms.Application/Inventory/WmsWorkerOptions.cs` y `WmsWorkerOptionsValidator.cs` |
| Purga por lotes de cada tabla | `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WmsTenantDataPurger.cs` (`PurgeLedgerAsync`) y `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingTenantDataPurger.cs` |
| `SpreadsheetUploadGuard` | `src/Modules/Wms/Modules.Wms.Infrastructure/Excel/ClosedXmlInitialBalanceSheetReader.cs` (se extrae de ahí) y `src/BuildingBlocks/BuildingBlocks.Infrastructure/Excel/ExcelCell.cs` (ubicación) |
| Tope de filas | `src/Modules/Hr/Modules.Hr.Application/EmployeeImportAnalyzer.cs` (`ImportTooManyRows`) |
| `CustomerImportLimits` desde opciones | `src/Modules/Ai/Modules.Ai.Infrastructure/AiInfrastructureExtensions.cs` (líneas 86-92, `ToTimings`) |
| `If-Match` en PUT de cliente | `src/Modules/Customers/Modules.Customers.Api/CustomerEndpoints.cs` (`MergeCustomersAsync` + `RequireVersion`) y `src/Modules/Quotations/Modules.Quotations.Api/CarrierEndpoints.cs` (`ETag`) |
| `CompaniesIfMatch` | `src/Modules/Catalog/Modules.Catalog.Api/CatalogIfMatch.cs` |
| Comparación de versión en el handler | `src/Modules/Customers/Modules.Customers.Application/CustomerNotes.cs` (líneas 168-172) |
| Marca de agua y apartados en la conciliación | `src/Modules/Shopify/Modules.Shopify.Infrastructure/Persistence/ShopifyRepositories.cs` (`RecordReconciledAsync`, SQL directo) |
| Migración aditiva de Shopify | la última migración de `src/Modules/Shopify/Modules.Shopify.Infrastructure/Persistence/Migrations/` que sólo crea una tabla |
| `SearchForSaleAsync` | `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/ProductRepository.cs` (consulta del Excel, líneas 47-59, grafo parcial sin galería) |
| Evidencia de API | `tests/Shared/ApiEvidence.cs` y su uso en `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/ServerErrorDetailApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: el `Up` nunca borra datos (la migración de Shopify sólo crea); TDD con RED y GREEN literales; no
  inventar (códigos de error: `customers.import.file_too_large`, `precondition.if_match_required` y `concurrency.conflict`
  existen; `customers.import.too_many_rows` es nuevo y se registra); commits con `Session:` y `Co-Authored-By:`; editar `.cs`
  con la herramienta de edición, nunca con `Set-Content`.
- `CLAUDE.md` § Specs, planes y contratos no piden aprobación: los contratos de la tabla de §2, el aviso por tocar
  `tests/ArchitectureTests/` (Pasos B3) y la desviación del precedente de Hr (C2) se nombran en el comentario de cierre.
- `CLAUDE.md` § Convenciones: BFF (la `version` en el DTO con su motivo); aislamiento de tenant 403, nunca 404, y todo método
  de repositorio con `tenantId` (`IShopifyReconcileFailures`, `SearchForSaleAsync`); ningún status armado a mano (412/428 por
  `ApiExceptionHandler`); traducir errores de base en Infrastructure.
- `CLAUDE.md` § Gotchas: `dotnet build … | tail` miente el exit code; un subagente en worktree usa rutas absolutas.
- `CLAUDE.md` § Verificación y § Ejecución de planes por bloques: el implementador corre sólo pruebas filtradas por nombre, nunca
  el gate; una revisión por bloque.
- `.claude/rules/wms.md` línea 15 (único `DELETE` del ledger, sin `TRUNCATE`, no reutilizar el ajuste), línea 16 (clave de
  `stock_balances`) y línea 47 (orden de candados del ledger; nadie escribe saldos fuera de `InventoryLedger`).
- `.claude/rules/shopify.md`: todo snapshot pasa por `ShopifyOrderIngestion.ApplyAsync` (los apartados no lo saltan: sólo no se
  aplican en la conciliación; el webhook y el reintento manual siguen por ahí).
- `.claude/rules/customers.md`: la importación crea etiquetas en tipo oración (no se toca); `Version++` del cliente
  (`Touch`) es lo que ahora compara el `If-Match`.
- `.claude/rules/ai-copiloto.md`: el trabajo de modelo se guarda antes de enviar y nunca se vuelve a pedir; los carriles no
  cambian el procesador.
- `.claude/rules/pruebas-y-entorno-local.md` líneas 16-20 (lógica nueva en `*.UnitTests`; Postgres sólo para lo que toca la
  base) y líneas 76-80 (endurecer una regla rompe pruebas que arman el cuerpo a mano: las que hacen PUT sin `If-Match`).
- `.claude/rules/quotations-pos-catalog.md`: Pos no depende de Catalog salvo por el adaptador de Bootstrapper.
- `.claude/rules/infra-valkey-sesiones.md`: no aplica directamente (ningún limitador ni caché cambia).

## 5. Archivos

Bloque A:

- `src/Modules/Ai/Modules.Ai.Infrastructure/AiModelWorker.cs` — `ModelParallelism` y carriles independientes.
- `tests/Modules/Ai/Modules.Ai.UnitTests/AiModelWorkerLanesTests.cs` (nuevo) — concurrencia y aislamiento de fallas.
- `src/Modules/Shopify/Modules.Shopify.Application/ReconcileStore.cs` — marca de agua, apartados, `Waiting` no frena.
- `src/Modules/Shopify/Modules.Shopify.Application/IShopifyReconcileFailures.cs` (nuevo) — puerto del contador.
- `src/Modules/Shopify/Modules.Shopify.Application/ShopifyLastErrorCodes.cs` — doc: el motivo `reconcile_parked: …`.
- `src/Modules/Shopify/Modules.Shopify.Infrastructure/Persistence/ShopifyRepositories.cs` — `RecordReconciledAsync` sin retroceso y la implementación del contador.
- `src/Modules/Shopify/Modules.Shopify.Infrastructure/Persistence/ShopifyDbContext.cs` — mapeo de `reconcile_order_failures`.
- `src/Modules/Shopify/Modules.Shopify.Infrastructure/Persistence/Migrations/<ts>_AddReconcileOrderFailures.cs` (+ Designer y snapshot) — sólo `CreateTable`.
- `src/Modules/Shopify/Modules.Shopify.Infrastructure/Persistence/ShopifyTenantDataPurger.cs` — tabla nueva en `Tables` y en el borrado.
- `src/Modules/Shopify/Modules.Shopify.Infrastructure/ShopifyInfrastructureExtensions.cs` — registro del puerto y `MaxTransientFailuresPerOrder`.
- Archivo de `ShopifyReconcileOptions` (donde viva hoy) — opción nueva.
- `tests/Modules/Shopify/Modules.Shopify.UnitTests/ReconcileStoreTests.cs` — marca de agua y apartados con fakes de los puertos.
- `tests/Modules/Shopify/Modules.Shopify.IntegrationTests/ShopifyReconcileFailuresTests.cs` (nuevo) — SQL del contador y del no-retroceso.
- `tests/Modules/Shopify/Modules.Shopify.IntegrationTests/ShopifyTenantDataPurgerTests.cs` — la tabla nueva se purga.

Bloque B:

- `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WmsEmptyBalancePruner.cs` (nuevo) — poda por lotes con `SKIP LOCKED`.
- `src/Modules/Wms/Modules.Wms.Infrastructure/Workers/WmsHousekeepingWorker.cs` — usa el podador.
- `src/Modules/Wms/Modules.Wms.Application/Inventory/WmsWorkerOptions.cs` — `HousekeepingBalanceBatchSize`.
- `src/Modules/Wms/Modules.Wms.Infrastructure/WmsInfrastructureExtensions.cs` — registro del podador.
- `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WmsTenantDataPurger.cs` — lotes en todas las tablas, hojas primero.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/WmsHousekeepingTests.cs` — lotes y fila bloqueada.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/WmsTenantDataPurgerTests.cs` — lotes chicos, jerarquía y reanudación.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` — evidencia de `WmsHousekeepingWorker` (texto y líneas).

Bloque C:

- `src/BuildingBlocks/BuildingBlocks.Infrastructure/Excel/SpreadsheetUploadGuard.cs` (nuevo) — guardia del .xlsx.
- `src/Modules/Wms/Modules.Wms.Infrastructure/Excel/ClosedXmlInitialBalanceSheetReader.cs` — usa la guardia.
- `src/Modules/Customers/Modules.Customers.Application/IExcelCustomerImporter.cs` — tope en `Parse` y `ExceedsRowLimit`.
- `src/Modules/Customers/Modules.Customers.Application/CustomerImportLimits.cs` (nuevo) — el tope que ve el handler.
- `src/Modules/Customers/Modules.Customers.Application/ImportCustomers.cs` — 422 `too_many_rows`.
- `src/Modules/Customers/Modules.Customers.Infrastructure/Excel/ClosedXmlCustomerImporter.cs` — guardia y corte de filas.
- `src/Modules/Customers/Modules.Customers.Infrastructure/CustomersInfrastructureExtensions.cs` — `CustomerImportOptions` y registro.
- `src/Modules/Customers/Modules.Customers.Application/UpdateCustomer.cs` — `ExpectedVersion` y comparación.
- `src/Modules/Customers/Modules.Customers.Application/CustomersDtos.cs` — `Version` en `CustomerDto`.
- `src/Modules/Customers/Modules.Customers.Api/CustomerEndpoints.cs` — `RequireVersion` en el PUT, `ETag`, `version` en `CustomerResponse`, `Produces` 412/428.
- `src/Modules/Companies/Modules.Companies.Application/UpdateCompany.cs` — `ExpectedVersion` y comparación.
- DTO de `Company` en `src/Modules/Companies/Modules.Companies.Application/` — `Version`.
- `src/Modules/Companies/Modules.Companies.Api/CompaniesIfMatch.cs` (nuevo) — lectura del header.
- `src/Modules/Companies/Modules.Companies.Api/CompanyEndpoints.cs` — PUT con `If-Match`, `ETag`, `version` en `CompanyResponse`.
- `src/Modules/Catalog/Modules.Catalog.Application/IProductRepository.cs` — `SearchForSaleAsync`.
- `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/ProductRepository.cs` — implementación.
- `src/Bootstrapper/PosProductLookup.cs` — usa `SearchForSaleAsync`.
- `tests/BuildingBlocks…` o `tests/Modules/Wms/Modules.Wms.UnitTests/ClosedXmlInitialBalanceSheetReaderTests.cs` — siguen verdes; pruebas propias de la guardia donde vivan las de `BuildingBlocks.Infrastructure` (si no hay proyecto, en `Modules.Customers.UnitTests`).
- `tests/Modules/Customers/Modules.Customers.UnitTests/Excel/ClosedXmlCustomerImporterLimitsTests.cs` (nuevo) — corte de filas y zip inflado.
- `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerStatusAndImportApiTests.cs` — 422 de filas con evidencia.
- `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerApiTests.cs` — 428/412/200 con evidencia; y toda prueba de Customers que haga ese PUT suma `If-Match`.
- `tests/Modules/Companies/Modules.Companies.IntegrationTests/CompanyWriteApiTests.cs` — 428/412/200 con evidencia; y toda prueba que haga el PUT de empresa suma `If-Match`.
- `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductSearchForSaleTests.cs` (nuevo) — lo que trae el método.
- `tests/Modules/Pos/Modules.Pos.IntegrationTests/PosVariantApiTests.cs` — la respuesta de la búsqueda no cambia.

## 6. Pasos

Cada tarea es un commit. El implementador corre sólo las pruebas que nombra el paso, filtradas con
`--filter "FullyQualifiedName~<Nombre>"`, y nunca `.\scripts\test-feature.ps1`. RED de compilación: la evidencia es el build.

### Bloque A — Ai y Shopify

1. **A1 (CA-1, CA-2).** RED: `AiModelWorkerLanesTests.AJobWaitingOnTheModelDoesNotHoldBackAnotherTenantsJob` (fake de
   `IAiModelJobs` con dos trabajos de tenants distintos; el doble del cliente del modelo —el borde— bloquea el primero con un
   `TaskCompletionSource`; afirma que el segundo termina mientras el primero sigue bloqueado) y
   `NeverRunsMoreJobsAtOnceThanModelParallelism` (cinco trabajos bloqueados, `ModelParallelism = 2`: el doble nunca ve más de 2
   llamadas abiertas) y `AJobThatThrowsDoesNotStopItsLane` (el primer trabajo lanza; el siguiente del mismo carril corre).
   GREEN: `ModelParallelism` y carriles en `AiModelWorker`. Las pruebas de `AgentSessionProcessorTests` que llaman
   `DrainAsync` siguen verdes sin tocarlas (`AgentSessionProcessorTests`). Commit `fix(ai): run model jobs in bounded parallel lanes`.
2. **A2 (CA-9).** RED: en `ReconcileStoreTests`, `AFailedOrderMovesTheWindowUpToItsUpdatedAt` (dos pedidos traídos, falla el
   de `updated_at` más viejo: el fake de leases recibe ese instante), `AFailureWithoutUpdatedAtKeepsTheWindow`,
   `AFailedWaitingRetryDoesNotHoldTheWindow`. En `ShopifyReconcileFailuresTests` (integración):
   `RecordReconciledNeverMovesTheWindowBack`. GREEN: `Run.LowWaterMark`/`BlocksWindow` y el `UPDATE` sin retroceso.
   Commit `fix(shopify): advance the reconcile window up to the oldest failed order`.
3. **A3 (CA-10, CA-12).** RED: `AnOrderFailingFiveRunsInARowIsParkedAndStopsHoldingTheWindow`,
   `AParkedOrderWithANewUpdatedAtIsRetried`, `AnOrderThatAppliesClearsItsFailures` (unitarias, fake del puerto);
   `ShopifyReconcileFailuresTests.CountsConsecutiveFailuresPerUpdatedAt` y `.ListsParkedOrdersOfTheConnectionOnly` (con
   `tenantId`, la otra empresa no aparece); `ShopifyTenantDataPurgerTests.ThePurgeRemovesReconcileOrderFailures`. GREEN:
   puerto, tabla, migración `AddReconcileOrderFailures` (revisar el `Up`: sólo `CreateTable` y su índice), purgador, opción.
   Commit `fix(shopify): park orders that keep failing the reconciliation`.

### Bloque B — WMS

4. **B1 (CA-3).** RED: `WmsHousekeepingTests.EmptyBalancesArePrunedInBatchesUntilNoneRemain` (con
   `HousekeepingBalanceBatchSize = 2` y 5 saldos en cero: los 5 se borran, `Balances = 5`; los ocupados quedan) y
   `AnEmptyBalanceLockedByAnotherTransactionIsSkippedNotAwaited` (otra conexión hace `SELECT … FOR UPDATE` de un saldo en
   cero y no confirma; `RunOnceAsync` termina antes de 5 s, ese saldo queda y los demás se borran; al soltarlo, la siguiente
   pasada lo borra). La prueba existente `EmptyBalancesArePrunedAndOccupiedOnesKept` sigue verde. GREEN: `WmsEmptyBalancePruner`,
   opción con `[Range]` y uso en el worker. Commit `fix(wms): prune empty balances in skip-locked batches`.
5. **B2 (CA-4).** RED: `WmsTenantDataPurgerTests.EveryTableIsPurgedInBatchesSmallerThanItsRows` (constructor interno con lote
   de 2; empresa sembrada con más de 2 filas en tareas, ubicaciones, novedades y saldos: no queda ninguna fila de la empresa
   y la otra conserva todas, con `TenantDataPurgerRows`), `NestedLocationsAndIncidentsAreDeletedLeavesFirst` (jerarquía de 4
   niveles de ubicaciones y novedad hija: no hay violación de FK) y `APurgeCutBetweenBatchesFinishesOnTheNextCall` (cancelación
   después del primer lote de una tabla; la segunda llamada deja la empresa vacía). Las cuatro pruebas existentes de la clase
   siguen verdes. GREEN: `DeleteInBatchesAsync`, hojas primero, constantes internas y constructor de prueba. Commit
   `fix(wms): purge every tenant table in bounded batches`.
6. **B3.** Actualizar la evidencia de `WmsHousekeepingWorker` en `MultiReplicaInventory.cs` (sigue `Idempotent`; cita el
   podador y su `SKIP LOCKED`). Prueba: `MultiReplicaInventoryTests` filtrada. Toca `tests/ArchitectureTests/`: se registra en
   el cierre. Commit `test(architecture): update housekeeping evidence in the multi-replica inventory`.

### Bloque C — Customers, Companies y POS

7. **C1 (CA-6).** RED: pruebas de `SpreadsheetUploadGuard`: `AZipThatInflatesPastTheLimitIsTooLarge` (entrada que declara poco
   y descomprime de más), `AZipWithTooManyEntriesIsNotASpreadsheet`, `ARealWorkbookPasses`; y
   `ClosedXmlCustomerImporterLimitsTests.AnInflatedWorkbookIsRejectedAsTooLargeBeforeOpeningIt` (lanza
   `customers.import.file_too_large`). `ClosedXmlInitialBalanceSheetReaderTests` sigue verde sin cambios. GREEN: extraer la
   guardia, usarla en WMS y en Customers. Commit `refactor(excel): share the spreadsheet upload guard` y luego
   `fix(customers): guard the uncompressed size of an imported workbook` (dos commits).
8. **C2 (CA-5).** RED: `ClosedXmlCustomerImporterLimitsTests.ReadingStopsAfterMaxRowsAndFlagsTheFile` (tope 3, hoja de 10
   filas con datos y 2 vacías: `ExceedsRowLimit` y sin filas) y `BlankRowsDoNotCountTowardsTheLimit`; en
   `CustomerStatusAndImportApiTests`: `ImportOverTheRowLimitIsRejectedWith422TooManyRows` (host con
   `Customers:Import:MaxRows = 3`, archivo de 4 filas: 422 `customers.import.too_many_rows`, ningún cliente creado), que deja
   **`Customers_import_excede_filas_devuelve_422.json`** con `ApiEvidence.WriteAsync`. GREEN: `CustomerImportLimits`,
   `CustomerImportOptions`, corte en el importador y 422 en el handler. Commit `fix(customers): cap the rows of a customer import`.
9. **C3 (CA-7).** RED en `CustomerApiTests`: `PutWithoutIfMatchReturns428` → **`Customers_put_sin_if_match_devuelve_428.json`**;
   `PutWithAStaleVersionReturns412AndChangesNothing` → **`Customers_put_version_vieja_devuelve_412.json`**;
   `PutWithTheCurrentVersionReturns200WithTheNewVersionAndETag` → **`Customers_put_con_if_match_devuelve_200.json`**; y
   `GetCustomerReturnsItsVersion`. GREEN: `ExpectedVersion`, comparación, `RequireVersion`, `ETag`, `Version` en DTO y
   respuesta. Después, las demás pruebas de Customers que hacen ese PUT suman `If-Match` (correrlas filtradas por clase una vez
   al final del bloque). Commit `fix(customers): require If-Match on the customer PUT`.
10. **C4 (CA-8).** RED en `CompanyWriteApiTests`: `PutWithoutIfMatchReturns428` → **`Companies_put_sin_if_match_devuelve_428.json`**;
    `PutWithAStaleVersionReturns412AndChangesNothing` → **`Companies_put_version_vieja_devuelve_412.json`**;
    `PutWithTheCurrentVersionReturns200WithTheNewVersionAndETag` → **`Companies_put_con_if_match_devuelve_200.json`**; y
    `GetCompanyReturnsItsVersion`. GREEN: `CompaniesIfMatch`, `ExpectedVersion`, comparación, `ETag`, `Version`. Las demás
    pruebas que hacen el PUT de empresa (también fuera de Companies, p. ej. harness que siembran por HTTP) suman `If-Match`.
    Commit `fix(companies): require If-Match on the company PUT`.
11. **C5 (CA-11).** RED: `ProductSearchForSaleTests.ReturnsOnlyActiveVariantsWithGalleryAndWithoutPriceScales` (producto con
    una variante inactiva, escalas y galería: el resultado trae sólo la activa, la galería y `PriceScales` vacío; mirar lo que
    devuelve el repositorio es lo que se prueba) y `UsesTheSameFilterOrderAndTotalAsTheCatalogSearch`; en
    `PosVariantApiTests`, `SearchResponseIsUnchangedForAProductWithScalesAndInactiveVariants` (mismos productos, variantes,
    precios e imagen que antes del cambio: escribir la prueba primero contra el código actual, verde, y que siga verde).
    GREEN: `SearchForSaleAsync` y su uso en `PosProductLookup`. Commit `perf(pos): search products without price scales or inactive variants`.
12. **C6.** Sin código: la sesión coordinadora crea la tarjeta `[frontend]` con `qcode-dev-ai:entregar-al-otro-repo`: mandar
    `If-Match: "<version>"` en `PUT …/customers/{id}` y `PUT …/companies/{id}` (la versión sale de `version` del GET o de la
    última respuesta), reaccionar al 412 (recargar y avisar) y al 428, y traducir `customers.import.too_many_rows` (el tope
    viaja en el `detail`). Despliegue conjunto: sin el frontend, los dos PUT responden 428.

Cobertura: CA-1 y CA-2 → paso 1; CA-3 → 4; CA-4 → 5; CA-5 → 8; CA-6 → 7; CA-7 → 9; CA-8 → 10; CA-9 → 2; CA-10 → 3;
CA-11 → 11; CA-12 → 3 (revisión del `Up`) y comentario de cierre. Evidencia: los siete `.json` de los pasos 8, 9 y 10, en
`TestResults/evidencia/`.

## 7. Atajos prohibidos

- Subir `CommandTimeout` (purga o poda) en vez de borrar por lotes; `TRUNCATE`, soltar particiones o `DELETE … CASCADE` en la
  purga; abrir el ajuste del ledger para otra tabla.
- Hacer la poda de saldos sin `SKIP LOCKED` («total, corre de noche») o tomando los candados en otro orden que el ledger.
- `Task.WhenAll` sobre los trabajos de IA sin tope, reclamar el lote entero antes de correrlo, o un `SemaphoreSlim` con
  `Task.Run` suelto en vez del primitivo acotado del repo.
- Mover `last_reconciled_at` a `startedAt` aunque haya fallas, o tragarse la excepción del pedido para que «no falle».
- Contar las fallas de conciliación en memoria o en `ShopifyOrderMirror.Attempts`.
- Un `If-Match` opcional, armar el 412/428 a mano en el endpoint, o comparar la versión sólo en memoria sin el token de
  concurrencia.
- Copiar la guardia del .xlsx en Customers en vez de extraerla; abrir el libro con ClosedXML antes de medirlo.
- Topar las filas sólo en el cliente, o leer la hoja entera y contar después.
- Proyectar el POS cambiando la forma de la respuesta, o topar las variantes de la cuadrícula sin decisión del owner.
- Pruebas tautológicas o acopladas: simular `ShopifyOrderIngestion`, la unidad de trabajo o el repositorio propio en vez de
  los puertos de borde; afirmar cuántas veces se llamó a algo interno.

## 8. Lo que queda al criterio del implementador

- Nombres internos (`RunLaneAsync`, `DeleteInBatchesAsync`, `LowWaterMark`), siempre que digan qué hacen.
- La clave de cada tabla de WMS en el subselect de lotes (verificada contra el modelo) y si algunas tablas chicas sin
  cascada se agrupan en un helper común; el tamaño exacto del lote de la purga (5 000 es el punto de partida).
- Si el tope de filas viaja en el `detail` del 422 o sólo en el mensaje (el código es el contrato).
- Dónde viven las pruebas de `SpreadsheetUploadGuard` si no hay proyecto de pruebas de `BuildingBlocks.Infrastructure`.
- El texto de los comentarios BFF en los DTO y de los mensajes de excepción (en inglés, como los vecinos).
- Cómo se espera el carril de IA en la prueba (tiempo de espera, sincronización), siempre sin `Task.Delay` fijos que la vuelvan
  frágil.
