# Quien tiene el permiso aprueba, rechaza y anula solicitudes

Tarjeta: <https://trello.com/c/GSVr05ME> · Rama: `feature/payroll-leave-review` · Clase: compleja · Fecha: 2026-12-14

Pedido literal (tarjeta): «Quien tiene el permiso revisa las solicitudes; al aprobar, las vacaciones quedan registradas en nómina».

Contrato aprobado por el owner (2026-12-13):

- Rutas bajo `/api/v1/tenants/{tenantId}/payroll`, permiso `payroll.request.manage`: `GET /requests`, `GET /requests/{id}`,
  `POST /requests/{id}/approve|reject|annul` (con `If-Match`).
- Campos: los de la solicitud, `rejectionReason` obligatorio al rechazar; la bandeja marca «supera el saldo».
- Errores: 404 `payroll.request.not_found`, 422 `payroll.request.self_approval`, los `payroll.vacation.*` al aprobar, 422
  `validation.failed`, 412.
- Lo que no cambia: el registro directo de vacaciones en nómina.

Comentario del owner en la tarjeta (datos de la pantalla): nombre del empleado, fecha en que se pidió, días, marcas «supera el
saldo» y «con soporte», conteo de pendientes para la pestaña, fecha de regreso, saldo disponible y cómo queda, nota, quién aprobó y
cuándo, y nombre del archivo (rebanada 5; hasta entonces no hay soporte). La pantalla no calcula nada. Pestañas: Pendientes,
Aprobadas, Rechazadas y Canceladas.

## 1. Qué y por qué

Criterios de aceptación (copiados de la tarjeta):

1. Aprobar crea las vacaciones en nómina y el saldo baja; si las reglas fallan (cruce, quincena aprobada) se devuelve ese error y la
   solicitud sigue `Pending`.
2. Rechazar sin motivo responde 422.
3. Aprobar la propia responde 422 `payroll.request.self_approval`.
4. Anular una aprobada quita el registro de nómina y deja `Annulled`; si la quincena ya no lo permite, devuelve el error y no cambia
   nada.
5. Aprobar y anular quedan auditados.

Fuera de esta rebanada: incapacidades y licencias (5), compensadas (6), avisos (7). Habilita: <https://trello.com/c/blgmDoJN>.

Prototipo: https://claude.ai/artifact/9aLugfXb6u3tkA2YrKqRcq, mesas `6-bandeja-solicitudes`, `7-revisar-solicitud`,
`7r-rechazar-solicitud`, `7a-anular-aprobada`.

Necesidad: https://trello.com/c/ITycnRyH. Rebanada 4 de 7.

Evidencia: API

## 2. Diseño

### Términos

| Término | En código | Nota |
|---|---|---|
| **Solicitud** | `LeaveRequest` | Petición de un **Empleado** de vacaciones, licencia o reporte de incapacidad, que se aprueba o rechaza. (nuevo; ya quedó en `docs/glosario.md` con la rebanada 3, no se toca). |
| **Saldo de vacaciones** | `VacationBalance` / `VacationBalanceDto` | Ya está en el glosario. Al aprobar, `takenDays` sube y `pendingDays` baja porque la solicitud deja de estar `Pending`. |
| **Empleado** | `Employee` (Hr) / `employeeId` en Payroll | Ya está en el glosario. |
| **Compañía** | `Company` / `companyId` | Ya está en el glosario. |

«Vacaciones registradas en nómina» = una `Vacation` (`payroll.vacations`) `Qep`, `Enjoyed`, la misma que registra RRHH por
`POST …/vacations`. «Quincena aprobada» = `PayrollPeriod` en `Approved` o `Closed` cuya huella cambiaría (`VacationLocks`).

### Lo verificado en el código (develop `54bd18507`)

- **Solicitud.** `LeaveRequest` (Payroll.Domain) con `Pending`/`Cancelled` en uso; los cinco estados ya existen
  (`LeaveRequestStatus`), `RejectionReason` existe pero siempre nulo, `CK_leave_requests_rejection_reason`
  (`rejection_reason IS NULL OR status = 'Rejected'`). `ILeaveRequestRepository` tiene `FindAsync` (rastreada),
  `ListByEmployeeAsync`, `Add`.
- **Registrar vacaciones.** `CreateVacationHandler` (`SaveVacation.cs`): `VacationRules.CheckAsync` completo (compañía activa,
  empleado en la compañía, contrato, primera quincena, primer día hábil y liquidable en la quincena que paga) →
  `VacationWrites.EnsureNoOverlap` (409 contra vacaciones y ausencias) → `Vacation.Create` → `VacationLocks.EnsureUnlockedAsync`
  (422 `payroll.period.not_editable` si cambia la huella de una quincena `Approved`/`Closed`) → `Add` → `MarkReachedOutdatedAsync`.
  Exige `period.read` + `period.manage`.
- **Borrar vacaciones.** `DeleteVacationHandler`: compañía activa → `EnsureUnlockedAsync` sin la vacación → `Remove` →
  `MarkReachedOutdatedAsync`. Ese 422 `payroll.period.not_editable` es «la quincena ya no lo permite» del criterio 4.
- **Saldo.** `VacationBalanceCalculator.Compute` resta en `TakenDays` todas las vacaciones de la compañía, también las futuras: crear
  la `Vacation` es lo que hace bajar el saldo (criterio 1). `PendingDays` suma las `Pending` (`VacationBalanceComposer`).
- **Quién actúa.** `PeriodActors.CurrentAsync` → `PayrollActor(SubjectId, DisplayName)`; el período guarda `ApprovedBy`,
  `ApprovedByName` (`varchar(200)`) y `ApprovedAt`, y responde `ActorDto(SubjectId, DisplayName)` (`PeriodComposer.ActorOf`).
- **La ficha de quien llama.** `PayrollLinkedEmployees.RequireAsync` (membresía → `FindEmployeeContractsByMemberAsync`), 404 si no hay.
- **Nombres de empleados.** `IPayrollHrDirectory` no tiene una lectura de sólo nombres por id; `ListPaymentsAsync` trae nombre **y**
  datos bancarios. El adaptador (`Bootstrapper/PayrollHrDirectory`) usa `IEmployeeRepository.ListByIdsAsync`.
- **Paginación.** Precedente `ApiKeyRequestPaging` (`ListApiKeyRequests.cs`): `Items, Total, Page, PageSize`, tamaño fuera de rango
  se normaliza; un filtro desconocido es `ValidationException` con su campo.
- **Motivo obligatorio.** Precedente `ReopenRequestValidator` (`reason`, 500, «Escribe el motivo.») y el cuerpo anulable que el
  endpoint completa (`request ?? new ReopenRequest(null)`).
- **FK dentro del módulo.** `PayrollDbContext` modela FKs internas con `HasOne<T>().WithMany().HasForeignKey(…)` (resultados,
  prórrogas de ausencias): las genera `dotnet ef`, no van a mano.
- **Errores.** `PayrollDomainException` → 422 salvo `PayrollErrorCodes.Conflicts` (409); `PayrollUnitOfWork` ya traduce
  `EX_vacations_no_overlap` a 409 y la concurrencia a 412.

### Modelo: lo que suma `LeaveRequest`

| Propiedad | Tipo | Nota |
|---|---|---|
| `VacationId` | `VacationId?` | la `Vacation` que creó la aprobación; nula si no está `Approved` o si RRHH la borró después (FK `SET NULL`) |
| `ReviewedBy`, `ReviewedByName`, `ReviewedAt` | `Guid?`, `string?` (200), `DateTimeOffset?` | quien aprobó o rechazó y cuándo; se conservan al anular |
| `AnnulledBy`, `AnnulledByName`, `AnnulledAt` | `Guid?`, `string?` (200), `DateTimeOffset?` | quien anuló y cuándo |

Constante `public const int MaxRejectionReasonLength = 500;`. Métodos nuevos (todos suben `Version` y fijan `UpdatedAt = now`):

- `public void Approve(VacationId vacationId, PayrollActor reviewer, Guid? reviewerEmployeeId, DateTimeOffset now)`: si no está
  `Pending` → `PayrollDomainException(RequestNotPending)`; si `reviewerEmployeeId == EmployeeId` →
  `PayrollDomainException(RequestSelfApproval, …)`. Queda `Approved` con `VacationId` y `Reviewed*`.
- `public void Reject(string reason, PayrollActor reviewer, DateTimeOffset now)`: si no está `Pending` → `RequestNotPending`; motivo
  recortado vacío o de más de 500 → `ArgumentException` (el validador ya respondió 422 por campo). Queda `Rejected` con
  `RejectionReason` y `Reviewed*`.
- `public void Annul(PayrollActor annuller, DateTimeOffset now)`: si no está `Approved` → `PayrollDomainException(RequestNotApproved, …)`.
  Queda `Annulled`, `VacationId = null`, `Annulled*`.
- `public bool CanBeApprovedBy(Guid? reviewerEmployeeId) => Status == LeaveRequestStatus.Pending && reviewerEmployeeId != EmployeeId;`
  (lo usa `can.approve`; la misma regla que `Approve`).

Códigos nuevos en `PayrollErrorCodes` (422): `RequestSelfApproval = "payroll.request.self_approval"` (del contrato) y
`RequestNotApproved = "payroll.request.not_approved"` (desviación 1).

### Registrar y quitar vacaciones: `VacationRegistrar` (Payroll.Application, extraído)

El cuerpo común de `CreateVacationHandler` y `DeleteVacationHandler` pasa a un servicio de aplicación, sin cambio de comportamiento,
para que la aprobación y la anulación hagan **exactamente** lo mismo que el registro directo, en la misma transacción:

```csharp
public sealed record VacationDraft(
    Guid TenantId, Guid CompanyId, Guid EmployeeId, VacationId Id, VacationKind Kind, VacationOrigin Origin,
    DateOnly Start, DateOnly End, int? TypedBusinessDays, decimal? PreviousMonthIbc,
    IReadOnlyList<ExternalVacationMonth> ExternalMonths, decimal? CompensatedDays);

public sealed class VacationRegistrar(
    VacationRules rules, IVacationRepository vacations, IAbsenceRepository absences, VacationLocks locks,
    PeriodActors actors, PayrollCompanies companies)
{
    // CheckAsync completo → EnsureNoOverlap → Vacation.Create → EnsureUnlockedAsync → Add → MarkReachedOutdatedAsync. No guarda.
    public Task<Vacation> RegisterAsync(VacationDraft draft, DateTimeOffset now, CancellationToken cancellationToken);

    // Compañía activa → EnsureUnlockedAsync sin ella → Remove → MarkReachedOutdatedAsync. No guarda.
    public Task RemoveAsync(Vacation vacation, DateTimeOffset now, CancellationToken cancellationToken);
}
```

`VacationWrites.BusinessDaysOf` pasa a recibir `int? typedBusinessDays` en vez de `VacationRequest`. `CreateVacationHandler` queda:
autorización → validador → `ShapeOf` → `RegisterAsync` → auditoría → `SaveChangesAsync` → `composer.ListAsync`. `DeleteVacationHandler`:
autorización → `If-Match` → buscar (404) → `EnsureVersion` → `RemoveAsync` → auditoría → guardar. `UpdateVacationHandler` no cambia
(no se le pide nada nuevo).

### Lectura: bandeja y detalle

**`view`** de la bandeja (`LeaveRequestInboxView`, Payroll.Application): `Pending`, `Approved`, `Rejected`, `Cancelled`, uno por
pestaña. **Las anuladas caen en `Cancelled`** («Canceladas») junto a las que canceló el empleado: ninguna de las dos está vigente ni
espera nada, y `status` (`Cancelled` o `Annulled`) dice cuál fue. No caen en «Aprobadas» porque ya no hay vacaciones registradas.

`public static IReadOnlyList<LeaveRequestStatus> LeaveRequestInboxViews.StatusesOf(string? view)`: nulo o vacío = `Pending`; un nombre
exacto de `LeaveRequestInboxView` (`EnumNames.TryParse`) da sus estados (`Cancelled` → `Cancelled`, `Annulled`); otro valor →
`ValidationException` `view` «Elige una vista válida (Pending, Approved, Rejected, Cancelled).». Orden: `Pending` por `CreatedAt`
ascendente (se atiende la más vieja primero); las demás por `UpdatedAt` descendente (la última decisión arriba); empate por `Id`.

Paginación `LeaveRequestInboxPaging`: `DefaultPageSize = 25`, `MaxPageSize = 100`, `NormalizePage`/`NormalizePageSize` como
`ApiKeyRequestPaging` (fuera de rango se normaliza, no es error).

Repositorio, métodos nuevos (todos acotados al tenant):

```csharp
Task<(IReadOnlyList<LeaveRequest> Items, int Total)> SearchAsync(LeaveRequestSearch search, CancellationToken cancellationToken);
Task<IReadOnlyDictionary<LeaveRequestStatus, int>> CountByStatusAsync(Guid tenantId, CancellationToken cancellationToken);
public sealed record LeaveRequestSearch(
    Guid TenantId, IReadOnlyList<LeaveRequestStatus> Statuses, bool OldestFirst, int Page, int PageSize);
```

Puerto Hr, método nuevo: `Task<IReadOnlyList<HrEmployeeName>> ListEmployeeNamesAsync(Guid tenantId, IReadOnlyCollection<Guid> employeeIds, CancellationToken cancellationToken);`
con `public sealed record HrEmployeeName(Guid EmployeeId, string FirstName, string LastName);` (adaptador: `ListByIdsAsync`; un id de
otro tenant no sale). Nombre mostrado `$"{FirstName} {LastName}".Trim()`, como `LiquidationPlanner.FullNameOf`; sin ficha →
`PeriodActors.NoName`.

`VacationRules`, método nuevo de sólo lectura:
`public Task<DateOnly?> ProjectReturnDateAsync(Guid tenantId, Guid companyId, Guid employeeId, DateOnly start, DateOnly end, CancellationToken cancellationToken)`:
los días de descanso del empleado para ese rango (`hr.ListEmployeesAsync`) y los festivos hasta `end + 31` →
`VacationBusinessDays.ReturnDate`; nulo si Hr ya no tiene al empleado en la compañía para ese rango. No lanza: es para mostrar. La
lectura de festivos se extrae a un privado compartido con `CheckDatesAsync` (sin duplicar la expresión del tope).

`LeaveRequestReviewComposer` (Payroll.Application) arma los DTO de la bandeja y del detalle; lo comparten las dos lecturas y las tres
escrituras. El empleado de quien llama se resuelve una vez con `PayrollLinkedEmployees.FindAsync` (nuevo, nulo sin ficha;
`RequireAsync` pasa a usarlo) y entra a `can.approve`.

### Contrato HTTP

Todas bajo `/api/v1/tenants/{tenantId}/payroll`, con `payroll.request.manage` en la ruta y en el handler
(`PayrollAuthorization.EnsureAsync`), y el módulo `payroll` activo.

```jsonc
// GET /requests?view=Pending&page=1&pageSize=25 → 200
{ "items": [ LeaveRequestInboxItemDto ], "total": 2, "page": 1, "pageSize": 25,
  "counts": { "pending": 2, "approved": 0, "rejected": 0, "cancelled": 0 } }   // las cuatro siempre, también en cero

// LeaveRequestInboxItemDto
{ "id": "…", "type": "Vacation", "status": "Pending", "employeeId": "…", "employeeName": "Ana Pérez",
  "companyId": "…", "companyName": "…", "startDate": "2026-12-14", "endDate": "2026-12-18", "days": 5,
  "createdAt": "2026-12-13T15:00:00+00:00", "exceedsBalance": false, "hasAttachment": false, "version": 1,
  "can": { "approve": true, "reject": true, "annul": false } }

// GET /requests/{requestId} → 200 LeaveRequestDetailDto (también es la respuesta de approve, reject y annul)
{ …los campos del item…, "notes": "Viaje familiar" | null, "rejectionReason": null,
  "returnDate": "2026-12-21" | null, "availableDays": 22.50 | null, "availableAfterDays": 17.50 | null,
  "reviewedBy": { "subjectId": "…", "displayName": "…" } | null, "reviewedAt": "…" | null,
  "annulledBy": ActorDto | null, "annulledAt": "…" | null }

// POST /requests/{requestId}/approve — sin cuerpo, If-Match: "<version>" → 200 LeaveRequestDetailDto (status "Approved")
// POST /requests/{requestId}/reject  — If-Match, cuerpo { "rejectionReason": "…" } → 200 (status "Rejected")
// POST /requests/{requestId}/annul   — sin cuerpo, If-Match → 200 (status "Annulled")
```

Notas BFF (van en los DTO):

- `counts` lleva las cuatro pestañas siempre (colección de tamaño fijo, incluso en cero): la pestaña pinta su número sin otra consulta.
  `cancelled` cuenta `Cancelled` + `Annulled`, igual que la vista.
- `employeeName` y `companyName` evitan que la bandeja cruce ids con otras pantallas.
- `exceedsBalance` es la marca fijada al pedir (rebanada 3); el saldo vivo va en el detalle.
- `hasAttachment` es siempre `false` hasta la rebanada 5 (que trae el soporte y su nombre); viaja ya porque la bandeja dibuja la marca
  «con soporte».
- `returnDate`: con vacación vinculada, la `ReturnDate` registrada; si no, la que daría hoy (`ProjectReturnDateAsync`); nula si Hr ya
  no tiene al empleado en ese rango.
- `availableDays` es el disponible hoy de esa compañía (`VacationBalanceComposer`); `availableAfterDays = availableDays - days` sólo en
  `Pending` («cómo queda» si se aprueba; puede ser negativo, y entonces `exceedsBalance` suele venir en `true`); nulo en los demás
  estados (en `Approved` el disponible ya lo descuenta). Ambos nulos si la compañía ya no está en los saldos del empleado.
- `can.approve` = `CanBeApprovedBy` (pendiente y no es la propia); `can.reject` = pendiente; `can.annul` = aprobada. La pantalla no
  ofrece lo que el backend rechaza.
- Las escrituras responden el detalle (la mesa 7 repinta estado, versión, `reviewedBy` y `can`); la bandeja vuelve a pedir su página,
  porque la solicitud cambia de pestaña y de conteo.

Validación (422 `validation.failed`, mapa `errors`): `LeaveRequestRejectRequestValidator` sobre
`LeaveRequestRejectRequest(string? RejectionReason)`, una cadena `RuleFor(request => request.RejectionReason)` como
`ReopenRequestValidator`: vacío o sólo espacios → «Escribe el motivo del rechazo.»; recortado > 500 → «El motivo no puede pasar de 500
caracteres.»; con `\0` → «El motivo no puede llevar caracteres de control.». Sin cuerpo cuenta como motivo nulo. `view` desconocido →
`errors.view` (desde el handler, como `ApiKeyRequestFilter`).

Códigos:

| Código | Estado | Cuándo |
|---|---|---|
| `payroll.request.not_found` | 404 | id inexistente o de otro tenant (las cuatro rutas con id) |
| `payroll.request.self_approval` | 422 | `approve` de una solicitud cuyo empleado es la ficha de quien llama (criterio 3) |
| `payroll.request.not_pending` | 422 | `approve` o `reject` de una que no está `Pending` |
| `payroll.request.not_approved` | 422 | `annul` de una que no está `Approved` — **nuevo** |
| `payroll.vacation.outside_contract`, `payroll.vacation.before_first_period`, `payroll.vacation.starts_on_rest_day` | 422 | `approve`: las fechas ya no cumplen (p. ej. Hr terminó el contrato) |
| `payroll.vacation.overlap` | 409 | `approve`: se cruza con vacaciones o ausencias registradas después de pedir (criterio 1) |
| `payroll.period.not_editable` | 422 | `approve` o `annul` que cambiaría una quincena `Approved`/`Closed` (criterios 1 y 4) |
| `payroll.employee.not_liquidable`, `payroll.legal_parameter.missing` | 422 | `approve`: la quincena que paga no puede liquidarlo o no tiene valores legales |
| `payroll.company.inactive` | 422 | `approve` o `annul` con la compañía inactiva |
| `validation.failed` | 422 | `reject` sin motivo o largo (criterio 2); `view` desconocido |
| `concurrency.conflict` | 412 | `If-Match` con una versión que ya no es la guardada |
| `precondition.if_match_required` | 428 | escritura sin `If-Match` válido |
| `authorization.denied` / `tenancy.module_not_enabled` | 403 | sin el permiso, otro tenant, o `payroll` apagado |

Auditoría por outbox (`PayrollSupport.PublishAudit`, sólo nombres de campo), en la misma transacción que el cambio:

- `approve`: `payroll.leave_request.approved` (recurso `leave_request`, campos `status`, `vacationId`) **y** `payroll.vacation.created`
  (recurso `vacation`, id de la vacación, campos `kind`, `origin`, `startDate`, `endDate`, `businessDays`): en el historial de nómina la
  vacación aparece igual que si la hubiera registrado RRHH.
- `reject`: `payroll.leave_request.rejected` (campos `status`, `rejectionReason`).
- `annul`: `payroll.leave_request.annulled` (campos `status`, `vacationId`) **y**, si había vacación, `payroll.vacation.deleted`.

### Casos de uso

- **`GetLeaveRequestInboxHandler`** (`GetLeaveRequestInboxQuery(Guid TenantId, string? View, int Page, int PageSize) : IQuery<LeaveRequestInboxDto>`):
  `EnsureAsync(RequestManage)` → `StatusesOf(view)` (422) → `SearchAsync` → `CountByStatusAsync` → nombres de empleados y compañías de
  la página → `composer`.
- **`GetLeaveRequestHandler`** (`GetLeaveRequestQuery(Guid TenantId, Guid RequestId) : IQuery<LeaveRequestDetailDto>`):
  `EnsureAsync` → `FindAsync` (404) → `composer.DetailAsync`.
- **`ApproveLeaveRequestHandler`** (`ApproveLeaveRequestCommand(Guid TenantId, Guid RequestId, string? IfMatch) : ICommand<LeaveRequestDetailDto>`):
  `EnsureAsync` → `PayrollIfMatch.Require` (428) → `FindAsync` (404) → `EnsureVersion` (412) → `linkedEmployees.FindAsync` del que
  llama → `actors.CurrentAsync` → `found.Approve(VacationId.New(), actor, callerEmployeeId, now)` (422 `not_pending` /
  `self_approval`) → `registrar.RegisterAsync(new VacationDraft(…, Kind: Enjoyed, Origin: Qep, found.StartDate, found.EndDate,
  TypedBusinessDays: null, PreviousMonthIbc: null, ExternalMonths: [], CompensatedDays: null), now)` (los errores de las reglas y del
  bloqueo) → las dos auditorías → `SaveChangesAsync` → `composer.DetailAsync`. Si algo falla antes de guardar, nada se escribe: la
  solicitud sigue `Pending` (criterio 1). El saldo no frena la aprobación: la marca es para quien decide.
- **`RejectLeaveRequestHandler`** (`RejectLeaveRequestCommand(Guid TenantId, Guid RequestId, LeaveRequestRejectRequest Request, string? IfMatch)`):
  `EnsureAsync` → `If-Match` → validador (criterio 2) → `FindAsync` → `EnsureVersion` → `found.Reject(reason.Trim(), actor, now)` →
  auditoría → guardar → detalle. No toca nómina.
- **`AnnulLeaveRequestHandler`** (`AnnulLeaveRequestCommand(Guid TenantId, Guid RequestId, string? IfMatch)`): `EnsureAsync` →
  `If-Match` → `FindAsync` → `EnsureVersion` → `var vacationId = found.VacationId;` → `found.Annul(actor, now)` (422 `not_approved`)
  → si `vacationId` no es nulo y `vacations.FindAsync` la encuentra, `registrar.RemoveAsync(vacation, now)` (422
  `payroll.period.not_editable`, `payroll.company.inactive`) → auditorías → guardar → detalle. Si falla antes de guardar, la solicitud
  sigue `Approved` y la vacación sigue ahí (criterio 4). Si RRHH ya había borrado la vacación (FK `SET NULL`), sólo anula.

`self_approval` aplica sólo a `approve`, como dice el contrato: rechazar la propia equivale a cancelarla (lo que el empleado ya puede) y
anular la propia sólo devuelve días.

### Base de datos: migración `AddLeaveRequestReview`

Columnas nuevas en `payroll.leave_requests`, todas anulables: `vacation_id uuid`, `reviewed_by uuid`, `reviewed_by_name varchar(200)`,
`reviewed_at timestamptz`, `annulled_by uuid`, `annulled_by_name varchar(200)`, `annulled_at timestamptz`.

- FK `FK_leave_requests_vacations_vacation_id` → `payroll.vacations(id)` `ON DELETE SET NULL`, modelada en EF
  (`request.HasOne<Vacation>().WithMany().HasForeignKey(value => value.VacationId).OnDelete(DeleteBehavior.SetNull)`): RRHH sigue
  pudiendo borrar esa vacación por su ruta (lo que no cambia), y la solicitud queda sin vínculo.
- Índice único `IX_leave_requests_vacation_id` (una vacación es de una sola solicitud) e índice
  `IX_leave_requests_tenant_status_created (tenant_id, status, created_at)` (bandeja y conteos).
- CK nuevos: `CK_leave_requests_vacation` (`vacation_id IS NULL OR status = 'Approved'`), `CK_leave_requests_rejected_reason`
  (`status <> 'Rejected' OR rejection_reason IS NOT NULL`), `CK_leave_requests_reviewed`
  (`(status IN ('Pending','Cancelled')) = (reviewed_at IS NULL)`), `CK_leave_requests_annulled`
  (`(status = 'Annulled') = (annulled_at IS NOT NULL)`). Las filas que dejó la rebanada 3 (`Pending`/`Cancelled`, todo nulo) los
  cumplen, así que se agregan sin tocar datos.
- Todo lo genera `dotnet ef migrations add`. El `Up` sólo agrega columnas anulables, índices, CK y FK: no borra ni reescribe datos. El
  `Down` quita lo agregado.

### Piezas, capa y patrón

| Pieza | Módulo / capa | Patrón del repo |
|---|---|---|
| `LeaveRequest.Approve/Reject/Annul/CanBeApprovedBy`, columnas de revisión | Payroll.Domain | Transiciones con versión (`PayrollPeriod.Approve`, `LeaveRequest.Cancel`); actor como `ApprovedBy`/`ApprovedByName` |
| `PayrollErrorCodes.RequestSelfApproval`, `RequestNotApproved` | Payroll.Domain | Códigos centralizados; 422 por `PayrollDomainException` |
| `VacationRegistrar` + `VacationDraft` | Payroll.Application | Servicio compartido extraído (como `VacationRules`, `VacationLocks`) |
| `VacationRules.ProjectReturnDateAsync` | Payroll.Application | Regla existente, sin duplicar el cálculo |
| `PayrollLinkedEmployees.FindAsync` | Payroll.Application | Helper existente |
| `IPayrollHrDirectory.ListEmployeeNamesAsync`, `HrEmployeeName` | Payroll.Application (puerto) / Bootstrapper (adaptador) | Puerto hacia Hr (`PayrollLayerTests.NoPayrollLayerReferencesHr`) |
| `ILeaveRequestRepository.SearchAsync/CountByStatusAsync`, `LeaveRequestSearch` | Payroll.Application / Infrastructure | Repositorio acotado al tenant; búsqueda paginada (`ApiKeyRequestSearch`) |
| `LeaveRequestInboxView`, `LeaveRequestInboxViews`, `LeaveRequestInboxPaging` | Payroll.Application | Filtro y paginación (`ApiKeyRequestFilter`, `ApiKeyRequestPaging`) |
| DTOs (`LeaveRequestReviewDtos.cs`) y `LeaveRequestRejectRequestValidator` | Payroll.Application | DTO BFF con nota; validador como `ReopenRequestValidator` |
| `LeaveRequestReviewComposer` | Payroll.Application | Composer compartido por lecturas y escrituras (`MyRequestsComposer`) |
| Cinco handlers | Payroll.Application | `CancelLeaveRequest.cs`, `PeriodTransitions.cs`, `DeleteVacation.cs` |
| `PayrollAuditActions.LeaveRequestApproved/Rejected/Annulled` | Payroll.Application | Auditoría por outbox |
| Rutas | Payroll.Api `PayrollEndpoints.MapLeaveRequests` (nuevo, junto a `MapVacationBalance`) | `MapVacations`, `ReopenPeriodAsync`, `IfMatchOf` |
| Configuración EF y migración | Payroll.Infrastructure | `ConfigureLeaveRequest`, FK interna con `HasOne<T>()` |
| Registros | Bootstrapper `PayrollRegistration` | Registro a mano por handler; validadores por ensamblado |

Sin permiso nuevo (`payroll.request.manage` ya existe), sin tabla nueva (el purgador y `PayrollEmployeeRecords` ya cubren
`payroll.leave_requests`; la FK nueva es dentro de Payroll y `SET NULL` no frena la purga), sin referencia nueva entre módulos ni SQL
crudo: `PayrollLayerTests` y `CompositionRootTests` no cambian.

### Alternativas descartadas

- **Camino corto: que la aprobación despache `CreateVacationCommand` (y la anulación `DeleteVacationCommand`).** Cada uno guarda en su
  propia transacción y exige `period.manage`: la solicitud podría quedar `Pending` con la vacación creada (o al revés), y quien sólo
  tiene `request.manage` recibiría 403.
- **Copiar en los handlers nuevos los pasos de registrar y borrar vacaciones.** Dos copias de reglas, bloqueo y marca de «desactualizada»
  divergen; se extrae `VacationRegistrar`.
- **No guardar `vacation_id` y anular buscando la vacación por fechas.** RRHH puede haberla editado o haber registrado otra en esas
  fechas: se borraría la equivocada.
- **FK `RESTRICT` a `payroll.vacations`.** Cambiaría el registro directo: RRHH ya no podría borrar esa vacación (500 o un código nuevo).
- **Sin FK.** Quedaría un `vacation_id` colgando cuando RRHH la borra.
- **Guardar la fecha de regreso en la solicitud.** Las filas de la rebanada 3 no la tienen y llenarlas pediría un `UPDATE` en el `Up`;
  se proyecta al leer con la misma regla, y tras aprobar sale de la vacación.
- **Leer nombres con `ListPaymentsAsync`.** Trae datos bancarios a una pantalla que no los muestra; se agrega una lectura de sólo nombres.
- **Las anuladas en «Aprobadas» o en una pestaña propia.** Ya no hay vacaciones registradas, y la pantalla tiene cuatro pestañas.
- **Una ruta de conteos aparte.** Otra consulta por cada repintado; los conteos viajan con la página.
- **Responder la página entera de la bandeja tras aprobar.** La solicitud sale de la pestaña en que estaba; la mesa 7 necesita el
  detalle y la bandeja vuelve a pedir su página.
- **`self_approval` también al rechazar y anular.** El contrato lo pide sólo al aprobar; ver § Casos de uso.
- **Frenar la aprobación si supera el saldo.** El criterio sólo pide marcarla; rebanada 3: «exceder no frena».
- **Reusar `not_pending` para anular una no aprobada.** Diría lo contrario de lo que pasó (una pendiente sí está pendiente).
- **Motivo de anulación.** El contrato no lo pide; si la mesa `7a` lo necesitara, es decisión del owner (ver «Decisiones abiertas»).

### Desviaciones del contrato aprobado (se registran en el comentario de cierre)

1. **Código nuevo** 422 `payroll.request.not_approved` (`annul` de una que no está `Approved`: el contrato no lo nombra).
2. **Códigos existentes no listados:** 422 `payroll.request.not_pending` (de la rebanada 3), 409 `payroll.vacation.overlap` (familia
   `payroll.vacation.*`), 422 `payroll.period.not_editable` (es el «quincena aprobada» de los criterios 1 y 4), 422
   `payroll.employee.not_liquidable`, `payroll.legal_parameter.missing` y `payroll.company.inactive` (los responde el registro directo
   que la aprobación reusa), 428 `precondition.if_match_required`, 403.
3. **Campos aditivos:** en la bandeja `employeeName`, `companyName`, `createdAt`, `hasAttachment` (siempre `false` hasta la rebanada
   5), `can`, `counts`, paginación (`page`, `pageSize`, `total`) y el parámetro `view`; en el detalle `returnDate`, `availableDays`,
   `availableAfterDays`, `reviewedBy`/`reviewedAt`, `annulledBy`/`annulledAt` (todos del comentario del owner o BFF).
4. **Forma:** `approve`, `reject` y `annul` responden 200 con el detalle; `reject` lleva cuerpo `{ rejectionReason }`.
5. **Reglas tomadas en el spec:** las anuladas van en la pestaña `Cancelled`; `self_approval` sólo al aprobar; la aprobación no frena por
   saldo; si RRHH borró la vacación de una aprobada, anular sólo cambia el estado.
6. **Efecto en el registro directo:** ninguno en la forma; `CreateVacationHandler` y `DeleteVacationHandler` pasan por
   `VacationRegistrar` sin cambiar comportamiento (las pruebas de `PayrollVacationsApiTests` siguen verdes sin tocarlas).

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
|---|---|
| Transiciones con actor y versión | `src/Modules/Payroll/Modules.Payroll.Domain/PayrollPeriod.cs` (`Approve`, `ApprovedBy`/`ApprovedByName`/`ApprovedAt`), `src/Modules/Payroll/Modules.Payroll.Domain/LeaveRequest.cs` (`Cancel`) |
| Pruebas de la entidad | `tests/Modules/Payroll/Modules.Payroll.UnitTests/LeaveRequestTests.cs`, `PayrollPeriodTests.cs` |
| Servicio extraído | `src/Modules/Payroll/Modules.Payroll.Application/VacationLocks.cs`, `VacationRules.cs` |
| Registrar / borrar vacaciones | `src/Modules/Payroll/Modules.Payroll.Application/SaveVacation.cs` (`CreateVacationHandler`), `DeleteVacation.cs` |
| Escritura con `If-Match` sobre una solicitud | `src/Modules/Payroll/Modules.Payroll.Application/CancelLeaveRequest.cs` |
| Motivo obligatorio y cuerpo anulable | `ReopenRequestValidator` y `ReopenPeriodHandler` en `src/Modules/Payroll/Modules.Payroll.Application/PeriodTransitions.cs`; `ReopenPeriodAsync` en `PayrollEndpoints.cs` |
| Bandeja paginada con filtro | `src/Modules/ApiAccess/Modules.ApiAccess.Application/ListApiKeyRequests.cs` |
| Actor en el DTO | `ActorDto` (`PayrollDtos.cs`) y `PeriodComposer.ActorOf` |
| Composer compartido | `src/Modules/Payroll/Modules.Payroll.Application/MyRequestsComposer.cs` |
| Método nuevo del puerto Hr y su adaptador | `IPayrollHrDirectory.ListPaymentsAsync` / `src/Bootstrapper/PayrollHrDirectory.cs`; prueba en `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollHrDirectoryTests.cs`; decorador `StrippingHrDirectory` en `PayrollApiSeeds.cs` |
| FK interna modelada en EF | `PayrollDbContext` (`absence.HasOne<Absence>()…`, `result.HasOne<PayrollPeriod>()…`) |
| Repositorio | `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/LeaveRequestRepository.cs` |
| Pruebas de persistencia | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollPersistenceTests.cs` (`ARejectionReasonOnAPendingRequestViolatesTheCheck`, `ALeaveRequestRoundTripsItsFields`) |
| Pruebas de API con quincena liquidada y aprobada | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollVacationsApiTests.cs` (`TransitionAsync`, `AnApprovedPayingQuincenaBlocksMovingTheEnd`, `ALiquidatedQuincenaItReachesGetsOutdated`) |
| Escena de empleada vinculada y evidencia | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollLeaveRequestsApiTests.cs` (`NewSceneAsync`, `ApiEvidence.WriteAsync`), `PayrollApiSeeds.HireLinkedAsync` |
| Validador y su prueba | `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestValidators.cs`, `tests/Modules/Payroll/Modules.Payroll.UnitTests/LeaveRequestValidatorsTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones: BFF (motivo en el DTO, colecciones de tamaño fijo completas —`counts`—, enums con su nombre), aislamiento
  de tenant en doble capa (ruta + `PayrollAuthorization`; 403 otro tenant, 404 `not_found` id ajeno o inexistente), validador de
  FluentValidation para el 422 con `errors`, ningún status armado a mano, auditoría por outbox en la misma transacción, ninguna prueba
  que mire sólo el status HTTP.
- `CLAUDE.md` § Reglas duras: el `Up` de `AddLeaveRequestReview` no borra datos (sólo agrega; se revisa y se informa antes del merge),
  TDD con RED y GREEN literales, no inventar (`payroll.request.not_approved` va como desviación), commits con `Session:` y
  `Co-Authored-By:`, `docs/estado.md` no se toca en la rama.
- `CLAUDE.md` § Gotchas: `.cs` con la herramienta de edición, rutas absolutas del worktree, `git status --short` también en el checkout
  principal, `dotnet build | tail` esconde el exit code, `Api.exe` bloquea el build.
- `CLAUDE.md` § Verificación y § Ejecución por bloques: integración filtrada por nombre con `-e DOCKER_HOST=npipe://./pipe/kiri`, la
  clase completa una vez por bloque, el gate no lo corre el implementador.
- `.claude/rules/pruebas-y-entorno-local.md`: reglas puras en `*.UnitTests`; host con Postgres sólo para HTTP y base; stub de auth con
  permisos explícitos; datos de seed.
- `.claude/rules/build-y-despliegue.md`: `dotnet ef migrations add AddLeaveRequestReview --project src/Modules/Payroll/Modules.Payroll.Infrastructure --context PayrollDbContext -o Persistence/Migrations`;
  aditiva (expand): un pod viejo no nombra las columnas nuevas y son anulables.
- `.claude/rules/tenancy-y-servicios.md` § «Eliminar una empresa»: no hay tabla nueva; la FK `SET NULL` interna no cambia el orden de
  la purga (se comprueba con `PayrollTenantDataPurgerTests` sembrando una aprobada).
- `.claude/rules/sql-entre-modulos.md` y `.claude/rules/companies.md`: no aplican más allá de confirmar que no se agrega SQL crudo ni FK
  a otro módulo (la FK nueva apunta a `payroll.vacations`).
- `.claude/rules/rrhh.md`: no aplica (no se toca `src/Modules/Hr/**`; el adaptador de Bootstrapper sólo usa
  `IEmployeeRepository.ListByIdsAsync`, que ya existe).
- `qcode-dev-ai` `docs/atajos.md` y `docs/evidencia.md`.

## 5. Archivos

Producción:

- `src/Modules/Payroll/Modules.Payroll.Domain/LeaveRequest.cs` — `VacationId`, `Reviewed*`, `Annulled*`, `Approve`, `Reject`, `Annul`, `CanBeApprovedBy`, `MaxRejectionReasonLength`.
- `src/Modules/Payroll/Modules.Payroll.Domain/PayrollErrorCodes.cs` — `RequestSelfApproval`, `RequestNotApproved`.
- `src/Modules/Payroll/Modules.Payroll.Application/VacationRegistrar.cs` (nuevo) — `VacationDraft`, `RegisterAsync`, `RemoveAsync`.
- `src/Modules/Payroll/Modules.Payroll.Application/SaveVacation.cs` — `CreateVacationHandler` usa el registrador; `BusinessDaysOf` con `int?`.
- `src/Modules/Payroll/Modules.Payroll.Application/DeleteVacation.cs` — usa `RemoveAsync`.
- `src/Modules/Payroll/Modules.Payroll.Application/VacationRules.cs` — `ProjectReturnDateAsync` y la lectura de festivos compartida.
- `src/Modules/Payroll/Modules.Payroll.Application/PayrollLinkedEmployees.cs` — `FindAsync`; `RequireAsync` lo usa.
- `src/Modules/Payroll/Modules.Payroll.Application/IPayrollHrDirectory.cs` — `ListEmployeeNamesAsync`, `HrEmployeeName`.
- `src/Bootstrapper/PayrollHrDirectory.cs` — implementación con `ListByIdsAsync`.
- `src/Modules/Payroll/Modules.Payroll.Application/ILeaveRequestRepository.cs` — `SearchAsync`, `CountByStatusAsync`, `LeaveRequestSearch`.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/LeaveRequestRepository.cs` — las dos lecturas acotadas al tenant.
- `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestInbox.cs` (nuevo) — `LeaveRequestInboxView`, `LeaveRequestInboxViews`, `LeaveRequestInboxPaging`.
- `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestReviewDtos.cs` (nuevo) — `LeaveRequestRejectRequest`, `LeaveRequestInboxDto`, `LeaveRequestInboxItemDto`, `LeaveRequestInboxCountsDto`, `LeaveRequestDetailDto`, `LeaveRequestReviewCanDto`, con notas BFF.
- `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestValidators.cs` — `LeaveRequestRejectRequestValidator`.
- `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestReviewComposer.cs` (nuevo) — items, conteos y detalle.
- `src/Modules/Payroll/Modules.Payroll.Application/GetLeaveRequestInbox.cs` (nuevo) — consulta y handler de la bandeja.
- `src/Modules/Payroll/Modules.Payroll.Application/GetLeaveRequest.cs` (nuevo) — consulta y handler del detalle.
- `src/Modules/Payroll/Modules.Payroll.Application/ReviewLeaveRequest.cs` (nuevo) — comandos y handlers de `approve`, `reject` y `annul`.
- `src/Modules/Payroll/Modules.Payroll.Application/PayrollAuditActions.cs` — `LeaveRequestApproved`, `LeaveRequestRejected`, `LeaveRequestAnnulled`.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollDbContext.cs` — columnas, CK, índices y FK en `ConfigureLeaveRequest`.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/Migrations/<ts>_AddLeaveRequestReview.cs` y `.Designer.cs` (generados) — columnas, CK, índices, FK.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/Migrations/PayrollDbContextModelSnapshot.cs` (generado).
- `src/Modules/Payroll/Modules.Payroll.Api/PayrollEndpoints.cs` — `MapLeaveRequests` con las cinco rutas.
- `src/Bootstrapper/Registration/PayrollRegistration.cs` — `VacationRegistrar`, `LeaveRequestReviewComposer` y los cinco handlers.
- `README.md` — sección «Nómina: revisión de solicitudes» tras «Nómina: solicitudes del empleado» (rutas, permiso, vistas, campos, reglas, códigos); en esta última, que `approve` registra la vacación y que el empleado ve `rejectionReason`.

Pruebas:

- `tests/Modules/Payroll/Modules.Payroll.UnitTests/LeaveRequestTests.cs` — transiciones nuevas.
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/LeaveRequestValidatorsTests.cs` — validador de rechazo.
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/LeaveRequestInboxTests.cs` (nuevo) — vistas y paginación.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` — línea `Modules.Payroll.Application.LeaveRequestRejectRequestValidator | . | rejectionReason` (una por cadena `RuleFor`, en orden alfabético).
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollPersistenceTests.cs` — ida y vuelta de la revisión, FK `SET NULL`, CK.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollHrDirectoryTests.cs` — `ListEmployeeNamesAsync`.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollApiSeeds.cs` — `StrippingHrDirectory` delega el método nuevo; escena de empleada vinculada extraída (`LeaveScene`, `NewLeaveSceneAsync`).
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollLeaveRequestsApiTests.cs` — usa la escena extraída, sin cambio de casos.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollLeaveReviewApiTests.cs` (nuevo) — las cinco rutas, errores, auditoría y evidencia.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollTenantDataPurgerTests.cs` — siembra además una solicitud aprobada.

## 6. Pasos

Tres bloques, un implementador por bloque, un commit por paso. RED de compilación con la salida del build; la integración se corre
filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`, `-e DOCKER_HOST=npipe://./pipe/kiri`) y la clase completa una vez al
final del bloque. El gate no lo corre el implementador. Nombres de prueba sin guiones bajos (CA1707).

Fechas de las escenas (reloj `2026-12-13T15:00Z`, domingo; `restDays: ["Saturday", "Sunday"]`; festivos de Colombia 2026): del lunes 14
al viernes 18 son 5 días hábiles y regresa el lunes 21; del 14 al jueves 24 son 9 y regresa el lunes 28 (el 25 es festivo); del 16 al 24
son 7. Alta 2025-06-13 → 22,5 disponibles; alta 2026-06-13 → 7,5. La quincena que paga lo de esas fechas es la del 1 al 15 de
diciembre (`ensure-current` con el reloj del 13). Los valores esperados son literales resueltos a mano, nunca calculados en la prueba.

### Bloque A — dominio, validación y reglas puras

**A1. Transiciones de `LeaveRequest` (criterios 1, 3 y 4, en unitario).**
RED: en `LeaveRequestTests`:
- `ApprovingAPendingRequestApprovesIt`: `Status Approved`, `VacationId` el pasado, `ReviewedBy`/`ReviewedByName`/`ReviewedAt` del actor y
  `now`, `Version 2`.
- `ApprovingYourOwnRequestThrowsSelfApproval`: `reviewerEmployeeId == EmployeeId` → `PayrollDomainException`
  `Code == "payroll.request.self_approval"`; el estado sigue `Pending` y `Version 1`.
- `ApprovingWithoutAFileOfYourOwnIsAllowed`: `reviewerEmployeeId null` → `Approved`.
- `ApprovingOrRejectingANonPendingRequestThrowsNotPending` (Theory: cancelada, aprobada, rechazada) → `payroll.request.not_pending`.
- `RejectingStoresTheTrimmedReason`: `"  Cierre de inventario  "` → `"Cierre de inventario"`, `Status Rejected`, `Reviewed*`.
- `RejectingWithoutAValidReasonThrows` (Theory: `""`, `"   "`, 501 caracteres) → `ArgumentException`.
- `AnnullingAnApprovedRequestAnnulsIt`: `Status Annulled`, `VacationId null`, `Annulled*`, `Reviewed*` intactos, `Version 3`.
- `AnnullingANonApprovedRequestThrowsNotApproved` (Theory: pendiente, rechazada, cancelada) → `payroll.request.not_approved`.
- `OnlyAPendingRequestOfSomeoneElseCanBeApprovedBy`: `CanBeApprovedBy(otro)` true en pendiente; false con el propio, y false en
  aprobada.
RED = no compila. GREEN: § Modelo y los dos códigos.

**A2. Validador del rechazo (criterio 2, en unitario).**
RED: en `LeaveRequestValidatorsTests`, `TheRejectionNeedsAReason` (Theory: `null`, `""`, `"   "`, 501 caracteres, `"a\0b"` → un error con
`PropertyName == "RejectionReason"`) y `AReasonOf500Passes`. RED = no compila.
GREEN: `LeaveRequestRejectRequest`, `LeaveRequestRejectRequestValidator` (§ Contrato). Correr `ValidationErrorKeyTests.EveryValidatorRuleKeepsItsHttpKey`:
RED con la línea que falta (salida literal); GREEN agregando `Modules.Payroll.Application.LeaveRequestRejectRequestValidator | . | rejectionReason`
al snapshot.

**A3. Vistas y paginación de la bandeja.**
RED: `LeaveRequestInboxTests`:
- `WithoutAViewItIsPending` (`null` y `""` → `[Pending]`).
- `EachViewGivesItsStatuses` (Theory: `Pending` → `[Pending]`; `Approved` → `[Approved]`; `Rejected` → `[Rejected]`; `Cancelled` →
  `[Cancelled, Annulled]`).
- `AnUnknownViewIs422OnView` (Theory: `"Annulled"`, `"pending"`, `"Todas"`) → `ValidationException` con error en `view`.
- `ThePageSizeIsNormalized` (Theory: 0 → 25; 30 → 30; 500 → 100) y `ThePageIsAtLeastOne` (0 → 1, -3 → 1).
RED = no compila. GREEN: `LeaveRequestInbox.cs`.
Al final del bloque: `Modules.Payroll.UnitTests` completo y `ValidationErrorKeyTests`.

### Bloque B — persistencia, puerto Hr y registrador

**B1. Columnas, CK, índices y FK.**
RED: en `PayrollPersistenceTests`:
- `AReviewedRequestRoundTripsItsReview`: una solicitud aprobada (con una `Vacation` guardada) vuelve con `VacationId`, `Reviewed*`; una
  anulada con `Annulled*`.
- `DeletingTheVacationOfAnApprovedRequestLeavesItWithoutVacation`: borrar la `Vacation` deja la solicitud `Approved` con
  `VacationId null` (FK `SET NULL`).
- `ARejectedRequestWithoutReasonViolatesTheCheck` (`INSERT` crudo `status 'Rejected'`, `rejection_reason NULL`, `reviewed_at` puesto →
  `CK_leave_requests_rejected_reason`).
- `AVacationOnAPendingRequestViolatesTheCheck` (`INSERT` crudo `status 'Pending'` con `vacation_id` → `CK_leave_requests_vacation`).
- `AnApprovedRequestWithoutReviewViolatesTheCheck` (`CK_leave_requests_reviewed`).
RED = no compila. GREEN: `ConfigureLeaveRequest` (§ Base de datos); `dotnet ef migrations add AddLeaveRequestReview …`; revisar que el
`Up` sólo agregue. Correr también `ALeaveRequestRoundTripsItsFields` y `ARejectionReasonOnAPendingRequestViolatesTheCheck` (rebanada 3).

**B2. Búsqueda y conteos del repositorio.**
RED: en `PayrollPersistenceTests`, `TheInboxSearchFiltersOrdersAndPages`: en un tenant, tres pendientes con `CreatedAt` distintos, una
aprobada, una cancelada y una anulada, y una pendiente en otro tenant; `SearchAsync([Pending], OldestFirst: true, page 1, size 2)` →
las dos más viejas en orden y `Total 3`; página 2 → la tercera; `[Cancelled, Annulled]` → dos, la de `UpdatedAt` más reciente primero;
`CountByStatusAsync` → `Pending 3, Approved 1, Cancelled 1, Annulled 1`, sin la del otro tenant. RED = no compila.
GREEN: `LeaveRequestSearch`, `SearchAsync` (`OldestFirst` → `CreatedAt` asc; si no, `UpdatedAt` desc; empate por `Id`; `Skip/Take`),
`CountByStatusAsync` (`GroupBy`).

**B3. Nombres desde Hr.**
RED: en `PayrollHrDirectoryTests`, `ListEmployeeNamesGivesOnlyThoseOfTheTenant`: dos empleados del tenant y uno de otro → los dos con
`FirstName`/`LastName` de la siembra; el ajeno no sale. RED = no compila.
GREEN: `HrEmployeeName`, `ListEmployeeNamesAsync` en el puerto y en `PayrollHrDirectory`; `StrippingHrDirectory` delega.

**B4. `VacationRegistrar` (sin cambio de comportamiento).**
Prueba que protege: `PayrollVacationsApiTests` entera, sin tocarla (crear, compensadas, externas, solapamiento, bloqueo por huella,
quincena desactualizada, borrar). Antes del refactor se corre la clase y se guarda el resumen; después, el mismo resultado.
Cambio: `VacationDraft`, `VacationRegistrar.RegisterAsync/RemoveAsync`; `CreateVacationHandler` y `DeleteVacationHandler` lo usan;
`BusinessDaysOf(kind, origin, int? typedBusinessDays, facts)`; registro en `PayrollRegistration`. También `PayrollLinkedEmployees.FindAsync`
(`RequireAsync` pasa a `await FindAsync(…) ?? throw`) y `VacationRules.ProjectReturnDateAsync` con la lectura de festivos extraída;
`PayrollLeaveRequestsApiTests` (que pasa por `RequireAsync` y `CheckRequestAsync`) sigue verde.
Al final del bloque: `PayrollPersistenceTests`, `PayrollHrDirectoryTests`, `PayrollVacationsApiTests` y `PayrollLeaveRequestsApiTests` completas.

### Bloque C — casos de uso, rutas, evidencia y documentación

**C0. Escena compartida.** Mover a `PayrollApiSeeds` la escena de `PayrollLeaveRequestsApiTests` (`LeaveScene(PayrollTenant Tenant,
SeededSetup Setup, Guid EmployeeId, Guid ContractId, HttpClient Employee)`, `NewLeaveSceneAsync(PayrollApiFixture, string startDate,
string contractType)` con el reloj en `2026-12-13T15:00Z`); esa clase pasa a usarla y sigue verde (filtrada a la clase). En
`PayrollLeaveReviewApiTests` el revisor es `scene.Tenant.Client("payroll.request.manage")` y RRHH `scene.Tenant.Payroll`. Helpers
privados: pedir (`POST /my/requests` con la empleada, nunca SQL), `ApproveAsync(id, version)`, `RejectAsync`, `AnnulAsync`,
`LiquidateAndApproveTheQuincenaAsync` (como `TransitionAsync` de `PayrollVacationsApiTests`).

**C1. Bandeja (`GET /requests`).**
RED: `TheInboxListsPendingRequestsWithTheirMarks` — alta 2026-06-13 (7,5); la empleada pide del 14 al 15 (2 días) y luego del 16 al 24
(7 días, supera: 7 > 7,5 − 2) → `GET /requests` → 200 con `items` en ese orden (la más vieja primero), cada una con `employeeName` (el
nombre de `HireBody`, literal), `companyName "Comercializadora QEP S.A.S."`, `days` 2 y 7, `exceedsBalance` `false` y `true`,
`hasAttachment false`, `createdAt`, `version 1`, `can { approve: true, reject: true, annul: false }`; `total 2`, `page 1`, `pageSize 25`,
`counts { pending: 2, approved: 0, rejected: 0, cancelled: 0 }`. Evidencia `PayrollLeaveReview_bandeja_pendientes.json`. Compila y
falla por ruta (salida literal).
GREEN: `GetLeaveRequestInboxQuery/Handler`, DTOs, `LeaveRequestReviewComposer` (items y conteos), ruta
`group.MapGet("/requests", …).RequireAuthorization(PayrollPermissions.RequestManage).Produces<LeaveRequestInboxDto>().ProducesProblem(403).ProducesProblem(422)`
con `view`, `page`, `pageSize` de la query; registros.
Casos que se suman uno a uno:
- `TheInboxPagesAndCountsEveryView`: tres pedidas, `pageSize=2&page=2` → un item, `total 3`.
- `AnUnknownViewIs422OnView` (`view=Todas` → `errors.view`).
- `TheInboxOfAnotherTenantIs403` y `WithoutRequestManageIs403` (cliente con sólo `payroll.request.own`, las cinco rutas en Theory).

**C2. Detalle (`GET /requests/{id}`).**
RED: `TheDetailGivesWhatTheReviewNeeds` — alta 2025-06-13, pide del 14 al 18 con nota «Viaje familiar» → 200 con los campos del item y
`notes "Viaje familiar"`, `returnDate "2026-12-21"`, `availableDays 22.5`, `availableAfterDays 17.5`, `reviewedBy null`,
`annulledBy null`, `rejectionReason null`. Evidencia `PayrollLeaveReview_detalle_solicitud.json`. Compila y falla por ruta.
GREEN: `GetLeaveRequestQuery/Handler`, `composer.DetailAsync`, ruta `MapGet("/requests/{requestId:guid}")` con 403/404.
Casos: `TheDetailOfAnExceedingRequestGoesNegative` (alta 2026-06-13, del 14 al 24 → `availableDays 7.5`, `availableAfterDays -1.5`,
`returnDate "2026-12-28"`, `exceedsBalance true`); `AnUnknownRequestIs404NotFound` (id nuevo y el id de una solicitud de otro tenant
pedido con la ruta del propio, como lo dejen los permisos del stub → `payroll.request.not_found`).

**C3. Aprobar (criterios 1, 3 y 5).**
RED: `ApprovingRegistersTheVacationAndLowersTheBalance` — alta 2025-06-13, pide del 14 al 18; `approve` con `If-Match: "1"` → 200,
`status "Approved"`, `version 2`, `reviewedBy.subjectId` = el del revisor y `displayName` su nombre de siembra, `reviewedAt` = el reloj,
`can { approve: false, reject: false, annul: true }`, `availableAfterDays null`, `availableDays 17.5`, `returnDate "2026-12-21"`. Luego:
RRHH `GET …/companies/{companyId}/employees/{employeeId}/vacations` → una vacación `origin "Qep"`, `kind "Enjoyed"`, del 14 al 18,
`businessDays 5`, `returnDate "2026-12-21"`; la empleada `GET /my/requests` → la solicitud `Approved`, `can.cancel false`, saldo
`takenDays 5`, `availableDays 17.5`, `pendingDays 0`; `CountAuditEntriesAsync` = 1 para `payroll.leave_request.approved` (id de la
solicitud) y para `payroll.vacation.created` (id de la vacación). Evidencia `PayrollLeaveReview_aprueba_registra_vacaciones.json`.
Compila y falla por ruta.
GREEN: `ApproveLeaveRequestCommand/Handler` (§ Casos de uso), auditorías, ruta
`MapPost("/requests/{requestId:guid}/approve")` con `IfMatchOf` y 403/404/409/412/422/428.
Casos uno a uno:
- `ApprovingInAnApprovedQuincenaIs422AndStaysPending` (criterio 1): pide del 14 al 18; RRHH hace `ensure-current`, liquida y aprueba la
  quincena del 1 al 15; `approve` → 422 `payroll.period.not_editable`; el detalle sigue `Pending`, `version 1`; RRHH ve la lista de
  vacaciones vacía. Evidencia `PayrollLeaveReview_aprobar_quincena_aprobada_422.json`.
- `ApprovingOverARegisteredVacationIs409AndStaysPending` (criterio 1): pide del 14 al 18; RRHH registra del 16 al 17 (`origin "Qep"`)
  por su ruta; `approve` → 409 `payroll.vacation.overlap`; sigue `Pending`. Evidencia `PayrollLeaveReview_aprobar_cruce_409.json`.
- `ApprovingAfterHrEndedTheContractIs422OutsideContract`: pide del 14 al 18; RRHH termina el contrato el 2026-12-16; `approve` → 422
  `payroll.vacation.outside_contract`; sigue `Pending`.
- `ApprovingYourOwnRequestIs422SelfApproval` (criterio 3): cliente con el sujeto de la empleada y `payroll.request.own` +
  `payroll.request.manage`; su `GET /requests/{id}` trae `can.approve false`; `approve` → 422 `payroll.request.self_approval`; sigue
  `Pending`. Evidencia `PayrollLeaveReview_aprobar_propia_422.json`.
- `ApprovingTwiceIs422NotPending` (segundo `approve` con `If-Match: "2"`).
- `ApprovingOutdatesALiquidatedQuincenaItReaches`: quincena liquidada sin aprobar; `approve` → 200 y el período queda `outdated true`.
- `ApprovingAnExceedingRequestIsAllowed`: alta 2026-06-13, del 14 al 24 → 200; saldo `availableDays -1.5`.
- `ApprovingWithAStaleVersionIs412` (`If-Match: "7"`), `ApprovingWithoutIfMatchIs428`.

**C4. Rechazar (criterio 2).**
RED: `RejectingWithoutReasonIs422` — pide del 14 al 18; `reject` con `If-Match: "1"` y cuerpo `{}`, con `{ "rejectionReason": "   " }` y
sin cuerpo → 422 `validation.failed` con `errors.rejectionReason`; el detalle sigue `Pending`. Evidencia (la de cuerpo `{}`)
`PayrollLeaveReview_rechazar_sin_motivo_422.json`. Compila y falla por ruta.
GREEN: `RejectLeaveRequestCommand/Handler`, ruta `MapPost("/requests/{requestId:guid}/reject")` con
`Accepts<LeaveRequestRejectRequest>`, cuerpo anulable completado como `ReopenPeriodAsync`, 403/404/412/422/428.
Casos:
- `RejectingStoresTheReasonAndFreesTheDays`: `{ "rejectionReason": "Cierre de inventario" }` → 200 `status "Rejected"`,
  `rejectionReason "Cierre de inventario"`, `reviewedBy`, `can` todo `false`; la empleada ve `rejectionReason` y `pendingDays 0`; RRHH no
  tiene vacaciones; auditoría `payroll.leave_request.rejected` = 1; la empleada puede pedir las mismas fechas → 201. Evidencia
  `PayrollLeaveReview_rechaza_con_motivo.json`.
- `ARejectionReasonOver500Is422`, `RejectingANonPendingIs422NotPending`, `RejectingWithAStaleVersionIs412`.

**C5. Anular (criterios 4 y 5).**
RED: `AnnullingRemovesTheVacationAndLeavesItAnnulled` — pide del 14 al 18, se aprueba; `annul` con `If-Match: "2"` → 200
`status "Annulled"`, `version 3`, `annulledBy`/`annulledAt` del revisor y el reloj, `reviewedBy` intacto, `can` todo `false`; RRHH ve la
lista de vacaciones vacía; la empleada ve saldo `takenDays 0`, `availableDays 22.5`, `pendingDays 0`; auditoría
`payroll.leave_request.annulled` = 1 y `payroll.vacation.deleted` = 1 (id de la vacación); la bandeja `view=Cancelled` la trae con
`status "Annulled"` y `counts.cancelled 1`; la empleada puede pedir las mismas fechas → 201. Evidencia
`PayrollLeaveReview_anula_aprobada.json`. Compila y falla por ruta.
GREEN: `AnnulLeaveRequestCommand/Handler`, ruta `MapPost("/requests/{requestId:guid}/annul")` con 403/404/412/422/428.
Casos:
- `AnnullingInAnApprovedQuincenaIs422AndChangesNothing` (criterio 4): aprobada; RRHH liquida y aprueba la quincena del 1 al 15; `annul`
  → 422 `payroll.period.not_editable`; el detalle sigue `Approved`, `version 2`; la vacación sigue en la lista de RRHH. Evidencia
  `PayrollLeaveReview_anular_quincena_aprobada_422.json`.
- `AnnullingAPendingRequestIs422NotApproved`.
- `AnnullingAfterHrDeletedTheVacationOnlyAnnuls`: aprobada; RRHH borra la vacación por su ruta (200, lo que no cambia); el detalle sigue
  `Approved`; `annul` → 200 `Annulled`; sin auditoría `payroll.vacation.deleted` nueva.
- `TheViewsSeparateEachDecision`: una aprobada, una rechazada, una cancelada por la empleada y una anulada → `view=Approved` 1,
  `view=Rejected` 1, `view=Cancelled` 2 (`Cancelled` y `Annulled`), `counts { pending: 0, approved: 1, rejected: 1, cancelled: 2 }`.
- `AnnullingWithAStaleVersionIs412`, `AnnullingWithoutIfMatchIs428`.

**C6. Purga con una aprobada.** En `PayrollTenantDataPurgerTests.SeedAsync`, la solicitud ya sembrada se aprueba por la ruta (con el
cliente `payroll.request.manage`); `ThePurgeLeavesNoPayrollRowOfTheTenantAndKeepsTheOtherOne` sigue verde (la FK `SET NULL` no frena el
orden de la purga). Si falla, se corrige el purgador, no la prueba.

**C7. Documentación.** `README.md`: sección «Nómina: revisión de solicitudes» (cinco rutas, permiso, `view` y su mapeo, paginación,
campos de la bandeja y del detalle, reglas de aprobar/rechazar/anular, auditoría y la tabla de códigos de § 2); en «Nómina: solicitudes
del empleado», que `approve` registra la vacación y que `rejectionReason` se llena al rechazar.
Al final del bloque: `PayrollLeaveReviewApiTests`, `PayrollLeaveRequestsApiTests`, `PayrollVacationsApiTests`,
`PayrollVacationBalanceApiTests` y `PayrollTenantDataPurgerTests` completas.

Evidencia (diez archivos, cada uno con `ApiEvidence.WriteAsync(nombre, response.RequestMessage!, cuerpo, response)` —cuerpo `null` en los
`GET` y en `approve`/`annul`—, contrato `{ prueba, peticion, respuesta }` de `docs/evidencia.md`, en `TestResults/evidencia`, sólo datos
de seed):

| Archivo | Prueba que lo deja |
|---|---|
| `PayrollLeaveReview_bandeja_pendientes.json` | `PayrollLeaveReviewApiTests.TheInboxListsPendingRequestsWithTheirMarks` |
| `PayrollLeaveReview_detalle_solicitud.json` | `PayrollLeaveReviewApiTests.TheDetailGivesWhatTheReviewNeeds` |
| `PayrollLeaveReview_aprueba_registra_vacaciones.json` | `PayrollLeaveReviewApiTests.ApprovingRegistersTheVacationAndLowersTheBalance` |
| `PayrollLeaveReview_aprobar_quincena_aprobada_422.json` | `PayrollLeaveReviewApiTests.ApprovingInAnApprovedQuincenaIs422AndStaysPending` |
| `PayrollLeaveReview_aprobar_cruce_409.json` | `PayrollLeaveReviewApiTests.ApprovingOverARegisteredVacationIs409AndStaysPending` |
| `PayrollLeaveReview_aprobar_propia_422.json` | `PayrollLeaveReviewApiTests.ApprovingYourOwnRequestIs422SelfApproval` |
| `PayrollLeaveReview_rechazar_sin_motivo_422.json` | `PayrollLeaveReviewApiTests.RejectingWithoutReasonIs422` |
| `PayrollLeaveReview_rechaza_con_motivo.json` | `PayrollLeaveReviewApiTests.RejectingStoresTheReasonAndFreesTheDays` |
| `PayrollLeaveReview_anula_aprobada.json` | `PayrollLeaveReviewApiTests.AnnullingRemovesTheVacationAndLeavesItAnnulled` |
| `PayrollLeaveReview_anular_quincena_aprobada_422.json` | `PayrollLeaveReviewApiTests.AnnullingInAnApprovedQuincenaIs422AndChangesNothing` |

Cobertura de criterios: 1 → A1 (`ApprovingAPendingRequestApprovesIt`) y C3 (`ApprovingRegistersTheVacationAndLowersTheBalance`,
`ApprovingInAnApprovedQuincenaIs422AndStaysPending`, `ApprovingOverARegisteredVacationIs409AndStaysPending`); 2 → A2
(`TheRejectionNeedsAReason`) y C4 (`RejectingWithoutReasonIs422`); 3 → A1 (`ApprovingYourOwnRequestThrowsSelfApproval`) y C3
(`ApprovingYourOwnRequestIs422SelfApproval`); 4 → A1 (`AnnullingAnApprovedRequestAnnulsIt`) y C5
(`AnnullingRemovesTheVacationAndLeavesItAnnulled`, `AnnullingInAnApprovedQuincenaIs422AndChangesNothing`); 5 → C3 y C5 (las cuentas de
`audit.entries` de aprobar y anular).

## 7. Atajos prohibidos

- Despachar `CreateVacationCommand`/`DeleteVacationCommand` desde los handlers nuevos, o copiar sus pasos en vez de extraer
  `VacationRegistrar`; o cambiar el comportamiento del registro directo al extraerlo.
- Registrar la vacación con `VacationRules.CheckRequestAsync` (sin liquidabilidad) en vez de `CheckAsync` completo, o saltarse
  `VacationLocks` al aprobar o anular.
- Guardar la solicitud y la vacación en dos `SaveChangesAsync`, o cambiar el estado antes de que pasen las reglas y el bloqueo.
- Anular buscando la vacación por fechas en vez de por `VacationId`.
- Saltarse `PayrollAuthorization` en el handler porque la ruta ya exige el permiso, o responder 404 a otro tenant (es 403).
- Comprobar `self_approval` sólo en la pantalla (`can.approve`) y no en `Approve`.
- Armar 409, 412, 422 o 428 a mano en vez de `PayrollDomainException`, `PayrollSupport.EnsureVersion`, `ValidationException` y
  `PayrollIfMatch`.
- Leer nombres con `ListPaymentsAsync` o con SQL crudo a `hr.employees`.
- Escribir la migración o la FK a mano en vez de `dotnet ef`, o un `Up` que borre o reescriba datos.
- Omitir conteos en cero o calcular en la pantalla `availableAfterDays`, `returnDate` o el conteo de pestañas.
- Adelantar el soporte (`fileId`, nombre del archivo) de la rebanada 5.
- Pruebas tautológicas: días, fechas de regreso y saldos esperados son literales de § 6.
- Sembrar solicitudes, aprobaciones o vacaciones con SQL en las pruebas de API (el `INSERT` crudo sólo en las pruebas de CK).
- Probar sólo el status HTTP: cada caso afirma estado, versión, vacación en nómina, saldo y auditoría según corresponda.
- Evidencia tomada a mano (un `curl` o una captura del agente).
- Datos reales en un `.json`: sólo datos de seed.
- Editar `.cs` con `Set-Content`/`Out-File`, o tocar `docs/estado.md` en la rama.

## 8. Lo que queda al criterio del implementador

- Textos de comentarios, `<summary>` y mensajes en español tuteando (los de validación pueden ajustarse manteniendo el campo de
  `errors`), y el mensaje en inglés de las excepciones.
- Si `LeaveRequestReviewComposer` arma el item y el detalle con un solo método privado, y si la lectura de nombres y compañías de la
  página va en una o dos consultas, siempre acotadas al tenant.
- Cómo se guarda el resumen de `PayrollVacationsApiTests` antes y después del refactor de B4 (salida literal en la evidencia del
  commit).
- Nombres de helpers privados de las pruebas y cómo arman las escenas, sin duplicar lo que ya esté en `PayrollApiSeeds`/`PayrollApiHarness`.
- El orden de las líneas nuevas dentro de `PayrollRegistration`, `PayrollAuditActions` y `MapLeaveRequests`, respetando el de los vecinos.

Decisiones abiertas del owner: ninguna que frene la rebanada. Se reporta una a confirmar sin bloquear: si la mesa `7a-anular-aprobada`
pide un motivo de anulación, no está en el contrato y no se construye aquí (entraría como columna anulable y un validador, sin deshacer
nada). Las reglas tomadas en el spec van en «Desviaciones», punto 5.
