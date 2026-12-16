# Un servicio responde `tracksInventory: false` también durante el rollout

Tarjeta: Trello 522 (<https://trello.com/c/Ngkbpz8m>), deuda de la 521 (<https://trello.com/c/sh96N4rl>). Rama:
`feature/service-tracks-inventory-rollout`. Spec anterior: `docs/superpowers/specs/2026-12-15-product-tracks-inventory-design.md`.
Migraciones: **ninguna**.

## 1. Qué y por qué

Pedido (tarjeta, literal): «Mientras conviven pods viejos y nuevos, un servicio creado por un pod viejo toma el default de la base
(tracks_inventory = true) y los pods nuevos responden tracksInventory: true para ese servicio hasta que alguien lo vuelva a guardar.
El contrato dice que un servicio responde siempre false. El WMS no se afecta (filtra los servicios antes)».

Criterio de aceptación: después del despliegue, ningún producto `kind = 'Service'` responde `tracksInventory: true`, o queda escrito
por qué se acepta. Se cumple: la respuesta deja de depender de lo guardado para un servicio.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: ninguna (el contrato no cambia: se restituye el de la 521 para filas escritas por un pod viejo).

## 2. Diseño

Verificado en el código: `Product.TracksInventory` es hoy un `{ get; private set; }` mapeado tal cual
(`CatalogDbContext`, `HasColumnName("tracks_inventory").HasDefaultValue(true).ValueGeneratedNever()`); la regla «un servicio nunca»
vive sólo al escribir (`Product.SetTracksInventory`). Una fila que llega con `kind = 'Service'` y `true` (INSERT de un pod viejo, que no
conoce la columna) se materializa con `true`. Los lectores: detalle (`ProductMapping.ToDto`), exportación (`ExportProductsHandler.ToRows`)
y WMS (`WmsCatalogReader.GetVariantsAsync`) leen el **agregado**; el listado lee una **proyección**
(`ProductRepository.SearchSummariesAsync`, `product.TracksInventory` dentro del `Select`, que EF traduce a la columna). Ningún SQL crudo
lee `tracks_inventory`.

**Domain** (`Modules.Catalog.Domain/Product.cs`, patrón «campo guardado + getter derivado» de `PosSale.PriceRounding` /
`Quotation.PriceRounding`):

- Campo privado `bool _tracksInventory` con lo guardado. `TracksInventory` pasa a getter derivado:
  `public bool TracksInventory => TracksInventoryFor(Kind, _tracksInventory);`.
- La regla, una sola vez: `public static bool TracksInventoryFor(ProductKind kind, bool chosen) => kind != ProductKind.Service && chosen;`.
  `SetTracksInventory` la usa para escribir el campo (lo escrito por pods nuevos sigue normalizado, como hoy).

**Infrastructure** (`Modules.Catalog.Infrastructure`):

- `CatalogDbContext`: el mismo `Property(value => value.TracksInventory)` suma `.HasField("_tracksInventory")
  .UsePropertyAccessMode(PropertyAccessMode.Field)`. El nombre de la propiedad EF y la columna no cambian: el modelo queda igual al
  snapshot (lo amarra la prueba del paso 1; si diera cambios pendientes, se para y se avisa, no se genera migración).
- `ProductRepository.SearchSummariesAsync`: la proyección trae lo guardado con nombre explícito
  (`StoredTracksInventory = product.TracksInventory`, comentado: «en LINQ es la columna, no el getter») y el armado en memoria de
  `ProductSummary` pasa `Product.TracksInventoryFor(row.Kind, row.StoredTracksInventory)`.

**Sin cambios:** la migración `AddProductTracksInventory` (no se edita: no se sabe si ya se desplegó, y este diseño no depende de eso),
Application, Api, DTOs, Excel y WMS (leen el agregado). WMS además aparta los servicios por `SkipReason.Service` antes de mirar
`TracksInventory` (`InventoryLineFilter`).

Desviación del spec anterior (se registra en el cierre): aquel descartó «enmascarar al leer» porque repetía la regla en el mapeo y en la
proyección. Aquí la regla vive en un solo método del agregado y los dos caminos la llaman; se aparta porque el rollout deja filas que el
`UPDATE` de su `Up` no alcanza (corre antes de que mueran los pods viejos).

Decisiones abiertas: ninguna. Cambio de contrato: no. Cambio de arquitectura: no.

Alternativas descartadas:

- **Aceptar el hueco y dejarlo escrito:** hay camino largo posible, sin datos ni migración; el atajo sólo con aprobación.
- **`UPDATE … SET tracks_inventory = false WHERE kind = 'Service'` en una migración nueva (camino corto):** pisa valores guardados
  (regla dura, pide decisión del owner) y corre antes de que mueran los pods viejos: no cierra el hueco.
- **Corregir al arrancar o con un trabajo de fondo:** escribe datos fuera de una migración y sigue con la misma carrera.
- **`Kind == Service ? false : …` en `ProductMapping`, `ListProductsHandler` y la exportación:** la regla repetida en Application
  (lo que el spec anterior prohibió) y el WMS quedaría fuera.
- **Llamar el getter dentro del `Select` y dejar que EF evalúe en cliente:** EF traduce `product.TracksInventory` a la columna, así que
  devolvería lo guardado en silencio.
- **Renombrar la propiedad EF (`TracksInventoryChosen`):** cambia el modelo y obliga a una migración vacía.
- **Trigger o columna generada en la base:** la regla sale del dominio y necesita migración.

## 3. Código a imitar

- Campo guardado + getter derivado: `_priceRoundingDecimals` / `PriceRounding` en `src/Modules/Pos/Modules.Pos.Domain/PosSale.cs` y su
  mapeo `sale.Property<int?>("_priceRoundingDecimals")` en `src/Modules/Pos/Modules.Pos.Infrastructure/Persistence/PosDbContext.cs`.
- `HasField` en el mismo contexto: `.HasField("_variants")` en
  `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/CatalogDbContext.cs`.
- Prueba de modelo sin cambios pendientes: `tests/Modules/Buyers/Modules.Buyers.UnitTests/BuyersDbContextMappingTests.cs` (con
  `CatalogDbContextFactory`).
- SQL de prueba filtrado por el id propio sobre `SharedCatalogHost.Database`: `QueryVisibleAsync` en
  `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductStoreVisibilityApiTests.cs`.
- Pruebas vecinas: `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductTracksInventoryApiTests.cs` y
  `ExportWritesWhetherTheProductTracksInventory` en `ProductExportApiTests.cs`.

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: el `Up` nunca pisa valores guardados (aquí no hay migración ni `UPDATE`); TDD con RED y GREEN literales;
  la autoridad es el código; commits con `Session:` y `Co-Authored-By:`; nada de `main`, push ni `docs/estado.md` en la rama.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición; rutas absolutas del worktree; `dotnet build` sin pipe.
- `.claude/rules/build-y-despliegue.md`: toda migración es expand/contract y pods viejos atienden contra el esquema nuevo (la causa de la
  tarjeta); este cambio no agrega migración.
- `.claude/rules/sql-entre-modulos.md`: `WmsCatalogReader` lee el agregado; su SQL crudo no lee `tracks_inventory` (sin cambios).
- `.claude/rules/pruebas-y-entorno-local.md` y `CLAUDE.md` § Verificación: integración filtrada por nombre, motor Kiri, sin gate.
- `.claude/rules/quotations-pos-catalog.md`: el `bool` con default `true` conserva `ValueGeneratedNever`.
- `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.36.0/docs/atajos.md`.

## 5. Archivos

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Catalog/Modules.Catalog.Domain/Product.cs` | `_tracksInventory`, getter derivado y `TracksInventoryFor` (la regla, una vez) |
| `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/CatalogDbContext.cs` | `HasField("_tracksInventory")` con acceso por campo |
| `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/ProductRepository.cs` | listado: lo guardado + `TracksInventoryFor` al armar `ProductSummary` |
| `tests/Modules/Catalog/Modules.Catalog.UnitTests/CatalogDbContextMappingTests.cs` (nuevo) | el modelo no pide migración |
| `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductTracksInventoryApiTests.cs` | servicio de pod viejo en detalle y listado |
| `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductExportApiTests.cs` | servicio de pod viejo en la exportación |

## 6. Pasos

Un solo bloque, un implementador, un commit por paso. RED de compilación con la salida del build; integración filtrada por nombre.

1. **Modelo sin migración.** Prueba nueva `CatalogDbContextMappingTests.TheModelHasNoChangesPendingAMigration`: con
   `new CatalogDbContextFactory().CreateDbContext([])`, `HasPendingModelChanges()` es `false`. Se escribe primero y pasa ya (regresión:
   amarra que el paso 2 no cambie el modelo; se dice en el commit `test:`).
2. **Detalle.** En `ProductTracksInventoryApiTests`, `AServiceSavedByAnOldPodAnswersFalseInTheDetail`: crea un servicio por la API,
   simula el pod viejo con `UPDATE catalog.products SET tracks_inventory = true WHERE id = @id` sobre `sharedHost.Database` (sólo
   arreglo, filtrado por su id), `GET` del detalle → `200` con `tracksInventory: false`. RED: responde `true`. GREEN: campo, getter
   derivado y `TracksInventoryFor` en `Product`; `HasField` en `CatalogDbContext`. Se vuelve a correr la prueba del paso 1 y las de
   dominio `ProductTracksInventoryTests`.
3. **Listado.** `AServiceSavedByAnOldPodAnswersFalseInTheList`: mismo arreglo, `GET /products` → la fila del servicio con `false`.
   RED: `true` (la proyección lee la columna). GREEN: `StoredTracksInventory` + `Product.TracksInventoryFor` en
   `SearchSummariesAsync`. Al final, la clase `ProductTracksInventoryApiTests` completa una vez (incluye `ListCarriesTracksInventory`).
4. **Exportación.** En `ProductExportApiTests`, `ExportWritesNoForAServiceSavedByAnOldPod`: servicio por la API, `UPDATE` de arreglo
   sobre su base, exporta → «Maneja inventario» = `No` en su fila. Pasa ya tras el paso 2 (lee el agregado): regresión, se dice en el
   commit.

WMS (`WmsCatalogReader`): sin prueba nueva, justificado: lee `pair.Product.TracksInventory` del agregado (mismo getter que el paso 2) y
`InventoryLineFilter` aparta el servicio por `SkipReason.Service` antes de mirar ese valor, así que el resultado del WMS no depende de él.

Cobertura del criterio: detalle (paso 2), listado (paso 3), exportación (paso 4), WMS justificado; respuesta del `POST`/`PUT` sale del
agregado recién escrito (normalizado, ya cubierto por `AServiceAlwaysAnswersFalse`).

## 7. Atajos prohibidos

- Cualquier migración, o un `UPDATE`/corrección de datos en código, arranque o trabajo de fondo.
- Editar la migración `AddProductTracksInventory`.
- Escribir `Kind == ProductKind.Service` (o equivalente) fuera de `Product.TracksInventoryFor` para decidir el valor: ni en
  `ProductMapping`, `ListProductsHandler`, `ExportProductsHandler`, `WmsCatalogReader` ni la proyección.
- Dejar `product.TracksInventory` en la proyección como si fuera el getter.
- Afirmar por SQL lo que responde la API (el SQL de las pruebas es sólo arreglo); simular `Product` o el repositorio.
- Generar una migración si la prueba del paso 1 falla: se para y se avisa.
- Correr el gate.

## 8. Lo que queda al criterio del implementador

- El texto de los comentarios y `<summary>`, y si `SetTracksInventory` queda como método o en línea, siempre llamando a
  `TracksInventoryFor`.
- Cómo arma el ayudante de las pruebas el `UPDATE` de arreglo (método privado por clase o compartido en la misma clase).
- El orden de los asserts y los nombres exactos de los ayudantes de prueba.
