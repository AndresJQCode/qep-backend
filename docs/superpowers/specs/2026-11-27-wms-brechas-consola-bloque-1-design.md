# WMS: brechas de la consola web, bloque 1 (G-3, G-4, G-5 en movimientos, G-6, G-8)

Fecha: 2026-11-27. Estado: **aprobado por el owner en conversación (2026-11-28).** Tarjeta: <https://trello.com/c/ck9h9QAI>.
Fuente de las brechas: `qep-frontend`, `develop:docs/superpowers/plans/2026-11-26-wms-web-consola.md`, líneas 497-508.

## Por qué en bloques

Las diez brechas que quedan (G-11 ya está en `develop`, `49ab0290b`) se verificaron contra el código, y las diez siguen
abiertas. Este bloque junta las que son cambios locales de un DTO o de una consulta. Las demás necesitan decisiones y
quedan para los bloques 2 y 3 (al final de este documento).

## Bloque 1

### G-6 · Unidad base en las líneas de un ajuste

- **Hoy:** `AdjustmentLineDto` (`Control/AdjustmentDtos.cs:35-47`) no trae unidad, y la pantalla muestra el cambio sin
  ella. `AdjustmentDtoComposer` no lee perfiles.
- **Cambio:** campo `baseUom` (string) en cada línea. Sale del perfil logístico de la variante y, si no hay perfil, de
  `WmsDefaults.BaseUom`, igual que `ListStockMovements.cs:79-90`.

### G-8 · Filtro por bodega en el historial de movimientos

- **Hoy:** `GET /stock/movements` filtra por ubicación o variante, pero no por bodega (`StockEndpoints.cs:150-177`,
  `MovementFilter`).
- **Cambio:** parámetro opcional `warehouseId`. Un movimiento entra si su ubicación de origen **o** la de destino es de
  esa bodega, así que un traslado entre dos bodegas sale en el historial de las dos.
  - En SQL: `lf.warehouse_id = {0} OR lt.warehouse_id = {0}`, sobre los dos joins a `wms.locations` que ya hace
    `StockReadQueries`.
  - Antes de mergear se revisa el plan de la consulta con los índices de `InventoryLedgerSql`.
- Un `warehouseId` que no es una bodega del tenant (de otro tenant o inexistente) responde 403 `authorization.denied`, nunca una
  página vacía (decisión del owner, 2026-11-28). Lo mismo vale para `GET /stock`, `GET /stock/summary`, `POST /stock/export` (`warehouseId` del cuerpo), `GET /adjustments`, `GET /tasks`, `GET /tasks/mine`, `GET /tasks/assignees` y `GET /incidents`. Quedan fuera `GET /tasks/summary` y la carga inicial por Excel (ya responden 404 `wms.warehouse.not_found`), `POST /tasks/next` (el operario con una tarea en curso en otra bodega recibe `TaskMemberBusy`) y las rutas con `{warehouseId}` en el segmento. Sin `warehouseId` nada cambia.

### G-3 · Departamento en la bodega

- **Hoy:** `WarehouseDto` trae sólo `cityId` y `cityName`, y el formulario no puede preseleccionar la ciudad en
  `MunicipalitySelect`.
- **Cambio:** `departmentId` y `departmentName` en `WarehouseDto`, desde `City.DepartmentId`. `WmsCityRef` y
  `WmsGeographyReader` (Bootstrapper) los incluyen, como `SupplierGeographyLookup`. Sin región: el selector elige
  departamento y ciudad, y la región la deduce el backend donde haga falta.

### G-4 · Plantilla de la carga inicial de saldos

- **Hoy:** existen `preview` y `commit` (`ImportEndpoints.cs`), pero no hay plantilla.
- **Cambio:** `GET /imports/initial-balances/template` devuelve un xlsx con los encabezados de
  `InitialBalanceColumns.Ordered`, en ese orden, sin filas. Usa el permiso de `preview` y `commit`
  (`wms.adjustment.propose`) y copia `GET /customers/import/template`.
  - No viene prellenada: los códigos de ubicación cambian, y una fila de ejemplo terminaría importada.

### G-5 (sólo movimientos) · Nombre de quien hizo el movimiento

- **Hoy:** `ListStockMovements.cs:107` pone `ActorName: null` fijo.
- **Cambio:** se llena con `IWmsMemberDirectory.FindNamesAsync`, que ya usan tareas y novedades, en una sola lectura por
  página. `Guid.Empty` se muestra como sistema y un id sin nombre como desconocido, con los mismos textos que
  `IncidentDtoComposer.cs:222-257`.
  - No cambia la forma del DTO: el campo ya existe.
  - La reversa (`ReverseMovement.cs:179`) usa el mismo camino.

## Contrato (resumen para el frontend)

| Brecha | Cambio |
|---|---|
| G-6 | `adjustments[].lines[].baseUom` |
| G-8 | `GET /stock/movements?warehouseId=` |
| G-3 | `WarehouseDto.departmentId`, `WarehouseDto.departmentName` |
| G-4 | `GET /imports/initial-balances/template` (xlsx) |
| G-5 | `MovementDto.actorName` llega lleno |

Ningún permiso nuevo. Todo es aditivo: un frontend viejo sigue funcionando.

## Pruebas (TDD)

- Unitarias del compositor de ajustes (G-6) y del mapeo de movimientos con nombres (G-5).
- Integración, filtradas por nombre:
  - G-8: filtro por bodega con un traslado entre dos bodegas, y 403 con una bodega que no es del tenant (también en `GET /stock`).
  - G-3: el GET de la bodega trae el departamento.
  - G-4: la plantilla trae los encabezados en orden.

## Bloques siguientes (necesitan una decisión tuya; no entran en este spec)

**Bloque 2: G-9 (conteos por estado) y G-7 (`allowedActions`)**
- **G-9:** propongo el estilo de Purchases, un registro fijo con una propiedad por estado y un total, siempre en cero.
  Pregunta: ¿ese estilo, o una lista `{status, count}` como la que ya usa el tablero del WMS?
- **G-7:** propongo `allowedActions` calculado en el dominio y cruzado con el permiso de quien llama, como en Purchases.
  - Ojo: la tabla que el frontend dedujo ya no coincide con el dominio. En `Planned`, el dominio deja asignar, quitar
    la asignación y cancelar líneas, y el frontend no las ofrece.
  - Pregunta: ¿los nombres van en camelCase (`cancelLine`), como en Purchases?

**Bloque 3: G-1 y G-2 (búsqueda de variantes y listado de perfiles), y G-5 en ajustes**
- **G-2:** puerto nuevo de búsqueda hacia Catalog, como `WholesaleCatalogReader.SearchSellableAsync`. Preguntas:
  - ¿Qué permiso: `wms.document.read` o `wms.stock.read`?
  - ¿Busca también por código de barras exacto?
  - ¿Las variantes inactivas se excluyen?
- **G-1:** pregunta: ¿el listado de perfiles muestra todas las variantes del catálogo, con su perfil por defecto, o sólo
  las que tienen perfil guardado?
- **G-5 en ajustes:** hoy `ProposedBy` y `ApprovedBy` guardan el **id de usuario**, mientras el ledger guarda el **id de
  membresía**. Propongo pasarlos a membresía con `WmsCaller`, como el resto del WMS, sin rellenar datos viejos (no hay
  datos en producción), y agregar `proposedByName`, `approvedByName`, `rejectedBy` y `rejectedByName`, y `ownerName`.
- **G-10:** tiempo real del tablero. Se cruza con la tarjeta de FCM (B2w1bi9b), que comparte el mismo punto «la tarea
  cambió» en los handlers. Propongo construirlo con esa tarjeta y no aquí.
