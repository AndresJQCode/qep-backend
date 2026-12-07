# WMS: plano de la bodega y estado de las ubicaciones para el visor (Warehouse Studio, rebanada 1)

Tarjeta `[backend]` de Lulo CRM: <https://trello.com/c/5TlXk8TD>. Necesidad: <https://trello.com/c/hBOTq8Oo>. Contrato aprobado por el
owner el 2026-12-06 (D1 a D10, sin decisiones pendientes). Rama `feature/wms-warehouse-layout`, desde `develop` `5afcb2e33`. Habilita la
tarjeta `[frontend]` <https://trello.com/c/Y5TYTaSA>; la esperan por la geometría las rebanadas 2, 3 y 4.

## 1. Pedido literal (descripción de la tarjeta, contrato aprobado)

> `GET /warehouses/{warehouseId}/layout`, permiso `wms.document.read`. Responde `{ version, building, elements }`.
> `building: { widthM, lengthM, heightM } | null`; `null` = la bodega todavía no tiene plano.
> `elements[]`: `{ id, kind, locationId, name, x, z, widthM, depthM, heightM, rotationDeg, levels, positions }`. `kind`: `Rack`, `Zone`,
> `Dock`. `x` y `z` en metros desde la esquina del edificio. `locationId`, `levels` y `positions` pueden ser nulos.
>
> `GET /warehouses/{warehouseId}/layout/bins`, permiso `wms.document.read`. Responde `{ items, totals }`.
> `items[]`: `{ locationId, code, elementId, level, position, role, displayState, occupancyPct, units, handlingUnitCount }`.
> `displayState` lo decide el backend: `Available`, `Occupied`, `Partial`, `Reserved`, `Blocked`, `Inactive`, `Quarantine`.
> `totals`: `{ all, available, occupied, blocked, occupancyPct }`. La pantalla no cuenta nada.
> Filtros por query, todos opcionales: `zoneId`, `aisleId`, `rackId`, `role`, `displayState`, `variantId`, `onlyWithStock`, `onlyEmpty`.
>
> Detalle de una ubicación (productos, cantidades y placas): si la lectura de existencias ya filtra por `locationId`, se reutiliza sin
> cambios; si no, `GET /warehouses/{warehouseId}/layout/bins/{locationId}`.
>
> Datos: geometría nueva, aditiva (el `Up` no borra nada). Si vive en `Location` o en tabla propia lo decide el spec del backend.
> Errores: bodega ajena o inexistente responde 403 `authorization.denied`. Ninguno nuevo. No cambia: `Location`, sus rutas y permisos.
>
> Criterios: sin plano → `building: null` y `elements: []`; con plano, cada ubicación hoja dibujable sale una vez en `/layout/bins` con su
> `elementId`, nivel y posición; `totals` coincide con los `items` sin filtrar y un filtro devuelve sólo lo que cumple; `Blocked` →
> `Blocked`, rol `Quarantine` → `Quarantine`, sin existencias → `Available`; 5.000 ubicaciones sin una consulta por ubicación.
> Fuera: escribir el plano y generar estanterías (2), equipos (3), eventos en vivo (4).

## 2. Lo que hay hoy (verificado en `develop` `5afcb2e33`)

| Pieza | Dónde | Qué hace |
| --- | --- | --- |
| Ubicación | `Modules.Wms.Domain/Warehousing/Location.cs` | árbol `Kind` (`Zone`, `Aisle`, `Rack`, `Level`, `Bin`, `Dock`, `Virtual`), `Role`, `Status` (`Active`/`Blocked`/`Counting`), `Capacity.MaxUnits`, `Path`; sin geometría |
| Lectura de ubicaciones | `LocationEndpoints.cs`, `ListLocationsHandler` | `GET /warehouses/{id}/locations` con `wms.document.read`; **no se toca** |
| Lectura de existencias | `StockEndpoints.cs` `GET /stock?locationId=` sobre `wms.v_stock_rows` | filtra por ubicación pero **no devuelve la placa** (`StockBalanceRow` no trae `handling_unit_id`) |
| 403 de bodega ajena | `WmsWarehouseFilter.EnsureOwnedAsync` | el mismo que usa `GET /tasks/summary` |
| Saldos | `wms.stock_balances` (`on_hand`, `reserved`, `handling_unit_id`, `warehouse_id`) | clave con lote, estado y placa |

El detalle de una ubicación pide productos, cantidades **y placas**: `GET /stock?locationId=` no trae las placas, así que **se agrega
`GET …/layout/bins/{locationId}`** (la alternativa que el contrato deja abierta).

## 3. Datos (migración `AddWarehouseLayout`, aditiva)

Tabla propia, no columnas en `Location`: el plano es de la bodega y `Location` y sus rutas no cambian.

- `wms.warehouse_layouts`: `warehouse_id` (PK, FK a `warehouses`, `CASCADE`), `tenant_id`, `width_m`, `length_m`, `height_m`
  `numeric(9,3)` con `CHECK > 0`, `version bigint`, `created_at`, `updated_at`. **Sin fila = sin plano** (`building: null`, `version 0`).
- `wms.layout_elements`: `id` (PK), `tenant_id`, `warehouse_id` (FK a `warehouse_layouts`, `CASCADE`), `kind` (`CK`: `Rack`, `Zone`,
  `Dock`), `location_id` (FK a `locations`, **`SET NULL`**: borrar la ubicación no se frena por el plano ni cambia
  `LocationReferenceForeignKeys`), `name varchar(80)`, `x_m`, `z_m`, `width_m`, `depth_m`, `height_m` (`numeric(9,3)`, tamaños `> 0`),
  `rotation_deg numeric(6,2)`, `levels int null`, `positions int null` (`> 0` si vienen). Índices: `(warehouse_id)` y único parcial
  `(location_id) WHERE location_id IS NOT NULL` (una ubicación, un elemento).
- El `Up` sólo crea tablas e índices. El `Down` las borra (sólo corre en un rollback manual). Dominio: `WarehouseLayout`, `LayoutElement`,
  `LayoutElementKind` en `Warehousing`. Esta rebanada no escribe: `WarehouseLayout.Create` valida sólo el edificio y `LayoutElement` aún no
  tiene fábrica ni cómo agregarse (las reglas de escritura y su validación son de la rebanada 2); las pruebas siembran por SQL.

## 4. Lecturas

Un puerto `IWarehouseLayoutReadStore` (Application, SQL sin rastreo en Infrastructure) entrega datos crudos y los casos de uso componen:

1. `GetWarehouseLayoutQuery` → `LayoutDto`.
2. `ListLayoutBinsQuery` → `LayoutBinsDto`.
3. `GetLayoutBinQuery` → `LayoutBinDetailDto`.

Todos: `wms.document.read` por `WmsAuthorization.EnsureAsync` y luego `WmsWarehouseFilter.EnsureOwnedAsync` (403 `authorization.denied`).

**Número de consultas.** `/layout/bins` hace **tres** consultas sin importar cuántas ubicaciones hay: las ubicaciones de la bodega
(proyección sin rastreo), los elementos, y los saldos agrupados por ubicación (`GROUP BY location_id`). El árbol, el nivel, la posición y
el estado se calculan en memoria con una función pura.

**Hoja dibujable.** Ubicación no virtual de `Kind` `Bin` o `Dock` que tiene un elemento en ella o en un ancestro. Sale una vez.
- `elementId`: el elemento del ancestro (o de sí misma) más cercano.
- `level`: posición, 1-based y ordenada por código, del ancestro `Level` entre sus hermanos `Level`; sin ancestro `Level` (bin de piso
  bajo una zona, o muelle) es `1`.
- `position`: posición 1-based, ordenada por código (ordinal), entre los hermanos hoja del mismo padre.
  (Interpretación del agente: el contrato no define cómo se numeran; la rebanada 2 puede fijar el orden al generar.)

**`displayState`** (D10), primera regla que aplique, sin tocar `Status`:

| # | Regla | Estado |
| --- | --- | --- |
| 1 | `Status = Blocked` | `Blocked` |
| 2 | `Role = Quarantine` | `Quarantine` |
| 3 | `Status = Counting` o `AllowsStorage = false` | `Inactive` |
| 4 | sin existencias (`units = 0`) | `Available` |
| 5 | `reserved > 0` y `reserved >= units` (nada libre) | `Reserved` |
| 6 | `Capacity.MaxUnits > 0` y `units < MaxUnits` | `Partial` |
| 7 | resto | `Occupied` |

`units` = suma de `on_hand` de todos los estados de saldo de la ubicación; `handlingUnitCount` = placas distintas con saldo ahí.

**`occupancyPct`** de un bin: con `MaxUnits > 0`, `min(100, units / MaxUnits · 100)` a un decimal; sin capacidad, `100` si hay
existencias y `0` si no.

**`totals`** se calculan sobre **todas** las hojas de la bodega, sin los filtros (así «coincide con los `items` sin filtrar» y la pantalla
no recuenta al filtrar): `all` = hojas; `available` = estado `Available`; `occupied` = `Occupied` + `Partial` + `Reserved`;
`blocked` = `Blocked`; `occupancyPct` = % de hojas con existencias sobre `all`, a un decimal (`0` si no hay hojas).

**Filtros** (todos opcionales, se combinan con Y): `zoneId`, `aisleId`, `rackId` (la hoja cuelga de esa ubicación); `role`,
`displayState` (nombre exacto del enum; otro valor → 422 `validation.failed` con la clave `Role` / `DisplayState`, como el resto de
los textos libres del módulo); `variantId` (la ubicación tiene saldo de la variante); `onlyWithStock` (`units > 0`); `onlyEmpty`
(`units = 0`). `items` salen ordenados por `path`.

**Detalle** `GET …/layout/bins/{locationId}`: la ficha del prototipo. `{ locationId, code, path, kind, role, status, displayState,
zoneCode, aisleCode, rackCode, levelCode, level, position, maxUnits, maxWeightKg, maxVolumeM3, occupancyPct, units,
stock: [{ variantId, productName, variantName, variantCode, lotId, lotCode, status, onHand, reserved, handlingUnitId }],
handlingUnits: [{ id, code, status }] }` (producto y variante salen de Catalog por `IWmsCatalogReader`, como en `GET /stock`, y son nulos si
ya no existen). Una
ubicación que no es de la bodega o no existe: 404 `wms.location.not_found` (la bodega ya se comprobó con 403). Las placas son las no
`Closed` con `current_location_id` ahí.

## 5. Lo que no cambia

`Location`, `GET/POST/PUT/DELETE …/locations`, `GET /stock`, permisos (no hay permiso nuevo: `wms.document.read` ya tiene política) y
códigos de error (no hay nuevo: 403 `authorization.denied`, 422 `validation.failed`, 404 `wms.location.not_found`).

## 6. Desviaciones del contrato

Ninguna en rutas, campos de `layout` y `layout/bins`, permisos ni errores. Dos cosas que el contrato dejaba abiertas y se resuelven acá:
el detalle va por `GET …/layout/bins/{locationId}` (la lectura de existencias no trae placas) y la fórmula de `displayState`,
`occupancyPct`, `level` y `position` (arriba). Ninguna cambia un campo aprobado.

## 7. Pruebas

- Unitarias (puras): `LayoutDisplayState` (las 7 reglas y su precedencia), `LayoutBinProjector` (elemento más cercano, nivel, posición,
  hojas sin elemento, totales, cada filtro), validación de `role`/`displayState`.
- Integración (HTTP + Postgres): sin plano → `building: null`, `elements: []`; con plano, geometría y `elementId`/`level`/`position`
  de cada hoja; `Blocked`, `Quarantine`, `Available`, `Occupied`, `Partial`, `Reserved`, `Inactive` con saldos reales; totales y filtros;
  detalle con placa; 403 de bodega ajena e inexistente y de lector sin permiso; 404 de ubicación ajena; **5.000 ubicaciones sin una
  consulta por ubicación** (el puerto sólo tiene consultas por conjunto, y la prueba siembra 5.000 bins y exige respuesta completa en
  menos de 10 s; no hay interceptor de comandos en el arnés); migración aditiva (las tablas nuevas, nada borrado).
- Arquitectura: `WmsLayerTests` sigue verde (Application sin EF/Npgsql; el SQL vive en Infrastructure).
