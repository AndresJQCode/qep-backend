# Proyectos: ver el plan de cobro (`GET /projects/{id}/billing`)

Tarjeta 631 (Trello, `[backend]`): <https://trello.com/c/zWdaZkuD>. Rebanada 1 de 21. Rama `feature/projects-billing-plan-631`, desde
`develop` `44ba7e1a5`. Habilita la tarjeta frontend <https://trello.com/c/Fv2zbEuH>.

Risk: medio. Es la primera ruta de Proyectos que devuelve dinero: si se cuela por otra ruta o con otro permiso, lo ve quien no debe. Lo
mitigan un puerto aparte, un permiso propio y las pruebas de los pasos 2, 6 y 7.

## 1. Qué y por qué

Copia literal de la tarjeta:

> **Qué y por qué.** Quien administra los cobros de un proyecto necesita ver qué hay por cobrar y qué ya se cobró. Hoy el plan de pagos
> queda en la cotización aprobada y el proyecto no lo muestra. Rebanada 1 de 21.
>
> **Contrato aprobado por el owner (2026-12-22):** bajo `/api/v1/tenants/{tenantId}`.
> - Permiso (propuesto): `projects.billing.manage`. Cubre cobros, costos y rentabilidad. `projects.manage` conserva lo que ya ve de la
>   cotización.
> - `GET /projects/{id}/billing` con `projects.billing.manage` (propuesto).
> - Campos: `billingMode` (`Fixed`, `Executed`), `currency`, `cutDay` (1 a 28; `null` = último día), `nextCutOn` (`null` = no hay corte),
>   `milestones[]` {`id`, `name`, `trigger`, `phaseId`, `date`, `percent`, `base`, `taxableBase`, `exemptBase`, `taxAmount`, `total`,
>   `chargeId`}, `support` (`null` = sin soporte con precio), `charges[]`, `totals` {`agreed`, `charged`, `paid`, `pending`} (`agreed` es
>   `null` en `Executed`), `allowedActions[]`, `version`.
> - Errores (ya existen): 403 `authorization.denied`, 404 `projects.project.not_found`.
> - Dinero antes de IVA, salvo `taxAmount` y `total`.
> - Lo que no cambia: la cotización aprobada, y las rutas del tablero, que siguen sin mostrar dinero.
>
> **Arquitectura aprobada:** los cobros viven en Projects, en tablas propias fuera del tablero. El plan se lee de la cotización aprobada
> por una consulta propia de montos.
>
> **Fuera de esta rebanada:** marcar hitos y anular (2), factura y pago (3).
>
> **Decisiones pendientes del owner:** ninguna.

Criterios de aceptación, numerados para citarlos en la sección 6:

- **CA-1.** Los montos de los hitos son los congelados al aprobar la cotización.
- **CA-2.** Sin `projects.billing.manage`, y también desde otro tenant, responde 403.
- **CA-3.** Un proyecto en blanco responde `Executed` y sin hitos.
- **CA-4.** El permiso nuevo sale en el catálogo de permisos y tiene su política registrada.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa 15 (Cobros)
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: API

## 2. Diseño

Sin migración, tablas, eventos ni códigos de error nuevos, y sin referencias nuevas entre módulos. Un permiso y una ruta nuevos, los dos
del contrato aprobado.

### Términos (copiados de la tarjeta)

- **Cobro** (`ProjectCharge`): lo que se le cobra al cliente de un **Proyecto** en un momento dado, antes y después de facturarlo.
  _Evitar:_ cuenta de cobro. Nuevo.
- **Por cotización** (`Fixed`): forma de cobro que sigue el **Plan de pagos**. Nuevo.
- **Por lo ejecutado** (`Executed`): forma de cobro por las horas trabajadas. _Evitar:_ por ejecutado. Nuevo.

Del glosario (`docs/glosario.md`): **Proyecto** (`Project`), **Proyecto en blanco** (`Project` con `QuotationId` nulo), **Plan de pagos** e
**Hito** (`ProjectMilestone`), **Cotización de proyecto** (`Quotation` con `ProjectPlan`). La rama no toca el glosario.

### Piezas

| Pieza | Capa | Nombre |
| --- | --- | --- |
| Forma de cobro | `Modules.Projects.Domain` | `ProjectBillingMode { Fixed, Executed }` |
| Fecha del próximo corte | `Modules.Projects.Domain`, función pura | `BillingCut.NextOn(DateOnly today)` |
| Permiso | `Modules.Projects.Application` | `ProjectsPermissions.BillingManage = "projects.billing.manage"` |
| Puerto de montos | `Modules.Projects.Application` | `IProjectsBillingPlanSource`, `ProjectsBillingPlan`, `ProjectsBillingMilestone`, `ProjectsBillingAmounts` |
| Caso de uso | `Modules.Projects.Application` | `GetProjectBillingQuery`, `GetProjectBillingHandler` |
| Respuesta | `Modules.Projects.Application` | `ProjectBillingDto`, `ProjectBillingMilestoneDto`, `ProjectBillingSupportDto`, `ProjectChargeDto`, `ProjectBillingTotalsDto` |
| Ruta | `Modules.Projects.Api` | `MapGet("/{id:guid}/billing", GetBillingAsync)` |
| Adaptador | `Bootstrapper` | `ProjectsBillingPlanSource` |
| Registro | `Bootstrapper/Registration` | handler, adaptador, `PermissionDefinition`, política y permiso de `admin` |

### El puerto y su adaptador

`IProjectsBillingPlanSource.FindAsync(tenantId, quotationId, ct)` devuelve `ProjectsBillingPlan?`:

- `BillingMode` y `Currency`.
- `Milestones`: `Id`, `Name`, `Trigger` (texto), `PhaseId`, `Date`, `Percent` y sus `Amounts`.
- `Support`: `Amounts` o `null`.
- `ProjectsBillingAmounts`: `Base`, `TaxableBase`, `ExemptBase`, `TaxAmount`.

`ProjectsBillingPlanSource` es una proyección tipada de `QuotationsDbContext`, sin rastreo, sobre `Currency`, `ProjectPricing` y
`ProjectApproval`, con `TenantId`, `Id` y `DeletedAt == null` en el filtro. No carga líneas ni partes y **no calcula montos**:

- Los hitos y el soporte salen de `ProjectApproval.Milestones` y `ProjectApproval.Support`, que `Quotation.ApproveProject` congeló. Nunca de
  `ProjectPricing.Milestones` ni de `ProjectMilestoneAllocation.Allocate`.
- De `ProjectPricing` sólo sale `BillingMode`, que la aprobación no guarda.
- `Percent` es `Amount` si `Unit` es `Percent`, y `null` si es `Amount`.
- Devuelve `null` si la cotización no existe en el tenant, o no tiene precio o aprobación. Lo decide la aprobación y no `Status`.

`ProjectBillingMode` queda declarado en los dos módulos. El adaptador lo traduce con un `switch` exhaustivo, nunca por número, y usa un
alias en los `using`, porque ve los dos nombres.

### El caso de uso, en orden

1. `ProjectsAuthorization.EnsureAsync` con `ProjectsPermissions.BillingManage`: tenant y permiso (403 `authorization.denied`) y después el
   módulo (403 `tenancy.module_not_enabled`), antes de tocar el repositorio.
2. `IProjectRepository.FindAsync`, o `ProjectsNotFound.Project(id)` (404).
3. Sin `QuotationId`: `Executed`, moneda de `ITenantDefaultCurrency`, sin hitos ni soporte.
4. Con `QuotationId`: el plan por el puerto. Si vuelve `null` es `InvalidOperationException`: un proyecto sólo nace de una cotización
   aprobada, y ésta no se puede anular (`EnsureEditable`) ni eliminar (`CanBeDeleted`). No se disfraza de proyecto en blanco.
5. En `Executed`, `nextCutOn` es `BillingCut.NextOn(calendar.Today)`, con el «hoy» de `ITenantClock`. En `Fixed` es `null`.
6. Arma la respuesta. `total = base + taxAmount`.

`ITenantDefaultCurrency` e `ITenantClock` son de `Modules.Tenancy.Application`, la única dependencia de negocio que `ProjectsLayerTests`
permite.

### Alternativas descartadas

- **Camino corto: sumar los montos a `IProjectsQuotationSource` o al tablero.** Rompe la regla de que ese puerto no tiene dónde guardar un
  precio, y el contrato de que el tablero no muestra dinero.
- **Copiar el plan a Projects al crear el proyecto.** Duplica una foto ya inmutable y obliga a rellenar los proyectos existentes. La
  arquitectura aprobada es leerlo de la cotización.
- **Recalcular con `ProjectMilestoneAllocation.Allocate`.** No garantiza lo congelado (CA-1).
- **`IQuotationRepository.FindUntrackedAsync`.** Trae líneas y partes que no se usan. El precedente de la proyección ya existe.
- **SQL crudo por nombre de columna.** Compila aunque se renombre la columna. LINQ sobre el modelo no.
- **Reusar `projects.manage`.** El owner aprobó un permiso aparte.
- **Devolver `Executed` si falta el plan.** Escondería un dato roto detrás de una respuesta creíble.

### Decisiones tomadas por el spec

El contrato no fija estos puntos. El owner los ve en Code Review.

- **D-1. No se crea ninguna tabla todavía.** `charges[]` sale vacío y cada `chargeId` sale `null`, porque nada escribe un cobro hasta la
  rebanada 2. Esa rebanada crea la tabla propia junto con su escritor. Una tabla vacía ahora fijaría columnas sin nadie que las use.
- **D-2. `ProjectChargeDto` sólo lleva `id`.** Es lo que `chargeId` referencia. Los demás campos del cobro son contrato de la rebanada 2.
- **D-3. `cutDay` es siempre `null`.** Hoy no se guarda en ningún lado: lo agregan las rebanadas 4 (cotización) y 9 (ajustes). `null` ya
  significa «último día». En `Fixed` no aplica, y lo dice `nextCutOn: null`.
- **D-4. `nextCutOn` en `Executed` es el último día del mes en curso**, en la zona de la empresa. El mismo último día cuenta como corte de
  hoy. También sale con el proyecto pausado. El proceso que hace el corte llega en la rebanada 10; hasta entonces la fecha es informativa.
- **D-5. `percent` es `null` en un hito acordado por monto.** No se deriva un porcentaje que nadie acordó. El de una fase opcional aceptada
  también es por monto. El contrato no lo marcaba anulable: hay que decírselo al frontend al cerrar.
- **D-6. `support` lleva `base`, `taxableBase`, `exemptBase`, `taxAmount`, `total` y `chargeId`.** El contrato no detalla su forma. Son los
  montos congelados con los nombres del hito, y `chargeId` porque la rebanada 2 también lo cobra. Los días de soporte no viajan.
- **D-7. Totales, antes de IVA.** `agreed` es la suma de `base` de hitos y soporte; `null` en `Executed`. `charged` y `paid` son 0.
  `pending` es la suma de `base` de los hitos y el soporte sin cobro. Así, el anticipo de un proyecto `Executed` cuenta como pendiente, y
  en uno en blanco es 0. Las horas sin cobrar no entran: son de la rebanada 8.
- **D-8. `allowedActions` sale `[]`.** La primera acción llega con la rebanada 2. No se anuncia una ruta que no existe.
- **D-9. `version` es 0.** Es la versión de los ajustes de cobro, que todavía no tienen fila. Es la convención del repo para ese caso
  (`IfMatchZero.Accepted`), y el `PUT` de la rebanada 9 la usará en `If-Match`. No es la versión del tablero: cobrar no debe chocar con
  mover historias. No se manda `ETag`.
- **D-10. El permiso es de núcleo, con `OfferedWith = [projects]`, y de fábrica sólo en `admin`,** como los otros tres. No exige además
  `projects.read`. No hace elegible como responsable del proyecto. Un rol propio ya creado no lo recibe solo: lo marca el administrador.
- **D-11. En la matriz de roles va en su propia fila:** entidad `projects.billing`, etiqueta «Cobros de proyectos», acción `manage`, riesgo
  `medium`. `projects.project/manage` ya está ocupada y dos permisos no caben en una celda (`NoEntityRepeatsAnAction`).
- **D-12. Una fase opcional agregada después al proyecto no sale en el plan.** No tiene montos congelados; es la rebanada 17.
- **D-13. Un proyecto de otra empresa pedido por la ruta propia es 404,** como en `GET /projects/{id}`. La ruta de otra empresa es 403.

## 3. Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
| --- | --- |
| `GetProjectBillingHandler` | `src/Modules/Projects/Modules.Projects.Application/ProjectReads.cs` (`GetProjectQuotedScopeHandler`) |
| DTO con el motivo escrito | `src/Modules/Projects/Modules.Projects.Application/ProjectsDtos.cs` |
| Puerto y sus records | `src/Modules/Projects/Modules.Projects.Application/ProjectsPorts.cs` (`IProjectsCustomerLookup`) |
| `ProjectsBillingPlanSource` | `src/Bootstrapper/ProjectsCustomerLookup.cs` (proyección tipada que no decide) |
| «Hoy» de la empresa en un handler | `src/Modules/Projects/Modules.Projects.Application/ProjectTimeEntries.cs` |
| `BillingCut` | `src/Modules/Loans/Modules.Loans.Domain/LoanCalendar.cs` (fin de mes, función pura) |
| Ruta | `src/Modules/Projects/Modules.Projects.Api/ProjectsEndpoints.cs` (`GetProjectAsync`) |
| Permiso, política y registro | `src/Bootstrapper/Registration/ProjectsRegistration.cs` (`ProjectsPermissions.Work`) |
| Permiso de fábrica | `src/Bootstrapper/Registration/AuthorizationRegistration.cs` (bloque de Proyectos en `admin`) |
| Pruebas del handler | `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectReadsHandlerTests.cs` |
| Pruebas HTTP con evidencia | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsBlankApiTests.cs` y `ProjectsAccessApiTests.cs` |
| Siembra por SQL | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsQuotationSeed.cs` (`ApproveAsync`) |

## 4. Reglas del repo que aplican

De `CLAUDE.md`:

- **Un permiso nuevo necesita dos mitades:** la constante en `ProjectsPermissions` y su política en `AddProjectsModulePolicies` de
  `src/Bootstrapper/Registration/ProjectsRegistration.cs`. Sin la política el síntoma es 500, no 403.
- **Aislamiento de tenant, doble capa:** la política en la ruta y la revalidación en el handler. 403, nunca 404. Todo método de repositorio
  o puerto recibe `tenantId`.
- **Backend for frontend:** la pantalla no calcula, y el motivo de cada decisión discutible va en el DTO. Las colecciones viajan completas,
  también vacías. Los enums viajan por nombre.
- **El `Up` de una migración nunca borra datos.** Esta tarjeta no lleva migración; si apareciera una, algo se salió del plan.
- **TDD con evidencia literal** de RED y GREEN. El implementador no corre el gate.
- **Textos en español colombiano, tuteando.** Los `.cs` se editan con la herramienta de edición, nunca con `Set-Content`.

De `.claude/rules/` y de las pruebas:

- `projects.md`: no exigir permisos de otros módulos para leer lo propio.
- `sql-entre-modulos.md`: se evita por diseño, porque el adaptador usa LINQ tipado.
- `quotations-pos-catalog.md`: las columnas `jsonb` del proyecto las escribe sólo el agregado. Aquí sólo se leen.
- `build-y-despliegue.md`: sin migración, cualquier orden de réplicas sirve. El backend se despliega antes que el frontend.
- `tenancy-y-servicios.md`: toda plantilla de rol es un subconjunto de `admin`, y un permiso que `admin` no lleva no se puede asignar.
- `tests/ArchitectureTests`: `ProjectsLayerTests` no cambia. `CompositionRootTests` sí, por el permiso nuevo. `test-feature.ps1` avisará
  «Requiere autorización del owner»: no frena el merge, pero se nombra en el comentario de cierre.
- Evidencia (`docs/evidencia.md` del plugin `qcode-dev-ai` 0.36.0): `.json` en `TestResults/evidencia/`, escritos por las pruebas con
  `tests/Shared/ApiEvidence.cs`, sólo con datos de seed.

## 5. Archivos

Crear:

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Projects/Modules.Projects.Domain/ProjectBillingMode.cs` | La forma de cobro de un proyecto |
| `src/Modules/Projects/Modules.Projects.Domain/BillingCut.cs` | La fecha del próximo corte, función pura |
| `src/Modules/Projects/Modules.Projects.Application/ProjectBilling.cs` | `GetProjectBillingQuery` y su handler |
| `src/Modules/Projects/Modules.Projects.Application/ProjectBillingDtos.cs` | La respuesta, con el motivo de cada decisión |
| `src/Bootstrapper/ProjectsBillingPlanSource.cs` | El adaptador que lee los montos congelados |
| `tests/Modules/Projects/Modules.Projects.UnitTests/BillingCutTests.cs` | Pruebas del próximo corte |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectBillingHandlerTests.cs` | Pruebas del caso de uso |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectBillingApiTests.cs` | Pruebas HTTP contra Postgres, con evidencia |

Modificar:

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Projects/Modules.Projects.Application/ProjectsPermissions.cs` | Constante `BillingManage` |
| `src/Modules/Projects/Modules.Projects.Application/ProjectsPorts.cs` | `IProjectsBillingPlanSource` y sus records |
| `src/Modules/Projects/Modules.Projects.Api/ProjectsEndpoints.cs` | La ruta, con 200, 403 y 404 declarados |
| `src/Bootstrapper/Registration/ProjectsRegistration.cs` | Handler, adaptador, definición del permiso y política |
| `src/Bootstrapper/Registration/AuthorizationRegistration.cs` | El permiso en `admin` |
| `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` | Conteo de permisos, definición, política y oferta por módulo |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectsTestDoubles.cs` | Dobles del puerto y de la moneda de la empresa |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsQuotationSeed.cs` | Siembra de una aprobación con precio, hitos y soporte |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsApiHarness.cs` | Cliente con sólo `projects.billing.manage` |
| `README.md` | Sección «Proyectos (plan de cobro)» con permiso, ruta y campos |
| `.claude/rules/projects.md` | Regla: el dinero sale sólo por `IProjectsBillingPlanSource` y de lo congelado |

`docs/estado.md`, su registro y `docs/glosario.md` no se tocan en la rama.

## 6. Pasos

Cada paso escribe primero la prueba, la ve fallar y después hace el cambio. Un commit por paso.

### Datos de la siembra

Montos literales, con ids fijos. `ProjectsQuotationSeed` gana `ApproveWithBillingAsync`, que escribe por SQL `status`, `currency`,
`project_plan_pricing` y `project_approval`. `ApproveAsync` no cambia.

Proyecto `Fixed`, en `USD` (distinta de la moneda `COP` de la empresa, para que se note de dónde sale):

| Hito | Disparador | Unidad | `percent` | `base` | `taxableBase` | `exemptBase` | `taxAmount` | `total` |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Anticipo | `Approval` | `Percent` 40 | 40 | 4000000 | 3000000 | 1000000 | 570000 | 4570000 |
| Entrega de Descubrimiento | `PhaseDelivery`, fase `DiscoveryPhase` | `Amount` | `null` | 5000000 | 5000000 | 0 | 950000 | 5950000 |
| Cierre | `Date`, 2027-03-31 | `Percent` 10 | 10 | 1000000 | 0 | 1000000 | 0 | 1000000 |
| App móvil (opcional aceptada, id `MobilePhase`) | `PhaseDelivery`, fase `MobilePhase` | `Amount` | `null` | 2000000 | 2000000 | 0 | 380000 | 2380000 |
| Soporte | | | | 500000 | 500000 | 0 | 95000 | 595000 |

Totales: `agreed` 12500000, `charged` 0, `paid` 0, `pending` 12500000. En `project_plan_pricing`, los mismos ids llevan nombres y montos
**trampa** (por ejemplo, 4444444), que no deben salir.

Proyecto `Executed` con cotización: un anticipo `Approval`, `Percent` 20, base 2000000 gravada, IVA 380000 y total 2380000, sin soporte.
`agreed` `null`, `pending` 2000000.

### Bloque A: permiso y caso de uso (sin contenedores)

1. **Permiso en el catálogo (CA-4).** Pruebas en `CompositionRootTests`:
   - `TheProjectBillingPermissionIsCoreAndGoesOnlyToAdmin` (nueva): la constante vale `projects.billing.manage`; `admin` la lleva y ninguna
     plantilla de rol la lleva; la definición es de categoría «Proyectos», sin `RequiredModules`, con la forma de D-11.
   - `TheCorePermissionsOfACapabilityAreOfferedOnlyWithIt`: suma `("projects.billing.manage", "projects")`.
   - El conteo de permisos pasa de 154 a 155, con su línea de comentario.

   Cambio: la constante, el `PermissionDefinition` («Gestionar cobros de proyectos», «Permite ver y administrar los cobros, los costos y la
   rentabilidad de los proyectos.») y el permiso en `admin`.
2. **Política registrada (CA-4).** Prueba: `TheProjectsPermissionsHaveTheirPolicies` suma `BillingManage` y afirma que su política existe.
   Cambio: `AddPolicy` en `AddProjectsModulePolicies`.
3. **Próximo corte.** Prueba `BillingCutTests.TheNextCutIsTheLastDayOfTheCurrentMonth`, con literales: 2026-12-22 da 2026-12-31;
   2027-02-10 da 2027-02-28; 2028-02-01 da 2028-02-29; 2027-01-31 da 2027-01-31. Cambio: `BillingCut`.
4. **Proyecto en blanco (CA-3) y accesos (CA-2) en el handler.** Pruebas en `ProjectBillingHandlerTests`:
   - `ABlankProjectIsExecutedWithoutMilestonesInTheTenantCurrency`: `Executed`, moneda de la empresa, `milestones` y `charges` vacíos,
     `support` y `agreed` `null`, los otros totales en 0, `cutDay` `null`, `allowedActions` vacío y `version` 0.
   - `TheNextCutUsesTheTenantDay`: a las 2027-02-01T03:00Z en Bogotá todavía es 31 de enero, y el corte es 2027-01-31.
   - `WithoutBillingManageOrInAnotherTenantItIsDenied`: con `projects.read` y `projects.manage` pero sin el permiso nuevo, y con el permiso
     en otro tenant, lanza `authorization.denied`.
   - `WithTheModuleOffItIsModuleNotEnabled` y `AnUnknownProjectIsNotFound`: los códigos que ya existen.

   Cambio: `ProjectBillingMode`, los DTO, el puerto, la consulta, el handler y los dobles.
5. **Proyecto con cotización.** Pruebas en `ProjectBillingHandlerTests`:
   - `AFixedProjectShowsItsMilestonesSupportAndTotals`: los valores de la tabla, en el mismo orden, `total` con IVA, `nextCutOn` `null`,
     cada `chargeId` `null` y `percent` `null` en los hitos por monto.
   - `AnExecutedProjectKeepsItsAdvanceAndHasNoAgreedTotal`: el anticipo sale, `agreed` es `null`, `pending` es 2000000 y hay `nextCutOn`.
   - `AQuotationWithoutAFrozenPlanFailsLoudly`: el puerto devuelve `null` y el handler lanza `InvalidOperationException`.

   Cambio: la rama con cotización y los totales.

### Bloque B: ruta y adaptador (integración filtrada por nombre)

6. **Accesos por HTTP (CA-2).** Pruebas en `ProjectBillingApiTests`:
   - `WithoutBillingManageTheBillingIs403`: un cliente con `projects.read`, `projects.manage` y `projects.work` recibe 403. Deja
     `projects_billing_forbidden.json`. Aquí frena la política de la ruta, así que el cuerpo viene vacío, como en las demás rutas: se
     afirma el status. El código lo afirma el paso 4.
   - `AnotherTenantInTheRouteIs403Never404`: con el permiso en otra empresa, 403 `authorization.denied`. Deja
     `projects_billing_other_tenant_forbidden.json`.
   - `AnUnknownProjectIs404`: 404 `projects.project.not_found`. Deja `projects_billing_not_found.json`.

   Cambio: la ruta y los registros del handler y del adaptador. El RED de `WithoutBillingManageTheBillingIs403` es 404, porque la ruta no
   existe.
7. **Los montos congelados (CA-1) y el tablero sin dinero.** Pruebas:
   - `TheMilestonesAreTheOnesFrozenAtApproval`: crea el proyecto con `POST /from-quotation` sobre la siembra `Fixed`, lee con **sólo**
     `projects.billing.manage` y afirma los valores de la tabla y `USD`. Ningún nombre ni monto trampa aparece en el cuerpo. Deja
     `projects_billing_fixed.json`.
   - `ChangingTheStoredPricingDoesNotMoveTheFrozenAmounts`: cambia por SQL los hitos de `project_plan_pricing` y la respuesta es idéntica.
   - `AnExecutedQuotationShowsOnlyItsAdvance`: los valores de la siembra `Executed`. Deja `projects_billing_executed_advance.json`.
   - `TheBoardRoutesStillCarryNoMoney`: con la siembra `Fixed`, `GET /projects`, `GET /projects/{id}` y `GET /projects/{id}/quoted-scope` no
     traen ningún monto de la tabla ni propiedades `milestones`, `totals` o `currency`. Es de caracterización: nace en verde.

   Cambio: `ProjectsBillingPlanSource` y la siembra.
8. **Proyecto en blanco por HTTP (CA-3).** Prueba `ABlankProjectIsExecutedWithoutMilestones`: crea uno con `POST /projects` y afirma
   `Executed`, `COP`, listas vacías, `agreed` `null` y un `nextCutOn` que es último día de mes. Deja `projects_billing_blank.json`. Es de
   caracterización si los pasos 4 y 6 ya la dejan en verde.
9. **Documentación.** `README.md` y `.claude/rules/projects.md`. Sin prueba: no cambia comportamiento.

Archivos de evidencia esperados: `projects_billing_fixed.json`, `projects_billing_executed_advance.json`, `projects_billing_blank.json`,
`projects_billing_forbidden.json`, `projects_billing_other_tenant_forbidden.json` y `projects_billing_not_found.json`.

Cobertura: CA-1 en el paso 7; CA-2 en 4 y 6; CA-3 en 4 y 8; CA-4 en 1 y 2.

## 7. Atajos prohibidos

- Agregar montos a `IProjectsQuotationSource`, a `ProjectsQuotationFacts` o a `ProjectBoardDto`.
- Recalcular hitos o IVA, o leerlos de `ProjectPricing.Milestones`.
- Hacer sumas o decidir reglas de cobro en el adaptador o en el endpoint.
- Referenciar `Modules.Quotations.*` desde Projects, o relajar `ProjectsLayerTests`.
- Aceptar `projects.manage` en la ruta, o hacer que `projects.billing.manage` abra otra ruta.
- Registrar la constante sin su política, o subir el conteo de permisos sin las demás aserciones.
- Crear ya la tabla de cobros, columnas de corte o acciones de las rebanadas 2 y 3.
- Convertir un plan faltante en un proyecto en blanco, o atrapar la excepción.
- Usar la fecha de la máquina en vez de `ITenantClock`.
- Fijar `COP` en el código.
- Pruebas que calculan el esperado con `ProjectMilestoneAllocation` o repiten la suma del handler: los esperados son los literales de la
  sección 6.
- Evidencia tomada a mano.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- Los nombres de los métodos privados y cómo se reparte el armado de la respuesta.
- Si los DTO comparten un record interno de montos, mientras el JSON conserve los campos planos del contrato.
- La forma de los parámetros de `ApproveWithBillingAsync` y los ids fijos nuevos de la siembra.
- La redacción exacta de los comentarios XML, del README y de la regla.
- Unir pruebas de un mismo paso si comparten la siembra, sin perder ninguna afirmación ni archivo de evidencia.
