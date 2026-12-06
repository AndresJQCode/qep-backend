# Miniaturas en el POS y en el catálogo del mayorista de órdenes de compra

Fecha: 2026-12-03. Repo: `qep-backend`. Tarjeta: <https://trello.com/c/MnTgetXo>.

**Fuente.** Es la sección **R3** de `docs/superpowers/specs/2026-12-03-fotos-producto-optimizadas-design.md`, que vive en la
rama `feature/fotos-producto-optimizadas` (otra sesión; este repo la leyó con `git show`, sin tocarla). Aquí se copia sólo lo
que esta rama implementa. El catálogo propio, las cotizaciones y los pedidos ya los cubre `feature/miniaturas-producto`
(<https://trello.com/c/5522Naqx>), mergeada en `develop`: la miniatura en `ProductImageRef`, `CatalogVariantReads.ThumbnailUrlOf`
y `FilePublicUrls` (Storage). Esta rama los reutiliza y no duplica esa lógica.

## Qué se pide

Un campo nuevo y opcional `thumbnailUrl` (`string?`) en tres respuestas. Nada más cambia: ni `imageUrl`, ni rutas, ni permisos, ni
códigos de error, ni migraciones.

| DTO | Campo nuevo | Qué trae |
|---|---|---|
| `PosCatalogProductResponse` | `string? ThumbnailUrl` | la miniatura de la portada |
| `PosProductResponse` | `string? ThumbnailUrl` | la de la foto de la variante o, sin ella, la de la portada |
| `SupplierCatalogItemDto` | `string? ThumbnailUrl` | igual, con la foto del mayorista |

- Mismas reglas que `ImageUrl` (`CatalogVariantReads.ImageUrlOf`): archivo del tenant dueño, disponible y publicado. Sin
  miniatura, `null`; nunca se inventa ni se reemplaza por el original en el backend.
- Es un campo aparte y no un cambio de `ImageUrl`: la hoja de detalle del producto en Compras necesita la foto grande.
- El campo del mayorista atraviesa `WholesaleCatalogReader`, los puertos de Wholesale (`WholesaleSellableVariant`,
  `WholesaleOffer`) y `PurchasesWholesaleCatalog` (`WholesaleCatalogItem`) hasta `SupplierCatalogItemDto`.
- Las fotos son del mayorista: el re-chequeo de tenant de `ThumbnailUrlOf` usa el del mayorista, nunca el del comprador.
- Cada campo nuevo lleva en su DTO el motivo (BFF: la pantalla pinta tarjetas chicas y la foto original pesa hasta 8 MB).

## Decisión de quien escribe (se puede corregir)

- Una foto propia de la variante **sin** miniatura no cae a la miniatura de la portada (pintaría otra foto): sale `null`, como en
  el selector de cotizaciones (D-4 de `miniaturas-producto`). La pantalla cae a `imageUrl`.

## Pruebas (TDD)

- Unitarias: adaptadores de Bootstrapper (`PosProductLookup`, `WholesaleCatalogReader`), mapeo de Pos, puerto de Wholesale y
  `ListSupplierCatalog`.
- Integración HTTP, filtrada por nombre: `/pos/products` y `/pos/products/by-code` y el catálogo del proveedor vinculado, con
  miniatura publicada y sin ella (`null` explícito en el JSON).
