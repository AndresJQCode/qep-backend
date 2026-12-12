# Referencias huérfanas al borrar una compañía o un empleado — diseño

Fecha: 2026-12-11. Rama: `fix/orphan-references-on-delete` (base `develop` f5eb428d1). Repo: `qep-backend`.

**Nombres.** En `docs/glosario.md`, **Empresa** es el tenant (`Tenant`). Para no chocar, en este spec la entidad del módulo
Companies se llama **compañía** (`Company`, `companies.companies`), la que una cotización usa como cuenta de cobro.

## 1. Qué y por qué

Copia literal de la tarjeta:

> Título: [backend] Referencias huérfanas al borrar empresa o empleado. Origen: revisiones de Companies y de Hr, 2026-12-11.
> Severidad media.
> Casos:
> 1. `DeleteCompany` (DeleteCompany.cs:13-30) sólo confía en las FKs. Quotations, Store, Wholesale, Shopify y Siigo guardan
>    `billing_company_id` / `company_id` sin FK entre esquemas, así que el borrado deja referencias colgando.
> 2. `DeleteEmployeeHandler` (DeleteEmployee.cs:34) no revisa períodos de nómina aprobados o cerrados, vacaciones ni conceptos
>    recurrentes. Deja historial y datos personales huérfanos.
> 3. El guard de período congelado de Hr sólo cubre salario y asignación, no terminar el contrato ni cambiar su tipo.
> Arreglo propuesto: un puerto de «uso» por agregado, igual que `IVariantUsageChecker` en Catalog: cada adaptador de Bootstrapper
> consulta las tablas que referencian la entidad y el handler responde 409 con código de dominio. Las columnas leídas por nombre
> van en `.claude/rules/sql-entre-modulos.md`.

Los tres casos se verificaron en el código (sección 2) y son reales. Del caso 2, las ausencias ya estaban cubiertas (A-5,
`IEmployeeAbsences`); el resto no.

Criterios de aceptación:

- **CA-1.** `DELETE /api/v1/tenants/{tenantId}/companies/{companyId}` responde `422 companies.company.in_use` y no borra la
  compañía cuando alguna de estas filas del mismo tenant la nombra, en cualquier estado: `quotations.quotations.billing_company_id`,
  `quotations.orders.billing_company_id`, `store.store_currencies.billing_company_id`, `wholesale.distributors.billing_company_id`,
  `shopify.stores.billing_company_id`, `siigo.settings.company_id`, `payroll.concepts.company_id`,
  `payroll.recurring_concepts.company_id`, y el `quotationDraft.billingAccount.companyId` de `ai.agents.draft_config` o de
  `ai.agent_versions.config`.
- **CA-2.** Una fila de **otro** tenant que nombre el mismo id no bloquea el borrado (204).
- **CA-3.** El `422 companies.company.in_use` por la consulta previa no escribe el evento de auditoría `companies.company.deleted`;
  el camino de la FK (`CompaniesUnitOfWork`) sigue igual, como red para la carrera.
- **CA-4.** La consulta del adaptador corre contra el esquema de las migraciones sin `42703 undefined_column` (prueba gemela
  contra el esquema migrado).
- **CA-5.** `DELETE /api/v1/tenants/{tenantId}/hr/employees/{employeeId}` responde `422 hr.employee.not_deletable` y no borra nada
  cuando el empleado tiene, en Payroll, alguna vacación, concepto recurrente, novedad del período (`period_inputs`), nota del
  período (`period_notes`), resultado guardado (`employee_results`, en cualquier estado del período) o ausencia (ya existía).
- **CA-6.** El `canDelete` de `EmployeeDetailDto` es `false` en los mismos casos de CA-5, para que la pantalla no ofrezca un botón
  que va a responder 422.
- **CA-7.** `POST …/hr/employees/{employeeId}/contracts/{contractId}/terminate` con una fecha cuyo día siguiente cae dentro de un
  período `Approved` o `Closed` de la compañía del contrato, con resultado guardado del empleado, responde
  `422 hr.contract.used_by_payroll` y no cambia nada (el contrato sigue `Active`, no nace el examen de egreso ni su aviso).
- **CA-8.** Lo mismo para `POST …/contracts/{contractId}/conversion` cuando el inicio del contrato nuevo cae en ese período, y para
  `POST …/hr/employees/{employeeId}/deactivate` cuando el día siguiente a la fecha cae en ese período.
- **CA-9.** Un período `Draft`, `Liquidated` o `Reopened` no bloquea CA-7 ni CA-8, y terminar, convertir o desactivar con una fecha
  posterior al fin del período congelado sigue funcionando (200).

`Prototipo: ninguno (sin UI)`
`Necesidad: ninguna (tarjeta de revisión técnica)`
`Evidencia: API` — nace el código `422 hr.contract.used_by_payroll` en tres rutas de Hr, y dos códigos que ya existían
(`companies.company.in_use`, `hr.employee.not_deletable`) salen en casos donde antes la respuesta era 204. Al cerrar se crea la
tarjeta `[frontend]` con el contrato (skill `qcode-dev-ai:entregar-al-otro-repo`).

## 2. Diseño

### Lo verificado en el código

**Caso 1, compañía.** `DeleteCompanyHandler` (`src/Modules/Companies/Modules.Companies.Application/DeleteCompany.cs`) no consulta
nada: borra y deja que una FK lo frene; `CompaniesUnitOfWork` traduce `23503`/`23001` a `CompaniesDomainException
companies.company.in_use`, que `ApiExceptionHandler` responde **422** (`DomainException`). Su comentario («hoy ningún módulo
referencia una empresa») está viejo. Tienen FK a `companies.companies(id)` con `RESTRICT` (migraciones y
`.claude/rules/tenancy-y-servicios.md`): `pos.cash_sessions`, `support.form_versions.organization_company_id`, `hr.sites`,
`hr.employment_contracts`, `payroll.company_settings`, `payroll.periods`, `payroll.vacations`, `payroll.absences`. **No tienen FK**
(leído en cada `DbContext` y migración):

| Tabla.columna | Dónde se mapea | Notas |
| --- | --- | --- |
| `quotations.quotations.billing_company_id` | `QuotationsDbContext` (owned `BillingAccount`), `AddQuotationBillingAccount` | nullable |
| `quotations.orders.billing_company_id` | `QuotationsDbContext` (owned `BillingAccount`), `AddOrderOwnData` | |
| `store.store_currencies.billing_company_id` | `StoreDbContext.ConfigureCurrencies`, `InitialStore` | `tenant_id` es la clave |
| `wholesale.distributors.billing_company_id` | `WholesaleDbContext`, `InitialWholesale` | |
| `shopify.stores.billing_company_id` | `ShopifyDbContext.ConfigureStore`, `InitialShopify` | nullable |
| `siigo.settings.company_id` | `SiigoDbContext.ConfigureSettings`, `InitialSiigo` | nullable |
| `payroll.concepts.company_id` | `PayrollDbContext`, `InitialPayroll` | no estaba en la tarjeta |
| `payroll.recurring_concepts.company_id` | `PayrollDbContext`, `AddRecurringConcepts` | no estaba en la tarjeta |
| `ai.agents.draft_config`, `ai.agent_versions.config` (jsonb) | `AiDbContext`; `AgentConfig.ToJson` (`JsonSerializerDefaults.Web`) | ruta `quotationDraft.billingAccount.companyId`; no estaba en la tarjeta |

`customers.customers.company_id` es otra cosa (la empresa de un contacto, autorreferencia de Customers) y queda fuera.
`PosCompanySnapshot` vive en `pos.cash_sessions`, que ya tiene FK.

**Caso 2, empleado.** `DeleteEmployeeHandler` (`src/Modules/Hr/Modules.Hr.Application/DeleteEmployee.cs`) exige
`Employee.CanDelete` (un solo contrato activo, sin renovaciones, un salario y un cargo) y que no haya ausencias
(`IEmployeeAbsences` → Bootstrapper `EmployeeAbsences` → `IPayrollEmployeeAbsences` → `PayrollEmployeeAbsences`, EF sobre
`payroll.absences`). Un alta recién hecha sí puede tener filas en Payroll sin que `CanDelete` lo vea: `payroll.vacations`,
`payroll.recurring_concepts`, `payroll.period_inputs`, `payroll.period_notes` y `payroll.employee_results` guardan `employee_id` sin
FK. Hr no referencia a Payroll ni al revés (`HrLayerTests`, `PayrollLayerTests`). `EmployeeDetailComposer` calcula `canDelete` con
la misma consulta de ausencias.

**Caso 3, contrato.** `IFrozenPayrollPeriods` (Hr) → `FrozenPayrollPeriods` (Bootstrapper) → `IPayrollFrozenPeriods`
(`PayrollFrozenPeriods`: períodos `Approved` o `Closed` con resultado del empleado) y `AssignmentPayrollGuard` sólo se usan en
`AddSalary`, `RewriteSalary`, `AddAssignment`, `RewriteAssignment`, `RemoveAssignment` y `EmployeeDetailComposer`.
`TerminateContractHandler`, `ChangeContractTypeHandler` y `DeactivateEmployeeHandler` cierran el contrato (`Close`) sin mirar la
nómina: un cierre fechado dentro de una quincena aprobada le quita días que esa nómina ya pagó.

### Las piezas

**Caso 1 — compañía.**

- **`Modules.Companies.Application.ICompanyUsage`** (puerto nuevo, sólo lectura): `Task<bool> IsUsedAsync(Guid tenantId, Guid
  companyId, CancellationToken)`. Companies no referencia los módulos que la nombran (`CompaniesLayerTests`).
- **`Bootstrapper.CompanyUsageChecker`** (adaptador nuevo): un solo `SELECT EXISTS (… UNION ALL …)` en SQL crudo sobre la conexión
  del `CompaniesDbContext` de la petición, con `tenant_id` y el id de compañía como parámetros tipados (`NpgsqlDbType.Uuid`), sobre
  las nueve tablas de la tabla de arriba. Las de `ai.*` comparan `config -> 'quotationDraft' -> 'billingAccount' ->> 'companyId'`
  con el id en texto. Sólo las tablas **sin** FK: las que la tienen ya las frena PostgreSQL y la traducción de
  `CompaniesUnitOfWork` se queda.
- **`DeleteCompanyHandler`**: después de `FindAsync` (404 si no existe en el tenant, como hoy) y antes de `Remove` y del
  `auditPublisher.Publish`, si `IsUsedAsync` es `true` lanza `CompanyInUse.Create()` (fábrica nueva en Application, como
  `ProductInUse` de Catalog) que devuelve `CompaniesDomainException("companies.company.in_use", …)`.
- Registro en `QepServiceCollectionExtensions` (`AddScoped<ICompanyUsage, CompanyUsageChecker>()`).

**Caso 2 — empleado.** Se generaliza el puerto de ausencias, sin SQL crudo (es EF dentro de Payroll, como hoy):

- **`Modules.Payroll.Application.IPayrollEmployeeRecords`** reemplaza a `IPayrollEmployeeAbsences`:
  `Task<bool> AnyOfEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken)`, «¿el empleado tiene alguna fila en Payroll?».
- **`Modules.Payroll.Infrastructure.Persistence.PayrollEmployeeRecords`** reemplaza a `PayrollEmployeeAbsences`: `AnyAsync` con EF
  sobre ausencias, vacaciones, conceptos recurrentes, novedades, notas y resultados, cada una acotada al tenant (las que no tienen
  `tenant_id` propio —`period_inputs`, `period_notes`, `employee_results`— se acotan por el período dueño).
- **`Modules.Hr.Application.IEmployeePayrollRecords`** reemplaza a `IEmployeeAbsences`, y **`Bootstrapper.EmployeePayrollRecords`**
  a `EmployeeAbsences` (sólo traduce).
- `DeleteEmployeeHandler` y `EmployeeDetailComposer` usan el puerto nuevo; el código sigue `hr.employee.not_deletable` (422) y el
  mensaje deja de hablar sólo de ausencias.

**Caso 3 — contrato.**

- **`HrErrorCodes.ContractUsedByPayroll = "hr.contract.used_by_payroll"`** (422, junto a `SalaryUsedByPayroll`; no entra en
  `HrErrorCodes.Conflicts`).
- **`AssignmentPayrollGuard.EnsureClosingFree(IReadOnlyList<FrozenPayrollPeriod> frozen, Guid companyId, DateOnly
  firstDayNotCovered)`**: `EnsureFree(frozen, companyId, (firstDayNotCovered, null), HrErrorCodes.ContractUsedByPayroll)`. El rango
  es abierto porque el contrato que se cierra es el último del empleado: ningún período posterior con resultado suyo en esa
  compañía puede venir de otro contrato.
- En los tres handlers, **antes de mutar el agregado** (y, en `TerminateContractHandler`, antes de crear el `ExitExamRequirement`):
  `frozenPayroll.ListForEmployeeAsync` y `EnsureClosingFree` con `date.AddDays(1)` (terminar, desactivar) o con
  `next.Terms.StartDate` / `command.Request.Contract!.StartDate` (convertir).

### Decisiones tomadas (ajustables por el owner)

- **Decisión tomada: una compañía está «en uso» con cualquier fila que la nombre, viva o histórica** (cotizaciones anuladas,
  pedidos entregados, versiones viejas de un agente): son justo el historial que no puede quedar colgando. La salida es
  desactivarla, que ya existe. (ajustable por el owner)
- **Decisión tomada: el rechazo de la compañía es `422 companies.company.in_use`, no 409.** Es el código y el status que ya responde
  el camino de la FK (`CompanyDeletionApiTests.ACompanyThatAnotherRecordReferencesIsRejectedAndSurvives`) y que el frontend ya lee;
  un mismo código con dos status según qué tabla lo frenó obligaría a la pantalla a manejar los dos. (ajustable por el owner)
- **Decisión tomada: un empleado con cualquier fila en Payroll no se borra, en cualquier estado del período** (también `Draft` o
  `Liquidated`): una novedad o un resultado de un borrador también quedaría huérfano con datos personales. La salida es
  desactivarlo. Código `422 hr.employee.not_deletable`, el mismo de A-5, que el frontend ya muestra. (ajustable por el owner)
- **Decisión tomada: `hr.contract.used_by_payroll` es 422**, gemelo de `hr.salary.used_by_payroll` y
  `hr.assignment.used_by_payroll` (los dos 422); el 409 que sugería la tarjeta rompería la familia. (ajustable por el owner)
- **Decisión tomada: desactivar entra con terminar y convertir**: cierra el contrato con el mismo `Close` y deja el mismo hueco.
  (ajustable por el owner)
- **Decisión tomada: el `ai` entra en el caso 1** aunque la tarjeta no lo nombre: un agente que cotiza con una compañía borrada
  falla al crear el borrador (`QuotationBillingAccountVerifier`), y su configuración publicada queda apuntando a nada.
  (ajustable por el owner)

### Qué se parte (tarjetas `[backend]` aparte, se proponen al cerrar)

- **Extender un contrato frente a la nómina congelada:** `Renew`, `ConvertToIndefinite` y `ReincorporateEmployee` también cambian
  días que una quincena que cruza el fin del contrato ya calculó. Son el otro sentido (agregan días, no los quitan) y llevan su
  propio rango; no son «terminar ni cambiar su tipo» de la tarjeta.
- **Cerrar la carrera con un candado:** entre la consulta previa y el commit, un escritor de Quotations, Store, Wholesale, Shopify,
  Siigo, Payroll o Ai puede guardar la compañía que se está borrando (y una liquidación, una novedad del empleado). El cierre del
  repo para eso es un `CompanyReferenceLock` sobre `ReferenceLock` (`.claude/rules/customers.md`) que tomen los siete escritores:
  es otro alcance. Este spec acepta la ventana, como `DeleteProductHandler` acepta la suya con WMS («el riesgo que el PUT ya
  acepta»).

### Alternativas descartadas

- **Camino corto: FKs entre esquemas** (`ALTER TABLE … ADD CONSTRAINT … REFERENCES companies.companies`). Una migración de un módulo
  con FK a otro esquema ya existe, pero agregarla sobre tablas con datos falla si hay una fila huérfana hoy (habría que limpiarla en
  el `Up`, y el `Up` no borra datos), no cubre el jsonb de `ai` y acopla el orden de purga de cada módulo (`AfterReferrers`).
- **Que cada módulo exponga su propio puerto de uso a Companies** (cinco o siete puertos y adaptadores). Más archivos para la misma
  pregunta; el repo ya resuelve «¿alguien usa esto?» entre muchos esquemas con un solo SQL en Bootstrapper
  (`CatalogVariantUsageChecker`, `SupplierPurchaseOrders`).
- **SQL crudo para el caso 2.** Payroll ya expone su lectura por puerto con EF (`IPayrollEmployeeAbsences`); seguir por ahí no deja
  columnas leídas por nombre y no suma una regla a `sql-entre-modulos`.
- **Un segundo puerto al lado de `IEmployeeAbsences`** en vez de reemplazarlo: el handler y el composer tendrían que preguntar dos
  veces lo mismo («¿tiene algo en nómina?»).
- **Bloquear con 409 (`ResourceConflictException`)** como `catalog.product.in_use`: ver las decisiones de arriba.
- **Borrar en cascada o soltar las referencias** (poner `null`): borra historial o datos personales y no hay decisión del owner que
  lo pida; bloquear es lo seguro.

No hay migración: todo es lectura. No hay permiso nuevo: las rutas ya exigen `companies.company.manage`, `hr.employee.manage` y
`hr.contract.manage`.

## 3. Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
| --- | --- |
| `ICompanyUsage` | `src/Modules/Catalog/Modules.Catalog.Application/IVariantUsageChecker.cs`, `src/Modules/Suppliers/Modules.Suppliers.Application/ISupplierPurchaseOrders.cs` |
| `CompanyUsageChecker` (SQL entre esquemas, parámetros tipados, sobre el `DbContext` del dueño) | `src/Bootstrapper/CatalogVariantUsageChecker.cs` (`QueryAsync`), `src/Bootstrapper/SupplierPurchaseOrders.cs` (`SELECT EXISTS … AS "Value"`) |
| `CompanyInUse.Create()` | `src/Modules/Catalog/Modules.Catalog.Application/ProductInUse.cs` |
| Consulta previa en `DeleteCompanyHandler` | `src/Modules/Suppliers/Modules.Suppliers.Application/DeleteSupplier.cs` (`EnsureWithoutOrdersAsync`), `src/Modules/Catalog/Modules.Catalog.Application/DeleteProduct.cs` |
| `IPayrollEmployeeRecords` / `PayrollEmployeeRecords` | `src/Modules/Payroll/Modules.Payroll.Application/IPayrollEmployeeAbsences.cs`, `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollEmployeeAbsences.cs`, `PayrollFrozenPeriods.cs` (acotar por período dueño) |
| `IEmployeePayrollRecords` / `EmployeePayrollRecords` | `src/Modules/Hr/Modules.Hr.Application/IEmployeeAbsences.cs`, `src/Bootstrapper/EmployeeAbsences.cs` |
| `EnsureClosingFree` y `ContractUsedByPayroll` | `src/Modules/Hr/Modules.Hr.Application/AssignmentPayrollGuard.cs` (`EnsureAddedFree`), `HrErrorCodes.SalaryUsedByPayroll` |
| Guard en los handlers de cierre | `src/Modules/Hr/Modules.Hr.Application/AddSalary.cs` (inyecta `IFrozenPayrollPeriods` y llama al guard) |
| `CompanyUsageCheckerTests` (réplicas a mano) | `tests/Bootstrapper/Bootstrapper.UnitTests/CatalogVariantUsageCheckerTests.cs` |
| Gemela contra el esquema migrado | `StockProbeTests.TheRealCheckerSeesAWmsMovementAgainstTheMigratedSchema` (`tests/Modules/Wms/Modules.Wms.IntegrationTests/StockProbeTests.cs`) |
| Pruebas de API de compañía | `tests/Modules/Companies/Modules.Companies.IntegrationTests/CompanyDeletionApiTests.cs` |
| Pruebas de API de Hr frente a la nómina | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/AssignmentPayrollGuardApiTests.cs`, `PayrollAbsencesApiTests.AnEmployeeWithAnAbsenceCannotBeDeletedUntilItIsGone` |
| Pruebas unitarias del guard | `tests/Modules/Hr/Modules.Hr.UnitTests/AssignmentPayrollGuardTests.cs`, `SalaryPayrollGuardTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones: capas verificadas por `tests/ArchitectureTests/` (`CompaniesLayerTests`, `HrLayerTests`,
  `PayrollLayerTests`); Application no referencia EF Core ni Npgsql; ningún status HTTP se arma a mano (lo mapea
  `src/Api/ApiExceptionHandler.cs`); todo método que toca otro esquema recibe `tenantId`; BFF: `canDelete` refleja la misma regla
  del `DELETE`.
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; el `Up` no borra datos (aquí no hay migración); commits
  con `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Gotchas: editar `.cs` con la herramienta de edición, nunca con `Set-Content` (mojibake en las tildes); el
  subagente usa rutas absolutas del worktree.
- `.claude/rules/sql-entre-modulos.md`: un adaptador de Bootstrapper que lee tablas de otros módulos por nombre se declara ahí, con
  sus columnas y las pruebas que lo amarran (réplica a mano + gemela contra el esquema migrado).
- `.claude/rules/tenancy-y-servicios.md` (`AfterReferrers`): lista las FKs a `companies.companies`; confirma qué tablas ya están
  cubiertas y por qué no se agregan FKs nuevas a la ligera.
- `.claude/rules/customers.md` (`CustomerReferenceLock`, `ReferenceLock`): otra referencia sin FK que quiera cerrar la carrera
  declara su `ReferenceLock`, no copia el protocolo; por eso el candado se parte a otra tarjeta y no se improvisa aquí.
- `.claude/rules/rrhh.md`: precedente de «uso» en Hr (`IHrDocumentUsage`); al borrar un empleado sigue publicándose
  `hr.employee.documents-released.v1` sólo si el borrado procede (el rechazo va antes de `documentReleases.PublishIfAny`).
- `.claude/rules/mayorista-compras.md` (`WholesaleBillingCompanyEmail`): Wholesale escribe en `companies.companies` dentro de su
  transacción; este cambio sólo lee `wholesale.distributors`, no toca ese camino.
- `.claude/rules/pruebas-y-entorno-local.md`: harness de integración y motor de contenedores; integración filtrada por nombre
  mientras se itera.
- `.claude/rules/quotations-pos-catalog.md`, `shopify.md`, `siigo.md`, `buyers-store.md`, `ai-copiloto.md`: no tienen una regla
  sobre la columna de compañía; sus tablas sólo se leen.

## 5. Archivos

Crear:

- `src/Modules/Companies/Modules.Companies.Application/ICompanyUsage.cs` — puerto «¿alguna fila sin FK nombra esta compañía?».
- `src/Modules/Companies/Modules.Companies.Application/CompanyInUse.cs` — fábrica de `CompaniesDomainException companies.company.in_use`.
- `src/Bootstrapper/CompanyUsageChecker.cs` — SQL `EXISTS` sobre las nueve tablas, en la conexión del `CompaniesDbContext`.
- `src/Modules/Payroll/Modules.Payroll.Application/IPayrollEmployeeRecords.cs` — reemplaza `IPayrollEmployeeAbsences.cs` (se borra).
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollEmployeeRecords.cs` — reemplaza `PayrollEmployeeAbsences.cs` (se borra).
- `src/Modules/Hr/Modules.Hr.Application/IEmployeePayrollRecords.cs` — reemplaza `IEmployeeAbsences.cs` (se borra).
- `src/Bootstrapper/EmployeePayrollRecords.cs` — reemplaza `EmployeeAbsences.cs` (se borra).
- `tests/Bootstrapper/Bootstrapper.UnitTests/CompanyUsageCheckerTests.cs` — el SQL contra réplicas mínimas, tabla por tabla.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/ContractClosingPayrollGuardApiTests.cs` — CA-7, CA-8, CA-9.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/EmployeeDeletionPayrollApiTests.cs` — CA-5, CA-6.

Modificar:

- `src/Modules/Companies/Modules.Companies.Application/DeleteCompany.cs` — consulta previa y resumen corregido.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/PayrollInfrastructureExtensions.cs` — registro del puerto renombrado.
- `src/Modules/Hr/Modules.Hr.Application/DeleteEmployee.cs` — usa `IEmployeePayrollRecords`; mensaje.
- `src/Modules/Hr/Modules.Hr.Application/EmployeeDetailComposer.cs` — `canDelete` con el puerto nuevo.
- `src/Modules/Hr/Modules.Hr.Domain/HrErrorCodes.cs` — `ContractUsedByPayroll`.
- `src/Modules/Hr/Modules.Hr.Application/AssignmentPayrollGuard.cs` — `EnsureClosingFree`.
- `src/Modules/Hr/Modules.Hr.Application/TerminateContract.cs` — guard antes de `Terminate` y del examen de egreso.
- `src/Modules/Hr/Modules.Hr.Application/ChangeContractType.cs` — guard antes de `ChangeContractType`.
- `src/Modules/Hr/Modules.Hr.Application/DeactivateEmployee.cs` — inyecta `IFrozenPayrollPeriods`; guard antes de `Deactivate`.
- `src/Bootstrapper/QepServiceCollectionExtensions.cs` — `ICompanyUsage` y el puerto de Hr renombrado.
- `tests/Modules/Hr/Modules.Hr.UnitTests/AssignmentPayrollGuardTests.cs` — pruebas de `EnsureClosingFree`.
- `tests/Modules/Companies/Modules.Companies.IntegrationTests/CompanyDeletionApiTests.cs` — CA-1 a CA-4 por HTTP; resumen corregido.
- `.claude/rules/sql-entre-modulos.md` — entrada de `CompanyUsageChecker` (tablas, columnas, pruebas que lo amarran).
- `README.md` — qué bloquea el `DELETE` de compañía y de empleado, y la fila de `hr.contract.used_by_payroll`.

## 6. Pasos

Dos bloques, un implementador cada uno; cada paso es un commit. Integración filtrada por nombre mientras se itera; la clase
completa una vez al final del bloque. El gate (`.\scripts\test-feature.ps1`) lo corre quien cierra la rama.

### Bloque A — Hr y Payroll (casos 2 y 3)

1. **Guard de cierre (CA-7, CA-8, CA-9, unidad).** RED: en `AssignmentPayrollGuardTests`,
   `ClosingRejectsAFrozenPeriodThatHasDaysAfterTheLastDay` (período 2026-11-01..15 de la compañía, primer día sin cubrir 11-10 →
   `HrDomainException` con `hr.contract.used_by_payroll`), `ClosingAllowsAFrozenPeriodThatEndsBeforeTheFirstUncoveredDay`
   (primer día 11-16 → no lanza) y `ClosingIgnoresAFrozenPeriodOfAnotherCompany`. Falla por compilación (no existe el método ni
   el código). GREEN: `HrErrorCodes.ContractUsedByPayroll` y `AssignmentPayrollGuard.EnsureClosingFree`.
2. **Terminar, convertir y desactivar (CA-7, CA-8, CA-9).** RED: `ContractClosingPayrollGuardApiTests` (escena de
   `AssignmentPayrollGuardApiTests`: liquidar y aprobar la quincena):
   `AnApprovedPeriodBlocksTerminatingInsideIt` (422 `hr.contract.used_by_payroll`; el `GET` del empleado sigue con el contrato
   `Active` y sin examen de egreso pendiente), `AnApprovedPeriodBlocksAConversionStartingInsideIt`,
   `AnApprovedPeriodBlocksDeactivatingInsideIt`, `ALiquidatedPeriodDoesNotBlockTerminating` (200) y
   `TerminatingAfterTheApprovedPeriodWorks` (fecha = último día del período → 200). Fallan con 200 donde se espera 422. GREEN:
   inyectar `IFrozenPayrollPeriods` donde falte y llamar a `EnsureClosingFree` antes de mutar en los tres handlers.
3. **Borrar un empleado con filas en Payroll (CA-5, CA-6).** RED: `EmployeeDeletionPayrollApiTests`:
   `AnEmployeeWithAVacationCannotBeDeleted`, `AnEmployeeWithARecurringConceptCannotBeDeleted`,
   `AnEmployeeWithAResultInALiquidatedPeriodCannotBeDeleted` y `AnEmployeeWithOnlyAPeriodInputCannotBeDeleted` (cada uno: `GET`
   del empleado con `canDelete: false`, `DELETE` → 422 `hr.employee.not_deletable`, el empleado sigue existiendo), y
   `AnEmployeeIsDeletableAgainOnceItsVacationIsGone` (borra la vacación con su ruta y el `DELETE` da 204). Fallan con 204. GREEN:
   `IPayrollEmployeeRecords` + `PayrollEmployeeRecords` (EF, acotado al tenant), `IEmployeePayrollRecords` +
   `EmployeePayrollRecords`, registro en DI, `DeleteEmployeeHandler` y `EmployeeDetailComposer` con el puerto nuevo; se borran los
   cuatro archivos de ausencias. `PayrollAbsencesApiTests.AnEmployeeWithAnAbsenceCannotBeDeletedUntilItIsGone` sigue en verde sin
   cambios.

Cierre del bloque: build de la solución, `Modules.Hr.UnitTests`, `ArchitectureTests`, y las dos clases nuevas más
`AssignmentPayrollGuardApiTests` y `PayrollAbsencesApiTests` completas.

### Bloque B — Companies (caso 1) y documentación

4. **El SQL del adaptador (CA-1, CA-2).** RED: `CompanyUsageCheckerTests` con réplicas mínimas de las nueve tablas (mismos
   esquema, tabla y columnas que lee la consulta): `EachTableWithoutForeignKeyMakesTheCompanyUsed` (una compañía por tabla, cada
   una sale `true`), `ARowOfAnotherTenantDoesNotMakeItUsed`, `AnUnusedCompanyIsNotUsed`, y
   `AnAgentDraftOrVersionWithTheCompanyAsBillingAccountMakesItUsed` cuyo jsonb sale de `AgentConfig.ToJson()` real (no de un
   literal). Falla por compilación. GREEN: `ICompanyUsage` y `CompanyUsageChecker`.
5. **El borrado consulta antes (CA-1, CA-3, CA-4).** RED en `CompanyDeletionApiTests`:
   `ACompanyNamedOnlyByARowWithoutForeignKeyIsRejectedAndSurvives` (inserta por SQL una fila mínima en una tabla sin FK del
   esquema migrado → 422 `companies.company.in_use`, la compañía sigue), `APreCheckRejectionWritesNoAuditEvent` y
   `TheRealUsageCheckerRunsAgainstTheMigratedSchema` (resuelve `ICompanyUsage` del contenedor de `QepApiFactory` y lo corre para
   una compañía sin uso: `false`, sin `42703`). Las dos primeras fallan con 204. GREEN: `CompanyInUse`, la consulta en
   `DeleteCompanyHandler` antes de `Remove`, registro en DI; se corrigen los resúmenes de `DeleteCompany.cs` y del archivo de
   pruebas.
6. **Documentación.** Sin prueba (no es código): entrada de `CompanyUsageChecker` en `.claude/rules/sql-entre-modulos.md`, y en
   `README.md` lo que bloquea cada `DELETE` y la fila de `hr.contract.used_by_payroll` (422, «terminar, convertir o desactivar
   alcanza una nómina `Approved` o `Closed`; reabre el período primero»).

Cierre del bloque: build, `Bootstrapper.UnitTests` filtrado a `CompanyUsageCheckerTests`, `ArchitectureTests` y
`CompanyDeletionApiTests` completa.

Cobertura: CA-1 → 4, 5; CA-2 → 4; CA-3 → 5; CA-4 → 5; CA-5 → 3; CA-6 → 3; CA-7 → 1, 2; CA-8 → 1, 2; CA-9 → 1, 2.

## 7. Atajos prohibidos

- **Capturar el `23503`/`23001` o la `DbUpdateException` de otros módulos** para «cubrir» las tablas sin FK: no hay FK que lance
  nada; el borrado pasa en silencio.
- **Agregar FKs entre esquemas en una migración** para no escribir la consulta: decisión de arquitectura, choca con filas
  huérfanas que ya existan y el `Up` no puede limpiarlas.
- **Leer las tablas de otros módulos desde `Modules.Companies.Infrastructure` o `Modules.Hr.Infrastructure`**, o referenciar
  Payroll desde Hr: rompe `*LayerTests`. El SQL entre esquemas vive en Bootstrapper.
- **Armar el SQL con interpolación de strings** de ids, o con `$"…"` fuera de `SqlQuery` con `FormattableString`: los valores
  van como parámetros tipados.
- **Construir el jsonb de la prueba de `ai` a mano**: si `AgentConfig` cambia un nombre de propiedad, la prueba seguiría verde y la
  consulta dejaría de encontrar nada.
- **Responder 409 a mano o con otro código para el mismo caso**: un 409 nuevo para `companies.company.in_use` o un código nuevo para
  el empleado rompe lo que el frontend ya lee (decisiones de la sección 2).
- **Poner el guard de cierre después de mutar el agregado o después de crear el examen de egreso**: el rechazo tiene que dejar
  todo como estaba.
- **Simular `IFrozenPayrollPeriods`, `ICompanyUsage` o el puerto de Payroll en las pruebas de API**: las pruebas de este cambio
  corren los adaptadores reales contra el esquema migrado (sólo `CompanyUsageCheckerTests` usa réplicas, como su vecina).
- **Improvisar un candado** (advisory lock propio, `FOR UPDATE` sobre `companies.companies`) para cerrar la carrera: si se hace,
  es `ReferenceLock` en todos los escritores, en su tarjeta.
- **Ampliar el alcance a renovar, convertir a indefinido o reincorporar** en esta rama: van en su tarjeta.

## 8. Lo que queda al criterio del implementador

- Si las consultas de `PayrollEmployeeRecords` van en un solo `AnyAsync` compuesto o en varias cortocircuitadas, y cómo se llega a
  `period_inputs` y `period_notes` (por `DbSet` o por el agregado del período), siempre con EF y acotado al tenant.
- El texto en inglés de los mensajes de las excepciones (el contrato es el código).
- Qué tabla sin FK usa la prueba de API del paso 5 para insertar su fila (la de menos columnas `NOT NULL`), y los helpers de SQL de
  las réplicas.
- El orden de las ramas del `UNION ALL` y si la consulta usa `EXISTS` por rama o uno solo envolviendo la unión.
- Si `EnsureClosingFree` recibe la fecha del último día cubierto o la del primero sin cubrir, mientras los nombres lo digan.
- Los nombres exactos de las pruebas, si dicen qué pasa y no cómo.
