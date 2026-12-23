---
paths:
  - "src/Modules/Companies/**"
  - "tests/Modules/Companies/**"
  - "src/BuildingBlocks/BuildingBlocks.Infrastructure/*ReferenceLock*.cs"
  - "src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsUnitOfWork.cs"
  - "src/Modules/Store/Modules.Store.Infrastructure/Persistence/StoreUnitOfWork.cs"
  - "src/Modules/Wholesale/Modules.Wholesale.Infrastructure/Persistence/WholesaleUnitOfWork.cs"
  - "src/Modules/Shopify/Modules.Shopify.Infrastructure/Persistence/ShopifyUnitOfWork.cs"
  - "src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/SiigoUnitOfWork.cs"
  - "src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoicingUnitOfWork.cs"
  - "src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollUnitOfWork.cs"
  - "src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsUnitOfWork.cs"
---

# Compañías (borrar una compañía sin dejar referencias colgando)

Reglas de `qep-backend` que no se deducen leyendo el código. Se cargan solas al leer o editar un
archivo que coincide con `paths` (arriba). Las reglas generales están en [`CLAUDE.md`](../../CLAUDE.md).
Spec: `docs/superpowers/specs/2026-12-12-orphan-references-followups-design.md` (nace del de
`2026-12-11-orphan-references-on-delete-design.md`).

- **Borrar una compañía es consultar y confirmar bajo un candado, no sólo consultar.** `DeleteCompanyHandler` consulta
  `ICompanyUsage` (`CompanyUsageChecker`, ver `sql-entre-modulos.md`) antes de abrir la transacción (el rechazo barato), y después de
  `BeginTransactionAsync` toma el exclusivo de `CompanyReferenceLock.Protocol` (`ICompaniesUnitOfWork.LockCompanyReferencesAsync`) y
  **vuelve a consultar, en sentencia aparte**, como `DeleteSupplierHandler`. Sin transacción y sin candado, la consulta y el commit no
  son atómicos: un escritor de una tabla sin FK que confirma entre las dos deja una fila huérfana. Las tablas **con** FK contra
  `companies.companies` no necesitan el candado: las frena PostgreSQL y `CompaniesUnitOfWork` traduce la violación a
  `companies.company.in_use`, también en la carrera.
- **Cada escritor de una tabla sin FK toma el candado compartido en su unidad de trabajo**, nunca sólo en el handler (un
  `IExternalOrderWriter` o una siembra se saltarían el handler). La unidad de trabajo declara su fuente y guarda con
  `ReferenceLock.SaveHoldingAsync`: sólo una referencia **nueva o cambiada** toma el candado, comprueba que la compañía exista y, si el
  borrado ganó la carrera, no guarda nada y responde el código que ese módulo ya usa para «la compañía no existe»:

  | Unidad de trabajo | Referencia | Respuesta si ya no existe |
  | --- | --- | --- |
  | `QuotationsUnitOfWork` | `Quotation` / `Order` → `BillingAccount.CompanyId` (owned), junto con el cliente en un mismo guardado | 422 `quotation.billing.company_not_found` |
  | `StoreUnitOfWork` | `OnlineStore.Currencies[].BillingAccount.CompanyId` (`OwnsMany` → `OwnsOne`) | 404 `quotation.billing.company_not_found` (constante propia: Store no ve Quotations) |
  | `WholesaleUnitOfWork` | `Distributor.BillingCompanyId` | 422 `wholesale.distributor.company_invalid` |
  | `ShopifyUnitOfWork` | `ShopifyStore.Billing.CompanyId` (owned) | 422 `shopify.store.billing_account_not_found` |
  | `SiigoUnitOfWork` | `SiigoSettings.CompanyId` | 422 `siigo.settings.company_invalid` |
  | `PayrollUnitOfWork` | `PayrollConcept.CompanyId`, `RecurringConcept.CompanyId` | 404 `payroll.company.not_found` |
  | `ProjectsUnitOfWork` | `ProjectBillingSettings.BillingCompanyId` y `ProjectCharge.BillingCompanyId` (la congelada al confirmar, tarjeta 651), junto con el cliente en un mismo guardado | 422 `projects.billing.company_invalid` |
  | `InvoicingUnitOfWork` | `CompanyInvoicingProvider.CompanyId`, sólo las filas con `ConnectionId` (spec 2026-12-15) | 422 `invoicing.assignment.company_invalid` |

  `InvoicingUnitOfWork` sostiene **dos** protocolos al guardar una asignación con conexión: el de la empresa (`CompanyReferenceLock`) y
  el de la conexión (`IntegrationConnectionReferenceLock`, spec 2026-12-16), en ese orden.
  `InvoicingUnitOfWork` arma las referencias a mano en vez de usar `ReferenceLock.Collect`: éste ignora una llave que no se modificó, y la
  clave de `company_providers` (`tenant_id, company_id`) nunca cambia. Una fila sin conexión («Sin proveedor») no toma el candado: no
  nombra la empresa para el borrado (`CompanyUsageChecker` tampoco la cuenta). `AssignmentWriter` abre la transacción antes de guardar,
  que es lo que exige el protocolo.

  El protocolo vive una sola vez en `ReferenceLock` (`customers.md`): una unidad de trabajo declara su `ReferenceSource` o su
  `OwnedReferenceSource` (la referencia vive en una dependiente que no tiene `TenantId`; el tenant sale de la raíz y el camino de
  navegaciones baja hasta ella) y no copia `HoldAllAsync`, el chequeo de aislamiento ni un `pg_advisory_xact_lock` a mano. Un guardado
  con referencias de dos protocolos (cotización: cliente y compañía) usa `ReferenceLock.SaveHoldingAsync(dbContext, grupos, …)`, que
  sostiene todos los candados en una transacción, en orden fijo por prefijo de clave.
- **Wholesale toma el compartido antes de escribir el correo de la compañía.** Invitar y editar cambiando de compañía escriben
  `companies.companies.email` (`IWholesaleBillingCompanyEmail`) antes del guardado, en la misma transacción. Si el compartido se
  tomara recién al guardar, ese `UPDATE` ya tendría el candado de fila que el `DELETE` necesita mientras el borrado tiene el
  exclusivo, y la base abortaría uno con `40P01`. Por eso `InviteDistributorHandler` y `UpdateDistributorHandler` llaman a
  `IWholesaleUnitOfWork.HoldCompanyReferenceAsync` **justo después de `BeginTransactionAsync`**. Atrapar el `40P01` y reintentar sería
  arreglar el síntoma: el orden de candados es la causa. Si otro flujo escribe una fila con FK a `companies.companies` y después
  guarda una referencia sin FK en la misma transacción, necesita el mismo adelanto (Payroll hoy no lo tiene: cada guardado es uno).
- **El jsonb de `ai` no toma el candado, a propósito.** `AiUnitOfWork` no comprueba que la compañía exista: una cuenta de cobro que
  no resuelve es un aviso (`AgentConfigValidator`, `quotation_billing_account_unavailable`, plan 2026-11-17 A3) y el borrador se
  guarda igual con cualquier id. Con el candado un agente seguiría pudiendo nombrar una compañía borrada (guardando después del
  borrado), así que sólo achicaría una dirección de la carrera. Ahí `CompanyUsageChecker` es la única red.
- **Una tabla nueva que nombre una compañía sin FK** entra en `CompanyUsageChecker` **y** en la unidad de trabajo de su módulo
  (fuente de `CompanyReferenceLock`), o el borrado la deja colgando y la carrera la deja pasar. Si se le pone FK, basta la FK.
- **Las pruebas de la carrera** toman el exclusivo de `CompanyReferenceLock.Protocol` a mano en otra conexión (o un escritor con el
  compartido), esperan en `pg_locks` o con una ventana corta y comprueban el código. Nunca simulan `ICompanyUsage` ni el candado, ni
  «prueban» la espera con `Task.Delay` solo: la compañía de la prueba suele tener FK de otros módulos, y el borrado simulado las salta
  con `SET LOCAL session_replication_role = replica`.
