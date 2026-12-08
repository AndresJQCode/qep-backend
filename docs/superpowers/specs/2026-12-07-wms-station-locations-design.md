# Plano WMS: `elementKinds`, ubicaciones para mesas y código automático de la ubicación nueva

- **Tarjeta:** [backend] «Plano WMS: elementKinds, ubicaciones para mesas y código automático de la ubicación nueva»,
  <https://trello.com/c/bLecYY5T>
- **Rama:** `feature/wms-station-locations`, desde `develop` `faab38d25`.
- **Consumidor:** `qep-frontend`, rama `feature/wms-studio-station`, commit `8e9e4c6c`,
  `docs/superpowers/specs/2026-12-07-wms-studio-station-design.md` §2.7 (leído sólo para verificar el contrato).
- **Despliegue:** el backend sale antes que el frontend.

## Pedido (copia literal)

> Qué y por qué. Para que Warehouse Studio ponga la «Mesa de trabajo» sin atajos (owner, 2026-12-07: «No quiero atajos prefiero la ruta larga pero que me quede bien»): la pantalla necesita saber si el backend admite `Station`, qué ubicaciones puede atar a una mesa y que el servidor asigne el código de la ubicación nueva. Viene de https://trello.com/c/aqG8toPO.
> Estado: por construir. Parte de develop, que ya trae `Station` y `newLocation` (merge 8a7011ca2). Spec del frontend (qep-frontend, rama feature/wms-studio-station, commit 8e9e4c6c): docs/superpowers/specs/2026-12-07-wms-studio-station-design.md §2.7 (puedes leerlo con git -C ..\..\qep-frontend show, sólo lectura).
>
> Contrato propuesto (base /api/v1/tenants/{tenantId}/wms; rutas bajo src/Modules/Wms/):
> A. `elementKinds: string[]` en todo `LayoutDto` (Modules.Wms.Application/Warehousing/Layout/LayoutDtos.cs:35)
> - Nombres de LayoutElementKind en orden del enum (Modules.Wms.Domain/Warehousing/WarehouseLayout.cs:4-12): hoy ["Rack","Zone","Dock","Station"].
> - Viaja en GET, PUT y DELETE del plano, en el POST de estanterías y también sin plano (Modules.Wms.Infrastructure/Persistence/WarehouseLayoutReadStore.cs:29). Sin permiso nuevo.
> - Recomendación: propiedad de sólo lectura del record con Enum.GetNames<LayoutElementKind>(), sin tocar los lugares que lo construyen.
> B. `newLocation.code` pasa a opcional
> - Nulo o ausente: el backend asigna el primer código libre.
> - Recomendación: MESA-01, MESA-02…, contando los códigos creados antes en el mismo PUT, con la regla en el dominio Warehouse (precedentes: InsertHandling, Warehouse.cs:424-438; comparación ordinal, Warehouse.cs:497).
> - El validador (ReplaceWarehouseLayout.cs:106-110) sólo rechaza un código no nulo que esté en blanco o pase de 32, en elements[i].newLocation.code. La asignación va en AddStationLocations (ReplaceWarehouseLayout.cs:300-325).
> C. Ruta nueva GET /warehouses/{warehouseId}/layout/station-locations
> - Permiso wms.document.read; bodega ajena: 403 authorization.denied.
> - Respuesta: { "items": [ { "locationId": Guid, "code": string, "elementId": Guid|null } ] }.
> - items: las ubicaciones que acepta Fits(Station, location). Recomendación: extraer la regla de ReplaceWarehouseLayout.cs:344-352 para que la compartan el PUT y esta lectura.
> - Sin filtro de estado, orden por código (ordinal), sin paginación (GET …/locations tampoco pagina, ListLocations.cs:7-25).
> - elementId: el elemento del plano GUARDADO que ata la ubicación, con la regla de LayoutBinProjector.cs:65-71.
> - Sugerencia: ListStationLocationsQuery en Warehousing/Layout/ con IWarehouseLayoutReadStore.ListLocationsAsync y GetLayoutAsync; la ruta en Modules.Wms.Api/LayoutEndpoints.cs junto a /bins.
> D. Extensiones en wms.location.code_taken y wms.location.code_invalid cuando los lanza el PUT del plano
> - elementIndex (int, posición en elements del request), elementId (Guid, nulo en una mesa nueva), elementName, locationCode. Mismo código y mismo 422.
> - Precedente: IHasProblemExtensions en LayoutExceptions.cs:10-19. POST …/locations no cambia.
> Lo que no cambia: las rutas existentes, LayoutElementDto, Rack, Zone, Dock y el generador de estanterías.
> Requisitos: el backend se despliega antes que el frontend.
> Decisiones pendientes del owner: ninguna (specs y contratos no piden aprobación, 2026-12-06).

### Verificación del pedido contra el código (gana el código)

Todo lo que el pedido cita existe en `develop` `faab38d25`. Lo que se precisa:

- `LayoutDtos.cs:35` (`LayoutDto(long Version, LayoutBuildingDto? Building, IReadOnlyList<LayoutElementDto> Elements)`),
  `WarehouseLayout.cs:4-12` (el enum `Rack, Zone, Dock, Station`), `WarehouseLayoutReadStore.cs:29` (`new LayoutDto(0, null, [])`),
  `ReplaceWarehouseLayout.cs:106-110` (regla de `newLocation.code`), `:300-325` (`AddStationLocations`), `:344-352` (`Fits`),
  `Warehouse.cs:424-438` (`InsertHandling`), `Warehouse.cs:497` (comparación ordinal del código repetido en `ValidateLocation`) y
  `LayoutBinProjector.cs:65-71` (`ElementByLocation`): coinciden.
- `LayoutExceptions.cs` vive en **`Modules.Wms.Domain/Warehousing/`**, no en Application; `:10-19` es `LayoutOutOfBuildingException`.
- `ListLocations.cs` está en `Modules.Wms.Application/Warehousing/ListLocations.cs` (no bajo `Layout/`); `:7-25` coincide. Ese handler
  responde **404** con una bodega ajena (`WmsNotFound.Warehouse`); la ruta nueva sigue al plano (`GetWarehouseLayoutHandler`, 403), como
  pide el pedido.
- El spec del frontend habla de «26 sitios que construyen `LayoutDto`»: son **11** `new LayoutDto(` (3 en `src`:
  `LayoutDtoMapper.cs:15`, `DeleteLayoutElement.cs:47`, `WarehouseLayoutReadStore.cs:29`; el resto en pruebas). No cambia el diseño.
- `Fits` hoy no mira `IsVirtual`; el `PUT` lo exige aparte (`location is not { IsVirtual: false } || !Fits(...)`, `:278`). Un `Bin` con
  rol `Packing` nunca es virtual (las virtuales son `LocationKind.Virtual`), así que «lo que acepta `Fits(Station, …)`» y «lo que acepta el
  `PUT`» son el mismo conjunto; la regla extraída incluye `IsVirtual` para que lo sean por construcción.
- `POST …/layout/racks` es ruta IK: el reintento devuelve el `response_json` guardado tal cual (`IdempotencyKeyFilter.cs:129`). Un recibo
  grabado **antes** del despliegue no trae `elementKinds`; los grabados después sí (el recibo se serializa del DTO). Se acepta: es la
  respuesta repetida de una petición que hizo el frontend viejo.

## 1. Qué y por qué

Warehouse Studio va a poner la «Mesa de trabajo» (`Station`) en el plano. Para hacerlo sin atajos necesita tres cosas del backend: saber si
el backend admite `Station`, la lista de ubicaciones que se pueden atar a una mesa y que el servidor ponga el código de la ubicación que
nace con una mesa nueva. Además, cuando ese código choca o no es válido, saber qué mesa lo causó.

**Criterios de aceptación**

1. Toda respuesta `LayoutDto` trae `elementKinds`: los nombres de `LayoutElementKind` en el orden del enum, hoy
   `["Rack","Zone","Dock","Station"]`. Viaja en `GET …/layout` (con plano y sin plano, versión 0), `PUT …/layout`,
   `DELETE …/layout/elements/{elementId}` y `POST …/layout/racks`. Sin permiso nuevo.
2. En `PUT …/layout`, un `elements[i].newLocation.code` nulo o ausente ya no es error: el backend asigna el primer código libre de la
   bodega con la forma `MESA-01`, `MESA-02`…, desde 1, contando también los creados antes en el mismo `PUT`. La regla vive en el dominio
   (`Warehouse`).
3. El validador del `PUT` rechaza `elements[i].newLocation.code` sólo si no es nulo y está en blanco o pasa de 32 caracteres.
4. Existe `GET /warehouses/{warehouseId}/layout/station-locations` con `wms.document.read`; una bodega ajena o inexistente es 403
   `authorization.denied`; sin el permiso es 403 sin cuerpo (responde la política de la ruta, como las demás lecturas del plano).
5. Responde `{ "items": [ { "locationId", "code", "elementId" } ] }`. `items` son las ubicaciones de la bodega que acepta la misma regla
   que usa el `PUT` para una `Station` (extraída y compartida), sin filtrar por estado, ordenadas por `code` ordinal y sin paginar.
6. `elementId` es el id del elemento del plano **guardado** que ata la ubicación, con la regla de `LayoutBinProjector.ElementByLocation`
   (si dos la atan, el de menor nombre ordinal y luego menor id), o `null` si ninguno la ata.
7. Cuando el `PUT …/layout` lanza `wms.location.code_taken` o `wms.location.code_invalid` al crear la ubicación de una mesa, el 422 lleva,
   además de lo de hoy, las extensiones `elementIndex` (int, posición en `elements` del cuerpo), `elementId` (Guid del elemento, `null` en
   una mesa nueva), `elementName` y `locationCode`. Mismo `code` y mismo status 422.
8. No cambian: `POST …/locations` (sus 422 de código no traen esas extensiones), las rutas existentes, `LayoutElementDto`, `Rack`, `Zone`,
   `Dock` ni el generador de estanterías.

Prototipo: no aplica (backend).

Necesidad: <https://trello.com/c/hBOTq8Oo>

## 2. Diseño

Todo en el módulo `Wms`, sin migración (no hay columnas ni tablas nuevas).

| Pieza | Capa | Patrón del repo |
| --- | --- | --- |
| `LayoutDto.ElementKinds` | `Modules.Wms.Application` (`Warehousing/Layout/LayoutDtos.cs`) | DTO backend for frontend; propiedad calculada del record, no parámetro posicional |
| `LocationCodes.StationPrefix` y `Warehouse.NextStationLocationCode()` | `Modules.Wms.Domain` (`Warehousing/LocationCodes.cs`, `Warehousing/Warehouse.cs`) | regla del agregado, como `InsertHandling` (primer código libre, comparación ordinal) |
| `LayoutElementLocations.Accepts(...)` | `Modules.Wms.Domain` (`Warehousing/LayoutElementLocations.cs`, nuevo) | regla de dominio estática compartida por la escritura y la lectura |
| `LayoutStationLocationCodeException` | `Modules.Wms.Domain` (`Warehousing/LayoutExceptions.cs`) | `DomainException` + `IHasProblemExtensions`, como `LayoutOutOfBuildingException`; el 422 lo arma `ApiExceptionHandler` |
| Traducción de la excepción en el `PUT` | `Modules.Wms.Application` (`ReplaceWarehouseLayout.cs`, `AddStationLocations`) | `catch (…DomainException e) when (e.Code == …)` que envuelve con contexto, como `CustomerProvisioning.cs:235` y `UpdateProduct.cs:148` |
| Validador | `ReplaceWarehouseLayoutValidator` | FluentValidation con la clave del campo |
| `ListStationLocationsQuery`, handler y DTOs | `Modules.Wms.Application` (`Warehousing/Layout/ListStationLocations.cs`, nuevo) | CQ propio: `IQuery`/`IQueryHandler`, doble capa de tenant (permiso + `WmsWarehouseFilter.EnsureOwnedAsync`) como `GetWarehouseLayoutHandler`; lee con `IWarehouseLayoutReadStore` (puerto existente, sin método nuevo) |
| Ruta | `Modules.Wms.Api/LayoutEndpoints.cs` | `MapGet` + `RequireAuthorization(WmsPermissions.DocumentRead)`, junto a `/bins` |
| Registro | `src/Bootstrapper/QepServiceCollectionExtensions.cs` | `AddScoped<IQueryHandler<…>, …>` a mano, junto a `ListLayoutBinsHandler` |

**A. `elementKinds`.** En el cuerpo del record `LayoutDto`:
`public IReadOnlyList<string> ElementKinds => KindNames;` con `private static readonly string[] KindNames = Enum.GetNames<LayoutElementKind>();`.
`Enum.GetNames` devuelve los nombres en orden de valor, que es el orden del enum. Los 11 `new LayoutDto(` siguen iguales y el JSON sale
`elementKinds` (camelCase) en las cuatro rutas, también el `LayoutDto` sin plano. El comentario del DTO dice por qué (backend for
frontend: la pantalla ofrece «Mesa de trabajo» sólo si el backend la nombra, y no puede deducirlo de un plano vacío).

**B. Código automático.** `LocationCodes.StationPrefix = "MESA"`. `Warehouse.NextStationLocationCode()` (público, sin efectos) recorre
`n = 1, 2, …` y devuelve el primer `$"{StationPrefix}-{n:00}"` (cultura invariante) que no esté en `_locations` con
`StringComparison.Ordinal`. Pasado `MESA-99` sale `MESA-100` (el formato `00` es mínimo dos dígitos). Como `AddLocation` agrega a
`_locations` en el acto, llamarlo antes de cada alta en el mismo `PUT` ya cuenta las mesas creadas antes. En `AddStationLocations`:
`var code = newLocation.Code ?? warehouse.NextStationLocationCode();` y el resto igual. El validador cambia la condición a
`newLocation.Code is not null && (string.IsNullOrWhiteSpace(newLocation.Code) || newLocation.Code.Trim().Length > LocationCodes.MaxLength)`.
La auditoría `createdLocations` no cambia: ya nombra el código creado, sea escrito o asignado. La respuesta tampoco: el elemento trae su
`locationId` y el código se lee en C.

**C. Ubicaciones para mesas.** La regla `Fits` + `IsVirtual` sale de `ReplaceWarehouseLayoutHandler` a
`LayoutElementLocations.Accepts(LayoutElementKind kind, LocationKind locationKind, LocationRole role, bool isVirtual)`, en el dominio: es
la regla «a qué ubicación se ata cada tipo de elemento» (`Rack`→`Rack`, `Zone`→`Zone`, `Dock`→`Dock`, `Station`→`Bin` con rol `Packing`;
nunca una virtual). `FindFailures` la usa con `location.Kind`, `location.Role` y `location.IsVirtual`; el handler nuevo la usa con
`LayoutLocationFact` (que trae los cuatro datos). `ListStationLocationsHandler`: permiso `DocumentRead` con `warehouseId` →
`EnsureOwnedAsync` → `store.ListLocationsAsync` y `store.GetLayoutAsync` (dos consultas) → filtra con
`Accepts(LayoutElementKind.Station, …)` → ordena por `Code` con `StringComparer.Ordinal` → `elementId` con
`LayoutBinProjector.ElementByLocation(layout.Elements)` (es `internal` del mismo assembly). Sin validador: la ruta no tiene parámetros
fuera de los de la ruta.

DTOs: `StationLocationsDto(IReadOnlyList<StationLocationDto> Items)` y `StationLocationDto(Guid LocationId, string Code, Guid? ElementId)`.
`items` va envuelto (y no una lista suelta) porque es la forma que pide el frontend y la de `LayoutBinsDto.Items`.

**D. Qué mesa falló.** `LayoutStationLocationCodeException(string code, int elementIndex, Guid? elementId, string elementName, string locationCode, Exception innerException)`
hereda de `DomainException` con el **mismo** `code` (`wms.location.code_taken` o `wms.location.code_invalid`) y el constructor con
`innerException` (la causa queda en `platform.request_failures`), e implementa `IHasProblemExtensions` con las cuatro claves. El mensaje,
en español, nombra la mesa y el código (los textos de `RackBlockConflict.ToException`, `RackBlock.cs:69-73`, son el modelo). Un `code` que
no sea uno de los dos es `ArgumentException`. En `AddStationLocations`, alrededor de `warehouse.AddLocation`:
`catch (WmsDomainException exception) when (exception.Code is WmsErrorCodes.LocationCodeTaken or WmsErrorCodes.LocationCodeInvalid)` →
`throw new LayoutStationLocationCodeException(exception.Code, index, request.Id, request.Name!.Trim(), code, exception)`. `locationCode`
es el código tal como se le pasó al dominio (el escrito, sin normalizar, o el asignado). `AddLocation` de `POST …/locations` no pasa por
ahí y no cambia.

**Límite registrado:** el `code_taken` que llega del índice único al hacer `FlushAsync` (`WmsUnitOfWork.cs:628`, sólo en una carrera con
otro alta concurrente del mismo código) sale como hoy, sin extensiones: el error de base no dice qué fila chocó, y atribuirlo a una mesa
sería adivinar. El dominio ya rechaza antes todo choque contra lo que la bodega tiene cargado.

**Alternativas descartadas**

- *Camino corto en B:* asignar el código en el handler (`"MESA-" + contador`) — duplica la regla de unicidad del agregado y no ve las
  ubicaciones ya cargadas en `_locations`; la regla es del dominio.
- *Camino corto en D:* validar formato y repetido en el handler antes de `AddLocation` para poner el índice — duplica `LocationCodes.Normalize`
  y `ValidateLocation`.
- *D con el contexto dentro del dominio* (`Warehouse.AddStationLocation(..., elementIndex, ...)`): `elementIndex` es la posición en el
  cuerpo HTTP, no un concepto del agregado `Warehouse`.
- *Devolver el 422 como `validation.failed` con `errors["elements[i].newLocation.code"]`:* cambia el `code` que hoy recibe el cliente; el
  pedido exige el mismo código.
- *Copiar `Fits` en el handler nuevo:* dos reglas que se separan con el tiempo; el pedido pide una sola.
- *Parámetro posicional `ElementKinds` en `LayoutDto`:* obliga a tocar los 11 constructores para pasar siempre el mismo valor.
- *Método nuevo en `IWarehouseLayoutReadStore` con SQL filtrado:* las dos lecturas existentes ya bastan (una bodega trae miles de
  ubicaciones, como `/bins`), y filtrar en SQL partiría la regla en dos.
- *Paginar o filtrar por estado:* el pedido lo excluye; el `PUT` tampoco filtra por estado.

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
| --- | --- |
| Propiedad calculada en un record DTO | no hay un DTO de WMS con propiedad calculada en el cuerpo del record; el más cercano es el uso de `Enum.GetNames<LayoutElementKind>()` del validador, `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/ReplaceWarehouseLayout.cs:68` (ver «patrón sin ejemplo» en §8) |
| `NextStationLocationCode` | `Warehouse.InsertHandling`, `src/Modules/Wms/Modules.Wms.Domain/Warehousing/Warehouse.cs:424-438` |
| `LocationCodes.StationPrefix` | `LocationCodes.Handling`, `src/Modules/Wms/Modules.Wms.Domain/Warehousing/LocationCodes.cs:27` |
| `LayoutElementLocations.Accepts` | regla estática de dominio: `LocationCodes.IsSystemRole`, `src/Modules/Wms/Modules.Wms.Domain/Warehousing/LocationCodes.cs:52` |
| `LayoutStationLocationCodeException` | `LayoutOutOfBuildingException`, `src/Modules/Wms/Modules.Wms.Domain/Warehousing/LayoutExceptions.cs:10-20`; con `innerException`, `WmsDomainException`, `src/Modules/Wms/Modules.Wms.Domain/WmsDomainException.cs:19-23` |
| `catch … when (Code == …)` que envuelve | `src/Modules/Customers/Modules.Customers.Application/CustomerProvisioning.cs:235`; `src/Modules/Catalog/Modules.Catalog.Application/UpdateProduct.cs:148` |
| `ListStationLocationsQuery` + handler | `GetWarehouseLayoutHandler` y `ListLayoutBinsHandler`, `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/LayoutQueries.cs:8-28` y `:93-155` |
| Ruta GET | `/bins`, `src/Modules/Wms/Modules.Wms.Api/LayoutEndpoints.cs:27-31` |
| Registro del handler | `src/Bootstrapper/QepServiceCollectionExtensions.cs:1505-1510` |
| Prueba de dominio del código libre | `HandlingTakesTheFirstFreeCode`, `tests/Modules/Wms/Modules.Wms.UnitTests/WarehouseTests.cs:324` |
| Prueba del validador | `ANewLocationCodeIsRequiredAndShort`, `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/LayoutWriteValidatorTests.cs:273-279` |
| Prueba de integración del `PUT` con mesa | `ANewStationCreatesItsPackingBinInOnePut` y `ATakenNewLocationCodeIs422AndLeavesNothing`, `tests/Modules/Wms/Modules.Wms.IntegrationTests/WarehouseLayoutWriteApiTests.cs:250` y `:337` |
| Prueba de integración de la lectura | `AWarehouseWithoutALayoutAnswersNullBuildingAndNoElements` y `AWarehouseThatIsNotTheTenantsIsForbiddenOnTheThreeReads`, `tests/Modules/Wms/Modules.Wms.IntegrationTests/WarehouseLayoutApiTests.cs:55` y `:529` |
| Cambio de estado de una ubicación en una prueba | `PutBody(bin, "Blocked")`, `tests/Modules/Wms/Modules.Wms.IntegrationTests/LocationApiTests.cs:501` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: APIs backend for frontend, **y el motivo se escribe en el DTO** (`ElementKinds`,
  `StationLocationsDto`).
- `CLAUDE.md` § Convenciones: aislamiento de tenant en doble capa, **403 nunca 404** para la bodega ajena; todo método del store recibe
  `tenantId`.
- `CLAUDE.md` § Convenciones: ningún status HTTP se arma a mano; el 422 lo arma `src/Api/ApiExceptionHandler.cs` (`IHasProblemExtensions`
  con `TryAdd`, que nunca pisa `code`, `traceId` ni `errors`).
- `CLAUDE.md` § Convenciones: un permiso nuevo necesita sus dos mitades — aquí **no hay** permiso nuevo (`wms.document.read` ya tiene su
  política).
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar campos, rutas ni códigos; ante discrepancia gana el código.
- `CLAUDE.md` § Reglas duras: el `Up` de una migración nunca borra datos — no aplica, la tarjeta no trae migración.
- `CLAUDE.md` § Cómo se escriben los mensajes: los mensajes nuevos (excepción de D, comentarios) en español colombiano con tuteo; los
  identificadores y códigos (`wms.location.code_taken`, `MESA-01`, `elementIndex`) no se traducen.
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición, nunca con `Set-Content`; `dotnet build … | tail` no da
  el exit code; un subagente en un worktree usa rutas absolutas y `Set-Location` al worktree.
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador corre unitarias e integración **filtrada por nombre**, nunca el gate
  (`.\scripts\test-feature.ps1` lo corre la sesión que cierra la rama).
- `.claude/rules/wms.md`, «Las rutas IK y SK devuelven la respuesta guardada…»: `POST …/layout/racks` repite el JSON guardado; por eso la
  verificación del pedido registra el recibo previo al despliegue sin `elementKinds`. El `request_hash` sale del DTO de la petición, que
  no cambia.
- `.claude/rules/wms.md`, «`GetValueOrDefault` sobre un diccionario de `Guid` devuelve `Guid.Empty`»: al buscar `elementId` en
  `ElementByLocation` usa `TryGetValue` (o `GetValueOrDefault` sobre el `LayoutElementDto`, que es referencia y da `null`), nunca un
  `Guid` por defecto.

## 5. Archivos

Todos bajo el worktree `C:\Users\andre\OneDrive\Documentos2\repositories\QCode\templates\qep\qep-backend-worktrees\wms-station-locations`.

**Modificar**

- `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/LayoutDtos.cs` — `LayoutDto` suma `ElementKinds` calculada, con su motivo.
- `src/Modules/Wms/Modules.Wms.Domain/Warehousing/LocationCodes.cs` — constante `StationPrefix = "MESA"`.
- `src/Modules/Wms/Modules.Wms.Domain/Warehousing/Warehouse.cs` — `public string NextStationLocationCode()`.
- `src/Modules/Wms/Modules.Wms.Domain/Warehousing/LayoutExceptions.cs` — `LayoutStationLocationCodeException`.
- `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/ReplaceWarehouseLayout.cs` — validador con código opcional; `AddStationLocations`
  asigna el código y envuelve los dos errores de código; `FindFailures` usa `LayoutElementLocations.Accepts` y se borra el `Fits` privado;
  el `<summary>` del validador y del handler dicen lo nuevo.
- `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/LayoutWriteDtos.cs` — el `<summary>` de `LayoutElementNewLocationRequest`
  dice que `Code` nulo lo asigna el backend.
- `src/Modules/Wms/Modules.Wms.Api/LayoutEndpoints.cs` — `GET /station-locations` y su método.
- `src/Bootstrapper/QepServiceCollectionExtensions.cs` — registro de `ListStationLocationsHandler`.

**Crear**

- `src/Modules/Wms/Modules.Wms.Domain/Warehousing/LayoutElementLocations.cs` — la regla «qué ubicación acepta cada tipo de elemento».
- `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/ListStationLocations.cs` — query, DTOs y handler de la lectura nueva.

**Pruebas**

- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/LayoutDtoTests.cs` (nuevo) — `elementKinds` y su JSON.
- `tests/Modules/Wms/Modules.Wms.UnitTests/WarehouseTests.cs` — código `MESA-NN` libre.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/LayoutElementLocationsTests.cs` (nuevo) — la regla compartida.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/LayoutExceptionsTests.cs` (nuevo) — código y extensiones de la excepción nueva.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/LayoutWriteValidatorTests.cs` — `null` sale del theory de inválidos; prueba nueva
  de código nulo válido.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/WarehouseLayoutApiTests.cs` — `elementKinds` en el `GET`; la ruta nueva.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/WarehouseLayoutWriteApiTests.cs` — `elementKinds` en las escrituras; código automático;
  extensiones de D.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/LocationApiTests.cs` — `POST …/locations` sin extensiones de mesa.

## 6. Pasos

Tres bloques (CLAUDE.md § Ejecución de planes): **Bloque 1** pasos 1-4 (`elementKinds`, dominio y validador), **Bloque 2** pasos 5-6
(excepción y handler del `PUT`), **Bloque 3** pasos 7-9 (lectura nueva y regresión). Cada paso, su commit. RED de compilación: la
evidencia es la salida del build, sin contenedores. Integración siempre filtrada, por ejemplo:

```powershell
Set-Location C:\Users\andre\OneDrive\Documentos2\repositories\QCode\templates\qep\qep-backend-worktrees\wms-station-locations
dotnet test tests/Modules/Wms/Modules.Wms.IntegrationTests --filter "FullyQualifiedName~StationLocations" -- xUnit.MaxParallelThreads=4
```

Antes de una corrida de integración: `Get-Process testhost, dotnet -ErrorAction SilentlyContinue`; si hay otra corrida, se espera.

**Paso 1 — `elementKinds` en `LayoutDto` (criterio 1).**
- RED: `LayoutDtoTests.ElementKindsAreTheEnumNamesInOrder` — `new LayoutDto(0, null, []).ElementKinds` es igual a
  `["Rack", "Zone", "Dock", "Station"]` y a `Enum.GetNames<LayoutElementKind>()`. `LayoutDtoTests.ElementKindsTravelInTheJson` —
  `JsonSerializer.Serialize(new LayoutDto(3, null, []), new JsonSerializerOptions(JsonSerializerDefaults.Web))` trae
  `"elementKinds":["Rack","Zone","Dock","Station"]`. Fallan por compilación.
  En el mismo RED, dos pruebas de integración que compilan y fallan porque la clave no está en el JSON (se corren filtradas por
  `ElementKinds`):
  - `WarehouseLayoutApiTests.TheLayoutNamesTheElementKindsWithAndWithoutALayout` — `GET …/layout` de una bodega sin plano (versión 0) y de
    una con plano traen `elementKinds = ["Rack","Zone","Dock","Station"]`.
  - `WarehouseLayoutWriteApiTests.EveryLayoutWriteAnswersTheElementKinds` — la respuesta de `PUT …/layout`, de `POST …/layout/racks` (201)
    y de `DELETE …/layout/elements/{id}` trae el mismo arreglo.
- GREEN: `public IReadOnlyList<string> ElementKinds => KindNames;` y `private static readonly string[] KindNames = Enum.GetNames<LayoutElementKind>();`
  en el cuerpo del record, con el `<summary>` del motivo.

**Paso 2 — Código libre `MESA-NN` en el dominio (criterio 2).**
- RED (en `WarehouseTests.cs`):
  - `StationLocationCodeStartsAtMesa01` — una bodega recién creada responde `"MESA-01"`.
  - `StationLocationCodeTakesTheFirstFreeNumber` — con `MESA-01` y `MESA-03` creadas (bins `Packing` bajo una zona, por `AddLocation`)
    responde `"MESA-02"`; tras crear `MESA-02`, `"MESA-04"`.
  - `StationLocationCodeSeesALowercaseCodeAsTaken` — `AddLocation(…, "mesa-01", …)` (se normaliza a `MESA-01`) hace que responda `"MESA-02"`.
  - `StationLocationCodePassesNinetyNine` — con `MESA-01` a `MESA-99` creadas responde `"MESA-100"`.
  - `StationLocationCodeDoesNotCreateAnything` — llamarlo dos veces seguidas da el mismo código y no cambia `Locations.Count`.
- GREEN: `LocationCodes.StationPrefix = "MESA"` y `public string NextStationLocationCode()` en `Warehouse`, con
  `StringComparison.Ordinal` y `CultureInfo.InvariantCulture`.

**Paso 3 — Regla compartida de ubicación por tipo (criterio 5, y el `PUT` sin cambio de comportamiento).**
- RED (`LayoutElementLocationsTests`):
  - `[Theory] AStationOnlyAcceptsANonVirtualPackingBin` — `Accepts(Station, Bin, Packing, false)` es `true`; con `(Bin, Storage)`,
    `(Bin, Handling)`, `(Dock, Packing)`, `(Zone, Packing)` y `(Bin, Packing, isVirtual: true)` es `false`.
  - `[Theory] RackZoneAndDockAcceptTheirOwnKind` — `Rack`→`LocationKind.Rack`, `Zone`→`Zone`, `Dock`→`Dock` son `true`; cruzados
    (`Rack` con `Zone`, `Dock` con `Bin`) y cualquiera con `isVirtual: true` son `false`.
  Falla por compilación.
- GREEN: `public static class LayoutElementLocations` con
  `public static bool Accepts(LayoutElementKind kind, LocationKind locationKind, LocationRole role, bool isVirtual)`: `!isVirtual` y el
  `switch` de hoy. En `ReplaceWarehouseLayoutHandler.FindFailures`, `location is null || !LayoutElementLocations.Accepts(kind, location.Kind, location.Role, location.IsVirtual)`;
  se borra el `Fits` privado. Regresión (filtrada): `AStationOnAPackingBinIsSavedAndReadBack` y `AStationLocationThatDoesNotFitIs422`
  siguen verdes.

**Paso 4 — Validador con código opcional (criterio 3).**
- RED (`LayoutWriteValidatorTests`): `ANewLocationWithoutCodeIsValid` — `Station(newLocation: new LayoutElementNewLocationRequest(null, Guid.NewGuid()))`
  valida. Falla hoy con `elements[0].newLocation.code`. En el mismo commit, `ANewLocationCodeIsRequiredAndShort` pierde el
  `[InlineData(null)]` y conserva `""`, `"   "` y el de 33 caracteres (se renombra `AWrittenNewLocationCodeIsNotBlankAndShort`), porque
  el contrato cambia.
- GREEN: la condición del validador pasa a `newLocation.Code is not null && (string.IsNullOrWhiteSpace(newLocation.Code) || newLocation.Code.Trim().Length > LocationCodes.MaxLength)`;
  el mensaje dice que, si lo escribes, no puede estar en blanco ni pasar de 32. `<summary>` del validador al día.

**Paso 5 — La excepción con extensiones (criterio 7).**
- RED (`LayoutExceptionsTests`):
  - `AStationCodeErrorKeepsTheCodeAndNamesTheElement` — con `WmsErrorCodes.LocationCodeTaken`, índice 2, id nulo, `"Mesa 3"`, `"PACK-1"`
    y una `WmsDomainException` interna: `Code` es `wms.location.code_taken`, `InnerException` es la interna y `ProblemExtensions` trae
    exactamente `elementIndex = 2`, `elementId = null`, `elementName = "Mesa 3"`, `locationCode = "PACK-1"`.
  - `AStationCodeErrorAlsoCarriesTheInvalidCode` — lo mismo con `LocationCodeInvalid` y un `elementId` no nulo.
  - `AStationCodeErrorRejectsAnyOtherCode` — con `WmsErrorCodes.LayoutOverlap` lanza `ArgumentException`.
- GREEN: `LayoutStationLocationCodeException` en `LayoutExceptions.cs`, `: DomainException(code, message, innerException), IHasProblemExtensions`.

**Paso 6 — El `PUT` asigna el código y nombra la mesa que falla (criterios 2 y 7).**
- RED (`WarehouseLayoutWriteApiTests`, integración filtrada):
  - `ANewStationWithoutCodeGetsTheFirstFreeMesaCode` — bodega con zona y un bin `Packing` `MESA-01` ya creado; un `PUT` con dos mesas
    nuevas, la primera con `newLocation: { code = (string?)null, zoneId }` y la segunda con `newLocation: { zoneId }` (sin la clave):
    200; `GET …/locations` trae `MESA-02` y `MESA-03`, `Bin`/`Packing` bajo la zona; la primera mesa queda atada a `MESA-02` y la segunda a
    `MESA-03`; `createdLocations` de la auditoría es `"MESA-02 (<id>); MESA-03 (<id>)"`.
  - `ANewStationWithABlankCodeIs422OnItsCode` — `code = "   "`: 422 `validation.failed` con `errors["elements[0].newLocation.code"]` y
    sin ubicaciones nuevas.
  - `ACodeErrorOfAStationNamesTheElementAndTheCode` — (a) `elements = [zona del plano, NewStation(zone, "PACK-1", "Mesa 2")]` con `PACK-1`
    existente: 422 `wms.location.code_taken` con `elementIndex = 1`, `elementId = null`, `elementName = "Mesa 2"`, `locationCode = "PACK-1"`;
    (b) `NewStation(zone, "pack 3")` sola: 422 `wms.location.code_invalid` con `elementIndex = 0` y `locationCode = "pack 3"`; (c) una mesa
    ya guardada (con su `id`) que el `PUT` siguiente manda con `newLocation` de código tomado: `elementId` es su id. En los tres casos no
    cambian `locations`, `layout_elements` ni la versión.
  - En `ATakenNewLocationCodeIs422AndLeavesNothing` se agrega la afirmación de `elementIndex = 1` y `locationCode = "pack-3"` para el
    repetido dentro del mismo `PUT` (la segunda mesa choca con la primera).
- GREEN: en `AddStationLocations`, `var code = newLocation.Code ?? warehouse.NextStationLocationCode();`, `AddLocation` con `code`, y el
  `try`/`catch (WmsDomainException exception) when (exception.Code is WmsErrorCodes.LocationCodeTaken or WmsErrorCodes.LocationCodeInvalid)`
  que lanza `LayoutStationLocationCodeException(exception.Code, index, requests[index].Id, requests[index].Name!.Trim(), code, exception)`.
  `<summary>` del handler y de `LayoutElementNewLocationRequest` al día.

**Paso 7 — La lectura `station-locations` (criterios 4, 5 y 6).**
- RED (`WarehouseLayoutApiTests`, integración filtrada por `StationLocations`):
  - `StationLocationsListThePackingBinsByCodeWithTheirElement` — bodega con zona, bins `Packing` `PACK-2`, `PACK-10` y `PACK-1`, un bin de
    almacenamiento `ALM-1`; un `PUT` guarda una mesa atada a `PACK-1`. La respuesta trae, en este orden, `PACK-1` (con el `elementId` de la
    mesa), `PACK-10` y `PACK-2` (orden ordinal, `elementId` nulo); no trae `ALM-1`, la zona, `REC-01`, `EN-MANO` ni las virtuales.
  - `StationLocationsIgnoreTheStatus` — un bin `Packing` puesto `Blocked` por `PUT …/locations/{id}` sigue en `items`.
  - `StationLocationsOfANewWarehouseAreEmpty` — una bodega recién creada (sólo las ubicaciones de la semilla) responde `{ "items": [] }`.
  - `StationLocationsOfAForeignWarehouseOrWithoutPermissionAreForbidden` — un `warehouseId` ajeno con el manager, y la bodega propia con un
    miembro sin `wms.document.read`: 403 las dos (con `authorization.denied` la bodega ajena; sin cuerpo la falta de permiso).
  - `ADocumentReaderCanReadTheStationLocations` — un miembro con sólo `wms.document.read` recibe 200.
  Fallan con 404 (la ruta no existe).
- GREEN: `ListStationLocations.cs` con
  `public sealed record ListStationLocationsQuery(Guid TenantId, Guid WarehouseId) : IQuery<StationLocationsDto>;`,
  `public sealed record StationLocationDto(Guid LocationId, string Code, Guid? ElementId);`,
  `public sealed record StationLocationsDto(IReadOnlyList<StationLocationDto> Items);` y
  `public sealed class ListStationLocationsHandler(IExecutionContext executionContext, WmsAuthorization authorization, IWarehouseRepository warehouses, IWarehouseLayoutReadStore store) : IQueryHandler<ListStationLocationsQuery, StationLocationsDto>`
  con `Task<StationLocationsDto> HandleAsync(ListStationLocationsQuery query, CancellationToken cancellationToken)`: permiso →
  `EnsureOwnedAsync` → `ListLocationsAsync` → `GetLayoutAsync` → `LayoutElementLocations.Accepts(LayoutElementKind.Station, fact.Kind, fact.Role, fact.IsVirtual)`
  → `OrderBy(fact => fact.Code, StringComparer.Ordinal)` → `elementId` por `LayoutBinProjector.ElementByLocation(layout.Elements)`.
  En `LayoutEndpoints.cs`, `layout.MapGet("/station-locations", ListStationLocationsAsync).RequireAuthorization(WmsPermissions.DocumentRead).Produces<StationLocationsDto>().ProducesProblem(StatusCodes.Status403Forbidden);`
  y `private static async Task<IResult> ListStationLocationsAsync(Guid tenantId, Guid warehouseId, IRequestDispatcher dispatcher, CancellationToken cancellationToken)`.
  Registro en `QepServiceCollectionExtensions.cs` junto a `ListLayoutBinsHandler`.

**Paso 8 — La mesa creada aparece en la lectura (criterios 2, 5 y 6 juntos).**
- RED/GREEN en una prueba: `StationLocationsShowTheBinANewStationCreated` — tras el `PUT` de una mesa nueva sin código, `GET …/station-locations`
  trae `MESA-01` con el `elementId` de esa mesa. Debe pasar sin código nuevo; si falla, el defecto está en los pasos 6 o 7.

**Paso 9 — Lo que no cambia (criterio 8).**
- `LocationApiTests.APostedLocationWithATakenCodeHasNoStationExtensions` — `POST …/locations` con un código existente: 422
  `wms.location.code_taken` y el cuerpo **no** trae `elementIndex`, `elementId`, `elementName` ni `locationCode`. Pasa sin cambios: es
  prueba de regresión.
- Al cierre del bloque 3, una corrida filtrada por clase de `WarehouseLayoutApiTests` y `WarehouseLayoutWriteApiTests` (una tras otra) y
  las unitarias de `Modules.Wms.UnitTests` completas; `tests/ArchitectureTests` filtrado por `Wms`.

## 7. Atajos prohibidos

- Asignar `MESA-NN` en el handler, o validar formato y repetido en el handler antes de `AddLocation` para conocer el índice: la regla es
  del agregado `Warehouse`.
- Dejar el `Fits` privado del `PUT` y escribir otro en la lectura nueva: una sola regla, en `LayoutElementLocations`.
- Construir el 422 de D a mano (un `Results.Problem` o un status en el handler) o devolverlo como `validation.failed`: sale de
  `ApiExceptionHandler` con el mismo `code`.
- Tragarse la `WmsDomainException` original: la nueva la lleva como `InnerException`, y el `catch` filtra **sólo** los dos códigos de
  código; los demás errores del dominio siguen saliendo tal cual.
- Pasar `elementIndex` o el nombre del elemento al agregado `Warehouse`.
- Responder 404 con la bodega ajena en la lectura nueva (aunque `ListLocationsHandler` lo haga): es 403.
- Agregar `ElementKinds` como parámetro posicional y tocar los 11 constructores, o escribir el arreglo a mano (`["Rack","Zone",…]`) en
  vez de leerlo del enum.
- Un método nuevo en `IWarehouseLayoutReadStore` o SQL crudo para filtrar las mesas, paginar o filtrar por estado.
- Borrar `[InlineData(null)]` del theory sin escribir la prueba de código nulo válido, o dejar pruebas sin afirmar las extensiones.
- Editar `.cs` con `Set-Content`/`Out-File`, o tocar `Intelligence` del módulo WMS (rama en curso `feature/wms-profile-simulation-contract`).

## 8. Lo que queda al criterio del implementador

- El texto exacto de los mensajes de `LayoutStationLocationCodeException` (en español, tuteando, nombrando mesa y código).
- Si `NextStationLocationCode` usa un bucle `for` como `InsertHandling` o un `HashSet` de códigos; el resultado y la comparación ordinal
  no cambian.
- Los helpers de prueba (por ejemplo una variante de `NewStation` sin código) y cómo se arma el miembro sin `wms.document.read`, reusando lo
  que ya tienen `LayoutTestSupport.cs` y las pruebas de permisos de `WarehouseLayoutApiTests`.
- Si la prueba de JSON del paso 1 usa las opciones de serialización de la API en vez de `JsonSerializerDefaults.Web`, siempre que afirme
  la clave `elementKinds`.
- **Patrón sin ejemplo en el repo:** ningún DTO de WMS tiene hoy una propiedad calculada en el cuerpo de un record posicional. La decide
  el pedido y no es una capa nueva; si al implementarla el serializador o una prueba la tratan distinto de lo esperado (por ejemplo, una
  comparación de records en pruebas), se anota en el comentario de cierre de la tarjeta.
