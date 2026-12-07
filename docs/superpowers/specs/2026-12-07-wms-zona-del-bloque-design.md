# WMS plano: el generador de estanterías puede crear la zona del bloque en la misma transacción

Tarjeta `[backend]` de Lulo CRM: <https://trello.com/c/4J63FNB5>. Rama `feature/wms-zona-del-bloque`, desde `develop` `0caa89097`. Viene de
la tarjeta `[frontend]` <https://trello.com/c/hbVoHWE7>. Se apoya en el generador de estanterías del spec
`2026-12-06-wms-plano-bodega-design.md` (§2.4), ya mergeado.

## 1. Qué y por qué

Pedido literal de la tarjeta:

> La maqueta de Warehouse Studio crea la zona junto con el bloque de estanterías («Crear la zona del bloque»). Hoy el generador exige una
> zona del WMS existente, así que la pantalla sólo puede ofrecer elegir entre las existentes (decisión D1, aprobada por el owner el
> 2026-12-07). Viene de https://trello.com/c/hbVoHWE7.
>
> Hoy: RackBlockHandlers.cs:28 exige ZoneId no vacío y RackBlock.cs:264 exige que sea una ubicación Zone de la bodega. PUT …/layout no crea
> ubicaciones.
>
> Contrato (base /api/v1/tenants/{tenantId}/wms, permiso wms.warehouse.manage):
> - Mismas rutas: POST /warehouses/{warehouseId}/layout/racks/preview y POST …/layout/racks.
> - Campo nuevo opcional newZone: { code }, excluyente con zoneId (exactamente uno de los dos).
> - Generar crea en la misma transacción la ubicación Zone, su árbol y su geometría de zona alrededor del bloque. La vista previa no escribe
>   y cuenta la zona en locationCount.
> - Errores: código de zona repetido responde wms.location.code_taken (en la vista previa, como conflicts); los dos campos o ninguno, 422
>   validation.failed.
> - Lo que no cambia: una petición con zoneId se comporta igual que hoy.
>
> Decidido: el rol de la zona nueva es el role del bloque, y su rectángulo es la envolvente del bloque. Decisiones pendientes del owner:
> ninguna.

**Criterios de aceptación** (derivados del contrato, sin comportamiento nuevo):

1. `POST …/layout/racks` con `newZone: { code }` y sin `zoneId` crea, en **una** transacción, una ubicación `Zone` en la raíz con ese código
   (normalizado) y el `role` del bloque, el árbol `Aisle` › `Rack` › `Level` › `Bin` colgando de ella, y un elemento `Zone` del plano atado
   a esa ubicación cuyo rectángulo es la envolvente del bloque. Responde 201 con el plano entero, como hoy.
2. `POST …/layout/racks/preview` con `newZone` no escribe nada y su `locationCount` es el de hoy **más uno** (la zona).
3. Un `newZone.code` que ya existe en la bodega (o que se repite dentro del bloque) responde 422 `wms.location.code_taken` al generar, sin
   dejar nada a medias; en la vista previa viaja como conflicto `wms.location.code_taken` con `locationCode` = el código, con 200.
4. `zoneId` y `newZone` juntos, o ninguno de los dos, responden 422 `validation.failed` con el mapa `errors`.
5. Una petición con `zoneId` (sin `newZone`) se comporta igual que hoy: mismas respuestas, mismo `locationCount`, misma auditoría y el
   mismo `request_hash` de idempotencia que antes del cambio.
6. La misma `Idempotency-Key` con `newZone` crea la zona una sola vez (la segunda llamada es 200 con el mismo cuerpo).

Consecuencias de reglas que ya existen (se prueban, no son contrato nuevo): el elemento de la zona nueva pasa por la misma geometría del
spec 2026-12-06 §2.2, así que fuera del edificio es `wms.layout.out_of_building` y cruzarse con **otra zona** del plano es
`wms.layout.overlap` (`Zone`–`Zone` se cruzan; `Zone`–`Rack` no); un código de zona fuera de `[A-Z0-9._-]` es `wms.location.code_invalid`
como el del pasillo.

Prototipo: https://claude.ai/artifact/BSN4bBjiApWK7RPz9cRRMT

Necesidad: https://trello.com/c/hBOTq8Oo

## 2. Diseño

Todo vive en el módulo `Wms`, área `Warehousing`, en las mismas piezas del generador. No hay ruta, puerto, tabla, permiso ni capa nueva.

### 2.1 Contrato del cuerpo (`Application`, `LayoutWriteDtos.cs`)

- `RackBlockRequest.ZoneId` pasa de `Guid` a `Guid?`. Con valor serializa igual (`"zoneId":"…"`).
- Parámetro nuevo **al final** del record: `RackBlockNewZoneRequest? NewZone = null`, con
  `[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]`. Record nuevo `RackBlockNewZoneRequest(string? Code)`.
- **Por qué el `JsonIgnore`** (motivo escrito en el DTO): `request_hash` es el SHA-256 del DTO enlazado serializado con
  `JsonSerializerOptions.Web` (`RequestHasher`, regla «Las rutas IK y SK…» de `wms.md`), que escribe los nulos. Sin el atributo, un
  `"newZone":null` nuevo cambiaría el hash de toda petición con `zoneId` y un reintento hecho a caballo del despliegue chocaría con su propio
  recibo: rompería el criterio 5. Precedente del atributo en el repo: `Modules.Catalog.Application/CatalogDtos.cs:169`.
- El comentario del DTO dice además que `zoneId` y `newZone` son excluyentes y que la zona nueva toma el `role` del bloque.

### 2.2 Validador (`Application`, `RackBlockRequestValidator`, el mismo de vista previa y generación)

Reemplaza `RuleFor(request => request.ZoneId).NotEmpty()` por:

| Caso | Clave de `errors` | Mensaje (tuteo) |
| --- | --- | --- |
| Ni `zoneId` ni `newZone` | `ZoneId` | «Elige una zona existente o escribe el código de una nueva.» |
| `zoneId` = `Guid.Empty` | `ZoneId` | (el de `NotEmpty`, como hoy) |
| `zoneId` y `newZone` a la vez | `NewZone` | «Elige una zona existente o crea una nueva, no las dos.» |
| `newZone.code` vacío o de más de `LocationCodes.MaxLength` (32) | `NewZone.Code` | como el de `AisleCode` |

`ZoneId` conserva la clave de hoy para «falta la zona». El formato del código (`[A-Z0-9._-]`) **no** es del validador: es el conflicto
`wms.location.code_invalid` del plan, igual que `AisleCode`.

### 2.3 Plan puro (`Domain`, `RackBlock.cs`)

- `RackBlockSpec`: `ZoneId` pasa a `LocationId?` y se agrega `string? NewZoneCode = null` al final (las llamadas existentes compilan igual).
  `RackBlockPlan.Create` lanza `ArgumentException` si vienen los dos o ninguno: red del dominio, el validador ya da el campo.
- `RackBlockPlan.Count(spec)` suma 1 si `NewZoneCode` no es nulo. El tope `MaxLocations` (5 000) se aplica a ese total: es el mismo
  `locationCount` que la respuesta informa.
- `Build`: con zona nueva, el **primer** nodo es la zona: `Kind = Zone`, `ParentId = null` (una `Zone` en la raíz es lo que acepta
  `Warehouse.ValidateParent`), `Role = spec.Role`, sin banderas, `LocationCapacity.None`, sin clases (como `Aisle`/`Rack`/`Level` hoy). El
  pasillo cuelga de ella. El código se normaliza con el mismo `Normalize` (inválido → `CodeIsValid = false`, conflicto, no error).
- Propiedades nuevas: `CreatesZone` (bool), `ZoneId` (la existente o la del nodo nuevo) y `ZoneElement` (`LayoutElementDraft?`, nulo sin zona
  nueva). `AisleId` deja de ser `Nodes[0]`: es el nodo `Aisle`.
- **La envolvente** (`ZoneElement`): `Kind = Zone`, `LocationId` = el nodo zona, `Name` = el código normalizado de la zona (como el `Name` de
  un rack es su código), `X = OriginX`, `Z = OriginZ`, `WidthM = RacksPerSide · BaysPerRack · BayWidthM`, `DepthM = DepthM` con un lado o
  `2 · DepthM + AisleWidthM` con dos, `HeightM = Levels · LevelHeightM` (la altura del bloque), `RotationDeg` = la del bloque; medidas con
  `LayoutGeometry.RoundMeters`/`RoundDegrees`. Es exactamente la huella del bloque que `BlockGeometry` ya calcula: `origin` es la esquina
  mínima de la huella **del bloque** girado (spec 2026-12-06 §2.4), que es el pivote de un elemento, así que la zona no necesita conversión.
- `EnsureCreatableIn(warehouse)`: con `ZoneId` hace la comprobación de hoy (`wms.location.parent_invalid`); con zona nueva no busca zona.
  Rol de sistema y capacidad negativa, igual que hoy.
- `Check(...)`: mismo orden de hoy. `out_of_building` y `overlap` evalúan **primero** el elemento de la zona y después las estanterías (el
  conflicto de la zona lleva `ElementId`/`ElementName` de la zona); la zona no se compara con las estanterías del bloque (`Collides` ya dice
  que no chocan). Sin plano, el único `out_of_building` sigue nombrando **el pasillo**, como hoy (no `Nodes[0]`). `code_invalid` y
  `code_taken` recorren todos los nodos, zona incluida: un código de zona tomado en la bodega o igual al del pasillo sale como
  `wms.location.code_taken` con `LocationCode` = ese código.

### 2.4 Agregado del plano (`Domain`, `WarehouseLayout.cs`)

Sobrecarga `AddRacks(IReadOnlyList<LayoutElementDraft> racks, LayoutElementDraft? zone, DateTimeOffset now)`; la de hoy llama a esta con
`zone: null`. Si viene `zone`, tiene que ser `Kind = Zone` (si no, `ArgumentException`) y con id que no esté en el plano. Valida la geometría
de `[zone, ..racks]` con el mismo `EnsureValid` contra `Placed()`, agrega los dos y sube la versión **una** vez. No toca `Location`.

### 2.5 Handlers (`Application`, `RackBlockHandlers.cs`)

- `RackBlockSpecs.From`: `ZoneId` → `request.ZoneId is { } id ? new LocationId(id) : null`; `NewZoneCode` → `request.NewZone?.Code`.
- **Vista previa**: sin cambios de flujo. `elements` = el elemento de la zona (si hay) **primero** y luego las estanterías: el spec 2026-12-06
  define `elements` como «los `LayoutElementDto` que se crearían», y la zona se crea. `locationCount` ya trae el +1 del plan.
- **Generación**: mismo flujo y mismo candado `warehouse-layout:{id:N}`. El bucle de `Warehouse.AddLocation` no cambia (la zona es el primer
  nodo, con padre nulo). Después del `FlushAsync`, `plane.AddRacks(plan.Elements, plan.ZoneElement, now)`. Auditoría **una** fila
  `wms.layout.racks_generated`: `zoneId` = `plan.ZoneId` (la nueva si se creó) y, **sólo** si se creó, `zoneCode` y `zoneElementId`. Con
  `zoneId` el diccionario queda idéntico al de hoy (criterio 5).

### 2.6 Idempotencia, concurrencia, errores de base y migración

- **Idempotencia**: misma ruta IK, recibo antes de `SaveChangesAsync`, sin cambios. El hash de una petición con `zoneId` no cambia (§2.1); una
  con `newZone` incluye el código, así que la misma clave con otro código es la respuesta de hoy a un cuerpo distinto con la misma clave.
- **Concurrencia**: el candado del plano serializa las generaciones; la segunda que pide el mismo código ve la zona en `warehouse.Locations` y
  responde `wms.location.code_taken` por el plan. Un `POST …/locations` simultáneo (que no toma ese candado) con el mismo código choca en
  `IX_locations_warehouse_code`, que `WmsUnitOfWork` ya traduce a `wms.location.code_taken` en `FlushAsync`/`SaveChangesAsync`
  (Infrastructure, por nombre de índice). La versión del plano sube una vez por generación, con o sin zona.
- **Migración: no hace falta.** La zona es una fila de `wms.locations` y su geometría una de `wms.layout_elements` (`kind = 'Zone'` ya está en
  `CK_layout_elements_kind`). Si `has-pending-model-changes` dijera otra cosa, el implementador para y avisa (regla dura: ningún `Up` borra
  datos y toda migración se informa al owner antes del merge).

### 2.7 Alternativas descartadas

- **Camino corto: que la pantalla cree la zona con `POST …/locations` y después genere con `zoneId`**: son dos transacciones; si la
  generación falla queda una zona huérfana, y el contrato pide «en la misma transacción». No.
- **Crear la zona en el handler con `Warehouse.AddLocation` fuera del plan**: la vista previa no la contaría ni comprobaría su código, y la
  comprobación dejaría de ser una sola para los dos caminos (spec 2026-12-06 §2.4). No.
- **Agregar la zona por `WarehouseLayout.Replace`**: reemplaza el plano entero y su versión; la generación sólo agrega. No.
- **`Guid.Empty` como «sin zona» en vez de `Guid?`**: un valor centinela que el cliente no manda; `null` es lo que llega al omitir el campo.
  No.
- **Dejar que `newZone: null` entre al hash**: rompe el reintento de una petición vieja con `zoneId` (§2.1). No.
- **Ruta nueva `POST …/layout/racks-with-zone`**: el contrato fija las mismas rutas. No.

## 3. Código a imitar

| Pieza | Imita |
| --- | --- |
| Nodo zona y envolvente en el plan | `src/Modules/Wms/Modules.Wms.Domain/Warehousing/RackBlock.cs` (`Build`, `NewNode`, `BlockGeometry`, el `LayoutElementDraft` de cada rack) |
| Sobrecarga de `AddRacks` con la zona | `src/Modules/Wms/Modules.Wms.Domain/Warehousing/WarehouseLayout.cs` (`AddRacks`, `EnsureValid`) |
| Reglas excluyentes con su clave en el validador | `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/RackBlockHandlers.cs` (`RackBlockRequestValidator`, `When(...)` del `Origin`) |
| `JsonIgnore(WhenWritingNull)` en un record de Application | `src/Modules/Catalog/Modules.Catalog.Application/CatalogDtos.cs` (línea 169) |
| Prueba del hash del cuerpo | `tests/Modules/Wms/Modules.Wms.UnitTests/Inventory/RequestHasherTests.cs` |
| Pruebas del plan | `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/RackBlockPlanTests.cs` |
| Pruebas del agregado | `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/WarehouseLayoutTests.cs` |
| Pruebas del validador | `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/LayoutWriteValidatorTests.cs` |
| Pruebas HTTP (vista previa, generación, idempotencia, «deja nada») | `tests/Modules/Wms/Modules.Wms.IntegrationTests/WarehouseLayoutWriteApiTests.cs` (`PreviewCountsTheLocationsAndWritesNothing`, `GeneratingCreatesTheTreeAndItsRacksInOneCall`, `TheSameIdempotencyKeyCreatesOnce`, `ATakenCodeIs422CodeTakenAndLeavesNothing`, `GeneratingAuditsOnce`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend:
  - **BFF**: la vista previa trae la zona en `elements` y en `locationCount` para que la pantalla no la sume ni la dibuje por su cuenta; el
    motivo del `JsonIgnore` y de la exclusión se escriben en el DTO.
  - **Doble capa de tenant, 403 nunca 404**: sin cambios (`WmsAuthorization.EnsureAsync` con `warehouseId`, bodega ajena → 403).
  - **Validador FluentValidation** para el texto libre nuevo (`newZone.code`), aunque el dominio valide el formato.
  - **Mapeo de errores central** (`src/Api/ApiExceptionHandler.cs`): ningún status armado en el handler.
  - **Traducir errores de base en Infrastructure, por nombre de índice**: `IX_locations_warehouse_code` ya está en `WmsUnitOfWork`; no se
    agrega traducción en Application.
  - **Auditoría en la misma transacción** (`IWmsAuditRecorder`), y la prueba la verifica, no sólo el status.
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (cada valor de la envolvente sale del contrato o del spec 2026-12-06);
  el `Up` nunca borra datos (no hay migración); commits con `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Gotchas: editar `.cs` con la herramienta de edición (nunca `Set-Content`/`Out-File`); `dotnet build | tail` esconde el exit
  code; rutas absolutas del worktree y `Set-Location` en cada llamada de PowerShell; `Api.exe` o el debugger bloquean el build.
- `CLAUDE.md` § Verificación: el implementador corre build, unitarias e integración **filtrada por nombre**; nunca el gate.
- `.claude/rules/wms.md`:
  - «Las rutas IK y SK devuelven la respuesta guardada con 200 … un campo nuevo en el DTO sí cambia el hash de un reintento viejo»: por eso
    el `JsonIgnore(WhenWritingNull)` de §2.1 y su prueba.
  - «Los handlers que escriben … abren la transacción con `await using`»: la generación ya lo hace; no se toca.
- `.claude/rules/sql-entre-modulos.md`: no aplica: no hay SQL a mano ni tablas de otro módulo.
- `tests/ArchitectureTests/ArchitectureTests/WmsLayerTests.cs`: sigue verde (no hay referencias nuevas; `System.Text.Json` es de la BCL).

## 5. Archivos

**Dominio** (`src/Modules/Wms/Modules.Wms.Domain/Warehousing/`)

- `RackBlock.cs` (modificar): `RackBlockSpec.ZoneId` nullable y `NewZoneCode`; `RackBlockPlan.Count` (+1), `Create` (exactamente uno),
  `Build` (nodo zona primero), `CreatesZone`, `ZoneId`, `ZoneElement` (envolvente), `AisleId` por tipo, `EnsureCreatableIn` y `Check` (zona
  primero en geometría, pasillo nombrado sin plano).
- `WarehouseLayout.cs` (modificar): sobrecarga `AddRacks(racks, zone, now)`.

**Aplicación** (`src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/`)

- `LayoutWriteDtos.cs` (modificar): `RackBlockRequest.ZoneId` como `Guid?`, `NewZone` con `JsonIgnore(WhenWritingNull)`, record
  `RackBlockNewZoneRequest(string? Code)`, comentarios BFF.
- `RackBlockHandlers.cs` (modificar): reglas del validador (§2.2), `RackBlockSpecs.From`, `elements` de la vista previa con la zona,
  `AddRacks` con la zona y auditoría con `zoneCode`/`zoneElementId`.

**Pruebas**

- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/RackBlockPlanTests.cs` (modificar): casos del plan con zona nueva.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/WarehouseLayoutTests.cs` (modificar): `AddRacks` con zona.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/LayoutWriteValidatorTests.cs` (modificar): claves `ZoneId`, `NewZone`, `NewZone.Code`.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Inventory/RequestHasherTests.cs` (modificar): el hash de una petición con `zoneId` no cambia.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/WarehouseLayoutWriteApiTests.cs` (modificar): el ayudante `Block` acepta `Guid? zoneId` y
  `string? newZoneCode` (sólo agrega `newZone` al diccionario si viene; sin `zoneId` no agrega la clave), y las pruebas HTTP de §6.

No cambian: `LayoutEndpoints.cs`, `QepServiceCollectionExtensions.cs`, `WmsUnitOfWork.cs`, el modelo EF ni las migraciones.

## 6. Pasos

Cada paso escribe primero la prueba (RED con su salida literal; si el fallo esperado es de compilación, basta la salida del build), luego el
cambio mínimo (GREEN) y un commit. Bloque único (las tareas encadenan los mismos archivos); la integración se corre filtrada por nombre.

1. **Plan con zona nueva** (unitarias, `RackBlockPlanTests`; ayudante `Spec(LocationId? zoneId, string? newZoneCode)` sobre el de hoy).
   Primero `ANewZoneHangsTheAisleAndIsCountedFirst`: con `newZoneCode: "zona-a"` y sin `zoneId`, `Nodes[0]` es `Kind Zone`, código `ZONA-A`,
   `ParentId` nulo, `Role Storage`, sin banderas ni capacidad; el `Aisle` tiene `ParentId = Nodes[0].Id`; `LocationCount` = 46 (45 + 1) y
   `Nodes.Count` = 46; `CreatesZone` verdadero y `plan.ZoneId == Nodes[0].Id`. Luego:
   - `TheNewZoneEnvelopsTheBlock` (teoría): el `Spec()` de hoy (2 lados, 2 racks, 2 módulos de 1 m, fondo 1, pasillo 3, 2 niveles de 1 m,
     origen 0,0) da `ZoneElement` `Kind Zone`, `LocationId = Nodes[0].Id`, `Name "ZONA-A"`, `X 0`, `Z 0`, `WidthM 4`, `DepthM 5`, `HeightM 2`,
     `RotationDeg 0`; con `Sides 1`, `DepthM 1`; con `RotationDeg 90` y origen (1, 2), `X 1`, `Z 2`, `RotationDeg 90`, y sus esquinas
     (`LayoutGeometry.Corners`) contienen las de cada estantería (`BoundsOf` de la zona encierra el de cada rack).
   - `WithAnExistingZoneNothingChanges`: con `zoneId` y sin código, `ZoneElement` nulo, `CreatesZone` falso, `Nodes[0]` es el `Aisle`
     colgado de `zoneId`, `LocationCount` 45 (amarra el criterio 5 en el dominio).
   - `AZoneChoiceNeedsExactlyOne`: los dos o ninguno → `ArgumentException` en `Create`.
   - `ANewZoneCodeThatIsTakenOrRepeatsTheAisleIsCodeTaken`: `existingCodes = ["ZONA-A"]` → conflicto `wms.location.code_taken` con
     `LocationCode "ZONA-A"`; con `newZoneCode "a01"` (igual al pasillo) → `code_taken` con `"A01"`.
   - `AnInvalidNewZoneCodeIsCodeInvalid`: `"zona a"` (espacio) → `wms.location.code_invalid`.
   - `ANewZoneCrossingAnotherZoneOverlapsButNotItsOwnRacks`: `placed` con una `Zone` existente en (1, 1, 2×2) → un `overlap` con
     `ElementId = ZoneElement.Id` y `OtherElementId` = la existente; sin esa zona, `Check` vacío (la zona no choca con sus racks).
   - `ANewZoneOutOfTheBuildingIsReportedBeforeItsRacks`: origen (8, 8) en el edificio de 10 × 10 → el primer `out_of_building` es el de la
     zona (`ElementName "ZONA-A"`).
   - `WithoutABuildingTheConflictStillNamesTheAisle`: `building: null` con zona nueva → un `out_of_building` con `ElementName "A01"`.
   - `TheCapCountsTheNewZone`: un bloque de exactamente 5 000 ubicaciones con `zoneId` (el de `ExactlyTheCapIsNotTooMany`) pasa a
     `too_many_locations` con `newZoneCode` (`LocationCount` 5 001).
   - `ANewZoneSkipsTheZoneLookup`: `EnsureCreatableIn` de una bodega sin zonas no lanza con `newZoneCode`; con un `zoneId` desconocido sigue
     lanzando `wms.location.parent_invalid` (el caso de `ABlockOnAZoneIsRequiredAndSystemRolesAreRejected`).
   Cambio: `RackBlock.cs` (§2.3). Las pruebas de hoy siguen verdes sin tocarlas.
2. **Agregado** (unitarias, `WarehouseLayoutTests`). Primero `AddRacksWithAZoneAddsBothAndBumpsOnce`: un plano en versión 1, `AddRacks(racks,
   zone, now)` deja la zona y las estanterías en `Elements` y versión 2. Luego `AddRacksRejectsAZoneCrossingAnotherZone`
   (`LayoutOverlapException` que nombra la existente, nada agregado, versión igual) y `AddRacksRejectsAZoneDraftOfAnotherKind`
   (`ArgumentException` con `Kind Rack` como zona). Cambio: sobrecarga de §2.4.
3. **Cuerpo y validador** (unitarias). Primero `RequestHasherTests.ARackBlockRequestWithAZoneIdHashesAsBefore`: un record local de prueba
   con la forma vieja (`Guid ZoneId` … `string? CodePattern`, mismos nombres) y un `RackBlockRequest` con los mismos valores y `NewZone` nulo dan
   el mismo `RequestHasher.Hash("POST", ruta, cuerpo)`; y con `NewZone = new("Z1")` el hash cambia. RED: no compila (`NewZone` no existe).
   Después en `LayoutWriteValidatorTests`: `ABlockNeedsAZoneOrANewZone` (ninguno → clave `ZoneId`; `Guid.Empty` → `ZoneId`),
   `ABlockCannotTakeBothZones` (→ `NewZone`), `ANewZoneCodeIsRequiredAndShort` (`""`, `"   "` y 33 caracteres → `NewZone.Code`), y que
   `newZone` sin `zoneId` es válido. Cambio: `LayoutWriteDtos.cs` (§2.1) y el validador (§2.2), con `RackBlockSpecs.From` (§2.5).
4. **Vista previa por HTTP** (integración, `WarehouseLayoutWriteApiTests`). Primero `PreviewWithANewZoneCountsItAndWritesNothing`: bodega sin
   la zona del bloque, `Block(zoneId: null, newZoneCode: "ZONA-N")` → 200, `locationCount` 66 (65 + 1), `elements` con un primer elemento
   `kind "Zone"`, `name "ZONA-N"`, `x 2`, `z 2`, `widthM 4`, `depthM 5`, `heightM 4.5`, `rotationDeg 0`, más las 4 estanterías; y la cuenta de
   `wms.locations`, de `wms.layout_elements`, la versión del plano y la auditoría siguen iguales (criterio 2). Luego:
   - `PreviewWithATakenNewZoneCodeReportsCodeTaken`: `newZoneCode "ZONA-A"` (la de `ArrangeBlockAsync`) → 200 con un conflicto
     `wms.location.code_taken`, `locationCode "ZONA-A"` (criterio 3).
   - `BothZonesOrNoneIs422` (preview **y** generación): `zoneId` + `newZone` → 422 `validation.failed` con `errors.NewZone`; ninguno → 422
     con `errors.ZoneId`; nada escrito (criterio 4).
   Cambio: `elements` de la vista previa con la zona (§2.5).
5. **Generación por HTTP** (integración). Primero `GeneratingWithANewZoneCreatesItsTreeAndGeometryInOneCall`: `Block(zoneId: null,
   newZoneCode: "ZONA-N", role: "Picking")` → 201; en `GET …/locations`, `ZONA-N` es `Zone`, sin padre, rol `Picking`, sin banderas; el
   `Aisle A01` cuelga de ella; filas nuevas en `wms.locations` = 66; en el plano, un elemento `Zone` con `locationId` = la zona y la envolvente
   del paso 4; la versión del plano sube **una** vez; **una** auditoría `wms.layout.racks_generated` con `zoneId` = la zona nueva, `zoneCode
   "ZONA-N"` y `zoneElementId` = el elemento (criterio 1). Luego:
   - `ATakenNewZoneCodeIs422CodeTakenAndLeavesNothing`: `newZoneCode "ZONA-A"` → 422 `wms.location.code_taken`; sin ubicaciones ni elementos
     nuevos, versión igual, sin auditoría (criterio 3).
   - `ANewZoneCrossingAnotherZoneIs422OverlapAndLeavesNothing`: el plano trae un elemento `Zone` de `ZONA-A` en (1, 1, 10 × 10) y el bloque con
     zona nueva en (2, 2) → 422 `wms.layout.overlap` que nombra «ZONA-A»; nada escrito.
   - `TheSameIdempotencyKeyWithANewZoneCreatesItOnce`: dos llamadas con la misma clave → 201 y 200 con el mismo cuerpo; una sola `ZONA-N` y
     66 filas nuevas (criterio 6).
   - `GeneratingWithAZoneIdAuditsAsBefore`: la generación de hoy con `zoneId` deja la auditoría con exactamente las claves `zoneId`,
     `aisleId`, `aisleCode`, `rackElementIds`, `locationCount`, `firstCode`, `lastCode` (sin `zoneCode` ni `zoneElementId`) (criterio 5).
   Cambio: `AddRacks` con la zona y la auditoría en `GenerateRackBlockHandler` (§2.5).
6. **Cierre del bloque**: build de la solución (sin pipe que esconda el exit code), `WmsLayerTests` verde, las clases unitarias tocadas
   completas y la clase `WarehouseLayoutWriteApiTests` completa **una** vez: sus pruebas de hoy con `zoneId`
   (`GeneratingCreatesTheTreeAndItsRacksInOneCall`, `TheSameIdempotencyKeyCreatesOnce`, `PreviewUnderAZoneOfAnotherKindOrWithBadDataIs422`,
   etc.) pasan sin cambiar sus aserciones: es la evidencia del criterio 5. Antes de la corrida larga, mirar que no haya otro `dotnet test` o
   `testhost` (`Get-Process testhost, dotnet -ErrorAction SilentlyContinue`).

Criterios cubiertos: 1 → paso 5; 2 → paso 4; 3 → pasos 1, 4 y 5; 4 → pasos 3 y 4; 5 → pasos 1, 3, 5 y 6; 6 → paso 5.

## 7. Atajos prohibidos

Además de la lista base (`qcode-dev-ai/docs/atajos.md`), en esta tarjeta:

- Crear la zona en el handler, fuera de `RackBlockPlan` (o con un `if` aparte en la vista previa): la comprobación es una sola para los dos
  caminos.
- Crear la zona con SQL o `DbSet` directo, o con otra transacción/`SaveChanges` antes del bloque: va por `Warehouse.AddLocation` en el mismo
  bucle y la misma transacción.
- Agregar el elemento de la zona con `WarehouseLayout.Replace` o por fuera del agregado, o subir la versión dos veces.
- Quitar el `JsonIgnore(WhenWritingNull)` de `NewZone`, o mover `NewZone` a otra posición que cambie el JSON de una petición con `zoneId`.
- Traducir `23505` de `IX_locations_warehouse_code` en Application, o capturar `code_taken` en el handler.
- Armar el 422 de «los dos o ninguno» a mano en el handler o en el endpoint: es el validador.
- Probar sólo el status: cada escritura verifica filas de `wms.locations`/`wms.layout_elements`, versión del plano y auditoría.
- Cambiar aserciones de las pruebas de hoy con `zoneId` para que pasen: si alguna falla, el cambio rompió el criterio 5.
- Una migración (no hace falta); si apareciera, para y avisa.

## 8. Lo que queda al criterio del implementador

- Nombres internos del plan (`CreatesZone`, `ZoneElement`) y cómo se arma la lista de elementos de la vista previa (propiedad del plan o en el
  handler), siempre que la zona vaya primero.
- Si el ayudante de nodos (`NewNode`) acepta un padre nulo o se agrega uno para la zona.
- El texto exacto (`detail` y mensajes del validador), en español colombiano y tuteando.
- Cómo arma en las pruebas el plano con una zona existente (con `PutAsync` y el ayudante `Element` de hoy).
