---
paths:
  - "src/Modules/Projects/**"
  - "tests/Modules/Projects/**"
---

# Proyectos

Reglas de `qep-backend` que no se deducen leyendo el código. Se cargan solas al leer o editar un
archivo que coincide con `paths` (arriba). Las reglas generales están en [`CLAUDE.md`](../../CLAUDE.md).
Spec: `docs/superpowers/specs/2026-12-21-projects-customer-reference-587-design.md`.

- **El alta en blanco (`POST /projects`) exige sólo `projects.manage`, no `customers.customer.read`** (decisión del owner, 2026-12-21). La
  respuesta muestra `customerName`, un nombre de la propia empresa y sólo de un id que ya se conoce; exigir además el permiso de Clientes
  impediría crear proyectos a quien sólo gestiona proyectos. El aislamiento no cambia: un cliente de otra empresa da 422. Lo fija
  `CreatingABlankProjectDoesNotNeedToReadCustomers`.
- **El 422 `projects.project.customer_not_found` marca el campo que el formulario tiene.** El alta en blanco responde `errors.customerId`
  (`ProjectWriteRules.CustomerNotFound`); desde cotización no hay campo de cliente y responde `errors.quotationId`
  (`QuotationCustomerNotFound`). La unidad de trabajo, que comprueba el cliente bajo candado, no sabe qué formulario la llamó y lanza el de
  cliente: `CreateProjectFromQuotationHandler` lo traduce. No agregues ahí una comprobación previa ni hagas que la unidad de trabajo elija la
  clave mirando `QuotationId`.
- **El dinero de un proyecto sale sólo por `IProjectsBillingPlanSource` y de lo congelado** (spec `2026-12-22-project-billing-plan-631-design.md`,
  tarjeta 631). Los hitos y el soporte se leen de `ProjectApproval`, que `Quotation.ApproveProject` congeló; nunca de `ProjectPricing.Milestones` ni
  de `ProjectMilestoneAllocation.Allocate`, que no garantizan lo congelado. No sumes montos a `IProjectsQuotationSource`, a
  `ProjectsQuotationFacts` ni al tablero (`ProjectBoardDto`): el tablero no muestra dinero y lo fija `TheBoardRoutesStillCarryNoMoney`. La ruta pide
  `projects.billing.manage`, no `projects.manage`. El adaptador no calcula ni decide: las sumas y las reglas de cobro van en el handler.
