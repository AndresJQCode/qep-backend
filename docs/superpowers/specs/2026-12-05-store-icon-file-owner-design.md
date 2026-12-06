# Icono de la app de la tienda: dueño `StoreIcon`, variantes y campo en settings y público

- **Fecha:** 2026-12-05
- **Tarjeta:** <https://trello.com/c/xHgsufTA> (rebanada 1 de 2 de la necesidad <https://trello.com/c/k9OQsGdu>)
- **Rama:** `feature/store-icon-file-owner` (desde `develop` `8a77b151f`)
- **Contrato HTTP:** cambia, **aprobado por el owner el 2026-12-04** en la necesidad. Este spec lo implementa sin desviarse (§ 2).
- **Arquitectura:** decisión aprobada (nuevo `FileOwnerType.StoreIcon` con perfil propio y variantes PNG de 192, 512 y 180 px). Ninguna
  referencia nueva entre módulos y ninguna prueba de `tests/ArchitectureTests/` tocada (§ 4.5).
- **Migración:** sí, en Store. El `Up` sólo **agrega** una columna nullable (`store.stores.icon_file_id`). No borra ni pisa datos (§ 5).
- **Habilita:** <https://trello.com/c/IHKS4EJh> (campo del backoffice) y <https://trello.com/c/er7d3QoX> (manifest del storefront).

## 1. Contexto y por qué

La tienda necesita un icono propio para instalarse como app (PWA) en el móvil: la pantalla de inicio muestra el icono y el nombre de la
tienda. Hoy no hay dónde guardarlo: `OnlineStore` no tiene campo de icono y todo archivo con dueño `Store` se procesa con el perfil
`Banner` (2400 px, WebP con pérdida, sin restricción de forma), que no sirve para un icono.

Qué pantalla obliga cada pieza (el Recorrido de la necesidad):

- **Backoffice, Configuración › Tienda › «Marca y colores»** (tarjeta [frontend]): campo «Icono de la app» debajo del banner. Sube por
  `POST /files` con `ownerType: "StoreIcon"`, completa, publica, y se guarda con el resto de la sección en `PUT /store/settings`
  (`iconFileId`). La vista previa sale de `icon.imageUrl` del GET de settings. Una imagen no cuadrada o de menos de 512 px tiene que
  mostrar el error **en el campo**: por eso el rechazo tiene código propio (`storage.image.icon_dimensions`) y no el genérico
  `storage.image.invalid`.
- **Storefront, instalación** (tarjeta [storefront]): el manifest necesita `192×192` y `512×512` (los tamaños que Chrome/Android piden
  para instalar), y Safari/iOS usa `apple-touch-icon` de `180×180`. Las tres viajan ya resueltas en el público (`url192`, `url512`,
  `url180`) para que el storefront no tenga que conocer la convención de variantes de Storage (BFF).
- **Storefront, menú «Instalar app» y aviso en la confirmación del pedido:** rebanada 2, sólo storefront; no tocan este backend.

## 2. Contrato final

Verificado contra el código: las rutas, la política y el permiso existen y no cambian; sólo cambian los cuerpos y se suman dos códigos.

### 2.1 Rutas

| Ruta | Permiso (política) | Qué cambia |
| --- | --- | --- |
| `POST /api/v1/tenants/{tenantId}/files` | `storage.file.upload` (`StoragePermissions.FileUpload`) | Acepta `ownerType: "StoreIcon"`. `ownerId` es el `tenantId`, igual que el banner (el lookup lo exige). |
| `POST /api/v1/tenants/{tenantId}/files/{fileId}/complete` | sin cambio | Para `StoreIcon`, procesa con el perfil `store-icon`, genera las variantes y puede responder `422 storage.image.icon_dimensions`. |
| `PUT /api/v1/tenants/{tenantId}/files/{fileId}/publication` | sin cambio | Ninguno: ya copia el original y **todas** sus variantes al bucket público (`FilePublication`). |
| `PUT /api/v1/tenants/{tenantId}/store/settings` | `store.settings.manage` (`StorePermissions.SettingsManage`) | El cuerpo suma `iconFileId`. |
| `GET /api/v1/tenants/{tenantId}/store/settings` | `store.settings.manage` | La respuesta suma `icon`. También la devuelven el `PUT` y la publicación (mismo `StoreSettingsComposer`). |
| `GET /api/v1/public/stores/{host}` | anónima con clave del storefront (sin cambio) | La respuesta suma `icon`. |

### 2.2 Campos

**`PUT /store/settings`, cuerpo (`StoreSettingsRequest`):**

```json
{ "...": "lo de hoy", "iconFileId": "uuid | null" }
```

`null` **o ausente** = sin icono. Ausente **no** es 422: el frontend ya desplegado no conoce el campo, y un 422 trabaría cada guardado.
Consecuencia aceptada por el contrato: mientras el backoffice viejo siga en producción, guardar desde él deja la tienda sin icono (de todas
formas no tiene cómo ponerlo).

**`GET /store/settings` (y la respuesta del `PUT` y de la publicación), `StoreSettingsDto`:**

```json
{ "...": "lo de hoy", "icon": { "imageFileId": "uuid | null", "imageUrl": "string | null" } }
```

Siempre viaja el objeto, como `banner`. `imageFileId` es lo guardado; `imageUrl` es la URL pública del icono procesado (el original, no
una variante), o `null` si no hay icono o si el archivo guardado dejó de ser un icono publicado (mismo comportamiento que el banner).

**`GET /public/stores/{host}`, `PublicStoreDto`:**

```json
{ "...": "lo de hoy", "icon": { "url192": "string", "url512": "string", "url180": "string" } }
```

`icon: null` = sin icono, o el guardado ya no es un icono publicado con sus tres variantes. Cuando viaja, las tres URL vienen siempre y
cada una apunta a un PNG cuadrado de exactamente ese lado.

### 2.3 Errores

| Código | Status | Cuándo | Dónde se lanza |
| --- | --- | --- | --- |
| `store.settings.icon_invalid` (nuevo) | 422 | `iconFileId` no es un icono publicado de este tenant: no existe, es de otro tenant, su dueño no es `StoreIcon` (un banner `Store` cuenta), no está `Available`, no es PNG/JPEG/WebP, no está publicado o le falta alguna de las tres variantes. Un solo `null` en el lookup: no distingue «no existe» de «no es tuyo». | `UpdateStoreSettingsHandler.EnsureIconAsync` → `StoreDomainException` |
| `storage.image.icon_dimensions` (nuevo) | 422 | Al completar un `StoreIcon`: la imagen no es cuadrada o su lado mide menos de 512 px. El recurso queda en cuarentena, como con `storage.image.invalid`. | `StorageImageErrors.ThrowIfFailed` → `StorageDomainException` |
| `storage.image.invalid`, `storage.image.dimensions_too_large` | 422 | Sin cambio (contenido ilegible; más de 40 MP). Un icono de más de 40 MP responde `dimensions_too_large`, no `icon_dimensions`: el tope se mide primero. | sin cambio |

Los dos códigos nuevos llegan al 422 por el mapeo central (`ApiExceptionHandler`, rama `DomainException`); ningún handler arma el status.

### 2.4 Lo que no cambia

El banner y su perfil `Banner` del dueño `Store`, el logo del tenant (`Tenant`, perfil `Logo`), los colores, los permisos y las rutas.
`bannerFileId` sigue exigiendo dueño `Store`: un icono puesto como banner responde `store.settings.banner_invalid`, igual que hoy un
archivo de otro dueño.

## 3. Decisión de arquitectura (aprobada)

- `FileOwnerType.StoreIcon = 14`. Se persiste por nombre en `storage.file_resources.owner_type` (`character varying(20)`, sin `CHECK`):
  «StoreIcon» cabe y **no hay migración en Storage**, como con cada dueño anterior.
- Perfil propio `ImageProfiles.StoreIcon` y tres perfiles de variante (PNG): `icon-192`, `icon-512`, `icon-180`.
- Sólo PNG, JPEG y WebP de entrada (los que registra el motor); sin SVG, como el banner y el logo.
- Módulo dueño: `store` (`FileOwnerModules`), como `Store`. No es dueño de sistema ni generado por el servidor: lo sube un miembro por
  `POST /files`. Es referenciable por otro módulo (el adaptador de Store lo lee), sin permiso extra.

## 4. Diseño por capas

### 4.1 BuildingBlocks (motor compartido de imágenes)

`src/BuildingBlocks/BuildingBlocks.Application/Imaging/ImageProfile.cs`:

- `ImageOutputFormat.Png` (nuevo): PNG sin pérdida, conserva la transparencia. `Quality` en `null`, como `WebpLossless`.
- `ImageProfile` suma un parámetro opcional al final: `int? SquareMinSide = null`. Con valor, la imagen de **entrada** tiene que ser
  cuadrada y de al menos ese lado.
- Perfiles nuevos en `ImageProfiles`:
  - `StoreIcon = new("store-icon", 1024, ImageOutputFormat.WebpLossless, null, SquareMinSide: 512)`: el icono procesado (lo que muestra la
    vista previa del backoffice). Sin pérdida, como el logo: un icono tiene bordes y texto chico.
  - `StoreIcon192 = new("store-icon-192", 192, ImageOutputFormat.Png, null)`, `StoreIcon512` (512) y `StoreIcon180` (180): las variantes.

`src/BuildingBlocks/BuildingBlocks.Application/Imaging/ImageOptimizationResult.cs`: `ImageOptimizationStatus.DimensionsNotAllowed` y
`ImageOptimizationResult.DimensionsNotAllowed`.

`src/BuildingBlocks/BuildingBlocks.Infrastructure/Imaging/ImageSharpImageOptimizer.cs`:

- La validación del perfil (`:93`) exime a `Png` de la calidad, como a `WebpLossless`.
- Después del tope de 40 MP (`:141`) y **antes de decodificar**: si `profile.SquareMinSide is { } min` y
  `info.Width != info.Height || info.Width < min`, devuelve `DimensionsNotAllowed`. Se mide la **fuente** (`Image.Identify`) y no la salida:
  reducir a 1024 redondea, y una de 2049×2048 saldría 1024×1024 y pasaría por cuadrada. La orientación EXIF no afecta (girar no cambia
  «cuadrada» ni el lado).
- `EncoderFor` (`:212`): caso `Png` → `PngEncoder { SkipMetadata = true }`, `"image/png"`, `".png"`, `ImageInputFormats.Png`.

### 4.2 Storage

**Domain** — `Modules.Storage.Domain/FileResourceEnums.cs`:

- `StoreIcon = 14` en `FileOwnerType`, con su comentario (spec, `OwnerId` es el `tenantId`, se persiste por nombre, sin migración).
- `ProcessedImageOwners` (`:103`) suma `StoreIcon`: su imagen se reemplaza por la procesada.

**Application:**

- `FileOwnerModules.ByOwnerType` (`:30`): `[FileOwnerType.StoreIcon] = TenantModuleKeys.Store`.
- `FilePublicUrls`: constantes `StoreIcon192Variant = "icon-192"`, `StoreIcon512Variant = "icon-512"`, `StoreIcon180Variant = "icon-180"`
  (una sola constante para quien las crea y quien las lee, como `ThumbnailVariant`). Caben en `file_variants.name varchar(40)`.
- `IImageVariantGenerator.GenerateAsync` recibe el dueño: `GenerateAsync(FileOwnerType ownerType, byte[] content, CancellationToken)`.
  `UploadCompletion` (`:116-118`) pasa `resource.OwnerType`. Las variantes salen del contenido **ya procesado** (el icono cuadrado de
  hasta 1024 px), como hoy la miniatura.
- `IUploadedImageProcessor`: el `<summary>` de `ProcessAsync` nombra también `storage.image.icon_dimensions`.

**Infrastructure:**

- `Imaging/UploadedImageProcessor.cs` (`:20`): `[FileOwnerType.StoreIcon] = ImageProfiles.StoreIcon`.
- `Imaging/StorageImageErrors.cs`: `ImageOptimizationStatus.DimensionsNotAllowed` → `StorageDomainException("storage.image.icon_dimensions",
  "The icon must be a square image of at least 512 × 512 px.")`. Es el único perfil con `SquareMinSide`, así que el código puede nombrar
  al icono; si mañana otro perfil lo usa, se separa.
- `Imaging/ThumbnailVariantGenerator.cs`: la miniatura sigue igual para toda imagen; para `StoreIcon` suma `icon-192`, `icon-512` e
  `icon-180` con sus perfiles (una tabla `FileOwnerType → (nombre, perfil)[]`, como la de `UploadedImageProcessor`). Como la entrada es
  cuadrada y de al menos 512 px, `ResizeMode.Max` da exactamente 192×192, 512×512 y 180×180 (nunca agranda: con un icono de 512 la de 512
  queda de 512). Se conserva el nombre de la clase para no mover sus pruebas.
- El flujo no cambia: `complete` → procesa (cuarentena + 422 si falla) → miniatura y variantes → promoción. `PUT /publication` copia el
  original y las cuatro variantes al bucket público (`variants/icon-192.png`, etc., `StorageKey.PublicVariantFor`).

### 4.3 Store

**Domain:**

- `OnlineStore.IconFileId` (`Guid?`), asignado en `Configure` (junto a `BannerFileId = input.BannerFileId`, `:140`) y sumado a
  `StateKey()` (`:172`): un PUT que sólo cambia el icono sube la versión y audita.
- `StoreSettingsInput` suma `Guid? IconFileId` después de `BannerText`.
- `StoreErrorCodes.IconInvalid = "store.settings.icon_invalid"`.

**Application:**

- `IStoreFileLookup` suma:

  ```csharp
  /// La URL pública del icono y de sus tres variantes, o null si el archivo no es un icono publicado del tenant (mismo null único que
  /// FindPublicImageAsync).
  Task<StoreIconUrls?> FindPublicIconAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken);
  ```

  con `public sealed record StoreIconUrls(string ImageUrl, string Url192, string Url512, string Url180);` en el mismo archivo.
- `StoreSettingsRequest` suma `Guid? IconFileId` (al final, con el comentario de por qué ausente no es 422 y, a diferencia de
  `ShowPrices`, ausente **no** conserva: es lo que fija el contrato).
- `StoreDtos.cs`: `public sealed record StoreIconDto(Guid? ImageFileId, string? ImageUrl);` y `StoreIconDto Icon` en `StoreSettingsDto`,
  después de `Banner`.
- `PublicStoreDtos.cs`: `public sealed record PublicStoreIconDto(string Url192, string Url512, string Url180);` y
  `PublicStoreIconDto? Icon` en `PublicStoreDto`, después de `Banner`. El `<param>` dice por qué viajan resueltas (manifest y
  `apple-touch-icon`, BFF) y que `null` es «sin icono».
- `UpdateStoreSettingsHandler`: `EnsureIconAsync(tenantId, body.IconFileId)` justo después de `EnsureBannerAsync` (`:175`), con la misma
  forma: `fileId is { } id && await files.FindPublicIconAsync(...) is null` → `StoreDomainException(StoreErrorCodes.IconInvalid,
  "El icono debe ser una imagen pública de la tienda.")`. Se valida en cada guardado, igual que el banner. `StoreSettingsInput` recibe
  `body.IconFileId`. `Snapshot` suma `["iconFileId"]` (sólo el nombre del campo viaja a auditoría).
- `StoreSettingsComposer`: `icon = store.IconFileId is { } id ? await files.FindPublicIconAsync(...) : null`;
  `new StoreIconDto(store.IconFileId, icon?.ImageUrl)`.
- `GetPublicStoreHandler`: lo mismo, y `icon is null ? null : new PublicStoreIconDto(icon.Url192, icon.Url512, icon.Url180)`.

**Infrastructure:**

- `StoreDbContext`: `store.Property(value => value.IconFileId).HasColumnName("icon_file_id");` junto a `banner_file_id`.
- Migración `AddStoreIconFileId` (§ 5).

### 4.4 Bootstrapper

`src/Bootstrapper/StoreFileLookup.cs` implementa `FindPublicIconAsync` con las mismas condiciones que `FindPublicImageAsync` salvo el dueño
(`FileOwnerType.StoreIcon` en vez de `Store`), más las tres variantes por `FilePublicUrls.VariantUrlOf` (cualquiera en `null` → `null`).
Devuelve `StoreIconUrls(publicStorage.GetUrl(key), url192, url512, url180)`. El resto de la regla («qué archivo puede ser el icono») vive
en el adaptador, como la del banner.

### 4.5 Arquitectura y referencias

Bootstrapper ya referencia `Modules.Store.Application` y `Modules.Storage.Application`; Store no ve a Storage. No hay referencia nueva ni
se toca `tests/ArchitectureTests/`. No hay permiso nuevo ni política nueva.

## 5. Migración

Sólo Store. Se genera con el factory de diseño:

```powershell
dotnet ef migrations add AddStoreIconFileId --project src/Modules/Store/Modules.Store.Infrastructure --context StoreDbContext -o Persistence/Migrations
```

- **`Up`:** `AddColumn<Guid>("icon_file_id", schema: "store", table: "stores", type: "uuid", nullable: true)`. Nada más: sin `DELETE`,
  `UPDATE`, `DROP` ni conversión. Las tiendas existentes quedan con `NULL` (sin icono); no hay backfill.
- **`Down`:** `DropColumn("icon_file_id", ...)` (permitido: sólo corre en un rollback manual).
- **Expand/contract:** aditiva. Un pod viejo no mapea la columna y su `UPDATE` no la toca. Mientras dura el rollout, un pod viejo que lea
  una fila de `storage.file_resources` con `owner_type = 'StoreIcon'` no la puede convertir al enum: es la ventana de siempre al sumar un
  dueño (el comentario del enum ya lo da por seguro) y sólo existe si alguien sube un icono durante el despliegue.
- Ninguna `FK` hacia Storage (el banner tampoco la tiene: son esquemas de módulos distintos).

## 6. Criterios de aceptación (literales de la tarjeta)

- Subir como `StoreIcon` una imagen de 400×400 o de 800×600 responde 422 `storage.image.icon_dimensions`.
- Con una de 512×512 (o mayor y cuadrada), publicada y guardada como `iconFileId`, el GET de settings trae `icon.imageUrl` y el público trae `url192`, `url512` y `url180`, cada una con el tamaño que dice.
- `iconFileId` de otro tenant, de dueño `Store` (banner) o no publicado responde 422 `store.settings.icon_invalid`.
- `iconFileId: null` quita el icono y el público vuelve a `icon: null`.
- Subir un banner sigue procesándose con el perfil `Banner` (sin regresión).

(«Subir» incluye completar: las dimensiones sólo se conocen con el contenido, así que el 422 sale de `POST /files/{id}/complete`.)

## 7. Plan de pruebas (TDD, RED antes que GREEN)

| # | Prueba | Proyecto | Criterio |
| --- | --- | --- | --- |
| 1 | `ImageSharpImageOptimizer`: un perfil `Png` devuelve PNG (firma `89 50 4E 47`), `image/png`, `.png`, sin exigir calidad; con transparencia la conserva. | `tests/Bootstrapper/Bootstrapper.UnitTests/Imaging/ImageSharpImageOptimizerTests.cs` | base |
| 2 | `ImageSharpImageOptimizer` con `SquareMinSide: 512`: 400×400, 800×600 y 2049×2048 → `DimensionsNotAllowed`; 512×512 y 2000×2000 → `Optimized`; 10000×10000 (más de 40 MP) → `TooLarge`. | idem | 1 |
| 3 | `UploadedImageProcessor`: `StoreIcon` 400×400 y 800×600 lanzan `storage.image.icon_dimensions`; 2000×2000 sale WebP sin pérdida (`VP8L`) de 1024×1024; `Supports(StoreIcon, …)` en la teoría de dueños con perfil; `Store` sigue a 2400 WebP con pérdida (la teoría `EachOwnerShrinksToTheLongSideOfItsProfile` no cambia). | `tests/Modules/Storage/Modules.Storage.UnitTests/UploadedImageProcessorTests.cs` | 1, 5 |
| 4 | `ThumbnailVariantGenerator`: para `StoreIcon` devuelve `thumbnail`, `icon-192`, `icon-512`, `icon-180`, las tres últimas PNG de 192, 512 y 180 exactos; para `Store` y `Product`, sólo `thumbnail`. | `tests/Modules/Storage/Modules.Storage.UnitTests/ThumbnailVariantGeneratorTests.cs` | 2, 5 |
| 5 | Listas de dueños: `FileOwnerModulesTests` (módulo `store`, subible por miembros, referenciable, apagado con `store`/`orders`/`catalog`), `PaymentProofPublicUrlTests` (excluidos con `orders` apagado). Se actualizan con `StoreIcon`. | `Modules.Storage.UnitTests` | base |
| 6 | Integración Storage, motor real: `POST /files` `StoreIcon` + `complete` de un PNG 400×400 y de un JPEG 800×600 → 422 `storage.image.icon_dimensions` y fila `Quarantined`. Uno de 1200×1200 → 200, `image/webp`, variantes `thumbnail`, `icon-180`, `icon-192`, `icon-512`; tras `PUT /publication`, en el almacenamiento público existen `variants/icon-192.png` (192×192), `icon-512.png` (512×512) e `icon-180.png` (180×180). Un banner `Store` de 3000×1500 sigue saliendo WebP 2400×1200 con sólo `thumbnail`. | `tests/Modules/Storage/Modules.Storage.IntegrationTests/OwnerImageOptimizationTests.cs` (o clase hermana `StoreIconUploadTests.cs`) | 1, 2, 5 |
| 7 | Handler de settings: icono válido se guarda y entra en `changedFields` como `iconFileId`; lookup en `null` → `store.settings.icon_invalid` sin guardar; `IconFileId` ausente/`null` deja la tienda sin icono; `FakeFiles` implementa `FindPublicIconAsync`. | `tests/Modules/Store/Modules.Store.UnitTests/StoreSettingsHandlerTests.cs` (+ `StoreSettingsTestDoubles.cs`) | 3, 4 |
| 8 | Integración Store: `SeedIconAsync` (un `StoreIcon` con sus tres variantes, publicado o no). Guardar uno publicado → GET de settings con `icon.imageFileId` e `icon.imageUrl`; GET público con `url192`/`url512`/`url180` terminando en `/variants/icon-192.png`, `/icon-512.png`, `/icon-180.png`. `iconFileId` de otro tenant, de dueño `Store` y no publicado → 422 `store.settings.icon_invalid`. Guardar `iconFileId: null` → público `icon: null`. Un cuerpo sin `iconFileId` → 200, no 422. | `tests/Modules/Store/Modules.Store.IntegrationTests/StoreSettingsApiTests.cs` y `PublicStoreFixture.cs` | 2, 3, 4 |
| 9 | Persistencia: `StorePersistenceTests` construye `StoreSettingsInput` con `IconFileId` y comprueba la ida y vuelta de `icon_file_id`. | `Modules.Store.IntegrationTests/StorePersistenceTests.cs` | 2 |

El tamaño exacto de cada variante (criterio 2) lo prueba la #6 con bytes reales; la #8 prueba que el público apunta a esas variantes.
El implementador corre unitarias y la integración **filtrada por estas pruebas**; el gate (`.\scripts\test-feature.ps1`) lo corre quien
cierra la rama.

## 8. Decisiones tomadas en este spec (no cambian el contrato)

- **El icono procesado (`imageUrl`) sale WebP sin pérdida hasta 1024 px**, como el logo; las variantes, PNG. El contrato fija PNG sólo
  para las variantes.
- **La de 180 conserva la transparencia.** iOS pinta en negro lo transparente de un `apple-touch-icon`; aplanar en blanco sería otra
  decisión de producto. El backoffice puede pedir un icono opaco en su ayuda.
- **El chequeo de forma va en el motor compartido** (`ImageProfile.SquareMinSide`), midiendo la fuente antes de decodificar, y no sobre la
  salida, por el redondeo al reducir.
- **`POST /files` no rechaza un PDF declarado como `StoreIcon`** (tampoco lo hace con el banner): queda sin procesar y sin variantes, y
  `PUT /store/settings` lo rechaza con `store.settings.icon_invalid`.

Prototipo: sin enlace, ver el Recorrido de la necesidad (mesas «Backoffice › Marca y colores» e «instalación»).

Necesidad: https://trello.com/c/k9OQsGdu
