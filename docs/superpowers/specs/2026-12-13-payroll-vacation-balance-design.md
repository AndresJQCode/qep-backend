# Saldo de vacaciones por empleado

Tarjeta: <https://trello.com/c/kbF9Rfl1> · Rama: `feature/payroll-vacation-balance` · Clase: compleja · Fecha: 2026-12-13

Pedido literal (tarjeta): «El empleado ve cuántos días hábiles tiene disponibles y RRHH carga el saldo inicial por empleado. Hoy
no existe ningún cálculo de saldo».

Contrato aprobado por el owner (2026-12-13):

- Rutas bajo `/api/v1/tenants/{tenantId}/payroll`: `GET|PUT /employees/{employeeId}/vacation-balance` (permiso nuevo
  `payroll.request.manage`, de fábrica sólo `admin`) y `GET /my/requests` (permiso `payroll.request.own`), que aquí entrega el saldo.
- Campos: saldo inicial en días hábiles y la fecha «a la fecha»; disponible, pendientes y disfrutados.
- Regla: saldo inicial + 15 días hábiles por año trabajado, causados proporcional a la fecha, menos disfrutados y compensados. Sin
  saldo inicial cargado, se calcula desde el inicio del contrato.
- Errores: 404 `payroll.request.employee_not_linked` si quien pide no tiene ficha vinculada; 422 `validation.failed`; 412 por
  `If-Match`.
- Lo que no cambia: las rutas de vacaciones actuales.

## 1. Qué y por qué

Criterios de aceptación (copiados de la tarjeta):

1. RRHH guarda el saldo inicial y el empleado ve el mismo disponible.
2. Un empleado con un año y medio de contrato y sin saldo inicial ni vacaciones ve 22,5 días.
3. Unas vacaciones registradas en nómina descuentan del disponible.
4. El empleado no puede consultar el saldo de otro.
5. La eliminación de una empresa borra los saldos.

Fuera de esta rebanada: pedir vacaciones (3), aprobar (4). Habilita: <https://trello.com/c/fcv8cfMA>.

Prototipo: https://claude.ai/artifact/9aLugfXb6u3tkA2YrKqRcq, mesas `1b-ficha-con-acceso`, `2-mis-solicitudes`,
`2v-mis-solicitudes-vacio`. Recorrido: la ficha del empleado muestra «saldo inicial, fecha a la fecha y disponible hoy»; Mis
solicitudes muestra «disponibles, pendientes de respuesta y disfrutados en el año»; el estado vacío no tiene solicitudes.

Necesidad: https://trello.com/c/ITycnRyH (rebanada 2 de 7).

Evidencia: API

## 2. Diseño

### Términos

| Término | En código | Nota |
|---|---|---|
| **Saldo de vacaciones** | `VacationBalance` | Días hábiles que un Empleado tiene disponibles. (nuevo en `docs/glosario.md`). La entidad guarda el saldo inicial y su fecha; el disponible se calcula al leer. |
| **Empleado** | `Employee` (Hr) / `employeeId` en Payroll | Persona con ficha en RRHH. Ya está en el glosario. |
| **Compañía** | `Company` / `companyId` | El empleador del contrato. Ya está en el glosario. |
| **Empresa** | `Tenant` | Lo que borra el criterio 5 («eliminación de una empresa» = eliminar el tenant, spec 2026-12-08). |

### Lo verificado en el código

- **Vacaciones por compañía.** `Vacation` lleva `CompanyId` y `EmployeeId`; `IVacationRepository.ListByEmployeeAsync(tenantId,
  companyId, employeeId)` las lista por compañía. `BusinessDays` (int) se guarda al registrar (no se recalcula); una compensada
  (`VacationKind.Compensated`) tiene `BusinessDays = 0` y sus días en `CompensatedDays` (decimal, 2 decimales, hasta 360), y su
  `StartDate` es la fecha de pago.
- **Un solo contrato activo a la vez.** `Employee.ActiveContract => _contracts.SingleOrDefault(Status == Active)`; cambiar de
  compañía es terminar y reincorporar (`Employee.ChangeContractType` lanza `hr.contract.company_change_not_allowed`). «Contrato en
  dos compañías» en el código es **sucesivo** (uno terminado en A y el vigente en B), no simultáneo. Ver «Dos compañías».
- **Contratos que la nómina liquida:** `PayrollEligibility.Evaluate` excluye todo `ContractType != "Employee"`
  (`ExclusionReason.ContractTypeNotSupported`). Hr tiene nueve tipos (`Employee`, `Contractor`, `PartTime`, tres `SenaApprentice*`,
  `UniversityIntern`, `StudentLaw789`, `StudentDecree055`).
- **Vínculo empleado ↔ quien llama:** `IExecutionContext` sólo trae `SubjectId` (usuario). `Employee.MemberId` es el
  `MembershipId` de Tenancy (rebanada 1), con índice único `IX_employees_tenant_member_id`. El usuario se traduce a membresía como
  `PayrollMemberDirectory.FindDisplayNameAsync` (`Memberships` por `TenantId` y `UserId`, `OrderBy(State)`). `IEmployeeRepository` no
  tiene búsqueda por `MemberId`.
- **`payroll.request.own` ya existe** (rebanada 1): constante en `PayrollPermissions`, definición y política en
  `PayrollRegistration`, en la lista de `admin` y en la plantilla `employee`. `CompositionRootTests.PermissionDiscoveryFindsEveryPermissionConstant`
  cuenta 147.
- **`If-Match` en nómina:** llega crudo al caso de uso y se lee después de autorizar (`PayrollIfMatch`). La configuración de la
  compañía usa `RequireAllowingZero` porque antes del primer guardado no hay fila y el `GET` responde `version: 0` (R-17); dos
  primeros guardados a la vez los separa el índice único, que `PayrollUnitOfWork` traduce a 412 (`CompanySettingsIndex`). Sin
  encabezado válido: 428 `precondition.if_match_required`; versión vieja: 412 `concurrency.conflict` (`PayrollSupport.EnsureVersion`).
  La versión viaja en el cuerpo (`PayrollSettingsDto.Version`), no en `ETag`.
- **Eliminar la empresa (tenant):** `PayrollTenantDataPurger` declara sus tablas y las borra por `tenant_id`;
  `TenantDeletionCoverageTests.EveryTenantColumnIsPurgedPendingOrKept` falla si una tabla nueva con `tenant_id` no está en un purgador.
- **Borrar una compañía:** las tablas de nómina con FK a `companies.companies` (`company_settings`, `periods`, `vacations`,
  `absences`) la frenan con RESTRICT y `CompaniesUnitOfWork` traduce a `companies.company.in_use`; no necesitan `CompanyUsageChecker`
  ni el candado (`.claude/rules/companies.md`).
- **Borrar un empleado:** Hr pregunta `IEmployeePayrollRecords` (adaptador `EmployeePayrollRecords` sobre `IPayrollEmployeeRecords`,
  implementado por `PayrollEmployeeRecords`), que mira las tablas de nómina con `employee_id` sin FK.
- **Fechas:** `ITenantClock.GetAsync(tenantId).Today` es el día del tenant.

### Dos compañías (decisión resuelta mirando el código)

El saldo es **por compañía**. Las vacaciones registradas y los contratos son por compañía, y cada compañía es un empleador distinto:
sumar el tiempo de A con el de B mezclaría dos empleadores y restaría vacaciones de A al saldo de B. Por eso:

- el `GET` (los dos) responde un objeto con la lista `balances`, una entrada por compañía en la que el empleado tiene o tuvo un
  contrato `Employee`, ordenada por nombre de compañía y luego id;
- el `PUT` lleva `companyId` en el cuerpo (la ruta aprobada no tiene compañía) y guarda el saldo inicial de esa compañía.

Hoy un empleado no puede tener dos contratos activos a la vez, así que en la práctica la lista trae la compañía del contrato vigente y,
si hubo un cambio de compañía, la del contrato terminado (normalmente en cero, porque la liquidación paga las vacaciones como
compensadas). La rebanada 3 elige `companyId` entre esas entradas. Queda registrado como desviación 1.

### Regla de cálculo (`VacationBalanceCalculator`, Domain, función pura)

Para una compañía, con `today` = día del tenant:

1. **Base:** con saldo inicial guardado, `B = AsOfDate` y `inicial = InitialDays`; sin él, `B` no existe e `inicial = 0`.
2. **Tramos que causan:** cada contrato de la compañía con `ContractType == "Employee"` (decisión abierta 1). Tramo
   `[desde, hasta)`: `desde = max(StartDate, B)` (o `StartDate` sin base); `hasta = min(today, EndedOn + 1 día)` (o `today` sin
   `EndedOn`). Un tramo con `hasta <= desde` no suma.
3. **Días trabajados:** suma de `Days360(desde, hasta)` de los tramos, con la convención 30E/360 (año comercial de 360 días y meses de
   30): `d1 = min(día1, 30)`, `d2 = día2` (el extremo final es exclusivo y no se recorta:
   del 1 al 30 de enero son 30 días), `(a2 − a1)·360 + (m2 − m1)·30 + (d2 − d1)`. Es la que da exactamente 22,5 en el
   criterio 2 (2025-06-13 → 2026-12-13 = 540 días). Con días reales daría 22,52.
4. **Causados:** `accrued = round(15 × días / 360, 2, AwayFromZero)`.
5. **Tomados desde la base:** `taken` = Σ `BusinessDays` de las `Enjoyed` + Σ `CompensatedDays` de las `Compensated` de esa compañía
   con `StartDate > B` (todas sin base). Las de `StartDate <= B` se dan por incluidas en el saldo inicial. Las registradas con fecha
   futura **sí** restan: están decididas y su quincena las pagará.
6. **Disponible:** `available = inicial + accrued − taken`. Puede salir negativo (vacaciones anticipadas): se muestra tal cual.
7. **Disfrutados en el año:** `enjoyedThisYear` = Σ `BusinessDays` de las `Enjoyed` con `StartDate` en `[1 de enero de today.Year, today]`.
   Es lo que dibuja Mis solicitudes; no entra en la cuenta.
8. **Pendientes:** `pending = 0` en esta rebanada (todavía no existen solicitudes). No se resta del disponible: son «pendientes de
   respuesta». La rebanada 3 lo llena desde sus solicitudes sin cambiar la forma.

### Forma del JSON (pensada para que la rebanada 3 la extienda sin romper)

```jsonc
// GET …/employees/{employeeId}/vacation-balance  y  PUT (misma respuesta, la colección entera)
{ "employeeId": "…", "balances": [ VacationBalanceDto ] }
// GET …/my/requests
{ "employeeId": "…", "balances": [ VacationBalanceDto ] }   // la rebanada 3 agrega "requests": [...] al mismo objeto
// VacationBalanceDto
{ "companyId": "…", "companyName": "…", "initialDays": 10.00 | null, "asOfDate": "2026-06-13" | null,
  "accruedDays": 7.50, "takenDays": 0.00, "availableDays": 17.50, "pendingDays": 0.00,
  "enjoyedThisYearDays": 0.00, "calculatedOn": "2026-12-13", "version": 1 }
```

- La raíz es un **objeto**, no un arreglo: la rebanada 3 agrega `requests` a `MyRequestsDto` sin cambiar lo que ya lee el frontend.
  No se adelanta un `requests: []` vacío: sería inventar la forma de una entidad que no existe.
- `initialDays`/`asOfDate` nulos y `version: 0` cuando nunca se guardó (mismo criterio que la configuración, R-17): el primer `PUT`
  va con `If-Match: "0"`.
- `accruedDays` y `takenDays` existen para que el total cierre (`CLAUDE.md`: «un total que no cierra se explica con un campo»);
  `calculatedOn` es el «disponible hoy» de la ficha. La nota BFF va en el DTO.
- `PUT` body: `VacationBalanceRequest(Guid? CompanyId, decimal? InitialDays, DateOnly? AsOfDate)`.

### Validación del `PUT` (422 `validation.failed`, mapa `errors`)

- Validador `VacationBalanceRequestValidator` (FluentValidation, registrado por `AddValidatorsFromAssembly`): `companyId` requerido;
  `initialDays` requerido, `>= 0`, `<= 360` (`Vacation.MaxCompensatedDays` como referencia de tope) y con 2 decimales a lo sumo;
  `asOfDate` requerida. Mensajes en español, tuteando.
- En el handler, con datos (`ValidationException([new ValidationFailure(campo, mensaje)])`, como `SaveRecurringConcept`):
  `companyId` sin contrato `Employee` del empleado en esa compañía → `errors.companyId` («El empleado no tiene contrato con esa
  compañía.»); `asOfDate` posterior a `today` → `errors.asOfDate` («La fecha del saldo no puede ser futura.»); `asOfDate` anterior al
  inicio del primer contrato `Employee` de esa compañía → `errors.asOfDate` («La fecha del saldo es anterior al contrato.»).

### Piezas, capa y patrón

| Pieza | Módulo / capa | Patrón del repo |
|---|---|---|
| `VacationBalance` (`Id`, `TenantId`, `CompanyId`, `EmployeeId`, `InitialDays`, `AsOfDate`, `Version`, `CreatedAt`, `UpdatedAt`; `Create`, `Update`) y `VacationBalanceId` | Payroll.Domain | Entidad con versión como token de concurrencia (`CompanyPayrollSettings`) |
| `VacationBalanceCalculator.Compute(...)` y `Days360` | Payroll.Domain | Regla pura del dominio (`VacationCalendar`, reglas del motor) |
| `PayrollPermissions.RequestManage = "payroll.request.manage"`, definición y política | Payroll.Application / Bootstrapper `PayrollRegistration` | «Un permiso nuevo necesita dos mitades» |
| `admin` lleva `payroll.request.manage` | Bootstrapper `AuthorizationRegistration` | Lista de `admin` |
| `PayrollErrorCodes.RequestEmployeeNotLinked = "payroll.request.employee_not_linked"` y `PayrollNotFound.EmployeeNotLinked()` | Payroll.Domain / Application | Códigos centralizados; 404 por `ResourceNotFoundException` |
| `IVacationBalanceRepository` / `VacationBalanceRepository` | Payroll.Application (puerto) / Infrastructure | Repositorio + unit of work (`ICompanyPayrollSettingsRepository`) |
| Configuración EF de `payroll.vacation_balances` y migración `AddVacationBalances` con FK a mano | Payroll.Infrastructure | R-19 (FK entre módulos a mano, `AddVacations`) |
| 412 por el índice único `IX_vacation_balances_tenant_company_employee` | `PayrollUnitOfWork` | Traducción por nombre de índice en Infrastructure |
| `HrEmploymentSpan`, `HrEmployeeContracts`, `IPayrollHrDirectory.FindEmployeeContractsAsync` y `FindEmployeeContractsByMemberAsync` | Payroll.Application (puerto) / Bootstrapper `PayrollHrDirectory` | Puerto de Payroll hacia Hr con adaptador en Bootstrapper |
| `IEmployeeRepository.FindByMemberIdAsync` | Hr.Application / Hr.Infrastructure `EmployeeRepository` | Repositorio de Hr acotado al tenant |
| `IPayrollMemberDirectory.FindMembershipIdAsync` | Payroll.Application / Bootstrapper `PayrollMemberDirectory` | Calco de `FindDisplayNameAsync` |
| `VacationBalanceDto`, `EmployeeVacationBalanceDto`, `MyRequestsDto`, `VacationBalanceRequest` | Payroll.Application `VacationBalanceDtos.cs` | DTO BFF con la nota del motivo |
| `VacationBalanceComposer` | Payroll.Application | Composer compartido por lectura y escritura (`PayrollSettingsComposer`) |
| `GetEmployeeVacationBalanceQuery/Handler`, `UpdateVacationBalanceCommand/Handler`, `GetMyRequestsQuery/Handler` | Payroll.Application | Casos de uso con `PayrollAuthorization`, `PayrollIfMatch`, `PayrollSupport.PublishAudit` (`UpdatePayrollSettingsHandler`) |
| `PayrollAuditActions.VacationBalanceUpdated = "payroll.vacation_balance.updated"`, recurso `vacation_balance` | Payroll.Application | Auditoría por outbox (`IPayrollAuditPublisher`), nombres de campo sin valores |
| Rutas `GET`/`PUT /employees/{employeeId:guid}/vacation-balance`, `GET /my/requests` | Payroll.Api `PayrollEndpoints` (`MapVacationBalance`) | `MapSettings` |
| `payroll.vacation_balances` en el purgador | `PayrollTenantDataPurger` | Purgador por módulo (spec 2026-12-10) |
| `vacation_balances` en `PayrollEmployeeRecords` | Payroll.Infrastructure | Un empleado con filas de nómina no se borra (A-5) |

### Comportamiento de los casos de uso

- **`GetEmployeeVacationBalanceHandler`** (`GET …/employees/{employeeId}/vacation-balance`):
  `PayrollAuthorization.EnsureAsync(…, RequestManage)` (403 `authorization.denied` por tenant o permiso; 403
  `tenancy.module_not_enabled` sin `payroll`) → `hr.FindEmployeeContractsAsync(tenantId, employeeId)`; nulo → 404
  `payroll.employee.not_found` → `composer.ComposeAsync(tenantId, employee, today)`.
- **`UpdateVacationBalanceHandler`** (`PUT`): autoriza igual → `PayrollIfMatch.RequireAllowingZero` (428) → validador → empleado (404)
  → checks de datos de § Validación → `PayrollCompanies.EnsureActive` (422 `payroll.company.inactive`: una compañía inactiva
  se lee pero no se cambia) → `balances.FindAsync(tenantId, companyId, employeeId)`; sin fila: `EnsureVersion(0, esperado)` y
  `VacationBalance.Create`; con fila: `EnsureVersion(saved.Version, esperado)` y `Update` (sube `Version`) → auditoría
  `VacationBalanceUpdated` con los campos cambiados (`initialDays`, `asOfDate`) y recurso id = id del saldo → `SaveChangesAsync` →
  responde el `EmployeeVacationBalanceDto` entero (la colección que el formulario repinta).
- **`GetMyRequestsHandler`** (`GET …/my/requests`): `EnsureAsync(…, RequestOwn)` → `members.FindMembershipIdAsync(tenantId, SubjectId)`;
  nulo → 404 `payroll.request.employee_not_linked` → `hr.FindEmployeeContractsByMemberAsync(tenantId, membershipId)`; nulo → el
  mismo 404 → `MyRequestsDto(employee.EmployeeId, composer…Balances)`. No recibe `employeeId`: **no hay forma de pedir el de otro**
  (criterio 4); el `GET` por id exige `payroll.request.manage`, que el rol «Empleado» no tiene.
- **`VacationBalanceComposer.ComposeAsync`**: compañías = las de los contratos `Employee` del empleado ∪ las de sus saldos guardados;
  por compañía carga el nombre (`IPayrollHrDirectory.FindCompanyAsync`), el saldo (`IVacationBalanceRepository.ListByEmployeeAsync`)
  y las vacaciones (`IVacationRepository.ListByEmployeeAsync`), y llama al calculador.

### Alternativas descartadas

- **Camino corto: un saldo único por empleado, sumando todas las compañías, y `PUT` sin `companyId`.** Mezcla empleadores y resta
  vacaciones de una compañía al saldo de otra; el modelo (vacaciones y contratos por compañía) no lo sostiene.
- **Ruta `…/companies/{companyId}/employees/{employeeId}/vacation-balance`** como las de vacaciones. Cumpliría la forma por compañía,
  pero cambia la ruta aprobada; poner `companyId` en el cuerpo la conserva.
- **Calcular con días reales (`/365`).** Rompe el criterio 2 (22,52) y se aparta del año comercial de la nómina colombiana.
- **Guardar el disponible.** Se desactualiza cada día y con cada vacación; se calcula al leer, como hace el resumen de reportes.
- **Restar los pendientes del disponible.** Son solicitudes sin respuesta; la rebanada 3 decide si limitan lo que se pide, con el campo
  aparte que ya existe.
- **Que Payroll lea `hr.employees` o `tenancy.memberships` con SQL crudo.** El repo cruza por puertos con adaptador en Bootstrapper
  (`PayrollHrDirectory`, `PayrollMemberDirectory`); SQL crudo entre módulos es la excepción documentada en `sql-entre-modulos.md`.
- **Reusar `ListEmployeesAsync(companyId, Min, Max)` por cada compañía** para hallar los contratos de un empleado. Carga a todos los
  empleados de cada compañía para quedarse con uno; un método del puerto por empleado es lo que se necesita.
- **Un `ETag` en cabecera.** Payroll lleva la versión en el cuerpo; cambiarlo sólo aquí rompería la consistencia del módulo.
- **`requests: []` vacío en `/my/requests` desde ya.** Inventa la forma de la rebanada 3.

### Desviaciones del contrato aprobado (se registran en el comentario de cierre)

1. **Saldo por compañía:** el `PUT` lleva `companyId` en el cuerpo y los dos `GET` responden `{ employeeId, balances: [...] }`, una
   entrada por compañía (§ «Dos compañías»).
2. **Campos además de los del contrato:** `companyId`, `companyName`, `accruedDays`, `takenDays`, `enjoyedThisYearDays` (el
   «disfrutados» del contrato es el «en el año» de la mesa 2), `calculatedOn` y `version`. Aditivos, para que el total cierre y para el
   `If-Match`.
3. **Códigos existentes no listados en el contrato:** 404 `payroll.employee.not_found` (empleado inexistente u otro tenant en el `GET`
   y el `PUT` por id), 428 `precondition.if_match_required` (sin `If-Match`), 403 `authorization.denied` / `tenancy.module_not_enabled`, 422
   `payroll.company.inactive` (`PUT` sobre una compañía inactiva).
4. **Efectos nuevos en otros flujos:** un empleado con saldo guardado ya no se puede borrar (422 `hr.employee.not_deletable`, porque
   `PayrollEmployeeRecords` mira la tabla nueva) y una compañía con saldos no se puede borrar (422 `companies.company.in_use`, por la FK).
5. **Sólo los contratos `Employee` causan** (decisión abierta 1).

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
|---|---|
| Entidad `VacationBalance` con versión | `src/Modules/Payroll/Modules.Payroll.Domain/CompanyPayrollSettings.cs` |
| `VacationBalanceId` | `src/Modules/Payroll/Modules.Payroll.Domain/CompanyPayrollSettingsId.cs` |
| Calculador puro y sus pruebas | `src/Modules/Payroll/Modules.Payroll.Domain/VacationCalendar.cs`, `tests/Modules/Payroll/Modules.Payroll.UnitTests/VacationBusinessDaysTests.cs` |
| Repositorio | `src/Modules/Payroll/Modules.Payroll.Application/ICompanyPayrollSettingsRepository.cs`, `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/CompanyPayrollSettingsRepository.cs` |
| Configuración EF, índice único y FK a mano | `PayrollDbContext.ConfigureCompanySettings` y `Persistence/Migrations/20261124022719_AddVacations.cs` |
| 412 por índice único | `PayrollUnitOfWork` (`CompanySettingsIndex`) |
| Permiso, política y lista de `admin` | `src/Bootstrapper/Registration/PayrollRegistration.cs` (`RequestOwn`), `AuthorizationRegistration.cs` |
| Caso de uso con `If-Match` desde 0 | `src/Modules/Payroll/Modules.Payroll.Application/UpdatePayrollSettings.cs` |
| Lectura con composer | `src/Modules/Payroll/Modules.Payroll.Application/GetPayrollSettings.cs` (`PayrollSettingsComposer`) |
| Validador de solicitud | `src/Modules/Payroll/Modules.Payroll.Application/VacationValidators.cs` |
| Error de campo con datos | `src/Modules/Payroll/Modules.Payroll.Application/SaveRecurringConcept.cs` (`ValidationFailure("conceptId", …)`) |
| Endpoints `GET`/`PUT` con `If-Match` | `PayrollEndpoints.MapSettings` y `IfMatchOf` (`src/Modules/Payroll/Modules.Payroll.Api/PayrollEndpoints.cs`) |
| Puerto y adaptador Hr | `IPayrollHrDirectory.cs`, `src/Bootstrapper/PayrollHrDirectory.cs` |
| Puerto y adaptador Tenancy | `IPayrollMemberDirectory.cs`, `src/Bootstrapper/PayrollMemberDirectory.cs` |
| Búsqueda en el repositorio de Hr | `EmployeeRepository.ListForPayrollAsync` (incluye contratos, sin seguimiento) |
| Purgador y su prueba | `PayrollTenantDataPurger.cs`, `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollTenantDataPurgerTests.cs` |
| Empleado no borrable | `PayrollEmployeeRecords.cs`, `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/EmployeeDeletionPayrollApiTests.cs` |
| Pruebas de persistencia (FK, índice) | `PayrollPersistenceTests.AVacationOfAnUnknownCompanyViolatesTheForeignKey` |
| Pruebas de API de nómina | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollSettingsApiTests.cs`, `PayrollVacationsApiTests.cs` (`QepBody`, `CompensatedBody`) |
| Pruebas de los adaptadores | `PayrollHrDirectoryTests.cs`, `PayrollMemberDirectoryAdapterTests.cs` |
| Evidencia | `ApiEvidence.WriteAsync` (`tests/Shared/ApiEvidence.cs`), uso en `HireFrozenPayrollGuardApiTests.cs` |
| Pruebas del permiso | `CompositionRootTests.ThePayrollRequestOwnPermissionRequiresPayrollAndGoesToAdmin` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones: BFF (motivo en el DTO, colección entera en la respuesta del `PUT`, total que cierra con un campo),
  aislamiento de tenant en doble capa (403, nunca 404 por otro tenant), «un permiso nuevo necesita dos mitades» (sin política, 500),
  validador de FluentValidation para el 422 con `errors`, ningún status armado a mano, traducir errores de base en Infrastructure por
  nombre de índice, auditoría por outbox en la misma transacción.
- `CLAUDE.md` § Reglas duras: el `Up` de la migración no borra datos (sólo crea tabla, índice, CK y FK; se revisa antes del merge),
  TDD con evidencia literal de RED y GREEN, no inventar códigos, commits con `Session:` y `Co-Authored-By:`, `docs/estado.md` no se
  toca en la rama.
- `CLAUDE.md` § Gotchas: editar `.cs` con la herramienta de edición, rutas absolutas del worktree, `git status --short` también en el
  checkout principal, `dotnet build | tail` esconde el exit code.
- `.claude/rules/tenancy-y-servicios.md` § «Eliminar una empresa»: tabla nueva con `tenant_id` en el purgador de su módulo; la lista de
  FK a `companies.companies` del párrafo de `AfterReferrers` suma `payroll.vacation_balances.company_id`.
- `.claude/rules/companies.md`: una tabla con FK a `companies.companies` no necesita `CompanyUsageChecker` ni candado.
- `.claude/rules/sql-entre-modulos.md`: la lista de tablas con FK que el checker no lee suma `payroll.vacation_balances`; ningún SQL crudo
  nuevo entre módulos.
- `.claude/rules/rrhh.md`: aplica al tocar `src/Modules/Hr/**` (método nuevo del repositorio); no guarda `document_file_id`, así que no
  entra en `IHrDocumentUsage`.
- `.claude/rules/pruebas-y-entorno-local.md`: el cálculo va en `*.UnitTests`; host con Postgres sólo para HTTP, base y adaptadores;
  `-e DOCKER_HOST=npipe://./pipe/kiri` en Windows; stub de auth con permisos explícitos.
- `.claude/rules/build-y-despliegue.md`: la migración se genera con `dotnet ef migrations add AddVacationBalances --project
  src/Modules/Payroll/Modules.Payroll.Infrastructure --context PayrollDbContext -o Persistence/Migrations`; aditiva (expand).
- `qcode-dev-ai` `docs/atajos.md` y `docs/evidencia.md`.

## 5. Archivos

Producción:

- `src/Modules/Payroll/Modules.Payroll.Domain/VacationBalance.cs` (nuevo) — entidad del saldo inicial por compañía y empleado.
- `src/Modules/Payroll/Modules.Payroll.Domain/VacationBalanceId.cs` (nuevo) — id fuerte.
- `src/Modules/Payroll/Modules.Payroll.Domain/VacationBalanceCalculator.cs` (nuevo) — regla de § 2, `Days360` y `VacationBalanceFigures`.
- `src/Modules/Payroll/Modules.Payroll.Domain/PayrollErrorCodes.cs` — `RequestEmployeeNotLinked` en la sección 404.
- `src/Modules/Payroll/Modules.Payroll.Application/PayrollPermissions.cs` — `RequestManage`.
- `src/Modules/Payroll/Modules.Payroll.Application/PayrollNotFound.cs` — `EmployeeNotLinked()`.
- `src/Modules/Payroll/Modules.Payroll.Application/PayrollAuditActions.cs` — `VacationBalanceUpdated` y `Resources.VacationBalance`.
- `src/Modules/Payroll/Modules.Payroll.Application/IVacationBalanceRepository.cs` (nuevo) — puerto del repositorio.
- `src/Modules/Payroll/Modules.Payroll.Application/IPayrollHrDirectory.cs` — `HrEmploymentSpan`, `HrEmployeeContracts` y los dos métodos.
- `src/Modules/Payroll/Modules.Payroll.Application/IPayrollMemberDirectory.cs` — `FindMembershipIdAsync`.
- `src/Modules/Payroll/Modules.Payroll.Application/VacationBalanceDtos.cs` (nuevo) — DTOs y solicitud, con la nota BFF.
- `src/Modules/Payroll/Modules.Payroll.Application/VacationBalanceValidators.cs` (nuevo) — `VacationBalanceRequestValidator`.
- `src/Modules/Payroll/Modules.Payroll.Application/VacationBalanceComposer.cs` (nuevo) — arma la lista por compañía.
- `src/Modules/Payroll/Modules.Payroll.Application/GetEmployeeVacationBalance.cs` (nuevo) — consulta y handler del `GET` por id.
- `src/Modules/Payroll/Modules.Payroll.Application/UpdateVacationBalance.cs` (nuevo) — comando y handler del `PUT`.
- `src/Modules/Payroll/Modules.Payroll.Application/GetMyRequests.cs` (nuevo) — consulta y handler de `/my/requests`.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollDbContext.cs` — `DbSet<VacationBalance>` y `ConfigureVacationBalance`.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/VacationBalanceRepository.cs` (nuevo) — implementación acotada al tenant.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/Migrations/<ts>_AddVacationBalances.cs` y `.Designer.cs` (generados) — tabla, índice, CK; FK a `companies.companies` agregada a mano.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/Migrations/PayrollDbContextModelSnapshot.cs` (generado) — snapshot.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollUnitOfWork.cs` — 412 por `IX_vacation_balances_tenant_company_employee`.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollTenantDataPurger.cs` — tabla y `DELETE`.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollEmployeeRecords.cs` — mira `VacationBalances`.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/PayrollInfrastructureExtensions.cs` — registra el repositorio.
- `src/Modules/Payroll/Modules.Payroll.Api/PayrollEndpoints.cs` — `MapVacationBalance` con las tres rutas.
- `src/Modules/Hr/Modules.Hr.Application/IEmployeeRepository.cs` — `FindByMemberIdAsync`.
- `src/Modules/Hr/Modules.Hr.Infrastructure/Persistence/EmployeeRepository.cs` — implementación (sin seguimiento, con contratos).
- `src/Bootstrapper/PayrollHrDirectory.cs` — los dos métodos nuevos.
- `src/Bootstrapper/PayrollMemberDirectory.cs` — `FindMembershipIdAsync`.
- `src/Bootstrapper/Registration/PayrollRegistration.cs` — definición y política de `payroll.request.manage`; composer y handlers.
- `src/Bootstrapper/Registration/AuthorizationRegistration.cs` — `admin` lleva `payroll.request.manage`.
- `docs/glosario.md` — término **Saldo de vacaciones** (`VacationBalance`).
- `README.md` — sección «Nómina: saldo de vacaciones» después de «RRHH: avisos de cumpleaños», con rutas, cuerpo, campos y códigos.
- `.claude/rules/tenancy-y-servicios.md` — `payroll.vacation_balances.company_id` en la lista de FK a `companies.companies`.
- `.claude/rules/sql-entre-modulos.md` — `payroll.vacation_balances` en la lista de tablas con FK que el checker no lee.

Pruebas:

- `tests/Modules/Payroll/Modules.Payroll.UnitTests/VacationBalanceCalculatorTests.cs` (nuevo) — la regla con literales resueltos a mano.
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/VacationBalanceTests.cs` (nuevo) — invariantes de la entidad.
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/VacationBalanceRequestValidatorTests.cs` (nuevo) — el validador por campo.
- `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` — cuenta 147 → 148 y prueba del permiso nuevo.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollPersistenceTests.cs` — FK, índice único y CK de la tabla nueva.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollHrDirectoryTests.cs` — los dos métodos del adaptador Hr.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollMemberDirectoryAdapterTests.cs` — `FindMembershipIdAsync`.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollTenantDataPurgerTests.cs` — siembra un saldo en la escena.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/EmployeeDeletionPayrollApiTests.cs` — empleado con saldo no se borra.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollVacationBalanceApiTests.cs` (nuevo) — los tres endpoints, errores y evidencia.

`tests/ArchitectureTests` no cambia en capas: Payroll sigue sin referenciar Hr (`PayrollLayerTests`), todo cruza por puertos.

## 6. Pasos

Tres bloques, un implementador por bloque, un commit por paso. RED de compilación con la salida del build; la integración se corre
filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`, con `-e DOCKER_HOST=npipe://./pipe/kiri`) y la clase completa una vez
al final del bloque. El gate no lo corre el implementador.

### Bloque A — dominio, cálculo y permiso

**A1. Calculador (criterios 2 y 3, en unitario).**
RED: `VacationBalanceCalculatorTests` (Payroll.UnitTests). Firma esperada:
`public static VacationBalanceFigures Compute(IReadOnlyList<VacationAccrualSpan> contracts, VacationBalance? initial, IReadOnlyList<Vacation> vacations, DateOnly today)`,
`public sealed record VacationAccrualSpan(string ContractType, DateOnly StartDate, DateOnly? EndedOn)`,
`public sealed record VacationBalanceFigures(decimal? InitialDays, DateOnly? AsOfDate, decimal AccruedDays, decimal TakenDays, decimal AvailableDays, decimal EnjoyedThisYearDays)`,
`public static int Days360(DateOnly from, DateOnly to)`. Casos (literales a mano):
- `OneYearAndAHalfWithoutInitialNorVacationsIs22_5`: `Employee` desde 2025-06-13, hoy 2026-12-13 → `AccruedDays 22.5`, `AvailableDays 22.5`, `InitialDays null`.
- `ACurrentContractStartingTodayAccruesNothing`: desde hoy → `0`.
- `TheInitialBalanceAccruesFromItsDate`: contrato 2020-01-15, inicial 10 a 2026-06-13, hoy 2026-12-13 → accrued `7.5`, available `17.5`.
- `EnjoyedAndCompensatedAfterTheBaseAreSubtracted`: el anterior + `Enjoyed` de 5 días hábiles desde 2026-09-01 + `Compensated` de 2.5
  el 2026-10-15 → taken `7.5`, available `10.0`.
- `VacationsOnOrBeforeTheBaseDateAreAlreadyInTheInitialBalance`: `Enjoyed` que empieza 2026-06-13 con base 2026-06-13 → taken `0`.
- `AFutureRegisteredVacationIsSubtracted`: `Enjoyed` de 5 días desde 2026-12-21, hoy 2026-12-13, desde 2025-06-13 → available `17.5`.
- `AnEndedContractStopsAccruingTheDayAfterItsEnd`: 2025-01-01 terminado 2025-12-31, hoy 2026-12-13 → accrued `15`.
- `AContractWorkingAWholeMonthAccruesThirtyDays` (Theory): 2026-01-01 terminado el 30 o el 31 de enero → accrued `1.25`.
- `OnlyEmployeeContractsAccrue`: `Contractor` desde 2025-06-13 → accrued `0`.
- `TwoSuccessiveContractsOfTheCompanyAddUp`: 2024-01-01→2024-06-30 y 2025-01-01 vigente, hoy 2025-07-01 → 180 + 180 días → `15`.
- `EnjoyedThisYearCountsEnjoyedOnesStartedThisYearUpToToday`: `Enjoyed` 2025-12-20 (3 días), 2026-03-02 (5), 2026-12-21 (4) y
  `Compensated` 2026-05-04 (2) con hoy 2026-12-13 → `5`.
- `Days360UsesThirtyDayMonths` (Theory): (2025-06-13, 2026-12-13) → 540; (2025-01-31, 2025-03-01) → 31; (2026-02-28, 2026-03-31) → 33;
  (2026-01-01, 2026-01-01) → 0.
- `TheAvailableCanBeNegative`: contrato 2020-01-15, inicial 0 a 2026-12-01, `Enjoyed` de 10 desde 2026-12-07, hoy 2026-12-13 →
  12 días comerciales, accrued `0.5`, available `-9.5`.
- `ADayOfWorkRoundsToTwoDecimals`: desde 2026-12-12, hoy 2026-12-13 → accrued `0.04`.
RED = no compila. GREEN: `VacationBalanceCalculator`, `VacationAccrualSpan`, `VacationBalanceFigures` en Domain, según § 2.

**A2. Entidad `VacationBalance`.**
RED: `VacationBalanceTests`: `Create` deja `Version 1`; `Update` sube la versión y cambia los dos campos; `InitialDays` < 0, > 360 o con
más de 2 decimales lanza `ArgumentException`. RED = no compila.
GREEN: `VacationBalance.Create(VacationBalanceId id, Guid tenantId, Guid companyId, Guid employeeId, decimal initialDays, DateOnly asOfDate, DateTimeOffset now)`
y `Update(decimal initialDays, DateOnly asOfDate, DateTimeOffset now)`; `MaxInitialDays = 360m`. `VacationBalanceId` como
`CompanyPayrollSettingsId`.

**A3. Permiso `payroll.request.manage` (base del criterio 4).**
RED: en `CompositionRootTests`, `ThePayrollRequestManagePermissionRequiresPayrollAndGoesOnlyToAdmin`: `Category == "Nómina"`,
`RiskLevel == "medium"`, `RequiredModules == [ModuleKeys.Payroll]`, `Shape == ("payroll.request", "Solicitudes del empleado", "manage")`,
en `FactoryPermissions(provider, "admin")` y no en `advisor`, `billing`, `cashier` ni en la plantilla `employee`. La cuenta de
`PermissionDiscoveryFindsEveryPermissionConstant` sube a 148 con su línea («+ el de gestionar el saldo y las solicitudes de los
empleados (payroll.request.manage, spec 2026-12-13)»). RED = no compila.
GREEN: `public const string RequestManage = "payroll.request.manage";` (resumen: RRHH carga saldos y, desde la rebanada 4, responde
solicitudes; sólo admin de fábrica). `PermissionDefinition(RequestManage, "Gestionar saldos y solicitudes", "Permite cargar el saldo inicial de vacaciones de un empleado y ver el de todos.", "Nómina", "medium", RequiredModules: [ModuleKeys.Payroll]) { Shape = new("payroll.request", "Solicitudes del empleado", "manage") }`,
su política, y en la lista de `admin` después de `RequestOwn`.

**A4. Validador.**
RED: `VacationBalanceRequestValidatorTests`: cuerpo válido pasa; `companyId` nulo, `initialDays` nulo, `-1`, `360.01`, `1.234` y
`asOfDate` nula fallan cada uno con su `PropertyName` (`companyId`, `initialDays`, `asOfDate`). RED = no compila.
GREEN: `VacationBalanceRequest` (en `VacationBalanceDtos.cs`) y `VacationBalanceRequestValidator`.
Al final del bloque: `Modules.Payroll.UnitTests` completo y `CompositionRootTests`.

### Bloque B — persistencia, purga y puertos

**B1. Tabla `payroll.vacation_balances`.**
RED: en `PayrollPersistenceTests`: `AVacationBalanceOfAnUnknownCompanyViolatesTheForeignKey` (`ConstraintName ==
"FK_vacation_balances_companies_company_id"`), `TwoBalancesOfTheSameEmployeeAndCompanyViolateTheUniqueIndex` (`23505` en
`IX_vacation_balances_tenant_company_employee`) y `ABalanceRoundTripsItsDaysAndDate` (10.25 y la fecha vuelven iguales). RED = no
compila (`DbSet` no existe).
GREEN: `ConfigureVacationBalance`: tabla `vacation_balances`, columnas `id`, `tenant_id`, `company_id` (comentario R-19), `employee_id`,
`initial_days numeric(5,2)`, `as_of_date date`, `version bigint` (`IsConcurrencyToken`), `created_at`, `updated_at`; CK
`CK_vacation_balances_initial_days` (`initial_days >= 0 AND initial_days <= 360`); índice único
`IX_vacation_balances_tenant_company_employee (tenant_id, company_id, employee_id)`. Generar `AddVacationBalances` con `dotnet ef` y
agregar a mano `AddForeignKey("FK_vacation_balances_companies_company_id", … principalSchema: "companies", principalTable: "companies", onDelete: Restrict)`
con el comentario de `AddVacations`. Revisar que el `Up` sólo cree (sin `DELETE`, `DROP`, `ALTER` con pérdida); el `Down` hace
`DropTable`. `IVacationBalanceRepository`: `FindAsync(tenantId, companyId, employeeId)` (rastreado), `ListByEmployeeAsync(tenantId, employeeId)`
(sin seguimiento), `Add`. En `PayrollUnitOfWork`, `catch … when (UniqueViolation.Is(exception, "IX_vacation_balances_tenant_company_employee"))`
→ `RequestConcurrencyException("concurrency.conflict", "The vacation balance was saved by someone else.")`.

**B2. Purga de la empresa y empleado no borrable (criterio 5).**
RED: en `PayrollTenantDataPurgerTests.SeedAsync`, guardar un saldo por la API (`PUT …/vacation-balance`, `If-Match: "0"`) — sin el
GREEN no compila la ruta, así que el RED se toma con `TenantDeletionCoverageTests.EveryTenantColumnIsPurgedPendingOrKept` en rojo
(«Declare these columns: payroll.vacation_balances.tenant_id») y con `ThePurgeLeavesNoPayrollRowOfTheTenantAndKeepsTheOtherOne`
fallando por `vacation_balances was not seeded` una vez exista la ruta (C2). En `EmployeeDeletionPayrollApiTests`,
`AnEmployeeWithAVacationBalanceCannotBeDeleted` (422 `hr.employee.not_deletable`).
GREEN: `new("payroll", "vacation_balances")` en `Tables` y `DELETE FROM payroll.vacation_balances WHERE tenant_id = {tenantId}` antes
de `company_settings`; en `PayrollEmployeeRecords`, `|| await dbContext.VacationBalances.AsNoTracking().AnyAsync(b => b.TenantId == tenantId && b.EmployeeId == employeeId, ct)`
y su mención en el resumen de `IPayrollEmployeeRecords`. Las dos pruebas de API de este paso corren después de C2 (orden de commits:
B2 queda con `TenantDeletionCoverageTests` en verde y las de API se cierran en C2).

**B3. Puertos hacia Hr y Tenancy.**
RED: en `PayrollHrDirectoryTests`: `FindEmployeeContractsListsEveryContractWithItsCompany` (contratado por Hr en la compañía A,
terminado y reincorporado en B: dos `HrEmploymentSpan` con su `CompanyId`, `ContractType`, `StartDate`, `EndedOn`),
`FindEmployeeContractsOfAnotherTenantIsNull`, `FindEmployeeContractsByMemberFindsTheLinkedEmployee` (ficha con `memberId` de un miembro
sembrado) y `FindEmployeeContractsByAnUnlinkedMemberIsNull`. En `PayrollMemberDirectoryAdapterTests`,
`FindMembershipIdOfTheSubjectIsItsMembership` y `FindMembershipIdOfAStrangerIsNull`. RED = no compila.
GREEN:
- `public sealed record HrEmploymentSpan(Guid CompanyId, string ContractType, DateOnly StartDate, DateOnly? EndedOn);`
  `public sealed record HrEmployeeContracts(Guid EmployeeId, IReadOnlyList<HrEmploymentSpan> Contracts);`
  `Task<HrEmployeeContracts?> FindEmployeeContractsAsync(Guid tenantId, Guid employeeId, CancellationToken ct);`
  `Task<HrEmployeeContracts?> FindEmployeeContractsByMemberAsync(Guid tenantId, Guid memberId, CancellationToken ct);` en `IPayrollHrDirectory`.
- `Task<Employee?> FindByMemberIdAsync(Guid tenantId, Guid memberId, CancellationToken ct);` en `IEmployeeRepository` (sin seguimiento,
  con contratos), implementado en `EmployeeRepository`.
- En `PayrollHrDirectory`: el primero con `employees.FindAsync`, el segundo con `FindByMemberIdAsync`; los dos mapean todos los
  contratos (`ContractType.ToString()`).
- `Task<Guid?> FindMembershipIdAsync(Guid tenantId, Guid subjectId, CancellationToken ct);` en `IPayrollMemberDirectory`; en
  `PayrollMemberDirectory`, la misma consulta de `FindDisplayNameAsync` devolviendo `membership.Id.Value`.
Al final del bloque: `PayrollPersistenceTests`, `PayrollHrDirectoryTests`, `PayrollMemberDirectoryAdapterTests` y
`TenantDeletionCoverageTests` completas.

### Bloque C — casos de uso, endpoints, evidencia y documentación

Escena común de `PayrollVacationBalanceApiTests` (`IClassFixture<PayrollApiFixture>`): `NewTenantAsync`, `SeedSetupAsync`, reloj del
fixture en `2026-12-13T15:00Z`; contratar con `HireBody(setup, startDate: …)`; vincular con un miembro sembrado por
`SeedMemberAsync(factory, "empleada@example.com", "Ana Pérez", "admin", tenantId: tenant.IdText)` y el `memberId` en el alta; el
cliente del empleado es `CreateClient(factory, <UserId del miembro>, tenant.IdText, ["payroll.request.own"])` y el de RRHH
`tenant.Client("payroll.request.manage")`. Sólo datos de seed.

**C1. `GET …/employees/{employeeId}/vacation-balance`.**
RED: `ReadingTheBalanceOfAnEmployeeWithoutInitialGivesTheContractAccrual` (alta 2025-06-13 → 200, `balances` con una entrada de la
compañía, `initialDays null`, `version 0`, `availableDays 22.5`, `calculatedOn "2026-12-13"`); compila y falla por 404 de ruta
(salida literal).
GREEN: DTOs (`VacationBalanceDtos.cs`), `VacationBalanceComposer`, `GetEmployeeVacationBalanceQuery(Guid TenantId, Guid EmployeeId) : IQuery<EmployeeVacationBalanceDto>`
y su handler; en `PayrollEndpoints`, `MapVacationBalance(group)` con
`group.MapGet("/employees/{employeeId:guid}/vacation-balance", …).RequireAuthorization(PayrollPermissions.RequestManage).Produces<EmployeeVacationBalanceDto>().ProducesProblem(403).ProducesProblem(404)`
y comentario del contrato; registros en `PayrollRegistration`. Casos que se suman uno a uno: `WithoutRequestManageIs403`,
`AnotherTenantIs403`, `AnUnknownEmployeeIs404EmployeeNotFound`, `AContractorHasNoBalances` (alta `contractType: "Contractor"` →
`balances` vacío).

**C2. `PUT …/employees/{employeeId}/vacation-balance` (criterio 1, parte de RRHH).**
RED: `HrSavesTheInitialBalanceAndTheEmployeeSeesTheSameAvailable` — alta 2020-01-15 vinculada; `PUT` con `If-Match: "0"` y
`{ companyId, initialDays: 10, asOfDate: "2026-06-13" }` → 200, entrada con `initialDays 10`, `asOfDate "2026-06-13"`,
`accruedDays 7.5`, `availableDays 17.5`, `version 1`; luego el cliente del empleado `GET …/my/requests` → la misma entrada con
`availableDays 17.5` (esta segunda mitad queda en rojo hasta C3). Evidencias: `PayrollVacationBalance_rrhh_guarda_saldo_inicial.json`
(el `PUT`) y `PayrollVacationBalance_empleado_ve_el_mismo_disponible.json` (el `GET` de C3).
GREEN: `UpdateVacationBalanceCommand(Guid TenantId, Guid EmployeeId, VacationBalanceRequest Request, string? IfMatch) : ICommand<EmployeeVacationBalanceDto>`
y su handler según § 2; ruta
`group.MapPut("/employees/{employeeId:guid}/vacation-balance", …).RequireAuthorization(PayrollPermissions.RequestManage).Accepts<VacationBalanceRequest>("application/json").Produces<EmployeeVacationBalanceDto>().ProducesProblem(403).ProducesProblem(404).ProducesProblem(412).ProducesProblem(422).ProducesProblem(428)`
con `IfMatchOf(httpContext)`. Casos uno a uno: `ASecondSaveWithTheLoadedVersionUpdatesIt` (`If-Match: "1"` → `version 2`, auditoría
`payroll.vacation_balance.updated` con campos `initialDays`, leída de `audit.entries` como las pruebas vecinas),
`AStaleIfMatchIs412` (otra vez `"0"`), `WithoutIfMatchIs428`, `AnInvalidBodyIs422WithEachField` (los casos de A4 por HTTP),
`ACompanyWithoutContractIs422OnCompanyId` (segunda compañía de `SeedSecondCompanyAsync`), `AFutureAsOfDateIs422OnAsOfDate`,
`AnAsOfDateBeforeTheContractIs422OnAsOfDate`, `WithoutRequestManageIs403`, `AnotherTenantIs403`. Aquí se cierran las dos pruebas de
API de B2 (`ThePurgeLeaves…` con el saldo sembrado y `AnEmployeeWithAVacationBalanceCannotBeDeleted`) y
`ACompanyWithBalancesCannotBeDeleted` (borrar la compañía por la API de Compañías → 422 `companies.company.in_use`).

**C3. `GET …/my/requests` (criterios 1, 2 y 4).**
RED: `OneYearAndAHalfWithoutInitialNorVacationsSees22_5` — alta 2025-06-13 vinculada, sin saldo ni vacaciones; el empleado
`GET …/my/requests` → 200, `employeeId` el suyo, una entrada con `availableDays 22.5`, `pendingDays 0`, `enjoyedThisYearDays 0`.
Evidencia `PayrollVacationBalance_anio_y_medio_22_5.json`. Compila y falla por 404 de ruta.
GREEN: `GetMyRequestsQuery(Guid TenantId) : IQuery<MyRequestsDto>` y su handler; ruta
`group.MapGet("/my/requests", …).RequireAuthorization(PayrollPermissions.RequestOwn).Produces<MyRequestsDto>().ProducesProblem(403).ProducesProblem(404)`;
`PayrollErrorCodes.RequestEmployeeNotLinked` y `PayrollNotFound.EmployeeNotLinked()`
(`new(PayrollErrorCodes.RequestEmployeeNotLinked, "The caller has no employee file linked in this tenant.")`). Casos uno a uno:
- `AVacationRegisteredInPayrollIsSubtracted` (criterio 3): misma alta con `restDays: ["Saturday", "Sunday"]`; registrar por la API de
  vacaciones (`QepBody("2026-12-14", "2026-12-18")`, con la preparación de períodos que usa `PayrollVacationsApiTests`) — su respuesta
  trae `businessDays 5` — y el `GET` muestra `availableDays 17.5` y `takenDays 5`. Evidencia
  `PayrollVacationBalance_vacaciones_descuentan.json` (el `GET` después de registrar).
- `ACompensatedVacationIsSubtracted`: `CompensatedBody("2026-12-14", 2.5m)` → `availableDays 20.0`.
- `TheEmployeeCannotReadAnotherEmployeesBalance` (criterio 4): dos fichas, la del empleado vinculada; su `GET …/my/requests` trae su
  `employeeId` y no el otro; su `GET …/employees/{otro}/vacation-balance` → 403 `authorization.denied`. Evidencia
  `PayrollVacationBalance_saldo_ajeno_403.json` (el 403).
- `WithoutALinkedFileIs404EmployeeNotLinked`: miembro sembrado sin ficha → 404 `payroll.request.employee_not_linked`.
- `AStrangerToTheTenantIs404EmployeeNotLinked`: `SubjectId` sin membresía en el tenant → el mismo 404.
- `WithoutRequestOwnIs403` y `WithPayrollOffIs403ModuleNotEnabled` (tenant con `hr` y sin `payroll`).
- `ASecondCompanyAfterReincorporationIsItsOwnEntry`: alta en A desde 2024-01-01, terminar el 2025-06-12 y reincorporar en B el
  2025-06-13 por las rutas de Hr que usa `EmployeeContractApiTests` → dos entradas; la de B con `availableDays 22.5`.
La segunda mitad de `HrSavesTheInitialBalanceAndTheEmployeeSeesTheSameAvailable` pasa aquí.

**C4. Documentación.**
`docs/glosario.md`, en orden alfabético (después de «Recoger en tienda»): `**Saldo de vacaciones** (`VacationBalance`):` /
`Días hábiles que un **Empleado** tiene disponibles.`. `README.md`: sección «Nómina: saldo de vacaciones» con las tres rutas, permisos,
cuerpo del `PUT`, campos del DTO, la regla de cálculo en cinco líneas y la tabla de códigos (`payroll.request.employee_not_linked`
404, `payroll.employee.not_found` 404, `validation.failed` 422, `payroll.company.inactive` 422, `concurrency.conflict` 412, `precondition.if_match_required` 428).
Reglas: la línea de FK de `tenancy-y-servicios.md` y la de `sql-entre-modulos.md` suman `payroll.vacation_balances`.

Evidencia (cinco archivos, cada uno con `ApiEvidence.WriteAsync(nombre, response.RequestMessage!, cuerpo, response)`, contrato
`{ prueba, peticion, respuesta }` de `docs/evidencia.md`, en `TestResults/evidencia`, sólo datos de seed):

| Archivo | Prueba que lo deja |
|---|---|
| `PayrollVacationBalance_rrhh_guarda_saldo_inicial.json` | `PayrollVacationBalanceApiTests.HrSavesTheInitialBalanceAndTheEmployeeSeesTheSameAvailable` (el `PUT`) |
| `PayrollVacationBalance_empleado_ve_el_mismo_disponible.json` | la misma prueba (el `GET …/my/requests`) |
| `PayrollVacationBalance_anio_y_medio_22_5.json` | `PayrollVacationBalanceApiTests.OneYearAndAHalfWithoutInitialNorVacationsSees22_5` |
| `PayrollVacationBalance_vacaciones_descuentan.json` | `PayrollVacationBalanceApiTests.AVacationRegisteredInPayrollIsSubtracted` |
| `PayrollVacationBalance_saldo_ajeno_403.json` | `PayrollVacationBalanceApiTests.TheEmployeeCannotReadAnotherEmployeesBalance` |

Cobertura de criterios: 1 → C2 (`HrSavesTheInitialBalance…`) y C3; 2 → A1 (`OneYearAndAHalf…Is22_5`) y C3 (`…Sees22_5`); 3 → A1
(`EnjoyedAndCompensated…`, `AFutureRegistered…`) y C3 (`AVacationRegistered…`, `ACompensated…`); 4 → A3 y C3
(`TheEmployeeCannotRead…`); 5 → B2 (`TenantDeletionCoverageTests`, `ThePurgeLeavesNoPayrollRow…` con saldo sembrado).

## 7. Atajos prohibidos

- Un saldo único por empleado sumando compañías, o un `PUT` sin `companyId`.
- Calcular con días reales o «redondear» para que dé 22,5: la convención es 30E/360 y el criterio sale de ella.
- Guardar el disponible en la tabla o cachearlo.
- Leer `hr.employees` o `tenancy.memberships` con SQL crudo desde Payroll, o referenciar `Modules.Hr.*` desde `Modules.Payroll.*`.
- Recibir `employeeId` en `/my/requests` o resolver la ficha por algo distinto de la membresía de quien llama.
- Saltarse `PayrollAuthorization` en el handler porque la ruta ya exige el permiso.
- Armar el 412, el 422 o el 428 a mano en el handler en vez de `PayrollSupport.EnsureVersion`, `ValidationException` y `PayrollIfMatch`.
- Atrapar el `23505` del índice sin discriminar por nombre.
- Escribir la FK, el CK o el índice sólo en el código y no en la migración, o generar la migración a mano en vez de `dotnet ef`.
- Un `Up` que borre o reescriba datos.
- Dejar la tabla fuera del purgador o de `PayrollEmployeeRecords`.
- Inventar `requests: []` o la entidad de solicitudes de la rebanada 3.
- Pruebas tautológicas del calculador (el esperado calculado con la misma fórmula): los esperados son literales resueltos a mano.
- Sembrar las vacaciones del criterio 3 con `SaveVacationRowAsync` en vez de registrarlas por la API de nómina.
- Probar sólo el status HTTP: cada caso feliz afirma los campos del saldo.
- Evidencia tomada a mano (un `curl` o una captura del agente).
- Datos reales en un `.json`: sólo datos de seed.
- Editar `.cs` con `Set-Content`/`Out-File`, o tocar `docs/estado.md` en la rama.

## 8. Lo que queda al criterio del implementador

- Textos de comentarios, `<summary>` y mensajes de validación (en español, tuteando), y el mensaje en inglés de las excepciones.
- Nombres de los helpers privados de las pruebas y cómo arman las escenas, siempre con datos de seed y sin duplicar helpers que ya
  estén en `PayrollApiSeeds`/`PayrollApiHarness` (si una escena de Hr hace falta en dos clases, se extrae ahí).
- Si `VacationBalanceComposer` carga las vacaciones por compañía o todas las del empleado de una vez (agregando un método al repositorio),
  mientras el resultado sea el mismo y toda lectura vaya acotada al tenant.
- El orden de los `using` y la ubicación de las líneas nuevas dentro de cada bloque de registro, respetando el orden de los vecinos.

### Decisiones abiertas del owner (no bloquean: el spec sigue con el valor por defecto)

1. **Qué tipos de contrato causan vacaciones.** Por defecto, sólo `Employee`, el único que la nómina liquida hoy
   (`PayrollEligibility`). `Contractor` no tiene vacaciones por ley; `PartTime`, aprendices, practicantes y estudiantes quedan en 0
   hasta que el owner diga otra cosa. Cambiarlo es una línea en el calculador y un caso de prueba.
2. **Saldo inicial negativo** (vacaciones anticipadas antes de usar QEP). Por defecto no se acepta (`initialDays >= 0`); el disponible
   calculado sí puede salir negativo.
