# Catálogo: deuda de la importación de productos desde Excel (duplicaciones, carrera sin prueba y auditoría)

Tarjeta 551 — «Deuda: importación de productos desde Excel, duplicaciones, carrera sin prueba y endurecer la auditoría»
(<https://trello.com/c/qOh37B7G>). Rama `feature/catalog-import-debt`, parte de `develop` `d862c40b9`. Es una tarjeta Deuda: se
prueba antes del merge y no genera otra.

## 1. Qué y por qué

Pendientes de la tarjeta, literales (hallazgos no graves de la revisión de la rama `feature/catalog-products-excel-import`;
ninguno cambia el contrato):

> 1. Comparación de precios por moneda triplicada: `ExternallyManagedProducts.SamePrices`, `ExternallyManagedProducts.ChangedCurrencies` y `ProductImportAnalyzer.IsUnchanged` (src/Modules/Catalog/Modules.Catalog.Application/ExternallyManagedProducts.cs, ProductImportAnalyzer.cs ~l.559-560). Hacer que SamePrices sea `!ChangedCurrencies(...).Any()` y que IsUnchanged la reuse.
> 2. La lista de campos protegidos de Shopify vive dos veces en ExternallyManagedProducts.cs: `EnsureAllowed` y `ChangesFromImport`. Debe quedar una sola vez. Verificar si bloquear el cambio de estado del producto de Shopify desde el Excel es intencional (EnsureAllowed y DeactivateProduct no lo bloquean) — si no hay evidencia en código/spec 2026-12-18-catalog-products-excel-import-design.md, NO cambies comportamiento: regístralo como decisión pendiente del owner en la sección 8 y deja el comportamiento actual.
> 3. `(TenantId, FileName, SizeInBytes, Content)` viaja junto en PreviewProductImportCommand, ImportProductsCommand y ProductImportAnalyzer.AnalyzeAsync (ProductImportDtos.cs, ImportProducts.cs, PreviewProductImport.cs): crear un tipo «archivo subido».
> 4. `ExternalProductWriter.GalleryFileOf` pasó a internal y sólo lee Product/ProductVariant: llevarlo junto a `ProductVariantChanges` o al agregado.
> 5. `ClosedXmlProductImporter` copia MaxUncompressedBytes = 40 MB y MaxEntries = 100 de `ClosedXmlCustomerImporter`: compartirlos (p. ej. en `SpreadsheetUploadGuard`). Ojo con las capas: lo compartido debe vivir donde ambos módulos puedan referenciarlo sin romper tests/ArchitectureTests (mira dónde está SpreadsheetUploadGuard o equivalente y qué proyectos pueden referenciar qué). Si compartir exige una referencia nueva entre módulos, elige un BuildingBlock existente; anota el aviso «Requiere autorización del owner» que el gate pueda dar, sin frenar.
> 6. `ClosedXmlProductImporter.ReadSheet` recorre hasta LastRowUsed(): un .xlsx con una celda en la fila 1.048.576 cuesta ~1M filas. Cortar si lastRow pasa de maxRows*10 (o contar también filas en blanco). Decide la opción más segura que no cambie el contrato de respuesta y di qué código/respuesta da el corte usando los códigos de archivo que YA existen (no inventes códigos).
> 7. Pruebas duplicadas: `Workbook(...)`, `Upload(...)`, `CopPricing(...)` repetidos en tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductImportApiTests.cs y ProductImportAtomicityApiTests.cs: un helper compartido.
> 8. Sin prueba directa las carreras del guardado durante una importación (412 concurrency.conflict, 422 catalog.product.code_taken / catalog.variant.barcode_taken) ni el camino defensivo `invalid` del alta: agregar pruebas de integración. Mira la regla de CLAUDE.md sobre pruebas que pasan por la consulta previa del handler (hay que saltarla) y cómo se hicieron otras pruebas de carrera en Catalog.
> 9. Endurecer la auditoría: `AuditProjectionWorker` (src/Modules/Audit/Modules.Audit.Infrastructure/Messaging/AuditProjectionWorker.cs) no aparta un registro que falla (p. ej. 22001 por resource_id varchar(150)): un mensaje malo detiene la proyección de todos los tenants. Debe apartarlo/registrarlo sin detener el resto (revisa cómo el outbox/inbox del repo modela mensajes fallidos o dead letter; imita lo que ya existe, no inventes tablas ni migraciones: un Up nunca borra datos y una migración nueva exige alerta; si hace falta una migración, NO la planees: déjalo como decisión pendiente y resuélvelo sin ella). Y `ImportCustomers.cs` (~l.345) mete el nombre de archivo en el resourceId sin acotarlo: acotarlo igual que se corrigió en Catalog (commit f5820cfc2 «bound the import audit resource id to the column length»; léelo y reutiliza el mismo helper si existe).

Criterios de aceptación, literales:

> - Una sola comparación de precios por moneda y una sola lista de campos protegidos de Shopify, con las pruebas existentes de ExternallyManagedProducts y de la importación en verde.
> - El archivo subido viaja como un tipo y GalleryFileOf vive junto al agregado o a ProductVariantChanges.
> - Los topes del .xlsx se comparten entre clientes y productos, y una hoja con una celda suelta muy abajo no recorre un millón de filas.
> - Las pruebas de integración de la importación comparten sus helpers.
> - Hay prueba de la carrera (412 / código ocupado) en una importación.
> - Un registro de outbox que falla al proyectarse no detiene el resto de la auditoría, y la importación de clientes acota su resourceId.

Decisiones pendientes del owner según la tarjeta: ninguna. Contrato HTTP: no cambia (rutas, campos, códigos y permisos quedan
igual).

Prototipo: ninguno
Necesidad: ninguna
Evidencia: el contrato HTTP no cambia (son refactores internos, un rechazo más temprano con un código que ya existe,
`catalog.import.too_many_rows` / `customers.import.too_many_rows`, y un worker que deja de trabarse), pero **hay un cambio visible en
Clientes**: un archivo con una celda suelta más allá de diez veces el tope antes se importaba y ahora responde 422
`customers.import.too_many_rows`.

## 2. Diseño

Cuatro módulos: **Catalog** (Application, Infrastructure, Api), **Customers** (Application, Infrastructure), **Audit**
(Infrastructure) y dos **BuildingBlocks** que ya referencian todos (`BuildingBlocks.Application`, `BuildingBlocks.Infrastructure`).
**Ninguna referencia nueva entre proyectos:** `Modules.Catalog.Infrastructure` y `Modules.Customers.Infrastructure` ya referencian
`BuildingBlocks.Infrastructure` (sus `.csproj`), y `Modules.Catalog.Application` y `Modules.Customers.Application`,
`BuildingBlocks.Application`. Sin migración, sin permiso nuevo, sin código de error nuevo.

### Pieza 1 — Una sola comparación de precios por moneda (Catalog.Application)

`ExternallyManagedProducts` (`internal static class`) conserva `ChangedCurrencies` como la **única** comparación moneda por moneda
(normaliza con `Currencies.Normalize`, une las monedas pedidas con las guardadas y compara con `ProductVariant.PriceIn`).
`SamePrices` pasa a una línea y queda visible en el ensamblado:

```csharp
// Antes private; ahora la reusa ProductImportAnalyzer.IsUnchanged.
public static bool SamePrices(IReadOnlyDictionary<string, decimal>? requested, ProductVariant variant) =>
    !ChangedCurrencies(requested ?? EmptyPrices, variant).Any();
```

`ProductImportAnalyzer.IsUnchanged` reemplaza sus dos condiciones de precios (`input.Pricing.Prices.Count != variant.Prices.Count`
y el `variant.Prices.Any(...)`, líneas 559-560) por `|| !ExternallyManagedProducts.SamePrices(input.Pricing.Prices, variant)`.
Las escalas se siguen comparando ahí: no son precios por moneda.

Equivalencia verificada: con monedas del catálogo (el lector ya rechaza una moneda no soportada en `MapHeaders`, y
`ProductSheetColumns.TryParseBasePrice` la deja en mayúsculas), «mismo conteo y cada guardada igual» y «ninguna moneda de la unión
difiere» dan lo mismo. Lo nuevo para `IsUnchanged` es la normalización, que con esas claves no cambia nada.

- Descartada: **llevar la comparación al dominio** (`ProductVariant`). `Currencies.Normalize` vive en
  `Modules.Tenancy.Application`, que `Modules.Catalog.Domain` no puede referenciar (`CatalogLayerTests`).
- Descartada: **una clase nueva `ProductVariantPrices`**. La tarjeta pide reusar la de `ExternallyManagedProducts`, y una clase
  nueva para un método de una línea es una pieza más sin otro dueño.
- Camino corto descartado: dejar las tres y comentar «misma regla que…». Es la duplicación que la tarjeta cierra.

### Pieza 2 — Una sola lista de campos protegidos de Shopify (Catalog.Application)

Hoy `EnsureAllowed` (el `PUT`, sobre `UpdateProductCommand`) y `ChangesFromImport` (la importación, sobre `ProductVariantInput`)
repiten la lista: nombre, estado de variante, código de barras y precios base, cada una con su comparación. Queda **una sola
función privada** que compara lo pedido contra el `Product` guardado y devuelve los cambios a campos protegidos; las dos públicas
sólo traducen esos cambios a su forma de reportarlos (las claves del mapa `errors` del formulario o los `Field` de la fila del
Excel). Forma propuesta (los nombres los ajusta el implementador, la estructura no):

```csharp
// La lista, una sola vez (spec 2026-11-17 §5.5, plan D7; spec 2026-12-18 CA-11).
private enum ManagedField { Name, Kind, Options, DeletedVariants, VariantSet, ProductStatus, Code, Barcode, VariantStatus, Prices }

// Un cambio a un campo protegido. Index es la posición en lo pedido (para la clave Variants[i].… del PUT); VariantId, la variante
// guardada; Currency, sólo para Prices.
private readonly record struct ManagedChange(ManagedField Field, int? Index, Guid? VariantId, string? Currency);

// Lo pedido para una variante. null = «no lo dice, hereda lo guardado» (no es un cambio), como en ProductVariantChanges.
private readonly record struct RequestedVariant(
    Guid? Id, string? Code, string? Barcode, bool? IsActive, IReadOnlyDictionary<string, decimal>? Prices);

// null en kind, optionIds o isActive = «no se compara» (la importación no cambia el tipo ni las opciones; el PUT no trae el estado
// del producto).
private static List<ManagedChange> ProtectedChanges(
    Product product, string name, ProductKind? kind, IReadOnlyList<Guid>? optionIds, bool deletesVariants, bool? isActive,
    IReadOnlyList<RequestedVariant> variants);
```

- `EnsureAllowed(Product, UpdateProductCommand)`: arma los `RequestedVariant` desde `command.Variants` (con
  `Prices = row.Pricing is null ? null : row.Pricing.Prices ?? vacío`, `IsActive = row.IsActive`), pasa
  `optionIds: command.OptionIds ?? []` (el `null` del `PUT` hoy cuenta como «sin opciones», y así sigue), `isActive: null`, y
  traduce cada `ManagedChange` a la clave de hoy (`Name`, `Kind`, `OptionIds`, `DeletedVariantIds`, `Variants`,
  `Variants[i].Code`, `Variants[i].Barcode`, `Variants[i].IsActive`, `Variants[i].Pricing.Prices` — una sola por variante aunque
  cambien dos monedas). Mismo `CatalogDomainException` con el mismo código y mensaje.
- `ChangesFromImport(Product, string name, bool isActive, IReadOnlyList<ProductVariantInput>)`: arma los `RequestedVariant` desde
  los `ProductVariantInput` (todos con id, código guardado, estado y precios resueltos), pasa `kind: null`, `optionIds: null`,
  `deletesVariants: false`, `isActive` del plan, y traduce a `ImportChange` con los `Field` de hoy (`Name`, `Status` del producto,
  `Barcode`, `Status` de variante, `Prices.{moneda}` — una por moneda). Como la importación siempre manda todas las variantes
  guardadas con su código guardado (`ProductImportAnalyzer.TryPlanUpdate`), `Code` y `VariantSet` nunca salen ahí: el resultado
  es idéntico al de hoy.
- El orden de las claves del mapa y de los `ImportChange` no es contrato (el mapa es un diccionario y el análisis ordena sus
  errores en `Ordered`), pero conserva el de hoy para que ninguna prueba cambie.

**El estado del producto de Shopify desde el Excel: el bloqueo es intencional y se conserva.** Evidencia: el spec
`docs/superpowers/specs/2026-12-18-catalog-products-excel-import-design.md`, CA-11, lista «estado» entre lo que administra la
tienda («nombre, código de barras, precios base, estado» da `catalog.import.row.managed_externally`), y la prueba
`ProductImportAnalyzerTests.AShopifyProductRejectsProtectedChangesAndAcceptsTheRest` lo afirma (`3:managed_externally:Status`).
Que `EnsureAllowed` no lo mire es porque el `PUT` no trae el estado del producto (va por `POST …/activate|deactivate`), y que
`DeactivateProduct.cs` no lo bloquee es una diferencia que ya existía; se anota en §8, no se cambia.

- Descartada: **que `ChangesFromImport` arme un `UpdateProductCommand` y llame a `EnsureAllowed`.** El comando no tiene el
  estado del producto (perdería CA-11) ni da el detalle por moneda que la fila del Excel necesita (`Prices.COP`).
- Camino corto descartado: un comentario «mantener en sincronía con `EnsureAllowed`». Es la duplicación que la tarjeta cierra.

### Pieza 3 — El archivo subido como un tipo (Catalog.Application y Catalog.Api)

Tipo nuevo en Application, junto a los demás de la importación:

```csharp
/// <summary>El Excel subido a una ruta de importación de productos. <c>Content</c> es el stream del <c>IFormFile</c>, vivo
/// mientras dura el request. <c>FileName</c> vacío y <c>SizeInBytes</c> 0 son «no llegó archivo» (catalog.import.file_required).</summary>
public sealed record ProductImportFile(string FileName, long SizeInBytes, Stream Content);
```

- `PreviewProductImportCommand(Guid TenantId, ProductImportFile File)` e `ImportProductsCommand(Guid TenantId, ProductImportFile File)`.
- `ProductImportAnalyzer.AnalyzeAsync(Guid tenantId, ProductImportFile file, CancellationToken cancellationToken)`;
  `EnsureAcceptableFile(file.FileName, file.SizeInBytes)` y `importer.Read(file.Content, …)` por dentro.
- `ProductEndpoints.PreviewProductImportAsync` / `ImportProductsAsync`: `new ProductImportFile(file?.FileName ?? string.Empty,
  file?.Length ?? 0, content)`. Multipart, campo `file`, respuestas: igual.
- `TenantId` **no** entra al tipo: es el alcance de la autorización (`CatalogAuthorization.EnsureAuthorized`), no un dato del
  archivo.
- Descartada: **un `UploadedFile` en `BuildingBlocks.Application`.** El mismo trío viaja en Hr (`ImportEmployeesCommand`,
  `ImportMedicalExamsCommand`), ServiceContracts y Payroll; un tipo compartido con un solo usuario invita a migrar cuatro módulos
  fuera de esta tarjeta. Si el owner lo quiere, es su propia tarjeta (§8).

### Pieza 4 — `GalleryFileOf` junto a `ProductVariantChanges` (Catalog.Application)

`ExternalProductWriter.GalleryFileOf(Product, Guid?)` se mueve, igual, a `ProductVariantChanges` (`internal static class`, mismo
ensamblado): es lo que una variante guardada hereda cuando el pedido no la menciona, que es el trabajo de esa clase.

```csharp
// ProductVariantChanges
/// <summary>El archivo de la foto propia de una variante guardada (su GalleryImageId en la galería del producto), o null.</summary>
internal static Guid? GalleryFileOf(Product product, Guid? variantId)
```

Llamadores: `ExternalProductWriter` (dos), `ProductImportAnalyzer.TryPlanUpdate` (uno) y `UpdateProduct.KeptInactive`, que hoy
repite la misma búsqueda en línea (`variant.GalleryImageId is { } imageId ? product.Gallery.FirstOrDefault(...)?.FileId : null`)
y pasa a llamarla. `ProductMapping` y `Bootstrapper/CatalogVariantReads.cs` no se tocan: arman un diccionario por id para muchas
variantes y el segundo está en otro ensamblado.

- Descartada: **al agregado (`Product.GalleryFileIdOf`).** Agrega API pública al dominio para una lectura que sólo arma
  `ProductVariantRequest` en Application.

### Pieza 5 — Topes del .xlsx compartidos y corte de la hoja (BuildingBlocks.Infrastructure, Catalog.Infrastructure, Customers.Infrastructure)

`SpreadsheetUploadGuard` (`src/BuildingBlocks/BuildingBlocks.Infrastructure/Excel/`) ya es la guardia compartida y la usan los dos
importadores: los topes se mudan ahí y se borran las dos copias.

```csharp
// SpreadsheetUploadGuard
/// <summary>Lo que puede ocupar descomprimido el .xlsx de una importación de clientes o de productos. Un .xlsx de 1 MB comprimido
/// llegó a 1,5 GB al abrirse con ClosedXML; 40 MB deja un margen amplio sobre un archivo legítimo del tope de filas. La carga
/// inicial de WMS usa uno propio, más bajo.</summary>
public const int ImportMaxUncompressedBytes = 40 * 1024 * 1024;

/// <summary>Un .xlsx real trae una docena de partes; este tope frena los zips con miles de entradas vacías.</summary>
public const int ImportMaxEntries = 100;

/// <summary>Cuántas filas de hoja (con datos o en blanco) se admiten por cada fila con datos del tope.</summary>
public const int SheetRowsPerDataRow = 10;

/// <summary>Si la hoja, contando hasta su última fila usada, pasa de lo que el tope de filas admite con sus filas en blanco:
/// recorrerla costaría hasta un millón de filas para encontrar a lo sumo <paramref name="maxRows"/> con datos.</summary>
public static bool SpansTooManyRows(int lastRowUsed, int maxRows) =>
    lastRowUsed - 1L > (long)maxRows * SheetRowsPerDataRow;
```

**El corte (punto 6), la opción más segura:** antes del bucle, si `SpansTooManyRows(lastRow, maxRows)`, se rechaza el archivo
entero con el código de «demasiadas filas» que ya existe en cada módulo, sin recorrer nada:

- Productos (`ClosedXmlProductImporter.ReadSheet`): lanza `CatalogDomainException(ProductImportErrorCodes.TooManyRows, …)` →
  **422 `catalog.import.too_many_rows`**, el mismo de «más de 1000 filas» (el lector ya lanza `CatalogDomainException` con los
  códigos de archivo: `unreadable`, `too_large`, `header_mismatch`). Mensaje propuesto: «La hoja llega hasta la fila {lastRow}:
  borra las filas sobrantes del final (se admiten hasta {maxRows} filas con datos).»
- Clientes (`ClosedXmlCustomerImporter.ParseWorksheet`): devuelve `new ExcelCustomerImportFile(true, [], ExceedsRowLimit: true)`,
  lo mismo que hoy al pasar el tope → **422 `customers.import.too_many_rows`** desde `ImportCustomersHandler`.

Con un tope de 1000 filas se admiten hojas hasta la fila 10 001: una exportación no deja filas en blanco, así que ningún archivo
legítimo se acerca. Va también en Clientes porque el criterio de aceptación junta «clientes y productos» y el bucle es el mismo
(`worksheet.LastRowUsed()` en las dos); la regla vive una vez en la guardia.

- Descartada: **cortar el recorrido en `maxRows * 10` y seguir con lo leído.** Si la fila suelta tiene datos en una columna
  reconocida, se perdería en silencio: el archivo diría una cosa y la importación haría otra.
- Descartada: **contar las filas en blanco dentro del bucle.** Llega al mismo rechazo después de recorrer diez mil filas, y deja
  la regla repartida entre dos bucles.
- Camino corto descartado: copiar el chequeo en los dos importadores. Por eso vive en `SpreadsheetUploadGuard`.

### Pieza 6 — Helpers compartidos de las pruebas de la importación (Catalog.IntegrationTests)

`Workbook(...)`, `Upload(...)` y la constante `ExcelContentType` pasan a un `internal static class ProductImportFiles` nuevo en el
proyecto de integración; `CopPricing(decimal)` va a `ProductBodies` junto a `UsdPricing`, que es el lugar único de los cuerpos
(su comentario lo dice). `ProductImportApiTests`, `ProductImportAtomicityApiTests` y la clase nueva de la carrera usan esos; las
copias se borran.

### Pieza 7 — Pruebas de la carrera del guardado (Catalog.IntegrationTests)

La regla de CLAUDE.md («una prueba que pasa por la consulta previa del handler no ejercita la FK, hay que saltarla») aplica: si el
competidor escribe **antes** del request, el análisis lo ve y responde `rows_invalid` o un error de fila, nunca el 412 ni el 422 del
índice. La ventana real es entre el análisis y `SaveChangesAsync` dentro del mismo `ImportProductsHandler.HandleAsync`.

Clase nueva `ProductImportRaceApiTests`, con base y host propios (`StartDatabaseAsync` + `CatalogApiFactory(...).WithWebHostBuilder`,
porque registra un interceptor: no cabe en `SharedCatalogHost` según `.claude/rules/pruebas-y-entorno-local.md`). El host registra
un `SaveChangesInterceptor` de EF (`ConfigureDbContext<CatalogDbContext>(… options.AddInterceptors(competitor))`, como
`ProductListVariantCostsApiTests.CostQueryCounter`) que, **una sola vez** (`Interlocked.Exchange` antes de llamar, porque el
`HttpContext` fluye por `AsyncLocal` y el guardado del propio competidor también pasa por el interceptor) y sólo cuando el request
en curso es `POST …/catalog/products/import` (por `IHttpContextAccessor`), corre el competidor **por la API** antes de dejar seguir
el guardado de la importación. Así todo es real: el handler, `CatalogUnitOfWork`, el token de versión y los índices
`IX_product_variants_tenant_code` / `IX_product_variants_tenant_barcode`. El competidor va por la API, no por SQL, como
`ProductWriteApiTests.EditingAProductDeactivatedMidFlightIsRefusedInsteadOfOverwritingIt` («pasa por el dominio, que es quien
incrementa la versión»).

Tres casos, y en los tres se afirma además el todo o nada (la alta del archivo no quedó):

1. **412 `concurrency.conflict`:** el archivo cambia el precio de `VEL-001` y da de alta `NEW-001`; el competidor desactiva
   `VEL-001` (`POST …/products/{id}/deactivate`, sube `Version`).
2. **422 `catalog.product.code_taken`:** el archivo da de alta `NEW-001`; el competidor crea otro producto con `NEW-001`.
3. **422 `catalog.variant.barcode_taken`:** el archivo da de alta `NEW-002` con código de barras `7701`; el competidor crea otro
   producto con el código de barras `7701`.

**El camino `invalid` del alta no es alcanzable hoy, y no se fuerza.** Verificado en el código: para un alta sin opciones con una
sola variante, `Product.Create` sólo puede lanzar por nombre, código, código de barras o descripción largos o vacíos y por precio
negativo o moneda mal formada, y todo eso lo frena antes `ExcelProductRowRules` (`CodeMaxLength`, `NameMaxLength`,
`DescriptionMaxLength`, `BarcodeMaxLength`, `ProductImportCells.TryParsePrice` «de cero en adelante») o el lector
(`Currencies.IsSupported`). Probarlo exigiría un doble de `IValidator<ExcelProductRow>` que deje pasar filas inválidas: un doble de
una pieza propia, atajo de `atajos.md` § Pruebas. En su lugar se cubre por HTTP el `invalid` que sí se alcanza, el de la
actualización (`ProductVariantReferences.EnsureValid`: un producto con opciones al que el archivo deja sin variante activa), que
hoy sólo tiene prueba unitaria (`ProductImportAnalyzerTests.LeavingAProductWithOptionsWithoutAnyActiveVariantIsRejectedByTheDomainRule`).
El `catch` del alta se queda como red para una regla de dominio futura, con un comentario que diga que hoy ninguna fila llega ahí.

- Descartada: **por el repositorio, sin HTTP** (como `CatalogVariantPersistenceTests.SavingATakenCodeThrowsCodeTaken`). Esa ya
  prueba la traducción del índice; lo que falta es que la **importación** responda el 412/422 y no escriba nada, y eso sólo se ve
  por la ruta.
- Descartada: **dos requests en paralelo.** «Una carrera de dos requests no falla de forma reproducible» (`ProductWriteApiTests`).
- Camino corto descartado: un doble de `ICatalogUnitOfWork` que lance `RequestConcurrencyException`. No ejerce el token ni los
  índices reales.

### Pieza 8 — La proyección de auditoría aparta lo que no puede proyectar (Audit.Infrastructure)

Hoy `AuditProjectionWorker.ProcessBatchAsync` proyecta el lote en un `foreach` sin `try`: la primera excepción sale del lote, el
tick la loguea (`LogTickFailed`) y el siguiente tick vuelve a tomar el mismo mensaje primero (`OrderBy(OccurredAt)`). Un mensaje
malo detiene la auditoría de todos los tenants. (El comentario de la clase dice «una falla no bloquea el lote», y no es cierto.)

**Qué ya existe en el repo para un mensaje que falla:** `ClaimedOutboxConsumer` (reclamo, intentos y curva de reintento) necesita
las columnas `claimed_until` y `attempts` y `processed_at` anulable en el inbox (`IInboxEntry`); `audit.inbox_messages` no las
tiene (`AuditInboxMessage : ISimpleInboxEntry`, `ProcessedAt` no anulable). Adoptarlo exige una migración → **no se planea**
(§8, decisión del owner). Sin migración, el patrón del inbox simple ya resuelto en el repo es el de
`ChatbotMediaReleaseProcessor.ProcessPendingAsync` (Storage, también `SimpleInbox`):

- **un `try` por mensaje**: una falla se loguea con el id del mensaje, se limpia lo rastreado (`dbContext.ChangeTracker.Clear()`)
  y el lote sigue con el siguiente; el mensaje vuelve en el tick siguiente;
- **lo que reintentar no arregla se aparta**: se loguea y se marca procesado en el inbox **sin** escribir la entrada
  (`SimpleInbox.MarkProcessed` + `SaveChangesAsync`), como el «payload malformado» de `ReleasedPayload.TryParse`.

En la auditoría, «reintentar no lo arregla» es, y sólo es:

1. un payload que no se puede leer: las excepciones de `JsonDocument.Parse` y de los `GetProperty`/`GetGuid`/`GetDateTimeOffset`
   (`JsonException`, `KeyNotFoundException`, `FormatException`, `InvalidOperationException`), atrapadas **sólo alrededor del
   parseo** con un `TryParsePayload(string, out AuditEntry?, out Exception?)` como `ReleasedPayload.TryParse`;
2. una excepción de datos de Postgres al guardar: `DbUpdateException` cuyo `InnerException` es `PostgresException` con `SqlState`
   de la clase `22` («Data Exception»: `22001` valor demasiado largo para `resource_id varchar(150)`, `22P05`, `22021`…).
   Se clasifica en Infrastructure con Npgsql, como `CatalogUnitOfWork` (`PostgresErrorCodes`).

Todo lo demás (conexión perdida, timeout, `23505` porque otra réplica ya lo proyectó) se reintenta en el tick siguiente sin frenar
al resto. Un mensaje apartado **no se pierde**: su fila sigue en `platform.outbox_messages` (nadie borra los
`platform.audit.recorded.v1`; `BuyerHousekeepingWorker` sólo purga sus eventos de correo y de registro) y el log de error lleva su
id; reproyectarlo es borrar su fila de `audit.inbox_messages`.

Logs nuevos con `[LoggerMessage]` (argumentos sin llamadas: `CA1873`, `.claude/rules/build-y-despliegue.md`):

```csharp
[LoggerMessage(Level = LogLevel.Error,
    Message = "Audit projection set aside outbox message {MessageId}: it cannot be projected; it stays in the outbox.")]
private static partial void LogMessageSetAside(ILogger logger, Exception exception, Guid messageId);

[LoggerMessage(Level = LogLevel.Warning, Message = "Audit projection failed for outbox message {MessageId}; it will be retried.")]
private static partial void LogMessageFailed(ILogger logger, Exception exception, Guid messageId);
```

`ProcessBatchAsync` y `ProjectAsync` pasan a ser de instancia (necesitan `logger`); `LogTickFailed` se queda para lo que falle
fuera de un mensaje (armar el lote). Se corrige el comentario de la clase. El worker sigue `Noisy` en `MultiReplicaInventory` con
el mismo mecanismo (anti-join contra el inbox sin reclamar).

- Descartada: **truncar `resource_id` en la proyección.** Sólo cubre el `22001` y guarda un dato distinto del publicado sin que
  nadie se entere; el productor ya lo acota (pieza 9) y lo que se escape queda apartado y logueado.
- Descartada: **una tabla de mensajes muertos o columnas de intento.** Es migración; la tarjeta la prohíbe en este plan.
- Camino corto descartado: `catch (Exception)` que traga y sigue sin marcar ni loguear. Es «silenciar errores» de `atajos.md`.

### Pieza 9 — El `resourceId` de la importación de clientes, acotado con el mismo helper que Catalog (BuildingBlocks.Application)

El commit `f5820cfc2` lo resolvió en línea en `ImportProductsHandler` (`MaxAuditResourceIdLength = 120`); no hay helper. Para no
copiarlo en Customers, se extrae a `BuildingBlocks.Application`, que ya referencian los dos módulos de aplicación:

```csharp
namespace BuildingBlocks.Application;

/// <summary>
/// El <c>resourceId</c> de un evento <c>platform.audit.recorded.v1</c> termina en <c>audit.entries.resource_id</c>, varchar(150),
/// y la proyección de auditoría es una sola para todos los tenants. Un productor que arma el resourceId con texto del usuario (el
/// nombre de un archivo) lo pasa por acá.
/// </summary>
public static class AuditResourceIds
{
    public const int MaxLength = 150;

    /// <summary>
    /// <paramref name="head"/> recortado para que <c>head + tail</c> quepa en <see cref="MaxLength"/>; <paramref name="tail"/> (los
    /// conteos) se conserva entero. Nunca parte un par sustituto. Si <paramref name="tail"/> solo ya no cabe, se recorta también.
    /// </summary>
    public static string Fit(string head, string tail = "");
}
```

- `ImportProductsHandler`: `AuditResourceIds.Fit(analysis.FileName)`; se borra `MaxAuditResourceIdLength`. El tope pasa de 120 a
  150: varchar(150) cuenta caracteres, no bytes, y `Fit` nunca deja un sustituto suelto, así que el margen no cubría nada.
- `ImportCustomersHandler` (línea 346): `AuditResourceIds.Fit(fileName, $" (imported={imported.Count}, errors={errors.Count},
  companyChanged={companyChanged}, tagsCreated={tagsCreated})")`. Los conteos (decisión del owner 2026-11-16, en el comentario de
  ahí) se conservan siempre; lo que se recorta es el nombre.
- Descartada: **`Bound(string)` que corte el resourceId entero a 150.** En Clientes se comería los conteos, que son lo que el owner
  pidió auditar.
- Camino corto descartado: copiar el `const int` y el ternario en `ImportCustomers.cs`. Es «duplicar el helper».

## 3. Código a imitar

| Pieza nueva o cambiada | Archivo del repo que hace lo mismo |
| --- | --- |
| Una sola comparación compartida por dos caminos (pieza 1 y 2) | `src/Modules/Catalog/Modules.Catalog.Application/ExcelProductRowRules.cs` (`ProductImportCells`, «lo comparten las reglas de fila y el análisis, para que lo que una da por válido lo interprete el otro igual») |
| `ProductImportFile` (pieza 3) | `src/BuildingBlocks/BuildingBlocks.Infrastructure/Excel/SpreadsheetUploadGuard.cs` (`BufferedSpreadsheet`, record con el stream) y `ProductImportTemplateFile` en `src/Modules/Catalog/Modules.Catalog.Application/ProductImportDtos.cs` |
| `ProductVariantChanges.GalleryFileOf` (pieza 4) | `src/Modules/Catalog/Modules.Catalog.Application/ProductVariantChanges.cs` (`PricingOf`: lo que hereda una guardada) |
| Topes y corte en la guardia (pieza 5) | `src/BuildingBlocks/BuildingBlocks.Infrastructure/Excel/SpreadsheetUploadGuard.cs` (nació en WMS y se extrajo «para que la usen todos los importadores»); el rechazo, `ClosedXmlCustomerImporter.ParseWorksheet` («al pasar el tope se deja de leer») |
| `ProductImportFiles` y `ProductBodies.CopPricing` (pieza 6) | `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductBodies.cs` |
| `ProductImportRaceApiTests` (pieza 7) | `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductWriteApiTests.cs` (`EditingAProductDeactivatedMidFlightIsRefusedInsteadOfOverwritingIt`: competidor por la API, intercalado), `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductListVariantCostsApiTests.cs` (`CostQueryCounter`: interceptor de EF filtrado por el request con `IHttpContextAccessor`), `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductImportAtomicityApiTests.cs` (base propia, todo o nada) |
| `invalid` de la actualización por HTTP (pieza 7) | `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductImportApiTests.cs` (`PreviewListsValidRowsAndErrorsAndWritesNothing`) |
| Worker que aparta (pieza 8) | `src/Modules/Storage/Modules.Storage.Infrastructure/ChatbotMedia/ChatbotMediaReleaseProcessor.cs` (`ProcessPendingAsync`, `ReleasedPayload.TryParse`, `LogMalformedMessage`); la clasificación de Postgres, `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/CatalogUnitOfWork.cs` |
| Prueba del worker (pieza 8) | `tests/Modules/Audit/Modules.Audit.IntegrationTests/AuditRecordingTests.cs` (`OperationalAuditEventIsProjectedExactlyOnce`, `SeedAuditOutboxAsync`, `WaitForAuditCountAsync`) |
| `AuditResourceIds` (pieza 9) | `src/Modules/Catalog/Modules.Catalog.Application/ImportProducts.cs` (el recorte de `f5820cfc2`); helper estático de BuildingBlocks: `src/BuildingBlocks/BuildingBlocks.Application/StreamSlice.cs` |
| Pruebas de un helper de BuildingBlocks en un módulo | `tests/Modules/Customers/Modules.Customers.UnitTests/Excel/SpreadsheetUploadGuardTests.cs` («BuildingBlocks no tiene proyecto de pruebas propio») |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (ningún código de error nuevo: el corte usa
  `catalog.import.too_many_rows` y `customers.import.too_many_rows`); la autoridad es el código; el `Up` de una migración nunca
  borra datos (aquí no hay migración); commits con `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Specs, planes y contratos no piden aprobación: un aviso «Requiere autorización del owner» del gate no frena el
  merge; se registra en el cierre y aquí (§8).
- `CLAUDE.md` § Convenciones del backend: traducir errores de base va en Infrastructure (la clasificación `22xxx` del worker vive
  en `Modules.Audit.Infrastructure`); ningún status HTTP a mano en un handler; auditoría y outbox en la misma transacción (el
  `Publish` de las dos importaciones no se mueve); una FK `Restrict` responde `23001` y una prueba que pasa por la consulta previa
  del handler no ejercita el índice, hay que saltarla (pieza 7).
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición (sin mojibake en «Código», «Sí»); `dotnet build`
  sin pipe; `dotnet format --verify-no-changes` no es gate; en un worktree, rutas absolutas.
- `CLAUDE.md` § Verificación y § Ejecución de planes por bloques: el implementador corre sólo sus pruebas filtradas, nunca
  `.\scripts\test-feature.ps1`; un bloque, una revisión.
- `.claude/rules/quotations-pos-catalog.md`: la variante por defecto lleva el id del producto (no se toca `Product.Create`);
  borrar una variante es explícito (la importación manda todas las guardadas, y la lista única de la pieza 2 no lo cambia);
  `variant.Prices` es el precio base.
- `.claude/rules/customers.md`: la importación por Excel de clientes; el cambio en `ImportCustomers.cs` sólo toca el
  `resourceId` del evento de resumen y el lector, no las etiquetas ni las columnas.
- `.claude/rules/infra-valkey-sesiones.md` (aplica por `src/BuildingBlocks/**`): un consumidor de `platform.outbox_messages`
  escucha `DoorbellQueues.Outbox`; el worker ya lo hace y no cambia su bucle de `DoorbellPolling.RunAsync`.
- `.claude/rules/build-y-despliegue.md`: un log nuevo con argumento calculado rompe el build (`CA1873`, `CS9113`); un hosted service
  se clasifica en `MultiReplicaInventory` con su evidencia (archivo y línea): `AuditProjectionWorker` ya está y sigue `Noisy`. Sin
  cambios de paquetes: no se tocan lock files.
- `.claude/rules/pruebas-y-entorno-local.md`: lo nuevo y sin base va en `*.UnitTests`; una prueba con interceptor o workers que
  reclaman filas de toda la base levanta su propio host (`StartDatabaseAsync` + factory), no `SharedCatalogHost`; la prueba del
  `invalid` de la actualización sí cabe en el host compartido (tenant propio, sin nada global).
- `.claude/rules/sql-entre-modulos.md`: no aplica: nadie lee ni escribe columnas de otro módulo por nombre (la prueba de Audit
  inserta en `platform.outbox_messages` como ya lo hace `SeedAuditOutboxAsync`).
- `tests/ArchitectureTests/ArchitectureTests/CatalogLayerTests.cs`, `CustomersLayerTests.cs` y `AuditLayerTests.cs`: Application
  no referencia EF Core ni Npgsql (la clasificación de Postgres queda en Infrastructure).
- `tests/ArchitectureTests/ArchitectureTests/InboxOutboxConsolidationTests.cs`: el worker sigue marcando con
  `SimpleInbox.MarkProcessed`, sin armar su propia fila del inbox.

## 5. Archivos

Catalog — Application (`src/Modules/Catalog/Modules.Catalog.Application/`):

- `ExternallyManagedProducts.cs` (modificar) — la lista única de campos protegidos (`ProtectedChanges`) y `SamePrices` sobre
  `ChangedCurrencies`, visible para el análisis.
- `ProductImportAnalyzer.cs` (modificar) — `AnalyzeAsync(Guid, ProductImportFile, CancellationToken)`, `IsUnchanged` reusa
  `SamePrices`, `ProductVariantChanges.GalleryFileOf` y el comentario del `catch` del alta.
- `ProductImportFile.cs` (nuevo) — el record del archivo subido.
- `PreviewProductImport.cs` (modificar) — `PreviewProductImportCommand(Guid TenantId, ProductImportFile File)`.
- `ImportProducts.cs` (modificar) — `ImportProductsCommand(Guid TenantId, ProductImportFile File)` y `AuditResourceIds.Fit`.
- `ProductVariantChanges.cs` (modificar) — recibe `GalleryFileOf`.
- `ExternalProductWriter.cs` (modificar) — pierde `GalleryFileOf` y llama a la de `ProductVariantChanges`.
- `UpdateProduct.cs` (modificar) — `KeptInactive` llama a `ProductVariantChanges.GalleryFileOf`.
- `IExcelProductImporter.cs` (modificar) — el comentario de `IExcelProductImporter` suma `catalog.import.too_many_rows` por una
  hoja que llega demasiado abajo.

Catalog — Infrastructure y Api:

- `src/Modules/Catalog/Modules.Catalog.Infrastructure/Excel/ClosedXmlProductImporter.cs` (modificar) — topes de
  `SpreadsheetUploadGuard` y rechazo por `SpansTooManyRows` antes del bucle.
- `src/Modules/Catalog/Modules.Catalog.Api/ProductEndpoints.cs` (modificar) — arma `ProductImportFile` en las dos rutas.

Customers:

- `src/Modules/Customers/Modules.Customers.Application/ImportCustomers.cs` (modificar) — `resourceId` del resumen por
  `AuditResourceIds.Fit`.
- `src/Modules/Customers/Modules.Customers.Infrastructure/Excel/ClosedXmlCustomerImporter.cs` (modificar) — topes de
  `SpreadsheetUploadGuard` y `ExceedsRowLimit` por `SpansTooManyRows` antes del bucle.

Audit:

- `src/Modules/Audit/Modules.Audit.Infrastructure/Messaging/AuditProjectionWorker.cs` (modificar) — `try` por mensaje, aparta lo
  irrecuperable, logs y comentario corregido.

BuildingBlocks:

- `src/BuildingBlocks/BuildingBlocks.Infrastructure/Excel/SpreadsheetUploadGuard.cs` (modificar) — `ImportMaxUncompressedBytes`,
  `ImportMaxEntries`, `SheetRowsPerDataRow` y `SpansTooManyRows`.
- `src/BuildingBlocks/BuildingBlocks.Application/AuditResourceIds.cs` (nuevo) — `MaxLength` y `Fit`.

Pruebas:

- `tests/Modules/Catalog/Modules.Catalog.UnitTests/ExternallyManagedProductsTests.cs` (modificar) — caracterización de la moneda
  en minúscula (pieza 1).
- `tests/Modules/Catalog/Modules.Catalog.UnitTests/ProductImportAnalyzerTests.cs` (modificar) — `ProductImportFile` en
  `AnalyzeAsync`, caracterización de precios en `IsChanged` y de la foto propia.
- `tests/Modules/Catalog/Modules.Catalog.UnitTests/ImportProductsHandlerTests.cs` (modificar) — comandos con `ProductImportFile`.
- `tests/Modules/Catalog/Modules.Catalog.UnitTests/ProductVariantChangesTests.cs` (modificar) — `GalleryFileOf`.
- `tests/Modules/Catalog/Modules.Catalog.UnitTests/ClosedXmlProductImporterTests.cs` (modificar) — el corte de la hoja.
- `tests/Modules/Customers/Modules.Customers.UnitTests/Excel/ClosedXmlCustomerImporterLimitsTests.cs` (modificar) — el corte de
  la hoja en Clientes.
- `tests/Modules/Customers/Modules.Customers.UnitTests/Excel/SpreadsheetUploadGuardTests.cs` (modificar) — `SpansTooManyRows` y
  los topes compartidos.
- `tests/Modules/Customers/Modules.Customers.UnitTests/AuditResourceIdsTests.cs` (nuevo) — `Fit` (largo, cola conservada, par
  sustituto).
- `tests/Modules/Customers/Modules.Customers.UnitTests/ImportCustomersCompanyTests.cs` (modificar) — el `resourceId` acotado con
  los conteos; el `Bed` gana un `ImportAsync` con nombre de archivo.
- `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductImportFiles.cs` (nuevo) — `Workbook`, `Upload`,
  `ExcelContentType`.
- `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductBodies.cs` (modificar) — `CopPricing`.
- `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductImportApiTests.cs` (modificar) — usa los helpers; prueba del
  `invalid` de la actualización.
- `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductImportAtomicityApiTests.cs` (modificar) — usa los helpers.
- `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductImportRaceApiTests.cs` (nuevo) — las tres carreras.
- `tests/Modules/Audit/Modules.Audit.IntegrationTests/AuditRecordingTests.cs` (modificar) — el mensaje apartado; el seed devuelve
  el id del mensaje.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` (modificar, sólo la línea citada) — la evidencia de
  `AuditProjectionWorker` apunta a la línea nueva del anti-join (ver §8).

Todas las rutas a modificar existen; las nuevas van en carpetas que existen.

## 6. Pasos

Tres bloques, siete tareas, un implementador. Cada tarea es su commit. Comandos de prueba (en Windows, las de integración llevan
`-e DOCKER_HOST=npipe://./pipe/kiri`; en el Mac, Docker Desktop sin nada más):

- `CU` = `dotnet test tests/Modules/Catalog/Modules.Catalog.UnitTests/Modules.Catalog.UnitTests.csproj`
- `CI` = `dotnet test tests/Modules/Catalog/Modules.Catalog.IntegrationTests/Modules.Catalog.IntegrationTests.csproj`
- `KU` = `dotnet test tests/Modules/Customers/Modules.Customers.UnitTests/Modules.Customers.UnitTests.csproj`
- `AI` = `dotnet test tests/Modules/Audit/Modules.Audit.IntegrationTests/Modules.Audit.IntegrationTests.csproj`

Antes de empezar, una corrida de referencia de lo que cada bloque caracteriza (deben estar en verde sobre `develop`):
`CU --filter "FullyQualifiedName~ExternallyManagedProductsTests|FullyQualifiedName~ProductImportAnalyzerTests|FullyQualifiedName~ImportProductsHandlerTests|FullyQualifiedName~ExternalProductWriterTests|FullyQualifiedName~ProductVariantChangesTests|FullyQualifiedName~ClosedXmlProductImporterTests"`.

### Bloque 1 — Catalog Application: precios, campos protegidos, archivo subido y foto (puntos 1 a 4)

Las tres tareas tocan `ExternallyManagedProducts.cs` y `ProductImportAnalyzer.cs`: van juntas.

**Tarea 1 — Una comparación de precios y una lista de campos protegidos (puntos 1 y 2).** Refactor sin cambio de comportamiento.

1. Prueba primero (caracterización nueva, verde antes y después):
   - `ExternallyManagedProductsTests.APriceWrittenWithALowercaseCurrencyIsNotAChange` — un producto de Shopify con `COP 30000`
     y un `PUT` que manda `Pricing.Prices = { ["cop"] = 30000m }` no lanza. Protege la normalización que `SamePrices` gana de
     `ChangedCurrencies`.
   - `ProductImportAnalyzerTests.ChangingOnlyTheUsdPriceMarksTheUpdateAsChanged` — producto propio con `COP 45000` y
     `USD 12.5`; el archivo trae las dos columnas y sólo cambia `USD` a `13`: un solo update con `IsChanged == true` y
     `Variants[0].Pricing.Prices["USD"] == 13m`; con `USD 12.5`, `IsChanged == false`.
   - Las existentes que deben seguir verdes sin tocarlas: todas las de `ExternallyManagedProductsTests` (`RenamingAnImportedProductPointsAtName`,
     `ChangingAPriceOfAnImportedVariantPointsAtTheRow`, `ChangingCodeBarcodeOrActiveOfAnImportedVariantPointsAtEachField`,
     `ARowWithoutPricingOrActiveInheritsAndIsAllowed`, `AddingOrDeletingAVariantIsRejected`, `ChangingTheOptionsIsRejected`,
     `AShopifyProductCannotChangeKind`…), `ProductImportAnalyzerTests.AShopifyProductRejectsProtectedChangesAndAcceptsTheRest`,
     `AShopifyProductAcceptsDescriptionTaxRateInventoryAndExistingScaleDiscounts`, `TheExportedWorkbookRoundTripsWithoutChanges`
     y la de integración `ProductManagedExternallyApiTests`.
2. Cambio: `SamePrices => !ChangedCurrencies(requested ?? vacío, variant).Any()` (público dentro de la clase `internal`);
   `IsUnchanged` la usa en lugar de sus dos condiciones de precios; `ProtectedChanges` privada con la lista única y
   `EnsureAllowed` / `ChangesFromImport` como traductores (§2 pieza 2). Comentario de `ChangesFromImport` sin «con la misma lista
   que EnsureAllowed»: ahora es la misma.
3. Comandos: `CU --filter "FullyQualifiedName~ExternallyManagedProductsTests|FullyQualifiedName~ProductImportAnalyzerTests"` y
   `CI --filter "FullyQualifiedName~ProductManagedExternallyApiTests"`.

**Tarea 2 — El archivo subido como un tipo (punto 3).** Refactor sin cambio de comportamiento.

1. Prueba primero (caracterización existente, verde antes y después): `ProductImportAnalyzerTests.RejectsAMissingFileAWrongExtensionAndADeclaredSizeOverTenMegabytes`
   (el caso `null` de nombre pasa a `string.Empty`, que es lo que manda la ruta sin archivo; los otros tres casos, igual),
   `ImportProductsHandlerTests` entera (`ImportCommand()` y `PreviewCommand()` arman `new ProductImportFile("productos.xlsx",
   2048, Stream.Null)`; `ALongFileNameIsBoundedInTheAuditResourceIdAndAShortOneIsKept` con el nombre largo en el tipo) y, por
   HTTP, `ProductImportApiTests.FileErrorsAnswer422WithTheirCode`.
2. Cambio: `ProductImportFile` nuevo; los dos comandos y `AnalyzeAsync(Guid tenantId, ProductImportFile file, CancellationToken)`;
   las dos rutas de `ProductEndpoints` arman el tipo.
3. Comandos: `CU --filter "FullyQualifiedName~ProductImportAnalyzerTests|FullyQualifiedName~ImportProductsHandlerTests"` y
   `CI --filter "FullyQualifiedName~ProductImportApiTests.FileErrorsAnswer422WithTheirCode"`.

**Tarea 3 — `GalleryFileOf` junto a `ProductVariantChanges` (punto 4).** Refactor sin cambio de comportamiento.

1. Prueba primero (caracterización nueva, verde antes y después): `ProductImportAnalyzerTests.AnUpdateKeepsTheOwnPhotoOfEachVariant`
   — un producto propio con dos fotos en la galería y su variante apuntando a la segunda (`ProductVariantInput.GalleryFileId`
   al crearlo); el archivo cambia su precio: el update planeado trae `Variants[0].GalleryFileId` igual al archivo de la segunda
   foto. Y, como hoy ni `ExternalProductWriter` ni `UpdateProduct.KeptInactive` tienen prueba directa de la foto que heredan,
   `ProductVariantChangesTests.GalleryFileOfIsTheFileOfTheVariantsOwnPhotoOrNull` (la clase ya prueba `ProductVariantChanges`
   directo, por `InternalsVisibleTo`): el archivo de la foto propia; `null` sin foto propia, con `variantId` `null` y con un id que
   no es del producto. Se escribe contra `ExternalProductWriter.GalleryFileOf` (verde) y se cambia a la nueva ubicación en el
   mismo commit del movimiento. Existentes que siguen verdes: `ExternalProductWriterTests` (unitarias e integración) y
   `ProductVariantDeletionApiTests`.
2. Cambio: mover `GalleryFileOf` a `ProductVariantChanges` (`internal static`), cambiar sus tres llamadores y usarla en
   `UpdateProduct.KeptInactive`.
3. Comandos: `CU --filter "FullyQualifiedName~ProductImportAnalyzerTests|FullyQualifiedName~ExternalProductWriterTests|FullyQualifiedName~ProductVariantChangesTests"`
   y `CI --filter "FullyQualifiedName~ExternalProductWriterTests|FullyQualifiedName~ProductVariantDeletionApiTests"`.

### Bloque 2 — Excel: topes, corte de la hoja, helpers y carrera (puntos 5 a 8)

**Tarea 4 — Topes compartidos y corte de la hoja (puntos 5 y 6).**

1. Prueba primero:
   - Rojas (comportamiento nuevo):
     - `SpreadsheetUploadGuardTests.ASheetSpanningMoreThanTenRowsPerDataRowIsTooLong` — `SpansTooManyRows(lastRowUsed: 22,
       maxRows: 2)` es `true`, `SpansTooManyRows(21, 2)` es `false` y `SpansTooManyRows(1_048_576, 1000)` es `true`. Rojo:
       no compila hasta que existe (registra la salida del compilador como RED).
     - `ClosedXmlProductImporterTests.RejectsASheetWhoseLastUsedRowIsFarBelowTheRowLimit` — libro con encabezados, una fila de
       datos en la 2 y un texto suelto en la fila `1_048_576` de una columna que no se reconoce (`Notas`): `Reject(...)` da
       `catalog.import.too_many_rows`. Rojo hoy: el lector recorre el millón de filas, salta la suelta (en blanco para él) y
       devuelve una fila, así que no lanza.
     - `ClosedXmlProductImporterTests.AcceptsBlankRowsWithinTheAllowance` — `maxRows: 2`, datos en la 2 y en la 21: devuelve las
       dos filas. (Verde también antes: fija el borde.)
     - `ClosedXmlCustomerImporterLimitsTests.ASheetWhoseLastUsedRowIsFarBelowTheLimitIsFlaggedWithoutReadingIt` — una fila de
       datos en la 2 y una celda suelta en la `1_048_576`, `maxRows: 3`: `ExceedsRowLimit` es `true` y `Rows` vacío. Rojo hoy:
       devuelve `ExceedsRowLimit == false`.
   - Caracterización (verdes antes y después): `ClosedXmlProductImporterTests.RejectsAZipThatGrowsOverTheUncompressedLimit`,
     `StopsReadingOneRowPastTheLimit`, `SkipsBlankRows`; `ClosedXmlCustomerImporterLimitsTests.AnInflatedWorkbookIsRejectedAsTooLargeBeforeOpeningIt`,
     `AZipWithTooManyEntriesIsNotAWorkbook`, `BlankRowsDoNotCountTowardsTheLimit`, `ReadingStopsAfterMaxRowsAndFlagsTheFile`;
     y `tests/Modules/Wms/Modules.Wms.UnitTests/ClosedXmlInitialBalanceSheetReaderTests.cs` (WMS conserva sus topes propios).
2. Cambio: constantes y `SpansTooManyRows` en `SpreadsheetUploadGuard`; los dos importadores borran sus `MaxUncompressedBytes` y
   `MaxEntries` y pasan `SpreadsheetUploadGuard.ImportMaxUncompressedBytes` / `ImportMaxEntries`; los dos chequean
   `SpansTooManyRows(lastRow, maxRows)` justo después de calcular `lastRow`. Comentario de `IExcelProductImporter`.
3. Comandos: `KU --filter "FullyQualifiedName~SpreadsheetUploadGuardTests|FullyQualifiedName~ClosedXmlCustomerImporterLimitsTests"`,
   `CU --filter "FullyQualifiedName~ClosedXmlProductImporterTests"` y
   `dotnet test tests/Modules/Wms/Modules.Wms.UnitTests/Modules.Wms.UnitTests.csproj --filter "FullyQualifiedName~ClosedXmlInitialBalanceSheetReaderTests"`.

**Tarea 5 — Helpers compartidos y pruebas de la carrera (puntos 7 y 8).**

1. Prueba primero:
   - Caracterización del movimiento de helpers (verdes antes y después): `ProductImportApiTests` entera y
     `ProductImportAtomicityApiTests.AFailureWhileSavingLeavesNothingWritten`.
   - Nuevas, en `ProductImportRaceApiTests` (cada una con su base, `StartDatabaseAsync`; el interceptor del §2 pieza 7):
     - `AVersionChangedWhileImportingAnswers412AndWritesNothing` — sembrado `VEL-001` en `COP 45000`; archivo
       `VEL-001 → 50000` y alta `NEW-001`; competidor `POST …/products/{id}/deactivate`. Afirma: `412` con `code`
       `concurrency.conflict`; `NEW-001` no existe; `VEL-001` sigue en `45000` e inactivo (lo del competidor queda).
     - `ACodeTakenWhileImportingAnswers422CodeTakenAndWritesNothing` — archivo con altas `NEW-001` y `NEW-002`; competidor crea
       «Otro» con `NEW-001`. Afirma: `422` con `code` `catalog.product.code_taken`; `NEW-002` no existe; `NEW-001` existe una
       sola vez y es «Otro».
     - `ABarcodeTakenWhileImportingAnswers422BarcodeTakenAndWritesNothing` — archivo con columna `Código de barras` y altas
       `NEW-001` (sin barras) y `NEW-002` con `7701`; competidor crea `OTH-001` con barras `7701`. Afirma: `422` con `code`
       `catalog.variant.barcode_taken`; `NEW-001` y `NEW-002` no existen.
     Estas pruebas cubren comportamiento que ya existe (`CatalogUnitOfWork`), así que pasan a la primera. **Su RED es de
     control:** corre cada una una vez con el competidor apagado (el interceptor no llama al delegado) y registra la falla
     literal (`200` en vez de `412`/`422`); eso prueba que la prueba depende de la carrera y no pasa por construcción. Después
     se prende y queda verde.
   - Nueva, en `ProductImportApiTests` (host compartido, tenant propio de la clase):
     `PreviewMarksAsInvalidAnUpdateTheDomainRejects` — producto con opción de tallas y variantes `S` y `M` activas; el archivo
     trae las dos filas con `Estado` «Inactivo»: la vista previa responde `200` con las dos filas en `errors` y `code`
     `catalog.import.row.invalid`, y la confirmación `422 catalog.import.rows_invalid` sin cambiar la versión. Verde a la primera
     (caracteriza por HTTP lo que la unitaria ya prueba); su RED de control: cambia una fila a «Activo» y la prueba falla.
2. Cambio: `ProductImportFiles.cs` (nuevo) y `ProductBodies.CopPricing`; borrar las copias en `ProductImportApiTests` y
   `ProductImportAtomicityApiTests`; `ProductImportRaceApiTests.cs` (nuevo); el comentario del `catch` del alta en
   `ProductImportAnalyzer.PlanCreate` dice que ninguna fila llega hoy ahí y por qué.
3. Comandos: `CI --filter "FullyQualifiedName~ProductImportApiTests|FullyQualifiedName~ProductImportAtomicityApiTests|FullyQualifiedName~ProductImportRaceApiTests"`.

### Bloque 3 — Auditoría: resourceId acotado y proyección que aparta (punto 9)

**Tarea 6 — `AuditResourceIds.Fit` en las dos importaciones.**

1. Prueba primero:
   - Roja: `ImportCustomersCompanyTests.ALongFileNameIsBoundedInTheImportAuditResourceIdAndKeepsTheCounts` — el `Bed` gana
     `ImportAsync(string fileName, params ExcelCustomerRow[] rows)`; con `new string('a', 296) + ".xlsx"` y una fila válida,
     `ImportedResource.Length <= 150`, empieza por `"aaaa"` y termina en
     `" (imported=1, errors=0, companyChanged=0, tagsCreated=0)"`. Rojo hoy: mide más de 350.
   - Roja: `AuditResourceIdsTests` (nuevo, en `Modules.Customers.UnitTests`): `AShortValueIsKept` (`Fit("productos.xlsx")` es
     igual), `ALongHeadIsCutAndTheTailIsKept` (`Fit(new string('a', 200), " (n=1)")` mide 150 y termina en `" (n=1)"`),
     `ASurrogatePairIsNeverSplit` (una cabeza de 149 `a` seguida de «😀»: el resultado mide 149 y no termina en un sustituto
     alto). Rojo: no compila hasta que existe.
   - Caracterización: `ImportProductsHandlerTests.ALongFileNameIsBoundedInTheAuditResourceIdAndAShortOneIsKept` sigue verde (su
     `InRange(1, 150)` admite el nuevo tope de 150).
2. Cambio: `AuditResourceIds.cs` (nuevo); `ImportProductsHandler` usa `Fit` y borra `MaxAuditResourceIdLength`;
   `ImportCustomersHandler` usa `Fit(fileName, $" (imported=…)")`.
3. Comandos: `KU --filter "FullyQualifiedName~ImportCustomersCompanyTests|FullyQualifiedName~AuditResourceIdsTests"` y
   `CU --filter "FullyQualifiedName~ImportProductsHandlerTests"`.

**Tarea 7 — La proyección aparta lo que no puede proyectar.**

1. Prueba primero (roja): `AuditRecordingTests.AMessageThatCannotBeProjectedIsSetAsideAndTheRestKeepFlowing` — en este orden
   de `occurred_at`, siembra (a) un payload válido con `resourceId` de 200 caracteres (`22001`), (b) un payload sin `actorId`
   (`KeyNotFoundException`) y (c) uno válido con `resourceId` corto. Afirma: (c) se proyecta exactamente una vez
   (`WaitForAuditCountAsync`); (a) y (b) no tienen fila en `audit.entries`, sí tienen fila en `audit.inbox_messages` con
   `consumer = 'audit.projection'`, y siguen en `platform.outbox_messages`. `SeedAuditOutboxAsync` devuelve el id que inserta.
   Rojo hoy: (a) falla primero en cada tick y (c) nunca se proyecta (el conteo queda en 0 al vencer los 30 s).
   Caracterización: `OperationalAuditEventIsProjectedExactlyOnce` y `InviteWritesAuditEntryAtomicallyToAuditStore` siguen
   verdes; `tests/Modules/Audit/Modules.Audit.UnitTests/AuditProjectionWorkerTests.cs` (`PollsEveryFifteenSeconds`) también.
2. Cambio: `AuditProjectionWorker` según §2 pieza 8 (`try` por mensaje, `TryParsePayload`, clasificación `22xxx` por
   `PostgresException.SqlState`, marca sin entrada, dos logs, comentario de la clase corregido). Si cambia la línea del
   anti-join, actualizar la evidencia de `AuditProjectionWorker` en `MultiReplicaInventory.cs` (§8).
3. Comandos: `AI --filter "FullyQualifiedName~AuditRecordingTests"`,
   `dotnet test tests/Modules/Audit/Modules.Audit.UnitTests/Modules.Audit.UnitTests.csproj` y, si se tocó el inventario,
   `dotnet test tests/ArchitectureTests/ArchitectureTests/ArchitectureTests.csproj --filter "FullyQualifiedName~MultiReplicaInventoryTests|FullyQualifiedName~InboxOutboxConsolidationTests"`.

Cobertura de los criterios:

| Criterio | Tareas |
| --- | --- |
| Una sola comparación de precios y una sola lista de campos protegidos, pruebas existentes en verde | 1 |
| El archivo subido viaja como un tipo y `GalleryFileOf` vive junto a `ProductVariantChanges` | 2, 3 |
| Topes compartidos entre clientes y productos; una celda suelta muy abajo no recorre un millón de filas | 4 |
| Las pruebas de integración de la importación comparten sus helpers | 5 |
| Prueba de la carrera (412 / código ocupado) en una importación | 5 |
| Un registro que falla al proyectarse no detiene el resto; la importación de clientes acota su resourceId | 6, 7 |

## 7. Atajos prohibidos

Además de la lista base (`atajos.md` del plugin):

- Dejar dos comparaciones o dos listas con un comentario «mantener en sincronía» o un `TODO`, en vez de unificarlas.
- Cambiar el comportamiento de Shopify (dejar de bloquear el estado del producto desde el Excel, o bloquearlo en
  `DeactivateProduct`) dentro de esta tarjeta.
- Copiar el recorte del `resourceId` o los topes del .xlsx en Customers en vez de usar `AuditResourceIds` y `SpreadsheetUploadGuard`.
- Cortar el recorrido de la hoja y seguir con lo leído (pierde filas en silencio), o inventar un código de error para el corte.
- Un `catch (Exception)` en el worker que traga sin loguear ni marcar, o que marca procesado **todo** lo que falla (perdería
  auditoría por una caída de conexión).
- Planear o escribir una migración para el worker (columnas de intento, tabla de mensajes muertos).
- Probar la carrera con un doble de `ICatalogUnitOfWork`, de `IProductRepository` o de `IValidator<ExcelProductRow>`, o con SQL que
  esquive el dominio: el 412/422 tiene que salir del token y de los índices reales. Tampoco dos requests en paralelo «a ver si
  chocan».
- Subir el plazo de 30 s de `WaitForAuditCountAsync` o un timeout para que la prueba del worker pase.
- Borrar o debilitar una prueba existente (el único cambio de caso permitido es el `null` → `string.Empty` del nombre en
  `RejectsAMissingFileAWrongExtensionAndADeclaredSizeOverTenMegabytes`, porque el tipo no admite `null` y la ruta manda vacío).
- Cambiar rutas, campos, códigos, permisos o la forma de una respuesta.

## 8. Lo que queda al criterio del implementador

- **Nombres** de `ManagedField`, `ManagedChange`, `RequestedVariant`, `ProtectedChanges`, `SheetRowsPerDataRow`,
  `SpansTooManyRows`, `TryParsePayload` y del mensaje del corte; la estructura y los códigos no.
- **Dónde va `ProductImportFile`**: archivo propio (propuesto) o junto a `ProductImportAnalysis` en `ProductImportAnalyzer.cs`.
- **La evidencia de `MultiReplicaInventory`**: la entrada de `AuditProjectionWorker` cita `AuditProjectionWorker.cs:67`. Si la
  línea del anti-join cambia, actualízala (recomendado: la regla de `build-y-despliegue.md` pide archivo y línea). Tocar
  `tests/ArchitectureTests/` hace que `.\scripts\test-feature.ps1` avise **«Requiere autorización del owner: cambió una prueba de
  arquitectura: tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs»**; según la regla del 2026-12-06 no frena: se
  nombra en el comentario de cierre. No se espera ningún aviso de «referencia nueva entre módulos».
- **Una prueba unitaria de la clasificación del worker** (`PostgresException` con `SqlState` `22001` es permanente, `08006` no) en
  `AuditProjectionWorkerTests`, si el implementador expone la clasificación como `internal static`: opcional, la de integración
  manda.

## Desviaciones del plan (ciclo de corrección de la revisión)

- **`AuditProjectionWorker.cs:91` y `:113`:** `ProcessBatchAsync` devuelve `!failed && pending.Count == BatchSize`. Motivo: con un mensaje
  que se reintenta (falla que no es de clase 22) y un lote lleno, devolver `true` re-sondearía de inmediato y en bucle el mismo
  mensaje. Efecto: con un mensaje que sigue fallando, el backlog baja a `BatchSize` = 50 por tick (timbre o 15 s). Lo cubre
  `AuditRecordingTests.AMessageThatFailsAndIsRetriedKeepsTheRestFlowingAndDoesNotRepollRightAway`; para invocarlo la prueba exigió
  `ProcessBatchAsync` `internal`, el `InternalsVisibleTo` de `Modules.Audit.IntegrationTests` y registrar el worker con
  `AddHostedService<AuditProjectionWorker>()` (para poder apagar el del host).
- **`ImportCustomers.cs:271-272`** (texto del `detail` del 422 `customers.import.too_many_rows`, código sin cambios) y la prueba nueva
  `tests/Modules/Customers/Modules.Customers.UnitTests/ImportCustomersRowLimitMessageTests.cs`: consecuencia directa de CA-3, porque el
  corte de hoja también activa `ExceedsRowLimit`. El frontend (`qep-frontend`, `customers.api.ts` ~l.1395-1398) traduce ese código a un
  texto que dice «más filas de las que se pueden importar» y no cubre el caso de la celda suelta: queda pendiente de una tarjeta
  `[frontend]` (la crea quien cierra la rama).

Decisiones que este spec deja abiertas a propósito (para el owner, no frenan la tarjeta):

- **Estado del producto de Shopify:** la importación lo bloquea (CA-11 del spec de la tarjeta 549, con prueba), pero
  `DeactivateProduct` y `ActivateProduct` lo permiten desde la consola y el siguiente webhook de Shopify lo pisaría. Hay evidencia
  de que el bloqueo en el Excel es intencional, así que se conserva; si la consola también debería bloquearlo es una decisión de
  producto del owner, fuera de esta tarjeta.
- **Reintentos con curva en la proyección de auditoría:** lo que el repo ya usa para eso es `ClaimedOutboxConsumer`, y adoptarlo
  exige una migración en `audit.inbox_messages` (`claimed_until`, `attempts`, `processed_at` anulable; el `Up` sólo agrega, no
  borra). No se planea aquí; si el owner la quiere, es su tarjeta.
- **El mismo recorrido hasta `LastRowUsed()`** existe en `ClosedXmlServiceContractsImporter` y en
  `ClosedXmlInitialBalanceSheetReader` (WMS). Quedan fuera del alcance (la tarjeta nombra clientes y productos); con
  `SpreadsheetUploadGuard.SpansTooManyRows` ya disponible, sumarlos es una línea cada uno.
- **Un tipo «archivo subido» compartido** (`BuildingBlocks.Application`) para Hr, ServiceContracts y Payroll, que repiten el mismo
  trío: fuera de alcance, por la misma razón.
