# WMS: brechas de la consola web, bloques 2 y 3 (G-9, G-7, G-2, G-1, G-5 en ajustes y los 403 que faltan)

Fecha: 2026-11-28. Estado: **aprobado por el owner 2026-11-28** (las recomendaciones de «Bloques siguientes» del spec
`2026-11-27-wms-brechas-consola-bloque-1-design.md`). Rama: `feature/wms-console-gaps-2`.
Fuente de las brechas: `qep-frontend`, `develop:docs/superpowers/plans/2026-11-26-wms-web-consola.md`, líneas 497-508.

## Lo aprobado, literal

1. **G-9** conteos por estado: estilo de Purchases, un registro fijo con una propiedad por estado y un total, siempre en cero.
2. **G-7** `allowedActions`: calculado en el dominio y cruzado con el permiso de quien llama, como en Purchases; nombres en
   camelCase (`cancelLine`). En `Planned` también se puede asignar, quitar la asignación y cancelar líneas.
3. **G-2** búsqueda de variantes en el WMS: permiso `wms.document.read`, busca también por código de barras exacto, excluye
   variantes inactivas. Puerto nuevo de búsqueda hacia Catalog como `WholesaleCatalogReader.SearchSellableAsync` (adaptador en
   Bootstrapper, sin referencia nueva entre módulos).
4. **G-1** listado paginado de perfiles: todas las variantes del catálogo, con su perfil por defecto si no tienen uno guardado.
5. **G-5** en ajustes: `ProposedBy` y `ApprovedBy` pasan de id de usuario a id de membresía con `WmsCaller`, sin rellenar datos
   viejos; se agregan `proposedByName`, `approvedByName`, `rejectedBy`, `rejectedByName` y `ownerName`.
6. **G-10**: NO va aquí (va con la tarjeta de FCM).
7. **403 que falta** para bodega ajena o inexistente: tablero de tareas (`GET /tasks/summary`, hoy 404), vista previa de la carga
   inicial (hoy 404) y `POST /tasks/next` (hoy `TaskMemberBusy`). Se usa `WmsWarehouseFilter.EnsureOwnedAsync`
   (403 `authorization.denied`).

Todo es aditivo salvo los tres 403 (que cambian un 404 y un 409 por 403) y el significado de `proposedBy`/`approvedBy` (G-5). Ningún
permiso nuevo. Ninguna migración (ver G-5).

## G-9 · Conteos por estado

- **Hoy:** `GET /adjustments` y `GET /tasks` sólo traen `totalCount` del filtro vigente; las pestañas no pueden mostrar cuántos hay
  en cada estado sin pedir una página por pestaña.
- **Cambio:** la página trae `counts`, igual que `PurchaseOrdersResponse.Counts`: un registro con una propiedad por estado, cuyo
  nombre es el del estado tal cual (PascalCase, `JsonPropertyName` explícito: la política camelCase no los toca) más `all`
  en minúscula, que es la suma. **Siempre vienen todos, también en cero.** Los cuenta el servidor con los mismos filtros de la
  lista salvo `status`.
  - `GET /adjustments` → `counts: { Proposed, Approved, Posted, Rejected, all }`; filtros que respeta: `warehouseId`.
  - `GET /tasks` → `counts: { Planned, Ready, Assigned, InProgress, Done, Cancelled, all }`; filtros que respeta: `warehouseId`,
    `type`, `assignedMemberId`.
  - Una sola consulta agrupada por estado en cada lista, sin rastreo; en tareas filtra por `KnownTaskValues` como el tablero.
- `TaskBoardDto.byStatus` no cambia (lista `{status, count}` del tablero).

## G-7 · `allowedActions`

- **Hoy:** la pantalla deriva los botones del estado (D-9) con una tabla que ya no coincide con el dominio: en `Planned` el dominio
  deja asignar, quitar la asignación y cancelar líneas, y la pantalla no lo ofrece.
- **Cambio:** `allowedActions` (`string[]`) en `TaskDto`, `TaskSummaryDto` y `AdjustmentDto`. La lista la calcula el dominio
  (`WarehouseTask.AllowedActions()`, `Adjustment.AllowedActions()`), sin mirar permisos; el compositor la cruza con el permiso de
  quien llama y, sin él, llega **vacía**. Los nombres van en camelCase y en el orden del enum, que es el de los botones. El
  dominio no cambia de regla: una prueba amarra cada acción listada con la transición real (la acepta si está en la lista y la rechaza si no).
- **Tareas** (permiso `wms.task.manage`; orden `publish, hold, assign, unassign, changePriority, cancel, cancelLine`):

  | Estado | Acciones |
  |---|---|
  | `Planned` | `publish`, `assign`, `unassign` (sólo si tiene asignada una persona), `changePriority`, `cancel`, `cancelLine` |
  | `Ready` | `hold`, `assign`, `changePriority`, `cancel`, `cancelLine` |
  | `Assigned` | `hold`, `assign`, `unassign`, `changePriority`, `cancel`, `cancelLine` |
  | `InProgress` | `assign` (reasignar: exige motivo), `changePriority`, `cancel`, `cancelLine` |
  | `Done`, `Cancelled` | ninguna |

  `cancelLine` sólo viene si la tarea tiene al menos una línea abierta. Las acciones del operario (`claim`, `confirm`…) no entran:
  dependen del lease y del permiso del tipo, no del supervisor.
- **Ajustes** (permiso `wms.adjustment.approve` para las tres; orden `approve, post, reject`):

  | Estado | Acciones |
  |---|---|
  | `Proposed` | `approve`, `reject` |
  | `Approved` | `post`, `reject` |
  | `Posted`, `Rejected` | ninguna |

- **Límite conocido:** la lista no refleja la separación de funciones del ajuste `CountVariance` (quien contó o reportó no lo aprueba,
  422 `wms.incident.self_resolution`) ni su vencimiento (422 `wms.adjustment.count_stale`): esos siguen respondiendo al actuar.

## G-2 · Búsqueda de variantes dentro del WMS

- **Hoy:** ajustes, perfiles y movimientos buscan en `/catalog/products`, que exige `catalog.product.read`.
- **Cambio:** `GET /api/v1/tenants/{tenantId}/wms/variants?search=&page=&pageSize=`, permiso `wms.document.read`.
  - `search` busca en el nombre del producto y en el código de la variante, sin distinguir mayúsculas y por contenido, **y** por
    código de barras **exacto** de la variante. Vacío o ausente lista todas.
  - Sólo variantes **activas de productos activos** (la misma regla de `IsSellable`).
  - Orden: nombre de producto, posición de la variante, id. Paginado con `WmsPaging` (`pageSize` por defecto 50, tope 200).
  - Respuesta: `{ items: [{ variantId, productId, productName, variantName, code, barcode, baseUom }], page, pageSize, totalCount }`.
    `baseUom` sale del perfil logístico y, sin perfil, de `WmsDefaults.BaseUom`, como en el resto del WMS.
- **Puerto:** `IWmsCatalogReader.SearchVariantsAsync(tenantId, search, activeOnly, page, pageSize)` devuelve `WmsVariantPage`
  (snapshots y total). Lo implementa `WmsCatalogReader` en Bootstrapper, como `WholesaleCatalogReader.SearchSellableAsync`: SQL
  sobre `catalog.product_variants` y `catalog.products` (acotado por `tenant_id`) para paginar **por variante**, y los snapshots
  salen de `GetVariantsAsync`. Wms no referencia Catalog.

## G-1 · Listado paginado de perfiles

- **Hoy:** `GET /variant-profiles?variantIds=` es lectura por lote (hasta 200 ids); sin ids responde 422 (`NoIdsAtAllIs422` lo fija).
- **Cambio:** ruta nueva **`GET /variant-profiles/list?search=&page=&pageSize=`**, permiso `wms.document.read`. La del lote queda
  como está: reusar la misma ruta rompería ese 422.
  - Lista **todas** las variantes del catálogo (activas e inactivas: una variante dada de baja puede seguir teniendo existencias) con su perfil guardado
    o, si no tienen, el perfil por defecto calculado en memoria con `version: 0` (igual que el lote). `search` como en G-2.
  - Respuesta: `{ items: VariantProfileDto[], page, pageSize, totalCount }`; `VariantProfileDto` es el mismo del lote (con `hasStock`,
    una sola consulta por página).
  - Usa el mismo puerto de G-2 con `activeOnly: false`. Como el lote, provisiona el Self antes de leer.

## G-5 · Quién hizo qué en un ajuste

- **Hoy:** `ProposedBy` y `ApprovedBy` guardan el **id de usuario** (`SubjectId`), mientras el ledger guarda la **membresía**;
  `RejectedBy` ya existe en el dominio pero no sale por la API. El DTO no trae nombres ni dueño.
- **Cambio:**
  - `ProposedBy`, `ApprovedBy` y `RejectedBy` pasan a guardar la **membresía** de quien actúa (`WmsCaller.RequireAsync`), en
    propuesta (incluida la propuesta del conteo, `AutoApprove` y la carga inicial), aprobación y rechazo. El rechazo automático
    por saldo vencido sigue usando `Guid.Empty` (sistema).
  - Sin rellenar datos viejos. **No hay migración**: las columnas son las mismas (`uuid`), sólo cambia lo que se guarda. Una fila vieja
    conserva su id de usuario, que ya no resuelve a un nombre y se muestra «Sin nombre».
  - `AdjustmentDto` agrega: `proposedByName`, `approvedBy`/`approvedByName` (ya existía `approvedBy`), `rejectedBy`, `rejectedByName`
    y `ownerName`. Los nombres salen de `MovementActorNamer` (los mismos textos de movimientos y novedades: `Guid.Empty` →
    «Sistema», id sin nombre → «Sin nombre»; un campo sin actor viaja `null`) en **una** lectura del directorio por página.
    `ownerName` sale de `IOwnerRepository.ListAsync` (una lectura por página).
  - Sin membresía activa, proponer, aprobar, rechazar y confirmar la carga inicial responden 403 (hoy sólo lo exige el camino del conteo): `post` ya lo exigía. Los tests de integración que proponían sin sembrar la membresía del que llama la siembran ahora.

## 403 que falta

Un `warehouseId` que no es una bodega del tenant (de otro tenant o inexistente) responde 403 `authorization.denied`, nunca 404 ni otro
error, con `WmsWarehouseFilter.EnsureOwnedAsync` justo después de autorizar:

- `GET /tasks/summary` (hoy 404 `wms.warehouse.not_found`).
- `POST /imports/initial-balances/preview` (hoy 404 `wms.warehouse.not_found`): la bodega se lee antes de validar el archivo.
- `POST /tasks/next` (hoy el operario con una tarea en curso en otra bodega recibe `TaskMemberBusy` aunque el `warehouseId` no exista):
  ahora la bodega se valida primero; con una bodega real distinta de la de su tarea en curso, `TaskMemberBusy` sigue igual.

`GET /tasks/summary` y la vista previa dejan de usar `wms.warehouse.not_found` para una bodega ajena; los demás 404 con ese código
(rutas con `{warehouseId}`, `commit`) no cambian.

## Contrato (resumen para el frontend)

| Brecha | Cambio |
|---|---|
| G-9 | `GET /adjustments` y `GET /tasks`: `counts` (`Proposed…Rejected` + `all`; `Planned…Cancelled` + `all`) |
| G-7 | `allowedActions: string[]` en `TaskDto`, `TaskSummaryDto`, `AdjustmentDto` |
| G-2 | `GET /wms/variants?search&page&pageSize` → `{ items, page, pageSize, totalCount }` |
| G-1 | `GET /variant-profiles/list?search&page&pageSize` → `{ items: VariantProfileDto[], page, pageSize, totalCount }` |
| G-5 | `AdjustmentDto`: `proposedBy` y `approvedBy` son membresías; `proposedByName`, `approvedByName`, `rejectedBy`, `rejectedByName`, `ownerName` |
| 403 | `GET /tasks/summary`, `POST /imports/initial-balances/preview`, `POST /tasks/next` con bodega ajena o inexistente → 403 |

## Pruebas (TDD)

- Unitarias: `WarehouseTask.AllowedActions()` y `Adjustment.AllowedActions()` por estado; los compositores cruzan con el permiso
  (con y sin él); el compositor de ajustes trae nombres y dueño con una sola lectura; los tres 403 en los handlers
  (`OperatorTaskHandlersTests` ajusta el caso de `TaskMemberBusy`).
- Integración, filtrada por nombre:
  - G-9: `counts` completos con ceros y con los filtros de cada lista, sin importar `status`.
  - G-2: búsqueda por nombre, código y barcode exacto; excluye inactivas; paginación por variante; 403 sin `wms.document.read`.
  - G-1: lista variantes con y sin perfil guardado.
  - G-5: proponer y aprobar guarda la membresía y el DTO trae los nombres.
  - 403: los tres caminos con una bodega de otro tenant y con un id inexistente.
