# El empleado pide y cancela vacaciones

Tarjeta: <https://trello.com/c/IdPotLyT> · Rama: `feature/payroll-leave-requests` · Clase: compleja · Fecha: 2026-12-14

Pedido literal (tarjeta): «El empleado pide sus vacaciones disfrutadas y cancela lo pendiente; nada entra a nómina hasta que se
apruebe».

Contrato aprobado por el owner (2026-12-13):

- Rutas bajo `/api/v1/tenants/{tenantId}/payroll`, permiso `payroll.request.own`: `GET|POST /my/requests`,
  `POST /my/requests/preview`, `POST /my/requests/{id}/cancel` (con `If-Match`).
- Campos: `type` = `Vacation`, `status` (`Pending`, `Approved`, `Rejected`, `Cancelled`, `Annulled`), `companyId`, `startDate`,
  `endDate`, `notes` (nulo = sin nota), `rejectionReason` (nulo salvo rechazada), `version`. El preview entrega días hábiles y fecha
  de regreso.
- Errores: 404 `payroll.request.employee_not_linked`, 404 `payroll.request.not_found`, los `payroll.vacation.*` que apliquen a las
  fechas, 422 `validation.failed`, 412.
- La solicitud vive en Payroll; el empleado del usuario se pregunta a RRHH por `IPayrollHrDirectory`, sin referencia directa.

Comentario del owner en la tarjeta: «Datos que la pantalla del mock-up necesita (mesas 2, 3): por fila, tipo, fechas, días (hábiles
en vacaciones), estado, motivo de rechazo y si tiene soporte; en el preview, días hábiles, fecha de regreso y días disponibles para
el aviso».

## 1. Qué y por qué

Criterios de aceptación (copiados de la tarjeta):

1. La solicitud queda Pending y no crea vacaciones en nómina.
2. Pedir más días que el saldo se acepta y queda marcado para quien aprueba.
3. El empleado solo ve y cancela las suyas; una ajena responde 404 payroll.request.not_found.
4. Cancelar una que no está pendiente se rechaza.
5. Con contrato en dos compañías, companyId es obligatorio.
6. La eliminación de una empresa borra las solicitudes.

Fuera de esta rebanada: aprobar (4), incapacidades y licencias (5), compensadas (6), avisos (7). Habilita:
<https://trello.com/c/qyBGBs8q>.

Prototipo: https://claude.ai/artifact/9aLugfXb6u3tkA2YrKqRcq, mesas `2-mis-solicitudes`, `3-pedir-vacaciones`.

Necesidad: https://trello.com/c/ITycnRyH. Rebanada 3 de 7.

Evidencia: API

## 2. Diseño

### Términos

| Término | En código | Nota |
|---|---|---|
| **Solicitud** | `LeaveRequest` | Petición de un Empleado de vacaciones, licencia o reporte de incapacidad, que se aprueba o rechaza. (nuevo en `docs/glosario.md`). En esta rebanada sólo existe el tipo `Vacation`. |
| **Saldo de vacaciones** | `VacationBalance` | Ya está en el glosario. Su `pendingDays` se llena aquí con las solicitudes `Pending`. |
| **Empleado** | `Employee` (Hr) / `employeeId` en Payroll | Ya está en el glosario. |
| **Compañía** | `Company` / `companyId` | El empleador del contrato. Ya está en el glosario. |
| **Empresa** | `Tenant` | Lo que borra el criterio 6 («eliminación de una empresa» = eliminar el tenant, spec 2026-12-08). |

### Lo verificado en el código (develop `eed09af07`)

- **Quién llama.** `GetMyRequestsHandler` ya resuelve la ficha: `IPayrollMemberDirectory.FindMembershipIdAsync(tenantId, SubjectId)`
  y `IPayrollHrDirectory.FindEmployeeContractsByMemberAsync`; cualquiera de los dos nulo es 404 `payroll.request.employee_not_linked`
  (`PayrollNotFound.EmployeeNotLinked()`). `HrEmployeeContracts` trae todos los contratos (`HrEmploymentSpan(CompanyId,
  ContractType, StartDate, EndedOn)`).
- **Dos compañías.** Hr sólo permite un contrato activo a la vez (`Employee.ActiveContract`); «dos compañías» es sucesivo: uno
  terminado en A y el vigente en B (`PayrollVacationBalanceApiTests.ASecondCompanyAfterReincorporationIsItsOwnEntry`). El saldo es
  por compañía (`VacationBalanceComposer`, compañías de los contratos `Employee` ∪ las de saldos guardados).
- **Reglas de fechas de vacaciones.** `VacationRules.CheckAsync(tenantId, companyId, employeeId, origin, start, end, ct, kind)`
  revisa, en orden: compañía existe y activa (`payroll.company.inactive`), empleado en la compañía, contrato vigente el primer día que
  cubre el último (`payroll.vacation.outside_contract`), primera quincena (`payroll.vacation.before_first_period`), y con `Qep`: el
  primer día es hábil (`payroll.vacation.starts_on_rest_day`) y el empleado es liquidable en la quincena que paga
  (`payroll.employee.not_liquidable`, que resuelve los valores legales de esa quincena). Devuelve `VacationFacts` con
  `ComputedBusinessDays` y `ReturnDate`. `PreviewVacationHandler` la usa sin escribir.
- **Solapamiento.** `VacationWrites.EnsureNoOverlap(vacations, absences, ignored, start, end, kind)` responde 409
  `payroll.vacation.overlap` contra vacaciones disfrutadas y ausencias de la compañía; la base lo respalda con `EX_vacations_no_overlap`
  (EXCLUDE gist, `btree_gist`), que `PayrollUnitOfWork` traduce por nombre (`UniqueViolation.IsExclusion`).
- **Forma de las fechas.** `VacationDates.Validate` (campos `StartDate`, `EndDate`, máximo 366 días); `ApiExceptionHandler` pasa las
  claves de `errors` a camelCase (`ErrorKeyCasing.ToCamelCasePath`).
- **Notas.** `Absence` guarda `Notes` en `varchar(500)` y las normaliza (`NormalizeNotes`: recorta, vacío es nulo).
- **Respuesta de un `POST` de nómina.** Las altas responden `201 Created` con la colección entera (`MapVacations`: `Results.Created(…,
  list)`).
- **`If-Match`.** `PayrollIfMatch.Require` (428 `precondition.if_match_required` sin encabezado o con versión ≤ 0) y
  `PayrollSupport.EnsureVersion` (412 `concurrency.conflict`); la versión viaja en el cuerpo.
- **Estado inválido.** `PayrollDomainException` sale 422 salvo los códigos de `PayrollErrorCodes.Conflicts` (409); el precedente de
  transición inválida es 422 (`payroll.period.invalid_transition`).
- **Eliminar la empresa:** `PayrollTenantDataPurger` declara sus tablas; `TenantDeletionCoverageTests.EveryTenantColumnIsPurgedPendingOrKept`
  falla con una tabla nueva con `tenant_id` sin purgador.
- **Borrar compañía / empleado:** tablas de nómina con FK RESTRICT a `companies.companies` (las frena PostgreSQL, `companies.md`);
  `PayrollEmployeeRecords` mira las tablas con `employee_id` sin FK para que Hr no borre un empleado con filas de nómina.
- **Reloj:** `ITenantClock.GetAsync(tenantId).Today`.

### Modelo

`LeaveRequest` (Payroll.Domain), agregado propio con versión:

| Propiedad | Tipo | Nota |
|---|---|---|
| `Id` | `LeaveRequestId` | id fuerte, como `VacationBalanceId` |
| `TenantId`, `CompanyId`, `EmployeeId` | `Guid` | `CompanyId` con FK a `companies.companies` (R-19); `EmployeeId` sin FK (se cruza con Hr por puerto) |
| `Type` | `LeaveRequestType` | enum con un solo miembro hoy: `Vacation`. La rebanada 5 suma los demás tipos de la necesidad |
| `Status` | `LeaveRequestStatus` | `Pending`, `Approved`, `Rejected`, `Cancelled`, `Annulled` (los cinco del contrato; aquí sólo se usan `Pending` y `Cancelled`) |
| `StartDate`, `EndDate` | `DateOnly` | `EndDate >= StartDate` |
| `Days` | `int` | días hábiles en `Vacation`, calculados al pedir y guardados (como `Vacation.BusinessDays`: no se recalculan); `>= 1` |
| `Notes` | `string?` | hasta 500, normalizada (recorta, vacío = nulo) |
| `RejectionReason` | `string?` | siempre nulo aquí; la rebanada 4 lo llena al rechazar |
| `ExceedsBalance` | `bool` | la marca del criterio 2, fijada al pedir |
| `Version`, `CreatedAt`, `UpdatedAt` | | `Version` es token de concurrencia; empieza en 1 |

- `public static LeaveRequest CreateVacation(LeaveRequestId id, Guid tenantId, Guid companyId, Guid employeeId, DateOnly startDate, DateOnly endDate, int days, string? notes, bool exceedsBalance, DateTimeOffset now)`:
  queda `Pending`, `Version 1`, `RejectionReason null`. Lanza `ArgumentException` si `endDate < startDate`, `days < 1` o la nota
  normalizada pasa de `MaxNotesLength = 500`.
- `public void Cancel(DateTimeOffset now)`: sólo desde `Pending`; si no, `PayrollDomainException(PayrollErrorCodes.RequestNotPending, …)`
  (422). Pasa a `Cancelled`, sube `Version`, actualiza `UpdatedAt`.
- `public bool Overlaps(DateOnly start, DateOnly end) => Status == LeaveRequestStatus.Pending && StartDate <= end && EndDate >= start;`

Los campos de rebanadas siguientes (`compensatedDays`, `isExtension`, `fileId`) no se adelantan: entran como columnas nuevas
anulables, sin deshacer nada de aquí.

### Reglas de la solicitud de vacaciones (`LeaveRequestRules`, Payroll.Application)

En este orden, compartido por el preview y el alta:

1. **Compañía** — `public static Guid ResolveCompany(HrEmployeeContracts employee, Guid? companyId)`, pura. Candidatas = compañías
   distintas de los contratos `ContractType == "Employee"` del empleado (las mismas que causan saldo).
   - sin candidatas → `ValidationException` `companyId` «No tienes un contrato que cause vacaciones.»;
   - `companyId` nulo y una candidata → esa;
   - `companyId` nulo y dos o más → `companyId` «Tienes contrato con más de una compañía: elige una.» (criterio 5);
   - `companyId` que no es candidata → `companyId` «No tienes contrato con esa compañía.».
2. **No antes de hoy** — `startDate < today` → `ValidationException` `startDate` «Las vacaciones no pueden empezar antes de hoy.». Una
   solicitud es una petición previa; registrar unas vacaciones pasadas sigue siendo de RRHH por las rutas de vacaciones.
3. **Fechas como unas vacaciones `Qep` disfrutadas** — `VacationRules.CheckRequestAsync` (nuevo, abajo): compañía activa (422
   `payroll.company.inactive`), contrato vigente que cubre el rango (422 `payroll.vacation.outside_contract`), primera quincena (422
   `payroll.vacation.before_first_period`), primer día hábil (422 `payroll.vacation.starts_on_rest_day`). Da `Days` y `ReturnDate`.
4. **Sólo en el alta, solapamiento** (409 `payroll.vacation.overlap`): `VacationWrites.EnsureNoOverlap` contra las vacaciones y ausencias
   de esa compañía (con `VacationKind.Enjoyed`) y, con el mismo código, contra las solicitudes `Pending` del empleado en esa compañía
   («Ya tienes una solicitud pendiente que se cruza con esas fechas.»). El preview no lo revisa, igual que `PreviewVacationHandler`.
5. **La marca** — `public static bool ExceedsBalance(decimal availableDays, decimal pendingDays, int days) => days > availableDays - pendingDays;`
   con el `VacationBalanceDto` de esa compañía (los pendientes son los de las **otras** solicitudes: en el alta se calcula antes de
   agregar la nueva). Exceder no frena: se guarda en `ExceedsBalance` y se responde (criterio 2).

`public async Task<LeaveRequestFacts> CheckVacationAsync(Guid tenantId, HrEmployeeContracts employee, Guid? companyId, DateOnly start, DateOnly end, DateOnly today, CancellationToken cancellationToken)`
hace 1 a 3 y devuelve `public sealed record LeaveRequestFacts(Guid CompanyId, int BusinessDays, DateOnly ReturnDate);`.

**`VacationRules.CheckRequestAsync`** (refactor sin cambio de comportamiento): el cuerpo actual de `CheckAsync` hasta el cálculo de
`VacationFacts` pasa a un privado `CheckDatesAsync(tenantId, companyId, employeeId, origin, start, end, kind, checkLiquidable, ct)`;
`CheckAsync` lo llama igual que hoy (con `EnsureLiquidableAsync` para `Qep`) y
`public Task<VacationFacts> CheckRequestAsync(Guid tenantId, Guid companyId, Guid employeeId, DateOnly start, DateOnly end, CancellationToken cancellationToken)`
lo llama con `Qep`, `Enjoyed` y sin liquidabilidad. Motivo: la liquidabilidad depende de la quincena que paga y de sus valores legales
(una solicitud de enero pedida en diciembre respondería `payroll.legal_parameter.missing` sin culpa del empleado); la aprobación
(rebanada 4) registra las vacaciones por `CheckAsync` completo y ahí responde.

### Contrato HTTP

Todas bajo `/api/v1/tenants/{tenantId}/payroll`, con `payroll.request.own` (ruta y handler, `PayrollAuthorization.EnsureAsync`) y
el módulo `payroll` activo. Ninguna recibe `employeeId`: la ficha sale de la membresía de quien llama.

```jsonc
// GET /my/requests → 200 (aditivo sobre la rebanada 2: se suma "requests" y pendingDays deja de ser siempre 0)
{ "employeeId": "…", "balances": [ VacationBalanceDto ], "requests": [ LeaveRequestDto ] }

// LeaveRequestDto (las del empleado, todas sus compañías, por startDate desc y luego createdAt desc; sin paginar)
{ "id": "…", "type": "Vacation", "status": "Pending", "companyId": "…", "companyName": "…",
  "startDate": "2026-12-14", "endDate": "2026-12-18", "days": 5, "notes": "Viaje familiar" | null,
  "rejectionReason": null, "hasAttachment": false, "exceedsBalance": false,
  "createdAt": "2026-12-13T15:00:00+00:00", "version": 1, "can": { "cancel": true } }

// POST /my/requests  — cuerpo
{ "type": "Vacation", "companyId": "…" | null, "startDate": "2026-12-14", "endDate": "2026-12-18", "notes": "…" | null }
// → 201 Created, Location /api/v1/tenants/{tenantId}/payroll/my/requests, cuerpo = MyRequestsDto entero

// POST /my/requests/preview — cuerpo
{ "type": "Vacation", "companyId": "…" | null, "startDate": "2026-12-14", "endDate": "2026-12-18" }
// → 200
{ "companyId": "…", "businessDays": 5, "returnDate": "2026-12-21",
  "availableDays": 22.50, "pendingDays": 0.00, "exceedsBalance": false }

// POST /my/requests/{requestId}/cancel — sin cuerpo, If-Match: "<version>"
// → 200, cuerpo = MyRequestsDto entero (la solicitud queda "Cancelled", version + 1, can.cancel = false)
```

Notas BFF (van en los DTO):

- `days` son días hábiles en `Vacation` («días (hábiles en vacaciones)» del owner); la pantalla no cuenta.
- `companyName` evita que la fila de una persona con dos compañías busque el nombre en `balances`.
- `hasAttachment` es siempre `false` hasta que la rebanada 5 traiga el soporte (`fileId`); viaja ya porque la mesa 2 dibuja la
  columna «soporte».
- `exceedsBalance` es la marca del criterio 2, fijada al pedir; la ve el empleado y la verá la bandeja de aprobación.
- `can.cancel` (= `status == Pending`) para que la pantalla no ofrezca lo que el backend rechaza (`VacationCanDto`).
- El preview trae `availableDays` y `pendingDays` de esa compañía y `exceedsBalance` para el aviso «pides más días de los que tienes»,
  y `companyId` resuelto para que el formulario sepa cuál quedó cuando no se envió.
- El `POST` y el `cancel` responden `MyRequestsDto` entero: la pantalla repinta saldo (con `pendingDays` nuevo) y lista con una sola
  respuesta (colección que se edita vuelve entera).

Validación de forma (422 `validation.failed`, mapa `errors`; FluentValidation, mensajes en español tuteando):

- `LeaveRequestCreateRequestValidator`: `type` requerido y nombre exacto de `LeaveRequestType` (`EnumNames.TryParse`) →
  `type` «Elige un tipo válido (Vacation).»; `startDate`/`endDate` con `VacationDates.Validate`; `notes` de más de 500 caracteres →
  `notes`.
- `LeaveRequestPreviewRequestValidator`: lo mismo sin `notes`.

Códigos:

| Código | Estado | Cuándo |
|---|---|---|
| `payroll.request.employee_not_linked` | 404 | quien llama no tiene membresía o ficha vinculada (las cuatro rutas) |
| `payroll.request.not_found` | 404 | `cancel` de un id inexistente, de otro tenant o de otro empleado (criterio 3) |
| `payroll.request.not_pending` | 422 | `cancel` de una solicitud que no está `Pending` (criterio 4) — **nuevo** |
| `payroll.vacation.starts_on_rest_day` | 422 | el primer día es de descanso o festivo del empleado |
| `payroll.vacation.outside_contract` | 422 | el rango no cabe en el contrato vigente el primer día (p. ej. la compañía del contrato terminado) |
| `payroll.vacation.before_first_period` | 422 | empieza antes de la primera quincena de la compañía en QEP |
| `payroll.vacation.overlap` | 409 | se cruza con vacaciones o ausencias registradas, o con otra solicitud `Pending` (sólo `POST`) |
| `payroll.company.inactive` | 422 | la compañía resuelta está inactiva |
| `validation.failed` | 422 | forma del cuerpo; `companyId` (sin contrato, falta con dos compañías, no es suya); `startDate` antes de hoy |
| `concurrency.conflict` | 412 | `cancel` con una `version` que ya no es la guardada |
| `precondition.if_match_required` | 428 | `cancel` sin `If-Match` válido |
| `authorization.denied` / `tenancy.module_not_enabled` | 403 | sin el permiso, otro tenant, o `payroll` apagado |

Auditoría por outbox (`IPayrollAuditPublisher`, `PayrollSupport.PublishAudit`, sólo nombres de campo): `payroll.leave_request.created`
(campos `type`, `companyId`, `startDate`, `endDate`, `notes`) y `payroll.leave_request.cancelled` (campo `status`), recurso
`leave_request`, id = id de la solicitud.

### Base de datos: `payroll.leave_requests` (migración `AddLeaveRequests`)

| Columna | Tipo |
|---|---|
| `id` | `uuid` PK |
| `tenant_id`, `company_id`, `employee_id` | `uuid` not null |
| `type` | `varchar(32)` not null |
| `status` | `varchar(32)` not null |
| `start_date`, `end_date` | `date` not null |
| `days` | `integer` not null |
| `notes` | `varchar(500)` null |
| `rejection_reason` | `varchar(500)` null |
| `exceeds_balance` | `boolean` not null |
| `version` | `bigint` not null (token de concurrencia) |
| `created_at`, `updated_at` | `timestamp with time zone` not null |

- CK `CK_leave_requests_type` (`In<LeaveRequestType>`), `CK_leave_requests_status` (`In<LeaveRequestStatus>`),
  `CK_leave_requests_dates` (`end_date >= start_date`), `CK_leave_requests_days` (`days >= 1`),
  `CK_leave_requests_rejection_reason` (`rejection_reason IS NULL OR status = 'Rejected'`).
- Índice `IX_leave_requests_tenant_employee_start (tenant_id, employee_id, start_date)` (lista de Mis solicitudes).
- FK `FK_leave_requests_companies_company_id` → `companies.companies(id)` RESTRICT, a mano (R-19, como `AddVacationBalances`).
- `EX_leave_requests_no_overlap`, a mano como `AddVacationKind`:
  `EXCLUDE USING gist (tenant_id WITH =, company_id WITH =, employee_id WITH =, daterange(start_date, end_date, '[]') WITH &&) WHERE (status = 'Pending')`.
  Respalda el chequeo del paso 4 ante dos `POST` a la vez; `btree_gist` ya existe (`AddVacations`).
- El `Up` sólo crea (tabla, CK, índice, FK, EXCLUDE): no borra ni reescribe datos. El `Down` hace `DropTable`.

### Piezas, capa y patrón

| Pieza | Módulo / capa | Patrón del repo |
|---|---|---|
| `LeaveRequest`, `LeaveRequestId`, `LeaveRequestType`, `LeaveRequestStatus` | Payroll.Domain | Entidad con versión (`VacationBalance`, `Absence` para notas) |
| `PayrollErrorCodes.RequestNotFound`, `RequestNotPending`; `PayrollNotFound.Request(Guid)` | Payroll.Domain / Application | Códigos centralizados; 404 por `ResourceNotFoundException`, 422 por `PayrollDomainException` |
| `ILeaveRequestRepository` / `LeaveRequestRepository` | Payroll.Application (puerto) / Infrastructure | Repositorio + unit of work (`IVacationBalanceRepository`) |
| Configuración EF, migración, FK y EXCLUDE a mano | Payroll.Infrastructure | R-19, `AddVacationBalances`, `AddVacationKind` |
| 409 por `EX_leave_requests_no_overlap` | `PayrollUnitOfWork` | Traducción por nombre en Infrastructure (`VacationOverlapConstraint`) |
| `PayrollLinkedEmployees.RequireAsync(tenantId, subjectId, ct)` | Payroll.Application | Extraído de `GetMyRequestsHandler` (helper como `PayrollEmployees`) |
| `VacationRules.CheckRequestAsync` | Payroll.Application | Refactor de la regla existente, sin duplicarla |
| `LeaveRequestRules` | Payroll.Application | Reglas compartidas por preview y alta (`VacationRules`) |
| DTOs y solicitudes (`LeaveRequestDtos.cs`), `MyRequestsDto` con `Requests` | Payroll.Application | DTO BFF con la nota del motivo |
| `LeaveRequestCreateRequestValidator`, `LeaveRequestPreviewRequestValidator` | Payroll.Application | `VacationValidators.cs` |
| `VacationBalanceComposer` llena `PendingDays` | Payroll.Application | Composer existente |
| `MyRequestsComposer` (saldo + solicitudes) | Payroll.Application | Composer compartido por lectura y escrituras (`VacationComposer`) |
| `CreateLeaveRequestCommand/Handler`, `PreviewLeaveRequestQuery/Handler`, `CancelLeaveRequestCommand/Handler` | Payroll.Application | `SaveVacation.cs`, `PreviewVacation.cs`, `DeleteVacation.cs` |
| `PayrollAuditActions.LeaveRequestCreated/Cancelled`, `Resources.LeaveRequest` | Payroll.Application | Auditoría por outbox |
| Rutas `POST /my/requests`, `/preview`, `/{requestId:guid}/cancel` | Payroll.Api `PayrollEndpoints`, en `MapVacationBalance` junto a `GET /my/requests` | `MapVacations` |
| `payroll.leave_requests` en el purgador y en `PayrollEmployeeRecords` | Payroll.Infrastructure | Purgador por módulo (spec 2026-12-10); A-5 |
| Registros | Bootstrapper `PayrollRegistration`, `PayrollInfrastructureExtensions` | Registro a mano por handler |

Sin permiso nuevo (`payroll.request.own` ya existe y va al rol «Empleado»), sin cambios en Hr ni en Tenancy, sin SQL crudo entre
módulos: `PayrollLayerTests` no cambia.

### Comportamiento de los casos de uso

- **`GetMyRequestsHandler`** (existente): `EnsureAsync(RequestOwn)` → `PayrollLinkedEmployees.RequireAsync` (404) →
  `MyRequestsComposer.ComposeAsync(tenantId, employee, today, ct)`.
- **`MyRequestsComposer.ComposeAsync`**: `balances = VacationBalanceComposer.ComposeAsync(…)`; `requests = ILeaveRequestRepository.ListByEmployeeAsync(tenantId, employeeId)`
  ordenadas por `StartDate` desc y `CreatedAt` desc; el nombre de compañía sale de `balances` y, si faltara, de
  `PayrollCompanies.RequireAsync`.
- **`VacationBalanceComposer`**: recibe `ILeaveRequestRepository`; `PendingDays` = Σ `Days` de las solicitudes `Pending` de esa compañía.
  No se resta de `AvailableDays` (contrato de la rebanada 2). Afecta igual al `GET` por empleado de RRHH.
- **`PreviewLeaveRequestHandler`**: `EnsureAsync(RequestOwn)` → validador → empleado vinculado (404) → `today` →
  `rules.CheckVacationAsync` → saldo de la compañía resuelta (`VacationBalanceComposer`) → `LeaveRequestPreviewDto(companyId,
  facts.BusinessDays, facts.ReturnDate, balance.AvailableDays, balance.PendingDays, ExceedsBalance(…))`. No escribe.
- **`CreateLeaveRequestHandler`**: `EnsureAsync(RequestOwn)` → validador → empleado vinculado (404) → `today` →
  `rules.CheckVacationAsync` → solapamiento (paso 4, 409) → saldo de la compañía → `LeaveRequest.CreateVacation(…, exceedsBalance)` →
  `Add` → auditoría `created` → `SaveChangesAsync` → `MyRequestsComposer`. No toca `IVacationRepository`: nada entra a nómina
  (criterio 1).
- **`CancelLeaveRequestHandler`**: `EnsureAsync(RequestOwn)` → `PayrollIfMatch.Require` (428) → empleado vinculado (404
  `employee_not_linked`) → `requests.FindAsync(tenantId, id)`; nulo o `EmployeeId` distinto del de quien llama → 404
  `payroll.request.not_found` (criterio 3, no confirma que exista) → `EnsureVersion` (412) → `Cancel` (422 `not_pending`, criterio 4)
  → auditoría `cancelled` → `SaveChangesAsync` → `MyRequestsComposer`.

### Alternativas descartadas

- **Camino corto: guardar la solicitud como una `Vacation` con un estado nuevo.** Metería solicitudes en la tabla que lee el motor de
  liquidación, el saldo y los bloqueos de quincena, y rompería el criterio 1; además las rebanadas 5 y 6 traen tipos que no son
  vacaciones.
- **Reusar `VacationRules.CheckAsync` tal cual.** Exige liquidabilidad y valores legales de la quincena que paga, que pueden no
  existir aún para una solicitud a futuro; se extrae `CheckRequestAsync` sin duplicar la regla.
- **Copiar las comprobaciones de fechas en `LeaveRequestRules`.** Dos copias de la misma regla divergen; la aprobación debe aplicar
  la misma.
- **Calcular `exceedsBalance` sólo al leer.** El criterio 2 dice que «queda marcado»: se fija al pedir; la bandeja de la rebanada 4
  puede mostrar además el saldo vivo.
- **Restar los pendientes del disponible.** Cambia el contrato ya publicado de la rebanada 2; los pendientes cuentan sólo para la marca.
- **Un `companyId` siempre obligatorio.** El criterio lo exige sólo con dos compañías; con una, el formulario no tendría qué elegir.
- **Paginar `requests`.** Son las de una sola persona (pocas al año); paginar obligaría a la pantalla a otra consulta para el saldo.
- **Código 409 para «no está pendiente».** El precedente de transición inválida en Payroll es 422 (`payroll.period.invalid_transition`).
- **Que el preview revise solapamiento.** `PreviewVacationHandler` no lo hace; se mantiene el mismo criterio y el alta responde el 409.
- **Leer `hr.employees` o `tenancy.memberships` con SQL crudo.** Ya hay puertos con adaptador en Bootstrapper.
- **Adelantar `compensatedDays`, `isExtension` o `fileId`.** Inventa la forma de rebanadas siguientes; entran como columnas anulables.

### Desviaciones del contrato aprobado (se registran en el comentario de cierre)

1. **Código nuevo** 422 `payroll.request.not_pending` (criterio 4 necesita un código y el contrato no lo nombra).
2. **Campos aditivos:** en la fila `days`, `companyName`, `hasAttachment` (siempre `false` hasta la rebanada 5), `exceedsBalance`,
   `createdAt` y `can.cancel` (todos del comentario del owner o BFF); en el preview `companyId`, `availableDays`, `pendingDays` y
   `exceedsBalance`.
3. **Códigos existentes no listados:** 409 `payroll.vacation.overlap` (es de la familia `payroll.vacation.*`), 422
   `payroll.company.inactive`, 428 `precondition.if_match_required`, 403 `authorization.denied` / `tenancy.module_not_enabled`.
4. **Forma:** `POST /my/requests` y `cancel` responden `MyRequestsDto` entero (201 y 200); `GET /my/requests` suma `requests` y
   `pendingDays` deja de ser 0 (también en el `GET` por empleado de RRHH).
5. **Reglas tomadas en el spec:** `startDate` no puede ser anterior a hoy; la liquidabilidad no se revisa al pedir (la revisa la
   aprobación); los pendientes no restan del disponible, sólo cuentan para la marca.
6. **Efectos en otros flujos:** un empleado con solicitudes ya no se puede borrar (422 `hr.employee.not_deletable`) y una compañía con
   solicitudes tampoco (422 `companies.company.in_use`, por la FK).

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
|---|---|
| Entidad `LeaveRequest` con versión y notas | `src/Modules/Payroll/Modules.Payroll.Domain/VacationBalance.cs`, `src/Modules/Payroll/Modules.Payroll.Domain/Absence.cs` (`NormalizeNotes`) |
| `LeaveRequestId` | `src/Modules/Payroll/Modules.Payroll.Domain/VacationBalanceId.cs` |
| Enums guardados como texto con CK | `PayrollDbContext.ConfigureAbsence` (`In<AbsenceType>`) |
| Pruebas de la entidad | `tests/Modules/Payroll/Modules.Payroll.UnitTests/VacationBalanceTests.cs`, `AbsenceTests.cs` |
| Validadores y sus pruebas | `src/Modules/Payroll/Modules.Payroll.Application/VacationValidators.cs`, `tests/Modules/Payroll/Modules.Payroll.UnitTests/VacationValidatorsTests.cs` |
| Reglas compartidas preview/alta | `src/Modules/Payroll/Modules.Payroll.Application/VacationRules.cs` |
| Error de campo con datos | `src/Modules/Payroll/Modules.Payroll.Application/UpdateVacationBalance.cs` (`ValidationFailure("companyId", …)`) |
| Repositorio | `src/Modules/Payroll/Modules.Payroll.Application/IVacationBalanceRepository.cs`, `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/VacationBalanceRepository.cs` |
| Migración con FK y EXCLUDE a mano | `Persistence/Migrations/20261214044043_AddVacationBalances.cs`, `Persistence/Migrations/20261203192657_AddVacationKind.cs` |
| 409 por EXCLUDE | `PayrollUnitOfWork` (`VacationOverlapConstraint`) |
| Alta con solapamiento y auditoría | `src/Modules/Payroll/Modules.Payroll.Application/SaveVacation.cs` (`CreateVacationHandler`, `VacationWrites.EnsureNoOverlap`) |
| Preview sin escribir | `src/Modules/Payroll/Modules.Payroll.Application/PreviewVacation.cs` |
| Escritura con `If-Match` | `src/Modules/Payroll/Modules.Payroll.Application/DeleteVacation.cs`, `UpdateVacationHandler` en `SaveVacation.cs` |
| Composer compartido | `src/Modules/Payroll/Modules.Payroll.Application/VacationBalanceComposer.cs`, `VacationComposer.cs` |
| Endpoints `POST` 201 / preview / acción con `If-Match` | `PayrollEndpoints.MapVacations` e `IfMatchOf` (`src/Modules/Payroll/Modules.Payroll.Api/PayrollEndpoints.cs`) |
| Purgador y su prueba | `PayrollTenantDataPurger.cs`, `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollTenantDataPurgerTests.cs` |
| Empleado no borrable | `PayrollEmployeeRecords.cs`, `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/EmployeeDeletionPayrollApiTests.cs` (`AnEmployeeWithAVacationBalanceCannotBeDeleted`) |
| Pruebas de persistencia (FK, EXCLUDE) | `PayrollPersistenceTests.AVacationBalanceOfAnUnknownCompanyViolatesTheForeignKey`, `TwoOverlappingVacationsOfTheSameEmployeeConflict` |
| Pruebas de API con empleado vinculado | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollVacationBalanceApiTests.cs` (`NewSceneAsync`, `SeedEmployeeMemberAsync`, `EmployeeClient`, `ASecondCompanyAfterReincorporationIsItsOwnEntry`) |
| Solapamiento por API | `PayrollVacationsApiTests.OverlapIs409` |
| Evidencia | `ApiEvidence.WriteAsync` (`tests/Shared/ApiEvidence.cs`), uso en `PayrollVacationBalanceApiTests` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones: BFF (motivo en el DTO, colección entera tras escribir, enums con su nombre), aislamiento de tenant en doble
  capa (ruta + `PayrollAuthorization` en el handler; 403 para otro tenant, y 404 `not_found` para una solicitud ajena del mismo tenant,
  que es lo que pide el criterio 3), validador de FluentValidation para el 422 con `errors`, ningún status armado a mano, errores de
  base traducidos en Infrastructure por nombre de restricción, auditoría por outbox en la misma transacción.
- `CLAUDE.md` § Reglas duras: el `Up` de `AddLeaveRequests` no borra datos (sólo crea; se revisa y se informa antes del merge), TDD con
  RED y GREEN literales, no inventar (el código nuevo `payroll.request.not_pending` se registra como desviación), commits con
  `Session:` y `Co-Authored-By:`, `docs/estado.md` no se toca en la rama.
- `CLAUDE.md` § Gotchas: `.cs` con la herramienta de edición (nunca `Set-Content`), rutas absolutas del worktree, `git status --short`
  también en el checkout principal, `dotnet build | tail` esconde el exit code, `Api.exe` bloquea el build.
- `.claude/rules/tenancy-y-servicios.md` § «Eliminar una empresa»: tabla nueva con `tenant_id` en el purgador de su módulo; la lista de
  FK a `companies.companies` suma `payroll.leave_requests.company_id`.
- `.claude/rules/companies.md`: una tabla con FK a `companies.companies` no necesita `CompanyUsageChecker` ni el candado.
- `.claude/rules/sql-entre-modulos.md`: la lista de tablas con FK que el checker no lee suma `payroll.leave_requests`; ningún SQL crudo
  nuevo entre módulos.
- `.claude/rules/rrhh.md`: no aplica más allá de `PayrollEmployeeRecords` (no se toca `src/Modules/Hr/**`; la tabla no guarda
  `document_file_id`).
- `.claude/rules/pruebas-y-entorno-local.md`: reglas puras en `*.UnitTests`; host con Postgres sólo para HTTP y base;
  `-e DOCKER_HOST=npipe://./pipe/kiri` en Windows; stub de auth con permisos explícitos; datos de seed.
- `.claude/rules/build-y-despliegue.md`: `dotnet ef migrations add AddLeaveRequests --project src/Modules/Payroll/Modules.Payroll.Infrastructure --context PayrollDbContext -o Persistence/Migrations`;
  aditiva (expand).
- `qcode-dev-ai` `docs/atajos.md` y `docs/evidencia.md`.

## 5. Archivos

Producción:

- `src/Modules/Payroll/Modules.Payroll.Domain/LeaveRequest.cs` (nuevo) — agregado, `CreateVacation`, `Cancel`, `Overlaps`, `MaxNotesLength`.
- `src/Modules/Payroll/Modules.Payroll.Domain/LeaveRequestId.cs` (nuevo) — id fuerte.
- `src/Modules/Payroll/Modules.Payroll.Domain/LeaveRequestType.cs` (nuevo) — `Vacation`.
- `src/Modules/Payroll/Modules.Payroll.Domain/LeaveRequestStatus.cs` (nuevo) — los cinco estados.
- `src/Modules/Payroll/Modules.Payroll.Domain/PayrollErrorCodes.cs` — `RequestNotFound` (404) y `RequestNotPending` (422).
- `src/Modules/Payroll/Modules.Payroll.Application/PayrollNotFound.cs` — `Request(Guid id)`.
- `src/Modules/Payroll/Modules.Payroll.Application/PayrollAuditActions.cs` — `LeaveRequestCreated`, `LeaveRequestCancelled`, `Resources.LeaveRequest`.
- `src/Modules/Payroll/Modules.Payroll.Application/ILeaveRequestRepository.cs` (nuevo) — puerto.
- `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestDtos.cs` (nuevo) — `LeaveRequestCreateRequest`, `LeaveRequestPreviewRequest`, `LeaveRequestDto`, `LeaveRequestCanDto`, `LeaveRequestPreviewDto`, con notas BFF.
- `src/Modules/Payroll/Modules.Payroll.Application/VacationBalanceDtos.cs` — `MyRequestsDto` suma `Requests`; nota de `PendingDays` actualizada.
- `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestValidators.cs` (nuevo) — los dos validadores.
- `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestRules.cs` (nuevo) — `ResolveCompany`, `ExceedsBalance`, `CheckVacationAsync`, `EnsureNoPendingOverlap`, `LeaveRequestFacts`.
- `src/Modules/Payroll/Modules.Payroll.Application/VacationRules.cs` — `CheckRequestAsync` y el privado compartido.
- `src/Modules/Payroll/Modules.Payroll.Application/PayrollLinkedEmployees.cs` (nuevo) — resolución de la ficha de quien llama.
- `src/Modules/Payroll/Modules.Payroll.Application/VacationBalanceComposer.cs` — `PendingDays` desde las solicitudes.
- `src/Modules/Payroll/Modules.Payroll.Application/MyRequestsComposer.cs` (nuevo) — saldo + solicitudes.
- `src/Modules/Payroll/Modules.Payroll.Application/GetMyRequests.cs` — usa `PayrollLinkedEmployees` y `MyRequestsComposer`.
- `src/Modules/Payroll/Modules.Payroll.Application/CreateLeaveRequest.cs` (nuevo) — comando y handler.
- `src/Modules/Payroll/Modules.Payroll.Application/PreviewLeaveRequest.cs` (nuevo) — consulta y handler.
- `src/Modules/Payroll/Modules.Payroll.Application/CancelLeaveRequest.cs` (nuevo) — comando y handler.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollDbContext.cs` — `DbSet<LeaveRequest>`, `ConfigureLeaveRequest`, `LeaveRequestIdConverter`.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/LeaveRequestRepository.cs` (nuevo) — implementación acotada al tenant.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/Migrations/<ts>_AddLeaveRequests.cs` y `.Designer.cs` (generados) — tabla, CK, índice; FK y EXCLUDE a mano.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/Migrations/PayrollDbContextModelSnapshot.cs` (generado).
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollUnitOfWork.cs` — 409 por `EX_leave_requests_no_overlap`.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollTenantDataPurger.cs` — tabla, `DELETE` y resumen.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollEmployeeRecords.cs` — mira `LeaveRequests`.
- `src/Modules/Payroll/Modules.Payroll.Application/IPayrollEmployeeRecords.cs` — resumen menciona las solicitudes.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/PayrollInfrastructureExtensions.cs` — registra el repositorio.
- `src/Modules/Payroll/Modules.Payroll.Api/PayrollEndpoints.cs` — las tres rutas nuevas junto a `GET /my/requests`.
- `src/Bootstrapper/Registration/PayrollRegistration.cs` — `PayrollLinkedEmployees`, `LeaveRequestRules`, `MyRequestsComposer` y los tres handlers.
- `docs/glosario.md` — término **Solicitud** (`LeaveRequest`).
- `README.md` — nueva sección «Nómina: solicitudes del empleado» tras «Nómina: saldo de vacaciones», y en esta última la línea de `pendingDays` y la de `GET /my/requests`.
- `.claude/rules/tenancy-y-servicios.md` — `payroll.leave_requests.company_id` en la lista de FK.
- `.claude/rules/sql-entre-modulos.md` — `payroll.leave_requests` en la lista de tablas con FK.

Pruebas:

- `tests/Modules/Payroll/Modules.Payroll.UnitTests/LeaveRequestTests.cs` (nuevo) — invariantes y transición.
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/LeaveRequestValidatorsTests.cs` (nuevo) — validadores por campo.
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/LeaveRequestRulesTests.cs` (nuevo) — `ResolveCompany` y `ExceedsBalance`.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollPersistenceTests.cs` — FK, ida y vuelta, EXCLUDE, CK.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollApiSeeds.cs` — escena de empleado vinculado extraída de `PayrollVacationBalanceApiTests` (ya la usan tres clases).
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollVacationBalanceApiTests.cs` — usa la escena extraída; sin cambio de casos.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollLeaveRequestsApiTests.cs` (nuevo) — las cuatro rutas, errores y evidencia.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollTenantDataPurgerTests.cs` — siembra una solicitud.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/EmployeeDeletionPayrollApiTests.cs` — empleado con solicitud no se borra.

`tests/ArchitectureTests` no cambia: sin permiso nuevo (la cuenta de `CompositionRootTests` sigue en 148), sin referencias nuevas
entre módulos.

## 6. Pasos

Tres bloques, un implementador por bloque, un commit por paso. RED de compilación con la salida del build; la integración se corre
filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`, con `-e DOCKER_HOST=npipe://./pipe/kiri`) y la clase completa una vez
al final del bloque. El gate no lo corre el implementador. Nombres de prueba sin guiones bajos (CA1707).

Fechas de las escenas (reloj del fixture en `2026-12-13T15:00Z`, domingo; `restDays: ["Saturday", "Sunday"]`; festivos de Colombia
2026): del lunes 14 al viernes 18 de diciembre son 5 días hábiles y regresa el lunes 21; del 14 al jueves 24 son 9 hábiles y regresa
el lunes 28 (el 25 es festivo). Alta el 2025-06-13 → 22,5 disponibles; alta el 2026-06-13 → 7,5.

### Bloque A — dominio, validación y reglas puras

**A1. Entidad `LeaveRequest` (criterios 1 y 4, en unitario).**
RED: `LeaveRequestTests` (Payroll.UnitTests):
- `CreatingAVacationRequestLeavesItPending`: `Status Pending`, `Type Vacation`, `Version 1`, `RejectionReason null`, `Days 5`,
  `ExceedsBalance` como se pasó.
- `TheNotesAreTrimmedAndBlankIsNull` (Theory: `"  Viaje  "` → `"Viaje"`; `"   "` → `null`; `null` → `null`).
- `AnInvalidRequestThrows` (Theory): `endDate < startDate`, `days 0`, nota de 501 caracteres → `ArgumentException`.
- `CancellingAPendingRequestCancelsIt`: `Status Cancelled`, `Version 2`, `UpdatedAt` = el `now` del `Cancel`.
- `CancellingARequestThatIsNotPendingThrowsNotPending`: segundo `Cancel` → `PayrollDomainException` con `Code ==
  "payroll.request.not_pending"`.
- `OnlyAPendingRequestOverlaps`: pendiente del 14 al 18 se cruza con (18, 20) y no con (19, 20); cancelada no se cruza con (14, 18).
RED = no compila. GREEN: `LeaveRequest`, `LeaveRequestId`, `LeaveRequestType`, `LeaveRequestStatus`, `PayrollErrorCodes.RequestNotFound`
y `RequestNotPending`, según § Modelo.

**A2. Validadores.**
RED: `LeaveRequestValidatorsTests`: un cuerpo válido pasa (con y sin `companyId`, con y sin `notes`); fallan con su `PropertyName`:
`type` nulo, `"Illness"` y `"vacation"` (`Type`); `startDate` nulo (`StartDate`); `endDate` nulo, anterior al inicio y a 367 días
(`EndDate`); `notes` de 501 caracteres (`Notes`). El de preview: los mismos sin `notes`. RED = no compila.
GREEN: `LeaveRequestCreateRequest(string? Type, Guid? CompanyId, DateOnly? StartDate, DateOnly? EndDate, string? Notes)`,
`LeaveRequestPreviewRequest(string? Type, Guid? CompanyId, DateOnly? StartDate, DateOnly? EndDate)` y los dos validadores
(`EnumNames.TryParse<LeaveRequestType>`, `VacationDates.Validate`, `LeaveRequest.MaxNotesLength`).

**A3. Reglas puras de la solicitud (criterios 2 y 5, en unitario).**
RED: `LeaveRequestRulesTests`:
- `WithOneCompanyTheCompanyIsOptional`: un contrato `Employee` en A, `companyId null` → A.
- `WithContractsInTwoCompaniesTheCompanyIsRequired`: `Employee` terminado en A y vigente en B, `companyId null` →
  `ValidationException` con un error en `companyId`.
- `WithContractsInTwoCompaniesTheChosenOneIsUsed`: lo mismo con `companyId = B` → B.
- `ACompanyWithoutContractIsRejected`: `companyId = C` → error en `companyId`.
- `WithoutAnEmployeeContractThereIsNoCompany`: sólo `Contractor` → error en `companyId`.
- `TwoContractsInTheSameCompanyAreOneCompany`: dos `Employee` sucesivos en A, `companyId null` → A.
- `ExceedsBalanceComparesAgainstAvailableMinusPending` (Theory): (22.5, 0, 5) → false; (7.5, 0, 9) → true; (10, 5, 5) → false;
  (10, 5, 6) → true; (-2, 0, 1) → true.
RED = no compila. GREEN: `LeaveRequestRules.ResolveCompany`, `LeaveRequestRules.ExceedsBalance` y `LeaveRequestFacts`; la clase
lleva ya sus dependencias (`VacationRules`, `IVacationRepository`, `IAbsenceRepository`, `ILeaveRequestRepository`) aunque
`CheckVacationAsync` se complete en C2.
Al final del bloque: `Modules.Payroll.UnitTests` completo.

### Bloque B — persistencia y purga

**B1. Tabla `payroll.leave_requests`.**
RED: en `PayrollPersistenceTests`:
- `ALeaveRequestOfAnUnknownCompanyViolatesTheForeignKey` (`ConstraintName == "FK_leave_requests_companies_company_id"`).
- `ALeaveRequestRoundTripsItsFields` (tipo, estado, fechas, `days`, `notes`, `exceedsBalance` y `version` vuelven iguales).
- `TwoPendingRequestsThatShareADayConflict` (`23P01` en `EX_leave_requests_no_overlap`).
- `ACancelledRequestDoesNotBlockTheSameDays` (cancelar la primera y guardar otra con las mismas fechas pasa).
- `ARejectionReasonOnAPendingRequestViolatesTheCheck` (`INSERT` crudo con `rejection_reason` y `status 'Pending'` →
  `CK_leave_requests_rejection_reason`).
RED = no compila (`DbSet` no existe).
GREEN: `ConfigureLeaveRequest` según § Base de datos; `dotnet ef migrations add AddLeaveRequests …`; a mano en el `Up` la FK (con el
comentario de `AddVacationBalances`) y el `EXCLUDE` (con el comentario de `AddVacationKind`); revisar que el `Up` sólo cree. Puerto
`ILeaveRequestRepository`: `Task<LeaveRequest?> FindAsync(Guid tenantId, LeaveRequestId id, CancellationToken ct)` (rastreado),
`Task<IReadOnlyList<LeaveRequest>> ListByEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct)` (sin seguimiento),
`void Add(LeaveRequest request)`; implementación y registro. En `PayrollUnitOfWork`:
`catch (DbUpdateException exception) when (UniqueViolation.IsExclusion(exception, "EX_leave_requests_no_overlap"))` →
`ResourceConflictException(PayrollErrorCodes.VacationOverlap, "Ya tienes una solicitud pendiente que se cruza con esas fechas.", exception)`.

**B2. Purga de la empresa y empleado no borrable (criterio 6).**
RED: `TenantDeletionCoverageTests.EveryTenantColumnIsPurgedPendingOrKept` en rojo («Declare these columns:
payroll.leave_requests.tenant_id», salida literal).
GREEN: `new("payroll", "leave_requests")` en `Tables`, `DELETE FROM payroll.leave_requests WHERE tenant_id = {tenantId}` (antes de
`company_settings`) y la mención en el `<summary>`; en `PayrollEmployeeRecords`,
`|| await dbContext.LeaveRequests.AsNoTracking().AnyAsync(r => r.TenantId == tenantId && r.EmployeeId == employeeId, ct)` y su
mención en `IPayrollEmployeeRecords`. Las pruebas de API de la purga y del empleado se cierran en C4, cuando exista la ruta.
Al final del bloque: `PayrollPersistenceTests` y `TenantDeletionCoverageTests` completas.

### Bloque C — casos de uso, rutas, evidencia y documentación

**C0. Escena compartida (sin cambio de comportamiento).** Mover a `PayrollApiSeeds` `SeedEmployeeMemberAsync(PayrollApiFixture, PayrollTenant, string alias)`
y un `HireLinkedAsync(…)` que contrata con `memberId` (hoy privados en `PayrollVacationBalanceApiTests`); esa clase pasa a usarlos y sus
pruebas siguen en verde (corrida filtrada a la clase). Sólo datos de seed (`…@example.com`, «Ana Pérez»).

Escena de `PayrollLeaveRequestsApiTests` (`IClassFixture<PayrollApiFixture>`): `NewTenantAsync`, `SeedSetupAsync`, reloj en
`2026-12-13T15:00Z`, empleada vinculada con `restDays: ["Saturday", "Sunday"]`; cliente de la empleada con `payroll.request.own`, el de
RRHH `tenant.Payroll`.

**C1. `GET /my/requests` con solicitudes y `PayrollLinkedEmployees`.**
RED: `ARequestStaysPendingAndRegistersNoVacation` (criterio 1) — alta 2025-06-13; `POST /my/requests`
`{ type: "Vacation", startDate: "2026-12-14", endDate: "2026-12-18", notes: "Viaje familiar" }` sin `companyId` → 201 con `Location`;
el cuerpo trae una solicitud con `type "Vacation"`, `status "Pending"`, `companyId` de la compañía, `companyName`, `days 5`, `notes`,
`rejectionReason null`, `hasAttachment false`, `exceedsBalance false`, `version 1`, `can.cancel true`, y el saldo con `pendingDays 5`,
`takenDays 0`, `availableDays 22.5`; luego RRHH `GET …/companies/{companyId}/employees/{employeeId}/vacations` → lista vacía, y
`audit.entries` tiene `payroll.leave_request.created` con recurso `leave_request` (como las pruebas vecinas). Evidencia
`PayrollLeaveRequests_pide_vacaciones_queda_pendiente.json` (el `POST`, con su cuerpo). Compila y falla por 405/404 de ruta
(salida literal).
GREEN (de una vez, porque la prueba entra por el `POST`): `PayrollLinkedEmployees` (extraído de `GetMyRequestsHandler`),
`MyRequestsComposer`, `PendingDays` en `VacationBalanceComposer`, `MyRequestsDto.Requests`, `LeaveRequestDto`, `VacationRules.CheckRequestAsync`,
`LeaveRequestRules.CheckVacationAsync` y `EnsureNoPendingOverlap(IReadOnlyList<LeaveRequest> requests, Guid companyId, DateOnly start, DateOnly end)`,
`CreateLeaveRequestCommand(Guid TenantId, LeaveRequestCreateRequest Request) : ICommand<MyRequestsDto>` y su handler, auditoría,
ruta
`group.MapPost("/my/requests", …).RequireAuthorization(PayrollPermissions.RequestOwn).Accepts<LeaveRequestCreateRequest>("application/json").Produces<MyRequestsDto>(StatusCodes.Status201Created).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(422)`
que responde `Results.Created($"/api/v1/tenants/{tenantId}/payroll/my/requests", dto)`; registros en `PayrollRegistration`.
`GetMyRequestsHandler` usa `PayrollLinkedEmployees` y `MyRequestsComposer`; las pruebas de `PayrollVacationBalanceApiTests` siguen
verdes (la forma sólo suma `requests`).
Casos que se suman uno a uno:
- `RequestingMoreDaysThanTheBalanceIsAcceptedAndMarked` (criterio 2): alta 2026-06-13; del 14 al 24 → 201, `days 9`,
  `exceedsBalance true`, `status "Pending"`; saldo `availableDays 7.5`, `pendingDays 9`. Evidencia
  `PayrollLeaveRequests_supera_el_saldo.json`.
- `WithContractsInTwoCompaniesTheCompanyIsRequired` (criterio 5): alta en A el 2024-01-01, terminada el 2025-06-12 y reincorporada en
  B el 2025-06-13 (rutas de Hr de `ASecondCompanyAfterReincorporationIsItsOwnEntry`); sin `companyId` → 422 `validation.failed` con
  `errors.companyId` (evidencia `PayrollLeaveRequests_dos_companias_exige_compania.json`); con `companyId` de B → 201 con ese
  `companyId`; con el de A → 422 `payroll.vacation.outside_contract`.
- `ACompanyWithoutContractIs422OnCompanyId`: `companyId` de `SeedSecondCompanyAsync` sin contrato → `errors.companyId`.
- `AContractorCannotRequestVacations`: alta `contractType: "Contractor"` vinculada → `errors.companyId`.
- `AStartBeforeTodayIs422OnStartDate`: del 2026-12-11 al 2026-12-15 → `errors.startDate`.
- `AStartOnARestDayIs422`: del sábado 2026-12-19 al 2026-12-23 → 422 `payroll.vacation.starts_on_rest_day`.
- `AnInactiveCompanyIs422CompanyInactive`: `DeactivateCompanyAsync` → 422 `payroll.company.inactive`.
- `OverlappingARegisteredVacationIs409`: RRHH registra del 14 al 18 (`origin "Qep"`) y la empleada pide del 16 al 17 → 409
  `payroll.vacation.overlap`.
- `OverlappingAPendingRequestIs409`: pide del 14 al 18 y luego del 18 al 22 → 409 `payroll.vacation.overlap`.
- `AnInvalidBodyIs422WithEachField` (Theory, los casos de A2 por HTTP: `type`, `startDate`, `endDate`, `notes`).
- `WithoutALinkedFileIs404EmployeeNotLinked` (miembro sembrado sin ficha), `WithoutRequestOwnIs403`, `WithPayrollOffIs403`.

**C2. `POST /my/requests/preview`.**
RED: `ThePreviewGivesBusinessDaysReturnDateAndAvailable` — alta 2025-06-13; del 14 al 18 → 200 con `companyId`, `businessDays 5`,
`returnDate "2026-12-21"`, `availableDays 22.5`, `pendingDays 0`, `exceedsBalance false`; después `GET /my/requests` sin solicitudes
(el preview no escribe). Evidencia `PayrollLeaveRequests_preview_dias_y_regreso.json`. Compila y falla por ruta.
GREEN: `PreviewLeaveRequestQuery(Guid TenantId, LeaveRequestPreviewRequest Request) : IQuery<LeaveRequestPreviewDto>`, su handler,
`LeaveRequestPreviewDto(Guid CompanyId, int BusinessDays, DateOnly ReturnDate, decimal AvailableDays, decimal PendingDays, bool ExceedsBalance)`
y ruta `group.MapPost("/my/requests/preview", …).RequireAuthorization(PayrollPermissions.RequestOwn).Accepts<LeaveRequestPreviewRequest>("application/json").Produces<LeaveRequestPreviewDto>().ProducesProblem(403).ProducesProblem(404).ProducesProblem(422)`.
Casos uno a uno: `ThePreviewWarnsWhenTheDaysExceedTheBalance` (alta 2026-06-13, del 14 al 24 → `businessDays 9`, `returnDate
"2026-12-28"`, `exceedsBalance true`), `ThePreviewCountsOtherPendingRequests` (pendiente de 5 días; preview de otros 5 → `pendingDays 5`),
`ThePreviewRequiresTheCompanyWithTwoCompanies` (`errors.companyId`), `ThePreviewOfARestDayIs422`.

**C3. `POST /my/requests/{requestId}/cancel` (criterios 3 y 4).**
RED: `CancellingAPendingRequestCancelsIt` — pide del 14 al 18; `cancel` con `If-Match: "1"` → 200, la solicitud con `status
"Cancelled"`, `version 2`, `can.cancel false`, saldo `pendingDays 0`; `audit.entries` con `payroll.leave_request.cancelled`. Evidencia
`PayrollLeaveRequests_cancela_pendiente.json`. Compila y falla por ruta.
GREEN: `CancelLeaveRequestCommand(Guid TenantId, Guid RequestId, string? IfMatch) : ICommand<MyRequestsDto>`, su handler,
`PayrollNotFound.Request(Guid id)`, ruta
`group.MapPost("/my/requests/{requestId:guid}/cancel", …).RequireAuthorization(PayrollPermissions.RequestOwn).Produces<MyRequestsDto>().ProducesProblem(403).ProducesProblem(404).ProducesProblem(412).ProducesProblem(422).ProducesProblem(428)`
con `IfMatchOf(httpContext)`.
Casos uno a uno:
- `CancellingARequestThatIsNotPendingIs422` (criterio 4): cancelar y volver a cancelar con `If-Match: "2"` → 422
  `payroll.request.not_pending`. Evidencia `PayrollLeaveRequests_cancelar_no_pendiente_422.json`.
- `TheEmployeeOnlySeesAndCancelsTheirOwn` (criterio 3): segunda ficha vinculada a otra membresía sembrada; Ana pide; la otra
  `GET /my/requests` → `requests` vacío; la otra `cancel` del id de Ana con `If-Match: "1"` → 404 `payroll.request.not_found`
  (evidencia `PayrollLeaveRequests_cancelar_ajena_404.json`); la de Ana sigue `Pending`.
- `AnUnknownRequestIs404NotFound` (id nuevo).
- `ACancelledRequestFreesItsDays`: tras cancelar, pedir las mismas fechas → 201.
- `AStaleIfMatchIs412` (`If-Match: "7"`), `WithoutIfMatchIs428`, `CancellingWithoutRequestOwnIs403`.

**C4. Purga y empleado no borrable por API (criterio 6).**
RED: en `PayrollTenantDataPurgerTests.SeedAsync`, vincular la ficha con la escena de C0 y pedir del 2026-12-16 al 2026-12-17 por
`POST /my/requests` (no choca con las vacaciones del 14 y 15); `ThePurgeLeavesNoPayrollRowOfTheTenantAndKeepsTheOtherOne` cubre
`leave_requests` (antes de B2 fallaba por la columna sin purgar; con la siembra afirma filas antes y cero después, y la otra empresa
intacta). En `EmployeeDeletionPayrollApiTests`, `AnEmployeeWithALeaveRequestCannotBeDeleted` (422 `hr.employee.not_deletable`).
GREEN: ya está desde B2; si alguna falla, se corrige la purga o `PayrollEmployeeRecords`, no la prueba.

**C5. Documentación.**
`docs/glosario.md`, en orden alfabético (después de «Secuencia de lote»): `**Solicitud** (`LeaveRequest`):` / `Petición de un
**Empleado** de vacaciones, licencia o reporte de incapacidad, que se aprueba o rechaza.`. `README.md`: sección «Nómina: solicitudes del
empleado» con las cuatro rutas, permiso, cuerpos, campos de `LeaveRequestDto` y del preview, reglas (compañía, no antes de hoy, fechas
como vacaciones `Qep`, solapamiento, marca de saldo) y la tabla de códigos de § 2; en «Nómina: saldo de vacaciones», `pendingDays` =
suma de días de las solicitudes `Pending` y `GET /my/requests` con `requests`. Reglas: la lista de FK de `tenancy-y-servicios.md` y la
de `sql-entre-modulos.md` suman `payroll.leave_requests`.
Al final del bloque: `PayrollLeaveRequestsApiTests`, `PayrollVacationBalanceApiTests`, `PayrollTenantDataPurgerTests`,
`EmployeeDeletionPayrollApiTests` y `PayrollVacationsApiTests` completas (esta última por el refactor de `VacationRules`).

Evidencia (siete archivos, cada uno con `ApiEvidence.WriteAsync(nombre, response.RequestMessage!, cuerpo, response)`, contrato
`{ prueba, peticion, respuesta }` de `docs/evidencia.md`, en `TestResults/evidencia`, sólo datos de seed):

| Archivo | Prueba que lo deja |
|---|---|
| `PayrollLeaveRequests_pide_vacaciones_queda_pendiente.json` | `PayrollLeaveRequestsApiTests.ARequestStaysPendingAndRegistersNoVacation` |
| `PayrollLeaveRequests_supera_el_saldo.json` | `PayrollLeaveRequestsApiTests.RequestingMoreDaysThanTheBalanceIsAcceptedAndMarked` |
| `PayrollLeaveRequests_dos_companias_exige_compania.json` | `PayrollLeaveRequestsApiTests.WithContractsInTwoCompaniesTheCompanyIsRequired` |
| `PayrollLeaveRequests_preview_dias_y_regreso.json` | `PayrollLeaveRequestsApiTests.ThePreviewGivesBusinessDaysReturnDateAndAvailable` |
| `PayrollLeaveRequests_cancela_pendiente.json` | `PayrollLeaveRequestsApiTests.CancellingAPendingRequestCancelsIt` |
| `PayrollLeaveRequests_cancelar_no_pendiente_422.json` | `PayrollLeaveRequestsApiTests.CancellingARequestThatIsNotPendingIs422` |
| `PayrollLeaveRequests_cancelar_ajena_404.json` | `PayrollLeaveRequestsApiTests.TheEmployeeOnlySeesAndCancelsTheirOwn` |

Cobertura de criterios: 1 → A1 (`CreatingAVacationRequestLeavesItPending`) y C1 (`ARequestStaysPendingAndRegistersNoVacation`);
2 → A3 (`ExceedsBalance…`) y C1 (`RequestingMoreDaysThanTheBalanceIsAcceptedAndMarked`), C2 (`ThePreviewWarns…`); 3 → C3
(`TheEmployeeOnlySeesAndCancelsTheirOwn`, `AnUnknownRequestIs404NotFound`); 4 → A1 (`CancellingARequestThatIsNotPendingThrowsNotPending`)
y C3 (`CancellingARequestThatIsNotPendingIs422`); 5 → A3 (`WithContractsInTwoCompanies…`) y C1
(`WithContractsInTwoCompaniesTheCompanyIsRequired`); 6 → B2 (`TenantDeletionCoverageTests`) y C4 (`ThePurgeLeavesNoPayrollRow…`
con la solicitud sembrada).

## 7. Atajos prohibidos

- Guardar la solicitud en `payroll.vacations` o crear una `Vacation` al pedir.
- Copiar las comprobaciones de fechas de `VacationRules` en vez de extraer `CheckRequestAsync`, o cambiar el comportamiento de
  `CheckAsync`.
- Recibir `employeeId` en las rutas `/my/*` o resolver la ficha por algo distinto de la membresía de quien llama.
- Responder 403 (o cualquier cosa distinta de 404 `payroll.request.not_found`) a la solicitud de otro empleado, o dejar ver que existe.
- Saltarse `PayrollAuthorization` en el handler porque la ruta ya exige el permiso.
- Armar el 409, 412, 422 o 428 a mano en vez de `PayrollDomainException`, `PayrollSupport.EnsureVersion`, `ValidationException` y
  `PayrollIfMatch`.
- Atrapar el `23P01` sin discriminar por el nombre de la restricción.
- Escribir la FK, el CK o el EXCLUDE sólo en el código y no en la migración, o escribir la migración a mano en vez de `dotnet ef`.
- Un `Up` que borre o reescriba datos.
- Dejar la tabla fuera del purgador o de `PayrollEmployeeRecords`.
- Restar los pendientes de `availableDays`, o frenar una solicitud que excede el saldo.
- Adelantar tipos, `compensatedDays`, `isExtension` o `fileId` de rebanadas siguientes.
- Pruebas tautológicas: los días hábiles, las fechas de regreso y los saldos esperados son literales resueltos a mano (§ 6).
- Sembrar solicitudes o vacaciones con SQL en las pruebas de API en vez de entrar por las rutas (el `INSERT` crudo sólo vale en la
  prueba del CK de persistencia).
- Probar sólo el status HTTP: cada caso feliz afirma los campos de la solicitud y del saldo.
- Evidencia tomada a mano (un `curl` o una captura del agente).
- Datos reales en una captura o un `.json`: sólo datos de seed.
- Editar `.cs` con `Set-Content`/`Out-File`, o tocar `docs/estado.md` en la rama.

## 8. Lo que queda al criterio del implementador

- Textos de comentarios, `<summary>` y mensajes de validación (en español, tuteando) y el mensaje en inglés de las excepciones,
  manteniendo los campos de `errors` de § 2.
- Nombres de helpers privados de las pruebas y cómo arman las escenas, siempre con datos de seed y sin duplicar lo que ya esté en
  `PayrollApiSeeds`/`PayrollApiHarness`.
- Si `MyRequestsComposer` y `VacationBalanceComposer` comparten una sola lectura de las solicitudes del empleado (pasándola como
  argumento), mientras toda lectura vaya acotada al tenant y el resultado sea el mismo.
- Dónde quedan las líneas nuevas dentro de cada bloque de registro y de `MapVacationBalance`, respetando el orden de los vecinos.

Decisiones abiertas del owner: ninguna. Las reglas tomadas en el spec van en «Desviaciones», punto 5.
