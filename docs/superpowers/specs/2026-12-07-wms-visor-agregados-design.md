# WMS: agregados del visor de la bodega (Warehouse Studio, sobre la rebanada 1)

Tarjeta `[backend]` de Lulo CRM: <https://trello.com/c/tMGZi9oU>. Rama `feature/wms-visor-agregados`, desde `develop` `1b4c1a807`.
Contrato aprobado por el owner el 2026-12-07 («aprobadas todas», con las recomendaciones). Construye sobre el spec
`2026-12-06-wms-warehouse-layout-viewer-design.md` (tarjeta <https://trello.com/c/5TlXk8TD>, merge `aa7cb2f38`). Plan cerrado: no hay
código de producción en este commit.

## 1. Qué y por qué

Prototipo: maqueta del visor de Warehouse Studio, https://claude.ai/artifact/BSN4bBjiApWK7RPz9cRRMT

Necesidad: https://trello.com/c/hBOTq8Oo

`GET …/wms/warehouses/{warehouseId}/layout/bins` hoy trae `totals: { all, available, occupied, blocked, occupancyPct }`, y `occupied`
suma `Occupied` + `Partial` + `Reserved` (`LayoutBinProjector.TotalsOf`, `LayoutBinProjector.cs:145`). La maqueta pinta datos que la
respuesta no trae (la barra por estado, «Con inventario», «Ocupación por zona», «Requiere atención», «Últimos movimientos» de la ficha y
los filtros «Nivel (corte)» y «Nivel de ocupación»), y el frontend no cuenta en el navegador. Todo lo nuevo es **aditivo y opcional**:
ningún campo publicado cambia de nombre, de tipo ni de significado.

Pedido literal aprobado (resumen fiel de la tarjeta):

> `totals` suma `byDisplayState: { Available, Occupied, Partial, Reserved, Blocked, Inactive, Quarantine }` (cada uno con su estado, sin
> sumar otros) y `withStock` («Con inventario»). `byZone[]`: `{ elementId|locationId, name, kind, locations, occupancyPct }`; el árbol
> necesita lo mismo para pasillos y estanterías. `attention[]`: `{ kind: 'Blocked'|'Quarantine'|'MostOccupiedZone', count, zoneName?,
> displayState? }`. Detalle `GET …/layout/bins/{locationId}`: `recentMovements[]` con fecha y motivo, y `kg` ocupado si ya existe en el
> modelo. Filtros `displayState`, `role`, `zoneId`, `aisleId`, `rackId` multivalor con la clave repetida; filtros nuevos `level` y
> `occupancyBand`. Pivote de `rotationDeg`: `x,z` es la esquina mínima de la huella ya girada. «Actividad del WMS» y `withStock` por
> actividad reciente se difieren a la rebanada 4. Sin cambio: rutas, permiso `wms.document.read`, campos publicados, códigos de error.
> Sin consulta por ubicación (N+1).

### Criterios de aceptación

1. **Conteos por estado exactos y sin sumar.** `totals.byDisplayState` trae siempre los siete estados (también en cero); cada uno cuenta
   sólo las hojas de ese `displayState`, sobre toda la bodega y sin los filtros, igual que el resto de `totals`. La suma de los siete es
   `totals.all`.
2. **`withStock`.** `totals.withStock` = hojas con `units > 0`, sin filtros. `totals.occupancyPct` sigue siendo `withStock / all`.
3. **`byZone`, `byAisle`, `byRack`.** Una entrada por ubicación `Zone`, `Aisle` o `Rack` que tenga al menos una hoja dibujable debajo, con
   cuántas hojas cuelgan de ella, cuántas tienen existencias y su `occupancyPct`, sin filtros. Ordenadas por `path`.
4. **`attention[]`.** `Blocked` y `Quarantine` aparecen sólo si su conteo es mayor que cero; `MostOccupiedZone` aparece sólo si hay una
   zona elegible (§2, D-7). En ese orden.
5. **`recentMovements` en la ficha.** Los 10 movimientos más recientes del ledger que entran o salen de la ubicación, del más nuevo al más
   viejo, con fecha, motivo, cantidad, origen, destino y producto.
6. **Filtros multivalor y los dos nuevos.** Clave repetida = O dentro de la clave; claves distintas = Y (como hoy). `level` corta por nivel
   y `occupancyBand` por franja (§2, D-4 y D-5). Un valor desconocido es 422 `validation.failed` con el campo (`Role`, `DisplayState`,
   `Level`, `OccupancyBand`) en el mapa `errors`.
7. **Forma aditiva.** Los campos de hoy (`items[]` con sus diez campos, `totals.all`, `available`, `occupied`, `blocked`,
   `occupancyPct`, y los veinte campos de la ficha) siguen iguales; `occupied` sigue sumando `Occupied` + `Partial` + `Reserved`.
8. **Aislamiento de tenant intacto.** Bodega ajena o inexistente: 403 `authorization.denied` en las tres lecturas, nunca 404.
9. **Sin N+1.** `/layout/bins` sigue en tres consultas sin importar cuántas ubicaciones haya (todo lo nuevo se calcula en memoria); la
   ficha suma **una** consulta (los movimientos) y conserva una sola lectura a Catalog.

### Decisiones abiertas

Ninguna que bloquee. Las que el contrato dejaba abiertas se resuelven en `Diseño` como «Decisión del spec».

## 2. Diseño

Todo vive en el módulo `Wms`, en la vertical del plano que ya existe: `Modules.Wms.Application/Warehousing/Layout/` (cálculo puro y
casos de uso), `Modules.Wms.Api/LayoutEndpoints.cs` (binding) y las pruebas al lado de las de la rebanada 1. **No hay migración, ni tabla,
ni puerto nuevo, ni permiso, ni código de error.**

| Pieza | Capa | Patrón |
| --- | --- | --- |
| `byDisplayState`, `withStock`, grupos, `attention`, filtros nuevos | Application, `LayoutBinProjector` (función pura, estática) | el mismo de `TotalsOf` y `Filter`: el árbol y los saldos ya están en memoria |
| DTOs nuevos y campos nuevos al final de los records | Application, `LayoutDtos.cs` | records posicionales con el motivo escrito en el XML doc (BFF) |
| Multivalor y `level`/`occupancyBand` | Api (`LayoutEndpoints.ListBinsAsync`) + Application (`ListLayoutBinsQuery`, `ListLayoutBinsValidator`) | arreglo por clave repetida, como `TaxRateEndpoints`; validador FluentValidation con la clave del campo |
| `recentMovements` | Application (`GetLayoutBinHandler`) sobre `IStockReadQueries.ListMovementsAsync` | **reusa** la lectura del ledger de `GET /stock/movements`, con `LocationId` y `Limit` |
| Pivote de `rotationDeg` | Application, XML doc de `LayoutElementDto` | sólo documentación: la escritura del plano (rebanada 2) no existe en esta rama |

**Por qué listas planas `byZone`/`byAisle`/`byRack` y no `occupancy` en cada nodo.** El contrato deja elegir. `/layout/bins` no tiene
nodos: tiene hojas (`items`) y totales. Los pasillos no son elementos del plano (`LayoutElementKind` es `Rack`, `Zone`, `Dock`), así que un
`occupancy` en `LayoutElementDto` dejaría fuera a los pasillos y obligaría a `GET /layout` a leer saldos (hoy no lo hace: es sólo
geometría). Tres listas con **el mismo record** (`LayoutGroupOccupancyDto`) mantienen todo lo que depende de existencias en una sola
respuesta, calculado en la misma pasada en memoria, y la pantalla dibuja la barra de zona y el nodo del árbol con la misma forma. El motivo
va en el XML doc del DTO.

**Decisiones del spec** (lo que el contrato dejaba abierto o choca con el código; ninguna cambia un campo publicado):

- **D-1. `byDisplayState` es un objeto con siete propiedades, no una lista de rebanadas.** El contrato aprobado pide el objeto. Es de
  tamaño fijo y viaja completo en cero (criterio de `ReportStatusSliceDto`). Las claves salen en camelCase (`available`, `occupied`…),
  como toda propiedad de la API; los valores de `displayState` en `items` siguen siendo el nombre del enum (`Available`).
- **D-2. Los grupos van en la raíz de `LayoutBinsDto`**, junto a `totals` (`byZone`, `byAisle`, `byRack`, `attention`), no dentro de
  `totals`: `totals` son números de toda la bodega; los grupos son colecciones.
- **D-3. Forma de un grupo:** `{ locationId, elementId, code, name, kind, role, locations, withStock, occupancyPct }`. `Location` no tiene
  nombre (sólo `Code`), así que `name` = nombre del elemento del plano atado a esa ubicación, o el `code` si no tiene elemento; `elementId`
  es nulo en ese caso. `kind` = `LocationKind` (`Zone`, `Aisle`, `Rack`). Se agregan `code`, `role` y `withStock` a lo pedido: la maqueta
  colorea la barra de zona por rol (`WS.ROLES[x.z.role]`) y muestra «Con inventario» por zona; sin ellos la pantalla tendría que cruzar con
  `GET /locations`. `occupancyPct` = `withStock / locations · 100` a un decimal, **la misma fórmula que `totals.occupancyPct`** (mismo
  nombre, mismo significado en la misma respuesta). La maqueta promedia la ocupación de cada bin; si el owner quiere ese promedio, es un
  campo nuevo, no un cambio de éste.
- **D-4. `occupancyBand`**: `Low` (0 < `occupancyPct` < 50), `Mid` (50 ≤ `occupancyPct` < 90), `High` (`occupancyPct` ≥ 90), sobre el
  `occupancyPct` de la hoja (`LayoutDisplayStates.OccupancyPct`). Sale de la maqueta: el filtro «Nivel de ocupación» tiene
  `low` 1–49 %, `mid` 50–89 % y `high` 90–100 %. Una hoja vacía (0 %) no cae en ninguna franja: para eso está `onlyEmpty`. Un solo valor
  por consulta (la maqueta elige un chip). Enum nuevo `LayoutOccupancyBand` en Application; nombre exacto o 422 `OccupancyBand`.
- **D-5. `level`**: entero ≥ 1, compara con `LayoutLeaf.Level` (el nivel 1-based que ya calcula el proyector; un bin de piso o un muelle es
  nivel 1). Es el «Nivel (corte)» de la maqueta (chips `N1`…`Nmax`, igualdad). Un solo valor. `level < 1` → 422 `Level`. La maqueta deja
  visibles los bins de piso al cortar; eso es dibujo: la pantalla los tiene por la geometría de `GET /layout`, y `items` sólo responde qué
  hojas cumplen.
- **D-6. Multivalor.** `displayState`, `role`, `zoneId`, `aisleId` y `rackId` pasan a arreglos (`?displayState=Reserved&displayState=Blocked`).
  Un valor suelto sigue funcionando igual (un arreglo de uno), así que los clientes viejos no notan nada. Sólo clave repetida, no comas
  (como `TaxRateEndpoints`). La validación de `role` y `displayState` sigue con `RuleFor` sobre la lista entera (no `RuleForEach`), para
  que la clave del 422 siga siendo `Role` / `DisplayState` y no `DisplayState[1]`: es lo que ya prueba `AnUnknownRoleOrStateIs422WithItsField`.
- **D-7. `attention`**: `{ kind, count, displayState, zoneId, zoneName, occupancyPct }`. `Blocked` → `count` = `byDisplayState.blocked`,
  `displayState` = `Blocked`. `Quarantine` → igual con `Quarantine`. `MostOccupiedZone` → la entrada de `byZone` con `locations ≥ 20` y
  mayor `occupancyPct` (> 0); desempate: más `locations`, luego `code` ordinal; `count` = su `withStock`, más `zoneId`, `zoneName`
  (= `name` del grupo) y `occupancyPct`. El umbral de 20 es el de la maqueta (`zb.filter((x) => x.st.n >= 20)`): una zona de tres bins con
  dos ocupados no es noticia. Va como constante con nombre (`MostOccupiedZoneMinLocations`) y su origen en el comentario. Se agregan
  `zoneId` (la pantalla filtra o selecciona la zona por id, no por nombre) y `occupancyPct` (la maqueta escribe «es la más ocupada: N %»).
  Las entradas en cero se omiten: es una lista de avisos, no una colección de tamaño fijo, y la pantalla no necesita conocer el enum para
  dibujar «nada que atender».
- **D-8. `recentMovements` reusa `IStockReadQueries.ListMovementsAsync`** con `MovementFilter(TenantId, WarehouseId, LocationId, Limit: 10)`:
  ya filtra «origen o destino» por ubicación (`IX_stock_movements_from_location` / `_to_location`), ordena por `occurred_at DESC, id DESC`
  y trae origen, destino, motivo, lote y variante. Forma: `{ id, occurredAt, reason, quantity, fromLocationCode, toLocationCode, variantId,
  productName, variantCode, lotCode }`. Sin dirección `In`/`Out`: `MovementRow` trae códigos y no ids, y el código sólo es único por
  bodega (`IX_locations_warehouse_code`); calcular la dirección comparando códigos podría mentir, y agregar ids a `MovementRow` toca la
  lectura de `GET /stock/movements` sin necesidad. La pantalla escribe «desde → hacia», como la historia de existencias. El producto sale de
  la **misma** llamada a Catalog de la ficha (variantes de saldos y de movimientos juntas). Sin ventana de fechas: como
  `GET /stock/movements?locationId=`, recorre las particiones por los índices de ubicación con `LIMIT 11`.
- **D-9. El permiso de la ficha sigue siendo `wms.document.read`**, aunque `GET /stock/movements` pide `wms.stock.read`. El contrato fija
  el permiso, y la ficha ya muestra existencias con `wms.document.read` desde la rebanada 1; son los movimientos de **esa** ubicación, no
  la búsqueda del ledger. Se registra en el cierre.
- **D-10. `kg` ocupado queda fuera.** No existe en el modelo: `Location` sólo tiene la capacidad (`Capacity.MaxWeightKg`), los saldos no
  guardan peso y `VariantLogisticsProfile.WeightKg` existe pero nada en el código dice si es por unidad base ni lo multiplica por una
  cantidad (sólo lo guardan `UpdateVariantProfile` y `VariantProfileDtoMapper`). Derivarlo sería inventar esa semántica. Si el owner lo
  quiere, es otra tarjeta que fije qué es `WeightKg`.
- **D-11. Pivote de `rotationDeg`**: se documenta en el XML doc de `LayoutElementDto`: `X` y `Z` son la esquina mínima (menor x, menor z)
  del rectángulo que ocupa el elemento **ya girado** `RotationDeg` sobre el eje vertical; `WidthM` y `DepthM` son las medidas del elemento
  sin girar. La escritura del plano (rebanada 2) **no existe en esta rama** (`WarehouseLayout` sólo tiene `Create` del edificio y
  `LayoutElement` no tiene fábrica), así que no hay nada que escribir: la rebanada 2 hereda la regla del doc.
- **D-12. Fuera:** «Actividad del WMS» y cualquier conteo por actividad reciente (rebanada 4); «posiciones sin ubicación en el WMS»
  (`unlinked` de la maqueta), que no está en el contrato.

**Alternativas descartadas.**

- *`occupancy` en cada `LayoutElementDto` de `GET /layout`*: deja fuera a los pasillos y mete saldos en la lectura de geometría.
- *Endpoint nuevo `GET …/layout/summary`*: el contrato aprobado pone los agregados en `/layout/bins`, y una segunda llamada duplicaría las
  tres consultas.
- *SQL nuevo en `IWarehouseLayoutReadStore` para los movimientos*: duplica `StockReadQueries.ListMovementsAsync`, que ya hace lo mismo.
- **Camino corto descartado:** contar en el handler con LINQ suelto (o devolver `items` sin filtrar y que el frontend agrupe). No: la
  lógica de agregación iría en el caso de uso en vez de la función pura que ya tiene `TotalsOf` y sus pruebas, y el frontend contaría,
  que el contrato prohíbe.

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
| --- | --- |
| Agregados puros sobre las hojas | `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/LayoutBinProjector.cs` (`TotalsOf`, `Filter`) |
| Colección de tamaño fijo en cero, con el motivo en el doc | `src/Modules/Reporting/Modules.Reporting.Application/QuotationsReportSummary.cs` (`ReportStatusSliceDto`) |
| Filtro multivalor por clave repetida | `src/Modules/Catalog/Modules.Catalog.Api/TaxRateEndpoints.cs` (`ListTaxRatesAsync`, `string[]? type`) y `src/Modules/Scheduling/Modules.Scheduling.Api/SchedulingEndpoints.cs` (`[FromQuery] Guid[]? resourceIds`) |
| Validación de un texto de query contra un enum, con la clave del campo | `src/Modules/Wms/Modules.Wms.Application/Warehousing/Layout/LayoutQueries.cs` (`ListLayoutBinsValidator`, `LayoutEnumNames`) |
| Leer los movimientos de una ubicación | `src/Modules/Wms/Modules.Wms.Application/Inventory/ListStockMovements.cs` (`ListStockMovementsHandler` → `IStockReadQueries.ListMovementsAsync`) |
| Pruebas unitarias del proyector | `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/LayoutBinProjectorTests.cs` |
| Pruebas unitarias de un validador de query | `tests/Modules/Wms/Modules.Wms.UnitTests/Productivity/GetMyProductivityValidatorTests.cs` |
| Pruebas HTTP del visor | `tests/Modules/Wms/Modules.Wms.IntegrationTests/WarehouseLayoutApiTests.cs` (`ArrangePlanAsync`, `StockAsync`, `PostAsync(Batch(Entry(…)))` de `WmsLedgerSeeding`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: **BFF** (la forma la decide la pantalla y el motivo va en el DTO; colecciones de tamaño fijo
  completas en cero; enums por nombre; el 422 de validación con el mapa `errors`).
- `CLAUDE.md` § Convenciones: **aislamiento de tenant en doble capa, 403 nunca 404** (`WmsAuthorization.EnsureAsync` +
  `WmsWarehouseFilter.EnsureOwnedAsync`, sin cambios).
- `CLAUDE.md` § Convenciones: **texto libre de la query con validador de FluentValidation**; ningún status a mano en el handler.
- `CLAUDE.md` § Reglas duras: **TDD con RED y GREEN literales**, **no inventar** (D-10), **la autoridad es el código**, commits con
  `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Ejecución de planes por bloques y § Verificación: el implementador corre pruebas **filtradas por nombre**; el gate
  (`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama.
- `CLAUDE.md` § Gotchas: editar `.cs` con la herramienta de edición, nunca `Set-Content` (mojibake); `dotnet build | tail` esconde el
  exit code.
- `.claude/rules/wms.md`: **`stock_movements` particionada por mes de `occurred_at`** (un `SELECT` sin `occurred_at` recorre todas las
  particiones: se acepta con `LIMIT` y los índices por ubicación, D-8); **el ledger es inmutable** (las pruebas siembran movimientos por
  `IInventoryLedger`, nunca con `UPDATE`/`DELETE`).
- `.claude/rules/pruebas-y-entorno-local.md`: **la lógica nueva se prueba con unitarias**; Postgres sólo para lo que toca la base o el
  HTTP (binding multivalor, movimientos reales, 403, N+1). En esta máquina, `$env:Seed__Enabled = "false"` para la integración.
- `docs/atajos.md` del plugin `qcode-dev-ai`: lista base de atajos (§7).

## 5. Archivos

Producción (todo en `src/Modules/Wms/`):

- `Modules.Wms.Application/Warehousing/Layout/LayoutDtos.cs` — campos nuevos al final de `LayoutBinTotalsDto` y `LayoutBinsDto` y
  `LayoutBinDetailDto`; records nuevos `LayoutDisplayStateCountsDto`, `LayoutGroupOccupancyDto`, `LayoutAttentionDto`,
  `LayoutBinMovementDto`; XML doc del pivote en `LayoutElementDto` y el motivo BFF de cada record nuevo.
- `Modules.Wms.Application/Warehousing/Layout/LayoutDisplayState.cs` — enum `LayoutOccupancyBand` (`Low`, `Mid`, `High`) y
  `LayoutDisplayStates.BandOf(decimal occupancyPct)`.
- `Modules.Wms.Application/Warehousing/Layout/LayoutBinProjector.cs` — `LayoutLeaf` gana `ZoneId`, `AisleId`, `RackId`; `LayoutBinFilter`
  pasa a conjuntos y gana `Level` y `OccupancyBand`; `TotalsOf` gana `byDisplayState` y `withStock`; nuevos `GroupsOf` y `AttentionOf`.
- `Modules.Wms.Application/Warehousing/Layout/LayoutQueries.cs` — `ListLayoutBinsQuery` con listas, `Level` y `OccupancyBand`; validador
  de listas y de los dos filtros nuevos; `ListLayoutBinsHandler` arma grupos y avisos; `LayoutLeaves.LoadAsync` devuelve también los
  nombres de los elementos; `GetLayoutBinHandler` agrega `recentMovements` por `IStockReadQueries`.
- `Modules.Wms.Api/LayoutEndpoints.cs` — `ListBinsAsync` recibe arreglos, `level` y `occupancyBand`.

Pruebas:

- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/LayoutBinProjectorTests.cs` — totales por estado, `withStock`, grupos, avisos,
  filtros multivalor, `level` y franja.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/LayoutDisplayStateTests.cs` — límites de `BandOf`.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/ListLayoutBinsValidatorTests.cs` (nuevo) — listas con un valor malo, `Level`,
  `OccupancyBand`, y las claves del error.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/WarehouseLayoutApiTests.cs` — forma aditiva por HTTP, binding con clave repetida,
  filtros nuevos y 422, `recentMovements` con el ledger real, 403 de la ficha con movimientos, y la prueba de 5.000 ubicaciones con los
  grupos.

Documentación (en `develop`, al mergear, no en la rama): fila del visor en `docs/estado.md` y entrada del registro del mes.

## 6. Pasos

Tres bloques, un implementador por bloque (CLAUDE.md § Ejecución de planes). Cada paso es un commit. Los RED que fallan por compilación se
evidencian con `dotnet build tests/Modules/Wms/Modules.Wms.UnitTests` (o el proyecto de integración) sin levantar contenedores. Las
unitarias se corren con `--filter "FullyQualifiedName~<NombreDeLaPrueba>"`; la integración, filtrada por nombre de prueba y en primer
plano, con `$env:Seed__Enabled = "false"`.

### Bloque A — agregados puros (sólo unitarias)

**A1. Conteos por estado y `withStock`.**

- RED: en `LayoutBinProjectorTests`, `TotalsBreakDownEverySevenStatesWithoutAddingThemAndCountTheLeavesWithStock`: hojas en `Available`,
  `Occupied`, `Partial`, `Reserved` (dos), `Blocked`, `Inactive` y `Quarantine` (una con existencias); afirma
  `totals.ByDisplayState.Reserved == 2`, `Partial == 1`, `Occupied == 1`, cada uno de los otros `== 1`, la suma de los siete `== All`,
  `Occupied` (el viejo) `== 4`, y `WithStock` = hojas con `Units > 0`. Y `TotalsOfNoLeavesAreZero` amplía: `ByDisplayState` con los siete
  en 0 y `WithStock == 0`. Falla por compilación (no existen las propiedades).
- GREEN: en `LayoutDtos.cs`

  ```csharp
  public sealed record LayoutDisplayStateCountsDto(
      int Available, int Occupied, int Partial, int Reserved, int Blocked, int Inactive, int Quarantine);

  public sealed record LayoutBinTotalsDto(
      int All, int Available, int Occupied, int Blocked, decimal OccupancyPct,
      LayoutDisplayStateCountsDto ByDisplayState, int WithStock);
  ```

  y en `LayoutBinProjector.TotalsOf` los siete conteos y `withStock` (la variable local que ya existe).

**A2. Zona, pasillo y estantería de cada hoja; grupos.**

- RED: `EachLeafKnowsItsNearestZoneAisleAndRack` (con el `Warehouse` de la prueba: `Bin1A` → `Zone`, `Aisle`, `Rack`; `Floor` → `Zone`,
  pasillo y estantería nulos). `GroupsCountTheLeavesUnderEachZoneAisleAndRackWithTheirOccupancy`: con stock en `Bin1A` y `Floor`, afirma
  una zona con `Locations == 4`, `WithStock == 2`, `OccupancyPct == 50`; un pasillo y una estantería con `Locations == 3`, `WithStock == 1`,
  `OccupancyPct == 33.3`; `Name` = nombre del elemento (`"Zona Z"`) y `ElementId` del elemento; la estantería sin nombre de elemento
  usa su `Code`. `GroupsSkipNodesWithoutDrawableLeavesAndComeOrderedByPath`: un pasillo sin hojas no sale; el orden es por `Path`.
- GREEN:

  ```csharp
  internal sealed record LayoutLeaf(/* los once de hoy */, Guid? ZoneId, Guid? AisleId, Guid? RackId);

  public sealed record LayoutGroupOccupancyDto(
      Guid LocationId, Guid? ElementId, string Code, string Name, string Kind, string Role,
      int Locations, int WithStock, decimal OccupancyPct);

  internal sealed record LayoutGroups(
      IReadOnlyList<LayoutGroupOccupancyDto> ByZone,
      IReadOnlyList<LayoutGroupOccupancyDto> ByAisle,
      IReadOnlyList<LayoutGroupOccupancyDto> ByRack);

  public static LayoutGroups GroupsOf(
      IReadOnlyList<LayoutLeaf> leaves,
      IReadOnlyList<LayoutLocationFact> locations,
      IReadOnlyDictionary<Guid, LayoutElementDto> elementByLocation);
  ```

  `Project` llena `ZoneId`/`AisleId`/`RackId` con el ancestro más cercano de ese `LocationKind` en el recorrido que ya hace. El porcentaje
  usa el mismo redondeo que `TotalsOf` (un decimal, `AwayFromZero`); conviene extraer ese cálculo a un helper privado del proyector y
  que `TotalsOf` lo use también. La prueba construye `elementByLocation` con `LayoutElementDto` del rack y de la zona.

**A3. Avisos.**

- RED: `AttentionListsBlockedAndQuarantineOnlyWhenThereAreAny` (con 0 bloqueadas no hay entrada `Blocked`; con 2 hay `{ Kind:
  "Blocked", Count: 2, DisplayState: "Blocked" }`; igual `Quarantine`; el orden es `Blocked`, `Quarantine`, `MostOccupiedZone`).
  `TheMostOccupiedZoneNeedsTwentyLocationsAndSomeStock`: zona de 3 hojas al 100 % no sale; zona de 20 hojas con 10 ocupadas sale con
  `Count == 10`, `ZoneId`, `ZoneName`, `OccupancyPct == 50`; ninguna zona con existencias → sin entrada. `TheMostOccupiedZoneTieGoesToMoreLocationsThenCode`.
- GREEN:

  ```csharp
  public sealed record LayoutAttentionDto(
      string Kind, int Count, string? DisplayState, Guid? ZoneId, string? ZoneName, decimal? OccupancyPct);

  internal const int MostOccupiedZoneMinLocations = 20; // umbral de la maqueta (zonas con n >= 20)

  public static IReadOnlyList<LayoutAttentionDto> AttentionOf(LayoutBinTotalsDto totals, IReadOnlyList<LayoutGroupOccupancyDto> byZone);
  ```

  `Kind` sale de un enum `LayoutAttentionKind { Blocked, Quarantine, MostOccupiedZone }` (por nombre, como `LayoutDisplayState`).

**A4. Filtros multivalor, nivel y franja.**

- RED: en `LayoutDisplayStateTests`, `TheOccupancyBandFollowsThePrototypeThresholds` (`[Theory]`: 0 → `null`, 0.1 y 49.9 → `Low`, 50 y
  89.9 → `Mid`, 90 y 100 → `High`). En `LayoutBinProjectorTests`: `RepeatedValuesOfAFilterAreOrAndDifferentFiltersAreAnd`
  (`DisplayStates = {Occupied, Blocked}` trae las dos; con `RackIds = {Rack}` además, sólo las de la estantería);
  `TheLevelFilterKeepsOnlyThatLevel` (`Level = 2` → `Bin2A`; `Level = 1` → `Bin1A`, `Bin1B` y `Floor`);
  `TheOccupancyBandFilterUsesTheLeafPercent` (bin de 10 con 4 → `Low`; 6 → `Mid`; 9 → `High`; vacío en ninguna). Las pruebas de
  filtros de hoy (`FiltersByTheAncestorAReturnOnlyWhatHangsFromIt`, `FiltersByRoleStateVariantAndStock`) se ajustan a la forma de conjunto
  sin cambiar lo que afirman.
- GREEN:

  ```csharp
  public enum LayoutOccupancyBand { Low, Mid, High }

  public static LayoutOccupancyBand? BandOf(decimal occupancyPct); // en LayoutDisplayStates

  internal sealed class LayoutBinFilter
  {
      public IReadOnlyCollection<Guid> ZoneIds { get; init; } = [];
      public IReadOnlyCollection<Guid> AisleIds { get; init; } = [];
      public IReadOnlyCollection<Guid> RackIds { get; init; } = [];
      public IReadOnlyCollection<LocationRole> Roles { get; init; } = [];
      public IReadOnlyCollection<LayoutDisplayState> DisplayStates { get; init; } = [];
      public Guid? VariantId { get; init; }
      public bool OnlyWithStock { get; init; }
      public bool OnlyEmpty { get; init; }
      public int? Level { get; init; }
      public LayoutOccupancyBand? OccupancyBand { get; init; }
  }
  ```

  Conjunto vacío = sin filtro. Dentro de un conjunto, O; entre filtros, Y.

Revisión del bloque A.

### Bloque B — contrato HTTP de `/layout/bins` y de la ficha

**B1. Validador.**

- RED: `ListLayoutBinsValidatorTests` (nuevo): `ASingleUnknownValueAmongValidOnesFailsWithTheFieldKey` (`DisplayState = ["Blocked",
  "Nope"]` → error con `PropertyName == "DisplayState"`; igual `Role`); `NumbersAndOtherCasingAreNotStates` (`["3"]`, `["blocked"]`);
  `LevelMustBePositive` (0 → `Level`); `TheOccupancyBandMustBeAKnownName` (`"low"`, `"Full"` → `OccupancyBand`; `"Mid"` válido);
  `NoFiltersIsValid`. Falla por compilación (la query no tiene listas ni los campos nuevos).
- GREEN:

  ```csharp
  public sealed record ListLayoutBinsQuery(
      Guid TenantId,
      Guid WarehouseId,
      IReadOnlyList<Guid> ZoneIds,
      IReadOnlyList<Guid> AisleIds,
      IReadOnlyList<Guid> RackIds,
      IReadOnlyList<string> Roles,
      IReadOnlyList<string> DisplayStates,
      Guid? VariantId,
      bool OnlyWithStock,
      bool OnlyEmpty,
      int? Level,
      string? OccupancyBand) : IQuery<LayoutBinsDto>;
  ```

  En el validador, `RuleFor(q => q.Roles).Must(all known).OverridePropertyName("Role")` y lo mismo con `DisplayState`; `Level`
  `GreaterThan(0)` cuando viene; `OccupancyBand` con `LayoutEnumNames.TryParse<LayoutOccupancyBand>`.

**B2. El handler arma la respuesta nueva.**

- GREEN directo de B1 (el handler deja de compilar con la query nueva, y ese es su RED): `ListLayoutBinsHandler` parsea las listas a
  `LayoutBinFilter`, y responde

  ```csharp
  public sealed record LayoutBinsDto(
      IReadOnlyList<LayoutBinDto> Items,
      LayoutBinTotalsDto Totals,
      IReadOnlyList<LayoutGroupOccupancyDto> ByZone,
      IReadOnlyList<LayoutGroupOccupancyDto> ByAisle,
      IReadOnlyList<LayoutGroupOccupancyDto> ByRack,
      IReadOnlyList<LayoutAttentionDto> Attention);
  ```

  `LayoutLeaves.LoadAsync` pasa a devolver `LayoutView(IReadOnlyList<LayoutLocationFact> Locations, IReadOnlyDictionary<Guid,
  LayoutElementDto> ElementByLocation, IReadOnlyList<LayoutLeaf> Leaves)` con las **mismas tres consultas**, y lo usan los dos handlers.

**B3. Binding de la clave repetida.**

- RED (integración, en `WarehouseLayoutApiTests`): `RepeatedKeysFilterWithOrAndDifferentKeysWithAnd`: con `Bin1A` ocupado y `BinA`
  bloqueado, `?displayState=Occupied&displayState=Blocked` trae las dos; `?rackId={Rack}&displayState=Occupied&displayState=Blocked` sólo
  `Bin1A`; `?zoneId={Zone}&zoneId={Guid.NewGuid()}` trae las cuatro de la zona. Y en `AnUnknownRoleOrStateIs422WithItsField` se suman
  `?displayState=Blocked&displayState=Nope` → `DisplayState`, `?level=0` → `Level`, `?occupancyBand=Full` → `OccupancyBand`. Falla en
  rojo de compilación del proyecto de API si se escribe con B2 a medias; si no, falla en 200 con un solo filtro aplicado.
- GREEN: en `LayoutEndpoints.ListBinsAsync`

  ```csharp
  [FromQuery] Guid[]? zoneId, [FromQuery] Guid[]? aisleId, [FromQuery] Guid[]? rackId,
  [FromQuery] string[]? role, [FromQuery] string[]? displayState,
  Guid? variantId, bool? onlyWithStock, bool? onlyEmpty, int? level, string? occupancyBand
  ```

  y `?? []` al armar la query. Comentario de una línea: clave repetida, no comas (como `TaxRateEndpoints`).

**B4. Forma aditiva, grupos y avisos por HTTP.**

- RED: `TheTotalsKeepTheirFieldsAndAddEachStateTheGroupsAndTheAttention`: con el plan de `ArrangePlanAsync`, stock en `Bin1A` (4) y
  `Bin2A` (2), `BinA` bloqueado: `totals.all/available/occupied/blocked/occupancyPct` igual que en
  `TheTotalsCountTheWholeWarehouseAndAFilterOnlyNarrowsTheItems`; `totals.byDisplayState` con las siete claves camelCase y
  `blocked == 1`; `totals.withStock == 2`; `byZone` con la zona `A` y `name == "Zona A"`; `byAisle` con `AI-01`; `byRack` con `RK-1` y
  `name == "Estantería 1"`; `attention[0].kind == "Blocked"` con `count == 1`; cada `items[]` con sus diez campos de hoy.
  `TheLevelAndOccupancyBandFiltersNarrowTheItems`: `?level=2` → `Bin2A`; `?occupancyBand=Low` → `Bin1A` (4 de 10).
  `FiveThousandLocationsAnswerFromTheSameThreeQueries` (la de hoy) suma `byRack` con `RK-1` y `locations == 5003`.
- GREEN: lo de B2 y B3; si algo falla aquí es el armado del handler.

**B5. `recentMovements` en la ficha.**

- RED: `TheDetailListsTheTenMostRecentMovementsNewestFirst`: `PostAsync(factory, Batch(s, Entry(s, s.Supplier, Available, Bin1A,
  Available, 4, reason: Receipt, occurredAt: now - 3 h)))`, luego un movimiento `Bin1A → Bin1B` con `InternalMove` (now − 2 h) y once
  más hacia `Bin1A` (now − 1 h + i s); afirma `recentMovements.Length == 10`, ordenados por `occurredAt` descendente, el primero con
  `reason` y `fromLocationCode`/`toLocationCode` correctos, `productName` y `variantCode` de Catalog, y que el `Receipt` viejo no viene
  (quedó fuera del límite). `TheDetailOfABinWithoutMovementsHasAnEmptyList`. La prueba de 403 de bodega ajena de las tres lecturas
  (`AWarehouseThatIsNotTheTenantsIsForbiddenOnTheThreeReads`) sigue sin cambios y en verde. Falla por compilación
  (`LayoutBinDetailDto` sin `RecentMovements`).
- GREEN:

  ```csharp
  public sealed record LayoutBinMovementDto(
      Guid Id, DateTimeOffset OccurredAt, string Reason, decimal Quantity,
      string FromLocationCode, string ToLocationCode,
      Guid VariantId, string? ProductName, string? VariantCode, string? LotCode);

  public sealed record LayoutBinDetailDto(/* los veinte de hoy */, IReadOnlyList<LayoutBinMovementDto> RecentMovements);

  internal const int RecentMovementsLimit = 10; // en GetLayoutBinHandler
  ```

  `GetLayoutBinHandler` recibe `IStockReadQueries` y llama `ListMovementsAsync(new MovementFilter(query.TenantId, query.WarehouseId,
  null, query.LocationId, null, null, null, null, null, null, null, RecentMovementsLimit), ct)` **después** de comprobar la bodega y la
  hoja (el 404 sigue antes de leer el ledger). La llamada a Catalog junta las variantes de saldos y movimientos en un solo
  `GetVariantsAsync`.

Revisión del bloque B.

### Bloque C — documentación del contrato

**C1. Pivote de `rotationDeg` y motivos BFF.**

- No hay prueba que lo afirme (es XML doc). El cambio: XML doc de `LayoutElementDto` con la regla de D-11; XML doc de
  `LayoutDisplayStateCountsDto`, `LayoutGroupOccupancyDto`, `LayoutAttentionDto` y `LayoutBinMovementDto` con el motivo de pantalla (D-1,
  D-3, D-7, D-8), y de `LayoutBinTotalsDto` aclarando que `Occupied` sigue sumando tres estados y que `ByDisplayState` los separa. Commit
  `docs(wms): …`. Al cerrar, la clase completa `WarehouseLayoutApiTests` y `LayoutBinProjectorTests` una vez (fin de bloque).

## 7. Atajos prohibidos

Lista base del plugin (`docs/atajos.md`): lógica en la capa equivocada, duplicar en vez de reusar, saltarse la abstracción, código sin
prueba o pruebas que no afirman, silenciar errores o avisos, valores fijos que van en configuración, copiar y pegar. En esta tarjeta, en
concreto:

- Contar, agrupar o elegir la zona más ocupada en el handler o en el endpoint: va en `LayoutBinProjector`, puro y con prueba unitaria.
- Escribir otro SQL de movimientos en `IWarehouseLayoutReadStore` o en el handler: se reusa `IStockReadQueries.ListMovementsAsync`.
- Una consulta por zona, pasillo, estantería o ubicación (N+1): todo sale de las tres consultas de hoy.
- Cambiar el significado de `totals.occupied` u `occupancyPct`, renombrar un campo publicado o reordenar los parámetros de un record ya
  publicado: los campos nuevos van **al final** de los records.
- `RuleForEach` en `role`/`displayState` (cambia la clave del 422 a `DisplayState[1]`) o un `Enum.TryParse` suelto que acepte números o
  minúsculas: se usa `LayoutEnumNames.TryParse`.
- Calcular un peso con `VariantLogisticsProfile.WeightKg` (D-10) o una dirección comparando códigos (D-8).
- Omitir un estado en cero en `byDisplayState`.
- Poner el umbral 20 o el límite 10 como números sueltos: constantes con nombre y su origen.
- Sembrar movimientos con `INSERT`/`UPDATE` a mano en `wms.stock_movements`: por el ledger (`WmsLedgerSeeding.PostAsync`).
- Tocar `docs/estado.md` en la rama.

## 8. Lo que queda al criterio del implementador

- Nombres de los helpers privados del proyector y si `GroupsOf`/`AttentionOf` viven en `LayoutBinProjector` o en un archivo hermano
  (`LayoutBinAggregates.cs`) del mismo namespace, mientras sean funciones puras con sus pruebas.
- El nombre del record intermedio que devuelve `LayoutLeaves.LoadAsync` (`LayoutView` en este spec).
- Cómo se arma el árbol de pruebas para la zona de 20 hojas (`Loc` en bucle o un ayudante nuevo en la clase de prueba).
- El orden interno de los campos de los records **nuevos** (los publicados no se reordenan).
- Si `AttentionOf` recibe `LayoutBinTotalsDto` o los conteos sueltos.
