# Informe de ventas: la fila de un cobro trae el id del proyecto

Tarjeta 714 (Trello, `[backend]`). Rama `feature/orders-report-project-id-714`, desde `develop` `681850b62`. Amplía el spec
[`2026-12-22-project-sales-report-666-design.md`](2026-12-22-project-sales-report-666-design.md), que dejó `projectId` fuera porque no estaba en
el contrato aprobado de entonces.

Risk: bajo. Un campo aditivo que admite nulo en una lectura. Sin migración, sin permiso nuevo y sin cambios en las cifras.

## Qué y por qué

En el informe de ventas, la fila de un cobro de proyecto tiene que abrir los cobros de ese proyecto. Hoy la fila trae el id del cobro
(`orderId`), pero no el del proyecto, y la pantalla no puede armar el enlace.

Contrato: `GET /api/v1/tenants/{tenantId}/reports/orders`, la misma ruta y el mismo permiso (`reporting.orders.read`). Cada fila trae un campo
nuevo, `projectId` (uuid o `null`).

Criterios de aceptación, derivados de la tarjeta:

- **CA-1.** En una fila con `source = "Project"`, `projectId` es `project_charges.project_id`: el proyecto de ese cobro, no el id del cobro.
- **CA-2.** En la fila de un pedido y en la de una venta POS, `projectId` viaja y vale `null`.
- **CA-3.** Nada más cambia: los otros campos de la fila (`quotationId` y `quotationNumber` de un cobro siguen en `null`), los filtros, los
  permisos, los errores, las cifras y `/reports/orders/summary`.

Prototipo: ninguno
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

No hay orden de despliegue: la pantalla ya lee `projectId` de forma tolerante.

## Diseño

| Pieza | Capa | Nombre y patrón |
|---|---|---|
| Campo del contrato | `Modules.Reporting.Application` | `Guid? ProjectId`, último parámetro de `OrdersReportItemDto`, con el motivo en el DTO |
| Lectura | `Bootstrapper` (composition root) | Columna `project_id`, la última de las cuatro constantes del `UNION ALL` de `OrdersReportSource` |
| Fila intermedia | `Bootstrapper` | `ReportRow.ProjectId`, `Guid?` con `init`, y su alias `"ProjectId"` en el `SELECT` de `ListAsync` |

- **La columna va en las cuatro constantes.** `UNION ALL` empareja por posición, y cualquier rama puede faltar según el filtro:
  - `ProjectChargesBranch`: `c.project_id AS project_id`.
  - `OrdersBranch`, `SalesBranch` y `EmptyBranch`: `NULL::uuid AS project_id`.
- **El dato ya está en la rama.** `ProjectChargesBranch` usa `c.project_id` para el `JOIN`, y la columna es `NOT NULL` (migración
  `AddProjectCharges`). No hay consulta, `JOIN`, índice ni parámetro nuevos. Los `WHERE` no cambian, así que el aislamiento por tenant tampoco.
- **Las consultas del resumen no cambian:** nombran sus columnas sobre la CTE `r`, y una columna más no altera los agregados.
- **El id no abre nada por sí solo.** Quien lee el informe sin permiso de Proyectos recibe el id, y las rutas del proyecto siguen revalidando
  tenant y permiso. Es distinto del número de la cotización (D-5 de la 666), que revelaría un documento que otro informe esconde.
- **Glosario:** se usan **Proyecto** y **Cobro** (`ProjectCharge`) como están en `docs/glosario.md`. No hay términos nuevos.

Qué pasa con cada uso de `OrdersReportItemDto`:

| Uso | Qué pasa |
|---|---|
| `OrdersReportSource.ToDtosAsync` | Pasa `row.ProjectId`. Es el único que construye el DTO en producción |
| `ListOrdersReport.cs`, `ReportSources.cs`, `ReportingEndpoints.cs`, `ReportingRegistration.cs` | No se tocan: llevan el tipo sin leer sus campos |
| `CopilotReportTools` (`list_orders_report`) | No se toca. Proyecta campo por campo en un objeto anónimo, así que el campo nuevo no llega al modelo |
| `CopilotReportToolsTests.CannedDispatcher` | Construye el DTO por posición: deja de compilar y se le agrega el argumento |
| `ReportingTestDoubles.FakeOrdersReportSource` | No se toca: sólo guarda la lista |
| `ReportingResponses.OrdersReportItem` (contrato redeclarado en las pruebas) | Se le agrega `Guid? ProjectId` |

Decisión tomada: el copiloto no expone `projectId` en `list_orders_report`; alternativa: agregarlo al objeto que lee el modelo; se deshace con: una línea en `ListOrdersReportTool.ExecuteAsync` y la lista esperada de su prueba.

Decisión tomada: `ProjectId` es el último parámetro del DTO y no tiene valor por defecto; alternativa: ponerlo junto a `QuotationId` o darle `= null`; se deshace con: mover el parámetro, porque el JSON se lee por nombre. Sin valor por defecto, olvidarlo al construir la fila no compila.

Alternativas descartadas:

- **Camino corto: resolver el proyecto en `ToDtosAsync` con otra consulta por los ids de los cobros.** Es una consulta más por página para un dato que la rama ya tiene.
- **Camino corto: que la pantalla busque el proyecto a partir de `orderId`.** Pasa al cliente lógica que el informe le puede ahorrar.
- **Cambiar `orderId` por el id del proyecto en estas filas.** Rompe el contrato: dos cobros de un proyecto tendrían el mismo id.
- **Enviar una URL armada.** Las rutas de la pantalla son del frontend.
- **Omitir el campo cuando es nulo.** El contrato dice `null`, y los demás campos opcionales de la fila viajan así.

## Código a imitar

| Pieza | Archivo que ya hace lo mismo |
|---|---|
| Columna que sólo tiene una rama, con `NULL::uuid` en las otras | `src/Bootstrapper/OrdersReportSource.cs` (`quotation_id`, `snapshot_client_name`) |
| Propiedad opcional de la fila y su alias | `src/Bootstrapper/OrdersReportSource.cs` (`ReportRow.QuotationId`) |
| Campo del DTO con su motivo escrito | `src/Modules/Reporting/Modules.Reporting.Application/ReportingDtos.cs` (`ClientId`) |
| Prueba de filas de las tres fuentes | `tests/Modules/Reporting/Modules.Reporting.IntegrationTests/OrdersReportProjectApiTests.cs` (`TheFiltersApplyToProjectCharges`) |
| Prueba de la herramienta del copiloto | `tests/Bootstrapper/Bootstrapper.UnitTests/CopilotReportToolsTests.cs` (`AProjectChargeIsNotCitedAsAnOrder`) |

## Reglas del repo que aplican

- `CLAUDE.md`, «Convenciones del backend»: la API es un backend for frontend y el motivo de un campo se escribe en el DTO; el aislamiento de tenant
  es de doble capa.
- `CLAUDE.md`, «Reglas duras»: TDD con evidencia literal de RED y GREEN; no inventar campos; `docs/estado.md` se actualiza en `develop`, al mergear.
- `CLAUDE.md`, «Gotchas generales»: los `.cs` se editan con la herramienta de edición, nunca con `Set-Content`.
- `CLAUDE.md`, «Verificación»: el implementador corre pruebas filtradas por nombre y no corre el gate.
- `.claude/rules/sql-entre-modulos.md`, entrada de `OrdersReportSource`: SQL crudo por nombre de columna. `project_charges.project_id` **ya está**
  en su lista de columnas leídas, así que la regla no cambia.
- `.claude/rules/projects.md`, «Segunda excepción a “el dinero sale sólo por `IProjectsBillingPlanSource`”»: el informe pide
  `reporting.orders.read`. No se le suma ningún permiso de Proyectos.
- `.claude/rules/pruebas-y-entorno-local.md`: en Windows, una corrida a mano lleva `-e DOCKER_HOST=npipe://./pipe/kiri`, antes del `--`.

## Archivos

Se modifican; no se crea ninguno:

| Archivo | Responsabilidad |
|---|---|
| `src/Modules/Reporting/Modules.Reporting.Application/ReportingDtos.cs` | `Guid? ProjectId` en `OrdersReportItemDto` y su motivo |
| `src/Bootstrapper/OrdersReportSource.cs` | `project_id` en las cuatro constantes, su alias en `ListAsync`, `ReportRow.ProjectId` y el argumento en `ToDtosAsync` |
| `tests/Modules/Reporting/Modules.Reporting.IntegrationTests/ReportingResponses.cs` | `Guid? ProjectId` al final de `OrdersReportItem` |
| `tests/Modules/Reporting/Modules.Reporting.IntegrationTests/OrdersReportProjectApiTests.cs` | Una afirmación en una prueba que existe y una prueba nueva |
| `tests/Bootstrapper/Bootstrapper.UnitTests/CopilotReportToolsTests.cs` | El argumento nuevo en `CannedDispatcher` y una prueba nueva |
| `README.md` | `projectId` en «Reporte de pedidos: pedidos, ventas POS y cobros de proyectos» |

## Pasos

Un solo bloque, con un implementador.

1. **La fila de un cobro trae su proyecto, y las demás traen `null` (CA-1, CA-2, CA-3).** Primero las pruebas, en `OrdersReportProjectApiTests`:
   - `AnInvoicedChargeIsARowOnTheDateOfItsInvoice` (ya existe): se agrega `Assert.Equal(a.ProjectId, row.ProjectId)`, y `Guid? ProjectId` a
     `OrdersReportItem`. Sus demás afirmaciones quedan intactas.
   - `OnlyProjectChargesCarryTheProjectId` (nueva): siembra un pedido (`world.Pos.CreateQuotationOrderAsync`), una venta (`CreatePosSaleAsync`) y los
     cobros A y B, cada uno en su propio proyecto. Factura los dos y paga A. Pide `/orders` y lee el cuerpo con `JsonDocument`, porque el record
     no distingue un campo ausente de uno nulo. Afirma:
     - son cuatro filas, y `projectId` está en todas;
     - por `orderId`: A trae `a.ProjectId` y B trae `b.ProjectId`; el pedido y la venta traen `JsonValueKind.Null`;
     - `quotationId` es `null` en A y en B, y no lo es en el pedido: así se nota si las dos columnas quedan cruzadas;
     - los nombres de los campos de cada fila son, sin importar el orden, esta lista literal: `orderId`, `orderNumber`, `source`, `quotationId`,
       `quotationNumber`, `convertedAt`, `advisorId`, `advisorName`, `clientId`, `clientName`, `clientCuc`, `status`, `paymentStatus`,
       `currency`, `subtotal`, `taxAmount`, `freightSubtotal`, `freightTaxAmount`, `total`, `projectId`.

   RED esperado: la primera falla porque `row.ProjectId` es nulo, y la nueva, porque la fila no tiene `projectId`. El fallo es de comportamiento y no
   de compilación, así que esta corrida sí levanta el contenedor, filtrada por esos dos nombres.

   Cambio que las pone en verde:
   - `OrdersReportItemDto(…, decimal Total, Guid? ProjectId)`. El motivo dice que la pantalla abre con él los cobros del proyecto y que es nulo
     en pedidos y ventas POS.
   - `OrdersReportSource`: `project_id` como última columna de las cuatro constantes, `r.project_id AS "ProjectId"` en `ListAsync`,
     `public Guid? ProjectId { get; init; }` en `ReportRow` y `row.ProjectId` como último argumento en `ToDtosAsync`.
   - `CannedDispatcher`: último argumento `SourceOf(index) == "Project" ? Guid.NewGuid() : null`, para que la solución compile y el paso 2 tenga
     un proyecto que podría filtrarse.
2. **El copiloto sigue leyendo lo mismo (CA-3).** Sin contenedores. Prueba nueva en `CopilotReportToolsTests`,
   `TheOrdersListKeepsItsFieldsForAProjectCharge`: con una fila `Project`, los nombres de los campos de `items[0]` son exactamente `ref`,
   `orderNumber`, `source`, `quotationNumber`, `convertedAt`, `advisor`, `client`, `status`, `paymentStatus`, `currency` y `total`.

   Cambio: ninguno en producción. La prueba nace en verde porque fija lo que no debe cambiar. El RED se demuestra agregando `item.ProjectId` al
   objeto anónimo, corriendo la prueba y deshaciendo ese cambio; se dice así en la evidencia.
3. **Documentación.** En el `README.md`, el párrafo «Cobros de proyectos» dice que la fila trae `projectId`, el proyecto del cobro, y que es `null` en
   pedidos y ventas POS. Sin prueba: no cambia comportamiento.

Al final se corren una vez las clases `OrdersReportProjectApiTests`, `OrdersReportPosApiTests`, `OrdersReportApiTests` y
`OrdersReportSummaryApiTests`, más `CopilotReportToolsTests` y `Modules.Reporting.UnitTests`. Dos pruebas que ya existen cubren lo que falta de CA-3,
y sus esperados no se editan:

- `PosSourceWithAnUnpaidStatusIsAnEmptyReportNotAnError` pasa por `EmptyBranch`: si le falta la columna, da 500.
- `TheSummaryAndTheListAgreeWithProjectCharges` y las de `OrdersReportSummaryApiTests` fijan las cifras del resumen.

Cobertura: CA-1 y CA-2 en el paso 1; CA-3 en los pasos 1 y 2 y en la corrida final.

## Atajos prohibidos

- Resolver `projectId` con otra consulta, o en memoria, en vez de leerlo en la rama.
- Agregar la columna sólo en algunas de las cuatro constantes, o en otra posición en alguna de ellas.
- Darle a `ProjectId` un valor por defecto para no tocar el doble de prueba.
- Afirmar CA-2 sólo con el record deserializado: un campo ausente también daría nulo.
- Llenar `quotationId` o `quotationNumber` de un cobro «de paso», o cambiar filtros, permisos o cifras.
- Exponer `projectId` en el copiloto, o cambiar sus citas.
- Referenciar Proyectos desde `Modules.Reporting.*`.
- Editar los esperados de las pruebas del informe que ya existen.
- Sembrar un cobro facturado con SQL a mano: se usan los helpers de la clase.

## Lo que queda al criterio del implementador

- La redacción del comentario del DTO y del párrafo del README.
- Cómo lee el JSON crudo la prueba nueva, y si extrae un helper privado.
- Qué montos usa la siembra, entre los que la clase ya declara.
- Si los pasos 2 y 3 van en su propio commit o juntos. El paso 1 va en uno solo, para que todo commit compile.
