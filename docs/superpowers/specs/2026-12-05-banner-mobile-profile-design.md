# Banner de celular más liviano: tope de ancho y perfil `banner-mobile`

- **Fecha:** 2026-12-05
- **Tarjeta:** <https://trello.com/c/zuW0wSXE> (rebanada 2 de 2 de la necesidad <https://trello.com/c/JGRH7luf>)
- **Rama:** `feature/banner-mobile-profile` (desde `develop` `9c2438e0d`)
- **Contrato HTTP:** no cambia. Interno de BuildingBlocks y Storage.
- **Arquitectura:** sin cambio. `MaxWidth` opcional en `ImageProfile` es una decisión ya aprobada por el owner en la necesidad.
- **Migración:** no.
- **Depende de:** <https://trello.com/c/A8Ksyx1u> (dueño `StoreMobileBanner`), mergeada en `develop` (`f5db09c75`).

## Pedido literal

> La idea es Que se optimice lo que más se pueda creo que el motor de imágenes acepta perfiles

Y, sobre el tope: «Un ancho de 1200px si es óptimo para mobile ?» → «Ok» (owner, 2026-12-05).

## 1. Por qué

`ImageProfile` sólo limita el lado largo (`MaxLongSide`). Para un banner de celular eso deja angosta una imagen vertical: una 9:16
con tope de 1200 de lado largo quedaría de 675 px de ancho, borrosa en un celular de 1080 px físicos. Lo que importa en celular es
el **ancho**: la imagen va a todo el ancho de la pantalla.

## 2. Diseño

### 2.1 `ImageProfile` (BuildingBlocks.Application)

- Nuevo parámetro opcional al final: `int? MaxWidth = null`. Con `null`, el perfil se comporta exactamente como hoy.
- La salida cabe en la caja `min(MaxWidth ?? MaxLongSide, MaxLongSide)` de ancho por `MaxLongSide` de alto, conservando la
  proporción y **sin agrandar nunca**. Con `MaxWidth` en `null` la caja es `MaxLongSide × MaxLongSide`: lo de hoy.
- El ancho y el alto se miden **ya orientados** (después del EXIF): una foto de celular guardada a 4000×3000 con orientación 6 se
  ve 3000×4000, y es ésa la que tiene que quedar en 1200×1600. Hoy la orientación no importaba porque la caja era cuadrada.
- Un `MaxWidth` ≤ 0 es un perfil mal declarado: `ArgumentException`, como la calidad fuera de rango.

### 2.2 `ImageSharpImageOptimizer` (BuildingBlocks.Infrastructure)

- La decisión de reducir (`reduce`) compara las dimensiones orientadas contra la caja.
- El `TargetSize` del decodificador (la reducción rápida) usa la caja en los ejes de la fuente: si la orientación gira 90° (5 a
  8), ancho y alto de la caja se intercambian. Sin esto la prerreducción achicaría el lado equivocado.
- Tras `AutoOrient`, el `Resize` usa `ResizeMode.Max` con la caja orientada.
- «Nunca empeora» (conservar lo que entró si pesa menos) sigue igual: sólo aplica cuando no se redujo ni se giró.

### 2.3 Perfil `banner-mobile` (ImageProfiles)

`new("banner-mobile", 16383, ImageOutputFormat.WebpLossy, 80, MaxWidth: 1200)`.

- Ancho máximo 1200 y calidad 80 (aprobado). «Cualquier alto» queda en **16383**, el lado máximo que admite WebP: con un tope
  mayor una imagen muy alta (posible bajo el tope de 40 MP, p. ej. 1000×40000) fallaría al codificar. No es una decisión de
  producto: es el límite del formato.

### 2.4 Storage

`UploadedImageProcessor`: `FileOwnerType.StoreMobileBanner` → `ImageProfiles.BannerMobile` (sale el comentario de la rebanada 1).
La variante `thumbnail` no cambia. El banner de escritorio (`Store` → `banner`, 2400 px, WebP 85) no cambia.

## 3. Pruebas (TDD)

- `ImageSharpImageOptimizerTests` (Bootstrapper.UnitTests/Imaging), con un perfil de prueba con `MaxWidth`:
  3000×4000 → 1200×1600; 4000×3000 → 1200×900; 800×800 → 800×800 (no se agranda); una guardada a 4000×3000 con EXIF orientación 6
  → 1200×1600; `MaxWidth` 0 → `ArgumentException`.
- `UploadedImageProcessorTests` (Storage.UnitTests): `StoreMobileBanner` 3000×4000 → 1200×1600 en `image/webp`; 800×800 no se agranda.
- Las pruebas que ya existen de los dos archivos siguen en verde **sin cambiarlas** (criterio de la tarjeta).

## 4. Fuera

`srcset` o varios tamaños por versión. Reprocesar el banner de celular ya subido (en `develop` aún no hay ninguno en producción).

Risk: bajo. Aditivo en el motor (perfiles existentes con `MaxWidth` null, caja cuadrada como hoy); el único cambio de salida es el del
dueño `StoreMobileBanner`, que todavía no consume nadie.
