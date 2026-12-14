# Vacaciones compensadas en dinero, pedidas por el empleado

Tarjeta: <https://trello.com/c/WeBX8ljn> · Rama: `feature/payroll-compensated-vacation` · Clase: compleja · Fecha: 2026-12-14

Pedido literal (tarjeta): «El empleado pide que le paguen en dinero parte de sus vacaciones (art. 189 CST)».

Contrato aprobado por el owner (2026-12-13, <https://trello.com/c/ITycnRyH>):

- Las mismas rutas de solicitudes. `type` = `CompensatedVacation` con `compensatedDays` (nulo en los demás tipos).
- Errores: 422 `payroll.request.compensation_exceeds_half` en `compensatedDays`, los `payroll.vacation.*` al aprobar.
- Al aprobar queda en nómina como vacaciones compensadas, con las reglas que ya existen.

La tarjeta frontend que habilita (<https://trello.com/c/xJOBU9Fw>) pide: el diálogo muestra el disponible y el máximo que se puede
pedir («Tienes 12 días disponibles; puedes compensar hasta 6.»); el error de exceder la mitad va en el campo; la lista y la bandeja
distinguen las compensadas de las disfrutadas. El diálogo de la mesa `3c` no tiene campo de fecha: sólo «Días a compensar» y la nota.

## 1. Qué y por qué

Criterios de aceptación (copiados de la tarjeta):

1. Pedir hasta la mitad del disponible se acepta; más responde 422.
2. Aprobar registra las vacaciones compensadas y el saldo baja esos días.

Fuera de esta rebanada: avisos (7). Habilita: <https://trello.com/c/xJOBU9Fw>.

Prototipo: https://claude.ai/artifact/9aLugfXb6u3tkA2YrKqRcq, mesa `3c-compensar-vacaciones`.

Necesidad: https://trello.com/c/ITycnRyH. Rebanada 6 de 7.

Evidencia: API

## 2. Diseño

### Términos

| Término | En código | Nota |
|---|---|---|
| **Saldo de vacaciones** | `VacationBalance` (saldo inicial), `VacationBalanceDto` (lo que se muestra), `VacationBalanceCalculator` | Ya está en `docs/glosario.md` (línea 65): no se agrega. Gana `compensableDays` en su DTO. |
| **Solicitud** | `LeaveRequest` | Ya está; gana el tipo `CompensatedVacation` y `CompensatedDays`. |
| **Empleado** | `employeeId` (ficha de Hr) | Ya está. |
| Vacaciones compensadas | `Vacation` con `Kind = VacationKind.Compensated` y `CompensatedDays` | Existen desde el spec 2026-12-03 (registro directo de RRHH); no es término nuevo del glosario. |

### Lo verificado en el código (develop `dea85203e`)

- **Vacaciones compensadas en nómina.** `Vacation.Create(…, kind: VacationKind.Compensated, compensatedDays)` exige origen `Qep`,
  `StartDate = EndDate = ReturnDate` = fecha de pago, `BusinessDays 0`, sin IBC ni meses, y `CompensatedDays` > 0, ≤ 360
  (`Vacation.MaxCompensatedDays`) y con 2 decimales. `Vacation.Overlaps` es falso para una compensada.
  `VacationWrites.EnsureNoOverlap` no mira nada con `Compensated`. `VacationRules.CheckAsync(…, kind)` con `Qep`: compañía activa,
  empleado en la compañía, contrato vigente el día de pago (422 `payroll.vacation.outside_contract`), primera quincena
  (`payroll.vacation.before_first_period`), **sin** regla de día hábil para la compensada, y liquidable en la quincena del pago
  (`payroll.employee.not_liquidable`). `VacationRegistrar.RegisterAsync(VacationDraft…)` ya acepta `Kind` y `CompensatedDays`, y pasa
  por `VacationLocks` (422 `payroll.period.not_editable` en una quincena aprobada, como prueba
  `PayrollLeaveReviewApiTests.ApprovingInAnApprovedQuincenaIs422AndStaysPending`). El registro directo **no** tiene regla de «la mitad».
- **Saldo.** `VacationBalanceCalculator.Compute` ya resta `CompensatedDays` de las compensadas en `TakenDays` (las que empiezan después
  del `AsOfDate` del saldo inicial): criterio 2 sale solo una vez registrada la `Vacation`. `VacationBalanceComposer` suma en
  `PendingDays` los `Days` de las solicitudes `Pending` de tipo `Vacation` sólo.
- **Solicitud.** `LeaveRequestType` tiene siete miembros; `LeaveRequestTypes.IsAbsence(type) => type != Vacation`: un octavo tipo
  quedaría tomado como ausencia (`CreateLeaveRequestHandler`, `LeaveRequestRules.EnsureFreeDaysAsync`, `LeaveRequestShape`,
  `LeaveRequestPreviewRequestValidator`, `LeaveRequest.Approve/ApproveAbsence/CreateAbsence`, `ApproveLeaveRequestHandler`,
  `AnnulLeaveRequestHandler`, `LeaveRequestReviewComposer`). `LeaveRequest.Days` es `int` con `CK_leave_requests_days` (`days >= 1`).
  `LeaveRequest.Overlaps` mira todas las pendientes. `CK_leave_requests_type` es `In<LeaveRequestType>("type")` (crece con el enum
  al regenerar). `CK_leave_requests_attachment_type` es `attachment_file_id IS NULL OR type <> 'Vacation'`.
- **Restricción de exclusión.** `EX_leave_requests_no_overlap` (a mano en `20261214055112_AddLeaveRequests.cs`): `EXCLUDE USING gist
  (tenant_id, company_id, employee_id, daterange(start_date, end_date, '[]') WITH &&) WHERE (status = 'Pending')`, sin mirar el tipo.
  `PayrollUnitOfWork` la traduce a `payroll.vacation.overlap`.
- **Escena de pruebas.** `NewLeaveSceneAsync` deja el reloj en `2026-12-13T15:00Z` (domingo) con contrato `Employee` desde el
  2025-06-13: `availableDays` 22.5 (`PayrollLeaveRequestsApiTests`, línea 119). La quincena del 1 al 15 de diciembre de 2026 liquida a
  la empleada (la rebanada 4 aprueba allí).
- **Errores con campo.** `PayrollDomainException(code, message, fieldErrors)` sale 422 con su código y el mapa `errors`
  (`LeaveRequest.EnsureAttachment`).
- **Snapshot de validación.** `LeaveRequestCreateRequestValidator` es un `Custom` sobre la raíz (`… | . | <sin nombre>` en
  `ValidationErrorKeys.snapshot.txt`): las fallas nuevas dentro de esa regla no cambian el snapshot.

### Decisión de diseño: la fecha de pago es el día de la aprobación

El diálogo no pide fecha (mesa `3c`) y unas vacaciones compensadas en nómina necesitan una: la quincena que las paga es la de su
`StartDate`. La aprobación las registra con fecha de pago = **el día de hoy del tenant al aprobar** (`TenantCalendar.Today`), así que
las paga la quincena en curso. La solicitud guarda como `StartDate = EndDate` el día en que se pidió (`Today` al crearla), que es lo que
muestran la lista y la bandeja; no se reescribe al aprobar (la `Vacation` lleva su propia fecha). Se descarta tomar como fecha de pago el
día de la solicitud: una aprobada días después caería en una quincena ya aprobada y respondería siempre 422.

### Modelo: lo que suma `LeaveRequest` (Payroll.Domain)

`LeaveRequestType` suma `CompensatedVacation` al final. `LeaveRequestTypes`:

```csharp
public static bool IsAbsence(LeaveRequestType type) => type is not (LeaveRequestType.Vacation or LeaveRequestType.CompensatedVacation);
public static bool IsCompensation(LeaveRequestType type) => type == LeaveRequestType.CompensatedVacation;  // nuevo
```

`RequiresAttachment` y `CanBeExtension` quedan en `false` para el tipo nuevo sin más cambio (por `IsAbsence`).

| Propiedad | Tipo | Nota |
|---|---|---|
| `CompensatedDays` | `decimal?` (`numeric(5,2)`) | sólo con `CompensatedVacation`; > 0, ≤ 360, 2 decimales (las reglas de `Vacation`) |

Nuevos miembros:

- `public static decimal CompensableDays(decimal availableDays, decimal pendingCompensatedDays)`: la mitad del disponible, truncada a 2
  decimales (`decimal.Round(availableDays / 2m, 2, MidpointRounding.ToZero)`), menos lo ya pedido en compensadas pendientes; nunca
  negativo (`Math.Max(0m, …)`). Ejemplos de § 6: (22.5, 0) → 11.25; (22.5, 6) → 5.25; (11.25, 0) → 5.62; (−3, 0) → 0.
- `public static LeaveRequest CreateCompensation(LeaveRequestId id, Guid tenantId, Guid companyId, Guid employeeId, DateOnly requestedOn, decimal compensatedDays, decimal compensableDays, string? notes, DateTimeOffset now)`:
  `compensatedDays` fuera de (0, 360] o con más de 2 decimales → `ArgumentException` (el validador ya respondió por campo);
  `compensatedDays > compensableDays` → `PayrollDomainException(RequestCompensationExceedsHalf, "Puedes compensar hasta la mitad de tus
  días disponibles.", { ["compensatedDays"] = [mismo texto] })`. Queda `Pending`, `Type = CompensatedVacation`,
  `StartDate = EndDate = requestedOn`, `Days = 0` (como `Vacation.BusinessDays` de una compensada), `CompensatedDays`,
  `ExceedsBalance = false` (la mitad nunca excede el disponible), `IsExtension = false`, sin soporte, notas como `CreateVacation`,
  `Version 1`.
- `Overlaps(start, end)`: falso con `CompensatedVacation` (no ocupa días, como `Vacation.Overlaps`).
- `Approve(VacationId…)`, `Reject`, `Cancel`, `Annul` sirven sin cambio (la guarda `IsAbsence` deja pasar el tipo nuevo).

Código nuevo en `PayrollErrorCodes` (422, sección de solicitudes): `RequestCompensationExceedsHalf =
"payroll.request.compensation_exceeds_half"` (del contrato).

### Alta: `POST /my/requests` con `CompensatedVacation`

`LeaveRequestCreateRequest` suma `decimal? CompensatedDays` al final. Validador (`Custom`, como hoy):

- Tipo `CompensatedVacation`: `startDate` o `endDate` presentes → `StartDate`/`EndDate` «Las vacaciones compensadas no llevan fechas:
  se pagan en la quincena en que se aprueban.»; `compensatedDays` nulo, ≤ 0, > 360 o con más de 2 decimales → `CompensatedDays` «Los
  días compensados deben ser mayores que 0, hasta 360 y con máximo 2 decimales.» (el texto de `VacationRequestValidator`); `fileId` →
  `FileId` «Las vacaciones no llevan soporte.» (la regla de `Vacation` pasa a `!IsAbsence`); `isExtension: true` → `IsExtension` (ya
  sale por `CanBeExtension`).
- Otro tipo con `compensatedDays` → `CompensatedDays` «Sólo las vacaciones compensadas llevan días compensados.».
- `LeaveRequestShape.Validate`: con `CompensatedVacation` no corre `VacationDates` ni `AbsenceShape`.
- Preview: `LeaveRequestPreviewRequestValidator` responde `Type` «La vista previa sólo calcula vacaciones.» a todo tipo distinto de
  `Vacation` (hoy lo hace con `IsAbsence`, que ya no cubre el tipo nuevo).

`CreateLeaveRequestHandler`, rama nueva (las otras dos no cambian salvo por la condición de rama):
`RequestOwn` → validador → `RequireAsync` (404 `employee_not_linked`) → `LeaveRequestRules.CheckCompensationAsync(tenantId, employee,
companyId, calendar.Today)` → saldo de esa compañía (`VacationBalanceComposer`, antes de agregar la nueva) →
`LeaveRequest.CreateCompensation(…, calendar.Today, compensatedDays, balance.CompensableDays, notes, now)` (422
`compensation_exceeds_half`, criterio 1) → auditoría `payroll.leave_request.created` con `["type", "companyId", "compensatedDays",
"notes"]` → guardar → `MyRequestsDto`. Sin `EnsureFreeDaysAsync`: no ocupa días.

- `LeaveRequestRules.CheckCompensationAsync`: `ResolveCompany(employee, companyId)` (contratos `Employee`, mensaje de vacaciones) y
  `VacationRules.CheckCompensationRequestAsync(tenantId, company, employeeId, day)` = `CheckDatesAsync(…, VacationOrigin.Qep, day, day,
  VacationKind.Compensated, checkLiquidable: false, …)`, calco de `CheckRequestAsync`: 422 `payroll.vacation.outside_contract` si no hay
  contrato vigente hoy, `payroll.vacation.before_first_period`, `payroll.company.inactive`. La liquidabilidad la revisa la aprobación.

### Saldo: lo que suma `VacationBalanceDto` (adición de lectura)

- `PendingDays` = `Days` de las `Vacation` pendientes **más** `CompensatedDays` de las `CompensatedVacation` pendientes (las dos gastarán
  saldo al aprobarse; la marca `exceedsBalance` de unas vacaciones nuevas las ve).
- `CompensableDays` (nuevo, `decimal`, justo después de `PendingDays`) = `LeaveRequest.CompensableDays(AvailableDays,
  compensadas pendientes)`. Nota BFF en el DTO: el diálogo dibuja «puedes compensar hasta N» sin conocer la regla del art. 189 ni sumar
  pendientes; es el mismo número que el alta compara. Viaja en las tres respuestas que ya llevan `VacationBalanceDto` (Mis solicitudes,
  el `GET|PUT` del saldo en la ficha).

### Lectura: lo que suman las solicitudes

- `LeaveRequestDto`, `LeaveRequestInboxItemDto` y `LeaveRequestDetailDto` suman `decimal? CompensatedDays` (nulo salvo compensadas;
  campo del contrato). `type` = `CompensatedVacation` es lo que distingue en lista y bandeja. `Days` es 0 en una compensada; la nota BFF
  de cada DTO lo dice.
- `LeaveRequestReviewComposer.DetailAsync`: `ReturnDate` nulo en una compensada (no hay regreso); `AvailableDays` sí (es saldo de
  vacaciones); `AvailableAfterDays` = `AvailableDays − CompensatedDays` en una pendiente compensada (hoy `− Days`).

### Aprobar y anular

`ApproveLeaveRequestHandler`, rama de compensada (toma `calendar` del reloj, no sólo `UtcNow`): `extensionOf` no nulo → `extensionOf`
«Sólo una prórroga lleva la incapacidad que prorroga.» → `found.Approve(VacationId.New(), actor, callerEmployeeId, now)` (422
`not_pending`, `self_approval`) → `VacationRegistrar.RegisterAsync(new VacationDraft(…, VacationKind.Compensated, VacationOrigin.Qep,
calendar.Today, calendar.Today, TypedBusinessDays: null, PreviousMonthIbc: null, ExternalMonths: [], found.CompensatedDays))` (422
`payroll.vacation.outside_contract`, `payroll.vacation.before_first_period`, `payroll.employee.not_liquidable`,
`payroll.period.not_editable`, `payroll.company.inactive`) → auditorías `payroll.leave_request.approved` (`["status", "vacationId"]`) y
`payroll.vacation.created` (`["kind", "origin", "startDate", "endDate", "compensatedDays"]`) → guardar → detalle. Si algo falla antes
de guardar, la solicitud sigue `Pending`. **Sin** regla de la mitad al aprobar: el contrato dice «con las reglas que ya existen», y el
registro directo no la tiene.

`AnnulLeaveRequestHandler` no cambia: por `VacationId` quita la compensada con `VacationRegistrar.RemoveAsync` (mismo bloqueo) y el
saldo vuelve a subir. Se prueba.

### Base de datos: migración `AddLeaveRequestCompensation`

- Columna `compensated_days numeric(5,2) NULL` en `payroll.leave_requests` (anulable: un pod viejo no la nombra).
- CK que EF regenera desde `ConfigureLeaveRequest` (`DropCheckConstraint` + `AddCheckConstraint`, todos **ensanchan** o se cumplen con
  las filas actuales, que no son compensadas):
  - `CK_leave_requests_type`: los ocho tipos.
  - `CK_leave_requests_days`: `days >= 1 OR type = 'CompensatedVacation'`.
  - `CK_leave_requests_attachment_type`: `attachment_file_id IS NULL OR type NOT IN ('Vacation','CompensatedVacation')`.
  - Nuevo `CK_leave_requests_compensated`: `(type = 'CompensatedVacation' AND compensated_days IS NOT NULL AND days = 0 AND start_date =
    end_date) OR (type <> 'CompensatedVacation' AND compensated_days IS NULL)` (calco de `CK_vacations_compensated`).
- `EX_leave_requests_no_overlap`, a mano en el `Up` (EF no modela `EXCLUDE`, como en `AddLeaveRequests`): `DROP CONSTRAINT` y el mismo
  `ADD CONSTRAINT` con `WHERE (status = 'Pending' AND type <> 'CompensatedVacation')`. Angosta la restricción; ninguna fila cambia.
- `Down`: quita `EX` nuevo, **borra** las filas `CompensatedVacation` (`DELETE`, permitido en un `Down`: sin eso no se pueden restaurar
  el CK de siete tipos ni el `EX` original), restaura los CK y el `EX` de antes y quita la columna.
- El `Up` no borra ni reescribe datos: sólo agrega una columna anulable y reemplaza restricciones por versiones que las filas actuales
  cumplen. Se revisa y se informa al owner antes del merge (regla dura).

### Piezas, capa y patrón

| Pieza | Módulo / capa | Patrón del repo |
|---|---|---|
| `LeaveRequestType.CompensatedVacation`, `LeaveRequestTypes.IsAbsence/IsCompensation` | Payroll.Domain | Reglas puras por tipo (`LeaveRequestTypes`) |
| `LeaveRequest.CompensatedDays`, `CreateCompensation`, `CompensableDays`, `Overlaps` | Payroll.Domain | Fábrica con versión (`CreateAbsence`), error con campo (`EnsureAttachment`) |
| `PayrollErrorCodes.RequestCompensationExceedsHalf` | Payroll.Domain | Códigos centralizados |
| `VacationRules.CheckCompensationRequestAsync`, `LeaveRequestRules.CheckCompensationAsync` | Payroll.Application | Reglas compartidas (`CheckRequestAsync`, `CheckAbsenceAsync`) |
| Validadores | Payroll.Application | `LeaveRequestValidators.cs` (`Custom`) |
| DTO (`LeaveRequestCreateRequest`, `LeaveRequestDto`, `LeaveRequestInboxItemDto`, `LeaveRequestDetailDto`, `VacationBalanceDto`) | Payroll.Application | DTO BFF con nota |
| `CreateLeaveRequestHandler`, `ApproveLeaveRequestHandler` (rama nueva) | Payroll.Application | Ramas por tipo ya existentes; registro por `VacationRegistrar` |
| `VacationBalanceComposer`, `MyRequestsComposer`, `LeaveRequestReviewComposer` | Payroll.Application | Composers compartidos por lecturas y escrituras |
| `ConfigureLeaveRequest` y migración | Payroll.Infrastructure | `dotnet ef`; `EXCLUDE` a mano como en `AddLeaveRequests` |

Sin ruta nueva (`PayrollEndpoints.cs` no cambia: el cuerpo es el mismo record), sin permiso nuevo, sin tabla nueva, sin SQL entre
módulos y sin referencia nueva entre módulos.

### Alternativas descartadas

- **Camino corto: guardar la compensada como una `Vacation` con `startDate`/`endDate` falsos o con `Days` = días redondeados.** Mentiría
  en la lista y en el `EX` de solapamiento, y `Days` es `int` con días que pueden traer decimales (11.25).
- **Camino corto: validar la mitad sólo en la pantalla, o en el validador (`validation.failed`).** El contrato pide su código propio y
  depende del saldo: va en el dominio con el número que da el backend.
- **Que el empleado elija la fecha de pago.** La mesa `3c` no tiene fecha y el contrato no nombra el campo.
- **Fecha de pago = día de la solicitud.** Una aprobación tardía caería en una quincena aprobada y siempre respondería 422.
- **Que quien aprueba elija la fecha de pago (cuerpo de `approve`).** Cambia el contrato de `approve` y la mesa `7` no la muestra.
- **Volver a exigir la mitad al aprobar.** El contrato dice «las reglas que ya existen» y RRHH registra compensadas sin ese tope (al
  terminar el contrato se compensan todas).
- **Que la pantalla calcule el máximo (`availableDays / 2`).** Tendría que conocer el art. 189, el truncado y restar las compensadas
  pendientes; se da `compensableDays`.
- **Dejar `EX_leave_requests_no_overlap` como está y guardar la compensada con fechas que no choquen.** Una compensada pedida hoy
  chocaría con unas vacaciones pendientes que empiezan hoy (409 sin sentido) y dos compensadas del mismo día también.
- **No contar las compensadas en `pendingDays`.** `exceedsBalance` de unas vacaciones nuevas no vería lo que ya se pidió en dinero.
- **Copiar `CreateVacation` y agregar parámetros opcionales.** Mezcla dos formas con invariantes distintos; una fábrica por forma, como
  `CreateAbsence`.

### Desviaciones del contrato aprobado (se registran en el comentario de cierre)

1. **Campo de lectura nuevo** `compensableDays` en cada saldo (`balances[]` de Mis solicitudes y del saldo de la ficha): la tarjeta
   frontend pide «el máximo que se puede pedir».
2. **`compensatedDays` en las tres lecturas de solicitudes** (Mis solicitudes, bandeja y detalle): el contrato lo nombra entre los
   campos; se deja explícito que también se lee.
3. **Reglas tomadas en el spec:** fecha de pago = día de la aprobación; la solicitud guarda `startDate = endDate` = día en que se pidió y
   `days 0`; una compensada no lleva `startDate`, `endDate`, `fileId` ni `isExtension`; el máximo es la mitad del disponible truncada a 2
   decimales menos las compensadas pendientes; `pendingDays` suma también las compensadas pendientes; al aprobar no se vuelve a mirar la
   mitad; `returnDate` nulo y `availableAfterDays` resta `compensatedDays` en el detalle; la auditoría del alta nombra `type`,
   `companyId`, `compensatedDays` y `notes`.
4. **Candado contra altas simultáneas** (agregado en la implementación, commit `00abd7d30`): una revisión de seguridad halló que dos
   `POST /my/requests` simultáneos del mismo empleado podían pasar los dos el tope de la mitad (leer saldo e insertar no eran
   atómicos). El alta de una compensada abre una transacción y toma `pg_advisory_xact_lock` por tenant, compañía y empleado antes de
   leer el saldo; `SaveChangesAsync` confirma y suelta el candado. Archivos fuera de § 5: `IPayrollUnitOfWork.cs`
   (`BeginTransactionAsync`, `LockCompensationRequestsAsync`), `PayrollUnitOfWork.cs` y
   `src/BuildingBlocks/BuildingBlocks.Application/AdvisoryLockNamespaces.cs` (`PayrollCompensationRequest`). Prueba
   `PayrollCompensatedVacationApiTests.TwoSimultaneousCompensationsCannotAddUpPastHalf`.

Decisiones del owner abiertas: ninguna que frene (la fecha de pago se toma en el spec y se informa en el cierre). Ningún `Up` borra
datos.

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
|---|---|
| Fábrica de la solicitud y error con campo | `src/Modules/Payroll/Modules.Payroll.Domain/LeaveRequest.cs` (`CreateAbsence`, `EnsureAttachment`) |
| Invariantes de una compensada | `src/Modules/Payroll/Modules.Payroll.Domain/Vacation.cs` (`EnsureCompensated`, `Overlaps`) |
| Reglas por tipo | `src/Modules/Payroll/Modules.Payroll.Domain/LeaveRequestTypes.cs` |
| Reglas de fechas sin liquidabilidad | `src/Modules/Payroll/Modules.Payroll.Application/VacationRules.cs` (`CheckRequestAsync`) |
| Regla del alta por tipo | `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestRules.cs` (`CheckAbsenceAsync`) |
| Validación de los días compensados | `src/Modules/Payroll/Modules.Payroll.Application/VacationValidators.cs` (`ValidateCompensated`) |
| Rama por tipo en el alta | `src/Modules/Payroll/Modules.Payroll.Application/CreateLeaveRequest.cs` (`CreateAbsenceAsync`) |
| Registro de una compensada al aprobar | `src/Modules/Payroll/Modules.Payroll.Application/ReviewLeaveRequest.cs` (`RegisterVacationAsync`); `SaveVacation.cs` (auditoría con `compensatedDays`) |
| Cifra BFF del saldo | `src/Modules/Payroll/Modules.Payroll.Application/VacationBalanceComposer.cs` |
| CK de una compensada | `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollDbContext.cs` (`CK_vacations_compensated`) |
| `EXCLUDE` a mano en la migración | `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/Migrations/20261214055112_AddLeaveRequests.cs` |
| Pruebas de CK con `INSERT` crudo | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollPersistenceTests.cs` |
| Escena, revisor, auditoría y evidencia | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollLeaveReviewApiTests.cs` (`ApprovingRegistersTheVacationAndLowersTheBalance`, `ApiEvidence.WriteAsync`) y `PayrollLeaveAttachmentsApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones: BFF con el motivo en el DTO (`compensableDays`, `compensatedDays`, `days 0`); aislamiento de tenant en
  doble capa (ruta + `PayrollAuthorization`); validador para el 422 con `errors`; ningún status a mano (`PayrollDomainException` con
  `fieldErrors`); auditoría en la misma transacción; ninguna prueba que mire sólo el status.
- `CLAUDE.md` § Reglas duras: el `Up` de `AddLeaveRequestCompensation` no borra datos (sólo el `Down` borra las compensadas); se revisa e
  informa antes del merge; TDD con RED y GREEN literales; no inventar (adiciones como desviaciones); commits con `Session:` y
  `Co-Authored-By:`; `docs/estado.md` no se toca en la rama.
- `CLAUDE.md` § Gotchas: `.cs` con la herramienta de edición; rutas absolutas del worktree; `dotnet build | tail` esconde el exit code;
  `Api.exe` bloquea el build.
- `CLAUDE.md` § Verificación y § Ejecución por bloques: integración filtrada por nombre con `-e DOCKER_HOST=npipe://./pipe/kiri`, la
  clase completa una vez por bloque, el gate no lo corre el implementador.
- `.claude/rules/build-y-despliegue.md`: `dotnet ef migrations add AddLeaveRequestCompensation --project
  src/Modules/Payroll/Modules.Payroll.Infrastructure --context PayrollDbContext -o Persistence/Migrations`; migración aditiva
  (expand): la columna nueva es anulable y las restricciones nuevas aceptan lo que escribe un pod viejo.
- `.claude/rules/pruebas-y-entorno-local.md`: reglas puras en `*.UnitTests`; Postgres sólo para HTTP y base; datos de seed.
- `.claude/rules/tenancy-y-servicios.md` § «Eliminar una empresa»: sin tabla nueva; el purgador de nómina ya borra
  `payroll.leave_requests`.
- `.claude/rules/sql-entre-modulos.md`: no aplica: no se agrega SQL que lea o escriba tablas de otro módulo.
- `qcode-dev-ai` `docs/atajos.md` y `docs/evidencia.md`.

## 5. Archivos

Producción:

- `src/Modules/Payroll/Modules.Payroll.Domain/LeaveRequestType.cs` — `CompensatedVacation`.
- `src/Modules/Payroll/Modules.Payroll.Domain/LeaveRequestTypes.cs` — `IsAbsence` excluye la compensada; `IsCompensation`.
- `src/Modules/Payroll/Modules.Payroll.Domain/LeaveRequest.cs` — `CompensatedDays`, `CreateCompensation`, `CompensableDays`, `Overlaps`.
- `src/Modules/Payroll/Modules.Payroll.Domain/PayrollErrorCodes.cs` — `RequestCompensationExceedsHalf`.
- `src/Modules/Payroll/Modules.Payroll.Application/VacationRules.cs` — `CheckCompensationRequestAsync`.
- `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestRules.cs` — `CheckCompensationAsync`.
- `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestDtos.cs` — `CompensatedDays` en `LeaveRequestCreateRequest` y `LeaveRequestDto`, notas BFF.
- `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestReviewDtos.cs` — `CompensatedDays` en bandeja y detalle, notas BFF.
- `src/Modules/Payroll/Modules.Payroll.Application/VacationBalanceDtos.cs` — `CompensableDays` y su nota; `PendingDays` documenta las compensadas.
- `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestValidators.cs` — reglas de la compensada, preview sólo de `Vacation`.
- `src/Modules/Payroll/Modules.Payroll.Application/CreateLeaveRequest.cs` — rama de compensada y su auditoría.
- `src/Modules/Payroll/Modules.Payroll.Application/ReviewLeaveRequest.cs` — rama de compensada al aprobar.
- `src/Modules/Payroll/Modules.Payroll.Application/VacationBalanceComposer.cs` — pendientes con compensadas y `CompensableDays`.
- `src/Modules/Payroll/Modules.Payroll.Application/MyRequestsComposer.cs` — `CompensatedDays`.
- `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestReviewComposer.cs` — `CompensatedDays`, regreso nulo y disponible después.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollDbContext.cs` — columna y CK en `ConfigureLeaveRequest`.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/Migrations/<ts>_AddLeaveRequestCompensation.cs` y `.Designer.cs` — generados, más el `EXCLUDE` y el `DELETE` del `Down` a mano.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/Migrations/PayrollDbContextModelSnapshot.cs` — generado.

Documentación:

- `README.md` — «Nómina: saldo de vacaciones» (`compensableDays`, `pendingDays` con compensadas); «Nómina: solicitudes del empleado»
  (tipo, `compensatedDays`, reglas, `payroll.request.compensation_exceeds_half`); «Nómina: revisión de solicitudes» (aprobar una
  compensada: fecha de pago, errores, `compensatedDays` en bandeja y detalle).
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` — no cambia (regla `Custom` de raíz); se corre
  `ValidationErrorKeyTests` para confirmarlo. `docs/glosario.md` no cambia (el término ya está).

Pruebas:

- `tests/Modules/Payroll/Modules.Payroll.UnitTests/LeaveRequestTypesTests.cs` — el tipo nuevo no es ausencia, ni pide soporte, ni prorroga.
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/LeaveRequestTests.cs` — fábrica, máximo y solapamiento de la compensada.
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/LeaveRequestValidatorsTests.cs` — reglas del alta y del preview (y compila con el record nuevo).
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollPersistenceTests.cs` — ida y vuelta, CK y `EXCLUDE`.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollCompensatedVacationApiTests.cs` (nuevo) — alta, saldo, bandeja, detalle, aprobar, anular, evidencia.

## 6. Pasos

Dos bloques, un implementador por bloque, un commit por paso. RED de compilación con la salida del build; la integración se corre
filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`, `-e DOCKER_HOST=npipe://./pipe/kiri`) y la clase completa una vez al final
del bloque. El gate no lo corre el implementador. Nombres de prueba sin guiones bajos (CA1707). Los valores esperados son literales
resueltos a mano, nunca calculados en la prueba.

Escena de API: `NewLeaveSceneAsync` (reloj `2026-12-13T15:00Z`, contrato `Employee` desde el 2025-06-13, `availableDays` 22.5, mitad
11.25). Revisor `scene.Tenant.Client("payroll.request.manage")` como en `PayrollLeaveReviewApiTests`; RRHH `scene.Tenant.Payroll`.
Nota de seed: «Viaje familiar».

### Bloque A — dominio, validación y persistencia

**A1. Tipo nuevo y reglas por tipo.**
RED: en `LeaveRequestTypesTests`, `ACompensatedVacationIsNotAnAbsence` (`IsAbsence` false, `IsCompensation` true, `RequiresAttachment`
false, `CanBeExtension` false; `AbsenceTypeOf` → `ArgumentException`); las Theory que recorren los tipos suman `CompensatedVacation` con
su valor esperado. RED = no compila. GREEN: enum y `LeaveRequestTypes`.

**A2. Fábrica, máximo y solapamiento (criterio 1, en unitario).**
RED: en `LeaveRequestTests`:
- `TheCompensableDaysAreHalfTheAvailableTruncatedMinusThePending` (Theory: (22.5, 0) → 11.25; (22.5, 6) → 5.25; (11.25, 0) → 5.62;
  (12, 0) → 6; (−3, 0) → 0; (10, 8) → 0).
- `RequestingUpToTheCompensableDaysLeavesItPending`: 11.25 con máximo 11.25, pedida el 2026-12-13 → `Pending`, `Type
  CompensatedVacation`, `StartDate = EndDate = 2026-12-13`, `Days 0`, `CompensatedDays 11.25`, `ExceedsBalance false`, `Version 1`.
- `RequestingMoreThanTheCompensableDaysThrowsExceedsHalf`: 11.26 con máximo 11.25 → `PayrollDomainException` `Code ==
  "payroll.request.compensation_exceeds_half"`, `FieldErrors` con la sola clave `compensatedDays`.
- `CompensatedDaysOutOfShapeAreRejected` (Theory: 0, −1, 360.01, 1.234) → `ArgumentException`.
- `APendingCompensationTakesNoDays`: `Overlaps(2026-12-13, 2026-12-13)` false.
- `ApprovingAndAnnullingACompensationKeepsItsVacation`: `Approve(vacationId…)` → `Approved`, `VacationId`, `Version 2`; `Annul` →
  `VacationId null`, `Version 3`.
RED = no compila. GREEN: § Modelo y el código de error.

**A3. Validadores.**
RED: en `LeaveRequestValidatorsTests`:
- `ACompensationWithDaysAndNoDatesIsValid` (`CompensatedVacation`, `compensatedDays 6`, sin fechas, con nota).
- `ACompensationRejectsDatesAttachmentAndExtension` (Theory: con `startDate` → `StartDate`; con `endDate` → `EndDate`; con `fileId` →
  `FileId`; con `isExtension: true` → `IsExtension`).
- `ACompensationNeedsValidDays` (Theory: nulo, 0, 360.01, 1.234 → `CompensatedDays`).
- `OnlyACompensationCarriesCompensatedDays` (`Vacation` y `PaidLeave` con `compensatedDays 2` → `CompensatedDays`).
- `ThePreviewOnlyTakesVacations` suma `CompensatedVacation` → `Type`.
RED = no compila. GREEN: § Alta (validador). Correr `ValidationErrorKeyTests.EveryValidatorRuleKeepsItsHttpKey`: sigue verde sin tocar
el snapshot (salida literal en el commit).

**A4. Columna, CK y exclusión.**
RED: en `PayrollPersistenceTests`:
- `ACompensationRoundTripsItsDays`: una `CreateCompensation` de 11.25 guardada vuelve con `Type`, `CompensatedDays 11.25`, `Days 0`.
- `ACompensationWithoutDaysViolatesTheCheck` (`INSERT` crudo `type 'CompensatedVacation'`, `compensated_days NULL` →
  `CK_leave_requests_compensated`), `AVacationWithCompensatedDaysViolatesTheCheck`, `ACompensationSpanningDaysViolatesTheCheck`
  (`start_date <> end_date`).
- `APendingCompensationAndAPendingVacationTheSameDayBothSave`: una `CompensatedVacation` pendiente del 2026-12-14 y unas vacaciones
  pendientes del 14 al 18 del mismo empleado y compañía se guardan las dos (hoy `EX_leave_requests_no_overlap` lo impide: salida literal
  del RED).
- `TwoPendingVacationsTheSameDayStillViolateTheExclusion` (la restricción sigue para las disfrutadas).
RED = no compila / `23P01`. GREEN: `ConfigureLeaveRequest` (columna `HasPrecision(5, 2)`, CK), `dotnet ef migrations add
AddLeaveRequestCompensation …`, `EXCLUDE` y `DELETE` del `Down` a mano; revisar que el `Up` sólo agregue la columna y reemplace
restricciones (§ Base de datos). Correr también `ALeaveRequestRoundTripsItsFields`, `AReviewedRequestRoundTripsItsReview` y las CK de la
rebanada 5.

Al final del bloque: `Modules.Payroll.UnitTests` completo, `ValidationErrorKeyTests` y `PayrollPersistenceTests` completa.

### Bloque B — casos de uso, lecturas, evidencia y documentación

Clase nueva `PayrollCompensatedVacationApiTests` con helpers privados `CompensateAsync(scene, days, notes)` (siempre por `POST
/my/requests`, nunca SQL), `ApproveAsync`, `AnnulAsync`, `MineAsync`, `BalanceOf`, `DetailAsync`.

**B1. Máximo en el saldo (adición de lectura).**
RED: `TheBalanceSaysHowManyDaysCanBeCompensated` — `GET /my/requests` → el saldo de la compañía con `availableDays 22.5`,
`pendingDays 0`, `compensableDays 11.25`. Evidencia `PayrollCompensatedVacation_saldo_con_maximo.json`. Compila y falla (falta el campo,
salida literal). GREEN: `VacationBalanceDto.CompensableDays`, `VacationBalanceComposer`.

**B2. Pedir hasta la mitad (criterio 1).**
RED: `RequestingUpToHalfCreatesAPendingCompensation` — `{ "type": "CompensatedVacation", "compensatedDays": 11.25, "notes": "Viaje
familiar" }` → 201; la nueva con `type "CompensatedVacation"`, `status "Pending"`, `compensatedDays 11.25`, `days 0`, `startDate
"2026-12-13"`, `endDate "2026-12-13"`, `exceedsBalance false`, `hasAttachment false`; saldo `pendingDays 11.25`, `compensableDays 0`,
`availableDays 22.5`; `payroll.leave_request.created` = 1; RRHH `GET …/vacations` vacía. Evidencia
`PayrollCompensatedVacation_pide_hasta_la_mitad.json`. Compila y falla (422 de tipo, salida literal).
GREEN: § Alta (rama del handler, `CheckCompensationAsync`, `CheckCompensationRequestAsync`, auditoría) y `MyRequestsComposer`.
Casos uno a uno:
- `RequestingMoreThanHalfIs422OnCompensatedDays`: 11.26 → 422 `payroll.request.compensation_exceeds_half`, `errors.compensatedDays`, sin
  solicitud creada. Evidencia `PayrollCompensatedVacation_excede_la_mitad_422.json`.
- `APendingCompensationLowersTheNextMaximum`: 6 → 201 (`compensableDays 5.25`); luego 5.26 → 422; luego 5.25 → 201.
- `ACompensationDoesNotClashWithAVacationRequestOfToday`: vacaciones pendientes del 14 al 18 y luego una compensada de 2 → las dos 201;
  `pendingDays 7`.
- `ACompensationWithDatesIs422OnStartDate` y `ACompensationWithAnAttachmentIs422OnFileId`.
- `AnEndedContractCannotRequestACompensation`: RRHH termina el contrato el 2026-12-10 → 422 `payroll.vacation.outside_contract`.
- `ThePreviewOfACompensationIs422OnType`.

**B3. Bandeja y detalle.**
RED: `TheReviewSeesTheCompensation` — pedida 6 → bandeja `GET /requests` con el ítem `type "CompensatedVacation"`, `compensatedDays 6`,
`days 0`; y unas vacaciones pendientes del 14 al 18 en la misma bandeja con `compensatedDays null`. Evidencia
`PayrollCompensatedVacation_bandeja.json`. Detalle → `compensatedDays 6`, `returnDate null`, `availableDays 22.5`,
`availableAfterDays 16.5`. Evidencia `PayrollCompensatedVacation_detalle.json`. Compila y falla (falta el campo, salida literal).
GREEN: DTO y `LeaveRequestReviewComposer`.

**B4. Aprobar (criterio 2).**
RED: `ApprovingRegistersTheCompensationAndLowersTheBalance` — pedida 11.25; `approve` con `If-Match: "1"` sin cuerpo → 200 `status
"Approved"`, `version 2`, `can.annul true`; RRHH `GET …/vacations` → una con `kind "Compensated"`, `origin "Qep"`, `startDate
"2026-12-13"`, `endDate "2026-12-13"`, `compensatedDays 11.25`; Mis solicitudes → `takenDays 11.25`,
`availableDays 11.25`, `pendingDays 0`, `compensableDays 5.62`; auditoría `payroll.leave_request.approved` = 1 y
`payroll.vacation.created` = 1. Evidencia `PayrollCompensatedVacation_aprueba.json`. Compila y falla (registra disfrutadas, salida
literal). GREEN: rama de compensada en `ApproveLeaveRequestHandler`.
Casos uno a uno:
- `ApprovingInAnApprovedQuincenaIs422AndStaysPending` (RRHH liquida y aprueba la del 1 al 15 → `payroll.period.not_editable`; vacaciones
  de RRHH vacías).
- `ApprovingAfterHrEndedTheContractIs422OutsideContract` (termina el 2026-12-10 después de pedir → `payroll.vacation.outside_contract`).
- `ApprovingACompensationWithExtensionOfIs422OnExtensionOf`.
- `ApprovingYourOwnCompensationIs422SelfApproval`.
- `ApprovingAnEnjoyedVacationStillRegistersItEnjoyed` (lo de la rebanada 4 no cambia).

**B5. Anular.**
RED: `AnnullingAnApprovedCompensationRemovesItAndRestoresTheBalance` — aprobada; `annul` con `If-Match: "2"` → 200 `status
"Annulled"`, `version 3`; RRHH sin vacaciones; `availableDays 22.5`, `compensableDays 11.25`; auditoría `payroll.vacation.deleted` = 1.
Evidencia `PayrollCompensatedVacation_anula.json`. Debería pasar sin cambio de producción (el anular va por `VacationId`); si pasa a la
primera, se deja constancia en el commit de que protege el camino existente.

**B6. Documentación.** `README.md` (§ 5).
Al final del bloque: `PayrollCompensatedVacationApiTests`, `PayrollLeaveReviewApiTests`, `PayrollLeaveRequestsApiTests`,
`PayrollLeaveAttachmentsApiTests`, `PayrollVacationBalanceApiTests` y `PayrollVacationsApiTests` completas.

Evidencia (siete archivos, cada uno con `ApiEvidence.WriteAsync(nombre, response.RequestMessage!, cuerpo, response)` —cuerpo `null` en
los `GET` y en `approve`/`annul` sin cuerpo—, contrato `{ prueba, peticion, respuesta }` de `docs/evidencia.md`, en
`TestResults/evidencia`, sólo datos de seed de la escena):

| Archivo | Prueba que lo deja |
|---|---|
| `PayrollCompensatedVacation_saldo_con_maximo.json` | `PayrollCompensatedVacationApiTests.TheBalanceSaysHowManyDaysCanBeCompensated` |
| `PayrollCompensatedVacation_pide_hasta_la_mitad.json` | `PayrollCompensatedVacationApiTests.RequestingUpToHalfCreatesAPendingCompensation` |
| `PayrollCompensatedVacation_excede_la_mitad_422.json` | `PayrollCompensatedVacationApiTests.RequestingMoreThanHalfIs422OnCompensatedDays` |
| `PayrollCompensatedVacation_bandeja.json` | `PayrollCompensatedVacationApiTests.TheReviewSeesTheCompensation` |
| `PayrollCompensatedVacation_detalle.json` | `PayrollCompensatedVacationApiTests.TheReviewSeesTheCompensation` |
| `PayrollCompensatedVacation_aprueba.json` | `PayrollCompensatedVacationApiTests.ApprovingRegistersTheCompensationAndLowersTheBalance` |
| `PayrollCompensatedVacation_anula.json` | `PayrollCompensatedVacationApiTests.AnnullingAnApprovedCompensationRemovesItAndRestoresTheBalance` |

Cobertura de criterios: 1 → A2 (`RequestingUpToTheCompensableDaysLeavesItPending`, `RequestingMoreThanTheCompensableDaysThrowsExceedsHalf`)
y B2 (`RequestingUpToHalfCreatesAPendingCompensation`, `RequestingMoreThanHalfIs422OnCompensatedDays`); 2 → B4
(`ApprovingRegistersTheCompensationAndLowersTheBalance`). Lo que pide la tarjeta frontend: disponible y máximo → B1; error en el campo →
B2; distinguir en lista y bandeja → B2 y B3.

## 7. Atajos prohibidos

- Validar la mitad sólo en la pantalla o sólo en el validador (`validation.failed`): es el código del contrato, desde el dominio, con el
  mismo número que da `compensableDays`.
- Que la pantalla calcule el máximo, o calcularlo en dos lugares distintos (composer y handler) en vez de `LeaveRequest.CompensableDays`.
- Guardar la compensada con fechas o `days` inventados para esquivar los CK o el `EXCLUDE`, o tratarla como ausencia por el `IsAbsence`
  viejo.
- Registrar la `Vacation` a mano en vez de `VacationRegistrar`, saltarse `VacationLocks`, o guardar solicitud y vacaciones en dos
  `SaveChangesAsync`.
- Cambiar el registro directo de vacaciones (`CreateVacationHandler`) o agregarle la regla de la mitad.
- Armar 404, 409, 412, 422 o 428 a mano en vez de `PayrollDomainException`, `ValidationException`, `EnsureVersion` y `PayrollIfMatch`.
- Escribir la columna o los CK a mano en vez de `dotnet ef`, o un `Up` que borre o reescriba filas (el `DELETE` sólo en el `Down`).
- Adelantar avisos (rebanada 7).
- Pruebas tautológicas: máximos, saldos y fechas esperados son los literales de § 6, nunca `available / 2` calculado en la prueba; dobles
  fuera del borde (las pruebas de API usan el host real, sin dobles de Payroll).
- Sembrar solicitudes, aprobaciones o vacaciones con SQL en las pruebas de API (el `INSERT` crudo sólo en las pruebas de CK).
- Probar sólo el status HTTP: cada caso afirma estado, versión, vacaciones en nómina, saldo y auditoría según corresponda.
- Evidencia tomada a mano (un `curl` o una captura del agente).
- Datos reales en un `.json`: sólo datos de seed.
- Editar `.cs` con `Set-Content`/`Out-File`, o tocar `docs/estado.md` en la rama.

## 8. Lo que queda al criterio del implementador

- Textos de comentarios, `<summary>` y mensajes en español tuteando (manteniendo el campo de `errors`), y el mensaje en inglés de las
  excepciones internas.
- Si la rama de compensada del aprobar reutiliza `RegisterVacationAsync` con parámetros (tipo, fechas, días) o es un método aparte, con
  el mismo comportamiento y las mismas auditorías.
- La posición de `CompensatedDays` en los records de lectura (al final o junto a `Days`) y de `IsCompensation` en `LeaveRequestTypes`.
- Cómo se nombra la suma de compensadas pendientes en `VacationBalanceComposer`, siempre alimentando `LeaveRequest.CompensableDays`.
- Nombres de helpers privados de las pruebas, sin duplicar lo que ya esté en `PayrollApiSeeds`/`PayrollApiHarness`.
- El orden de las líneas nuevas en `PayrollErrorCodes`, `ConfigureLeaveRequest` y los validadores, respetando el de los vecinos.
