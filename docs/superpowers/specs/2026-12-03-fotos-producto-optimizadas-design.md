# Fotos de producto: optimizar al subir y usar la miniatura en las listas

**Estado:** borrador, pendiente de aprobación del owner. Cambia lo que se guarda de una foto y agrega campos al contrato HTTP.

## Pedido (literal)

> las imagene se cargaron con mucho peso, no pasaron por optimización en el backend?

> si debe optimizar ya deben haber proceso de optimizacion en el backend creo que en el módulo de messagin, revisa y crea un
> spec la idea es reducir tamaño y peso, generar thumbnail mostrar los thumbtail a la hora de seleccionar un producto para ser
> agregado a la lista de productos cuando se esté creando/editando una cotización, pedido. usar thumbnail en la lista de
> productos de ordenes de compra y el POS

> crea las tarjetas en trello con las tareas para los respectivos repos

## Qué hay hoy (verificado en `develop`, f5c144811)

- **Una foto de producto se publica tal como se subió.** `UploadCompletion.CompleteAsync` promueve el original sin tocarlo. Sólo
  recomprime `PaymentProof` y `ChatbotMedia`. El EXIF (GPS incluido) queda en la URL pública.
- **Hay dos optimizadores:**

  | Clase | Formatos | Salida | Transparencia |
  |---|---|---|---|
  | `ImageSharpMessagingImageCompressor` (Bootstrapper) | JPEG, PNG | JPEG q80, 1600 px | la aplana en blanco |
  | `ImageSharpPaymentProofImageProcessor` (Storage) | JPEG, PNG, WebP | WebP con pérdida q80, 2000 px | la conserva |

- **La miniatura ya existe.** `ImageSharpVariantGenerator` crea `thumbnail` (WebP, 320 px) y `FilePublication` la publica junto al
  original. Catálogo, Cotizaciones, POS y Compras no la exponen: todos dan la URL del original. En la base local, las 113 fotos
  `Product` disponibles tienen miniatura.
- **La miniatura de un PNG pesa de más.** El encoder no fija `FileFormat`. Las 13 miniaturas de PNG de Origen Botánico suman
  1.115 KB guardadas; recalculadas aparte (Pillow) dan 1.154 KB sin pérdida y 130 KB con pérdida q80. Es decir, hoy salen sin pérdida.
- **Medida de las 64 fotos de Origen Botánico** (Pillow, WebP q80): 82 MB originales, 9,2 MB a 2000 px y 6,9 MB a 1600 px. Es una
  estimación: ImageSharp dará cifras parecidas, no iguales.

## Enfoques

1. **Procesar al completar la subida, con el procesador de Storage (recomendado).** Reemplaza el original antes de promover, como
   ya se hace con comprobantes y chatbots. Cubre consola, Shopify y la copia del mayorista, porque los tres pasan por
   `UploadCompletion`. Costo: no se conserva el original.
2. **Reusar el compresor de Mensajería.** Da JPEG porque Meta lo exige; aplana el fondo transparente de los PNG de producto y
   rechaza WebP, que Catálogo sí admite. Descartado.
3. **Conservar el original y publicar una variante grande.** No pierde nada, pero guarda todo dos veces y obliga a cambiar
   `FilePublication` y a todos los que leen `PublicStorageKey`. Sólo vale la pena si el owner quiere conservar originales (P1).

## Diseño

### R1 — Optimizar la foto al completar la subida (`[backend]`)

- Sólo `FileOwnerType.Product` con `image/jpeg`, `image/png` o `image/webp`, después del antivirus y antes de generar la miniatura.
- Resultado: WebP **con pérdida**, calidad 80, lado mayor **1600 px** (el mismo de Mensajería), sin agrandar, con `AutoOrient`, sin
  EXIF, ICC ni XMP, y conservando la transparencia. Nunca `ColorProfileHandling.Convert` (ver `Directory.Build.props`).
- Se generaliza el procesador de comprobantes con el lado máximo como parámetro; no se escribe un tercero. El comprobante sigue
  en 2000 px.
- Mismo mecanismo que `KeepPaymentProofInStagingAsync`: sube a la clave de staging, relee el checksum con `StatAsync` y llama a
  `FileResource.ReplaceContentWithProcessedImage`, que hoy sólo acepta `PaymentProof` y `ChatbotMedia` y pasa a aceptar `Product`.
  Luego sigue el camino normal: miniatura desde el contenido ya procesado, `PromoteAsync` con el checksum nuevo y `Promote`.
- Una imagen ilegible o de más de 40 MP queda en cuarentena con los códigos de hoy (`storage.image.invalid`,
  `storage.image.dimensions_too_large`).
- **Lo que cambia hacia afuera:** tras completar, `mimeType` es `image/webp`, el nombre termina en `.webp`, `sizeBytes` es el nuevo
  y la URL pública termina en `original.webp`. No hay campos, rutas ni códigos nuevos. El tope de subida sigue en 25 MB.

### R2 — Miniatura con pérdida (`[backend]`, misma rama que R1)

`ImageSharpVariantGenerator` fija `FileFormat = WebpFileFormatType.Lossy`. Conserva 320 px y calidad 80. Aplica a las miniaturas
nuevas de cualquier dueño.

### R3 — Exponer la miniatura

**Catálogo, cotizaciones y pedidos: ya tiene tarjeta, no se duplica.** La hace <https://trello.com/c/5522Naqx> en
`feature/miniaturas-producto`: `thumbnailUrl` en `ProductListItemDto` y `ProductSellableVariantDto`, y `productThumbnailUrl` en
`QuotationItemResponse`. Cubre el selector de cotizaciones y pedidos, sus líneas, y el catálogo propio de la orden de compra, que
lee esos mismos DTO.

**POS y catálogo del mayorista (`[backend]`, rama aparte, después de esa):**

| DTO | Campo nuevo | Qué trae |
|---|---|---|
| `PosCatalogProductResponse` | `string? ThumbnailUrl` | la miniatura de la portada |
| `PosProductResponse` | `string? ThumbnailUrl` | la de la foto de la variante o, sin ella, la de la portada |
| `SupplierCatalogItemDto` | `string? ThumbnailUrl` | igual, con la foto del mayorista |

- Mismas reglas que `ImageUrl` (`CatalogVariantReads.ImageUrlOf`): archivo del tenant dueño, disponible y publicado. Sin miniatura,
  `null`; nunca se inventa ni se reemplaza por el original en el backend.
- Es un campo aparte y no un cambio de `ImageUrl`: la hoja de detalle del producto en Compras necesita la foto grande.
- El campo del mayorista atraviesa `WholesaleCatalogReader`, los puertos de Wholesale y `PurchasesWholesaleCatalog`.

### R4 — Pantallas (`[frontend]`)

- Selector y líneas de cotización y pedido, y tabla de productos: <https://trello.com/c/ZGEVCLKc>, ya implementado como parche.
- Nueva tarjeta: tarjetas de la cuadrícula del POS, tarjetas del catálogo de la orden de compra y su carrito. Usan la miniatura y
  caen a `imageUrl` si falta. La hoja de detalle sigue con `imageUrl`.

## Decisiones del owner

- **P1. ¿Se reemplaza el original?** Recomendado: **sí**, igual que en comprobantes y chatbots. No se podrá recuperar la foto en
  resolución mayor a 1600 px desde QEP.
- **P2. ¿Qué se hace con las fotos ya subidas?** R1 sólo actúa sobre subidas nuevas. Recomendado: no hacer un proceso masivo
  ahora; las listas ya se alivian con la miniatura. Las 64 de Origen Botánico se vuelven a subir con el script después del
  despliegue. Reemplazarlas purga los archivos actuales de producción; los originales están en el PC del owner. Un proceso para
  todos los tenants borraría originales sin copia y necesitaría su propio spec.

## Decisiones tomadas por quien escribe (se pueden corregir)

- 1600 px y no 2000: el 25 % menos de peso en la medida, y alcanza para la ficha de la tienda.
- «Lista de productos de órdenes de compra» se entiende como el catálogo donde se eligen y su carrito. Las líneas de una orden ya
  guardada no pintan foto hoy y no se les agrega.

## Fuera de alcance

Tienda pública (`qep-storefront`), app de bodega, logos, banners y plantillas. La tienda se beneficia de R1 sin cambios, porque lee
la misma URL.

## Pruebas (TDD)

- Unitarias del procesador: JPEG y PNG grandes bajan a 1600 px; una chica no crece; la transparencia se conserva; sin EXIF; la
  salida es WebP con pérdida; el comprobante sigue en 2000 px.
- Unitaria de la miniatura: desde un PNG, la salida es WebP con pérdida (chunk `VP8 ` o `VP8X`+`VP8 `, no `VP8L`).
- Dominio: `ReplaceContentWithProcessedImage` acepta `Product` y sigue rechazando los demás dueños.
- Integración: subir un PNG `Product` deja `image/webp`, nombre `.webp`, miniatura y URL pública `.webp`; un dueño distinto queda
  intacto; la subida de sistema (Shopify, mayorista) también optimiza; una imagen ilegible queda en cuarentena.
- POS y Compras: `thumbnailUrl` con miniatura publicada, `null` sin ella y `null` con un archivo de otro tenant.

## Migraciones y despliegue

Sin migraciones. Campos opcionales: el orden de despliegue entre backend y frontend no rompe nada.

Risk: medio. Reemplaza el contenido de las fotos nuevas de todos los tenants, sin vuelta atrás para esas fotos.
