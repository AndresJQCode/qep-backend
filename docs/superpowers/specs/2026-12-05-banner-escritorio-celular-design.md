# Banner de la tienda con versión de escritorio y de celular

- **Fecha:** 2026-12-05
- **Tarjeta:** <https://trello.com/c/A8Ksyx1u> (rebanada 1 de 2 de la necesidad <https://trello.com/c/JGRH7luf>)
- **Rama:** `feature/banner-escritorio-celular` (desde `develop` `6777463e4`)
- **Contrato HTTP:** cambia, **aprobado por el owner el 2026-12-05** en la necesidad. Este spec lo implementa sin desviarse (§ 2).
- **Arquitectura:** decisión aprobada (nuevo `FileOwnerType.StoreMobileBanner`). Ninguna referencia nueva entre módulos y ninguna
  prueba de `tests/ArchitectureTests/` tocada.
- **Migración:** sí, en Store. El `Up` **renombra** `store.stores.banner_file_id` a `desktop_banner_file_id` y **agrega**
  `mobile_banner_file_id` (uuid, puede ser nula). No borra ni pisa datos (§ 5).
- **Habilita:** <https://trello.com/c/xzeam74J> (backoffice) y <https://trello.com/c/CgOaEbHv> (storefront).
- **Prototipo:** <https://claude.ai/artifact/CyucDK9Z7m4tM6VzPcE4z6>, mesas `1`, `2`, `2e`, `3`, `4`, `4b`.

## Pedido literal

> La idea es que desde la ruta del frontend /settgings/store en la card “Marca y colores” tengamos la posibilidad de subir una versión de
> imagen del banner para pc y otra para movíl. repos involucrados backend, frontend y storefront

Decisiones del owner durante la entrevista, literales, en el comentario de la necesidad (2026-12-05). Las que mandan aquí: «si no se sube
imagen no se muestra nada en el storefront»; «haz las modificaciones necesarias para cmplir buenas practicas no lo barato si hay que
renombrar se renombra campos»; «sin corte no importa ahora solo hay 1 tenant con banner».

## 1. Contexto y por qué

Hoy `OnlineStore` guarda un solo `BannerFileId` (dueño de archivo `Store`, perfil `banner`) y la tienda pinta esa imagen recortada a 288
px de alto en cualquier pantalla. El owner quiere una imagen para escritorio y otra para celular, cada una opcional: si falta la de un
dispositivo, ahí no hay imagen. Cada versión se optimiza con su propio perfil, y Storage elige el perfil por el dueño del archivo, así que
la de celular necesita un dueño propio, `StoreMobileBanner`. En esta rebanada ese dueño usa todavía el perfil `banner`; la rebanada 2
(<https://trello.com/c/zuW0wSXE>) le da `banner-mobile`.

## 2. Contrato final

### 2.1 Rutas

| Ruta | Permiso | Qué cambia |
| --- | --- | --- |
| `POST /api/v1/tenants/{tenantId}/files` | `storage.file.upload` (sin cambio) | Acepta `ownerType: "StoreMobileBanner"`. `ownerId` es el `tenantId`, igual que `Store`. |
| `POST /api/v1/tenants/{tenantId}/files/{fileId}/complete` | sin cambio | Para `StoreMobileBanner` procesa con el perfil `banner` (WebP). |
| `PUT /api/v1/tenants/{tenantId}/store/settings` | `store.settings.manage` | El cuerpo cambia (§ 2.2). |
| `GET /api/v1/tenants/{tenantId}/store/settings` | `store.settings.manage` | La respuesta cambia; también la del `PUT` y la de la publicación (mismo `StoreSettingsComposer`). |
| `GET /api/v1/public/stores/{host}` | anónima con clave del storefront | La respuesta cambia. |

### 2.2 Campos

**`PUT /store/settings`, cuerpo (`StoreSettingsRequest`):** `bannerFileId` desaparece; entran

```json
{ "...": "lo de hoy", "desktopBannerFileId": "uuid | null", "mobileBannerFileId": "uuid | null" }
```

`null` **o ausente** = sin imagen en esa versión. Sin campos de transición: un cuerpo viejo con `bannerFileId` se lee como «sin imágenes»
y las borra al guardar. Aceptado por el owner (sólo hay un tenant con banner).

**Ajustes (`StoreSettingsDto.Banner`, `GET` / `PUT` / publicación):**

```json
{ "banner": { "text": "string | null",
              "desktop": { "imageFileId": "uuid | null", "imageUrl": "string | null" },
              "mobile":  { "imageFileId": "uuid | null", "imageUrl": "string | null" } } }
```

`desktop` y `mobile` viajan siempre, aunque vayan con los dos campos en null (BFF: colección de tamaño fijo, la pantalla no adivina qué
falta). `imageFileId` con `imageUrl` en null = el archivo guardado dejó de ser una imagen pública válida de su dueño.

**Público (`PublicStoreDto.Banner`):**

```json
{ "banner": { "text": "string | null", "desktopImageUrl": "string | null", "mobileImageUrl": "string | null" } }
```

`imageUrl` desaparece.

### 2.3 Errores

| Status | Código | Campo | Cuándo |
| --- | --- | --- | --- |
| 422 | `store.settings.desktop_banner_invalid` | escritorio | `desktopBannerFileId` no es una imagen pública del tenant con dueño `Store`. |
| 422 | `store.settings.mobile_banner_invalid` | celular | `mobileBannerFileId` no es una imagen pública del tenant con dueño `StoreMobileBanner`. |

`store.settings.banner_invalid` desaparece. Un solo null del puerto para «no existe», «es de otro tenant», «otro dueño» y «no publicado»
(como hoy): nunca se confirma que un id existe en otro tenant.

## 3. Diseño

### 3.1 Storage

- `FileOwnerType.StoreMobileBanner` (17 caracteres; `owner_type` es `varchar(20)` con `HasConversion<string>`: sin migración).
- `FileOwnerModules`: `StoreMobileBanner` → `TenantModuleKeys.Store`.
- `ProcessedImageOwners`: incluye `StoreMobileBanner`.
- `UploadedImageProcessor`: `StoreMobileBanner` → `ImageProfiles.Banner` (la rebanada 2 lo cambia).

### 3.2 Store

- `OnlineStore`: `BannerFileId` → `DesktopBannerFileId`; nuevo `MobileBannerFileId`. Ambos entran en `StateKey` (un `PUT` idéntico no
  escribe). `StoreSettingsInput` igual.
- `StoreErrorCodes`: `BannerInvalid` sale; entran `DesktopBannerInvalid` y `MobileBannerInvalid`.
- `IStoreFileLookup`: `FindPublicImageAsync` (el banner) se separa en `FindDesktopBannerAsync` y `FindMobileBannerAsync`, cada uno con su
  dueño. Nombres orientativos: lo que importa es que cada versión exija su dueño.
- `UpdateStoreSettingsHandler`: valida cada versión con su método y su código; `Snapshot` registra `desktopBannerFileId` y
  `mobileBannerFileId` en vez de `bannerFileId`.
- `StoreSettingsComposer` y `GetPublicStoreHandler`: resuelven las dos URL.
- DTOs: `StoreBannerDto(Text, Desktop, Mobile)` con `StoreBannerImageDto(ImageFileId, ImageUrl)`; `PublicBannerDto(Text,
  DesktopImageUrl, MobileImageUrl)`. La nota del porqué (BFF) va en el DTO.

### 3.3 Bootstrapper

- `StoreFileLookup`: las dos búsquedas con `FindPublishedAsync(..., FileOwnerType.Store | StoreMobileBanner, ...)`.

## 4. Pruebas (TDD)

Unitarias (Store): validación de cada versión con su código, una versión en null conserva la otra, `Snapshot` con los dos nombres,
composición de `desktop`/`mobile` siempre presentes. Unitarias (Storage): el dueño nuevo tiene módulo y perfil (las pruebas de cobertura
de dueños ya existentes lo exigen). Integración (Store, filtrada por nombre): `PUT`/`GET` con las dos versiones, el cruce de dueños
responde cada 422, la ruta pública devuelve las dos URL. Bootstrapper: `StoreFileLookup` rechaza el dueño cruzado y el de otro tenant.

## 5. Migración

`RenameColumn("banner_file_id" → "desktop_banner_file_id")` y `AddColumn("mobile_banner_file_id", uuid, nullable)` en `store.stores`. El
`Down` hace lo inverso (`DropColumn` del nuevo y el rename de vuelta). El `Up` no borra ni pisa: cumple la regla de migraciones. No es
expand/contract: un pod viejo durante el rollout lee `banner_file_id` y falla; el owner aceptó el despliegue normal, sin corte.

## 6. Fuera

El perfil `banner-mobile` y `MaxWidth` (rebanada 2). El backoffice y el storefront (sus tarjetas).

Risk: medio. Cambia un contrato HTTP consumido por dos repos y renombra una columna (rollout con pods viejos falla un rato, aceptado).
