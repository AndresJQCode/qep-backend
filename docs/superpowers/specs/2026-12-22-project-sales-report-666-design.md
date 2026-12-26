# Informe de ventas: sumar los cobros de proyectos

Tarjeta 666 (Trello, `[backend]`). Rebanada 15 de 21. Rama `feature/project-sales-report-666`, desde `develop` `ef0de7740`, que ya trae la 633
(cobros) y la 635 (factura y pago). Habilita la tarjeta frontend <https://trello.com/c/q9YttOMD>.

Risk: medio. Cambia las cifras de un informe de dinero en uso. Lo mitigan que las ramas de pedidos y POS no se editan y la prueba del paso 4. No
hay migración ni escrituras.

## 1. Qué y por qué

Copia literal de la tarjeta:

> 666 - [backend] Informe de ventas: sumar los cobros de proyectos
>
> **Qué y por qué:** Los proyectos no generan pedidos, así que hoy sus ventas no salen en el informe. Un cobro facturado cuenta como venta.
> Necesidad: https://trello.com/c/fU1UAO7s. Rebanada 15 de 21.
>
> **Contrato aprobado por el owner (2026-12-22):** bajo /api/v1/tenants/{tenantId}.
> - GET /reports/orders y GET /reports/orders/summary (ya existen, cambian): filas y filtro `source` = `Project`.
> - La venta se cuenta al responsable del proyecto.
> - Lo que no cambia: los permisos del informe y las filas de pedidos y POS.
>
> **Arquitectura aprobada:** los cobros entran al informe como una fuente más, junto a pedidos y POS.
>
> **Términos:** **Cobro** (`ProjectCharge`): lo que se le cobra al cliente de un Proyecto en un momento dado, antes y después de facturarlo.
> Evitar: cuenta de cobro. (nuevo)
>
> **Fuera de esta rebanada:** la rentabilidad del proyecto (18).
>
> **Habilita:** https://trello.com/c/q9YttOMD (tarjeta frontend).
>
> **Decisiones pendientes del owner:** ninguna.

Criterios de aceptación, numerados para citarlos en la sección 6:

- **CA-1.** Un cobro suma una sola vez, en la fecha de su factura.
- **CA-2.** Anularlo o quitarle la factura lo saca del informe.
- **CA-3.** Un cobro sin facturar no aparece.
- **CA-4.** Con los mismos datos, las cifras de pedidos y POS no cambian (prueba).
- **CA-5.** El filtro por vendedor encuentra los cobros del responsable del proyecto.
- **CA-6.** El resumen y el listado cuadran.
- **CA-7.** Si la lectura es por SQL entre módulos, sus columnas quedan anotadas en `.claude/rules/sql-entre-modulos.md`.

Prototipo: ninguno
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: API

## 2. Diseño

**Desviaciones del contrato aprobado: ninguna.** No hay rutas, campos, permisos ni códigos de error nuevos, y no hay atajos. Lo que sigue es lo que
el contrato no fija; el owner lo ve en Code Review.

### Piezas

| Pieza | Capa | Nombre y patrón |
| --- | --- | --- |
| Valor `Project` del origen | `Modules.Reporting.Domain` | `OrderSourceFilter.Project`, **al final** del enum: el orden es contrato de `bySource` |
| Validación del filtro | `Modules.Reporting.Application` | `OrdersReportFilterValidator` lo acepta; `MarginReportFilterValidator` lo rechaza |
| Lectura de los cobros | `Bootstrapper` (composition root) | Tercera rama, `ProjectChargesBranch`, del `UNION ALL` de `OrdersReportSource.ReportRowsSql` |
| Contrato | `Modules.Reporting.Application` | Sólo comentarios de `OrdersReportItemDto`, `ReportSourceSliceDto`, `OrdersReportSummaryDto` e `IOrdersReportSource`, con el porqué |
| Herramientas del copiloto | `Bootstrapper/Copilot` | `get_orders_summary` y `list_orders_report` conocen el origen nuevo |

`Modules.Reporting` no referencia a Proyectos ni Proyectos a Reporting: el puerto `IOrdersReportSource` ya existe y el único que conoce las dos
partes es `Bootstrapper`, que ya referencia `Modules.Projects.Infrastructure`. Los handlers no cambian: autorizan, revalidan tenant y permiso
(403, nunca 404), acotan el asesor y validan antes de tocar el origen. La rama nueva filtra siempre por `tenant_id`, en el cobro y en el proyecto.

### La fila de un cobro

La rama lee `projects.project_charges AS c` unida a `projects.projects AS p` por `p.id = c.project_id AND p.tenant_id = c.tenant_id`:

| Campo de la fila | De dónde sale |
| --- | --- |
| `orderId` | `c.id` |
| `orderNumber` | `c.number` como texto: el consecutivo del cobro, sin prefijo, porque el contrato de los cobros no define uno |
| `source` | `Project` |
| `quotationId`, `quotationNumber` | `null` (D-5) |
| `convertedAt` | las 00:00 de `c.invoice_issued_on` en la zona de la empresa (D-2) |
| `advisorId`, `advisorName` | `p.responsible_member_id` y su correo |
| `clientId`, `clientName`, `clientCuc` | `p.customer_id`, resuelto por `ReportingClientLookup` como en un pedido |
| `status` | `Invoiced` o `Paid`, el nombre de `ProjectChargeStatus` |
| `paymentStatus` | `PaymentPending` si está `Invoiced`; `FullPaymentReceived` si está `Paid` (D-4) |
| `currency` | `c.currency` |
| `subtotal`, `taxAmount`, `total` | `c.base`, `c.tax_amount` y `c.base + c.tax_amount` |
| `freightSubtotal`, `freightTaxAmount` | 0 |

### Decisiones

- **D-1. Es venta un cobro `Invoiced` o `Paid`.** La rama filtra con esa lista positiva (`c.status IN (…)`), con los nombres sacados de
  `ProjectChargeStatus`. `Draft`, `Confirmed` y `Voided` quedan fuera por construcción (CA-3). Quitar la factura devuelve el cobro a `Confirmed`, y
  sólo desde ahí se puede anular: los dos caminos lo sacan (CA-2). Un estado futuro no suma hasta que alguien lo agregue. `is_void` va en `false`.
- **D-2. La fecha de la venta es `invoice_issued_on`,** que ya es un día de la empresa. `occurred_on` es esa fecha sin convertir y el período la
  compara con `From`/`To`, inclusivos, como `order_date`. La zona (`@time_zone`, la que ya usa la rama de POS) sólo se necesita para armar
  `convertedAt`, que es un instante. Pagar no mueve la fecha ni agrega otra fila: hay una fila por cobro (CA-1).
- **D-3. (Reemplazada por la tarjeta 817, spec `2026-12-25-project-charge-advisor-817-design.md`: el vendedor es el responsable del proyecto
  cuando el cobro quedó facturado, congelado en `project_charges.invoiced_responsible_member_id`; sólo un cobro sin ese dato sigue al vigente. Lo que
  sigue es la decisión original.) El vendedor es el responsable del proyecto hoy,** leído de `projects.projects`. Es una membresía, como el `advisor_id` del pedido y el
  `cashier_id` del POS, así que el filtro `advisorId`, el ranking y el alcance de quien no tiene `reporting.all_advisors.read` valen sin tocar el
  handler (CA-5). Hoy ninguna ruta cambia el responsable; si una lo hace después, las ventas pasadas se irían con el responsable nuevo.
- **D-4. `paymentStatus` usa los valores que ya existen.** Un cobro no tiene pago parcial ni por verificar, así que con
  `PartialPaymentReceived` o `PendingVerification` la rama se omite, igual que la de POS. `FullPaymentReceived` filtra `Paid` y `PaymentPending`,
  `Invoiced`.
- **D-5. No viaja la cotización del proyecto.** El informe de cotizaciones esconde las de plan a quien no tiene `projects.manage`
  (`ReportingAuthorization.CanSeeProjectPlans`); mostrar aquí su número las revelaría con otro permiso. El contrato tampoco lo pide.
- **D-6. Montos y moneda son los congelados del cobro.** COP y USD nunca se suman: el informe ya agrupa por moneda. Dos cobros con el mismo número
  de factura son dos filas, cada una con su monto (D-14 de la 635).
- **D-7. Una sola definición para listado y resumen.** Los dos parten de `ReportRowsSql`; la rama se agrega una vez y no se escribe ningún agregado
  nuevo (CA-6). La ventana `previous` pasa por el mismo método y también los incluye.
- **D-8. `bySource` pasa de seis a siete entradas,** con `Project` de última y siempre presente, también en cero. La única diferencia que ve una
  empresa sin proyectos es esa entrada en cero.
- **D-9. El informe de margen no acepta `source=Project`:** sigue respondiendo 422 `validation.failed` con `errors.source`, como hoy. Comparte
  `OrderSourceFilter`, y sin esta guarda el valor nuevo pasaría el validador. `MarginReportSource.MapSource` no lo mapea y lanza: es la red de abajo,
  para que un descuido no devuelva todos los pedidos. La rentabilidad es de la rebanada 18.
- **D-10. El módulo `projects` apagado no borra ventas del informe,** como pasa con `pos`: lo facturado ya se facturó.
- **D-11. El copiloto no cita un cobro como pedido.** `list_orders_report` arma una cita `order` por fila, que llevaría a un pedido inexistente; para
  `Project` la cita va en `null`. No se usa `CopilotCitationKinds.Charge`, que es el cobro de un servicio. Una venta POS ya se cita hoy como `order`:
  es anterior a esta tarjeta y no se toca.
- **D-12. Sin índice nuevo.** `IX_project_charges_tenant_number` empieza por `tenant_id`, y un proyecto tiene pocos cobros.

### Orden y forma del SQL

La rama lleva las mismas columnas, en el mismo orden y con el mismo tipo que las otras dos: `UNION ALL` empareja por posición. Todo filtro va en su
propio `WHERE`, como parámetro con tipo explícito, y uno ausente se omite del texto. Con `source=Project` se omiten pedidos y ventas: hoy
`includeOrders` es «todo lo que no es `Pos`» y tiene que excluir también `Project`, o el filtro devolvería **todos** los pedidos. Las constantes
`OrdersBranch` y `SalesBranch` y sus filtros no se editan.

**Consumidores del nombre nuevo.** `qep-frontend` lo recibe en `bySource` apenas se despliegue: su panel muestra el nombre crudo si no tiene etiqueta
(`REPORT_ORDER_SOURCE_LABELS[entry.source] ?? entry.source`), así que no se rompe. Su filtro de margen usa la misma lista
`REPORT_ORDER_SOURCES`: al agregar `Project` tiene que dejarlo fuera de margen (D-9). Las dos cosas van en el comentario de la tarjeta frontend.

### Alternativas descartadas

- **Camino corto: que el frontend pida los cobros aparte y los sume.** El total dependería de la página, y duplica la regla de qué es venta.
- **Camino corto: consultar los cobros con otro método y juntarlos en memoria.** Rompe la paginación y el orden, y `OrdersReportSource` lo prohíbe.
- **Crear un pedido al facturar un cobro.** Contradice la necesidad y duplicaría ventas.
- **Una tabla de ventas alimentada por outbox.** Es arquitectura nueva; la aprobada es una fuente más.
- **Leer por un puerto de Proyectos.** EF no une dos `DbContext`, así que acabaría sumando en memoria; el precedente de POS es la rama SQL.
- **Un enum aparte para margen.** Separa dos filtros que hoy comparten parser y pruebas por un solo valor; alcanza el validador.
- **Contar por `paid_on` o por la fecha en que se marcó el cobro.** El criterio pide la fecha de la factura.
- **Agregar `projectId` o el concepto a la fila.** No están en el contrato aprobado.

## 3. Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
| --- | --- |
| Rama del `UNION ALL`, sus filtros y su omisión | `src/Bootstrapper/OrdersReportSource.cs` (`SalesBranch`, `ReportRowsSql`) |
| Estados tomados del enum del dueño | `src/Bootstrapper/OrdersReportSource.cs` (alias `PosSaleStatus`) |
| Valor nuevo al final del enum | `src/Modules/Reporting/Modules.Reporting.Domain/ReportFilterEnums.cs` (`Wholesale`) |
| Regla del validador | `src/Modules/Reporting/Modules.Reporting.Application/ReportingFilters.cs` |
| Pruebas de una fuente nueva | `tests/Modules/Reporting/Modules.Reporting.IntegrationTests/OrdersReportPosApiTests.cs` |
| Sembrar un proyecto y sus cobros por el dominio | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectChargePersistenceTests.cs` |
| Factura, pago y anulación por HTTP | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectChargeInvoicePaymentApiTests.cs` |
| Prender un módulo en las pruebas de informes | `ReportingApiHarness.EnablePosAsync` |
| Evidencia desde una prueba de informes | `tests/Modules/Reporting/Modules.Reporting.IntegrationTests/QuotationsReportProjectPlansApiTests.cs` |

## 4. Reglas del repo que aplican

De `CLAUDE.md`:

- **Aislamiento de tenant, doble capa:** 403, nunca 404, y todo método de un origen recibe el `tenantId` (aquí, en `OrdersReportCriteria`).
- **Backend for frontend:** el motivo va en el DTO; las colecciones de tamaño fijo viajan completas, también en cero; los enums, por nombre.
- **No inventar:** estados de pago, permisos y códigos son los que ya existen.
- **TDD con evidencia literal** de RED y GREEN. El implementador no corre el gate.
- Los `.cs` se editan con la herramienta de edición, nunca con `Set-Content`.

De `.claude/rules/` y de las pruebas:

- `.claude/rules/sql-entre-modulos.md`: la entrada de `OrdersReportSource`. Un filtro ausente se omite del texto, y un estado que no es venta no
  puede sumar.
- `.claude/rules/projects.md`: el dinero de un proyecto sale de lo congelado. El cobro ya guarda esos montos; no se recalculan desde la cotización.
  `InvoiceSource` no importa aquí: una factura electrónica también es venta.
- `.claude/rules/quotations-pos-catalog.md`: quien lee cotizaciones de plan decide si las muestra (D-5).
- `.claude/rules/pruebas-y-entorno-local.md`: en Windows, una corrida a mano lleva `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `tests/ArchitectureTests/ArchitectureTests/ReportingLayerTests.cs`: Application y Domain de Reporting no referencian otros módulos de negocio. No
  se modifica y sigue en verde.
- Evidencia (`docs/evidencia.md` del plugin `qcode-dev-ai` 0.36.0): `.json` en `TestResults/evidencia/`, escritos con
  `tests/Shared/ApiEvidence.cs`.

## 5. Archivos

Crear:

| Archivo | Responsabilidad |
| --- | --- |
| `tests/Modules/Reporting/Modules.Reporting.IntegrationTests/OrdersReportProjectApiTests.cs` | Los cobros en el listado y el resumen, contra el esquema migrado |

Modificar:

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Reporting/Modules.Reporting.Domain/ReportFilterEnums.cs` | `Project` al final de `OrderSourceFilter`; comentario al día |
| `src/Modules/Reporting/Modules.Reporting.Application/ReportingFilters.cs` | Mensaje de `source` en pedidos con todos los orígenes; margen rechaza `Project` |
| `src/Modules/Reporting/Modules.Reporting.Application/ReportingDtos.cs` | Comentario de `OrdersReportItemDto`: qué trae una fila `Project` y por qué no lleva cotización |
| `src/Modules/Reporting/Modules.Reporting.Application/ReportSummaries.cs` | Comentarios del resumen y de `bySource` |
| `src/Modules/Reporting/Modules.Reporting.Application/ReportSources.cs` | Comentario de `IOrdersReportSource`: tres fuentes |
| `src/Bootstrapper/OrdersReportSource.cs` | La rama de cobros, sus filtros, `MapSource` y el comentario de la clase |
| `src/Bootstrapper/MarginReportSource.cs` | Sólo el comentario de `MapSource`: `Project` lanza a propósito |
| `src/Bootstrapper/Copilot/CopilotReportTools.cs` | Descripciones de las dos herramientas de ventas y cita nula de un cobro |
| `tests/Modules/Reporting/Modules.Reporting.UnitTests/ReportFilterParserTests.cs` | `Project` se reconoce y va de último |
| `tests/Modules/Reporting/Modules.Reporting.UnitTests/OrdersReportHandlerTests.cs` | `source=Project` llega al criterio |
| `tests/Modules/Reporting/Modules.Reporting.UnitTests/MarginReportHandlerTests.cs` | Margen rechaza `Project` |
| `tests/Bootstrapper/Bootstrapper.UnitTests/OrdersReportSourceTests.cs` | Mapeo de `Project` en los dos adaptadores |
| `tests/Bootstrapper/Bootstrapper.UnitTests/CopilotReportToolsTests.cs` | Un cobro sale sin cita |
| `tests/Modules/Reporting/Modules.Reporting.IntegrationTests/ReportingApiHarness.cs` | Prender `projects` y sembrar proyecto, cobro, factura y pago |
| `tests/Modules/Reporting/Modules.Reporting.IntegrationTests/OrdersReportPosApiTests.cs` y `OrdersReportSummaryApiTests.cs` | Sólo la séptima entrada de `bySource`: el nombre `Project` y un 0 al final |
| `.claude/rules/sql-entre-modulos.md` | Tablas y columnas de Proyectos que lee `OrdersReportSource`, y la regla de D-1 |
| `README.md` | Sección «Reporte de pedidos: pedidos y ventas POS»: el origen `Project` |

No cambian: endpoints, handlers, permisos, políticas, migraciones, el módulo Projects ni `docs/glosario.md` (**Cobro** ya está). `docs/estado.md` y
su registro se actualizan en `develop`, al mergear.

## 6. Pasos

Cada paso escribe primero la prueba, la ve fallar y después hace el cambio. Un commit por paso. Las corridas van filtradas por nombre y en primer
plano. Si el RED es de compilación, la evidencia es la salida del build.

**Siembra de las pruebas de integración.** El tenant, el pedido y la venta salen de `OrdersReportPosApiTests.ArrangeAsync` y sus helpers, con el
reloj fijo `NewYearsEveInBogota` (31 de diciembre de 2026, 23:00 en Bogotá). El módulo `projects` se prende como `pos`. El proyecto nace con
`Project.CreateBlank` y el cobro con `ProjectCharge.Mark`, guardados por los repositorios y la unidad de trabajo reales de Proyectos: un proyecto
en blanco no tiene hitos que marcar por HTTP. Facturar, pagar, quitar la factura y anular van por sus rutas, con `projects.billing.manage` e
`If-Match`.

Literales, en COP: cobro A, base 4000000 (gravada 3000000, exenta 1000000), IVA 570000, total 4570000; cobro B, base 5000000, IVA 950000, total
5950000. A y B juntos: subtotal 9000000, IVA 1520000 y total 10520000. Factura `FV-1024` del 2026-12-15.

### Bloque A: el contrato y la fuente

1. **`Project` es un origen de ventas y no de margen (contrato, D-8 y D-9).** Sin contenedores. Pruebas:
   - `ReportFilterParserTests.ProjectIsTheLastSourceAfterWholesale` reemplaza a `WholesaleIsTheLastSourceAfterStore`: los tres últimos son `Store`,
     `Wholesale` y `Project`. `ProjectParsesAsASource`: se reconoce `Project` y no `project`.
   - `OrdersReportHandlerTests.TheProjectSourceReachesTheCriteria`: el criterio lleva `OrderSourceFilter.Project`.
   - `MarginReportHandlerTests.TheProjectSourceIsRejected`: listado y resumen fallan en `Source`, y no se consulta el origen.
   - `OrdersReportSourceTests.EveryFilterMapsWithoutThrowing`: todos mapean en pedidos, y en margen todos menos `Project`.
     `ProjectIsNotAnOrderSource`: `OrdersReportSource.MapSource` da `null` y `MarginReportSource.MapSource` lanza `ArgumentOutOfRangeException`.

   Cambio: el enum, los dos validadores, `MapSource` y el comentario de margen. En el mismo commit, `includeOrders` excluye `Project`: así ningún
   commit intermedio responde todos los pedidos con ese filtro.
2. **Un cobro facturado es una fila del listado (CA-1 y CA-3).** Pruebas en `OrdersReportProjectApiTests`:
   - `AnInvoicedChargeIsARowOnTheDateOfItsInvoice`: con A confirmado, el listado no lo trae. Facturado, trae una sola fila con todos los campos de la
     tabla de la sección 2: `Project`, el número del cobro, sin cotización, `convertedAt` 2026-12-15T05:00:00Z, el correo del responsable, el
     nombre y CUC del cliente, `Invoiced`, `PaymentPending`, envío en 0 y 4000000 + 570000 = 4570000. Con `from` y `to` en el 15 sale; en el 14 y en
     el 16, no. Deja `reports_orders_with_project_charge.json`.
   - `PayingAChargeDoesNotCountItTwiceNorMoveItsDate`: pagado el 31, sigue siendo una fila del 15, ahora `Paid` y `FullPaymentReceived`; con `from`
     en el 31 no sale.

   Cambio: `ProjectChargesBranch`, sus parámetros y el filtro de período.
3. **Los filtros valen también para los cobros (CA-5 y contrato).** Pruebas en el mismo archivo:
   - `TheFiltersApplyToProjectCharges`: con un pedido, una venta, A pagado y B facturado, una tabla de casos dice qué filas salen: `source=Project`,
     sólo A y B; `source=Pos` y `source=Quotation`, ninguno de los dos; `paymentStatus=FullPaymentReceived`, A y no B; `PaymentPending`, B y no A;
     `PartialPaymentReceived` y `PendingVerification`, ninguno; `clientId` del proyecto, los dos; `clientId` del pedido, ninguno.
     `source=Project` deja `reports_orders_source_project.json`.
   - `TheAdvisorFilterFindsTheChargesOfTheProjectResponsible`: A es de un proyecto de la asesora invitada y B, de uno del dueño. `advisorId` de la
     asesora da sólo A. Sin `reporting.all_advisors.read`, la asesora ve sólo A en el listado y en el resumen, aunque pida el `advisorId` del dueño.
   - `ChargesOfAnotherTenantAreNeverListed`: el cobro facturado de otra empresa no sale en el listado ni suma en el resumen, y pedir la ruta de esa
     empresa es 403 `authorization.denied`.

   Cambio: los filtros de asesor, cliente, origen y estado de pago de la rama. Los casos que ya pasen por el paso 2 se dicen en la evidencia.

### Bloque B: cifras, copiloto y documentación

4. **El resumen cuadra y lo demás no se mueve (CA-4 y CA-6).** Pruebas en el mismo archivo:
   - `TheSummaryAndTheListAgreeWithProjectCharges`: con un pedido, una venta, A y B, `orderCount` es 4 e igual al `total` del listado; la suma de las
     filas, leídas en páginas de 2 sin repetir ni perder ids, da los mismos `subtotals`, `taxAmounts` y `totals` del resumen. `bySource` trae siete
     entradas y la última es `Project`, con 2 y 10520000. `monthly` tiene un solo punto, diciembre, con 4. `byAdvisor` y `byClient` más
     `withoutClient` cierran contra el total. Con `from=2027-01-01&to=2027-01-31`, `previous` cuenta los 4. Deja
     `reports_orders_summary_with_project_charge.json`.
   - `ProjectChargesDoNotChangeTheFiguresOfOrdersAndPos`: siembra un pedido y una venta y guarda el cuerpo crudo de listado y resumen con
     `source=Quotation` y con `source=Pos`. Después factura A. Los cuatro cuerpos son idénticos, y en el resumen sin filtro las entradas `Quotation` y
     `Pos` de `bySource` siguen con el conteo y el total del pedido y de la venta sembrados; el total general sube exactamente 4570000.
   - `ProjectChargesInTwoCurrenciesAreNeverAdded`: A en COP y otro en USD dan dos entradas en `totals`, cada una con su monto.

   Cambio: ninguno previsto en el SQL; estas pruebas fijan el diseño y eso se dice en la evidencia del RED. En `OrdersReportPosApiTests` y
   `OrdersReportSummaryApiTests` se agrega la séptima entrada de `bySource` y **ninguna otra cifra**: sus demás afirmaciones, intactas y en verde,
   son la otra mitad de CA-4.
5. **Quitar la factura o anular saca la venta (CA-2).** Prueba `RemovingTheInvoiceOrVoidingTakesTheChargeOut`: con A y B facturados, a A se le quita
   la factura y el informe queda con B: una fila, `orderCount` 1 y 5950000. Se anula A y sigue igual. A B se le quita la factura, se anula y el
   informe queda en cero, con `bySource` completo. Facturar de nuevo un cobro sin factura lo devuelve **una** vez, en la fecha nueva: se prueba con
   un tercer cobro.

   Cambio: ninguno previsto; si falla, se corrige la lista de estados de la rama.
6. **Margen responde como hoy (D-9).** Prueba `TheMarginReportStillRejectsTheProjectSource`: `GET /reports/margin?source=Project` y su `/summary` dan
   422 `validation.failed` con `errors.source`. Deja `reports_margin_source_project_rejected.json`. Cambio: ninguno previsto; viene del paso 1.
7. **El copiloto (D-11).** Sin contenedores. Pruebas en `CopilotReportToolsTests`:
   - `AProjectChargeIsNotCitedAsAnOrder`: una fila `Project` sale con `ref` nulo y no entra en `Refs`; la de un pedido conserva su cita.
   - `TheSalesToolsOfferTheProjectSource`: el esquema de `get_orders_summary` y `list_orders_report` nombra `Project`; el de `get_margin_summary`, no.

   Cambio: `CopilotReportTools`. El doble de la prueba deja elegir el origen de sus filas.
8. **Documentación (CA-7).** `.claude/rules/sql-entre-modulos.md` amplía la entrada de `OrdersReportSource` con
   `projects.project_charges` (`id`, `tenant_id`, `project_id`, `number`, `status`, `currency`, `base`, `tax_amount`, `invoice_issued_on`) y
   `projects.projects` (`id`, `tenant_id`, `responsible_member_id`, `customer_id`). Dice que renombrar una deja `/reports/orders` y `/summary` en 500, que
   lo amarra `OrdersReportProjectApiTests`, y que un estado nuevo de `ProjectChargeStatus` que sea venta se agrega a mano a la lista positiva.
   `README.md` describe el origen `Project`. Sin prueba de comportamiento: se comparan las columnas anotadas contra el SQL final.

Al final de cada bloque se corren una vez las clases tocadas; al final del B, `OrdersReportProjectApiTests`, `OrdersReportPosApiTests`,
`OrdersReportSummaryApiTests`, `OrdersReportApiTests`, `AdvisorScopeApiTests` y `ReportingLayerTests`.

Archivos de evidencia esperados, todos en `TestResults/evidencia/`:

- `reports_orders_with_project_charge.json`, de `AnInvoicedChargeIsARowOnTheDateOfItsInvoice`.
- `reports_orders_source_project.json`, de `TheFiltersApplyToProjectCharges`.
- `reports_orders_summary_with_project_charge.json`, de `TheSummaryAndTheListAgreeWithProjectCharges`.
- `reports_margin_source_project_rejected.json`, de `TheMarginReportStillRejectsTheProjectSource`.

Cobertura: CA-1 en el paso 2; CA-2 en el 5; CA-3 en el 2; CA-4 en el 4; CA-5 en el 3; CA-6 en el 4; CA-7 en el 8.

## 7. Atajos prohibidos

- Sumar, paginar o rankear los cobros en memoria, o dejarle la suma al frontend.
- Escribir un agregado aparte para los cobros en vez de reutilizar la base común, o copiar el armado de filtros en otra clase.
- Editar `OrdersBranch`, `SalesBranch` o sus filtros «de paso».
- Referenciar Proyectos desde `Modules.Reporting.*`, o relajar `ReportingLayerTests`.
- Leer columnas de Proyectos sin anotarlas en `.claude/rules/sql-entre-modulos.md`.
- Excluir por lista negativa (`status <> 'Voided'`): dejaría entrar los cobros sin facturar.
- Escribir los estados como texto suelto en el SQL, o interpolar un valor.
- Fechar la venta con `paid_on`, `created_at` o el día en UTC.
- Recalcular los montos desde la cotización o el plan.
- Inventar un estado de pago, un campo, un prefijo para el número o un permiso.
- Poner `Project` en otra posición del enum, o dejar que margen lo acepte en silencio.
- Cambiar una cifra esperada de las pruebas de pedidos y POS más allá de la séptima entrada de `bySource`.
- Pruebas que sólo miran el status HTTP, o esperados calculados con el código bajo prueba.
- Insertar el cobro facturado con SQL a mano: no probaría la fila que el sistema guarda.
- Evidencia tomada a mano.
- Datos reales en una captura o un .json: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- Los nombres de los parámetros SQL y de los helpers del harness.
- Si el estado de pago de la fila se arma con un `CASE` o de otra forma, mientras los nombres salgan de los enums.
- Cómo comparte `OrdersReportProjectApiTests` el mundo de `OrdersReportPosApiTests`.
- La redacción de los comentarios, el mensaje del validador, las descripciones del copiloto, el README y la regla.
- Unir pruebas de un mismo paso si comparten la siembra, sin perder ninguna afirmación ni archivo de evidencia.
