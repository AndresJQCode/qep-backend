# El listado del reporte de pedidos deja fuera lo anulado

Tarjeta: [`[backend] pedido pos anulado`](https://trello.com/c/v7IqYrLN). Rama: `fix/reporte-pedidos-sin-anulados`.

## 1. Qué y por qué

Pedido del owner, literal:

> una venta de punto de venta (pos) anulado no debería salir el /reports/orders en la carde de pedido
> /api/v1/tenants/01900000-0000-7000-8000-000000000006/reports/orders/summary?from=2026-12-01&to=2026-12-08

Lo verificado en el código: `GET …/reports/orders/summary` **ya** excluye lo anulado. Cada agregado de
`OrdersReportSource.SummarizeAsync` (`src/Bootstrapper/OrdersReportSource.cs`) lleva `WHERE NOT r.is_void`, y `is_void`
es `o.status = 'Cancelled'` en la rama de pedidos y `s.status = 'Voided'` en la de ventas POS. Donde sí salen es en el
listado, `GET …/reports/orders`: `ListAsync` cuenta y pagina la CTE `r` sin ese filtro, a propósito (spec 2026-09-16,
decisión 6, y spec 2026-10-23 §3: «En el listado se siguen viendo con su estado»). El spec 2026-09-16 ya no está en el
repo: la decisión se lee en los comentarios del código y en `OrdersReportApiTests.ListStillReturnsACancelledOrderWithItsStatus`.

Decisión del owner (2026-12-08). A la pregunta «¿saco de la tabla del reporte las ventas anuladas y los pedidos
cancelados?» respondió, literal: «Sí, sácalos». `GET /reports/orders` deja de traer las ventas POS `Voided` y los pedidos
`Cancelled`, en las filas y en `total` (y por tanto en las páginas), para que la tabla y las cards cuenten lo mismo. Siguen
visibles en sus módulos, POS y Pedidos. En este punto **reemplaza** la decisión 6 del spec 2026-09-16 y la línea del spec
2026-10-23 §3 sobre el listado.

Criterios de aceptación:

- El listado `/reports/orders` no trae ventas POS anuladas ni pedidos cancelados; `total` y las páginas tampoco los cuentan.
- El resumen no cambia.

Prototipo: no aplica.
Necesidad: no aplica.

## 2. Diseño

**Capa y patrón.** El cambio va en el adaptador `OrdersReportSource` (Bootstrapper), que es el que arma el SQL del puerto
`IOrdersReportSource`. Es el mismo patrón que ya usa el resumen: la base del reporte (`ReportRowsSql`, la CTE `r`) no se
toca, y cada consulta que no quiere lo anulado lo dice con `WHERE NOT r.is_void`. En `ListAsync` se agrega ese filtro a las
**dos** consultas: el conteo (`SELECT count(*)::int AS "Value" FROM r WHERE NOT r.is_void`) y la de filas (antes del
`ORDER BY`). Así `total`, `LIMIT`/`OFFSET` y las filas salen del mismo conjunto, filtrado y paginado en la base, y la
regla «qué es anulado» sigue viviendo en un solo lugar (`is_void` de cada rama).

Con esto, la frase de `IOrdersReportSource.SummarizeAsync` —«los agregados del mismo conjunto que `ListAsync` devolvería
paginado»— pasa a ser cierta también para lo anulado: `total` del listado y `orderCount` del resumen cuentan lo mismo con
el mismo filtro.

**Contrato HTTP.** La forma de la respuesta no cambia (mismo `OrdersReportItemDto`, mismos parámetros). Cambia el
contenido: `status` ya no llega como `Cancelled` (pedido) ni como `Voided` (venta POS). Es un cambio de comportamiento del
contrato y se registra en el comentario de cierre (regla «Specs, planes y contratos no piden aprobación» de `CLAUDE.md`).
No hay parámetro de estado en el listado (`OrdersReportFilter`: `from`, `to`, `advisorId`, `clientId`, `paymentStatus`,
`source`), así que ningún filtro queda muerto ni contradice.

**Consumidores del listado, verificados:**

| Consumidor | Qué pasa |
| --- | --- |
| `ListOrdersReportHandler` (`src/Modules/Reporting/Modules.Reporting.Application/ListOrdersReport.cs`) | Único llamador de `ListAsync` junto con el copiloto (vía el mismo handler). No cambia código; se ajusta su `<summary>`. |
| Copiloto `list_orders_report` (`src/Bootstrapper/Copilot/CopilotReportTools.cs`, `ListOrdersReportTool`) | Despacha `ListOrdersReportQuery`: hereda el filtro. Su descripción dice «con su … estado»; se le agrega que no trae pedidos cancelados ni ventas anuladas y que los pedidos cancelados se buscan con `search_orders` y `status = Cancelled` (`CopilotDocumentTools.cs`, `SearchOrdersTool`, que sí los trae). Sin esto, el modelo concluiría «no hubo anulados». |
| Copiloto `get_orders_summary` | Usa el resumen: no cambia. |
| Exportaciones | Ninguna lee `IOrdersReportSource` (los únicos usos del puerto son `ListOrdersReportHandler` y `GetOrdersReportSummaryHandler`). `OrdersExportProcessor` es del módulo de Pedidos, no del reporte. |
| Frontend (`qep-frontend`, `develop`) | `src/features/reports/types/orders-report.ts` traduce `Cancelled` → «Anulado» y `Voided` → «Anulada» en `ORDER_STATUS_LABELS`; no hay filtro de estado en la tabla. **No necesita cambio**: esas dos etiquetas quedan sin uso en esta tabla, pero no rompen nada (el comentario de ese archivo que dice que el reporte lista `Voided` queda viejo). No se crea tarjeta `[frontend]`; si el owner quiere limpiar las etiquetas, es opcional. |
| Documentación | `README.md` § «Reporte de pedidos: pedidos y ventas POS» (viñeta «Lo anulado no suma»), `.claude/rules/sql-entre-modulos.md` (viñeta de `OrdersReportSource`), los comentarios de `OrdersReportItemDto` (`ReportingDtos.cs`), `IOrdersReportSource.ListAsync` (`ReportSources.cs`) y el comentario de `SummarizeAsync` que dice «El listado no lo filtra». |

**Alternativas descartadas:**

- *Filtrar en cada rama de `ReportRowsSql`* (`AND o.status <> @order_cancelled`, `AND s.status <> @sale_voided`): cambiaría
  la base que comparte el resumen, dejaría `is_void` y los `WHERE NOT r.is_void` del resumen muertos y movería la regla a
  otro sitio. Funciona igual hoy, pero toca el resumen, que el criterio dice que no cambia.
- *Camino corto: quitar las filas en memoria en el handler o en `ToDtosAsync`*: `total` y las páginas seguirían contando lo
  anulado (páginas con menos de `pageSize` filas y un total que no cierra con las cards). Prohibido además por el
  comentario de la clase: paginar en memoria es lo que el reporte existe para evitar.
- *Un parámetro `includeVoided` o `status` en el listado*: el owner pidió sacarlos, no hacerlos opcionales; sería contrato
  nuevo sin consumidor.

## 3. Código a imitar

- `src/Bootstrapper/OrdersReportSource.cs`, `SummarizeAsync` y `CountDistinctAsync`: `WHERE NOT r.is_void` sobre la CTE `r`,
  también en un conteo escalar (`CountAsync`).
- `tests/Modules/Reporting/Modules.Reporting.IntegrationTests/OrdersReportPosApiTests.cs`, `VoidedPosSaleDoesNotCount` y
  `ListIncludesPosSalesWithTheirOwnShape`: sembrar ventas por la API del POS (`CreatePosSaleAsync`, `VoidPosSaleAsync`) y leer
  `ReportPageDto<OrdersReportItem>`.
- `tests/Modules/Reporting/Modules.Reporting.IntegrationTests/OrdersReportSummaryApiTests.cs`, `SummaryLeavesOutACancelledOrder`:
  dos pedidos del mismo tenant, uno cancelado por `POST …/orders/{id}/cancel`.

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: APIs como backend for frontend; el motivo de la forma de la respuesta se escribe
  en el DTO (aquí: por qué `Status` ya no trae `Cancelled`/`Voided`).
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; «la autoridad es el código» (los specs viejos no se reescriben,
  este los reemplaza en el punto); «Specs, planes y contratos no piden aprobación» (el cambio de contenido del contrato se
  registra en el cierre); `docs/estado.md` no se toca en la rama.
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición, nunca `Set-Content`; revisar tildes en
  `git diff --cached`.
- `.claude/rules/sql-entre-modulos.md`, viñeta `OrdersReportSource`: SQL crudo por nombre de columna, amarrado por las
  pruebas `OrdersReport*` contra el esquema migrado; un estado nuevo que no sea venta entra en `is_void` (desde ahora
  también lo saca del listado: se actualiza la viñeta); un filtro opcional ausente se omite del texto, no va como `NULL`
  (este filtro no es opcional: es un literal constante del SQL, sin parámetro nuevo).
- `.claude/rules/pruebas-y-entorno-local.md`: harness de integración del módulo (`StartDatabaseAsync`, `QepApiFactory`).
- `C:\Users\andre\OneDrive\Documentos2\repositories\QCode\templates\qep\CLAUDE.md` § Presupuesto de pruebas: la integración
  se filtra por nombre de prueba mientras se itera.

## 5. Archivos

Modificar:

- `src/Bootstrapper/OrdersReportSource.cs` — `ListAsync`: `WHERE NOT r.is_void` en el conteo y en la consulta de filas; su
  `<summary>` dice que lo anulado no se lista. Corregir el comentario de `SummarizeAsync` («El listado no lo filtra: ahí lo
  anulado se ve con su estado») por la decisión del 2026-12-08.
- `src/Modules/Reporting/Modules.Reporting.Application/ReportSources.cs` — `<summary>` de `ListAsync` en
  `IOrdersReportSource`: sin pedidos cancelados ni ventas anuladas, y por qué (la tabla cuenta lo mismo que las cards).
- `src/Modules/Reporting/Modules.Reporting.Application/ListOrdersReport.cs` — `<summary>` del listado.
- `src/Modules/Reporting/Modules.Reporting.Application/ReportingDtos.cs` — comentario de `OrdersReportItemDto`: una venta POS
  trae `Status` `Completed` y un pedido nunca `Cancelled`; el motivo (spec 2026-12-08).
- `src/Bootstrapper/Copilot/CopilotReportTools.cs` — descripción de `list_orders_report` (ver § 2).
- `README.md` — viñeta «Lo anulado no suma» de § «Reporte de pedidos: pedidos y ventas POS»: no suma **ni se lista**; se ven
  en POS y en Pedidos.
- `.claude/rules/sql-entre-modulos.md` — viñeta `OrdersReportSource`: un estado nuevo fuera de `is_void` suma en el resumen
  **y aparece en el listado**.

Pruebas:

- `tests/Modules/Reporting/Modules.Reporting.IntegrationTests/OrdersReportPosApiTests.cs` — `VoidedPosSaleIsListedAsVoided`
  se reemplaza por `VoidedPosSaleIsLeftOutOfTheList` (paso 1).
- `tests/Modules/Reporting/Modules.Reporting.IntegrationTests/OrdersReportApiTests.cs` —
  `ListStillReturnsACancelledOrderWithItsStatus` se reemplaza por `ListLeavesOutACancelledOrder` (paso 1).

No se crea ningún archivo de código.

## 6. Pasos

1. **RED.** Escribir las dos pruebas, en lugar de las que se invierten:
   - `OrdersReportPosApiTests.VoidedPosSaleIsLeftOutOfTheList`: siembra una venta POS completada `kept` y otra `voided`
     (creada después y anulada con `VoidPosSaleAsync`). Afirma que `GET …/reports/orders` trae `Total == 1`, que la única
     fila es `kept` y que ninguna tiene el id de `voided`; que `GET …/reports/orders?page=1&pageSize=1` trae `kept` y
     `Total == 1` (la página no la ocupa la anulada, que hoy sale primera por ser más nueva); y que ese `Total` es igual al
     `orderCount` de `GET …/reports/orders/summary` en el mismo tenant (tabla y cards cuentan lo mismo).
   - `OrdersReportApiTests.ListLeavesOutACancelledOrder`: dos pedidos convertidos del mismo tenant, uno cancelado con
     `POST …/orders/{id}/cancel`. Afirma `Total == 1`, que la única fila es el pedido vivo y que ninguna tiene `Status`
     `Cancelled`.
   Correrlas filtradas por nombre (`--filter "FullyQualifiedName~VoidedPosSaleIsLeftOutOfTheList|FullyQualifiedName~ListLeavesOutACancelledOrder"`)
   y guardar el rojo literal: hoy `Total` es 2 y la fila anulada está.
2. **GREEN.** En `OrdersReportSource.ListAsync`, agregar `WHERE NOT r.is_void` al conteo y a la consulta de filas (antes del
   `ORDER BY`). Correr las dos pruebas del paso 1 y guardar el verde literal. Cubre el criterio 1.
3. **El resumen no cambia (criterio 2).** Sin código nuevo: `SummarizeAsync` y `ReportRowsSql` no se tocan. Correr filtradas
   las pruebas que ya lo fijan, `OrdersReportSummaryApiTests.SummaryLeavesOutACancelledOrder`,
   `OrdersReportSummaryApiTests.SummaryCountsAnInvoicedOrderAsASale` y `OrdersReportPosApiTests.VoidedPosSaleDoesNotCount`,
   más `OrdersReportPosApiTests.ListIncludesPosSalesWithTheirOwnShape` y `PosFiltersApplyToSales` (lo vivo se sigue listando
   con los filtros), y guardar el verde.
4. **Textos.** Actualizar comentarios, la descripción de `list_orders_report`, `README.md` y `.claude/rules/sql-entre-modulos.md`
   según § 5. La descripción del copiloto es un literal que no cambia comportamiento: no lleva prueba propia (las de
   `CopilotReportToolsTests` no fijan descripciones). `dotnet build` de `src/Api` en verde.
5. Una clase completa por bloque, al final: `OrdersReportPosApiTests` y `OrdersReportApiTests`. El gate
   (`.\scripts\test-feature.ps1`) no lo corre el implementador.

Commits sugeridos: `fix(reporting): leave voided sales and cancelled orders out of the orders report list` (pasos 1-3) y
`docs: …` (paso 4), o uno solo si el implementador lo prefiere.

## 7. Atajos prohibidos

- Filtrar en memoria (handler, `ToDtosAsync`, copiloto): `total` y las páginas tienen que salir de la base con el mismo filtro.
- Filtrar sólo la consulta de filas y no el conteo, o al revés.
- Mover el filtro a `ReportRowsSql` o tocar `SummarizeAsync`: el resumen no cambia.
- Repetir la regla de anulado con literales nuevos (`'Cancelled'`, `'Voided'`) en vez de usar `is_void`.
- Agregar un parámetro de estado o de «incluir anulados» que nadie pidió.
- Borrar `VoidedPosSaleIsListedAsVoided` y `ListStillReturnsACancelledOrderWithItsStatus` sin la prueba que las reemplaza, o
  dejar las viejas en rojo con `Skip`.
- Una prueba que inserte filas a mano en `pos.sales` o `quotations.orders`: se siembra por la API, como las vecinas.
- Afirmar sólo el status HTTP 200.

## 8. Lo que queda al criterio del implementador

- Si quita `r.is_void AS "IsVoid"` del `SELECT` de filas y la propiedad `ReportRow.IsVoid`, que ya hoy nadie lee en
  `ToDtosAsync` y con el filtro siempre valdría `false`. Si la quita, en el mismo commit del GREEN.
- La redacción exacta de los comentarios, del README, de la regla y de la descripción del copiloto, siempre en español
  colombiano y tuteando donde se dirija al lector.
- Los nombres de variables y la forma de sembrar el segundo pedido en `ListLeavesOutACancelledOrder` (otra cotización
  convertida, con los helpers del archivo).
- Agrupar los pasos en uno o dos commits.
