# El máximo compensable también resta las vacaciones disfrutadas pendientes

Tarjeta: <https://trello.com/c/WeBX8ljn> · Rama: `feature/payroll-compensable-minus-pending` · Clase: normal · Fecha: 2026-12-14

Ajuste del spec [2026-12-14-payroll-compensated-vacation-design.md](2026-12-14-payroll-compensated-vacation-design.md), ya mergeado a
`develop` (merge `08ef56005`).

Pregunta al owner (tarjeta, 2026-12-14): «¿El máximo compensable también debe restar las vacaciones disfrutadas pendientes?».
Respuesta literal del owner: «Sí, restarlas».

## 1. Qué y por qué

La revisión de seguridad de la rama anterior encontró que `compensableDays` = mitad del disponible − compensadas pendientes no mira
las vacaciones disfrutadas pendientes. Con 15 días disponibles, pedir 15 disfrutados y luego 7.5 compensados se acepta, la compensada
nace sin marca, y si se aprueban las dos el saldo queda en −7.5 sin que ninguna pantalla avise. En el orden inverso sí avisa (la
disfrutada sale con `exceedsBalance`), porque `pendingDays` ya suma las compensadas.

Criterios de aceptación:

1. Con vacaciones disfrutadas pendientes, el máximo compensable nunca deja el saldo por debajo de cero si se aprueban todas las
   pendientes: pedir más responde 422 `payroll.request.compensation_exceeds_half` en `compensatedDays`.
2. Sin disfrutadas pendientes, el máximo no cambia (la mitad del disponible menos las compensadas pendientes).

Evidencia: API

## 2. Diseño

Regla nueva, en un solo lugar (`LeaveRequest.CompensableDays`):

```text
compensableDays = máx(0, trunc2(mín(trunc2(disponible / 2) − compensadasPendientes,
                                     disponible − disfrutadasPendientes − compensadasPendientes)))
```

- `trunc2` = `decimal.Round(x, 2, MidpointRounding.ToZero)`, como hoy.
- El tope del art. 189 (la mitad) sigue siendo la mitad del **disponible**, no la mitad de lo que queda tras las disfrutadas: el
  owner pidió restar las disfrutadas para que el saldo no quede negativo, no reducir el tope legal. Por eso es un `mín` y no
  `(disponible − disfrutadas) / 2`.
- Firma: `CompensableDays(decimal availableDays, decimal pendingEnjoyedDays, decimal pendingCompensatedDays)`. `VacationBalanceComposer`
  pasa la suma de `Days` de las `Vacation` pendientes de esa compañía (hoy ya la suma dentro de `PendingDays`).
- `CreateLeaveRequest` no cambia: ya compara contra `balance.CompensableDays`, bajo el candado de compensadas. Las disfrutadas no toman
  ese candado; una disfrutada creada a la vez que una compensada puede no verse (mismo comportamiento que `exceedsBalance` hoy). Queda
  anotado, no se corrige aquí.
- Mensaje del 422: «Puedes compensar hasta la mitad de tus días disponibles, sin pasar de lo que te queda tras las vacaciones que ya
  pediste.» (mismo código y mismo campo; el código es contrato).
- Aprobar no cambia: sin regla del tope al aprobar (contrato «las reglas que ya existen»).
- La nota BFF de `VacationBalanceDto.CompensableDays` dice que también descuenta las disfrutadas pendientes.

Sin cambio de contrato: mismo campo, mismo código, mismas rutas. Cambia el valor de `compensableDays` cuando hay disfrutadas pendientes.
Sin migración.

## 3. Código a imitar

`LeaveRequest.CompensableDays` y `VacationBalanceComposer` de la rama anterior; pruebas en `LeaveRequestTests`
(`TheCompensableDaysAreHalfTheAvailableTruncatedMinusThePending`) y `PayrollCompensatedVacationApiTests`.

## 4. Reglas del repo que aplican

TDD con RED y GREEN literales; valores esperados literales resueltos a mano; integración filtrada por nombre con
`-e DOCKER_HOST=npipe://./pipe/kiri`; `.cs` sólo con la herramienta de edición; commits con `Session:` y `Co-Authored-By:`; no tocar
`docs/estado.md`.

## 5. Archivos

- `src/Modules/Payroll/Modules.Payroll.Domain/LeaveRequest.cs` — firma y regla de `CompensableDays`, mensaje del 422.
- `src/Modules/Payroll/Modules.Payroll.Application/VacationBalanceComposer.cs` — pasa las disfrutadas pendientes.
- `src/Modules/Payroll/Modules.Payroll.Application/VacationBalanceDtos.cs` — nota BFF.
- `README.md` — la regla del máximo en «Nómina: saldo de vacaciones» y «solicitudes del empleado».
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/LeaveRequestTests.cs`
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollCompensatedVacationApiTests.cs`

## 6. Pasos

Un bloque, un implementador.

**P1. Regla en el dominio.** RED: la Theory pasa a tres entradas (`available`, `pendingEnjoyed`, `pendingCompensated`, `expected`):
(22.5, 0, 0) → 11.25; (22.5, 0, 6) → 5.25; (11.25, 0, 0) → 5.62; (12, 0, 0) → 6; (−3, 0, 0) → 0; (10, 0, 8) → 0; (15, 15, 0) → 0;
(22.5, 5, 0) → 11.25; (22.5, 15, 0) → 7.5; (22.5, 15, 6) → 1.5; (22.5, 25, 0) → 0. RED = no compila. GREEN: § Diseño.
Se renombra a `TheCompensableDaysAreHalfTheAvailableCappedByWhatThePendingLeave`.

**P2. API.** RED: `PayrollCompensatedVacationApiTests.APendingVacationCapsTheCompensableDays` — en la escena (`availableDays` 22.5),
pedir vacaciones disfrutadas cuyo `days` (leído de la respuesta y escrito como literal en la prueba) deje el disponible menos las
disfrutadas por debajo de 11.25; el saldo responde ese `compensableDays` (literal resuelto a mano); pedir una centésima más → 422
`payroll.request.compensation_exceeds_half` con `errors.compensatedDays` y sin solicitud creada; pedir exactamente el máximo → 201.
Evidencia `PayrollCompensatedVacation_tope_por_disfrutadas.json` (de la respuesta del 422). Compila y falla (el saldo da 11.25).
GREEN: composer y nota BFF.

Correr también, filtradas: `ACompensationDoesNotClashWithAVacationRequestOfToday`, `APendingCompensationLowersTheNextMaximum`,
`TheBalanceSaysHowManyDaysCanBeCompensated`, `ApprovingRegistersTheCompensationAndLowersTheBalance`. Al final, la clase
`PayrollCompensatedVacationApiTests` completa y `Modules.Payroll.UnitTests` completo.

**P3. README.**

### Desviaciones en la implementación

- El composer se tocó en P1 y no en P2: con la firma nueva de `CompensableDays` no compilaba sin pasarle las disfrutadas. El RED de
  P2 se tomó con ese argumento en `0m` temporalmente (commit `a994c1044`).
- El código de error `payroll.request.compensation_exceeds_half` ahora también sale por el tope de las disfrutadas. No se renombra
  (es contrato); la constante privada del mensaje pasa a `CompensationExceedsCompensableMessage`. Si el frontend arma su propio texto
  por código, «hasta la mitad» queda corto en este caso.

## 7. Atajos prohibidos

- Calcular el máximo en el composer o en el handler en vez de `LeaveRequest.CompensableDays`.
- Cambiar el código de error, agregar la regla al aprobar o tocar el registro directo de vacaciones.
- Esperados calculados en la prueba en vez de literales.
