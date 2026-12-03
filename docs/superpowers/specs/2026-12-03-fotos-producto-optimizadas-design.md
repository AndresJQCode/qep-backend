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

## Evaluación del optimizador (pedido del owner, 2026-12-03)

> La optimización se va a usar desde diferentes módulo evalúa si donde está hoy día es donde debería estar y revisa que mejoras se le
> pueden hacer o que falencias tiene teniendo en cuenta lo hallazgos el sistema debe poder recibir un PNG y optimizarlo a PNG igual
> revisa si todo ese funcionamiento es debido a una vulnerabilidad en el paquete nuget que optimiza las imágenes

### Dónde está hoy

Tres implementaciones en dos lugares, cada una con su propia copia de las reglas:

| Implementación | Proyecto | `Configuration` | Tope | Salida |
|---|---|---|---|---|
| `ImageSharpVariantGenerator` (miniatura) | Storage.Infrastructure | `ImageSharpConfiguration` (JPEG, PNG, WebP) | 40 MP | WebP sin `FileFormat` |
| `ImageSharpPaymentProofImageProcessor` | Storage.Infrastructure | la misma | 40 MP | WebP con pérdida, 2000 px |
| `ImageSharpMessagingImageCompressor` | Bootstrapper | propia (JPEG, PNG) | 40 MP | JPEG q80, 1600 px |

`ChatbotMediaProcessing` (Bootstrapper) hace que Storage use el compresor de Mensajería para los archivos de chatbot.

### Fallas

1. **Reglas copiadas.** El tope de píxeles, la lista de formatos, el filtro de excepciones del decodificador y la limpieza de
   metadatos están repetidos. Un aviso nuevo de ImageSharp hay que cerrarlo en dos `Configuration`.
2. **Comportamientos distintos sin motivo:** 1600 contra 2000 px, y sólo Mensajería usa `TargetSize`, que baja la escala al leer un
   JPEG grande. Storage decodifica la imagen entera: unos 160 MB de RAM para una foto de 40 MP.
3. **La miniatura de un PNG sale sin pérdida** (ver «Qué hay hoy»).
4. **No hay tope de concurrencia.** Cada subida carga el archivo entero (hasta 25 MB) y lo decodifica completo. Varias subidas
   grandes a la vez pueden agotar la memoria del pod.
5. **El perfil de color se borra sin convertir.** Una foto de iPhone en Display P3 queda con colores más apagados. Convertir no es
   seguro en 3.1.12 (GHSA-gwg2-r3hj-4w44).
6. **Un comentario equivocado.** `ImageSharpMessagingImageCompressor` dice que deja fuera WebP porque es «vector de los avisos».
   Ninguno de los seis avisos suprimidos toca WebP: Mensajería no lo comprime porque un WebP sale como sticker.

### Seguridad: ¿el diseño viene de una vulnerabilidad?

En parte:

- **Sí.** Las `Configuration` restringidas sacan TIFF, que concentra cinco de los seis avisos suprimidos en
  `Directory.Build.props`, y nunca se usa `ColorProfileHandling.Convert` (el sexto, ICC). Que no se acepte TIFF viene de ahí.
- **No.** El JPEG de Mensajería viene de Meta (5 MB por imagen y sin EXIF), y la miniatura sin pérdida es un default olvidado.
- **Hueco abierto.** GHSA-44ch-5xxf-8g8f (High, CVSS 7.5) afecta el **decodificador de PNG** de 3.1.12. Un PNG con perfiles
  heredados en sus bloques de texto puede agotar la memoria o colgar la lectura, y lo alcanzan `Image.Load` e `Image.Identify`, o
  sea, cualquier PNG subido. No está suprimido porque NuGet todavía no lo reporta: `dotnet list package --vulnerable` muestra sólo
  los seis de siempre (corrido el 2026-12-03). El dato sale de la lista de avisos de Six Labors en GitHub. Está corregido en 3.2.1 y
  4.1.4; no hay 3.1.x con el arreglo. Mitigación sin subir de versión: `DecoderOptions.SkipMetadata = true`. Con eso también se
  pierde la orientación EXIF, así que se aplicaría sólo al leer PNG, que casi nunca la usa.
- **Subir de versión** cierra los siete avisos, pero 3.2.x y 4.x validan una licencia de Six Labors al compilar
  (`.claude/rules/build-y-despliegue.md`). Según su página de precios, una empresa que factura más de USD 1 M al año y usa la
  librería como dependencia directa en software cerrado necesita licencia comercial: USD 799 al año hasta 10 desarrolladores.

### Medida: PNG optimizado como PNG

Las 13 PNG de Origen Botánico (Pillow, lado mayor 1600 px). Sólo 1 de las 13 tiene transparencia real.

| Salida | Peso total | Pérdida |
|---|---|---|
| original | 68,1 MB | — |
| PNG sin pérdida, compresión máxima | 40,4 MB | ninguna |
| PNG con paleta de 256 colores | 5,1 MB | puede verse en degradados |
| WebP q80 | 1,7 MB | leve |

Un PNG de foto pesa mucho aunque se reduzca: sin pérdida baja 41 %, contra 97 % del WebP. Lo que más pesa es la cantidad de
píxeles, y una foto de producto casi nunca necesita transparencia.

## Enfoques

1. **Procesar al completar la subida, con el procesador de Storage (recomendado).** Reemplaza el original antes de promover, como
   ya se hace con comprobantes y chatbots. Cubre consola, Shopify y la copia del mayorista, porque los tres pasan por
   `UploadCompletion`. Costo: no se conserva el original.
2. **Reusar el compresor de Mensajería.** Da JPEG porque Meta lo exige, y eso aplana el fondo transparente de los PNG de producto.
   WebP no le llega: en Mensajería un WebP sale como sticker. Descartado para productos.
3. **Conservar el original y publicar una variante grande.** No pierde nada, pero guarda todo dos veces y obliga a cambiar
   `FilePublication` y a todos los que leen `PublicStorageKey`. Sólo vale la pena si el owner quiere conservar originales (P1).

## Diseño

### R0 — Un solo optimizador para todos los módulos (`[backend]`, cambio de arquitectura: lo autoriza el owner)

- Puerto `IImageOptimizer` en `BuildingBlocks.Application` y adaptador en `BuildingBlocks.Infrastructure/Imaging`, el único
  proyecto que referencia `SixLabors.ImageSharp`. Precedente: el saneador de HTML vive en `BuildingBlocks.Infrastructure/RichText` y
  lo comparten Soporte y Quotations.
- Cada uso pide un **perfil**: lado máximo, formato de salida («el mismo que entró», JPEG o WebP), calidad, con pérdida o no, y si
  aplana la transparencia. Perfiles: miniatura, comprobante, producto y saliente de Mensajería (JPEG, por Meta).
- Una sola `Configuration` restringida, un solo tope de píxeles, un solo filtro de excepciones, `TargetSize` siempre que haga falta
  reducir, `SkipMetadata` al leer PNG (GHSA-44ch-5xxf-8g8f) y un tope de optimizaciones simultáneas por proceso (falla 4).
- Storage y Mensajería dejan de referenciar ImageSharp: `ImageSharpVariantGenerator`, `ImageSharpPaymentProofImageProcessor` e
  `ImageSharpMessagingImageCompressor` pasan a usar el puerto. Subir de versión o cerrar un aviso se hace en un solo lugar.
- Los códigos de error no cambian (`storage.image.invalid`, `storage.image.dimensions_too_large` y el de Mensajería).

### R1 — Optimizar la foto al completar la subida (`[backend]`)

- Sólo `FileOwnerType.Product` con `image/jpeg`, `image/png` o `image/webp`, después del antivirus y antes de generar la miniatura.
- Lado mayor **1600 px** (el mismo de Mensajería), sin agrandar, con `AutoOrient`, sin EXIF, ICC ni XMP. Nunca
  `ColorProfileHandling.Convert` (ver `Directory.Build.props`).
- **Formato de salida** (decisión P3): JPEG y WebP salen en WebP con pérdida q80; un **PNG sale en PNG**, como pidió el owner,
  con la transparencia intacta.
- Usa el perfil «producto» de R0. El comprobante sigue en 2000 px.
- Mismo mecanismo que `KeepPaymentProofInStagingAsync`: sube a la clave de staging, relee el checksum con `StatAsync` y llama a
  `FileResource.ReplaceContentWithProcessedImage`, que hoy sólo acepta `PaymentProof` y `ChatbotMedia` y pasa a aceptar `Product`.
  Luego sigue el camino normal: miniatura desde el contenido ya procesado, `PromoteAsync` con el checksum nuevo y `Promote`.
- Una imagen ilegible o de más de 40 MP queda en cuarentena con los códigos de hoy (`storage.image.invalid`,
  `storage.image.dimensions_too_large`).
- **Lo que cambia hacia afuera:** un JPEG o WebP queda con `mimeType` `image/webp`, nombre `.webp` y URL pública `original.webp`;
  un PNG conserva `image/png` y `.png`. `sizeBytes` es el nuevo. No hay campos, rutas ni códigos nuevos. El tope de subida sigue en
  25 MB.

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
- **P3. ¿Cómo sale un PNG?** El owner pidió que un PNG salga como PNG. Las opciones, con la medida de arriba:
  a) PNG sin pérdida, sólo reducido y con compresión máxima (40,4 MB las 13: sin pérdida, pero pesado);
  b) PNG con paleta de 256 colores (5,1 MB: liviano, aunque puede verse en degradados);
  c) PNG sólo si tiene transparencia real y WebP si no (1 de las 13 la tiene).
  Recomendado: **c**. Conserva la transparencia, que es lo que el PNG aporta en una foto de producto, y las demás pesan unas 25 veces
  menos que con a).
- **P4. Licencia de ImageSharp.** Subir a 3.2.1 o 4.1.4 cierra GHSA-44ch-5xxf-8g8f y los seis suprimidos, pero puede exigir licencia
  comercial. Recomendado: aplicar ya la mitigación de R0 (`SkipMetadata` en PNG) y que el owner decida la licencia aparte. Con R0,
  la subida toca un solo proyecto.
- **P5. Autorizar R0**, que es un cambio de arquitectura: un paquete externo nuevo en `BuildingBlocks.Infrastructure` y Storage y
  Mensajería pasando a depender de ese puerto.

## Decisiones tomadas por quien escribe (se pueden corregir)

- 1600 px y no 2000: el 25 % menos de peso en la medida, y alcanza para la ficha de la tienda.
- «Lista de productos de órdenes de compra» se entiende como el catálogo donde se eligen y su carrito. Las líneas de una orden ya
  guardada no pintan foto hoy y no se les agrega.

## Fuera de alcance

Tienda pública (`qep-storefront`), app de bodega, logos, banners y plantillas. La tienda se beneficia de R1 sin cambios, porque lee
la misma URL.

## Pruebas (TDD)

- Unitarias del optimizador: JPEG y PNG grandes bajan a 1600 px; una chica no crece; la transparencia se conserva; sin EXIF; cada
  perfil da su formato (PNG según P3, WebP con pérdida, JPEG para Mensajería); el comprobante sigue en 2000 px; un PNG con un bloque
  de texto con perfil heredado no se decodifica como metadato (`SkipMetadata`); el tope de concurrencia limita las optimizaciones
  simultáneas.
- Arquitectura: sólo `BuildingBlocks.Infrastructure` referencia `SixLabors.ImageSharp`.
- Unitaria de la miniatura: desde un PNG, la salida es WebP con pérdida (chunk `VP8 ` o `VP8X`+`VP8 `, no `VP8L`).
- Dominio: `ReplaceContentWithProcessedImage` acepta `Product` y sigue rechazando los demás dueños.
- Integración: subir un JPEG `Product` deja `image/webp`, nombre `.webp`, miniatura y URL pública `.webp`; un PNG sale según P3;
  un dueño distinto queda
  intacto; la subida de sistema (Shopify, mayorista) también optimiza; una imagen ilegible queda en cuarentena.
- POS y Compras: `thumbnailUrl` con miniatura publicada, `null` sin ella y `null` con un archivo de otro tenant.

## Migraciones y despliegue

Sin migraciones. Campos opcionales: el orden de despliegue entre backend y frontend no rompe nada.

Risk: medio. Reemplaza el contenido de las fotos nuevas de todos los tenants, sin vuelta atrás para esas fotos.
