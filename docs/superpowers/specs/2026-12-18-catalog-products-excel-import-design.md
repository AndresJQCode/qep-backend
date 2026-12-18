# Catálogo: importar productos desde Excel (plantilla, vista previa y confirmación)

Tarjeta 549 — `[backend] Importar productos desde Excel (plantilla, vista previa y confirmación)`
(<https://trello.com/c/qVvsSHT6>). Rama `feature/catalog-products-excel-import`, parte de `develop` `02626a5ce`.

## 1. Qué y por qué

Pedido de la tarjeta, literal (sin la nota del despachador):

> El catálogo hoy sólo exporta (`POST …/catalog/products/export`). Un espacio de trabajo que llega desde otro sistema necesita
> cargar productos de forma masiva. El frontend ya está implementado contra el contrato de abajo, en la rama
> `feature/importacion-productos-excel` de `qep-frontend` (commits `085ebd316` spec y `ef85516fa` feature). Mientras estas rutas
> respondan 404, la UI muestra «Esta función todavía no está disponible.».
>
> El flujo copia el de las importaciones que ya existen (`HrEndpoints.cs:250-263` empleados, `ServiceContractsEndpoints.cs:172-184`
> contratos):
>
> 1. Se descarga la plantilla.
> 2. Se sube el archivo y se pide una vista previa, que **no escribe nada**.
> 3. Se confirma reenviando **el mismo archivo**.
>
> Es **todo o nada**: si una fila tiene error, no se importa ninguna.
>
> **Contrato propuesto (el backend puede ajustarlo; si lo hace, comenta aquí el contrato final)**
>
> Base: `/api/v1/tenants/{tenantId}/catalog/products/import`
> Permiso en las tres rutas: `catalog.product.manage`.
> Los archivos viajan como multipart, campo `file`.
>
> **1.** `GET …/import/template` → 200: libro `.xlsx` con las columnas de la plantilla.
>
> **2.** `POST …/import/preview` (multipart `file`) → 200. No escribe nada.
>
> ```json
> {
>   "fileName": "productos.xlsx",
>   "totalRows": 3,
>   "validRows": [
>     { "rowNumber": 2, "product": { "name": "…", "code": "ACE-LAV-30", "action": "create" }, "variantName": null }
>   ],
>   "errors":   [ { "rowNumber": 4, "code": "catalog.import.row.name_required", "message": "Falta el nombre del producto.", "field": "Name" } ],
>   "warnings": [],
>   "summary":  { "productsToCreate": 1, "productsToUpdate": 0, "variants": 1 }
> }
> ```
>
> - `rowNumber` es la fila del Excel: la 1 es el encabezado, así que los datos empiezan en la 2.
> - `action` vale `create` o `update`.
> - `errors` bloquea la importación; `warnings` no.
>
> **3.** `POST …/import` (multipart `file`, el mismo archivo) → 200:
>
> ```json
> { "fileName": "productos.xlsx", "receivedAt": "2026-12-17T10:00:00Z", "totalRows": 3, "importedCount": 3, "errorCount": 0, "errors": [] }
> ```
>
> Vuelve a validar todo antes de escribir y escribe en una sola transacción.
>
> **Errores de archivo (422, código de dominio, sin mapa `errors`):** `catalog.import.file_required`,
> `catalog.import.extension_invalid`, `catalog.import.too_large`, `catalog.import.unreadable`, `catalog.import.header_mismatch`,
> `catalog.import.empty`, `catalog.import.too_many_rows`, `catalog.import.rows_invalid` (el archivo de la confirmación no
> coincide con el de la vista previa; el frontend vuelve a pedir la vista previa).
>
> **Errores de fila (dentro de `errors[]`):** `catalog.import.row.code_required`, `catalog.import.row.name_required`,
> `catalog.import.row.variant_duplicate`, `catalog.import.row.price_invalid`, `catalog.import.row.tax_rate_not_found`,
> `catalog.import.row.status_invalid`, `catalog.import.row.inventory_invalid`. Se pueden agregar más: el frontend muestra el
> `message` tal cual si no conoce el código.
>
> **Columnas: las mismas de la exportación (`ClosedXmlProductExportBuilder.cs:43-72`).** Así un libro exportado se puede editar y
> volver a subir. `Código` (obligatoria), `Código de barras`, `Producto` (obligatoria), `Variante`, `Descripción`, `Estado`
> (`Activo`/`Inactivo`; vacío cuenta como activo), `Tasa de impuesto` (nombre de una tasa que ya exista), `Maneja inventario`
> (`Sí`/`No`), `Precio base {MONEDA}`: una columna por moneda, al menos una, `Descuento {desde}-{hasta} (%)`. Si una columna no
> viene en el archivo, no se toca lo que ya está guardado.
>
> **Decisiones pendientes (con recomendación, para tomarlas sin consultar)**
> - **D-a. Crear o actualizar.** Upsert por `Código`: si el código ya existe, se actualiza ese producto; si no, se crea. Sin esto,
>   volver a subir el libro exportado duplica todo.
> - **D-b. Variantes.** Una fila por variante, agrupadas por `Código`, tal como las escribe la exportación.
> - **D-c. Topes.** 1000 filas y 10 MB. El frontend ya valida extensión y peso.
> - **D-d. Categorías e imágenes.** Fuera de la v1.
>
> **Para desbloquear al frontend:** comentar en la tarjeta el contrato final (rutas, cuerpos, campos y códigos de error) y avisar
> cuando el `Estado` diga `desplegado`.

El spec del frontend que la tarjeta cita (`qep-frontend/docs/superpowers/specs/2026-12-17-importar-productos-excel-design.md`, rama
`feature/importacion-productos-excel`) **no se pudo leer**: la rama no existe en el checkout local de `qep-frontend` (está en
`develop`, sin la rama) ni en su remoto (`gh api` no encuentra `ef85516fa`). El contrato de este spec sale de la tarjeta; lo que se
ajusta está en «Contrato final» (§2) y no rompe ninguno de los campos que la tarjeta propone.

Criterios de aceptación:

1. **CA-1. Plantilla.** `GET …/products/import/template` responde `200` con un `.xlsx` (`plantilla-productos.xlsx`, content type
   `application/vnd.openxmlformats-officedocument.spreadsheetml.sheet`). Su primera hoja, `Productos`, trae en la fila 1 los ocho
   encabezados fijos de la exportación (`Código` … `Maneja inventario`) y un `Precio base {MONEDA}` por cada moneda en uso del
   tenant más su moneda por defecto, en el orden del catálogo de monedas. Una segunda hoja, `Valores válidos`, lista `Activo` /
   `Inactivo`, `Sí` / `No` y los nombres de las tasas activas que suman (IVA), y esas tres columnas de la primera hoja llevan su
   validación de lista.
2. **CA-2. Vista previa sin escritura.** `POST …/products/import/preview` con el multipart `file` responde `200` con
   `{ fileName, totalRows, validRows[], errors[], warnings[], summary }` (§2 «Contrato final») y no escribe nada: ningún producto
   nuevo, ninguna versión que sube, ninguna fila de historial de precios ni de auditoría.
3. **CA-3. Upsert por `Código`.** `Código` es el código de la **variante** (`ProductVariant.Code`; `catalog.products` no tiene
   código desde el 2026-10-20). Una fila cuyo código ya existe en el tenant actualiza esa variante y su producto (`action:
   "update"`); una fila con un código nuevo crea un producto sin opciones cuya variante por defecto lleva ese código (`action:
   "create"`).
4. **CA-4. Columnas ausentes y celdas vacías.** Una columna opcional que no viene no toca lo guardado. Con la columna presente: un
   `Código de barras`, una `Descripción` o una `Tasa de impuesto` vacíos limpian el valor (como el `PUT`); un `Estado` vacío es
   `Activo`; un `Maneja inventario` vacío conserva lo guardado (en un alta, `Sí`); un `Precio base` o un `Descuento` vacíos
   conservan lo guardado (en un alta, sin precio en esa moneda y sin escala). Las columnas `Final {desde}-{hasta} {MONEDA}` de la
   exportación se ignoran (son derivadas), y `Variante` se ignora en una fila de actualización.
5. **CA-5. Errores y avisos de fila.** Cada regla rota sale en `errors[]` con `rowNumber`, `code` (tabla de §2), `message` en
   español y `field` (la propiedad de la fila: `Code`, `Name`, `Prices.COP`, `Discounts.1-9`…, o `null`). `warnings[]` tiene la
   misma forma y no bloquea. Una fila con error no aparece en `validRows`, y `summary` cuenta sólo las válidas.
6. **CA-6. Confirmación todo o nada.** `POST …/products/import` vuelve a analizar el archivo entero. Con algún error de fila
   responde `422 catalog.import.rows_invalid` y no escribe nada. Sin errores escribe todas las altas y cambios (con su historial
   de precios y su auditoría) en **un solo `SaveChangesAsync`**, y responde `200 { fileName, receivedAt, totalRows, importedCount,
   errorCount: 0, errors: [] }`.
7. **CA-7. Una sola transacción.** Si el guardado falla a mitad (una fila que la base rechaza), no queda ningún producto creado ni
   cambiado del archivo.
8. **CA-8. Errores de archivo.** `422` con código de dominio y sin mapa `errors`: `catalog.import.file_required` (sin archivo o
   vacío), `catalog.import.extension_invalid` (no `.xlsx`), `catalog.import.too_large` (más de 10 MB, comprimido o descomprimido),
   `catalog.import.unreadable` (no se abre como libro), `catalog.import.header_mismatch` (falta `Código` o `Producto`, no hay
   ninguna `Precio base`, una moneda no soportada, un encabezado reconocido repetido o un `Descuento` con rango mal formado),
   `catalog.import.empty` (sin filas con datos), `catalog.import.too_many_rows` (más de 1000 filas con datos).
9. **CA-9. Ida y vuelta.** Un libro que devuelve `POST …/products/export`, subido sin cambios, sale sin errores en la vista previa
   (todas las filas `update`) y la confirmación no sube la versión de ningún producto ni deja historial de precios.
10. **CA-10. Aislamiento de tenant.** Las tres rutas responden `403` (nunca `404`) sin `catalog.product.manage` (política) y con el
    permiso pero para otro tenant (`authorization.denied`, revalidado en el handler).
11. **CA-11. Productos de Shopify.** En un producto con `ExternalSource`, cambiar por la importación lo que administra la tienda
    (nombre, código de barras, precios base, estado) da `catalog.import.row.managed_externally` en esa fila; la descripción, la
    tasa, `Maneja inventario` y los descuentos de escalas que ya existen sí se importan.
12. **CA-12. Estado.** En un producto sin opciones, `Estado` es el del producto: `Activo` lo activa (y activa su variante si
    estaba inactiva), `Inactivo` lo desactiva. En un producto con opciones, `Estado` es el de cada variante: si alguna fila dice
    `Activo` el producto queda activo (se activa si no lo estaba) y cada variante del archivo toma el estado de su fila; si todas
    sus filas dicen `Inactivo` y el producto está inactivo, nada cambia. Un alta con `Inactivo` nace desactivada.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: API

## 2. Diseño

Todo vive en el módulo **Catalog**, con el mismo esqueleto que la importación de empleados (`EmployeeImportAnalyzer`,
`PreviewEmployeeImportHandler`, `ImportEmployeesHandler`): un **analizador** compartido que no escribe, una vista previa que lo
muestra y una confirmación que lo vuelve a correr y escribe. La escritura de cada producto reutiliza las piezas del `PUT` y del
escritor de Shopify (`ExternalProductWriter.UpdateAsync`), no las copia. Términos: el glosario (`docs/glosario.md`) sólo define
«Maneja inventario» (`Product.TracksInventory`); lo demás se nombra como el código (`Product`, `ProductVariant`, `PriceScale`).

| Pieza | Capa | Nombre | Patrón del repo |
| --- | --- | --- | --- |
| Encabezados compartidos con la exportación | Application | `ProductSheetColumns` (estática) | `HrImportColumns`; la exportación pasa a leer de acá sus ocho fijos y los formatos `Precio base {CUR}`, `Descuento {d}-{h} (%)` y `Final {d}-{h} {CUR}` |
| Lector del Excel | Infrastructure | `Excel/ClosedXmlProductImporter : IExcelProductImporter` | `ClosedXmlCustomerImporter` (guardia `SpreadsheetUploadGuard`) + `ClosedXmlEmployeeImporter` (texto crudo con `ExcelCell.ReadText`) |
| Plantilla | Infrastructure | `Excel/ClosedXmlProductImportTemplateBuilder : IProductImportTemplateBuilder` | `ClosedXmlEmployeeImportTemplateBuilder` (hoja `Valores válidos` y validación de lista) |
| Reglas de una fila | Application | `ExcelProductRowRules : AbstractValidator<ExcelProductRow>` | `ExcelServiceContractsRowRules` / `ExcelCustomerRowRules` |
| Análisis compartido | Application | `ProductImportAnalyzer` → `ProductImportAnalysis` (plan + errores + avisos) | `EmployeeImportAnalyzer`, `ServiceContractsImportAnalyzer` |
| Casos de uso | Application | `GetProductImportTemplateQuery/Handler`, `PreviewProductImportCommand/Handler`, `ImportProductsCommand/Handler` | `GetEmployeeImportTemplate`, `PreviewEmployeeImport`, `ImportEmployees` |
| Contrato | Application | `ProductImportDtos.cs` | `EmployeeImportDtos.cs` |
| Códigos de error | Application | `ProductImportErrorCodes` (constantes) | `HrErrorCodes.ImportRow` |
| Productos por código, con seguimiento | Application + Infrastructure | `IProductRepository.FindByVariantCodesForUpdateAsync` en `ProductRepository` | `FindVariantsByIdsForUpdateAsync` (`Aggregates()` sin `AsNoTracking`) |
| Campos que administra Shopify | Application | método nuevo en `ExternallyManagedProducts` | la lista vive en un solo archivo |
| Rutas | Api | tres rutas en `ProductEndpoints.MapProductEndpoints`, junto a `/products/export` | `ServiceContractsEndpoints` 172-184 (`IFormFile?`, `.DisableAntiforgery()`, `Results.File`) |
| Registro | Bootstrapper + Infrastructure | handlers uno por uno en `CatalogRegistration.AddCatalogModule`; analizador `AddScoped`; lector y plantilla en `CatalogInfrastructureExtensions` | como `ExportProductsHandler` y `IProductExportWorkbookBuilder` |

Sin permiso nuevo: `catalog.product.manage` ya tiene su constante (`CatalogPermissions.ProductManage`) y su política
(`AddCatalogModulePolicies`). Sin migración: no hay tablas ni columnas nuevas. El archivo subido **no se guarda** (no hay
staging, como en Empleados y Contratos), así que no toca Storage ni R2.

### Decisiones de la tarjeta

- **D-a (upsert por `Código`): tomada, sobre el código de la variante.** El código vive en `ProductVariant.Code`, único por tenant
  (`IX_product_variants_tenant_code`). La fila cuyo código existe actualiza **esa variante** y los datos de **su producto**.
- **D-b (una fila por variante): tomada como la escribe la exportación, que es una fila por variante con el código de cada
  una.** «Agrupadas por `Código`» no se puede tomar literal: cada variante tiene su propio código, así que el código no agrupa.
  Las filas de un mismo producto se agrupan por el producto guardado al que pertenece su código. Una fila con un código nuevo crea
  un producto **sin opciones** (su variante por defecto): la v1 no crea productos con opciones, porque el Excel no dice qué
  opciones arman el texto de `Variante` (`VariantDisplayName` es `«{producto} – {valor1} / {valor2}»` y no nombra la opción), y
  crearlas a partir del texto sería inventar. Un alta con `Variante` da `catalog.import.row.variant_not_supported`. Tampoco agrega
  variantes a un producto que ya existe. Queda como decisión pendiente del owner (§8).
- **D-c (topes): tomada.** `ProductSheetColumns.MaxRows = 1000` filas con datos y `MaxSizeInBytes = 10 MB`. El lector mide lo que
  de verdad llega con `SpreadsheetUploadGuard` (10 MB comprimido, 40 MB descomprimido, 100 entradas, los mismos números que
  `ClosedXmlCustomerImporter`), porque el `Length` del multipart lo declara el cliente.
- **D-d (categorías e imágenes fuera): tomada.** El alta nace sin categoría ni galería; la actualización conserva las del producto.

### El análisis (vista previa y confirmación)

`ProductImportAnalyzer.AnalyzeAsync(tenantId, fileName, sizeInBytes, content)`, sin escribir:

1. **Archivo**, en Application como `EmployeeImportAnalyzer.EnsureAcceptableFile`: sin nombre o con tamaño 0 →
   `file_required`; no termina en `.xlsx` → `extension_invalid`; más de 10 MB declarados → `too_large`. Después el lector:
   guardia de tamaño (`too_large`), libro que ClosedXML no abre o zip inválido (`unreadable`), encabezados (`header_mismatch`). Sin
   filas → `empty`; más de 1000 → `too_many_rows`. Todos son `CatalogDomainException` sin mapa de campos.
2. **Encabezados** (lector, primera hoja): por nombre, recortado y sin distinguir mayúsculas, como `ClosedXmlCustomerImporter`.
   Obligatorios `Código`, `Producto` y al menos un `Precio base {CUR}` con `Currencies.IsSupported`. `Descuento {d}-{h} (%)` con
   `1 ≤ d < h`. `Final …` se reconoce y se ignora. Cualquier otro encabezado se ignora (una columna de notas no rompe el archivo).
   Un encabezado reconocido repetido es `header_mismatch`: dos `Precio base COP` con valores distintos no tienen ganador honesto.
   El lector devuelve `ExcelProductSheet` con qué columnas opcionales vinieron, las monedas y los rangos de descuento, y las filas
   como texto crudo (`ExcelProductRow`). Salta las filas en blanco.
3. **Reglas de la fila** (`ExcelProductRowRules`, un `RuleFor` por regla, como pide `ExcelServiceContractsRowRules`): obligatorios,
   largos contra las constantes del dominio y formatos (tabla de abajo).
4. **Entre filas del archivo:** el mismo código en dos filas marca todas (`variant_duplicate`); el mismo código de barras en dos
   filas, igual (`barcode_duplicate`).
5. **Contra la base, por lotes y sin N+1:** las tasas con `ITaxRateRepository.ListAsync` (una consulta; se resuelve el nombre en
   memoria, recortado y sin mayúsculas — `FindByNameAsync` no sirve porque hace `SingleOrDefaultAsync` y dos tasas pueden
   compartir nombre); los productos de los códigos del archivo con `FindByVariantCodesForUpdateAsync` (una consulta partida, el
   agregado entero); los códigos de barras con `FindExistingBarcodesAsync` (una consulta), y la biblioteca de opciones de los
   productos encontrados con `ProductOptionLibrary.LoadAsync` (una consulta para todos).
6. **Plan por producto.**
   - **Alta** (código nuevo): exige `Variante` vacía, al menos un precio y ningún descuento. Arma el `ProductVariantInput` y el
     `ProductDetails` (`Kind = Physical`, `SalesUnit = Unit`, como el `POST` sin esos campos) y llama `Product.Create` (la
     sobrecarga con opciones, lista vacía, como `ExternalProductWriter.CreateAsync`), que es pura: una `CatalogDomainException`
     que tire se vuelve error de esa fila. El plan guarda el `Product` construido; la confirmación sólo lo agrega.
   - **Actualización** (código existente): por cada producto guardado, las filas del archivo de sus variantes. Los datos del
     producto (`Producto`, `Descripción`, `Tasa de impuesto`, `Maneja inventario`) tienen que coincidir entre sus filas
     (`product_fields_conflict`). Las variantes se arman igual que `ExternalProductWriter.UpdateAsync`: un
     `ProductVariantRequest` por **cada** variante guardada (las que no vienen en el archivo, tal cual), con `Pricing: null` para
     heredar lo guardado por `ProductVariantChanges.Resolve`, y después `input with { Pricing = input.Pricing with { Prices =
     …, Scales = … } }` para cambiar sólo las monedas y los descuentos que trae la fila. Así las escalas incompletas, las
     restricciones, los empaques, los costos y las fotos se conservan (`KeepsIncompleteScales`). Un descuento en un rango que la
     variante no tiene es `scale_not_found`. Luego `ProductVariantReferences.EnsureValid` con la biblioteca cargada y el chequeo
     de Shopify (`ExternallyManagedProducts`). El estado final sale de CA-12. Si nada cambia frente a lo guardado, el plan marca
     el producto **sin cambios** (como `ExternalProductWriter.IsUnchangedAsync`): no se toca, no sube la versión ni deja
     auditoría (CA-9).
7. **Resultado:** `ProductImportAnalysis(FileName, TotalRows, ValidRows, Errors, Warnings, Plan)`, errores y avisos ordenados por
   fila y campo. Un aviso sólo se lista si su fila quedó válida (como `EmployeeImportAnalyzer`).

### Todo o nada y una sola transacción

`ImportProductsHandler`:

1. `CatalogAuthorization.EnsureAuthorized(..., CatalogPermissions.ProductManage)` **antes** de leer el archivo.
2. `AnalyzeAsync` sobre el archivo recibido. Con `Errors.Count > 0`, `CatalogDomainException(ProductImportErrorCodes.RowsInvalid)`
   → 422, sin tocar nada: el plan vive sólo en memoria y nadie llamó `SaveChangesAsync`.
3. Sin errores, aplica el plan sobre los agregados con seguimiento: `repository.Add` de cada alta (y `Deactivate` si su fila dice
   `Inactivo`); en cada producto con cambios, `repository.AddPriceChanges(ProductPriceChangeDetector.Detect(...))` antes de
   `Update`, `Activate` antes de `Update` si estaba inactivo (`Update` exige activo, precedente D8 de `ExternalProductWriter`),
   `Product.Update(...)` con las opciones, la galería, la categoría, el tipo y la unidad guardados, y `Deactivate` al final si el
   estado final es inactivo. Auditoría por producto con `ICatalogAuditPublisher.Publish` (`catalog.product.created`,
   `catalog.product.updated`, `catalog.product.activated`, `catalog.product.deactivated`) y una de resumen
   (`catalog.product.imported`, recurso el nombre del archivo, resultado `success:{filas}`, como `catalog.product.exported`).
4. **Un solo `ICatalogUnitOfWork.SaveChangesAsync`**: EF lo envuelve en una transacción, y el outbox de auditoría viaja en el
   mismo `DbContext`, así que productos, variantes, precios, escalas, historial y auditoría entran juntos o no entra nada (CA-7).
   No hace falta `BeginTransactionAsync`: sólo se usa cuando hay dos guardados o una consulta que debe quedar adentro (el `PUT`
   con borrado de variantes), y acá no hay ninguno de los dos.
5. Las carreras entre el análisis y el guardado las cierra `CatalogUnitOfWork`, sin código nuevo: el token de versión de
   `Product` sale `412 concurrency.conflict`, y los índices únicos `IX_product_variants_tenant_code` y
   `IX_product_variants_tenant_barcode`, `422 catalog.product.code_taken` / `catalog.variant.barcode_taken`. En todos, nada se
   guarda.

### Cómo `rows_invalid` detecta que el archivo de la confirmación no coincide

Sin token ni hash, por el mismo mecanismo que Empleados (`ImportEmployeesHandler`, `hr.import.rows_invalid`): **la confirmación
vuelve a correr el análisis completo sobre el archivo que recibe** y, si alguna fila tiene error, responde
`422 catalog.import.rows_invalid` sin escribir. Cubre los dos casos que importan: el archivo cambió después de la vista previa (o
es otro) y ahora tiene filas inválidas, o la base cambió en el medio (otra persona usó el código de barras, borró la tasa). El
frontend, ante ese código, vuelve a pedir la vista previa y la muestra. Un archivo distinto pero **totalmente válido** se importa
tal cual, igual que en Empleados y Contratos: lo que se escribe es siempre lo que se acaba de validar, nunca una vista previa
vieja. Un token de vista previa obligaría a guardar estado entre dos requests (staging, que la tarjeta y los precedentes evitan) y
cambiaría el contrato del frontend.

### Errores y avisos de fila

Todos con prefijo `catalog.import.row.`; los siete de la tarjeta van primero. `field` es la propiedad de `ExcelProductRow`
(`PropertyName` de FluentValidation, como `ServiceContractsImportAnalyzer`; por eso la tarjeta muestra `"Name"`).

| Código | `field` | Cuándo |
| --- | --- | --- |
| `code_required` | `Code` | `Código` vacío |
| `name_required` | `Name` | `Producto` vacío |
| `variant_duplicate` | `Code` | el mismo código en más de una fila (se marcan todas) |
| `price_invalid` | `Prices.{CUR}` | no es número, es negativo, tiene más de 2 decimales o no cabe en `numeric(18,2)` |
| `tax_rate_not_found` | `TaxRate` | ninguna tasa del tenant con ese nombre |
| `status_invalid` | `Status` | no es `Activo`, `Inactivo` ni vacío (sin mayúsculas) |
| `inventory_invalid` | `TracksInventory` | no es `Sí`, `Si`, `No` ni vacío (sin mayúsculas) |
| `code_too_long` | `Code` | más de `ProductVariant.CodeMaxLength` (60) |
| `name_too_long` | `Name` | más de `Product.NameMaxLength` (200) |
| `description_too_long` | `Description` | más de `ProductDetails.DescriptionMaxLength` (2000) |
| `barcode_too_long` | `Barcode` | más de `ProductVariant.BarcodeMaxLength` (64) |
| `discount_invalid` | `Discounts.{d}-{h}` | no es número, fuera de `PriceScale.MinDiscount`..`MaxDiscount` o más de 2 decimales |
| `barcode_duplicate` | `Barcode` | el mismo código de barras en más de una fila |
| `barcode_taken` | `Barcode` | lo usa otra variante del tenant (un intercambio entre dos variantes se hace en dos importaciones, como el código en el `PUT`) |
| `tax_rate_ambiguous` | `TaxRate` | más de una tasa del tenant con ese nombre |
| `tax_rate_not_vat` | `TaxRate` | la tasa no suma (`TaxBehavior.Adds`), la misma regla de `ProductTaxRateResolver` |
| `price_required` | `Prices` | un alta sin ningún precio |
| `variant_not_supported` | `Variant` | un alta con `Variante` (D-b) |
| `scale_not_found` | `Discounts.{d}-{h}` | descuento en un rango que la variante no tiene (en un alta, cualquier descuento) |
| `product_fields_conflict` | el campo en conflicto | dos filas del mismo producto con distinto `Producto`, `Descripción`, `Tasa de impuesto` o `Maneja inventario` |
| `managed_externally` | el campo protegido | cambio a un campo que administra Shopify (CA-11) |
| `invalid` | `null` | el dominio rechaza el alta (`Product.Create`): el mensaje lleva el código de dominio, como `ImportServiceContractsHandler.Failed` |

Aviso (no bloquea): `catalog.import.row.inventory_ignored_for_service` (`TracksInventory`): `Sí` en un producto que es servicio;
el dominio lo deja en `No` (`Product.TracksInventoryFor`).

Los mensajes van en español, tuteando («Falta el nombre del producto.», «Ese código de barras ya lo usa otra variante.»).

### Contrato final

Se mantienen las rutas, el permiso, el campo multipart `file`, los nombres de todos los campos y los códigos de la tarjeta. Lo que
se ajusta o se precisa (se registra, no se pide aprobación):

- **Rutas:** `GET /api/v1/tenants/{tenantId}/catalog/products/import/template`, `POST …/products/import/preview`,
  `POST …/products/import`. Las dos `POST` con `.DisableAntiforgery()` (el CSRF lo frena `X-Qep-Client`, como en Contratos).
- **`validRows[].variantName`:** el texto de `Variante` de la fila, recortado; `null` si viene vacío o la columna no está.
- **`validRows[].product.action`:** también `update` en una fila sin cambios (el contrato sólo tiene `create`/`update`).
- **`summary`:** `productsToCreate` = filas válidas de alta; `productsToUpdate` = productos guardados distintos con alguna fila
  válida; `variants` = filas válidas.
- **Respuesta de la confirmación:** como es todo o nada, un `200` siempre trae `importedCount = totalRows`, `errorCount = 0` y
  `errors = []`; una fila con error es `422 catalog.import.rows_invalid`. La forma se conserva para el frontend, y el DTO lo dice.
- **Códigos de fila nuevos** (la tarjeta lo permite): los quince de la tabla después de los siete originales, más el aviso
  `inventory_ignored_for_service`.
- **`header_mismatch`** cubre también: ninguna `Precio base`, una moneda no soportada, un encabezado reconocido repetido y un
  `Descuento` mal formado. **`too_large`** cubre también lo descomprimido.
- **Estados nuevos de la confirmación:** `412 concurrency.conflict` y `422 catalog.product.code_taken` /
  `catalog.variant.barcode_taken` en una carrera con otra escritura (nada se guarda; el frontend puede volver a pedir la vista
  previa).
- **Límites de la v1:** no crea productos con opciones ni variantes nuevas en uno existente (`variant_not_supported`), no crea
  escalas (`scale_not_found`), una celda de precio o de descuento vacía conserva lo guardado (no borra un precio) y no toca
  categoría, galería, tipo, unidad, visibilidad en la tienda ni costos.

**Decisiones del implementador que el plan no traía** (se registran, no se piden):

- **Re-planear un producto sin la fila que falla.** Si una fila falla por algo propio de ella (`scale_not_found`, `managed_externally`
  de una variante), el producto se vuelve a planear sin esa fila para no arrastrar un plan a medias, y si el producto entero no se
  puede planear se marcan todas sus filas. Motivo: el plan es todo o nada y un error de una fila no puede dejar una escritura parcial
  del mismo producto.
- **`catalog.import.row.invalid` en actualizaciones.** También cubre los rechazos del dominio al actualizar
  (`ProductVariantReferences.EnsureValid`), con `field: null` y en todas las filas del producto. Motivo: el dominio rechaza el
  producto resultante, no un campo concreto, y el archivo no permite señalar una sola celda.
- **Decimales de un precio.** Se cuentan en el texto de la celda (`ProductImportCells.TryParseAmount`): «45.000» es `price_invalid`,
  no 45 mil. Motivo: la celda de texto no distingue el separador de miles del decimal, y aceptarlo guardaría un precio mil veces menor.
- **Plantilla.** Omite la validación de lista de `Tasa de impuesto` si el tenant no tiene tasas de IVA activas (precisa CA-1: no hay
  lista que ofrecer), trae formato texto en `Código` y `Código de barras` (para que Excel no pierda ceros ni pase a notación
  científica) y la fila 1 congelada y en negrita.
- **Corrección del ciclo de revisión.** (1) La tasa de impuesto se resuelve sólo entre las tasas que suman (`TaxBehavior.Adds`), igual
  que la lista de la plantilla; si varias comparten nombre gana la activa, y sólo si siguen empatadas varias activas es
  `tax_rate_ambiguous`. Una inactiva se acepta si es la única (como `ProductTaxRateResolver`: un producto que ya usa una inactiva
  tiene que poder ir y volver por la exportación). Motivo: el índice `IX_tax_rates_tenant_name_percentage_base` permite el mismo nombre
  con otro porcentaje o base, y agrupar todas las del tenant daba «ambiguo» para un nombre que la plantilla ofrece una sola vez. (2) El
  `resourceId` de la auditoría `catalog.product.imported` es el nombre de archivo cortado a 120 caracteres: `audit.entries.resource_id`
  es `varchar(150)` y un nombre largo hacía fallar (22001) la proyección de auditoría de todos los tenants.

### Alternativas descartadas

- **El camino corto: despachar un `CreateProductCommand` o un `UpdateProductCommand` por producto.** Cada handler guarda y confirma
  por su cuenta: rompe la transacción única y el todo o nada, y el `PUT` exige `expectedVersion` y reemplaza el recurso entero.
- **Escribir sin revalidar en la confirmación (confiar en la vista previa).** Escribiría lo que la vista previa vio, no lo que
  llegó; el contrato pide revalidar.
- **Una transacción por fila, como Contratos de servicio.** Contradice el todo o nada de la tarjeta.
- **Token o hash de la vista previa para `rows_invalid`.** Necesita guardar estado entre requests y cambia el contrato; el
  reanálisis ya da la garantía (arriba).
- **Un verbo de dominio nuevo para la importación (`Product.ApplyImport`).** Duplicaría las reglas de `Update`; el camino de
  `ExternalProductWriter` ya resuelve la actualización parcial con las piezas existentes.
- **Crear opciones y valores desde el texto de `Variante`.** Inventa qué opción es cada valor; queda para el owner (§8).
- **Copiar los encabezados de la exportación en la importación.** Divergen sin que nada se ponga rojo; por eso `ProductSheetColumns`.
- **`ITaxRateRepository.FindByNameAsync` por fila.** N+1 y lanza con dos tasas del mismo nombre.

## 3. Código a imitar

| Pieza nueva | Modelo |
| --- | --- |
| `ProductSheetColumns` | `src/Modules/Hr/Modules.Hr.Application/HrImportColumns.cs` |
| `IExcelProductImporter`, `ExcelProductRow`, `IProductImportTemplateBuilder` | `src/Modules/Hr/Modules.Hr.Application/IExcelEmployeeImporter.cs` |
| `ClosedXmlProductImporter` | `src/Modules/Customers/Modules.Customers.Infrastructure/Excel/ClosedXmlCustomerImporter.cs` (guardia) y `src/Modules/Hr/Modules.Hr.Infrastructure/Excel/ClosedXmlEmployeeImporter.cs` (lectura) |
| `ClosedXmlProductImportTemplateBuilder` | `src/Modules/Hr/Modules.Hr.Infrastructure/Excel/ClosedXmlEmployeeImportTemplateBuilder.cs` y `src/Modules/Catalog/Modules.Catalog.Infrastructure/Excel/ClosedXmlProductExportBuilder.cs` (ancho mínimo de columna) |
| `ExcelProductRowRules` | `src/Modules/ServiceContracts/Modules.ServiceContracts.Application/ExcelServiceContractsRowRules.cs` |
| `ProductImportAnalyzer` | `src/Modules/Hr/Modules.Hr.Application/EmployeeImportAnalyzer.cs` |
| Plan de actualización y alta | `src/Modules/Catalog/Modules.Catalog.Application/ExternalProductWriter.cs` (`CreateAsync`, `UpdateAsync`, `IsUnchangedAsync`) |
| `PreviewProductImportHandler` | `src/Modules/Hr/Modules.Hr.Application/PreviewEmployeeImport.cs` |
| `ImportProductsHandler` | `src/Modules/Hr/Modules.Hr.Application/ImportEmployees.cs` |
| `GetProductImportTemplateHandler` | `src/Modules/Hr/Modules.Hr.Application/GetEmployeeImportTemplate.cs` |
| `ProductImportDtos` | `src/Modules/Hr/Modules.Hr.Application/EmployeeImportDtos.cs` |
| `FindByVariantCodesForUpdateAsync` | `ProductRepository.FindVariantsByIdsForUpdateAsync` en `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/ProductRepository.cs` |
| Rutas | `src/Modules/ServiceContracts/Modules.ServiceContracts.Api/ServiceContractsEndpoints.cs` (172-230) |
| Pruebas unitarias del lector y la plantilla | `tests/Modules/Catalog/Modules.Catalog.UnitTests/ClosedXmlProductExportBuilderTests.cs` |
| Pruebas unitarias del análisis y la confirmación | `tests/Modules/Catalog/Modules.Catalog.UnitTests/ExternalProductWriterTests.cs` (dobles `FakeProductRepository`, `WriterTaxRateRepository`, `WriterUnitOfWork`, `WriterAuditPublisher`) |
| Pruebas de integración | `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductTracksInventoryApiTests.cs` (`SharedCatalogHost`), `tests/Modules/ServiceContracts/Modules.ServiceContracts.IntegrationTests/ServiceContractsImportApiTests.cs` (multipart, libro en la prueba, trigger que falla), `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductExportApiTests.cs` (exportación capturada) |
| Evidencia | `tests/Shared/ApiEvidence.cs` (`ApiEvidence.WriteAsync`), como `ProductTracksInventoryApiTests` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; la autoridad es el código; commits con `Session:` y
  `Co-Authored-By:`.
- `CLAUDE.md` § Convenciones del backend: BFF con el motivo en el DTO; aislamiento de tenant en dos capas, `403` nunca `404`; el
  texto libre lleva validador de FluentValidation; ningún status HTTP a mano en un handler (`src/Api/ApiExceptionHandler.cs`);
  traducir errores de base en Infrastructure (`CatalogUnitOfWork`, ya hecho); auditoría y outbox en la misma transacción.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición (sin mojibake en `«Código»`, `«Sí»`,
  `«Descripción»`); `dotnet build` sin pipe; `dotnet format --verify-no-changes` no es gate.
- `CLAUDE.md` § Verificación y § Ejecución de planes por bloques: el implementador corre sólo sus pruebas filtradas, nunca el gate.
- `.claude/rules/quotations-pos-catalog.md`: la variante por defecto lleva el id del producto (`Product.Create` lo hace; no lo
  cambies); borrar una variante es explícito (la importación nunca borra: manda todas las guardadas); `variant.Prices` es el
  precio **base** (es lo que importa la planilla, no un precio de venta).
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica nueva va en `*.UnitTests` con dobles; un host con Postgres sólo para lo que
  toca base o HTTP; las pruebas de integración comparten `SharedCatalogHost` con un tenant propio, salvo la que deja DDL (el
  trigger de CA-7), que levanta su base (`StartDatabaseAsync` + `new QepApiFactory`).
- `.claude/rules/build-y-despliegue.md`: la referencia nueva de `Modules.Catalog.Infrastructure` a `BuildingBlocks.Infrastructure`
  cambia `packages.lock.json`; se commitean junto con el `.csproj`.
- `.claude/rules/sql-entre-modulos.md`: no aplica: la importación lee y escribe sólo el esquema `catalog` por su `DbContext`.
- `.claude/rules/storage-r2.md`: no aplica: el archivo subido no se guarda.
- `tests/ArchitectureTests/ArchitectureTests/CatalogLayerTests.cs`: Application no referencia EF Core ni Npgsql.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeyTests.cs`: un validador de fila de Excel nuevo entra en
  `ExcelRowValidators` y en el snapshot.

## 5. Archivos

Application (`src/Modules/Catalog/Modules.Catalog.Application/`):

- `ProductSheetColumns.cs` (nuevo) — encabezados fijos, formatos y lectura de `Precio base`/`Descuento`/`Final`, hojas, nombre
  de la plantilla y topes (1000 filas, 10 MB); lo leen la exportación y la importación.
- `ProductImportErrorCodes.cs` (nuevo) — los códigos de archivo y de fila de §2.
- `IExcelProductImporter.cs` (nuevo) — `ExcelProductRow`, `ExcelProductSheet`, `IExcelProductImporter` e
  `IProductImportTemplateBuilder`.
- `ExcelProductRowRules.cs` (nuevo) — reglas de una fila sobre el texto crudo, un código por regla.
- `ProductImportAnalyzer.cs` (nuevo) — el análisis compartido y su plan (`ProductImportAnalysis`, `PlannedProductCreate`,
  `PlannedProductUpdate`).
- `ProductImportDtos.cs` (nuevo) — DTOs de vista previa, resultado y plantilla, con el motivo BFF de cada forma.
- `GetProductImportTemplate.cs` (nuevo) — query y handler de la plantilla (monedas en uso ∪ por defecto, tasas IVA activas).
- `PreviewProductImport.cs` (nuevo) — command y handler de la vista previa.
- `ImportProducts.cs` (nuevo) — command y handler de la confirmación, todo o nada en un guardado.
- `IProductRepository.cs` (modificar) — `FindByVariantCodesForUpdateAsync`.
- `ExternallyManagedProducts.cs` (modificar) — método que dice qué campos protegidos cambia un plan de importación, junto a
  `EnsureAllowed` y con su misma lista.
- `ExternalProductWriter.cs` (modificar sólo si se extrae) — `GalleryFileOf` a un helper interno compartido con la importación,
  en vez de copiarlo.

Infrastructure (`src/Modules/Catalog/Modules.Catalog.Infrastructure/`):

- `Excel/ClosedXmlProductImporter.cs` (nuevo) — guardia de tamaño, encabezados y filas como texto crudo.
- `Excel/ClosedXmlProductImportTemplateBuilder.cs` (nuevo) — hoja `Productos` y hoja `Valores válidos` con validación de lista.
- `Excel/ClosedXmlProductExportBuilder.cs` (modificar) — lee sus encabezados de `ProductSheetColumns`.
- `Persistence/ProductRepository.cs` (modificar) — implementa `FindByVariantCodesForUpdateAsync` con `Aggregates()`.
- `CatalogInfrastructureExtensions.cs` (modificar) — registra el lector y la plantilla.
- `Modules.Catalog.Infrastructure.csproj` y los `packages.lock.json` que cambie el restore (modificar) — referencia a
  `BuildingBlocks.Infrastructure` (`SpreadsheetUploadGuard`, `ExcelCell`).

Api y Bootstrapper:

- `src/Modules/Catalog/Modules.Catalog.Api/ProductEndpoints.cs` (modificar) — las tres rutas y sus `Produces`.
- `src/Bootstrapper/Registration/CatalogRegistration.cs` (modificar) — los tres handlers y `ProductImportAnalyzer`.

Pruebas:

- `tests/Modules/Catalog/Modules.Catalog.UnitTests/ProductSheetColumnsTests.cs` (nuevo) — formatos de encabezado.
- `tests/Modules/Catalog/Modules.Catalog.UnitTests/ClosedXmlProductImporterTests.cs` (nuevo) — lector.
- `tests/Modules/Catalog/Modules.Catalog.UnitTests/ClosedXmlProductImportTemplateBuilderTests.cs` (nuevo) — plantilla.
- `tests/Modules/Catalog/Modules.Catalog.UnitTests/ExcelProductRowRulesTests.cs` (nuevo) — reglas de fila.
- `tests/Modules/Catalog/Modules.Catalog.UnitTests/ProductImportAnalyzerTests.cs` (nuevo) — análisis y plan.
- `tests/Modules/Catalog/Modules.Catalog.UnitTests/ImportProductsHandlerTests.cs` (nuevo) — confirmación y autorización.
- `tests/Modules/Catalog/Modules.Catalog.UnitTests/ProductImportTestDoubles.cs` (nuevo, si hace falta) — dobles del lector, las
  monedas y la moneda por defecto.
- `tests/Modules/Catalog/Modules.Catalog.UnitTests/FakeProductRepository.cs` (modificar) — el método nuevo.
- `tests/Bootstrapper/Bootstrapper.UnitTests/CatalogVariantTestDoubles.cs` (modificar) — el método nuevo en su
  `FakeProductRepository` (lanza, como lo que esas pruebas no usan).
- `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductImportApiTests.cs` (nuevo) — HTTP de punta a punta con
  `SharedCatalogHost` y la evidencia.
- `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductImportAtomicityApiTests.cs` (nuevo) — CA-7 con base propia
  (deja un trigger).
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeyTests.cs` y `ValidationErrorKeys.snapshot.txt` (modificar) —
  `ExcelProductRowRules` en `ExcelRowValidators` y sus líneas en el snapshot. **Toca `tests/ArchitectureTests/`**: el gate lo
  avisa como «Requiere autorización del owner»; se registra en el comentario de cierre (no frena, regla del 2026-12-06).

Documentación:

- `README.md` (modificar) — fila de `/catalog/products` en la tabla de rutas (`import/template`, `import/preview`, `import`) y
  una nota en la sección de Catálogo con los límites de la v1.

## 6. Pasos

Tres bloques, un implementador por bloque (`CLAUDE.md` § Ejecución de planes). Cada paso: prueba primero (RED con su salida
literal), después el cambio. Las pruebas unitarias van en `Modules.Catalog.UnitTests`; las de integración, filtradas por nombre.

### Bloque 1 — Columnas, lector y plantilla

1. **Encabezados compartidos.** RED: `ProductSheetColumnsTests.ParsesPriceDiscountAndFinalHeaders` afirma que `Precio base COP`
   da `COP`, `Descuento 1-9 (%)` da `(1, 9)`, `Final 1-9 USD` se reconoce como derivada y `Descuento 9-1 (%)` no es un rango
   válido. GREEN: `ProductSheetColumns`. Después `ClosedXmlProductExportBuilder` lee de ahí sus encabezados, y
   `ClosedXmlProductExportBuilderTests` (ya existente) sigue en verde sin tocarla. Cubre CA-1 y CA-4 (columnas `Final`).
2. **Lector.** RED en `ClosedXmlProductImporterTests`:
   - `ReadsAnExportedWorkbookRowByRow`: un libro armado con `ClosedXmlProductExportBuilder` vuelve con sus códigos, precios por
     moneda, descuentos por rango y `RowNumber` desde 2, y las columnas `Final` no aparecen.
   - `ReportsWhichOptionalColumnsCame`: un libro sólo con `Código`, `Producto` y `Precio base COP` marca las demás como ausentes.
   - `SkipsBlankRows`.
   - `RejectsAWorkbookWithoutCodeOrName`, `RejectsAWorkbookWithoutAnyBasePrice`, `RejectsAnUnsupportedCurrency`,
     `RejectsARepeatedRecognizedHeader`: `catalog.import.header_mismatch`.
   - `RejectsBytesThatAreNotAWorkbook`: `catalog.import.unreadable`.
   - `RejectsAFileOverTheCompressedLimit` y `RejectsAZipThatGrowsOverTheUncompressedLimit`: `catalog.import.too_large`.
   GREEN: `IExcelProductImporter` + `ClosedXmlProductImporter` y la referencia a `BuildingBlocks.Infrastructure` (con los lock
   files). Cubre CA-4 y CA-8.
3. **Plantilla.** RED: `ClosedXmlProductImportTemplateBuilderTests.TheFirstSheetCarriesTheExportHeadersAndOneBasePricePerCurrency`
   (con COP y USD: los ocho fijos más `Precio base COP`, `Precio base USD`, en ese orden, hoja `Productos` primera) y
   `TheValuesSheetListsStatusesYesNoAndTaxRatesWithListValidation`. GREEN: `ClosedXmlProductImportTemplateBuilder` y su registro.
   Cubre CA-1.

### Bloque 2 — Reglas, análisis y casos de uso

4. **Reglas de fila.** RED en `ExcelProductRowRulesTests`, un caso por código de la tabla que decide la fila sola (`code_required`,
   `code_too_long`, `name_required`, `name_too_long`, `description_too_long`, `barcode_too_long`, `status_invalid`,
   `inventory_invalid`, `price_invalid` —texto, negativo, tres decimales, fuera de `numeric(18,2)`—, `discount_invalid`), cada
   uno afirmando `ErrorCode` y `PropertyName` (`Prices.COP`, `Discounts.1-9`); y `AcceptsTheValuesTheExportWrites` (`Activo`,
   `Inactivo`, `Sí`, `No`, vacíos). GREEN: `ExcelProductRowRules` + `ProductImportErrorCodes`; `ValidationErrorKeyTests` suma el
   validador a `ExcelRowValidators` y el snapshot sus líneas (`EveryValidatorRuleKeepsItsHttpKey` RED antes de actualizarlo).
   Cubre CA-5.
5. **Análisis.** RED en `ProductImportAnalyzerTests` (dobles: `FakeProductRepository`, `WriterTaxRateRepository`,
   `WriterOptionRepository`, un lector doble que devuelve filas):
   - `RejectsAMissingFileAWrongExtensionAndADeclaredSizeOverTenMegabytes` (`file_required`, `extension_invalid`, `too_large`),
     `RejectsAnEmptySheet` (`empty`), `RejectsMoreThanAThousandRows` (`too_many_rows`). Cubre CA-8.
   - `ANewCodeCreatesAProductWithoutOptionsAndAnExistingCodeUpdatesItsProduct`: `action` y `summary` (1 alta, 1 producto
     actualizado con dos filas, 3 variantes). Cubre CA-3.
   - `MarksEveryRowOfARepeatedCodeAndOfARepeatedBarcode` (`variant_duplicate`, `barcode_duplicate`),
     `ABarcodeOfAnotherVariantIsTaken` (`barcode_taken`), `ResolvesTheTaxRateByNameAndRejectsUnknownAmbiguousOrWithholding`
     (`tax_rate_not_found`, `tax_rate_ambiguous`, `tax_rate_not_vat`), `ACreationNeedsAPriceAndNoVariantNorDiscount`
     (`price_required`, `variant_not_supported`, `scale_not_found`), `ADiscountOnlyChangesAnExistingScale` (`scale_not_found`
     en un rango ajeno; en el propio, el plan trae el descuento nuevo con la restricción guardada),
     `RowsOfTheSameProductMustAgreeOnProductFields` (`product_fields_conflict`), `AnErrorRowIsLeftOutOfValidRowsAndSummary`.
     Cubre CA-5.
   - `AnAbsentColumnKeepsTheSavedValueAndABlankCellFollowsItsRule`: sin columna `Descripción` la del producto queda; con la
     columna vacía, se limpia; un `Precio base USD` vacío conserva el USD guardado. Cubre CA-4.
   - `TheExportedWorkbookRoundTripsWithoutChanges`: filas armadas desde un producto sembrado como las escribe la exportación
     → sin errores y el plan marca el producto sin cambios. Cubre CA-9.
   - `AShopifyProductRejectsProtectedChangesAndAcceptsTheRest` (`managed_externally` en nombre, código de barras, precio y
     estado; descripción, tasa y descuento pasan). Cubre CA-11.
   - `StatusFollowsTheProductWithoutOptionsAndEachVariantWithOptions` y `AllInactiveRowsOfAnInactiveProductChangeNothing`.
     Cubre CA-12.
   - `WarnsWhenAServiceIsMarkedAsTrackingInventory` (`inventory_ignored_for_service` en `warnings`, la fila sigue válida). Cubre
     CA-5.
   GREEN: `ProductImportAnalyzer`, `FindByVariantCodesForUpdateAsync` (interfaz, `ProductRepository`, los dos
   `FakeProductRepository`) y el método nuevo de `ExternallyManagedProducts`.
6. **Casos de uso.** RED en `ImportProductsHandlerTests`:
   - `AnyRowErrorAnswersRowsInvalidAndSavesNothing`: `catalog.import.rows_invalid` y el doble de unidad de trabajo sin guardados
     ni productos agregados. Cubre CA-6.
   - `AValidFileCreatesUpdatesRecordsPriceHistoryAndAudits`: el alta queda en `Added`, el producto actualizado tiene el precio
     nuevo, `AddPriceChanges` recibió la fila del cambio, la auditoría trae `catalog.product.created`, `catalog.product.updated`
     y `catalog.product.imported`, y la respuesta dice `importedCount = totalRows`, `errorCount = 0`. Cubre CA-6.
   - `AnInactiveProductIsActivatedUpdatedAndLeftAsTheFileSays`. Cubre CA-12.
   - `AnotherTenantOrAMissingPermissionIsForbiddenBeforeReadingTheFile` (en los tres handlers: `RequestForbiddenException`
     `authorization.denied` y el lector doble sin leer). Cubre CA-10.
   GREEN: `ProductImportDtos`, `GetProductImportTemplate`, `PreviewProductImport`, `ImportProducts` y su registro en
   `CatalogRegistration`.

### Bloque 3 — HTTP, transacción, evidencia y documentación

7. **Rutas e integración** (`ProductImportApiTests`, `SharedCatalogHost`, un tenant por prueba, filtradas por nombre):
   - `TheTemplateIsAnXlsxWithTheExportHeaders`: `200`, content type de Excel, `plantilla-productos.xlsx`, encabezados de CA-1.
     Cubre CA-1.
   - `PreviewListsValidRowsAndErrorsAndWritesNothing`: un archivo con un alta, una actualización de un producto sembrado por la
     API y una fila sin nombre → `200` con la forma de §2 y, después, el producto sembrado sigue con su versión y su precio
     (`GET …/products/{id}`) y el listado no tiene el alta. Deja la evidencia
     **`catalog_products_import_preview.json`**. Cubre CA-2 y CA-5.
   - `ImportCreatesAndUpdatesInOneGo`: el mismo archivo sin la fila mala → `200` con la forma de §2; el `GET` del producto
     actualizado muestra el precio nuevo, su historial queda en `catalog.product_price_changes` (leído por SQL filtrando por el
     tenant de la prueba, como `ProductPriceHistoryApiTests.ReadHistoryAsync`: ahí lo guardado es lo que se prueba) y el alta
     existe con su código. Deja **`catalog_products_import_confirm.json`**. Cubre CA-3 y CA-6.
   - `ImportWithARowErrorAnswersRowsInvalidAndWritesNothing`: `422 catalog.import.rows_invalid` y nada cambia. Deja
     **`catalog_products_import_rows_invalid.json`**. Cubre CA-6.
   - `ReuploadingTheExportChangesNothing`: exporta con el doble de subida de `ProductExportApiTests` (necesita su propio host:
     `StartDatabaseAsync` + `new QepApiFactory` con el almacenamiento capturado, motivo en una línea), sube ese libro a la vista
     previa y a la confirmación, y la versión de cada producto sigue igual. Cubre CA-9.
   - `FileErrorsAnswer422WithTheirCode`: sin archivo (`file_required`), `.csv` (`extension_invalid`), bytes basura
     (`unreadable`), sin `Producto` (`header_mismatch`); el cuerpo no trae `errors`. Cubre CA-8.
   - `TheThreeRoutesAnswer403ForAnotherTenantAndWithoutPermission`: sin `catalog.product.manage` y con el permiso en otro
     tenant, `403` en las tres. Cubre CA-10.
   GREEN: las rutas en `ProductEndpoints`.
8. **Transacción única** (`ProductImportAtomicityApiTests`, base propia porque deja un trigger, como
   `ServiceContractsImportApiTests.FailInsertsNamedFallaAsync`): RED `AFailureWhileSavingLeavesNothingWritten`: un trigger que
   rechaza el `INSERT` en `catalog.products` con nombre `Falla`, un archivo con dos altas (la segunda `Falla`) y un cambio de
   precio a un producto sembrado → la confirmación no responde `200`, y después ninguna de las altas existe y el producto
   sembrado conserva su precio y su versión. GREEN: ya debería pasar con el guardado único del paso 6; si no, se corrige el
   handler, no la prueba. Cubre CA-7.
9. **Documentación.** `README.md`: rutas nuevas en la fila de `/catalog/products` y los límites de la v1 en Catálogo. Sin prueba.

**Evidencia** (`TestResults/evidencia/`, por `ApiEvidence.WriteAsync`, contrato de `docs/evidencia.md` del plugin `qcode-dev-ai`
— `{ prueba, peticion, respuesta }` — con cuerpo de petición `new { file = "productos.xlsx", filas = … }` que describe las filas
de seed, sin bytes):

| Archivo | Prueba que lo deja |
| --- | --- |
| `catalog_products_import_preview.json` | `ProductImportApiTests.PreviewListsValidRowsAndErrorsAndWritesNothing` |
| `catalog_products_import_confirm.json` | `ProductImportApiTests.ImportCreatesAndUpdatesInOneGo` |
| `catalog_products_import_rows_invalid.json` | `ProductImportApiTests.ImportWithARowErrorAnswersRowsInvalidAndWritesNothing` |

Sólo datos de seed del harness (tenant y productos que la prueba crea; nombres como «Vela de soja», códigos como `VEL-001`).

## 7. Atajos prohibidos

- **Escribir sin revalidar:** la confirmación corre `ProductImportAnalyzer` entero sobre el archivo recibido; nunca reutiliza un
  resultado de la vista previa ni se salta reglas «porque ya pasaron».
- **Más de un guardado o una transacción por fila:** un solo `SaveChangesAsync` para todo el archivo; nada de despachar
  `CreateProductCommand`/`UpdateProductCommand` por producto ni de `Clear()` entre filas como Contratos.
- **Status HTTP a mano en el handler o en el endpoint:** todo sale por excepciones (`CatalogDomainException`,
  `RequestForbiddenException`) y `ApiExceptionHandler`. El endpoint sólo arma el comando y devuelve `Results.Ok`/`Results.File`.
- **Saltarse el 403 del handler** o devolver `404`: los tres handlers llaman `CatalogAuthorization.EnsureAuthorized` con
  `ProductManage` antes de leer el archivo, además de la política de la ruta.
- **SQL crudo o leer tablas de otro módulo:** todo por `IProductRepository` / `ITaxRateRepository` / `IOptionDefinitionRepository`
  del módulo; nada de `FromSql` ni de un adaptador en Bootstrapper.
- **Traducir errores de base en Application:** ya los traduce `CatalogUnitOfWork`; Application no referencia EF Core ni Npgsql.
- **Copiar reglas:** los encabezados salen de `ProductSheetColumns`; la lista de campos de Shopify, de `ExternallyManagedProducts`;
  la herencia de precios y escalas, de `ProductVariantChanges.Resolve`; los largos, de las constantes del dominio. Ningún literal
  `200`, `60`, `64` o `2000` repetido.
- **Mutar el agregado fuera del dominio** (asignar propiedades, tocar `_variants`) o crear escalas incompletas por un camino nuevo.
- **Consultas por fila (N+1):** tasas, productos, códigos de barras y biblioteca se leen una vez por archivo.
- **Validar sólo el status HTTP:** las pruebas leen lo escrito por la API (`GET` del producto, historial de precios), no sólo el
  `200`.
- **Pruebas tautológicas o acopladas:** el esperado sale de la tarjeta o de un valor a mano, no de recalcular con el código; nada
  de afirmar cuántas veces se llamó a algo interno salvo en los dobles de borde (unidad de trabajo, auditoría).
- **Silenciar errores:** ningún `catch` que trague una `CatalogDomainException` del guardado; sólo el análisis convierte en error
  de fila la que lanza `Product.Create`.
- **Evidencia tomada a mano** (un `curl` o una captura del agente): la dejan las pruebas por `ApiEvidence`.
- **Datos reales en una captura o un `.json`:** sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- La forma interna del plan (`PlannedProductCreate`/`PlannedProductUpdate`) y si el análisis devuelve el `Product` del alta ya
  construido o los datos para construirlo, mientras la vista previa no agregue nada al repositorio.
- Si `GalleryFileOf` se extrae de `ExternalProductWriter` a un helper compartido o la importación reutiliza otra pieza existente
  que dé lo mismo; copiarlo no.
- El texto exacto de los mensajes en español (tuteando) y el orden de los errores dentro de una misma fila.
- La firma del método nuevo de `ExternallyManagedProducts`, mientras la lista de campos protegidos viva una sola vez.
- Los nombres de las pruebas, si dicen lo mismo, y repartir los casos del paso 5 en más de una clase.
- La nota de `README.md`.

**Decisiones pendientes del owner** (no bloquean la v1; van en el comentario de cierre):

- **Crear productos con opciones y variantes nuevas desde el Excel.** Hace falta decidir de dónde salen las opciones: columnas
  nuevas por opción (`Opción 1`, `Valor 1`…, que la exportación también tendría que escribir) o emparejar el texto de `Variante`
  contra la biblioteca.
- **Crear escalas desde el Excel.** Una escala nueva necesita restricción (`PriceScaleRestriction`), que la planilla no trae; la
  única que nace incompleta hoy es la de la copia de escalas.
- **Borrar un precio con la celda vacía.** Hoy una celda vacía conserva el precio; borrarlo pediría otra convención.
- **Una acción `unchanged` en la vista previa,** para que la pantalla distinga las filas que no cambian nada (cambia el contrato).
