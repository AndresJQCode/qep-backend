# Seguimientos de referencias huérfanas — diseño

Fecha: 2026-12-12. Rama: `fix/orphan-references-followups` (base `develop` 9fd07b518). Repo: `qep-backend`.

**Nombres.** Como en el spec de origen (`2026-12-11-orphan-references-on-delete-design.md`): en `docs/glosario.md`, **Empresa** es
el tenant (`Tenant`); la entidad del módulo Companies se llama aquí **compañía** (`Company`, `companies.companies`). **Período
congelado** es un período de nómina `Approved` o `Closed` con resultado guardado del empleado (`IPayrollFrozenPeriods`).

## 1. Qué y por qué

Copia literal de la tarjeta:

> Título: [backend] Seguimientos de referencias huérfanas: guard de nómina al renovar/reincorporar contrato y candado de carrera al borrar compañía
> Origen: cierre de https://trello.com/c/UGbMXQWz (merge 5fb426e4b en develop). Spec de origen: docs/superpowers/specs/2026-12-11-orphan-references-on-delete-design.md (sección «Qué se parte»; ya lo puedes leer en el worktree, y úsalo como modelo de formato).
> 1. Guard de nómina en Renew, ConvertToIndefinite y Reincorporate (Hr): también extienden días de contrato dentro de períodos de nómina y hoy no pasan por AssignmentPayrollGuard. Reusar EnsureClosingFree o un guard hermano; código 422 en el estilo de hr.contract.used_by_payroll.
> 2. Candado de carrera al borrar compañía: la consulta previa de ICompanyUsage y el commit no son atómicos en las tablas sin FK (quotations, orders, store_currencies, wholesale.distributors, shopify.stores, siigo.settings, payroll.concepts/recurring_concepts, jsonb de ai). Declarar un CompanyReferenceLock sobre ReferenceLock (ver .claude/rules/customers.md y SupplierReferenceLock en mayorista-compras.md). Corregir de paso los dos comentarios de DeleteCompany.cs y CompanyUsageChecker.cs que dicen que la FK/transacción cubre la carrera.
> 3. Pruebas menores pendientes de la revisión: filtro por tenant de ai.agent_versions en CompanyUsageCheckerTests (hoy se inserta sólo en ai.agents); period_notes en EmployeeDeletionPayrollApiTests; Draft/Reopened y convertir/desactivar con fecha posterior en ContractClosingPayrollGuardApiTests; helper para el par ListForEmployeeAsync + EnsureClosingFree repetido en Terminate, Deactivate y ChangeContractType.
> Severidad media-baja. Sin migración prevista.

Criterios de aceptación:

- **CA-1.** `POST /api/v1/tenants/{tenantId}/hr/employees/{employeeId}/contracts/{contractId}/renewals` cuyos días agregados (del día
  siguiente al fin vigente hasta `newEndDate`) alcanzan un período congelado de la compañía del contrato responde
  `422 hr.contract.used_by_payroll` y no cambia nada: el contrato conserva su fin y no nace la renovación.
- **CA-2.** `POST …/contracts/{contractId}/convert-to-indefinite` de un contrato a término fijo cuyo día siguiente al fin cae en un
  período congelado, o antes de él, responde `422 hr.contract.used_by_payroll` y el contrato sigue `FixedTerm` con su fin.
- **CA-3.** `POST …/hr/employees/{employeeId}/reincorporate` cuyo contrato nuevo (del inicio al fin, o abierto) alcanza un período
  congelado de la compañía del contrato nuevo responde `422 hr.contract.used_by_payroll` y el empleado sigue sin contrato vigente.
- **CA-4.** Un período `Draft`, `Liquidated` o `Reopened` no bloquea CA-1 a CA-3, y renovar un contrato cuyo fin cae después del
  período congelado, o reincorporar con inicio posterior a su fin, sigue respondiendo 200.
- **CA-5.** Terminar, convertir de tipo y desactivar siguen respondiendo `422 hr.contract.used_by_payroll` en los mismos casos de hoy,
  ahora por un solo componente que hace el par consulta + guard (sin el par repetido en los tres handlers); un período `Draft` o
  `Reopened` no bloquea terminar, y convertir o desactivar con fecha posterior al fin del período congelado responden 200.
- **CA-6.** `DELETE /api/v1/tenants/{tenantId}/companies/{companyId}` toma el candado exclusivo de la compañía
  (`CompanyReferenceLock`) dentro de su transacción y vuelve a consultar `ICompanyUsage` ya con él: si un escritor en vuelo que
  tenía el candado compartido confirma una fila que nombra la compañía, el borrado responde `422 companies.company.in_use` y la
  compañía sigue existiendo.
- **CA-7.** Guardar una referencia **nueva o cambiada** a una compañía toma el candado compartido de esa compañía y comprueba que siga
  existiendo; si el borrado ganó la carrera, no se guarda nada y responde el código que ese módulo ya usa para «la compañía no
  existe»: cotización y pedido `422 quotation.billing.company_not_found`; monedas de la tienda `404 quotation.billing.company_not_found`;
  distribuidor `422 wholesale.distributor.company_invalid`; tienda de Shopify `422 shopify.store.billing_account_not_found`;
  configuración de Siigo `422 siigo.settings.company_invalid`; concepto y concepto recurrente de nómina `404 payroll.company.not_found`.
- **CA-8.** Los comentarios de `DeleteCompany.cs`, `CompanyUsageChecker.cs` y la entrada de `CompanyUsageChecker` en
  `.claude/rules/sql-entre-modulos.md` dejan de decir que la FK o la transacción cubren la carrera de las tablas sin FK; la regla del
  candado queda escrita en `.claude/rules/`.
- **CA-9.** `CompanyUsageCheckerTests` prueba que una fila de `ai.agent_versions` de **otro** tenant no marca la compañía como usada, y
  `EmployeeDeletionPayrollApiTests` que un empleado con sólo una nota del período (`period_notes`) no se borra
  (`422 hr.employee.not_deletable`, `canDelete: false`).

`Prototipo: ninguno (sin UI)`
`Necesidad: ninguna (tarjeta de revisión técnica)`
`Evidencia: API` — `422 hr.contract.used_by_payroll` sale en tres rutas de Hr que antes respondían 200 en ese caso (`renewals`,
`convert-to-indefinite`, `reincorporate`). Los códigos de CA-6 y CA-7 ya existían en sus rutas: sólo cambia que la carrera ahora los
alcanza. Al cerrar se crea la tarjeta `[frontend]` con el contrato (skill `qcode-dev-ai:entregar-al-otro-repo`).

## 2. Diseño

### Lo verificado en el código (develop 9fd07b518)

**Caso 1, extender un contrato.** `RenewContractHandler` (`RenewContract.cs`), `ConvertContractToIndefiniteHandler`
(`ConvertContractToIndefinite.cs`) y `ReincorporateEmployeeHandler` (`ReincorporateEmployee.cs`) mutan el agregado sin mirar la nómina:
ninguno inyecta `IFrozenPayrollPeriods`. Los tres usan `ContractWrites`. `AssignmentPayrollGuard.EnsureClosingFree` ya existe
(rango abierto desde el primer día sin cubrir, código `HrErrorCodes.ContractUsedByPayroll`, 422). Lo que la tarjeta dice es cierto.
Son el sentido contrario de un cierre: **agregan** días, y una quincena congelada que cruza el fin viejo ya calculó al empleado como
retirado ese día.

- Renovar agrega `(finVigente + 1, newEndDate)`.
- Convertir a indefinido agrega `(finVigente + 1, abierto)`; sin fin vigente no hay días que agregar y el dominio ya rechaza.
- Reincorporar agrega `(next.Terms.StartDate, next.Terms.EndDate)` en `next.Terms.CompanyId`. El caso real: terminado el 5, quincena
  1–15 aprobada con 5 días, reincorporado el 12 en la misma compañía.

**El par repetido.** `TerminateContract.cs:40-41`, `ChangeContractType.cs:45-46` y `DeactivateEmployee.cs:46-47` repiten
`frozenPayroll.ListForEmployeeAsync` + `AssignmentPayrollGuard.EnsureClosingFree`. Es cierto.

**Caso 2, la carrera al borrar una compañía.** `DeleteCompanyHandler` consulta `ICompanyUsage.IsUsedAsync` y después `Remove` +
`SaveChangesAsync`, **sin transacción explícita**: la consulta corre en autocommit y el `DELETE` en la transacción que abre
`SaveChanges`. Una fila escrita entre las dos en una tabla sin FK queda huérfana. Los dos comentarios que la tarjeta nombra son
falsos para esas tablas:

- `DeleteCompany.cs` (resumen, segundo punto): la traducción de la FK «queda también como red para la carrera entre la consulta previa
  y el commit». Sólo vale para las tablas **con** FK.
- `CompanyUsageChecker.cs` (resumen): «la consulta corre en la transacción del borrado» (hoy no hay transacción cuando corre) y «esa
  traducción queda como red para la carrera».
- La entrada de `CompanyUsageChecker` en `.claude/rules/sql-entre-modulos.md` repite «(red para la carrera)».

Escritores de las tablas sin FK (todos guardan por su unidad de trabajo; no hay `ExecuteUpdate` ni SQL crudo que escriba esas
columnas):

| Tabla.columna | Entidad y propiedad | Unidad de trabajo |
| --- | --- | --- |
| `quotations.quotations.billing_company_id` | `Quotation.BillingAccount.CompanyId` (owned, opcional) | `QuotationsUnitOfWork` (ya toma `CustomerReferenceLock`) |
| `quotations.orders.billing_company_id` | `Order.BillingAccount.CompanyId` (owned) | `QuotationsUnitOfWork` (pasan también Shopify, la tienda y el mayorista) |
| `store.store_currencies.billing_company_id` | `OnlineStore.Currencies[].BillingAccount.CompanyId` (owned anidado) | `StoreUnitOfWork` |
| `wholesale.distributors.billing_company_id` | `Distributor.BillingCompanyId` | `WholesaleUnitOfWork` |
| `shopify.stores.billing_company_id` | `ShopifyStore.Billing.CompanyId` (owned, opcional) | `ShopifyUnitOfWork` |
| `siigo.settings.company_id` | `SiigoSettings.CompanyId` (`Guid?`) | `SiigoUnitOfWork` |
| `payroll.concepts.company_id` | `PayrollConcept.CompanyId` | `PayrollUnitOfWork` |
| `payroll.recurring_concepts.company_id` | `RecurringConcept.CompanyId` | `PayrollUnitOfWork` |
| `ai.agents.draft_config`, `ai.agent_versions.config` (jsonb) | `Agent.DraftConfigJson`, `AgentVersion.ConfigJson` | `AiUnitOfWork` |

Tres de ellas son owned (`Quotation`/`Order`/`ShopifyStore` con `OwnsOne`, `OnlineStore` con `OwnsMany` → `OwnsOne`): la entrada del
owned en el `ChangeTracker` no tiene `TenantId`, así que `ReferenceLock.Collect` tal como está no las ve.

### Las piezas

**Caso 1 — Hr (módulo Hr, capa Application; patrón: guard de nómina de `AssignmentPayrollGuard`).**

- **`AssignmentPayrollGuard.EnsureExtendingFree(IReadOnlyList<FrozenPayrollPeriod> frozen, Guid companyId, (DateOnly From, DateOnly? To)
  addedDays)`**, hermano de `EnsureClosingFree`: `EnsureFree(frozen, companyId, addedDays, HrErrorCodes.ContractUsedByPayroll)`.
- **`ContractPayrollGuard`** (clase nueva de Hr.Application, inyectable, registrada junto a `ContractWrites` en
  `QepServiceCollectionExtensions`): recibe `IFrozenPayrollPeriods` y expone `EnsureClosingFreeAsync(tenantId, employeeId, companyId,
  firstDayNotCovered, ct)` y `EnsureExtendingFreeAsync(tenantId, employeeId, companyId, from, to, ct)`. Es el helper del punto 3 de la
  tarjeta: `TerminateContractHandler`, `ChangeContractTypeHandler` y `DeactivateEmployeeHandler` cambian `IFrozenPayrollPeriods` por
  él, y `RenewContractHandler`, `ConvertContractToIndefiniteHandler` y `ReincorporateEmployeeHandler` lo inyectan.
- En los tres handlers nuevos, **antes de mutar el agregado** (en renovar, también antes de resolver el documento): renovar con
  `(contract.EndDate + 1, newEndDate)` después de `EnsureNewEndDateAfterCurrent`; convertir con `(contract.EndDate + 1, null)` sólo si
  `EndDate` no es nulo; reincorporar con `(next.Terms.StartDate, next.Terms.EndDate)` y `next.Terms.CompanyId`, después del factory.

**Caso 2 — el candado (BuildingBlocks.Infrastructure + la unidad de trabajo de cada escritor; patrón: `ReferenceLock`).**

- **`BuildingBlocks.Infrastructure.CompanyReferenceLock`** (nuevo, calco de `SupplierReferenceLock`): `Protocol = new("company",
  "companies.company-reference", (tenantId, companyId) => $"SELECT EXISTS (SELECT 1 FROM companies.companies WHERE tenant_id =
  {tenantId} AND id = {companyId}) AS \"Value\"")`.
- **`ReferenceLock` aprende dos cosas, sin copiar el protocolo a ningún módulo** (`.claude/rules/customers.md`: «Otra referencia sin FK
  declara su `ReferenceLock`, no copia el protocolo»):
  1. **Fuentes owned**: un `OwnedReferenceSource` (dueño, camino de navegaciones, propiedad de la referencia, código, prioridad,
     propiedad del tenant en el dueño) que `Collect` recorre desde la entrada del dueño (`Reference(...).TargetEntry` /
     `Collection(...)`), y recoge la referencia si la entrada owned está `Added` o tiene la referencia modificada. El tenant sale del
     dueño raíz.
  2. **Varios protocolos en un mismo guardado**: un `SaveHoldingAsync` que recibe, por protocolo, sus referencias y su `notFound`,
     sostiene todos los candados (en orden fijo por prefijo de clave) y guarda una vez. Lo necesita `QuotationsUnitOfWork`, que ya
     sostiene clientes. El `SaveHoldingAsync` de un solo protocolo queda igual.
- **Deleter.** `ICompaniesUnitOfWork.LockCompanyReferencesAsync(tenantId, companyId, ct)` (calco de
  `ISuppliersUnitOfWork.LockSupplierReferencesAsync`: exige transacción abierta y ejecuta `CompanyReferenceLock.Protocol.Exclusive`).
  `DeleteCompanyHandler` queda como `DeleteSupplierHandler`: `FindAsync` (404) → consulta previa (422, sin transacción) →
  `BeginTransactionAsync` → `LockCompanyReferencesAsync` → **otra vez** `IsUsedAsync` en sentencia aparte → `Remove` + auditoría →
  `SaveChangesAsync` → `CommitAsync`. `CompanyUsageChecker` corre en la conexión del `CompaniesDbContext`, así que ahora sí corre en la
  transacción del borrado.
- **Escritores** (cada uno en su unidad de trabajo, con `ReferenceLock.SaveHoldingAsync`, como `PurchasesUnitOfWork`):

  | Unidad de trabajo | Fuente | `notFound` |
  | --- | --- | --- |
  | `QuotationsUnitOfWork` | owned `Quotation.BillingAccount.CompanyId` (prioridad 1) y `Order.BillingAccount.CompanyId`, junto con las fuentes de cliente de hoy | `QuotationsDomainException(QuotationBillingAccountVerifier.CompanyNotFoundCode)` |
  | `StoreUnitOfWork` | owned `OnlineStore.Currencies[].BillingAccount.CompanyId` | `ResourceNotFoundException("quotation.billing.company_not_found")`, el «Contrato A» de `StoreBillingAccounts` (constante en Store: Store no ve Quotations) |
  | `WholesaleUnitOfWork` | `Distributor.BillingCompanyId` | `WholesaleConflicts.CompanyInvalid()` |
  | `ShopifyUnitOfWork` | owned `ShopifyStore.Billing.CompanyId` | `ShopifyDomainException(StoreBillingAccountNotFound)` |
  | `SiigoUnitOfWork` | `SiigoSettings.CompanyId` | `SiigoDomainException(SiigoErrorCodes.SettingsCompanyInvalid)` |
  | `PayrollUnitOfWork` | `PayrollConcept.CompanyId`, `RecurringConcept.CompanyId` | `PayrollNotFound.Company(id)` |

  Cada `notFound` va **dentro** del `try` que ya traduce errores en esa unidad de trabajo, así que sale tal cual (es una excepción de
  dominio o de no encontrado, no una `DbUpdateException`).
- **Orden en Wholesale (deadlock).** Invitar (`InviteDistributorHandler`) y editar cambiando de compañía (`UpdateDistributorHandler`)
  escriben `companies.companies.email` (`WholesaleBillingCompanyEmail`) **antes** del guardado, en la misma transacción: si el
  compartido se tomara recién en el guardado, el `UPDATE` ya tendría el candado de fila que el `DELETE` necesita mientras el borrado
  tiene el exclusivo, y la base aborta uno con `40P01`. Por eso esos dos handlers sostienen el compartido **justo después de
  `BeginTransactionAsync`**, antes de `FillMissingAsync`, con `IWholesaleUnitOfWork.HoldCompanyReferenceAsync(tenantId, companyId, ct)`
  (calco de `SupportUnitOfWork` al usar `CustomerReferenceWrites.HoldAsync` explícito; lanza `CompanyInvalid` si no existe). Pedir otra
  vez el compartido en el guardado no espera.

### Decisiones tomadas (ajustables por el owner)

- **Decisión tomada: renovar, convertir a indefinido y reincorporar responden el mismo `hr.contract.used_by_payroll`** (422), no un
  código nuevo: es la misma regla («el cambio del contrato alcanza una nómina congelada; reabre el período») y el frontend ya la
  muestra. (ajustable por el owner)
- **Decisión tomada: el helper es una clase inyectable (`ContractPayrollGuard`) y no un método de `ContractWrites`**: desactivar no usa
  `ContractWrites` (autoriza otros permisos), y meterlo ahí dejaría a desactivar fuera del helper. (ajustable por el owner)
- **Decisión tomada: no se agregan banderas al `ContractDto`** (`canRenew`…): el spec de origen tampoco las agregó para terminar; la
  pantalla muestra el 422. (ajustable por el owner)
- **Decisión tomada: el jsonb de `ai` no toma el candado.** `ReferenceLock` serializa contra un escritor que **comprueba** que la fila
  exista; `AiUnitOfWork` no lo hace a propósito: una cuenta de cobro que no resuelve es un aviso
  (`AgentConfigValidator`, `quotation_billing_account_unavailable`, plan 2026-11-17 A3), y el borrador se guarda igual con cualquier id.
  Con el candado, un agente seguiría pudiendo nombrar una compañía borrada (guardando después del borrado), así que no cierra el
  hueco: sólo achica una dirección. El estado resultante es el mismo que A3 ya maneja (el agente no crea borradores hasta que se elija
  otra cuenta). La alternativa —tomar el compartido sin rechazar— queda descrita por si el owner la quiere. (ajustable por el owner)
- **Decisión tomada: cada escritor responde su propio código de «la compañía no existe»**, el que ya devuelve su validación previa, y
  no uno nuevo común: la pantalla de cada módulo ya lo sabe leer. (ajustable por el owner)
- **Decisión tomada: la regla del candado vive en un archivo nuevo `.claude/rules/companies.md`** (paths: `src/Modules/Companies/**`,
  `tests/Modules/Companies/**`, `src/BuildingBlocks/BuildingBlocks.Infrastructure/*ReferenceLock*.cs` y las seis unidades de trabajo
  escritoras), con su fila en la tabla de `CLAUDE.md`: ningún archivo de reglas cubre Companies ni Payroll, y ponerla en
  `sql-entre-modulos.md` no se cargaría al tocar una unidad de trabajo. (ajustable por el owner)

### Alternativas descartadas

- **Camino corto: FKs entre esquemas** (`ALTER TABLE … REFERENCES companies.companies`). Choca con filas huérfanas que ya existan (el
  `Up` no puede limpiarlas), no cubre el jsonb y acopla la purga de cada módulo (`AfterReferrers`). Ya descartado en el spec de origen.
- **Camino corto: `SELECT … FOR UPDATE` sobre `companies.companies` en el borrado o `FOR SHARE` en cada escritor.** Un candado de fila
  propio por fuera de `ReferenceLock` copia el protocolo (`customers.md` lo prohíbe) y obliga a cada escritor a leer otro esquema.
- **Un `CompanyReferenceWrites` fachada como `CustomerReferenceWrites`.** Esa fachada existe por compatibilidad con los escritores de
  clientes anteriores al protocolo genérico; un protocolo nuevo usa `ReferenceLock` directo, como `SupplierReferenceLock`.
- **Recoger las owned desde el dueño con un selector (`Func<object, Guid?>`) en vez de recorrer la entrada owned.** Perdería «sólo
  si la referencia es nueva o cambió» y tomaría el candado en cada guardado del dueño.
- **Hacer el `Hold` explícito en cada handler de escritura** en vez de en la unidad de trabajo: deja fuera a quien guarde por otro
  camino (`IExternalOrderWriter`, la siembra de conceptos). La unidad de trabajo es el punto por el que pasan todos (precedente
  `QuotationsUnitOfWork`, `PurchasesUnitOfWork`). Wholesale suma el `Hold` temprano sólo por el orden de candados.
- **Un código nuevo `hr.contract.extension_used_by_payroll`**: ver decisiones.

**Firmas y referencias.** No hay referencia nueva entre módulos: `CompanyReferenceLock` vive en `BuildingBlocks.Infrastructure`, que
cada `Modules.*.Infrastructure` ya referencia. Cambian puertos **dentro** de su módulo (`ICompaniesUnitOfWork`, `IWholesaleUnitOfWork`)
y crece la API pública de `ReferenceLock` (infraestructura compartida, sólo agregados). Ninguna prueba de `tests/ArchitectureTests/`
cambia; si el gate avisa «Requiere autorización del owner», se registra en el cierre y no frena.

No hay migración (todo es lectura y candados de transacción). No hay permiso ni ruta nueva.

## 3. Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
| --- | --- |
| `EnsureExtendingFree` | `src/Modules/Hr/Modules.Hr.Application/AssignmentPayrollGuard.cs` (`EnsureClosingFree`, `EnsureAddedFree`) |
| `ContractPayrollGuard` (helper inyectable de Hr) | `src/Modules/Hr/Modules.Hr.Application/ContractWrites.cs` (y su registro en `src/Bootstrapper/QepServiceCollectionExtensions.cs:725`) |
| Guard en renovar / convertir / reincorporar | `src/Modules/Hr/Modules.Hr.Application/ChangeContractType.cs` (guard después del factory y antes de mutar) |
| Pruebas unitarias del guard | `tests/Modules/Hr/Modules.Hr.UnitTests/AssignmentPayrollGuardTests.cs` (`Closing…`) |
| Pruebas de API de extender | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/ContractClosingPayrollGuardApiTests.cs` |
| `CompanyReferenceLock` | `src/BuildingBlocks/BuildingBlocks.Infrastructure/SupplierReferenceLock.cs` |
| `OwnedReferenceSource` y el guardado multiprotocolo | `src/BuildingBlocks/BuildingBlocks.Infrastructure/ReferenceLock.cs` (`Collect`, `SaveHoldingAsync`, `HoldAllAsync`) |
| Pruebas de `Collect` / `HoldAsync` | `tests/Bootstrapper/Bootstrapper.UnitTests/CustomerReferenceWritesTests.cs`, `CustomerReferenceLockTests.cs` |
| `LockCompanyReferencesAsync` y el borrado en transacción | `src/Modules/Suppliers/Modules.Suppliers.Infrastructure/Persistence/SuppliersUnitOfWork.cs`, `src/Modules/Suppliers/Modules.Suppliers.Application/DeleteSupplier.cs` |
| Lado del escritor en cada unidad de trabajo | `src/Modules/Purchases/Modules.Purchases.Infrastructure/Persistence/PurchasesUnitOfWork.cs`, `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsUnitOfWork.cs` |
| `HoldCompanyReferenceAsync` temprano (Wholesale) | `src/Modules/Support/Modules.Support.Infrastructure/Persistence/SupportUnitOfWork.cs` (`CustomerReferenceWrites.HoldAsync` explícito) |
| Pruebas de carrera (deleter y escritor) | `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/DeleteSupplierApiTests.cs` (`AnOrderCreatedWhileTheDeleteHoldsTheLockSeesTheSupplierGone`, `ADeleteThatWaitsForAnOrderInFlightSeesItAndIs409`, `WaitUntilBlockedAsync` por `pg_locks`), `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/CustomerReferenceLockApiTests.cs` |
| Evidencia de API | `tests/Shared/ApiEvidence.cs` (uso en `tests/Modules/Wms/Modules.Wms.IntegrationTests/ProductDeletionWmsGuardApiTests.cs`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones: capas verificadas por `tests/ArchitectureTests/`; Application no referencia EF Core ni Npgsql (el
  candado y la traducción viven en Infrastructure); ningún status se arma a mano (`src/Api/ApiExceptionHandler.cs`); todo método de
  repositorio recibe `tenantId`.
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; el `Up` no borra datos (no hay migración); commits con
  `Session:` y `Co-Authored-By:`; «Specs, planes y contratos no piden aprobación» (las decisiones de la sección 2 se registran en el
  cierre).
- `CLAUDE.md` § Gotchas: editar `.cs` con la herramienta de edición; el subagente usa rutas absolutas del worktree; `Api.exe` bloquea
  la integración.
- `.claude/rules/customers.md` (`CustomerReferenceLock`): el protocolo vive una sola vez en `ReferenceLock`; otra referencia sin FK
  declara su instancia; no se cambia un prefijo de clave; todo exige `READ COMMITTED`.
- `.claude/rules/mayorista-compras.md` (`SupplierReferenceLock`: borrar consulta antes y otra vez bajo el exclusivo, en sentencia
  aparte; `WholesaleBillingCompanyEmail` escribe `companies.companies` en la transacción de Wholesale: de ahí el `Hold` temprano).
- `.claude/rules/sql-entre-modulos.md`: `CompanyUsageChecker` (se corrige «red para la carrera») y la consulta `Exists` del candado,
  que lee `companies.companies (tenant_id, id)` por nombre desde la conexión de cada escritor (entrada nueva, como
  `SupplierReferenceLock.Protocol.Exists`).
- `.claude/rules/rrhh.md`: reglas de Hr (no tocan la nómina, pero el guard vive en Hr.Application y no referencia Payroll).
- `.claude/rules/quotations-pos-catalog.md`, `buyers-store.md`, `shopify.md`, `siigo.md`: la unidad de trabajo de cada uno es el punto
  único de escritura; `ShopifyOrderWriter` ya trata `quotation.billing.company_not_found` como regla del pedido.
- `.claude/rules/ai-copiloto.md`: la cuenta de cobro no resuelta es aviso (A3), base de la decisión sobre `ai`.
- `.claude/rules/pruebas-y-entorno-local.md`: harness, motor de contenedores, integración filtrada por nombre.
- Presupuesto de pruebas del `CLAUDE.md` del workspace y `CLAUDE.md` § Ejecución de planes: bloques con un implementador, una revisión
  por bloque, el gate lo corre quien cierra.

## 5. Archivos

Crear:

- `src/Modules/Hr/Modules.Hr.Application/ContractPayrollGuard.cs` — consulta los períodos congelados y aplica el guard de cierre o de
  extensión.
- `src/BuildingBlocks/BuildingBlocks.Infrastructure/CompanyReferenceLock.cs` — instancia de `ReferenceLock` para compañías.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/ContractExtensionPayrollGuardApiTests.cs` — CA-1 a CA-4 por HTTP, con
  evidencia.
- `tests/Bootstrapper/Bootstrapper.UnitTests/CompanyReferenceLockTests.cs` — clave, exclusivo contra compartido, `Exists` tras el
  borrado (contra PostgreSQL real, como `CustomerReferenceLockTests`).
- `tests/Bootstrapper/Bootstrapper.UnitTests/ReferenceLockOwnedSourcesTests.cs` — `Collect` con owned (`OwnsOne` y `OwnsMany` →
  `OwnsOne`) y el guardado con dos protocolos.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/CompanyReferenceLockApiTests.cs` — escritor: cotización y pedido manual.
- `tests/Modules/Store/Modules.Store.IntegrationTests/CompanyReferenceLockApiTests.cs` — escritor: ajustes de la tienda.
- `tests/Modules/Wholesale/Modules.Wholesale.IntegrationTests/CompanyReferenceLockApiTests.cs` — escritor: invitar y editar con correo.
- `tests/Modules/Shopify/Modules.Shopify.IntegrationTests/CompanyReferenceLockApiTests.cs` — escritor: cuenta de cobro de la tienda.
- `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/CompanyReferenceLockApiTests.cs` — escritor: asignar compañía.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/CompanyReferenceLockApiTests.cs` — escritor: concepto y concepto recurrente.
- `.claude/rules/companies.md` — la regla del candado de compañía y sus escritores.

Modificar:

- `src/Modules/Hr/Modules.Hr.Application/AssignmentPayrollGuard.cs` — `EnsureExtendingFree`.
- `src/Modules/Hr/Modules.Hr.Application/RenewContract.cs`, `ConvertContractToIndefinite.cs`, `ReincorporateEmployee.cs` — guard antes
  de mutar.
- `src/Modules/Hr/Modules.Hr.Application/TerminateContract.cs`, `ChangeContractType.cs`, `DeactivateEmployee.cs` — usan
  `ContractPayrollGuard` en vez del par.
- `src/Bootstrapper/QepServiceCollectionExtensions.cs` — registro de `ContractPayrollGuard`.
- `src/BuildingBlocks/BuildingBlocks.Infrastructure/ReferenceLock.cs` — fuentes owned y guardado con varios protocolos; el resumen
  nombra `CompanyReferenceLock`.
- `src/Modules/Companies/Modules.Companies.Application/ICompaniesUnitOfWork.cs` y
  `src/Modules/Companies/Modules.Companies.Infrastructure/Persistence/CompaniesUnitOfWork.cs` — `LockCompanyReferencesAsync`.
- `src/Modules/Companies/Modules.Companies.Application/DeleteCompany.cs` — transacción, exclusivo, segunda consulta; resumen corregido.
- `src/Bootstrapper/CompanyUsageChecker.cs` — resumen corregido (la carrera la cierra el candado).
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsUnitOfWork.cs` — compañía junto con cliente.
- `src/Modules/Store/Modules.Store.Infrastructure/Persistence/StoreUnitOfWork.cs` — compañía de las monedas.
- `src/Modules/Wholesale/Modules.Wholesale.Application/Ports.cs` (`IWholesaleUnitOfWork`),
  `src/Modules/Wholesale/Modules.Wholesale.Infrastructure/Persistence/WholesaleUnitOfWork.cs`,
  `src/Modules/Wholesale/Modules.Wholesale.Application/InviteDistributor.cs`, `UpdateDistributor.cs` — compartido en el guardado y
  `Hold` temprano.
- `src/Modules/Shopify/Modules.Shopify.Infrastructure/Persistence/ShopifyUnitOfWork.cs` — compañía de la tienda.
- `src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/SiigoUnitOfWork.cs` — compañía de la configuración.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollUnitOfWork.cs` — compañía de los conceptos.
- `tests/Modules/Hr/Modules.Hr.UnitTests/AssignmentPayrollGuardTests.cs` — pruebas de `EnsureExtendingFree`.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/ContractClosingPayrollGuardApiTests.cs` — Draft, Reopened, convertir y
  desactivar con fecha posterior.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/EmployeeDeletionPayrollApiTests.cs` — nota del período.
- `tests/Bootstrapper/Bootstrapper.UnitTests/CompanyUsageCheckerTests.cs` — `ai.agent_versions` de otro tenant.
- `tests/Modules/Companies/Modules.Companies.IntegrationTests/CompanyDeletionApiTests.cs` — la carrera desde el borrado.
- `.claude/rules/sql-entre-modulos.md` — corrige «red para la carrera»; entrada de `CompanyReferenceLock.Protocol.Exists`.
- `.claude/rules/customers.md` — `CompanyReferenceLock` como otra instancia de `ReferenceLock`.
- `CLAUDE.md` — fila de `companies` en la tabla de reglas por módulo.
- `README.md` — § «Qué bloquea un `DELETE` de compañía o de empleado, y un cierre de contrato»: renovar, convertir a indefinido y
  reincorporar en la viñeta y la fila de `hr.contract.used_by_payroll`; el candado del borrado de compañía.

## 6. Pasos

Tres bloques, un implementador cada uno; cada paso es un commit. Integración filtrada por nombre mientras se itera; la clase completa
una vez al final del bloque. El RED de compilación no levanta contenedores. El gate (`.\scripts\test-feature.ps1`) lo corre quien
cierra la rama. Las pruebas que sólo fijan un comportamiento que ya existe (marcadas «caracterización») no pueden fallar antes del
cambio: su RED es una mutación temporal del código de producción que se anota literal y se revierte en el mismo paso.

### Bloque A — Hr frente a la nómina (CA-1 a CA-5, CA-9 empleado)

1. **Guard de extensión (CA-1, CA-2, CA-3, unidad).** RED en `AssignmentPayrollGuardTests`:
   `ExtendingRejectsAFrozenPeriodThatTheAddedDaysReach` (período 2026-11-01..15 de la compañía, días agregados desde 11-11 →
   `HrDomainException` con `hr.contract.used_by_payroll`), `ExtendingAllowsAFrozenPeriodThatEndsBeforeTheAddedDays` (desde 11-16 → no
   lanza), `ExtendingWithAnOpenEndReachesALaterFrozenPeriod` (desde 11-11, fin nulo, período 11-16..30 → lanza) y
   `ExtendingIgnoresAFrozenPeriodOfAnotherCompany`. Falla por compilación. GREEN: `EnsureExtendingFree`.
2. **El helper (CA-5).** Refactor sin cambio de comportamiento: `ContractPayrollGuard` y su registro; `TerminateContractHandler`,
   `ChangeContractTypeHandler` y `DeactivateEmployeeHandler` lo usan. La red son las cinco pruebas de hoy de
   `ContractClosingPayrollGuardApiTests`, que siguen en verde (sin RED: refactor).
3. **Renovar, convertir a indefinido y reincorporar (CA-1 a CA-4).** RED: `ContractExtensionPayrollGuardApiTests` (escena de
   `ContractClosingPayrollGuardApiTests`, reloj 2026-11-10; un empleado a término fijo contratado con `HireBody(…, duration:
   "FixedTerm", endDate: "2026-11-10")` antes de liquidar y aprobar la quincena):
   `AnApprovedPeriodBlocksRenewingAContractThatEndsInsideIt` (422; el `GET` sigue con fin 2026-11-10 y sin renovación; deja
   `TestResults/evidencia/renew_contract_used_by_payroll_422.json`),
   `AnApprovedPeriodBlocksConvertingToIndefiniteAContractThatEndsInsideIt` (422; sigue `FixedTerm` con su fin; deja
   `convert_to_indefinite_used_by_payroll_422.json`),
   `AnApprovedPeriodBlocksReincorporatingInsideIt` (terminado el 2026-11-05 antes de liquidar; reincorporar el 2026-11-12 → 422; sigue
   sin contrato vigente; deja `reincorporate_used_by_payroll_422.json`), `ALiquidatedPeriodDoesNotBlockRenewing` (200),
   `RenewingAContractThatEndsAfterTheApprovedPeriodWorks` (fin 2026-11-30 → 200) y `ReincorporatingAfterTheApprovedPeriodWorks`
   (inicio 2026-11-16 → 200). Fallan con 200 donde se espera 422. GREEN: inyectar `ContractPayrollGuard` en los tres handlers y llamar
   a `EnsureExtendingFreeAsync` antes de mutar. Evidencia por `ApiEvidence.WriteAsync` dentro de la prueba, carpeta
   `TestResults/evidencia/` del worktree.
4. **Huecos de cobertura de cierre (CA-5, caracterización).** En `ContractClosingPayrollGuardApiTests`:
   `ADraftPeriodDoesNotBlockTerminating` (sin liquidar → 200), `AReopenedPeriodDoesNotBlockTerminating` (aprobar y `reopen` → 200),
   `ConvertingAfterTheApprovedPeriodWorks` (inicio 2026-11-16 → 200) y `DeactivatingAfterTheApprovedPeriodWorks` (fecha 2026-11-15 →
   200). RED por mutación: quitar el filtro de estado de `PayrollFrozenPeriods` (o el `+1` del día en el handler) y anotar la falla;
   revertir.
5. **Nota del período (CA-9, caracterización).** En `EmployeeDeletionPayrollApiTests`: `AnEmployeeWithOnlyAPeriodNoteCannotBeDeleted`
   (PUT de novedades con listas vacías y `notes` → `canDelete: false`, `DELETE` → 422 `hr.employee.not_deletable`, el empleado sigue).
   RED por mutación: quitar `period_notes` de `PayrollEmployeeRecords` y anotar la falla; revertir.

Cierre del bloque: build de la solución, `Modules.Hr.UnitTests`, `ArchitectureTests`, y completas `ContractExtensionPayrollGuardApiTests`,
`ContractClosingPayrollGuardApiTests` y `EmployeeDeletionPayrollApiTests`.

### Bloque B — el candado, el borrado y Quotations (CA-6, CA-7 cotización/pedido, CA-8)

6. **`CompanyReferenceLock` (CA-6, unidad).** RED en `CompanyReferenceLockTests`: `TheKeyIsStableAndScopedByTenant`,
   `ASharedHolderMakesTheExclusiveWait`, `ExistsSeesTheDeletionCommittedWhileWaiting` (réplica mínima `companies.companies (id,
   tenant_id)`). Falla por compilación. GREEN: `CompanyReferenceLock`.
7. **Fuentes owned y varios protocolos (CA-7, unidad).** RED en `ReferenceLockOwnedSourcesTests` (un `DbContext` de prueba con un dueño
   `OwnsOne` y otro `OwnsMany` → `OwnsOne`; `Collect` no abre conexión): `AnAddedOwnedReferenceIsCollectedWithTheOwnersTenant`,
   `AChangedOwnedReferenceIsCollected`, `AnUnchangedOwnedReferenceIsNotCollected`, `ANestedOwnedReferenceIsCollected`, y contra
   PostgreSQL real `SavingWithTwoProtocolsHoldsBothAndFailsWithTheMissingOnesCode`. Falla por compilación. GREEN: `OwnedReferenceSource`
   y el `SaveHoldingAsync` de varios protocolos en `ReferenceLock`.
8. **El borrado espera al escritor (CA-6).** RED en `CompanyDeletionApiTests`: `ADeleteThatWaitsForAWriterInFlightSeesItsRowAndIs422`
   (otra transacción toma `CompanyReferenceLock.Protocol.Shared` e inserta por SQL una fila mínima en una tabla sin FK; el `DELETE`
   queda esperando en `pg_locks`; al confirmar, 422 `companies.company.in_use` y la compañía sigue). Falla con 204. GREEN:
   `LockCompanyReferencesAsync`, transacción y segunda consulta en `DeleteCompanyHandler`; corrige los resúmenes de `DeleteCompany.cs` y
   `CompanyUsageChecker.cs` (CA-8). Las pruebas de hoy de la clase siguen en verde.
9. **Quotations escribe bajo el candado (CA-7).** RED en `Quotations.IntegrationTests/CompanyReferenceLockApiTests`:
   `CreatingAQuotationWithABillingAccountWaitsForTheDeletionAndThenFails` y `CreatingAManualOrderWithABillingAccountWaitsForTheDeletionAndThenFails`
   (otra transacción toma el exclusivo y borra la fila de `companies.companies` sin confirmar; la petición queda esperando; al confirmar,
   422 `quotation.billing.company_not_found` y no queda fila), y `WithoutADeletionNothingChanges` (201). Las dos primeras fallan con 201.
   GREEN: fuentes owned de compañía en `QuotationsUnitOfWork` junto con las de cliente, con el guardado de varios protocolos.

Cierre del bloque: build, `Bootstrapper.UnitTests` filtrado a las dos clases nuevas, `ArchitectureTests`, y completas
`CompanyDeletionApiTests`, `Quotations…CompanyReferenceLockApiTests` y `Quotations…CustomerReferenceLockApiTests`.

### Bloque C — los demás escritores, la prueba del checker y la documentación (CA-7, CA-8, CA-9 checker)

10. **Store, Shopify, Siigo y Payroll (CA-7).** RED, una clase `CompanyReferenceLockApiTests` por módulo, cada una con
    `<Escritura>WaitsForTheDeletionAndThenFails` (mismo guion del paso 9) y `WithoutADeletionNothingChanges`:
    Store `SavingStoreSettingsWithACurrencyAccountWaitsForTheDeletionAndThenFails` (404 `quotation.billing.company_not_found`), Shopify
    `AssigningTheStoreBillingAccountWaitsForTheDeletionAndThenFails` (422 `shopify.store.billing_account_not_found`), Siigo
    `AssigningTheSiigoCompanyWaitsForTheDeletionAndThenFails` (422 `siigo.settings.company_invalid`), Payroll
    `CreatingAConceptWaitsForTheDeletionAndThenFails` y `CreatingARecurringConceptWaitsForTheDeletionAndThenFails` (404
    `payroll.company.not_found`). Fallan con 2xx. GREEN: la fuente de cada unidad de trabajo con `SaveHoldingAsync`.
11. **Wholesale y el orden de candados (CA-7).** RED en `Wholesale.IntegrationTests/CompanyReferenceLockApiTests`:
    `InvitingADistributorWaitsForTheDeletionAndThenFails` (422 `wholesale.distributor.company_invalid`, no nace el distribuidor ni cambia
    el correo) y `InvitingWithTheMissingCompanyEmailWhileTheDeleteWaitsIsNotADeadlock` (el borrado toma el exclusivo sin borrar todavía;
    la invitación con `billingCompanyEmail` queda esperando **antes** de escribir el correo; al soltar, la invitación termina sin `40P01`).
    GREEN: fuente en `WholesaleUnitOfWork`, `HoldCompanyReferenceAsync` y su llamada justo después de `BeginTransactionAsync` en invitar y
    en editar cambiando de compañía.
12. **Filtro de tenant de `ai.agent_versions` (CA-9, caracterización).** En `CompanyUsageCheckerTests`, `ARowOfAnotherTenantDoesNotMakeItUsed`
    inserta también una fila de `ai.agent_versions` del otro tenant con la cuenta de cobro de la compañía (jsonb de `AgentConfig.ToJson()`).
    RED por mutación: quitar `tenant_id = @tenant_id` de la rama de `ai.agent_versions` y anotar la falla; revertir.
13. **Documentación (CA-8).** Sin prueba: `.claude/rules/companies.md` (regla del candado, escritores, `Hold` temprano de Wholesale,
    por qué `ai` no lo toma, «una tabla nueva que nombre una compañía sin FK entra en `CompanyUsageChecker` y en su unidad de trabajo»),
    su fila en `CLAUDE.md`, la mención en `customers.md`, las dos entradas de `sql-entre-modulos.md` y `README.md`.

Cierre del bloque: build, `Bootstrapper.UnitTests` filtrado a `CompanyUsageCheckerTests`, `ArchitectureTests`, y completas las cinco
clases `CompanyReferenceLockApiTests` del bloque.

Cobertura: CA-1 → 1, 3; CA-2 → 1, 3; CA-3 → 1, 3; CA-4 → 1, 3; CA-5 → 2, 4; CA-6 → 6, 8; CA-7 → 7, 9, 10, 11; CA-8 → 8, 13; CA-9 → 5, 12.

Evidencia: `TestResults/evidencia/renew_contract_used_by_payroll_422.json`,
`TestResults/evidencia/convert_to_indefinite_used_by_payroll_422.json` y `TestResults/evidencia/reincorporate_used_by_payroll_422.json`,
escritas por `ApiEvidence.WriteAsync` desde las pruebas del paso 3.

## 7. Atajos prohibidos

- **Evidencia tomada a mano** (curl, Postman, una captura): sale sólo de `ApiEvidence.WriteAsync` en la prueba.
- **Datos reales en captura o json: sólo seed** del harness.
- **Copiar el protocolo de `ReferenceLock`** (abrir la transacción si falta, `HoldAllAsync`, el chequeo de aislamiento) en una unidad de
  trabajo, o escribir `pg_advisory_xact_lock` a mano para compañías: todo pasa por `CompanyReferenceLock.Protocol`.
- **Cambiar el prefijo de clave de `CustomerReferenceLock` o `SupplierReferenceLock`** al tocar `ReferenceLock`.
- **Tomar el candado sólo en el handler** de una ruta en vez de en la unidad de trabajo (deja fuera los otros caminos de escritura).
- **Recoger las owned con un selector que tome el candado en cada guardado del dueño**, o saltarse las owned porque `Collect` no las veía.
- **Leer la compañía antes del candado o en la misma sentencia** que lo toma: `Exists` va después y aparte, en `READ COMMITTED`.
- **Dejar el `Hold` de Wholesale para el guardado** y atrapar el `40P01` como 412 o reintento: es arreglar el síntoma; el orden de
  candados es la causa.
- **Un código de error nuevo** para la compañía borrada en un escritor, o un 409 a mano: cada módulo responde el suyo (sección 2).
- **Simular `ICompanyUsage`, `IFrozenPayrollPeriods` o el candado en las pruebas de API**, o «probar» la carrera con `Task.Delay`: la
  espera se comprueba en `pg_locks`, como `DeleteSupplierApiTests.WaitUntilBlockedAsync`.
- **Una prueba de caracterización sin la mutación que demuestra que protege** (sería una prueba que no puede fallar).
- **Poner el guard de extensión después de mutar** el agregado o después de resolver el documento de la renovación.
- **Un código nuevo para extender** (`hr.contract.extension_used_by_payroll`): es `hr.contract.used_by_payroll`.
- **FKs entre esquemas** o `FOR UPDATE` sobre `companies.companies` para cerrar la carrera.

## 8. Lo que queda al criterio del implementador

- La forma exacta de la API nueva de `ReferenceLock` (nombres de `OwnedReferenceSource` y del registro por protocolo, si el camino de
  navegaciones es un arreglo de nombres o de expresiones), mientras el protocolo siga en un solo lugar y las pruebas del paso 7 pasen.
- Si `Collect` de owned recorre las entradas del dueño o las owned con su dueño resuelto, y cómo trata un owned reemplazado por otra
  instancia con el mismo valor (tomar el candado de más no rompe nada).
- El orden fijo entre protocolos (por prefijo de clave u otro estable) en el guardado multiprotocolo.
- Qué tabla sin FK usa la prueba del paso 8, y los helpers de SQL y de espera en `pg_locks` de cada clase de carrera.
- La firma de `ContractPayrollGuard` (recibe el `Employee` o su id), mientras los tres handlers de cierre dejen de repetir el par.
- Qué mutación usa cada prueba de caracterización, mientras sea del código de producción y se revierta en el mismo paso.
- Si un flujo de Payroll guarda dos veces en una transacción después de una escritura con FK a `companies.companies` (mismo riesgo de
  orden que Wholesale): si lo encuentra, aplica el mismo `Hold` temprano y lo anota en el cierre.
- El texto en inglés de los mensajes de las excepciones y los nombres exactos de las pruebas, si dicen qué pasa y no cómo.
