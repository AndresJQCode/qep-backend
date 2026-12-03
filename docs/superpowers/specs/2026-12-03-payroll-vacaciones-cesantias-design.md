# Nómina: vacaciones compensadas y pago de cesantías e intereses

Tarjeta Trello `2xFukRWp` («[backend] Nómina: vacaciones compensadas y pago de cesantías e intereses»). Origen: análisis del
frontend `qep-frontend/docs/superpowers/specs/2026-12-03-payroll-novedades-campos-analisis.md` §7.2, §7.4 y §9 (rama
`feature/payroll-novedades-analisis`, commit `57ab7caf`, leído con `git show`). Rama `feature/payroll-vacaciones-cesantias`
desde `develop` `99e3fcffa`. Motor de hoy: `2026.12.3`.

## Pedido (literal, tarjeta)

> `kind: 'Enjoyed' | 'Compensated'` en `VacationRequest` y conceptos del sistema «Pago de cesantías» e «Intereses a las
> cesantías» (ingreso no salarial, fuera del IBC). El Excel de liquidación del usuario tiene «Vacaciones en dinero», «Cesantías
> 2025» e «Intereses»; hoy se usa un ingreso propio no salarial y da el mismo neto, pero se pierde la conciliación con la provisión.

Preguntas abiertas del análisis: IBC de salud y pensión de las vacaciones compensadas; si el pago de cesantías descuenta la
provisión. **Respuesta del owner (literal):** «Cambiar: Si son deciciones contables no hay nada que inventar eso ya está
inventado, investiga ya hay leyes no son cosas que yo decida o el contador».

## Marco legal (investigado; se resuelve con la norma)

| # | Punto | Resultado | Fuente |
|---|---|---|---|
| L-1 | Compensar vacaciones en dinero | Durante la relación, por acuerdo escrito y a pedido del trabajador, **hasta la mitad**; al terminar el contrato, todas las no disfrutadas, proporcional por fracción de año. Base: el último salario devengado; disfrutadas: el del día en que empiezan | CST arts. 189 (mod. Ley 1429 de 2010 art. 20) y 192; Ley 995 de 2005 art. 1 [texto no releído en esta sesión] |
| L-2 | Compensadas en **salud y pensión** | **No cotizan.** Para salud y pensión la UGPP sólo toma «el IBC del mes anterior al inicio del disfrute … en proporción a los días disfrutados»: la regla es del disfrute, y la compensada no tiene días de disfrute | UGPP, [ABECÉ Pago correcto empleadores](https://www.ugpp.gov.co/sites/default/files/Parafiscales/ABECE-Pago-Correcto-Empleadores-V1.pdf) p. 4; Ley 100 de 1993 arts. 18 y 204 par. 1 (base = salario) |
| L-3 | Compensadas en **ARL** | **No.** La base de ARL es la de pensiones | Decreto-ley 1295 de 1994 art. 17, citado en [Acuerdo UGPP 1035 de 2015](https://ugpp.gov.co/sites/default/files/Normas/ACUERDO-1035-2015.pdf) secc. E |
| L-4 | Compensadas en **caja, ICBF y SENA** | **Sí, durante la relación y al terminar.** La nómina de parafiscales incluye «los verificados por descansos remunerados de ley»; la UGPP pide sumar «las vacaciones disfrutadas, compensadas en dinero o pagadas en liquidación de contrato». El Consejo de Estado lo sostiene aun pagadas tras terminar | Ley 21 de 1982 art. 17; ABECÉ UGPP p. 4; Sala de Consulta, Concepto 2027 de 2010; Sección Cuarta, sent. 27226 de 2023 ([INCP](https://incp.org.co/publicaciones/infoincp-publicaciones/informacion-para-empresas/laboral/2023/06/consejo-de-estado-se-refirio-al-ibc-de-los-aportes-al-sistema-de-proteccion-social-y-parafiscales/)) |
| L-5 | Compensadas en el **40 %** | **Fuera**, ni en el numerador ni en el total. La UGPP define «total remuneración» como salariales + no salariales, y las vacaciones van aparte, como «novedad» | ABECÉ UGPP pp. 2-3; Ley 1393 de 2010 art. 30 |
| L-6 | Cesantías e intereses: ¿salario? | **No.** Son prestaciones de los títulos VIII y IX del CST: no son salario y no van al IBC | CST art. 128; Acuerdo 1035 secc. II.1 a); CE Sección Cuarta, [sent. de unificación 25185 del 9-12-2021](https://ugpp.gov.co/sites/default/files/Normas/Setencia_de_Unificacion_Consejo_de_Estado_del_9_de_diciembre_de_2021_expediente_05001-23-33-000-2016-02496-01.pdf) |
| L-7 | Cesantías e intereses en el **40 %** | **Fuera.** El Acuerdo 1035 las metía en el total; la UGPP lo suspendió (comunicado del 9-02-2016, acoge el Concepto MinTrabajo 147921 de 2013: «total de la remuneración», sin prestaciones) y el Consejo de Estado anuló los numerales 2 y 3 de la sección II (Sección Segunda, 17-09-2020, rad. 11001-03-25-000-2016-00724-00) | [Boletín Orozco & Asociados 080](https://www.cijuf.org.co/sites/cijuf.org.co/files/documentos_interes/BOLET%C3%8DN%20TRIBUTARIO%20080%2026-04-16.pdf); [PwC](https://www.pwc.com/co/es/pwc-insights/nulidad-UGPP-laboral.html) |
| L-8 | Cesantías e intereses en **parafiscales** | **No.** Ley 21 art. 17 cuenta elementos del salario y descansos remunerados; las prestaciones no son ninguno | Ley 21 de 1982 art. 17 (texto en Acuerdo 1035 secc. C); CST art. 128 |
| L-9 | ¿El pago **descuenta la provisión**? | **No toca la provisión del período.** Las cesantías se causan por tiempo de servicio y se liquidan al 31 de diciembre; lo que se paga en enero (intereses del 12 %, directo al trabajador) o se consigna al fondo (cesantías, antes del 15 de febrero) es lo **ya causado y provisionado**: salda esa obligación, no es un costo nuevo. La provisión de la quincena sigue saliendo de su salario | CST art. 249; Ley 50 de 1990 art. 99 nums. 1-3; Ley 52 de 1975 (pago en enero). Cita parcial de [Función Pública](https://www.funcionpublica.gov.co/eva/gestornormativo/norma_pdf.php?i=140533) |
| L-10 | Retención en la fuente | Cesantías e intereses exentos si el promedio de los últimos 6 meses no pasa de 350 UVT (tramos hasta 650); las compensadas son ingreso laboral gravado. En QEP la retención sigue siendo una deducción digitada | ET art. 206 num. 4 ([estatuto.co/206](https://estatuto.co/206)); DIAN Concepto 4443 de 2025 |

**Hay jurisprudencia contradictoria en dos puntos.** (a) Sobre parafiscales de las compensadas, la Sala de Consulta recoge una
consulta del Ministerio que sostenía que no son descanso; aun así el concepto 2027 de 2010 y la Sección Cuarta (2023) dicen que sí. Se
sigue a la UGPP (ABECÉ p. 4), que es quien fiscaliza. (b) Sobre el 40 %, la sentencia de unificación de 2021 no define el total;
se sigue el criterio vigente de la UGPP (sin prestaciones ni vacaciones), que es lo que ya hace `IbcRule`.

**Pago directo de cesantías en nómina:** la ley manda consignarlas al fondo (Ley 50 art. 99 num. 3), salvo casos como el saldo al
terminar o los anticipos parciales. QEP **no valida** el motivo: el concepto registra lo que la empresa pagó. La línea lo dice en su
nota.

## Cómo funciona hoy (código, `develop` `99e3fcffa`)

- `Vacation` sólo es disfrutada: rango `StartDate`–`EndDate`, `Origin` `Qep|External`, `BusinessDays` int
  (`Domain/Vacation.cs:4-36`). Tabla `payroll.vacations` con `EX_vacations_no_overlap` (EXCLUDE gist sobre el rango) agregado a mano
  (`Migrations/20261124022719_AddVacations.cs:83-89`; `PayrollDbContext.cs:318-345`).
- `VacationRequest(Origin, StartDate, EndDate, PreviousMonthIbc, BusinessDays, ExternalMonths)` (`Application/VacationDtos.cs:10-16`);
  validador en `VacationValidators.cs:11-117`; reglas de fechas en `VacationRules.cs:30-89`; solape con vacaciones y ausencias
  en `SaveVacation.cs:146-162`, `SaveAbsence.cs:28-29` y `PayrollEligibility.cs:222`.
- Motor (`Domain/Engine/PayrollEngine.cs:11-115`): `VacationDaysRule` descuenta los días y arma la parte del IBC y de parafiscales
  (`VacationDaysRule.cs:29-76`); `VacationPayRule` paga `salario del inicio ÷ 30 × días` en la quincena del inicio
  (`VacationPayRule.cs:19-51`).
- IBC: total del 40 % = devengo salarial + no salarial + licencias; parafiscales = devengo salarial + valor de vacaciones +
  licencias (`IbcRule.cs:36-44,115-116`). Aportes del empleador sobre esas bases (`EmployerContributionsRule.cs:15-38`).
- Ingresos capturados: constitutivo, no constitutivo (40 %) u ocasional; código `income:{conceptId}:{pos}` (`IncomeRule.cs:19-64`).
- Conceptos del sistema: 43, ids fijos, «ningún id se quita»; los 31 de fábrica ceden ante un propio homónimo
  (`SystemConcepts.cs:9-96`, `SystemConceptKey.cs:7-56`, `ConceptCatalog.cs:45-95`). El motor no conoce la clave de un ingreso
  (`EngineInput.cs:29-30`).
- **Provisiones:** existen, pero sólo como cuatro líneas por quincena (`severance`, `severance_interest`, `premium`, `vacation`)
  sobre la base del período; **no hay saldo acumulado ni contabilidad** (`ProvisionsRule.cs:24-47`).
- Totales y «Costo empresa» = devengado + aportes + provisiones (`PayrollSummary.cs:39-104`); DTO `PayrollTotalsDto`
  (`PayrollDtos.cs:44-76`); Excel «Resumen» con las columnas del contrato (`Excel/PayrollColumnLayouts.cs:32-69`).
- Huella: quita listas vacías y marcas en falso para no desactualizar a nadie (`InputFingerprint.cs:21-71`). Goldens en
  `tests/.../UnitTests/Golden/` (40 sintéticos); la versión se afirma en `Engine/PayrollEngineTests.cs:42-47`.

## Diseño

### Dominio

- `VacationKind { Enjoyed, Compensated }` y `Vacation.Kind`, más `Vacation.CompensatedDays` (`decimal?`, 2 decimales).
- **Una compensada es un pago, no un rango:** se guarda con `StartDate = EndDate = fecha de pago`, `BusinessDays = 0`,
  `ReturnDate = fecha de pago`, `Origin = Qep`, sin `PreviousMonthIbc` ni meses externos. `Vacation.Ensure` lo defiende. Así
  `VacationReach`, `VacationLocks` y `VacationComposer` sirven sin cambios: alcanza la quincena del pago (y la segunda del mes).
- **No ocupa días:** `Overlaps` devuelve falso si cualquiera de las dos es compensada; lo usan `SaveVacation`, `SaveAbsence` y
  `PayrollEligibility`. Dos compensadas en la misma quincena se permiten.
- `SystemConceptKey.SeverancePayment` y `SeveranceInterestPayment`, al final del enum. Conceptos de ingreso
  `00000000-0000-0000-0002-000000000026` «Pago de cesantías» y `…-000000000027` «Pago de intereses a las cesantías»
  (el nombre no choca con la provisión «Intereses a las cesantías»), `DefaultSalaryConstitutive = false`, no ocasionales,
  `YieldsToOwn: true`: una empresa con un propio homónimo conserva el suyo, su Excel y su tratamiento actual.

### Motor (sube a `2026.12.4`)

- `CompensatedVacationInput(Guid VacationId, DateOnly PaymentDate, decimal Days, decimal SalaryAtPayment, DateOnly SalaryRecordDate)`
  y `EngineInput.CompensatedVacations` al final (vacía por defecto). `VacationInputBuilder` la llena **sólo en la quincena que
  contiene el pago**, con el salario vigente ese día (L-1); las disfrutadas siguen igual y `VacationDaysRule`,
  `VacationPayRule` y `VacationAdvanceRule` no las ven.
- `CompensatedVacationRule`: línea `vacation_compensation:{vacationId}`, Earning, «Vacaciones compensadas en dinero»,
  `redondeo al peso(salario del pago × días ÷ 30)`, nota «CST art. 189; no cotiza salud, pensión ni ARL; sí parafiscales».
  No cambia días trabajados, salario, auxilio, recurrentes ni el tope del auxilio.
- `IbcRule`: la base de parafiscales suma lo compensado del mes (`prior` + esta quincena); IBC de seguridad social, base de ARL y
  total del 40 % no cambian (L-2, L-3, L-5). Rastro: «Vacaciones compensadas del mes (sólo parafiscales)».
- `MonthAccumulators.CompensatedVacationPay` (al final, `0m` por defecto) para que la segunda quincena sume lo de la primera.
- `IncomeRule`: un ingreso cuyo `ConceptId` es uno de los dos nuevos (`SystemConcepts.Find`, puro, sin tocar `IncomeInput` ni la
  huella) va a un cuarto grupo, **prestación pagada**: código `severance_payment:{pos}` o `severance_interest_payment:{pos}`,
  `salaryConstitutive: false`; no suma a ninguna base, ni al 40 %, ni al tope del auxilio, ni a provisiones (L-6 a L-8).
  Nota: «Prestación social (CST art. 128): fuera del IBC y del 40 %. La ley manda consignar las cesantías al fondo (Ley 50 art. 99)».
- `ProvisionsRule` **no cambia** (L-9): ni lo compensado ni lo pagado entran a su base.

### Totales, provisión y Excel

- `PayrollSummary` gana al final `CompensatedVacationPay`, `SeverancePayment`, `SeveranceInterestPayment` (`0m` por defecto: un
  resultado guardado se lee igual). Las tres suman a `TotalEarned` y al neto, **no** a `NonSalaryIncome`.
- **«Costo empresa» las resta** (L-9: saldan lo ya provisionado; sumarlas cuenta el costo dos veces). Los parafiscales de la
  compensada sí suman, porque son un costo nuevo. Ver D-1.
- Conciliación: no hay saldo de provisión que descontar; el Excel pone el pago junto a la provisión. «Resumen» gana, después de
  «Ingresos no salariales»: «Vacaciones compensadas», «Pago de cesantías», «Pago de intereses a las cesantías» (con fila de total).

## Contrato HTTP (lo **nuevo** en negrita)

`POST|PUT …/payroll/companies/{c}/employees/{e}/vacations` (mismos permisos, `If-Match` y códigos de hoy):

| Campo | Tipo | Regla |
|---|---|---|
| **`kind`** | `"Enjoyed"`\|`"Compensated"`\|`null` | `null` o ausente = `Enjoyed` (una pantalla vieja no cambia nada) |
| `origin` | string | con `Compensated`, sólo `Qep` |
| `startDate` | date | con `Compensated`, **la fecha de pago**; cualquier día del contrato vigente |
| `endDate` | date\|null | con `Compensated` debe venir `null` |
| **`compensatedDays`** | number\|null | requerido con `Compensated`: > 0, ≤ 360, máx. 2 decimales; `null` con `Enjoyed` |
| `previousMonthIbc`, `businessDays`, `externalMonths` | — | con `Compensated`, `null`/vacío |

Errores: 422 `validation.failed` con `errors` por campo (`Kind`, `EndDate`, `CompensatedDays`, `Origin`); 422
`payroll.vacation.outside_contract`, `payroll.vacation.before_first_period`, `payroll.employee.not_liquidable` (quincena del
pago); 422 `payroll.period.not_editable` si la quincena del pago está Aprobada o Cerrada; 412/428 como hoy. Una compensada **nunca**
da `payroll.vacation.overlap` ni `payroll.vacation.starts_on_rest_day`. **Ningún código nuevo.**

`VacationDto` gana **`kind`** (string) y **`compensatedDays`** (number|null). Con `Compensated`: `endDate` y `returnDate` = fecha de
pago, `businessDays = 0`, `quincenas = []`, `paidIn` = la quincena del pago. El preview no cambia (es sólo de disfrute).

Capturas `PUT …/periods/{p}/employees/{e}/inputs`: los dos conceptos nuevos van en `incomes[]`; con `salaryConstitutive: true` u
`occasional: true` responde 422 `validation.failed` (`incomes[i].salaryConstitutive` / `.occasional`). Importación: mismas filas,
con `payroll.import.row.salary_constitutive_not_allowed` y `payroll.import.row.occasional_not_allowed` (existentes). Recurrentes:
422 `validation.failed` en `conceptId` («una prestación no es recurrente»).

Resultado: líneas **`vacation_compensation:{id}`**, **`severance_payment:{pos}`**, **`severance_interest_payment:{pos}`**;
`PayrollTotalsDto` gana al final **`compensatedVacationPay`**, **`severancePayment`**, **`severanceInterestPayment`**. Catálogo:
dos conceptos más (`systemKey` `SeverancePayment`, `SeveranceInterestPayment`).

## Migración `AddVacationKind` (sólo aditiva)

- `kind varchar(16) NOT NULL DEFAULT 'Enjoyed'` + `CK_vacations_kind`; `compensated_days numeric(5,2) NULL`;
  `CK_vacations_compensated` (Compensated ⇒ días no nulos, `start_date = end_date`, `origin = 'Qep'`; Enjoyed ⇒ días nulos).
- `EX_vacations_no_overlap` se vuelve a crear con `WHERE (kind = 'Enjoyed')`. Es `DROP CONSTRAINT` + `ADD CONSTRAINT`: **no
  borra ni pisa filas**, y la nueva es más permisiva, así que no puede fallar con los datos de hoy. Se informa al owner antes del merge.
- Las filas existentes quedan `Enjoyed` por el `DEFAULT`. El `Down` quita columnas: **no se corre** con compensadas guardadas.

## Despliegue y pods viejos

| Pod viejo con compensadas guardadas | Efecto |
|---|---|
| Lee `vacations` | No conoce `kind`: ve una disfrutada de un día y **paga 1 día de vacaciones quitando 1 día trabajado** |
| Liquida con un concepto nuevo capturado | Id desconocido: la liquidación falla (500) |
| Guarda vacaciones | Inserta sin `kind`: `Enjoyed` por defecto, correcto |

**Regla:** durante el rollout no se registran compensadas ni se capturan los conceptos nuevos, ni se liquida; no se vuelve atrás con
compensadas o capturas nuevas guardadas. Orden: backend completo sin pods viejos → pantalla.

## Versión y goldens

- `PayrollEngine.Version` = `2026.12.4`. **Choca con `feature/payroll-ausencias-r3`**, que también toca `PayrollEngine.cs`,
  `IbcRule`, `PayrollSummary`, `PayrollColumnLayouts`, la versión y los goldens: la rama que mergee segunda trae `develop` y toma
  la versión siguiente. El worktree `payroll-ausencias-r3` hoy no tiene commits propios.
- Sin compensadas ni conceptos nuevos, **ningún golden ni huella cambia** (lista vacía y acumulado en 0 se quitan de la huella;
  `Kind` no viaja en `VacationInput`).
- Goldens nuevos (`synthetic/`): `vacation-compensated-during-employment.json`, `vacation-compensated-first-half-parafiscal-month.json`
  (primera paga, segunda acumula), `vacation-compensated-and-enjoyed-same-month.json`, `severance-and-interest-payment-january.json`.

## Pruebas (TDD, RED antes que GREEN; 2 bloques)

Bloque 1 (dominio, contrato, migración). Unitarias: `VacationTests.Compensated_IsASingleDayWithDays`,
`.Compensated_RejectsExternal`, `.Compensated_NeverOverlaps`; `VacationValidatorsTests.MissingKind_IsEnjoyed`,
`.Compensated_RejectsEndDate`, `.Compensated_RequiresDaysWithTwoDecimals`, `.Compensated_RejectsPreviousMonthIbc`;
`SystemConceptsTests.PaymentConceptsAreAtTheEndWithFixedIds`. Integración: `PayrollVacationsApiTests.CreateCompensated_ReturnsKindAndDays`,
`.Compensated_DoesNotOverlapEnjoyedOrAbsence`, `.Compensated_OutsideContract_422`, `.Compensated_InApprovedQuincena_422`;
`PayrollAbsencesApiTests.Absence_OnCompensatedPaymentDay_IsAccepted`; `PayrollPersistenceTests.AddVacationKind_KeepsRowsAsEnjoyed`,
`.Exclusion_IgnoresCompensated`; `PayrollInputsApiTests.SeverancePayment_SalaryConstitutive_422`;
`RecurringConceptsApiTests.SeverancePayment_AsRecurring_422`; `PayrollInputsImportApiTests.SeverancePayment_ConstitutiveYes_RowError`.

Bloque 2 (motor, totales, Excel). `CompensatedVacationRuleTests.PaysSalaryOfPaymentDayTimesDaysOver30`, `.KeepsWorkedDays`;
`IbcRuleTests.Compensated_EntersOnlyTheParafiscalBase`, `.Compensated_StaysOutOfFortyPercent`, `.SeverancePayment_StaysOutOfFortyPercent`;
`EmployerContributionsRuleTests.Compensated_RaisesParafiscalsNotArl`; `ProvisionsRuleTests.Payments_EnterNoProvisionBase`;
`PayrollSummaryTests.Payments_CountInEarnedNotInEmployerCost`, `.OldSummaryJson_ReadsZero`;
`InputFingerprintTests.WithoutCompensated_HashesAsBefore`; `PayrollColumnLayoutTests.Summary_HasThePaymentColumnsInOrder`;
`PayrollEngineTests.EngineVersionIs2026Dot12Dot4`; los 4 goldens; `PayrollVacationLiquidationApiTests.Compensated_PaidInItsQuincena`.

## Decisiones abiertas (sólo lo que la ley no resuelve)

- **D-1. «Costo empresa» resta los tres pagos.** La ley dice que saldan lo provisionado (L-9); cómo se define el indicador es
  del producto. **Recomendación:** restarlos. Hoy las vacaciones disfrutadas suman `vacation_pay` y la provisión de vacaciones a la
  vez; corregirlo queda fuera de este spec (tarjeta aparte).
- **D-2. Tope de la mitad durante la relación (L-1).** QEP no lleva saldo de días, así que no puede verificarlo. **Recomendación:**
  no bloquear y decirlo en la nota de la línea; el saldo es otro proyecto.

## Fuera de alcance

Saldo de días de vacaciones y saldo acumulado de provisiones; asiento contable; liquidación final del contrato; salario variable
(CST art. 192 par.: promedio del último año, igual que hoy en las disfrutadas); cálculo de retención (L-10); validar el motivo del
pago directo de cesantías; frontend (tarjeta `[frontend]` con este contrato, después del merge).

## No verificado

Texto literal vigente de CST arts. 189 y 192, Ley 995 de 2005 art. 1 y Ley 50 art. 99 num. 3 (sitio del Senado sin conexión; se
citaron por fuentes secundarias). Decreto 1406 de 1999 y Resolución 2388 de 2016 no se releyeron artículo por artículo. **Hallazgo
aparte:** el ABECÉ (p. 5) dice que para la exoneración «devengado» = salariales + no salariales + vacaciones; el código usa sólo lo
salarial (`EmployerContributionsRule.cs:19-20`, `MonthIncomeRule.cs:40`). No se cambia aquí: va en tarjeta propia.

## Clase y riesgo

**Clase: compleja.** Toca motor, IBC, totales, contrato y una restricción de base; bloque 1 normal, bloque 2 complejo.

Risk: alto — cambia las bases de parafiscales y el «Costo empresa», y un pod viejo con compensadas guardadas paga mal sin avisar.
Sin compensadas ni conceptos nuevos, ningún monto, golden ni huella cambia.
