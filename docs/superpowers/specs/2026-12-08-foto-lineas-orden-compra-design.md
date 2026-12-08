# Foto de las líneas en el detalle de la orden de compra

Rama `fix/foto-lineas-orden-compra`. Tarjeta `[backend]` que viene de <https://trello.com/c/ElIGetRZ>. Plan cerrado: el
implementador no decide nada de producto ni de contrato.

## 1. Qué y por qué

Pedido literal (descripción de la tarjeta):

> Qué y por qué. En /purchases/orders/{id} las líneas se ven sin miniatura, aunque el catálogo y el carrito de «Nueva orden» sí la
> muestran. La respuesta del detalle no trae ningún campo de imagen. No depende de que la orden sea anterior a las miniaturas.
> Viene de https://trello.com/c/ElIGetRZ
> Dónde: PurchasesDtos.cs:43 PurchaseOrderLineDto sin ImageUrl ni ThumbnailUrl. Cómo se resuelve ya en el catálogo del
> mayorista: ListSupplierCatalog.cs:18-34 y :102-103 (spec 2026-12-03 miniaturas-pos-mayorista). La foto de una variante es la
> suya o la portada del producto: CatalogVariantReads.ImageFileIdOf.
> Contrato propuesto: Rutas sin cambios ni permisos nuevos. Toda respuesta que devuelve el detalle (GET
> /api/v1/tenants/{tenantId}/purchases/orders/{id}, crear, editar, send, confirm, receive, cancel, resend-email). Campos nuevos en
> cada lines[]: imageUrl: string|null — URL pública de la foto de la variante (o la portada), null = sin foto. thumbnailUrl:
> string|null — miniatura de 320 px del mismo archivo que imageUrl; null = esa foto no tiene miniatura; nunca la de otro archivo
> ni el original. Errores: ninguno nuevo. Que una foto no se pueda resolver nunca hace fallar el detalle: va null. No cambia: el
> resto del DTO, la lista, el preview, el PDF y el correo.
> Requisitos (tómalos sin consultar): resolver al leer, no guardar foto en la orden (sin migración). Con variantId propio, la foto
> sale del catálogo del tenant. Sin variantId propio (orden vinculada antes de confirmarse), sale de la variante del mayorista
> (supplierVariantId) sólo si la relación sigue permitiendo ver su catálogo; si no, null. Resolver en lote, no una consulta por
> línea.
> Decisiones pendientes del owner: ninguna.

Prototipo: no aplica
Necesidad: no aplica

Criterios de aceptación:

- **CA-1.** Cada `lines[]` de toda respuesta que arma el detalle (GET, crear, editar, `send`, `confirm`, `receive`, `cancel`,
  `resend-email`) trae `imageUrl` y `thumbnailUrl`, siempre presentes en el JSON (`null` explícito cuando no hay).
- **CA-2.** Línea con `variantId` propio: `imageUrl` es la URL pública de la foto de esa variante del catálogo del tenant o, sin
  foto propia, la de la portada del producto (`CatalogVariantReads.ImageFileIdOf`). Sin foto, `null`.
- **CA-3.** `thumbnailUrl` es la miniatura (`FilePublicUrls.ThumbnailVariant`) del **mismo** archivo que `imageUrl`; si ese
  archivo no tiene miniatura, `null`. Nunca la de otro archivo ni el original.
- **CA-4.** Línea sin `variantId` propio y con `supplierVariantId` (orden vinculada antes de confirmarse): la foto sale de la
  variante del mayorista (`order.SupplierTenantId`), con la misma regla de CA-2 y CA-3 aplicada en el catálogo del mayorista.
- **CA-5.** Si la relación con el mayorista ya no permite ver su catálogo (bloqueada, sin lista, mayorista inactivo o sin módulo
  `wholesale`) o la variante del mayorista ya no es visible para el distribuidor (inactiva, sin precio en su moneda, fuera de la
  lista o excluida), la línea va con `imageUrl` y `thumbnailUrl` en `null` y el detalle responde igual que antes (200 o el
  status de la escritura).
- **CA-6.** Una línea con `variantId` propio nunca cae a la foto del mayorista, aunque la suya falte (p. ej. la copia de
  `PurchasesProductImages` falló).
- **CA-7.** Una foto que no se puede resolver (archivo pendiente, en cuarentena, de otro tenant, variante borrada) no hace fallar
  el detalle: esa línea va con `null`.
- **CA-8.** Las fotos se resuelven en lote: a lo sumo una llamada al catálogo propio y una al del mayorista por detalle, nunca una
  por línea; una orden sin líneas de un tipo no llama a ese catálogo.
- **CA-9.** No cambian: el resto de `PurchaseOrderDetailDto`, la lista (`PurchaseOrderSummaryDto`), el preview, el PDF, el correo,
  las rutas, los permisos ni los códigos de error. Sin migración.

## 2. Diseño

**Causa (copiada del diagnóstico):** el detalle arma las líneas sin ningún campo de foto. `PurchasesDtos.cs:43-60`
(`PurchaseOrderLineDto` sin `ImageUrl` ni `ThumbnailUrl`) y `PurchaseOrderComposer.cs:137-153` (`ToLine` estático no resuelve
fotos; `DetailAsync` arma todas las respuestas de detalle; el constructor del composer no recibe puerto de imágenes).
`IPurchasesCatalogLookup` (`Ports.cs:131`) no trae imagen; `IWholesaleCatalog` (`WholesalePorts.cs`) trae `ImageUrl`/`ThumbnailUrl`
pero exige relación activa (lanza 403/422).

**Por qué el arreglo ataca la causa:** el dato no existe en la respuesta porque el único punto que arma las líneas del detalle
(`PurchaseOrderComposer.DetailAsync`) no tiene de dónde sacarlo. Se le da al composer, por los puertos que Compras ya usa para
cada catálogo, una lectura de fotos en lote, y `ToLine` las pone en el DTO. Como todas las respuestas de detalle pasan por
`DetailAsync`, CA-1 queda cubierto en un solo lugar, sin tocar handlers ni endpoints.

Piezas, por capa:

| Pieza | Capa / módulo | Patrón | Cambio |
| --- | --- | --- | --- |
| `PurchaseOrderLineDto` | `Modules.Purchases.Application` (`PurchasesDtos.cs`) | DTO BFF | Dos parámetros opcionales al final: `string? ImageUrl = null`, `string? ThumbnailUrl = null`, con `<param>`/`<summary>` que explique el motivo BFF (como `SupplierCatalogItemDto.ThumbnailUrl`). |
| `PurchasesLineImage` | `Modules.Purchases.Application` (`Ports.cs`) | record de puerto | `public sealed record PurchasesLineImage(string? ImageUrl, string? ThumbnailUrl);` |
| `IPurchasesCatalogLookup.FindImagesAsync` | `Modules.Purchases.Application` (`Ports.cs`) | puerto hacia Catalog | `Task<IReadOnlyDictionary<Guid, PurchasesLineImage>> FindImagesAsync(Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);` Clave = id de variante. Un id que no es del tenant, que no existe o cuya foto no se resuelve no viene o viene con nulos. No filtra por activo (D-6, igual que `FindVariantsAsync`). |
| `IWholesaleCatalog.FindVisibleImagesAsync` | `Modules.Purchases.Application` (`WholesalePorts.cs`) | puerto hacia Wholesale | `Task<IReadOnlyDictionary<Guid, PurchasesLineImage>> FindVisibleImagesAsync(Guid buyerTenantId, Guid wholesalerTenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);` Clave = id de variante del mayorista. **No lanza** por relación inactiva ni por variante no visible: devuelve vacío o la omite. Doc del puerto: es la única lectura de `IWholesaleCatalog` que no lanza, y por qué (CA-5, CA-7). |
| `PurchaseOrderComposer` | `Modules.Purchases.Application` | composer en lote (como proveedores y miembros) | Constructor suma `IPurchasesCatalogLookup catalog` e `IWholesaleCatalog wholesaleCatalog`. Nuevo `private async Task<IReadOnlyDictionary<Guid, PurchasesLineImage>> LineImagesAsync(PurchaseOrder order, CancellationToken cancellationToken)` que devuelve foto por **id de línea**: junta los `VariantId` no nulos (una llamada a `FindImagesAsync` si hay alguno) y, sólo si `order.SupplierTenantId` tiene valor, los `SupplierVariantId` de las líneas con `VariantId` nulo (una llamada a `FindVisibleImagesAsync(order.TenantId, order.SupplierTenantId.Value, …)` si hay alguno). `ToLine` pasa a `private static PurchaseOrderLineDto ToLine(PurchaseOrderLine line, IReadOnlyDictionary<Guid, PurchasesLineImage> images)`. El resumen XML de la clase menciona las fotos en la frase de «en lote». |
| `PurchasesCatalogLookup.FindImagesAsync` | `Bootstrapper` | adaptador Catalog → Purchases | Recibe además `IProductImageLookup`. Calca `QuotationProductLookup.FindManyAsync`: `products.FindVariantsByIdsAsync` → `CatalogVariantReads.Select` → `CatalogVariantReads.LoadImagesAsync` con `ImageFileIdOf` → `ImageUrlOf` y `ThumbnailUrlOf` con el `tenantId` del comprador. No carga opciones ni tasas (no las necesita). |
| `WholesaleOffers.ImagesVisibleAsync` | `Modules.Wholesale.Application` | servicio de acceso cruzado (único punto por donde un tenant lee el catálogo de otro) | `public async Task<IReadOnlyDictionary<Guid, WholesaleOfferImage>> ImagesVisibleAsync(Guid wholesalerTenantId, Guid buyerTenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)`. Sin términos (relación no activa, mayorista inactivo o sin módulo, sin lista) → vacío. Con términos: `catalog.FindSellableAsync(wholesalerTenantId, terms.Currency, variantIds, …)` y sólo las que pasan la visibilidad de la lista; no calcula precios. |
| `WholesaleOfferImage` | `Modules.Wholesale.Application` (`WholesaleOffers.cs`) | record | `public sealed record WholesaleOfferImage(Guid VariantId, string? ImageUrl, string? ThumbnailUrl);` |
| `WholesaleOffers.TryResolveTermsAsync` | `Modules.Wholesale.Application` | refactor sin cambio de comportamiento | `private async Task<WholesaleTerms?> TryResolveTermsAsync(Guid wholesalerTenantId, Guid buyerTenantId, CancellationToken cancellationToken)` con las tres comprobaciones de hoy devolviendo `null`; `ResolveTermsAsync` queda como `await TryResolveTermsAsync(...) ?? throw WholesaleConflicts.RelationshipInactive()`. |
| Visibilidad de la lista | `Modules.Wholesale.Application` | refactor sin cambio de comportamiento | La regla de `PriceVisibleAsync` (categorías visibles, productos y categorías excluidas sobre `CategoryPath`) se extrae a un helper privado que usan `PriceVisibleAsync` (lanza `NotVisible`) e `ImagesVisibleAsync` (omite). Los `HashSet` se arman una vez por llamada, como hoy. |
| `PurchasesWholesaleCatalog.FindVisibleImagesAsync` | `Bootstrapper` | adaptador Wholesale → Purchases | Llama `offers.ImagesVisibleAsync(wholesalerTenantId, buyerTenantId, variantIds, …)` y mapea a `PurchasesLineImage`. |

Las URLs del mayorista ya salen de `WholesaleCatalogReader.ToSellableAsync` con `ImageUrlOf`/`ThumbnailUrlOf` sobre el tenant del
**mayorista** (no del comprador): no se toca.

Se usa `order.SupplierTenantId` (fijado al guardar, D-10) y no `supplier.LinkedTenantId`: es el mayorista de esa orden. Si el
proveedor se desvinculó (spec 2026-12-07) la relación ya no existe y `TryResolveTermsAsync` da `null`, así que el resultado es el
mismo (CA-5).

**Alternativas descartadas:**

- **Camino corto: llamar `IWholesaleCatalog.PriceAsync` desde el composer y envolverlo en `try/catch` del 403/422.** No: silencia
  errores (atajo), calcula precios que el detalle no usa, y un solo producto oculto tumba las fotos de todas las líneas (el 422 es
  de toda la llamada).
- **Guardar `image_file_id` o la URL en `purchases.purchase_order_lines`.** No: la tarjeta pide resolver al leer y sin migración;
  además la foto del catálogo cambia y la de la orden quedaría vieja.
- **Ampliar `PurchasesVariantRef` (lo que devuelve `FindVariantsAsync`) con la foto.** No: lo usa `PurchaseOrderLineBuilder` en
  crear, editar y preview, que no necesitan foto; sumaría una lectura de Storage a cada escritura y al preview (CA-9 dice que el
  preview no cambia).
- **Un puerto nuevo `IPurchaseOrderLineImages` con un solo adaptador que lea los dos catálogos.** No: mezclaría en un adaptador
  la lectura del catálogo propio (Catalog) y la cruzada (Wholesale), que hoy viven en puertos separados; el acceso cruzado tiene
  que pasar por `WholesaleOffers`.
- **Leer el catálogo del mayorista directo por `IProductRepository` con el id del mayorista desde Bootstrapper.** No: salta la
  verificación de relación y visibilidad de `WholesaleOffers` (aislamiento entre tenants).
- **Devolver sólo `fileId` y que el frontend arme la URL.** No: BFF; la pantalla no conoce Storage.

## 3. Código a imitar

| Pieza nueva | Imitar |
| --- | --- |
| `PurchaseOrderLineDto.ImageUrl`/`ThumbnailUrl` y su doc BFF | `src/Modules/Purchases/Modules.Purchases.Application/ListSupplierCatalog.cs` (`SupplierCatalogItemDto`, `<param name="ThumbnailUrl">`) |
| `PurchasesCatalogLookup.FindImagesAsync` | `src/Bootstrapper/QuotationProductLookup.cs` (carga de fotos en lote) y `src/Bootstrapper/PurchasesCatalogLookup.cs` (estructura) |
| `PurchasesWholesaleCatalog.FindVisibleImagesAsync` | `src/Bootstrapper/PurchasesWholesaleCatalog.cs` (`PriceAsync`) |
| `WholesaleOffers.ImagesVisibleAsync` | `src/Modules/Wholesale/Modules.Wholesale.Application/WholesaleOffers.cs` (`PriceVisibleAsync` para la visibilidad; `OffersForOrderAsync` para «sin relación, vacío») |
| `PurchaseOrderComposer.LineImagesAsync` | `src/Modules/Purchases/Modules.Purchases.Application/PurchaseOrderComposer.cs` (`DetailAsync`: `suppliers.FindManyAsync` y `members.FindNamesAsync`, una llamada por puerto) |
| Fakes de los puertos | `tests/Modules/Purchases/Modules.Purchases.UnitTests/PurchasesFakes.cs` (`FakeCatalogLookup`) y `tests/Modules/Purchases/Modules.Purchases.UnitTests/LinkedPurchasesFakes.cs` (`FakeWholesaleCatalog`, que ya anota `Searches` y tiene `Forbidden`) |
| Pruebas unitarias del composer | `tests/Modules/Purchases/Modules.Purchases.UnitTests/PurchaseOrderComposerTests.cs` |
| Pruebas de integración | `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/PurchaseOrderLineImageApiTests.cs` (ya en la rama), `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/SupplierCatalogThumbnailApiTests.cs` y `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/WholesaleCrossTenantGuardTests.cs` (`BlockRelationshipAsync`, `DeactivateWholesalerProductAsync`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend — APIs como BFF: el motivo va en el DTO; las colecciones viajan completas y un campo
  ausente no reemplaza a un `null` explícito.
- `CLAUDE.md` § Convenciones del backend — aislamiento de tenant: la foto propia se valida contra el tenant del comprador y la del
  mayorista contra el del mayorista (`CatalogVariantReads.ImageUrlOf`/`ThumbnailUrlOf`); el acceso cruzado pasa por
  `WholesaleOffers`.
- `CLAUDE.md` § Reglas duras — TDD (RED antes que GREEN con evidencia literal), no inventar, la autoridad es el código, commits
  con `Session:` y `Co-Authored-By:`, comprobar la rama antes de commitear.
- `CLAUDE.md` § Gotchas generales — editar `.cs` con la herramienta de edición (no `Set-Content`); un subagente en worktree usa
  rutas absolutas y `Set-Location` al worktree; `dotnet build | tail` no sirve como verde.
- `CLAUDE.md` § Verificación — el implementador corre build, unitarias e integración filtrada por nombre; no corre el gate.
- `.claude/rules/mayorista-compras.md` — «La foto del producto creado por Compras se copia después del commit»: no se guarda la URL
  del mayorista en Compras; esta tarjeta tampoco guarda nada, sólo lee.
- `.claude/rules/pruebas-y-entorno-local.md` — la lógica nueva (qué catálogo, qué línea, nulos) va en `*.UnitTests`; el host con
  Postgres sólo para lo que toca base, HTTP y Storage. Las pruebas nuevas de integración usan `SharedPurchasesHost` porque no tocan
  nada global (todo acotado al tenant o al par de tenants de cada prueba); `$env:Seed__Enabled = "false"`.
- `.claude/rules/pruebas-y-entorno-local.md` — «Una imagen de prueba tiene que decodificar»: las pruebas no pasan por
  `CompleteUpload`; publican el archivo por SQL como `SupplierCatalogThumbnailApiTests`.
- `.claude/rules/sql-entre-modulos.md` — no aplica: no se agrega SQL crudo entre módulos; las lecturas van por
  `IProductRepository`, `IProductImageLookup` y `WholesaleOffers`.
- `.claude/rules/storage-r2.md` — no aplica: se devuelven URLs públicas ya armadas por Storage (`ProductImageRef.PublicUrl`,
  `ThumbnailPublicUrl`), sin URLs prefirmadas ni llamadas a R2.

## 5. Archivos

Producción:

- `src/Modules/Purchases/Modules.Purchases.Application/PurchasesDtos.cs` — `PurchaseOrderLineDto` suma `ImageUrl` y `ThumbnailUrl` con doc BFF.
- `src/Modules/Purchases/Modules.Purchases.Application/Ports.cs` — record `PurchasesLineImage` y `IPurchasesCatalogLookup.FindImagesAsync`.
- `src/Modules/Purchases/Modules.Purchases.Application/WholesalePorts.cs` — `IWholesaleCatalog.FindVisibleImagesAsync` (no lanza).
- `src/Modules/Purchases/Modules.Purchases.Application/PurchaseOrderComposer.cs` — inyecta los dos puertos, `LineImagesAsync` en lote y `ToLine` con fotos.
- `src/Bootstrapper/PurchasesCatalogLookup.cs` — implementa `FindImagesAsync` con `IProductImageLookup` y `CatalogVariantReads`.
- `src/Bootstrapper/PurchasesWholesaleCatalog.cs` — implementa `FindVisibleImagesAsync` sobre `WholesaleOffers.ImagesVisibleAsync`.
- `src/Modules/Wholesale/Modules.Wholesale.Application/WholesaleOffers.cs` — `WholesaleOfferImage`, `ImagesVisibleAsync`, `TryResolveTermsAsync` y el helper de visibilidad compartido con `PriceVisibleAsync`.

Pruebas:

- `tests/Modules/Purchases/Modules.Purchases.UnitTests/PurchaseOrderComposerTests.cs` — casos nuevos de fotos (paso 4) y el helper `Composer(...)` con los dos fakes.
- `tests/Modules/Purchases/Modules.Purchases.UnitTests/PurchasesFakes.cs` — `FakeCatalogLookup.Images` y `FindImagesAsync` que anota cada llamada.
- `tests/Modules/Purchases/Modules.Purchases.UnitTests/LinkedPurchasesFakes.cs` — `FakeWholesaleCatalog.Images` y `FindVisibleImagesAsync` que anota cada llamada y con `Forbidden` devuelve vacío (no lanza, como el adaptador).
- `tests/Modules/Purchases/Modules.Purchases.UnitTests/PurchaseOrderReceivedEventTests.cs`, `ResendPurchaseOrderEmailTests.cs`, `TransitionPurchaseOrderAutoConfirmTests.cs`, `TransitionPurchaseOrderEmailTests.cs` — sólo pasan los dos fakes nuevos al constructor del composer para que compilen.
- `tests/Modules/Purchases/Modules.Purchases.UnitTests/LinkedPurchaseOrderHandlersTests.cs` — igual: su helper `Composer()` (línea 37) suma `, _catalog, _wholesale` al constructor; los dos fakes ya son campos de la clase.
- `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/PurchaseOrderLineImageApiTests.cs` — las dos pruebas rojas ya en la rama más los cuatro casos de integración del paso 3; el helper `AttachPublishedPhotoAsync` suma un parámetro `publish` (default `true`).

## 6. Pasos

Cada paso: prueba primero (RED con evidencia literal), cambio mínimo, GREEN. Un commit por paso, y cada commit compila la
solución: por eso los puertos de Compras y sus dos adaptadores cambian juntos en el paso 4 (un método nuevo en una interfaz sin su
adaptador rompe Bootstrapper).

**Paso 1 — Prueba roja de aceptación (ya en la rama, commit `7b2fc9896`).**
`PurchaseOrderLineImageApiTests` con `TheDetailLinesCarryThePhotoOfTheirOwnVariantAndNullWithoutIt` (CA-1, CA-2, CA-3: línea con
foto propia trae `…/public/{fileId}/original.png` y `…/public/{fileId}/variants/thumbnail.webp`; la línea sin foto trae `null`
explícito en los dos) y `ALinkedDraftLineCarriesThePhotoOfTheWholesalerVariant` (CA-4). Vistas en rojo 2/2 con
«lines[].imageUrl no viene en el detalle». No se tocan; quedan verdes al final del paso 4.

**Paso 2 — `WholesaleOffers`: términos sin lanzar, visibilidad compartida e `ImagesVisibleAsync`.**
Prueba primero: no hay prueba unitaria de `WholesaleOffers` en el repo (se prueba por HTTP), así que la protección del refactor es
la integración que ya existe. Antes de tocar nada, correr en verde y guardar la salida: `WholesaleCrossTenantGuardTests`
(relación bloqueada → 403 en catálogo, categorías y envío; producto desactivado → 422) y `SupplierCatalogThumbnailApiTests`.
Cambio: `TryResolveTermsAsync` y `ResolveTermsAsync` sobre él; el helper de visibilidad extraído de `PriceVisibleAsync` (que sigue
lanzando `NotVisible` con el mismo mensaje); `WholesaleOfferImage` e `ImagesVisibleAsync` (sin términos → diccionario vacío; con
términos → `FindSellableAsync` y sólo las visibles; sin `PricesAsync`). Después, las mismas dos clases otra vez en verde. El
comportamiento nuevo de `ImagesVisibleAsync` lo prueban por HTTP los casos del paso 3, que quedan verdes en el paso 4.

**Paso 3 — Casos de integración nuevos, en rojo.**
Pruebas en `PurchaseOrderLineImageApiTests`, escritas antes del cambio de Compras. RED esperado: el mismo mensaje del paso 1
(«lines[].imageUrl no viene en el detalle») o el `KeyNotFoundException` de `GetProperty("imageUrl")`; se pega la salida literal.

- `APhotoThatIsNotAvailableComesAsNullAndTheDetailStillLoads` — `AttachPublishedPhotoAsync(..., publish: false)` deja el archivo
  sin `status = 'Available'` ni `public_storage_key`, con la portada apuntándolo. GET del detalle: 200 y la línea con
  `imageUrl` y `thumbnailUrl` presentes y `null` (CA-7).
- `TheCreateResponseAlreadyCarriesTheLinePhoto` — con la foto publicada antes de crear, el cuerpo de la respuesta del POST de
  creación trae en esa línea `imageUrl` = `…/public/{fileId}/original.png` y `thumbnailUrl` =
  `…/public/{fileId}/variants/thumbnail.webp` (CA-1: las respuestas de escritura pasan por el mismo `DetailAsync`). Se lee como
  `JsonDocument`, igual que las del paso 1.
- `ALinkedDraftLineHasNoPhotoOnceTheRelationshipIsBlocked` — mundo vinculado, foto publicada en la variante del mayorista,
  borrador, `world.BlockRelationshipAsync()`. GET del detalle: 200 y la línea con `imageUrl` y `thumbnailUrl` presentes y `null`
  (CA-5: la relación ya no permite ver el catálogo).
- `ALinkedDraftLineHasNoPhotoOnceTheWholesalerDeactivatesTheProduct` — igual, con
  `world.DeactivateWholesalerProductAsync(world.VariantA)` en vez del bloqueo: 200 y nulos (CA-5, variante no visible con la
  relación activa).

Cambio en este paso: sólo el parámetro `publish` (default `true`) de `AttachPublishedPhotoAsync`. Se commitea en rojo, como la
prueba del paso 1.

**Paso 4 — Contrato, puertos, composer y adaptadores.**
Pruebas primero en `PurchaseOrderComposerTests` (RED esperado: compilación, porque el constructor y los fakes no tienen los
puertos; la evidencia es la salida del build):

- `DetailLinesCarryThePhotoOfTheirOwnVariant` — orden externa con dos líneas; el fake del catálogo tiene foto
  `("https://cdn.test/a.png", "https://cdn.test/a-thumb.webp")` para la variante A y nada para B. Afirma A con esos dos literales y
  B con `ImageUrl` y `ThumbnailUrl` nulos (CA-2).
- `APhotoWithoutThumbnailKeepsTheImageAndLeavesTheThumbnailNull` — el fake devuelve `("https://cdn.test/a.png", null)`. Afirma
  `ImageUrl` igual al literal y `ThumbnailUrl` nulo: el composer no sustituye (CA-3).
- `ALinkedDraftLineTakesThePhotoOfTheWholesalerVariant` — `PurchaseOrderTestData.LinkedOrder` con una `LinkedLine` (sin
  `VariantId`, con `SupplierVariantId`); el fake del mayorista tiene foto para ese `SupplierVariantId`. Afirma los literales en la
  línea y que el fake recibió `buyerTenantId = order.TenantId` y `wholesalerTenantId = order.SupplierTenantId` (CA-4).
- `ALinkedLineWithItsOwnVariantNeverFallsBackToTheWholesalerPhoto` — orden vinculada cuya línea ya tiene `VariantId` propio
  (`order.LinkLineToCatalog(lineId, variantId, created: true)`, que sólo aplica en una orden `Confirmed`: la prueba arma la
  orden enviada y aprobada, como `LinkedDetailShowsListPriceAndAddedLines`); el fake del mayorista tiene foto para el `SupplierVariantId` y el
  catálogo propio no tiene para el `VariantId`. Afirma nulos y que el fake del mayorista no recibió ese id (CA-6). Segundo caso en
  la misma prueba o en otra: con foto propia en el catálogo, la línea trae la propia.
- `ALinkedLineHasNoPhotoWhenTheWholesalerNoLongerShowsIt` — fake del mayorista con `Forbidden = true` (devuelve vacío). Afirma que
  `DetailAsync` devuelve el detalle completo (número, líneas) con nulos en las fotos (CA-5, CA-7).
- `TheDetailResolvesTheLinePhotosInOneCallPerCatalog` — orden externa de tres líneas: el fake del catálogo anotó una sola
  llamada con los tres ids y el del mayorista ninguna; orden vinculada en borrador de dos líneas: el del mayorista una sola
  llamada con los dos `SupplierVariantId` y el catálogo propio ninguna (CA-8). Los fakes anotan las llamadas como ya lo hace
  `FakeWholesaleCatalog.Searches`: el puerto es el borde del módulo.

Cambio que las pasa: `PurchasesLineImage`, `IPurchasesCatalogLookup.FindImagesAsync`, `IWholesaleCatalog.FindVisibleImagesAsync`,
los dos campos de `PurchaseOrderLineDto`, `PurchaseOrderComposer` con `LineImagesAsync` y `ToLine(line, images)`, los fakes, y el
constructor del composer en los cinco archivos de prueba que lo arman (los cuatro de transiciones, correo y recepción, y
`LinkedPurchaseOrderHandlersTests`), además del helper de `PurchaseOrderComposerTests`. En el mismo commit, los dos adaptadores de Bootstrapper:

- `PurchasesCatalogLookup.FindImagesAsync` (recibe `IProductImageLookup`; `FindVariantsByIdsAsync` → `CatalogVariantReads.Select`
  → `LoadImagesAsync` con `ImageFileIdOf` → `ImageUrlOf`/`ThumbnailUrlOf` con el `tenantId` de la llamada; con lista vacía no
  consulta nada).
- `PurchasesWholesaleCatalog.FindVisibleImagesAsync` sobre `WholesaleOffers.ImagesVisibleAsync` del paso 2.

GREEN: las unitarias nuevas, y las seis de `PurchaseOrderLineImageApiTests` (las dos del paso 1 y las cuatro del paso 3), filtradas
por nombre mientras se itera y la clase completa una vez al final del paso.

**Paso 5 — No regresión y cierre del bloque.**
Sin prueba nueva. Correr, uno a la vez: `WholesaleCrossTenantGuardTests` y `SupplierCatalogThumbnailApiTests` otra vez (el
composer cambió), las clases de integración de Compras que leen el detalle (`--filter "FullyQualifiedName~PurchaseOrder"` en
`Modules.Purchases.IntegrationTests`) y `Modules.Purchases.UnitTests` completo. `dotnet build` de `src/Api` sin pipe. El gate
(`test-feature.ps1`) no lo corre el implementador.

## 7. Atajos prohibidos

- **Tapar el síntoma con `try/catch`:** envolver `PriceAsync`/`SearchAsync` o cualquier lectura de fotos en un `catch` que
  devuelva `null`. Los `null` de CA-5 y CA-7 salen de contratos que no lanzan (`TryResolveTermsAsync`, `ImageUrlOf`), no de tragar
  excepciones. Un error real (base caída) sigue siendo 500.
- **Guardar la foto en la orden** (columna, JSON o URL del mayorista en `purchase_order_lines`) o escribir una migración.
- **Una consulta por línea** (llamar el puerto dentro de `Select(ToLine)`), o cargar las fotos en el handler en vez del composer.
- **Caer a otra foto:** a la del mayorista cuando la variante propia no tiene; al original cuando falta la miniatura; a la
  miniatura de otro archivo.
- **Saltarse `WholesaleOffers`:** leer el catálogo del mayorista con `IProductRepository`/SQL desde Bootstrapper o desde Compras
  sin verificar relación y visibilidad.
- **Duplicar la regla de visibilidad** de `PriceVisibleAsync` en `ImagesVisibleAsync` en vez de extraerla; o cambiar
  `PriceVisibleAsync` para que deje de lanzar.
- **Meter la foto en `PurchasesVariantRef`/`FindVariantsAsync`** (lo usan crear, editar y preview).
- **Tocar lo que CA-9 deja igual:** lista, preview, PDF, correo, rutas, permisos, códigos de error.
- **Dejar un adaptador con `NotImplementedException`** commiteado entre pasos.
- **Pruebas que no protegen:** afirmar la URL esperada armándola con el mismo código que la produce (`FilePublicUrls`/`ImageUrlOf`
  en la prueba unitaria; los literales ya están en la prueba roja), consultar `catalog`/`storage` por SQL para verificar en vez de
  leer la respuesta HTTP, o simular `WholesaleOffers` o `CatalogVariantReads` (sólo se simulan los puertos de Compras, como las
  pruebas vecinas).
- **Cambiar la prueba roja del paso 1** para que pase.

## 8. Lo que queda al criterio del implementador

- Nombres de los helpers privados (el de visibilidad en `WholesaleOffers`, `LineImagesAsync`), siempre que los nombres públicos de
  la sección 2 se respeten.
- Si `FindImagesAsync`/`FindVisibleImagesAsync` omiten la variante sin foto o la devuelven con nulos: el composer trata igual las
  dos cosas.
- Si el diccionario interno del composer va por id de línea o se consulta por variante dentro de `ToLine`, mientras haya a lo
  sumo una llamada por catálogo.
- El texto de los comentarios XML, en español y tuteando, con el motivo BFF en el DTO.
- Agrupar los pasos 2 a 4 en uno o dos bloques de implementación (CLAUDE.md § Ejecución de planes), con un commit por paso.
- Partir `ALinkedLineWithItsOwnVariantNeverFallsBackToTheWholesalerPhoto` en dos pruebas si queda más claro.
