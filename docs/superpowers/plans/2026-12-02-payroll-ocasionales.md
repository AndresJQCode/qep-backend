# Nómina: ingresos ocasionales y «Ya pagado» — plan (backend)

Spec: [`2026-12-02-payroll-ocasionales-design.md`](../specs/2026-12-02-payroll-ocasionales-design.md), aprobado por el owner el
2026-12-02 («aprobado», D-1 a D-5 como se recomiendan). Tarjeta: <https://trello.com/c/aMuVTujS>. Rama `feature/payroll-ocasionales`.
Un implementador, un commit por bloque. Sin cambios en `tests/ArchitectureTests/`.

## Bloque 1 — Motor y huella (Domain, `InputFingerprint`)

- Antes de tocar el motor: dos huellas literales del código actual (ingreso sin marca; segunda quincena con `prior`).
- `IncomeInput.Occasional`, `IncomeOutcome`/`MonthIncome`/`MonthAccumulators` con lo ocasional aparte, `IbcRule` sólo en el rastro,
  versión `2026.12.1`, huella que quita `occasional: false` y `occasionalIncome: 0`.
- Pruebas: `IbcRuleTests`, `IncomeAndRecurringRuleTests`, `PayrollEngineTests`, `InputFingerprintTests` y los casos de oro sin editar montos.

## Bloque 2 — Persistencia, captura, conceptos y recurrentes

- `PeriodInput`, `PayrollConcept`, `SystemConcept`, `ResolvedConcept`, DTO, validadores, D-2 y D-5.
- Migración única `AddOccasionalAndAlreadyPaid`, generada con `dotnet ef`; no se aplica a ninguna base existente.
- Pruebas: unitarias de validadores y catálogo; `OccasionalIncomeApiTests` y `PayrollPersistenceTests` (filtradas).

## Bloque 3 — Excel de novedades

- Columnas `OCASIONAL` y `YA PAGADO`, opcionales al leer; parser con cada fila de la tabla del spec; vista previa.
- Pruebas: `InputsImportRowParserTests`, `ClosedXmlInputsImporterTests`, `PayrollInputsImportApiTests` (filtradas).

## Desviaciones y precisiones

Ninguna cambia el contrato ni la arquitectura.

- **V-1.** `PUT` de concepto sin `defaultOccasional` conserva el valor **que muestra el catálogo**. Sólo se distingue de la columna si un
  pod viejo dejó `default_occasional = true` con una clasificación distinta de «no»: esa marca, que la API ya mostraba apagada, no
  revive sola al volver el concepto a no constitutivo.
- **V-2.** El spec no da el texto del 422 de D-5 en `conceptId`. Se usa «Un concepto ocasional no puede ser recurrente.»
- **V-3.** El spec no da el texto de los tres códigos de fila nuevos; se redactan con el estilo de los de hoy.
- **V-4.** Al crear un concepto la auditoría nombra hoy sólo `kind` y `name`; `defaultOccasional` se suma cuando es `true`.
