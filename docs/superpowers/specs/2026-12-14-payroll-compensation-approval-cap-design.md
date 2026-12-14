# Al aprobar una compensada se vuelve a mirar el tope de la mitad

Tarjeta: <https://trello.com/c/WeBX8ljn> · Rama: `feature/payroll-compensation-approval-cap` · Clase: normal · Fecha: 2026-12-14

Ajuste de [2026-12-14-payroll-compensated-vacation-design.md](2026-12-14-payroll-compensated-vacation-design.md) (merge `08ef56005`) y
[2026-12-14-payroll-compensable-minus-pending-design.md](2026-12-14-payroll-compensable-minus-pending-design.md) (merge `cfd8a5f3f`).

Pregunta al owner (chat, copiada a la tarjeta el 2026-12-14): «¿Agrego esa revisión del tope al aprobar una compensada?» (al aprobar,
comparar sus días con la mitad del disponible de ese momento, contando sólo lo ya aprobado; si no cabe, 422
`payroll.request.compensation_exceeds_half` y sigue pendiente; el registro directo de RRHH no cambia). Respuesta literal: «si».

**Contrato cambiado (aprobado por el owner):** `POST …/payroll/requests/{id}/approve` de una `CompensatedVacation` suma el 422
`payroll.request.compensation_exceeds_half`. Reemplaza la línea «Sin regla de la mitad al aprobar» del spec de la rebanada 6.

## 1. Qué y por qué

Con 22.5 días disponibles: el empleado pide 11.25 compensados (el máximo) y luego 22 disfrutados (salen con `exceedsBalance`, como
manda el criterio 2 de la rebanada 3). Si RRHH aprueba primero las disfrutadas, el disponible baja a 0.5; aprobar después la compensada
paga en dinero 11.25 días no causados y deja el saldo en −10.75. El art. 189 CST permite compensar hasta la mitad de las vacaciones
causadas, no de las anticipadas.

Criterios de aceptación:

1. Aprobar una compensada cuyos días no caben en la mitad del disponible de ese momento responde 422
   `payroll.request.compensation_exceeds_half`; la solicitud sigue `Pending` con su versión, y no se registran vacaciones ni auditoría.
2. Aprobar una compensada que cabe sigue registrándola como hoy (criterio 2 de la rebanada 6 sin cambio).
3. Las vacaciones disfrutadas que exceden el saldo se siguen aceptando y aprobando (criterio 2 de la rebanada 3 sin cambio), y el
   registro directo de vacaciones de RRHH no cambia.

Evidencia: API

## 2. Diseño

- **Regla, en el dominio:** al aprobar, `found.CompensatedDays <= LeaveRequest.CompensableDays(availableDays, 0m, 0m)`, donde
  `availableDays` es el disponible de esa compañía **hoy** (`VacationBalanceDto.AvailableDays`: inicial + causado − tomado, que ya cuenta
  lo aprobado y no resta pendientes). `CompensableDays(x, 0, 0)` = `máx(0, trunc2(mín(trunc2(x/2), x)))`: la mitad del disponible, y 0 si
  el disponible es negativo. Se reusa la misma función: el tope tiene una sola definición.
- La guarda vive en `LeaveRequest` (por ejemplo `EnsureCompensableOnApproval(decimal availableDays)`, nombre a criterio del
  implementador), se llama **antes** de `Approve` y lanza `PayrollDomainException(RequestCompensationExceedsHalf, mensaje)` **sin**
  `fieldErrors` (el `approve` no tiene campo de días). Mensaje: «El saldo ya no alcanza para pagar estos días: hoy se puede compensar
  hasta {N} días.» con `N` formateado `0.##` en cultura `es-CO` (coma decimal, como lo lee el usuario; la cultura se fija para
  que la prueba no dependa de la máquina).
- **Saldo al aprobar:** `ApproveLeaveRequestHandler.RegisterCompensationAsync` obtiene el saldo con `VacationBalanceComposer` (las
  `HrEmployeeContracts` del empleado se resuelven como ya lo hace `LeaveRequestReviewComposer.DetailAsync`) y toma la fila de
  `found.CompanyId`.
- **Concurrencia:** dos aprobaciones del mismo empleado y compañía en paralelo (compensada + compensada, o compensada + disfrutadas)
  podrían leer el mismo disponible. Las dos ramas de aprobación que gastan saldo (`RegisterCompensationAsync` y `RegisterVacationAsync`)
  abren la transacción y toman `LockCompensationRequestsAsync(tenant, compañía, empleado)` antes de leer el saldo o registrar, como el
  alta. Las ausencias no lo toman (no gastan saldo). El nombre del candado no cambia (contrato interno; su comentario dice que ahora
  también serializa las aprobaciones que gastan saldo).
- Sin migración, sin ruta ni permiso nuevos. `CreateVacationHandler` (registro directo) no se toca.
- El comentario de `RegisterCompensationAsync` («Sin la regla de la mitad…») se reemplaza por el motivo nuevo.

## 3. Código a imitar

- `CreateLeaveRequest.cs` (`CreateCompensationAsync`): transacción, candado y saldo antes de crear.
- `LeaveRequest.CreateCompensation`: error del tope con `PayrollDomainException`.
- `PayrollCompensatedVacationApiTests` (`ApprovingInAnApprovedQuincenaIs422AndStaysPending`): un 422 al aprobar que deja la solicitud
  pendiente y sin vacaciones.

## 4. Reglas del repo que aplican

TDD con RED y GREEN literales; esperados literales resueltos a mano; integración filtrada por nombre con
`-e DOCKER_HOST=npipe://./pipe/kiri`; ningún status a mano; auditoría sólo si se guarda; `.cs` con la herramienta de edición; commits con
`Session:` y `Co-Authored-By:`; no tocar `docs/estado.md`.

## 5. Archivos

- `src/Modules/Payroll/Modules.Payroll.Domain/LeaveRequest.cs` — guarda del tope al aprobar.
- `src/Modules/Payroll/Modules.Payroll.Application/ReviewLeaveRequest.cs` — saldo, candado y guarda en las ramas de compensada y
  disfrutadas; dependencias nuevas del handler.
- `src/Modules/Payroll/Modules.Payroll.Application/IPayrollUnitOfWork.cs` — sólo el comentario del candado.
- `README.md` — «Nómina: revisión de solicitudes»: el 422 nuevo en `approve` de una compensada.
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/LeaveRequestTests.cs`
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollCompensatedVacationApiTests.cs`

## 6. Pasos

Un bloque, un implementador.

**P1. Guarda en el dominio.** RED en `LeaveRequestTests`:
- `ApprovingACompensationThatNoLongerFitsThrowsExceedsHalf` (Theory, compensada de 11.25: disponible 0.5 → lanza; 22.49 → lanza (mitad
  11.24); −3 → lanza): `Code == "payroll.request.compensation_exceeds_half"`, `FieldErrors` vacío o nulo, la solicitud sigue `Pending`
  y `Version 1`.
- `ApprovingACompensationThatStillFitsPasses` (disponible 22.5 → no lanza; 22.5 exacto con 11.25 es el borde).
RED = no compila. GREEN: la guarda.

**P2. API.** RED en `PayrollCompensatedVacationApiTests`:
- `ApprovingACompensationAfterTheEnjoyedOnesIs422AndStaysPending`: escena (`availableDays` 22.5). Pide 11.25 compensados (201); pide
  vacaciones disfrutadas largas (por ejemplo del 2026-12-14 al 2027-01-29; el `days` leído de la respuesta va como literal y debe
  dejar el disponible tras aprobarlas por debajo de 22.5); el revisor aprueba las disfrutadas (200); aprueba la compensada →
  422 `payroll.request.compensation_exceeds_half`; detalle de la compensada `status "Pending"`, `version 1`; RRHH `GET …/vacations`
  sólo con las disfrutadas; `payroll.leave_request.approved` = 1. Evidencia
  `PayrollCompensatedVacation_aprobar_sin_saldo_422.json` (del 422). Compila y falla (hoy aprueba: 200, salida literal).
  Si las fechas largas chocan con una regla existente (contrato, quincena), el implementador elige otras y lo dice en el commit.
- `ApprovingAnEnjoyedVacationOverTheBalanceStillWorks`: disfrutadas que exceden el saldo, aprobadas → 200 (criterio 3; debería pasar a
  la primera: se deja constancia).
GREEN: handler (saldo, transacción, candado, guarda).

Correr también, filtradas: `ApprovingRegistersTheCompensationAndLowersTheBalance`, `ApprovingInAnApprovedQuincenaIs422AndStaysPending`,
`AnnullingAnApprovedCompensationRemovesItAndRestoresTheBalance` y, en `PayrollLeaveReviewApiTests`,
`ApprovingRegistersTheVacationAndLowersTheBalance`. Al final: `PayrollCompensatedVacationApiTests` y `PayrollLeaveReviewApiTests`
completas, `Modules.Payroll.UnitTests` completo.

**P3. README.**

## 7. Atajos prohibidos

- Calcular el tope en el handler en vez de `LeaveRequest.CompensableDays`.
- Restar pendientes al aprobar (la regla del aprobar mira sólo lo aprobado).
- Tocar el registro directo de RRHH, frenar disfrutadas que exceden el saldo o cambiar el código de error.
- Registrar la vacación o publicar auditoría antes de la guarda.
- Esperados calculados en la prueba.
