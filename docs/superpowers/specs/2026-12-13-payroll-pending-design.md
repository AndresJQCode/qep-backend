# Nómina pendiente: horas extra en el total de novedades — diseño

Fecha: 2026-12-13. Rama: `feature/payroll-pending` (base `develop` 255373258). Repo: `qep-backend`.
Tarjeta: <https://trello.com/c/i2oX4rPM>.

**Nombres.** Como en `docs/glosario.md`, **Empresa** es el tenant (`Tenant`); la entidad de Companies es la **compañía**. La
**quincena** es un período de nómina (`PayrollPeriod`). **Período congelado**: `Approved` o `Closed`. **Período editable**:
`Draft`, `Liquidated` o `Reopened` (`PayrollPeriod.EnsureEditable`).

## 1. Qué y por qué

Copia literal del pedido del owner (después de preguntar «Por qué si agrego horas extras a la hora de liquidar nómina en la columna
novedades sale $0?»):

> Terminar todo lo de payroll pendiente

Lo pendiente de nómina son dos cosas: la decisión que dejó abierta `docs/superpowers/specs/2026-12-04-payroll-inputs-total-design.md`
(§ «Horas extra y recurrentes: decisión pendiente del owner») y el seguimiento que deja `docs/estado.md` en la fila «Referencias
huérfanas…» («que la guarda de extensión mire también períodos congelados sin resultado del empleado»). La pregunta del owner resuelve
la primera: las horas extra **sí** valen en la columna «Novedades». La segunda queda **fuera de este spec** (ver «Lo que no entra»).

Criterios de aceptación:

- **CA-1.** En un período editable, `PayrollEmployeeRowDto.inputsTotal` de un empleado con horas extra capturadas es ingresos menos
  deducciones capturados (como hoy) **más** el valor de sus horas, calculado por la misma regla de la liquidación (`OvertimeRule`, con
  la entrada que arma `LiquidationPlanner`), también antes de liquidar. Ejemplo del seed de las pruebas: salario 2 500 000, base
  `SalaryOnly`, jornada 42 h (foto legal a 2026-11-01), 4,5 h de `ExtraDay` (factor 1,25) → redondeo al peso(4,5 × 1,25 × 2 500 000 × 6
  ÷ (30 × 42)) = 66 964; con 500 000 de comisión y 20 000 de deducción, `inputsTotal` = **546 964** (hoy 480 000).
- **CA-2.** En un período congelado, el valor de las horas sale de lo guardado: la suma de las líneas `overtime:` del resultado del
  empleado. Un cambio posterior en la configuración de la compañía o en Hr no lo mueve.
- **CA-3.** El valor de una hora en `inputsTotal` es **igual** al de su línea `overtime:` en la liquidación: liquidar no cambia
  `inputsTotal` si nada cambió entre la lectura y la liquidación, y en `Reopened` vuelve a valorarse con lo de hoy (por ejemplo, la base
  `SalaryAndMonthSalaryIncome` da 80 357 por las mismas 4,5 h, porque la comisión es constitutiva: base 3 000 000).
- **CA-4.** Los recurrentes **siguen sin sumar**: no son capturas de la quincena (no están en `period_inputs` ni cuentan para
  `hasInputs`). Un empleado sin capturas sigue con `inputsTotal` nulo, y la nota del período no cuenta.
- **CA-5.** Un empleado al que el motor no puede valorar porque no es liquidable (bloqueado, o en una segunda quincena sin resultado de
  la primera) aporta 0 por sus horas: no hay entrada del motor para él, y liquidar ya responde `422 payroll.liquidation.blocked`. Sus
  ingresos y deducciones siguen sumando.
- **CA-6.** Sin N+1 propio: el valor de las horas sale del plan de liquidación, que corre **a lo sumo una vez por lectura** del detalle
  del período o del empleado, y sólo si el período es editable y tiene horas capturadas (en `Liquidated` se reutiliza el plan que ya se
  arma para `sourceChanged`). La lista de períodos y los demás caminos que sólo arman el encabezado (`ComposeHeaderAsync`) no corren
  ningún plan nuevo. Las lecturas por empleado que el plan ya hace hoy (acumulado de recurrentes, fotos de vacaciones, IBC previo de
  ausencias) son las del planificador, no se agregan aquí, y quedan anotadas en § 2.
- **CA-7.** La fórmula no se duplica: el valor sale de `PayrollEngine`, y la liquidación usa el mismo camino (las pruebas de oro de
  `Golden/` siguen en verde y `PayrollEngine.Version` no cambia, porque ninguna regla cambia).
- **CA-8.** El DTO explica el campo: el `<param name="InputsTotal">` de `PayrollEmployeeRowDto` deja de decir que las horas no suman y
  dice de dónde sale su valor en cada estado. Sin campos nuevos en el contrato.

`Evidencia: API` — cambia lo que significa un campo que ya viaja (`inputsTotal` del detalle del período, `GET …/periods/{periodId}`).
`Prototipo: no aplica`
`Necesidad: no aplica`

### Lo que no entra: la guarda de extensión contra períodos congelados sin resultado del empleado

Se revisó el código y es una **decisión de producto**, no un seguimiento técnico. No va en `Pasos`:

- **El puerto que comparten salario, altas y contrato excluye esos períodos a propósito.** `IPayrollFrozenPeriods.ListWithResultOfAsync`
  (`src/Modules/Payroll/Modules.Payroll.Application/IPayrollFrozenPeriods.cs`) dice: «Un empleado excluido o dado de alta después no
  tiene resultado, así que esos períodos no salen». `AddSalary`, `AddAssignment`, `RewriteSalary`, `RewriteAssignment` y
  `ContractPayrollGuard` (renovar, convertir a indefinido, reincorporar, terminar, cambiar tipo, desactivar) usan ese mismo puerto, por
  el adaptador `src/Bootstrapper/FrozenPayrollPeriods.cs` (merge `b413c38ef`, spec `2026-11-28-hr-salario-usado-por-nomina-design.md`:
  «Una alta con fecha posterior a la última nómina congelada pasa como hoy»).
- **Cambiarlo sólo en la extensión deja reglas opuestas para el mismo caso.** `CreateEmployeeHandler` (`CreateEmployee.cs`) no consulta
  la nómina: un empleado nuevo con inicio dentro de una quincena aprobada entra sin error. Reincorporar es, para la nómina, lo mismo que
  una alta; con el cambio, reincorporar con inicio el 2026-11-20 en una compañía cuya 16–30 está aprobada daría 422, y dar de alta a
  otra persona con la misma fecha pasaría.
- **Y bloquea un flujo que hoy es legítimo:** registrar tarde una prórroga de un contrato a término fijo que venció antes de la
  quincena aprobada (el empleado no tenía contrato ese día, así que no tiene resultado) obligaría a reabrir una nómina aprobada o
  cerrada. Puede ser lo correcto —esos días hoy nunca se pagan, porque nada levanta `sourceChanged` en un período congelado—, pero es
  decidir qué se le exige a RR. HH., y el mismo argumento alcanza a las altas.

Pregunta para el owner (va en el comentario de cierre): ¿las fechas de Hr que caen en una quincena congelada en la que el empleado
**no** está (alta, reincorporación, prórroga tardía) deben rechazarse para obligar a reabrir? Si sí, el cambio va en el puerto
(una consulta por compañía y rango, sin el filtro de resultado) para **todos** sus usuarios, incluida el alta, no sólo en
`ContractPayrollGuard`.

## 2. Diseño

### Lo verificado en el código (develop 255373258)

- `PeriodInputsTotal.ValueOf` (`Modules.Payroll.Application/PeriodInputsTotal.cs`) da 0 a `ConceptKind.Overtime`: por eso la columna
  sale en $0 con sólo horas, la pregunta del owner.
- La hora la valora `OvertimeRule.Compute(input, salaryInForce, salaryIncomeMonth)` (`Domain/Engine/OvertimeRule.cs`). Sus dos
  argumentos salen de los pasos previos de `PayrollEngine.Liquidate`: `SalaryRule` (tramo del último día cubierto, que depende de
  `WorkedDaysRule`) y, con base `SalaryAndMonthSalaryIncome`, `prior.SalaryIncome + incomes.SalaryIncome + recurring.SalaryIncome`
  (`IncomeRule`, `RecurringConceptRule`, que necesita días de vacaciones y de ausencia). Recalcular eso fuera del motor es duplicar la
  liquidación.
- La entrada completa del motor (`EngineInput`) sólo la arma `LiquidationPlanner.PlanAsync` (con `EngineInputFactory.Build`), por
  empleado liquidable. Los bloqueados y excluidos no tienen entrada.
- `PeriodApprovals.StateAsync(withSource: true)` ya corre `PlanAsync` en cada lectura de un período `Liquidated` con huella
  (`sourceChanged`), y `PeriodComposer.HeaderAsync` lo llama siempre con `withSource: true`. `ComposeHeaderAsync` (lista de períodos,
  `EnsureCurrentPeriods`) también pasa por ahí.
- `PayrollEngine.Liquidate` corre `VacationPayRule`, `AbsencePayRule` y otras reglas que leen fotos de vacaciones y tasas de
  incapacidad; `LiquidatePeriodHandler` exige antes `vacationPayments.EnsurePaidAsync` e `IllnessRates.CompleteAsync`. El tramo hasta
  `OvertimeRule` (trabajados, días de vacaciones, días de ausencia, salario, ingresos, recurrentes, horas) no las necesita.
- Capturar en `Liquidated` marca el período desactualizado (`PayrollPeriod.ReplaceInputs` → `MarkOutdatedAfterEdit`, sólo
  `Liquidated`); en `Reopened` se captura sin marca y el resultado guardado queda viejo hasta la próxima liquidación (por eso
  `Reopened` se valora con el plan, no con lo guardado). En `Approved`/`Closed` no se captura (`EnsureEditable`), así que lo guardado
  corresponde a las capturas.
- `PayrollResultMapper`/`EmployeeResult.Liquidation.Lines` guardan la línea de cada captura con código `overtime:{conceptId}`.
- `UpdatePayrollSettings` no desactualiza períodos; un cambio de base sólo se ve por `sourceChanged` en `Liquidated`.

### Las piezas (módulo Payroll; Domain y Application; patrón: motor puro + composición BFF en `PeriodComposer`)

- **`PayrollEngine.ValueOvertime(EngineInput input) : OvertimeOutcome`** (Domain, público). Extrae de `Liquidate` el tramo inicial
  —`WorkedDaysRule`, `VacationDaysRule`, `AbsenceDaysRule`, `SalaryRule`, `IncomeRule`, `RecurringConceptRule`, `OvertimeRule`— a un
  método privado que devuelve esos resultados (un record privado), y `Liquidate` lo usa en lugar de repetirlo. `ValueOvertime` devuelve
  sólo el `OvertimeOutcome`. Refactor sin cambio de regla: `Version` queda igual; la red son las pruebas de oro y `PayrollEngineTests`.
- **`OvertimeRule.CodePrefix = "overtime:"`** (constante). La regla arma el código con ella, y quien lee lo guardado filtra con ella:
  sin el literal repetido.
- **`PeriodInputsTotal`** (Application) recibe, además de las capturas, el valor de las horas por empleado
  (`IReadOnlyDictionary<Guid, decimal>`) y lo suma al neto. Un empleado sin valor en ese diccionario aporta 0 por sus horas (CA-5). Gana
  dos fuentes de ese diccionario, sin consultas propias:
  - `FromSaved(IEnumerable<EmployeeResult>)`: suma de las líneas con `OvertimeRule.CodePrefix` de cada resultado (CA-2).
  - `FromPlan(LiquidationPlan)`: `PayrollEngine.ValueOvertime(planned.Input).Total` de cada liquidable con horas (CA-1, CA-3).
- **`PeriodComposer`** inyecta `LiquidationPlanner`. En `ComposeAsync` y `ComposeEmployeeAsync` (no en `ComposeHeaderAsync`):
  - congelado → `FromSaved(stored)`;
  - editable con alguna captura `Overtime` → un solo `PlanAsync` y `FromPlan`;
  - editable sin horas → diccionario vacío, sin plan (salvo el de `sourceChanged`, que se reutiliza).
  El plan, si existe, se pasa a `PeriodApprovals` para que `sourceChanged` no planee otra vez (CA-6).
- **`PeriodApprovals.StateAsync`** acepta un plan ya armado (sobrecarga o parámetro opcional) y, si lo trae, compara su huella en
  lugar de llamar a `PlanAsync`. Sin plan, se comporta como hoy.
- **`PayrollEmployeeRowDto`**: sólo cambia el `<param name="InputsTotal">` (CA-8), con el motivo BFF que ya tiene.

### Decisiones tomadas (ajustables por el owner)

- **Decisión tomada: en `Liquidated` el valor de las horas es el de hoy (plan), no el guardado.** Es lo que pide el encargo («antes de
  liquidar (Draft, Liquidated, Reopened)») y coincide con lo guardado salvo que Hr o la configuración hayan cambiado, caso en que la
  pantalla ya muestra `sourceChanged`. (ajustable por el owner)
- **Decisión tomada: un empleado no liquidable aporta 0 por sus horas** (CA-5): sin contrato único, puesto o clase de riesgo no hay
  entrada del motor, y valorarlo con otra cifra sería inventar. (ajustable por el owner)
- **Decisión tomada: los recurrentes no suman** (CA-4): el encargo lo declara y no son capturas de la quincena.
- **Decisión tomada: la respuesta de `PUT …/inputs` (`ComposeEmployeeAsync`) también valora las horas,** porque es la misma fila; eso
  agrega un plan a ese `PUT` cuando el período tiene horas. (ajustable por el owner)

### Lecturas del planificador (anotado, fuera de alcance)

`PlanAsync` lee por período (Hr, recurrentes de la compañía, primera quincena, capturas, vacaciones y ausencias del mes) y, por empleado,
sólo cuando aplica: `RecurringAccumulation.AccumulatedAsync` (quien tiene recurrentes), `VacationInputBuilder` (quien tiene vacaciones
pagadas en otra quincena) y `AbsenceInputBuilder` (IBC del mes anterior). Esas lecturas ya ocurren hoy en cada lectura de un `Liquidated`
y en cada liquidación. Agruparlas por compañía es una mejora del planificador que este spec no hace; si el owner la quiere, va en su
propia tarjeta. Este spec no agrega ninguna consulta por fila.

### Alternativas descartadas

- **Camino corto: valorar las horas con `salario ÷ 30 ÷ (jornada ÷ 6) × factor` en `PeriodInputsTotal`.** Duplica `OvertimeRule`, se
  equivoca con la base `SalaryAndMonthSalaryIncome` (le faltan ingresos del mes y recurrentes) y con cambios de salario dentro de la
  quincena. Prohibido por el encargo.
- **Correr `PayrollEngine.Liquidate` completo en la lectura.** Lee fotos de vacaciones y tasas de incapacidad que `LiquidatePeriod` valida
  antes (`not_paid_yet`, `IllnessRates`); en un `Draft` podría fallar o dar otra cifra. `ValueOvertime` corta en las horas.
- **Usar siempre lo guardado (última liquidación) y 0 antes de liquidar.** Es la propuesta del spec del 2026-12-04, y es justo lo que el
  owner reporta como error: antes de liquidar la columna sale en $0.
- **Agregar un campo `overtimeTotal` al DTO.** El encargo pide no tocar el contrato salvo que sea indispensable; no lo es.
- **Valorar en `ComposeHeaderAsync` también.** El encabezado no usa `inputsTotal` y multiplicaría planes en la lista de períodos.

No hay migración, permiso, ruta ni código de error nuevo. No hay referencia nueva entre módulos ni cambio en `tests/ArchitectureTests/`.

## 3. Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
| --- | --- |
| Extraer el tramo del motor sin cambiar la regla | `src/Modules/Payroll/Modules.Payroll.Domain/Engine/PayrollEngine.cs` (`Liquidate`, comentario de la línea de `OvertimeRule`) |
| Sumar líneas guardadas por prefijo de código | `src/Modules/Payroll/Modules.Payroll.Application/LiquidatePeriod.cs` (`ToResult`, prefijo `recurring:`) |
| Recorrer el plan por liquidable | `src/Modules/Payroll/Modules.Payroll.Application/LiquidatePeriod.cs` (`plan.Liquidable.Select(...)`) |
| Agregado por empleado sin consulta por fila | `src/Modules/Payroll/Modules.Payroll.Application/PeriodInputsTotal.cs`, `PeriodComposer.BuildViewAsync` |
| Pasar lo ya calculado para no planear dos veces | `src/Modules/Payroll/Modules.Payroll.Application/PeriodApprovals.cs` (`withSource`) |
| Pruebas del motor con entrada armada a mano | `tests/Modules/Payroll/Modules.Payroll.UnitTests/Engine/OvertimeRuleTests.cs`, `Engine/PayrollEngineTests.cs`, `Engine/EngineTestData.cs` |
| Pruebas del total | `tests/Modules/Payroll/Modules.Payroll.UnitTests/PeriodInputsTotalTests.cs` |
| Prueba de API del total, liquidar, aprobar y reabrir | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollInputsApiTests.cs` (`ThePeriodRowsCarryTheInputsTotalBeforeLiquidating`), `PayrollEndToEndApiTests.cs`, `PayrollSettingsApiTests.cs` (cuerpo del `PUT …/settings`) |
| Evidencia de API | `tests/Shared/ApiEvidence.cs` (uso en `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/ContractExtensionPayrollGuardApiTests.cs`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones: APIs como BFF —el total lo calcula el backend y el motivo vive en el DTO—; ningún status se arma a mano;
  capas verificadas por `tests/ArchitectureTests/` (el motor sigue en Domain, sin dependencias; Application no referencia EF Core).
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (por eso CA-5 da 0 y no una cifra estimada); la autoridad es
  el código (el spec del 2026-12-04 y el comentario de `PeriodInputsTotal` se corrigen); sin migración; commits con `Session:` y
  `Co-Authored-By:`; «Specs, planes y contratos no piden aprobación» (las decisiones de § 2 se registran en el cierre).
- `CLAUDE.md` § Gotchas: editar `.cs` con la herramienta de edición (literales con tildes en los comentarios del DTO); el subagente usa
  rutas absolutas del worktree; `Api.exe` bloquea la integración; `dotnet build | tail` esconde el exit code.
- `CLAUDE.md` § Cómo se escriben los mensajes: los comentarios nuevos tutean, en español colombiano.
- `.claude/rules/pruebas-y-entorno-local.md`: harness de integración, motor de contenedores (Kiri en Windows), integración filtrada por
  nombre mientras se itera.
- Presupuesto de pruebas del `CLAUDE.md` del workspace y `CLAUDE.md` § Ejecución de planes: dos bloques, un implementador cada uno, una
  revisión por bloque, el gate (`.\scripts\test-feature.ps1`) lo corre quien cierra la rama; el RED de compilación no levanta contenedores.
- No hay archivo de `.claude/rules/` para Payroll; `rrhh.md` no aplica (Hr no cambia).

## 5. Archivos

Modificar:

- `src/Modules/Payroll/Modules.Payroll.Domain/Engine/PayrollEngine.cs` — `ValueOvertime` y el tramo inicial compartido con `Liquidate`.
- `src/Modules/Payroll/Modules.Payroll.Domain/Engine/OvertimeRule.cs` — `CodePrefix`.
- `src/Modules/Payroll/Modules.Payroll.Application/PeriodInputsTotal.cs` — valor de las horas por empleado, `FromSaved`, `FromPlan`;
  resumen y `remarks` corregidos (recurrentes siguen fuera).
- `src/Modules/Payroll/Modules.Payroll.Application/PeriodComposer.cs` — `LiquidationPlanner`, un plan por lectura del detalle, fuente
  según el estado.
- `src/Modules/Payroll/Modules.Payroll.Application/PeriodApprovals.cs` — acepta el plan ya armado.
- `src/Modules/Payroll/Modules.Payroll.Application/PayrollDtos.cs` — `<param name="InputsTotal">`.
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/Engine/PayrollEngineTests.cs` — pruebas de `ValueOvertime`.
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/PeriodInputsTotalTests.cs` — horas que suman, empleado sin valor, lo guardado.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollInputsApiTests.cs` — el total con horas antes de liquidar (literal
  nuevo y evidencia) y en `Liquidated`, `Approved` y `Reopened`.
- `docs/superpowers/specs/2026-12-04-payroll-inputs-total-design.md` — § «Horas extra y recurrentes» dice que el owner lo decidió y
  enlaza este spec.

No se crea ningún archivo de código. `src/Bootstrapper/QepServiceCollectionExtensions.cs` no cambia: `PeriodComposer` y
`LiquidationPlanner` ya están registrados como `Scoped` y no hay dependencia circular (`LiquidationPlanner` no depende del compositor).

## 6. Pasos

Dos bloques, un implementador cada uno; cada paso es un commit. El RED de compilación no levanta contenedores. Integración filtrada por
nombre mientras se itera; la clase `PayrollInputsApiTests` completa una vez al final del bloque B. El gate lo corre quien cierra.

### Bloque A — el motor y el total (unidad; CA-1 a CA-5, CA-7)

1. **`ValueOvertime` (CA-1, CA-3, CA-7).** RED en `Engine/PayrollEngineTests.cs`:
   - `ValueOvertimeGivesTheSameAmountAsTheOvertimeLinesOfTheLiquidation`: con `EngineTestData.Input` y dos capturas (`ExtraDay` y
     `ExtraNight`) más un ingreso constitutivo, `ValueOvertime(input).Total` es igual a la suma de las líneas cuyo código empieza por
     `OvertimeRule.CodePrefix` en `PayrollEngine.Liquidate(input).Lines` (comparación contra otra ruta de cálculo).
   - `ValueOvertimeWithTheMonthIncomeBaseCountsTheSalaryIncome`: salario 2 500 000, base `SalaryAndMonthSalaryIncome`, 500 000 de
     ingreso constitutivo, 4,5 h `ExtraDay`, foto legal de 2026-11-01 → **80 357** (literal resuelto a mano en la prueba:
     4,5 × 1,25 × 3 000 000 × 6 ÷ 1 260 = 80 357,14).
   - `ValueOvertimeWithoutHoursIsZero`.
   Falla por compilación (`ValueOvertime` y `CodePrefix` no existen). GREEN: `CodePrefix` en `OvertimeRule` (y su uso al armar el código),
   el tramo inicial privado y `ValueOvertime`; `Liquidate` usa el tramo. Cierre del paso: `Modules.Payroll.UnitTests` completo
   (incluye `GoldenCaseTests` y `AbsenceGoldenTests`) en verde.
2. **El total suma el valor de las horas (CA-1, CA-4, CA-5).** RED en `PeriodInputsTotalTests`: reemplaza
   `OvertimeHoursAddNothingButTheEmployeeStillHasATotal` por `OvertimeAddsTheValueGivenForTheEmployee` (Ana con sólo horas y valor
   66 964 → 66 964; Beto con horas, 50 000 de ingreso y valor 10 000 → 60 000) y agrega `AnEmployeeWithHoursButNoValueAddsZeroForThem`
   (sin entrada en el diccionario → sólo el neto) y `AnEmployeeWithoutInputsStillHasNoTotalEvenWithAValue` (nulo). Las otras tres pruebas
   pasan el diccionario vacío y no cambian de valor. Falla por compilación. GREEN: la firma nueva de `ByEmployee` y la suma.
3. **Las dos fuentes del valor (CA-2, CA-3, CA-5).** RED en `PeriodInputsTotalTests`:
   - `FromSavedSumsOnlyTheOvertimeLinesOfEachResult`: dos `EmployeeResult` armados con líneas `overtime:…` (66 964 y 1 000), `income:…`
     y `salary` → 67 964 para el primero, sin el ingreso ni el salario; el segundo, sólo con `salary`, no aporta horas.
   - `FromPlanValuesOnlyTheLiquidableEmployees`: un `LiquidationPlan` con un liquidable con horas (entrada de `EngineTestData`) y un
     bloqueado → el liquidable tiene el valor de `ValueOvertime` de su entrada (el literal 80 357 del paso 1, con la misma entrada) y el
     bloqueado no aparece.
   Falla por compilación. GREEN: `FromSaved` y `FromPlan`; resumen y `remarks` de `PeriodInputsTotal` corregidos.

Cierre del bloque: build de la solución sin pipe, `Modules.Payroll.UnitTests` completo y `ArchitectureTests`.

### Bloque B — la lectura del detalle (integración; CA-1 a CA-3, CA-6, CA-8)

4. **El detalle valora las horas antes de liquidar (CA-1, CA-6, CA-8).** RED en `PayrollInputsApiTests`:
   `ThePeriodRowsCarryTheInputsTotalBeforeLiquidating` pasa a esperar **546 964** (comentario con la cuenta de CA-1) y escribe la
   evidencia `TestResults/evidencia/payroll_period_inputs_total_with_overtime.json` con `ApiEvidence.WriteAsync` sobre el `GET` del
   detalle; el empleado sin capturas sigue nulo. Agrega `AnEmployeeWithOnlyHoursHasTheirValueAsTotal` (sólo 4,5 h `ExtraDay` →
   `inputsTotal` 66 964 y `hasInputs` verdadero, también en `GET …/employees/{employeeId}` y en la respuesta del `PUT …/inputs`). Fallan
   con 480 000 y 0. GREEN: `PeriodComposer` con `LiquidationPlanner`, un plan sólo en período editable con horas, `FromPlan`; plan
   compartido con `PeriodApprovals`; `<param name="InputsTotal">` reescrito.
5. **Liquidar no lo mueve, aprobar lo congela y reabrir lo recalcula (CA-2, CA-3).** RED en `PayrollInputsApiTests`:
   `TheInputsTotalKeepsItsValueAcrossLiquidatingApprovingAndReopening`: con el cuerpo de CA-1, `inputsTotal` es 546 964 en `Draft`,
   después de liquidar (`Liquidated`) y después de aprobar; además coincide con lo guardado (suma de las líneas `overtime:` del `result`
   del `GET …/employees/{employeeId}` más 480 000). Con el período aprobado, `PUT …/companies/{companyId}/settings` con
   `overtimeBase = SalaryAndMonthSalaryIncome` → el detalle sigue en 546 964 (lo guardado). `POST …/reopen` con motivo → **560 357**
   (480 000 + 80 357, la base nueva). Falla en `Approved` mientras la fuente congelada no esté conectada, o en `Reopened` si se usara lo
   guardado; si el paso 4 ya conectó las dos ramas y la prueba pasa a la primera, su RED es una mutación temporal (usar `FromPlan` también
   en congelado), anotada literal y revertida en el mismo paso. GREEN: `FromSaved` en `Approved`/`Closed`.
6. **Corrección del spec anterior (sin prueba).** `2026-12-04-payroll-inputs-total-design.md`, § «Horas extra y recurrentes»: la
   decisión la tomó el owner el 2026-12-13 (horas sí, recurrentes no) y el detalle vive en este spec.

Cierre del bloque: build sin pipe, `Modules.Payroll.UnitTests`, `ArchitectureTests` y la clase `PayrollInputsApiTests` completa (con
`-e DOCKER_HOST=npipe://./pipe/kiri` si se corre a mano en Windows), después de mirar que no haya otra corrida de integración en la
máquina.

Cobertura: CA-1 → 1, 2, 4; CA-2 → 3, 5; CA-3 → 1, 3, 5; CA-4 → 2; CA-5 → 2, 3; CA-6 → 4; CA-7 → 1; CA-8 → 4.

Evidencia: `TestResults/evidencia/payroll_period_inputs_total_with_overtime.json`, escrita por `ApiEvidence.WriteAsync` desde
`ThePeriodRowsCarryTheInputsTotalBeforeLiquidating` (paso 4), con los datos de seed del harness.

## 7. Atajos prohibidos

- **Repetir la fórmula de la hora** (`base × 6 ÷ (30 × jornada) × factor`) o el cálculo de `salaryIncomeMonth` fuera de
  `PayrollEngine`/`OvertimeRule`, aunque sea «sólo para la lectura».
- **Copiar los pasos iniciales de `Liquidate` en `ValueOvertime`** en vez de extraerlos a un solo método que usen los dos.
- **Subir `PayrollEngine.Version`** o tocar una prueba de oro para que pase: el refactor no cambia ninguna regla; si una de oro cambia, el
  refactor está mal.
- **Correr `PayrollEngine.Liquidate` completo en la lectura** o atrapar su excepción para devolver 0.
- **Un `try/catch` que trague un error del plan o del motor** y deje la fila en 0: un error ahí es un error de la lectura.
- **Planear en `ComposeHeaderAsync`**, planear dos veces en una misma lectura, o hacer una consulta por fila para valorar horas.
- **Valorar a un bloqueado con una cifra estimada** (salario de Hr sin el motor): aporta 0 (CA-5).
- **Sumar los recurrentes** al total.
- **Un campo nuevo en `PayrollEmployeeRowDto`** o un endpoint aparte para las horas.
- **El literal `"overtime:"` repetido** fuera de `OvertimeRule.CodePrefix`.
- **Pruebas tautológicas:** el esperado de una prueba sale de un literal resuelto a mano (66 964, 80 357, 546 964, 560 357) o de otra
  ruta de cálculo (las líneas de la liquidación), nunca de llamar a `ValueOvertime` para calcular el esperado de la misma
  `ValueOvertime`.
- **Simular `LiquidationPlanner`, `IPayrollResultStore` o el motor** en las pruebas de API: se entra por HTTP con el harness.
- **Evidencia tomada a mano** (curl, Postman): sólo `ApiEvidence.WriteAsync` desde la prueba, con datos de seed.
- **Meter la guarda de extensión contra períodos sin resultado** en esta rama: es la decisión de producto de § 1.

## 8. Lo que queda al criterio del implementador

- El nombre y la forma del record privado del tramo inicial del motor, y si `ValueOvertime` devuelve el `OvertimeOutcome` entero o sólo
  el total, mientras `Liquidate` y `ValueOvertime` compartan el mismo código.
- Cómo viaja el plan de `PeriodComposer` a `PeriodApprovals` (sobrecarga, parámetro opcional o un campo del `View` privado), mientras
  haya a lo sumo un `PlanAsync` por lectura del detalle y `ComposeHeaderAsync` no planee más que hoy.
- Si `FromSaved`/`FromPlan` viven en `PeriodInputsTotal` o en un helper hermano del mismo archivo, y los nombres exactos.
- Cómo arma los `EmployeeResult` y el `LiquidationPlan` de las pruebas unitarias (con los constructores públicos o con
  `EngineTestData`), sin simular colaboradores.
- Los helpers de liquidar, aprobar, reabrir y cambiar la configuración en `PayrollInputsApiTests` (o reusar los de las clases vecinas).
- El texto exacto del `<param name="InputsTotal">` y de los comentarios, en español colombiano tuteando, si dice de dónde sale el valor
  de las horas en cada estado y que los recurrentes no suman.
- Si al conectar la fuente congelada también la usa `Closed` sin prueba propia: `Closed` sólo se alcanza desde `Approved` y comparte rama.
