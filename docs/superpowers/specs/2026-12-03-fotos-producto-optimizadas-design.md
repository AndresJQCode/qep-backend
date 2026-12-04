# Motor de optimización de imágenes, fotos de producto y miniaturas en las listas

**Estado:** listo para aprobación. El owner decidió P1–P5 el 2026-12-03. Cambia lo que se guarda de una
imagen y agrega campos al contrato HTTP.

**Intención del owner (2026-12-03, literal):**

> Lo recomendado yo lo que quiero ea un motor de optimozacion de imágenes que se pueda usar en diferentes partes de la app que
> cargue imágenes y que la salida se un archivo con poco peso sin que pierda calidad y apariencia

Criterio que sale de ahí: **el resultado no debe verse distinto del original a tamaño real**, y entre las opciones que lo cumplen
gana la más liviana.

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

1. **Procesar al completar la subida, con un motor compartido (elegido; R0).** Reemplaza el original antes de promover, como
   ya se hace con comprobantes y chatbots. Cubre consola, Shopify y la copia del mayorista, porque los tres pasan por
   `UploadCompletion`. Costo: no se conserva el original.
2. **Reusar el compresor de Mensajería.** Da JPEG porque Meta lo exige, y eso aplana el fondo transparente de los PNG de producto.
   WebP no le llega: en Mensajería un WebP sale como sticker. Descartado para productos.
3. **Conservar el original y publicar una variante grande.** No pierde nada, pero guarda todo dos veces y obliga a cambiar
   `FilePublication` y a todos los que leen `PublicStorageKey`. Sólo vale la pena si el owner quiere conservar originales (P1).

## Diseño

### R0 — Motor de optimización compartido (`[backend]`; arquitectura autorizada por el owner, P5)

- Puerto `IImageOptimizer` en `BuildingBlocks.Application` y adaptador en `BuildingBlocks.Infrastructure/Imaging`, el único
  proyecto que referencia `SixLabors.ImageSharp`. Precedente: el saneador de HTML vive en `BuildingBlocks.Infrastructure/RichText` y
  lo comparten Soporte y Quotations.
- **Un archivo dañado es «no es una imagen», nunca un 500.** El motor conserva los `catch` que ya tienen los tres optimizadores
  de hoy, incluidos `NullReferenceException` e `IndexOutOfRangeException`, que ImageSharp 3.1.12 lanza al decodificar un JPEG con
  bytes dañados (commits `78e1bcf03` y `112cc40bd`, https://trello.com/c/mcHLyuuh). No tapa la cancelación ni la falta de memoria.
  Sus pruebas pasan al motor con una semilla fija, no con `Random.Shared`.
- Cada uso pide un **perfil**: lado máximo, regla de formato, calidad y si aplana la transparencia. Agregar un lugar nuevo que
  sube imágenes es elegir o declarar un perfil, no escribir otro optimizador.
- **Salida en WebP** (P3, decidida por el owner): toda imagen que se guarda en QEP sale en WebP, incluido un PNG transparente,
  porque WebP guarda transparencia. La única excepción es lo que va a Meta (WhatsApp y encabezados de plantilla), que sale en el
  formato que Meta acepta.
- **Calidad 85, no 80.** Medido con las 64 fotos de Origen Botánico a 1600 px (Pillow, `method=6`; SSIM por bloques de 8×8 sobre la
  luminancia):

  | Calidad | Peso total | SSIM mínimo | SSIM promedio |
  |---|---|---|---|
  | 75 | 5,2 MB | 0,914 | 0,973 |
  | 80 | 6,5 MB | 0,927 | 0,978 |
  | **85** | **8,4 MB** | **0,944** | **0,983** |
  | 90 | 11,7 MB | 0,963 | 0,988 |

  Con 85, el peor caso (la foto con más error medio) no se distingue del original en un recorte al 100 %. 90 pesa 40 % más para una
  diferencia que no se ve. ImageSharp dará cifras parecidas, no iguales; la prueba de aceptación de R1 lo mide con ImageSharp.
- **Nunca empeora:** si el resultado pesa más que lo que entró, la entrada ya está en el formato de salida y no hubo que reducir, se
  guarda lo que entró sin metadatos. Un JPEG ya optimizado que va a WhatsApp, o un WebP que se guarda, no se recodifica para quedar
  peor o más pesado. Un JPEG o un PNG que se guarda en QEP sale en WebP aunque pese más (decisión del owner, 2026-12-03, en
  https://trello.com/c/6OsBRGpn: «Lo recomendable sería que la salida fuera en webp, excepto para el tema de envío de mensajes de
  WhatsApp»).
- **Perfiles de esta entrega** (las decisiones por dueño son de quien escribe y se pueden corregir):

  | Perfil | Quién lo usa | Lado máx. | Formato | Calidad |
  |---|---|---|---|---|
  | Foto de catálogo | `Product` (consola, Shopify, mayorista) | 1600 | WebP con pérdida | 85 |
  | Banner | `Store` | 2400 | WebP con pérdida | 85 |
  | Logo | `Tenant` | 1024 | WebP sin pérdida | — |
  | Comprobante | `PaymentProof` | 2000 | WebP con pérdida | 80 (como hoy) |
  | WhatsApp | asesor, campañas, programados, `ChatbotMedia` | 1600 | JPEG (Meta) | 80 (decisión del owner 2026-12-03) |
  | Encabezado de plantilla | `MessageTemplate` | 1600 | JPEG; PNG si tiene transparencia (Meta no acepta WebP en plantillas) | 85 |
  | Miniatura | variante `thumbnail` de toda imagen | 320 | WebP con pérdida | 80 |

  Sin perfil quedan, a propósito: `SupportTicket` y `WmsEvidence`, que son evidencia y conviene guardar tal cual, y `User`/`Entity`,
  la biblioteca genérica, cuyo uso no se conoce. Igual se les genera la miniatura.
- El logo va en WebP **sin pérdida**: se imprime en el PDF de la cotización y en los membretes, donde un borde nítido importa más
  que unos KB. Typst lee WebP desde la 0.15.1, desplegada en `qcode-pdf` el 2026-09-20 (`.claude/rules/quotations-pos-catalog.md`).
- Una sola `Configuration` restringida, un solo tope de píxeles, un solo filtro de excepciones, `TargetSize` siempre que haga falta
  reducir, `SkipMetadata` al leer PNG (GHSA-44ch-5xxf-8g8f) y un tope de optimizaciones simultáneas por proceso (falla 4).
- Storage y Mensajería dejan de referenciar ImageSharp: `ImageSharpVariantGenerator`, `ImageSharpPaymentProofImageProcessor` e
  `ImageSharpMessagingImageCompressor` pasan a usar el puerto. Subir de versión o cerrar un aviso se hace en un solo lugar.
- Los códigos de error no cambian (`storage.image.invalid`, `storage.image.dimensions_too_large` y el de Mensajería).

### R1 — Optimizar al completar la subida (`[backend]`)

- Toda imagen (`image/jpeg`, `image/png`, `image/webp`) de un dueño con perfil en la tabla de R0, después del antivirus y antes de
  generar la miniatura. Hoy sólo se hace con `PaymentProof` y `ChatbotMedia`; se generaliza por perfil en vez de sumar un `if` por
  dueño.
- Sin agrandar, con `AutoOrient`, sin EXIF, ICC ni XMP. Nunca `ColorProfileHandling.Convert` (ver `Directory.Build.props`).
- **Prueba de aceptación** con ImageSharp, sobre un juego de fotos de producto de libre uso (no las de un cliente, que no son nuestras para versionar): el perfil «foto de catálogo» deja SSIM
  promedio de al menos 0,98 y baja el peso total en más de 80 % frente a originales de cámara. Si no lo alcanza, se ajusta la calidad, no el umbral.
- Mismo mecanismo que `KeepPaymentProofInStagingAsync`: sube a la clave de staging, relee el checksum con `StatAsync` y llama a
  `FileResource.ReplaceContentWithProcessedImage`, que hoy sólo acepta `PaymentProof` y `ChatbotMedia` y pasa a aceptar todo dueño
  con perfil. Luego sigue el camino normal: miniatura desde el contenido ya procesado, `PromoteAsync` con el checksum nuevo y
  `Promote`.
- Una imagen ilegible o de más de 40 MP queda en cuarentena con los códigos de hoy (`storage.image.invalid`,
  `storage.image.dimensions_too_large`).
- **Lo que cambia hacia afuera:** `mimeType`, nombre, `sizeBytes` y extensión de la URL pública pasan a ser los del archivo
  optimizado (un JPEG o un PNG quedan `image/webp` y `original.webp`). No hay campos, rutas ni
  códigos nuevos. El tope de subida sigue en 25 MB.
- **Mensajería** deja `ImageSharpMessagingImageCompressor` y pide el perfil «WhatsApp» al motor; `ChatbotMediaProcessing` también.
  El contrato de Mensajería con Meta no cambia: sigue saliendo JPEG.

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

- **P1. ¿Se reemplaza el original?** **Decidido (owner, 2026-12-03): sí**, igual que en comprobantes y chatbots. QEP no podrá devolver la imagen a
  más resolución que el lado máximo de su perfil.
- **P2. ¿Qué se hace con las fotos ya subidas?** **Decidido (owner, 2026-12-03):** sin proceso masivo en el backend; R1 sólo
  actúa sobre subidas nuevas. Las 64 fotos de Origen Botánico se reemplazan **una sola vez**, después del despliegue, con el
  script local `imagenes-origen-botanico/cargar-imagenes.ps1` y un modo `-Reemplazar`: sube las fotos nuevas y manda el `PUT` del
  producto con la galería nueva. El backend ya purga las anteriores (`Product.ReplaceGallery` suelta las que salen,
  `catalog.product.images-released.v1`, y Storage las borra si ninguna galería las nombra). Si algo falla antes del `PUT`, la
  galería vieja queda intacta. El script no es parte de este spec.
- **P3. Formato de salida.** **Decidido (owner, 2026-12-03, literal):** «Lo recomendable sería que la salida fuera en webp, excepto
  para el tema de envío de mensajes de WhatsApp que nos debemos adaptar a sus requerimientos». Reemplaza la decisión anterior del
  mismo día (PNG si tiene transparencia): WebP también guarda transparencia, así que el PNG no aporta nada en QEP.
- **P4. Licencia de ImageSharp.** **Decidido (owner, 2026-12-03, literal):** «dejemos la librería como esta asumiendo los riesgos».
  Se queda en 3.1.12, sin licencia comercial y sin cambiar de librería; el owner asume GHSA-44ch-5xxf-8g8f y los seis avisos
  suprimidos. La mitigación de R0 (`SkipMetadata` al decodificar) se conserva porque no cambia la librería y no cuesta nada
  (decisión de quien escribe; se puede quitar). Cambiar de librería después (NetVips o SkiaSharp, gratuitas) sólo tocaría el
  adaptador de R0.
- **P5. Motor compartido (R0).** **Decidido (owner, 2026-12-03):** «un motor de optimozacion de imágenes que se pueda usar en
  diferentes partes de la app». Autoriza el cambio de arquitectura de R0: ImageSharp pasa a `BuildingBlocks.Infrastructure`, y
  Storage y Mensajería dependen del puerto. El aviso «Requiere autorización del owner» del gate por esa referencia queda cubierto por
  esta decisión; cualquier otra desviación se le muestra aparte.

## Decisiones tomadas por quien escribe (se pueden corregir)

- 1600 px para fotos y no 2000: 25 % menos de peso en la medida, y alcanza para la ficha de la tienda.
- Calidad 85, perfiles por dueño y los dueños sin perfil: ver la tabla de R0.
- «Lista de productos de órdenes de compra» se entiende como el catálogo donde se eligen y su carrito. Las líneas de una orden ya
  guardada no pintan foto hoy y no se les agrega.

## Fuera de alcance

Tienda pública (`qep-storefront`) y app de bodega, como código: se benefician del motor sin cambios, porque leen las mismas URL.
Optimizar en el navegador antes de subir: el backend es la única garantía, porque Shopify, el mayorista y Mensajería suben sin pasar
por el navegador.

## Pruebas (TDD)

- Unitarias del optimizador: JPEG y PNG grandes bajan a 1600 px; una chica no crece; la transparencia se conserva; sin EXIF; cada
  perfil da su formato (WebP con pérdida, WebP sin pérdida para el logo, JPEG para Mensajería); un PNG transparente sale en WebP con la transparencia intacta; el comprobante sigue en 2000 px; un PNG con un bloque
  de texto con perfil heredado no se decodifica como metadato (`SkipMetadata`); el tope de concurrencia limita las optimizaciones
  simultáneas.
- Arquitectura: sólo `BuildingBlocks.Infrastructure` referencia `SixLabors.ImageSharp`.
- Unitaria de la miniatura: desde un PNG, la salida es WebP con pérdida (chunk `VP8 ` o `VP8X`+`VP8 `, no `VP8L`).
- Unitaria «nunca empeora»: un JPEG chico ya optimizado sale con su contenido, sin metadatos, y no más pesado.
- Aceptación de calidad: la de R1 (SSIM promedio de al menos 0,98 y más de 80 % menos de peso sobre el fixture).
- Dominio: `ReplaceContentWithProcessedImage` acepta los dueños con perfil y sigue rechazando `SupportTicket`, `WmsEvidence`,
  `User` y `Entity`.
- Integración: subir un JPEG `Product` deja `image/webp`, nombre `.webp`, miniatura y URL pública `.webp`; un PNG transparente
  queda en WebP con transparencia; un dueño sin perfil queda intacto; la subida de sistema (Shopify, mayorista) también optimiza; una imagen ilegible queda en
  cuarentena; Mensajería sigue mandando JPEG.
- POS y Compras: `thumbnailUrl` con miniatura publicada, `null` sin ella y `null` con un archivo de otro tenant.

## Migraciones y despliegue

Sin migraciones. Campos opcionales: el orden de despliegue entre backend y frontend no rompe nada.

Risk: medio-alto. Toca la subida de toda imagen con perfil y el envío de imágenes por WhatsApp, y reemplaza el contenido de las
imágenes nuevas de todos los tenants, sin vuelta atrás para esas imágenes.
