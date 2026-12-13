# Fechas de RRHH contra quincenas congeladas sin el empleado — diseño

Fecha: 2026-12-13. Rama: `fix/frozen-period-hr-dates` (base `develop` 255373258). Repo: `qep-backend`. Tarjeta:
<https://trello.com/c/JtFLhn63>.

**Nombres.** Como en `docs/glosario.md`: **Empresa** es el tenant (`Tenant`); la entidad del módulo Companies se llama aquí
**compañía** (`Company`). **Quincena congelada de la compañía** es un período de nómina `Approved` o `Closed` de esa compañía,
**con o sin** resultado guardado del empleado. El spec `2026-12-12-orphan-references-followups-design.md` llamaba «período
congelado» sólo al que tiene resultado del empleado (`IPayrollFrozenPeriods.ListWithResultOfAsync`); ese sentido sigue vivo para
cerrar un contrato y para los registros de salario y cargo, y este spec no lo cambia.

## 1. Qué y por qué

Copia literal de la tarjeta:

> Título: [backend] Nómina: ¿rechazar fechas de RRHH que caen en una quincena aprobada en la que el empleado no está?
>
> Viene de «Por hacer». Hay que decidir:
>
> - ¿Las fechas de RRHH (alta, renovar, convertir a indefinido, reincorporar) que caen en una quincena `Approved`/`Closed` en la que
>   el empleado no tiene resultado deben responder 422? Recomiendo que sí, para todos los caminos que usan `IPayrollFrozenPeriods`
>   incluida el alta, porque esa quincena ya se pagó sin la persona y nadie se entera. Cambiar sólo la extensión de contrato dejaría
>   que el alta pase con la misma fecha y que reincorporar no.
> - Costo: una prórroga registrada tarde de un contrato a término fijo ya vencido exigiría reabrir el período.
>
> Verificado en el código: `IPayrollFrozenPeriods.ListWithResultOfAsync` excluye esos períodos a propósito («un empleado excluido o
> dado de alta después no tiene resultado») y `CreateEmployeeHandler` no consulta la nómina. Origen: seguimiento de
> https://trello.com/c/3LgjlTOf.

Decisión del owner, literal (comentario de la tarjeta, 2026-12-12): «Si» (a «¿Rechazo las fechas de RRHH —alta, renovación,
conversión a indefinido y reincorporación— que caen en una quincena aprobada en la que el empleado no está?», con la recomendación de
hacerlo en todos esos caminos). Costo aceptado: una prórroga registrada tarde exige reabrir la quincena.

Criterios de aceptación (rutas bajo `/api/v1/tenants/{tenantId}/hr`):

- **CA-1. Alta.** `POST …/employees` cuyo contrato nuevo (de `startDate` a `endDate`, o abierto si no tiene fin) alcanza una quincena
  congelada de la compañía del contrato responde `422 hr.contract.used_by_payroll` y no crea nada (ni empleado, ni historial, ni
  auditoría). Vale también para un inicio anterior a la quincena con contrato abierto o con fin dentro o después de ella.
- **CA-2. Renovar y convertir a indefinido sin resultado del empleado.** `POST …/employees/{employeeId}/contracts/{contractId}/renewals`
  y `POST …/contracts/{contractId}/convert-to-indefinite` responden `422 hr.contract.used_by_payroll` cuando los días agregados (del
  día siguiente al fin vigente hasta `newEndDate`, o abiertos) alcanzan una quincena congelada de la compañía **en la que el empleado
  no tiene resultado** (por ejemplo, porque la liquidación lo excluyó); el contrato conserva su fin y su duración. Con resultado ya
  respondían 422 y siguen igual.
- **CA-3. Reincorporar sin resultado del empleado.** `POST …/employees/{employeeId}/reincorporate` cuyo contrato nuevo alcanza una
  quincena congelada de la compañía del contrato nuevo en la que el empleado no tiene resultado (retirado antes de la quincena, o
  reincorporado en otra compañía) responde `422 hr.contract.used_by_payroll` y el empleado sigue sin contrato vigente.
- **CA-4. Importación.** `POST …/employees/import/preview` marca la fila cuyo contrato (de la fecha de ingreso a la fecha de retiro,
  o a la de fin, o abierto) alcanza una quincena congelada de su compañía con el error de fila `hr.import.row.contract_used_by_payroll`
  en el campo `startDate`, y la fila sale de `validRows`. `POST …/employees/import` con esa fila responde `422 hr.import.rows_invalid`
  y no escribe nada (es la regla de siempre: una fila con error frena todo el archivo).
- **CA-5. Lo que no bloquea.** No bloquean CA-1 a CA-4: un período `Draft`, `Liquidated` o `Reopened`; una compañía que no tiene
  período en esas fechas (todavía no existía, o nunca ha liquidado nómina), aunque otra compañía del tenant sí tenga la quincena
  congelada; un contrato que empieza después del fin de la quincena; un contrato a término fijo, o una fila importada con retiro, que
  termina antes del inicio de la quincena.
- **CA-6. Lo que no cambia.** Terminar, convertir de tipo (`…/conversion`) y desactivar siguen mirando sólo las quincenas con
  resultado del empleado (`EnsureClosingFreeAsync`), y lo mismo editar, agregar y eliminar registros de salario y de cargo
  (`hr.salary.used_by_payroll`, `hr.assignment.used_by_payroll`, `canEdit`). `IPayrollFrozenPeriods.ListWithResultOfAsync` no cambia.
  Las pruebas de `ContractClosingPayrollGuardApiTests` y las de registros de `AssignmentPayrollGuardApiTests` siguen en verde sin tocar
  su caso.
- **CA-7. El puerto.** `IPayrollFrozenPeriods.ListOfCompaniesAsync(tenantId, companyIds)` devuelve los períodos `Approved` y `Closed`
  del tenant en esas compañías, tengan o no resultados; no devuelve `Draft`, `Liquidated` ni `Reopened`, ni períodos de otra compañía
  u otro tenant.
- **CA-8. Documentación.** `README.md` (§ «Qué bloquea un `DELETE` de compañía o de empleado, y un cierre de contrato») y
  `.claude/rules/rrhh.md` dicen qué caminos miran quincenas congeladas sin resultado y cuáles sólo con resultado.

`Prototipo: no aplica`
`Necesidad: no aplica`
`Evidencia: API` — `POST …/employees` y `POST …/employees/import/preview` responden un 422 y un error de fila que antes no existían en
esos casos, y renovar, convertir a indefinido y reincorporar responden su 422 en casos nuevos. El código de fila
`hr.import.row.contract_used_by_payroll` es nuevo. Al cerrar se crea la tarjeta `[frontend]` con el contrato (skill
`qcode-dev-ai:entregar-al-otro-repo`).

## 2. Diseño

### Lo verificado en el código (develop 255373258)

- **El puerto de Payroll** (`src/Modules/Payroll/Modules.Payroll.Application/IPayrollFrozenPeriods.cs`) sólo tiene
  `ListWithResultOfAsync(tenantId, employeeId)`. Su implementación (`PayrollFrozenPeriods.cs`, Infrastructure) filtra
  `Approved || Closed` **y** `EmployeeResults.Any(result => result.PeriodId == period.Id && result.EmployeeId == employeeId)`. El
  resumen lo dice a propósito: un empleado excluido o dado de alta después no tiene resultado.
- **El puerto de Hr** (`IFrozenPayrollPeriods.ListForEmployeeAsync`) lo adapta `src/Bootstrapper/FrozenPayrollPeriods.cs`, que sólo
  traduce; la regla de qué bloquea la aplica Hr (`AssignmentPayrollGuard.Reaches`, que ya filtra por compañía).
- **`ContractPayrollGuard`** (Hr.Application, registrado en `QepServiceCollectionExtensions.cs:738`) tiene `EnsureClosingFreeAsync` y
  `EnsureExtendingFreeAsync(tenantId, employeeId, companyId, from, to)`; los dos leen `ListForEmployeeAsync`. Lo usan:
  - cierre: `TerminateContractHandler`, `ChangeContractTypeHandler`, `DeactivateEmployeeHandler`;
  - extensión: `RenewContractHandler` (`(finVigente + 1, newEndDate)` si hay fin), `ConvertContractToIndefiniteHandler`
    (`(finVigente + 1, abierto)` si hay fin) y `ReincorporateEmployeeHandler` (`(next.Terms.StartDate, next.Terms.EndDate)` en
    `next.Terms.CompanyId`), todos antes de mutar el agregado.
- **`CreateEmployeeHandler`** no consulta la nómina: `contractFactory.BuildAsync` → `Employee.Hire` → guardar.
- **La importación** (`ImportEmployeesHandler` y `PreviewEmployeeImportHandler`) corre el mismo `EmployeeImportAnalyzer`, que hoy no
  consulta la nómina; `ImportEmployeesHandler.Hire` llama a `Employee.Hire` y, con retiro, a `Employee.Terminate(retirementDate)`. Los
  errores de fila viajan en `EmployeeImportRowIssueDto` con códigos `HrErrorCodes.ImportRow.*` (`hr.import.row.*`), nunca como
  excepción; el gemelo de un código de dominio ya tiene precedente (`hr.legal_parameter.missing` ↔ `hr.import.row.legal_parameter_missing`).
- **Caminos que agregan días de contrato**, mirando los métodos públicos de `Employee` (`Employee.cs`): `Hire` (alta e importación),
  `Renew`, `ConvertToIndefinite` y `Reincorporate`. No hay otro: `UpdateProfile`, `SetPayment` y los de documentos no tocan fechas;
  `AddSalary`/`AddAssignment`/`Rewrite*`/`RemoveAssignment` mueven registros dentro del contrato; `Terminate` y `Deactivate` quitan
  días. **`ChangeContractType` no agrega días a la nómina:** el contrato que se convierte está `Active`, y Payroll lo lee abierto
  (`PayrollHrDirectory` pasa `contract.EndedOn`, nulo mientras está activo; `PayrollEligibility` usa `EndedOn ?? MaxValue`), así que
  el contrato nuevo cubre días que la nómina ya contaba. Queda fuera, como pide el encargo.
- **El guard de salario y altas** (fila «RR. HH.: salario y altas contra la nómina congelada» de `docs/estado.md`, `AddSalary.cs`,
  `AddAssignment.cs`, `RewriteSalary.cs`) usa `ListForEmployeeAsync` + `AssignmentPayrollGuard.EnsureAddedFree`/`EnsureFree`. Esas
  altas son de **registros** dentro de un contrato que ya existe, no de días de contrato: la decisión no las incluye y no cambian.
- **Pruebas que hoy crean contratos en una quincena aprobada y se rompen:** sólo
  `AssignmentPayrollGuardApiTests.AnEmployeeWithoutAResultIsNotListed`, que aprueba la quincena 2026-11-01..15 y **después** da de alta a
  otro empleado con el inicio por defecto de `HireBody` (2026-01-15, abierto). Con CA-1 ese alta responde 422. Las demás clases de
  `Modules.Payroll.IntegrationTests` dan de alta antes de liquidar (revisadas: `PayrollAbsencesPeriodsApiTests`,
  `PayrollEndToEndApiTests`, `PayrollExportApiTests`, `PayrollInputsImportApiTests`, `PayrollLiquidationApiTests`,
  `PayrollPeriodApiTests`, `PayrollVacationsApiTests`, `PayrollVacationLiquidationApiTests`, `ContractExtensionPayrollGuardApiTests`,
  `ContractClosingPayrollGuardApiTests`), y ninguna clase de `Modules.Hr.IntegrationTests` aprueba nóminas. No hay dobles de
  `IFrozenPayrollPeriods` ni de `IPayrollFrozenPeriods` en las pruebas.

### Las piezas

**El puerto (Payroll.Application + Payroll.Infrastructure + Bootstrapper + Hr.Application; patrón: puerto de lectura de Payroll
adaptado al de Hr, como `ListWithResultOfAsync`).**

- `IPayrollFrozenPeriods.ListOfCompaniesAsync(Guid tenantId, IReadOnlyCollection<Guid> companyIds, CancellationToken)`: los
  períodos del tenant en `Approved` o `Closed` de esas compañías, sin mirar resultados, ordenados por `StartDate`, como
  `PayrollFrozenPeriod`. Lista vacía de compañías → lista vacía sin consultar.
- `IFrozenPayrollPeriods.ListForCompaniesAsync(Guid tenantId, IReadOnlyCollection<Guid> companyIds, CancellationToken)` en Hr, y su
  traducción en `FrozenPayrollPeriods` (Bootstrapper), igual que `ListForEmployeeAsync`.

**La regla (Hr.Application; patrón: `ContractPayrollGuard` + `AssignmentPayrollGuard.EnsureExtendingFree`).**

- `ContractPayrollGuard.EnsureExtendingFreeAsync(tenantId, companyId, from, to, ct)` **pierde el `employeeId`** y lee
  `ListForCompaniesAsync(tenantId, [companyId])`. La regla pura (`AssignmentPayrollGuard.EnsureExtendingFree`, código
  `hr.contract.used_by_payroll`) no cambia. Como las quincenas con resultado del empleado en esa compañía son un subconjunto de las de la
  compañía, todo lo que hoy bloquea sigue bloqueando (CA-2 y CA-3 sólo suman casos). `EnsureClosingFreeAsync` sigue con
  `ListForEmployeeAsync` (CA-6).
- Renovar, convertir a indefinido y reincorporar sólo dejan de pasar el `employeeId`; la posición del guard no cambia.
- **Alta** (`CreateEmployeeHandler`): inyecta `ContractPayrollGuard` y, después de `contractFactory.BuildAsync` y antes de
  `Employee.Hire`, llama `EnsureExtendingFreeAsync(tenantId, contract.Terms.CompanyId, contract.Terms.StartDate, contract.Terms.EndDate)`.
- **Importación** (`EmployeeImportAnalyzer`): inyecta `IFrozenPayrollPeriods`; después del chequeo de documentos que ya existen, si
  quedan filas válidas, lee una vez `ListForCompaniesAsync(tenantId, compañías distintas de las filas válidas)` y, por cada fila con
  `AssignmentPayrollGuard.Reaches(frozen, row.Terms.CompanyId, row.Terms.StartDate, row.RetirementDate ?? row.Terms.EndDate)`, agrega
  el error `HrErrorCodes.ImportRow.ContractUsedByPayroll` (`hr.import.row.contract_used_by_payroll`, campo `startDate`) y la quita de
  las válidas. La vista previa y la confirmación lo heredan porque comparten el analizador. Mensaje:
  «El contrato alcanza una nómina aprobada o cerrada de la empresa en la que esta persona no está; reabre el período o cambia las
  fechas.»

### Decisiones tomadas (ajustables por el owner)

- **Decisión tomada: el alta, renovar, convertir a indefinido y reincorporar responden el mismo `hr.contract.used_by_payroll`** (422,
  sin mapa `errors`), no un código nuevo: es la misma regla («las fechas del contrato alcanzan una nómina congelada; reabre el
  período») y el frontend ya lo sabe mostrar en las tres rutas de extensión. (ajustable por el owner)
- **Decisión tomada: la importación usa un código de fila nuevo, `hr.import.row.contract_used_by_payroll`, en el campo `startDate`.**
  Los errores de fila son siempre `hr.import.row.*` en `EmployeeImportRowIssueDto` (precedente `legal_parameter_missing`), y el campo
  `startDate` es el que la persona corrige en el Excel. (ajustable por el owner)
- **Decisión tomada: la importación incluye la regla** (el encargo pedía incluirla o decirlo): importar una fila es el mismo
  `Employee.Hire` que el alta, y dejarla fuera permitiría por Excel lo que el formulario rechaza. El rango de la fila termina en la
  fecha de retiro si la trae, porque la importación termina el contrato ese día. (ajustable por el owner)
- **Decisión tomada: una compañía sin período en esas fechas no bloquea.** No hay quincena que se haya pagado sin la persona; sale
  solo de la consulta por compañía, sin caso especial. (ajustable por el owner)
- **Decisión tomada: el rango del alta usa `Terms.EndDate`**, como ya lo hace reincorporar, aunque Payroll lea abierto un contrato a
  término fijo que sigue activo (`EndedOn` nulo). (ajustable por el owner)
- **Consecuencia que el owner debe conocer (no es decisión nueva, sale de la suya):** además de la prórroga tardía, quedan frenados
  **el alta registrada tarde** (alguien que empezó hace meses y nadie lo registró: el contrato abierto alcanza todas las quincenas
  aprobadas desde su inicio, y habría que reabrirlas) y **la importación de personal con fechas de ingreso viejas en una compañía que
  ya aprobó nóminas en QEP**. En los dos casos es exactamente «la quincena ya se pagó sin la persona», que es lo que la decisión
  quiere hacer visible.

### Alternativas descartadas

- **Camino corto: sumar las quincenas sin resultado dentro de `ListWithResultOfAsync`.** Cambiaría también cerrar contratos y los
  registros de salario y cargo (CA-6), que el owner no incluyó; el nombre y el resumen del método dejarían de ser ciertos.
- **Camino corto: un parámetro `includeWithoutResult` en `ListForEmployeeAsync`.** Un booleano que cambia el significado del puerto;
  y el alta no tiene `employeeId` que pasar.
- **Un método booleano `AnyFrozenReachingAsync(tenant, company, from, to)` en el puerto de Payroll.** Movería la regla de qué
  bloquea al adaptador; hoy la decide Hr (`AssignmentPayrollGuard.Reaches`) y el adaptador sólo traduce (`FrozenPayrollPeriods.cs`).
- **Validar la importación en el parser (`EmployeeImportRowParser`).** El parser es puro y sincrónico; la consulta va en el analizador,
  como `FindTakenDocumentsAsync`.
- **Un código nuevo `hr.employee.hire_used_by_payroll` para el alta.** Ver decisiones.
- **Incluir `ChangeContractType`.** No agrega días que la nómina no contara (ver lo verificado); el encargo lo deja igual.

**Firmas y referencias.** No hay referencia nueva entre módulos: Hr sigue sin ver Payroll y el adaptador vive en el Bootstrapper.
Crecen dos puertos (uno por módulo) y cambia la firma pública de `ContractPayrollGuard.EnsureExtendingFreeAsync` (sólo la usan los
cuatro handlers de Hr). Ninguna prueba de `tests/ArchitectureTests/` cambia. Sin migración, sin ruta, sin permiso nuevos.

## 3. Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
| --- | --- |
| `IPayrollFrozenPeriods.ListOfCompaniesAsync` y su consulta | `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollFrozenPeriods.cs` (`ListWithResultOfAsync`) |
| `IFrozenPayrollPeriods.ListForCompaniesAsync` y su traducción | `src/Bootstrapper/FrozenPayrollPeriods.cs` (`ListForEmployeeAsync`) |
| Prueba del puerto | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/AssignmentPayrollGuardApiTests.cs` (`OnlyApprovedOrClosedPeriodsWithAResultAreListed`, `FrozenAsync`) |
| Guard en el alta | `src/Modules/Hr/Modules.Hr.Application/ReincorporateEmployee.cs` (guard después del factory, antes de mutar) |
| Error de fila con consulta en el analizador | `src/Modules/Hr/Modules.Hr.Application/EmployeeImportAnalyzer.cs` (bloque de `FindTakenDocumentsAsync` → `ImportRow.DocumentTaken`) |
| Pruebas de API de extensión y alta | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/ContractExtensionPayrollGuardApiTests.cs` (escenas, `SendAsync` con evidencia) |
| Escena con un excluido (integral) | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollExportApiTests.cs` (`NewSceneAsync`, `IntegralId`) y `PayrollLiquidationApiTests.UnsupportedEmployeesAreExcludedWithTheirReason` |
| Libro de Excel de la importación | `tests/Modules/Hr/Modules.Hr.IntegrationTests/EmployeeImportApiTests.cs` (`Row`, `Workbook`, `Upload`) |
| Evidencia de API | `tests/Shared/ApiEvidence.cs` (uso en `ContractExtensionPayrollGuardApiTests.SendAsync`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones: capas verificadas por `tests/ArchitectureTests/` (Hr no referencia Payroll; el adaptador va en el
  Bootstrapper); ningún status se arma a mano (`HrDomainException` → 422 por `src/Api/ApiExceptionHandler.cs`); todo método de
  repositorio o puerto recibe `tenantId`; API como backend for frontend (el error de fila nombra el campo que se corrige).
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (el código nuevo de fila queda como decisión tomada en la
  sección 2); sin migración; commits con `Session:` y `Co-Authored-By:`; «Specs, planes y contratos no piden aprobación» (las decisiones
  se registran en el cierre).
- `CLAUDE.md` § Gotchas: editar `.cs` con la herramienta de edición (literales con tildes en el mensaje de fila); rutas absolutas del
  worktree; `Api.exe` bloquea la integración.
- `.claude/rules/rrhh.md`: reglas de Hr; aquí se suma la de qué caminos miran quincenas sin resultado (CA-8).
- `.claude/rules/pruebas-y-entorno-local.md`: harness, motor de contenedores (Kiri), integración filtrada por nombre.
- Presupuesto de pruebas del `CLAUDE.md` del workspace y `CLAUDE.md` § Ejecución de planes: dos bloques con un implementador cada uno,
  una revisión por bloque, el gate lo corre quien cierra.

## 5. Archivos

Crear:

- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/HireFrozenPayrollGuardApiTests.cs` — CA-1, CA-4 y CA-5 del alta y la
  importación, con evidencia.

Modificar:

- `src/Modules/Payroll/Modules.Payroll.Application/IPayrollFrozenPeriods.cs` — `ListOfCompaniesAsync`.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollFrozenPeriods.cs` — su consulta.
- `src/Modules/Hr/Modules.Hr.Application/IFrozenPayrollPeriods.cs` — `ListForCompaniesAsync`.
- `src/Bootstrapper/FrozenPayrollPeriods.cs` — su traducción.
- `src/Modules/Hr/Modules.Hr.Application/ContractPayrollGuard.cs` — `EnsureExtendingFreeAsync` sin `employeeId`, por compañía; resumen.
- `src/Modules/Hr/Modules.Hr.Application/RenewContract.cs`, `ConvertContractToIndefinite.cs`, `ReincorporateEmployee.cs` — la llamada
  nueva y el comentario («con o sin resultado del empleado»).
- `src/Modules/Hr/Modules.Hr.Application/CreateEmployee.cs` — guard antes de `Employee.Hire`; resumen.
- `src/Modules/Hr/Modules.Hr.Application/EmployeeImportAnalyzer.cs` — el error de fila; resumen.
- `src/Modules/Hr/Modules.Hr.Domain/HrErrorCodes.cs` — `ImportRow.ContractUsedByPayroll`; el comentario de `ContractUsedByPayroll`
  nombra el alta.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/AssignmentPayrollGuardApiTests.cs` — prueba del puerto nuevo; en
  `AnEmployeeWithoutAResultIsNotListed`, el alta posterior empieza el 2026-11-16.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/ContractExtensionPayrollGuardApiTests.cs` — CA-2, CA-3 y CA-5 sin resultado;
  resumen de la clase.
- `README.md` — § «Qué bloquea un `DELETE` de compañía o de empleado, y un cierre de contrato»: viñeta del alta y la importación, la de
  extender (con o sin resultado) y la fila de `hr.contract.used_by_payroll` en la tabla.
- `.claude/rules/rrhh.md` — la regla de CA-8.

## 6. Pasos

Dos bloques, un implementador cada uno; cada paso es un commit. Integración filtrada por nombre mientras se itera; la clase completa
una vez al final del bloque. El RED de compilación no levanta contenedores. El gate (`.\scripts\test-feature.ps1`) lo corre quien
cierra la rama. Una prueba que fija un comportamiento que ya existe (marcada «caracterización») no puede fallar antes del cambio: su
RED es una mutación temporal del código de producción, anotada literal y revertida en el mismo paso. Reloj del harness: 2026-11-10,
quincena 2026-11-01..15.

### Bloque A — el puerto, la extensión y el alta (CA-1, CA-2, CA-3, CA-5, CA-6, CA-7)

1. **El puerto (CA-7).** RED en `AssignmentPayrollGuardApiTests`: `ApprovedOrClosedPeriodsOfACompanyAreListedWithOrWithoutResults`
   (escena de `NewSceneAsync`; liquidada → vacía; aprobada → `[(compañía, 2026-11-01, 2026-11-15)]` aunque se pida también otra
   compañía sin períodos; cerrada → igual; otro tenant → vacía; lista de compañías vacía → vacía), por
   `IPayrollFrozenPeriods.ListOfCompaniesAsync` resuelto del contenedor como `FrozenAsync`. Falla por compilación. GREEN: el método en
   los dos puertos, la consulta en `PayrollFrozenPeriods` y la traducción en `FrozenPayrollPeriods`.
2. **Extender sin resultado del empleado (CA-2, CA-3, CA-5).** RED en `ContractExtensionPayrollGuardApiTests`, con una escena nueva
   `ExcludedFixedTermSceneAsync` (un empleado liquidable indefinido desde 2025-01-01 y otro a término fijo **integral**, 25 000 000,
   `FixedTerm`, de 2025-11-11 a 2026-11-10, que la liquidación excluye por `SalaryTypeNotSupported`):
   - `AnApprovedPeriodWithoutTheEmployeeBlocksRenewing` (aprobar; renovar al excluido a 2026-11-30 → 422; el `GET` sigue con fin
     2026-11-10 y sin renovaciones; deja `TestResults/evidencia/renew_without_result_used_by_payroll_422.json`);
   - `AnApprovedPeriodWithoutTheEmployeeBlocksConvertingToIndefinite` (→ 422; sigue `FixedTerm` con su fin);
   - `AnApprovedPeriodWithoutTheEmployeeBlocksReincorporating` (escena indefinida más un segundo empleado liquidable; terminar al
     primero el 2026-10-31 antes de liquidar; aprobar; reincorporar el 2026-11-12 → 422; sigue sin contrato vigente; deja
     `reincorporate_without_result_used_by_payroll_422.json`).
   Fallan con 200. GREEN: `ContractPayrollGuard.EnsureExtendingFreeAsync` por compañía (`ListForCompaniesAsync`), sin `employeeId`, y
   los tres handlers ajustados. Las seis pruebas de hoy de la clase siguen en verde.
3. **Lo que no bloquea al extender (CA-5, caracterización).** En la misma clase: `ReincorporatingInACompanyWithoutPeriodsWorks`
   (terminado el 2026-10-31, quincena de la compañía principal aprobada, reincorporar el 2026-11-12 en la segunda compañía de
   `SeedSecondCompanyAsync`, que no tiene períodos → 200). RED por mutación: quitar el filtro de compañía de
   `AssignmentPayrollGuard.Reaches` y anotar la falla; revertir.
4. **El alta (CA-1, CA-5, CA-6).** RED en `HireFrozenPayrollGuardApiTests` (escena de `PayrollExportApiTests.NewSceneAsync`):
   - `AnApprovedPeriodBlocksHiringInsideIt` (aprobar; alta con inicio 2026-11-12 → 422 `hr.contract.used_by_payroll`; el tenant sigue
     con dos empleados en `GET …/employees`; deja `hire_used_by_payroll_422.json` por `ApiEvidence.WriteAsync`);
   - `AnApprovedPeriodBlocksHiringAnOpenContractThatStartedBefore` (inicio 2026-10-01, abierto → 422);
   - `AClosedPeriodBlocksHiring` (aprobar y cerrar; inicio 2026-11-12 → 422);
   - `HiringAfterTheApprovedPeriodWorks` (inicio 2026-11-16 → 201);
   - `AFixedTermThatEndsBeforeTheApprovedPeriodWorks` (`FixedTerm` de 2026-10-01 a 2026-10-31 → 201);
   - `ALiquidatedOrReopenedPeriodDoesNotBlockHiring` (liquidada → 201; aprobar y `reopen` → 201 con otro documento);
   - `HiringInACompanyWithoutPeriodsWorks` (segunda compañía sin períodos, inicio 2026-11-12 → 201).
   Las cuatro primeras fallan con 201. GREEN: guard en `CreateEmployeeHandler`. En el mismo paso, `AnEmployeeWithoutAResultIsNotListed`
   pasa a dar de alta al segundo empleado con inicio 2026-11-16 (con el GREEN responde 422 en su alta y deja de probar lo suyo); su
   aserción no cambia.

Cierre del bloque: build de la solución, `Modules.Hr.UnitTests`, `ArchitectureTests`, y completas `AssignmentPayrollGuardApiTests`,
`ContractExtensionPayrollGuardApiTests`, `ContractClosingPayrollGuardApiTests` (CA-6) y `HireFrozenPayrollGuardApiTests`.

### Bloque B — la importación y la documentación (CA-4, CA-5, CA-8)

5. **La importación (CA-4, CA-5).** RED en `HireFrozenPayrollGuardApiTests` (libro armado como `EmployeeImportApiTests.Row` /
   `Workbook` sobre `HrImportColumns.Ordered`, con la compañía «nombre - NIT» y el centro de trabajo de la escena):
   - `ThePreviewMarksARowThatReachesAnApprovedPeriod` (aprobar; tres filas: ingreso 2026-11-12; ingreso 2026-11-16; ingreso 2026-01-15
     con retiro 2026-10-31 y su motivo → 200 con un solo error, fila 2, `hr.import.row.contract_used_by_payroll`, campo `startDate`, y
     las filas 3 y 4 en `validRows`; deja `import_preview_contract_used_by_payroll.json`, con el cuerpo de la petición descrito como
     nombre de archivo y filas, sin el binario);
   - `ConfirmingARowThatReachesAnApprovedPeriodIs422AndWritesNothing` (las mismas filas a `POST …/employees/import` → 422
     `hr.import.rows_invalid`; el tenant sigue con dos empleados);
   - `ARowInACompanyWithoutPeriodsIsValid` (fila de la segunda compañía, ingreso 2026-11-12 → sin errores).
   Las dos primeras fallan (sin error de fila; la confirmación responde 200). GREEN: `HrErrorCodes.ImportRow.ContractUsedByPayroll` y el
   bloque nuevo de `EmployeeImportAnalyzer`. Las pruebas de `Modules.Hr.IntegrationTests/EmployeeImportApiTests` siguen en verde (sin
   nóminas aprobadas, la consulta devuelve vacío).
6. **Documentación (CA-8).** Sin prueba: `README.md` (viñeta nueva «Fechas que agregan días frente a la nómina»: alta, importación,
   renovar, convertir a indefinido y reincorporar miran toda quincena `Approved`/`Closed` de la compañía, con o sin resultado; cerrar y
   los registros de salario y cargo, sólo con resultado; la tabla suma el alta y el código de fila) y `.claude/rules/rrhh.md` (regla:
   «un camino nuevo que agregue días de contrato pasa por `ContractPayrollGuard.EnsureExtendingFreeAsync`, que mira las quincenas
   congeladas de la compañía con o sin resultado; uno que quite días o edite registros usa las del empleado
   (`ListForEmployeeAsync`). Mezclarlos bloquea de más o deja pasar una quincena pagada sin la persona»).

Cierre del bloque: build, `ArchitectureTests`, y completas `HireFrozenPayrollGuardApiTests` y `Modules.Hr.IntegrationTests`
filtrado a `EmployeeImportApiTests`.

Cobertura: CA-1 → 4; CA-2 → 2; CA-3 → 2; CA-4 → 5; CA-5 → 2, 3, 4, 5; CA-6 → 4 (cierre del bloque A, `ContractClosingPayrollGuardApiTests`
y `AssignmentPayrollGuardApiTests` completas); CA-7 → 1; CA-8 → 6.

Evidencia (la escribe `ApiEvidence.WriteAsync` desde la prueba, en `TestResults/evidencia/` del worktree):
`hire_used_by_payroll_422.json` (paso 4), `renew_without_result_used_by_payroll_422.json` y
`reincorporate_without_result_used_by_payroll_422.json` (paso 2), `import_preview_contract_used_by_payroll.json` (paso 5).

## 7. Atajos prohibidos

- **Evidencia tomada a mano** (curl, Postman, una captura): sale sólo de `ApiEvidence.WriteAsync` en la prueba. Sólo datos de seed del
  harness.
- **Cambiar `ListWithResultOfAsync` o `ListForEmployeeAsync`** para que devuelvan también las quincenas sin resultado, o agregarles un
  booleano: cambiaría cerrar contratos y los registros de salario y cargo (CA-6).
- **Decidir en el adaptador** (`FrozenPayrollPeriods` o `PayrollFrozenPeriods`) si la fecha alcanza la quincena: la regla vive en
  `AssignmentPayrollGuard.Reaches`.
- **Copiar el chequeo de rango** en `CreateEmployeeHandler` o en el analizador en vez de usar `ContractPayrollGuard` /
  `AssignmentPayrollGuard.Reaches`.
- **Poner el guard del alta después de `Employee.Hire`** o después de `employees.Add`.
- **Lanzar una excepción desde el analizador** por la fila: va como `EmployeeImportRowIssueDto`, como los demás errores de fila.
- **Un código nuevo para el alta o para extender** (`hr.employee.hire_used_by_payroll`…): es `hr.contract.used_by_payroll`.
- **Simular `IFrozenPayrollPeriods` o `IPayrollFrozenPeriods` en las pruebas de API**: las quincenas se aprueban por la API de nómina.
- **Borrar resultados por SQL para fabricar «sin resultado»**: el caso sale de una exclusión real (integral) o de un retiro previo.
- **Arreglar `AnEmployeeWithoutAResultIsNotListed` cambiando su aserción**, saltándola o aprobando después del alta: sólo cambia la
  fecha de inicio del alta posterior.
- **Una prueba de caracterización sin la mutación que demuestra que protege.**
- **Tocar `ChangeContractTypeHandler`, `TerminateContractHandler`, `DeactivateEmployeeHandler`, `AddSalary`, `AddAssignment`,
  `Rewrite*` o `RemoveAssignment`** más allá de lo que obligue el cambio de firma (no los obliga: usan `EnsureClosingFreeAsync` o el
  puerto por empleado).

## 8. Lo que queda al criterio del implementador

- Si `EnsureExtendingFreeAsync` conserva su nombre o pasa a uno que nombre también el alta (por ejemplo `EnsureAddingFreeAsync`),
  mientras haya un solo método y los cuatro handlers lo usen.
- Si la escena excluida del paso 2 vive en `ContractExtensionPayrollGuardApiTests` o reutiliza `PayrollExportApiTests.NewSceneAsync`
  con otras fechas, mientras el excluido sea por `SalaryTypeNotSupported` y el otro empleado deje liquidar.
- Cómo arma `HireFrozenPayrollGuardApiTests` el libro de Excel (copia mínima de `Row`/`Workbook` o un helper compartido en el
  proyecto de Payroll), sin tocar `Modules.Hr.IntegrationTests`.
- Cómo cuenta los empleados del tenant para afirmar que no se creó nada (`GET …/employees` u otra lectura pública), sin consultar
  tablas.
- El texto en inglés del mensaje de la excepción del alta (hoy lo da `AssignmentPayrollGuard.EnsureFree`), los nombres exactos de las
  pruebas si dicen qué pasa y no cómo, y la mutación de la caracterización del paso 3 si es del código de producción y se revierte.

## Desviaciones

- **Cambiar de tipo sí puede agregar días (corrección tras la revisión).** La sección 2 decía que `ChangeContractType` no agrega
  días, CA-6 y los atajos prohibidos pedían no tocar `ChangeContractTypeHandler`, porque Payroll lee abierto el contrato activo. La
  revisión mostró el hueco: un término fijo que llega a su fin (2026-11-10), excluido de la quincena 2026-11-01..15 ya aprobada, se
  convertía con inicio 2026-11-11 y respondía 200, con días pagados sin la persona. Lo cubre la decisión del owner. Ahora, además de
  `EnsureClosingFreeAsync`, cuando el contrato vigente tiene fin y el nuevo pasa de él, el handler llama
  `EnsureExtendingFreeAsync` desde el día siguiente al fin vigente hasta el fin nuevo (o abierto) y responde
  `422 hr.contract.used_by_payroll`. Sin fin vigente, o sin pasarlo, cambiar de tipo se comporta como antes.
- **Paso 3, mutación de la caracterización.** Quitar sólo el filtro de compañía de `AssignmentPayrollGuard.Reaches` no hace fallar
  la prueba, porque la consulta del puerto ya filtra por compañía. La mutación quitó los dos filtros (la sección 8 la deja al
  criterio del implementador).
- **Paso 4, número de pruebas en rojo.** El paso dice que «las cuatro primeras fallan con 201»; sólo tres esperan 422. La cuarta
  (`HiringAfterTheApprovedPeriodWorks`) espera 201.
- **`PayrollLiquidationApiTests` fuera de «Archivos».** `ApprovedPeriodsAreReadFromTheSnapshot` venía roja desde `develop`
  (terminaba el contrato dentro de la quincena aprobada). Ahora comprueba la foto renombrando al empleado después de aprobar.
- **Mensaje de la fila importada.** Dice «de la compañía», no «de la empresa» como en la sección 2: en el glosario, Empresa es el
  tenant.

