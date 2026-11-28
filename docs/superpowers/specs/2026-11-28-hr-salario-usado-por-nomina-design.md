# RR. HH.: un salario ya usado en una nómina congelada no se reescribe

Fecha: 2026-11-28. Estado: **aprobado por el owner en conversación (2026-11-28): se bloquean la edición y las altas fechadas en un
período congelado.** Tarjeta: <https://trello.com/c/N8gsCU6N>.
Relacionada: <https://trello.com/c/W4Ijr9DW>, donde se decidió la misma regla para cargo y lugar de trabajo.

## Por qué

Hoy se puede reescribir un registro de salario que ya rigió en una nómina `Approved` o `Closed`. La nómina guardada no
cambia, pero el historial deja de cuadrar con lo pagado, y reabrir el período calcula otra cosa.

## Lo verificado en el código (develop `42f29f599`)

- **La reescritura no mira la nómina:** `Employee.RewriteSalary` y `EmploymentContract.RewriteSalary` exigen contrato
  activo y la confirmación, y nada más. La reescritura conserva la fecha (`RewritingKeepsTheEffectiveDate`): sólo
  cambian el monto, el teletrabajo y el reconocimiento de bajo el mínimo.
- **Cargo y lugar ya tienen la regla y el puerto:**
  - `AssignmentPayrollGuard` calcula los días que rige un registro y rechaza con `hr.assignment.used_by_payroll` si
    alcanzan una nómina congelada de la empresa del contrato.
  - `IFrozenPayrollPeriods` es el puerto de Hr, con su adaptador en Bootstrapper sobre `IPayrollFrozenPeriods` de Payroll.
  - `EmployeeDetailComposer` pinta `canEdit` en cada `AssignmentRecordDto` con esa misma regla.
- **Las altas no se revisan:** `AddAssignment` y `AddSalary` no consultan la nómina. Un registro nuevo con fecha dentro de
  un período congelado cambia lo que ese período debió calcular.

## Diseño propuesto

### Regla

- **Reescribir un salario se rechaza** si los días que rige el registro alcanzan una nómina congelada de la empresa del
  contrato.
  - Los días que rige van desde su fecha hasta el día anterior al siguiente salario, o hasta el fin del contrato (abierto
    si no tiene fin).
  - Es la misma cuenta de `AssignmentPayrollGuard.RangeOf`, que se generaliza a cualquier registro con fecha, en vez de
    copiarse.
  - Código nuevo: **`hr.salary.used_by_payroll`**, 422 con «Reabre la nómina primero». Gemelo de
    `hr.assignment.used_by_payroll`.
- **También se bloquean las altas con fecha dentro de un período congelado**, para salario y para cargo y lugar. Esa
  fecha cambia lo que el período debió calcular.
  - Los códigos son los mismos de arriba: `hr.salary.used_by_payroll` y `hr.assignment.used_by_payroll`.
  - Una alta con fecha posterior a la última nómina congelada pasa como hoy.
- El orden es el de cargo y lugar: primero la confirmación (`hr.salary.rewrite_unconfirmed`) y después la nómina.

### Contrato

- `SalaryRecordDto` suma **`canEdit`**, que es falso si el registro alcanza una nómina congelada o si el contrato no es el
  vigente, como `AssignmentRecordDto.CanEdit`. Así la pantalla no ofrece «Editar» en un registro que el backend rechazaría.
- **Códigos nuevos:** sólo `hr.salary.used_by_payroll`. **Sin rutas nuevas.**
- Cambia el contrato (un campo y un código nuevos), así que el frontend lleva su propia tarjeta.

## Decisiones pendientes del owner

1. **¿Se bloquea igual que cargo y lugar, o se permite con advertencia?** Propongo bloquear, por consistencia y porque una
   advertencia no evita que el historial deje de cuadrar.
2. **¿Las altas con fecha dentro de un período congelado también se bloquean?** Propongo que sí, para salario y para cargo
   y lugar.

## Fuera de alcance

- Reabrir o recalcular nóminas.
- Los contratos anteriores: ya no se editan (`canEdit` falso).

## Pruebas (TDD)

- **Unitarias:**
  - la regla generalizada con un registro abierto, con el último del contrato y con una empresa distinta;
  - la reescritura de salario rechazada y permitida;
  - las altas dentro y fuera de un período congelado;
  - `canEdit` del salario.
- **Integración, filtrada por nombre:** `PUT` del salario con nómina congelada da 422 `hr.salary.used_by_payroll`, y `GET`
  de la ficha trae `canEdit` falso.
