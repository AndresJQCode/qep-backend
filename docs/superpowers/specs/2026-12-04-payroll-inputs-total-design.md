# Nómina: total de novedades por empleado en el detalle del período

Fecha: 2026-12-04. Estado: **contrato aprobado por el owner** (tarjeta <https://trello.com/c/B3BOggCG>).
Necesidad: <https://trello.com/c/JEEpcDuJ>
Rama: `feature/payroll-inputs-total`, sobre `develop` `aa5999b86`.

## Pedido

Copia literal del pedido del owner:

> mostrar en la columna novedades el valor total de novedades del empleado en la ruta /payroll

## Contrato (aprobado, no se cambia)

`PayrollEmployeeRowDto` (`src/Modules/Payroll/Modules.Payroll.Application/PayrollDtos.cs`) gana un último campo,
`InputsTotal: decimal?` (`inputsTotal` en el JSON). Viaja en el detalle del período (`GET …/periods/{periodId}`, permiso
`payroll.period.read`) y, por ser la misma fila, también en el detalle del empleado y en las respuestas de capturas. Es
aditivo: sin permisos, rutas ni códigos de error nuevos.

## Criterios de aceptación

1. **CA-1.** `inputsTotal` = suma de lo capturado como novedad del empleado en esa quincena, **ingresos menos deducciones**
   (neto), en la moneda del tenant.
2. **CA-2.** No incluye lo que el motor deriva solo: auxilio de transporte, salud, pensión (ni ninguna otra línea del motor).
3. **CA-3.** Se calcula desde las capturas, también **antes de liquidar**: no depende de la liquidación.
4. **CA-4.** `null` cuando el empleado no tiene novedades en la quincena, igual que `hasInputs = false`.
5. **CA-5.** Sin N+1: una sola lectura por período, agrupada por empleado.
6. **CA-6.** El DTO explica el motivo (regla BFF: el total no se suma en el navegador).

## La tarjeta contra el código

- Las capturas viven en `period_inputs` y llegan con el agregado `PayrollPeriod.Inputs` (`Domain/PayrollPeriod.cs`), que ya
  se carga entero para armar el detalle (`PeriodComposer.BuildViewAsync` arma `hasInputs` de ahí). El total sale de esa
  misma colección en memoria, agrupada por empleado: **no hay consulta nueva** (CA-5).
- Valoración de cada línea: la misma del motor. `IncomeRule` y `DeductionRule` (`Domain/Engine/`) toman la captura y la
  redondean al peso con `PayrollRounding.ToPeso`; el total suma cada línea ya redondeada, así coincide con lo que el motor
  mostraría en esas líneas.
- «Ya pagado» (`AlreadyPaid`) no cambia ninguna cifra (`EngineInput.cs`, `IncomeInput`): el ingreso suma igual.
- La nota del empleado no es una captura y no cuenta para `hasInputs`; tampoco para el total.

## Horas extra y recurrentes: decidido por el owner el 2026-12-13

**Las horas extra sí suman al total; los recurrentes no.** El detalle vive en
[`2026-12-13-payroll-pending-design.md`](2026-12-13-payroll-pending-design.md): la valoración sale de
`PayrollEngine.ValueOvertime`, sin duplicar la liquidación. Lo que sigue es el análisis del 2026-12-04, anterior a esa decisión.

- **Horas extra (`Overtime`).** La captura es en horas, sin valor. El motor las valora en `OvertimeRule.Compute`, que
  necesita el `EngineInput` completo: salario vigente en la quincena, ingresos salariales del mes (cuando
  `OvertimeBase = SalaryAndMonthSalaryIncome`), la jornada semanal y los factores legales a la fecha. No hay un cálculo
  reutilizable sin armar la entrada del motor (Hr, valores legales, acumulados del mes) para cada empleado de la lista, que
  es duplicar la liquidación. **No se inventa:** las horas **no suman** al total (aportan 0). Un empleado con sólo horas
  capturadas tiene `hasInputs = true` e `inputsTotal = 0`.
- **Recurrentes.** No son capturas de la quincena (no están en `period_inputs` ni cuentan para `hasInputs`) y su valor
  depende del motor: modo proporcional a los días trabajados (descontando vacaciones y ausencias), tope restante y
  frecuencia (`RecurringConceptRule`). **No suman** al total.

## Pruebas

- Unitarias (`tests/Modules/Payroll/Modules.Payroll.UnitTests/PeriodInputsTotalTests.cs`): neto de ingresos menos
  deducciones, redondeo al peso por línea, horas que no suman, agrupación por empleado y ausencia de entrada para quien no
  tiene capturas.
- Integración (`PayrollInputsApiTests`, filtrada por nombre): en un período en Borrador, sin liquidar, el detalle del período
  trae `inputsTotal` con el neto del empleado con capturas y `null` para el que no tiene.
