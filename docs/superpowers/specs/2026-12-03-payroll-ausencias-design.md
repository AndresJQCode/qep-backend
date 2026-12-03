# Nómina: ausencias (incapacidades y licencias) por rango

Fecha: 2026-12-03. Estado: **pendiente de aprobación del owner** (contrato HTTP y D-10 a D-18) y, para el valor, **del
contador** (C-1 a C-10). Tarjeta: <https://trello.com/c/zhlQpwV5>. Verificado sobre `develop` `1e4dd4c84`; el
frontend, sobre su `develop` y el análisis `57ab7caf`. Es el «proyecto 2» del spec
`2026-11-21-nomina-periodo-y-motor-design.md`.

## Pedido del owner (literal, tarjeta kP2NpYlY)

> «en la ruta /payroll en la modal “Novedades de {EMPLEADO}” faltan campos, quiero que analises el excel adjunto para
> identificar que campo faltan en qep, elabora un análisis antes de implentar (…) la nomnina de qep debe dar el mismo
> resultado que si se usara el excel revisa calculos que se hacen en excel compara. Investiga como lo hacen los
> grandes de colombia y compara con qep. Crea tarjetas para el backend si es necesario»

> «día de la familia ya no aplica, lo quitaron en colombia»

> «Aprobado» (2026-12-03, al análisis del frontend)

**Ya aprobado, no se reabre:** D-1 (incapacidad común, laboral, maternidad, paternidad, licencia remunerada y no
remunerada; sin día de la familia; suspensión y luto después) y D-3 a D-9 con la recomendación del frontend. De ésas
tocan este spec D-3 (valor legal, con opción de empresa «completar al 100 %» en línea aparte, previa validación del
contador) y D-8 (resumen de ausencias al liquidar, sin casilla). Las decisiones nuevas empiezan en D-10 para no chocar
con esos números.

## La tarjeta contra el código

Rutas bajo `src/Modules/Payroll/`: `D/` = `Modules.Payroll.Domain`, `A/` = `.Application`, `I/` = `.Infrastructure`.

| La tarjeta dice | El código |
|---|---|
| `payroll.absence.type_invalid` | **No hace falta.** El enum llega como `string?` y el validador responde 422 `validation.failed` con `errors.type` (`A/VacationValidators.cs`, `A/EnumNames.cs`) |
| `payroll.absence.overlaps` | El precedente es `payroll.vacation.overlap`, 409 (`PayrollErrorCodes.Conflicts`). Se usa `payroll.absence.overlap`, 409 |
| `payroll.absence.period_closed` | Ya existe `payroll.period.not_editable` (422), el que usan capturas y vacaciones. Se reutiliza |
| `paidBy` es un solo valor | **No alcanza.** Una incapacidad común tiene dos pagadores: días 1 y 2 el empleador, desde el 3 la EPS. Va como lista |
| La base del tope del auxilio usa las ausencias | **Sería un error.** `MonthIncomeRule` parte de `salaryInForce`, el salario mensual **completo**, que ya incluye esos días. Ver D-17 |
| Se puede copiar el bloqueo de vacaciones | **No tal cual.** `VacationLocks.WouldChangeAsync` trata «sin huella» (empleado bloqueado) como «no cambia». Ver «Períodos» |
| `WorkedDaysRule` siempre da 15 | Cierto sólo si el contrato cubre la quincena entera; si no, cuenta días reales hasta 15 |

Aprendices, salario integral, medio tiempo, contratistas, pensionados y exentos de pensión **no los liquida el motor**
(`A/PayrollEligibility.cs`): salen excluidos. No se les registran ausencias (422 `payroll.employee.not_liquidable`,
mirando la quincena que contiene el inicio, como las vacaciones `Qep`).

## Lo legal

Consultado el 2026-12-03 con un lector web que resume las páginas. Los textos del CST 188, la Ley 2101 y la sentencia
del Consejo de Estado sólo se vieron en el extracto del buscador. **El contador confirma la redacción vigente.**

| Tema | Norma y fuente | Estado |
|---|---|---|
| Valor de la incapacidad común | CST art. 227: dos tercios del salario los primeros 90 días y la mitad hasta 180 ([MinSalud, 2024](https://normograma.supersalud.gov.co/compilacion/docs/concepto_minsaludps_1359171_2024.htm)). Nunca menos del mínimo ([C-543/2007](https://www.corteconstitucional.gov.co/relatoria/2007/C-543-07.htm)) | Norma; fracción y base, C-1 |
| Quién paga | D. 780/2016 art. 3.2.1.10 par. 1: días 1 y 2 el empleador, desde el 3 la EPS; laboral, la ARL desde el día siguiente al accidente o diagnóstico ([texto](https://cancilleria.gov.co/sites/default/files/Normograma/docs/decreto_0780_2016_pr057.htm)). Del 181 al 540, el fondo de pensiones ([MinSalud, 2024](https://www.minsalud.gov.co/Normatividad_Nuevo/Concepto%20Jur%C3%ADdico%202024424001742752%20de%202024.pdf), leído sólo en el extracto del buscador) | Norma; después del 180, C-3 |
| Prórroga | D. 780/2016 art. 2.2.3.3.2 par. 1: misma enfermedad o relacionada, sin interrupción mayor a 30 días calendario. Art. 2.2.3.3.1: el IBC es el del mes anterior al inicio de la **inicial** ([D. 2126/2023](https://jurinfo.jep.gov.co/Normograma/Compilacion/docs/decreto_2126_2023.htm), que sustituyó esos capítulos del D. 1427/2022) | Norma |
| IBC en incapacidad y maternidad | D. 780/2016 arts. 3.2.1.10 y 3.2.5.1: el **valor** de la incapacidad o licencia, sin bajar del mínimo (misma fuente del art. 3.2.1.10) | Norma; con «completar al 100 %», C-2 |
| Incapacidad laboral | Ley 776/2002 art. 3: 100 % del salario base de cotización; la ARL asume la parte del empleador en salud y pensión ([texto](https://cancilleria.gov.co/sites/default/files/Normograma/docs/ley_0776_2002.htm)) | Norma; cómo se registra, C-6 |
| Maternidad y paternidad | CST art. 236: 18 y 2 semanas, la de maternidad con el salario al iniciar ([Ley 2114/2021](https://cancilleria.gov.co/sites/default/files/Normograma/docs/ley_2114_2021.htm)). La EPS liquida con el IBC del día uno (D. 780 art. 2.2.3.2.18); paternidad, el del mes del nacimiento (2.2.3.2.8) | Norma; base y parafiscales, C-7 |
| Licencia remunerada | D. 780/2016 art. 3.2.5.1: salud y pensión completas sobre el último salario base reportado antes de empezar. Ley 21/1982 art. 17: los descansos remunerados son base parafiscal (spec de vacaciones) | Norma; ARL, C-4 |
| Licencia no remunerada | CST art. 53: no hay salario y se puede descontar de vacaciones y cesantías ([texto](https://leyes.co/codigo_sustantivo_del_trabajo/53.htm)). Salud: sólo el empleador, sobre el último salario base (D. 780 art. 3.2.5.2). Pensión: **sin regla única**; [CSJ SL932-2018](https://normativa.colpensiones.gov.co/colpensiones/docs/csj_scl_sl932_2018_2018.htm) no obligó al empleador en un caso de 1981-1984; [Gerencie](https://www.gerencie.com/licencias-no-remuneradas.html) recomienda pactarlo | Interpretación, C-5 |
| ARL | D. 1072/2015 art. 2.2.4.2.1.6: no se causa en incapacidad, vacaciones ni licencia **no** remunerada ([D. 1528/2015](https://cancilleria.gov.co/sites/default/files/Normograma/docs/decreto_1528_2015.htm)) | Norma; no nombra la remunerada |
| Parafiscales | Incapacidad: no; maternidad: sí, según [MinProtección 236602/2009](https://accounter.co/normatividad/conceptos/pago-de-parafiscales-durante-el-periodo-de-incapacidad). El Consejo de Estado (2021) parece excluir la maternidad | Interpretación, C-7 |
| Prestaciones en incapacidad | No suspende el contrato; la prima, sobre el salario devengado ([MinTrabajo 43865/2023](https://www.gydconsulting.com/derecho-a-prima-de-servicios-en-incapacidad-laboral-concepto-mintrabajo-radicado-n-02ee2023410600000043865/)) | Interpretación, C-8 |
| Incapacidad en vacaciones | CST art. 188: la interrupción justificada no quita el derecho a reanudarlas ([texto](https://estatuto.co/cst/188)) | Norma; ver D-11 |
| Día de la familia | Ley 2101/2021 art. 6: al completar la reducción de la jornada (42 h, 2026-07-15) el empleador queda exonerado ([texto](https://funcionpublica.gov.co/eva/gestornormativo/norma.php?i=166506)). Coincide con lo que dijo el owner | Norma |

## Rebanadas

**Partir sin un freno es peligroso:** si la ausencia se guarda y el motor no la lee, la quincena paga los 30 días y
además deja constancia de que la persona no trabajó. Por eso la primera entrega trae el freno.

- **R1, sin contador: registro y días.** CRUD, preview con días, `absences[]`, solapes, prórroga y bloqueos. Un
  empleado con una ausencia que toca el mes hasta esa quincena queda **bloqueado** con el motivo nuevo
  `AbsenceNotSupported`: liquidar responde el `payroll.liquidation.blocked` de hoy. `confirmNoAbsences` se sigue
  exigiendo. Motor y versión no cambian.
- **R2, con el contador: valor y bases.** Cada tipo se abre por separado cuando sus preguntas estén contestadas (una
  lista en el dominio dice cuáles liquida el motor); los demás siguen bloqueados. Al abrir el primero,
  `confirmNoAbsences` deja de exigirse (D-8). Un tipo bloqueado nunca se liquida mal: no se liquida.

En R1 **un solo registro frena la nómina de toda la empresa**. No es peor que hoy, porque con esa ausencia la
confirmación sería falsa, pero sí más visible. Ver D-10.

## Modelo

`Absence`, agregado en `payroll`, por empleado y empresa, fuera de cualquier quincena (como `Vacation`):

| Campo | Tipo | Nota |
|---|---|---|
| `Id`, `TenantId`, `CompanyId`, `EmployeeId` | | Con dos empleadoras se registra en cada una |
| `Type` | `AbsenceType` | `GeneralIllness`, `WorkAccident`, `Maternity`, `Paternity`, `PaidLeave`, `UnpaidLeave` |
| `StartDate`, `EndDate` | `DateOnly` | Inclusive, 366 días como máximo (límite de vacaciones) |
| `ExtensionOf` | `AbsenceId?` | La ausencia inmediatamente anterior de la cadena |
| `PreviousMonthIbc` | `decimal?` | D-13 |
| `Notes` | `string?` | ≤ 500; D-15 |
| `Version`, `CreatedAt`, `UpdatedAt` | | `Version` es el token de concurrencia |

### Migración `AddAbsences` (R1)

Sólo agrega `payroll.absences`: `CHECK` de `type` y de fechas, índice `(tenant_id, company_id, employee_id,
start_date)`, FK real a `companies.companies` (`RESTRICT`), FK a sí misma en `extension_of` (`RESTRICT`), índice único
parcial en `extension_of` (una cadena no se bifurca) y `EX_absences_no_overlap` con `btree_gist`. `PayrollUnitOfWork`
traduce la exclusión a 409 `payroll.absence.overlap` y el índice y la FK de `extension_of` a 422
`payroll.absence.extension_invalid`, por nombre. La FK `RESTRICT` responde `23001`, no `23503`.

### Migración de R2

- `employee_results.absence_days integer NOT NULL DEFAULT 0`.
- `company_settings.complete_general_illness boolean NOT NULL DEFAULT false` (D-18).
- En Hr, dos claves legales nuevas (los dos porcentajes del CST 227), con fila vigente y el `CHECK` de `key` ampliado.
  Ahí y no en el código, porque ningún porcentaje legal vive en el motor. Los nombres los fija el plan; `value` es
  `numeric(18,6)`, así que dos tercios cabe como `0,666667` (C-1).

**Ninguna borra ni pisa datos** y las tres son aditivas. El `Down` de EF quita lo que agregó el `Up`, y con ello las
ausencias registradas: no se corre en producción.

## Días

**Nómina de 30 días.** Los días por quincena siguen la regla de `VacationCalendar.PayrollDays`: quincena completa 15,
el 31 no suma, el final de febrero absorbe la diferencia. Una ausencia sólo del 31 tiene 0 días de nómina.

**Si el contrato no cubre la quincena entera** se cuentan días reales hasta 15, igual que `WorkedDaysRule`. Si no, un
ingreso el 20 de febrero con ausencia hasta el 28 daría 9 − 11 = −2 días. La cuenta vive en un `AbsenceCalendar` puro
que recibe las fechas del contrato, y el DTO usa el mismo. Invariante: `trabajados + vacaciones + ausencias = días que
cubre el contrato`, y ninguno es negativo. *Las vacaciones de hoy tienen ese hueco (`VacationCalendar` no conoce el
contrato): va en tarjeta aparte, no acá.*

**Ordinal (qué día de incapacidad es).** Cuenta días **calendario** desde el inicio de la cadena, también el 31,
porque la ley cuenta así los 2, 90 y 180. Sólo cuentan los días con incapacidad, no los de la interrupción (C-3). Que
el 31 cuente y no se pague es C-9.

| Caso | Días de nómina |
|---|---|
| 10 al 20 de noviembre | 6 y 5 |
| 25 de enero al 5 de febrero | 6 y 5 |
| 16 al 31 de diciembre | 15 (16 calendario) |
| 25 al 28 de febrero de 2027 | 6 (4 calendario) |

**Prórroga** (`extensionOf`). Sólo `GeneralIllness` y `WorkAccident`; mismo tipo, empleado y empresa; empieza después
del fin de la anterior, con 30 días calendario de interrupción como máximo, y la anterior no tiene otra prórroga. Si
no, 422 `payroll.absence.extension_invalid`. Editar una ausencia de forma que rompa la cadena, o borrar una que tiene
prórroga, da lo mismo. QEP no valida diagnósticos ni los pide: «misma enfermedad» lo afirma quien registra.

## Validaciones

- **Contrato:** el vigente el día de inicio cubre también el fin; si no, 422 `payroll.absence.outside_contract`. Si Hr
  acorta el contrato después, el empleado queda bloqueado con `AbsenceOutsideContract`. Una licencia que cruza dos
  contratos se registra en dos partes.
- **Solape con otra ausencia:** 409 `payroll.absence.overlap`. La ley trata dos incapacidades simultáneas como una
  sola.
- **Solape con vacaciones:** al guardar la ausencia, 409 `payroll.absence.overlap`; al guardar vacaciones sobre una
  ausencia, 409 `payroll.vacation.overlap`. El `EXCLUDE` no cubre dos tablas, así que dos guardados simultáneos, o un
  pod viejo, pueden dejar el cruce: el planificador lo detecta y bloquea al empleado con `AbsenceOverlapsVacation`.
  Ver D-11.
- **Antes de la primera quincena de QEP:** se permite, porque una incapacidad que empezó en Siigo hace falta para
  contar sus prórrogas. No mueve ninguna quincena.
- **Futuras:** se permiten. **Empresa inactiva:** 422 `payroll.company.inactive`.

## Períodos

Una ausencia **alcanza** cada quincena con días suyos y la segunda de un mes cuya primera tiene días (el IBC es
mensual, igual que `VacationReach`). En una cadena, cambiar un eslabón alcanza también las quincenas de los
posteriores: cambia su ordinal.

| Estado de la quincena alcanzada | Al crear, editar o borrar |
|---|---|
| No existe o Borrador | Nada: se lee al liquidar |
| Liquidado o Reabierto | `MarkOutdated`: **hay que volver a liquidar** para aprobar |
| Aprobado o Cerrado | 422 `payroll.period.not_editable` si cambia lo que esa quincena lee |

**El bloqueo compara lo que la quincena lee, no la huella.** Se arma la proyección de las ausencias del empleado
recortada a `[1.º del mes, fin de la quincena]` (tipo, fechas, ordinal, IBC tecleado) antes y después; si es distinta,
se rechaza. Pasan así una prórroga posterior, alargar el fin más allá de una quincena aprobada y editar sólo `notes`.
No sirve la huella porque un empleado bloqueado no tiene huella y `WouldChangeAsync` lo lee como «no cambia»: en R1
dejaría pasar todo sobre lo aprobado.

- **Registro retroactivo sobre Aprobado o Cerrado:** se reabre (si cae en la primera, también la segunda del mes), se
  registra y se vuelve a liquidar. No hay ajuste automático en la quincena siguiente (D-12).
- **Sólo `notes`:** sube la versión de la ausencia y no desactualiza nada.
- **Volver a liquidar** usa la foto legal del período. Una foto de antes de R2 no trae los porcentajes:
  `LegalValueSet` los gana al final y anulables, y si el período tiene una ausencia que los necesita se resuelven a la
  fecha de **esa** foto. Nada de lo que la foto ya tenía cambia.

### Huella, instantáneas y versión

- `EngineInput` gana `IReadOnlyList<AbsenceInput> Absences` al final. `InputFingerprint.Of` quita `absences` cuando
  está vacía, como ya hace con `vacations`: sin ausencias, **ninguna huella cambia**, y los literales de
  `InputFingerprintTests` pasan sin editarse. «Completar al 100 %» viaja en cada `AbsenceInput`, no en
  `EngineSettings`: cambiarlo sólo afecta a quien tiene incapacidad.
- `notes` **no entra** en `EngineInput`, huella, resultado ni rastro.
- Aprobados y Cerrados se leen de su foto. `absencePay` y `absenceDays` ausentes en un JSON viejo se leen como 0.
- R1 no toca reglas: `PayrollEngine.Version` sigue en `2026.12.1`. Cada apertura de tipo en R2 la sube (R-26). La
  versión no entra en la huella, así que no desactualiza a nadie.
- En R1, un Liquidado que gana una ausencia queda `outdated`, y su empleado bloqueado cambia además la huella del
  conjunto (`sourceChanged`): por los dos lados no se aprueba.

## Cálculo (R2, propuesta a validar)

Cada quincena paga sus propios días; no hay anticipo, a diferencia de las vacaciones.

| Tipo | Valor por día de nómina | IBC salud y pensión | ARL | Caja, ICBF, SENA |
|---|---|---|---|---|
| `GeneralIllness` | Días 1-90: 2/3 de la base ÷ 30; 91-180: la mitad; piso SMMLV ÷ 30. Desde el 181, D-14 | El valor de la ausencia, piso SMMLV ÷ 30 | No | No |
| + completar al 100 % | La diferencia hasta salario ÷ 30, en línea aparte | C-2 | C-2 | C-2 |
| `WorkAccident` | 100 % de la base ÷ 30 | El valor; la ARL asume la parte del empleador (C-6) | No | No |
| `Maternity`, `Paternity` | 100 % de la base ÷ 30 (C-7) | El valor | No | C-7 |
| `PaidLeave` | Salario vigente **cada día** ÷ 30 | IBC anterior ÷ 30 | C-4 | Sí, sobre lo pagado |
| `UnpaidLeave` | 0 | Sólo empleador, IBC anterior ÷ 30; trabajador 0 (C-5) | No | No |

- **Base de incapacidades:** IBC del mes anterior al inicio de la cadena: el de QEP si las dos quincenas de ese mes
  tienen resultado; si no, `previousMonthIbc`; si no, el salario del día anterior, con nota. Es el orden de las
  vacaciones (`VacationInputBuilder.PreviousIbcAsync`).
- **Cambio de salario en medio:** mueve sólo `PaidLeave` (por tramos, como `SalaryRule`) y el complemento al 100 %. La
  base de las demás queda fija por la cadena.
- **Salario, auxilio y recurrentes proporcionales:** `días trabajados = cubiertos − vacaciones − ausencias`. Ningún
  tipo causa auxilio. Los recurrentes fijos siguen igual. `WorkedDays` y `MonthAccumulators.WorkedDays` van sin
  ausencias.
- **Redondeo:** `redondeo(valor del mes hasta la quincena) − redondeo(valor de la primera)`, para que el mes cierre
  exacto.
- **IBC del mes:** lo trabajado (con la regla del 40 %, sin las ausencias dentro) más la parte de vacaciones y la de
  ausencias, con piso por días y tope de 25 SMMLV. `UnpaidLeave` obliga a separar la base del trabajador de la del
  empleador. El rastro de `ibc` muestra cada parte. Si el total del 40 % suma las licencias remuneradas (UGPP
  153911/2024) es C-4.
- **Horas extras y exoneración:** siguen con el salario mensual vigente. **FSP:** sobre el IBC del mes, como hoy.
- **Quincena sin ningún devengo:** las líneas de ley del trabajador se topan como con vacaciones
  (`CapWithoutEarnings`). Una deducción recurrente fija puede dar neto negativo y bloquear la aprobación, como hoy.
- **Provisiones:** las ausencias cuentan como tiempo de servicio, salvo `UnpaidLeave`; base y prima, C-8.
- **Líneas:** `absence:{id}`, y `absence_complement:{id}` para el complemento, grupo `Earning`, con rastro (fechas,
  ordinal, días por pagador, base y fuente, norma). `salaryConstitutive: null`. `PayrollSummary.AbsencePay` las suma y
  entra en devengado y neto.

**Ejemplo ficticio.** Salario e IBC anterior 3.000.000, mes completo, incapacidad común del 6 al 15: 10 días. Salario
2.000.000; días 1-2 (empleador) 133.333 y 3-10 (EPS) 533.334: ausencia 666.667; IBC 2.666.667; salud y pensión del
trabajador 106.667 cada una. Con «completar al 100 %», 333.333 más en su línea.

## Liquidar y `confirmNoAbsences`

| | R1 | R2 |
|---|---|---|
| Se exige | Sí, como hoy | No: ausente, `null`, `true` o `false` pasan, y sin cuerpo también |
| Historial `absencesConfirmed` | `true` | `true` si llegó `true`; si no, `null` (la columna ya es anulable) |
| Auditoría | Como hoy | `absencesConfirmed` sólo si llegó `true` |

- **Pantalla vieja con R2:** manda `true` y sigue funcionando. Su texto dice que no hay ausencias fuera de las
  vacaciones; sólo es falso si alguien las registró con la pantalla nueva o por la API.
- **Pantalla nueva:** muestra el resumen sin casilla, pero **sigue mandando `true`** hasta que R2 esté desplegado sin
  pods viejos; si no, un pod viejo responde 422 `payroll.liquidation.absences_unconfirmed`. Ese código se conserva en
  el catálogo.

## Contrato HTTP

Grupo `/api/v1/tenants/{tenantId}/payroll`, base `/companies/{companyId}/employees/{employeeId}/absences`. Leer:
`payroll.period.read`. Escribir y previsualizar: `payroll.period.read` + `payroll.period.manage`. Sin permisos nuevos.

| Ruta | Respuesta |
|---|---|
| `GET …/absences` | 200, lista, del inicio más reciente al más viejo |
| `POST …/absences` | 201, la lista entera |
| `PUT …/absences/{absenceId}` | 200, la lista entera; `If-Match` (428 sin él, 412 vieja) |
| `DELETE …/absences/{absenceId}` | 200, la lista entera; `If-Match` |
| `POST …/absences/preview` | 200; no escribe, no mira solapes ni bloqueos (como vacaciones) |

**Cuerpo** (`POST`, `PUT` y preview; `notes` se ignora en preview):

```json
{ "type": "GeneralIllness", "startDate": "2026-12-06", "endDate": "2026-12-15", "extensionOf": null,
  "previousMonthIbc": null, "notes": null }
```

El `PUT` reemplaza todo: `notes` nulo o vacío la borra. Es un recurso nuevo, sin clientes viejos que proteger.

**`AbsenceDto`:**

```
{ id, employeeId, type, startDate, endDate, extensionOf, previousMonthIbc, notes,
  quincenas: [{ startDate, endDate, days }],  // días de nómina; la pantalla no los cuenta
  paidBy: [{ payer, days }],                  // Employer | Eps | Arl (y PensionFund, D-14); [] en UnpaidLeave
  version, can: { update, delete } }          // falso si alcanza una quincena Aprobada o Cerrada
```

`paidBy` suma los días de nómina de toda la ausencia: es el mínimo que deja a la pantalla decir «2 la empresa, 8 la
EPS». `can` es conservador, como en vacaciones; el handler puede aceptar algo más.

**Preview:** `{ quincenas, paidBy, firstDayNumber, estimatedAmount }`. `firstDayNumber` es el ordinal del primer día
en la cadena; `estimatedAmount` es `null` en R1 y mientras el tipo no esté abierto; después, lo que pagarían las
quincenas hoy.

**Cambios en DTO de hoy:** `PayrollEmployeeDetailDto.absences: AbsenceDto[]` (las que tocan la quincena) y
`PayrollPeriodDetailDto.absences: [{ employeeId, fullName, type, startDate, endDate, days }]`. En R2, además, la fila
del empleado gana `absenceDays: int?`, `PayrollTotalsDto` gana `absencePay` y la configuración,
`completeGeneralIllness`; su `PUT` sin el campo conserva lo guardado.

| Código | HTTP | Cuándo |
|---|---|---|
| `payroll.absence.not_found` | 404 | No existe en esa empresa y empleado del tenant |
| `payroll.absence.overlap` | 409 | Se cruza con otra ausencia o con vacaciones |
| `payroll.absence.outside_contract` | 422 | El contrato del inicio no cubre el rango |
| `payroll.absence.extension_invalid` | 422 | Reglas de la prórroga |
| `validation.failed` + `errors` | 422 | Tipo desconocido, fechas, más de 366 días, IBC ≤ 0, `notes` de más de 500 o con `\u0000` |
| Reutilizados | | `payroll.period.not_editable`, `payroll.employee.not_liquidable`, `payroll.company.inactive`, `payroll.company.not_found`, `payroll.employee.not_found` |

`BlockerReason` nuevos: `AbsenceNotSupported`, `AbsenceOutsideContract`, `AbsenceOverlapsVacation`, con su etiqueta en
`PayrollLabels`.

## Aislamiento, auditoría y datos de salud

- **Doble capa:** política en la ruta y `PayrollAuthorization.EnsureAsync` en el handler antes de leer. Otro tenant o
  sin permiso: **403, nunca 404**. Todo método de `IAbsenceRepository` recibe `tenantId`; la empresa y el empleado de
  la ruta tienen que ser los de la ausencia y los de `extensionOf`.
- **Auditoría:** `payroll.absence.created`, `.updated`, `.deleted`, recurso `absence`, por outbox en la misma
  transacción. Sólo **nombres** de campos, nunca valores: ni `type` ni el texto de `notes`.
- **Ley 1581:** el `type` ya es dato sensible (salud, maternidad) y `notes` puede traer un diagnóstico. Las dos las ve
  sólo quien tiene `payroll.period.read`, un permiso que hoy no entra en ningún rol de fábrica que no sea
  administrador. `notes` viaja únicamente en `AbsenceDto`: no va en el detalle del período, el rastro, el Excel,
  `period_events`, los logs ni los mensajes de error. El Excel lleva totales sin tipo (D-16). La pantalla advierte:
  «No escribas diagnósticos».
- **Sin adjuntos:** el PDF de la incapacidad no entra en este spec.

## Excel

La plantilla y la **importación** de novedades no cambian: son por quincena y concepto, y una ausencia es por rango.
El «Resumen de nómina» gana dos columnas en R2 (D-16). Los ocasionales no cambian de tratamiento.

## Rama hermana `feature/payroll-frecuencia-nota` (spec `a252c1e45`)

- **No toca `RecurringConceptRule`:** filtra en `EngineInputFactory.RecurringOf`. Acá sí se toca esa regla, sólo en
  los días.
- **Chocan al mergear:** `EngineInputFactory.cs`, `PayrollDbContext.cs`, `PayrollDbContextModelSnapshot.cs`,
  `PayrollLabels.cs`, `PayrollDtos.cs`, `PeriodComposer.cs` y sus pruebas. Son sumas cercanas, salvo el snapshot.
- **Semántica:** un proporcional `SecondHalf` se mide sobre los días de la segunda (su D-5); una ausencia esa quincena
  le baja todo el valor del mes. Es consecuencia de las dos reglas, no un defecto. Su nota es por quincena y la de acá
  por ausencia: no se mezclan.
- **Orden: primero frecuencia-nota,** que es chica, no sube el motor y no espera al contador. Después esta rama trae
  `develop`, borra su migración sin publicar y la **genera de nuevo** para que el snapshot quede sobre la otra.

## Despliegue, pods viejos y vuelta atrás

Hoy hay una réplica con `RollingUpdate` y `maxSurge: 1`: dos versiones conviven un momento.

| Pod viejo (o vuelta atrás) con ausencias guardadas | Efecto |
|---|---|
| Liquida | **Paga los días completos sin avisar.** El pod nuevo lo ve `sourceChanged` y no deja aprobar; el viejo **sí** aprueba |
| Vuelve a liquidar un resultado de R2 | No escribe `absence_days`: queda el número viejo hasta volver a liquidar con el nuevo |
| Guarda vacaciones encima de una ausencia | Las acepta; el nuevo bloquea con `AbsenceOverlapsVacation` |
| Guarda la configuración | No nombra la columna nueva: se conserva |

**Regla operativa:** durante el rollout, y siempre que se vuelva atrás con ausencias registradas, **no se liquida ni
se aprueba nómina**. No se corre el `Down`. **Orden:** 1) backend R1, hasta que no queden pods viejos; 2) pantalla de
ausencias; 3) backend R2, por tipos; 4) la pantalla deja de mandar `confirmNoAbsences`.

## Decisiones que toma el owner

| | Pregunta | Recomendación y motivo |
|---|---|---|
| **D-10** | ¿Se parte en R1 y R2? | **Sí, con el freno.** R1 se construye y va a `develop` ya; a producción, junto con el primer tipo de R2, porque sola sólo sirve para registrar y un registro frena la nómina de la empresa. Alternativa: esperar al contador y sacar todo junto, sin avanzar la pantalla |
| **D-11** | ¿Incapacidad durante vacaciones? | **Rechazar (409)** y pedir que se recorten primero las vacaciones. Partirlas solas mueve un pago anticipado y su foto. Costo: si esa quincena está aprobada, hay que reabrirla. Alternativa: interrupción automática, en otro spec |
| **D-12** | ¿Ausencia que llega tarde, con la quincena Aprobada o Cerrada? | **Reabrir, registrar y volver a liquidar.** El ajuste en la quincena siguiente mezcla meses en el IBC y en la PILA. Alternativa: línea de ajuste, en otro spec |
| **D-13** | ¿Campo opcional `previousMonthIbc`? (no está en la tarjeta) | **Sí, como en vacaciones.** Sin él, quien tuvo comisiones o extras antes de entrar a QEP se liquida sobre el salario |
| **D-14** | ¿Incapacidad común desde el día 181? | **Valor 0 y `payer: PensionFund`** (valor nuevo frente a la tarjeta), si el contador lo confirma en C-3. Alternativa: dejar bloqueado al empleado, que frena a toda la empresa |
| **D-15** | ¿Quién lee `notes`? | **Quien tiene `payroll.period.read`**, igual que la nota de la rama hermana. Alternativa: sólo `payroll.period.manage` |
| **D-16** | ¿El «Resumen de nómina» suma «Días de ausencia» y «Ausencias»? | **Sí, sin tipo ni nota.** Sin ellas el devengado del Excel no cuadra por columnas. Las columnas pasan de 31 a 33 |
| **D-17** | ¿`SalaryAndPaidAbsences` suma las ausencias al tope del auxilio? | **No; dejarla como está.** El motor compara el salario mensual completo, que ya las incluye. Sumarlas le quitaría el auxilio a alguien de 3.000.000 (3.000.000 + 666.667 > 3.501.810) sólo por enfermarse |
| **D-18** | ¿Alcance de «completar al 100 %»? | **Sólo `GeneralIllness`, días 1 a 180, por empresa, apagado por defecto,** con `payroll.settings.manage`. El CST no lo exige y prenderlo solo subiría costos sin avisar |

## Preguntas que contesta el contador

Todas con datos ficticios, SMMLV 2026 de 1.750.905 y mes de 30 días. Las respuestas se copian acá antes de abrir cada
tipo.

| | Pregunta | Abre |
|---|---|---|
| **C-1** | Salario 3.000.000, IBC del mes anterior 3.600.000, 10 días de incapacidad común. ¿Los días 1-2 van sobre el salario (133.333) o sobre ese IBC (160.000), y los días 3-10 sobre el IBC (640.000)? ¿Se usa 2/3 exacto (66.666,67 por cada 100.000) o 66,67 % (66.670)? Con salario mínimo, ¿los 10 días se pagan a 583.635, también los del empleador? | `GeneralIllness` |
| **C-2** | Mismo caso con IBC anterior de 3.000.000: incapacidad 666.667 y la empresa completa 333.333. ¿Ese complemento es salario? ¿El IBC del mes es 2.666.667 o 3.000.000, y el complemento entra en el 40 %, ARL, parafiscales y prestaciones? | Complemento |
| **C-3** | Incapacidad del 1 al 10, otra del 25 al 30 por lo mismo. ¿La segunda empieza en el día 11 (sin contar los 14 de pausa) y no tiene días a cargo del empleador? Con 3.000.000, ¿del 91 al 180 son 50.000 diarios subidos al piso de 58.363,50? ¿Desde el 181 la nómina paga 0 y qué aportes sigue haciendo la empresa? | `GeneralIllness` |
| **C-4** | Licencia remunerada de 3 días, salario 3.000.000, IBC anterior 3.300.000: se pagan 300.000. ¿La salud y pensión de esos días van sobre 330.000 o 300.000? ¿Se paga ARL? ¿Los 300.000 entran en caja, ICBF y SENA y en el total del 40 %? | `PaidLeave` |
| **C-5** | Licencia no remunerada de 5 días, IBC anterior 3.000.000 (500.000 por los 5 días). ¿La empresa paga salud 42.500 (0 si está exonerada)? ¿Pensión del empleador 60.000, y al trabajador 0 o 20.000? | `UnpaidLeave` |
| **C-6** | Accidente el lunes 7, incapacidad del 8 al 17, IBC 3.000.000. ¿El día 7 es salario normal y los 10 días van al 100 % (1.000.000)? ¿Qué IBC se usa si varía? ¿Los 120.000 de pensión del empleador los paga la empresa y los cobra, o no los registra? ¿Igual en enfermedad laboral? | `WorkAccident` |
| **C-7** | Maternidad de 126 días, IBC anterior 3.000.000, salario al iniciar 3.200.000. ¿Se pagan 12.600.000 o 13.440.000? ¿Hay caja, ICBF y SENA sobre ese valor? Paternidad, 14 días: ¿misma base? | `Maternity`, `Paternity` |
| **C-8** | Salario 3.000.000, 10 días de incapacidad. ¿Cesantías, prima y vacaciones del mes se provisionan sobre 3.000.000 o 2.000.000? ¿Y con 10 días de licencia no remunerada: se descuentan de cesantías y vacaciones, y también de la prima? | Todos |
| **C-9** | Incapacidad del 16 al 31 de diciembre: 16 días calendario, 100.000 diarios de base. ¿Se pagan 15 días (nómina de 30) o 16? ¿Y del 25 al 28 de febrero, 6 o 4? | Todos |
| **C-10** | La empresa paga en nómina lo de EPS y ARL (533.333 en el caso de C-1 con IBC de 3.000.000) y luego lo cobra. ¿Debe verse como costo de la empresa o como cuenta por cobrar en el «Costo empresa»? | Todos |

## Pruebas (TDD, 3 bloques; RED antes que GREEN)

**Bloque 1 (R1): dominio, días y CRUD.**

- Unitarias de `AbsenceCalendar`: la tabla de días, 31, febrero de 28 y 29, ingreso el 20 de febrero, ingreso el 17 de
  enero, retiro a mitad, vacaciones y ausencia en la misma quincena; siempre se cumple el invariante.
- Cadena: interrupción de 30 y 31 días, otro tipo, bifurcación, edición que la rompe, borrado con prórroga. `paidBy`
  por tipo.
- Validadores: cada fila de la tabla de errores. Auditoría sin `type` ni texto.
- Integración: alta, edición, borrado, 412, 428, otro tenant 403, otra empresa 404, solapes en los dos sentidos,
  exclusión concurrente, `23001` de la prórroga, empleado excluido.

**Bloque 2 (R1): períodos y freno.**

- Con ausencia, `liquidate` da `payroll.liquidation.blocked`; sin ausencia, todo igual que hoy y los casos de oro no
  se tocan.
- Aprobado: crear dentro da `not_editable`; alargar hacia una quincena en Borrador pasa; editar `notes` pasa. Un
  eslabón viejo editado desactualiza las quincenas de su prórroga. Liquidado y Reabierto quedan `outdated`.
- Cruce con vacaciones insertado por SQL: bloquea. `absences[]` en los dos detalles, también para excluidos.

**Bloque 3 (R2, uno por tipo que se abra).**

- Casos de oro con las respuestas del contador, uno por pregunta: cruza quincenas, cruza mes, quincena entera ausente,
  salario mínimo, cambio de salario, días 90/91 y 180/181, complemento, mezcla con vacaciones, recurrente
  proporcional.
- `InputFingerprintTests`: los literales actuales pasan sin editarse; la foto legal vieja se completa sin cambiar el
  resto.
- `confirmNoAbsences` ausente, `true`, `false` y sin cuerpo. `PUT` de configuración sin el campo conserva.
- Resultado viejo sin `absencePay` se lee como 0. Columnas del Excel y cuadre del devengado.

El implementador corre unitarias e integración filtrada por nombre; el gate lo corre la sesión que cierra la rama.

## Archivos

- **Nuevos, R1:** `D/Absence.cs`, `AbsenceId.cs`, `AbsenceType.cs`, `AbsencePayer.cs`, `AbsenceCalendar.cs`,
  `AbsenceChain.cs`; `A/IAbsenceRepository.cs`, `AbsenceDtos.cs`, `AbsenceValidators.cs`, `AbsenceRules.cs`,
  `AbsenceReach.cs`, `AbsenceLocks.cs`, `AbsenceComposer.cs`, `SaveAbsence.cs`, `DeleteAbsence.cs`, `ListAbsences.cs`,
  `PreviewAbsence.cs`; `I/Persistence/AbsenceRepository.cs` y la migración.
- **Se tocan, R1:** `D/PayrollErrorCodes.cs`, `D/BlockerReason.cs`, `A/PayrollEligibility.cs`,
  `LiquidationPlanner.cs`, `PeriodComposer.cs`, `PayrollDtos.cs`, `PayrollLabels.cs`, `PayrollAuditActions.cs`,
  `PayrollNotFound.cs`, `SaveVacation.cs` (cruce), `I/Persistence/PayrollDbContext.cs`, `PayrollUnitOfWork.cs`,
  `PayrollInfrastructureExtensions.cs` y `Modules.Payroll.Api/PayrollEndpoints.cs`.
- **R2:** `D/Engine/AbsenceInput.cs`, `AbsenceDaysRule.cs` y `AbsencePayRule.cs` nuevos; `EngineInput`, `SalaryRule`,
  `TransportAllowanceRule`, `RecurringConceptRule`, `IbcRule`, `EmployeeDeductionsRule`, `SolidarityFundRule`,
  `EmployerContributionsRule`, `ProvisionsRule`, `PayrollEngine`, `PayrollSummary`, `LegalValueSet`, `LegalBasis`;
  `EngineInputFactory`, `InputFingerprint`, `LiquidatePeriod`, `PayrollPeriod.RecordLiquidation`,
  `PayrollColumnLayouts`, `ExportPeriod`, `EmployeeResultRow`, la configuración, `Bootstrapper/PayrollLegalValues.cs`
  y `LegalParameterKey` con sus etiquetas en Hr.

## Arquitectura

Sin módulos, puertos ni referencias nuevas entre proyectos: Hr sigue entrando por `IPayrollHrDirectory` e
`IPayrollLegalValues`. No se toca `tests/ArchitectureTests/` y no hay servicios hospedados, así que **no se espera**
ningún aviso «Requiere autorización del owner» de `test-feature.ps1` (no se corrió). El contrato HTTP sí cambia: por
eso este spec pide aprobación.

**Fuera de alcance:** suspensión, luto, ajustes retroactivos, recobro a EPS y ARL, PILA y nómina electrónica,
adjuntos, saldos y solicitudes del empleado.

**Clase:** R1 normal, dos bloques; R2 compleja.

Risk: alto en R2, porque toca días, IBC, aportes y provisiones, y un error paga o cotiza mal. Medio en R1: no cambia
cifras, pero frena la liquidación. Los puntos delicados son un pod viejo o una vuelta atrás con ausencias guardadas,
el bloqueo sobre quincenas aprobadas, las cadenas de prórroga y los datos de salud.
