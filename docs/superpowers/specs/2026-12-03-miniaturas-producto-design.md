# Miniatura del producto en el catálogo y en las líneas de cotización y pedido

Fecha: 2026-12-03 · Tarjeta: <https://trello.com/c/5522Naqx> · Frontend: <https://trello.com/c/ZGEVCLKc> · Rama:
`feature/miniaturas-producto`, desde `develop` `f5c144811`.

**Estado:** aprobado. Respuesta del owner (2026-12-03, comentario en la tarjeta): «aprobado», contrato y D-1 a D-7 como se recomiendan.

## 1. Pedido (literal de la tarjeta)

> El frontend quiere pintar la miniatura (320px WebP) del producto en: tabla de productos, líneas de cotización/pedido
> (crear/editar/detalle) y la modal de selección de productos. Hoy las respuestas sólo traen la URL de la imagen original, así que se
> descargan imágenes completas en listas.

> - `ProductListItemDto` (`CatalogDtos.cs`, junto a `ImageUrl` ~línea 55): agregar `string? ThumbnailUrl`.
> - `ProductSellableVariantDto` (`CatalogDtos.cs` ~línea 202): agregar `string? ThumbnailUrl`.
> - `QuotationItemResponse` (`QuotationsDtos.cs:1164`): agregar `string? ProductThumbnailUrl` (cubre también el detalle del pedido, que
>   reutiliza esa forma).
> - Mismas reglas que `ProductReadLookups.UrlOf` […]: archivo del tenant, disponible y publicado; si no, `null`. […] Para el de
>   variante: foto propia o, sin ella, la principal del producto (igual que `ImageUrl`).
> - `CatalogVariantReads.ImageUrlOf` (Bootstrapper, usado por Quotations) necesita el equivalente para la miniatura.
> - Imágenes anteriores a las miniaturas o aún en proceso: `ThumbnailUrl = null` (el frontend cae a la original). No inventar la URL.

## 2. Cómo funciona hoy (verificado en el código)

**Cuándo existe la miniatura**

- `UploadCompletion.cs:76-104` genera la variante `thumbnail` de toda imagen que se promueve, la sube al bucket privado y sólo
  después deja el archivo `Available`, todo en un guardado. Si no se puede generar, el archivo va a cuarentena (`:80-84`). No hay
  proceso en segundo plano. La excepción es `PaymentProof`, que no lleva miniatura (`:59-62`).
- `AddVariant` exige `PendingScan` (`FileResource.cs:407`) y `Publish` exige `Available` (`:435`): al publicar, las variantes ya están
  completas y no cambian después.
- `FilePublication.PublishAsync` (`FilePublication.cs:37-56`) copia el original y cada variante **antes** de que quien llama guarde
  `PublicStorageKey`. Si una copia falla, borra lo copiado y lanza. La versión del primer commit del repo (`0d3e5e911`) ya copiaba las
  variantes.
- La clave pública sale de `StorageKey.PublicVariantFor` (`StorageKey.cs:28-29`): `…/media/<id>/variants/thumbnail.webp`. Esa clase es
  `internal`, igual que `FileResourceMapping.VariantPublicUrl` (`StorageDtos.cs:76-80`): **Bootstrapper no puede llamarlas hoy**.

**Quién lee la foto del producto**

- `ProductImageLookup.ToRef` (`ProductImageLookup.cs:54-60`) arma `ProductImageRef` (`IProductImageLookup.cs:46`), sólo con `PublicUrl`.
- `FileResourceRepository.GetAsync` y `ListByIdsAsync` (`:11-33`) **ya incluyen `Variants`**, en un lote: la miniatura no agrega
  consultas ni N+1.
- La regla de tenant y disponibilidad está dos veces, a propósito: `ProductReadLookups.UrlOf` (`ProductMapping.cs:37-43`) y
  `CatalogVariantReads.ImageUrlOf` (`CatalogVariantReads.cs:113-122`).
- **La línea no congela la foto:** congela nombre y código; «portada y escalas siguen siendo las de hoy»
  (`QuotationResponseComposer.cs:338-342`). Se lee al vuelo con `QuotationProductLookup.cs:49-60`.
- El pedido reutiliza `QuotationResponseComposer.ToItemResponse` con un `with` (`OrderResponseComposer.cs:87`); es el único
  constructor de `QuotationItemResponse` en `src`.
- Catalog y Quotations no guardan estas respuestas en caché ni en la base.

**Todos los consumidores de la foto**

| Consumidor | Dónde | ¿Lleva miniatura en esta tarjeta? |
|---|---|---|
| Listado de productos y variante vendible | `ListProducts.cs:166-192`, `ProductMapping.cs:301-329` | **Sí** |
| Líneas de cotización y pedido | `QuotationProductLookup`, `QuotationResponseComposer.cs:342` | **Sí** |
| Catálogo propio de la orden de compra | el frontend pide `GET …/catalog/products?includeVariants=true` (`use-purchase-catalog.ts`) | **Sí**, por el mismo DTO (§ 3) |
| Detalle del producto y galería | `ProductMapping.cs:48-78`, `195-228` | No: el formulario muestra la foto grande |
| POS | `PosProductLookup.cs:58,146` | No: <https://trello.com/c/MnTgetXo> |
| Mayorista y catálogo del proveedor vinculado | `WholesaleCatalogReader.cs:186,265`, `PurchasesWholesaleCatalog.cs:45`, `ListSupplierCatalog.cs:96` | No: la misma tarjeta (sólo `SupplierCatalogItemDto`) |
| Tienda pública y carrito | `StoreCatalogReader.cs:87,139,150,161,216` | No: fuera de alcance |
| Pedido del comprador | `IBuyerOrderGateway.cs:416` | No: usa `QuotationVariantRef.ImageUrl`, que no cambia |
| Copiloto | `CopilotDirectoryTools.cs` y `CopilotDocumentTools.cs` proyectan campos a mano | No, y no se filtra solo |
| PDF de cotización y pedido | los mappers no leen `ProductImageUrl` | No |
| Copia de la foto al distribuidor | `PurchasesProductImages.cs:96-123` lee el archivo, no la URL | No |
| Reporting | sin uso de la foto | No |

**Fotos de Shopify.** No son externas: `ShopifyProductImageStore` guarda los bytes como archivo `Product` de Storage, con miniatura. Pero
ni ese camino ni `PurchasesProductImages` ni `StorageSystemUploads` **publican** el archivo; sólo lo hace `PUT /files/{id}/publication`,
que llama el frontend en la subida manual. Esas fotos traen `imageUrl: null` hoy y traerán `thumbnailUrl: null`. Es un hueco previo a esta
tarjeta (§ 9, R-1).

## 3. Encaje con «fotos optimizadas» (spec vecino)

`feature/fotos-producto-optimizadas` (`367537174`), `2026-12-03-fotos-producto-optimizadas-design.md`:

- **R1 y R2** cambian el contenido del original y de las miniaturas nuevas. La clave de la miniatura sigue siendo
  `variants/thumbnail.webp`, distinta de `original.webp`: no chocan. Los dos cambios pueden mergearse en cualquier orden.
- **R3 (POS y mayorista, `MnTgetXo`)** espera esta tarjeta. Le alcanza con lo que deja D-3 y D-4: `ProductImageRef.ThumbnailPublicUrl` ya
  viene cargado en los diccionarios que `PosProductLookup` y `WholesaleCatalogReader` piden, y `CatalogVariantReads.ThumbnailUrlOf` tiene la
  misma firma que `ImageUrlOf` (con el tenant del mayorista, no el del comprador). R3 no toca Storage ni agrega consultas.
- **«Cubre el catálogo propio de la orden de compra»: cierto en los datos, no en la pantalla.** El proveedor externo usa `fetchProducts`
  con `includeVariants: true`, el mismo DTO. Pero `fromProductListItem` (`purchase-catalog.ts`) sólo copia `imageUrl`: pintarla es de la
  tarjeta frontend <https://trello.com/c/ecHBdH7H>. El proveedor vinculado lee `SupplierCatalogItemDto` y queda en `MnTgetXo`.

## 4. Decisiones

**Del owner** (las dos que trae la tarjeta)

- **D-1. Fotos publicadas sin miniatura: `null`, sin backfill.** Recomendado. Por § 2 no debería haber fotos `Product` publicadas sin
  ella, salvo filas antiguas. Alternativa: un proceso que las regenere; escribe en R2 y en la base y necesita su propio spec.
- **D-2. Nombres `thumbnailUrl` y `productThumbnailUrl`.** Recomendado: son los que lee el parche del frontend. Alternativa: un objeto
  `image { url, thumbnailUrl }`; rompe el contrato actual.

**De quien escribe** (se pueden corregir)

- **D-3. La URL la calcula Storage, con un método público nuevo** en `Modules.Storage.Application`:
  `FilePublicUrls.VariantUrlOf(FileResource, string variantName, IPublicObjectStorage) : string?`. Da `null` sin `PublicStorageKey`, sin
  bucket público o sin esa variante. `StorageDtos` pasa a usar el mismo cálculo y su respuesta no cambia. El nombre `thumbnail` queda en
  una constante pública que también usa el generador. Alternativa: hacer pública `StorageKey`, o armar la clave en Bootstrapper;
  expone o duplica el esquema de claves.
- **D-4. La miniatura es siempre del mismo archivo que la imagen.** Si la variante tiene foto propia sin miniatura, `thumbnailUrl` es `null`;
  **no** cae a la miniatura de la principal, porque pintaría otra foto. Sin foto propia, usa la de la principal. Alternativa: caer a la
  principal; muestra un producto equivocado.
- **D-5. El backend no pone la original en `thumbnailUrl`.** `null` significa «no hay miniatura» y el cliente decide. Alternativa: rellenarlo;
  le ahorra un `??` al frontend, que ya lo tiene (`thumbnailUrlOf`), y oculta qué fotos no la tienen.
- **D-6. Sólo los tres DTO pedidos.** Detalle y galería del producto no la llevan. Alternativa: agregarla también a
  `ProductVariantResponse`; ninguna pantalla la pide.
- **D-7. Campos internos nuevos al final y con `= null`** en `ProductImageRef`, `QuotationVariantRef` y `QuotationItemResponse`: las pruebas los
  construyen por posición. Riesgo: un adaptador que lo olvide compila; lo cubren las pruebas de § 8.

## 5. Contrato

Sin rutas, permisos, códigos de error ni cuerpos de petición nuevos. `null` viaja explícito, como `imageUrl`.

| Respuesta | Campo JSON | Tipo | `null` cuando |
|---|---|---|---|
| `ProductListItemDto` (`GET …/catalog/products`) | `thumbnailUrl` | `string?` | sin foto principal, archivo de otro tenant, no disponible, sin publicar o sin miniatura |
| `ProductSellableVariantDto` (`variants[]`, con `includeVariants=true`) | `thumbnailUrl` | `string?` | lo mismo, para la foto propia o, si no eligió, la principal (D-4) |
| `QuotationItemResponse` (`items[]` de cotización y de pedido, y todo lo que pase por el composer) | `productThumbnailUrl` | `string?` | lo mismo, y cuando la variante ya no existe |

- **Invariante:** si `thumbnailUrl` trae valor, `imageUrl` también, y son del mismo archivo. Al revés no.
- Formato: `<PublicBaseUrl>/tenants/<tenant>/media/<archivo>/variants/thumbnail.webp`, máximo 320 px por lado. El cliente no la construye.
- El motivo BFF se escribe en el doc de cada DTO: las listas pintan 40 a 64 px y no deben bajar el original.

## 6. ¿Puede dar 404?

- **Variante generada y sin publicar:** no; sin `PublicStorageKey` es `null`.
- **Publicación vieja sin variante:** no; sin fila en `file_variants` es `null`.
- **Reemplazo:** cada subida es un archivo con otro id y otra URL. No hay caché que pise.
- **Borrado, despublicación y purga:** `UnpublishAsync` borra original y variantes y limpia la clave, pero los borra **antes** del guardado. Entre
  uno y otro, o si el guardado falla, la fila anuncia objetos que ya no están. Le pasa igual a `imageUrl` hoy.
- **Republicar un archivo ya publicado y que falle una copia:** el rollback borra copias y la fila conserva la clave. Con una sola variante,
  lo que se pierde es el original, no la miniatura. También es previo.
- El selector del frontend tiene `onError`; la tabla de productos y las líneas no. Un 404 ahí se vería como imagen rota, igual que hoy.

## 7. Migración y despliegue

- **Migración: ninguna.** No se leen columnas nuevas, no hay SQL crudo y no se toca ningún dato.
- **Orden libre.** Frontend viejo: ignora el campo. Frontend nuevo con un pod viejo: el campo falta y usa la original. Durante el rollout, una
  misma pantalla puede alternar miniatura y original; no se rompe. `qep-android` configura `ignoreUnknownKeys` en su `ApiClient`.
- Volver atrás es desplegar la imagen anterior.

## 8. Archivos y pruebas

**Archivos**

- Storage: `FilePublicUrls.cs` (nuevo), `StorageDtos.cs`, `ImageSharpVariantGenerator.cs` (sólo la constante; R2 del spec vecino toca la misma
  clase y puede haber un conflicto trivial).
- Catalog: `IProductImageLookup.cs`, `CatalogDtos.cs` (`:158` y `:202`), `ProductMapping.cs` (`ThumbnailUrlOf`, `ToSellableDto`), `ListProducts.cs`.
- Quotations: `IQuotationProductLookup.cs`, `QuotationsDtos.cs`, `QuotationResponseComposer.cs`.
- Bootstrapper: `ProductImageLookup.cs`, `CatalogVariantReads.cs` (`ThumbnailUrlOf`), `QuotationProductLookup.cs`.
- `README.md`: la fila de `GET /products`, las líneas de cotización y «Biblioteca de archivos».

**Pruebas TDD.** El RED de los campos nuevos es de compilación, sin contenedores.

| Proyecto · clase | Prueba |
|---|---|
| Storage.UnitTests · `FilePublicUrlsTests` (nueva) | `APublishedFileWithTheVariantHasItsPublicUrl`, `AnUnpublishedFileHasNoVariantUrl`, `APublishedFileWithoutTheVariantHasNoUrl`, `WithoutAPublicBucketThereIsNoVariantUrl` |
| Bootstrapper.UnitTests · `ProductImageLookupTests` | `TheRefCarriesTheThumbnailUrlOfAPublishedImage`, `APublishedImageWithoutThumbnailHasANullThumbnailUrl`; `FindManyReadsEveryImageInASingleBatch` sigue en una lectura |
| Bootstrapper.UnitTests · `CatalogVariantReadsTests` | `ThumbnailUrlOfHidesAFileThatIsNotAvailableOrIsFromAnotherTenant` |
| Bootstrapper.UnitTests · `QuotationProductLookupTests` | `QuotationLookupReturnsTheThumbnailOfTheSameFileAsTheImage`, `AnOwnPhotoWithoutThumbnailDoesNotFallBackToTheMainThumbnail` |
| Catalog.UnitTests · `ProductMappingTests` | `SellableVariantThumbnailIsItsOwnOrTheMainOne`, `AnOwnPhotoWithoutThumbnailGivesNull`, `ThumbnailUrlOfHidesAFileThatIsNotAvailableOrIsFromAnotherTenant` |
| Quotations.UnitTests · `QuotationItemThumbnailTests` (nueva) | `TheLineCarriesTheThumbnailOfItsVariant`, `ALineWhoseVariantNoLongerExistsHasNoThumbnail` |
| Quotations.UnitTests · `OrderResponseComposerTests` | `TheOrderLineCarriesTheProductThumbnail` |
| Catalog.IntegrationTests · `ProductSellableVariantsApiTests` | `ListWithVariantsReturnsTheThumbnailOfEachPhoto` (inserta la fila en `storage.file_variants`; con y sin variante) |
| Catalog.IntegrationTests · `ProductImageApiTests` | ampliar `ALegacyProductPointingAtAnotherTenantsFileDoesNotLeakItsUrl` para que tampoco filtre la miniatura |

**Contrato y arquitectura.** `CatalogLayerTests.ApplicationOnlyReferencesTenancyAmongTheBusinessModules` sigue valiendo sin cambios: Catalog no
conoce Storage. No hay referencias nuevas entre módulos, así que no se espera el aviso «Requiere autorización del owner».
`BuyerOrdersAdapterTests` compara las propiedades del pedido del comprador, que no cambian. `OrderPdfDocumentMapperTests` y
`QuotationPdfDocumentMapperTests` construyen `QuotationItemResponse` por posición y compilan por D-7.

## 9. Fuera de alcance, riesgos y no verificado

**Fuera de alcance:** POS y catálogo del mayorista (<https://trello.com/c/MnTgetXo>), optimizar el original y las miniaturas pesadas de PNG (spec
vecino), tienda pública, pedido del comprador, detalle y galería del producto, backfill y cualquier cambio en `qep-frontend`.

- **R-1. Fotos importadas sin publicar** (Shopify y mayorista): no traen imagen ni miniatura. Publicarlas es otra tarjeta; este spec no la abre.
- **R-2. Ahorro menor al esperado en PNG:** el spec vecino mide 13 miniaturas de PNG en 1.115 KB, porque salen sin pérdida. Lo arregla su R2.
- **R-3. El detalle de la cotización no pintará foto con el parche actual:** `quote-detail-page.tsx:411` pasa `NO_IMAGES` y
  <https://trello.com/c/ZGEVCLKc> no lo toca. El dato sí viaja. El detalle del pedido sí la pinta.
- **R-4. Mezclar fotos en el catálogo de compra:** `purchase-catalog.ts` hace `variant.imageUrl ?? product.imageUrl`. Al pintar la miniatura no
  sirve `variant.thumbnailUrl ?? product.thumbnailUrl`: con foto propia sin miniatura mostraría la principal. Debe ser
  `thumbnailUrlOf(variant.thumbnailUrl, variant.imageUrl)` antes de caer al producto. Conviene avisarlo en `ecHBdH7H`.

**No verificado:** cuántas fotos publicadas de producción no tienen miniatura (no se consultó ninguna base); que los objetos existan en R2; el
parche del frontend corriendo (no está en su `develop`, `1d345247`); el uso real de estas rutas en `qep-android` (una búsqueda en `app/src` no
las encontró). Las pruebas propuestas no se han escrito ni corrido.

**Clase:** normal.

Risk: bajo — tres campos opcionales de lectura, sin migración, sin consultas nuevas y sin cambio de arquitectura; el único código compartido que se
toca es el cálculo de la URL de una variante en Storage.
