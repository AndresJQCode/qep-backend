# WMS: guardar el plano de la bodega y generar estanterías con sus ubicaciones (Warehouse Studio, rebanada 2)

Tarjeta `[backend]` de Lulo CRM: <https://trello.com/c/Lblpbjie>. Rama `feature/wms-plano-bodega`, desde `develop` `9b939ad78`. Habilita
la tarjeta `[frontend]` <https://trello.com/c/hbVoHWE7>. Se apoya en la rebanada 1 (spec `2026-12-06-wms-warehouse-layout-viewer-design.md`,
merge `aa7cb2f38`), que ya creó las tablas `wms.warehouse_layouts` y `wms.layout_elements` y las lecturas del plano.

## 1. Qué y por qué

El administrador arma el plano en el editor: define el edificio, coloca zonas, muelles y estanterías, y crea de una vez un pasillo entero
de estanterías con todos sus niveles y posiciones. Hoy cada ubicación se crea una por una (`POST /warehouses/{id}/locations`) y no existe
ruta masiva ni forma de escribir el plano: la rebanada 1 sólo lo lee.

Contrato aprobado por el owner el 2026-12-06 (base `/api/v1/tenants/{tenantId}/wms`, permiso `wms.warehouse.manage` en las cuatro):

- `PUT /warehouses/{warehouseId}/layout`. Cuerpo `{ version, building: { widthM, lengthM, heightM }, elements: [{ id, kind, locationId,
  name, x, z, widthM, depthM, heightM, rotationDeg }] }`. Reemplaza la geometría; no crea ni borra ubicaciones. Responde el plano entero.
- `POST /warehouses/{warehouseId}/layout/racks/preview`. No escribe. Cuerpo `{ zoneId, aisleCode, racksPerSide, sides, baysPerRack,
  levels, positionsPerLevel, bayWidthM, depthM, levelHeightM, aisleWidthM, origin: { x, z }, rotationDeg, role, storageClasses,
  capacity, codePattern }`. Responde `{ elements, locationCount, sampleCodes, conflicts }`.
- `POST /warehouses/{warehouseId}/layout/racks`, con `Idempotency-Key`. Mismo cuerpo. Crea en una transacción el árbol
  `Aisle` › `Rack` › `Level` › `Bin` y su geometría. Responde el plano entero.
- `DELETE /warehouses/{warehouseId}/layout/elements/{elementId}`. Quita el elemento y sus ubicaciones sólo si ninguna tiene existencias,
  placas ni tareas abiertas.
- Errores (422): `wms.layout.out_of_building`, `wms.layout.overlap` (nombra con cuál se cruza), `wms.layout.element_in_use`,
  `wms.layout.too_many_locations` (tope por generación, lo fija este spec). Código repetido: `wms.location.code_taken`, el del alta de
  ubicaciones. Versión vieja: 412 `concurrency.conflict`, el de las escrituras de WMS (`WmsVersions.Ensure`).
- No cambia: el CRUD de ubicaciones una por una.

**Criterios de aceptación** (de la tarjeta):

1. La vista previa devuelve cuántas ubicaciones crearía y no escribe nada.
2. Generar dos veces con la misma `Idempotency-Key` crea una sola vez.
3. Una estantería que se cruza con otra responde `wms.layout.overlap` y no deja nada a medias.
4. Un elemento con existencias no se borra: `wms.layout.element_in_use`.
5. Mover una estantería con `PUT` no cambia los códigos ni los ids de sus ubicaciones.
6. Cada escritura deja auditoría, como el resto de WMS.

Fuera de esta rebanada: polígonos libres para zonas (sólo rectángulos con rotación), varios pisos, equipos (rebanada 3), eventos en vivo
(rebanada 4).

Prototipo: https://claude.ai/artifact/BSN4bBjiApWK7RPz9cRRMT

Necesidad: https://trello.com/c/hBOTq8Oo

## 2. Diseño

Todo vive en el módulo `Wms`, en el área `Warehousing` (decisión de arquitectura aprobada: «geometría del plano en el módulo Wms»). Capas
`Domain` → `Application` → `Infrastructure` → `Api`, como el resto del módulo.

### 2.1 Datos: sin migración

Las tablas ya existen (migración `20261206202356_AddWarehouseLayout` de la rebanada 1): `wms.warehouse_layouts` (PK `warehouse_id`,
`version bigint` como token de concurrencia) y `wms.layout_elements` (`location_id` con FK `SET NULL` e índice único parcial
`IX_layout_elements_location`). Esta rebanada **no agrega migración**: no hace falta columna nueva (los elementos de `PUT` no traen
`levels`/`positions`, que sólo pone el generador). Si el implementador encuentra que el modelo EF cambió (`has-pending-model-changes`),
para y avisa: una migración en esta rama sólo puede ser aditiva, su `Up` nunca borra datos (regla del repo), y se le informa al owner
antes del merge.

### 2.2 Geometría y pivote

- Un elemento es un rectángulo de `widthM` × `depthM` girado `rotationDeg` grados sobre el eje vertical. **`x, z` es la esquina mínima de
  la huella ya girada** (la convención que adoptó el visor, `placer` en `qep-frontend/src/features/wms/utils/studio-scene-model.ts`, y la
  maqueta): con `turn(u, v) = (u·cos θ − v·sin θ, u·sin θ + v·cos θ)`, las esquinas locales `(0,0)`, `(w,0)`, `(0,d)`, `(w,d)` giradas y
  `min` la mínima componente a componente, cada esquina en el edificio es `(x, z) + turn(u, v) − min`. Así, con `rotationDeg = 90` el
  largo (`widthM`) corre hacia `+z`.
- Pieza pura de dominio `LayoutGeometry` (`Modules.Wms.Domain/Warehousing/LayoutGeometry.cs`): `Corners(...)`, `FitsIn(building, element)`
  y `Overlaps(a, b)` por ejes separadores (SAT) sobre los dos rectángulos girados. Cálculo en `double`, tolerancia **0,001 m**: tocarse
  por un borde no es cruzarse, y una esquina en `−0,0005` sigue dentro.
- **Fuera del edificio** (`wms.layout.out_of_building`): alguna esquina fuera de `[0, widthM] × [0, lengthM]`, o `heightM` del elemento
  mayor que el del edificio, o la bodega sin plano (sin edificio nada cabe). Extensión del problema: `elementId` (y `elementName`).
- **Cruce** (`wms.layout.overlap`): se comprueba entre `Rack`–`Rack`, `Rack`–`Dock`, `Dock`–`Dock` y `Zone`–`Zone`. Una `Zone` **no**
  choca con `Rack` ni `Dock`: las estanterías viven dentro de las zonas (la semilla de la rebanada 1 ya pone una estantería dentro de su
  zona). Extensiones: `elementId`, `otherElementId`, `otherElementName` («nombra cuál»).
- Las excepciones son de dominio con `IHasProblemExtensions`, como `HandlingUnitSplitLocationException`; el 422 lo arma
  `src/Api/ApiExceptionHandler.cs`. Ningún handler arma un status.
- Los valores que se guardan se redondean a 3 decimales (`numeric(9,3)`; `rotation_deg numeric(6,2)` a 2) **antes** de comprobar, para
  que lo comprobado sea lo guardado.

### 2.3 `PUT …/layout` (reemplazo del plano)

Mismo patrón que `ReplaceWarehouseShiftsHandler` (`Application/Shifts/WarehouseShiftSchedules.cs`), el otro reemplazo versionado del
módulo:

1. `WmsAuthorization.EnsureAsync(..., WmsPermissions.WarehouseManage, warehouseId: …)` → `WmsWarehouseFilter.EnsureOwnedAsync` (bodega
   ajena o inexistente: **403 `authorization.denied`, nunca 404**) → validador FluentValidation.
2. Transacción (`await using`) y candado `warehouse-layout:{warehouseId:N}` (`IWmsUnitOfWork.LockAsync`). **Las tres escrituras de esta
   rebanada toman el mismo candado** y bajo él comparan.
3. `IWarehouseLayoutRepository.FindForUpdateAsync` (con elementos, rastreado); `WmsVersions.Ensure(layout?.Version ?? 0, command.Version)`
   (412). `version = 0` crea la fila con `WarehouseLayout.Create` (nace con versión 1).
4. Elementos del cuerpo: `id` **nulo = elemento nuevo** (el servidor le da `Guid.CreateVersion7()`); un `id` que no es de este plano es
   422 `validation.failed` en `elements[i].id` (precedente: el turno «no es de esta bodega»). Un elemento existente conserva su `kind`
   (cambiarlo: `elements[i].kind`), y sus `levels`/`positions` (el cuerpo no los trae). Los que faltan en el cuerpo **salen del plano**
   (reemplazo entero, como el horario); sus ubicaciones no se tocan.
5. `locationId`, si viene, es una ubicación **no virtual de esta bodega** cuyo `Kind` corresponde al del elemento (`Rack`→`Rack`,
   `Zone`→`Zone`, `Dock`→`Dock`); si no, 422 `validation.failed` en `elements[i].locationId`. Dos elementos con el mismo `locationId`:
   validador (`elements[i].locationId`).
6. `WarehouseLayout.Replace(building, drafts, now)` valida geometría (§2.2) y devuelve si cambió algo. Si una ubicación pasa de un elemento
   a otro, primero se sueltan los `locationId` que cambian y se hace `FlushAsync` (como `ReleaseNames` del horario), o el índice único
   `IX_layout_elements_location` puede chocar a mitad del guardado.
7. Sin cambios: 200 sin subir versión ni auditar. Con cambios: `Version++`, auditoría `wms.layout.updated` y guardado.
8. Responde `LayoutDto` (el de la rebanada 1), armado desde el agregado con `LayoutDtoMapper` (idéntico a lo que devuelve `GET …/layout`).

`PUT` **nunca** toca `Location`: mover una estantería no cambia códigos ni ids (criterio 5).

### 2.4 El generador: plan puro, vista previa y generación

**Plan** (`RackBlockPlan`, dominio puro, `Modules.Wms.Domain/Warehousing/RackBlock.cs`). De la especificación (`RackBlockSpec`) saca, sin
leer la base:

- Un `Aisle` con código `aisleCode` (normalizado con `LocationCodes.Normalize`), hijo de `zoneId`.
- `sides` ∈ {1, 2} × `racksPerSide` racks. Lado `I` (izquierda) y, con dos lados, `D` (derecha), como la maqueta. Código del rack:
  `{aisle}-{side}{rack}`, `rack` 1-based.
- Por rack, `levels` niveles con código `{rackCode}-N{level}`.
- Por nivel, `baysPerRack × positionsPerLevel` bins (orden: módulo y luego posición) con el código de `codePattern`.
- **`codePattern`**: tokens `{aisle}`, `{side}`, `{rack}`, `{bay}`, `{level}`, `{position}`; nulo o vacío = el de la maqueta con el rack
  agregado, `{aisle}-{side}{rack}-{bay}-{level}-{position}` (`A01-I01-01-1-1`). Relleno con ceros: `{rack}` y `{bay}` a 2 dígitos como
  mínimo; `{level}` y `{position}` al ancho de su máximo (1–9 → 1 dígito, 10–99 → 2). Con eso el orden ordinal por código, que usa el visor
  para `level` y `position` (spec rebanada 1 §4), coincide con el numérico. Un token desconocido o una llave sin cerrar: 422
  `validation.failed` en `CodePattern`. Un patrón que no distingue dos bins produce códigos repetidos: `wms.location.code_taken`. Un
  código de más de 32 caracteres o con caracteres fuera de `[A-Z0-9._-]`: `wms.location.code_invalid` (los del alta de ubicaciones).
- **Geometría**: cada rack es un elemento `Rack` de `widthM = baysPerRack · bayWidthM`, `depthM`, `heightM = levels · levelHeightM`,
  `levels`, `positions = baysPerRack · positionsPerLevel`, `name` = código del rack, `locationId` = el rack, `rotationDeg` = el del bloque.
  En coordenadas del bloque `(u, v)`: el rack `r` (0-based) de un lado ocupa `u ∈ [r·L, (r+1)·L]`; el lado `I` `v ∈ [0, depthM]` y el `D`
  `v ∈ [depthM + aisleWidthM, 2·depthM + aisleWidthM]`. `origin` es la esquina mínima de la huella **del bloque** ya girado (mismo pivote
  que un elemento), y la `x, z` de cada rack es la esquina mínima de **su** huella girada en el edificio. El pasillo no es elemento (los
  `kind` son `Rack`, `Zone`, `Dock`), así que su hueco no se reserva en el plano.
- **Cuántas**: `locationCount` = filas de `Location` que se crearían = `1 + racks + racks·levels + racks·levels·baysPerRack·positionsPerLevel`,
  con `racks = sides · racksPerSide`, calculado en `long` **antes** de armar nada.
- **Tope `wms.layout.too_many_locations`: 5 000 ubicaciones por generación** (`RackBlockPlan.MaxLocations`). Es el volumen que la rebanada 1
  ya probó para el visor (5 000 bins en una lectura), y una generación es una sola transacción con su auditoría. Extensiones:
  `locationCount` y `maxLocations`.

**Banderas y capacidad.** El contrato no trae `allowsStorage`/`allowsPicking`. Se derivan del `role` (se editan después una por una):
bins `Picking` → almacena y pickea; `Packing` → ninguna (regla del dominio: una estación de empaque nunca lleva banderas); cualquier otro
rol → almacena sin picking (el mismo mapeo «`allows_picking` es picking, `allows_storage` sin picking es reserva» de la asignación). `Aisle`,
`Rack` y `Level` llevan el mismo `role` sin banderas. `capacity` (`maxWeightKg`, `maxVolumeM3`, `maxUnits`) y `storageClasses` van sólo a
los bins; `putawayPriority = 0`. Un rol de sistema lo rechaza el dominio (`wms.location.role_not_allowed`).

**Comprobación** (`RackBlockPlan.Check(warehouse, layout)` → lista de conflictos, la misma para la vista previa y la generación), en
este orden: `wms.layout.too_many_locations` → `wms.layout.out_of_building` (por rack; sin plano también) → `wms.layout.overlap` (contra
los elementos del plano y entre racks del propio bloque) → `wms.location.code_invalid` → `wms.location.code_taken` (contra los códigos de
la bodega y dentro del bloque). Con `too_many_locations` no se arma el resto (no se calculan 50 000 códigos para una vista previa).

**Vista previa** (`PreviewRackBlockQuery`, `IQuery`, por `dispatcher.QueryAsync` aunque la ruta sea `POST`): autoriza (403 como arriba),
valida, carga bodega y plano **sin** candado ni transacción y responde `RackBlockPreviewDto { elements, locationCount, sampleCodes,
conflicts }`:

- `elements`: los `LayoutElementDto` que se crearían (sus `id` son de muestra: no se guardan).
- `sampleCodes`: los primeros 5 códigos de bin, en orden de generación.
- `conflicts`: `[{ code, elementId, elementName, locationCode }]` (`RackBlockConflictDto`), vacía si se puede generar. Un conflicto no es
  error: la vista previa responde 200 con él. Sí son error la validación (422 `validation.failed`) y una zona que no es una `Zone` de la
  bodega (422 `wms.location.parent_invalid`, del dominio).

**Generación** (`GenerateRackBlockCommand`, ruta IK con `.RequireIdempotencyKey()`, cuerpo `RackBlockRequest : IIdempotentRequest`):
autoriza → valida → transacción (`await using`) → candado `warehouse-layout:{id:N}` → carga bodega (`IWarehouseRepository.GetAsync`) y
plano → `Check`: el primer conflicto se lanza como su excepción de dominio (nada se escribe: criterio 3) → `Warehouse.AddLocation` por cada
nodo en orden padre→hijo (la regla de árbol y de código es del agregado, no se duplica) → `WarehouseLayout.AddRacks(drafts, now)`
(revalida geometría y sube versión) → auditoría `wms.layout.racks_generated` → `FlushAsync` → `LayoutDtoMapper` → `receipts.Record(dto)`
**antes** de `SaveChangesAsync` → 201 con el plano entero. La misma clave repite el recibo con 200 y no crea nada (criterio 2).

### 2.5 `DELETE …/layout/elements/{elementId}`

Autoriza (403) → transacción → candado `warehouse-layout:{id:N}` → plano y bodega. El elemento que no está en el plano de esta bodega
(o la bodega sin plano) responde **200 con el plano actual**, sin escribir ni auditar (borrar es idempotente; precedente:
`DELETE …/me/devices/{id}` responde igual si no existe). Si existe:

- Sus ubicaciones son el subárbol de `locationId` (nada si es nulo). Si alguna está atada a **otro** elemento: `wms.layout.element_in_use`.
- `ILayoutElementUsageProbe.IsInUseAsync(tenantId, locationIds)` (SQL por conjunto en Infrastructure, una ida): existencias (`on_hand` o
  `reserved` ≠ 0 en `stock_balances`), placas no `Closed` con `current_location_id` ahí, líneas de tareas no `Done`/`Cancelled` que las
  tengan de origen o destino, **o historia** (cualquier fila en las tablas de `WmsDbContext.LocationReferenceForeignKeys`: movimientos,
  ajustes, reservas, series, líneas de tarea, novedades). Si sí: `wms.layout.element_in_use` (ver «Desviaciones»).
- Si no: `Warehouse.RemoveLocation` + `IWarehouseRepository.RemoveLocation` de las hojas hacia la raíz (el agregado exige sin hijos y
  protege las de sistema con `wms.location.virtual_immutable`), `WarehouseLayout.RemoveElement` (sube versión), auditoría
  `wms.layout.element_deleted`, guardar. Responde 200 con el plano entero.

El pasillo que queda sin racks al borrar el último no se borra: no es la ubicación del elemento.

### 2.6 Auditoría

Atómica por `IWmsAuditRecorder` (misma transacción que el cambio), recurso nuevo `WmsAuditActions.Resources.WarehouseLayout =
"wms.warehouse_layout"` con id = la bodega. Una fila por escritura efectiva (no una por ubicación: una generación puede crear 5 000):

| Acción | `changedFields` |
| --- | --- |
| `wms.layout.updated` | `building` y `elements` sólo si cambiaron (texto legible, como `Describe` del horario) |
| `wms.layout.racks_generated` | `zoneId`, `aisleId`, `aisleCode`, `rackElementIds`, `locationCount`, `firstCode`, `lastCode` |
| `wms.layout.element_deleted` | `elementId`, `kind`, `name`, `locationId`, `deletedLocationCount` |

No hay outbox: nadie consume estos cambios todavía (lo en vivo es la rebanada 4).

### 2.7 Concurrencia y traducción de errores de base

El candado serializa las tres escrituras por bodega. Últimas redes en `WmsUnitOfWork` (Infrastructure, por **nombre**):
`PK_warehouse_layouts` (dos `PUT` con `version = 0` a la vez) → 412 `concurrency.conflict`, como `SettingsPrimaryKey`;
`IX_layout_elements_location` → 412 `concurrency.conflict` (sólo llega si algo escribió por fuera del candado). `IX_locations_warehouse_code`
ya se traduce a `wms.location.code_taken`, y las FKs de historia a `wms.location.has_stock` (carrera entre la sonda y el borrado).

### 2.8 Alternativas descartadas

- **Camino corto: generar llamando N veces al handler de `POST …/locations`** (o reusar `CreateLocationHandler` en un bucle con su
  `SaveChanges`): deja el árbol a medias si falla a mitad (rompe el criterio 3), multiplica auditorías y transacciones. No.
- **Geometría como columnas de `Location`**: la rebanada 1 ya eligió tabla propia y `Location` no cambia por contrato. No.
- **`If-Match` para la versión**: WMS lleva `version` en el cuerpo (`WmsVersions.Ensure`). No.
- **Pivote en el centro del elemento**: el visor ya dibuja con la esquina mínima de la huella girada; cambiarlo descuadra lo ya
  dibujado. No.
- **Comprobar cruces en Application o en SQL**: es regla del agregado del plano; va en dominio, pura y probada sin base. No.
- **Una auditoría por ubicación creada**: 5 000 filas por generación sin información nueva (los ids salen del árbol). No.
- **Vista previa que lanza 422 ante un conflicto**: la pantalla la pide mientras el usuario mueve parámetros y necesita ver todos los
  conflictos a la vez; por eso viajan en `conflicts` con 200. No.

## 3. Código a imitar

| Pieza nueva | Imita |
| --- | --- |
| `PUT …/layout` (handler, versión, candado, sin cambios = sin auditoría) | `src/Modules/Wms/Modules.Wms.Application/Shifts/WarehouseShiftSchedules.cs` (`ReplaceWarehouseShiftsHandler`, `ReplaceWarehouseShiftsValidator`) |
| `WarehouseLayout.Replace` / `AddRacks` / `RemoveElement` | `src/Modules/Wms/Modules.Wms.Domain/Shifts/WarehouseShiftSchedule.cs` |
| `IWarehouseLayoutRepository` y su implementación | `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WarehouseShiftScheduleRepository.cs` |
| Generación IK (transacción, recibo antes de guardar) | `src/Modules/Wms/Modules.Wms.Application/Outbound/ReleaseOutboundOrder.cs` |
| Ruta IK y rutas del plano | `src/Modules/Wms/Modules.Wms.Api/TaskEndpoints.cs` (`.RequireIdempotencyKey()`), `src/Modules/Wms/Modules.Wms.Api/LayoutEndpoints.cs` |
| Alta de cada nodo y validador de ubicación | `src/Modules/Wms/Modules.Wms.Application/Warehousing/CreateLocation.cs`, `src/Modules/Wms/Modules.Wms.Application/Warehousing/LocationRules.cs` |
| Borrado de ubicaciones | `src/Modules/Wms/Modules.Wms.Application/Warehousing/DeleteLocation.cs` |
| `ILayoutElementUsageProbe` | `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/StockProbes.cs` (`LocationStockProbe`) |
| Excepciones con extensiones | `src/Modules/Wms/Modules.Wms.Domain/Inventory/HandlingUnitSplitLocationException.cs` |
| 403 de bodega ajena y `LayoutDto` | `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/LayoutQueries.cs` (`GetWarehouseLayoutHandler`), `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WarehouseLayoutReadStore.cs` |
| Traducción por nombre de índice | `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WmsUnitOfWork.cs` (catch de `SettingsPrimaryKey`) |
| Registro de handlers | `src/Bootstrapper/QepServiceCollectionExtensions.cs` (bloque «Spec 2026-12-06 (plano de la bodega para el visor)») |
| Pruebas unitarias puras | `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/LayoutBinProjectorTests.cs`, `tests/Modules/Wms/Modules.Wms.UnitTests/Shifts/WarehouseShiftScheduleTests.cs` |
| Pruebas de integración | `tests/Modules/Wms/Modules.Wms.IntegrationTests/WarehouseLayoutApiTests.cs`, `tests/Modules/Wms/Modules.Wms.IntegrationTests/Shifts/ShiftScheduleApiTests.cs` (`CountAuditEntriesAsync`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend:
  - **BFF**: las tres escrituras responden el plano entero y la vista previa trae `conflicts` completos; el motivo se escribe en el DTO.
  - **Doble capa de tenant, 403 nunca 404**: la ruta lleva `{tenantId:guid}` y `RequireAuthorization(WmsPermissions.WarehouseManage)`, y
    el handler revalida con `WmsAuthorization.EnsureAsync` y `WmsWarehouseFilter.EnsureOwnedAsync`. Todo método de repositorio recibe
    `tenantId`.
  - **Política del permiso**: `wms.warehouse.manage` ya tiene constante en `WmsPermissions` y política en `AddAuthorization`
    (`QepServiceCollectionExtensions`); no hay permiso nuevo. Si alguno faltara, el síntoma sería 500, no 403.
  - **Validador FluentValidation** para cada comando con texto libre o números (`name`, `kind`, `aisleCode`, `role`, `storageClasses`,
    `codePattern`, medidas), aunque el dominio valide: el dominio da el código, el validador el campo (mapa `errors`).
  - **Mapeo de errores central** en `src/Api/ApiExceptionHandler.cs`: ningún handler arma un status. Los errores nuevos son
    `WmsDomainException`/`DomainException` (422) con `IHasProblemExtensions`.
  - **Traducir errores de base va en Infrastructure** (`WmsUnitOfWork`), por **nombre de índice/PK**, no por `SqlState`;
    `Modules.Wms.Application` no referencia EF ni Npgsql (lo vigila `WmsLayerTests`). Las FKs `RESTRICT` responden `23001`: se reconocen
    con `ForeignKeyViolation.Is`, que acepta las dos.
  - **Auditoría y outbox en la misma transacción**: auditoría atómica por `IWmsAuditRecorder` antes de `SaveChangesAsync`; las pruebas
    verifican la fila de auditoría, no sólo el status.
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (lo que este spec fija está aquí con su motivo); el `Up` de una
  migración nunca borra datos (esta rebanada no trae migración; si apareciera, sólo aditiva y avisada al owner antes del merge); commits
  con `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Gotchas: editar los `.cs` con la herramienta de edición (nunca `Set-Content` de PowerShell 5.1, deja mojibake);
  `dotnet build | tail` esconde el exit code; `Api.exe` o el debugger bloquean el build; el subagente en un worktree usa rutas absolutas
  del worktree y `Set-Location` en cada llamada de PowerShell.
- `CLAUDE.md` § Verificación: el implementador corre build, unitarias e integración **filtrada por nombre**; nunca el gate.
- `.claude/rules/wms.md`:
  - «Las rutas IK y SK devuelven la respuesta guardada con 200»: `receipts.Record` **antes** de `SaveChangesAsync`; `request_hash` sale
    del DTO enlazado (el `RackBlockRequest`).
  - «Los handlers que escriben al ledger abren la transacción con `await using`»: la generación también, para que el filtro IK relea el
    recibo sobre una transacción deshecha.
  - La concurrencia va con `version` en el cuerpo y `WmsVersions.Ensure`, no con `If-Match`.
  - `HANDLING` (`EN-MANO`), la zona y el muelle de recepción y las virtuales se protegen por identidad en `Warehouse.RemoveLocation`: el
    borrado de un elemento no los esquiva.
  - Una ubicación con historia no se borra (FKs `RESTRICT` del ledger, `LocationReferenceForeignKeys`).
- `.claude/rules/sql-entre-modulos.md`: no aplica: la sonda lee sólo tablas del esquema `wms` desde `Modules.Wms.Infrastructure`; no hay
  adaptador de Bootstrapper ni tabla de otro módulo. Igual, la sonda lee columnas por nombre (`on_hand`, `reserved`,
  `current_location_id`, `from_location_id`, `to_location_id`): cada una se ejerce en una prueba de integración.
- `<Modulo>LayerTests`: no aplica crear uno (el módulo `Wms` ya tiene `tests/ArchitectureTests/ArchitectureTests/WmsLayerTests.cs`);
  tiene que seguir verde.

## 5. Archivos

**Dominio** (`src/Modules/Wms/Modules.Wms.Domain/`)

- `WmsErrorCodes.cs` (modificar): `LayoutOutOfBuilding`, `LayoutOverlap`, `LayoutElementInUse`, `LayoutTooManyLocations`.
- `Warehousing/LayoutGeometry.cs` (crear): esquinas con el pivote de §2.2, `FitsIn`, `Overlaps` (SAT con tolerancia) y qué tipos chocan.
- `Warehousing/LayoutExceptions.cs` (crear): `LayoutOutOfBuildingException`, `LayoutOverlapException`, `LayoutElementInUseException`,
  `LayoutTooManyLocationsException`, con sus extensiones.
- `Warehousing/WarehouseLayout.cs` (modificar): `LayoutElementDraft`, `WarehouseLayout.Replace`, `AddRacks`, `RemoveElement`;
  `LayoutElement.Create` y `Apply` (geometría, nombre, ubicación).
- `Warehousing/RackBlock.cs` (crear): `RackBlockSpec`, `RackBlockPlan` (códigos, nodos, geometría, `LocationCount`, `MaxLocations = 5000`,
  `Check`) y `RackBlockCodePattern` (tokens y relleno).

**Aplicación** (`src/Modules/Wms/Modules.Wms.Application/`)

- `WmsPorts.cs` (modificar): `Resources.WarehouseLayout`, `LayoutUpdated`, `LayoutRacksGenerated`, `LayoutElementDeleted`.
- `Warehousing/Layout/LayoutWritePorts.cs` (crear): `IWarehouseLayoutRepository` (`FindForUpdateAsync`, `Add`) e
  `ILayoutElementUsageProbe` (`IsInUseAsync`).
- `Warehousing/Layout/LayoutWriteDtos.cs` (crear): `ReplaceLayoutRequest`, `LayoutBuildingRequest`, `LayoutElementRequest`,
  `RackBlockRequest : IIdempotentRequest` (con `RackBlockOriginRequest` y `RackBlockCapacityRequest`), `RackBlockPreviewDto`,
  `RackBlockConflictDto`, con el motivo BFF en el comentario.
- `Warehousing/Layout/LayoutDtoMapper.cs` (crear): `WarehouseLayout` → `LayoutDto`, igual al de `WarehouseLayoutReadStore`.
- `Warehousing/Layout/ReplaceWarehouseLayout.cs` (crear): comando, validador y handler del `PUT`.
- `Warehousing/Layout/RackBlockHandlers.cs` (crear): `PreviewRackBlockQuery` y `GenerateRackBlockCommand`, sus validadores (mismas reglas
  con `Include`) y handlers.
- `Warehousing/Layout/DeleteLayoutElement.cs` (crear): comando y handler del `DELETE`.

**Infraestructura** (`src/Modules/Wms/Modules.Wms.Infrastructure/`)

- `Persistence/WarehouseLayoutRepository.cs` (crear): EF, `Include(Elements)`, rastreado, por `tenantId` y `warehouseId`.
- `Persistence/LayoutElementUsageProbe.cs` (crear): un `SELECT EXISTS` por conjunto (`= ANY(@ids)`) sobre saldos, placas, tareas
  abiertas e historia.
- `Persistence/WarehouseLayoutModel.cs` (modificar): constante `LayoutPrimaryKey = "PK_warehouse_layouts"` (sin cambiar el modelo).
- `Persistence/WmsUnitOfWork.cs` (modificar): `PK_warehouse_layouts` e `IX_layout_elements_location` → 412 `concurrency.conflict`.
- `WmsInfrastructureExtensions.cs` (modificar): registra el repositorio y la sonda.

**API y composición**

- `src/Modules/Wms/Modules.Wms.Api/LayoutEndpoints.cs` (modificar): `PUT /`, `POST /racks/preview`, `POST /racks` (IK, 201),
  `DELETE /elements/{elementId:guid}`, todas con `WmsPermissions.WarehouseManage` y sus `Produces`.
- `src/Bootstrapper/QepServiceCollectionExtensions.cs` (modificar): los cuatro handlers (los validadores entran por
  `AddValidatorsFromAssemblyContaining`).

**Pruebas**

- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/LayoutGeometryTests.cs` (crear): pivote, dentro/fuera, cruces y tolerancia.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/RackBlockPlanTests.cs` (crear): códigos, relleno, conteo, tope, geometría y
  conflictos.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/WarehouseLayoutTests.cs` (crear): `Replace`, `AddRacks`, `RemoveElement` y versión.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/LayoutWriteValidatorTests.cs` (crear): claves del mapa `errors` de ambos
  validadores.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/WarehouseLayoutWriteApiTests.cs` (crear): las cuatro rutas por HTTP contra Postgres.

## 6. Pasos

Cada paso escribe primero la prueba (RED con su salida literal; si el fallo esperado es de compilación, basta la salida del build), luego
el cambio mínimo (GREEN) y un commit. La integración se corre filtrada por nombre.

1. **Geometría.** Prueba `LayoutGeometryTests`:
   `CornersPutTheMinimumOfTheTurnedFootprintAtXz` (con 0°, 90° y 30°, la mínima de las cuatro esquinas es `(x, z)`, y con 90° el largo corre
   hacia `+z`, el mismo caso que `studio-scene-model.test.ts`: `x 2, z 5, w 20, d 1.2`);
   `AnElementTouchingTheWallFitsAndOneMillimetreOutDoesNot`; `ATallerElementThanTheBuildingDoesNotFit`;
   `RacksSharingAnEdgeDoNotOverlap`; `TurnedRacksThatCrossOverlap` (uno a 45° que corta a otro a 0°) y
   `TurnedRacksWhoseBoundingBoxesMeetButNotTheirFootprintsDoNotOverlap` (prueba que es SAT y no caja alineada);
   `AZoneNeverCollidesWithARackButZonesCollideWithEachOther`. Cambio: `LayoutGeometry` y las excepciones.
2. **Plan del bloque.** Prueba `RackBlockPlanTests`: `TheDefaultPatternNamesAisleRacksLevelsAndBins` (`A01`, `A01-I01`, `A01-I01-N1`,
   `A01-I01-01-1-1`, y `D` con dos lados); `LevelsAndPositionsArePaddedToTheirWidestValue` (10 niveles → `01`…`10`, orden ordinal =
   numérico); `LocationCountCountsEveryRow` (`1 + racks + racks·levels + bins`); `MoreThanFiveThousandIsTooManyWithoutBuildingCodes`;
   `RacksAreLaidSideBySideAcrossTheAisleAndTurnWithTheBlock` (con 0° y 90°, la `x, z` de cada rack y que `origin` es la mínima del
   bloque); `ChecksInOrder` (too_many → out_of_building → overlap → code_invalid → code_taken, y el código repetido dentro del bloque);
   `AnUnknownTokenIsRejected`. Cambio: `RackBlock.cs`.
3. **Agregado del plano.** Prueba `WarehouseLayoutTests`: `ReplaceMovesAddsAndRemovesElementsAndBumpsTheVersion`;
   `ReplacingWithTheSameContentChangesNothing` (devuelve `false`, versión igual); `ReplaceRejectsAnElementOutOfTheBuilding` y
   `…Overlapping` (nombra el otro elemento en las extensiones); `ReplaceKeepsLevelsAndPositionsOfAGeneratedRack`;
   `AddRacksRejectsOneCrossingAnExistingRack`; `RemoveElementBumpsTheVersion`. Cambio: `WarehouseLayout`/`LayoutElement`.
4. **Validadores.** Prueba `LayoutWriteValidatorTests`: claves `Building.WidthM`, `elements[0].kind`, `elements[1].locationId` (repetido),
   `elements[0].rotationDeg` (fuera de `[0, 360)`), `Sides` (≠ 1, 2), `CodePattern`, `Role`, `StorageClasses[0]`, medidas ≤ 0 o que no
   caben en `numeric(9,3)`. Cambio: los dos validadores.
5. **`PUT …/layout` por HTTP** (integración, `WarehouseLayoutWriteApiTests`):
   `PuttingAFirstLayoutWithVersionZeroCreatesItAndGetReturnsTheSame`;
   `AStaleVersionIs412AndChangesNothing`; `AnElementOfAnotherWarehouseIsAValidationError` (`elements[0].id`);
   `ALocationOfAnotherWarehouseOrOfAnotherKindIsAValidationError`; `OutOfTheBuildingIs422WithTheElement`;
   `RepeatingTheSamePutKeepsTheVersionAndAuditsOnce` (`wms.layout.updated`, `CountAuditEntriesAsync`);
   `AForeignOrMissingWarehouseIs403` y `AReaderWithoutWarehouseManageIs403`. Cambio: puertos, repositorio, mapper, handler, ruta,
   registro y la traducción de `PK_warehouse_layouts`.
6. **Vista previa** (integración): `PreviewCountsTheLocationsAndWritesNothing` (criterio 1: `locationCount`, `sampleCodes`, `elements`, y
   la cuenta de `wms.locations`, de `wms.layout_elements`, la versión del plano y la auditoría siguen iguales);
   `PreviewReportsEveryConflictWith200` (cruce con un rack existente nombrándolo, código tomado, fuera del edificio);
   `PreviewOverTheCapReportsTooManyLocations`; `PreviewUnderAZoneOfAnotherKindIs422ParentInvalid`. Cambio: `PreviewRackBlockQuery` y su
   ruta.
7. **Generación** (integración): `GeneratingCreatesTheTreeAndItsRacksInOneCall` (árbol `Aisle` › `Rack` › `Level` › `Bin` bajo la zona,
   códigos y banderas por rol, capacidad en los bins, elementos con `levels`/`positions`, y `GET …/layout/bins` devuelve cada bin con su
   `elementId`, `level` y `position`); `TheSameIdempotencyKeyCreatesOnce` (criterio 2: dos llamadas, la segunda 200 con el mismo cuerpo y
   el mismo número de ubicaciones); `ARackBlockCrossingAnotherRackIs422OverlapAndLeavesNothing` (criterio 3: ninguna ubicación ni elemento
   nuevo, versión igual, sin auditoría); `ATakenCodeIs422CodeTakenAndLeavesNothing`; `OverTheCapIs422TooManyLocations`;
   `WithoutALayoutIs422OutOfBuilding`; `GeneratingAuditsOnce` (criterio 6, `wms.layout.racks_generated`);
   `GeneratingExactlyTheCapFinishesInTenSeconds` (5 000 ubicaciones, el tope justo). Cambio: `GenerateRackBlockCommand`, ruta IK.
8. **Mover no cambia ubicaciones** (integración): `MovingAGeneratedRackWithPutKeepsItsLocationCodesAndIds` (criterio 5: genera, mueve y gira
   el rack con `PUT`, y `GET …/locations` devuelve los mismos ids y códigos). Sin cambio de código esperado: si falla, el `PUT` está
   tocando `Location`.
9. **Borrar un elemento** (integración): `DeletingAnUnusedRackRemovesItAndItsLocations` (el rack, sus niveles y bins; el pasillo queda;
   versión +1; auditoría `wms.layout.element_deleted`); `AnElementWithStockIsNotDeleted` (criterio 4: saldo sembrado con
   `WmsLedgerSeeding` → 422 `wms.layout.element_in_use`, nada borrado); `…WithAnOpenHandlingUnit…`, `…WithAnOpenTask…` y
   `…WithMovementHistory…` (misma respuesta); `AZoneWhoseSubtreeHoldsAnotherElementIsInUse`; `AnUnknownElementIs200WithTheLayout`;
   `DeletingAnElementWithoutLocationOnlyRemovesTheElement`. Cambio: sonda, `DeleteLayoutElement`, ruta.
10. **Redes de concurrencia.** Prueba unitaria o de integración que fuerce `PK_warehouse_layouts` (dos inserciones de la fila con
    versión 0) y verifique 412 `concurrency.conflict`, no 500. Cambio: catch en `WmsUnitOfWork`.
11. **Cierre del bloque**: build de la solución, `WmsLayerTests` verde, la clase `WarehouseLayoutWriteApiTests` completa una vez y la de la
    rebanada 1 (`WarehouseLayoutApiTests`) para comprobar que las lecturas no cambiaron.

Criterios cubiertos: 1 → paso 6; 2 → paso 7; 3 → paso 7; 4 → paso 9; 5 → paso 8; 6 → pasos 5, 7 y 9.

## 7. Atajos prohibidos

- Generar llamando en bucle a `CreateLocationHandler` o a la ruta de alta, o guardando por nodo: la generación es **una** transacción.
- Saltarse `Warehouse.AddLocation` / `RemoveLocation` con SQL a mano o con `DbSet` directo: las reglas del árbol, de código y de las
  ubicaciones de sistema son del agregado.
- Comprobar geometría en el endpoint, en el handler o en SQL, o duplicarla entre vista previa y generación: una sola `RackBlockPlan.Check`
  y un solo `LayoutGeometry`.
- Armar un status HTTP en un handler o un `catch` que devuelva `Results.Problem`: los errores van por excepciones y `ApiExceptionHandler`.
- Traducir `23505`/`23001` en Application o por `SqlState` sin nombre de índice.
- Responder 404 por una bodega ajena o inexistente.
- Escribir el recibo IK después de `SaveChangesAsync`, o abrir la transacción sin `await using`.
- `If-Match` en vez de `version` en el cuerpo.
- Que `PUT` cree, edite o borre ubicaciones.
- Probar sólo el status: cada escritura verifica también la base (filas, versión) y la auditoría.
- Migración con `DROP`, `DELETE` o cambio con pérdida en el `Up`; o una migración no avisada.
- Silenciar avisos del compilador, `catch` vacío, o valores fijos repetidos (el tope, la tolerancia y el patrón por defecto son
  constantes con nombre, en un solo lugar).

## 8. Lo que queda al criterio del implementador

- Nombres internos y reparto en archivos de Domain/Application, siempre que respeten las rutas de §5 y los nombres públicos (rutas,
  campos, códigos, acciones de auditoría).
- Cómo agrupar en `RackBlockPlan` los nodos que se crean (lista plana ordenada padre→hijo u objetos anidados).
- El texto legible de los `changedFields` de `wms.layout.updated`, mientras diga qué cambió.
- Si `Warehouse.AddLocation` resulta lento con 5 000 nodos (busca el código y el padre con `Any`/`FirstOrDefault`), puede agregar al
  agregado un alta por lote con **las mismas** reglas y un índice en memoria; la prueba de la generación de 5 000 ubicaciones lo dirá
  (umbral: menos de 10 s, como la lectura de la rebanada 1).
- El mensaje (`detail`) de cada error, en español colombiano y tuteando.
- La forma de sembrar placas, tareas y movimientos en las pruebas, con los ayudantes que ya existen (`WmsLedgerSeeding`,
  `WmsApiHarness`).

## Desviaciones del contrato aprobado

- **`wms.layout.element_in_use` también cuando una ubicación del elemento tiene historia sin existencias.** El contrato dice «sólo si
  ninguna tiene existencias, placas ni tareas abiertas». El código no deja borrar una ubicación con movimientos, ajustes, reservas, series,
  líneas de tarea o novedades aunque hoy esté vacía: el ledger es inmutable y esas FKs son `RESTRICT` (`LocationReferenceForeignKeys`;
  `WmsUnitOfWork` hoy lo traduce a `wms.location.has_stock`). Sin ampliar la condición, ese borrado respondería
  `wms.location.has_stock`, un código que la pantalla del plano no espera. Se responde `wms.layout.element_in_use`, el mismo código, con
  una condición más amplia. No cambia rutas, campos ni códigos.
