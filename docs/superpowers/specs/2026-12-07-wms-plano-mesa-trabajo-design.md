# WMS plano: elemento «Mesa de trabajo» (`Station`) dentro de su zona

Tarjeta `[backend]` de Lulo CRM: <https://trello.com/c/j1dovKOd>. Rama `feature/wms-plano-mesa-trabajo`, desde `develop` `3324a0883`. Viene
de la DA-2 de la tarjeta <https://trello.com/c/5B1HrS6m> (aprobada por el owner el 2026-12-07) y del spec del frontend
`qep-frontend` › `feature/wms-picking-equipment` › `docs/superpowers/specs/2026-12-07-wms-picking-equipment-design.md` (§1.2 y DA-2). Se apoya
en el plano del spec `2026-12-06-wms-plano-bodega-design.md` y en el precedente de `2026-12-07-wms-zona-del-bloque-design.md`.

## 1. Qué y por qué

Pedido literal de la tarjeta:

> Qué y por qué: La maqueta de Warehouse Studio deja poner una «Mesa de trabajo» (puesto de trabajo) en el plano, dentro de una zona. Hoy
> no se puede guardar. Viene de https://trello.com/c/5B1HrS6m (DA-2, aprobada por el owner el 2026-12-07). Necesidad:
> https://trello.com/c/hBOTq8Oo.
>
> Verificado (comprueba de nuevo): el plano sólo tiene Rack, Zone y Dock (WarehouseLayout.cs); un elemento sólo se ata a una ubicación de su
> mismo kind (ReplaceWarehouseLayout.cs, LocationKindOf); como Zone la mesa choca con la zona que la contiene (LayoutGeometry.Collides);
> Handling es un Bin del sistema, uno por bodega y no editable (Warehouse.InsertHandling).
>
> Contrato propuesto (base /api/v1/tenants/{tenantId}/wms, permiso wms.warehouse.manage; rutas de plano existentes):
> - GET/PUT /warehouses/{warehouseId}/layout y DELETE …/layout/elements/{elementId}, sin rutas nuevas.
> - Nuevo kind "Station" en elements, atado (locationId) a una ubicación no virtual con rol Packing, con widthM, depthM, heightM y
>   rotationDeg propios.
> - Cruces: Station choca con Rack, Dock y Station, no con Zone.
> - Errores: los del plano (wms.layout.overlap, wms.layout.out_of_building, wms.layout.element_in_use).
> - No cambia: Rack, Zone, Dock, el generador de estanterías ni los equipos de picking.
>
> Requisitos: sin entidad nueva: el puesto de trabajo sigue siendo una ubicación Packing. Hay que definir cómo nace esa ubicación al guardar
> una mesa nueva (recomendación: la crea el mismo PUT del plano, como hace el generador con la zona del bloque, spec
> docs/superpowers/specs/2026-12-07-wms-zona-del-bloque-design.md) y documentar el contrato final. «Uso de la mesa» (Empaque, Inspección,
> Etiquetado, Consolidación) no entra.
>
> Habilita: tarjeta [frontend] posterior. Decisiones pendientes del owner: ninguna.

Verificado de nuevo en `develop` `3324a0883`: los cuatro hechos del pedido son ciertos (`WarehouseLayout.cs:4-9`,
`ReplaceWarehouseLayout.cs:256-262`, `LayoutGeometry.cs:126-132`, `Warehouse.cs:427-438`). Además: `CK_layout_elements_kind` es
`kind IN ('Rack','Zone','Dock')` (migración `20261206202356_AddWarehouseLayout`, `WarehouseLayoutModel.cs:50`), la columna `kind` es
`varchar(8)` (cabe `Station`), y toda estación de empaque del repo es un `Bin` con rol `Packing` colgado de una `Zone`, sin banderas
(`LocationApiTests.cs:387`, `OutboundTestSupport.cs:135`, `PickTaskApiTests.cs:40`; regla «`Packing` nunca lleva banderas» de `wms.md`).

**Criterios de aceptación** (derivados del contrato propuesto; la tarjeta no los trae):

1. `PUT …/layout` acepta un elemento `kind: "Station"` atado por `locationId` a un `Bin` no virtual de la bodega con rol `Packing`; responde 200
   con el plano entero y `GET …/layout` devuelve el elemento con `kind "Station"`, su `locationId` y sus medidas y giro propios.
2. Una mesa nueva sin ubicación la crea el mismo `PUT` con `newLocation: { code, zoneId }`: en **una** transacción nace un `Bin` con rol
   `Packing`, sin banderas ni capacidad, colgado de esa zona, y el elemento queda atado a él. La versión del plano sube una vez y hay **una**
   auditoría `wms.layout.updated`, que nombra la ubicación creada.
3. `Station` choca con `Rack`, `Dock` y `Station` (`wms.layout.overlap`) y no con `Zone`; fuera del edificio es `wms.layout.out_of_building`.
4. Una ubicación que no sirve (otro tipo o rol, virtual, de otra bodega), una mesa nueva sin `locationId` ni `newLocation`, un `newLocation`
   en otro `kind` o junto con `locationId`, y un `zoneId` que no es una zona de la bodega responden 422 `validation.failed` con la clave del
   elemento; un código tomado responde 422 `wms.location.code_taken`. En todos los casos no queda nada escrito.
5. `DELETE …/layout/elements/{id}` de una mesa sin uso quita el elemento y su ubicación `Packing`; con existencias o historia en ella responde
   422 `wms.layout.element_in_use` y no toca nada.
6. Rack, Zone, Dock, el generador de estanterías y los equipos de picking no cambian: sus pruebas de hoy pasan sin tocar sus aserciones.

Prototipo: https://claude.ai/artifact/BSN4bBjiApWK7RPz9cRRMT

Necesidad: https://trello.com/c/hBOTq8Oo

## 2. Diseño

Todo vive en el módulo `Wms`, área `Warehousing`, en las piezas del plano que ya existen. No hay ruta, puerto, permiso, tabla ni capa
nueva; sí una migración aditiva (§2.5).

### 2.1 Dominio (`Modules.Wms.Domain/Warehousing`)

- `LayoutElementKind` suma `Station` **al final** (después de `Dock`). El comentario dice que es una mesa de trabajo atada a un `Bin`
  `Packing`.
- `LayoutGeometry.Collides` **no cambia de código**: su regla («`Zone` sólo choca con `Zone`; lo demás choca entre sí») ya da
  `Station`–`Rack`, `Station`–`Dock` y `Station`–`Station` sí, y `Station`–`Zone` no. Cambia sólo su comentario, y una prueba lo amarra.
- `WarehouseLayout` (`Create`, `Replace`, `ReleaseLocations`, `AddRacks`, `RemoveElement`) **no cambia**: valida por `Collides` y
  `FitsIn`, que ya cubren el tipo nuevo. Sigue sin tocar `Location`.

### 2.2 Contrato del cuerpo (`Application`, `LayoutWriteDtos.cs`)

- `LayoutElementRequest` suma **al final** `LayoutElementNewLocationRequest? NewLocation = null`. Record nuevo
  `LayoutElementNewLocationRequest(string? Code, Guid? ZoneId)`. El `PUT` no es IK (`LayoutEndpoints.cs:61`, sin `RequireIdempotencyKey`),
  así que no hace falta el `JsonIgnore` del precedente.
- Comentario BFF en el DTO: la mesa nueva crea su ubicación en el mismo `PUT` para que el editor no haga un `POST …/locations` antes y quede
  una ubicación huérfana si el plano falla; la respuesta trae el `locationId` nuevo en el elemento, y el editor lo manda en el siguiente
  `PUT`. Se corrige el comentario de `ReplaceLayoutRequest` («Nunca crea… ubicaciones») y los de `LayoutElementRequest` y
  `LayoutElementDto` (`Kind` suma `Station`).

**Contrato final** (base `/api/v1/tenants/{tenantId}/wms`, `wms.warehouse.manage`):

```
PUT /warehouses/{warehouseId}/layout
{ "version": 3, "building": {…}, "elements": [
  { "id": null, "kind": "Station", "locationId": null, "name": "Mesa 1",
    "x": 4, "z": 6, "widthM": 1.6, "depthM": 0.8, "heightM": 0.9, "rotationDeg": 0,
    "newLocation": { "code": "PACK-2", "zoneId": "<id de una Zone>" } },
  { "id": "<id>", "kind": "Station", "locationId": "<id de un Bin Packing>", "name": "Mesa 2", … } ] }
→ 200 LayoutDto  (el elemento nuevo trae "kind":"Station" y "locationId":"<id del Bin PACK-2>")
```

| Caso | Respuesta |
| --- | --- |
| `kind` desconocido | 422 `validation.failed`, `elements[i].kind` (lista los cuatro) |
| `Station` nueva (`id` nulo) sin `locationId` ni `newLocation` | 422 `validation.failed`, `elements[i].locationId` |
| `newLocation` en un `kind` distinto de `Station`, o junto con `locationId` | 422 `validation.failed`, `elements[i].newLocation` |
| `newLocation.code` vacío o de más de 32 | 422 `validation.failed`, `elements[i].newLocation.code` |
| `newLocation.zoneId` nulo o vacío | 422 `validation.failed`, `elements[i].newLocation.zoneId` |
| `newLocation.zoneId` que no es una `Zone` no virtual de esta bodega | 422 `validation.failed`, `elements[i].newLocation.zoneId` (handler) |
| `locationId` de una `Station` que no es un `Bin` no virtual `Packing` de esta bodega | 422 `validation.failed`, `elements[i].locationId` (handler) |
| Código tomado en la bodega o repetido en el mismo `PUT`; código fuera de `[A-Z0-9._-]` | 422 `wms.location.code_taken` / `wms.location.code_invalid` (dominio) |
| Cruce / fuera del edificio | 422 `wms.layout.overlap` / `wms.layout.out_of_building`, como hoy |
| `version` vieja | 412, como hoy (se compara antes de crear nada: repetir el mismo `PUT` con `newLocation` es 412, no `code_taken`) |
| `DELETE …/layout/elements/{id}` de una `Station` | igual que los demás: borra su `Bin` si no tiene uso; si no, 422 `wms.layout.element_in_use` |

Una `Station` existente sin ubicación (se la borraron por `DELETE …/locations`, la FK es `SET NULL`) se guarda igual: el editor puede seguir
guardando el plano y volver a atarla con `locationId` o `newLocation`.

### 2.3 Validador (`ReplaceWarehouseLayoutValidator`, mismo `Custom` por elemento)

Las cinco claves de §2.2 marcadas «validación» (sin «(handler)»), con mensajes en tuteo. El código se valida con la misma regla que
`LocationRules.MustBeALocationCode` (vacío, o más de `LocationCodes.MaxLength`); su formato lo da el dominio, como en `CreateLocation`. El
comentario de la clase suma las claves nuevas.

### 2.4 Handler (`ReplaceWarehouseLayoutHandler`)

Orden: permiso → bodega propia → validador → transacción y candado `warehouse-layout:{id:N}` → `WmsVersions.Ensure` → bodega (si algún
elemento trae `locationId` **o** `newLocation`) → `FindFailuresAsync` → **crear las ubicaciones** → `FlushAsync` → `ReleaseLocations`
/`Replace` (o `Create`) → auditoría → `SaveChangesAsync`.

- `LocationKindOf` se reemplaza por `private static bool Fits(LayoutElementKind kind, Location location)`: `Station` pide
  `Kind == Bin && Role == Packing`; los otros tres, el mismo `LocationKind` que hoy. Mensaje del 422: «La ubicación debe ser de esta bodega,
  no virtual, y la que pide el elemento: para una mesa de trabajo, un bin de empaque.»
- `FindFailuresAsync` suma: `newLocation.zoneId` tiene que ser una `Location` de la bodega, `Kind Zone` y no virtual.
- `private static Dictionary<int, LocationId> AddStationLocations(Warehouse warehouse, IReadOnlyList<LayoutElementRequest> requests,
  DateTimeOffset now)`: por cada elemento con `newLocation`, en orden, `warehouse.AddLocation(LocationId.New(), new(zoneId), code,
  LocationKind.Bin, LocationRole.Packing, allowsStorage: false, allowsPicking: false, LocationCapacity.None, putawayPriority: 0, [], now)`.
  Las reglas del código (formato, repetido) y del árbol (Bin bajo Zone) son del agregado: lanza y la transacción se deshace.
- `Draft(request, LocationId? created)` usa el id creado si lo hay. Después `FlushAsync` (la FK `FK_layout_elements_location` la creó la
  migración a mano y EF no sabe ordenar ubicación antes que elemento; mismo comentario que `GenerateRackBlockHandler`).
- Auditoría: la misma fila `wms.layout.updated`; **sólo** si se crearon ubicaciones, suma la clave `createdLocations` =
  `"PACK-2 (<id>); …"`. Sin mesas nuevas el diccionario es idéntico al de hoy.
- El comentario de la clase deja de decir «Nunca toca una ubicación»: crea, nunca edita ni borra.

### 2.5 Persistencia y migración (`Infrastructure`)

- `WarehouseLayoutModel`: `CK_layout_elements_kind` pasa a `kind IN ('Rack','Zone','Dock','Station')`.
- Migración nueva `AddLayoutStationKind` (generada con `dotnet ef`, sólo eso en el diff del modelo). **`Up`**: `DropCheckConstraint`
  `CK_layout_elements_kind` y `AddCheckConstraint` con los cuatro valores: ensancha la regla, **no borra ni cambia filas**. **`Down`**:
  `DELETE FROM wms.layout_elements WHERE kind = 'Station'` y vuelve a la regla de tres valores (el `Down` sí puede borrar, regla dura).
- Si `develop` trae otra migración de Wms antes del merge, se borra ésta y se genera encima.

### 2.6 Consumidores de `LayoutElementKind` (revisados; ninguno cambia de código)

| Consumidor | Con `Station` |
| --- | --- |
| `RackBlockPlan.Check` (`RackBlock.cs`) | compara el bloque con `Placed()` por `Collides`: un bloque encima de una mesa es conflicto `wms.layout.overlap`, en la vista previa y al generar. Es lo pedido («choca con Rack») |
| `LayoutBinProjector` (`/layout/bins`, ficha) | el `Bin` `Packing` es hoja y su elemento más cercano es la mesa: se dibuja con `elementId` = la mesa y cuenta en su zona |
| `RelocationGeometry` | la hoja `Packing` toma `CenterOf` de la mesa (no es `Rack`), es cómoda (un nivel) y pasa a ser el origen `Packing` de la reubicación |
| `LayoutRouteIndex` (diagnóstico, simulación) | el depósito es la primera ubicación `Packing` con parada: ahora el centro de la mesa; la mesa es su propio «pasillo» (`AisleKey` = el elemento) |
| `LayoutDtoMapper`, `LayoutElementDto.Kind` | viaja `"Station"` por nombre |
| `DeleteLayoutElementHandler` | subárbol del `locationId` = el `Bin`; `LayoutElementUsageProbe` mira saldos, placas, tareas, movimientos, series, reservas, ajustes y novedades: una mesa que recibió entregas queda en uso para siempre (ledger inmutable), como un rack con historia. Para sacarla del plano sin borrar la ubicación está el `PUT` sin ella |

**Riesgo de despliegue (se registra, no es decisión):** EF guarda `kind` como texto; un pod viejo que materialice un plano con una `Station`
lanza al convertir el enum (500 en `GET …/layout` y en lo que lee el plano) mientras dure el rolling deploy. Es el mismo riesgo que `wms.md`
acepta con los valores nuevos de `TaskEventKind`. Ninguna mesa existe hasta que el frontend la mande.

### 2.7 Desviaciones del contrato propuesto (DV)

- **DV-1. El `PUT …/layout` crea ubicaciones** (antes «nunca crea, edita ni borra ubicaciones»). Motivo: la tarjeta pide que la mesa nueva
  nazca con su ubicación y recomienda el mismo `PUT`; en dos peticiones quedaría una ubicación huérfana si el plano falla. Sigue sin editar ni
  borrar ubicaciones.
- **DV-2. Campo nuevo `elements[i].newLocation: { code, zoneId }`.** El contrato propuesto no decía cómo nace la ubicación; el código lo
  escribe el usuario (el nombre de la mesa es texto libre de 80 y no cabe en `[A-Z0-9._-]{1,32}`) y la zona es explícita: un `Bin` no puede
  ir en la raíz (`Warehouse.ValidateParent`) y deducir la zona por geometría adivinaría con mesas a caballo entre dos zonas o sobre una zona
  que no está dibujada. No se comprueba que la mesa quede dentro del dibujo de su zona: no hay código de error para eso y el contrato no lo pide.
- **DV-3. «Ubicación no virtual con rol `Packing`» se precisa a `Bin` no virtual con rol `Packing`.** Toda estación de empaque del repo es un
  `Bin`; un `Zone` `Packing` no es hoja del visor ni destino de `deliver` del mismo modo, y aceptarlo dejaría dos formas de mesa.
- **DV-4. Una `Station` nueva exige ubicación** (`locationId` o `newLocation`). El contrato dice «atado»; una existente que perdió su ubicación
  se sigue guardando (§2.2).
- **DV-5. Clave de auditoría `createdLocations`** en `wms.layout.updated`, sólo cuando el `PUT` crea ubicaciones (precedente: `zoneCode` del
  generador). No hay una fila `wms.location.created` aparte, como en el generador.
- **DV-6. Migración aditiva** `AddLayoutStationKind` (el contrato no la nombraba; la exige el `CHECK`).

### 2.8 Alternativas descartadas

- **Camino corto: la pantalla crea la ubicación con `POST …/locations` y después guarda el plano con `locationId`**: dos transacciones, una
  ubicación huérfana si el `PUT` falla, y la tarjeta recomienda lo contrario. No.
- **Mesa como `Zone` o `Dock`**: `Zone` choca con su zona y `Dock` exige un muelle y se pinta como tal (DA-2). No.
- **Atar la mesa a `HANDLING`**: es del sistema, una por bodega y no editable. No.
- **Ruta nueva `POST …/layout/stations`**: el contrato fija las rutas de hoy y partiría el reemplazo versionado del plano en dos escrituras. No.
- **Crear la ubicación dentro de `WarehouseLayout`**: el plano guarda `Guid` y no conoce `Warehouse`; las reglas del árbol y del código son
  de `Warehouse.AddLocation`. No.
- **Un `RackBlockPlan`-like (plan puro) para la mesa**: no hay vista previa que comparta la comprobación; un plan sería una capa sin segundo
  consumidor. No.
- **Deducir la zona por geometría** (DV-2) y **aceptar cualquier `kind` `Packing`** (DV-3). No.
- **Filtro de valores conocidos para `kind`** (como `KnownTaskValues`): el plano se lee entero por EF y no hay barrido que se atasque; el
  riesgo queda acotado al despliegue. No.

## 3. Código a imitar

| Pieza | Imita |
| --- | --- |
| Crear ubicaciones con el agregado y `FlushAsync` antes del plano | `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/RackBlockHandlers.cs` (`GenerateRackBlockHandler`, líneas 164-183) |
| Clave de auditoría sólo cuando se crea algo | `RackBlockHandlers.cs` (`zoneCode`/`zoneElementId`, líneas 196-201) |
| Record anidado opcional en el cuerpo y sus claves `X.Code` | `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/LayoutWriteDtos.cs` (`RackBlockNewZoneRequest`) y `RackBlockRequestValidator` |
| Reglas por elemento con clave `elements[i].…` | `ReplaceWarehouseLayout.cs` (`ReplaceWarehouseLayoutValidator`, `FindFailuresAsync`) |
| Migración que cambia un `CHECK` (drop + add) | `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/Migrations/20261202082253_AddWrongItemExchange.cs` |
| Pruebas de geometría por tipo | `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/LayoutGeometryTests.cs` (`AZoneNeverCollidesWithARackButZonesCollideWithEachOther`) |
| Pruebas del validador | `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/LayoutWriteValidatorTests.cs` (`ANewZoneCodeIsRequiredAndShort`) |
| Pruebas HTTP del `PUT` | `tests/Modules/Wms/Modules.Wms.IntegrationTests/WarehouseLayoutWriteApiTests.cs` (`ALocationOfAnotherWarehouseOrOfAnotherKindIsAValidationError`, `OutOfTheBuildingIs422WithTheElement`, `GeneratingWithANewZoneCreatesItsTreeAndGeometryInOneCall`) |
| Pruebas HTTP del borrado | mismo archivo (`DeletingAnUnusedRackRemovesItAndItsLocations`, `AnElementWithStockIsNotDeleted`, `AssertInUseAndUntouchedAsync`) |
| Consumidores | `LayoutRouteIndexTests.TheDepotIsThePackingStationThenADockThenTheCorner`, `RelocationGeometryTests.TheOriginFallsBackFromPackingToShippingToDockToTheCorner`, `RackBlockPlanTests`, `LayoutBinProjectorTests` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: **BFF** (la mesa crea su ubicación en el mismo `PUT` y la respuesta trae el id; el motivo va en el
  DTO); **doble capa de tenant, 403 nunca 404** (sin cambios: `WmsAuthorization.EnsureAsync` + `WmsWarehouseFilter.EnsureOwnedAsync`; una
  zona o ubicación de otra bodega es 422 con su campo, como hoy); **validador FluentValidation** para el texto libre nuevo
  (`newLocation.code`); **mapeo central de errores** (`src/Api/ApiExceptionHandler.cs`, ningún status a mano); **traducir errores de base en
  Infrastructure, por nombre de índice** (`IX_locations_warehouse_code` ya está en `WmsUnitOfWork`; no se agrega nada en Application);
  **auditoría en la misma transacción** y las pruebas la verifican.
- `CLAUDE.md` § Reglas duras: el `Up` nunca borra datos (éste sólo ensancha un `CHECK`; se informa al owner antes del merge); TDD con RED y
  GREEN literales; no inventar (ningún código de error nuevo); commits con `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Gotchas: editar `.cs` con la herramienta de edición; `dotnet build | tail` esconde el exit code; rutas absolutas del
  worktree y `Set-Location` en cada llamada de PowerShell; `Api.exe` o el debugger bloquean el build.
- `CLAUDE.md` § Verificación: el implementador corre build, unitarias e integración **filtrada por nombre**; nunca el gate.
- `.claude/rules/wms.md`: «`Packing` nunca lleva banderas» (el `Bin` nace sin `allowsStorage` ni `allowsPicking`); «`x, z` de un elemento del
  plano son la esquina mínima de su huella ya girada» (la mesa usa la misma convención; `LayoutRouteIndex` no cambia); «`HANDLING` se
  reconoce por identidad» (no se puede atar: su rol es `Handling`); el riesgo de despliegue de un valor de enum nuevo (como `TaskEventKind`).
- `.claude/rules/build-y-despliegue.md`: migraciones expand/contract (ésta es sólo expand) y revisión de los `Up` antes del merge.
- `.claude/rules/sql-entre-modulos.md`: no aplica: no hay SQL a mano ni tablas de otro módulo (el `DELETE` del `Down` es de la propia tabla).
- `tests/ArchitectureTests/ArchitectureTests/WmsLayerTests.cs`: sigue verde (sin referencias nuevas).

## 5. Archivos

**Dominio** (`src/Modules/Wms/Modules.Wms.Domain/Warehousing/`)

- `WarehouseLayout.cs` (modificar): `LayoutElementKind.Station` al final, con su comentario.
- `LayoutGeometry.cs` (modificar): sólo el comentario de `Collides` (nombra `Station`).

**Aplicación** (`src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/`)

- `LayoutWriteDtos.cs` (modificar): `LayoutElementRequest.NewLocation`, record `LayoutElementNewLocationRequest`, comentarios BFF y de
  `ReplaceLayoutRequest`.
- `LayoutDtos.cs` (modificar): comentario de `LayoutElementDto.Kind` con `Station`.
- `ReplaceWarehouseLayout.cs` (modificar): reglas del validador (§2.3), `Fits`, `FindFailuresAsync` con la zona, `AddStationLocations`,
  `Draft` con el id creado, `FlushAsync`, `createdLocations` y comentarios.

**Infraestructura** (`src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/`)

- `WarehouseLayoutModel.cs` (modificar): `CK_layout_elements_kind` con `Station`.
- `Migrations/<timestamp>_AddLayoutStationKind.cs` y `.Designer.cs` (crear) y `Migrations/WmsDbContextModelSnapshot.cs` (modificar): §2.5.

**Pruebas**

- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/LayoutGeometryTests.cs` (modificar): cruces de `Station`.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/WarehouseLayoutTests.cs` (modificar): mesa dentro de una zona y mesa sobre un rack.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/LayoutWriteValidatorTests.cs` (modificar): claves nuevas.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/RackBlockPlanTests.cs` (modificar): un bloque sobre una mesa es `overlap`.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/LayoutBinProjectorTests.cs` (modificar): el bin de empaque se dibuja con la mesa.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/RelocationGeometryTests.cs` (modificar): el origen `Packing` es el centro de la mesa.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/Intelligence/LayoutRouteIndexTests.cs` (modificar): el depósito es el centro de la mesa.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/WarehouseLayoutWriteApiTests.cs` (modificar): `Element(...)` acepta `object? newLocation`
  (sólo agrega la clave si viene), `CreateLocationAsync` acepta `role` (por defecto el de hoy), y las pruebas HTTP de §6.

No cambian: `LayoutEndpoints.cs`, `QepServiceCollectionExtensions.cs`, `WmsUnitOfWork.cs`, `DeleteLayoutElement.cs`,
`LayoutElementUsageProbe.cs`, `RackBlock.cs`, `RelocationGeometry.cs`, `LayoutRouteIndex.cs`, `LayoutBinProjector.cs`, `LayoutDtoMapper.cs`.

## 6. Pasos

Cada paso escribe primero la prueba (RED con su salida literal; si el fallo esperado es de compilación, basta la salida del build), luego el
cambio mínimo (GREEN) y un commit. Dos bloques: pasos 1-3 (dominio, validador, migración) y 4-6 (handler, borrado, consumidores); la
integración se corre filtrada por nombre.

1. **Tipo y cruces** (unitarias). Primero `LayoutGeometryTests.AStationCollidesWithRacksDocksAndStationsButNotWithZones` (teoría):
   `Collides(Station, Rack|Dock|Station)` verdadero en los dos órdenes, `Collides(Station, Zone)` y `(Zone, Station)` falso. RED: no compila
   (`Station` no existe). Luego en `WarehouseLayoutTests`: `AStationInsideAZoneIsValid` (`Create` con una `Zone` 10×10 en (0,0) y una
   `Station` 1,6×0,8 en (2,2): dos elementos, versión 1) y `AStationOnARackIsOverlapAndOnAStationToo` (`Replace` con una `Station` sobre un
   `Rack` → `LayoutOverlapException` que nombra el rack; dos `Station` cruzadas → la posterior nombra la anterior; versión sin cambio).
   Cambio: el valor del enum y el comentario de `Collides`.
2. **Validador** (unitarias, `LayoutWriteValidatorTests`; ayudante `Station(Guid? id, Guid? locationId, LayoutElementNewLocationRequest?)`).
   Primero `ANewStationNeedsALocationOrANewOne`: `Station` sin `id`, sin `locationId` ni `newLocation` → clave `elements[0].locationId`; con
   `id` y sin nada → válido (DV-4). RED: no compila (`NewLocation`). Luego:
   - `ANewLocationOnlyGoesOnAStationAndNotWithALocationId`: `Rack` con `newLocation` → `elements[0].newLocation`; `Station` con los dos →
     `elements[0].newLocation`.
   - `ANewLocationCodeIsRequiredAndShort` (teoría `null`, `""`, `"   "`, 33 caracteres) → `elements[0].newLocation.code`.
   - `ANewLocationNeedsAZone` (`null` y `Guid.Empty`) → `elements[0].newLocation.zoneId`.
   - `AStationWithANewLocationIsValid` y `AKindThatIsNotAnExactNameIsReportedByItsKey` sigue verde con `"station"` (minúscula) como caso nuevo.
   Cambio: DTOs (§2.2) y reglas (§2.3).
3. **Migración** (integración). Primero `WarehouseLayoutWriteApiTests.AStationOnAPackingBinIsSavedAndReadBack`: zona `A` y un `Bin`
   `PACK-1` rol `Packing` bajo ella (`CreateLocationAsync` con `role: "Packing"`); `PUT` versión 0 con
   `Element("Station", "Mesa 1", 2m, 2m, locationId: pack, widthM: 1.6m, depthM: 0.8m, heightM: 0.9m, rotationDeg: 90m)` → 200; `GET` trae
   `kind "Station"`, ese `locationId`, `widthM 1.6`, `depthM 0.8`, `heightM 0.9`, `rotationDeg 90`; `layout_elements` = 1 (criterio 1). RED
   esperado: 422 `elements[0].locationId` (aún mira `LocationKindOf`) o 500 por `CK_layout_elements_kind`; se anota el que salga. Cambio: el
   `CHECK` del modelo, la migración `AddLayoutStationKind` (`dotnet ef migrations add`, revisar que el `Up` sólo haga drop+add del `CHECK`)
   y `Fits` en el handler.
4. **La mesa por el `PUT`** (integración). Primero `ANewStationCreatesItsPackingBinInOnePut`: `PUT` con
   `Element("Station", "Mesa 1", 2m, 2m, newLocation: new { code = "pack-2", zoneId = zoneA })` → 200; en `GET …/locations`, `PACK-2` es
   `Bin`, rol `Packing`, padre `A`, `allowsStorage` y `allowsPicking` falsos, sin capacidad; el elemento trae `locationId` = ese id; filas
   nuevas de `wms.locations` = 1; versión 1; **una** auditoría `wms.layout.updated` cuyo `createdLocations` es `"PACK-2 (<id>)"` (criterio 2).
   Luego:
   - `ARepeatedPutWithTheSameNewLocationIsStale`: repetir el mismo cuerpo con la versión vieja → 412 y una sola `PACK-2`.
   - `AStationLocationThatDoesNotFitIs422`: `locationId` de un `Bin` `Storage`, de la zona `A`, de `REC-01` (muelle), de una virtual y de otra
     bodega → 422 `elements[0].locationId`; `newLocation.zoneId` de un `Bin` y de una zona de otra bodega → `elements[0].newLocation.zoneId`;
     nada escrito (filas de `locations` y `layout_elements` iguales, sin auditoría) (criterio 4).
   - `ATakenNewLocationCodeIs422AndLeavesNothing`: `code "PACK-1"` (existente) → 422 `wms.location.code_taken`; dos mesas nuevas con
     `PACK-3` en el mismo `PUT` → igual; `code "pack 3"` → `wms.location.code_invalid`; sin filas nuevas ni versión ni auditoría (criterio 4).
   - `AStationCrossingARackOrAStationIsOverlapButNotAZone`: un `Rack` en (1,1) y una `Station` encima → 422 `wms.layout.overlap`; dos `Station`
     cruzadas → igual; una `Zone` 10×10 con la `Station` dentro → 200; una `Station` en (39,59) del edificio 40×60 → 422
     `wms.layout.out_of_building` (criterio 3).
   - `APutWithoutStationsAuditsAsBefore`: un `PUT` de hoy (racks) deja `changed_fields` sin `createdLocations` (criterio 6).
   Cambio: `FindFailuresAsync` con la zona, `AddStationLocations`, `Draft` con el id creado, `FlushAsync` y la auditoría (§2.4).
5. **Borrado** (integración). Primero `DeletingAnUnusedStationRemovesItAndItsPackingBin`: mesa creada por el paso 4, `DELETE` → 200, sin el
   elemento, sin `PACK-2` en `GET …/locations`, versión +1, una auditoría `wms.layout.element_deleted` con `kind "Station"` y
   `deletedLocationCount "1"`. Luego `AStationWithStockIsNotDeleted`: stock en `PACK-2` (`StockAsync`) → 422 `wms.layout.element_in_use`, la
   ubicación y el elemento siguen, versión igual, sin auditoría (criterio 5). Cambio esperado: ninguno (es la evidencia de §2.6); si alguna
   falla, se corrige donde falle y se registra como desviación.
6. **Consumidores** (unitarias; cambio esperado: ninguno, amarran §2.6).
   - `RackBlockPlanTests.ABlockOverAStationIsOverlap`: `placed` con una `Station` en el origen del `Spec()` → un conflicto
     `wms.layout.overlap` con `OtherElementId` = la mesa.
   - `LayoutBinProjectorTests.APackingBinOfAStationIsDrawnWithIt`: zona → `Bin` `Packing` atado a una `Station` dentro de una `Zone` atada a
     la zona → la hoja tiene `ElementId` = la mesa y `ZoneId` = la zona.
   - `RelocationGeometryTests.AStationIsThePackingOrigin`: una `Station` en (4, 6) de 2×1 con su hoja `Packing` → `TravelOrigin "Packing"` y el
     punto (5; 6,5).
   - `LayoutRouteIndexTests.TheDepotIsTheCenterOfAStation`: mismo caso → `Depot` (5; 6,5).
7. **Cierre del bloque**: build de la solución sin pipe; `WmsLayerTests` verde; las clases unitarias tocadas completas y la clase
   `WarehouseLayoutWriteApiTests` completa **una** vez (sus pruebas de hoy pasan sin cambiar aserciones: criterio 6), mirando antes que no
   haya otro `dotnet test`/`testhost` (`Get-Process testhost, dotnet -ErrorAction SilentlyContinue`). Revisar el `Up` de la migración y
   dejar el resultado en el comentario de la tarjeta.

Criterios cubiertos: 1 → paso 3; 2 → paso 4; 3 → pasos 1 y 4; 4 → pasos 2 y 4; 5 → paso 5; 6 → pasos 4, 6 y 7.

## 7. Atajos prohibidos

Además de la lista base (`qcode-dev-ai/docs/atajos.md`), en esta tarjeta:

- Crear la ubicación `Packing` con SQL, `DbSet` directo o en otra transacción/`SaveChanges` antes del plano: va por `Warehouse.AddLocation`
  en la transacción del `PUT`.
- Crear la ubicación desde `WarehouseLayout` o darle al plano una referencia a `Warehouse`.
- Atar la mesa a `HANDLING`, aceptar cualquier `kind` con rol `Packing`, o encender banderas en el `Bin` nuevo.
- Cambiar `LayoutGeometry.Collides` con un caso para `Station` (ya lo cubre la regla general) o duplicar la geometría en el handler.
- Capturar `code_taken`/`code_invalid` en el handler o traducir `23505` de `IX_locations_warehouse_code` en Application.
- Armar los 422 nuevos a mano en el handler o el endpoint: las claves salen del validador o de `FindFailuresAsync` como `ValidationFailure`.
- Una migración que haga algo más que ensanchar `CK_layout_elements_kind`, o un `Up` que toque filas.
- Probar sólo el status: cada escritura verifica filas de `wms.locations`/`wms.layout_elements`, versión del plano y auditoría.
- Cambiar aserciones de las pruebas de hoy del plano o del generador para que pasen.

## 8. Lo que queda al criterio del implementador

- Los textos exactos de los mensajes, en español colombiano y tuteando.
- La firma interna de `AddStationLocations`/`Draft` (diccionario por índice u otra forma), siempre que las ubicaciones se creen antes del
  `FlushAsync` y en el orden de los elementos.
- Cómo arma en las pruebas la bodega con zona y `Bin` `Packing` (ayudantes de hoy o uno nuevo en el archivo de pruebas).
- El orden de las pruebas dentro de cada paso, siempre que la primera de cada uno sea la que dice el paso.
